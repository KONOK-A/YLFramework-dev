#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System.Collections.Generic;
using UnityEngine;
using YLFramework.Resource;
using static YLFramework.Diagnostics.DebuggerTheme;

namespace YLFramework.Diagnostics
{
    internal sealed partial class DebuggerWindow
    {
        internal DebuggerResourceView ResourceView { get; } = new();
        private readonly List<(Rect rect, string text, DebuggerResourceView.Section group, int index)> _resourceLines = new();
        private readonly Dictionary<(DebuggerResourceView.Section, int), (string text, float height)> _resourceRows = new();
        private ResourceDiagnosticsReport _measuredReport;
        private Vector2 _resourceScroll;
        private bool _showResourceStats;
        private DebuggerResourceView.Section _openGroup;
        private int _openIndex;
        private int _resourceLayoutRevision;
        private float _resourceWidth;
        private float _resourceHeight;

        private void DrawResources(Rect area)
        {
            bool canCapture = ResourceSystem.Current != null;
            float x = area.x;
            float y = area.y;
            float w = area.width;
            if (canCapture && _theme.Button(new Rect(x, y, 94, 30), "采集快照", ButtonKind.Primary))
            {
                ResourceView.Capture();
            }
            var report = ResourceView.Selected;
            if (report == null)
            {
                _theme.Center(new Rect(x, area.center.y - 30, w, 30), canCapture ? "尚未采集" : "未启动资源服务", Text);
                _theme.Center(new Rect(x, area.center.y, w, 30),
                    canCapture ? "点击“采集快照”查看此刻的持有情况" : "请由应用启动 ResourceStartup，再手动采集", Muted);
                return;
            }
            if (ResourceView.CanGoBack || ResourceView.CanGoForward)
            {
                if (_theme.Button(new Rect(x + 102, y, 56, 30), "上份", enabled: ResourceView.CanGoBack))
                {
                    ResourceView.Move(-1);
                }
                _theme.Center(new Rect(x + 158, y, 72, 30), ResourceView.Position, Muted);
                if (_theme.Button(new Rect(x + 230, y, 56, 30), "下份", enabled: ResourceView.CanGoForward))
                {
                    ResourceView.Move(1);
                }
                report = ResourceView.Selected;
            }
            if (_theme.Button(new Rect(area.xMax - 112, y, 112, 30), "复制资源摘要"))
            {
                _sharing = true;
                Copy(ResourceDiagnosticsText.Summary(report, localizedState: false));
                return;
            }
            bool compact = w < 720;
            y += compact ? 34 : 38;
            bool current = ResourceView.IsFromCurrent;
            string source = !canCapture ? "服务已停止" : !current ? "上一服务" :
                ResourceView.CanGoForward ? "历史快照" : "最近采集";
            _theme.Label(new Rect(x, y, w - 108, 24), $"{source}   ·   {ResourceDiagnosticsText.Stamp(report)}",
                current ? Muted : Warning, small: true);
            if (_theme.Button(new Rect(area.xMax - 106, y - 3, 106, 30), "快照详情", ButtonKind.Section,
                selected: _showResourceStats))
            {
                _showResourceStats = !_showResourceStats;
            }
            y += 30;
            const int Columns = 3;
            int rowHeight = compact ? 42 : 52;
            float cell = w / Columns;
            Box(new Rect(x, y, w, rowHeight), Panel, Line);
            void Metric(int index, string name, string value, Color color)
            {
                float left = x + index * cell + 10;
                float top = y + (compact ? 0 : 4);
                _theme.Label(new Rect(left, top, cell - 16, 21), name, Muted, small: true);
                _theme.Label(new Rect(left, top + 19, cell - 16, 22), value, color);
            }
            Metric(0, "采集时状态", ResourceDiagnosticsText.StateName(report.State), Text);
            Metric(1, "租约", report.LeaseCount.ToString(), Text);
            Metric(2, "停止阻塞", ResourceView.Assessment, report.ShutdownBlockerCount > 0 ? Warning : Text);
            y += rowHeight + 8;
            if (_showResourceStats)
            {
                _theme.Label(new Rect(x, y, w, 26), $"请求 {report.RequestCount}    作用域 {report.ScopeCount}    " +
                    $"待归还句柄 {report.DrainingHandleCount}    实例池 {report.Pools.Count}    场景 {report.Scenes.Count}",
                    Muted, small: true);
                y += 30;
            }
            float searchWidth = Mathf.Min(440, w - 144);
            string search = _theme.Search(new Rect(x, y, searchWidth, 30), "YL.Debugger.Resources",
                ResourceView.Search, "搜索资源键、持有者、编号或错误");
            bool only = ResourceView.OnlyBlockers;
            if (_theme.Button(new Rect(x + searchWidth + 12, y, 132, 30), "仅看停止阻塞",
                ButtonKind.Toggle, selected: only))
            {
                only = !only;
            }
            ResourceView.Filter(search, only);
            y += 34;
            string summary = only || !string.IsNullOrWhiteSpace(search)
                ? $"命中 {ResourceView.Matches} / {ResourceView.Total}" : $"共 {ResourceView.Total} 条记录";
            if (ResourceView.Matches == 0)
            {
                summary = only && !report.HasShutdownAssessment ? "尚未判定，请在停止冻结后重采" :
                    only && report.ShutdownBlockerCount == 0 ? "无独立租约阻塞" :
                    ResourceView.Total == 0 ? "快照中暂无持有记录" : "无匹配，请调整筛选";
            }
            if (report.PendingWorkCount > 0)
            {
                summary += $"    待完成工作 {report.PendingWorkCount}";
            }
            if (report.Errors.Count > 0)
            {
                summary += $"    清理错误 {report.Errors.Count}";
            }
            _theme.Label(new Rect(x, y, w, 26), summary, report.Errors.Count > 0 ? Error : Muted, small: true);
            y += 30;
            var list = new Rect(x, y, w, area.yMax - y);
            Fill(list, Surface);
            if (_measuredReport != report)
            {
                _measuredReport = report;
                _resourceRows.Clear();
            }
            if (_resourceLayoutRevision != ResourceView.Revision)
            {
                _resourceLayoutRevision = ResourceView.Revision;
                _resourceScroll = Vector2.zero;
                _openGroup = null;
                _resourceLines.Clear();
            }
            DrawResourceList(list);
        }

