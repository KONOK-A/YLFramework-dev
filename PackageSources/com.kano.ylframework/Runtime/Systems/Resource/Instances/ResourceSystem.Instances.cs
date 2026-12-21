using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace YLFramework.Resource
{
    public sealed partial class ResourceSystem
    {
        private readonly Dictionary<(string, GameObject, InstanceCachePolicy, int), InstanceCache>
            _openInstanceCaches = new();
        private readonly List<InstanceCache> _instanceCaches = new();
        // 每个请求持有一份例程责任及未交付 Entry 责任；取消状态不代表这些责任已经结束。
        private readonly Dictionary<ResourceRequest<InstanceLease>, int> _pendingInstanceRequests = new();
        private Transform _instanceRoot;
        private IDisposable _instanceTick;
        private int _instanceOperations;
        private int _instanceCleanupIndex;
        private long _instanceCleanupEpoch;
        private bool _isPruningInstances;

        /// <summary>异步取得官方 Prefab，每次新建；取消或未领取的对象由请求丢弃。</summary>
        /// <param name="key">唯一指向 GameObject 预制体的精确键。</param>
        /// <param name="parent">实例父节点，不能位于缓存根下。指定时以父节点所在场景为准。</param>
        /// <param name="scene">无父节点时的目标场景，默认取调用时的活动场景。</param>
        /// <param name="cancellation">取消本次等待，已启动的加载或销毁仍由服务收尾。</param>
        /// <returns>交付独立实例租约，归还时销毁。加载失败或目标场景失效时请求失败。</returns>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
        public ResourceRequest<InstanceLease> InstantiateAsync(string key, Transform parent = null,
            Scene scene = default, CancellationToken cancellation = default)
            => CreateInstanceAsync(key, parent, scene, cancellation, reusable: false);

        /// <summary>异步取得官方 Prefab，明确复用空闲实例，不足时才创建。</summary>
        /// <param name="key">唯一指向 GameObject 预制体的精确键。</param>
        /// <param name="parent">实例父节点，不能位于缓存根下。指定时以父节点所在场景为准。</param>
        /// <param name="scene">无父节点时的目标场景，默认取调用时的活动场景。</param>
        /// <param name="cancellation">取消本次等待，已启动的加载或销毁仍由服务收尾。</param>
        /// <returns>交付可归池的独立租约。加载或交付失败不返回实例，未领取即释放请求会丢弃实例。</returns>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
        public ResourceRequest<InstanceLease> RentAsync(string key, Transform parent = null,
            Scene scene = default, CancellationToken cancellation = default)
            => CreateInstanceAsync(key, parent, scene, cancellation, reusable: true);

        /// <summary>仅用本系统已持有的 Prefab 新建；不加载、不等 IO，原 Lease 仍由调用者持有。</summary>
        /// <param name="prefab">本服务的有效预制体租约，调用后仍由原持有者归还。</param>
        /// <param name="parent">实例父节点，不能位于缓存根下。指定时以父节点所在场景为准。</param>
        /// <param name="scene">无父节点时的目标场景，默认取调用时的活动场景。</param>
        /// <returns>新实例的独立租约，归还时销毁。</returns>
        /// <exception cref="ArgumentException">租约为空、来源或资产不符，或无法确定有效的目标场景和父节点。</exception>
        /// <exception cref="ObjectDisposedException">租约已归还或缓存已退休。</exception>
        /// <exception cref="ResourceException">服务、预制体或实例在交付前失效。</exception>
        public InstanceLease Instantiate(AssetLease<GameObject> prefab, Transform parent = null, Scene scene = default)
            => CreateInstance(prefab, parent, scene, reusable: false);

        /// <summary>仅用本系统已持有的 Prefab 复用或新建；不会自动重置业务状态。</summary>
        /// <param name="prefab">本服务的有效预制体租约，调用后仍由原持有者归还。</param>
        /// <param name="parent">实例父节点，不能位于缓存根下。指定时以父节点所在场景为准。</param>
        /// <param name="scene">无父节点时的目标场景，默认取调用时的活动场景。</param>
        /// <returns>本轮独立实例租约。归还前重置业务状态，损坏的对象用 Discard 丢弃。</returns>
        /// <exception cref="ArgumentException">租约为空、来源或资产不符，或无法确定有效的目标场景和父节点。</exception>
        /// <exception cref="ObjectDisposedException">租约已归还或缓存已退休。</exception>
        /// <exception cref="ResourceException">服务、预制体或实例在交付前失效。</exception>
        public InstanceLease Rent(AssetLease<GameObject> prefab, Transform parent = null, Scene scene = default)
            => CreateInstance(prefab, parent, scene, reusable: true);

        internal InstanceLease CreateInstance(AssetLease<GameObject> prefab, Transform parent, Scene scene, bool reusable,
            Action<GameObject> beforeActivation = null)
        {
            RequireAvailable();
            scene = InstanceCache.TargetScene(parent, scene);
            var cache = GetOrCreateInstanceCacheCore(prefab, InstanceCachePolicy.SceneScoped, scene);
            using var reservation = cache.Reserve(reusable, parent, scene, canDeliver: null,
                beforeActivation: beforeActivation);
            return reservation.Deliver();
        }

        internal ResourceRequest<InstanceLease> CreateInstanceAsync(string key, Transform parent, Scene scene,
            CancellationToken cancellation, bool reusable, Action<ResourceRequest<InstanceLease>> onAdmitted = null)
        {
            CheckThread();
            var request = new ResourceRequest<InstanceLease>(lease => lease.Discard())
            {
                EventTrace = BeginEvent(reusable ? ResourceEventSource.Rent : ResourceEventSource.Instantiate, key)
            };
            try
            {
                RequireAvailable();
                scene = InstanceCache.TargetScene(parent, scene);
            }
            catch (Exception error)
            {
                return Fail(request, error);
            }
            Track(request, key, operation: reusable ? nameof(RentAsync) : nameof(InstantiateAsync));
            _pendingInstanceRequests.Add(request, 1);
            onAdmitted?.Invoke(request);
            _hasStartedBusiness = true;
            try
            {
                BindCancellation(request, cancellation);
                Run(CreateInstanceRoutine(request, key, parent, scene, cancellation, reusable));
            }
            catch (Exception error)
            {
                ReleasePendingInstanceRequest(request);
                FailInstanceRequest(request, error);
                request.NotifyCompletion();
            }
            return request;
        }

        private IEnumerator CreateInstanceRoutine(ResourceRequest<InstanceLease> request, string key,
            Transform parent, Scene scene, CancellationToken cancellation, bool reusable)
        {
            _instanceOperations++;
            ResourceRequest<AssetLease<GameObject>> loading = null;
            AssetLease<GameObject> prefab = null;
            InstanceCache.Reservation reservation = null;
            try
            {
                if (request.IsDone)
                {
                    yield break;
                }
                // 调用方先取得请求，Scope 才能在 Awake/OnEnable 重入时取消这一轮。
                yield return null;
                if (cancellation.IsCancellationRequested)
                {
                    request.Cancel();
                }
                if (request.IsDone)
                {
                    yield break;
                }
                try
                {
                    RequireAvailable();
                    loading = AcquireAssetAsync<GameObject>(key, cancellation);
                    request.Attach(() => loading.Dispose(), () => loading.Progress);
                }
                catch (Exception error)
                {
                    FailInstanceRequest(request, error);
                }
                if (request.IsDone)
                {
                    yield break;
                }
                while (!loading.IsDone && !request.IsDone)
                {
                    if (cancellation.IsCancellationRequested)
                    {
                        request.Cancel();
                    }
                    yield return null;
                }
                if (request.IsDone)
                {
                    yield break;
                }
                try
                {
                    prefab = loading.TakeResult();
                    MakeInternal(prefab);
                    loading.Dispose();
                    if (InstanceCache.TargetScene(parent, scene) != scene)
                    {
                        throw new ArgumentException("The instance parent changed its target scene while loading.");
                    }
                    var cache = GetOrCreateInstanceCacheCore(prefab, InstanceCachePolicy.SceneScoped, scene);
                    reservation = cache.Reserve(reusable, parent, scene,
                        canDeliver: () => !request.IsDone && !cancellation.IsCancellationRequested, request: request);
                    prefab.Dispose();
                    prefab = null;
                }
                catch (Exception error)
                {
                    FailInstanceRequest(request, error);
                }
                if (request.IsDone)
                {
                    yield break;
                }
                // Unity 的 Object.Destroy 在回调当帧仍可能为真，异步交割等实际死亡边界后再复核。
                yield return null;
                if (cancellation.IsCancellationRequested)
                {
                    request.Cancel();
                }
                if (!request.IsDone)
                {
                    try
                    {
                        var lease = reservation.Deliver();
                        request.ValidateBeforeTake = () =>
                        {
                            if (!IsAvailable || !lease.IsValid)
                            {
                                request.Dispose();
                                throw new ResourceException(ResourceError.SessionUnavailable,
                                    "The instance ended before its result was claimed.");
                            }
                        };
                        request.SetSuccess(lease);
                        _pendingInstanceRequests.Remove(request);
                    }
                    catch (Exception error)
                    {
                        FailInstanceRequest(request, error);
                    }
                }
            }
            finally
            {
                try
                {
                    reservation?.Dispose();
                }
                finally
                {
                    try
                    {
                        prefab?.Dispose();
                    }
                    finally
                    {
                        try
                        {
                            loading?.Dispose();
                        }
                        finally
                        {
                            _instanceOperations--;
                            ReleasePendingInstanceRequest(request);
                            request.NotifyCompletion();
                        }
                    }
                }
            }
        }

        private static void FailInstanceRequest(ResourceRequest<InstanceLease> request, Exception error)
        {
            if (error is OperationCanceledException || error is ResourceException { Kind: ResourceError.Canceled })
            {
                request.Cancel();
                return;
            }
            request.SetFailure(ResourceRequestStatus.Failed, error as ResourceException ??
                new ResourceException(ResourceError.LoadFailed, "Prefab instance creation failed.", error));
        }

        /// <summary>取得共享实例缓存，空缓存也会保留。新建缓存单独持有 Prefab 引用，传入的租约仍由原持有者归还。</summary>
        /// <param name="prefab">本服务的有效预制体租约，以键和资产对象共同区分来源。</param>
        /// <param name="policy">默认随场景退休。Persistent 允许跨场景复用闲置实例。</param>
        /// <param name="scene">场景缓存绑定的已加载场景，默认取活动场景。Persistent 忽略此项。</param>
        /// <returns>与其他相同配置的调用方共享的缓存。调整容量或退休会影响所有使用方。</returns>
        /// <exception cref="ArgumentException">租约为空、来源或资产不符、策略无效或绑定场景未加载。</exception>
        /// <exception cref="ObjectDisposedException">预制体租约已归还。</exception>
        /// <exception cref="ResourceException">服务不可用或预制体失效。</exception>
        public InstanceCache GetOrCreateInstanceCache(AssetLease<GameObject> prefab,
            InstanceCachePolicy policy = InstanceCachePolicy.SceneScoped, Scene scene = default)
        {
            var cache = GetOrCreateInstanceCacheCore(prefab, policy, scene);
            cache.KeepEmpty();
            return cache;
        }

        private InstanceCache GetOrCreateInstanceCacheCore(AssetLease<GameObject> prefab, InstanceCachePolicy policy, Scene scene)
        {
            RequireAvailable();
            if (prefab == null)
            {
                throw new ArgumentNullException(nameof(prefab));
            }
            var asset = prefab.Asset;
            if (!ReferenceEquals(prefab.System, this) || asset.scene.IsValid())
            {
                throw new ArgumentException("A Prefab asset lease from this resource system is required.", nameof(prefab));
            }
            if (policy != InstanceCachePolicy.SceneScoped && policy != InstanceCachePolicy.Persistent)
            {
                throw new ArgumentOutOfRangeException(nameof(policy));
            }
            if (policy == InstanceCachePolicy.SceneScoped)
            {
                scene = InstanceCache.TargetScene(null, scene);
            }
            var key = (prefab.Key, asset, policy, policy == InstanceCachePolicy.Persistent ? 0 : (int)scene.handle);
            if (_openInstanceCaches.TryGetValue(key, out var cache))
            {
                cache.Prune(8);
                if (!cache.IsRetired)
                {
                    return cache;
                }
            }
            AssetLease<GameObject> pin = null;
            InstanceCache created = null;
            _instanceOperations++;
            try
            {
                pin = prefab.Retain("Resource instance cache");
                MakeInternal(pin);
                if (!_instanceRoot)
                {
                    _instanceRoot = new GameObject("YL Resource Instance Cache").transform;
                    UnityEngine.Object.DontDestroyOnLoad(_instanceRoot.gameObject);
                }
                cache = created = new InstanceCache(this, pin, policy, scene, _instanceRoot);
                _openInstanceCaches.Add(key, cache);
                _instanceCaches.Add(cache);
                if (_instanceTick == null)
                {
                    SceneManager.sceneUnloaded += OnInstanceSceneUnloaded;
                    _instanceTick = AddTick(TickInstanceCleanup);
                }
                RequireAvailable();
                return cache;
            }
            catch
            {
                if (created != null)
                {
                    created.Dispose();
                }
                else
                {
                    pin?.Dispose();
                    if (_instanceCaches.Count == 0 && _instanceRoot)
                    {
                        UnityEngine.Object.Destroy(_instanceRoot.gameObject);
                        _instanceRoot = null;
                    }
                }
                throw;
            }
            finally
            {
                _instanceOperations--;
            }
        }

        /// <summary>退休当前实例缓存并清除空闲实例；已借出的实例在归还时销毁。</summary>
        /// <exception cref="AggregateException">尝试退休全部目标后，汇总其中发生的错误。</exception>
        public void RetireInstanceCaches()
        {
            CheckThread();
            List<Exception> errors = null;
            foreach (var cache in new List<InstanceCache>(_openInstanceCaches.Values))
            {
                try
                {
                    cache.Dispose();
                }
                catch (Exception error)
                {
                    (errors ??= new List<Exception>()).Add(error);
                }
            }
            if (errors != null)
            {
                throw new AggregateException("Instance cache retirement failed.", errors);
            }
        }

        internal bool HasInstanceWork => _pendingInstanceRequests.Count != 0 ||
            _instanceOperations != 0 || _instanceCaches.Count != 0;
        internal long InstanceCleanupEpoch => _instanceCleanupEpoch;

        internal bool HasPendingInstanceRequest(ResourceRequest<InstanceLease> request)
        {
            CheckThread();
            return request != null && _pendingInstanceRequests.ContainsKey(request);
        }

        internal void TrackPendingInstanceEntry(ResourceRequest<InstanceLease> request, InstanceCache.Entry entry)
        {
            if (request == null || entry.PendingRequest != null ||
                !_pendingInstanceRequests.TryGetValue(request, out var count))
            {
                return;
            }
            entry.PendingRequest = request;
            _pendingInstanceRequests[request] = count + 1;
        }

        internal void SettlePendingInstanceEntry(InstanceCache.Entry entry)
        {
            var request = entry.PendingRequest;
            entry.PendingRequest = null;
            if (request != null)
            {
                ReleasePendingInstanceRequest(request);
            }
        }

        private void ReleasePendingInstanceRequest(ResourceRequest<InstanceLease> request)
        {
            if (!_pendingInstanceRequests.TryGetValue(request, out var count))
            {
                return;
            }
            if (count == 1)
            {
                _pendingInstanceRequests.Remove(request);
            }
            else
            {
                _pendingInstanceRequests[request] = count - 1;
            }
        }

        internal bool IsInstancePin(IResourceLease lease)
        {
            foreach (var cache in _instanceCaches)
            {
                if (cache.OwnsPrefabPin(lease))
                {
                    return true;
                }
            }
            return false;
        }

        private void OnInstanceSceneUnloaded(Scene scene)
        {
            foreach (var cache in new List<InstanceCache>(_openInstanceCaches.Values))
            {
                if (cache.Policy == InstanceCachePolicy.SceneScoped && cache.ScopeScene == scene)
                {
                    cache.Dispose();
                }
            }
        }

        internal void RetireInstanceCache(InstanceCache cache)
        {
            var key = (cache.Key, cache.Prefab, cache.Policy,
                cache.Policy == InstanceCachePolicy.Persistent ? 0 : (int)cache.ScopeScene.handle);
            if (_openInstanceCaches.TryGetValue(key, out var current) && ReferenceEquals(current, cache))
            {
                _openInstanceCaches.Remove(key);
            }
        }

        internal void ReleaseInstanceCache(InstanceCache cache)
        {
            _instanceCaches.Remove(cache);
            if (_instanceCaches.Count != 0)
            {
                return;
            }
            SceneManager.sceneUnloaded -= OnInstanceSceneUnloaded;
            _instanceTick?.Dispose();
            _instanceTick = null;
            if (_instanceRoot)
            {
                UnityEngine.Object.Destroy(_instanceRoot.gameObject);
            }
            _instanceRoot = null;
        }

        private void TickInstanceCleanup()
        {
            if (_isPruningInstances)
            {
                return;
            }
            _isPruningInstances = true;
            try
            {
                _instanceCleanupEpoch++;
                var count = Math.Min(8, _instanceCaches.Count);
                for (var i = 0; i < count && _instanceCaches.Count != 0; i++)
                {
                    if (_instanceCleanupIndex >= _instanceCaches.Count)
                    {
                        _instanceCleanupIndex = 0;
                    }
                    var cache = _instanceCaches[_instanceCleanupIndex];
                    cache.Prune(8);
                    if (_instanceCleanupIndex < _instanceCaches.Count &&
                        ReferenceEquals(_instanceCaches[_instanceCleanupIndex], cache))
                    {
                        _instanceCleanupIndex++;
                    }
                }
            }
            finally
            {
                _isPruningInstances = false;
            }
        }
    }
}
