using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Resource;

namespace YLFramework.Editor.Resource
{
    internal sealed class ResourceWorkbenchDiagnosticsView : IDisposable
    {
        private const float CompactWidth = 700f;
        private static readonly CustomStyleProperty<Color> _selectionColor = new("--unity-selection-color");
        private readonly State _state;
        private readonly ResourceWorkbenchSnapshotView.State _snapshots;
        private readonly VisualElement _body;
        private readonly Button _eventsTab;
        private readonly Button _snapshotsTab;
        private EventsView _events;
        private ResourceWorkbenchSnapshotView _snapshotView;

        internal ResourceWorkbenchDiagnosticsView(State state, ResourceWorkbenchSnapshotView.State snapshots)
        {
            _state = state;
            _snapshots = snapshots;
            Root = new VisualElement { name = "workbench-diagnostics" };
            Root.AddToClassList("yl-diagnostics");
            Root.RegisterCallback<GeometryChangedEvent>(HandleResize);
            var segments = new VisualElement();
            segments.AddToClassList("yl-diagnostics-segments");
            _eventsTab = new Button(() => SwitchView(false))
            {
                name = "workbench-diagnostics-events-tab",
                text = "请求事件",
                tooltip = "按时间排查请求结果、耗时和错误类别。资源键和持有者显示为会话指纹。"
            };
            _snapshotsTab = new Button(() => SwitchView(true))
            {
                name = "workbench-diagnostics-snapshots-tab",
                text = "资源持有快照",
                tooltip = "查看手动采集的 Scope、Lease 和待归还句柄。详情可能含原始资源键、持有者和错误。"
            };
            foreach (var tab in new[] { _eventsTab, _snapshotsTab })
            {
                tab.AddToClassList("yl-diagnostics-segment");
                segments.Add(tab);
            }
            var header = new VisualElement();
            header.AddToClassList("yl-diagnostics-heading");
            header.Add(segments);
            ResourceWorkbenchWindow.AddSectionHelp(header, segments, "workbench-help-diagnostics",
                "预约只对下次运行有效。退出运行时清空请求事件和淘汰计数。快照需手动采集，分享前请脱敏。");
            Root.Add(header);
            _body = new VisualElement();
            _body.AddToClassList("yl-diagnostics-body");
            Root.Add(_body);
            SwitchView(_state.IsSnapshotSelected);
        }

        internal VisualElement Root
        {
            get;
        }

        internal void Refresh()
        {
            if (_events != null)
            {
                if (_state.RefreshEvents())
                {
                    _events.RefreshEvents();
                }
                _events.RefreshControls();
            }
            _snapshotView?.RefreshAvailability();
        }

        private void SwitchView(bool isSnapshotSelected)
        {
            if ((_events != null && !isSnapshotSelected) || (_snapshotView != null && isSnapshotSelected))
            {
                return;
            }
            ReleaseViews();
            _body.Clear();
            _state.IsSnapshotSelected = isSnapshotSelected;
            _eventsTab.EnableInClassList("yl-tab-active", !isSnapshotSelected);
            _snapshotsTab.EnableInClassList("yl-tab-active", isSnapshotSelected);
            if (isSnapshotSelected)
            {
                _snapshotView = new ResourceWorkbenchSnapshotView(_snapshots);
                _body.Add(_snapshotView.Root);
            }
            else
            {
                _state.RefreshEvents();
                _events = new EventsView(_state);
                _body.Add(_events.Root);
            }
        }

        private void HandleResize(GeometryChangedEvent evt)
        {
            Root.EnableInClassList("yl-diagnostics-compact", evt.newRect.width < CompactWidth);
            Root.EnableInClassList("yl-diagnostics-short", evt.newRect.height < 340f);
        }

        private void ReleaseViews()
        {
            _events?.Dispose();
            _events = null;
            _snapshotView?.Dispose();
            _snapshotView = null;
        }

