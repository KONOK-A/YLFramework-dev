using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;

namespace YLFramework.Resource
{
    /// <summary>记录 YL 资源服务跟踪的请求、租约、缓存和清理状态。快照不延长资产寿命，也不统计 Addressables 的全部引用。</summary>
    public sealed class ResourceDiagnosticsReport
    {
        /// <summary>本次值快照的 UTC 时间。</summary>
        public DateTime CapturedAtUtc
        {
            get;
        }
        /// <summary>采样时资源服务的运行状态。</summary>
        public ResourceSystemState State
        {
            get;
        }
        /// <summary>本服务当前登记的租约数，包括内部持有的租约。</summary>
        public int LeaseCount => Leases.Count;
        /// <summary>仍登记在本服务中的资源作用域数量。</summary>
        public int ScopeCount => Scopes.Count;
        /// <summary>仍由服务跟踪的请求数，包含成功但尚未领取结果的请求。</summary>
        public int RequestCount => Requests.Count;
        /// <summary>服务仍需逐帧推进的工作项数，与 Addressables 的操作总数分开统计。</summary>
        public int PendingWorkCount
        {
            get;
        }
        /// <summary>调用方停止等待后，服务仍需等待底层操作结束才能释放的引用数。</summary>
        public int DrainingHandleCount => DrainingHandles.Count;
        /// <summary>无对象引用的租约明细。</summary>
        public IReadOnlyList<ResourceLeaseDiagnostics> Leases
        {
            get;
        }
        /// <summary>无对象引用的 Scope 明细。</summary>
        public IReadOnlyList<ResourceScopeDiagnostics> Scopes
        {
            get;
        }
        /// <summary>本服务跟踪的请求，包括已完成但还未转交结果的请求。</summary>
        public IReadOnlyList<ResourceRequestDiagnostics> Requests
        {
            get;
        }
        /// <summary>本服务管理的实例缓存，包括已退休但尚未清理完的缓存。</summary>
        public IReadOnlyList<ResourcePoolDiagnostics> Pools
        {
            get;
        }
        /// <summary>由本服务持有的场景加载与卸载记录，不覆盖其他 Unity 场景。</summary>
        public IReadOnlyList<ResourceSceneDiagnostics> Scenes
        {
            get;
        }
        /// <summary>调用者停止等待后，服务仍需等底层操作完成才能释放的引用。</summary>
        public IReadOnlyList<ResourceDrainDiagnostics> DrainingHandles
        {
            get;
        }
        /// <summary>本服务在清理时记录的异常文本，具体作用域和场景还可查各自的错误字段。</summary>
        public IReadOnlyList<string> Errors
        {
            get;
        }

        // 即使没有租约，冻结中的零条记录也不能解释为已经检查过阻塞。
        internal bool HasShutdownAssessment
        {
            get;
        }
        internal int ShutdownBlockerCount
        {
            get;
        }

        internal ResourceDiagnosticsReport(ResourceSystemState state, int work,
            IEnumerable<ResourceLeaseDiagnostics> leases = null, IEnumerable<ResourceScopeDiagnostics> scopes = null,
            IEnumerable<string> errors = null, IEnumerable<ResourceRequestDiagnostics> requests = null,
            IEnumerable<ResourcePoolDiagnostics> pools = null, IEnumerable<ResourceSceneDiagnostics> scenes = null,
            IEnumerable<ResourceDrainDiagnostics> drains = null,
            bool hasShutdownAssessment = false)
        {
            CapturedAtUtc = DateTime.UtcNow;
            State = state;
            PendingWorkCount = work;
            Leases = Copy(leases);
            HasShutdownAssessment = hasShutdownAssessment;
            if (HasShutdownAssessment)
            {
                foreach (var lease in Leases)
                {
                    if (lease.BlocksShutdown)
                    {
                        ShutdownBlockerCount++;
                    }
                }
            }
            Scopes = Copy(scopes);
            Errors = Copy(errors);
            Requests = Copy(requests);
            Pools = Copy(pools);
            Scenes = Copy(scenes);
            DrainingHandles = Copy(drains);
        }

        internal static ReadOnlyCollection<T> Copy<T>(IEnumerable<T> values) => new List<T>(values ?? Array.Empty<T>()).AsReadOnly();
    }

