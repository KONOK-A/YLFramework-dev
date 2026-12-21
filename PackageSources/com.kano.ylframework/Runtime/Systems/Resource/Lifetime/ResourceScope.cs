using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.SceneManagement;

namespace YLFramework.Resource
{
    /// <summary>将资产、实例和场景的使用期限绑定到一段业务，在业务退出时统一归还。</summary>
    /// <remarks>
    /// 在 Unity 主线程通过 <see cref="ResourceSystem.CreateScope"/> 创建，并在主线程发起请求、等待或领取结果。
    /// 同一作用域内，按相同精确键和类型借用资产会共享一次加载和一份租约。
    /// <para>借用方应在作用域关闭前停止使用结果。需要单独延长使用期时，向资源服务申请独立租约。
    /// 调用 <see cref="Dispose"/> 发起关闭，需确认清理成功时等待 <see cref="CloseAsync"/>。</para>
    /// <para>每个请求只能领取一次。使用 await 时，加载失败抛出 <see cref="ResourceException"/>，
    /// 取消抛出 <see cref="OperationCanceledException"/>。请求成功后、领取前仍会校验借用是否有效。</para>
    /// </remarks>
    public sealed class ResourceScope : IDisposable
    {
        private readonly ResourceSystem _system;
        private readonly Dictionary<(string, Type), object> _entries = new();
        private readonly HashSet<IResourceLease> _leases = new();
        private readonly HashSet<IResourceRequest> _requests = new();
        private readonly HashSet<ResourceRequest<InstanceLease>> _pendingInstances = new();
        private int _pendingAssetWork;
        private Exception _assetCleanupError;
        private IDisposable _pendingInstanceSweep;
        private readonly List<ResourceRequest<bool>> _closeWaiters = new();
        private IDisposable _destroyBinding;
        private GameObject _boundObject;
        private bool _isBound;
        private bool _isClosing;
        private bool _isSettled;

        /// <summary>创建作用域时指定的业务名称，用于在资源诊断中定位持有者。</summary>
        public string OwnerLabel
        {
            get;
        }
        /// <summary>是否已开始关闭。为 true 时拒绝新请求，异步清理可能仍在进行。</summary>
        public bool IsDisposed
        {
            get; private set;
        }
        internal ResourceException CloseError
        {
            get; private set;
        }
        internal ResourceScope(ResourceSystem system, string ownerLabel)
        {
            _system = system;
            OwnerLabel = ownerLabel;
        }

        /// <summary>按项目地址借用资产，与相同精确键和类型的字符串请求共享加载。</summary>
        /// <typeparam name="T">要借用的 Unity 资产类型。</typeparam>
        /// <param name="address">由项目标识与逻辑路径组成的地址，按原始大小写转换为键。</param>
        /// <param name="cancellation">默认不主动取消。取消仅结束本次等待，不影响同键的其他等待者。</param>
        /// <returns>可等待一次的请求，成功时取得由当前作用域持有的资产。</returns>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
        /// <exception cref="ObjectDisposedException">作用域已开始关闭。</exception>
        /// <exception cref="ResourceException">地址未初始化，或资源会话当前不接受请求。</exception>
        public ResourceRequest<T> LoadAssetAsync<T>(ResourceAddress address, CancellationToken cancellation = default)
            where T : UnityEngine.Object => LoadAssetAsync<T>(address.ToKey(), cancellation);