        public void Dispose()
        {
            Root.UnregisterCallback<GeometryChangedEvent>(HandleResize);
            ReleaseViews();
            _body.Clear();
        }

        internal sealed class State
        {
            private long _revision = -1;
            internal bool IsSnapshotSelected;
            internal bool IsFailureFilterEnabled;
            internal string Query = "";
            internal EventItem Selected;
            internal EventItem[] Events { get; private set; } = Array.Empty<EventItem>();
            internal string[] DisplayedEvents { get; private set; } = Array.Empty<string>();
            internal long Dropped
            {
                get; private set;
            }

            internal bool RefreshEvents()
            {
                if (_revision == ResourceEventHistory.Revision)
                {
                    return false;
                }
                _revision = ResourceEventHistory.Revision;
                return UpdateEvents(ResourceEventHistory.Read(), ResourceEventHistory.Dropped);
            }

            internal bool UpdateEvents(ResourceEventRow[] rows, long dropped)
            {
                bool hasChanged = dropped != Dropped;
                Dropped = dropped;
                // 输入按入环顺序排列。最新行未变且数量相同时，只更新计数。
                if (rows.Length == Events.Length &&
                    (rows.Length == 0 || Events[0].Matches(rows[rows.Length - 1])))
                {
                    return hasChanged;
                }

                var events = new EventItem[rows.Length];
                var text = new string[rows.Length];
                for (int i = 0; i < rows.Length; i++)
                {
                    var row = rows[rows.Length - i - 1];
                    // 界面按新到旧排列，用序号差定位能复用的旧行。清空后序号会重用，须再核对请求和会话才能保留选中项。
                    long previousIndex = Events.Length == 0 ? -1 : Events[0].Row.Sequence - row.Sequence;
                    var previous = previousIndex >= 0 && previousIndex < Events.Length ? Events[(int)previousIndex] : null;
                    var item = previous != null && previous.Matches(row) ? previous : new EventItem(row);
                    events[i] = item;
                    text[i] = item.Text;
                }
                Events = events;
                DisplayedEvents = text;
                if (Array.IndexOf(events, Selected) < 0)
                {
                    Selected = null;
                }
                return true;
            }
        }

        internal sealed class EventItem
        {
            internal readonly ResourceEventRow Row;
            internal readonly string Text;

            internal EventItem(ResourceEventRow row)
            {
                Row = row;
                Text = FormatEvent(row);
            }

            internal bool Matches(ResourceEventRow row) => Row.Sequence == row.Sequence &&
                Row.SessionId == row.SessionId && Row.RequestId == row.RequestId;

            private static string FormatEvent(ResourceEventRow row)
            {
                string Fingerprint(ulong value) => value == 0 ? "(empty)" : value.ToString("X16");
                string diagnostic = row.DiagnosticId == 0 ? "" : $" Snapshot DiagnosticId {row.DiagnosticId}";
                return $"#{row.Sequence} session {row.SessionId} request {row.RequestId}{diagnostic} load {row.LoadId} work {row.WorkId} | " +
                    $"{row.Source} {row.Phase} {row.Kind} {row.Role} | key {Fingerprint(row.KeyFingerprint)} owner {Fingerprint(row.OwnerFingerprint)} | " +
                    $"{row.ElapsedMilliseconds:F2} ms | {row.Status} {row.Error}{(row.Late ? " (late)" : "")}";
            }
        }

        private sealed class EventsView : IDisposable
        {
            private readonly State _state;
            private readonly Label _status;
            private readonly Label _counts;
            private readonly Button _record;
            private readonly Button _more;
            private readonly Button _clear;
            private readonly Button _all;
            private readonly Button _failed;
            private readonly ToolbarSearchField _search;
            private readonly Button _copy;
            private readonly VisualElement _emptyView;
            private readonly Label _empty;
            private string _noEvents;
            private readonly Button _clearFilters;
            private readonly VisualElement _overview;
            private readonly Label _summary;
            private readonly Button _toggleRaw;
            private readonly ScrollView _raw;
            private readonly Label _detail;
            private readonly EventRow _header;
            private readonly ListView _list;
            private readonly IVisualElementScheduledItem _revealSelection;
            private readonly List<EventItem> _shown = new();
            private (bool IsPlaying, bool CanArm, bool HasService, bool IsRecording, bool IsArmed, bool IsWaiting)? _controls;

