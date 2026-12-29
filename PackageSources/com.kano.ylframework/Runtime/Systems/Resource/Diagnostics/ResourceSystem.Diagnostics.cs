using System.Collections.Generic;
using System.Linq;

namespace YLFramework.Resource
{
    public sealed partial class ResourceSystem
    {
        private Queue<ResourceDiagnosticsReport> _diagnosticHistory;
        /// <summary>在 Unity 主线程取得当前资源服务的诊断快照，不会触发初始化或加载，也不会增加资源引用。</summary>
        /// <returns>与运行中对象断开的只读值快照。</returns>
        /// <remarks>启用诊断历史时，每次调用都会追加一份快照，超出容量后移除最旧的一份。</remarks>
        public ResourceDiagnosticsReport GetDiagnostics()
        {
            CheckThread();
            bool assessed = State == ResourceSystemState.ShuttingDown && _shutdownRequestsFrozen;
            HashSet<IResourceLease> unclaimed = null;
            foreach (var request in _requests)
            {
                if (request.UnclaimedLease is IResourceLease lease)
                {
                    unclaimed ??= new HashSet<IResourceLease>();
                    unclaimed.Add(lease);
                }
            }

            ResourceLeaseDiagnostics DescribeLease(IResourceLease lease)
            {
                _leaseInfo.TryGetValue(lease, out var info);
                return new ResourceLeaseDiagnostics(info.Id, lease.GetType().Name, info.Key,
                    lease.Scope?.OwnerLabel ?? info.Owner,
                    internalPin: _internalLeases.Contains(lease),
                    disposed: lease.IsDisposed,
                    settled: lease.IsSettled,
                    hasScope: lease.Scope != null,
                    requestHeld: unclaimed?.Contains(lease) == true,
                    blocksShutdown: assessed && BlocksShutdown(lease));
            }

            var report = new ResourceDiagnosticsReport(State, _work.Count,
                leases: _leases.Select(DescribeLease),
                scopes: _scopes.Select(scope => new ResourceScopeDiagnostics(scope.OwnerLabel, scope.IsDisposed,
                    _leases.Count(lease => ReferenceEquals(lease.Scope, scope)), scope.CloseError?.ToString())),
                errors: _cleanupErrors.Select(error => error.ToString()),
                requests: _requests.Select(request => request.CaptureDiagnostics()),
                pools: _instanceCaches.Select(cache => cache.CaptureDiagnostics()),
                scenes: _sceneLeases.Select(scene => scene.CaptureDiagnostics()),
                drains: _drains.Select(drain => drain.Details),
                hasShutdownAssessment: assessed);
            if (Configuration.DiagnosticHistoryCapacity > 0)
            {
                _diagnosticHistory ??= new Queue<ResourceDiagnosticsReport>();
                _diagnosticHistory.Enqueue(report);
                while (_diagnosticHistory.Count > Configuration.DiagnosticHistoryCapacity)
                {
                    _diagnosticHistory.Dequeue();
                }
            }
            return report;
        }

        /// <summary>取得显式查询产生的有界历史；不会自动采样、加载或增加资源引用。</summary>
        /// <returns>按采样先后排列的快照副本。未启用历史或尚未采样时为空。</returns>
        public IReadOnlyList<ResourceDiagnosticsReport> GetDiagnosticsHistory()
        {
            CheckThread();
            return _diagnosticHistory?.ToArray() ?? System.Array.Empty<ResourceDiagnosticsReport>();
        }

        /// <summary>只清理本方诊断历史，不影响资源或官方缓存。</summary>
        public void ClearDiagnosticsHistory()
        {
            CheckThread();
            _diagnosticHistory?.Clear();
        }
    }
}
