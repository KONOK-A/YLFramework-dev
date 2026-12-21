using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;

namespace YLFramework.Resource
{
    /// <summary>持有单次场景加载的引用，直到确认该场景已结束并归还加载句柄。</summary>
    /// <remarks>在 Unity 主线程领取、激活和卸载。延迟激活会阻塞后续原生操作，关闭时也须先放行激活。
    /// <see cref="Dispose"/> 只发起清理，需观察结果或重试卸载时调用 <see cref="UnloadAsync"/>。</remarks>
    public sealed class SceneLease : IDisposable, IResourceLease
    {
        private readonly int _priority;
        private readonly bool _activateOnLoad;
        private readonly float _activationTimeoutSeconds;
        private readonly CancellationToken _cancellation;
        private readonly List<ResourceRequest<bool>> _activationWaiters = new();
        private readonly List<ResourceRequest<bool>> _unloadWaiters = new();
        private readonly List<(Scene Scene, int Frame)> _earlyUnloadEvents = new();
        private ResourceRequest<SceneLease> _loadRequest;
        private readonly ResourceEventTrace _trace;
        private ResourceEventTrace _locateWork;
        private ResourceEventTrace _loadWork;
        private ResourceEventTrace _unloadWork;
        private bool _hasStoppedWaitingForLoad;
        private bool _isLoadObservationLate;
        private AsyncOperationHandle<IList<IResourceLocation>> _locations;
        private AsyncOperationHandle<SceneInstance> _loadHandle;
        private IDisposable _tick;
        private Scene _scene;
        private AsyncOperation _activation;
        private AsyncOperation _unload;
        private bool _ownsLocations;
        private bool _ownsLoadHandle;
        private bool _hasStartedNativeLoad;
        private bool _isLoadReady;
        private bool _hasScene;
        private bool _isActivationRequested;
        private bool _hasStartedActivation;
        private bool _isActivated;
        private bool _isCloseRequested;
        private bool _hasRoundFailure;
        private bool _isSubmittingUnload;
        private bool _hasReleasedLoadHandle;
        private bool _hasReleaseFailure;
        private bool _isPumping;
        private int _unloadedFrame = -1;
        private int _unloadCompletedFrame = -1;
        private float _activationDeadlineSeconds;

        internal ResourceSystem System
        {
            get;
        }
        internal ResourceScope Scope
        {
            get; set;
        }
        ResourceSystem IResourceLease.System => System;
        ResourceScope IResourceLease.Scope
        {
            get => Scope; set => Scope = value;
        }

        /// <summary>本次加载的原始键，不会按此键重新查找同名替代场景。</summary>
        public string Key
        {
            get;
        }
        /// <summary>本次加载使用的叠加或替换模式。</summary>
        public LoadSceneMode Mode
        {
            get;
        }
        /// <summary>所属服务为本次加载分配的序号，用于区分可能复用原生句柄的不同加载。</summary>
        public long LoadSequence
        {
            get;
        }
        /// <summary>已开始关闭或已完成外部卸载的收尾。为 true 时不可再借用，清理可能尚未结束。</summary>
        public bool IsDisposed
        {
            get; private set;
        }
        /// <summary>加载、激活和卸载已全部结束，需归还的加载引用也已释放。</summary>
        public bool IsSettled
        {
            get; private set;
        }
        /// <summary>当前记录的加载、激活或清理错误。没有错误时为 null，开始重试时可能清空。</summary>
        public ResourceException LastError
        {
            get; private set;
        }

        /// <summary>是否仍可借用本次场景。延迟激活的场景可在尚未激活时有效。</summary>
        public bool IsValid
        {
            get
            {
                System.CheckThread();
                return !IsDisposed && !IsSettled && System.IsSessionActive && _isLoadReady && _hasScene &&
                    _unloadedFrame < 0 && _scene.IsValid() && (!_isActivated || _scene.isLoaded);
            }
        }

