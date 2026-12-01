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
            _eventsTab = new Button(() => SwitchView(false)) { name = "workbench-diagnostics-events-tab", text = "请求事件" };
            _snapshotsTab = new Button(() => SwitchView(true)) { name = "workbench-diagnostics-snapshots-tab", text = "责任快照" };
            foreach (var tab in new[] { _eventsTab, _snapshotsTab })
            {
                tab.AddToClassList("yl-diagnostics-segment");
                segments.Add(tab);
            }
            Root.Add(segments);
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
            if (_state.RefreshEvents())
            {
                _events?.RefreshEvents();
            }
            _events?.RefreshControls();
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
            _state.RefreshEvents();
            if (isSnapshotSelected)
            {
                _snapshotView = new ResourceWorkbenchSnapshotView(_snapshots);
                _body.Add(_snapshotView.Root);
                _snapshotView.RefreshAvailability();
            }
            else
            {
                _events = new EventsView(_state);
                _body.Add(_events.Root);
            }
        }

        private void HandleResize(GeometryChangedEvent evt) =>
            Root.EnableInClassList("yl-diagnostics-compact", evt.newRect.width < CompactWidth);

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
                    // 清空后序号从 1 开始。请求与会话标识共同区分不同录制批次。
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
            private readonly Button _all;
            private readonly Button _failed;
            private readonly ToolbarSearchField _search;
            private readonly Label _searchPlaceholder;
            private readonly Button _copy;
            private readonly Label _empty;
            private readonly Label _detail;
            private readonly ListView _list;
            private readonly List<EventItem> _shown = new();
            private (bool IsPlaying, bool CanArm, bool HasService, bool IsRecording, bool IsArmed, bool IsWaiting)? _controls;

            internal EventsView(State state)
            {
                _state = state;
                Root = new VisualElement { name = "workbench-events" };
                Root.AddToClassList("yl-card");
                Root.AddToClassList("yl-settings-card");
                Root.AddToClassList("yl-diagnostics-events");

                var toolbar = Toolbar();
                _status = LiteralLabel("", "yl-diagnostics-status", "workbench-event-record-status");
                toolbar.Add(_status);
                _counts = LiteralLabel("", "yl-muted", "workbench-event-counts");
                toolbar.Add(_counts);
                _record = AddButton(toolbar, "workbench-event-record", "", ToggleRecording, "yl-primary");
                AddButton(toolbar, "workbench-event-clear", "清空事件", () =>
                {
                    ResourceEventHistory.Clear();
                    _state.RefreshEvents();
                    RefreshEvents();
                }, "yl-secondary");

                var filters = Toolbar();
                _all = AddButton(filters, "workbench-event-all", "全部", () => FilterFailures(false), "yl-diagnostics-segment");
                _failed = AddButton(filters, "workbench-event-failures", "仅失败", () => FilterFailures(true), "yl-diagnostics-segment");
                const string SearchHint = "搜索来源、阶段、类型、编号或指纹";
                var searchWrapper = new VisualElement();
                searchWrapper.AddToClassList("yl-search-wrapper");
                searchWrapper.AddToClassList("yl-diagnostics-search");
                _search = new ToolbarSearchField { name = "workbench-event-filter", tooltip = SearchHint };
                _search.AddToClassList("yl-search");
                _search.SetValueWithoutNotify(state.Query);
                _search.RegisterValueChangedCallback(HandleQueryChange);
                _search.RegisterCallback<FocusInEvent>(HandleFocusIn);
                _search.RegisterCallback<FocusOutEvent>(HandleFocusOut);
                searchWrapper.Add(_search);
                _searchPlaceholder = LiteralLabel(SearchHint, "yl-search-placeholder");
                _searchPlaceholder.pickingMode = PickingMode.Ignore;
                searchWrapper.Add(_searchPlaceholder);
                UpdateSearchPlaceholder();
                filters.Add(searchWrapper);
                _copy = ResourceWorkbenchWindow.AddCopyAction(filters, "workbench-event-copy", "复制筛选结果",
                    "已复制筛选结果", CopyResults);

                var header = new EventRow();
                header.SetHeading();
                Root.Add(header);

                _list = new ListView
                {
                    name = "workbench-event-list",
                    itemsSource = _shown,
                    makeItem = () => new EventRow(),
                    bindItem = (element, index) => ((EventRow)element).Bind(_shown[index]),
                    selectionType = SelectionType.Single,
                    fixedItemHeight = 27,
                    showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly
                };
                _list.AddToClassList("yl-diagnostics-event-list");
                _list.selectionChanged += SelectRow;
                Root.Add(_list);
                _empty = LiteralLabel("", "yl-diagnostics-empty", "workbench-event-empty");
                Root.Add(_empty);
                _detail = LiteralLabel("", "yl-diagnostics-detail", "workbench-event-detail");
                _detail.AddToClassList("yl-card-copy");
                _detail.selection.isSelectable = true;
                _detail.RegisterCallback<CustomStyleResolvedEvent>(HandleSelectionStyle);
                Root.Add(_detail);
                RefreshEvents();
                RefreshControls();
            }

            internal VisualElement Root
            {
                get;
            }

            private VisualElement Toolbar()
            {
                var toolbar = new VisualElement();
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
                _record.text = isPlaying ? (controls.IsRecording ? "停止录制" : "开始录制") :
                    (controls.IsArmed ? "取消预约" : "预约下次运行");
                bool isActivelyRecording = isPlaying && controls.IsRecording && controls.HasService;
                bool isWaiting = controls.IsWaiting || (isPlaying && controls.IsRecording && !controls.HasService);
                _status.text = isPlaying
                    ? (isActivelyRecording ? "录制中" : isWaiting ? "本轮等待资源会话" : "已停止")
                    : (controls.IsArmed ? "已预约下次运行" : "未预约");
                ApplyStatus(_status, isSuccess: isActivelyRecording, isWarning: controls.IsArmed || isWaiting);
            }

            internal void RefreshEvents()
            {
                _counts.text = $"{_state.Events.Length} 条事件 · 已淘汰 {_state.Dropped} 条";
                RefreshFilter();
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
                _state.Query = evt.newValue;
                UpdateSearchPlaceholder(_search.focusController?.focusedElement as VisualElement);
                RefreshFilter();
            }

            private void HandleFocusIn(FocusInEvent evt) => UpdateSearchPlaceholder(evt.target as VisualElement);

            private void HandleFocusOut(FocusOutEvent evt) => UpdateSearchPlaceholder(evt.relatedTarget as VisualElement);

            private void UpdateSearchPlaceholder(VisualElement focus = null)
            {
                bool isFocused = focus != null && (focus == _search || _search.Contains(focus));
                _search.parent.EnableInClassList("yl-search-wrapper--focused", isFocused);
                _searchPlaceholder.style.display =
                    isFocused || !string.IsNullOrEmpty(_state.Query) ? DisplayStyle.None : DisplayStyle.Flex;
            }

            private void RefreshFilter()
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
                    if (query.Length == 0 || item.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        StatusName(item.Row.Status).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _shown.Add(item);
                    }
                }

                int selectedIndex = _shown.IndexOf(_state.Selected);
                _list.SetSelectionWithoutNotify(selectedIndex < 0 ? Array.Empty<int>() : new[] { selectedIndex });
                _list.RefreshItems();
                ShowDetail(selectedIndex < 0 ? null : _shown[selectedIndex]);
                _copy.SetEnabled(_shown.Count != 0);
                _empty.text = _state.Events.Length == 0 ? "暂无事件。可在运行前预约，或在活动资源会话中开始录制。" : "没有匹配的事件。";
                _empty.style.display = _shown.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
                _list.style.display = _shown.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            }

            private void SelectRow(IEnumerable<object> selected)
            {
                _state.Selected = null;
                foreach (var item in selected)
                {
                    _state.Selected = (EventItem)item;
                    break;
                }
                ShowDetail(_state.Selected);
            }

            private void ShowDetail(EventItem item)
            {
                _detail.text = item?.Text ?? "";
                _detail.tooltip = _detail.text;
                _detail.style.display = item == null ? DisplayStyle.None : DisplayStyle.Flex;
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
                _search.UnregisterCallback<FocusInEvent>(HandleFocusIn);
                _search.UnregisterCallback<FocusOutEvent>(HandleFocusOut);
                _detail.UnregisterCallback<CustomStyleResolvedEvent>(HandleSelectionStyle);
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
                _late.text = row.Late ? "迟到" : "";
                tooltip = item.Text;
                _source.tooltip = item.Text;
                ApplyStatus(_status, row.Status == ResourceRequestStatus.Succeeded, isWarning: false);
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

        private static string StatusName(ResourceRequestStatus status) => status switch
        {
            ResourceRequestStatus.Pending => "等待中",
            ResourceRequestStatus.Succeeded => "成功",
            ResourceRequestStatus.Failed => "失败",
            ResourceRequestStatus.Canceled => "已取消",
            ResourceRequestStatus.Invalidated => "已失效",
            _ => status.ToString()
        };

        private static void ApplyStatus(Label label, bool isSuccess, bool isWarning)
        {
            label.AddToClassList("yl-kpi-status");
            label.EnableInClassList("yl-kpi-status-success", isSuccess);
            label.EnableInClassList("yl-kpi-status-warning", isWarning);
            label.EnableInClassList("yl-kpi-status-neutral", !isSuccess && !isWarning);
        }

        private static Label LiteralLabel(string text, string className, string name = null)
        {
            var label = new Label(text) { name = name, enableRichText = false };
            label.AddToClassList(className);
            return label;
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
