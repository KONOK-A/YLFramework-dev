using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>当前配置父层的节点图视图，协调选择、拖动、连线预览及工厂作者操作，不执行状态逻辑。</summary>
    public class FsmStateGraphView : GraphView
    {
        private const float TransitionClickTolerance = 4f;

        /// <summary>当前显示层按节点名称建立的视图索引，不包含其他浏览层的节点。</summary>
        public Dictionary<string, FsmNodeView> StateNodes = new Dictionary<string, FsmNodeView>();

        internal FsmTransitionBackground Transition = null;


        /// <summary>是否正在从来源节点预览新连线，尚未写入过渡数据。</summary>
        public bool IsMakingTransition = false;

        /// <summary>当前预览连线的来源节点。</summary>
        public FsmNodeView MakeTransitionFrom = null;

        /// <summary>最近一次鼠标移动命中的节点，用于连线预览和边命中选择。</summary>
        public FsmNodeView HoverNode = null;

        private RuntimeFsmController _controller = null;
        private string _layerParent;
        private bool _hasChangedViewTransform;
        private bool _frameWhenReady;
        private bool _fitOnResize;
        private bool _compactNodes;
        private bool _pendingLayout;
        private Vector2 _beforeResize;
        private readonly Dictionary<FsmNodeView, (Rect Data, Vector2 Position)> _dragOrigins = new();
        private FsmNodeView _transitionClickTarget;
        private FsmTransitionData _pressedEdge;
        private FsmStateNodeData _returnNode;
        private FsmNodeView _runningNode;
        private Vector2 _transitionClickPosition;
        private Rect _transitionClickNodeRect;

        private bool IsCanvasInteractive => panel != null && visible && enabledInHierarchy &&
            resolvedStyle.display != DisplayStyle.None && (Window == null || Window.IsCanvasVisible);

        /// <summary>拥有此视图的窗口，独立使用图时为空。</summary>
        public FsmEditorWindow Window
        {
            get; set;
        }


        /// <summary>建立网格及过渡背景，注册删除和鼠标输入，并安装平移、拖动、框选和缩放操纵器。</summary>
        public FsmStateGraphView()
        {
            // GraphView 在整个面板上监听取景快捷键，此画布只在自己持有焦点时处理。
            isReframable = false;

            styleSheets.Add(AssetDatabase.LoadAssetAtPath<StyleSheet>(FrameworkPackagePaths.AssetPath(
                typeof(FsmStateGraphView).Assembly, "Editor/Systems/StateMachine/Styles/FSMGraph.uss")));
            RegisterCallback<AttachToPanelEvent>(UseHostTheme);
            var background = new GridBackground();
            background.AddToClassList("yl-fsm-grid");
            background.StretchToParentSize();
            Insert(0, background);

            Transition = new FsmTransitionBackground();
            Transition.pickingMode = PickingMode.Ignore;
            Transition.StretchToParentSize();
            Insert(1, Transition);
            Add(Transition.Ports);

            deleteSelection = (operationName, askUser) => DeleteSelectedElements();
            RegisterCallback<KeyDownEvent>(KeyDownControl, TrickleDown.TrickleDown);
            RegisterCallback<MouseDownEvent>(MouseDownControl, TrickleDown.TrickleDown);
            RegisterCallback<MouseMoveEvent>(MouseMoveControl, TrickleDown.TrickleDown);
            RegisterCallback<MouseUpEvent>(MouseUpControl, TrickleDown.TrickleDown);
            RegisterCallback<MouseCaptureOutEvent>(_ =>
            {
                _dragOrigins.Clear();
                CancelClick();
                if (_pendingLayout)
                {
                    UpdateCardSizes();
                }
            });
            RegisterCallback<WheelEvent>(_ => CancelClick(), TrickleDown.TrickleDown);
            RegisterCallback<MouseEnterEvent>(evt => UpdateHoverState(evt.mousePosition));
            RegisterCallback<MouseLeaveEvent>(_ =>
            {
                CancelClick();
                ClearPointerFeedback();
            });
            RegisterCallback<GeometryChangedEvent>(evt =>
            {
                ClearPointerFeedback();
                if (_frameWhenReady)
                {
                    // 初次布局时宿主可能刚切入宽版，等侧栏占位生效后再取景。
                    schedule.Execute(TryFrameInitialView);
                }
                else if (IsCanvasInteractive && _beforeResize == Vector2.zero &&
                    evt.oldRect.width > 0 && evt.oldRect.height > 0 && evt.oldRect.size != evt.newRect.size)
                {
                    // 跨宽窄断点时会先按旧侧栏占位布局，等最终宽度确定后只校正一次。
                    _beforeResize = evt.oldRect.size;
                    schedule.Execute(PreserveViewOnResize);
                }
            });
            RegisterCallback<TooltipEvent>(evt => Transition.DescribeEdge(evt), TrickleDown.TrickleDown);
            RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                _dragOrigins.Clear();
                StopMakeTransition(null);
                ClearPointerFeedback();
            });
            viewTransformChanged += OnViewTransformChanged;

            this.AddManipulator(new ContentDragger());
            this.AddManipulator(new SelectionDragger());
            this.AddManipulator(new RectangleSelector());
            ContentZoomer zoomer = new ContentZoomer();
            zoomer.minScale = 0.1f;
            zoomer.maxScale = 3;

            this.AddManipulator(zoomer);

            RefreshView();
        }

        private void UseHostTheme(AttachToPanelEvent evt)
        {
            // 窗口内的图继承外层主题，独立嵌入时只为画布本身加载样式。
            for (var ancestor = parent; ancestor != null; ancestor = ancestor.parent)
            {
                if (ancestor.ClassListContains("yl-shell"))
                {
                    return;
                }
            }
            YLEditorTheme.Apply(this);
        }

        /// <summary>切换配置时恢复其视口平移及缩放，随后重建当前父层节点。</summary>
        private void RefreshView()
        {
            SaveScaleAndPosition();
            Transition.OnTransitionSelection(null);
            RestoreViewportFromCurrentConfiguration();
            _controller = Context.Instance.RuntimeFsmController;
            RefreshNodes();
        }

        internal void RestoreViewportFromCurrentConfiguration()
        {
            _hasChangedViewTransform = false;
            _frameWhenReady = false;
            _fitOnResize = false;
            ClearPointerFeedback();
            RuntimeFsmController controller = Context.Instance.RuntimeFsmController;
            if (!controller)
            {
                return;
            }

            var view = Context.Instance.GetView(controller);
            if (view.HasViewport)
            {
                UpdateViewTransform(view.Position, view.Scale);
                return;
            }

            // 隐藏的画布可能尚无尺寸。用户先调整过视口就不再执行这次取景。
            _frameWhenReady = true;
            schedule.Execute(TryFrameInitialView);
        }

        // 缩窗时保留画布中心。若原本能看见选中卡片，按两侧剩余空间的比例定位它，
        // 这样缩到窄窗仍能操作，展开后也能回到原位置，不重设用户缩放或改写节点坐标。
        private void PreserveViewOnResize()
        {
            var before = _beforeResize;
            _beforeResize = Vector2.zero;
            var after = contentRect.size;
            if (!IsCanvasInteractive || before == after || after.x <= 0 || after.y <= 0 || StateNodes.Count == 0)
            {
                return;
            }

            if (_fitOnResize)
            {
                FitLayer();
                return;
            }

            float zoom = scale;
            var offset = (Vector2)contentViewContainer.resolvedStyle.translate;
            var pivot = Vector2.one * .5f;
            if (selection.Count == 1 && selection[0] is FsmNodeView node)
            {
                var card = node.DisplayRect;
                Vector2 start = offset + card.position * zoom;
                Vector2 space = before - card.size * zoom;
                if (space.x > 0 && start.x >= 0 && start.x <= space.x)
                {
                    pivot.x = start.x / space.x;
                }
                if (space.y > 0 && start.y >= 0 && start.y <= space.y)
                {
                    pivot.y = start.y / space.y;
                }
            }

            UpdateViewTransform(offset + Vector2.Scale(after - before, pivot), new Vector3(zoom, zoom, 1));
        }

        private void TryFrameInitialView()
        {
            if (_frameWhenReady && _controller && _controller == Context.Instance.RuntimeFsmController)
            {
                FitLayer();
            }
        }

        internal EventPropagation FitLayer()
        {
            const float Margin = 28f;
            var viewport = contentRect;
            if (!IsCanvasInteractive || !(viewport.width > Margin * 2) || !(viewport.height > Margin * 2))
            {
                return EventPropagation.Continue;
            }
            _frameWhenReady = false;
            if (StateNodes.Count == 0)
            {
                return EventPropagation.Continue;
            }

            // 布局前也能用本层的实际卡片外形取景，不读取旧资产中的宽高。
            var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            var max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
            foreach (var node in StateNodes.Values)
            {
                var rect = node.DisplayRect;
                min = Vector2.Min(min, rect.min);
                max = Vector2.Max(max, rect.max);
            }
            var available = viewport.size - Vector2.one * (Margin * 2);
            // 小图自动取景保留正常字号。手动缩放仍可放大到三倍。
            float Fit(Vector2 size) => Mathf.Clamp(Mathf.Min(available.x / size.x, available.y / size.y), .1f, 1.2f);

            Transition.IncludeOuterEdges(Fit(max - min), ref min, ref max);
            float zoom = Fit(max - min);
            UpdateViewTransform(viewport.center - (max + min) * (.5f * zoom), new Vector3(zoom, zoom, 1));
            _fitOnResize = true;
            return EventPropagation.Stop;
        }

        /// <summary>视口变化只保存在窗口会话，不修改图资产。</summary>
        private void SaveScaleAndPosition()
        {
            if (!_hasChangedViewTransform || (Window != null && !Window.IsCanvasVisible))
            {
                return;
            }

            _hasChangedViewTransform = false;
            if (!_controller)
            {
                return;
            }

            var view = Context.Instance.GetView(_controller);
#if UNITY_6000_2_OR_NEWER
            view.Scale = contentViewContainer.resolvedStyle.scale.value;
            view.Position = contentViewContainer.resolvedStyle.translate;
#else
            view.Scale = viewTransform.scale;
            view.Position = viewTransform.position;
#endif
            view.HasViewport = true;
        }

        private void OnViewTransformChanged(GraphView _)
        {
            _fitOnResize = false;
            if (Window == null || Window.IsCanvasVisible)
            {
                _frameWhenReady = false;
                _hasChangedViewTransform = _controller;
            }

            // GraphView 已写入内联变换，布局前的 resolvedStyle 仍可能是上一档缩放。
            // 阈值留回差，平移和同一级别缩放都不遍历节点。
            var zoom = contentViewContainer.style.scale.value;
            bool compact = zoom.value.x < (_compactNodes ? .50f : .45f);
            if (_compactNodes != compact)
            {
                _compactNodes = compact;
                this.Q<GridBackground>().EnableInClassList("yl-fsm-overview", compact);
                foreach (var node in StateNodes.Values)
                {
                    node.SetCompact(compact);
                }
            }

            Transition.RefreshPointerAfterLayout();
        }

        /// <summary>由宿主窗口转发编辑器更新，响应当前配置变化并保存视口状态。</summary>
        public void Update()
        {
            if (_controller != Context.Instance.RuntimeFsmController)
            {
                RefreshView();
            }
            else if (_layerParent != Context.Instance.LayerParent)
            {
                RefreshNodes();
            }

            if (Transition.Selection != null && !IsTransitionVisible(Transition.Selection))
            {
                Transition.OnTransitionSelection(null);
            }
            if (Transition.Hovered != null && !IsTransitionVisible(Transition.Hovered))
            {
                ClearPointerFeedback();
            }

            SaveScaleAndPosition();
            RefreshRunningNode();
        }

        // 只查一次当前层，运行状态变化时才更新旧、新两个节点。
        private void RefreshRunningNode()
        {
            FsmNodeView current = null;
            if (Application.isPlaying && _controller)
            {
                var host = Context.Instance.FsmController;
                if (host && host.isActiveAndEnabled && host.RuntimeFsmController != null)
                {
                    int index = host.RuntimeFsmController.IndexOf(_controller);
                    current = GetNode(host.GetCurrentStateInfo(index, _layerParent)?.Data.name);
                }
            }
            if (current != _runningNode)
            {
                _runningNode?.SetRunning(false);
                _runningNode = current;
                current?.SetRunning(true);
            }
        }

        /// <summary>移除旧视图后按当前浏览父层重建节点，并消费偏好设置中的一次性选择恢复标记。</summary>
        public void RefreshNodes()
        {
            StopMakeTransition(null);
            ClearPointerFeedback();

            string layerParent = Context.Instance.LayerParent;
            if (_layerParent != layerParent || _controller != Context.Instance.RuntimeFsmController)
            {
                Transition.OnTransitionSelection(null);
            }
            _layerParent = layerParent;

            foreach (var item in StateNodes.Values)
            {
                if (item.selected)
                {
                    RemoveFromSelection(item);
                }
                RemoveElement(item);
            }

            StateNodes.Clear();
            _runningNode = null;

            var states = Context.Instance.GetCurrentShowStateNodeData();

            if (states == null || states.Count == 0)
            {
                Transition.OnTransitionSelection(null);
                return;
            }

            foreach (var state in states)
            {
                if (state == null || string.IsNullOrEmpty(state.name) || StateNodes.ContainsKey(state.name))
                {
                    continue;
                }

                var node = AddNode(state);
                if (GetPrefsSelection(state.name))
                {
                    AddToSelection(node);
                }
            }

            if (Transition.Selection != null && !IsTransitionVisible(Transition.Selection))
            {
                Transition.OnTransitionSelection(null);
            }
            RefreshRunningNode();
            UpdateCardSizes();
        }

        /// <summary>撤销或重做后同步本层的节点与过渡选择，并维持仍有效的画布焦点。</summary>
        internal void RefreshNodesAfterUndo()
        {
            var context = Context.Instance;
            if (_controller != context.RuntimeFsmController)
            {
                RefreshView();
                return;
            }

            if (_layerParent != context.LayerParent)
            {
                RefreshNodes();
                return;
            }

            StopMakeTransition(null);
            ClearPointerFeedback();

            bool hadCanvasFocus = HasCanvasFocus();
            var previousNodes = new Dictionary<string, FsmNodeView>(StateNodes);
            var previousNodesByData = previousNodes.Values.ToDictionary(node => node.Data);
            IEnumerable<FsmStateNodeData> states = context.GetCurrentShowStateNodeData() ??
                Enumerable.Empty<FsmStateNodeData>();
            var currentData = new HashSet<FsmStateNodeData>(states);
            StateNodes.Clear();

            // Undo 可能重建序列化节点数据。复用仍在本层的视图可保留多选与焦点，且不产生选择 Undo。
            foreach (var state in states)
            {
                if (state == null || string.IsNullOrEmpty(state.name) || StateNodes.ContainsKey(state.name))
                {
                    continue;
                }

                if (previousNodesByData.TryGetValue(state, out var node) ||
                    (previousNodes.TryGetValue(state.name, out node) && !currentData.Contains(node.Data)))
                {
                    node.RefreshFromData(state);
                    StateNodes.Add(state.name, node);
                }
                else
                {
                    AddNode(state);
                }
            }

            foreach (var node in previousNodes.Values)
            {
                if (GetNode(node.Data.name) == node)
                {
                    continue;
                }

                // 已挂接的视图在脱离时由 GraphView 清除选择；兼顾尚未挂接面板的独立图。
                RemoveElement(node);
                if (node.selected)
                {
                    RemoveFromSelection(node);
                }
            }

            var edge = Transition.Selection;
            if (edge != null && !IsTransitionVisible(edge))
            {
                var currentEdge = context.GetCurrentShowTransitionData()?.Find(transition => transition != null &&
                    transition.fromStateName == edge.fromStateName && transition.toStateName == edge.toStateName);
                Transition.OnTransitionSelection(currentEdge != null && IsTransitionVisible(currentEdge)
                    ? currentEdge
                    : null);
            }

            if (hadCanvasFocus && IsCanvasInteractive && panel.focusController.focusedElement == null)
            {
                Focus();
            }

            RefreshRunningNode();
            UpdateCardSizes();
        }

        // SelectionDragger 的 Esc 只还原视图左上角。拖回起点时也要保留旧图的非网格位置和原尺寸。
        internal Rect ResolveMove(FsmNodeView node, Rect requested)
        {
            if (panel?.GetCapturingElement(PointerId.mousePointerId) == this)
            {
                if (!_dragOrigins.TryGetValue(node, out var origin))
                {
                    // 非整数 DPI 下，GraphView 回传的布局位置已对齐像素，可能不同于资产坐标。
                    origin = (node.Data.rect, node.GetPosition().position);
                    _dragOrigins.Add(node, origin);
                }
                if (requested.position == origin.Position)
                {
                    return origin.Data;
                }
            }
            return FsmNodeView.SnapToGrid(requested);
        }

        // 移动时保持手下的节点尺寸稳定，释放捕获后再统一检查同层卡片。
        internal void OnNodeMoved()
        {
            _fitOnResize = false;
            _pendingLayout = true;
            if (panel?.GetCapturingElement(PointerId.mousePointerId) == null)
            {
                UpdateCardSizes();
            }
        }

        private void UpdateCardSizes()
        {
            _pendingLayout = false;
            foreach (var node in StateNodes.Values)
            {
                var bounds = node.FullRect;
                bool crowded = false;
                if (!node.Data.isBuiltInState)
                {
                    foreach (var other in StateNodes.Values)
                    {
                        if (node != other && bounds.Overlaps(other.FullRect))
                        {
                            crowded = true;
                            break;
                        }
                    }
                }
                node.SetCrowded(crowded);
            }
            Transition.MarkDirtyRepaint();
        }

        private FsmNodeView AddNode(FsmStateNodeData data)
        {
            var node = new FsmNodeView(data, this);
            node.PlaceFromData();
            AddElement(node);
            node.SetCompact(_compactNodes);
            StateNodes.Add(data.name, node);
            return node;
        }

        internal void EnterLayer(FsmNodeView parent, FsmStateNodeData child = null)
        {
            if (IsMakingTransition || !IsCurrentNode(parent) || !parent.Data.isSubStateMachine ||
                (child != null && (child.Parent != parent.Data.name || !_controller.states.Contains(child))))
            {
                return;
            }

            Context.Instance.AddLayer(parent.Data.name);
            RefreshNodes();
            if (child != null && GetNode(child.name) is { } target && target.Data == child)
            {
                SelectAndReveal(target);
            }
        }

        internal void ReturnToLayer(int depth)
        {
            var context = Context.Instance;
            var layers = context.Layers;
            if (depth < 0 || depth >= layers.Count)
            {
                return;
            }
            string parentName = layers[depth];
            context.RemoveLayer(depth, layers.Count - depth);
            RefreshNodes();
            if (GetNode(parentName) is { } parent)
            {
                RevealAfterLayout(parent, requireSelected: false);
            }
        }

        internal void SelectAndReveal(FsmNodeView node)
        {
            ClearSelection();
            AddToSelection(node);
            RevealAfterLayout(node, requireSelected: true);
        }

        private void RevealAfterLayout(FsmNodeView node, bool requireSelected)
        {
            schedule.Execute(() =>
            {
                if (!IsCanvasInteractive || node.panel == null || !_controller || !IsCurrentNode(node) ||
                    (requireSelected && !node.selected))
                {
                    return;
                }
                // 刚进层时节点可能还没有布局。按卡片逻辑中心定位，保留用户缩放。
                float zoom = scale;
                var center = node.DisplayRect.center * zoom;
                if (!contentRect.Contains(center + (Vector2)contentViewContainer.resolvedStyle.translate))
                {
                    UpdateViewTransform(contentRect.center - center, new Vector3(zoom, zoom, 1));
                }
            });
        }

        internal bool IsTransitionVisible(FsmTransitionData edge)
        {
            return _controller && _controller.transitions.Contains(edge) &&
                GetNode(edge.fromStateName) != null && GetNode(edge.toStateName) != null &&
                Context.Instance.GetCurrentShowTransitionData()?.Contains(edge) == true;
        }

        /// <summary>节点选择会结束过渡选择，涵盖框选和键盘导航。</summary>
        /// <param name="selectable">交给基类选中的图元素。若为状态节点，先取消已选过渡。</param>
        public override void AddToSelection(ISelectable selectable)
        {
            if (selectable is FsmNodeView)
            {
                Transition.OnTransitionSelection(null);
            }
            base.AddToSelection(selectable);
        }

        /// <summary>仅更新图索引的名称键；节点数据与关联引用须先由节点工厂完成改名。</summary>
        /// <param name="oldName">图中既有名称。</param>
        /// <param name="newName">图中尚未占用的新名称。</param>
        /// <remarks>旧名称不存在或新名称已占用时保持索引不变。</remarks>
        /// <exception cref="System.ArgumentNullException">查询索引时使用了 null 名称。</exception>
        public void RenameState(string oldName, string newName)
        {
            if (StateNodes.ContainsKey(newName))
            {
                return;
            }

            if (!StateNodes.ContainsKey(oldName))
            {
                return;
            }

            StateNodes.Add(newName, StateNodes[oldName]);
            StateNodes.Remove(oldName);
            StateNodes[newName].RefreshLabel();
        }


        /// <summary>按名称查询当前显示层中的节点视图。</summary>
        /// <param name="name">节点名称。</param>
        /// <returns>对应视图；名称为空或未显示时为 null。</returns>
        public FsmNodeView GetNode(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }

            if (StateNodes.ContainsKey(name))
            {
                return StateNodes[name];
            }

            return null;
        }


        private bool HasCanvasFocus()
        {
            return IsCanvasInteractive && panel.focusController.focusedElement is VisualElement focused &&
                (focused == this || Contains(focused));
        }

        private static bool HasInteractionModifier(EventModifiers modifiers)
        {
            return (modifiers & (EventModifiers.Shift | EventModifiers.Control |
                EventModifiers.Alt | EventModifiers.Command)) != 0;
        }

        /// <summary>仅由持有焦点的画布处理预览取消、删除与取景。</summary>
        private void KeyDownControl(KeyDownEvent evt)
        {
            bool hasModifier = HasInteractionModifier(evt.modifiers);
            if (hasModifier)
            {
                CancelClick();
            }

            if (!HasCanvasFocus() || hasModifier || evt.target is TextElement || evt.target is TextField ||
                (evt.target as VisualElement)?.GetFirstAncestorOfType<TextField>() != null ||
                EditorGUIUtility.editingTextField)
            {
                return;
            }

            if (evt.keyCode == KeyCode.Escape && IsMakingTransition)
            {
                StopMakeTransition(null);
            }
            else
            {
                if (panel.GetCapturingElement(PointerId.mousePointerId) != null)
                {
                    return;
                }

                if (evt.keyCode == KeyCode.Escape && Transition.Selection != null)
                {
                    ReturnFromTransition();
                }
                else if (evt.keyCode == KeyCode.Delete)
                {
                    DeleteSelectedElements();
                }
                else
                {
                    EventPropagation propagation = evt.character switch
                    {
                        'a' => FitLayer(),
                        'o' => FrameOrigin(),
                        '[' when StateNodes.Count > 0 => FramePrev(),
                        ']' when StateNodes.Count > 0 => FrameNext(),
                        _ => EventPropagation.Continue
                    };
                    if (propagation != EventPropagation.Stop)
                    {
                        return;
                    }
                }
            }

            evt.StopImmediatePropagation();
            evt.imguiEvent?.Use();
        }

        /// <summary>非运行期删除选中普通节点和有效边，以一个 Undo 组合并工厂操作，再重建图。</summary>
        internal void DeleteSelectedElements()
        {
            var controller = Context.Instance.RuntimeFsmController;
            if (!controller || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }

            var states = StateNodes.Values.Where(node => node.selected && !node.Data.IsAnyState && !node.Data.IsEntryState && !node.Data.IsUpState)
                .Select(node => node.Data).Where(controller.states.Contains).ToList();
            var edge = Transition.Selection;
            bool deleteEdge = edge != null && controller == _controller && IsTransitionVisible(edge);
            if (states.Count == 0 && !deleteEdge)
            {
                return;
            }

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("删除状态机中的选中项");
            ClearSelection();
            Transition.OnTransitionSelection(null);
            if (IsMakingTransition)
            {
                StopMakeTransition(null);
            }

            if (deleteEdge)
            {
                FsmTransitionFactory.DeleteTransition(controller, edge);
            }

            foreach (var state in states)
            {
                if (controller.states.Contains(state))
                {
                    FsmStateNodeFactory.DeleteState(controller, state);
                }
            }

            Undo.CollapseUndoOperations(undoGroup);
            RefreshNodes();
        }

        internal void SelectTransition(FsmTransitionData edge)
        {
            if (edge == null || !IsTransitionVisible(edge))
            {
                return;
            }

            if (selection.Count > 0)
            {
                _returnNode = selection.Count == 1 && selection[0] is FsmNodeView node ? node.Data : null;
            }
            else if (Transition.Selection == null)
            {
                _returnNode = null;
            }

            ClearSelection();
            Transition.OnTransitionSelection(edge);
            if (IsCanvasInteractive)
            {
                Focus();
            }
        }

        internal void ReturnFromTransition()
        {
            var previous = _returnNode;
            _returnNode = null;
            Transition.OnTransitionSelection(null);
            if (previous != null && GetNode(previous.name) is { } node && node.Data == previous)
            {
                AddToSelection(node);
            }
        }

        private void CancelClick()
        {
            _pressedEdge = null;
            _transitionClickTarget = null;
        }

        /// <summary>从按下位置重新命中过渡，保留节点本身的选择和连接操作。</summary>
        private void MouseDownControl(MouseDownEvent evt)
        {
            CancelClick();
            if (evt.button != 0 || evt.altKey)
            {
                return;
            }

            UpdateHoverState(evt.mousePosition);
            if (HoverNode != null)
            {
                if (IsMakingTransition && evt.pressedButtons == 1 && evt.clickCount == 1 &&
                    !HasInteractionModifier(evt.modifiers))
                {
                    _transitionClickTarget = HoverNode;
                    _transitionClickPosition = evt.mousePosition;
                    _transitionClickNodeRect = HoverNode.Data.rect;
                }

                Transition.OnTransitionSelection(null);
                return;
            }

            if (!IsMakingTransition && Transition.Hovered is { } edge && !HasInteractionModifier(evt.modifiers))
            {
                // 先保留原选区。只有同一条边上的单击释放才交给选择入口。
                _pressedEdge = edge;
                _transitionClickPosition = evt.mousePosition;
                evt.StopImmediatePropagation();
                return;
            }
            if (!HasInteractionModifier(evt.modifiers))
            {
                Transition.OnTransitionSelection(null);
                StopMakeTransition(null);
            }
        }

        private void MouseMoveControl(MouseMoveEvent evt)
        {
            if (_transitionClickTarget != null || _pressedEdge != null)
            {
                if (evt.pressedButtons != 1 || HasInteractionModifier(evt.modifiers) ||
                    ExceedsTransitionClickTolerance(evt.mousePosition))
                {
                    CancelClick();
                }
                else
                {
                    // SelectionDragger 在第一次移动时就会吸附节点。容差内先保留点击，释放时由它正常结束捕获。
                    evt.StopImmediatePropagation();
                }
            }

            UpdateHoverState(evt.mousePosition);
        }

        private void MouseUpControl(MouseUpEvent evt)
        {
            var target = _transitionClickTarget;
            var edge = _pressedEdge;
            CancelClick();
            if (edge != null)
            {
                if (evt.button == 0 && evt.pressedButtons == 0 && !HasInteractionModifier(evt.modifiers) &&
                    !ExceedsTransitionClickTolerance(evt.mousePosition) &&
                    Transition.HitVisibleTransition(evt.mousePosition) == edge)
                {
                    SelectTransition(edge);
                }
                evt.StopImmediatePropagation();
                return;
            }
            if (target != null && IsMakingTransition && evt.button == 0 && evt.pressedButtons == 0 &&
                !HasInteractionModifier(evt.modifiers) && !ExceedsTransitionClickTolerance(evt.mousePosition) &&
                target.Data.rect == _transitionClickNodeRect && IsTransitionTargetAtRelease(target, evt.mousePosition))
            {
                StopMakeTransition(target);
            }
        }

        private bool IsTransitionTargetAtRelease(FsmNodeView target, Vector2 panelPosition)
        {
            var hit = FindNodeAt(panelPosition);
            if (hit != null)
            {
                return hit == target;
            }

            // SelectionDragger 持有鼠标时，Unity 可能暂时只命中画布。
            return IsCanvasInteractive && target.panel == panel &&
                panel.GetCapturingElement(PointerId.mousePointerId) == this &&
                ContainsPoint(this.WorldToLocal(panelPosition)) && target.ContainsPoint(target.WorldToLocal(panelPosition));
        }

        private bool ExceedsTransitionClickTolerance(Vector2 panelPosition)
        {
            return (panelPosition - _transitionClickPosition).sqrMagnitude >
                TransitionClickTolerance * TransitionClickTolerance;
        }


        /// <summary>替换默认图菜单，空白处提供新建入口，节点处委托节点菜单；新建项在运行期禁用。</summary>
        /// <param name="evt">上下文菜单构建事件。</param>
        public override void BuildContextualMenu(ContextualMenuPopulateEvent evt)
        {

            var target = evt.target as VisualElement;
            FsmNodeView node = target as FsmNodeView ?? target?.GetFirstAncestorOfType<FsmNodeView>();

            if (node != null)
            {
                Transition.OnTransitionSelection(null);
            }

            int count = evt.menu.MenuItems().Count;
            for (int i = 0; i < count; i++)
            {
                evt.menu.RemoveItemAt(0);
            }

            RuntimeFsmController controller = Context.Instance.RuntimeFsmController;

            bool disable = controller == null || EditorApplication.isPlayingOrWillChangePlaymode;

            DropdownMenuAction.Status status = disable ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal;

            if (node == null)
            {


                evt.menu.AppendAction("创建状态", CreateState, (d) => status, evt.mousePosition);
                evt.menu.AppendAction("创建子状态机", CreateSubStateMachine, (d) => status, evt.mousePosition);
            }
            else
            {
                node.ShowMenu(evt);
            }


        }


        /// <summary>将菜单携带的鼠标位置转换到内容坐标，创建普通状态节点。</summary>
        /// <param name="action">菜单动作，userData 需携带面板坐标系下的 Vector2 鼠标位置。</param>
        public void CreateState(DropdownMenuAction action)
        {
            Vector2 mousePosition = (Vector2)(action.userData);
            Vector2 position = contentViewContainer.WorldToLocal(mousePosition);
            CreateState(isSubStateMachine: false, position);
        }

        /// <summary>将菜单鼠标位置转换到内容坐标，创建子状态机容器及内部导航节点。</summary>
        /// <param name="action">菜单动作，userData 需携带面板坐标系下的 Vector2 鼠标位置。</param>
        public void CreateSubStateMachine(DropdownMenuAction action)
        {
            Vector2 mousePosition = (Vector2)(action.userData);
            Vector2 position = contentViewContainer.WorldToLocal(mousePosition);
            CreateState(isSubStateMachine: true, position);
        }

        internal void CreateAtViewCenter(bool isSubStateMachine)
        {
            if ((Window != null && !Window.IsCanvasVisible) || !(contentRect.width > 0) || !(contentRect.height > 0))
            {
                return;
            }

            Vector2 center = this.ChangeCoordinatesTo(contentViewContainer, contentRect.center);
            CreateState(isSubStateMachine, center, findFreePosition: true);
        }


        /// <summary>复制当前浏览祖先链创建节点，按当前层已有节点判断默认状态，并为新容器补齐内置节点。</summary>
        private void CreateState(bool isSubStateMachine, Vector2 position, bool findFreePosition = false)
        {
            RuntimeFsmController controller = Context.Instance.RuntimeFsmController;
            if (!controller || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }

            var rect = new Rect(0, 0, FsmConst.StateNodeWith, FsmConst.StateNodeHeight) { center = position };
            rect = FsmNodeView.SnapToGrid(rect);

            List<FsmStateNodeData> states = Context.Instance.GetCurrentShowStateNodeData();
            if (findFreePosition && states != null && states.Count > 0)
            {
                rect = FindFreeNodeRect(rect, states);
            }

            bool isDefaultState = states == null || states.Count == 2;

            if (states != null)
            {
                bool hasOnlyBuiltInStates = true;
                foreach (var item in states)
                {
                    if (!item.isBuiltInState)
                    {
                        hasOnlyBuiltInStates = false;
                        break;
                    }
                }
                if (hasOnlyBuiltInStates)
                {
                    isDefaultState = true;
                }
            }

            var parents = new List<string>();
            parents.AddRange(Context.Instance.Layers);

            var state = FsmStateNodeFactory.CreateStateNode(controller, rect, isDefaultState,
                isSubStateMachine, parents);

            if (isSubStateMachine)
            {
                var entryRect = new Rect(0, 300, FsmConst.StateNodeWith, FsmConst.StateNodeHeight);
                CreateBuiltInNode(controller, state, parents, FsmConst.EntryState, entryRect);
                var anyStateRect = new Rect(0, 100, FsmConst.StateNodeWith, FsmConst.StateNodeHeight);
                CreateBuiltInNode(controller, state, parents, FsmConst.AnyState, anyStateRect);
                var upRect = new Rect(600, 300, FsmConst.StateNodeWith, FsmConst.StateNodeHeight);
                CreateBuiltInNode(controller, state, parents, FsmConst.Up, upRect);
            }

            RefreshNodes();
        }

        internal static Rect FindFreeNodeRect(Rect center, List<FsmStateNodeData> states)
        {
            // 新建时保留原逻辑间隔，纵向也要为两张完整卡片留出空间。
            var clearance = Vector2.Max(center.size, FsmNodeView.NestedSize);
            var occupied = states.Where(state => state != null)
                .Select(state => FsmNodeView.VisualRect(state.rect, clearance)).ToArray();

            for (int radius = 0; ; radius++)
            {
                for (int row = -radius; row <= radius; row++)
                {
                    // 中间行只检查本圈的左右边界，圈内位置已检查过。
                    int columnStep = Mathf.Abs(row) == radius ? 1 : 2 * radius;
                    for (int column = -radius; column <= radius; column += columnStep)
                    {
                        var offset = new Vector2(column, row) * FsmNodeView.GridSize;
                        var candidate = new Rect(center.position + offset, center.size);
                        var bounds = FsmNodeView.VisualRect(candidate, clearance);
                        if (!occupied.Any(bounds.Overlaps))
                        {
                            return candidate;
                        }
                    }
                }
            }
        }

        /// <summary>每个内置节点独立持有祖先链，以完整路径作为配置内唯一的节点名。</summary>
        private static void CreateBuiltInNode(RuntimeFsmController controller, FsmStateNodeData container,
            List<string> parents, string builtInName, Rect rect)
        {
            var childParents = new List<string>();
            childParents.AddRange(parents);
            childParents.Add(container.name);

            var nodePath = new StringBuilder();
            for (int i = 0; i < childParents.Count; i++)
            {
                nodePath.Append(childParents[i]);
                nodePath.Append("/");
            }
            nodePath.Append(builtInName);
            FsmStateNodeFactory.CreateStateNode(controller, nodePath.ToString(), rect, defaultState: false,
                parent: childParents, isBuiltInState: true, builtInStateName: builtInName);
        }

        /// <summary>登记连线来源并进入预览模式，不立即创建过渡数据。</summary>
        /// <param name="node">当前浏览层内的有效来源视图，允许 Any State。忽略 Entry、Up、失效节点和播放期间的请求。</param>
        public void StartMakeTransition(FsmNodeView node)
        {
            var controller = Context.Instance.RuntimeFsmController;
            if (!CanMakeTransition(controller) || !IsCurrentNode(node) || node.Data.IsEntryState || node.Data.IsUpState)
            {
                return;
            }

            CancelClick();
            IsMakingTransition = true;
            MakeTransitionFrom = node;
            if (IsCanvasInteractive && !HasCanvasFocus())
            {
                Focus();
            }

            Transition.MarkDirtyRepaint();
        }

        /// <summary>非来源节点点击时结束预览，有效端点交由工厂创建过渡；再次点击来源则保持预览。</summary>
        /// <param name="node">当前层的普通目标或容器。传入 null 取消预览，传入来源本身时继续预览。</param>
        public void StopMakeTransition(FsmNodeView node)
        {
            CancelClick();
            if (node != null && node == MakeTransitionFrom)
            {
                return;
            }

            IsMakingTransition = false;
            HoverNode = null;
            var from = MakeTransitionFrom;
            MakeTransitionFrom = null;
            Transition.MarkDirtyRepaint();
            if (node == null || from == null)
            {
                return;
            }

            RuntimeFsmController controller = Context.Instance.RuntimeFsmController;
            if (!HasCurrentEndpoints(controller, from, node))
            {
                return;
            }

            FsmTransitionFactory.CreateTransition(controller, from.Data.name, node.Data.name);
        }

        internal bool HasCurrentEndpoints(RuntimeFsmController controller, FsmNodeView from, FsmNodeView to)
        {
            return CanMakeTransition(controller) && IsCurrentNode(from) && IsCurrentNode(to) &&
                !from.Data.IsEntryState && !from.Data.IsUpState && from.Data.CompareParent(to.Data);
        }

        private bool CanMakeTransition(RuntimeFsmController controller)
        {
            return controller && controller == _controller && _layerParent == Context.Instance.LayerParent &&
                (Window == null || Window.IsCanvasVisible) && !EditorApplication.isPlayingOrWillChangePlaymode;
        }

        private bool IsCurrentNode(FsmNodeView node)
        {
            return node != null && GetNode(node.Data.name) == node && _controller.states?.Contains(node.Data) == true &&
                node.Data.Parent == _layerParent;
        }

        /// <summary>使用面板的命中结果，避免节点下方的边抢选。</summary>
        internal FsmNodeView FindNodeAt(Vector2 panelPosition)
        {
            VisualElement target = panel?.Pick(panelPosition);
            if (target == null || !Contains(target))
            {
                return null;
            }
            return target as FsmNodeView ?? target.GetFirstAncestorOfType<FsmNodeView>();
        }

        private void UpdateHoverState(Vector2 panelPosition)
        {
            Transition.SetPointerPosition(panelPosition);
        }

        internal void ClearPointerFeedback()
        {
            CancelClick();
            HoverNode = null;
            Transition.ClearPointer();
        }

        /// <summary>读取并消费配置及节点对应的一次性选择标记。</summary>
        /// <param name="name">节点名称。</param>
        /// <returns>存在待恢复选择标记时为 true。</returns>
        internal static bool GetPrefsSelection(string name)
        {
            string key = PrefsSelectionKey(name);
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            return FsmPreferences.ConsumeSelection(key);
        }

        /// <summary>记录下一次图重建需要恢复的节点选择，供脚本编译重载后继续检查。</summary>
        /// <param name="name">需要恢复选择的节点名称。</param>
        internal static void SavePrefsSelection(string name)
        {
            string key = PrefsSelectionKey(name);
            if (string.IsNullOrEmpty(key))
            {
                return;
            }

            FsmPreferences.SelectOnce(key);
        }

        /// <summary>以当前配置资产 GUID 和节点名称构造选择偏好键。</summary>
        /// <param name="name">节点名称。</param>
        /// <returns>对应偏好键；没有当前配置时为空字符串。</returns>
        internal static string PrefsSelectionKey(string name)
        {
            RuntimeFsmController controller = Context.Instance.RuntimeFsmController;
            if (controller == null)
            {
                return string.Empty;
            }

            return string.Format("YL.AssetFSM:{0}:{1}", AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(controller)), name);
        }

    }
}