            internal EventsView(State state)
            {
                _state = state;
                Root = new VisualElement { name = "workbench-events" };
                Root.AddToClassList("yl-card");
                Root.AddToClassList("yl-settings-card");
                Root.AddToClassList("yl-diagnostics-events");

                var toolbar = Toolbar("workbench-event-toolbar");
                toolbar.AddToClassList("yl-diagnostics-record-controls");
                _status = LiteralLabel("", "yl-diagnostics-status", "workbench-event-record-status");
                toolbar.Add(_status);
                _counts = LiteralLabel("", "yl-muted", "workbench-event-counts");
                toolbar.Add(_counts);
                _record = AddButton(toolbar, "workbench-event-record", "", ToggleRecording, "yl-primary");

                var filters = Toolbar("workbench-event-filters");
                _search = AddSearch(filters, "workbench-event-filter", "yl-diagnostics-search", "搜索请求事件", state.Query);
                _search.tooltip = "可搜索来源、阶段、类型、状态、编号、指纹或迟到标记。";
                _search.RegisterValueChangedCallback(HandleQueryChange);
                var filterTrack = new VisualElement();
                filterTrack.AddToClassList("yl-diagnostics-filter-track");
                filters.Add(filterTrack);
                _all = AddButton(filterTrack, "workbench-event-all", "全部", () => FilterFailures(false), "yl-diagnostics-segment");
                _failed = AddButton(filterTrack, "workbench-event-failures", "仅失败",
                    () => FilterFailures(true), "yl-diagnostics-segment");
                _copy = ResourceWorkbenchWindow.AddCopyAction(filters, "workbench-event-copy", "复制筛选结果",
                    "已复制筛选结果", CopyResults);
                _more = AddButton(filters, "workbench-event-more", "更多操作", ToggleMore, "yl-secondary");
                _more.AddToClassList("yl-diagnostics-more");
                _clear = AddButton(filters, "workbench-event-clear", "", ClearEvents, "yl-danger");
                _clear.tooltip = "清空所有保留的请求事件，包括当前筛选条件下未显示的事件";
                SetMoreExpanded(false);

                _header = new EventRow();
                _header.SetHeading();
                Root.Add(_header);

                _list = new ListView
                {
                    name = "workbench-event-list",
                    itemsSource = _shown,
                    makeItem = CreateRow,
                    bindItem = (element, index) => ((EventRow)element).Bind(_shown[index]),
                    selectionType = SelectionType.Single,
                    fixedItemHeight = 27,
                    showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly
                };
                _list.AddToClassList("yl-diagnostics-event-list");
                ResourceWorkbenchInteraction.BindCollection(_list);
                // 等摘要和原文改变视口高度后按最终选区定位，录制刷新不抢用户的阅读位置。
                _revealSelection = _list.schedule.Execute(() => ResourceWorkbenchInteraction.RevealSelectedItem(_list));
                _revealSelection.Pause();
                _list.RegisterCallback<GeometryChangedEvent>(HandleListResize);
                _list.selectionChanged += SelectRow;
                Root.Add(_list);

                _emptyView = new VisualElement();
                _emptyView.AddToClassList("yl-diagnostics-empty");
                _empty = LiteralLabel("", "yl-card-copy", "workbench-event-empty");
                _emptyView.Add(_empty);
                _clearFilters = AddButton(_emptyView, "workbench-event-clear-filters", "清除筛选", ClearFilters, "yl-secondary");
                Root.Add(_emptyView);

                _overview = new VisualElement();
                _overview.AddToClassList("yl-event-overview");
                _summary = LiteralLabel("", "yl-event-summary", "workbench-event-summary");
                ResourceWorkbenchInteraction.ShowClippedText(_summary, _summary);
                _overview.Add(_summary);
                _toggleRaw = AddButton(_overview, "workbench-event-toggle-raw", "原文 ▾",
                    () => ShowRaw(_raw.style.display == DisplayStyle.None), "yl-secondary");
                _toggleRaw.AddToClassList("yl-tool-action");
                Root.Add(_overview);
                _raw = new ScrollView { name = "workbench-event-raw" };
                _raw.AddToClassList("yl-event-raw");
                Root.Add(_raw);
                _detail = LiteralLabel("", "yl-diagnostics-detail", "workbench-event-detail");
                _detail.AddToClassList("yl-card-copy");
                _detail.selection.isSelectable = true;
                _detail.RegisterCallback<CustomStyleResolvedEvent>(HandleSelectionStyle);
                _raw.Add(_detail);
                ShowRaw(false);
                RefreshControls();
                RefreshEvents();
            }

