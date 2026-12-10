using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.UIElements;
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
        private IVisualElementScheduledItem _refreshPointer;
        private FsmNodeView _transitionClickTarget;
        private Vector2 _transitionClickPosition;
        private Rect _transitionClickNodeRect;

        private bool IsCanvasInteractive => panel != null && visible && enabledInHierarchy &&
            resolvedStyle.display != DisplayStyle.None && (Window == null || Window.IsCanvasVisible);

        /// <summary>拥有此视图的窗口，独立使用图时为空。</summary>
        public FsmEditorWindow Window
        {
            get; set;
        }

        //private FSMNodeView selectNode = null;

        /// <summary>建立网格及过渡背景，注册删除和鼠标输入，并安装平移、拖动、框选和缩放操纵器。</summary>
        public FsmStateGraphView()
        {
            // GraphView 在整个面板上监听取景快捷键，此画布只在自己持有焦点时处理。
            isReframable = false;

            styleSheets.Add(AssetDatabase.LoadAssetAtPath<StyleSheet>(global::YLFramework.Editor.Common.FrameworkPackagePaths.AssetPath(
                typeof(FsmStateGraphView).Assembly, "Editor/Systems/StateMachine/Styles/FSMGraph.uss")));
            var background = new GridBackground();
            background.AddToClassList("yl-fsm-grid");
            background.AddToClassList(EditorGUIUtility.isProSkin ? "dark" : "light");
            background.StretchToParentSize();
            Insert(0, background);

            Transition = new FsmTransitionBackground();
            Transition.pickingMode = PickingMode.Ignore;
            Transition.StretchToParentSize();
            Insert(1, Transition);

            deleteSelection = (operationName, askUser) => DeleteSelectedElements();
            RegisterCallback<KeyDownEvent>(KeyDownControl, TrickleDown.TrickleDown);
            RegisterCallback<MouseDownEvent>(MouseDownControl, TrickleDown.TrickleDown);
            RegisterCallback<MouseMoveEvent>(MouseMoveControl, TrickleDown.TrickleDown);
            RegisterCallback<MouseUpEvent>(MouseUpControl, TrickleDown.TrickleDown);
            RegisterCallback<MouseCaptureOutEvent>(_ => _transitionClickTarget = null);
            RegisterCallback<WheelEvent>(_ => _transitionClickTarget = null, TrickleDown.TrickleDown);
            RegisterCallback<MouseEnterEvent>(evt => UpdateHoverState(evt.mousePosition));
            RegisterCallback<MouseLeaveEvent>(_ =>
            {
                _transitionClickTarget = null;
                ClearPointerFeedback();
            });
            RegisterCallback<GeometryChangedEvent>(_ => ClearPointerFeedback());
            RegisterCallback<DetachFromPanelEvent>(_ =>
            {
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

        /// <summary>切换配置时恢复其视口平移及缩放，随后重建当前父层节点。</summary>
        private void RefreshView()
        {
            Transition.OnTransitionSelection(null);
            RestoreViewportFromCurrentConfiguration();
            _controller = Context.Instance.RuntimeFsmController;
            RefreshNodes();
        }

        internal void RestoreViewportFromCurrentConfiguration()
        {
            _hasChangedViewTransform = false;
            ClearPointerFeedback();
            RuntimeFsmController controller = Context.Instance.RuntimeFsmController;
            if (!controller)
            {
                return;
            }

#if UNITY_6000_2_OR_NEWER
            Vector3 position = controller.viewPosition;
            contentViewContainer.style.translate = new Translate(position.x, position.y, position.z);
            contentViewContainer.style.scale = new Scale((Vector2)controller.viewScale);
#else
            viewTransform.position = controller.viewPosition;
            viewTransform.scale = controller.viewScale;
#endif
        }

        /// <summary>将变化的视口缩放和平移写入当前配置并标脏，不记录 Undo 或立即落盘。</summary>
        private void SaveScaleAndPosition()
        {
            if (!_hasChangedViewTransform || (Window != null && !Window.IsCanvasVisible))
            {
                return;
            }

            _hasChangedViewTransform = false;
            if (!_controller || (EditorApplication.isPlaying && EditorUtility.IsPersistent(_controller)))
            {
                return;
            }

#if UNITY_6000_2_OR_NEWER
            Vector3 scale = contentViewContainer.resolvedStyle.scale.value;
            Vector3 position = contentViewContainer.resolvedStyle.translate;
#else
            Vector3 scale = viewTransform.scale;
            Vector3 position = viewTransform.position;
#endif

            if (_controller.viewScale == scale && _controller.viewPosition == position)
            {
                return;
            }

            _controller.viewScale = scale;
            _controller.viewPosition = position;
            _controller.Save();
        }

        private void OnViewTransformChanged(GraphView _)
        {
            if (Window == null || Window.IsCanvasVisible)
            {
                _hasChangedViewTransform = _controller &&
                    (!EditorApplication.isPlaying || !EditorUtility.IsPersistent(_controller));
            }

            // Unity 6 的 USS 变换在布局更新后生效，使用当时的节点位置重新命中。
            if (_refreshPointer == null)
            {
                _refreshPointer = schedule.Execute(RefreshPointerAfterTransform);
            }
        }

        private void RefreshPointerAfterTransform()
        {
            _refreshPointer = null;
            Transition.RefreshPointer();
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

            SaveScaleAndPosition();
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

            List<FsmStateNodeData> datas = Context.Instance.GetCurrentShowStateNodeData();

            if (datas == null || datas.Count == 0)
            {
                Transition.OnTransitionSelection(null);
                return;
            }

            //selectNode = null;

            foreach (var item in datas)
            {
                if (item == null || string.IsNullOrEmpty(item.name) || StateNodes.ContainsKey(item.name))
                {
                    continue;
                }

                var node = AddNode(item);
                if (GetPrefsSelection(item.name))
                {
                    AddToSelection(node);
                }
            }

            if (Transition.Selection != null && !IsTransitionVisible(Transition.Selection))
            {
                Transition.OnTransitionSelection(null);
            }
            Transition.MarkDirtyRepaint();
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

            Transition.MarkDirtyRepaint();
        }

        private FsmNodeView AddNode(FsmStateNodeData data)
        {
            var node = new FsmNodeView(data, this);
            node.RefreshFromData(data);
            AddElement(node);
            StateNodes.Add(data.name, node);
            return node;
        }

        private bool IsTransitionVisible(FsmTransitionData edge)
        {
            return _controller && _controller.transitions.Contains(edge) &&
                GetNode(edge.fromStateName) != null && GetNode(edge.toStateName) != null &&
                Context.Instance.GetCurrentShowTransitionData()?.Contains(edge) == true;
        }

        /// <summary>节点选择会结束过渡选择，涵盖框选和键盘导航。</summary>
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
        public void RenameState(string oldName, string newName)
        {
            //Debug.LogFormat("重命名:old:{0} new:{1} cn:{2} co:{3}",oldName,newName, StateNodes.ContainsKey(newName), StateNodes.ContainsKey(oldName));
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
                _transitionClickTarget = null;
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

                if (evt.keyCode == KeyCode.Delete)
                {
                    DeleteSelectedElements();
                }
                else
                {
                    EventPropagation propagation = evt.character switch
                    {
                        'a' => FrameAll(),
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

        /// <summary>从按下位置重新命中过渡，保留节点本身的选择和连接操作。</summary>
        private void MouseDownControl(MouseDownEvent evt)
        {
            _transitionClickTarget = null;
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

            // 悬停状态由这次按下事件重新计算，即使此前没有收到鼠标移动事件。
            FsmTransitionData edge = Transition.CloseTransition;
            if (edge != null)
            {
                ClearSelection();
            }
            Transition.OnTransitionSelection(edge);
            StopMakeTransition(null);
        }

        private void MouseMoveControl(MouseMoveEvent evt)
        {
            if (_transitionClickTarget != null)
            {
                if (evt.pressedButtons != 1 || HasInteractionModifier(evt.modifiers) ||
                    ExceedsTransitionClickTolerance(evt.mousePosition))
                {
                    _transitionClickTarget = null;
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
            _transitionClickTarget = null;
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

                //Debug.LogFormat("鼠标位置:{0}",Event.current.mousePosition);

                evt.menu.AppendAction("创建状态", CreateState, (d) => status, evt.mousePosition);
                evt.menu.AppendAction("创建子状态机", CreateSubStateMachine, (d) => status, evt.mousePosition);
            }
            else
            {
                node.ShowMenu(evt);
            }

            //base.BuildContextualMenu

        }


        /// <summary>将菜单携带的鼠标位置转换到内容坐标，创建普通状态节点。</summary>
        /// <param name="action">userData 为鼠标位置的菜单动作。</param>
        public void CreateState(DropdownMenuAction action)
        {
            Vector2 mousePosition = (Vector2)(action.userData);
            Vector2 position = contentViewContainer.WorldToLocal(mousePosition);
            CreateState(false, position);
        }

        /// <summary>将菜单鼠标位置转换到内容坐标，创建子状态机容器及内部导航节点。</summary>
        /// <param name="action">userData 为鼠标位置的菜单动作。</param>
        public void CreateSubStateMachine(DropdownMenuAction action)
        {
            Vector2 mousePosition = (Vector2)(action.userData);
            Vector2 position = contentViewContainer.WorldToLocal(mousePosition);
            CreateState(true, position);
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
                bool isAllBuildIn = true;
                foreach (var item in states)
                {
                    if (!item.isBuiltInState)
                    {
                        isAllBuildIn = false;
                        break;
                    }
                }
                if (isAllBuildIn)
                {
                    isDefaultState = true;
                }
            }


            List<string> parents = new List<string>();
            parents.AddRange(Context.Instance.Layers);

            FsmStateNodeData state = FsmStateNodeFactory.CreateStateNode(controller, rect, isDefaultState, isSubStateMachine, parents);

            if (isSubStateMachine)
            {
                Rect r = new Rect(0, 300, FsmConst.StateNodeWith, FsmConst.StateNodeHeight);
                CreateSubState(controller, FsmConst.EntryState, state, parents, r, FsmConst.EntryState);
                r = new Rect(0, 100, FsmConst.StateNodeWith, FsmConst.StateNodeHeight);
                CreateSubState(controller, FsmConst.AnyState, state, parents, r, FsmConst.AnyState);
                r = new Rect(600, 300, FsmConst.StateNodeWith, FsmConst.StateNodeHeight);
                CreateSubState(controller, FsmConst.Up, state, parents, r, FsmConst.Up);
            }


            RefreshNodes();
        }

        private static Rect FindFreeNodeRect(Rect center, List<FsmStateNodeData> states)
        {
            // 使用配置坐标和视图的固定尺寸，刚创建或尚未布局的节点也参与避让。
            var occupied = states.Where(state => state != null)
                .Select(state => new Rect(state.rect.position, center.size)).ToArray();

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
                        if (!occupied.Any(candidate.Overlaps))
                        {
                            return candidate;
                        }
                    }
                }
            }
        }

        /// <summary>复制并追加新容器的祖先链，以完整路径命名并创建一个内部内置节点。</summary>
        private void CreateSubState(RuntimeFsmController controller, string name, FsmStateNodeData state, List<string> parents, Rect rect, string buildInName)
        {
            List<string> parentsTemp = new List<string>();
            parentsTemp.AddRange(parents);
            parentsTemp.Add(state.name);

            StringBuilder stringBuilder = new StringBuilder();
            for (int i = 0; i < parentsTemp.Count; i++)
            {
                stringBuilder.Append(parentsTemp[i]);
                stringBuilder.Append("/");
            }
            stringBuilder.Append(name);
            FsmStateNodeFactory.CreateStateNode(controller, stringBuilder.ToString(), rect, false, false, parentsTemp, true, buildInName);
        }


        /// <summary>登记连线来源并进入预览模式，不立即创建过渡数据。</summary>
        /// <param name="node">连线来源节点。</param>
        public void StartMakeTransition(FsmNodeView node)
        {
            var controller = Context.Instance.RuntimeFsmController;
            if (!CanMakeTransition(controller) || !IsCurrentNode(node) || node.Data.IsEntryState || node.Data.IsUpState)
            {
                return;
            }

            _transitionClickTarget = null;
            IsMakingTransition = true;
            MakeTransitionFrom = node;
            if (IsCanvasInteractive && !HasCanvasFocus())
            {
                Focus();
            }

            Transition.MarkDirtyRepaint();
        }

        /// <summary>非来源节点点击时结束预览，有效端点交由工厂创建过渡；再次点击来源则保持预览。</summary>
        /// <param name="node">目标节点；null 表示取消，正常预览中不创建过渡。</param>
        public void StopMakeTransition(FsmNodeView node)
        {
            _transitionClickTarget = null;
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
            if (!CanMakeTransition(controller) || !IsCurrentNode(from) || !IsCurrentNode(node))
            {
                return;
            }

            FsmTransitionFactory.CreateTransition(controller, from.Data.name, node.Data.name);
        }

        private bool CanMakeTransition(RuntimeFsmController controller)
        {
            return controller && controller == _controller && _layerParent == Context.Instance.LayerParent &&
                (Window == null || Window.IsCanvasVisible) && !EditorApplication.isPlayingOrWillChangePlaymode;
        }

        private bool IsCurrentNode(FsmNodeView node)
        {
            return node != null && GetNode(node.Data.name) == node && _controller.states.Contains(node.Data) &&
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
            _refreshPointer?.Pause();
            _refreshPointer = null;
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

            bool v = EditorPrefs.GetBool(key, false);
            if (v)
            {
                EditorPrefs.DeleteKey(key);
            }

            return v;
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

            EditorPrefs.SetBool(key, true);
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
