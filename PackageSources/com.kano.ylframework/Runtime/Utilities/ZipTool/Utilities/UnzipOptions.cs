namespace YLFramework.Compression
{
    /// <summary>限制批量解压的条目数、单条目大小和解压总量。0 表示不限，恰好达到上限仍允许。</summary>
    /// <remarks>
    /// 带配额的批量解压入口在预扫描和复制时执行限制。传入负数上限会抛出 <see cref="System.ArgumentOutOfRangeException"/>。
    /// 单条目提取、字节数组读取和条目流不受这些配额约束。
    /// <para>网络下载可从 <see cref="ForNetworkDownloads"/> 预设开始调整。限制解压量不能验证文件来源。</para>
    /// </remarks>
    public sealed class UnzipOptions
    {
        /// <summary>
        /// 文件元数据总大小及复制阶段累计处理字节数上限；跳过的已存在文件按元数据计入，0 = 不限制。
        /// </summary>
        public long MaxTotalUncompressedBytes
        {
            get; set;
        }

        /// <summary>
        /// 单条目解压后字节数上限；0 = 不限制。
        /// </summary>
        public long MaxEntryUncompressedBytes
        {
            get; set;
        }

        /// <summary>
        /// 条目总数上限（含目录条目）；0 = 不限制。
        /// </summary>
        public int MaxEntryCount
        {
            get; set;
        }

        /// <summary>为网络下载归档创建带上限的批量解压配置。</summary>
        /// <returns>独立可调的新实例，限制总量为 4 GiB、单文件为 1 GiB、条目总数为 10 万。</returns>
        public static UnzipOptions ForNetworkDownloads()
        {
            return new UnzipOptions
            {
                MaxTotalUncompressedBytes = 4L * 1024 * 1024 * 1024,
                MaxEntryUncompressedBytes = 1L * 1024 * 1024 * 1024,
                MaxEntryCount = 100000,
            };
        }
    }
}