        /// <summary>按精确键借用资产。已有同类型的有效结果时直接复用，加载失败后可重新请求。</summary>
        /// <typeparam name="T">定位和共享资产时使用的 Unity 类型。</typeparam>
        /// <param name="key">需唯一定位到目标的 Addressables 键。null、空串或纯空白会返回失败的请求。</param>
        /// <param name="cancellation">默认不主动取消。取消仅结束本次等待，不影响同键的其他等待者。</param>
        /// <returns>可等待一次的请求。成功后只借用资产，由作用域负责释放。</returns>
        /// <remarks>等待期间最后一个借用者取消时，作用域放弃这次加载。已经开始的底层操作可能仍需收尾。</remarks>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
        /// <exception cref="ObjectDisposedException">作用域已开始关闭。</exception>
        /// <exception cref="ResourceException">资源会话当前不接受请求。</exception>
        public ResourceRequest<T> LoadAssetAsync<T>(string key, CancellationToken cancellation = default)
            where T : UnityEngine.Object
        {
            CheckAvailable();
            var trace = _system.BeginEvent(ResourceEventSource.ScopeLoad, key, OwnerLabel);
            if (string.IsNullOrWhiteSpace(key))
            {
                return ResourceSystem.Fail(new ResourceRequest<T> { EventTrace = trace }, new ArgumentException("An exact key is required."));
            }
            var entryKey = (key, typeof(T));
            if (!_entries.TryGetValue(entryKey, out var value))
            {
                var entry = new Entry<T>(this, key);
                _entries.Add(entryKey, entry);
                var waiting = entry.Wait(cancellation, trace);
                entry.Start();
                return waiting;
            }
            var existing = (Entry<T>)value;
            if (existing.CanReuse)
            {
                return existing.Wait(cancellation, trace);
            }
            existing.ReleaseStale();
            var replacement = new Entry<T>(this, key);
            _entries[entryKey] = replacement;
            var result = replacement.Wait(cancellation, trace);
            replacement.Start();
            return result;
        }

        /// <summary>取引用当前的运行时键借用资产，不占用该引用自身的加载操作。</summary>
        /// <typeparam name="T">引用指向的 Unity 资产类型。</typeparam>
        /// <param name="reference">带有效字符串 RuntimeKey 的资产引用，调用时即读取键。</param>
        /// <param name="cancellation">默认不主动取消。取消仅结束本次等待，不影响同键的其他等待者。</param>
        /// <returns>可等待一次的借用请求。相同键和类型与按字符串加载的请求共用租约。</returns>
        /// <exception cref="ArgumentException">引用为空、运行时键无效或键不是字符串。</exception>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
        /// <exception cref="ObjectDisposedException">作用域已开始关闭。</exception>
        /// <exception cref="ResourceException">资源会话当前不接受请求。</exception>
        public ResourceRequest<T> LoadAssetByReferenceAsync<T>(AssetReferenceT<T> reference,
            CancellationToken cancellation = default) where T : UnityEngine.Object =>
            LoadAssetAsync<T>(ResourceSystem.ReferenceKey(reference), cancellation);

        /// <summary>按项目地址查询本作用域已就绪的借用资产，不发起加载或增加引用。</summary>
        /// <typeparam name="T">原借用请求指定的资产类型。</typeparam>
        /// <param name="address">要转换为精确键的项目地址。</param>
        /// <param name="value">命中时为借用资产，否则为 null。</param>
        /// <returns>当前作用域已持有匹配键和类型的有效借用结果时返回 true。</returns>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
        /// <exception cref="ObjectDisposedException">作用域已开始关闭。</exception>
        /// <exception cref="ResourceException">地址未初始化、资源会话不可用或绑定对象已销毁。</exception>
        public bool TryGetLoaded<T>(ResourceAddress address, out T value) where T : UnityEngine.Object =>
            TryGetLoaded(address.ToKey(), out value);

        /// <summary>查询本作用域按键加载的资产，不发起加载，也不搜索通过 Own 接管的独立租约。</summary>
        /// <typeparam name="T">原借用请求指定的资产类型。</typeparam>
        /// <param name="key">原请求使用的精确键。</param>
        /// <param name="value">命中时为借用资产，否则为 null。</param>
        /// <returns>匹配的资产已就绪且仍有效时返回 true。尚未加载或正在加载时返回 false。</returns>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
        /// <exception cref="ObjectDisposedException">作用域已开始关闭。</exception>
        /// <exception cref="ResourceException">资源会话不可用或绑定对象已销毁。</exception>
        public bool TryGetLoaded<T>(string key, out T value) where T : UnityEngine.Object
        {
            CheckBorrowAvailable();
            if (_entries.TryGetValue((key, typeof(T)), out var entry) && ((Entry<T>)entry).Ready)
            {
                value = ((Entry<T>)entry).Value;
                return true;
            }
            value = null;
            return false;
        }