        /// <summary>借用本次加载对应的场景。延迟激活时，场景有效不代表已加载并激活。</summary>
        /// <exception cref="ObjectDisposedException">租约已关闭。</exception>
        /// <exception cref="ResourceException">会话已结束或场景不再可用。</exception>
        public Scene Scene
        {
            get
            {
                System.CheckThread();
                if (IsDisposed)
                {
                    throw new ObjectDisposedException(nameof(SceneLease));
                }
                if (!System.IsSessionActive)
                {
                    throw Error(ResourceError.SessionUnavailable, "The scene belongs to an ended resource session.");
                }
                if (!IsValid)
                {
                    throw Error(ResourceError.SceneUnloaded, "The leased scene identity is no longer available.");
                }
                return _scene;
            }
        }

        internal bool HasActivationGate => _hasStartedNativeLoad && !_activateOnLoad &&
            !_hasStartedActivation && !IsSettled && _unloadedFrame < 0;
        internal bool HasPendingUnload => _isSubmittingUnload || _unload != null;
        internal bool Matches(Scene scene) => _hasScene && _unloadedFrame < 0 && _scene == scene;
        internal ResourceException CleanupError => _hasRoundFailure ? LastError : null;
        internal bool IsLoadingRequest(ResourceRequest<SceneLease> request) => _loadRequest != null && ReferenceEquals(_loadRequest, request);

        internal void ReleaseActivationGateForCleanup()
        {
            if (!HasActivationGate)
            {
                return;
            }
            if (_hasRoundFailure)
            {
                _hasRoundFailure = false;
                LastError = null;
            }
            _isActivationRequested = true;
        }

        internal ResourceSceneDiagnostics CaptureDiagnostics()
        {
            var loaded = _hasScene && _scene.IsValid() && _scene.isLoaded;
            var status = GetDiagnosticState(loaded);
            return new ResourceSceneDiagnostics(LoadSequence, Key, Scope?.OwnerLabel, status,
                _hasScene && _scene.IsValid() ? _scene.name : null, loaded, LastError?.ToString());
        }

        private string GetDiagnosticState(bool loaded)
        {
            if (IsSettled)
            {
                return "Settled";
            }
            if (LastError != null)
            {
                return "Failed";
            }
            if (_isCloseRequested)
            {
                return "Closing";
            }
            if (loaded && _isActivated)
            {
                return "Loaded";
            }
            if (_hasStartedActivation)
            {
                return "Activating";
            }
            return _isLoadReady ? "Awaiting activation" : "Loading";
        }

        internal void RetryCleanup()
        {
            System.CheckThread();
            if (!_hasRoundFailure || _hasReleaseFailure || IsSettled)
            {
                return;
            }
            _hasRoundFailure = false;
            LastError = null;
            BeginClose();
        }

        internal SceneLease(ResourceSystem system, ResourceRequest<SceneLease> request, string key,
            LoadSceneMode mode, bool activateOnLoad, int priority, float activationTimeoutSeconds,
            CancellationToken cancellation, long sequence)
        {
            System = system;
            _loadRequest = request;
            _trace = request.EventTrace;
            Key = key;
            Mode = mode;
            LoadSequence = sequence;
            _activateOnLoad = activateOnLoad;
            _isActivationRequested = activateOnLoad;
            _priority = priority;
            _activationTimeoutSeconds = activationTimeoutSeconds;
            _cancellation = cancellation;
        }

        internal void Start()
        {
            _loadRequest.Attach(BeginClose, ReadLoadProgress);
            SceneManager.sceneUnloaded += OnSceneUnloaded;
            _tick = System.AddTick(Pump);
            try
            {
                _locateWork = _trace.StartWork(ResourceEventPhase.SceneLocate);
                _locations = Addressables.LoadResourceLocationsAsync(Key, typeof(SceneInstance));
                _ownsLocations = true;
            }
            catch (Exception error)
            {
                _locateWork.Record(ResourceEventKind.Work, ResourceRequestStatus.Failed,
                    ResourceError.LoadFailed, _hasStoppedWaitingForLoad);
                BeginClose();
                FailLoad(Error(ResourceError.LoadFailed, "Scene location lookup could not start.", error));
                Settle();
            }
        }