            private VisualElement CreateRow()
            {
                var row = new EventRow();
                row.RegisterCallback<GeometryChangedEvent>(evt =>
                {
                    if (evt.newRect.width <= 0 || row.panel == null || evt.newRect.width == evt.oldRect.width)
                    {
                        return;
                    }

                    // 表头底色铺满列表，文字避开选中边框与滚动条，跟随虚拟行的内容区。
                    var bounds = row.ChangeCoordinatesTo(Root, row.contentRect);
                    _header.style.paddingLeft = bounds.xMin - Root.contentRect.xMin;
                    _header.style.paddingRight = Root.contentRect.xMax - bounds.xMax;
                });
                return row;
            }

            internal VisualElement Root
            {
                get;
            }

            private VisualElement Toolbar(string name)
            {
                var toolbar = new VisualElement { name = name };
                toolbar.AddToClassList("yl-page-actions");
                toolbar.AddToClassList("yl-diagnostics-controls");
                Root.Add(toolbar);
                return toolbar;
            }

            internal void RefreshControls()
            {
                bool isPlaying = EditorApplication.isPlaying;
                var controls = (IsPlaying: isPlaying, CanArm: !EditorApplication.isPlayingOrWillChangePlaymode,
                    HasService: isPlaying && ResourceSystem.Current != null, IsRecording: ResourceEventHistory.IsRecording,
                    IsArmed: !isPlaying && ResourceEventHistory.IsNextPlayArmed,
                    IsWaiting: isPlaying && ResourceEventHistory.IsWaitingForSession);
                if (_controls.HasValue && _controls.Value == controls)
                {
                    return;
                }
                _controls = controls;
                _record.SetEnabled(isPlaying ? controls.IsRecording || controls.HasService : controls.CanArm);
                if (isPlaying)
                {
                    _record.text = controls.IsRecording ? "停止录制" : "开始录制";
                    _record.tooltip = controls.IsRecording ? "停止录制后保留已有记录。" :
                        controls.HasService ? null : "启动资源服务后可开始录制。";
                }
                else
                {
                    _record.text = controls.IsArmed ? "取消下次录制" : "下次运行时录制";
                    _record.tooltip = controls.IsArmed ? null :
                        "下次进入 Play Mode 后，资源会话启动时开始录制。即使本轮没有启动资源服务，预约也会失效。";
                }

                bool isActivelyRecording = isPlaying && controls.IsRecording && controls.HasService;
                bool isWaiting = controls.IsWaiting || (isPlaying && controls.IsRecording && !controls.HasService);
                if (!isPlaying)
                {
                    _status.text = controls.IsArmed ? "已预约录制" : "未预约";
                    _noEvents = controls.IsArmed ? "下次运行时，资源服务启动后自动录制。" : "暂无请求事件";
                }
                else if (isActivelyRecording)
                {
                    _status.text = "录制中";
                    _noEvents = "等待新的请求事件…";
                }
                else if (isWaiting)
                {
                    _status.text = "本轮等待资源会话";
                    _noEvents = "资源服务启动后自动录制。";
                }
                else
                {
                    _status.text = controls.HasService ? "已停止" : "服务未运行";
                    _noEvents = controls.HasService ? "暂无请求事件" : "启动资源服务后可录制。";
                }
                _status.EnableInClassList("yl-kpi-status-success", isActivelyRecording);
                _status.EnableInClassList("yl-kpi-status-warning", controls.IsArmed || isWaiting);
                if (_state.Events.Length == 0)
                {
                    _empty.text = _noEvents;
                }
            }

