using System;
using UnityEngine;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace YLFramework.Resource
{
    /// <summary>通过 <see cref="ResourceSystem.PrepareDependenciesAsync"/> 取得的当前版本依赖准备请求。</summary>
    /// <remarks>在 Unity 主线程等待或取消。await 自动领取并关闭请求，协程需自行领取结果和释放请求。</remarks>
    public sealed class ResourcePreparationRequest : ResourceRequest<bool>
    {
        private ResourceDownloadProgress _download;
        private bool _hasSamplingFailed;

        internal ResourcePreparationRequest()
        {
        }

        /// <summary>在 Unity 主线程读取最近一次更新的字节进度，不触发新的查询。终态后保留最后一份快照。</summary>
        /// <remarks>
        /// 官方操作在首次和成功交付前即时采样，在途采样间隔约为 0.1 秒。Provider 未提供有效总量时比例未知。
        /// 读取下载统计发生异常时，本请求停止采样，字节数与比例恢复为未知，底层操作继续。
        /// 此时 Progress 保持最后的操作进度，成功时仍为 1。判断成功请等待请求或读取 Status。
        /// </remarks>
        /// <exception cref="System.InvalidOperationException">未在接受请求的 Unity 主线程读取。</exception>
        public ResourceDownloadProgress DownloadProgress
        {
            get
            {
                CheckThread();
                if (Status == ResourceRequestStatus.Succeeded)
                {
                    return new ResourceDownloadProgress(_download.TotalBytes, _download.DownloadedBytes,
                        ResourcePreparationStage.Completed);
                }
                return _download;
            }
        }

        internal void SampleOfficial(AsyncOperationHandle handle)
        {
            if (IsDone || _hasSamplingFailed)
            {
                return;
            }

            DownloadStatus status;
            try
            {
                status = handle.GetDownloadStatus();
            }
            catch (Exception error)
            {
                // 统计失败不能提前结束官方操作或覆盖其结果。诊断仅记录异常类型，避免带出请求地址。
                _hasSamplingFailed = true;
                if (!IsDone)
                {
                    // 部分官方组合操作读取 PercentComplete 时也会重新调用同一个 Provider。
                    SetProgressReader(null);
                    _download = new ResourceDownloadProgress(null, null, ResourcePreparationStage.Downloading);
                }
                Debug.LogWarning($"Resource download progress unavailable ({error.GetType().Name}).");
                return;
            }
            // Provider 在读取进度时可以重入取消或结束会话。
            if (!IsDone)
            {
                // 多个 Provider 的数字由官方相加，未知总量的子项可能只贡献已收字节。
                long? total = status.TotalBytes > 0 && status.TotalBytes >= status.DownloadedBytes
                    ? status.TotalBytes : null;
                long? received = status.DownloadedBytes >= 0 && (total.HasValue || status.DownloadedBytes > 0)
                    ? status.DownloadedBytes : null;
                _download = new ResourceDownloadProgress(total, received, ResourcePreparationStage.Downloading);
            }
        }

        internal void SampleSigned(ResourceDownloadTracker tracker)
        {
            if (!IsDone)
            {
                _download = tracker.Read();
            }
        }
    }
}