        /// <summary>请求激活延迟加载的场景，每次调用独立等待原生激活结束。</summary>
        /// <returns>已激活或激活成功时交付 true。租约已关闭、场景失效或激活失败时请求失败。</returns>
        /// <remarks>取消等待不会关闭租约或撤回激活。</remarks>
        public ResourceRequest<bool> ActivateAsync()
        {
            System.CheckThread();
            var request = new ResourceRequest<bool> { EventTrace = System.BeginEvent(ResourceEventSource.SceneActivate, Key, Scope?.OwnerLabel).WithLoad(_trace.LoadId) };
            if (IsDisposed)
            {
                return ResourceSystem.Fail(request, new ObjectDisposedException(nameof(SceneLease)));
            }
            if (!System.IsSessionActive)
            {
                return ResourceSystem.Fail(request, Error(ResourceError.SessionUnavailable, "The scene session ended."));
            }
            if (_unloadedFrame >= 0)
            {
                return ResourceSystem.Fail(request, Error(ResourceError.SceneUnloaded, "The scene has been unloaded."));
            }
            if (_isActivated)
            {
                request.SetSuccess(true);
                return request;
            }
            _hasRoundFailure = false;
            LastError = null;
            _activationWaiters.Add(request);
            request.Attach(() => _activationWaiters.Remove(request), () => _activation?.progress ?? 0);
            _isActivationRequested = true;
            return request;
        }

        /// <summary>发起或重试场景清理，独立等待本次租约完成收尾。</summary>
        /// <returns>完成时交付 true，已完成时立即成功。取消等待不会中止清理。</returns>
        /// <remarks>如仍有待激活场景、目标为最后一个场景或原生卸载提交失败，保留加载引用供排除阻塞后重试。
        /// 若归还加载句柄本身失败，后续调用返回该错误，不会重复归还。</remarks>
        public ResourceRequest<bool> UnloadAsync()
        {
            System.CheckThread();
            if (IsSettled)
            {
                return ResourceSystem.Success(true);
            }
            if (_hasReleaseFailure)
            {
                return ResourceSystem.Failure<bool>(LastError);
            }
            if (_hasRoundFailure)
            {
                _hasRoundFailure = false;
                LastError = null;
            }
            var request = new ResourceRequest<bool>();
            _unloadWaiters.Add(request);
            request.Attach(() => _unloadWaiters.Remove(request), () => _unload?.progress ?? 0);
            BeginClose();
            return request;
        }

        ResourceRequest<bool> IResourceLease.CloseAsync() => UnloadAsync();

        /// <summary>发起异步清理，不等待完成。清理失败时仍须保留租约检查错误。</summary>
        public void Dispose()
        {
            System.CheckThread();
            BeginClose();
        }

        private void BeginClose()
        {
            if (IsSettled || _isCloseRequested)
            {
                return;
            }
            _hasStoppedWaitingForLoad |= _loadRequest?.IsDone == true;
            IsDisposed = true;
            _isCloseRequested = true;
            _isActivationRequested = true;
            System.MakeInternal(this);
        }

        private float ReadLoadProgress()
        {
            if (_ownsLoadHandle)
            {
                return _loadHandle.PercentComplete;
            }

            return _ownsLocations ? _locations.PercentComplete * 0.1f : 0;
        }

#if UNITY_EDITOR
        // 切换期间常规排空暂停。及时归还已结束的定位，避免官方在进入编辑模式时先清理它。
        // 已提交的原生加载只放行激活，场景句柄仍由 Pump 在确认原生场景结束后归还。
        internal void PrepareForEditorExit()
        {
            BeginClose();
            if (_ownsLocations)
            {
                if (_locations.IsDone)
                {
                    ResolveAndStart();
                }
                else
                {
                    _locations.Completed += _ =>
                    {
                        if (_ownsLocations)
                        {
                            ResolveAndStart();
                        }
                    };
                }
            }
            else if (HasActivationGate && _ownsLoadHandle)
            {
                if (_loadHandle.IsDone)
                {
                    ReleaseEditorActivationGate(_loadHandle);
                }
                else
                {
                    _loadHandle.Completed += ReleaseEditorActivationGate;
                }
            }
        }