        /// <summary>把一份独立资产租约的释放责任交给本作用域，不增加引用计数。</summary>
        /// <typeparam name="T">租约所持的 Unity 资产类型。</typeparam>
        /// <param name="lease">同一服务中尚未释放且未交给任何作用域的资产租约。</param>
        /// <returns>原租约。调用方无需再单独释放它，提前释放会结束这份借用。</returns>
        /// <exception cref="ArgumentNullException">租约为 null。</exception>
        /// <exception cref="InvalidOperationException">不在 Unity 主线程，或租约已释放、已归属某个作用域或来自其他服务。</exception>
        /// <exception cref="ObjectDisposedException">作用域已开始关闭。</exception>
        /// <exception cref="ResourceException">资源会话当前不接受请求。</exception>
        public AssetLease<T> Own<T>(AssetLease<T> lease) where T : UnityEngine.Object
        {
            OwnLease(lease);
            return lease;
        }
        /// <summary>将整批资产的释放责任交给本作用域，不拆分或增持批次内的资产。</summary>
        /// <typeparam name="T">批次内的 Unity 资产类型。</typeparam>
        /// <param name="lease">来自同一服务、尚未释放且独立持有的批量租约。</param>
        /// <returns>原批量租约，关闭作用域时统一归还。</returns>
        /// <exception cref="ArgumentNullException">租约为 null。</exception>
        /// <exception cref="InvalidOperationException">不在 Unity 主线程，或租约已释放、已归属某个作用域或来自其他服务。</exception>
        /// <exception cref="ObjectDisposedException">作用域已开始关闭。</exception>
        /// <exception cref="ResourceException">资源会话当前不接受请求。</exception>
        public AssetBatchLease<T> Own<T>(AssetBatchLease<T> lease) where T : UnityEngine.Object
        {
            OwnLease(lease);
            return lease;
        }
        /// <summary>接管当前借出的实例，关闭时按租约原有的规则归还或销毁。</summary>
        /// <param name="lease">同一服务中仍由调用方独立持有的实例租约。</param>
        /// <returns>原实例租约，持有它不会额外借出实例。</returns>
        /// <exception cref="ArgumentNullException">租约为 null。</exception>
        /// <exception cref="InvalidOperationException">不在 Unity 主线程，或租约已释放、已归属某个作用域或来自其他服务。</exception>
        /// <exception cref="ObjectDisposedException">作用域已开始关闭。</exception>
        /// <exception cref="ResourceException">资源会话当前不接受请求。</exception>
        public InstanceLease Own(InstanceLease lease)
        {
            OwnLease(lease);
            return lease;
        }
        /// <summary>接管场景卸载责任，包括关闭时处理仍在等待激活的场景。</summary>
        /// <param name="lease">同一服务中仍由调用方独立持有的场景租约。</param>
        /// <returns>原场景租约，仍可通过它控制分阶段激活。</returns>
        /// <exception cref="ArgumentNullException">租约为 null。</exception>
        /// <exception cref="InvalidOperationException">不在 Unity 主线程，或租约已释放、已归属某个作用域或来自其他服务。</exception>
        /// <exception cref="ObjectDisposedException">作用域已开始关闭。</exception>
        /// <exception cref="ResourceException">资源会话当前不接受请求。</exception>
        public SceneLease Own(SceneLease lease)
        {
            OwnLease(lease);
            return lease;
        }

        private void OwnLease(IResourceLease lease)
        {
            CheckAvailable();
            if (lease == null)
            {
                throw new ArgumentNullException(nameof(lease));
            }
            if (!ReferenceEquals(lease.System, _system) || lease.Scope != null || lease.IsDisposed)
            {
                throw new InvalidOperationException("The lease is not an independent live responsibility of this service.");
            }
            lease.Scope = this;
            _leases.Add(lease);
        }

        internal void ForgetLease(IResourceLease lease) => _leases.Remove(lease);
        internal void BeginAssetWork() => _pendingAssetWork++;
        internal void EndAssetWork() => _pendingAssetWork--;
        internal void RecordAssetCleanupError(Exception error) =>
            _assetCleanupError = _assetCleanupError == null ? error : new AggregateException(_assetCleanupError, error);

