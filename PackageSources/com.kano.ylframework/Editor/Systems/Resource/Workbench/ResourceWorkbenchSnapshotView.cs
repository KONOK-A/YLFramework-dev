using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Resource;
using static YLFramework.Resource.ResourceDiagnosticsText;

namespace YLFramework.Editor.Resource
{
    internal sealed class ResourceWorkbenchSnapshotView : IDisposable
    {
        private const int HistoryPageSize = 12;
        private const int ScanBatchSize = 96;
        private const int PresentationBatchSize = 16;
        private const int FilterDelayMilliseconds = 120;
        private const int HighlightMilliseconds = 1200;
        private const int HighlightFadeMilliseconds = 90;
        private const string LocatedClass = "yl-snapshot-row--located";
        private const string LocationFadingClass = "yl-snapshot-location-fading";
        private readonly State _state;
        private readonly Button _capture;
        private readonly Button _copy;
        private readonly Label _availability;
        private readonly Label _privacy;
        private readonly Label _summary;
        private readonly Label _empty;
        private readonly Foldout _history;
        private readonly VisualElement _historyRows;
        private readonly Foldout _stats;
        private readonly VisualElement _moreMetrics;
        private readonly Button _historyNewer;
        private readonly Button _historyOlder;
        private readonly Label _historyPage;
        private readonly VisualElement _metrics;
        private readonly VisualElement _details;
        private readonly ScrollView _scroll;
        private readonly Label _results;
        private readonly Button _locate;
        private readonly IVisualElementScheduledItem _scan;
        private readonly IVisualElementScheduledItem _reveal;
        private readonly IVisualElementScheduledItem _fadeLocation;
        private readonly IVisualElementScheduledItem _clearLocationHighlight;
        private readonly List<Section> _sections = new();
        private string _filter;
        private int _nextSection;
        private Section _firstMatch;
        private VisualElement _locatedRow;

        internal VisualElement Root
        {
            get;
        }

        internal sealed class State
        {
            private WeakReference<ResourceSystem> _source;
            internal bool IsPreviousService => _source != null &&
                (!_source.TryGetTarget(out var source) || !ReferenceEquals(source, ResourceSystem.Current));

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
            internal HashSet<string> ExpandedSections { get; } = new(StringComparer.Ordinal);
            internal bool HasSectionChoice
            {
                get; set;
            }
            internal string Filter { get; set; } = "";
            internal bool OnlyShutdownBlockers
            {
                get; set;
            }
            internal int HistoryPage
            {
                get; set;
            }
            internal bool ShowStats
            {
                get; set;
            }
            internal bool IsHistoryExpanded
            {
                get; set;
            }

            internal void Record(ResourceDiagnosticsReport report, IReadOnlyList<ResourceDiagnosticsReport> history)
            {
                // 历史容量可以为零，仍要独立保留本次采集结果。浏览旧报告时只替换 Selected。
                var source = ResourceSystem.Current;
                _source = source == null ? null : new WeakReference<ResourceSystem>(source);
                Current = report;
                Selected = report;
                History = history;
                HistoryPage = 0;
            }
        }

