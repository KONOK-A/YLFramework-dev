using System;
using UnityEngine;
using YLFramework.Resource;

namespace YLFramework.DataAssets
{
    /// <summary>在 Unity 主线程等待配置加载。加载成功后，句柄会持有资产租约及可选的配置根登记。</summary>
    /// <typeparam name="T">通过资源系统取得的共享配置资产类型。</typeparam>
    /// <remarks>通过管理器或单例配置的 LoadAsync 取得。协程等待结束后检查 Status 和 IsValid，停止借读后由调用方释放，协程中断也须清理。</remarks>
    public sealed class ScriptableObjectAsset<T> : CustomYieldInstruction, IDisposable where T : ScriptableObject
    {
        private ResourceRequest<AssetLease<T>> _request;
        private AssetLease<T> _lease;
        private Action<T> _loaded;
        private Action _released;

        /// <summary>本次加载结果，取得资源后登记失败也记为失败。释放已完成句柄不改写此状态。</summary>
        public ResourceRequestStatus Status { get; private set; } = ResourceRequestStatus.Pending;
        /// <summary>资源请求或登记失败时的异常，未记录异常时为 null，取消请另查 Status。</summary>
        public Exception Error
        {
            get; private set;
        }
        /// <summary>本句柄是否已结束所有权，结束后不能再通过它访问资产。</summary>
        public bool IsDisposed
        {
            get; private set;
        }
        /// <summary>加载是否已成功、失败或取消；完成不代表资产仍可用。</summary>
        public bool IsDone => Status != ResourceRequestStatus.Pending;
        /// <summary>句柄未释放且所持资源租约仍有效时为真。</summary>
        public bool IsValid => !IsDisposed && _lease != null && _lease.IsValid;
        /// <summary>协程仅在加载未完成时继续等待，等待结束不会释放句柄。</summary>
        public override bool keepWaiting => !IsDone;
        /// <summary>在主线程借读成功取得的共享配置，句柄失效后停止使用资产和子条目。</summary>
        /// <exception cref="ObjectDisposedException">句柄已释放。</exception>
        /// <exception cref="InvalidOperationException">加载尚未成功或租约访问发生在非主线程。</exception>
        /// <exception cref="ResourceException">底层资源会话、引用或资产已失效。</exception>
        public T Asset
        {
            get
            {
                if (IsDisposed)
                {
                    throw new ObjectDisposedException(GetType().Name);
                }

                if (Status != ResourceRequestStatus.Succeeded)
                {
                    throw new InvalidOperationException("The ScriptableObject load has not succeeded.", Error);
                }

                return _lease.Asset;
            }
        }

        /// <summary>创建尚未启动、等待显式资源入口的加载句柄。</summary>
        internal ScriptableObjectAsset()
        {
        }

        /// <summary>登记生命周期责任并启动资源请求，成功取得租约后调用登记回调。</summary>
        internal void Start(ResourceSystem resource, ResourceAddress address, Action<T> onLoaded = null, Action onReleased = null)
        {
            if (resource == null)
            {
                throw new ArgumentNullException(nameof(resource));
            }

            _loaded = onLoaded;
            _released = onReleased;
            DataAssetLifetime.Track(this);
            try
            {
                var pending = resource.AcquireAssetAsync<T>(address);
                // 加载可能同步触发资产的 OnEnable 并重入清理。此时连已完成但未领取的结果也要交回请求。
                if (IsDisposed)
                {
                    pending.Dispose();
                    return;
                }
                _request = pending;
                _request.Completed += Complete;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>领取成功结果并执行登记，记录失败后结束本次请求持有。</summary>
        private void Complete(ResourceRequest<AssetLease<T>> completed)
        {
            if (IsDisposed)
            {
                return;
            }

            Status = completed.Status;
            Error = completed.Error;
            try
            {
                if (Status == ResourceRequestStatus.Succeeded)
                {
                    _lease = completed.TakeResult();
                    _loaded?.Invoke(_lease.Asset);
                }
            }
            catch (Exception error)
            {
                // 登记失败发生在领取租约之后，必须单独归还，释放请求不会再代为清理。
                Error = error;
                Status = ResourceRequestStatus.Failed;
                _lease?.Dispose();
                _lease = null;
            }
            finally
            {
                _loaded = null;
                completed.Completed -= Complete;
                completed.Dispose();
                _request = null;
            }
        }

        /// <summary>在主线程结束本次等待，撤销关联的配置登记并归还租约。重复调用无影响。</summary>
        /// <remarks>等待中释放会将本句柄标为取消，不取消其他消费者。释放前应停止使用借来的资产和条目。</remarks>
        public void Dispose()
        {
            if (IsDisposed)
            {
                return;
            }

            // 登记释放时会反向关闭加载句柄，先标为已释放，防止递归归还同一租约。
            IsDisposed = true;
            if (!IsDone)
            {
                Status = ResourceRequestStatus.Canceled;
            }

            var pending = _request;
            _request = null;
            var onReleased = _released;
            _released = null;
            _loaded = null;
            try
            {
                if (pending != null)
                {
                    pending.Completed -= Complete;
                    pending.Dispose();
                }
                onReleased?.Invoke();
            }
            finally
            {
                _lease?.Dispose();
                _lease = null;
                DataAssetLifetime.Untrack(this);
            }
        }
    }
}
