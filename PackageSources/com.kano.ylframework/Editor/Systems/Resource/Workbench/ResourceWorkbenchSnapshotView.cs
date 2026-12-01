using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEditor;
using UnityEngine.UIElements;
using YLFramework.Resource;

namespace YLFramework.Editor.Resource
{
    internal sealed class ResourceWorkbenchSnapshotView : IDisposable
    {
        private const int HistoryPageSize = 12;
        private const int ScanBatchSize = 96;
        private const int PresentationBatchSize = 16;
        private const int FilterDelayMilliseconds = 120;
        private readonly State _state;
        private readonly Button _capture;
        private readonly Button _copy;
        private readonly Label _availability;
        private readonly Label _summary;
        private readonly Label _empty;
        private readonly Foldout _history;
        private readonly VisualElement _metrics;
        private readonly VisualElement _details;
        private readonly IVisualElementScheduledItem _scan;
        private readonly List<Section> _sections = new();
        private int _nextSection;

        internal VisualElement Root
        {
            get;
        }

        internal sealed class State
        {
            internal ResourceDiagnosticsReport Current
            {
                get; private set;
            }
            internal ResourceDiagnosticsReport Selected
            {
                get; set;
            }
            internal IReadOnlyList<ResourceDiagnosticsReport> History
            {
                get; private set;
            } =
                Array.Empty<ResourceDiagnosticsReport>();
            internal HashSet<string> ExpandedSections { get; } = new(StringComparer.Ordinal) { "requests" };
            internal string Filter { get; set; } = "";
            internal int HistoryPage
            {
                get; set;
            }
            internal bool IsHistoryExpanded
            {
                get; set;
            }

            internal void Record(ResourceDiagnosticsReport report, IReadOnlyList<ResourceDiagnosticsReport> history)
            {
                Current = report;
                Selected = report;
                History = history;
                HistoryPage = 0;
            }
        }

        internal ResourceWorkbenchSnapshotView(State state)
        {
            _state = state;
            var scroll = Styled(new ScrollView { name = "workbench-snapshot" }, "yl-page-scroll");
            scroll.contentContainer.AddToClassList("yl-page-content");
            Root = scroll;
            var body = Styled(new VisualElement(), "yl-page-body");
            scroll.Add(body);

            var overview = Styled(new VisualElement(), "yl-card");
            body.Add(overview);
            var controls = Styled(new VisualElement(), "yl-page-actions");
            overview.Add(controls);
            _capture = AddButton(controls, "workbench-snapshot-capture", "采集责任快照（只读）", Capture, "yl-primary");
            _copy = ResourceWorkbenchWindow.AddCopyAction(controls, "workbench-snapshot-copy", "复制当前快照摘要",
                "已复制责任快照摘要", CopySummary);
            _availability = MakeLabel("", "yl-card-copy", "workbench-snapshot-availability");
            overview.Add(_availability);
            overview.Add(MakeLabel("责任快照详情包含原始资源键、持有者和错误。分享前请脱敏。",
                "yl-snapshot-notice", "workbench-snapshot-privacy"));
            _empty = MakeLabel("尚未采集责任快照。", "yl-card-copy", "workbench-snapshot-empty");
            overview.Add(_empty);
            _summary = MakeLabel("", "yl-snapshot-meta", "workbench-snapshot-summary");
            overview.Add(_summary);
            _metrics = Styled(new VisualElement(), "yl-snapshot-metrics");
            overview.Add(_metrics);

            _history = Styled(new Foldout { name = "workbench-snapshot-history" }, "yl-snapshot-section");
            _history.SetValueWithoutNotify(state.IsHistoryExpanded);
            _history.RegisterValueChangedCallback(evt =>
            {
                _state.IsHistoryExpanded = evt.newValue;
                RefreshHistory();
            });
            overview.Add(_history);

            var filter = Styled(new TextField("筛选责任记录")
            {
                name = "workbench-snapshot-filter",
                tooltip = "搜索持有者、作用域、资源键或错误详情"
            }, "yl-snapshot-search");
            filter.SetValueWithoutNotify(state.Filter);
            filter.RegisterValueChangedCallback(evt =>
            {
                _state.Filter = evt.newValue ?? "";
                foreach (var section in _sections)
                {
                    section.Reset();
                }
                QueueScan(FilterDelayMilliseconds);
            });
            _details = new VisualElement { name = "workbench-snapshot-details" };
            body.Add(_details);
            _details.Add(filter);
            _scan = Root.schedule.Execute(AdvanceSections).Every(16);
            _scan.Pause();

            RefreshAvailability();
            RefreshHistory();
            RefreshSelected();
        }