        /// <summary>每次从预制体新建实例，关闭作用域时销毁，不复用池中的组件状态。</summary>
        /// <param name="key">预制体的精确资源键。</param>
        /// <param name="parent">可选父节点。指定时以父节点所在场景为准，不能位于缓存层级下。</param>
        /// <param name="scene">无父节点时使用的已加载场景。省略时取当前活动场景。</param>
        /// <param name="cancellation">默认不主动取消。取消等待后不再向调用方交付实例。</param>
        /// <returns>成功时交付借用对象的请求。目标场景无效或加载失败时请求失败。</returns>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
        /// <exception cref="ObjectDisposedException">作用域已开始关闭。</exception>
        /// <exception cref="ResourceException">资源会话当前不接受请求。</exception>
        public ResourceRequest<GameObject> InstantiateAsync(string key, Transform parent = null, Scene scene = default, CancellationToken cancellation = default) =>
            BorrowInstanceAsync(key, parent, scene, cancellation, reusable: false);

        /// <summary>优先借出空闲实例，没有可用实例时新建，关闭作用域时归还本次借用。</summary>
        /// <param name="key">预制体的精确资源键。</param>
        /// <param name="parent">可选父节点。指定时以父节点所在场景为准，不能位于缓存层级下。</param>
        /// <param name="scene">无父节点时使用的已加载场景。省略时取当前活动场景。</param>
        /// <param name="cancellation">默认不主动取消。取消等待后不再向调用方交付实例。</param>
        /// <returns>成功时交付借用对象的请求。目标场景无效或加载失败时请求失败。</returns>
        /// <remarks>复用不会自动清除业务状态。归还前清理脚本状态、事件订阅和物理状态。</remarks>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
        /// <exception cref="ObjectDisposedException">作用域已开始关闭。</exception>
        /// <exception cref="ResourceException">资源会话当前不接受请求。</exception>
        public ResourceRequest<GameObject> RentAsync(string key, Transform parent = null, Scene scene = default, CancellationToken cancellation = default) =>
            BorrowInstanceAsync(key, parent, scene, cancellation, reusable: true);

        private ResourceRequest<GameObject> BorrowInstanceAsync(string key, Transform parent, Scene scene,
            CancellationToken cancellation, bool reusable)
        {
            CheckAvailable();
            var source = reusable ? ResourceEventSource.ScopeRent : ResourceEventSource.ScopeInstantiate;
            var borrowRequest = new ResourceRequest<GameObject> { EventTrace = _system.BeginEvent(source, key, OwnerLabel) };
            var leaseRequest = _system.CreateInstanceAsync(key, parent, scene, cancellation, reusable, admitted =>
            {
                Track(borrowRequest, key, reusable ? nameof(RentAsync) : nameof(InstantiateAsync));
                borrowRequest.EventTrace = borrowRequest.EventTrace.WithLoad(admitted.EventTrace.Id);
                borrowRequest.Attach(() => admitted.Dispose(IsDisposed ? ResourceEventRole.ScopeClose : ResourceEventRole.Caller), () => admitted.Progress);
                _pendingInstances.Add(admitted);
                _pendingInstanceSweep ??= _system.AddTick(PrunePendingInstances);
            });
            borrowRequest.EventTrace = borrowRequest.EventTrace.WithLoad(leaseRequest.EventTrace.Id);
            if (borrowRequest.IsDone)
            {
                return borrowRequest;
            }
            leaseRequest.Completed += completed =>
            {
                try
                {
                    if (borrowRequest.IsDone || IsDisposed)
                    {
                        return;
                    }
                    if (completed.Status != ResourceRequestStatus.Succeeded)
                    {
                        if (completed.Status == ResourceRequestStatus.Canceled && completed.Cancellation.IsCancellationRequested)
                        {
                            borrowRequest.EventTrace = borrowRequest.EventTrace.WithRole(ResourceEventRole.Caller);
                        }
                        borrowRequest.SetFailure(completed.Status, completed.Error);
                        return;
                    }
                    var lease = completed.TakeResult();
                    try
                    {
                        Own(lease);
                        borrowRequest.ValidateBeforeTake = () =>
                        {
                            CheckBorrowAvailable();
                            if (!lease.IsValid)
                            {
                                throw new ResourceException(ResourceError.SessionUnavailable,
                                    "The scoped instance checkout ended before delivery: " + key);
                            }
                        };
                        borrowRequest.SetSuccess(lease.GameObject);
                    }
                    catch
                    {
                        lease.Discard();
                        throw;
                    }
                }
                catch (Exception error)
                {
                    ResourceSystem.Fail(borrowRequest, error);
                }
                finally
                {
                    completed.Dispose();
                    borrowRequest.NotifyCompletion();
                }
            };
            return borrowRequest;
        }

