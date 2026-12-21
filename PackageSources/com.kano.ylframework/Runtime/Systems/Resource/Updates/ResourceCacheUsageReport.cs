using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace YLFramework.Resource
{
    /// <summary>标识本次报告所盘点的缓存归属。</summary>
    public enum ResourceCacheOwner
    {
        /// <summary>按应用和渠道管理的签名内容缓存。</summary>
        SignedContent,
        /// <summary>固定加密交付使用的独立本地缓存。</summary>
        FixedEncryptedDelivery
    }
    /// <summary>根据存放位置和文件用途划分的缓存条目种类。</summary>
    public enum ResourceCacheFileKind
    {
        /// <summary>下载或交付的内容制品。</summary>
        Artifact,
        /// <summary>描述一个内容版本的清单。</summary>
        VersionManifest,
        /// <summary>选择版本、跟踪事务或恢复状态所用的记录。</summary>
        ControlRecord,
        /// <summary>准备中的中间文件，包括可续传的下载片段。</summary>
        Temporary
    }
    /// <summary>本次观察对文件去留的判断，不授予删除权限。</summary>
    public enum ResourceCacheDisposition
    {
        /// <summary>至少存在一种已确认的保留原因。</summary>
        Retained,
        /// <summary>本轮观察符合清理条件，尚未执行删除。</summary>
        CleanupCandidate,
        /// <summary>证据不足，无法确认归属或决定去留。</summary>
        Undetermined
    }
    /// <summary>说明字节数是完整统计、已确认的下限还是无法确定。</summary>
    public enum ResourceCacheCertainty
    {
        /// <summary>无法确认完整总量，也没有可报告的正下限。</summary>
        Unknown,
        /// <summary>已确认部分文件的字节数，总量可能更大。</summary>
        ObservedLowerBound,
        /// <summary>本次观察范围内已完整统计，可为零。</summary>
        Exact
    }

    /// <summary>缓存文件需要保留的原因。多个原因可以按位组合。</summary>
    [Flags]
    public enum ResourceCacheRetention
    {
        /// <summary>未确认保留原因。是否可清理仍要查看 Disposition。</summary>
        None = 0,
        /// <summary>记录版本选择、准备或恢复状态的控制文件。</summary>
        ControlRecord = 1,
        /// <summary>当前生效版本引用了该文件。</summary>
        ActiveVersion = 2,
        /// <summary>用于恢复的上一版本仍引用该文件。</summary>
        PreviousVersion = 4,
        /// <summary>已经准备好、待启动选用的版本仍需该文件。</summary>
        ReadyVersion = 8,
        /// <summary>进程已固定使用的内容会话依赖该文件。</summary>
        FrozenSession = 16,
        /// <summary>文件仍被打开或占用。</summary>
        OpenHandle = 32,
        /// <summary>正在准备的内容仍需使用该路径。</summary>
        Preparation = 64,
        /// <summary>固定加密交付的描述文件仍列出该制品。</summary>
        DeliveryDescription = 128,
        /// <summary>已下载部分满足继续下载的条件。</summary>
        Resumable = 256
    }

    /// <summary>逻辑文件字节数及其可信程度。未知时 Bytes 为 null。</summary>
    public readonly struct ResourceCacheByteCount
    {
        internal ResourceCacheByteCount(long bytes, bool complete)
        {
            if (complete)
            {
                Certainty = ResourceCacheCertainty.Exact;
            }
            else
            {
                Certainty = bytes > 0 ? ResourceCacheCertainty.ObservedLowerBound : ResourceCacheCertainty.Unknown;
            }
            Bytes = Certainty == ResourceCacheCertainty.Unknown ? null : bytes;
        }

        /// <summary>已确认的逻辑字节数。无法确定时为 null，不能按零处理。</summary>
        public long? Bytes
        {
            get;
        }
        /// <summary>该计数的完整程度，决定能否当作总量使用。</summary>
        public ResourceCacheCertainty Certainty
        {
            get;
        }
    }

    /// <summary>缓存根内的单个文件。仅归属已确认的文件进入汇总。</summary>
    public sealed class ResourceCacheFileUsage
    {
        internal ResourceCacheFileUsage(string relativePath, ResourceCacheFileKind kind, long? bytes,
            bool ownershipConfirmed, ResourceCacheDisposition disposition, ResourceCacheRetention retention)
        {
            RelativePath = relativePath;
            Kind = kind;
            Bytes = bytes;
            IsOwnershipConfirmed = ownershipConfirmed;
            Disposition = disposition;
            Retention = retention;
        }

        /// <summary>相对于报告缓存根的路径。</summary>
        public string RelativePath
        {
            get;
        }
        /// <summary>按文件在缓存中的用途划分的类别。</summary>
        public ResourceCacheFileKind Kind
        {
            get;
        }
        /// <summary>文件逻辑长度，单位为字节。无法读取或观察期间发生变化时可为 null。</summary>
        public long? Bytes
        {
            get;
        }
        /// <summary>是否能确认文件属于本次盘点范围。未确认的条目不计入字节汇总。</summary>
        public bool IsOwnershipConfirmed
        {
            get;
        }
        /// <summary>采样时的保留、候选清理或无法判断状态。</summary>
        public ResourceCacheDisposition Disposition
        {
            get;
        }
        /// <summary>本次确定的保留原因，可同时包含多个标记。</summary>
        public ResourceCacheRetention Retention
        {
            get;
        }
    }

    /// <summary>对应用自有缓存的只读观察。候选仅说明观察时的去留。</summary>
    public sealed class ResourceCacheUsageReport
    {
        internal ResourceCacheUsageReport(ResourceCacheOwner owner, string root, string application, string channel,
            DateTimeOffset observedAtUtc, ResourceCacheFileUsage[] files, string[] issues,
            ResourceCacheByteCount owned, ResourceCacheByteCount retained, ResourceCacheByteCount cleanupCandidates,
            ResourceCacheByteCount undetermined)
        {
            Owner = owner;
            Root = root;
            Application = application;
            Channel = channel;
            ObservedAtUtc = observedAtUtc;
            Files = Array.AsReadOnly(files);
            Issues = Array.AsReadOnly(issues);
            Owned = owned;
            Retained = retained;
            CleanupCandidates = cleanupCandidates;
            Undetermined = undetermined;
        }

        /// <summary>本次统计覆盖的缓存类型。</summary>
        public ResourceCacheOwner Owner
        {
            get;
        }
        /// <summary>被盘点的本地缓存根目录。</summary>
        public string Root
        {
            get;
        }
        /// <summary>签名内容的应用标识，固定加密交付未指定时为 null。</summary>
        public string Application
        {
            get;
        }
        /// <summary>签名内容的发布渠道，固定加密交付未指定时为 null。</summary>
        public string Channel
        {
            get;
        }
        /// <summary>完成初次读取、开始复核文件变化时的 UTC 时间。</summary>
        public DateTimeOffset ObservedAtUtc
        {
            get;
        }
        /// <summary>按相对路径排序的文件明细，含归属未确认的条目。</summary>
        public IReadOnlyList<ResourceCacheFileUsage> Files
        {
            get;
        }
        /// <summary>影响读取、归属或去留判断的路径及原因。</summary>
        public IReadOnlyList<string> Issues
        {
            get;
        }
        /// <summary>归属已确认的文件逻辑字节数，包含去留未定的文件。</summary>
        public ResourceCacheByteCount Owned
        {
            get;
        }
        /// <summary>确认需要保留的文件逻辑字节数。</summary>
        public ResourceCacheByteCount Retained
        {
            get;
        }
        /// <summary>观察时符合清理条件的文件逻辑字节数，实际清理前仍须重新判断。</summary>
        public ResourceCacheByteCount CleanupCandidates
        {
            get;
        }
        /// <summary>归属已确认但尚不能判断去留的文件逻辑字节数。</summary>
        public ResourceCacheByteCount Undetermined
        {
            get;
        }

        /// <summary>说明统计范围之外的安装内容、外部文件和官方缓存等数据。</summary>
        public string Exclusions => Owner == ResourceCacheOwner.SignedContent
            ? "Installed content, external files and the official Unity cache."
            : "Installed content, signed content storage, external files and the official Unity cache.";
    }

    internal sealed class ResourceCacheUsageScan : IDisposable
    {
        internal readonly struct Classification
        {
            internal Classification(bool owned, ResourceCacheRetention retention, bool canRemove = false)
            {
                Owned = owned;
                Retention = retention;
                if (!owned)
                {
                    Disposition = ResourceCacheDisposition.Undetermined;
                }
                else if (retention != ResourceCacheRetention.None)
                {
                    Disposition = ResourceCacheDisposition.Retained;
                }
                else
                {
                    Disposition = canRemove
                        ? ResourceCacheDisposition.CleanupCandidate
                        : ResourceCacheDisposition.Undetermined;
                }
            }

            internal bool Owned
            {
                get;
            }
            internal ResourceCacheRetention Retention
            {
                get;
            }
            internal ResourceCacheDisposition Disposition
            {
                get;
            }
        }

        private readonly string _root;
        private readonly CancellationToken _cancellation;
        private readonly List<IDisposable> _pins = new();
        private readonly List<string> _issues = new();
        private readonly List<(ResourceCacheFileUsage Usage, Func<bool> Unchanged)> _files = new();
        private bool _isInventoryIncomplete;

        internal ResourceCacheUsageScan(string root, CancellationToken cancellation)
        {
            _root = root;
            _cancellation = cancellation;
        }

        internal bool PinDirectory(string directory)
        {
            _cancellation.ThrowIfCancellationRequested();
            try
            {
                _pins.Add(ResourceContentFileIO.PinDirectory(directory, create: false));
                return true;
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch (Exception error) when (IsObservationFailure(error))
            {
                Issue(directory, error.Message, inventory: true);
                return false;
            }
        }

        internal void Issue(string path, string detail, bool inventory = false)
        {
            _issues.Add($"{Relative(path)}: {detail}");
            _isInventoryIncomplete |= inventory;
        }

        internal void ReadFiles(string directory, Func<string, ResourceCacheFileKind?> getKind,
            Func<string, ResourceCacheFileKind, Classification> classify)
        {
            try
            {
                foreach (string path in Directory.EnumerateFileSystemEntries(directory))
                {
                    _cancellation.ThrowIfCancellationRequested();
                    var kind = getKind(Path.GetFileName(path));
                    if (kind.HasValue)
                    {
                        InspectFile(path, kind.Value, classify);
                    }
                }
            }
            catch (Exception error) when (IsObservationFailure(error))
            {
                Issue(directory, error.Message, inventory: true);
            }
        }

        private void InspectFile(string path, ResourceCacheFileKind kind, Func<string, ResourceCacheFileKind, Classification> classify)
        {
            long? bytes = null;
            Func<bool> unchanged = null;
            Classification classification = default;
            try
            {
                var stamp = ResourceContentFileIO.ReadFileStamp(path);
                bytes = stamp.Length;
                unchanged = () => stamp == ResourceContentFileIO.ReadFileStamp(path);
                classification = classify(path, kind);
            }
            catch (Exception error) when (IsObservationFailure(error))
            {
                Issue(path, error.Message);
            }

            _files.Add((new ResourceCacheFileUsage(Relative(path), kind, bytes, classification.Owned,
                classification.Owned ? classification.Disposition : ResourceCacheDisposition.Undetermined,
                classification.Retention), unchanged));
        }

        internal ResourceCacheUsageReport Complete(ResourceCacheOwner owner, string application = null, string channel = null,
            bool stableReferences = true)
        {
            // 以两轮文件状态读取之间的时间作为共同观察点，复核时已变化的条目不能沿用旧长度或去留判断。
            var observedAt = DateTimeOffset.UtcNow;
            var files = new List<ResourceCacheFileUsage>(_files.Count);
            long owned = 0;
            long retained = 0;
            long candidates = 0;
            long undetermined = 0;
            bool ownedComplete = !_isInventoryIncomplete;
            bool retainedComplete = ownedComplete;
            bool candidatesComplete = ownedComplete;
            bool undeterminedComplete = ownedComplete;
            foreach (var (observed, unchanged) in _files)
            {
                _cancellation.ThrowIfCancellationRequested();
                bool fileUnchanged = unchanged == null || StillObserved(observed, unchanged);
                bool control = observed.Kind == ResourceCacheFileKind.ControlRecord;
                var usage = fileUnchanged && (stableReferences || control) ? observed :
                    new ResourceCacheFileUsage(observed.RelativePath, observed.Kind,
                        fileUnchanged ? observed.Bytes : null, fileUnchanged && observed.IsOwnershipConfirmed,
                        ResourceCacheDisposition.Undetermined, ResourceCacheRetention.None);
                files.Add(usage);
                if (!usage.IsOwnershipConfirmed || !usage.Bytes.HasValue)
                {
                    retainedComplete = false;
                    ownedComplete = false;
                    if (!control)
                    {
                        undeterminedComplete = false;
                        candidatesComplete = false;
                    }
                    continue;
                }

                long bytes = usage.Bytes.Value;
                owned = checked(owned + bytes);
                switch (usage.Disposition)
                {
                    case ResourceCacheDisposition.Retained:
                        retained = checked(retained + bytes);
                        break;
                    case ResourceCacheDisposition.CleanupCandidate:
                        candidates = checked(candidates + bytes);
                        break;
                    default:
                        undetermined = checked(undetermined + bytes);
                        retainedComplete = false;
                        candidatesComplete = false;
                        break;
                }
            }

            return new ResourceCacheUsageReport(owner, _root, application, channel, observedAt,
                files.OrderBy(file => file.RelativePath, StringComparer.Ordinal).ToArray(), _issues.ToArray(),
                new ResourceCacheByteCount(owned, ownedComplete), new ResourceCacheByteCount(retained, retainedComplete),
                new ResourceCacheByteCount(candidates, candidatesComplete), new ResourceCacheByteCount(undetermined, undeterminedComplete));
        }

        private bool StillObserved(ResourceCacheFileUsage usage, Func<bool> unchanged)
        {
            try
            {
                if (unchanged())
                {
                    return true;
                }
                _issues.Add($"{usage.RelativePath}: The file changed during inspection.");
            }
            catch (Exception error) when (IsObservationFailure(error))
            {
                _issues.Add($"{usage.RelativePath}: {error.Message}");
            }
            return false;
        }

        private string Relative(string path) => Path.GetRelativePath(_root, path).Replace('\\', '/');

        internal static bool IsObservationFailure(Exception error) => error is IOException or UnauthorizedAccessException or
            InvalidDataException or FormatException or System.Security.Cryptography.CryptographicException;

        public void Dispose()
        {
            for (int index = _pins.Count - 1; index >= 0; index--)
            {
                _pins[index].Dispose();
            }
        }
    }
}
