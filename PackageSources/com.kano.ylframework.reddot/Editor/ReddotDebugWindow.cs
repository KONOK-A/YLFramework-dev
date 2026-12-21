using System;
using System.Globalization;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace YLFramework.RedDots.Editor
{
    /// <summary>显示只读红点快照。可手动刷新，窗口聚焦或开启后台刷新时每 0.25 秒最多自动采集一次。</summary>
    public sealed class ReddotDebugWindow : EditorWindow
    {
        private const double SampleIntervalSeconds = 0.25;
        private const float WideWindowWidth = 640f;
        private const float TreeMinWidth = 240f;
        private const float DetailsMinWidth = 320f;
        private const float DividerWidth = 6f;
        private const float Inset = 8f;
        private const float ToolbarPadding = 6f;
        private const float ToolbarControlHeight = 20f;
        private const float ToolbarHeight = ToolbarControlHeight + ToolbarPadding * 2f;
        private const float FooterHeight = 22f;
        private const float SnapshotHeaderHeight = 22f;
        private const float SnapshotRowHeight = 18f;
        private const float DividerDefaultRatio = 0.4f;
        private static readonly int _dividerHint = "ReddotDiagnosticsDivider".GetHashCode();

        [SerializeField] private bool autoSample;
        [SerializeField] private float splitRatio = DividerDefaultRatio;

        private ReddotDiagnosticSnapshot _snapshot;
        private ReddotDiagnosticSnapshot _pendingSnapshot;
        private DateTime _sampleTime;
        private DateTime _pendingSampleTime;
        private double _nextSampleTimeSeconds;
        private ReddotDiagnosticTree _tree;
        private ReddotDiagnosticTree.Node _selectedNode;
        private SearchField _searchField;
        private string _filter = string.Empty;
        private Vector2 _detailScroll;
        private GUIStyle _toolbarStyle;
        private GUIStyle _detailsStyle;
        private GUIStyle _valueStyle;
        private GUIStyle _rightMiniLabel;
        private int _dividerControl;
        private bool _isPositiveOnly;
        private bool _isProjectionPending;
        private bool _isSnapshotInvalidated;
        private bool _isChangingPlayMode;
        private bool _isShowingSnapshotDetails;
        private bool _isSnapshotDetailsRequested;
        private bool _isShowingNarrowDetails;
        private bool _isNarrowDetailsRequested;
        private bool _isTreePointerDown;
        private bool _isWide;

        private bool IsSamplingBlocked => _isChangingPlayMode || EditorApplication.isCompiling ||
            EditorApplication.isUpdating;

        [MenuItem("YLFramework/诊断/红点诊断", false, 61)]
        private static void Open() => GetWindow<ReddotDebugWindow>();

        private void OnEnable()
        {
            titleContent = new GUIContent("YL 红点诊断");
            minSize = new Vector2(360f, 240f);
            wantsMouseEnterLeaveWindow = true;
            DetachEditorCallbacks();
            EditorApplication.update += OnEditorUpdate;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            _nextSampleTimeSeconds = 0d;
        }

        private void OnDisable()
        {
            DetachEditorCallbacks();
            _snapshot = null;
            _pendingSnapshot = null;
            ResetTree();
            _isTreePointerDown = false;
        }

        private void OnDestroy() => DetachEditorCallbacks();

        private void DetachEditorCallbacks()
        {
            EditorApplication.update -= OnEditorUpdate;
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
        }

        private void OnLostFocus()
        {
            CancelTreePress();
            Repaint();
        }

        private void CancelTreePress()
        {
            if (_isTreePointerDown)
            {
                _isTreePointerDown = false;
                _isNarrowDetailsRequested = false;
            }
        }

        private void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            _isChangingPlayMode = change is PlayModeStateChange.ExitingEditMode or PlayModeStateChange.ExitingPlayMode;
            _pendingSnapshot = null;
            _isSnapshotInvalidated = true;
            _isTreePointerDown = false;
            _nextSampleTimeSeconds = 0d;
            Repaint();
        }

        private void OnEditorUpdate()
        {
            if ((!autoSample && focusedWindow != this) || IsSamplingBlocked ||
                EditorApplication.timeSinceStartup < _nextSampleTimeSeconds)
            {
                return;
            }

            Sample();
        }

        private void Sample()
        {
            _pendingSnapshot = ReddotManager.CaptureDiagnostics();
            _pendingSampleTime = DateTime.Now;
            _nextSampleTimeSeconds = EditorApplication.timeSinceStartup + SampleIntervalSeconds;
            Repaint();
        }

        private void ResetTree()
        {
            _tree = null;
            _selectedNode = null;
            _detailScroll = Vector2.zero;
            _isNarrowDetailsRequested = false;
        }

        private void UpdateLayout()
        {
            bool isWide = position.width >= WideWindowWidth;
            if (_isWide && !isWide)
            {
                _isNarrowDetailsRequested = false;
            }

            _isWide = isWide;
            if (_isSnapshotInvalidated)
            {
                _snapshot = null;
                _isSnapshotInvalidated = false;
                ResetTree();
            }

            // 等折叠箭头、行选择、滚动条或分栏的当前手势完成，再替换可能移动行的快照。
            if (!_isTreePointerDown && _dividerControl == 0)
            {
                ApplySnapshot();
            }

            var selection = _tree?.SelectedNode;
            if (selection?.Data.Path != _selectedNode?.Data.Path)
            {
                _detailScroll = Vector2.zero;
            }

            _selectedNode = selection;
            _isNarrowDetailsRequested &= selection != null;
            // TreeView 需要在原树上收完 MouseUp，才能释放行的原生热控件。
            _isShowingNarrowDetails = !_isWide && !_isTreePointerDown && _isNarrowDetailsRequested;
            _isShowingSnapshotDetails = _isSnapshotDetailsRequested && _snapshot != null;
        }

        private void ApplySnapshot()
        {
            if (_pendingSnapshot != null)
            {
                // 重置后同名路径可能已属于新一轮业务，不能沿用旧树中的选中目标。
                if (_snapshot?.Generation != _pendingSnapshot.Generation)
                {
                    ResetTree();
                }

                _snapshot = _pendingSnapshot;
                _sampleTime = _pendingSampleTime;
                _pendingSnapshot = null;
                _isProjectionPending = true;
            }

            if (_snapshot == null || !_isProjectionPending)
            {
                return;
            }

            if (_tree == null)
            {
                _tree = new ReddotDiagnosticTree();
                _tree.NodeActivated += OpenNarrowDetails;
            }

            _tree.SetSnapshot(_snapshot.Nodes, _filter, _isPositiveOnly);
            _isProjectionPending = false;
        }

        private void OpenNarrowDetails()
        {
            if (!_isWide)
            {
                _isNarrowDetailsRequested = true;
                Repaint();
            }
        }

        private void OnGUI()
        {
            var current = Event.current;
            bool isLeftRelease = current.rawType == EventType.MouseUp && current.button == 0;
            if (current.type == EventType.MouseLeaveWindow && GUIUtility.hotControl == 0)
            {
                CancelTreePress();
            }

            if (_dividerControl != 0 && (focusedWindow != this || _isSnapshotInvalidated ||
                position.width < WideWindowWidth || GUIUtility.hotControl != _dividerControl))
            {
                ReleaseDivider();
            }

            if (current.type == EventType.Layout)
            {
                UpdateLayout();
            }

            float width = position.width;
            float height = position.height;
            var body = new Rect(0f, ToolbarHeight, width, Mathf.Max(0f, height - ToolbarHeight - FooterHeight));
            try
            {
                DrawToolbar(width);
                if (_snapshot == null)
                {
                    DrawEmpty(body, "等待首次刷新");
                }
                else if (body.height > 0f)
                {
                    DrawSnapshotDetails(ref body);
                    DrawWorkspace(body);
                }

                DrawFooter(width, height);
            }
            finally
            {
                if (isLeftRelease && (_isTreePointerDown || _dividerControl != 0))
                {
                    _isTreePointerDown = false;
                    ReleaseDivider();
                    Repaint();
                }
            }
        }

        private void DrawToolbar(float width)
        {
            _toolbarStyle ??= new GUIStyle(EditorStyles.toolbar) { fixedHeight = 0f };
            GUI.Box(new Rect(0f, 0f, width, ToolbarHeight), GUIContent.none, _toolbarStyle);

            const float Gap = 6f;
            const float RefreshWidth = 46f;
            const float BackgroundWidth = 72f;
            const float PositiveWidth = 68f;
            float scale = Mathf.Clamp01((width - Inset * 2f - Gap * 3f) /
                (RefreshWidth + BackgroundWidth + PositiveWidth + 72f));
            var refresh = new Rect(width - Inset - RefreshWidth * scale, ToolbarPadding,
                RefreshWidth * scale, ToolbarControlHeight);
            var background = new Rect(refresh.x - Gap - BackgroundWidth * scale, refresh.y,
                BackgroundWidth * scale, refresh.height);
            var positive = new Rect(background.x - Gap - PositiveWidth * scale, refresh.y,
                PositiveWidth * scale, refresh.height);
            var search = new Rect(Inset, refresh.y, Mathf.Max(0f, positive.x - Gap - Inset), refresh.height);

            _searchField ??= new SearchField();
            string filter = _searchField.OnGUI(search, _filter);
            if (string.IsNullOrEmpty(filter) && !_searchField.HasFocus())
            {
                // 原生搜索框按皮肤高度绘制，占位文字也使用同一高度。
                float fieldHeight = GUI.skin.FindStyle("SearchTextField")?.fixedHeight ?? 0f;
                var placeholder = new Rect(search.x + 18f, search.y, Mathf.Max(0f, search.width - 36f),
                    fieldHeight > 0f ? fieldHeight : search.height);
                GUI.Label(placeholder, new GUIContent("搜索路径", "按规范路径搜索，忽略大小写。"),
                    EditorStyles.centeredGreyMiniLabel);
            }

            bool isPositiveOnly = GUI.Toggle(positive, _isPositiveOnly,
                new GUIContent("仅有红点", "筛选聚合值大于 0 的节点，并保留命中节点的父路径。"),
                EditorStyles.toolbarButton);
            if (_filter != filter || _isPositiveOnly != isPositiveOnly)
            {
                SetFilter(filter, isPositiveOnly);
            }

            autoSample = GUI.Toggle(background, autoSample,
                new GUIContent("后台刷新", "勾选后，窗口失去焦点时仍每 0.25 秒自动刷新。"),
                EditorStyles.toolbarButton);
            using (new EditorGUI.DisabledScope(IsSamplingBlocked))
            {
                if (GUI.Button(refresh, new GUIContent("刷新", "立即读取快照。窗口聚焦时每 0.25 秒自动刷新。")))
                {
                    Sample();
                }
            }
        }

        private void SetFilter(string filter, bool isPositiveOnly)
        {
            _filter = filter;
            _isPositiveOnly = isPositiveOnly;
            _isProjectionPending = true;
            _isNarrowDetailsRequested = false;
            Repaint();
        }

        private void DrawSnapshotDetails(ref Rect body)
        {
            const float DetailsHeight = SnapshotRowHeight * 4f + 6f;
            float headerHeight = Mathf.Min(SnapshotHeaderHeight, body.height);
            bool hasRoom = body.height >= SnapshotHeaderHeight + DetailsHeight;
            var header = new Rect(body.x + Inset, body.y + 2f, Mathf.Max(0f, body.width - Inset * 2f),
                Mathf.Max(0f, headerHeight - 4f));
            using (new EditorGUI.DisabledScope(!hasRoom))
            {
                bool isOpen = EditorGUI.Foldout(header, hasRoom && _isSnapshotDetailsRequested, "快照详情", true);
                if (hasRoom && isOpen != _isSnapshotDetailsRequested)
                {
                    _isSnapshotDetailsRequested = isOpen;
                    Repaint();
                }
            }

            body.yMin += headerHeight;
            if (!_isShowingSnapshotDetails || !hasRoom)
            {
                return;
            }

            float columnWidth = Mathf.Max(0f, (body.width - Inset * 2f) * 0.5f);
            float top = body.y + 2f;
            var left = new Rect(body.x + Inset, top, columnWidth - 4f, SnapshotRowHeight);
            var right = new Rect(left.x + columnWidth, top, columnWidth - 4f, SnapshotRowHeight);
            DrawSnapshotValue(left, "Generation", FormatNumber(_snapshot.Generation), "Reset 或新会话时递增。");
            DrawSnapshotValue(right, "快照序号", FormatNumber(_snapshot.CaptureSequence));
            left.y += SnapshotRowHeight;
            right.y += SnapshotRowHeight;
            DrawSnapshotValue(left, "Batch 深度", FormatNumber(_snapshot.BatchDepth), "尚未结束的 BeginBatch 嵌套层数。");
            DrawSnapshotValue(right, "待通知节点", FormatNumber(_snapshot.DirtyNodeCount),
                "已更新聚合值且仍在等待发送变更通知的节点数。");
            left.y += SnapshotRowHeight;
            right.y += SnapshotRowHeight;
            DrawSnapshotValue(left, "待发初始通知", FormatNumber(_snapshot.PendingInitialCount));
            DrawSnapshotValue(right, "通知分发中", YesNo(_snapshot.IsFlushing));
            left.y += SnapshotRowHeight;
            DrawSnapshotValue(left, "最近刷新", SampleTimeLabel);
            body.yMin += DetailsHeight;
        }

        private static void DrawSnapshotValue(Rect area, string label, string value, string tooltip = null)
        {
            var name = area;
            name.width = Mathf.Min(86f, area.width * 0.55f);
            GUI.Label(name, new GUIContent(label, tooltip), EditorStyles.miniLabel);
            area.xMin = name.xMax;
            GUI.Label(area, new GUIContent(value, value));
        }

        private void DrawWorkspace(Rect body)
        {
            if (_snapshot.Nodes.Count == 0)
            {
                DrawEmpty(body, "暂无红点节点");
            }
            else if (_isWide)
            {
                float maxTreeWidth = Mathf.Max(TreeMinWidth, body.width - DetailsMinWidth - DividerWidth);
                float split = Mathf.Clamp(Mathf.Round(body.width * splitRatio), TreeMinWidth, maxTreeWidth);
                var divider = new Rect(body.x + split, body.y, DividerWidth, body.height);
                DrawDivider(divider, body, maxTreeWidth);
                DrawTree(new Rect(body.x, body.y, split, body.height));
                DrawDetails(new Rect(divider.xMax, body.y, Mathf.Max(0f, body.xMax - divider.xMax), body.height));
            }
            else if (_isShowingNarrowDetails)
            {
                var back = new Rect(body.x + Inset, body.y + 4f, 72f, ToolbarControlHeight);
                if (GUI.Button(back, "返回树"))
                {
                    _isNarrowDetailsRequested = false;
                    Repaint();
                }

                body.yMin = Mathf.Min(body.yMax, back.yMax + 4f);
                DrawDetails(body);
            }
            else
            {
                DrawTree(body);
            }
        }

        private void DrawDivider(Rect divider, Rect body, float maxTreeWidth)
        {
            int control = GUIUtility.GetControlID(_dividerHint, FocusType.Passive);
            EditorGUIUtility.AddCursorRect(divider, MouseCursor.ResizeHorizontal, control);
            var current = Event.current;
            if (current.GetTypeForControl(control) == EventType.MouseDown && current.button == 0 &&
                divider.Contains(current.mousePosition))
            {
                GUIUtility.hotControl = control;
                _dividerControl = control;
                current.Use();
            }
            else if (current.GetTypeForControl(control) == EventType.MouseDrag && _dividerControl == control)
            {
                float split = Mathf.Clamp(current.mousePosition.x - body.x - DividerWidth * 0.5f,
                    TreeMinWidth, maxTreeWidth);
                splitRatio = split / body.width;
                Repaint();
                current.Use();
            }

            var line = new Rect(divider.center.x, divider.y, 1f, divider.height);
            EditorGUI.DrawRect(line, EditorGUIUtility.isProSkin ? new Color(0f, 0f, 0f, 0.45f) :
                new Color(0f, 0f, 0f, 0.26f));
        }

        private void ReleaseDivider()
        {
            if (_dividerControl != 0 && GUIUtility.hotControl == _dividerControl)
            {
                GUIUtility.hotControl = 0;
            }

            _dividerControl = 0;
        }

        private void DrawTree(Rect body)
        {
            if (_tree.MatchCount == 0)
            {
                DrawEmpty(body, "没有匹配的节点");
                var clear = new Rect(body.center.x - 44f, body.y + 32f, 88f, ToolbarControlHeight);
                if (GUI.Button(clear, "清除筛选"))
                {
                    SetFilter(string.Empty, false);
                }

                return;
            }

            var header = new Rect(body.x, body.y, body.width, Mathf.Min(22f, body.height));
            GUI.Box(header, GUIContent.none, _toolbarStyle);
            GUI.Label(new Rect(header.x + Inset, header.y, 100f, header.height), "节点", EditorStyles.miniLabel);
            body.yMin += header.height;
            float valueRight = header.xMax - _tree.GetValueRightInset(body.height);
            GUI.Label(new Rect(valueRight - 54f, header.y, 54f, header.height), "聚合值", RightMiniLabel);

            var current = Event.current;
            if (current.type == EventType.MouseDown && current.button == 0 && body.Contains(current.mousePosition))
            {
                _isTreePointerDown = true;
            }

            _tree.Draw(body);
        }

        private void DrawDetails(Rect body)
        {
            if (_selectedNode == null)
            {
                DrawEmpty(body, "选择节点查看详情");
                return;
            }

            var data = _selectedNode.Data;
            _detailsStyle ??= new GUIStyle { padding = new RectOffset((int)Inset, (int)Inset, 6, 8) };
            using var area = new GUILayout.AreaScope(body);
            using var scroll = new EditorGUILayout.ScrollViewScope(_detailScroll);
            using var content = new EditorGUILayout.VerticalScope(_detailsStyle);
            _detailScroll = scroll.scrollPosition;

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(new GUIContent(data.Path, data.Path), EditorStyles.wordWrappedLabel,
                    GUILayout.MinWidth(0f), GUILayout.ExpandWidth(true));
                if (GUILayout.Button("复制路径", GUILayout.Width(76f), GUILayout.Height(ToolbarControlHeight)))
                {
                    EditorGUIUtility.systemCopyBuffer = data.Path;
                }
            }

            EditorGUILayout.Space(5f);
            DrawValue("聚合值", FormatNumber(data.Value));
            DrawValue("本节点值", FormatNumber(data.OwnValue));
            DrawValue("聚合规则", data.Aggregation.ToString(), AggregationHint(data.Aggregation));
            DrawValue("订阅数", FormatNumber(data.SubscriberCount));
            DrawValue("待通知", YesNo(data.IsDirty), "为“是”时，聚合值已更新，变更通知仍待发送。");

            EditorGUILayout.Space(9f);
            EditorGUILayout.LabelField("本节点来源", EditorStyles.boldLabel);
            DrawValue("AddPath 登记", data.HasPath ? "已登记" : "未登记", "AddPath 在本节点贡献 0 或 1。");
            DrawValue("RegisterPath 租约数", FormatNumber(data.LeaseCount), "每个当前有效的 RegisterPath 租约贡献 1。");
            if (data.Sources.Count == 0)
            {
                EditorGUILayout.LabelField("暂无数值来源", EditorStyles.miniLabel);
            }
            else
            {
                DrawTableHeading("sourceId", "值");
                foreach (var source in data.Sources)
                {
                    DrawEntry(source.SourceId, source.Value, source.SourceId, canCopy: true);
                }
            }

            if (_selectedNode.DirectChildren.Count > 0)
            {
                EditorGUILayout.Space(9f);
                EditorGUILayout.LabelField("直接子节点", EditorStyles.boldLabel);
                DrawTableHeading("节点", "聚合值");
                foreach (var child in _selectedNode.DirectChildren)
                {
                    DrawEntry(child.displayName, child.Data.Value, child.Data.Path);
                }
            }
        }

        private void DrawTableHeading(string label, string value)
        {
            var rect = EditorGUILayout.GetControlRect(false, 18f);
            var valueRect = EntryValueRect(rect);
            GUI.Label(rect, label, EditorStyles.miniLabel);
            GUI.Label(valueRect, value, RightMiniLabel);
        }

        private void DrawEntry(string label, long value, string tooltip, bool canCopy = false)
        {
            var rect = EditorGUILayout.GetControlRect(false, 20f);
            var valueRect = EntryValueRect(rect);
            rect.xMax = Mathf.Max(rect.xMin, valueRect.xMin - 6f);
            _valueStyle ??= new GUIStyle(EditorStyles.label) { clipping = TextClipping.Clip };
            // 单行显示的转义也要区分字面反斜杠，悬停与复制继续使用原始标识。
            string text = label.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
            GUI.Label(rect, new GUIContent(text, canCopy ? tooltip + "\n右键复制 sourceId" : tooltip), _valueStyle);
            GUI.Label(valueRect, FormatNumber(value), RightMiniLabel);
            if (canCopy && Event.current.type == EventType.ContextClick && rect.Contains(Event.current.mousePosition))
            {
                var menu = new GenericMenu();
                menu.AddItem(new GUIContent("复制 sourceId"), false, () => EditorGUIUtility.systemCopyBuffer = label);
                menu.ShowAsContext();
                Event.current.Use();
            }
        }

        private static Rect EntryValueRect(Rect rect)
        {
            float width = Mathf.Min(128f, rect.width * 0.46f);
            return new Rect(rect.xMax - width, rect.y, width, rect.height);
        }

        private static void DrawValue(string label, string value, string tooltip = null)
        {
            using var row = new EditorGUILayout.HorizontalScope();
            GUILayout.Label(new GUIContent(label, tooltip), EditorStyles.miniLabel, GUILayout.Width(116f));
            GUILayout.Label(new GUIContent(value, tooltip), EditorStyles.wordWrappedLabel, GUILayout.MinWidth(0f));
        }

        private static void DrawEmpty(Rect body, string message)
        {
            var rect = new Rect(body.x + Inset, body.y + 6f, Mathf.Max(0f, body.width - Inset * 2f), 20f);
            GUI.Label(rect, message, EditorStyles.centeredGreyMiniLabel);
        }

        private GUIStyle RightMiniLabel => _rightMiniLabel ??= new GUIStyle(EditorStyles.miniLabel)
        {
            alignment = TextAnchor.MiddleRight,
            clipping = TextClipping.Clip
        };

        private string SampleTimeLabel => _sampleTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

        private void DrawFooter(float width, float height)
        {
            var footer = new Rect(0f, Mathf.Max(0f, height - FooterHeight), width, FooterHeight);
            GUI.Box(footer, GUIContent.none, _toolbarStyle);
            string mode = EditorApplication.isPlaying ? "Play Mode" : "编辑模式";
            string count = string.Empty;
            if (_snapshot != null)
            {
                count = string.IsNullOrEmpty(_filter) && !_isPositiveOnly
                    ? $" · 共 {_snapshot.Nodes.Count} 个节点"
                    : $" · 匹配 {_tree.MatchCount} / 共 {_snapshot.Nodes.Count}";
            }

            var content = new Rect(Inset, footer.y, Mathf.Max(0f, width - Inset * 2f), footer.height);
            if (_isWide && _snapshot != null)
            {
                var time = new Rect(content.xMax - 120f, content.y, 120f, content.height);
                GUI.Label(time, "最近刷新 " + SampleTimeLabel, RightMiniLabel);
                content.xMax = time.xMin;
            }

            GUI.Label(content, mode + count, EditorStyles.miniLabel);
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
