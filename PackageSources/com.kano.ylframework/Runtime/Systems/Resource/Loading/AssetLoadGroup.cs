using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace YLFramework.Resource
{
    /// <summary>同一使用方的一组独立资产请求。登记回调返回 true 时才接管本次租约。</summary>
    internal sealed class AssetLoadGroup<T> where T : UnityEngine.Object
    {
        private readonly HashSet<ResourceRequest<AssetLease<T>>> _pendingRequests = new();
        private readonly Func<AssetLease<T>, bool> _tryRegister;
        private readonly string _cancellationMessage;

        internal int Generation
        {
            get; private set;
        }

        internal AssetLoadGroup(Func<AssetLease<T>, bool> tryRegister, string cancellationMessage)
        {
            _tryRegister = tryRegister;
            _cancellationMessage = cancellationMessage;
        }

        internal T Load(ResourceSystem resources, ResourceAddress address, string coldMessage)
        {
            if (resources == null)
            {
                throw new ArgumentNullException(nameof(resources));
            }

            int generation = Generation;
            if (!resources.TryAcquireLoaded<T>(address, out var lease))
            {
                throw new ResourceException(ResourceError.InProgress, coldMessage + address.ToKey());
            }
            return Register(lease, generation);
        }

        internal async Task<T> LoadAsync(ResourceSystem resources, ResourceAddress address)
        {
            int generation = Generation;
            using var request = resources.AcquireAssetAsync<T>(address);
            // 请求创建期间若发生关闭，它尚未进入取消快照，由本次 using 结算。
            RequireCurrent(generation);
            _pendingRequests.Add(request);
            try
            {
                return Register(await request, generation);
            }
            finally
            {
                _pendingRequests.Remove(request);
            }
        }

        private T Register(AssetLease<T> lease, int generation)
        {
            bool accepted = false;
            try
            {
                RequireCurrent(generation);
                var root = lease.Asset;
                // 登记回调可能同时结束本轮使用。已接管的租约由登记方清理，旧请求仍不能返回刚失效的对象。
                accepted = _tryRegister(lease);
                RequireCurrent(generation);
                return root;
            }
            finally
            {
                if (!accepted)
                {
                    lease.Dispose();
                }
            }
        }

        internal void RequireCurrent(int generation)
        {
            if (generation != Generation)
            {
                throw new OperationCanceledException(_cancellationMessage);
            }
        }

        internal void CancelAll(List<Exception> errors)
        {
            Generation++;
            if (_pendingRequests.Count == 0)
            {
                return;
            }

            // 取消会同步执行等待续体。先摘下旧批次，避免再次进入时影响新请求。
            var snapshot = new List<ResourceRequest<AssetLease<T>>>(_pendingRequests);
            _pendingRequests.Clear();
            foreach (var request in snapshot)
            {
                try
                {
                    request.Cancel();
                }
                catch (Exception error)
                {
                    errors.Add(error);
                }
            }
        }
    }
}
