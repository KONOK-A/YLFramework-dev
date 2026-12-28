using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.StateMachine;
using YLFramework.Editor.Common;

namespace YLFramework.Editor.StateMachine
{

    /// <summary>单个节点的图视图，负责网格定位、选择代理、默认状态操作及运行标记，不承载状态脚本。</summary>
    public class FsmNodeView : Node
    {
        internal const int GridSize = 20;

        /// <summary>此视图直接编辑的配置节点数据。</summary>
        public FsmStateNodeData Data
        {
            get; private set;
        }

        private readonly FsmStateGraphView _graphView;
        private readonly Label _name = new() { name = "fsm-node-name", enableRichText = false };
        private readonly VisualElement _rim = new() { name = "fsm-node-rim", pickingMode = PickingMode.Ignore };
        private readonly VisualElement _body = new() { name = "fsm-node-body", pickingMode = PickingMode.Ignore };
        private readonly Label _detail = new() { name = "fsm-node-detail", enableRichText = false };
        private readonly FsmGraphIcon _type = new(FsmGlyph.State);
        private readonly VisualElement _header = new() { name = "fsm-node-heading", pickingMode = PickingMode.Ignore };
        private static readonly CustomStyleProperty<Color> _start = new("--fsm-heading-start");
        private static readonly CustomStyleProperty<Color> _end = new("--fsm-heading-end");
        private static readonly Vector2 SlotSize = new(FsmConst.StateNodeWith, FsmConst.StateNodeHeight);
        internal static readonly Vector2 StateSize = new(168, 74);
        internal static readonly Vector2 NestedSize = new(184, 74);
        private Vector2 _displaySize;
        private Color _startColor;
        private Color _endColor;
        private bool _compact;

        /// <summary>绑定节点与所属图，建立状态标识，并在脱离面板时取消尚未执行的选择回调。</summary>
        /// <param name="data">要显示的节点数据。</param>
        /// <param name="graphView">拥有此节点的图视图。</param>
        public FsmNodeView(FsmStateNodeData data, FsmStateGraphView graphView)
        {
            _graphView = graphView;
            Data = data;
            Clear();
            focusable = true;
            AddToClassList("yl-fsm-node");

            // 根节点保持原始拖动坐标。可见卡片独立排版，不把尺寸写入配置。
            style.width = SlotSize.x;
            style.height = SlotSize.y;
            SetCrowded(false);
            RegisterCallback<CustomStyleResolvedEvent>(evt =>
            {
                evt.customStyle.TryGetValue(_start, out _startColor);
                evt.customStyle.TryGetValue(_end, out _endColor);
                _header.MarkDirtyRepaint();
                _type.MarkDirtyRepaint();
            });
            _header.generateVisualContent += PaintHeading;
            _type.name = "fsm-node-type";
            _name.pickingMode = PickingMode.Ignore;
            // 默认 Tooltip 用逻辑槽定位，无法覆盖伸出槽外的标题和次行。独立按钮保留自身提示。
            RegisterCallback<TooltipEvent>(evt =>
            {
                if (evt.target != this || (string.IsNullOrEmpty(tooltip) && !_name.isElided))
                {
                    return;
                }
                evt.tooltip = string.IsNullOrEmpty(tooltip) ? _name.text : tooltip;
                evt.rect = BodyBounds;
                evt.StopImmediatePropagation();
            }, TrickleDown.TrickleDown);
            YLEditorInteraction.ShowClippedText(this, _name, tooltipIncludesFullText: true);
            _header.Add(_type);
            _header.Add(_name);
            _header.Add(new FsmGraphIcon(FsmGlyph.Default, 11) { name = "fsm-title-default" });
            _header.Add(new FsmGraphIcon(FsmGlyph.Running, 14) { name = "fsm-node-play" });
            _body.Add(_header);
            var summary = new VisualElement { name = "fsm-node-summary", pickingMode = PickingMode.Ignore };
            _detail.pickingMode = PickingMode.Ignore;
            summary.Add(new FsmGraphIcon(FsmGlyph.Default, 11) { name = "fsm-node-default" });
            summary.Add(new FsmGraphIcon(FsmGlyph.State, 13) { name = "fsm-node-child" });
            summary.Add(_detail);
            _body.Add(summary);
            _body.Add(new VisualElement { name = "fsm-node-bar", pickingMode = PickingMode.Ignore });
            Add(_rim);
            Add(_body);
            RefreshLabel();

            RegisterCallback<MouseDownEvent>(OnMouseDownEvent);
            RegisterCallback<DetachFromPanelEvent>(_ => EditorApplication.delayCall -= DelayCallSelection);
        }

#if !UNITY_6000_0_OR_NEWER
        /// <summary>Unity 2022 会在默认动作中重新填入逻辑槽范围，最后只修正卡片自身的提示区域。</summary>
        /// <param name="evt">Unity 传递给节点的事件。</param>
        protected override void ExecuteDefaultAction(EventBase evt)
        {
            base.ExecuteDefaultAction(evt);
            if (evt is TooltipEvent hint && hint.target == this && !string.IsNullOrEmpty(hint.tooltip))
            {
                hint.rect = BodyBounds;
            }
        }
#endif