        internal ResourceWorkbenchSnapshotView(State state)
        {
            _state = state;
            _filter = state.Filter.Trim();
            _scroll = Styled(new ScrollView { name = "workbench-snapshot" }, "yl-page-scroll");
            _scroll.AddToClassList(YLEditorFeedback.Scope);
            _scroll.contentContainer.AddToClassList("yl-page-content");
            Root = _scroll;
            var body = Styled(new VisualElement(), "yl-page-body");
            _scroll.Add(body);

            var overview = Styled(new VisualElement(), "yl-card");
            body.Add(overview);
            var controls = Styled(new VisualElement(), "yl-page-actions");
            overview.Add(controls);
            _capture = AddButton(controls, "workbench-snapshot-capture", "采集快照", Capture, "yl-primary");
            _capture.tooltip = "只读采集当前资源会话的持有记录和待归还句柄。";
            _copy = ResourceWorkbenchWindow.AddCopyAction(controls, "workbench-snapshot-copy", "复制当前快照摘要",
                "已复制资源持有快照摘要", CopySummary);
            _availability = MakeLabel("", "yl-card-copy", "workbench-snapshot-availability");
            overview.Add(_availability);
            _privacy = MakeLabel("快照详情包含原始资源键、持有者和错误。分享前请脱敏。",
                "yl-snapshot-notice", "workbench-snapshot-privacy");
            overview.Add(_privacy);
            _empty = MakeLabel("", "yl-card-copy", "workbench-snapshot-empty");
            overview.Add(_empty);
            _summary = MakeLabel("", "yl-snapshot-meta", "workbench-snapshot-summary");
            overview.Add(_summary);
            _metrics = Styled(new VisualElement(), "yl-snapshot-metrics");
            overview.Add(_metrics);
            _stats = Styled(new Foldout { name = "workbench-snapshot-stats", text = "快照详情" }, "yl-snapshot-section");
            _stats.SetValueWithoutNotify(state.ShowStats);
            _stats.RegisterValueChangedCallback(evt => state.ShowStats = evt.newValue);
            _moreMetrics = Styled(new VisualElement(), "yl-snapshot-metrics");
            _stats.Add(_moreMetrics);
            overview.Add(_stats);

            _history = Styled(new Foldout { name = "workbench-snapshot-history" }, "yl-snapshot-section");
            _history.SetValueWithoutNotify(state.IsHistoryExpanded);
            _history.RegisterValueChangedCallback(evt =>
            {
                _state.IsHistoryExpanded = evt.newValue;
                RefreshHistory();
            });
            _historyRows = new VisualElement();
            _history.Add(_historyRows);
            var pager = Styled(new VisualElement(), "yl-page-actions");
            _history.Add(pager);
            _historyNewer = AddButton(pager, "workbench-snapshot-history-newer", "较新",
                () => ChangeHistoryPage(-1), "yl-secondary");
            _historyOlder = AddButton(pager, "workbench-snapshot-history-older", "较早",
                () => ChangeHistoryPage(1), "yl-secondary");
            _historyPage = MakeLabel("", "yl-snapshot-meta");
            pager.Add(_historyPage);
            overview.Add(_history);

            _details = new VisualElement { name = "workbench-snapshot-details" };
            body.Add(_details);
            var filters = Styled(new VisualElement(), "yl-page-actions");
            _details.Add(filters);
            var search = Styled(new VisualElement(), "yl-snapshot-search-controls");
            filters.Add(search);
            var filter = YLEditorSearch.Add(search, "workbench-snapshot-filter", "搜索资源键、持有者、编号或错误", state.Filter,
                "yl-snapshot-search");
            filter.RegisterValueChangedCallback(HandleFilterChange);
            _locate = AddButton(search, "workbench-snapshot-locate", "定位首个匹配",
                () => LocateSection(_firstMatch), "yl-secondary");
            YLEditorIcon.Leading(_locate, "locate");
            var options = Styled(new VisualElement(), "yl-row");
            options.AddToClassList("yl-snapshot-options");
            filters.Add(options);
            var blockers = new Toggle
            {
                name = "workbench-snapshot-blockers",
                text = "仅看停止阻塞",
                tooltip = "只显示采样时阻塞停止的租约，可与搜索叠加。停止冻结完成前尚未判定。"
            };
            blockers.SetValueWithoutNotify(state.OnlyShutdownBlockers);
            blockers.RegisterValueChangedCallback(evt =>
            {
                _state.OnlyShutdownBlockers = evt.newValue;
                RefreshFilter();
            });
            options.Add(blockers);
            _results = MakeLabel("", "yl-snapshot-meta", "workbench-snapshot-results");
            _results.AddToClassList("yl-snapshot-results");
            options.Add(_results);
            _scan = Root.schedule.Execute(AdvanceSections).Every(16);
            _scan.Pause();
            _reveal = Root.schedule.Execute(RevealLocation).Every(16);
            _reveal.Pause();
            _fadeLocation = Root.schedule.Execute(FadeLocation);
            _fadeLocation.Pause();
            _clearLocationHighlight = Root.schedule.Execute(ClearLocationHighlight);
            _clearLocationHighlight.Pause();
            Root.RegisterCallback<AttachToPanelEvent>(HandleAttach);
            Root.RegisterCallback<DetachFromPanelEvent>(HandleDetach);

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

            bool hasReport = _state.Selected != null;
            if (!hasReport)
            {
                _empty.text = canCapture ? "尚未采集快照。" : isPlaying
                    ? "启动资源服务后可采集快照。"
                    : "进入运行模式并启动资源服务后可采集快照。";
            }
            else if (!canCapture)
            {
                _availability.text = isPlaying
                    ? "资源服务未运行，以下为采集时的状态。"
                    : "当前为编辑态，显示已采集的快照。";
            }
            else if (_state.IsPreviousService)
            {
                _availability.text = "以下为上一服务的快照，租约编号仅在原服务内有效。请重新采集。";
            }
            var display = hasReport && (!canCapture || _state.IsPreviousService) ? DisplayStyle.Flex : DisplayStyle.None;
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
            RefreshAvailability();
            RefreshHistory();
            RefreshSelected();
        }