            internal void RefreshEvents()
            {
                int count = _state.Events.Length;
                _clear.text = $"清空全部 {count} 条";
                _clear.SetEnabled(count > 0);
                RefreshFilter(revealSelection: false);
            }

            private void ToggleMore()
            {
                if (_state.RefreshEvents())
                {
                    RefreshEvents();
                }
                SetMoreExpanded(_clear.style.display.value == DisplayStyle.None);
            }

            private void SetMoreExpanded(bool isExpanded)
            {
                _more.text = isExpanded ? "收起操作" : "更多操作";
                _clear.style.display = isExpanded ? DisplayStyle.Flex : DisplayStyle.None;
            }

            private void ClearEvents()
            {
                ResourceEventHistory.Clear();
                _state.RefreshEvents();
                RefreshEvents();
                SetMoreExpanded(false);
                _more.Focus();
            }

            private void ToggleRecording()
            {
                if (EditorApplication.isPlaying)
                {
                    if (ResourceEventHistory.IsRecording || ResourceSystem.Current != null)
                    {
                        ResourceEventHistory.SetRecording(!ResourceEventHistory.IsRecording);
                    }
                }
                else if (!EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    ResourceEventHistory.SetNextPlayRecording(!ResourceEventHistory.IsNextPlayArmed);
                }
                RefreshControls();
            }

            private void FilterFailures(bool isFailureFilterEnabled)
            {
                if (_state.IsFailureFilterEnabled == isFailureFilterEnabled)
                {
                    return;
                }
                _state.IsFailureFilterEnabled = isFailureFilterEnabled;
                RefreshFilter();
            }

            private void HandleQueryChange(ChangeEvent<string> evt)
            {
                _state.Query = evt.newValue ?? "";
                RefreshFilter();
            }

            private void ClearFilters()
            {
                _state.IsFailureFilterEnabled = false;
                _state.Query = "";
                _search.SetValueWithoutNotify("");
                RefreshFilter();
                (_search.Q<TextField>() as VisualElement ?? _search).Focus();
            }