        private void SyncEnterButton()
        {
            // Undo 可以把同名节点重新绑定成另一种类型。仅在角色变化时装卸进入按钮。
            var summary = _detail.parent;
            var enter = summary.Q<Button>("fsm-node-enter");
            if (!Data.isSubStateMachine)
            {
                enter?.RemoveFromHierarchy();
                return;
            }
            if (enter != null)
            {
                return;
            }
            enter = new Button(() => _graphView.EnterLayer(this))
            {
                name = "fsm-node-enter",
                tooltip = "进入子状态机"
            };
            enter.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.modifiers == EventModifiers.None && !EditorGUIUtility.editingTextField &&
                    evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter or KeyCode.Space)
                {
                    evt.StopImmediatePropagation();
                    _graphView.EnterLayer(this);
                }
            }, TrickleDown.TrickleDown);
            enter.Add(new FsmGraphIcon(FsmGlyph.Next, 13));
            summary.Add(enter);
        }

        internal void RefreshLabel()
        {
            var label = StateMachineEditorTools.GetStateLabel(Data);
            title = label;
            _name.text = label;
            EnableInClassList("yl-fsm-default", Data.isDefaultState);
            EnableInClassList("yl-fsm-entry", Data.IsEntryState);
            EnableInClassList("yl-fsm-any", Data.IsAnyState);
            EnableInClassList("yl-fsm-up", Data.IsUpState);
            EnableInClassList("yl-fsm-nested", Data.isSubStateMachine);
            EnableInClassList("yl-fsm-system", Data.isBuiltInState);
            _type.SetGlyph(FsmGraphIcon.Kind(Data));
            SyncEnterButton();
            if (Data.isSubStateMachine)
            {
                var child = StateMachineEditorTools.DefaultChild(Context.Instance.RuntimeFsmController, Data, out bool conflict);
                _detail.text = conflict ? "默认状态冲突" : child?.name ?? "未设置默认状态";
            }
            else
            {
                _detail.text = Data.isDefaultState ? "默认状态" : "普通状态";
            }
            UpdateTooltip();
        }

        internal void SetRunning(bool isRunning)
        {
            EnableInClassList("yl-fsm-running", isRunning);
            _body.MarkDirtyRepaint();
            UpdateTooltip();
        }

        internal void SetCompact(bool compact)
        {
            if (_compact != compact)
            {
                _compact = compact;
                EnableInClassList("yl-fsm-compact", compact);
                _body.MarkDirtyRepaint();
                UpdateTooltip();
            }
        }

        private void UpdateTooltip()
        {
            string role = Data.IsEntryState ? "默认入口 · 在目标状态的菜单中设置默认状态" :
                Data.IsAnyState ? "任意状态 · 作为同层过渡来源" :
                Data.IsUpState ? "双击返回上层" :
                Data.isSubStateMachine ? "子状态机 · 双击进入" : "";
            if (Data.isDefaultState)
            {
                role = role.Length == 0 ? "默认状态" : "默认 · " + role;
            }
            if (ClassListContains("yl-fsm-running"))
            {
                role = role.Length == 0 ? "运行中" : role + " · 运行中";
            }
            if (Data.isSubStateMachine)
            {
                role += "\n" + _detail.text;
            }
            tooltip = role.Length > 0 ? _name.text + "\n" + role : _compact ? _name.text : null;
        }

        internal Rect BodyBounds => _body.worldBound;

        // 配置的锚点始终取原始位置和 200 × 40 逻辑槽。旧资产保存的宽高不参与取景或吸附。
        internal static Rect VisualRect(Rect logical, Vector2 size) =>
            new Rect(logical.position + (SlotSize - size) * .5f, size);

        internal Rect FullRect => VisualRect(Data.rect, FullSize);
        internal Rect DisplayRect => VisualRect(Data.rect, _displaySize);

        private Vector2 FullSize => Data.IsEntryState ? new Vector2(115, 36) :
            Data.IsAnyState ? new Vector2(145, 36) :
            Data.IsUpState ? new Vector2(148, 36) :
            Data.isSubStateMachine ? NestedSize : StateSize;

        internal void SetCrowded(bool crowded)
        {
            var size = FullSize;
            if (crowded)
            {
                size.y = Mathf.Min(size.y, SlotSize.y);
            }
            if (_displaySize == size)
            {
                return;
            }

            _displaySize = size;
            var offset = (SlotSize - size) * .5f;
            _body.style.left = offset.x;
            _body.style.top = offset.y;
            _body.style.width = size.x;
            _body.style.height = size.y;
            // 向外加粗选择轮廓，不让标题、端口和命中区域随选中状态挪动。
            _rim.style.left = offset.x - 1;
            _rim.style.top = offset.y - 1;
            _rim.style.width = size.x + 2;
            _rim.style.height = size.y + 2;
            EnableInClassList("yl-fsm-dense", crowded);
        }

        /// <summary>命中可见卡片，包括超出旧逻辑槽的上下两侧。</summary>
        public override bool ContainsPoint(Vector2 localPoint) => _body.layout.Contains(localPoint);

        /// <summary>框选与点选使用同一外形，支持从右下角反向拖选。</summary>
        public override bool Overlaps(Rect rectangle) => _body.layout.Overlaps(rectangle, true);

        internal Vector2 BorderPoint(Vector2 offset, Vector2 direction)
        {
            var bounds = BodyBounds;
            Vector2 origin = bounds.center + offset;
            float x = direction.x == 0 ? float.PositiveInfinity :
                ((direction.x > 0 ? bounds.xMax : bounds.xMin) - origin.x) / direction.x;
            float y = direction.y == 0 ? float.PositiveInfinity :
                ((direction.y > 0 ? bounds.yMax : bounds.yMin) - origin.y) / direction.y;
            float travel = Mathf.Min(x, y);
            return float.IsInfinity(travel) ? origin : origin + direction * Mathf.Max(0, travel);
        }

        // 标题带只需一个四边形，沿用卡片裁剪，图标和文字仍由 UI Toolkit 排版。
        private void PaintHeading(MeshGenerationContext context)
        {
            var size = _header.layout.size;
            if (size.x <= 0 || size.y <= 0)
            {
                return;
            }
            var mesh = context.Allocate(4, 6);
            mesh.SetNextVertex(Corner(0, 0, _startColor));
            mesh.SetNextVertex(Corner(0, size.y, _startColor));
            mesh.SetNextVertex(Corner(size.x, size.y, _endColor));
            mesh.SetNextVertex(Corner(size.x, 0, _endColor));
            mesh.SetNextIndex(0);
            mesh.SetNextIndex(2);
            mesh.SetNextIndex(1);
            mesh.SetNextIndex(0);
            mesh.SetNextIndex(3);
            mesh.SetNextIndex(2);

            static Vertex Corner(float x, float y, Color color) =>
                new()
                {
                    position = new Vector3(x, y, Vertex.nearZ),
                    tint = color
                };
        }

        /// <summary>编辑模式下移动向零截断到 20 单位网格并固定尺寸。拖回起点或取消拖动恢复原始矩形。变更时记录配置 Undo 并标脏。</summary>
        /// <param name="newPos">请求的新位置和尺寸，尺寸会替换为默认值。</param>
        public override void SetPosition(Rect newPos)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                PlaceFromData();
                return;
            }

            newPos = _graphView.ResolveMove(this, newPos);
            base.SetPosition(new Rect(newPos.position, SlotSize));

            if (Data.rect == newPos)
            {
                return;
            }

            if (Context.Instance.RuntimeFsmController)
            {
                Undo.RecordObject(Context.Instance.RuntimeFsmController, "移动状态机状态");
            }

            Data.rect = newPos;
            _graphView.OnNodeMoved();
            if (Context.Instance.RuntimeFsmController != null)
            {
                Context.Instance.RuntimeFsmController.Save();
            }
        }

        // 载入或刷新时只投影已有数据，移动节点才进行吸附和写入。
        internal void PlaceFromData()
        {
            base.SetPosition(new Rect(Data.rect.position, SlotSize));
        }

        internal void RefreshFromData(FsmStateNodeData data)
        {
            bool isRebound = !ReferenceEquals(Data, data);
            Data = data;
            RefreshLabel();
            PlaceFromData();
            if (isRebound && selected)
            {
                ScheduleInspectorSelection();
            }
        }

        internal static Rect SnapToGrid(Rect rect) =>
            new Rect((int)(rect.x / GridSize) * GridSize, (int)(rect.y / GridSize) * GridSize,
                FsmConst.StateNodeWith, FsmConst.StateNodeHeight);

        /// <summary>按内置节点身份提供连线、同层默认状态和删除操作；结构删除统一走图的选中项入口。</summary>
        /// <param name="evt">待填充的节点菜单事件。</param>
        public void ShowMenu(ContextualMenuPopulateEvent evt)
        {

            var controller = Context.Instance.RuntimeFsmController;
            bool canEdit = controller && !EditorApplication.isPlayingOrWillChangePlaymode &&
                controller.states.Contains(Data);
            var edit = canEdit ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled;
            var connect = Data.IsEntryState || Data.IsUpState ? DropdownMenuAction.Status.Disabled : edit;
            evt.menu.AppendAction("创建过渡", _ => _graphView.StartMakeTransition(this), connect);

            if (!Data.IsEntryState && !Data.IsAnyState && !Data.IsUpState)
            {
                var defaultState = Data.isDefaultState ? DropdownMenuAction.Status.Disabled : edit;
                evt.menu.AppendAction("设为层默认状态", _ => SetDefaultState(), defaultState);
                evt.menu.AppendAction("删除", _ => _graphView.DeleteSelectedElements(), edit);
            }
        }

        /// <summary>记录配置 Undo，取消当前显示层的旧默认并将自身设为默认，最后标脏。</summary>
        private void SetDefaultState()
        {
            var context = Context.Instance;
            var controller = context.RuntimeFsmController;
            var states = context.GetCurrentShowStateNodeData();
            if (!controller || EditorApplication.isPlayingOrWillChangePlaymode || Data.isDefaultState ||
                Data.IsEntryState || Data.IsAnyState || Data.IsUpState || states == null || !states.Contains(Data))
            {
                return;
            }

            Undo.RecordObject(controller, "设置状态机默认状态");
            foreach (var item in states)
            {
                if (item != null)
                {
                    item.isDefaultState = false;
                }
            }

            Data.isDefaultState = true;
            controller.Save();
            _graphView.RefreshNodes();
        }

        /// <summary>先执行基类选择。独立图延迟同步 Inspector，窗口内的图由窗口刷新详情。</summary>
        public override void OnSelected()
        {
            base.OnSelected();
            AddToClassList("yl-fsm-selected");
            ScheduleInspectorSelection();
        }

        private void ScheduleInspectorSelection()
        {
            if (!_graphView.Window)
            {
                EditorApplication.delayCall -= DelayCallSelection;
                EditorApplication.delayCall += DelayCallSelection;
            }
        }

        /// <summary>仅在节点仍挂接面板且属于当前配置时更新检查代理，跳过删除或切图后的旧回调。</summary>
        private void DelayCallSelection()
        {
            if (_graphView.Window || panel == null || !Context.Instance.RuntimeFsmController ||
                !Context.Instance.RuntimeFsmController.states.Contains(Data))
            {
                return;
            }

            FsmStateInspectorHelper.Instance.Inspect(Context.Instance.RuntimeFsmController, Data, _graphView);
        }

        /// <summary>取消待执行的选择并调用基类取消选中。独立图同时清除节点检查代理的目标。</summary>
        public override void OnUnselected()
        {
            EditorApplication.delayCall -= DelayCallSelection;
            base.OnUnselected();
            RemoveFromClassList("yl-fsm-selected");
            if (!_graphView.Window)
            {
                FsmStateInspectorHelper.Instance.Inspect(Context.Instance.RuntimeFsmController, null, _graphView);
            }
        }

        /// <summary>响应未按 Alt 的左键单击和双击。独立图单击同步检查目标，双击容器或 Up 节点切换浏览层。</summary>
        /// <param name="evt">节点接收到的鼠标按下事件。</param>
        public void OnMouseDownEvent(MouseDownEvent evt)
        {
            if (evt == null || evt.button != 0 || evt.altKey || evt.pressedButtons != 1)
            {
                return;
            }

            if (evt.clickCount == 1)
            {
                DelayCallSelection();
            }
            else if (evt.clickCount == 2 && !_graphView.IsMakingTransition)
            {
                if (Data.isSubStateMachine)
                {
                    _graphView.EnterLayer(this);
                }
                else if (Data.IsUpState && Context.Instance.LayerParent == Data.Parent)
                {
                    _graphView.ReturnToLayer(Context.Instance.Layers.Count - 1);
                }
            }
        }
    }
}
