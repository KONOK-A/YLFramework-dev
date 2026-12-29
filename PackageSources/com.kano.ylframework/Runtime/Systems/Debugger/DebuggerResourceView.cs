#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.Text;
using YLFramework.Resource;
using static YLFramework.Resource.ResourceDiagnosticsText;

namespace YLFramework.Diagnostics
{
    // 窗口只保留值快照。服务被替换或回收后仍允许浏览上次的历史。
    internal sealed class DebuggerResourceView
    {
        internal sealed class Section
        {
            internal readonly string Title;
            internal readonly List<string> Rows;
            internal readonly List<int> SourceIndices;
            internal Func<int, string> Preview;
            internal Section Filtered;
            internal bool Expanded;

            internal int SourceIndex(int row) => SourceIndices == null ? row : SourceIndices[row];

            internal Section(string title, int count = 0)
            {
                Title = title;
                Rows = new List<string>(count);
                if (count == 0)
                {
                    SourceIndices = new List<int>();
                }
            }
        }

        private readonly List<Section> _snapshotSections = new();
        private readonly List<Section> _sections = new();
        private Section _leases;
        private WeakReference<ResourceSystem> _origin;
        private IReadOnlyList<ResourceDiagnosticsReport> _history = Array.Empty<ResourceDiagnosticsReport>();
        private int _index;
        private string _filter = string.Empty;

        internal ResourceDiagnosticsReport Selected { get; private set; }
        internal bool CanGoBack => _index > 0;
        internal bool CanGoForward => _index + 1 < _history.Count;
        internal string Position => _history.Count == 0 ? "本次" : $"{_index + 1}/{_history.Count}";
        internal bool IsFromCurrent => _origin != null && _origin.TryGetTarget(out var service) &&
            ReferenceEquals(ResourceSystem.Current, service);
        internal string Search { get; private set; } = string.Empty;
        internal bool OnlyBlockers { get; private set; }
        internal string Assessment => Selected == null ? "尚未判定" : Blockers(Selected);
        internal IReadOnlyList<Section> Sections => _sections;
        internal IReadOnlyList<Section> Groups => _snapshotSections;
        internal int Total { get; private set; }
        private readonly HashSet<string> _expanded = new();
        private bool _hasSectionChoice;

        internal void Toggle(Section section)
        {
            section.Expanded = !section.Expanded;
            if (section.Expanded)
            {
                _expanded.Add(section.Title);
            }
            else
            {
                _expanded.Remove(section.Title);
            }
        }

        internal string Detail(Section group, int index)
        {
            if (group != _leases)
            {
                return group.Rows[index];
            }
            var lease = Selected.Leases[index];
            return $"资源键  {lease.Key}\n持有者  {OwnerName(lease.Owner)}    原始类型  {lease.Kind}";
        }

        internal int Matches { get; private set; }
        internal int Revision { get; private set; }

        internal bool Capture()
        {
            var current = ResourceSystem.Current;
            if (current == null)
            {
                return false;
            }

            var snapshot = current.GetDiagnostics();
            _origin = new WeakReference<ResourceSystem>(current);
            Record(snapshot, current.GetDiagnosticsHistory());
            return true;
        }

        internal void Record(ResourceDiagnosticsReport snapshot, IReadOnlyList<ResourceDiagnosticsReport> history)
        {
            _history = history;
            _index = Math.Max(0, history.Count - 1);
            Selected = snapshot;
            Rebuild();
        }

        internal void Move(int offset)
        {
            int index = _index + offset;
            if (index == _index || index < 0 || index >= _history.Count)
            {
                return;
            }
            _index = index;
            Selected = _history[index];
            Rebuild();
        }