        private void ReleaseEditorActivationGate(AsyncOperationHandle<SceneInstance> handle)
        {
            if (HasActivationGate && _ownsLoadHandle && handle.Status == AsyncOperationStatus.Succeeded &&
                handle.Result.Scene.IsValid())
            {
                TryStartActivation();
            }
        }
#endif

        private void Pump()
        {
            System.CheckThread();
            if (IsSettled || _isPumping)
            {
                return;
            }
            _isPumping = true;
            try
            {
                if (!System.IsSessionActive)
                {
                    BeginClose();
                    if (_loadRequest != null)
                    {
                        FailLoad(Error(ResourceError.SessionUnavailable, "The scene session ended while loading."), ResourceRequestStatus.Invalidated);
                    }
                }
                else if (_loadRequest != null && !_loadRequest.IsDone && _cancellation.IsCancellationRequested)
                {
                    _loadRequest.Cancel();
                }
                if (_loadRequest != null && _loadRequest.IsDone)
                {
                    BeginClose();
                    _loadRequest = null;
                }

                if (_ownsLocations)
                {
                    if (!_locations.IsDone)
                    {
                        return;
                    }
                    ResolveAndStart();
                    if (IsSettled)
                    {
                        return;
                    }
                }
                if (!_ownsLoadHandle)
                {
                    return;
                }

                if (!_isActivationRequested && Time.realtimeSinceStartup >= _activationDeadlineSeconds)
                {
                    BeginClose();
                    LastError = Error(ResourceError.ActivationTimedOut,
                        "Deferred scene activation timed out. Activation will be released and drained; Single replacement cannot be rolled back.");
                    FailLoad(LastError);
                }
                if (!_isLoadReady)
                {
                    if (!_loadHandle.IsDone)
                    {
                        return;
                    }
                    ObserveLoad();
                    if (IsSettled)
                    {
                        return;
                    }
                }

                bool hasUnloadEvidence = _unloadedFrame >= 0;
#if UNITY_EDITOR
                // 返回编辑模式可替代缺失的卸载通知，仍需核对同一场景已失效且原生操作均已结束。
                hasUnloadEvidence |= System.HasReturnedToEditMode && !_scene.IsValid();
#endif
                if (hasUnloadEvidence)
                {
                    if ((Time.frameCount > _unloadedFrame || !Application.isPlaying) && (_unload == null || _unload.isDone) &&
                        (_activation == null || _activation.isDone) && !_scene.IsValid() && !_scene.isLoaded)
                    {
                        Settle();
                    }
                    return;
                }
                if (_hasRoundFailure || _hasReleaseFailure)
                {
                    return;
                }
                if (_isActivationRequested && !_isActivated)
                {
                    AdvanceActivation();
                    if (!_isActivated || _hasRoundFailure)
                    {
                        return;
                    }
                }
                if (_isCloseRequested && _isActivated)
                {
                    AdvanceUnload();
                }
            }
            finally
            {
                _isPumping = false;
            }
        }