            private void RefreshFilter(bool revealSelection = true)
            {
                _all.EnableInClassList("yl-tab-active", !_state.IsFailureFilterEnabled);
                _failed.EnableInClassList("yl-tab-active", _state.IsFailureFilterEnabled);
                _shown.Clear();
                string query = _state.Query.Trim();
                foreach (var item in _state.Events)
                {
                    if (_state.IsFailureFilterEnabled && item.Row.Status != ResourceRequestStatus.Failed)
                    {
                        continue;
                    }
                    // 允许用界面上的中文状态和迟到标记搜索，详情和复制仍使用同一份原始事件文本。
                    if (query.Length == 0 || Contains(item.Text, query) || Contains(StatusName(item.Row.Status), query) ||
                        Contains(LateMarker(item.Row), query))
                    {
                        _shown.Add(item);
                    }
                }

                bool filtered = _state.IsFailureFilterEnabled || _state.Query.Length > 0;
                if (filtered)
                {
                    _counts.text = $"命中 {_shown.Count} 条 · 保留 {_state.Events.Length} 条 · 淘汰 {_state.Dropped} 条";
                }
                else if (_state.Dropped > 0)
                {
                    _counts.text = $"保留 {_state.Events.Length} 条 · 淘汰 {_state.Dropped} 条";
                }
                else
                {
                    _counts.text = _state.Events.Length == 0 ? "" : $"保留 {_state.Events.Length} 条";
                }
                int selectedIndex = _shown.IndexOf(_state.Selected);
                _list.SetSelectionWithoutNotify(selectedIndex < 0 ? Array.Empty<int>() : new[] { selectedIndex });
                _list.RefreshItems();
                ShowDetail(selectedIndex < 0 ? null : _shown[selectedIndex]);
                _copy.SetEnabled(_shown.Count != 0);
                _empty.text = _state.Events.Length == 0 ? _noEvents : "没有匹配的事件。";
                _emptyView.style.display = _shown.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
                _clearFilters.style.display = filtered ? DisplayStyle.Flex : DisplayStyle.None;
                _list.style.display = _shown.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                _header.style.display = _list.style.display;
                if (_shown.Count == 0)
                {
                    _header.style.paddingLeft = StyleKeyword.Null;
                    _header.style.paddingRight = StyleKeyword.Null;
                }
                if (revealSelection && selectedIndex >= 0)
                {
                    _revealSelection.ExecuteLater(0);
                }
            }

            private static bool Contains(string text, string query) =>
                text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

            private void SelectRow(IEnumerable<object> selected)
            {
                _state.Selected = null;
                foreach (var item in selected)
                {
                    _state.Selected = (EventItem)item;
                    break;
                }
                ShowDetail(_state.Selected);
                if (_state.Selected != null)
                {
                    _revealSelection.ExecuteLater(0);
                }
            }

            private void ShowDetail(EventItem item)
            {
                _overview.style.display = item == null ? DisplayStyle.None : DisplayStyle.Flex;
                if (item == null)
                {
                    _revealSelection.Pause();
                    _summary.text = "";
                    _detail.text = "";
                    ShowRaw(false);
                    return;
                }
                if (_detail.text == item.Text)
                {
                    return;
                }
                var row = item.Row;
                var error = row.Error.HasValue ? $" {row.Error}" : "";
                var late = row.Late ? " · 迟到" : "";
                _summary.text = $"#{row.Sequence} · {StatusName(row.Status)}{error}{late} · {row.ElapsedMilliseconds:F2} ms" +
                    $" · {row.Source} · 请求 {row.RequestId}";
                _detail.text = item.Text;
                _raw.scrollOffset = Vector2.zero;
            }

            private void ShowRaw(bool expanded)
            {
                _raw.style.display = expanded ? DisplayStyle.Flex : DisplayStyle.None;
                _toggleRaw.text = expanded ? "收起 ▴" : "原文 ▾";
            }

            private void HandleListResize(GeometryChangedEvent evt)
            {
                if (evt.newRect.height > 0 && evt.newRect.height != evt.oldRect.height && _list.selectedIndex >= 0)
                {
                    _revealSelection.ExecuteLater(0);
                }
            }

            private void HandleSelectionStyle(CustomStyleResolvedEvent evt)
            {
                if (evt.customStyle.TryGetValue(_selectionColor, out var color))
                {
#pragma warning disable CS0618
                    _detail.selection.selectionColor = color;
#pragma warning restore CS0618
                }
            }

            private void CopyResults()
            {
                var lines = new string[_shown.Count];
                for (int i = 0; i < _shown.Count; i++)
                {
                    lines[i] = _shown[i].Text;
                }
                EditorGUIUtility.systemCopyBuffer = string.Join("\n", lines);
            }