    /// <summary>记录采样时的请求编号和状态，不保留请求对象本身。</summary>
    public readonly struct ResourceRequestDiagnostics
    {
        /// <summary>当前服务内分配的请求编号，可与录制事件中的诊断编号对照。</summary>
        public int Id
        {
            get;
        }
        /// <summary>发起请求的资源操作名称。</summary>
        public string Operation
        {
            get;
        }
        /// <summary>请求登记时的资源键或批量键说明，未登记时为 null。</summary>
        public string Key
        {
            get;
        }
        /// <summary>发起请求的业务标签，未提供时为 null。</summary>
        public string Owner
        {
            get;
        }
        /// <summary>采样时的等待状态，成功不代表结果已领取。</summary>
        public ResourceRequestStatus Status
        {
            get;
        }
        /// <summary>请求记录的资源异常文本，没有异常时为 null。</summary>
        public string Error
        {
            get;
        }

        internal ResourceRequestDiagnostics(int id, (string Operation, string Key, string Owner) identity, ResourceRequestStatus status, string error)
        {
            Id = id;
            Operation = identity.Operation;
            Key = identity.Key;
            Owner = identity.Owner;
            Status = status;
            Error = error;
        }
    }

    /// <summary>一个预制体缓存的实例分布与未结束的操作。</summary>
    public readonly struct ResourcePoolDiagnostics
    {
        /// <summary>缓存使用的预制体键。</summary>
        public string Key
        {
            get;
        }
        /// <summary>决定缓存是否随绑定场景卸载的寿命策略。</summary>
        public InstanceCachePolicy Policy
        {
            get;
        }
        /// <summary>绑定场景的名称，无有效绑定场景时为 null。</summary>
        public string Scene
        {
            get;
        }
        /// <summary>缓存是否已拒绝新借用。退休后仍可能有实例在外使用。</summary>
        public bool IsRetired
        {
            get;
        }
        /// <summary>仍存活的闲置实例数。已退休的缓存计为零。</summary>
        public int IdleCount
        {
            get;
        }
        /// <summary>仍存活且处在借出状态的实例数，不按 GameObject 激活状态统计。</summary>
        public int ActiveCount
        {
            get;
        }
        /// <summary>已在销毁或对象已消失、尚待移出缓存记录的实例数。</summary>
        public int CleanupCount
        {
            get;
        }
        /// <summary>采样时仍未退出的缓存操作数，包括回调重入产生的操作。</summary>
        public int Transitions
        {
            get;
        }

        internal ResourcePoolDiagnostics(string key, InstanceCachePolicy policy, string scene, bool retired, int idle, int active, int cleanup, int transitions)
        {
            Key = key;
            Policy = policy;
            Scene = scene;
            IsRetired = retired;
            IdleCount = idle;
            ActiveCount = active;
            CleanupCount = cleanup;
            Transitions = transitions;
        }
    }

    /// <summary>一次场景加载的序号与原生状态快照，不保留场景对象或句柄。</summary>
    public readonly struct ResourceSceneDiagnostics
    {
        /// <summary>所属服务分配的加载序号，对应 SceneLease.LoadSequence。</summary>
        public long Sequence
        {
            get;
        }
        /// <summary>发起本次场景加载的原始键。</summary>
        public string Key
        {
            get;
        }
        /// <summary>接管租约的作用域标签，未转交时为 null。</summary>
        public string Owner
        {
            get;
        }
        /// <summary>采样时的加载、激活、关闭或失败阶段，供诊断显示。</summary>
        public string State
        {
            get;
        }
        /// <summary>已确认的场景名称，尚未取得或场景无效时为 null。</summary>
        public string Scene
        {
            get;
        }
        /// <summary>原生场景有效且 Unity 报告已加载，不表示租约仍可交付。</summary>
        public bool IsLoaded
        {
            get;
        }
        /// <summary>最近记录的场景操作异常文本，无错误时为 null。</summary>
        public string Error
        {
            get;
        }

        internal ResourceSceneDiagnostics(long sequence, string key, string owner, string state, string scene, bool loaded, string error)
        {
            Sequence = sequence;
            Key = key;
            Owner = owner;
            State = state;
            Scene = scene;
            IsLoaded = loaded;
            Error = error;
        }
    }

