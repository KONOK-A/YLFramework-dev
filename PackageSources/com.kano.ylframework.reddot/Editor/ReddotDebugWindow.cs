using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;

namespace YLFramework.RedDots.Editor
{
    /// <summary>显示只读红点快照。可手动刷新，窗口聚焦或开启后台刷新时每 0.25 秒最多自动采集一次。</summary>
    public sealed class ReddotDebugWindow : EditorWindow
    {
        private const double SampleIntervalSeconds = 0.25;
        private const float WideWindowWidth = 640f;
        private const string RefreshHint = "立即读取快照。窗口聚焦时每 0.25 秒自动刷新。";
        private const string BlockedRefreshHint = "播放模式切换、脚本编译或资源导入完成后可刷新。";

        [SerializeField] private bool autoSample;
        [SerializeField] private float splitRatio = 0.4f;

        private ReddotDiagnosticSnapshot _snapshot;
        private ReddotDiagnosticSnapshot _pendingSnapshot;
        private DateTime _sampleTime;
        private DateTime _pendingSampleTime;
        private double _nextSampleTimeSeconds;
        private bool _isChangingPlayMode;
        private bool _isPointerDown;
        private bool _isPositiveOnly;
        private bool _isWide;
        private string _filter = string.Empty;
        private int _collapsedPane = -1;
        private ReddotDiagnosticTree _tree;
        private ToolbarSearchField _search;
        private Toggle _positive;
        private Button _refresh;
        private Foldout _summary;
        private Label _generation;
        private Label _sequence;
        private Label _batch;
        private Label _dirty;
        private Label _initial;
        private Label _flushing;
        private Label _time;
        private Label _sampling;
        private Label _status;
        private TwoPaneSplitView _split;
        private VisualElement _treePane;
        private Label _empty;
        private Button _clear;
        private Label _prompt;
        private Button _back;
        private ScrollView _details;
        private Label _path;
        private Label _value;
        private Label _own;
        private Label _rule;
        private Label _subscribers;
        private Label _pending;
        private Label _registered;
        private Label _leases;
        private Label _sourcesTitle;
        private Label _contributionTitle;
        private VisualElement _sources;
        private Label _childrenTitle;
        private VisualElement _children;

        private bool IsSamplingBlocked => _isChangingPlayMode || EditorApplication.isCompiling ||
            EditorApplication.isUpdating;

        [MenuItem("YLFramework/诊断/红点诊断", false, 61)]
        private static void Open() => GetWindow<ReddotDebugWindow>();

        private void OnEnable()
        {
            titleContent = new GUIContent("YL 红点诊断");
            minSize = new Vector2(360f, 240f);
            DetachEditorCallbacks();
            EditorApplication.update += OnEditorUpdate;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            _nextSampleTimeSeconds = 0d;
        }

        private void OnDisable()
        {
            DetachEditorCallbacks();
            DetachTree();
            _snapshot = null;
            _pendingSnapshot = null;
            _isPointerDown = false;
            _isChangingPlayMode = false;
        }

        private void OnDestroy()
        {
            DetachEditorCallbacks();
            DetachTree();
        }

        private void DetachTree()
        {
            if (_tree != null)
            {
                _tree.View.selectionChanged -= OnSelectionChanged;
                _tree.NodeActivated -= OnNodeActivated;
                _tree = null;
            }
        }

        private void DetachEditorCallbacks()
        {
            EditorApplication.update -= OnEditorUpdate;
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
        }

        private void OnLostFocus() => _isPointerDown = false;

        private void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            _isChangingPlayMode = change is PlayModeStateChange.ExitingEditMode or PlayModeStateChange.ExitingPlayMode;
            _snapshot = null;
            _pendingSnapshot = null;
            _nextSampleTimeSeconds = 0d;
            _isPointerDown = false;
            _tree?.Reset();
            UpdateProjection();
        }