        private void RefreshHistory()
        {
            int count = _state.History.Count;
            _historyRows.Clear();
            _history.text = $"快照历史（{count}）";
            _history.style.display = count > 1 ? DisplayStyle.Flex : DisplayStyle.None;
            var pages = HistoryPages;
            _state.HistoryPage = Math.Clamp(_state.HistoryPage, 0, pages - 1);
            _historyNewer.SetEnabled(_state.HistoryPage > 0);
            _historyOlder.SetEnabled(_state.HistoryPage + 1 < pages);
            _historyPage.parent.style.display = pages > 1 ? DisplayStyle.Flex : DisplayStyle.None;
            _historyPage.text = $"第 {_state.HistoryPage + 1} / {pages} 页";
            if (_state.Current == null || !_state.IsHistoryExpanded || count == 0)
            {
                return;
            }

            int first = _state.HistoryPage * HistoryPageSize;
            int last = Math.Min(first + HistoryPageSize, count);
            for (var offset = first; offset < last; offset++)
            {
                int index = count - 1 - offset;
                var report = _state.History[index];
                string marker = ReferenceEquals(report, _state.Current) ? " · 最新采集" : "";
                var row = AddButton(_historyRows, $"workbench-snapshot-history-{index}",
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
                }
            }
        }

        private int HistoryPages => (_state.History.Count - 1) / HistoryPageSize + 1;

        private void ChangeHistoryPage(int offset)
        {
            int next = _state.HistoryPage + offset;
            if (next < 0 || next >= HistoryPages)
            {
                return;
            }

            var trigger = offset > 0 ? _historyOlder : _historyNewer;
            var other = offset > 0 ? _historyNewer : _historyOlder;
            bool hadKeyboardFocus = YLEditorInteraction.IsKeyboard(trigger) &&
                trigger.focusController?.focusedElement == trigger;
            _state.HistoryPage = next;
            RefreshHistory();
            if (hadKeyboardFocus && !trigger.enabledInHierarchy)
            {
                other.Focus();
            }
        }