        internal void RefreshAvailability()
        {
            bool isPlaying = EditorApplication.isPlaying;
            bool canCapture = isPlaying && ResourceSystem.Current != null;
            if (_capture.enabledSelf != canCapture)
            {
                _capture.SetEnabled(canCapture);
            }

            string message = canCapture ? "" : isPlaying
                ? "当前没有活动的资源会话。已采集的快照仍可查看。"
                : "当前处于编辑态。进入运行模式并启动资源服务后可采集。已采集的快照仍可查看。";
            if (_availability.text != message)
            {
                _availability.text = message;
            }
            var display = canCapture ? DisplayStyle.None : DisplayStyle.Flex;
            if (_availability.style.display != display)
            {
                _availability.style.display = display;
            }
        }

        private void Capture()
        {
            var resources = EditorApplication.isPlaying ? ResourceSystem.Current : null;
            if (resources == null)
            {
                RefreshAvailability();
                return;
            }

            var report = resources.GetDiagnostics();
            // 同一服务提供本次值快照和有限历史。切页与浏览历史只读这份窗口数据。
            _state.Record(report, resources.GetDiagnosticsHistory());
            RefreshHistory();
            RefreshSelected();
        }

        private void RefreshHistory()
        {
            _history.Clear();
            _history.text = $"快照历史（{_state.History.Count}）";
            _history.style.display = _state.Current == null ? DisplayStyle.None : DisplayStyle.Flex;
            if (_state.Current == null || !_state.IsHistoryExpanded)
            {
                return;
            }
            if (_state.History.Count == 0)
            {
                _history.Add(MakeLabel("此会话未保留历史，仍可查看本次采集的快照。", "yl-card-copy"));
                return;
            }

            int first = _state.HistoryPage * HistoryPageSize;
            int last = Math.Min(first + HistoryPageSize, _state.History.Count);
            for (var offset = first; offset < last; offset++)
            {
                int index = _state.History.Count - 1 - offset;
                var report = _state.History[index];
                string marker = ReferenceEquals(report, _state.Current) ? " · 最新采集" : "";
                var row = AddButton(_history, $"workbench-snapshot-history-{index}",
                    $"{Stamp(report)}  ·  {StateName(report.State)}{marker}", () =>
                    {
                        if (!ReferenceEquals(_state.Selected, report))
                        {
                            _state.Selected = report;
                            RefreshSelected();
                            RefreshHistory();
                            _history.Q<Button>($"workbench-snapshot-history-{index}").Focus();
                        }
                    }, "yl-snapshot-history-row");
                if (ReferenceEquals(report, _state.Selected))
                {
                    row.AddToClassList("yl-snapshot-history-row--selected");
                    row.tooltip = "正在查看";
                }
            }

            int pages = (_state.History.Count - 1) / HistoryPageSize + 1;
            if (pages > 1)
            {
                var pager = Styled(new VisualElement(), "yl-page-actions");
                _history.Add(pager);
                AddButton(pager, "workbench-snapshot-history-newer", "较新", () => ChangeHistoryPage(-1), "yl-secondary")
                    .SetEnabled(_state.HistoryPage > 0);
                AddButton(pager, "workbench-snapshot-history-older", "较早", () => ChangeHistoryPage(1), "yl-secondary")
                    .SetEnabled(_state.HistoryPage + 1 < pages);
                pager.Add(MakeLabel($"第 {_state.HistoryPage + 1} / {pages} 页", "yl-snapshot-meta"));
            }
        }

        private void ChangeHistoryPage(int offset)
        {
            _state.HistoryPage += offset;
            RefreshHistory();
        }

