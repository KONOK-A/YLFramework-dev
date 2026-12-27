using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>编辑配置式状态机，显示画布、参数以及所选状态或过渡的详情。</summary>
    public partial class FsmEditorWindow : EditorWindow
    {
        private const float WideWidth = 720;
        private const float CanvasMinWidth = 420;
        private const float SidebarMinWidth = 240;
        private const float DividerWidth = 8;

        private enum Page
        {
            Canvas,
            Parameters,
            Details
        }

        private static FsmEditorWindow _instance;
        private VisualElement _pageTabs;
        private VisualElement _canvas;
        private FsmStateGraphView _graphGui;
        private VisualElement _empty;
        private Button _newController;
        private VisualElement _splitter;
        private VisualElement _sidebar;
        private VisualElement _sidebarTabs;
        private VisualElement _parameters;
        private VisualElement _details;
        private VisualElement _detailHeader;
        private ScrollView _detailScroll;
        private Label _detailTitle;
        private Label _detailHint;
        private ParamLayer _paramLayer;
        private VisualElement _diagnosticBar;
        private VisualElement _diagnosticDetails;
        private Label _diagnosticSummary;
        private Label _diagnosticMessage;
        private Button _diagnosticToggle;
        private ScrollView _diagnosticScroll;
        private VisualElement _footer;
        private Label _summary;
        private Label _readOnly;
        private Label _invalid;
        private Label _dirty;

        private Page _page;
        private Page _sidebarPage = Page.Parameters;
        private bool _keepParameters;
        private Page _lastActivePage;
        private bool _isWide;
        private bool _collapsed;
        private float _sidebarWidth = 300;
        private float _appliedSidebarWidth;
        private int _resizePointer = -1;
        private float _resizeStartX;
        private float _resizeStartWidth;

        private RuntimeFsmController _controller;
        private RuntimeFsmController _sourceAsset;
        private FsmController _host;
        private string _parentLayer;
        private string _validationError;
        private bool _showDiagnostics;
        private double _nextValidation;
        private double _nextRepaint;
        private int _selectionCount;
        private FsmStateNodeData _selectedState;
        private FsmTransitionData _selectedTransition;
        private FsmStateInspectorHelper _stateTarget;
        private FsmTransitionInspectorHelper _transitionTarget;
        private UnityEditor.Editor _detailEditor;
        private ScriptableObject _inspectorSelection;

        /// <summary>参数和详情侧栏占窗口宽度的比例。窄窗、侧栏收起或窗口宽度无效时为零。</summary>
        public float PercentOfParam => _isWide && !_collapsed && WindowWidth > 0 ? _appliedSidebarWidth / WindowWidth : 0;

        internal bool IsCanvasVisible => _isWide || _page == Page.Canvas;

        internal static FsmStateGraphView GetGraphForController(RuntimeFsmController controller) =>
            _instance && _instance._controller == controller ? _instance._graphGui : null;

        internal static void SyncGraphAfterConditionReorder(RuntimeFsmController controller)
        {
            // SerializedObject 更新可能重建数据。先对齐画布，详情在下一次窗口更新时重新绑定。
            GetGraphForController(controller)?.RefreshNodesAfterUndo();
        }

        private float WindowWidth
        {
            get
            {
                float width = rootVisualElement.contentRect.width;
                return width > 0 ? width : position.width;
            }
        }

        private void OnEnable()
        {
            titleContent = new GUIContent("YL 状态机编辑器", EditorGUIUtility.IconContent("AnimatorController Icon").image);
            minSize = new Vector2(360, 280);
            wantsMouseMove = true;
            _instance = this;
            Undo.undoRedoPerformed += OnUndoRedo;
            EditorApplication.playModeStateChanged += HandlePlayModeChanged;
        }

        private void CreateGUI()
        {
            ReleaseView();
            var root = rootVisualElement;
            root.Clear();
            if (!YLEditorTheme.Apply(root))
            {
                return;
            }
            const string Styles = "Editor/Systems/StateMachine/GUI/WindowGraphView/FsmEditorWindow.uss";
            string path = FrameworkPackagePaths.AssetPath(typeof(FsmEditorWindow).Assembly, Styles);
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
            if (!sheet)
            {
                root.Add(new HelpBox($"未导入状态机窗口样式，请检查 {path}。", HelpBoxMessageType.Error));
                return;
            }
            if (!root.styleSheets.Contains(sheet))
            {
                root.styleSheets.Add(sheet);
            }

            BuildToolbar(root);
            BuildDiagnostics(root);
            _pageTabs = BuildTabs(root, includeCanvas: true);
            var body = CreatePane("fsm-body");
            body.style.flexDirection = FlexDirection.Row;
            root.Add(body);

            _canvas = CreatePane("fsm-canvas");
            TrackActivePage(_canvas, Page.Canvas);
            _graphGui = new FsmStateGraphView { name = "fsm-graph", Window = this };
            _graphGui.style.flexGrow = 1;
            _graphGui.style.minHeight = 0;
            _graphGui.style.minWidth = 0;
            _canvas.Add(_graphGui);
            _empty = new VisualElement { name = "fsm-empty" };
            _empty.Add(new Label("请选择状态机配置"));
            _newController = AddButton(_empty, "fsm-new-controller", "新建控制器", CreateController);
            _newController.AddToClassList("yl-primary");
            _canvas.Add(_empty);
            body.Add(_canvas);

            _splitter = new VisualElement { name = "fsm-splitter" };
            _splitter.style.width = DividerWidth;
            _splitter.Add(new VisualElement { name = "fsm-divider", pickingMode = PickingMode.Ignore });
            _splitter.RegisterCallback<PointerMoveEvent>(ResizeSidebar);
            _splitter.RegisterCallback<PointerUpEvent>(EndResize);
            _splitter.RegisterCallback<PointerCaptureOutEvent>(HandleResizeCaptureLost);
            _splitter.RegisterCallback<PointerCancelEvent>(_ => CancelResize());
            body.Add(_splitter);

            _sidebar = CreatePane("fsm-sidebar");
            _sidebarTabs = BuildTabs(_sidebar, includeCanvas: false);
            _paramLayer = new ParamLayer();
            _parameters = CreatePane("fsm-parameters");
            _parameters.Add(_paramLayer.Root);
            _linkScroll = new ScrollView { name = "fsm-parameter-links" };
            _parameterLinks = DetailSection(_linkScroll.contentContainer, "fsm-param-relations");
            _parameters.Add(_linkScroll);
            TrackActivePage(_parameters, Page.Parameters);
            _parameters.RegisterCallback<FocusOutEvent>(evt =>
            {
                if (evt.relatedTarget is VisualElement next && !_parameters.Contains(next))
                {
                    if (_keepParameters && _isWide && (_canvas == next || _canvas.Contains(next)))
                    {
                        // 观察参数时在图上导航仍需提交改名，但不移动参数列表的选区。
                        _paramLayer?.CommitNameEdit();
                    }
                    else
                    {
                        _paramLayer?.ClearSelection();
                    }
                }
                else if (evt.relatedTarget == null)
                {
                    _paramLayer?.CommitNameEdit();
                }
            });
            _sidebar.Add(_parameters);
            BuildDetailsPane();
            body.Add(_sidebar);
            BuildFooter(root);
            root.RegisterCallback<GeometryChangedEvent>(HandleWindowGeometry);
            root.RegisterCallback<PointerDownEvent>(BeginResize, TrickleDown.TrickleDown);
            root.RegisterCallback<MouseDownEvent>(HandleResizeMouseDown, TrickleDown.TrickleDown);
            ApplyLayout();
            RefreshContext(true);
        }

        private void ReleaseView()
        {
            rootVisualElement.UnregisterCallback<GeometryChangedEvent>(HandleWindowGeometry);
            rootVisualElement.UnregisterCallback<PointerDownEvent>(BeginResize, TrickleDown.TrickleDown);
            rootVisualElement.UnregisterCallback<MouseDownEvent>(HandleResizeMouseDown, TrickleDown.TrickleDown);
            CancelResize();
            CommitNameEdits();
            ClearInspectorSelection();
            ClearDetails();
            _paramLayer?.Dispose();
            _paramLayer = null;
            _graphGui = null;
        }

        private static VisualElement CreatePane(string name)
        {
            var element = new VisualElement { name = name };
            element.style.flexGrow = 1;
            element.style.minHeight = 0;
            element.style.minWidth = 0;
            return element;
        }

        private static Button AddButton(VisualElement parent, string name, string text, Action clicked)
        {
            var button = new Button(clicked) { name = name, text = text, enableRichText = false };
            parent.Add(button);
            return button;
        }

        private VisualElement BuildTabs(VisualElement parent, bool includeCanvas)
        {
            string prefix = includeCanvas ? "fsm-page-" : "fsm-sidebar-";
            var tabs = new VisualElement { name = prefix + "tabs" };
            tabs.AddToClassList("yl-tab-strip");
            if (includeCanvas)
            {
                AddTab(Page.Canvas, "canvas", "画布");
            }
            AddTab(Page.Parameters, "parameters", "参数");
            AddTab(Page.Details, "details", "详情");
            if (!includeCanvas)
            {
                IconButton(tabs, "fsm-collapse", FsmGlyph.Sidebar, "收起侧栏", () => ToggleSidebar(true));
            }
            parent.Add(tabs);
            return tabs;

            void AddTab(Page page, string name, string caption)
            {
                var item = new VisualElement { userData = page };
                item.AddToClassList("yl-tab-item");
                var tab = AddButton(item, prefix + name, caption, () =>
                {
                    _lastActivePage = page;
                    if (includeCanvas)
                    {
                        _page = page;
                    }
                    if (page != Page.Canvas)
                    {
                        _sidebarPage = page;
                        _keepParameters = page == Page.Parameters;
                    }
                    ApplyLayout();
                });
                tab.AddToClassList("yl-tab-key-target");
                var line = new VisualElement { pickingMode = PickingMode.Ignore };
                line.AddToClassList("yl-tab-underline");
                item.Add(line);
                tabs.Add(item);
            }
        }

        private void HandleWindowGeometry(GeometryChangedEvent evt)
        {
            if (!Mathf.Approximately(evt.newRect.width, evt.oldRect.width))
            {
                ApplyLayout();
            }
        }

        private void TrackActivePage(VisualElement pane, Page page)
        {
            pane.RegisterCallback<FocusInEvent>(_ => _lastActivePage = page);
            pane.RegisterCallback<PointerDownEvent>(_ => _lastActivePage = page, TrickleDown.TrickleDown);
        }

        private void ToggleSidebar(bool collapsed)
        {
            CancelResize();
            _collapsed = collapsed;
            if (_collapsed)
            {
                CommitNameEdits();
                _lastActivePage = Page.Canvas;
            }
            ApplyLayout();
            if (collapsed)
            {
                _expand.Focus();
            }
            else
            {
                _sidebarTabs.Q<Button>("fsm-collapse").Focus();
            }
        }

        private void ApplyLayout()
        {
            if (_graphGui == null)
            {
                return;
            }

            float width = WindowWidth;
            bool isWide = width >= WideWidth;
            if (_isWide && !isWide)
            {
                _page = _lastActivePage == Page.Canvas ? Page.Canvas : _sidebarPage;
            }

            _isWide = isWide;
            if (_isWide)
            {
                float maxSidebar = Mathf.Min(460, width - CanvasMinWidth - DividerWidth);
                _appliedSidebarWidth = Mathf.Clamp(_sidebarWidth, SidebarMinWidth, maxSidebar);
                _sidebar.style.width = _appliedSidebarWidth;
                _sidebar.style.flexGrow = 0;
                _sidebar.style.flexShrink = 0;
            }
            else
            {
                CancelResize();
                _appliedSidebarWidth = 0;
                _sidebar.style.width = StyleKeyword.Auto;
                _sidebar.style.flexGrow = 1;
                _sidebar.style.flexShrink = 1;
            }

            Page sidePage = _isWide ? _sidebarPage : _page;
            var tabs = _isWide ? _sidebarTabs : _pageTabs;
            foreach (var item in tabs.Children())
            {
                if (item.userData is Page page)
                {
                    item.EnableInClassList("yl-tab-active", page == sidePage);
                }
            }
            SetVisible(_pageTabs, !_isWide);
            SetVisible(_splitter, _isWide && !_collapsed);
            SetVisible(_sidebarTabs, _isWide);
            if (!IsCanvasVisible && _canvas.style.display.value != DisplayStyle.None)
            {
                _graphGui.StopMakeTransition(null);
                _graphGui.ClearPointerFeedback();
            }

            if (sidePage != Page.Parameters && _parameters.style.display.value != DisplayStyle.None)
            {
                _paramLayer.ClearSelection();
            }

            if (sidePage != Page.Details && _details.style.display.value != DisplayStyle.None)
            {
                CommitStateNameEdit();
            }

            SetVisible(_canvas, IsCanvasVisible);
            SetVisible(_sidebar, _isWide ? !_collapsed : _page != Page.Canvas);
            SetVisible(_parameters, sidePage == Page.Parameters);
            SetVisible(_details, sidePage == Page.Details);
            ArrangeTools();
            Repaint();
        }

        private static void SetVisible(VisualElement element, bool isVisible) =>
            element.style.display = isVisible ? DisplayStyle.Flex : DisplayStyle.None;

        private void BeginResize(PointerDownEvent evt)
        {
            // 缩放或拖动分栏后，面板的上次鼠标命中可能仍指向旧元素。
            if (!_isWide || _collapsed || evt.button != 0 || _resizePointer >= 0 || !_splitter.worldBound.Contains(evt.position))
            {
                return;
            }

            _resizePointer = evt.pointerId;
            _resizeStartX = evt.position.x;
            _resizeStartWidth = _appliedSidebarWidth;
            _splitter.CapturePointer(evt.pointerId);
            _splitter.AddToClassList("yl-split-dragging");
            evt.StopImmediatePropagation();
        }

        private void HandleResizeMouseDown(MouseDownEvent evt)
        {
            // Unity 仍可能将兼容鼠标事件发给原先命中的画布，避免框选抢走分栏捕获。
            if (_resizePointer >= 0 && evt.button == 0)
            {
                evt.StopImmediatePropagation();
            }
        }

        private void ResizeSidebar(PointerMoveEvent evt)
        {
            if (evt.pointerId != _resizePointer)
            {
                return;
            }

            _sidebarWidth = Mathf.Clamp(_resizeStartWidth + _resizeStartX - evt.position.x,
                SidebarMinWidth, Mathf.Min(460, WindowWidth - CanvasMinWidth - DividerWidth));
            ApplyLayout();
            evt.StopPropagation();
        }

        private void EndResize(PointerUpEvent evt)
        {
            if (evt.pointerId == _resizePointer)
            {
                CancelResize();
                evt.StopPropagation();
            }
        }

        private void HandleResizeCaptureLost(PointerCaptureOutEvent evt)
        {
            if (evt.pointerId == _resizePointer)
            {
                _resizePointer = -1;
                _splitter.RemoveFromClassList("yl-split-dragging");
            }
        }

        private void CancelResize()
        {
            if (_resizePointer < 0 || _splitter == null)
            {
                return;
            }

            int pointer = _resizePointer;
            _resizePointer = -1;
            if (_splitter.HasPointerCapture(pointer))
            {
                _splitter.ReleasePointer(pointer);
            }

            _splitter.RemoveFromClassList("yl-split-dragging");
        }

        private void BuildDiagnostics(VisualElement root)
        {
            _validationError = null;
            _diagnosticBar = new VisualElement { name = "fsm-diagnostics" };
            _diagnosticSummary = new Label { enableRichText = false };
            _diagnosticBar.Add(_diagnosticSummary);
            _diagnosticToggle = AddButton(_diagnosticBar, "fsm-diagnostic-toggle", "展开", () =>
            {
                _showDiagnostics = !_showDiagnostics;
                UpdateDiagnosticsVisibility();
            });
            root.Add(_diagnosticBar);
            _diagnosticDetails = new VisualElement { name = "fsm-diagnostic-details" };
            _diagnosticScroll = new ScrollView();
            _diagnosticMessage = new Label { enableRichText = false };
            _diagnosticScroll.Add(_diagnosticMessage);
            _diagnosticDetails.Add(_diagnosticScroll);
            var copy = AddButton(_diagnosticDetails, "fsm-diagnostic-copy", "复制错误", () =>
            {
                if (!string.IsNullOrEmpty(_validationError))
                {
                    YLEditorFeedback.CopyToClipboard(_diagnosticDetails, _validationError, "已复制配置错误");
                }
            });
            copy.tooltip = "复制完整错误信息";
            root.Add(_diagnosticDetails);
        }

        private void RefreshDiagnostics(double now)
        {
            _nextValidation = now + 0.5;
            string next = null;
            if (_controller && !_controller.ValidateConfiguration(out var error))
            {
                next = string.IsNullOrEmpty(error) ? "配置校验失败。" : error;
            }

            if (next != _validationError)
            {
                _validationError = next;
                _diagnosticScroll.scrollOffset = Vector2.zero;
                string message = next ?? string.Empty;
                int newline = message.IndexOf('\n');
                _diagnosticSummary.text = newline < 0 ? message : message.Substring(0, newline);
                _diagnosticSummary.tooltip = message;
                _diagnosticMessage.text = message;
            }
            UpdateDiagnosticsVisibility();
        }

        private void UpdateDiagnosticsVisibility()
        {
            bool invalid = !string.IsNullOrEmpty(_validationError);
            SetVisible(_diagnosticBar, invalid);
            SetVisible(_diagnosticDetails, invalid && _showDiagnostics);
            _diagnosticToggle.text = _showDiagnostics ? "收起" : "展开";
        }

        private void BuildFooter(VisualElement root)
        {
            var footer = new VisualElement { name = "fsm-footer" };
            _footer = footer;
            root.Add(footer);
            _summary = new Label { name = "fsm-summary", enableRichText = false };
            YLEditorInteraction.ShowClippedText(_summary, _summary);
            footer.Add(_summary);
            _readOnly = new Label("配置只读");
            footer.Add(_readOnly);
            _invalid = new Label("配置有错误");
            _invalid.AddToClassList("yl-error");
            footer.Add(_invalid);
            _dirty = new Label("未保存") { name = "fsm-dirty", tooltip = "有未保存的配置修改。" };
            footer.Add(_dirty);
            _conditions = AddButton(footer, "fsm-toggle-conditions", "条件", ToggleConditions);
            AddGlyph(_conditions, FsmGlyph.Eye);
            _zoomTools = new VisualElement { name = "fsm-zoom-tools" };
            footer.Add(_zoomTools);
            _zoomOut = AddButton(_zoomTools, "fsm-zoom-out", "−", () => ZoomBy(1 / 1.2f));
            _zoomOut.tooltip = "缩小画布";
            _zoomPercent = 0;
            _zoom = AddButton(_zoomTools, "fsm-zoom", "100%", () => ZoomTo(1));
            _zoom.tooltip = "恢复 100% 缩放";
            _zoomIn = AddButton(_zoomTools, "fsm-zoom-in", "+", () => ZoomBy(1.2f));
            _zoomIn.tooltip = "放大画布";
            _fit = IconButton(footer, "fsm-center", FsmGlyph.Fit, "适应画布  A", () => _graphGui.FitLayer());
        }

        private void ToggleConditions()
        {
            var edges = _graphGui.Transition;
            edges.ShowConditions = !edges.ShowConditions;
            RefreshToolbar();
        }

        private void ZoomBy(float factor) => ZoomTo(_graphGui.scale * factor);

        private void ZoomTo(float zoom)
        {
            if (!IsCanvasVisible)
            {
                return;
            }

            var center = _graphGui.contentRect.center;
            var anchor = _graphGui.ChangeCoordinatesTo(_graphGui.contentViewContainer, center);
            zoom = Mathf.Clamp(zoom, .1f, 3f);
            _graphGui.UpdateViewTransform(center - anchor * zoom, new Vector3(zoom, zoom, 1));
        }

        private void RefreshFooter()
        {
            bool playing = EditorApplication.isPlaying;
            bool preview = IsRuntimePreview(_controller);
            SetVisible(_dirty, CanSave(_sourceAsset));
            SetVisible(_invalid, _validationError != null);
            _invalid.tooltip = _validationError;
            SetVisible(_readOnly, _controller && playing && !preview);
            _summary.EnableInClassList("fsm-live", preview && _host.isActiveAndEnabled);
            if (!_controller)
            {
                _summary.text = "未选择状态机配置";
                return;
            }
            if (_graphGui.IsMakingTransition)
            {
                _summary.text = _graphGui.Transition.PreviewHint();
                return;
            }
            if (!preview && _graphGui.Transition.Hovered is { } edge)
            {
                _summary.text = $"{edge.fromStateName} → {edge.toStateName}  ·  {FsmTransitionBackground.ConditionDetails(_controller, edge)}";
                return;
            }

            string mode = preview ? ActivePath() : playing ? "运行中" : "编辑模式";
            int edges = Context.Instance.GetCurrentShowTransitionData()?.Count ?? 0;
            _summary.text = $"{mode}  ·  {_graphGui.StateNodes.Count} 个节点  ·  {edges} 条过渡";
        }

        private string ActivePath()
        {
            int index = _host.RuntimeFsmController.IndexOf(_controller);
            var state = _host.GetCurrentStateInfo(index)?.Data;
            if (state == null)
            {
                return _host.isActiveAndEnabled ? "等待运行" : "宿主已停用";
            }
            string path = state.name;
            while (state.isSubStateMachine && _host.GetCurrentStateInfo(index, state.name)?.Data is { } child)
            {
                path += " / " + child.name;
                state = child;
            }
            return _host.isActiveAndEnabled ? path : "宿主已停用  ·  " + path;
        }

        private void Update() => RefreshContext(false);

        private void RefreshContext(bool force, bool isUndo = false)
        {
            if (_graphGui == null)
            {
                return;
            }

            var context = Context.Instance;
            var controller = context.RuntimeFsmController;
            var host = context.FsmController;
            string parentLayer = context.LayerParent;
            bool controllerChanged = !ReferenceEquals(controller, _controller);
            bool contextChanged = controllerChanged || !ReferenceEquals(host, _host) || parentLayer != _parentLayer;
            if (isUndo)
            {
                _paramLayer.CancelNameEdit();
            }
            if (contextChanged)
            {
                // 普通切换先把草稿提交给旧目标。撤销时必须保留 Unity 恢复的数据，不能用输入框内容覆盖它。
                if (!isUndo)
                {
                    CommitNameEdits();
                }

                _keepParameters = false;
                ClearInspectorSelection();
                ClearDetails();
                _controller = controller;
                _host = host;
                _parentLayer = parentLayer;
                if (controllerChanged)
                {
                    _sourceAsset = SourceAsset(controller);
                    _showDiagnostics = false;
                }
            }

            _graphGui.Update();
            SetVisible(_empty, !_controller);
            RefreshDetails(isUndo);
            double now = EditorApplication.timeSinceStartup;
            if (force || contextChanged || now >= _nextValidation)
            {
                RefreshDiagnostics(now);
            }

            if (force || contextChanged || now >= _nextRepaint)
            {
                _nextRepaint = now + 0.1;
                _paramLayer.Refresh(force || contextChanged);
                RefreshParameterLinks(force || contextChanged);
                if (_detailEditor is FsmStateInspector state)
                {
                    state.RefreshDetails();
                }
                else if (_detailEditor is FsmTransitionInspector transition)
                {
                    transition.RefreshDetails();
                }
                RefreshLinks(force);
                RefreshToolbar();
                RefreshBreadcrumbs();
                RefreshFooter();
                Repaint();
            }
        }

        private static RuntimeFsmController SourceAsset(RuntimeFsmController controller)
        {
            if (!controller || EditorUtility.IsPersistent(controller))
            {
                return controller;
            }

            string path = AssetDatabase.GUIDToAssetPath(controller.OriginGuid);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<RuntimeFsmController>(path);
        }

        internal static bool IsRuntimePreview(RuntimeFsmController controller)
        {
            var host = Context.Instance.FsmController;
            return EditorApplication.isPlaying && controller && host && host.IsInitialized &&
                !EditorUtility.IsPersistent(controller) && host.RuntimeFsmController.Contains(controller);
        }

        private void CommitNameEdits()
        {
            _paramLayer?.CommitNameEdit();
            CommitStateNameEdit();
        }

        private void CommitStateNameEdit()
        {
            if (_detailEditor is FsmStateInspector state)
            {
                state.CommitNameEdit();
            }
        }

        private void ClearInspectorSelection()
        {
            if (_inspectorSelection && Selection.activeObject == _inspectorSelection)
            {
                Selection.activeObject = null;
            }

            _inspectorSelection = null;
        }

        private void OnLostFocus()
        {
            CancelResize();
            _graphGui?.StopMakeTransition(null);
            _graphGui?.ClearPointerFeedback();
            CommitNameEdits();
        }

        private void OnUndoRedo()
        {
            var controller = Context.Instance.RuntimeFsmController;
            if (controller)
            {
                controller.ClearCache();
            }

            _graphGui?.RefreshNodesAfterUndo();
            RefreshContext(true, isUndo: true);
        }

        private void HandlePlayModeChanged(PlayModeStateChange change)
        {
            _graphGui?.StopMakeTransition(null);
            if (change == PlayModeStateChange.EnteredEditMode)
            {
                _graphGui?.RestoreViewportFromCurrentConfiguration();
            }

            RefreshContext(true);
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
            EditorApplication.playModeStateChanged -= HandlePlayModeChanged;
            ReleaseView();
            if (_instance == this)
            {
                Context.Instance.ClearViews();
                _instance = null;
            }
        }

        /// <summary>仅在图窗口已经打开时显示短通知，不创建新窗口。</summary>
        /// <param name="message">要在窗口中显示的提示文本。</param>
        public static void ShowNotification(string message)
        {
            if (_instance)
            {
                _instance.ShowNotification(new GUIContent(message));
            }
        }
    }
}