        /// <summary>加载并自动激活场景，由本作用域负责卸载。需延后激活时请改用独立场景租约。</summary>
        /// <param name="key">已登记的场景资源键。</param>
        /// <param name="mode">默认为 Additive，保留已有场景。Single 会替换当前场景。</param>
        /// <param name="cancellation">默认不主动取消。取消只结束交付，不能撤销已提交的原生场景切换。</param>
        /// <returns>成功时交付已激活场景的请求。无效模式或空键使请求失败。</returns>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
        /// <exception cref="ObjectDisposedException">作用域已开始关闭。</exception>
        /// <exception cref="ResourceException">资源会话当前不接受请求。</exception>
        public ResourceRequest<Scene> LoadSceneAsync(string key, LoadSceneMode mode = LoadSceneMode.Additive, CancellationToken cancellation = default)
        {
            CheckAvailable();
            var borrowRequest = new ResourceRequest<Scene> { EventTrace = _system.BeginEvent(ResourceEventSource.ScopeScene, key, OwnerLabel) };
            var leaseRequest = _system.LoadSceneCore(key, mode, activateOnLoad: true, priority: 100,
                cancellation, activationTimeoutSeconds: 30, onAdmitted: admitted =>
            {
                Track(borrowRequest, key, nameof(LoadSceneAsync));
                borrowRequest.EventTrace = borrowRequest.EventTrace.WithLoad(admitted.EventTrace.Id);
                borrowRequest.Attach(() => admitted.Dispose(IsDisposed ? ResourceEventRole.ScopeClose : ResourceEventRole.Caller), () => admitted.Progress);
                // 原生加载可能比业务等待更长。提交时就接管场景，关闭时才能等到迟到的场景卸载。
                var pendingLease = _system.GetPendingSceneLease(admitted);
                if (pendingLease != null)
                {
                    Own(pendingLease);
                }
            });
            borrowRequest.EventTrace = borrowRequest.EventTrace.WithLoad(leaseRequest.EventTrace.Id);
            if (borrowRequest.IsDone)
            {
                return borrowRequest;
            }
            leaseRequest.Completed += completed =>
            {
                try
                {
                    if (borrowRequest.IsDone || IsDisposed)
                    {
                        return;
                    }
                    if (completed.Status != ResourceRequestStatus.Succeeded)
                    {
                        if (completed.Status == ResourceRequestStatus.Canceled && completed.Cancellation.IsCancellationRequested)
                        {
                            borrowRequest.EventTrace = borrowRequest.EventTrace.WithRole(ResourceEventRole.Caller);
                        }
                        borrowRequest.SetFailure(completed.Status, completed.Error);
                        return;
                    }
                    var lease = completed.TakeResult();
                    try
                    {
                        if (((IResourceLease)lease).Scope == null)
                        {
                            Own(lease);
                        }
                        else if (!ReferenceEquals(((IResourceLease)lease).Scope, this))
                        {
                            throw new InvalidOperationException("Scene responsibility was transferred to another scope.");
                        }
                        borrowRequest.ValidateBeforeTake = () =>
                        {
                            CheckBorrowAvailable();
                            if (!lease.IsValid)
                            {
                                throw new ResourceException(ResourceError.SceneUnloaded,
                                    "The scoped scene ended before delivery: " + key);
                            }
                        };
                        borrowRequest.SetSuccess(lease.Scene);
                    }
                    catch
                    {
                        lease.Dispose();
                        throw;
                    }
                }
                catch (Exception error)
                {
                    ResourceSystem.Fail(borrowRequest, error);
                }
                finally
                {
                    completed.Dispose();
                    borrowRequest.NotifyCompletion();
                }
            };
            return borrowRequest;
        }