        private void OnEditorUpdate()
        {
            bool canSample = !IsSamplingBlocked;
            if (_refresh != null && _refresh.enabledSelf != canSample)
            {
                _refresh.SetEnabled(canSample);
                _refresh.tooltip = canSample ? RefreshHint : BlockedRefreshHint;
            }
            if (_sampling != null)
            {
                string mode = focusedWindow == this ? "自动刷新" : "等待聚焦";
                if (autoSample && focusedWindow != this)
                {
                    mode = "后台刷新";
                }
                if (!canSample)
                {
                    mode = "暂不可用";
                }
                if (_sampling.text != mode)
                {
                    _sampling.text = mode;
                    _sampling.tooltip = canSample ? "窗口聚焦时自动刷新，勾选「后台刷新」可在失焦时继续采样。" : BlockedRefreshHint;
                }
            }
            if (!canSample)
            {
                return;
            }

            if ((autoSample || focusedWindow == this) && EditorApplication.timeSinceStartup >= _nextSampleTimeSeconds)
            {
                Sample();
            }
            else if (!_isPointerDown && _pendingSnapshot != null)
            {
                ApplySnapshot();
            }
        }

        private void Sample()
        {
            if (IsSamplingBlocked)
            {
                return;
            }

            _pendingSnapshot = ReddotManager.CaptureDiagnostics();
            _pendingSampleTime = DateTime.Now;
            _nextSampleTimeSeconds = EditorApplication.timeSinceStartup + SampleIntervalSeconds;
            // 让行选择、滚动条和分栏拖动在按下时的快照上完成。
            if (!_isPointerDown)
            {
                ApplySnapshot();
            }
        }

        private void ApplySnapshot()
        {
            if (_snapshot != null && _snapshot.Generation != _pendingSnapshot.Generation)
            {
                _tree?.Reset();
            }

            _snapshot = _pendingSnapshot;
            _sampleTime = _pendingSampleTime;
            _pendingSnapshot = null;
            UpdateProjection();
        }

        private void CreateGUI()
        {
            var root = rootVisualElement;
            DetachTree();
            root.Clear();
            _isWide = true;
            _collapsedPane = -1;
            _isPointerDown = false;
            if (!YLEditorTheme.Apply(root))
            {
                return;
            }

            var path = FrameworkPackagePaths.AssetPath(GetType().Assembly, "Editor/ReddotDebugWindow.uss");
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
            if (!sheet)
            {
                root.Add(new HelpBox($"未导入红点诊断样式，请检查 {path}。", HelpBoxMessageType.Error));
                return;
            }
            if (!root.styleSheets.Contains(sheet))
            {
                root.styleSheets.Add(sheet);
            }

            BuildToolbar(root);
            BuildSummary(root);
            BuildSplit(root);
            var footer = new VisualElement { name = "reddot-footer" };
            root.Add(footer);
            _status = AddLabel(footer, "", "yl-muted");
            _status.name = "reddot-status";
            YLEditorInteraction.ShowClippedText(_status, _status);
            _sampling = AddLabel(footer, "", "yl-muted");
            _sampling.name = "reddot-sampling";
            _time = AddLabel(footer, "", "yl-muted");
            _time.name = "reddot-time";
            _time.tooltip = "最近一次刷新快照的本地时间";
            UpdateProjection();
        }

