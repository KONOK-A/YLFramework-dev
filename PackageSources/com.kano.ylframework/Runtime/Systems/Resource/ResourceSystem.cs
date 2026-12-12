using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.Exceptions;
using UnityEngine.ResourceManagement.ResourceLocations;
using YLFramework.Events;
using YLFramework.Singletons;
using YLFramework.Update;
using Stopwatch = System.Diagnostics.Stopwatch;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace YLFramework.Resource
{
    /// <summary>明确的 YL 会话状态，不重置共享 Addressables。</summary>
    public enum ResourceSystemState
    {
        /// <summary>本方正在等待官方初始化。</summary>
        Initializing,
        /// <summary>接受新的业务责任。</summary>
        Ready,
        /// <summary>入口冻结，仍允许既有责任归还。</summary>
        ShuttingDown,
        /// <summary>本方责任已经排空并解除绑定。</summary>
        Closed,
        /// <summary>初始化失败，仍需由启动所有者收尾。</summary>
        Failed,
        /// <summary>执行会话结束，仅推进旧责任排空。</summary>
        Invalidated
    }

    /// <summary>Addressables 上的业务所有权服务，不维护 Bundle 图、私有目录或第二个 ResourceManager。</summary>
    public sealed partial class ResourceSystem
    {
        private const int SynchronousClosesPerTick = 32;
        private static readonly long _synchronousCloseBudgetTicks = Math.Max(1, Stopwatch.Frequency / 1000);
        private static ResourceSystem _authority;
        private static int _mainThreadId;
        private static bool _businessStarted;
        private static readonly List<ResourceSystem> _drainingSessions = new();
#if UNITY_EDITOR
        private static bool _isEditorPlayTransition;
        internal bool HasReturnedToEditMode { get; private set; }
        private static bool _isTickingEditorDrains;
        private ResourceManager _editorDrainManager;
        private AsyncOperationHandle<bool> _editorCallbackStep;
#endif
        private readonly object _executionSession = SingletonSessionState.ExecutionSession;
        private readonly HashSet<IResourceLease> _leases = new();
        private readonly HashSet<IResourceLease> _internalLeases = new();
        private readonly Dictionary<IResourceLease, (int Id, string Key, string Owner)> _leaseInfo = new();
        private readonly Dictionary<(string Key, Type Type), HashSet<IResourceLease>> _readyIndex = new();
        private int _nextLeaseId;
        private int _nextRequestId;
        private readonly HashSet<IResourceRequest> _requests = new();
        private readonly HashSet<ResourceScope> _scopes = new();
        private readonly List<Job> _work = new();
        private readonly List<(Func<bool> Pending, ResourceDrainDiagnostics Details)> _drains = new();
        private readonly List<Action> _ticks = new();
        private readonly ConcurrentQueue<Action> _posted = new();
        private readonly List<ResourceRequest<ResourceSystem>> _starting = new();
        private readonly List<ResourceRequest<bool>> _stopping = new();
        private readonly List<Exception> _cleanupErrors = new();
        private readonly ResourceStartup _startup;
        private IUnregister _update;
        private bool _ended;
        private bool _closingScopes;
        private bool _checkingStop;
        private bool _freezingRequests;
        private CancellationTokenSource _contentStartupCancellation;
        private int _synchronousClosesThisTick;
        private long _synchronousCloseTicks;

        /// <summary>只借读当前会话；读取本身不初始化。</summary>
        public static ResourceSystem Current => _authority != null &&
            (_authority.State == ResourceSystemState.Ready || _authority.State == ResourceSystemState.ShuttingDown) ? _authority : null;
        /// <summary>本服务当前状态。</summary>
        public ResourceSystemState State { get; private set; } = ResourceSystemState.Initializing;
        /// <summary>本方行为策略，资源事实仍以官方配置为准。</summary>
        public ResourceConfiguration Configuration
        {
            get;
        }
        /// <summary>是否接受新的业务请求。</summary>
        public bool IsAvailable => IsSessionActive && State == ResourceSystemState.Ready && !_catalogApplyInFlight;
        /// <summary>原执行会话仍有效；不等同于服务正在接受新工作。</summary>
        public bool IsSessionActive => !_ended && SingletonSessionState.CanRunExecution && ReferenceEquals(_executionSession, SingletonSessionState.ExecutionSession);
        internal int ActiveLeaseCount => _leases.Count;
#if UNITY_EDITOR
        internal Func<long> SynchronousCloseTimestamp { get; set; }
#endif
#if YL_RESOURCE_ADDRESSABLES_ACCEPTANCE
        internal long SynchronousCloseTicks => _synchronousCloseTicks;
#endif
        internal bool StartupUpdateWindowOpen => IsAvailable && !_businessStarted;

        static ResourceSystem()
        {
            SingletonSessionState.RegisterSessionReset(ResetSession);
            Application.quitting += EndSession;
#if UNITY_EDITOR
            EditorApplication.playModeStateChanged += state =>
            {
                _isEditorPlayTransition = state == PlayModeStateChange.ExitingPlayMode ||
                    state == PlayModeStateChange.ExitingEditMode;
                if (state == PlayModeStateChange.ExitingPlayMode)
                {
                    EndSession();
                    foreach (var system in _drainingSessions.ToArray())
                    {
                        foreach (var scene in system._sceneLeases.ToArray())
                        {
                            system.InvokeCleanup(scene.PrepareForEditorExit);
                        }
                    }
                }
                else if (state == PlayModeStateChange.EnteredEditMode)
                {
                    // 只标记已经结束的会话。编辑器可能直接销毁 Play 场景而不发送 sceneUnloaded。
                    foreach (var system in _drainingSessions)
                    {
                        system.HasReturnedToEditMode = true;
                    }
                }
            };
            EditorApplication.update += TickEditorDrainingSessions;
#endif
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void InitializeThread()
        {
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            _businessStarted = false;
        }
#if UNITY_EDITOR
        [InitializeOnLoadMethod]
        private static void InitializeEditorThread() => _mainThreadId = Thread.CurrentThread.ManagedThreadId;
#endif

        partial void StartEventSession();

        private ResourceSystem(ResourceConfiguration configuration, ResourceStartup startup)
        {
            Configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
            _startup = startup;
            StartEventSession();
            _update = UpdateManager.AddUpdateEvent(Tick);
        }

        internal static ResourceRequest<ResourceSystem> InitializeAsync(ResourceConfiguration configuration, ResourceStartup startup)
        {
            AssertThread();
            if (!SingletonSessionState.CanRunExecution)
                return Failure<ResourceSystem>(new ResourceException(ResourceError.SessionUnavailable, "Resource startup requires an active Play/Player session."));
            if (_authority != null && !ReferenceEquals(_authority._startup, startup))
                return Failure<ResourceSystem>(new ResourceException(ResourceError.ConfigurationConflict, "Another ResourceStartup owns this execution session."));
            if (_authority == null && ResourceContentUpdates.IsOfficialStartupClaimed)
                return Failure<ResourceSystem>(new ResourceException(ResourceError.ConfigurationConflict,
                    "The signed Catalog selection belongs to this process until it exits."));
            if (_authority == null)
                _authority = new ResourceSystem(configuration, startup);
            var system = _authority;
            if (system.IsAvailable)
                return Success(system);
            if (system.State != ResourceSystemState.Initializing)
                return Failure<ResourceSystem>(new ResourceException(ResourceError.Busy, "The resource service must finish closing before restart."));
            var request = new ResourceRequest<ResourceSystem>();
            system._starting.Add(request);
            request.Attach(() => system._starting.Remove(request), null);
            if (system._starting.Count == 1 && system._work.Count == 0)
                system.Run(system.InitializeOfficial(), system.FailInitialization);
            return request;
        }

        private IEnumerator InitializeOfficial()
        {
            if (State != ResourceSystemState.Initializing)
                throw new ResourceException(ResourceError.Canceled, "Startup was stopped before initialization began.");
            var manager = Addressables.ResourceManager;
#if UNITY_EDITOR
            if (EditorSettings.enterPlayModeOptionsEnabled &&
                (EditorSettings.enterPlayModeOptions & EnterPlayModeOptions.DisableDomainReload) != 0)
            {
                _editorDrainManager = manager;
            }
#endif
            AddressablesHandleOwner<IResourceLocator> pin = null;
            ResourceContentUpdates.Boot contentBoot = null;
            try
            {
                if (_startup.ContentUpdates == null)
                {
                    yield return PrepareCatalogUpdatePolicy(manager);
                }
                else
                {
                    _contentStartupCancellation = new CancellationTokenSource();
                    var preflight = _startup.ContentUpdates.BeginStartupAsync(_contentStartupCancellation.Token);
                    while (!preflight.IsCompleted)
                        yield return null;
                    contentBoot = preflight.GetAwaiter().GetResult();
                }
                if (State != ResourceSystemState.Initializing || !IsSessionActive)
                    throw new ResourceException(ResourceError.Canceled, "Startup was stopped before official initialization began.");
                contentBoot?.InstallRouting();
                var handle = Addressables.InitializeAsync(true);
                pin = AddressablesHandleOwner<IResourceLocator>.AcquireReference(manager, handle);
                while (!handle.IsDone)
                    yield return null;
                if (handle.Status != AsyncOperationStatus.Succeeded)
                    throw handle.OperationException ?? new InvalidOperationException("Addressables initialization failed.");
                if (State != ResourceSystemState.Initializing || _ended)
                    throw new ResourceException(ResourceError.Canceled, "Startup was stopped during initialization.");
                contentBoot?.ValidateOfficial(handle.Result);
                InitializeImageProvider();
                contentBoot?.Commit(_contentStartupCancellation.Token);
                State = ResourceSystemState.Ready;
            }
            finally
            {
#if UNITY_EDITOR
                ClearEditorCallbackStep();
#endif
                try
                {
                    DisposeOwner(pin);
                }
                finally
                {
                    try
                    {
                        if (contentBoot != null && !contentBoot.IsCommitted && _imageContext != null)
                            RetireImages();
                    }
                    finally
                    {
                        contentBoot?.Dispose();
                        _contentStartupCancellation?.Dispose();
                        _contentStartupCancellation = null;
                    }
                }
            }
            var waiters = _starting.ToArray();
            _starting.Clear();
            foreach (var request in waiters)
            {
                request.SetSuccess(this);
                request.NotifyCompletion();
            }
        }

        private void FailInitialization(Exception error)
        {
            if (State == ResourceSystemState.Initializing)
                State = ResourceSystemState.Failed;
            var waiters = _starting.ToArray();
            _starting.Clear();
            foreach (var request in waiters)
            {
                request.SetFailure(ResourceRequestStatus.Failed, Wrap(error));
                request.NotifyCompletion();
            }
        }

        /// <summary>创建明确的业务 Scope，不加载资源。</summary>
        public ResourceScope CreateScope(string ownerLabel)
        {
            RequireAvailable();
            if (string.IsNullOrWhiteSpace(ownerLabel))
                throw new ArgumentException("A business owner label is required.", nameof(ownerLabel));
            var scope = new ResourceScope(this, ownerLabel);
            _scopes.Add(scope);
            return scope;
        }

        /// <summary>以解析到唯一位置的 Addressables 键取得独立租约；取消只影响本次消费者。</summary>
        public ResourceRequest<AssetLease<T>> AcquireAsync<T>(string key, CancellationToken cancellation = default)
            where T : UnityEngine.Object => AcquireAssetAsync<T>(key, cancellation);

        /// <summary>按精确键取得独立租约。业务程序集无需引用 AssetReference 所属程序集。</summary>
        public ResourceRequest<AssetLease<T>> AcquireAssetAsync<T>(string key, CancellationToken cancellation = default)
            where T : UnityEngine.Object => AcquireAssetAsync<T>(key, cancellation, null, default);

        /// <summary>按项目地址取得独立租约，取消只影响本次消费者。</summary>
        public ResourceRequest<AssetLease<T>> AcquireAssetAsync<T>(ResourceAddress address,
            CancellationToken cancellation = default) where T : UnityEngine.Object =>
            AcquireAssetAsync<T>(address.ToKey(), cancellation);

        internal ResourceRequest<AssetLease<T>> AcquireAssetAsync<T>(string key, CancellationToken cancellation,
            ResourceScope scope, ResourceEventTrace trace) where T : UnityEngine.Object
        {
            CheckThread();
            if (scope == null)
            {
                trace = BeginEvent(ResourceEventSource.Acquire, key);
                trace = trace.WithLoad(trace.Id);
            }
            var request = new ResourceRequest<AssetLease<T>>(lease => lease.Dispose()) { EventTrace = trace };
            if (!IsAvailable)
                return Fail(request, AdmissionError());
            if (string.IsNullOrWhiteSpace(key))
                return Fail(request, new ResourceException(ResourceError.InvalidAddress, "An exact Addressables key is required."));
            Track(request, key, operation: nameof(AcquireAsync));
            _businessStarted = true;
            BindCancellation(request, cancellation);
            if (!request.IsDone)
            {
                scope?.BeginAssetWork();
                Run(AcquireRoutine(key, request, scope), error => Fail(request, scope == null ? error : ScopedAssetError(error)));
            }
            return request;
        }

        /// <summary>冻结官方 AssetReference 的 RuntimeKey，不占用其单一操作槽。</summary>
        public ResourceRequest<AssetLease<T>> AcquireAsync<T>(AssetReferenceT<T> reference, CancellationToken cancellation = default) where T : UnityEngine.Object =>
            AcquireAsync<T>(ReferenceKey(reference), cancellation);

        /// <summary>业务命名空间的一次投影；不挂载私有 Catalog。</summary>
        public ResourceRequest<AssetLease<T>> AcquireAsync<T>(ResourceAddress address)
            where T : UnityEngine.Object => AcquireAssetAsync<T>(address);

        private IEnumerator AcquireRoutine<T>(string key, ResourceRequest<AssetLease<T>> request,
            ResourceScope scope) where T : UnityEngine.Object
        {
            AddressablesHandleOwner<IList<IResourceLocation>> owner = null;
            try
            {
                if (request.IsDone)
                    yield break;
                _startup.ContentUpdates?.RequireFrozenRouting();
                var work = request.EventTrace.StartWork(ResourceEventPhase.Locate);
                var handle = Addressables.LoadResourceLocationsAsync(key, typeof(T));
                owner = AddressablesHandleOwner<IList<IResourceLocation>>.TakeOwnership(Addressables.ResourceManager, handle);
                owner.WorkTrace = work;
                while (!handle.IsDone && !request.IsDone)
                    yield return null;
                if (request.IsDone)
                    yield break;
                owner.ObserveWork(false);
                if (handle.Status != AsyncOperationStatus.Succeeded)
                    throw handle.OperationException ?? new InvalidOperationException("Location resolution failed: " + key);
                var locations = handle.Result;
                if (!HasOneDistinctLocation(locations))
                {
                    if (locations == null || locations.Count == 0)
                    {
                        var missing = new ResourceException(ResourceError.AddressNotFound, "An asset key must resolve to exactly one location: " + key);
                        if (scope != null)
                            throw new ScopedAssetContentFailure(missing);
                        request.MissingAssetLocationError = missing;
                        throw missing;
                    }
                    throw CreateAmbiguousAssetError(key, typeof(T), locations);
                }
                // 已选定位置后只保留位置本身。退出 Play 时官方会回收仍登记的定位句柄，
                // 而实际资源请求可能要到下一次编辑器更新才能排空。
                var location = locations[0];
                var completedLookup = owner;
                owner = null;
                DisposeOwner(completedLookup, request.DiagnosticIdentity, scope);
                if (!request.IsDone)
                {
                    yield return AcquireLocationRoutine(location, key, request, scope);
                }
            }
            finally
            {
                try
                {
                    DisposeOwner(owner, request.DiagnosticIdentity, scope, request.Status == ResourceRequestStatus.Canceled || request.Status == ResourceRequestStatus.Invalidated);
                }
                finally
                {
                    scope?.EndAssetWork();
                }
            }
        }

        private static ResourceException CreateAmbiguousAssetError(string key, Type requestedType, IList<IResourceLocation> locations)
        {
            const int MaxTypes = 8;
            const int MaxKeyLength = 160;
            var candidates = new Dictionary<Type, IResourceLocation>(MaxTypes);
            bool isTruncated = false;
            for (int i = 0; i < locations.Count; i++)
            {
                var location = locations[i];
                var type = location?.ResourceType;
                if (type == null)
                    continue;
                if (candidates.TryGetValue(type, out var first))
                {
                    // 同一个 location 可以重复；仅把不同引用视为该类型下的多个候选。
                    if (first != null && !ReferenceEquals(first, location))
                        candidates[type] = null;
                }
                else if (candidates.Count < MaxTypes)
                    candidates.Add(type, location);
                else
                {
                    isTruncated = true;
                    break;
                }
            }

            bool canNarrow = !isTruncated && candidates.Any(candidate => candidate.Value != null &&
                candidate.Key != requestedType && !candidate.Key.IsAbstract && requestedType.IsAssignableFrom(candidate.Key) &&
                !candidates.Keys.Any(other => other != candidate.Key && candidate.Key.IsAssignableFrom(other)));
            string guidance = canNarrow
                ? "Request a more specific query type that matches one location."
                : "Use a unique address, fix the key or Label, or use AcquireBatchAsync if multiple assets are intended.";
            string names = string.Join(", ", candidates.Keys.Select(type => type.FullName ?? type.Name)
                .Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal));
            if (isTruncated)
                names += ", ... (truncated)";
            string displayKey = key.Length <= MaxKeyLength ? key : key.Substring(0, MaxKeyLength) + "...";
            return new ResourceException(ResourceError.InvalidAddress,
                $"Asset key '{displayKey}' does not resolve to exactly one location for requested type '{requestedType.FullName ?? requestedType.Name}'. " +
                $"Candidate types: {(names.Length == 0 ? "<unknown>" : names)}. {guidance}");
        }

        internal static bool HasOneDistinctLocation(IList<IResourceLocation> locations)
        {
            if (locations == null || locations.Count == 0 || locations[0] == null)
            {
                return false;
            }
            // Packed catalogs can repeat the same location when an entry uses a key as both address and label.
            for (var index = 1; index < locations.Count; index++)
            {
                if (!ReferenceEquals(locations[0], locations[index]))
                {
                    return false;
                }
            }
            return true;
        }

        private IEnumerator AcquireLocationRoutine<T>(IResourceLocation location, string key, ResourceRequest<AssetLease<T>> request,
            ResourceScope scope = null) where T : UnityEngine.Object
        {
            var manager = Addressables.ResourceManager;
            // Official typed ProvideResource can turn an unmatched provider into a failed operation with a null provider.
            if (scope != null && manager.GetResourceProvider(typeof(T), location) == null)
                throw new UnknownResourceProviderException(location);
            var work = request.EventTrace.StartWork(ResourceEventPhase.Provide);
            var handle = manager.ProvideResource<T>(location);
            var owner = AddressablesHandleOwner<T>.TakeOwnership(manager, handle);
            owner.WorkTrace = work;
            try
            {
                request.SetProgressReader(() => handle.IsValid() ? handle.PercentComplete : 0);
                while (!handle.IsDone && !request.IsDone)
                    yield return null;
                if (request.IsDone)
                    yield break;
                owner.ObserveWork(false);
                RequireAvailable();
                if (handle.Status != AsyncOperationStatus.Succeeded)
                    throw AssetProviderError(scope, location, handle.OperationException, key);
                if (!handle.Result)
                    throw new ResourceException(ResourceError.LoadFailed, "The loaded Unity object is missing: " + key);
                var lease = new AssetLease<T>(this, key, owner, location);
                owner = null;
                request.SetSuccess(lease);
                request.NotifyCompletion();
            }
            finally
            {
                DisposeOwner(owner, request.DiagnosticIdentity, scope, request.Status == ResourceRequestStatus.Canceled || request.Status == ResourceRequestStatus.Invalidated);
            }
        }

        private static Exception AssetProviderError(ResourceScope scope, IResourceLocation location, Exception cause, string key)
        {
            if (scope == null || cause == null || !IsProviderContentFailure(cause))
                return cause ?? new InvalidOperationException("Asset loading failed: " + key);
            var provider = new ProviderException(cause.Message, location, cause);
            var original = cause as ResourceException;
            return new ScopedAssetContentFailure(new ResourceException(original?.Kind ?? ResourceError.LoadFailed,
                cause.Message, provider, original?.Address, original?.SourceId));
        }

        private static bool IsProviderContentFailure(Exception error)
        {
            if (error is OperationCanceledException or UnknownResourceProviderException ||
                error is ResourceException resource &&
                resource.Kind is not (ResourceError.AddressNotFound or ResourceError.TypeMismatch or ResourceError.LoadFailed))
                return false;
            // Addressables reports dependency failures as inner causes. Keep the official chain intact.
            if (error is AggregateException aggregate)
                return aggregate.InnerExceptions.Count != 0 && aggregate.InnerExceptions.All(IsProviderContentFailure);
            return error.InnerException == null || IsProviderContentFailure(error.InnerException);
        }

        private static ResourceException ScopedAssetError(Exception error)
        {
            if (error is ScopedAssetContentFailure content)
                return content.Error;
            var failure = Wrap(error);
            if (failure.InnerException is ProviderException ||
                (failure.Kind == ResourceError.AddressNotFound && failure.InnerException == null))
                return new ResourceException(failure.Kind, failure.Message, failure, failure.Address, failure.SourceId);
            return failure;
        }

        // This never leaves the load routine. It survives unwinding the handles before notifying the request.
        private sealed class ScopedAssetContentFailure : Exception
        {
            internal ResourceException Error
            {
                get;
            }
            internal ScopedAssetContentFailure(ResourceException error) : base(error.Message, error) => Error = error;
        }

        /// <summary>只增持项目地址对应的就绪资产，成功后调用方负责归还独立租约。</summary>
        public bool TryAcquireLoaded<T>(ResourceAddress address, out AssetLease<T> lease)
            where T : UnityEngine.Object => TryAcquireLoaded(address.ToKey(), out lease);

        /// <summary>只从 YL 已持有的就绪引用增持；不会阻塞、加载或查询官方私有缓存。</summary>
        public bool TryAcquireLoaded<T>(string key, out AssetLease<T> lease) where T : UnityEngine.Object
        {
            RequireAvailable();
            if (!_readyIndex.TryGetValue((key, typeof(T)), out var candidates))
            {
                lease = null;
                return false;
            }
            foreach (var candidate in candidates.Cast<AssetLease<T>>())
            {
                if (candidate.Key != key || !candidate.IsValid)
                    continue;
                lease = candidate.Retain();
                return true;
            }
            lease = null;
            return false;
        }

        internal static string ReferenceKey(AssetReference reference)
        {
            if (reference == null || !reference.RuntimeKeyIsValid())
                throw new ArgumentException("A valid AssetReference is required.");
            return reference.RuntimeKey as string ?? throw new ArgumentException("The AssetReference runtime key is not supported.");
        }

        internal void BindCancellation<T>(ResourceRequest<T> request, CancellationToken token)
        {
            request.Cancellation = token;
            if (token.IsCancellationRequested)
            {
                request.Cancel();
                return;
            }
            if (!token.CanBeCanceled)
                return;
            var registration = token.Register(() => Post(() =>
            {
                if (!request.IsDone)
                {
                    request.Cancel();
                }
            }));
            request.Terminal += registration.Dispose;
        }

        internal ResourceRequest<T> Track<T>(ResourceRequest<T> request, string key = null, string owner = null, [CallerMemberName] string operation = null)
        {
            CheckThread();
            if (State != ResourceSystemState.Ready || !IsSessionActive)
                return request;
            if (!_requests.Add(request))
                return request;
            request.DiagnosticId = ++_nextRequestId;
#if UNITY_EDITOR
            request.EventTrace.DiagnosticId = request.DiagnosticId;
#endif
            request.DiagnosticIdentity = (operation, key, owner);
            request.OwnershipEnded += () => _requests.Remove(request);
            return request;
        }

        internal void RegisterLease(IResourceLease lease, string key = null, string ownerLabel = null)
        {
            CheckThread();
            if (!_leases.Add(lease))
                return;
            _leaseInfo.Add(lease, (++_nextLeaseId, key, ownerLabel));
            if (lease is IResourceAssetLease asset)
            {
                var indexKey = (asset.Key, asset.AssetType);
                if (!_readyIndex.TryGetValue(indexKey, out var values))
                    _readyIndex.Add(indexKey, values = new HashSet<IResourceLease>());
                values.Add(lease);
            }
        }
        internal void UnregisterLease(IResourceLease lease)
        {
            CheckThread();
            _leases.Remove(lease);
            _internalLeases.Remove(lease);
            _leaseInfo.Remove(lease);
            lease.Scope?.ForgetLease(lease);
            if (lease is IResourceAssetLease asset && _readyIndex.TryGetValue((asset.Key, asset.AssetType), out var values))
            {
                values.Remove(lease);
                if (values.Count == 0)
                    _readyIndex.Remove((asset.Key, asset.AssetType));
            }
        }
        internal void MakeInternal(IResourceLease lease)
        {
            CheckThread();
            _internalLeases.Add(lease);
        }
        internal void MakeExternal(IResourceLease lease)
        {
            CheckThread();
            _internalLeases.Remove(lease);
        }
        internal void ScopeSettled(ResourceScope scope) => _scopes.Remove(scope);
        internal void Post(Action action) => _posted.Enqueue(action);

        internal IDisposable AddTick(Action action)
        {
            CheckThread();
            _ticks.Add(action);
            return new TickRegistration(this, action);
        }

        internal void Run(IEnumerator routine, Action<Exception> failed = null)
        {
            CheckThread();
            _work.Add(new Job(routine, failed));
        }

        internal bool TryCloseSynchronousLease(ISynchronousResourceLease lease, out ResourceRequest<bool> close)
        {
            if (_synchronousClosesThisTick >= SynchronousClosesPerTick || _synchronousCloseTicks >= _synchronousCloseBudgetTicks)
            {
                close = null;
                return false;
            }

            // Book the slot before invoking a release, which can reenter user code.
            _synchronousClosesThisTick++;
            var started = ReadSynchronousCloseTimestamp();
            try
            {
                close = lease.CloseAsync();
                return true;
            }
            finally
            {
                _synchronousCloseTicks += ReadSynchronousCloseTimestamp() - started;
            }
        }

        private long ReadSynchronousCloseTimestamp()
        {
#if UNITY_EDITOR
            if (SynchronousCloseTimestamp != null)
                return SynchronousCloseTimestamp();
#endif
            return Stopwatch.GetTimestamp();
        }

        private void Tick()
        {
            if (!IsSessionActive && !_ended)
                Invalidate();
            AdvanceCleanup();
            CheckStop();
#if !UNITY_EDITOR
            TickDrainingSessions();
#endif
        }

        private void AdvanceCleanup()
        {
            _synchronousClosesThisTick = 0;
            _synchronousCloseTicks = 0;
            int count = _posted.Count;
            while (count-- > 0 && _posted.TryDequeue(out var action))
                InvokeCleanup(action);
            foreach (var job in _work.ToArray())
            {
                try
                {
                    if (job.MoveNext())
                        continue;
                }
                catch (Exception error)
                {
                    if (job.Failed != null)
                    {
                        job.Failed(error);
                    }
                    else
                    {
                        RecordCleanupError(error);
                    }
                }
                finally
                {
                    if (job.Finished)
                    {
                        _work.Remove(job);
                    }
                }
            }
            foreach (var tick in _ticks.ToArray())
                InvokeCleanup(tick);
            _drains.RemoveAll(drain => !drain.Pending());
        }

        private void InvokeCleanup(Action action)
        {
            try
            {
                action();
            }
            catch (Exception error)
            {
                RecordCleanupError(error);
            }
        }

        private void RecordCleanupError(Exception error)
        {
            _cleanupErrors.Add(error);
            Debug.LogException(error);
        }

        private void DisposeOwner<T>(AddressablesHandleOwner<T> owner,
            (string Operation, string Key, string Owner) identity = default, ResourceScope scope = null, bool late = false)
        {
            if (owner == null)
                return;
            owner.SetLate(late);
            try
            {
                owner.Dispose();
            }
            catch (Exception error)
            {
                // 请求可能已失效，不能依赖其失败回调替服务保留释放错误。
                RecordCleanupError(error);
                if (scope == null)
                    throw;
                scope.RecordAssetCleanupError(error);
                return;
            }
            if (!owner.IsDraining)
                return;
            owner.DrainReleaseFailed = error =>
            {
                scope?.RecordAssetCleanupError(error);
                RecordCleanupError(error);
            };
            // Resolve/provide 工作退出前，把尚未归还的同一份引用计入来源 Scope 的排空。
            scope?.BeginAssetWork();
            _drains.Add((() =>
            {
                if (owner.IsDraining)
                    return true;
                scope?.EndAssetWork();
                return false;
            }, new ResourceDrainDiagnostics(identity.Operation ?? "Initialize", identity.Key, scope?.OwnerLabel ?? identity.Owner)));
        }

        internal ResourceRequest<bool> ShutdownAsync(ResourceStartup startup)
        {
            CheckThread();
            if (!ReferenceEquals(_startup, startup))
                return Failure<bool>(new ResourceException(ResourceError.ConfigurationConflict, "Only the startup owner may stop this service."));
            if (State == ResourceSystemState.Closed)
                return Success(true);
            if (!IsSessionActive)
                return Failure<bool>(new ResourceException(ResourceError.SessionUnavailable, "The resource session ended."));
            var request = new ResourceRequest<bool>();
            _stopping.Add(request);
            if (State != ResourceSystemState.ShuttingDown)
            {
                State = ResourceSystemState.ShuttingDown;
                _contentStartupCancellation?.Cancel();
                FreezeRequests();
            }
            CheckStop();
            return request;
        }

        private void CheckStop()
        {
            if (_checkingStop || _freezingRequests || State != ResourceSystemState.ShuttingDown || _stopping.Count == 0)
                return;
            _checkingStop = true;
            try
            {
                var external = _leases.Where(lease => !lease.IsSettled && lease.Scope == null && !_internalLeases.Contains(lease)).ToArray();
                if (external.Length != 0)
                {
                    var blockers = external.Select(lease => _leaseInfo[lease]).OrderBy(info => info.Id)
                        .Select(info => $"#{info.Id} key='{info.Key ?? "(unknown)"}' owner='{info.Owner ?? "(unlabeled)"}'");
                    CompleteStops(new ResourceException(ResourceError.Busy,
                        $"{external.Length} independent resource leases still belong to their callers: {string.Join("; ", blockers)}."));
                    return;
                }
                if (!_closingScopes)
                {
                    _closingScopes = true;
                    _stopOwnsSceneCleanup = true;
                    RetrySceneCleanup();
                    foreach (var scope in _scopes.ToArray())
                        scope.Dispose();
                    RetireInstanceCaches();
                    RetireImages();
                }
                var failure = _scopes.Select(scope => scope.CloseError).FirstOrDefault(error => error != null) ?? SceneCleanupError;
                if (failure != null)
                {
                    _closingScopes = false;
                    CompleteStops(failure);
                    return;
                }
                if (_leases.Count != 0 || _work.Count != 0 || _drains.Count != 0 || HasInstanceWork || HasImageWork)
                    return;
                if (_cleanupErrors.Count != 0)
                {
                    CompleteStops(new AggregateException("Resource cleanup failed.", _cleanupErrors));
                    return;
                }
                State = ResourceSystemState.Closed;
                _ended = true;
                UnbindCoreResourceProvider();
                _update?.Unregister();
                _update = null;
                if (ReferenceEquals(_authority, this))
                    _authority = null;
                _startup.OnServiceStopped(this);
                CompleteStops(null);
            }
            finally
            {
                _checkingStop = false;
            }
        }

        private void CompleteStops(Exception error)
        {
            foreach (var request in SetStopResults(error))
                request.NotifyCompletion();
        }

        private ResourceRequest<bool>[] SetStopResults(Exception error, ResourceRequestStatus status = ResourceRequestStatus.Failed)
        {
            var requests = _stopping.ToArray();
            _stopping.Clear();
            var cause = error == null ? null : Wrap(error);
            foreach (var request in requests)
            {
                if (cause == null)
                    request.SetSuccess(true);
                else
                    request.SetFailure(status, cause);
            }
            return requests;
        }

        private void FreezeRequests()
        {
            if (_freezingRequests)
                return;
            _freezingRequests = true;
            try
            {
                // The retired initialization job keeps its official reference until it can drain.
                var requests = State == ResourceSystemState.Invalidated
                    ? _requests.Concat(_starting).ToArray()
                    : _requests.ToArray();
                foreach (var request in requests)
                    request.PrepareInvalidation();
                foreach (var request in requests)
                    InvokeCleanup(request.ReleaseInvalidatedResult);
                foreach (var request in requests)
                    request.NotifyInvalidation();
            }
            finally
            {
                _freezingRequests = false;
            }
        }

        private void Invalidate()
        {
            if (_ended)
                return;
            _ended = true;
            State = ResourceSystemState.Invalidated;
            _contentStartupCancellation?.Cancel();
            var stopping = SetStopResults(new ResourceException(ResourceError.SessionUnavailable, "The resource session ended."),
                ResourceRequestStatus.Invalidated);
            FreezeRequests();
            foreach (var scope in _scopes.ToArray())
                scope.Dispose();
            foreach (var lease in _leases.ToArray())
                if (!IsInstancePin(lease))
                    InvokeCleanup(lease.Dispose);
            RetireInstanceCaches();
            RetireImages();
            UnbindCoreResourceProvider();
            _update?.Unregister();
            _update = null;
            if (!_drainingSessions.Contains(this))
            {
                _drainingSessions.Add(this);
            }
            if (ReferenceEquals(_authority, this))
                _authority = null;
            foreach (var request in stopping)
                request.NotifyCompletion();
        }

        private static void ResetSession()
        {
            EndSession();
            _businessStarted = false;
        }
        private static void EndSession()
        {
            _authority?.Invalidate();
        }
        private void AdvanceDrainingSession()
        {
            AdvanceCleanup();
            if (_leases.Count == 0 && _work.Count == 0 && _drains.Count == 0 && !HasInstanceWork && !HasImageWork)
            {
                _drainingSessions.Remove(this);
                _startup.OnServiceStopped(this);
            }
        }

#if UNITY_EDITOR
        private static void TickEditorDrainingSessions()
        {
            if (_drainingSessions.Count == 0 || _isEditorPlayTransition || _isTickingEditorDrains)
            {
                return;
            }

            _isTickingEditorDrains = true;
            HashSet<ResourceManager> steppedManagers = null;
            try
            {
                foreach (var system in _drainingSessions.ToArray())
                {
                    var manager = system._editorDrainManager;
                    if (manager != null && (steppedManagers ??= new HashSet<ResourceManager>()).Add(manager))
                    {
                        system.StepRetiredCallbacks(manager);
                    }

                    system.AdvanceDrainingSession();
                }
            }
            finally
            {
                _isTickingEditorDrains = false;
            }
        }

        private void StepRetiredCallbacks(ResourceManager manager)
        {
            try
            {
                if (!_editorCallbackStep.IsValid())
                {
                    _editorCallbackStep = manager.CreateCompletedOperation(true, null);
                }
                if (!_editorCallbackStep.IsDone)
                {
                    throw new InvalidOperationException("The retired Addressables callback step must already be complete.");
                }
                // 旧回调宿主已销毁。对已完成的独立句柄只推进一次原 Manager，不等待初始化或 IO。
                _editorCallbackStep.WaitForCompletion();
            }
            catch (Exception error)
            {
                // Manager 的回调可能来自其他所有者，不把其异常归为本方归还失败，也不递归重试。
                Debug.LogException(error);
                ClearEditorCallbackStep();
            }
        }

        private void ClearEditorCallbackStep()
        {
            var manager = _editorDrainManager;
            _editorDrainManager = null;
            var step = _editorCallbackStep;
            _editorCallbackStep = default;
            if (step.IsValid())
            {
                InvokeCleanup(() => manager.Release(step));
            }
        }
#else
        private static void TickDrainingSessions()
        {
            if (_drainingSessions.Count == 0)
            {
                return;
            }

            foreach (var system in _drainingSessions.ToArray())
            {
                system.AdvanceDrainingSession();
            }
        }
#endif

        internal void RequireAvailable()
        {
            CheckThread();
            if (!IsAvailable)
                throw AdmissionError();
            _startup.ContentUpdates?.RequireFrozenRouting();
        }

        private ResourceException AdmissionError() => _catalogApplyInFlight && IsSessionActive && State == ResourceSystemState.Ready
            ? new ResourceException(ResourceError.Busy, "The official startup catalog update has not settled.")
            : new ResourceException(ResourceError.SessionUnavailable, "ResourceSystem is not accepting new work.");

        internal void CheckThread() => AssertThread();
        internal static ResourceSystem GetOwnedSystem(ResourceStartup startup) => _authority != null && ReferenceEquals(_authority._startup, startup) ? _authority : null;
        internal static void CheckStartupThread() => AssertThread();
        private static void AssertThread()
        {
            if (_mainThreadId == 0 || Thread.CurrentThread.ManagedThreadId != _mainThreadId)
                throw new InvalidOperationException("Resource operations require the Unity main thread.");
        }

        internal static ResourceException Wrap(Exception error) => error as ResourceException ??
            new ResourceException(ResourceError.LoadFailed, error.Message, error);
        internal static ResourceRequest<T> Success<T>(T value)
        {
            var request = new ResourceRequest<T>();
            request.SetSuccess(value);
            return request;
        }
        internal static ResourceRequest<T> Failure<T>(Exception error) => Fail(new ResourceRequest<T>(), error);
        internal static ResourceRequest<T> Fail<T>(ResourceRequest<T> request, Exception error)
        {
            if (!request.IsDone)
            {
                request.SetFailure(ResourceRequestStatus.Failed, Wrap(error));
                request.NotifyCompletion();
            }
            return request;
        }

        private sealed class TickRegistration : IDisposable
        {
            private ResourceSystem _system;
            private readonly Action _callback;
            internal TickRegistration(ResourceSystem system, Action callback)
            {
                _system = system;
                _callback = callback;
            }
            public void Dispose()
            {
                _system?.CheckThread();
                _system?._ticks.Remove(_callback);
                _system = null;
            }
        }

        private sealed class Job : IDisposable
        {
            private readonly Stack<IEnumerator> _stack = new();
            private object _waiting;
            internal readonly Action<Exception> Failed;
            internal bool Finished
            {
                get; private set;
            }
            internal Job(IEnumerator routine, Action<Exception> failed)
            {
                _stack.Push(routine);
                Failed = failed;
            }
            internal bool MoveNext()
            {
                try
                {
                    if (_waiting is CustomYieldInstruction custom && custom.keepWaiting)
                        return true;
                    if (_waiting is AsyncOperation native && !native.isDone)
                        return true;
                    _waiting = null;
                    while (_stack.Count != 0)
                    {
                        var current = _stack.Peek();
                        if (!current.MoveNext())
                        {
                            (current as IDisposable)?.Dispose();
                            _stack.Pop();
                            continue;
                        }
                        if (current.Current is IEnumerator nested && current.Current is not CustomYieldInstruction)
                        {
                            _stack.Push(nested);
                            continue;
                        }
                        _waiting = current.Current;
                        return true;
                    }
                    Finished = true;
                    return false;
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }
            public void Dispose()
            {
                Finished = true;
                while (_stack.Count != 0)
                    (_stack.Pop() as IDisposable)?.Dispose();
            }
        }
    }
}