        private void DrawResourceList(Rect list)
        {
            float width = list.width - 20;
            int topLine = -1;
            float fraction = 0;
            if (_resourceWidth != width)
            {
                // 快照、筛选和折叠变化已清空旧布局。仅宽度变化时行顺序不变，保留原行和行内位置。
                for (int i = 0; i < _resourceLines.Count; i++)
                {
                    var rect = _resourceLines[i].rect;
                    if (rect.yMax > _resourceScroll.y)
                    {
                        topLine = i;
                        fraction = Mathf.InverseLerp(rect.yMin, rect.yMax, _resourceScroll.y);
                        break;
                    }
                }
                _resourceWidth = width;
                _resourceRows.Clear();
                _resourceLines.Clear();
            }
            if (_resourceLines.Count == 0)
            {
                _resourceHeight = 0;
                // 每个非空分区都有标题，行展开后最多再插入一条详情。
                int capacity = ResourceView.Groups.Count + 1;
                foreach (var group in ResourceView.Groups)
                {
                    if (group.Expanded)
                    {
                        capacity += group.Filtered?.Rows.Count ?? 0;
                    }
                }
                if (_resourceLines.Capacity < capacity)
                {
                    _resourceLines.Capacity = capacity;
                }
                _resourceRows.EnsureCapacity(capacity);
                var content = new GUIContent();
                foreach (var group in ResourceView.Groups)
                {
                    var visible = group.Filtered;
                    int count = visible?.Rows.Count ?? 0;
                    string caption = count == group.Rows.Count ? $"{group.Title}    {count}" :
                        $"{group.Title}    {count} / {group.Rows.Count}";
                    _resourceLines.Add((new Rect(0, _resourceHeight, width, 32), caption, group, -1));
                    _resourceHeight += 36;
                    if (!group.Expanded)
                    {
                        continue;
                    }
                    for (int i = 0; i < count; i++)
                    {
                        int index = visible.SourceIndex(i);
                        if (!_resourceRows.TryGetValue((group, index), out var row))
                        {
                            content.text = group.Preview(index);
                            row = (content.text, Mathf.Max(30, _theme.Details.CalcHeight(content, width - 40) + 5));
                            _resourceRows.Add((group, index), row);
                        }
                        _resourceLines.Add((new Rect(8, _resourceHeight, width - 10, row.height), row.text, group, index));
                        _resourceHeight += row.height + 2;
                        if (_openGroup == group && _openIndex == index)
                        {
                            content.text = ResourceView.Detail(group, index) + "\n详情含原始信息，分享前请脱敏";
                            float height = _theme.Details.CalcHeight(content, width - 40) + 4;
                            _resourceLines.Add((new Rect(34, _resourceHeight, width - 40, height), content.text, null, index));
                            _resourceHeight += height + 4;
                        }
                    }
                }
            }

            if (topLine >= 0)
            {
                var rect = _resourceLines[topLine].rect;
                _resourceScroll.y = Mathf.Lerp(rect.yMin, rect.yMax, fraction);
            }
            _resourceScroll = GUI.BeginScrollView(list, _resourceScroll, new Rect(0, 0, width, _resourceHeight));
            try
            {
                foreach (var line in _resourceLines)
                {
                    if (line.rect.yMin > _resourceScroll.y + list.height)
                    {
                        break;
                    }
                    if (line.rect.yMax < _resourceScroll.y)
                    {
                        continue;
                    }
                    if (line.group == null)
                    {
                        GUI.Label(line.rect, line.text, _theme.Details);
                        continue;
                    }
                    bool heading = line.index < 0;
                    bool open = heading ? line.group.Expanded : _openGroup == line.group && _openIndex == line.index;
                    if (heading)
                    {
                        Fill(line.rect, Panel);
                    }
                    if (_theme.Button(line.rect, line.text, heading ? ButtonKind.Section : ButtonKind.Record,
                        selected: open))
                    {
                        if (heading)
                        {
                            ResourceView.Toggle(line.group);
                        }
                        else
                        {
                            _openGroup = open ? null : line.group;
                            _openIndex = line.index;
                        }
                        _resourceLines.Clear();
                        break;
                    }
                }
            }
            finally
            {
                GUI.EndScrollView();
            }
        }
    }
}
#endif
