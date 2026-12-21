using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>编辑配置式状态机，显示画布、参数以及所选状态或过渡的详情。</summary>
    public class FsmEditorWindow : EditorWindow
    {
        private const float Padding = 8;
        private const float ToolbarPadding = 6;
        private const float ControlHeight = 20;
        private const float ToolbarHeight = ControlHeight + ToolbarPadding * 2;
        private const float FooterHeight = 22;
        private const float WideWidth = 720;
        private const float CanvasMinWidth = 420;
        private const float SidebarMinWidth = 240;
        private const float DividerWidth = 8;

        private static readonly string[] _pageLabels = { "画布", "参数", "详情" };
        private static readonly string[] _sidebarLabels = { "参数", "详情" };

        private static FsmEditorWindow _instance;
        private IMGUIContainer _toolbar;
        private IMGUIContainer _diagnosticBar;
        private IMGUIContainer _diagnosticDetails;
        private IMGUIContainer _pageTabs;
        private VisualElement _canvas;
        private IMGUIContainer _canvasToolbar;
        private FsmStateGraphView _graphGui;
        private IMGUIContainer _empty;
        private IMGUIContainer _splitter;
        private VisualElement _sidebar;
        private IMGUIContainer _sidebarTabs;
        private IMGUIContainer _parameters;
        private IMGUIContainer _details;
        private IMGUIContainer _footer;
        private ParamLayer _paramLayer;

        private Page _page;
        private Page _sidebarPage = Page.Parameters;
        private Page _lastActivePage;
        private bool _isWide;
        private float _sidebarWidth = 280;
        private float _appliedSidebarWidth;
        private bool _isSplitterHovered;
        private int _resizePointer = -1;
        private float _resizeStartX;
        private float _resizeStartWidth;
        private GUIStyle _toolbarStyle;
        private GUIStyle _clippedLabel;
        private GUIStyle _footerErrorStyle;
        private GUIStyle _breadcrumbStyle;
        private GUIStyle _breadcrumbCurrentStyle;
        private Color _breadcrumbBackground;
        private Color _breadcrumbBorder;
        private Color _breadcrumbDivider;
        private Color _breadcrumbCurrentBackground;
        private bool _isDarkSkin;

        private RuntimeFsmController _controller;
        private RuntimeFsmController _sourceAsset;
        private FsmController _host;
        private string _parentLayer;
        private string _validationError;
        private bool _showDiagnostics;
        private double _nextValidation;
        private double _nextRepaint;
        private Vector2 _diagnosticScroll;
        private Vector2 _detailScroll;
        private int _selectionCount;
        private FsmStateNodeData _selectedState;
        private FsmTransitionData _selectedTransition;
        private FsmStateInspectorHelper _stateTarget;
        private FsmTransitionInspectorHelper _transitionTarget;
        private UnityEditor.Editor _detailEditor;
        private ScriptableObject _inspectorSelection;

        /// <summary>参数和详情侧栏占窗口宽度的比例。窄窗或窗口宽度无效时为零。</summary>
        public float PercentOfParam => _isWide && WindowWidth > 0 ? _appliedSidebarWidth / WindowWidth : 0;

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
            var root = rootVisualElement;
            root.UnregisterCallback<GeometryChangedEvent>(HandleWindowGeometry);
            root.UnregisterCallback<PointerDownEvent>(BeginResize, TrickleDown.TrickleDown);
            root.UnregisterCallback<MouseDownEvent>(HandleResizeMouseDown, TrickleDown.TrickleDown);
            CommitNameEdits();
            ClearInspectorSelection();
            ClearDetails();
            root.Clear();
            root.style.flexDirection = FlexDirection.Column;

            _toolbar = CreateStrip("fsm-toolbar", ToolbarHeight, DrawToolbar);
            _diagnosticBar = CreateStrip("fsm-diagnostics", 28, DrawDiagnosticBar);
            _diagnosticDetails = CreateStrip("fsm-diagnostic-details", 90, DrawDiagnosticDetails);
            _pageTabs = CreateStrip("fsm-page-tabs", 30, DrawPageTabs);
            var body = CreatePane("fsm-body");
            body.style.flexDirection = FlexDirection.Row;

            _canvas = CreatePane("fsm-canvas");
            TrackActivePage(_canvas, Page.Canvas);
            _canvasToolbar = CreateStrip("fsm-breadcrumbs", ToolbarHeight, DrawCanvasToolbar);
            _graphGui = new FsmStateGraphView { name = "fsm-graph", Window = this };
            _graphGui.style.flexGrow = 1;
            _graphGui.style.minHeight = 0;
            _graphGui.style.minWidth = 0;
            _canvas.Add(_canvasToolbar);
            _canvas.Add(_graphGui);
            _empty = CreateCanvasEmptyState();
            _canvas.Add(_empty);

            _splitter = new IMGUIContainer(DrawDivider) { name = "fsm-splitter" };
            _splitter.style.width = DividerWidth;
            _splitter.style.flexShrink = 0;
            _splitter.RegisterCallback<PointerEnterEvent>(_ => SetSplitterHover(true));
            _splitter.RegisterCallback<PointerLeaveEvent>(_ => SetSplitterHover(false));
            _splitter.RegisterCallback<PointerMoveEvent>(ResizeSidebar);
            _splitter.RegisterCallback<PointerUpEvent>(EndResize);
            _splitter.RegisterCallback<PointerCaptureOutEvent>(HandleResizeCaptureLost);

            _sidebar = CreatePane("fsm-sidebar");
            _sidebarTabs = CreateStrip("fsm-sidebar-tabs", 30, DrawSidebarTabs);
            _paramLayer = new ParamLayer(this);
            _parameters = new IMGUIContainer(DrawParameters) { name = "fsm-parameters" };
            _parameters.style.flexGrow = 1;
            _parameters.style.minHeight = 0;
            TrackActivePage(_parameters, Page.Parameters);
            _parameters.RegisterCallback<FocusOutEvent>(evt =>
            {
                if (evt.relatedTarget != null)
                {
                    _paramLayer.ClearSelection();
                }
                else
                {
                    _paramLayer.CommitNameEdit();
                }
            });
            _details = new IMGUIContainer(DrawDetails) { name = "fsm-details" };
            _details.style.flexGrow = 1;
            _details.style.minHeight = 0;
            TrackActivePage(_details, Page.Details);
            _details.RegisterCallback<FocusOutEvent>(_ => CommitStateNameEdit());
            _sidebar.Add(_sidebarTabs);
            _sidebar.Add(_parameters);
            _sidebar.Add(_details);
            body.Add(_canvas);
            body.Add(_splitter);
            body.Add(_sidebar);

            _footer = CreateStrip("fsm-footer", FooterHeight, DrawFooter);
            root.Add(_toolbar);
            root.Add(_diagnosticBar);
            root.Add(_diagnosticDetails);
            root.Add(_pageTabs);
            root.Add(body);
            root.Add(_footer);
            root.RegisterCallback<GeometryChangedEvent>(HandleWindowGeometry);
            root.RegisterCallback<PointerDownEvent>(BeginResize, TrickleDown.TrickleDown);
            root.RegisterCallback<MouseDownEvent>(HandleResizeMouseDown, TrickleDown.TrickleDown);

            ApplyLayout();
            RefreshContext(true);
        }

        private IMGUIContainer CreateCanvasEmptyState()
        {
            var empty = new IMGUIContainer(() =>
            {
                var size = _graphGui.layout.size;
                var label = new Rect(Padding, Mathf.Max(8, size.y * 0.5f - 28), Mathf.Max(0, size.x - 16), 20);
                GUI.Label(label, "请选择状态机配置", EditorStyles.centeredGreyMiniLabel);
                using var disabled = new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode);
                if (GUI.Button(new Rect(label.center.x - 64, label.yMax + 6, 128, ControlHeight), "新建控制器"))
                {
                    EditorApplication.ExecuteMenuItem("Assets/Create/YLFramework/玩法/状态机控制器");
                }
            })
            {
                name = "fsm-empty"
            };
            empty.style.position = Position.Absolute;
            empty.style.top = ToolbarHeight;
            empty.style.left = 0;
            empty.style.right = 0;
            empty.style.bottom = 0;
            return empty;
        }

        private static VisualElement CreatePane(string name)
        {
            var element = new VisualElement { name = name };
            element.style.flexGrow = 1;
            element.style.minHeight = 0;
            element.style.minWidth = 0;
            return element;
        }

        private static IMGUIContainer CreateStrip(string name, float height, Action draw)
        {
            var strip = new IMGUIContainer(draw) { name = name };
            strip.style.height = height;
            strip.style.flexShrink = 0;
            return strip;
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

        private void ApplyLayout()
        {
            if (_pageTabs == null)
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
                SetSplitterHover(false);
                _appliedSidebarWidth = 0;
                _sidebar.style.width = StyleKeyword.Auto;
                _sidebar.style.flexGrow = 1;
                _sidebar.style.flexShrink = 1;
            }

            Page sidePage = _isWide ? _sidebarPage : _page;
            SetVisible(_pageTabs, !_isWide);
            SetVisible(_splitter, _isWide);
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
            SetVisible(_sidebar, _isWide || _page != Page.Canvas);
            SetVisible(_parameters, sidePage == Page.Parameters);
            SetVisible(_details, sidePage == Page.Details);
            Repaint();
        }

        private static void SetVisible(VisualElement element, bool isVisible) =>
            element.style.display = isVisible ? DisplayStyle.Flex : DisplayStyle.None;

        private void BeginResize(PointerDownEvent evt)
        {
            // 缩放或拖动分栏后，面板的上次鼠标命中可能仍指向旧元素。
            if (!_isWide || evt.button != 0 || _resizePointer >= 0 || !_splitter.worldBound.Contains(evt.position))
            {
                return;
            }

            _resizePointer = evt.pointerId;
            _resizeStartX = evt.position.x;
            _resizeStartWidth = _appliedSidebarWidth;
            _splitter.CapturePointer(evt.pointerId);
            _splitter.MarkDirtyRepaint();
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
                _splitter.MarkDirtyRepaint();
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

            _splitter.MarkDirtyRepaint();
        }

        private void SetSplitterHover(bool isHovered)
        {
            if (_isSplitterHovered != isHovered)
            {
                _isSplitterHovered = isHovered;
                _splitter.MarkDirtyRepaint();
            }
        }

        private void DrawDivider()
        {
            var rect = LocalRect(_splitter);
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.ResizeHorizontal);
            if (Event.current.type == EventType.Repaint)
            {
                bool isDragging = _resizePointer >= 0;
                bool isHighlighted = isDragging || _isSplitterHovered;
                var color = new Color(0, 0, 0, EditorGUIUtility.isProSkin ? 0.45f : 0.22f);
                if (isHighlighted)
                {
                    color = GUI.skin.settings.selectionColor;
                    color.a = isDragging ? 1f : 0.55f;
                }

                float width = isHighlighted ? 2f : 1f;
                EditorGUI.DrawRect(new Rect(Mathf.Floor((rect.width - width) * 0.5f), 0, width, rect.height), color);
            }
        }

        private void DrawPageTabs()
        {
            var rect = ControlRow(_pageTabs, 22, 4);
            var page = (Page)GUI.Toolbar(rect, (int)_page, _pageLabels);
            if (page != _page)
            {
                _page = page;
                _lastActivePage = page;
                if (page != Page.Canvas)
                {
                    _sidebarPage = page;
                }

                ApplyLayout();
                GUIUtility.ExitGUI();
            }
        }

        private void DrawSidebarTabs()
        {
            var rect = ControlRow(_sidebarTabs, 22, 4);
            var page = (Page)(GUI.Toolbar(rect, (int)_sidebarPage - 1, _sidebarLabels) + 1);
            if (page != _sidebarPage)
            {
                _sidebarPage = page;
                _lastActivePage = page;
                ApplyLayout();
                GUIUtility.ExitGUI();
            }
        }

        private static Rect LocalRect(VisualElement element) => new Rect(Vector2.zero, element.contentRect.size);

        private static Rect ControlRow(VisualElement element, float height = ControlHeight, float top = ToolbarPadding) =>
            new Rect(Padding, top, Mathf.Max(0, element.contentRect.width - Padding * 2), height);

        private void EnsureStyles()
        {
            bool isDark = EditorGUIUtility.isProSkin;
            if (_toolbarStyle != null && isDark == _isDarkSkin)
            {
                return;
            }

            _isDarkSkin = isDark;
            _toolbarStyle = new GUIStyle(EditorStyles.toolbar) { fixedHeight = 0 };
            _clippedLabel = new GUIStyle(EditorStyles.miniLabel) { clipping = TextClipping.Clip };
            _footerErrorStyle = new GUIStyle(_clippedLabel);
            _footerErrorStyle.normal.textColor = isDark ? new Color32(244, 154, 144, 255) :
                new Color32(152, 44, 34, 255);
            _breadcrumbStyle = new GUIStyle(EditorStyles.label)
            {
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip,
                padding = new RectOffset(8, 8, 0, 0)
            };
            _breadcrumbStyle.normal.textColor = EditorStyles.miniLabel.normal.textColor;
            _breadcrumbStyle.hover.textColor = EditorStyles.label.normal.textColor;
            _breadcrumbStyle.active.textColor = EditorStyles.label.normal.textColor;
            _breadcrumbStyle.focused.textColor = EditorStyles.label.normal.textColor;
            _breadcrumbCurrentStyle = new GUIStyle(_breadcrumbStyle) { fontStyle = FontStyle.Bold };
            _breadcrumbCurrentStyle.normal.textColor = isDark ? new Color32(226, 237, 249, 255) :
                new Color32(29, 57, 83, 255);
            _breadcrumbBackground = isDark ? new Color32(48, 48, 48, 255) : new Color32(203, 203, 203, 255);
            _breadcrumbBorder = isDark ? new Color32(39, 39, 39, 255) : new Color32(165, 165, 165, 255);
            _breadcrumbDivider = isDark ? new Color32(127, 127, 127, 255) : new Color32(117, 117, 117, 255);
            _breadcrumbCurrentBackground = isDark ? new Color32(61, 81, 103, 255) : new Color32(172, 199, 225, 255);
        }

        private enum Page
        {
            Canvas,
            Parameters,
            Details
        }

        private void DrawToolbar()
        {
            EnsureStyles();
            GUI.Box(LocalRect(_toolbar), GUIContent.none, _toolbarStyle);
            var row = ControlRow(_toolbar);
            bool isCompact = WindowWidth < 330;
            const float LabelWidth = 40;
            const float ActionWidth = 48;
            const float Gap = 6;
            float actionsWidth = isCompact ? ActionWidth + Gap : 2 * (ActionWidth + Gap);
            var label = new Rect(row.x, row.y, LabelWidth, row.height);
            GUI.Label(label, "配置", EditorStyles.boldLabel);

            float lineHeight = EditorGUIUtility.singleLineHeight;
            var field = new Rect(label.xMax, row.center.y - lineHeight / 2,
                Mathf.Max(0, row.width - LabelWidth - actionsWidth), lineHeight);
            if (_host)
            {
                string caption = GetHostCaption(_host, Context.Instance.FsmControllerIndex);
                if (EditorGUI.DropdownButton(field, new GUIContent(caption, caption), FocusType.Keyboard))
                {
                    ShowControllerMenu(field);
                }
            }
            else
            {
                var selection = (RuntimeFsmController)EditorGUI.ObjectField(field, _sourceAsset, typeof(RuntimeFsmController),
                    false);
                if (selection != _sourceAsset)
                {
                    SelectConfigurationAsset(selection);
                    GUIUtility.ExitGUI();
                }
            }

            var action = new Rect(field.xMax + Gap, row.y, ActionWidth, row.height);
            if (isCompact)
            {
                if (EditorGUI.DropdownButton(action, new GUIContent("操作"), FocusType.Keyboard))
                {
                    ShowToolbarMenu(action, true);
                }

                return;
            }

            using (new EditorGUI.DisabledScope(!_sourceAsset && !_host))
            {
                if (GUI.Button(action, "定位"))
                {
                    if (_host)
                    {
                        ShowToolbarMenu(action, false);
                    }
                    else
                    {
                        EditorGUIUtility.PingObject(_sourceAsset);
                    }
                }
            }

            action.x += ActionWidth + Gap;
            using (new EditorGUI.DisabledScope(!CanSave(_sourceAsset)))
            {
                if (GUI.Button(action, "保存"))
                {
                    SaveConfiguration(_sourceAsset);
                }
            }
        }

        private void ShowControllerMenu(Rect anchor)
        {
            var context = Context.Instance;
            var host = _host;
            var source = _sourceAsset;
            var menu = new GenericMenu { allowDuplicateNames = true };
            int index = 0;
            foreach (var layer in host.RuntimeFsmControllerLayers)
            {
                var controller = layer.controller;
                if (!controller)
                {
                    continue;
                }

                int selectedIndex = index++;
                string label = GetControllerLabel(layer.name, controller);
                menu.AddItem(new GUIContent(label.Replace('/', '／')), selectedIndex == context.FsmControllerIndex, () =>
                {
                    if (context.FsmController != host)
                    {
                        return;
                    }

                    var controllers = context.RuntimeFsmControllers;
                    if (selectedIndex < controllers.Count && controllers[selectedIndex] == controller)
                    {
                        context.FsmControllerIndex = selectedIndex;
                        RefreshContext(true);
                    }
                });
            }

            if (index > 0)
            {
                menu.AddSeparator(string.Empty);
            }

            menu.AddItem(new GUIContent("转到配置资产"), false, () =>
            {
                if (context.FsmController == host)
                {
                    SelectConfigurationAsset(source);
                }
            });
            menu.DropDown(anchor);
        }

        private void ShowToolbarMenu(Rect anchor, bool includeSave)
        {
            var menu = new GenericMenu();
            var source = _sourceAsset;
            var host = _host;
            AddMenuItem(menu, "定位配置资产", source, () => EditorGUIUtility.PingObject(source));
            if (host)
            {
                AddMenuItem(menu, "定位宿主", true, () =>
                {
                    if (host)
                    {
                        EditorGUIUtility.PingObject(host.gameObject);
                    }
                });
            }

            if (includeSave)
            {
                AddMenuItem(menu, "保存配置", CanSave(source), () => SaveConfiguration(source));
            }

            menu.DropDown(anchor);
        }

        private static void AddMenuItem(GenericMenu menu, string label, bool canExecute, GenericMenu.MenuFunction action)
        {
            var content = new GUIContent(label);
            if (canExecute)
            {
                menu.AddItem(content, false, action);
            }
            else
            {
                menu.AddDisabledItem(content);
            }
        }

        private static string GetHostCaption(FsmController host, int currentIndex)
        {
            int index = 0;
            foreach (var layer in host.RuntimeFsmControllerLayers)
            {
                if (layer.controller && index++ == currentIndex)
                {
                    return host.name + " · " + GetControllerLabel(layer.name, layer.controller);
                }
            }

            return host.name + " · 无可用配置";
        }

        private static string GetControllerLabel(string layer, RuntimeFsmController controller)
        {
            string name = controller.name;
            return string.IsNullOrEmpty(layer) ? name : layer + " · " + name;
        }

        private void SelectConfigurationAsset(RuntimeFsmController asset)
        {
            if (asset && !EditorUtility.IsPersistent(asset))
            {
                return;
            }

            var context = Context.Instance;
            context.FsmControllerInstanceId = 0;
            context.FsmControllerIndex = 0;
            context.RuntimeFsmControllerGuid = asset ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(asset)) :
                string.Empty;
            RefreshContext(true);
        }

        private static bool CanSave(RuntimeFsmController asset) =>
            asset && !EditorApplication.isPlayingOrWillChangePlaymode && EditorUtility.IsPersistent(asset) &&
            EditorUtility.IsDirty(asset);

        private static void SaveConfiguration(RuntimeFsmController asset)
        {
            if (CanSave(asset))
            {
                AssetDatabase.SaveAssetIfDirty(asset);
            }
        }

        private void DrawCanvasToolbar()
        {
            EnsureStyles();
            GUI.Box(LocalRect(_canvasToolbar), GUIContent.none, _toolbarStyle);
            var row = ControlRow(_canvasToolbar);
            const float ActionWidth = 68;
            const float ActionGap = 7;
            var fit = new Rect(row.xMax - ActionWidth, row.y, ActionWidth, row.height);
            var create = new Rect(fit.x - ActionWidth - ActionGap, row.y, ActionWidth, row.height);
            var path = new Rect(row.x, row.y, Mathf.Max(0, create.x - row.x - ActionGap), row.height);
            DrawBreadcrumbs(path);

            using (new EditorGUI.DisabledScope(!_controller || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (EditorGUI.DropdownButton(create, new GUIContent("创建 ▾"), FocusType.Keyboard, GUI.skin.button))
                {
                    ShowCreateMenu(create);
                }
            }

            using (new EditorGUI.DisabledScope(_graphGui.StateNodes.Count == 0))
            {
                if (GUI.Button(fit, "适应画布"))
                {
                    _graphGui.FrameAll();
                }
            }
        }

        private void ShowCreateMenu(Rect anchor)
        {
            var controller = _controller;
            var layer = Context.Instance.LayerParent;
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("创建状态"), false, () => Create(false));
            menu.AddItem(new GUIContent("创建子状态机"), false, () => Create(true));
            menu.DropDown(anchor);

            void Create(bool isSubStateMachine)
            {
                var context = Context.Instance;
                if (context.RuntimeFsmController == controller && context.LayerParent == layer)
                {
                    _graphGui.CreateAtViewCenter(isSubStateMachine);
                }
            }
        }

        private void DrawBreadcrumbs(Rect path)
        {
            if (path.width <= 0f)
            {
                return;
            }

            const float SeparatorWidth = 10f;
            const float OverflowWidth = 28f;
            const float MinimumCurrentWidth = 42f;
            var layers = Context.Instance.Layers;
            string fullPath = layers.Count == 0 ? "基础层" : "基础层 › " + string.Join(" › ", layers);
            var contents = new GUIContent[layers.Count + 1];
            var widths = new float[contents.Length];
            float totalWidth = SeparatorWidth * layers.Count;
            for (int i = 0; i < contents.Length; i++)
            {
                contents[i] = new GUIContent(i == 0 ? "基础层" : layers[i - 1], fullPath);
                var style = i == layers.Count ? _breadcrumbCurrentStyle : _breadcrumbStyle;
                widths[i] = Mathf.Ceil(style.CalcSize(contents[i]).x);
                totalWidth += widths[i];
            }

            if (totalWidth <= path.width)
            {
                DrawBreadcrumbBackground(new Rect(path.x, path.y, totalWidth, path.height), widths[layers.Count]);
                for (int i = 0; i < contents.Length; i++)
                {
                    var rect = TakeBreadcrumbSpace(ref path, widths[i]);
                    if (i == layers.Count)
                    {
                        GUI.Label(rect, contents[i], _breadcrumbCurrentStyle);
                        return;
                    }

                    if (DrawBreadcrumbLink(rect, contents[i]))
                    {
                        NavigateTo(i);
                        return;
                    }

                    DrawBreadcrumbSeparator(TakeBreadcrumbSpace(ref path, SeparatorWidth));
                }

                return;
            }

            float collapsedWidth = layers.Count > 1 ? OverflowWidth + SeparatorWidth : 0f;
            bool showRoot = layers.Count > 0 &&
                path.width >= widths[0] + SeparatorWidth + collapsedWidth + MinimumCurrentWidth;
            bool showOverflow = layers.Count > (showRoot ? 1 : 0);
            float prefixWidth = showRoot ? widths[0] + SeparatorWidth : 0f;
            if (showOverflow)
            {
                prefixWidth += OverflowWidth + SeparatorWidth;
            }

            bool showCurrent = !showOverflow || path.width - prefixWidth >= MinimumCurrentWidth;
            float currentWidth = showCurrent ? Mathf.Min(widths[layers.Count], path.width - prefixWidth) : 0f;
            float trackWidth = showCurrent ? prefixWidth + currentWidth : Mathf.Min(OverflowWidth, path.width);
            DrawBreadcrumbBackground(new Rect(path.x, path.y, trackWidth, path.height), currentWidth);

            if (showRoot)
            {
                if (DrawBreadcrumbLink(TakeBreadcrumbSpace(ref path, widths[0]), contents[0]))
                {
                    NavigateTo(0);
                    return;
                }

                DrawBreadcrumbSeparator(TakeBreadcrumbSpace(ref path, SeparatorWidth));
            }

            if (showOverflow)
            {
                var overflow = TakeBreadcrumbSpace(ref path, OverflowWidth);
                if (DrawBreadcrumbLink(overflow, new GUIContent("…", fullPath)))
                {
                    ShowBreadcrumbMenu(overflow, showRoot ? 1 : 0);
                }

                if (!showCurrent)
                {
                    return;
                }

                DrawBreadcrumbSeparator(TakeBreadcrumbSpace(ref path, SeparatorWidth));
            }

            var current = StateStyles.FitLabel(contents[layers.Count].text, _breadcrumbCurrentStyle,
                currentWidth, fullPath);
            GUI.Label(TakeBreadcrumbSpace(ref path, currentWidth), current, _breadcrumbCurrentStyle);
        }

        private void DrawBreadcrumbBackground(Rect track, float currentWidth)
        {
            if (Event.current.type != EventType.Repaint || track.width <= 2f)
            {
                return;
            }

            var texture = Texture2D.whiteTexture;
            GUI.DrawTexture(track, texture, ScaleMode.StretchToFill, true, 0f, _breadcrumbBorder, 0f, 5f);
            var inside = new Rect(track.x + 1f, track.y + 1f, track.width - 2f, track.height - 2f);
            GUI.DrawTexture(inside, texture, ScaleMode.StretchToFill, true, 0f, _breadcrumbBackground, 0f, 4f);

            const float CurrentInset = 2f;
            if (currentWidth > CurrentInset * 2f)
            {
                // 当前层的底色只绘制在自身范围内，分隔箭头始终留在底槽上。
                var current = new Rect(track.xMax - currentWidth + CurrentInset, track.y + CurrentInset,
                    currentWidth - CurrentInset * 2f, track.height - CurrentInset * 2f);
                GUI.DrawTexture(current, texture, ScaleMode.StretchToFill, true, 0f,
                    _breadcrumbCurrentBackground, 0f, 3f);
            }
        }

        private static Rect TakeBreadcrumbSpace(ref Rect remaining, float width)
        {
            var rect = new Rect(remaining.x, remaining.y, Mathf.Min(width, remaining.width), remaining.height);
            remaining.xMin = rect.xMax;
            return rect;
        }

        private bool DrawBreadcrumbLink(Rect rect, GUIContent content)
        {
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.Link);
            return GUI.Button(rect, content, _breadcrumbStyle);
        }

        private void DrawBreadcrumbSeparator(Rect rect)
        {
            if (Event.current.type == EventType.Repaint)
            {
                using var scope = new Handles.DrawingScope(_breadcrumbDivider);
                var center = rect.center;
                Handles.DrawAAPolyLine(1.5f, new Vector3(center.x - 1.5f, center.y - 3.5f),
                    new Vector3(center.x + 1.5f, center.y), new Vector3(center.x - 1.5f, center.y + 3.5f));
            }
        }

        private void ShowBreadcrumbMenu(Rect anchor, int firstDepth)
        {
            var context = Context.Instance;
            var owner = context.RuntimeFsmController;
            var layers = context.Layers.ToArray();
            var menu = new GenericMenu { allowDuplicateNames = true };
            for (int i = firstDepth; i < layers.Length; i++)
            {
                int depth = i;
                string label = i == 0 ? "基础层" : layers[i - 1];
                menu.AddItem(new GUIContent(label.Replace('/', '／')), false, () =>
                {
                    if (context.RuntimeFsmController == owner && layers.SequenceEqual(context.Layers))
                    {
                        NavigateTo(depth);
                    }
                });
            }

            menu.DropDown(anchor);
        }

        private void NavigateTo(int depth)
        {
            var context = Context.Instance;
            if (depth < 0 || depth >= context.Layers.Count)
            {
                return;
            }

            context.RemoveLayer(depth, context.Layers.Count - depth);
            _graphGui.RefreshNodes();
            RefreshContext(true);
        }

        private void DrawParameters() => _paramLayer.OnGUI(LocalRect(_parameters));

        private void DrawDetails()
        {
            var panel = Inset(_details);
            using var area = new GUILayout.AreaScope(panel);
            if (_detailEditor is FsmTransitionInspector transition)
            {
                GUILayout.Space(8);
                DrawDetailHeading("过渡详情");
                _detailScroll = transition.DrawDetails(panel.width, _detailScroll);
                return;
            }

            using var scroll = new EditorGUILayout.ScrollViewScope(_detailScroll);
            _detailScroll = scroll.scrollPosition;
            GUILayout.Space(8);
            if (_selectionCount > 1)
            {
                EditorGUILayout.HelpBox($"已选择 {_selectionCount} 个状态。单选时可编辑详情。", MessageType.Info);
                return;
            }

            if (_detailEditor == null)
            {
                EditorGUILayout.HelpBox("选择画布中的状态或过渡查看详情。", MessageType.Info);
                return;
            }

            if (_detailEditor is FsmStateInspector state)
            {
                DrawDetailHeading("状态详情");
                state.DrawDetails();
            }
        }

        private void DrawDetailHeading(string title)
        {
            var heading = EditorGUILayout.GetControlRect(false);
            float actionWidth = Mathf.Min(72, heading.width * 0.5f);
            var action = new Rect(heading.xMax - actionWidth, heading.y, actionWidth, heading.height);
            heading.xMax = Mathf.Max(heading.xMin, action.xMin - 6f);
            GUI.Label(heading, title, EditorStyles.boldLabel);
            if (GUI.Button(action, new GUIContent("Inspector", "在 Inspector 中查看"), EditorStyles.miniButton))
            {
                OpenInInspector();
            }
            GUILayout.Space(4);
        }

        private static Rect Inset(VisualElement element)
        {
            var bounds = LocalRect(element);
            bounds.x = Padding;
            bounds.width = Mathf.Max(0, bounds.width - Padding * 2);
            return bounds;
        }

        private void OpenInInspector()
        {
            CommitStateNameEdit();
            // 每次选择使用新代理，锁定的 Inspector 仍持有原代理。Unity 在解除引用后可回收它。
            const HideFlags Flags = HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild;
            ScriptableObject inspection;
            if (_controller && _selectedState != null && _controller.states.Contains(_selectedState))
            {
                var target = CreateInstance<FsmStateInspectorHelper>();
                target.hideFlags = Flags;
                target.name = StateMachineEditorTools.GetStateLabel(_selectedState);
                target.controller = _controller;
                target.node = _selectedState;
                inspection = target;
            }
            else if (_controller && _selectedTransition != null && _controller.transitions.Contains(_selectedTransition))
            {
                var target = CreateInstance<FsmTransitionInspectorHelper>();
                target.hideFlags = Flags;
                target.name = $"{_selectedTransition.fromStateName} → {_selectedTransition.toStateName}";
                target.controller = _controller;
                target.transition = _selectedTransition;
                inspection = target;
            }
            else
            {
                return;
            }

            _inspectorSelection = inspection;
            Selection.activeObject = inspection;
            EditorApplication.ExecuteMenuItem("Window/General/Inspector");
        }

        private void DrawDiagnosticBar()
        {
            EnsureStyles();
            var row = ControlRow(_diagnosticBar, ControlHeight, 4);
            const float ButtonWidth = 55;
            var action = new Rect(row.xMax - ButtonWidth, row.y, ButtonWidth, row.height);
            var text = new Rect(row.x, row.y, Mathf.Max(0, action.x - row.x - 6), row.height);
            string message = _validationError ?? string.Empty;
            int newline = message.IndexOf('\n');
            string first = newline < 0 ? message : message.Substring(0, newline);
            var icon = EditorGUIUtility.IconContent("console.erroricon.sml").image;
            GUI.Label(text, new GUIContent(first, icon, message), _clippedLabel);
            if (GUI.Button(action, _showDiagnostics ? "收起" : "展开"))
            {
                _showDiagnostics = !_showDiagnostics;
                SetVisible(_diagnosticDetails, _showDiagnostics);
                GUIUtility.ExitGUI();
            }
        }

        private void DrawDiagnosticDetails()
        {
            using var area = new GUILayout.AreaScope(Inset(_diagnosticDetails));
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("配置诊断", EditorStyles.boldLabel);
                if (GUILayout.Button("复制错误", EditorStyles.miniButton, GUILayout.Width(76)))
                {
                    EditorGUIUtility.systemCopyBuffer = _validationError;
                }
            }

            using var scroll = new EditorGUILayout.ScrollViewScope(_diagnosticScroll);
            _diagnosticScroll = scroll.scrollPosition;
            EditorGUILayout.HelpBox(_validationError ?? string.Empty, MessageType.Error);
        }

        private void DrawFooter()
        {
            EnsureStyles();
            GUI.Box(LocalRect(_footer), GUIContent.none, EditorStyles.toolbar);
            float lineHeight = EditorGUIUtility.singleLineHeight;
            var rect = ControlRow(_footer, lineHeight, (FooterHeight - lineHeight) * 0.5f);
            if (!_controller)
            {
                GUI.Label(rect, "未选择状态机配置", _clippedLabel);
                return;
            }

            bool isPlaying = EditorApplication.isPlaying;
            bool isPreview = isPlaying && IsRuntimePreview(_controller);
            if (CanSave(_sourceAsset))
            {
                DrawFooterStatus(ref rect, new GUIContent("未保存", "有未保存的配置修改。"), _clippedLabel);
            }

            if (_validationError != null)
            {
                DrawFooterStatus(ref rect, new GUIContent("配置有错误", _validationError), _footerErrorStyle);
            }

            if (isPlaying && !isPreview)
            {
                DrawFooterStatus(ref rect, new GUIContent("配置只读"), _clippedLabel);
            }

            string mode = !isPlaying ? "编辑模式" : isPreview ? "运行预览" : "运行中";
            int edges = Context.Instance.GetCurrentShowTransitionData()?.Count ?? 0;
            string summary = $"{mode}  ·  {_graphGui.StateNodes.Count} 个节点  ·  {edges} 条过渡";
            var content = new GUIContent(summary, summary);
            if (_clippedLabel.CalcSize(content).x > rect.width)
            {
                content = StateStyles.FitLabel(mode, _clippedLabel, rect.width, summary);
            }

            GUI.Label(rect, content, _clippedLabel);
        }

        private static void DrawFooterStatus(ref Rect remaining, GUIContent content, GUIStyle style)
        {
            const float Gap = 12f;
            float width = Mathf.Min(Mathf.Ceil(style.CalcSize(content).x), remaining.width);
            var label = new Rect(remaining.xMax - width, remaining.y, width, remaining.height);
            GUI.Label(label, content, style);
            remaining.xMax = Mathf.Max(remaining.xMin, label.xMin - Gap);
        }

        private void Update()
        {
            if (_graphGui == null)
            {
                return;
            }

            RefreshContext(false);
            double now = EditorApplication.timeSinceStartup;
            if (now >= _nextRepaint)
            {
                _nextRepaint = now + 0.1;
                Repaint();
            }
        }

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
            if (contextChanged)
            {
                // 普通切换先把草稿提交给旧目标。撤销时必须保留 Unity 恢复的数据，不能用输入框内容覆盖它。
                if (isUndo)
                {
                    _paramLayer.CancelNameEdit();
                }
                else
                {
                    CommitNameEdits();
                }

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

            if (force || contextChanged)
            {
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
                _diagnosticScroll = Vector2.zero;
            }

            SetVisible(_diagnosticBar, _validationError != null);
            SetVisible(_diagnosticDetails, _validationError != null && _showDiagnostics);
        }

        private void RefreshDetails(bool isUndo)
        {
            FsmStateNodeData state = null;
            FsmTransitionData transition = null;
            int count = 0;
            if (_controller)
            {
                foreach (var item in _graphGui.selection)
                {
                    if (item is FsmNodeView node && _graphGui.GetNode(node.Data.name) == node &&
                        _controller.states.Contains(node.Data))
                    {
                        count++;
                        state = node.Data;
                    }
                }

                if (count != 1)
                {
                    state = null;
                }

                var edge = _graphGui.Transition.Selection;
                if (count == 0 && edge != null && Context.Instance.GetCurrentShowTransitionData()?.Contains(edge) == true)
                {
                    transition = edge;
                }
            }

            if (count == _selectionCount && state == _selectedState && transition == _selectedTransition)
            {
                return;
            }

            if (!isUndo)
            {
                CommitStateNameEdit();
            }

            ClearDetails();
            _selectionCount = count;
            _selectedState = state;
            _selectedTransition = transition;
            if (state != null)
            {
                _stateTarget = CreateInstance<FsmStateInspectorHelper>();
                _stateTarget.hideFlags = HideFlags.HideAndDontSave;
                _stateTarget.controller = _controller;
                _stateTarget.node = state;
                _stateTarget.grap = _graphGui;
                UnityEditor.Editor.CreateCachedEditor(_stateTarget, null, ref _detailEditor);
            }
            else if (transition != null)
            {
                _transitionTarget = CreateInstance<FsmTransitionInspectorHelper>();
                _transitionTarget.hideFlags = HideFlags.HideAndDontSave;
                _transitionTarget.controller = _controller;
                _transitionTarget.transition = transition;
                UnityEditor.Editor.CreateCachedEditor(_transitionTarget, null, ref _detailEditor);
            }

            if (!isUndo && _isWide && (count > 0 || transition != null))
            {
                _sidebarPage = Page.Details;
                ApplyLayout();
            }

            Repaint();
        }

        private void ClearDetails()
        {
            if (_detailEditor)
            {
                if (_detailEditor is FsmStateInspector state)
                {
                    state.CancelNameEdit();
                }

                _details?.Blur();
                DestroyImmediate(_detailEditor);
            }

            if (_stateTarget)
            {
                DestroyImmediate(_stateTarget);
            }

            if (_transitionTarget)
            {
                DestroyImmediate(_transitionTarget);
            }

            _detailEditor = null;
            _stateTarget = null;
            _transitionTarget = null;
            _selectedState = null;
            _selectedTransition = null;
            _selectionCount = 0;
            _detailScroll = Vector2.zero;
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

        private void OnLostFocus() => CommitNameEdits();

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
            rootVisualElement.UnregisterCallback<GeometryChangedEvent>(HandleWindowGeometry);
            rootVisualElement.UnregisterCallback<PointerDownEvent>(BeginResize, TrickleDown.TrickleDown);
            rootVisualElement.UnregisterCallback<MouseDownEvent>(HandleResizeMouseDown, TrickleDown.TrickleDown);
            CancelResize();
            CommitNameEdits();
            ClearInspectorSelection();
            ClearDetails();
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
