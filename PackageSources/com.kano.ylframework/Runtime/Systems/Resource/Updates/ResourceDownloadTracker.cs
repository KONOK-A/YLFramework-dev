namespace YLFramework.Resource
{
    /// <summary>签名文件任务单写、主线程读取。只统计本轮正文，磁盘预留和已有断点不计入流量。</summary>
    internal sealed class ResourceDownloadTracker
    {
        private readonly object _gate = new();
        private long? _total;
        private long _received;

        internal void Begin(long bytes)
        {
            lock (_gate)
            {
                _total = bytes;
            }
        }

        internal void RestartFile(long discardedOffset)
        {
            lock (_gate)
            {
                // 服务器不能续传时改取整份文件。已经接收的分段仍占用本次网络传输量。
                _total = checked(_total + discardedOffset);
            }
        }

        internal void Receive(int bytes)
        {
            lock (_gate)
            {
                _received = checked(_received + bytes);
            }
        }

        internal ResourceDownloadProgress Read()
        {
            lock (_gate)
            {
                if (!_total.HasValue)
                {
                    return default;
                }
                var stage = _total == _received ? ResourcePreparationStage.Verifying : ResourcePreparationStage.Downloading;
                return new ResourceDownloadProgress(_total, _received, stage);
            }
        }
    }
}