        private void ResolveAndStart()
        {
            var locations = _locations;
            var locateObservedLate = _hasStoppedWaitingForLoad;
            _locations = default;
            _ownsLocations = false;
            try
            {
                if (_locateWork.Id != 0)
                {
                    var succeeded = locations.Status == AsyncOperationStatus.Succeeded;
                    _locateWork.Record(ResourceEventKind.Work, succeeded ? ResourceRequestStatus.Succeeded : ResourceRequestStatus.Failed,
                        succeeded ? (ResourceError?)null : ResourceError.LoadFailed, locateObservedLate);
                }
                if (_isCloseRequested)
                {
                    return;
                }
                if (locations.Status != AsyncOperationStatus.Succeeded)
                {
                    throw Error(ResourceError.LoadFailed, "Scene location lookup failed.", locations.OperationException);
                }
                if (locations.Result == null || locations.Result.Count == 0)
                {
                    throw Error(ResourceError.AddressNotFound, "No scene location exists at this address.");
                }
                if (!ResourceSystem.HasOneDistinctLocation(locations.Result))
                {
                    throw Error(ResourceError.SceneIdentityAmbiguous, "The address resolves to multiple scene locations.");
                }
                var location = locations.Result[0];
                // Packed Catalog 的场景条目沿用 Bundle 资产 Provider 标识。实际场景 Provider 由加载入口选择。
                bool officialLocation = location != null &&
                    (location.ProviderId == ResourceSystem.OfficialSceneProviderId ||
                     System.UsesSignedContent && ResourceContentCatalog.IsBuiltInScene(location) ||
                     Addressables.ResourceManager.ResourceProviders.Any(provider =>
                         provider.ProviderId == location.ProviderId && provider.GetType() == typeof(BundledAssetProvider)));
                if (!officialLocation)
                {
                    throw Error(ResourceError.Unsupported, "The scene requires official default scene/bundled asset data providers.");
                }
                // 提交时可能同步收到卸载事件，须先标记这次原生加载，等取到具体场景后再匹配事件。
                _hasStartedNativeLoad = true;
                _activationDeadlineSeconds = Time.realtimeSinceStartup + _activationTimeoutSeconds;
                _loadWork = _trace.StartWork(ResourceEventPhase.SceneLoad);
                _loadHandle = System.ProvideResourceScene(location, Mode, _activateOnLoad, _priority);
                if (!_loadHandle.IsValid())
                {
                    throw new InvalidOperationException("SceneProvider returned an invalid scene load handle.");
                }
                _ownsLoadHandle = true;
            }
            catch (Exception error)
            {
                if (_hasStartedNativeLoad)
                {
                    _loadWork.Record(ResourceEventKind.Work, ResourceRequestStatus.Failed,
                        ResourceError.LoadFailed, _hasStoppedWaitingForLoad);
                }
                BeginClose();
                FailLoad(error as ResourceException ?? Error(ResourceError.LoadFailed, "Scene loading could not start.", error));
            }
            finally
            {
                ReleaseSceneHandle(locations, _locateWork, locateObservedLate);
                if (!_ownsLoadHandle)
                {
                    Settle();
                }
            }
        }

        private void ObserveLoad()
        {
            _isLoadReady = true;
            _scene = _loadHandle.Result.Scene;
            _hasScene = _scene != default;
            foreach (var unloaded in _earlyUnloadEvents)
            {
                if (unloaded.Scene == _scene)
                {
                    _unloadedFrame = unloaded.Frame;
                    break;
                }
            }
            _earlyUnloadEvents.Clear();

            _isLoadObservationLate = _hasStoppedWaitingForLoad;
            var succeeded = _loadHandle.Status == AsyncOperationStatus.Succeeded;
            _loadWork.Record(ResourceEventKind.Work, succeeded ? ResourceRequestStatus.Succeeded : ResourceRequestStatus.Failed,
                succeeded ? (ResourceError?)null : ResourceError.LoadFailed, _isLoadObservationLate);
            if (!succeeded)
            {
                BeginClose();
                FailLoad(Error(ResourceError.LoadFailed, "Scene loading failed.", _loadHandle.OperationException));
                if (!_hasScene)
                {
                    Settle();
                }
                return;
            }
            if (!_hasScene || !_scene.IsValid() || _unloadedFrame >= 0 || (_activateOnLoad && !_scene.isLoaded))
            {
                BeginClose();
                FailLoad(Error(ResourceError.SceneUnloaded, "The completed scene did not survive until delivery."));
                if (!_hasScene)
                {
                    Settle();
                }
                return;
            }

            _isActivated = _activateOnLoad && _scene.isLoaded;
            if (!_isCloseRequested && _loadRequest != null && System.IsAvailable)
            {
                var request = _loadRequest;
                _loadRequest = null;
                System.MakeExternal(this);
                request.SetSuccess(this);
                request.NotifyCompletion();
            }
            else
            {
                BeginClose();
                if (_loadRequest != null)
                {
                    FailLoad(Error(ResourceError.SessionUnavailable, "The resource service stopped accepting scene results."), ResourceRequestStatus.Invalidated);
                }
            }
        }

