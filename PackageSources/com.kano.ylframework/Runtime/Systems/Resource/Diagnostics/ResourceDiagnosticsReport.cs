using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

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

        internal ResourceDiagnosticsReport(ResourceSystemState state, int work,
            IEnumerable<ResourceLeaseDiagnostics> leases, IEnumerable<ResourceScopeDiagnostics> scopes, IEnumerable<string> errors,
            IEnumerable<ResourceRequestDiagnostics> requests, IEnumerable<ResourcePoolDiagnostics> pools,
            IEnumerable<ResourceSceneDiagnostics> scenes, IEnumerable<ResourceDrainDiagnostics> drains)
        {
            CapturedAtUtc = DateTime.UtcNow;
            State = state;
            PendingWorkCount = work;
            Leases = Copy(leases);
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
        internal ResourceLeaseDiagnostics(int id, string kind, string key, string owner, bool internalPin, bool disposed, bool settled)
        {
            Id = id;
            Kind = kind;
            Key = key;
            Owner = owner;
            IsInternal = internalPin;
            IsDisposed = disposed;
            IsSettled = settled;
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
}