        private void RefreshSelected()
        {
            _scan.Pause();
            foreach (var section in _sections)
            {
                section.Foldout.RemoveFromHierarchy();
            }
            _sections.Clear();
            _nextSection = 0;
            _metrics.Clear();

            var report = _state.Selected;
            bool hasReport = report != null;
            _empty.style.display = hasReport ? DisplayStyle.None : DisplayStyle.Flex;
            _summary.style.display = hasReport ? DisplayStyle.Flex : DisplayStyle.None;
            _details.style.display = hasReport ? DisplayStyle.Flex : DisplayStyle.None;
            _copy.SetEnabled(hasReport);
            if (!hasReport)
            {
                return;
            }

            string selection = ReferenceEquals(report, _state.Current) ? "最新采集" : "历史快照";
            _summary.text = $"{selection}  ·  {Stamp(report)}";
            AddMetric("服务状态", StateName(report.State));
            AddMetric("请求", report.RequestCount.ToString());
            AddMetric("作用域", report.ScopeCount.ToString());
            AddMetric("租约", report.LeaseCount.ToString());
            AddMetric("待完成工作", report.PendingWorkCount.ToString());
            AddMetric("待归还句柄", report.DrainingHandleCount.ToString());

            AddSection("requests", "请求", report.Requests, row =>
                ($"#{row.Id} {row.Operation} | {row.Key} | {row.Owner} | {row.Status}", row.Error));
            AddSection("scopes", "资源作用域", report.Scopes, row =>
                ($"{row.Owner} | 租约 {row.LeaseCount} | {(row.Closing ? "正在关闭" : "使用中")}", row.Error));
            AddSection("leases", "资源租约", report.Leases, row =>
                ($"#{row.Id} {row.Kind} | {row.Key} | {row.Owner} | {(row.Internal ? "内部" : "外部")} · " +
                 (row.Settled ? "已结算" : row.Disposed ? "正在关闭" : "持有中"), null));
            AddSection("pools", "预制体池", report.Pools, row =>
                ($"{row.Key} | {row.Policy} | {row.Scene} | {(row.Retired ? "已停用" : "使用中")} | " +
                 $"空闲 {row.IdleCount} · 活跃 {row.ActiveCount} · 清理 {row.CleanupCount} · 转换 {row.Transitions}", null));
            AddSection("scenes", "场景操作", report.Scenes, row =>
                ($"#{row.Sequence} {row.Key} | {row.Owner} | {row.Scene} | {row.State}", row.Error));
            AddSection("draining-handles", "等待归还的句柄", report.DrainingHandles, row =>
                ($"{row.Operation} | {row.Key} | {row.Owner}", null));
            AddSection("errors", "清理错误", report.Errors, error => (null, error));
            QueueScan();
        }

        private void AddMetric(string caption, string value)
        {
            var metric = Styled(new VisualElement(), "yl-snapshot-metric");
            metric.Add(MakeLabel(caption, "yl-kpi-caption"));
            metric.Add(MakeLabel(value, "yl-kpi-value"));
            _metrics.Add(metric);
        }

        private void AddSection<T>(
            string id, string caption, IReadOnlyList<T> rows, Func<T, (string Text, string Error)> format)
        {
            var section = new Section(id, caption, rows.Count, index => format(rows[index]));
            section.Foldout.SetValueWithoutNotify(_state.ExpandedSections.Contains(id));
            section.Foldout.RegisterValueChangedCallback(evt =>
            {
                if (evt.newValue)
                {
                    _state.ExpandedSections.Add(id);
                }
                else
                {
                    _state.ExpandedSections.Remove(id);
                }
                QueueScan();
            });
            _sections.Add(section);
            _details.Add(section.Foldout);
        }

        private void QueueScan(int delayMilliseconds = 0)
        {
            _scan.Pause();
            foreach (var section in _sections)
            {
                if (section.HasPendingRows)
                {
                    _scan.ExecuteLater(delayMilliseconds);
                    break;
                }
            }
        }

        private void AdvanceSections()
        {
            int remaining = ScanBatchSize;
            int visibleRows = PresentationBatchSize;
            string filter = _state.Filter.Trim();
            // 一段可能耗尽本帧预算。下一帧从后续分区继续，避免稀疏结果挡住其他分区。
            for (int visited = 0; visited < _sections.Count && remaining > 0 && visibleRows > 0; visited++)
            {
                var section = _sections[_nextSection];
                _nextSection = (_nextSection + 1) % _sections.Count;
                if (section.HasPendingRows)
                {
                    section.Advance(filter, ref remaining, ref visibleRows);
                }
            }
            if (remaining > 0 && visibleRows > 0)
            {
                _scan.Pause();
            }
        }