        private bool TryStartActivation()
        {
            if (_hasStartedActivation)
            {
                return true;
            }
            _hasStartedActivation = true;
            try
            {
                var instance = _loadHandle.Result;
                _activation = System.SceneActivator == null ? instance.ActivateAsync() : System.SceneActivator(instance);
                if (_activation == null)
                {
                    throw new InvalidOperationException("Scene activation returned no native operation.");
                }
                return true;
            }
            catch (Exception error)
            {
                _hasStartedActivation = false;
                FailActivation(Error(ResourceError.LoadFailed, "Scene activation failed; ownership is retained.", error));
                return false;
            }
        }

        private void AdvanceActivation()
        {
            if (!TryStartActivation() || !_activation.isDone)
            {
                return;
            }
            if (!_scene.IsValid() || !_scene.isLoaded)
            {
                if (_scene.IsValid())
                {
                    // 已完成的操作无法再次激活仍有效的场景，重试必须重新提交。
                    _activation = null;
                    _hasStartedActivation = false;
                }
                FailActivation(Error(ResourceError.SceneUnloaded, "Native activation ended without a loaded scene; ownership is retained until its unload event."));
                return;
            }
            _isActivated = true;
            CompleteWaiters(_activationWaiters, null);
        }

        private void FailActivation(ResourceException error)
        {
            if (_isCloseRequested)
            {
                _trace.StartWork(ResourceEventPhase.SceneCleanup).Record(ResourceEventKind.Work,
                    ResourceRequestStatus.Failed, error.Kind, _hasStoppedWaitingForLoad);
            }
            FailRound(error);
        }

        private void AdvanceUnload()
        {
            if (_unload != null)
            {
                if (!_unload.isDone)
                {
                    return;
                }
                if (_unloadCompletedFrame < 0)
                {
                    _unloadCompletedFrame = Time.frameCount;
                    return;
                }
                if (Application.isPlaying && Time.frameCount <= _unloadCompletedFrame)
                {
                    return;
                }
                if (_scene.IsValid() && _scene.isLoaded)
                {
                    _unload = null;
                    _unloadCompletedFrame = -1;
                    FailRound(Error(ResourceError.LoadFailed, "The native unload ended but the scene is still loaded; ownership is retained."));
                }
                else
                {
                    FailRound(Error(ResourceError.LoadFailed, "The native unload ended without its sceneUnloaded evidence; ownership is retained."));
                }
                return;
            }
            if (!_scene.IsValid() || !_scene.isLoaded)
            {
                // 外部卸载期间 isLoaded 可能已经变为 false，仍需等待卸载事件确认结束。
                return;
            }
            if (!System.CanSubmitSceneUnload(this, out var failure))
            {
                if (failure != null)
                {
                    _trace.StartWork(ResourceEventPhase.SceneCleanup).Record(ResourceEventKind.Work,
                        ResourceRequestStatus.Failed, failure.Kind, _hasStoppedWaitingForLoad);
                    FailRound(failure);
                }
                return;
            }
            _unloadWork = _trace.StartWork(ResourceEventPhase.SceneUnload);
            _isSubmittingUnload = true;
            try
            {
                _unload = System.SubmitResourceSceneUnload(_scene);
                if (_unload == null)
                {
                    FailRound(Error(ResourceError.LoadFailed, "Unity refused the scene unload; ownership is retained for retry."));
                }
            }
            catch (Exception error)
            {
                FailRound(Error(ResourceError.LoadFailed, "Native scene unload threw; ownership is retained for retry.", error));
            }
            finally
            {
                _isSubmittingUnload = false;
            }
        }

        private void OnSceneUnloaded(Scene scene)
        {
            if (IsSettled || !_hasStartedNativeLoad)
            {
                return;
            }
            if (!_isLoadReady)
            {
                _earlyUnloadEvents.Add((scene, Time.frameCount));
            }
            else if (_hasScene && _scene == scene && _unloadedFrame < 0)
            {
                // 事件只记录场景已结束的证据。由 Pump 在回调栈外核对原生操作，再归还句柄和通知调用者。
                _unloadedFrame = Time.frameCount;
            }
        }