    /// <summary>调用方已停止等待，服务仍需等底层操作完成后归还的引用。</summary>
    public readonly struct ResourceDrainDiagnostics
    {
        /// <summary>留下待归还引用的操作名称。</summary>
        public string Operation
        {
            get;
        }
        /// <summary>原操作登记的资源键，未登记时为 null。</summary>
        public string Key
        {
            get;
        }
        /// <summary>来源作用域或原操作的持有者标签，未提供时为 null。</summary>
        public string Owner
        {
            get;
        }

        internal ResourceDrainDiagnostics(string operation, string key, string owner)
        {
            Operation = operation;
            Key = key;
            Owner = owner;
        }
    }

    /// <summary>记录一份租约的编号、持有者和归还状态，不保留 Unity 对象或 Addressables 句柄。</summary>
    public readonly struct ResourceLeaseDiagnostics
    {
        /// <summary>服务在当前会话内为这份租约分配的编号。</summary>
        public int Id
        {
            get;
        }
        /// <summary>租约类别。</summary>
        public string Kind
        {
            get;
        }
        /// <summary>取得时冻结的键。</summary>
        public string Key
        {
            get;
        }
        /// <summary>Scope 或独立业务持有者标签。</summary>
        public string Owner
        {
            get;
        }
        /// <summary>是否由服务内部持有，例如用于保持实例缓存的预制体有效。</summary>
        public bool IsInternal
        {
            get;
        }
        /// <summary>是否已经发起归还。</summary>
        public bool IsDisposed
        {
            get;
        }
        /// <summary>这份租约的清理是否已经结束。发起归还和清理完成可能发生在不同帧。</summary>
        public bool IsSettled
        {
            get;
        }
        /// <summary>采集时是否仍归属于一个资源作用域。与持有者标签是否为空无关。</summary>
        public bool HasScope
        {
            get;
        }

        /// <summary>采集时服务已完成停止冻结，且本租约仍是阻塞关闭的外部独立租约。</summary>
        /// <remarks>停止前或请求冻结期间始终为 false。此值不预测将来的停止结果，也不表示清理成功。</remarks>
        public bool BlocksShutdown
        {
            get;
        }

        internal bool IsRequestHeld
        {
            get;
        }

        internal ResourceLeaseDiagnostics(int id, string kind, string key, string owner,
            bool internalPin = false, bool disposed = false, bool settled = false,
            bool hasScope = false, bool requestHeld = false, bool blocksShutdown = false)
        {
            Id = id;
            Kind = kind;
            Key = key;
            Owner = owner;
            IsInternal = internalPin;
            IsDisposed = disposed;
            IsSettled = settled;
            HasScope = hasScope;
            IsRequestHeld = requestHeld;
            BlocksShutdown = blocksShutdown;
        }
    }

    /// <summary>业务 Scope 的关闭与持有信息，不代表资源已经物理卸载。</summary>
    public readonly struct ResourceScopeDiagnostics
    {
        /// <summary>业务标签。</summary>
        public string Owner
        {
            get;
        }
        /// <summary>是否已关闭新工作入口。</summary>
        public bool IsClosing
        {
            get;
        }
        /// <summary>当前仍登记在该作用域名下的租约数。</summary>
        public int LeaseCount
        {
            get;
        }
        /// <summary>最近的关闭错误，成功时为空。</summary>
        public string Error
        {
            get;
        }
        internal ResourceScopeDiagnostics(string owner, bool closing, int leases, string error)
        {
            Owner = owner;
            IsClosing = closing;
            LeaseCount = leases;
            Error = error;
        }
    }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    // 两个诊断窗口共用值快照的解释。明细可以包含原文，摘要只能逐项写入允许分享的字段。
    internal static class ResourceDiagnosticsText
    {
        internal static string StateName(ResourceSystemState state) => state switch
        {
            ResourceSystemState.Initializing => "正在初始化",
            ResourceSystemState.Ready => "可用",
            ResourceSystemState.ShuttingDown => "正在关闭",
            ResourceSystemState.Closed => "已关闭",
            ResourceSystemState.Failed => "初始化失败",
            ResourceSystemState.Invalidated => "会话已结束",
            _ => state.ToString()
        };

