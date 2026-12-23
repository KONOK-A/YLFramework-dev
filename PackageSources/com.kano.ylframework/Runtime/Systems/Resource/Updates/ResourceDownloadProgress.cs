using System;

namespace YLFramework.Resource
{
    /// <summary>当前版本依赖准备所处的阶段。失败、取消和失效由请求的 Status 区分。</summary>
    public enum ResourcePreparationStage
    {
        /// <summary>定位业务键、核对现有文件或等待可用的下载信息。</summary>
        Preparing,
        /// <summary>正在下载。可用的字节统计取决于当前 Provider。</summary>
        Downloading,
        /// <summary>签名会话已收齐本轮所需字节，仍需验证或登记制品。</summary>
        Verifying,
        /// <summary>准备成功，不表示业务资产已加载。</summary>
        Completed
    }

    /// <summary>一次依赖准备的只读进度快照。从 <see cref="ResourcePreparationRequest.DownloadProgress"/> 取得。</summary>
    /// <remarks>统计本次依赖传输的内容字节，不含协议开销。并发请求可观察同一份传输，不能相加计费。</remarks>
    public readonly struct ResourceDownloadProgress
    {
        /// <summary>当前预计传输的总字节数，无法确定时为 null。断点失效改为整包下载时可能上调。</summary>
        public long? TotalBytes
        {
            get;
        }

        /// <summary>本次传输已收到的字节数，未知时为 null。签名续传不包含本次开始前已有的部分。</summary>
        public long? DownloadedBytes
        {
            get;
        }

        /// <summary>已下载字节占总量的比例，范围为 0～1。总量未知时为 null，达到 1 仍可能需要校验。</summary>
        public float? Percent
        {
            get
            {
                if (TotalBytes is not long total || DownloadedBytes is not long received)
                {
                    return null;
                }
                if (total == 0)
                {
                    return Stage == ResourcePreparationStage.Completed ? 1f : null;
                }
                return Math.Min(1f, (float)received / total);
            }
        }

        /// <summary>最后观测到的准备阶段。仅成功时为 Completed。</summary>
        public ResourcePreparationStage Stage
        {
            get;
        }

        internal ResourceDownloadProgress(long? totalBytes, long? downloadedBytes, ResourcePreparationStage stage)
        {
            TotalBytes = totalBytes;
            DownloadedBytes = downloadedBytes;
            Stage = stage;
        }
    }
}