        private void BuildToolbar(VisualElement root)
        {
            var toolbar = new VisualElement { name = "reddot-toolbar" };
            toolbar.AddToClassList("yl-topbar");
            root.Add(toolbar);
            _search = YLEditorSearch.Add(toolbar, "reddot-search", "搜索路径", _filter);
            _search.tooltip = "按规范路径搜索，忽略大小写。";
            _search.RegisterValueChangedCallback(evt => SetFilter(evt.newValue, _isPositiveOnly));
            _positive = new Toggle
            {
                name = "reddot-positive",
                text = "仅有红点",
                value = _isPositiveOnly,
                tooltip = "筛选聚合值大于 0 的节点，并保留命中节点的父路径。"
            };
            _positive.RegisterValueChangedCallback(evt => SetFilter(_filter, evt.newValue));
            toolbar.Add(_positive);
            var background = new Toggle
            {
                name = "reddot-background",
                text = "后台刷新",
                value = autoSample,
                tooltip = "勾选后，窗口失去焦点时仍每 0.25 秒自动刷新。"
            };
            background.RegisterValueChangedCallback(evt => autoSample = evt.newValue);
            toolbar.Add(background);
            _refresh = new Button(Sample)
            {
                name = "reddot-refresh",
                text = "刷新",
                tooltip = IsSamplingBlocked ? BlockedRefreshHint : RefreshHint
            };
            _refresh.AddToClassList("yl-secondary");
            _refresh.SetEnabled(!IsSamplingBlocked);
            toolbar.Add(_refresh);
        }

        private void SetFilter(string filter, bool isPositiveOnly)
        {
            _filter = filter ?? string.Empty;
            _isPositiveOnly = isPositiveOnly;
            if (_tree == null)
            {
                return;
            }

            if (_search.value != _filter)
            {
                _search.SetValueWithoutNotify(_filter);
                YLEditorSearch.Refresh(_search, _search.parent.Q<Label>("reddot-search-placeholder"));
            }
            _positive.SetValueWithoutNotify(_isPositiveOnly);
            ShowPanes(false);
            UpdateProjection();
        }

        private void BuildSummary(VisualElement root)
        {
            _summary = new Foldout { name = "reddot-summary", text = "快照详情", value = false };
            root.Add(_summary);
            _summary.contentContainer.AddToClassList("reddot-summary-grid");
            _generation = AddField(_summary, "Generation", "Reset 或新会话时递增。");
            _sequence = AddField(_summary, "快照序号");
            _batch = AddField(_summary, "Batch 深度", "尚未结束的 BeginBatch 嵌套层数。");
            _dirty = AddField(_summary, "待通知节点", "聚合值已更新，仍在等待发送变更通知的节点数。");
            _initial = AddField(_summary, "待发初始通知");
            _flushing = AddField(_summary, "通知分发中");
        }