            public void Dispose()
            {
                _search.UnregisterValueChangedCallback(HandleQueryChange);
                _detail.UnregisterCallback<CustomStyleResolvedEvent>(HandleSelectionStyle);
                _revealSelection.Pause();
                _list.UnregisterCallback<GeometryChangedEvent>(HandleListResize);
                _list.selectionChanged -= SelectRow;
            }
        }

        private sealed class EventRow : VisualElement
        {
            private readonly Label _sequence;
            private readonly Label _source;
            private readonly Label _status;
            private readonly Label _elapsed;
            private readonly Label _diagnostic;
            private readonly Label _late;

            internal EventRow()
            {
                AddToClassList("yl-diagnostics-event-row");
                _sequence = Part("sequence");
                _source = Part("source");
                _status = Part("status");
                _elapsed = Part("elapsed");
                _diagnostic = Part("diagnostic");
                _late = Part("late");
            }

            internal void SetHeading()
            {
                AddToClassList("yl-diagnostics-event-header");
                _sequence.text = "序号";
                _source.text = "来源 / 阶段 / 类型";
                _status.text = "状态";
                _elapsed.text = "耗时";
                _diagnostic.text = "诊断 ID";
                _late.text = "标记";
            }

            internal void Bind(EventItem item)
            {
                var row = item.Row;
                _sequence.text = $"#{row.Sequence}";
                _source.text = $"{row.Source} / {row.Phase} / {row.Kind}";
                _status.text = StatusName(row.Status);
                _elapsed.text = $"{row.ElapsedMilliseconds:F2} ms";
                _diagnostic.text = row.DiagnosticId == 0 ? "—" : row.DiagnosticId.ToString();
                _late.text = LateMarker(row);
                _late.EnableInClassList("yl-warning", row.Late);
                tooltip = item.Text;
                _status.AddToClassList("yl-kpi-status");
                _status.EnableInClassList("yl-diagnostics-event-success", row.Status == ResourceRequestStatus.Succeeded);
                _status.EnableInClassList("yl-diagnostics-event-canceled", row.Status == ResourceRequestStatus.Canceled);
                _status.EnableInClassList("yl-diagnostics-event-failed", row.Status == ResourceRequestStatus.Failed);
            }

            private Label Part(string name)
            {
                var part = LiteralLabel("", "yl-diagnostics-event-" + name);
                part.AddToClassList("yl-diagnostics-event-part");
                Add(part);
                return part;
            }
        }

        private static string LateMarker(ResourceEventRow row) => row.Late ? "迟到" : "";

        private static string StatusName(ResourceRequestStatus status) => status switch
        {
            ResourceRequestStatus.Pending => "等待中",
            ResourceRequestStatus.Succeeded => "成功",
            ResourceRequestStatus.Failed => "失败",
            ResourceRequestStatus.Canceled => "已取消",
            ResourceRequestStatus.Invalidated => "已失效",
            _ => status.ToString()
        };

        private static Label LiteralLabel(string text, string className, string name = null)
        {
            var label = new Label(text) { name = name, enableRichText = false };
            label.AddToClassList(className);
            return label;
        }

        internal static ToolbarSearchField AddSearch(VisualElement parent, string name, string className,
            string hint, string value)
        {
            var wrapper = new VisualElement();
            wrapper.AddToClassList("yl-search-wrapper");
            wrapper.AddToClassList(className);
            var search = new ToolbarSearchField { name = name };
            search.AddToClassList("yl-search");
            search.SetValueWithoutNotify(value);
            wrapper.Add(search);
            var placeholder = LiteralLabel(hint, "yl-search-placeholder", name + "-placeholder");
            wrapper.Add(placeholder);
            ResourceWorkbenchInteraction.BindSearchFocus(search, placeholder);
            parent.Add(wrapper);
            return search;
        }

        private static Button AddButton(VisualElement parent, string name, string text, Action clicked, string className)
        {
            var button = new Button(clicked) { name = name, text = text, enableRichText = false };
            button.AddToClassList(className);
            parent.Add(button);
            return button;
        }
    }
}