        private void RefreshSelected()
        {
            _scan.Pause();
            ClearLocation();
            _firstMatch = null;
            _locate.SetEnabled(false);
            foreach (var section in _sections)
            {
                section.Foldout.RemoveFromHierarchy();
            }
            _sections.Clear();
            _nextSection = 0;
            _metrics.Clear();
            _moreMetrics.Clear();

            var report = _state.Selected;
            bool hasReport = report != null;
            _empty.style.display = hasReport ? DisplayStyle.None : DisplayStyle.Flex;
            _privacy.style.display = hasReport ? DisplayStyle.Flex : DisplayStyle.None;
            _summary.style.display = hasReport ? DisplayStyle.Flex : DisplayStyle.None;
            _details.style.display = hasReport ? DisplayStyle.Flex : DisplayStyle.None;
            _stats.style.display = hasReport ? DisplayStyle.Flex : DisplayStyle.None;
            _copy.style.display = hasReport ? DisplayStyle.Flex : DisplayStyle.None;
            _copy.SetEnabled(hasReport);
            if (!hasReport)
            {
                return;
            }

            string selection = ReferenceEquals(report, _state.Current) ? "最新采集" : "历史快照";
            string errorCount = report.Errors.Count == 0 ? "" : $"  ·  清理错误 {report.Errors.Count}";
            string pending = report.PendingWorkCount == 0 ? "" : $"  ·  待完成工作 {report.PendingWorkCount}";
            _summary.text = $"{selection}  ·  {Stamp(report)}{pending}{errorCount}";
            _summary.EnableInClassList("yl-error", report.Errors.Count > 0);

            var requests = AddSection("requests", "请求", report.Requests, row =>
                ($"#{row.Id} {row.Operation} | {row.Key} | {OwnerName(row.Owner)} | {row.Status}", row.Error));
            var scopes = AddSection("scopes", "资源作用域", report.Scopes, row =>
                ($"{OwnerName(row.Owner)} | 租约 {row.LeaseCount} | {(row.IsClosing ? "正在关闭" : "使用中")}", row.Error));
            var leaseText = new StringBuilder(96);
            var leases = AddSection("leases", "资源租约", report.Leases, row => (LeaseLine(row, leaseText), null));
            AddSection("pools", "预制体池", report.Pools, row =>
                ($"{row.Key} | {row.Policy} | {row.Scene} | {(row.IsRetired ? "已停用" : "使用中")} | " +
                 $"空闲 {row.IdleCount} · 活跃 {row.ActiveCount} · 清理 {row.CleanupCount} · 转换 {row.Transitions}", null));
            AddSection("scenes", "场景操作", report.Scenes, row =>
                ($"#{row.Sequence} {row.Key} | {OwnerName(row.Owner)} | {row.Scene} | {row.State}", row.Error));
            var handles = AddSection("draining-handles", "等待归还的句柄", report.DrainingHandles, row =>
                ($"{row.Operation} | {row.Key} | {OwnerName(row.Owner)}", null));
            var errors = AddSection("errors", "清理错误", report.Errors, error => (null, error));
            ExpandInitialSection(errors, leases, handles);

            AddMetric(_metrics, "采集时状态", StateName(report.State));
            AddMetric(_metrics, "租约", leases.Count.ToString(), leases);
            AddMetric(_metrics, "停止阻塞", Blockers(report));
            AddMetric(_moreMetrics, "请求", requests.Count.ToString(), requests);
            AddMetric(_moreMetrics, "作用域", scopes.Count.ToString(), scopes);
            AddMetric(_moreMetrics, "待归还句柄", handles.Count.ToString(), handles);
            AddMetric(_moreMetrics, "预制体池", report.Pools.Count.ToString());
            AddMetric(_moreMetrics, "场景操作", report.Scenes.Count.ToString());
            AddMetric(_moreMetrics, "待完成工作", report.PendingWorkCount.ToString());
            RefreshMatchSummary();
            QueueScan();
        }

        private void ExpandInitialSection(Section errors, Section leases, Section handles)
        {
            // 空快照不消耗首次展开机会，用户主动全部收起后也不再自动展开。
            if (_state.HasSectionChoice)
            {
                return;
            }
            var first = errors.Count > 0 ? errors : leases.Count > 0 ? leases :
                handles.Count > 0 ? handles : _sections.Find(item => item.Count > 0);
            if (first != null)
            {
                _state.HasSectionChoice = true;
                _state.ExpandedSections.Add(first.Id);
                first.Foldout.SetValueWithoutNotify(true);
            }
        }

        private void AddMetric(VisualElement parent, string caption, string value, Section section = null)
        {
            Action locate = section is { Count: > 0 } ? () => LocateSection(section) : null;
            var metric = ResourceWorkbenchWindow.AddMetric(parent, caption, value, locate, "yl-snapshot-metric");
            if (caption == "停止阻塞")
            {
                metric.name = "workbench-snapshot-blocker-count";
            }
            if (locate != null)
            {
                section.Metric = metric;
                var id = section.Id == "draining-handles" ? "handles" : section.Id;
                metric.name = "workbench-snapshot-metric-" + id;
                metric.tooltip = $"定位{caption}的首条匹配记录。筛选结束后若无匹配，定位分区标题。";
            }
        }

        private Section AddSection<T>(
            string id, string caption, IReadOnlyList<T> rows, Func<T, (string Text, string Error)> format)
        {
            var section = new Section(id, caption, rows.Count, index => format(rows[index]),
                rows as IReadOnlyList<ResourceLeaseDiagnostics>);
            section.Foldout.style.display = section.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            section.Foldout.SetValueWithoutNotify(section.Count > 0 && _state.ExpandedSections.Contains(id));
            section.Reset(_filter, _state.OnlyShutdownBlockers);
            section.Foldout.RegisterValueChangedCallback(evt =>
            {
                if (evt.target != section.Foldout)
                {
                    return;
                }
                _state.HasSectionChoice = true;
                if (evt.newValue)
                {
                    _state.ExpandedSections.Add(id);
                    QueueScan();
                }
                else
                {
                    _state.ExpandedSections.Remove(id);
                    if (_locatedRow != null && section.Foldout.Contains(_locatedRow))
                    {
                        ClearLocation();
                    }
                    section.ClearRows();
                }
            });
            _sections.Add(section);
            _details.Add(section.Foldout);
            return section;
        }