        /// <summary>在检测到场景对象被销毁时发起关闭。隐藏或停用对象不会触发关闭。</summary>
        /// <param name="owner">要跟随的场景对象。传入 null 或已销毁对象时立即发起关闭。</param>
        /// <returns>当前作用域，可重复绑定同一个存活对象。</returns>
        /// <exception cref="ArgumentException">传入的对象不属于有效场景，例如预制体资产。</exception>
        /// <exception cref="InvalidOperationException">未在 Unity 主线程调用，或试图改绑到另一个存活对象。</exception>
        /// <exception cref="ObjectDisposedException">作用域已开始关闭。</exception>
        /// <exception cref="ResourceException">资源会话当前不接受请求。</exception>
        public ResourceScope BindToDestroy(GameObject owner)
        {
            CheckAvailable();
            if (!owner)
            {
                Dispose();
                return this;
            }
            if (!owner.scene.IsValid())
            {
                throw new ArgumentException("Bind only to a scene object, not a prefab asset.", nameof(owner));
            }
            if (_isBound && !ReferenceEquals(_boundObject, owner))
            {
                throw new InvalidOperationException("A scope is already bound to another object.");
            }
            if (_isBound)
            {
                return this;
            }
            _isBound = true;
            _boundObject = owner;
            // 从未激活过的对象可能收不到 OnDestroy，改由资源系统在更新时检查 Unity 对象是否仍存活。
            _destroyBinding = _system.AddTick(() =>
            {
                if (!IsDisposed && !_boundObject)
                {
                    Dispose();
                }
            });
            return this;
        }

        /// <summary>停止接收新请求，结束未领取的借用，依次归还实例、卸载场景并释放资产。</summary>
        /// <returns>每次调用独立观察清理。成功时结果为 true，失败时 await 抛出 <see cref="ResourceException"/>。</returns>
        /// <remarks>
        /// 关闭进行中再次调用会等待同一轮清理。取消或释放观察请求不会中断清理。
        /// 失败后可再次调用以重试尚未结束的工作，作用域不会恢复接收新请求。
        /// </remarks>
        /// <exception cref="InvalidOperationException">未在 Unity 主线程调用。</exception>
        public ResourceRequest<bool> CloseAsync()
        {
            _system.CheckThread();
            if (_isSettled)
            {
                return ResourceSystem.Success(true);
            }
            var request = new ResourceRequest<bool>();
            _closeWaiters.Add(request);
            request.Attach(() => _closeWaiters.Remove(request), null);
            if (_isClosing)
            {
                return request;
            }
            _isClosing = true;
            IsDisposed = true;
            CloseError = null;
            _destroyBinding?.Dispose();
            _destroyBinding = null;
            _boundObject = null;
            _pendingInstanceSweep?.Dispose();
            _pendingInstanceSweep = null;
            // 取消等待会同步触发回调。先标记关闭并取出本轮请求，防止回调重新借用或改动遍历中的集合。
            var pending = _requests.ToArray();
            _requests.Clear();
            foreach (var waiting in pending)
            {
                waiting.DisposeFromScope();
            }
            _system.Run(CloseRoutine(), FinishClose);
            return request;
        }

        /// <summary>发起关闭并放弃等待。要确认清理结果或重试失败的清理，请使用 <see cref="CloseAsync"/>。</summary>
        /// <exception cref="InvalidOperationException">未在 Unity 主线程调用。</exception>
        public void Dispose()
        {
            var observer = CloseAsync();
            observer.Dispose();
        }

