using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace YLFramework.Resource
{
    public sealed partial class ResourceSystem
    {
        /// <summary>按地址或标签显式准备当前版本的全部依赖，不加载业务资产、不切换 Catalog。</summary>
        /// <param name="keys">至少一个非空白的精确业务键或标签。调用时按原大小写去重，每个键都必须能定位。</param>
        /// <param name="cancellation">默认不主动取消。取消本次等待，不撤销已经验证的文件。</param>
        /// <returns>可等待一次的请求。成功时交付 true，不取得业务租约。用协程时应在领取后释放请求。</returns>
        /// <remarks>
        /// 在 Unity 主线程调用并观察。普通交付由 Addressables 下载依赖并集，取消后仍归还本次官方句柄。
        /// 签名会话补齐冻结清单中的制品和依赖，取消时也请求中止本轮传输。预计下载量为零仍可调用。
        /// 固定加密交付中需要先按扩展要求准备远端缓存。准备成功不保证业务资产可以解密或加载。
        /// </remarks>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
        /// <exception cref="ResourceException">等待时输入无效、键缺失、存储忙、准备失败或会话已结束。</exception>
        /// <exception cref="OperationCanceledException">通过 await 等待时，本次请求被取消。</exception>
        public ResourcePreparationRequest PrepareDependenciesAsync(IEnumerable<string> keys,
            CancellationToken cancellation = default)
        {
            CheckThread();
            var request = new ResourcePreparationRequest { EventTrace = BeginEvent(ResourceEventSource.Download) };
            try
            {
                RequireAvailable();
                if (!TryTrackFrozenKeys(request, keys, out var frozen))
                {
                    return request;
                }
                BindCancellation(request, cancellation);
                if (!request.IsDone)
                {
                    var updates = _startup.ContentUpdates;
                    var preparation = updates == null
                        ? PrepareOfficialDependencies(request, frozen)
                        : PrepareSignedDependencies(request, updates, frozen);
                    Run(preparation, error => Fail(request, error));
                }
            }
            catch (Exception error)
            {
                Fail(request, error);
            }
            return request;
        }

        private IEnumerator PrepareOfficialDependencies(ResourcePreparationRequest request, string[] keys)
        {
            if (request.IsDone)
            {
                yield break;
            }
            RequireAvailable();
            // 官方 Union 允许个别键缺失。逐键检查，再将已定位的结果交给官方合并依赖。
            var locations = new List<IResourceLocation>();
            foreach (var key in keys)
            {
                int before = locations.Count;
                foreach (var locator in Addressables.ResourceLocators)
                {
                    if (locator.Locate(key, typeof(object), out var matches))
                    {
                        locations.AddRange(matches);
                    }
                    if (request.IsDone)
                    {
                        yield break;
                    }
                }
                if (locations.Count == before)
                {
                    throw new ResourceException(ResourceError.AddressNotFound, "No resource location exists for: " + key);
                }
            }
            yield return ObserveDelivery(request, () => Addressables.DownloadDependenciesAsync(locations, false)
                .Convert<IList<IAssetBundleResource>>(), _ => true, ownsReturnedHandle: true,
                sampleDownload: request.SampleOfficial);
        }

        private IEnumerator PrepareSignedDependencies(ResourcePreparationRequest request,
            ResourceContentUpdates updates, string[] keys)
        {
            if (request.IsDone)
            {
                yield break;
            }
            RequireAvailable();
            using var cancellation = new CancellationTokenSource();
            var tracker = new ResourceDownloadTracker();
            request.Attach(cancellation.Cancel, () => request.DownloadProgress.Percent ?? 0f);
            var task = updates.PrepareActiveKeysAsync(keys, tracker, cancellation.Token);
            // 请求可以先结束，停止流程仍须等写者锁、传输和校验任务全部收尾。
            while (!task.IsCompleted)
            {
                request.SampleSigned(tracker);
                yield return null;
            }
            request.SampleSigned(tracker);
            task.GetAwaiter().GetResult();
            if (request.IsDone)
            {
                yield break;
            }
            RequireAvailable();
            request.SetSuccess(true);
            request.NotifyCompletion();
        }
    }
}