        private void HandleFilterChange(ChangeEvent<string> evt)
        {
            _state.Filter = evt.newValue ?? "";
            string filter = _state.Filter.Trim();
            if (string.Equals(filter, _filter, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _filter = filter;
            RefreshFilter(FilterDelayMilliseconds);
        }

        private void RefreshFilter(int delayMilliseconds = 0)
        {
            _scan.Pause();
            ClearLocation();
            _nextSection = 0;
            foreach (var section in _sections)
            {
                section.Reset(_filter, _state.OnlyShutdownBlockers);
            }
            RefreshMatchSummary();
            QueueScan(delayMilliseconds);
        }

        private void QueueScan(int delayMilliseconds = 0)
        {
            if (_scan.isActive)
            {
                return;
            }
            foreach (var section in _sections)
            {
                if (section.NeedsScan || section.NeedsRows)
                {
                    _scan.ExecuteLater(delayMilliseconds);
                    return;
                }
            }
        }

        private void AdvanceSections()
        {
            int remaining = ScanBatchSize;
            int visibleRows = PresentationBatchSize;
            // 轮换起点。匹配计数和展开区的行各用自己的预算，折叠区也参与计数。
            for (int visited = 0; visited < _sections.Count; visited++)
            {
                var section = _sections[(_nextSection + visited) % _sections.Count];
                if (section.NeedsScan && remaining > 0)
                {
                    section.Scan(_filter, ref remaining);
                }
                if (section.NeedsRows && visibleRows > 0)
                {
                    section.Render(ref visibleRows);
                }
            }
            _nextSection = (_nextSection + 1) % _sections.Count;
            RefreshMatchSummary();
            foreach (var section in _sections)
            {
                if (section.NeedsScan || section.NeedsRows)
                {
                    return;
                }
            }
            _scan.Pause();
        }

        private void RefreshMatchSummary()
        {
            int total = 0;
            int matches = 0;
            bool isSearching = false;
            Section firstMatch = null;
            foreach (var section in _sections)
            {
                if (section.Metric != null && section.Metric.enabledSelf != section.CanLocate)
                {
                    section.Metric.SetEnabled(section.CanLocate);
                }
                // 扫描按批次轮换。前面的分区若还没扫完，后面先发现的命中项不一定是界面顺序上的第一项。
                if (!isSearching && firstMatch == null && section.MatchCount > 0)
                {
                    firstMatch = section;
                }
                total += section.Count;
                matches += section.MatchCount;
                isSearching |= section.NeedsScan;
            }
            _firstMatch = firstMatch;
            bool hasFilter = _filter.Length != 0 || _state.OnlyShutdownBlockers;
            bool canLocate = hasFilter && firstMatch != null;
            if (_locate.enabledSelf != canLocate)
            {
                _locate.SetEnabled(canLocate);
            }
            string summary = !hasFilter ? $"共 {total} 条记录" : isSearching
                ? "正在筛选…"
                : $"命中 {matches} / {total} 条记录";
            if (hasFilter && !isSearching && matches == 0)
            {
                summary += "，请调整筛选";
            }
            if (_state.OnlyShutdownBlockers && _state.Selected is ResourceDiagnosticsReport report)
            {
                if (!report.HasShutdownAssessment)
                {
                    summary = "尚未判定，请在停止冻结完成后重新采集。";
                }
                else if (report.ShutdownBlockerCount == 0)
                {
                    summary = "无停止阻塞，仍需核对清理进度与错误。";
                }
            }
            if (_results.text != summary)
            {
                _results.text = summary;
            }
        }

        private void LocateSection(Section section)
        {
            if (section == null || !section.CanLocate)
            {
                return;
            }

            ClearLocation();
            if (section.MatchCount == 0)
            {
                // 指标显示采集总数，筛选后该区可能没有匹配。保留筛选和原折叠状态。
                var heading = section.Foldout.Q<Toggle>();
                _scroll.ScrollTo(heading);
                heading.Focus();
                return;
            }
            section.Foldout.value = true;
            if (section.NeedsRows)
            {
                int firstRow = 1;
                section.Render(ref firstRow);
            }
            _locatedRow = section.FirstRow;
            _locatedRow.AddToClassList(LocatedClass);
            _reveal.ExecuteLater(0);
            _fadeLocation.ExecuteLater(HighlightMilliseconds);
        }

        private void RevealLocation()
        {
            if (_locatedRow == null || _locatedRow.panel == null || !(_locatedRow.layout.height > 0))
            {
                return;
            }
            _scroll.ScrollTo(_locatedRow);
            _locatedRow.Q<Toggle>().Focus();
            _reveal.Pause();
        }

        private void ClearLocation()
        {
            _reveal.Pause();
            _fadeLocation.Pause();
            _clearLocationHighlight.Pause();
            ClearLocationHighlight();
            _locatedRow = null;
        }

        private void FadeLocation()
        {
            if (YLEditorInteraction.IsReduced(Root))
            {
                ClearLocationHighlight();
                return;
            }
            _locatedRow.AddToClassList(LocationFadingClass);
            _clearLocationHighlight.ExecuteLater(HighlightFadeMilliseconds);
        }

        private void ClearLocationHighlight()
        {
            _locatedRow?.RemoveFromClassList(LocationFadingClass);
            _locatedRow?.RemoveFromClassList(LocatedClass);
        }

        private void HandleAttach(AttachToPanelEvent evt)
        {
            if (evt.target == Root)
            {
                QueueScan();
            }
        }

        private void HandleDetach(DetachFromPanelEvent evt)
        {
            if (evt.target == Root)
            {
                _scan.Pause();
                ClearLocation();
            }
        }

        private void CopySummary()
        {
            var report = _state.Selected;
            if (report == null)
            {
                return;
            }

            EditorGUIUtility.systemCopyBuffer = Summary(report, localizedState: true);
        }

        public void Dispose()
        {
            Root.UnregisterCallback<AttachToPanelEvent>(HandleAttach);
            Root.UnregisterCallback<DetachFromPanelEvent>(HandleDetach);
            _scan.Pause();
            ClearLocation();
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
            private readonly string _caption;
            private readonly StringBuilder _leasePreview;
            private readonly Func<int, (string Text, string Error)> _format;
            private readonly IReadOnlyList<ResourceLeaseDiagnostics> _leases;
            private bool _onlyShutdownBlockers;
            private readonly VisualElement _rows;
            private readonly Label _status;
            private List<int> _matchedIndices;
            private int _cursor;
            private bool _hasFilter;

            internal string Id
            {
                get;
            }
            internal Foldout Foldout
            {
                get;
            }
            internal VisualElement Metric
            {
                get; set;
            }
            internal int Count
            {
                get;
            }
            internal int MatchCount
            {
                get; private set;
            }
            internal bool NeedsScan => _hasFilter && _cursor < Count;
            internal bool CanLocate => MatchCount > 0 || !NeedsScan;
            internal bool NeedsRows => Foldout.value && _rows.childCount < Math.Min(MatchCount, Limit);
            internal VisualElement FirstRow => _rows[0];

            internal Section(string id, string caption, int count, Func<int, (string Text, string Error)> format,
                IReadOnlyList<ResourceLeaseDiagnostics> leases)
            {
                _leases = leases;
                _leasePreview = leases == null ? null : new StringBuilder(96);
                Id = id;
                Count = count;
                _caption = caption;
                _format = format;
                string name = "workbench-snapshot-" + id;
                Foldout = Styled(new Foldout { name = name }, "yl-snapshot-section");
                _rows = new VisualElement { name = name + "-rows" };
                Foldout.Add(_rows);
                _status = MakeLabel("", "yl-card-copy", name + "-status");
                Foldout.Add(_status);
            }

            internal void Reset(string filter, bool onlyShutdownBlockers)
            {
                _onlyShutdownBlockers = onlyShutdownBlockers;
                _hasFilter = onlyShutdownBlockers || filter.Length != 0;
                // 非租约分区不可能有阻塞项，保留计数和指标跳转，无需扫描原文。
                _cursor = onlyShutdownBlockers && _leases == null ? Count : 0;
                MatchCount = _hasFilter ? 0 : Count;
                _matchedIndices?.Clear();
                ClearRows();
                RefreshHeading();
                RefreshStatus();
            }

            internal void ClearRows() => _rows.Clear();

            internal void Scan(string filter, ref int remaining)
            {
                while (_cursor < Count && remaining > 0)
                {
                    int index = _cursor++;
                    remaining--;
                    if (_onlyShutdownBlockers && !_leases[index].BlocksShutdown)
                    {
                        continue;
                    }
                    if (filter.Length != 0)
                    {
                        var (text, error) = _format(index);
                        if (!Matches(filter, text, _leases == null ? error : _leases[index].Kind))
                        {
                            continue;
                        }
                    }
                    // 只保存能展示的行号，超过展示上限后仍继续统计，以免把已显示条数当成命中总数。
                    if (MatchCount < Limit)
                    {
                        (_matchedIndices ??= new List<int>()).Add(index);
                    }
                    MatchCount++;
                }
                if (!NeedsScan)
                {
                    RefreshHeading();
                    RefreshStatus();
                }
            }

            internal void Render(ref int visibleRows)
            {
                int end = Math.Min(MatchCount, Limit);
                while (_rows.childCount < end && visibleRows > 0)
                {
                    int index = _hasFilter ? _matchedIndices[_rows.childCount] : _rows.childCount;
                    var (text, error) = _format(index);
                    string caption = _leases != null ? LeasePreview(_leases[index], _leasePreview) : Preview(text, error);
                    var row = Styled(new Foldout { value = false }, "yl-snapshot-row");
                    var toggle = row.Q<Toggle>();
                    toggle.text = string.IsNullOrEmpty(caption) ? "未标注" : caption;
                    var label = toggle.Q<Label>();
                    label.enableRichText = false;
                    label.AddToClassList("yl-snapshot-row-text");
                    toggle.tooltip = "展开查看完整记录";
                    row.RegisterValueChangedCallback(evt =>
                    {
                        if (evt.newValue && row.childCount == 0)
                        {
                            if (_leases != null)
                            {
                                var lease = _leases[index];
                                row.Add(MakeLabel($"资源键  {lease.Key}", "yl-snapshot-row-text"));
                                row.Add(MakeLabel($"持有者  {OwnerName(lease.Owner)}    原始类型  {lease.Kind}", "yl-snapshot-meta"));
                            }
                            else if (text != null)
                            {
                                row.Add(MakeLabel(text, "yl-snapshot-row-text"));
                            }
                            if (!string.IsNullOrEmpty(error))
                            {
                                row.Add(MakeLabel(error, "yl-snapshot-row-error"));
                            }
                        }
                    });
                    _rows.Add(row);
                    visibleRows--;
                }
                RefreshStatus();
            }

            private string Preview(string text, string error)
            {
                if (text == null)
                {
                    return ShortValue(error);
                }
                // 请求号和场景序号是行身份，只缩短编号之后的名称和其他字段。
                string prefix = "";
                if (Id is "requests" or "scenes")
                {
                    int start = text.IndexOf(' ') + 1;
                    prefix = text.Substring(0, start);
                    text = text.Substring(start);
                }
                var fields = text.Split('|');
                for (int i = 0; i < fields.Length; i++)
                {
                    fields[i] = ShortValue(fields[i].Trim());
                }
                return prefix + string.Join("  ·  ", fields) + (string.IsNullOrEmpty(error) ? "" : "  ·  有错误");
            }

            private void RefreshHeading()
            {
                Foldout.text = !_hasFilter ? $"{_caption} · {Count}" : NeedsScan
                    ? $"{_caption} · 正在筛选（{Count} 条）"
                    : $"{_caption} · 命中 {MatchCount} / {Count}";
            }

            private void RefreshStatus()
            {
                string message = GetStatusMessage();
                if (_status.text != message)
                {
                    _status.text = message;
                    _status.style.display = message.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                }
            }

            private string GetStatusMessage()
            {
                if (NeedsScan)
                {
                    return "正在筛选…";
                }
                return _rows.childCount == Limit && MatchCount > Limit
                    ? $"已显示前 {Limit} 条匹配记录（共 {MatchCount} 条）。"
                    : "";
            }
        }
    }
}