        private IEnumerator CloseRoutine()
        {
            // 请求取消时实例可能仍在创建或等待销毁。先等这些操作收尾，再释放场景和它们引用的资产。
            while (_pendingInstances.Any(request => _system.HasPendingInstanceRequest(request)))
            {
                yield return null;
            }
            _pendingInstances.Clear();
            var ordered = _leases.OrderBy(lease => lease switch
            {
                InstanceLease => 0,
                SceneLease => 1,
                _ => 2
            }).ToArray();
            var gates = ordered.OfType<SceneLease>().Where(scene => scene.HasActivationGate).ToArray();
            bool gatesOpened = gates.Length == 0;
            foreach (var lease in ordered)
            {
                if (lease.IsSettled)
                {
                    continue;
                }
                if (!gatesOpened && lease is SceneLease)
                {
                    // Unity 的激活门会阻塞同一原生队列中的其他卸载；只解除本 Scope 的门。
                    foreach (var scene in gates)
                    {
                        scene.ReleaseActivationGateForCleanup();
                    }
                    foreach (var scene in gates)
                    {
                        while (scene.HasActivationGate && scene.CleanupError == null)
                        {
                            yield return null;
                        }
                        if (scene.CleanupError != null)
                        {
                            throw scene.CleanupError;
                        }
                    }
                    gatesOpened = true;
                }
                ResourceRequest<bool> close;
                var budgeted = lease as IBudgetedResourceLease;
                if (budgeted != null)
                {
                    while (!_system.TryCloseBudgetedLease(budgeted, out close))
                    {
                        yield return null;
                        if (lease.IsSettled)
                        {
                            break;
                        }
                    }
                    if (close == null)
                    {
                        continue;
                    }
                }
                else
                {
                    close = lease.CloseAsync();
                }

                using (close)
                {
                    if (budgeted == null || !close.IsDone)
                    {
                        yield return close;
                    }
                    if (close.Status != ResourceRequestStatus.Succeeded)
                    {
                        var error = close.Error ?? new ResourceException(ResourceError.LoadFailed, "Lease cleanup did not succeed.");
                        if (lease is IResourceAssetLease && lease.IsSettled)
                        {
                            RecordAssetCleanupError(error);
                            continue;
                        }
                        throw error;
                    }
                    if (!lease.IsSettled)
                    {
                        throw new ResourceException(ResourceError.Busy, "Cleanup has not ended the owned responsibility.");
                    }
                }
            }
            while (_pendingAssetWork != 0)
            {
                yield return null;
            }
            if (_assetCleanupError != null)
            {
                var error = _assetCleanupError;
                _assetCleanupError = null;
                throw error;
            }
            _leases.Clear();
            _entries.Clear();
            _isSettled = true;
            _system.ScopeSettled(this);
            FinishClose(null);
        }

        private void PrunePendingInstances()
        {
            _pendingInstances.RemoveWhere(request => !_system.HasPendingInstanceRequest(request));
            if (_pendingInstances.Count != 0)
            {
                return;
            }
            _pendingInstanceSweep?.Dispose();
            _pendingInstanceSweep = null;
        }

        private void FinishClose(Exception error)
        {
            _isClosing = false;
            var cause = error == null ? null : ResourceSystem.Wrap(error);
            CloseError = cause;
            // 先给本轮所有观察者写入同一结果，再通知。首个回调可能立即重试，下一轮不能覆盖这次失败。
            var waiters = _closeWaiters.ToArray();
            _closeWaiters.Clear();
            foreach (var request in waiters)
            {
                if (cause == null)
                {
                    request.SetSuccess(true);
                }
                else
                {
                    request.SetFailure(ResourceRequestStatus.Failed, cause);
                }
            }
            foreach (var request in waiters)
            {
                request.NotifyCompletion();
            }
        }

        private ResourceRequest<T> Track<T>(ResourceRequest<T> request, string key, string operation)
        {
            _system.Track(request, key, OwnerLabel, operation);
            _requests.Add(request);
            request.OwnershipEnded += () => _requests.Remove(request);
            request.ValidateBeforeTake = CheckAvailable;
            return request;
        }

        private void CheckAvailable()
        {
            _system.CheckThread();
            if (IsDisposed)
            {
                throw new ObjectDisposedException(nameof(ResourceScope));
            }
            _system.RequireAvailable();
        }

        private void CheckBorrowAvailable()
        {
            CheckAvailable();
            if (_isBound && !_boundObject)
            {
                throw new ResourceException(ResourceError.SessionUnavailable, "The scoped borrow owner has been destroyed.");
            }
        }

        private sealed class Entry<T> where T : UnityEngine.Object
        {
            private readonly ResourceScope _scope;
            private readonly string _key;
            private readonly HashSet<ResourceRequest<T>> _waiting = new();
            private ResourceRequest<AssetLease<T>> _loadRequest;
            private AssetLease<T> _lease;
            internal bool Ready => _lease != null && _lease.IsValid;
            internal bool CanReuse => Ready || (_loadRequest != null && !_loadRequest.IsDone);
            internal T Value => _lease.Asset;
            internal Entry(ResourceScope scope, string key)
            {
                _scope = scope;
                _key = key;
            }
            internal void ReleaseStale()
            {
                try
                {
                    _lease?.Dispose();
                }
                catch (Exception error)
                {
                    _scope.RecordAssetCleanupError(error);
                    throw;
                }
                finally
                {
                    Remove();
                }
            }