        internal static string Stamp(ResourceDiagnosticsReport report) =>
            report.CapturedAtUtc.ToString("yyyy-MM-dd HH:mm:ss.fff 'UTC'", CultureInfo.InvariantCulture);

        internal static string Blockers(ResourceDiagnosticsReport report) =>
            report.HasShutdownAssessment ? report.ShutdownBlockerCount.ToString(CultureInfo.InvariantCulture) : "尚未判定";

        internal static string Summary(ResourceDiagnosticsReport report, bool localizedState)
        {
            if (report == null)
            {
                return "资源快照 未采集";
            }
            string state = localizedState ? StateName(report.State) : report.State.ToString();
            return $"资源持有快照 {Stamp(report)}\n服务状态 {state}\n" +
                $"请求 {report.RequestCount} · 作用域 {report.ScopeCount} · 租约 {report.LeaseCount} · 停止阻塞 {Blockers(report)}\n" +
                $"待完成工作 {report.PendingWorkCount} · 待归还句柄 {report.DrainingHandleCount}\n" +
                $"预制体池 {report.Pools.Count} · 场景操作 {report.Scenes.Count} · 清理错误 {report.Errors.Count}";
        }

        // 类型名会去掉泛型尾缀。仍可用原始 Kind 检索，错误字段也沿用相同的匹配方式。
        internal static bool Matches(string filter, string text, string alternate = null) =>
            filter.Length == 0 || text?.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
            alternate?.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;

        internal static string OwnerName(string owner) => string.IsNullOrWhiteSpace(owner) ? "未标注" : owner;

        // 每份快照用一个临时缓冲，避免逐行分配泛型短名和格式化参数。
        internal static string LeaseLine(ResourceLeaseDiagnostics lease, StringBuilder line)
        {
            string kind = lease.Kind ?? string.Empty;
            int arity = kind.IndexOf('`');
            string progress = lease.IsSettled ? "已归还" : lease.IsDisposed ? "归还中" : "持有中";
            line.Clear().Append('#').Append(lease.Id).Append(' ')
                .Append(kind, 0, arity > 0 ? arity : kind.Length).Append("  |  ");
            if (lease.BlocksShutdown)
            {
                line.Append("停止阻塞 · ");
            }
            return line.Append(Ownership(lease)).Append(" · ").Append(progress)
                .Append("  |  ").Append(lease.Key).Append("  |  ").Append(OwnerName(lease.Owner)).ToString();
        }

        // 摘要只用于显示，筛选和展开始终使用原值。长路径保留末段，避免切开代理对。
        internal static string ShortValue(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return value;
            }
            if (value.Length > 24)
            {
                int start = value.Length - 22;
                int slash = value.IndexOf('/', start);
                if (slash >= 0 && slash < value.Length - 1)
                {
                    start = slash;
                }
                value = "…" + value.Substring(char.IsLowSurrogate(value[start]) ? start + 1 : start);
            }
            return value.Replace('\r', ' ').Replace('\n', ' ');
        }

        internal static string LeasePreview(ResourceLeaseDiagnostics lease, StringBuilder line)
        {
            string kind = lease.Kind ?? "";
            int arity = kind.IndexOf('`');
            string progress = lease.IsSettled ? " · 已归还" : lease.IsDisposed ? " · 归还中" : "";
            string blocker = lease.BlocksShutdown ? "停止阻塞 · " : "";
            return line.Clear().Append('#').Append(lease.Id).Append(' ').Append(ShortValue(lease.Key))
                .Append("  ·  ").Append(blocker).Append(Ownership(lease)).Append(progress)
                .Append("  ·  ").Append(ShortValue(OwnerName(lease.Owner))).Append("  ·  ")
                .Append(kind, 0, arity > 0 ? arity : kind.Length).ToString();
        }

        private static string Ownership(ResourceLeaseDiagnostics lease)
        {
            if (lease.IsInternal)
            {
                return "内部持有";
            }
            if (lease.IsRequestHeld)
            {
                return "请求暂存";
            }
            return lease.HasScope ? "Scope 持有" : "独立持有";
        }
    }
#endif
}