        private void FailLoad(ResourceException error, ResourceRequestStatus status = ResourceRequestStatus.Failed)
        {
            LastError = error;
            _hasStoppedWaitingForLoad = true;
            var request = _loadRequest;
            _loadRequest = null;
            if (request == null || request.IsDone)
            {
                return;
            }
            request.SetFailure(status, error);
            request.NotifyCompletion();
        }

        private void FailRound(ResourceException error)
        {
            if (_unloadWork.Id != 0)
            {
                _unloadWork.Record(ResourceEventKind.Work, ResourceRequestStatus.Failed,
                    error.Kind, _hasStoppedWaitingForLoad);
                _unloadWork = default;
            }
            LastError = error;
            _hasRoundFailure = true;
            var activation = _activationWaiters.ToArray();
            var unload = _unloadWaiters.ToArray();
            _activationWaiters.Clear();
            _unloadWaiters.Clear();
            SetWaiters(activation, error);
            SetWaiters(unload, error);
            foreach (var request in activation)
            {
                request.NotifyCompletion();
            }
            foreach (var request in unload)
            {
                request.NotifyCompletion();
            }
        }

        private void Settle()
        {
            if (IsSettled || _hasReleaseFailure)
            {
                return;
            }
            _unloadWork.Record(ResourceEventKind.Work, ResourceRequestStatus.Succeeded,
                late: _hasStoppedWaitingForLoad);
            _unloadWork = default;
            var cleanup = _trace.StartWork(ResourceEventPhase.SceneCleanup);
            if (_ownsLoadHandle && !_hasReleasedLoadHandle)
            {
                _hasReleasedLoadHandle = true;
                try
                {
                    // 原生卸载完成后归还加载产生的唯一引用。
                    ReleaseSceneHandle(_loadHandle, _loadWork, _isLoadObservationLate);
                    _ownsLoadHandle = false;
                    _loadHandle = default;
                }
                catch (Exception error)
                {
                    cleanup.Record(ResourceEventKind.Work, ResourceRequestStatus.Failed,
                        ResourceError.LoadFailed, _hasStoppedWaitingForLoad);
                    _hasReleaseFailure = true;
                    FailRound(Error(ResourceError.LoadFailed, "Returning the scene load handle failed; its owner is retained for diagnosis.", error));
                    return;
                }
            }
            IsDisposed = true;
            IsSettled = true;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            _tick?.Dispose();
            _tick = null;
            _earlyUnloadEvents.Clear();
            System.ForgetResourceScene(this);
            cleanup.Record(ResourceEventKind.Work, ResourceRequestStatus.Succeeded, late: _hasStoppedWaitingForLoad);
            CompleteWaiters(_activationWaiters, Error(ResourceError.SceneUnloaded, "The scene ended before activation could be observed."));
            CompleteWaiters(_unloadWaiters, null);
        }

        private static void ReleaseSceneHandle(AsyncOperationHandle handle, ResourceEventTrace work, bool observedLate)
        {
            try
            {
                // 退出 Play 后排空旧会话时，避免访问门面重新创建全局 ResourceManager。
                handle.Release();
            }
            catch
            {
                work.Record(ResourceEventKind.Release, ResourceRequestStatus.Failed, ResourceError.LoadFailed, observedLate);
                throw;
            }
            work.Record(ResourceEventKind.Release, ResourceRequestStatus.Succeeded, late: observedLate);
        }

        private static void CompleteWaiters(List<ResourceRequest<bool>> waiters, ResourceException error)
        {
            var snapshot = waiters.ToArray();
            waiters.Clear();
            SetWaiters(snapshot, error);
            foreach (var request in snapshot)
            {
                request.NotifyCompletion();
            }
        }

        private static void SetWaiters(ResourceRequest<bool>[] requests, ResourceException error)
        {
            foreach (var request in requests)
            {
                if (error == null)
                {
                    request.SetSuccess(true);
                }
                else
                {
                    request.SetFailure(ResourceRequestStatus.Failed, error);
                }
            }
        }

        private ResourceException Error(ResourceError kind, string message, Exception cause = null) =>
            new(kind, message + " Key: " + Key, cause);
    }
}