        internal void Filter(string search, bool onlyBlockers)
        {
            search ??= string.Empty;
            if (Search == search && OnlyBlockers == onlyBlockers)
            {
                return;
            }
            Search = search;
            string filter = search.Trim();
            if (OnlyBlockers == onlyBlockers && string.Equals(_filter, filter, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            _filter = filter;
            OnlyBlockers = onlyBlockers;
            ApplyFilter();
        }

        // 只留当前快照的一份行文本。换历史时重建，改搜索词只筛选已有行。
        private void Rebuild()
        {
            _snapshotSections.Clear();
            Total = 0;
            var report = Selected;
            if (report == null)
            {
                _leases = null;
                ApplyFilter();
                return;
            }
            var leaseText = new StringBuilder(96);
            _leases = BuildSection("资源租约", report.Leases, row => LeaseLine(row, leaseText),
                row => LeasePreview(row, leaseText));
            var errors = BuildSection("清理错误", report.Errors, error => error, ShortValue);
            BuildSection("等待归还的句柄", report.DrainingHandles,
                item => $"{item.Operation}  |  {item.Key}  |  {OwnerName(item.Owner)}",
                item => $"{item.Operation} · {ShortValue(item.Key)} · {ShortValue(OwnerName(item.Owner))}");
            BuildSection("资源作用域", report.Scopes,
                item => $"{OwnerName(item.Owner)}  ·  租约 {item.LeaseCount}  ·  " +
                    $"{(item.IsClosing ? "正在关闭" : "使用中")}  {item.Error}",
                item => $"{ShortValue(OwnerName(item.Owner))} · 租约 {item.LeaseCount} · " +
                    $"{(item.IsClosing ? "正在关闭" : "使用中")}{ErrorHint(item.Error)}");
            BuildSection("请求", report.Requests,
                item => $"#{item.Id}  {item.Operation}  ·  {item.Status}  |  {item.Key}  |  " +
                    $"{OwnerName(item.Owner)}  {item.Error}",
                item => $"#{item.Id} {ShortValue(item.Key)} · {item.Status} · " +
                    $"{ShortValue(OwnerName(item.Owner))}{ErrorHint(item.Error)}");
            BuildSection("预制体池", report.Pools,
                item => $"{item.Key}  |  {item.Scene}  |  {item.Policy}  ·  {(item.IsRetired ? "已停用" : "使用中")}  " +
                    $"空闲 {item.IdleCount}  ·  活跃 {item.ActiveCount}  ·  清理 {item.CleanupCount}  ·  转换 {item.Transitions}",
                item => $"{ShortValue(item.Key)} · {ShortValue(item.Scene)} · 活跃 {item.ActiveCount} · 空闲 {item.IdleCount}");
            BuildSection("场景操作", report.Scenes,
                item => $"#{item.Sequence}  {item.Scene}  ·  {item.State}  |  {item.Key}  |  " +
                    $"{OwnerName(item.Owner)}  {item.Error}",
                item => $"#{item.Sequence} {ShortValue(item.Key)} · {item.State} · " +
                    $"{ShortValue(OwnerName(item.Owner))}{ErrorHint(item.Error)}");
            if (!_hasSectionChoice && _snapshotSections.Count > 0)
            {
                Toggle(errors ?? _leases ?? _snapshotSections[0]);
                _hasSectionChoice = true;
            }
            ApplyFilter();
        }

        private static string ErrorHint(string error) => string.IsNullOrEmpty(error) ? "" : " · 有错误";

        private Section BuildSection<T>(string title, IReadOnlyList<T> source, Func<T, string> format,
            Func<T, string> preview)
        {
            if (source.Count == 0)
            {
                return null;
            }
            var section = new Section(title, source.Count)
            {
                Expanded = _expanded.Contains(title),
                Preview = index => preview(source[index])
            };
            Total += source.Count;
            for (int i = 0; i < source.Count; i++)
            {
                section.Rows.Add(format(source[i]) ?? string.Empty);
            }
            _snapshotSections.Add(section);
            return section;
        }

        private void ApplyFilter()
        {
            Revision++;
            _sections.Clear();
            Matches = 0;
            foreach (var section in _snapshotSections)
            {
                section.Filtered = null;
                if (OnlyBlockers && section != _leases)
                {
                    continue;
                }
                var visible = section;
                if (OnlyBlockers || _filter.Length != 0)
                {
                    visible = new Section(section.Title);
                    for (int i = 0; i < section.Rows.Count; i++)
                    {
                        if (OnlyBlockers && !Selected.Leases[i].BlocksShutdown)
                        {
                            continue;
                        }
                        string kind = section == _leases ? Selected.Leases[i].Kind : null;
                        string row = section.Rows[i];
                        if (ResourceDiagnosticsText.Matches(_filter, row, kind))
                        {
                            visible.Rows.Add(row);
                            visible.SourceIndices.Add(i);
                        }
                    }
                }
                section.Filtered = visible;
                if (visible.Rows.Count > 0)
                {
                    _sections.Add(visible);
                    Matches += visible.Rows.Count;
                }
            }
        }
    }
}
#endif
