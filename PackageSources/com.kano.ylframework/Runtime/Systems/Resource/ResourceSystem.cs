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
    /// <summary>描述当前 YL 资源会话的阶段。结束会话不会重置共享的 Addressables。</summary>
    public enum ResourceSystemState
    {
        /// <summary>正在准备内容和初始化 Addressables，暂不接收业务请求。</summary>
        Initializing,
        /// <summary>初始化已完成。应用目录更新期间仍为此状态，接收请求前应检查 <see cref="ResourceSystem.IsAvailable"/>。</summary>
        Ready,
        /// <summary>停止接收新请求，仍可归还已有租约。</summary>
        ShuttingDown,
        /// <summary>本服务的工作和清理均已结束，关联的服务绑定已解除。</summary>
        Closed,
        /// <summary>初始化失败，仍需由启动所有者收尾。</summary>
        Failed,
        /// <summary>执行会话已结束，只继续处理原会话尚未完成的清理。</summary>
        Invalidated
    }

    /// <summary>通过 Addressables 为业务提供作用域借用和独立租约，由应用通过 <see cref="ResourceStartup"/> 启停。</summary>
    /// <remarks>
    /// 在 Unity 主线程调用并领取结果。一般业务用 <see cref="CreateScope"/> 统一管理使用期。
    /// 独立租约由领取方归还，也可转交给作用域。停止时仍有独立租约会报告 Busy，归还后需用原启动者重试。
    /// <para>请求只领取一次。await 时失败抛出 <see cref="ResourceException"/>，取消抛出 <see cref="OperationCanceledException"/>。
    /// 取消本次等待不会强制中止 Addressables 的共享工作。</para>
    /// </remarks>
    public sealed partial class ResourceSystem
    {
        private const int SynchronousClosesPerTick = 32;
        private static readonly long _synchronousCloseBudgetTicks = Math.Max(1, Stopwatch.Frequency / 1000);
        private static ResourceSystem _authority;
        private static int _mainThreadId;
        private static bool _hasStartedBusiness;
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
        private bool _hasEnded;
        private bool _isClosingScopes;
        private bool _isCheckingStop;
        private bool _isFreezingRequests;
        private bool _shutdownRequestsFrozen;
        private CancellationTokenSource _contentStartupCancellation;
        private int _synchronousClosesThisTick;
        private long _synchronousCloseTicks;

        /// <summary>借用处于 Ready 或 ShuttingDown 的服务，其他阶段返回 null。读取不会触发初始化。</summary>
        public static ResourceSystem Current => _authority != null &&
            (_authority.State == ResourceSystemState.Ready || _authority.State == ResourceSystemState.ShuttingDown) ? _authority : null;
        /// <summary>当前所处的启动、运行或关闭阶段。能否接收新请求请查 IsAvailable。</summary>
        public ResourceSystemState State { get; private set; } = ResourceSystemState.Initializing;
        /// <summary>启动时选定的图片、诊断和目录更新策略。</summary>
        public ResourceConfiguration Configuration
        {
            get;
        }
        /// <summary>执行会话有效、初始化成功且未在应用目录更新或停止时为 true。</summary>
        public bool IsAvailable => IsSessionActive && State == ResourceSystemState.Ready &&
            !_isCatalogApplyInFlight;
        /// <summary>服务是否仍属于有效的执行会话。正在停止时也可能为 true。</summary>
        public bool IsSessionActive => !_hasEnded && SingletonSessionState.CanRunExecution &&
            ReferenceEquals(_executionSession, SingletonSessionState.ExecutionSession);
        internal int ActiveLeaseCount => _leases.Count;
#if UNITY_EDITOR
        internal Func<long> SynchronousCloseTimestamp { get; set; }
#endif
#if YL_RESOURCE_ADDRESSABLES_ACCEPTANCE
        internal long SynchronousCloseTicks => _synchronousCloseTicks;
#endif
        internal bool StartupUpdateWindowOpen => IsAvailable && !_hasStartedBusiness;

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
            _hasStartedBusiness = false;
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
            {
                return Failure<ResourceSystem>(new ResourceException(ResourceError.SessionUnavailable, "Resource startup requires an active Play/Player session."));
            }
            if (_authority != null && !ReferenceEquals(_authority._startup, startup))
            {
                return Failure<ResourceSystem>(new ResourceException(ResourceError.ConfigurationConflict, "Another ResourceStartup owns this execution session."));
            }
            if (_authority == null && ResourceContentUpdates.IsOfficialStartupClaimed)
            {
                return Failure<ResourceSystem>(new ResourceException(ResourceError.ConfigurationConflict,
                    "The signed Catalog selection belongs to this process until it exits."));
            }
            if (_authority == null)
            {
                _authority = new ResourceSystem(configuration, startup);
            }
            var system = _authority;
            if (system.IsAvailable)
            {
                return Success(system);
            }
            if (system.State != ResourceSystemState.Initializing)
            {
                return Failure<ResourceSystem>(new ResourceException(ResourceError.Busy, "The resource service must finish closing before restart."));
            }
            var request = new ResourceRequest<ResourceSystem>();
            system._starting.Add(request);
            request.Attach(() => system._starting.Remove(request), null);
            if (system._starting.Count == 1 && system._work.Count == 0)
            {
                system.Run(system.InitializeOfficial(), system.FailInitialization);
            }
            return request;
        }

        private IEnumerator InitializeOfficial()
        {
            if (State != ResourceSystemState.Initializing)
            {
                throw new ResourceException(ResourceError.Canceled, "Startup was stopped before initialization began.");
            }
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
                    {
                        yield return null;
                    }
                    contentBoot = preflight.GetAwaiter().GetResult();
                }
                if (State != ResourceSystemState.Initializing || !IsSessionActive)
                {
                    throw new ResourceException(ResourceError.Canceled, "Startup was stopped before official initialization began.");
                }
                // 签名内容要在首次初始化前固定路由。等官方返回实际目录并校验通过后，才提交版本并开放业务。
                contentBoot?.InstallRouting();
                var handle = Addressables.InitializeAsync(true);
                pin = AddressablesHandleOwner<IResourceLocator>.AcquireReference(manager, handle);
                while (!handle.IsDone)
                {
                    yield return null;
                }
                if (handle.Status != AsyncOperationStatus.Succeeded)
                {
                    throw handle.OperationException ?? new InvalidOperationException("Addressables initialization failed.");
                }
                if (State != ResourceSystemState.Initializing || _hasEnded)
                {
                    throw new ResourceException(ResourceError.Canceled, "Startup was stopped during initialization.");
                }
                if (_startup.StartupCatalogId != null)
                {
                    // 等官方初始化的完成通知和自动释放结束，再发起目录操作。此时尚未开放业务入口。
                    yield return null;
                    yield return PrepareSelectedCatalog(_startup.StartupCatalogId);
                    if (State != ResourceSystemState.Initializing || !IsSessionActive)
                    {
                        throw new ResourceException(ResourceError.Canceled, "Startup was stopped during catalog preparation.");
                    }
                }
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
                        {
                            RetireImages();
                        }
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
            {
                State = ResourceSystemState.Failed;
            }
            var waiters = _starting.ToArray();
            _starting.Clear();
            foreach (var request in waiters)
            {
                request.SetFailure(ResourceRequestStatus.Failed, Wrap(error));
                request.NotifyCompletion();
            }
        }

        /// <summary>创建明确的业务 Scope，不加载资源。</summary>
        /// <param name="ownerLabel">用于诊断的非空业务名称，可重复。</param>
        /// <returns>新的作用域。创建者在业务结束时负责关闭。</returns>
        /// <exception cref="ArgumentException">名称为 null、空串或纯空白。</exception>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
        /// <exception cref="ResourceException">当前会话无法接受新请求。</exception>
        public ResourceScope CreateScope(string ownerLabel)
        {
            RequireAvailable();
            if (string.IsNullOrWhiteSpace(ownerLabel))
            {
                throw new ArgumentException("A business owner label is required.", nameof(ownerLabel));
            }
            var scope = new ResourceScope(this, ownerLabel);
            _scopes.Add(scope);
            return scope;
        }

        /// <summary>按精确键取得独立租约。业务程序集无需引用 AssetReference 所属程序集。</summary>
        /// <typeparam name="T">用于筛选位置的 Unity 资产类型。</typeparam>
        /// <param name="key">区分大小写的精确键。空白键、没有匹配项或匹配到多个不同位置时请求失败。</param>
        /// <param name="cancellation">取消本次等待，默认不主动取消。</param>
        /// <returns>会话不可用时返回失败请求。成功领取后须独立归还租约。</returns>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
        public ResourceRequest<AssetLease<T>> AcquireAssetAsync<T>(string key, CancellationToken cancellation = default)
            where T : UnityEngine.Object => AcquireAssetAsync<T>(key, cancellation, null, default);

        /// <summary>按项目地址取得独立租约。取消只影响本次等待。</summary>
        /// <typeparam name="T">在该地址下唯一匹配的 Unity 资产类型。</typeparam>
        /// <param name="address">按原始大小写转换为精确键的项目地址。</param>
        /// <param name="cancellation">取消本次等待，默认不主动取消。</param>
        /// <returns>成功时交付独立租约。会话不可用或无法唯一定位时请求失败。</returns>
        /// <exception cref="ResourceException">地址未初始化。</exception>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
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
            {
                return Fail(request, AdmissionError());
            }
            if (string.IsNullOrWhiteSpace(key))
            {
                return Fail(request, new ResourceException(ResourceError.InvalidAddress, "An exact Addressables key is required."));
            }
            Track(request, key, operation: nameof(AcquireAssetAsync));
            _hasStartedBusiness = true;
            BindCancellation(request, cancellation);
            if (!request.IsDone)
            {
                scope?.BeginAssetWork();
                Run(AcquireRoutine(key, request, scope), error => Fail(request, error));
            }
            return request;
        }

        /// <summary>冻结官方 AssetReference 的 RuntimeKey，不占用其单一操作槽。</summary>
        /// <typeparam name="T">引用所指的 Unity 资产类型。</typeparam>
        /// <param name="reference">带有效字符串运行时键的资产引用，调用时读取该键。</param>
        /// <param name="cancellation">取消本次等待，默认不主动取消。</param>
        /// <returns>成功时交付独立租约。会话不可用或无法唯一定位时请求失败。</returns>
        /// <exception cref="ArgumentException">引用为空、运行时键无效或不是字符串。</exception>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
        public ResourceRequest<AssetLease<T>> AcquireAssetByReferenceAsync<T>(AssetReferenceT<T> reference,
            CancellationToken cancellation = default) where T : UnityEngine.Object =>
            AcquireAssetAsync<T>(ReferenceKey(reference), cancellation);

        private IEnumerator AcquireRoutine<T>(string key, ResourceRequest<AssetLease<T>> request,
            ResourceScope scope) where T : UnityEngine.Object
        {
            AddressablesHandleOwner<IList<IResourceLocation>> owner = null;
            try
            {
                if (request.IsDone)
                {
                    yield break;
                }
                _startup.ContentUpdates?.RequireFrozenRouting();
                var work = request.EventTrace.StartWork(ResourceEventPhase.Locate);
                var handle = Addressables.LoadResourceLocationsAsync(key, typeof(T));
                owner = AddressablesHandleOwner<IList<IResourceLocation>>.TakeOwnership(Addressables.ResourceManager, handle);
                owner.WorkTrace = work;
                while (!handle.IsDone && !request.IsDone)
                {
                    yield return null;
                }
                if (request.IsDone)
                {
                    yield break;
                }
                owner.ObserveWork(late: false);
                if (handle.Status != AsyncOperationStatus.Succeeded)
                {
                    throw handle.OperationException ?? new InvalidOperationException("Location resolution failed: " + key);
                }
                var locations = handle.Result;
                if (!HasOneDistinctLocation(locations))
                {
                    if (locations == null || locations.Count == 0)
                    {
                        var missing = new ResourceException(ResourceError.AddressNotFound, "An asset key must resolve to exactly one location: " + key);
                        request.MarkAssetContentFailure(missing, missingLocation: true);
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
                    DisposeOwner(owner, request.DiagnosticIdentity, scope,
                        late: request.Status == ResourceRequestStatus.Canceled ||
                            request.Status == ResourceRequestStatus.Invalidated);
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
                {
                    continue;
                }
                if (candidates.TryGetValue(type, out var first))
                {
                    // 同一个 location 可以重复；仅把不同引用视为该类型下的多个候选。
                    if (first != null && !ReferenceEquals(first, location))
                    {
                        candidates[type] = null;
                    }
                }
                else if (candidates.Count < MaxTypes)
                {
                    candidates.Add(type, location);
                }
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
            {
                names += ", ... (truncated)";
            }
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
            // Packed 目录中，地址和标签同名时可能多次返回同一个位置。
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
            // 提交前先区分缺少 Provider 和普通内容失败，避免可选资源把配置错误当成可降级的加载失败。
            if (scope != null && manager.GetResourceProvider(typeof(T), location) == null)
            {
                throw new UnknownResourceProviderException(location);
            }
            var work = request.EventTrace.StartWork(ResourceEventPhase.Provide);
            var handle = manager.ProvideResource<T>(location);
            var owner = AddressablesHandleOwner<T>.TakeOwnership(manager, handle);
            owner.WorkTrace = work;
            try
            {
                request.SetProgressReader(() => handle.IsValid() ? handle.PercentComplete : 0);
                while (!handle.IsDone && !request.IsDone)
                {
                    yield return null;
                }
                if (request.IsDone)
                {
                    yield break;
                }
                owner.ObserveWork(late: false);
                RequireAvailable();
                if (handle.Status != AsyncOperationStatus.Succeeded)
                {
                    var cause = handle.OperationException;
                    if (cause == null)
                    {
                        throw new InvalidOperationException("Asset loading failed: " + key);
                    }
                    var error = Wrap(cause);
                    if (IsProviderContentFailure(cause))
                    {
                        request.MarkAssetContentFailure(error, missingLocation: false);
                    }
                    throw error;
                }
                if (!handle.Result)
                {
                    throw new ResourceException(ResourceError.LoadFailed, "The loaded Unity object is missing: " + key);
                }
                var lease = new AssetLease<T>(this, key, owner, location);
                owner = null;
                request.SetSuccess(lease);
                request.NotifyCompletion();
            }
            finally
            {
                DisposeOwner(owner, request.DiagnosticIdentity, scope,
                    late: request.Status == ResourceRequestStatus.Canceled ||
                        request.Status == ResourceRequestStatus.Invalidated);
            }
        }

        private static bool IsProviderContentFailure(Exception error)
        {
            if (error is OperationCanceledException or UnknownResourceProviderException ||
                error is ResourceException resource &&
                resource.Kind is not (ResourceError.AddressNotFound or ResourceError.TypeMismatch or ResourceError.LoadFailed))
            {
                return false;
            }
            // 官方依赖失败可以包含多个原因。有任何不可降级的错误时保留整个失败。
            if (error is AggregateException aggregate)
            {
                return aggregate.InnerExceptions.Count != 0 && aggregate.InnerExceptions.All(IsProviderContentFailure);
            }
            return error.InnerException == null || IsProviderContentFailure(error.InnerException);
        }

        /// <summary>只增持项目地址对应的就绪资产，成功后调用方负责归还独立租约。</summary>
        /// <typeparam name="T">已就绪租约登记时的资产类型。</typeparam>
        /// <param name="address">要增持的项目地址。</param>
        /// <param name="lease">成功时为新的独立租约，未命中时为 null。</param>
        /// <returns>已有相同键和类型的有效资产租约时为 true，不会触发加载。</returns>
        /// <exception cref="ResourceException">地址未初始化，或服务无法接受新请求。</exception>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
        public bool TryAcquireLoaded<T>(ResourceAddress address, out AssetLease<T> lease)
            where T : UnityEngine.Object => TryAcquireLoaded(address.ToKey(), out lease);

        /// <summary>只从 YL 已持有的就绪引用增持；不会阻塞、加载或查询官方私有缓存。</summary>
        /// <typeparam name="T">必须与就绪租约登记的类型一致。</typeparam>
        /// <param name="key">用于查找单项资产的精确键。仅有批量租约不算命中。</param>
        /// <param name="lease">成功时由调用方负责归还的独立租约，未命中时为 null。</param>
        /// <returns>找到有效租约并增持成功时为 true。</returns>
        /// <exception cref="ResourceException">服务无法接受新请求。</exception>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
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
                {
                    continue;
                }
                lease = candidate.Retain();
                return true;
            }
            lease = null;
            return false;
        }

        internal static string ReferenceKey(AssetReference reference)
        {
            if (reference == null || !reference.RuntimeKeyIsValid())
            {
                throw new ArgumentException("A valid AssetReference is required.");
            }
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
            {
                return;
            }
            var registration = token.Register(() => Post(() =>
            {
                if (!request.IsDone)
                {
                    request.Cancel();
                }
            }));
            request.Terminal += registration.Dispose;
        }

        internal ResourceRequest<T> Track<T>(ResourceRequest<T> request, string key = null, string owner = null,
            [CallerMemberName] string operation = null)
        {
            CheckThread();
            if (State != ResourceSystemState.Ready || !IsSessionActive)
            {
                return request;
            }
            if (!_requests.Add(request))
            {
                return request;
            }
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
            {
                return;
            }
            _leaseInfo.Add(lease, (++_nextLeaseId, key, ownerLabel));
            if (lease is IResourceAssetLease asset)
            {
                var indexKey = (asset.Key, asset.AssetType);
                if (!_readyIndex.TryGetValue(indexKey, out var values))
                {
                    _readyIndex.Add(indexKey, values = new HashSet<IResourceLease>());
                }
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
                {
                    _readyIndex.Remove((asset.Key, asset.AssetType));
                }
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

        internal bool TryCloseBudgetedLease(IBudgetedResourceLease lease, out ResourceRequest<bool> close)
        {
            if (_synchronousClosesThisTick >= SynchronousClosesPerTick || _synchronousCloseTicks >= _synchronousCloseBudgetTicks)
            {
                close = null;
                return false;
            }

            // 归还可能重入用户代码，先占用本帧额度，避免嵌套关闭重复使用同一份预算。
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
            {
                return SynchronousCloseTimestamp();
            }
#endif
            return Stopwatch.GetTimestamp();
        }

        private void Tick()
        {
            if (!IsSessionActive && !_hasEnded)
            {
                Invalidate();
            }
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
            {
                InvokeCleanup(action);
            }
            foreach (var job in _work.ToArray())
            {
                try
                {
                    if (job.MoveNext())
                    {
                        continue;
                    }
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
            {
                InvokeCleanup(tick);
            }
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
            {
                return;
            }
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
                {
                    throw;
                }
                scope.RecordAssetCleanupError(error);
                return;
            }
            if (!owner.IsDraining)
            {
                return;
            }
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
                {
                    return true;
                }
                scope?.EndAssetWork();
                return false;
            }, new ResourceDrainDiagnostics(identity.Operation ?? "Initialize", identity.Key, scope?.OwnerLabel ?? identity.Owner)));
        }

        internal ResourceRequest<bool> ShutdownAsync(ResourceStartup startup)
        {
            CheckThread();
            if (!ReferenceEquals(_startup, startup))
            {
                return Failure<bool>(new ResourceException(ResourceError.ConfigurationConflict, "Only the startup owner may stop this service."));
            }
            if (State == ResourceSystemState.Closed)
            {
                return Success(true);
            }
            if (!IsSessionActive)
            {
                return Failure<bool>(new ResourceException(ResourceError.SessionUnavailable, "The resource session ended."));
            }
            var request = new ResourceRequest<bool>();
            _stopping.Add(request);
            if (State != ResourceSystemState.ShuttingDown)
            {
                State = ResourceSystemState.ShuttingDown;
                _contentStartupCancellation?.Cancel();
                FreezeRequests();
                _shutdownRequestsFrozen = true;
            }
            CheckStop();
            return request;
        }

        private bool BlocksShutdown(IResourceLease lease) =>
            !lease.IsSettled && lease.Scope == null && !_internalLeases.Contains(lease);

        private void CheckStop()
        {
            if (_isCheckingStop || _isFreezingRequests ||
                State != ResourceSystemState.ShuttingDown || _stopping.Count == 0)
            {
                return;
            }
            _isCheckingStop = true;
            try
            {
                // 调用者仍在使用的独立租约不能代收。先报告阻塞项，保留关闭状态供原启动者重试。
                var external = _leases.Where(BlocksShutdown).ToArray();
                if (external.Length != 0)
                {
                    var blockers = external.Select(lease => _leaseInfo[lease]).OrderBy(info => info.Id)
                        .Select(info => $"#{info.Id} key='{info.Key ?? "(unknown)"}' owner='{info.Owner ?? "(unlabeled)"}'");
                    CompleteStops(new ResourceException(ResourceError.Busy,
                        $"{external.Length} independent resource leases still belong to their callers: {string.Join("; ", blockers)}."));
                    return;
                }
                if (!_isClosingScopes)
                {
                    _isClosingScopes = true;
                    _stopOwnsSceneCleanup = true;
                    RetrySceneCleanup();
                    foreach (var scope in _scopes.ToArray())
                    {
                        scope.Dispose();
                    }
                    RetireInstanceCaches();
                    RetireImages();
                }
                var failure = _scopes.Select(scope => scope.CloseError).FirstOrDefault(error => error != null) ?? SceneCleanupError;
                if (failure != null)
                {
                    _isClosingScopes = false;
                    CompleteStops(failure);
                    return;
                }
                if (_leases.Count != 0 || _work.Count != 0 || _drains.Count != 0 || HasInstanceWork || HasImageWork)
                {
                    return;
                }
                if (_cleanupErrors.Count != 0)
                {
                    CompleteStops(new AggregateException("Resource cleanup failed.", _cleanupErrors));
                    return;
                }
                State = ResourceSystemState.Closed;
                _hasEnded = true;
                UnbindCoreResourceProvider();
                _update?.Unregister();
                _update = null;
                if (ReferenceEquals(_authority, this))
                {
                    _authority = null;
                }
                _startup.WithdrawResources(this);
                CompleteStops(null);
            }
            finally
            {
                _isCheckingStop = false;
            }
        }

        private void CompleteStops(Exception error)
        {
            foreach (var request in SetStopResults(error))
            {
                request.NotifyCompletion();
            }
        }

        private ResourceRequest<bool>[] SetStopResults(Exception error, ResourceRequestStatus status = ResourceRequestStatus.Failed)
        {
            var requests = _stopping.ToArray();
            _stopping.Clear();
            var cause = error == null ? null : Wrap(error);
            foreach (var request in requests)
            {
                if (cause == null)
                {
                    request.SetSuccess(true);
                }
                else
                {
                    request.SetFailure(status, cause);
                }
            }
            return requests;
        }

        private void FreezeRequests()
        {
            if (_isFreezingRequests)
            {
                return;
            }
            _isFreezingRequests = true;
            try
            {
                // 退出执行会话时连启动等待者也要立即失效，旧初始化任务仍持有官方引用直到排空。
                // 归还或通知可能重入，先让整批结果都无法再被领取。
                var requests = State == ResourceSystemState.Invalidated
                    ? _requests.Concat(_starting).ToArray()
                    : _requests.ToArray();
                foreach (var request in requests)
                {
                    request.PrepareInvalidation();
                }
                foreach (var request in requests)
                {
                    InvokeCleanup(request.ReleaseInvalidatedResult);
                }
                foreach (var request in requests)
                {
                    request.NotifyInvalidation();
                }
            }
            finally
            {
                _isFreezingRequests = false;
            }
        }

        private void Invalidate()
        {
            if (_hasEnded)
            {
                return;
            }
            _hasEnded = true;
            State = ResourceSystemState.Invalidated;
            _startup.WithdrawResources(this);
            _contentStartupCancellation?.Cancel();
            var stopping = SetStopResults(new ResourceException(ResourceError.SessionUnavailable, "The resource session ended."),
                ResourceRequestStatus.Invalidated);
            FreezeRequests();
            foreach (var scope in _scopes.ToArray())
            {
                scope.Dispose();
            }
            foreach (var lease in _leases.ToArray())
            {
                if (!IsInstancePin(lease))
                {
                    InvokeCleanup(lease.Dispose);
                }
            }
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
            {
                _authority = null;
            }
            foreach (var request in stopping)
            {
                request.NotifyCompletion();
            }
        }

        private static void ResetSession()
        {
            EndSession();
            _hasStartedBusiness = false;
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
            {
                throw AdmissionError();
            }
            _startup.ContentUpdates?.RequireFrozenRouting();
        }

        private ResourceException AdmissionError() =>
            _isCatalogApplyInFlight && IsSessionActive && State == ResourceSystemState.Ready
            ? new ResourceException(ResourceError.Busy, "The official startup catalog update has not settled.")
            : new ResourceException(ResourceError.SessionUnavailable, "ResourceSystem is not accepting new work.");

        internal void CheckThread() => AssertThread();
        internal static ResourceSystem GetOwnedSystem(ResourceStartup startup)
        {
            // 禁用 Domain Reload 时，同一个启动者可以在旧会话排空前进入下一次 Play。
            if (_authority != null && ReferenceEquals(_authority._startup, startup))
            {
                return _authority;
            }
            foreach (var retired in _drainingSessions)
            {
                if (ReferenceEquals(retired._startup, startup))
                {
                    return retired;
                }
            }
            return null;
        }
        internal static void CheckStartupThread() => AssertThread();
        private static void AssertThread()
        {
            if (_mainThreadId == 0 || Thread.CurrentThread.ManagedThreadId != _mainThreadId)
            {
                throw new InvalidOperationException("Resource operations require the Unity main thread.");
            }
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
                    {
                        return true;
                    }
                    if (_waiting is AsyncOperation native && !native.isDone)
                    {
                        return true;
                    }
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
                {
                    (_stack.Pop() as IDisposable)?.Dispose();
                }
            }
        }
    }
}