        private void CopySummary()
        {
            var report = _state.Selected;
            if (report == null)
            {
                return;
            }

            EditorGUIUtility.systemCopyBuffer = $"责任快照 {Stamp(report)}\n服务状态 {StateName(report.State)}\n" +
                $"请求 {report.RequestCount} · 作用域 {report.ScopeCount} · 租约 {report.LeaseCount}\n" +
                $"待完成工作 {report.PendingWorkCount} · 待归还句柄 {report.DrainingHandleCount}\n" +
                $"预制体池 {report.Pools.Count} · 场景操作 {report.Scenes.Count} · 清理错误 {report.Errors.Count}";
        }

        private static string Stamp(ResourceDiagnosticsReport report) =>
            report.CapturedAtUtc.ToString("yyyy-MM-dd HH:mm:ss.fff 'UTC'", CultureInfo.InvariantCulture);

        private static string StateName(ResourceSystemState state) => state switch
        {
            ResourceSystemState.Initializing => "正在初始化",
            ResourceSystemState.Ready => "可用",
            ResourceSystemState.ShuttingDown => "正在关闭",
            ResourceSystemState.Closed => "已关闭",
            ResourceSystemState.Failed => "初始化失败",
            ResourceSystemState.Invalidated => "会话已结束",
            _ => state.ToString()
        };

        public void Dispose()
        {
            _scan.Pause();
        }

        private static T Styled<T>(T element, string style) where T : VisualElement
        {
            element.AddToClassList(style);
            return element;
        }

        private static Label MakeLabel(string text, string style, string name = null) =>
            Styled(new Label(text) { name = name, enableRichText = false }, style);

        private static Button AddButton(VisualElement parent, string name, string text, Action action, string style)
        {
            var button = Styled(new Button(action) { name = name, text = text, enableRichText = false }, style);
            parent.Add(button);
            return button;
        }

        private sealed class Section
        {
            private const int Limit = 100;
            private readonly int _count;
            private readonly Func<int, (string Text, string Error)> _format;
            private readonly VisualElement _rows;
            private readonly Label _status;
            private int _cursor;
            private int _shown;
            private bool _isComplete;

            internal Foldout Foldout
            {
                get;
            }
            internal bool HasPendingRows => Foldout.value && !_isComplete;

            internal Section(string id, string caption, int count, Func<int, (string Text, string Error)> format)
            {
                _count = count;
                _format = format;
                string name = "workbench-snapshot-" + id;
                Foldout = Styled(new Foldout { name = name, text = $"{caption} · {count}" }, "yl-snapshot-section");
                _rows = new VisualElement { name = name + "-rows" };
                Foldout.Add(_rows);
                _status = MakeLabel("", "yl-card-copy", name + "-status");
                Foldout.Add(_status);
                Reset();
            }

            internal void Reset()
            {
                _rows.Clear();
                _cursor = 0;
                _shown = 0;
                _isComplete = _count == 0;
                _status.text = _isComplete ? "没有责任记录。" : "正在筛选…";
                _status.style.display = DisplayStyle.Flex;
            }

            internal void Advance(string filter, ref int remaining, ref int visibleRows)
            {
                while (_cursor < _count && remaining > 0 && visibleRows > 0)
                {
                    var (text, error) = _format(_cursor++);
                    remaining--;
                    if (filter.Length != 0 && !Contains(text, filter) && !Contains(error, filter))
                    {
                        continue;
                    }
                    if (_shown == Limit)
                    {
                        _isComplete = true;
                        _status.text = $"已显示前 {Limit} 条匹配记录。可继续缩小筛选范围。";
                        return;
                    }

                    var row = Styled(new VisualElement(), "yl-snapshot-row");
                    if (text != null)
                    {
                        row.Add(MakeLabel(text, "yl-snapshot-row-text"));
                    }
                    if (!string.IsNullOrEmpty(error))
                    {
                        row.Add(MakeLabel(error, "yl-snapshot-row-error"));
                    }
                    _rows.Add(row);
                    _shown++;
                    visibleRows--;
                }
                if (_cursor == _count)
                {
                    _isComplete = true;
                    _status.text = _shown == 0 ? "没有匹配的责任记录。" : "";
                    _status.style.display = _shown == 0 ? DisplayStyle.Flex : DisplayStyle.None;
                }
            }

            private static bool Contains(string text, string filter) =>
                text != null && text.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