            internal ResourceRequest<T> Wait(CancellationToken token, ResourceEventTrace trace)
            {
                var request = _scope.Track(new ResourceRequest<T>
                {
                    EventTrace = trace.WithLoad(_loadRequest?.EventTrace.Id ?? 0)
                }, _key, nameof(LoadAssetAsync));
                request.ValidateBeforeTake = CheckBorrow;
                if (Ready)
                {
                    _scope._system.BindCancellation(request, token);
                    if (!request.IsDone)
                    {
                        request.SetSuccess(Value);
                        request.NotifyCompletion();
                    }
                    return request;
                }
                _waiting.Add(request);
                request.Attach(() =>
                {
                    _waiting.Remove(request);
                    // 只有最后一个等待者离开才放弃共享请求。已就绪的租约继续留给同一作用域下次使用。
                    if (_waiting.Count == 0 && !Ready)
                    {
                        Remove();
                        _loadRequest?.Dispose(_scope.IsDisposed
                            ? ResourceEventRole.ScopeClose : ResourceEventRole.Caller);
                    }
                }, () => _loadRequest?.Progress ?? 0);
                _scope._system.BindCancellation(request, token);
                return request;
            }

            internal void Start()
            {
                if (_waiting.Count == 0)
                {
                    Remove();
                    return;
                }
                var load = _scope._system.BeginEvent(ResourceEventSource.ScopeAcquire, _key, _scope.OwnerLabel);
                load = load.WithLoad(load.Id);
                foreach (var request in _waiting)
                {
                    request.EventTrace = request.EventTrace.WithLoad(load.Id);
                }
                _loadRequest = _scope._system.AcquireAssetAsync<T>(_key, default, _scope, load);
                _loadRequest.Completed += done =>
                {
                    try
                    {
                        if (_scope.IsDisposed || _waiting.Count == 0)
                        {
                            return;
                        }
                        if (done.Status != ResourceRequestStatus.Succeeded)
                        {
                            Remove();
                            foreach (var request in _waiting.ToArray())
                            {
                                if (!request.IsDone && done.IsAssetContentFailure)
                                {
                                    request.MarkAssetContentFailure(done.Error, done.IsAssetLocationMissing);
                                }
                                request.SetFailure(done.Status, done.Error);
                                request.NotifyCompletion();
                            }
                            return;
                        }
                        var lease = done.TakeResult();
                        try
                        {
                            _lease = _scope.Own(lease);
                        }
                        catch
                        {
                            try
                            {
                                lease.Dispose();
                            }
                            catch (Exception releaseError)
                            {
                                _scope.RecordAssetCleanupError(releaseError);
                            }
                            throw;
                        }
                        foreach (var request in _waiting.ToArray())
                        {
                            if (_scope.IsDisposed || request.IsDone)
                            {
                                continue;
                            }
                            request.SetSuccess(Value);
                            request.NotifyCompletion();
                        }
                    }
                    catch (Exception error)
                    {
                        Remove();
                        var cause = ResourceSystem.Wrap(error);
                        var delivery = new ResourceException(cause.Kind, "The scoped asset could not be delivered.", cause,
                            cause.Address, cause.SourceId);
                        foreach (var request in _waiting.ToArray())
                        {
                            ResourceSystem.Fail(request, delivery);
                        }
                    }
                    finally
                    {
                        _waiting.Clear();
                        try
                        {
                            done.Dispose();
                        }
                        catch (Exception releaseError)
                        {
                            _scope.RecordAssetCleanupError(releaseError);
                        }
                    }
                };
            }

            private void CheckBorrow()
            {
                _scope.CheckBorrowAvailable();
                if (!Ready)
                {
                    throw new ResourceException(ResourceError.LoadFailed, "The scoped asset ended before delivery: " + _key);
                }
            }

            private void Remove()
            {
                var key = (_key, typeof(T));
                // 同键重试可能已经安装新条目，旧请求的迟到回调只能移除自己。
                if (_scope._entries.TryGetValue(key, out var entry) && ReferenceEquals(entry, this))
                {
                    _scope._entries.Remove(key);
                }
            }
        }
    }
}