        private void BuildSplit(VisualElement root)
        {
            _split = new TwoPaneSplitView(0, Mathf.Max(240, position.width * splitRatio),
                TwoPaneSplitViewOrientation.Horizontal)
            {
                name = "reddot-split"
            };
            _split.AddToClassList("yl-workbench-split");
            _treePane = new VisualElement { name = "reddot-tree-pane" };
            _split.Add(_treePane);
            _tree = new ReddotDiagnosticTree();
            _tree.View.selectionChanged += OnSelectionChanged;
            _tree.NodeActivated += OnNodeActivated;
            var header = new VisualElement { name = "reddot-header" };
            AddLabel(header, "节点", "yl-muted");
            AddLabel(header, "聚合值", "yl-muted");
            _treePane.Add(header);
            _treePane.Add(_tree.View);
            var scroll = _tree.View.Q<ScrollView>();
            scroll.contentViewport.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                header.style.paddingRight = 8 + Mathf.Max(0, scroll.layout.width - scroll.contentViewport.layout.width);
            });
            _empty = AddLabel(_treePane, "", "yl-empty-copy");
            _clear = new Button(() => SetFilter(string.Empty, false)) { text = "清除筛选", name = "reddot-clear" };
            _treePane.Add(_clear);
            BuildDetails();
            root.Add(_split);

            _split.RegisterCallback<PointerDownEvent>(_ => _isPointerDown = true, TrickleDown.TrickleDown);
            _split.RegisterCallback<PointerUpEvent>(_ => _isPointerDown = false, TrickleDown.TrickleDown);
            _split.RegisterCallback<PointerCancelEvent>(_ => _isPointerDown = false, TrickleDown.TrickleDown);
            _split.RegisterCallback<PointerCaptureOutEvent>(_ => _isPointerDown = false, TrickleDown.TrickleDown);
            _split.RegisterCallback<PointerLeaveEvent>(evt =>
            {
                if (evt.target == _split && _split.panel?.GetCapturingElement(evt.pointerId) == null)
                {
                    _isPointerDown = false;
                }
            });

            var handle = _split.Q(className: "unity-two-pane-split-view__dragline-anchor");
            // 原生分栏恢复时可能重设拖动锚点。以左栏最终边界为准，不改变保存比例或干扰用户拖动。
            _treePane.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                if (_isWide && evt.newRect.width > 0 && !YLEditorSplit.IsDragging(handle))
                {
                    handle.style.left = evt.newRect.xMax;
                }
            });
            YLEditorSplit.BindDivider(handle, _treePane, width =>
            {
                if (_isWide && _split.layout.width > 0)
                {
                    splitRatio = width / _split.layout.width;
                }
            });

            _split.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                float width = evt.newRect.width;
                if (width <= 0 || Mathf.Approximately(width, evt.oldRect.width))
                {
                    return;
                }

                bool isWide = width >= WideWindowWidth;
                if (_isWide != isWide)
                {
                    _isWide = isWide;
                    ShowPanes(false);
                }
                if (_isWide && !YLEditorSplit.IsDragging(handle))
                {
                    float dimension = Mathf.Clamp(width * splitRatio, 240f, width - 320f);
                    _treePane.style.width = dimension;
                    handle.style.left = dimension;
                }
            });
        }

        private void OnSelectionChanged(IEnumerable<object> items) => UpdateDetails();

        private void OnNodeActivated()
        {
            ShowPanes(true);
            if (!_isWide)
            {
                _back.Focus();
            }
        }

        private void ShowPanes(bool showDetails)
        {
            int hidden = _isWide ? -1 : showDetails ? 0 : 1;
            if (hidden == _collapsedPane)
            {
                return;
            }
            if (_collapsedPane >= 0)
            {
                _split.UnCollapse();
            }
            _collapsedPane = hidden;
            _split.EnableInClassList("reddot-single", hidden >= 0);
            _back.style.display = hidden == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            if (hidden >= 0)
            {
                _split.CollapseChild(hidden);
            }
        }

        private void BuildDetails()
        {
            var pane = new VisualElement { name = "reddot-detail-pane" };
            _split.Add(pane);
            var actions = new VisualElement { name = "reddot-actions" };
            _back = new Button(() =>
            {
                ShowPanes(false);
                _tree.View.Focus();
            })
            {
                name = "reddot-back",
                text = "返回树"
            };
            _back.style.display = DisplayStyle.None;
            actions.Add(_back);
            _path = AddLabel(actions, "", "reddot-path");
            _path.name = "reddot-path";
            YLEditorInteraction.ShowClippedText(_path, _path);
            var copy = new Button(() => Copy(_tree.SelectedNode?.Data.Path, "已复制路径"))
            {
                name = "reddot-copy",
                text = "复制路径",
                tooltip = "复制完整的规范路径，包含末尾的 /。"
            };
            actions.Add(copy);
            pane.Add(actions);
            _prompt = AddLabel(pane, "选择节点查看详情", "yl-empty-copy");
            _details = new ScrollView { name = "reddot-details" };
            pane.Add(_details);
            var metrics = new VisualElement { name = "reddot-metrics" };
            _details.Add(metrics);
            _value = AddField(metrics, "聚合值");
            _value.name = "reddot-aggregate";
            _own = AddField(metrics, "本节点值");
            _rule = AddField(metrics, "聚合规则");
            _subscribers = AddField(metrics, "订阅数");
            _pending = AddField(metrics, "待通知", "为“是”时，聚合值已更新，变更通知仍待发送。");
            AddLabel(_details, "本节点来源", "reddot-heading");
            _registered = AddField(_details, "路径登记", "AddPath 在本节点贡献 0 或 1。");
            _leases = AddField(_details, "有效租约", "每个当前有效的 RegisterPath 租约贡献 1。");
            var header = new VisualElement { name = "reddot-sources-title" };
            header.AddToClassList("reddot-source-row");
            _details.Add(header);
            _sourcesTitle = AddLabel(header, "", "yl-muted");
            _sourcesTitle.AddToClassList("reddot-key");
            _contributionTitle = AddLabel(header, "", "yl-muted");
            _contributionTitle.AddToClassList("reddot-number");
            _sources = new VisualElement();
            _details.Add(_sources);
            _childrenTitle = AddLabel(_details, "直接子节点", "reddot-heading");
            _children = new VisualElement();
            _details.Add(_children);
        }

        private void Copy(string text, string message)
        {
            if (text != null)
            {
                YLEditorFeedback.CopyToClipboard(rootVisualElement, text, message);
            }
        }

        private void UpdateProjection()
        {
            if (_tree == null)
            {
                return;
            }

            string mode = EditorApplication.isPlaying ? "Play Mode" : "编辑模式";
            _summary.SetEnabled(_snapshot != null);
            if (_snapshot == null)
            {
                _summary.value = false;
                _status.text = mode;
                _time.text = "—";
                _empty.text = "等待首次刷新";
            }
            else
            {
                _tree.SetSnapshot(_snapshot.Nodes, _filter, _isPositiveOnly);
                _generation.text = FormatNumber(_snapshot.Generation);
                _sequence.text = FormatNumber(_snapshot.CaptureSequence);
                _batch.text = FormatNumber(_snapshot.BatchDepth);
                _dirty.text = FormatNumber(_snapshot.DirtyNodeCount);
                _initial.text = FormatNumber(_snapshot.PendingInitialCount);
                _flushing.text = YesNo(_snapshot.IsFlushing);
                _time.text = _sampleTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                string count = _filter.Length == 0 && !_isPositiveOnly ? $"共 {_snapshot.Nodes.Count} 个节点" :
                    $"匹配 {_tree.MatchCount} / 共 {_snapshot.Nodes.Count}";
                _status.text = $"{mode}  ·  {count}";
                _empty.text = _snapshot.Nodes.Count == 0 ? "暂无红点节点" : "没有匹配的节点";
            }

            bool hasMatches = _tree.MatchCount > 0;
            _tree.View.style.display = hasMatches ? DisplayStyle.Flex : DisplayStyle.None;
            _empty.style.display = hasMatches ? DisplayStyle.None : DisplayStyle.Flex;
            _clear.style.display = !hasMatches && (_filter.Length > 0 || _isPositiveOnly)
                ? DisplayStyle.Flex : DisplayStyle.None;
            UpdateDetails();
        }

        private void UpdateDetails()
        {
            var selected = _tree.SelectedNode;
            _back.parent.style.display = selected != null ? DisplayStyle.Flex : DisplayStyle.None;
            _details.style.display = selected != null ? DisplayStyle.Flex : DisplayStyle.None;
            _prompt.style.display = selected == null ? DisplayStyle.Flex : DisplayStyle.None;
            if (selected == null)
            {
                if (_path.text.Length > 0)
                {
                    _path.text = "";
                    _sources.Clear();
                    _children.Clear();
                }
                ShowPanes(false);
                return;
            }

            var data = selected.Data;
            if (_path.text != data.Path)
            {
                _details.scrollOffset = Vector2.zero;
                _path.text = data.Path;
            }
            _value.text = FormatNumber(data.Value);
            _own.text = FormatNumber(data.OwnValue);
            _rule.text = data.Aggregation.ToString();
            _rule.parent.tooltip = AggregationHint(data.Aggregation);
            _subscribers.text = FormatNumber(data.SubscriberCount);
            _pending.text = YesNo(data.IsDirty);
            _pending.EnableInClassList("yl-warning", data.IsDirty);
            _registered.text = data.HasPath ? "已登记" : "未登记";
            _leases.text = FormatNumber(data.LeaseCount);

            _sourcesTitle.text = data.Sources.Count == 0 ? "暂无数值来源" : "来源标识（右键复制）";
            _contributionTitle.text = data.Sources.Count == 0 ? "" : "贡献值";
            ResizeEntries(_sources, data.Sources.Count, canCopy: true);
            for (int i = 0; i < data.Sources.Count; i++)
            {
                var source = data.Sources[i];
                ((Entry)_sources[i]).Bind(source.SourceId, source.Value, source.SourceId);
            }
            var children = selected.DirectChildren;
            _childrenTitle.style.display = children.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            ResizeEntries(_children, children.Count, canCopy: false);
            for (int i = 0; i < children.Count; i++)
            {
                var child = children[i];
                ((Entry)_children[i]).Bind(child.Name, child.Data.Value, child.Data.Path);
            }
        }

        private void ResizeEntries(VisualElement parent, int count, bool canCopy)
        {
            while (parent.childCount > count)
            {
                parent.RemoveAt(parent.childCount - 1);
            }
            while (parent.childCount < count)
            {
                parent.Add(new Entry(canCopy ? this : null));
            }
        }

        private sealed class Entry : VisualElement
        {
            private readonly Label _caption;
            private readonly Label _number;
            private string _raw;

            internal Entry(ReddotDebugWindow copyOwner)
            {
                AddToClassList("reddot-row");
                _caption = AddLabel(this, "", "reddot-key");
                _number = AddLabel(this, "", "reddot-number");
                YLEditorInteraction.ShowClippedText(_caption, _caption, tooltipIncludesFullText: true);
                if (copyOwner != null)
                {
                    AddToClassList("reddot-source-row");
                    _caption.name = "reddot-source";
                    this.AddManipulator(new ContextualMenuManipulator(evt =>
                    {
                        // 菜单打开后，行仍可能被新快照复用。
                        string sourceId = _raw;
                        evt.menu.AppendAction("复制 sourceId", _ => copyOwner.Copy(sourceId, "已复制 sourceId"));
                    }));
                }
            }

            internal void Bind(string raw, long value, string hint)
            {
                if (_raw != raw)
                {
                    _raw = raw;
                    _caption.text = raw.Replace("\\", "\\\\").Replace("\r", "\\r")
                        .Replace("\n", "\\n").Replace("\t", "\\t");
                }
                _caption.tooltip = hint;
                _number.text = FormatNumber(value);
            }
        }

        private static Label AddField(VisualElement parent, string text, string hint = null)
        {
            var row = new VisualElement { tooltip = hint };
            row.AddToClassList("reddot-row");
            parent.Add(row);
            AddLabel(row, text, "yl-muted");
            row.AddToClassList("reddot-field");
            var number = AddLabel(row, "", "reddot-number");
            YLEditorInteraction.ShowClippedText(number, number);
            return number;
        }

        private static Label AddLabel(VisualElement parent, string text, string style)
        {
            var label = new Label(text) { enableRichText = false };
            label.AddToClassList(style);
            parent.Add(label);
            return label;
        }

        private static string FormatNumber(long value) => value.ToString(CultureInfo.InvariantCulture);

        private static string YesNo(bool value) => value ? "是" : "否";

        private static string AggregationHint(ReddotAggregation rule) => rule switch
        {
            ReddotAggregation.Sum => "本节点值加上各直接子节点的聚合值。",
            ReddotAggregation.Any => "本节点值或任一直接子节点的聚合值大于 0 时为 1，否则为 0。",
            ReddotAggregation.Max => "本节点值与各直接子节点聚合值中的最大值。",
            _ => string.Empty
        };
    }
}
