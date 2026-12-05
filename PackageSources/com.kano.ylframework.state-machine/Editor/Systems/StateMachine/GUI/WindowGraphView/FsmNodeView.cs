using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.StateMachine;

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


        private FsmStateGraphView _graphView = null;

        private GUIStyle _labelStyle;
        private GUIStyle _runtimeLabelStyle;
        private GUIContent _nodeLabel;
        private string _measuredName;
        private float _measuredWidth;
        private bool _isDarkSkin;


        /// <summary>绑定节点与所属图，建立自绘内容，并在脱离面板时取消尚未执行的选择回调。</summary>
        /// <param name="data">要显示的节点数据。</param>
        /// <param name="graphView">拥有此节点的图视图。</param>
        public FsmNodeView(FsmStateNodeData data, FsmStateGraphView graphView)
        {
            this.Data = data;
            this._graphView = graphView;
            Clear();
            focusable = true;

            VisualElement image = new VisualElement();
            image.pickingMode = PickingMode.Ignore;
            image.style.width = 200;
            image.style.height = 40;
            IMGUIContainer container = new IMGUIContainer();
            container.pickingMode = PickingMode.Ignore;
            container.focusable = false;
            container.onGUIHandler += () => DrawNode(new Rect(Vector2.zero, container.contentRect.size));

            container.StretchToParentSize();

            //image.name = "node-border";
            image.style.borderRightWidth = 0;
            image.style.borderLeftWidth = 0;
            image.style.borderTopWidth = 0;
            image.style.borderBottomWidth = 0;

            image.Add(container);
            Add(image);

            RegisterCallback<MouseDownEvent>(OnMouseDownEvent);
            RegisterCallback<DetachFromPanelEvent>(evt => EditorApplication.delayCall -= DelayCallSelection);
        }

        /// <summary>将位置截断到二十像素网格并固定节点尺寸，数据变化时记录配置 Undo 并标脏。</summary>
        /// <param name="newPos">请求的新位置和尺寸，尺寸会替换为默认值。</param>
        public override void SetPosition(Rect newPos)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                PlaceFromData();
                return;
            }

            newPos = SnapToGrid(newPos);

            // 视图有两像素边缘偏移，配置记录的仍是未偏移的网格位置。
            base.SetPosition(new Rect(newPos.x - 2, newPos.y - 2, newPos.width, newPos.height));

            if (Data.rect == newPos)
            {
                return;
            }

            if (Context.Instance.RuntimeFsmController)
            {
                Undo.RecordObject(Context.Instance.RuntimeFsmController, "移动状态机状态");
            }

            Data.rect = newPos;
            if (Context.Instance.RuntimeFsmController != null)
            {
                Context.Instance.RuntimeFsmController.Save();
            }
        }

        // 载入或刷新时只投影已有数据，移动节点才进行吸附和写入。
        internal void PlaceFromData()
        {
            var rect = Data.rect;
            base.SetPosition(new Rect(rect.x - 2, rect.y - 2, FsmConst.StateNodeWith, FsmConst.StateNodeHeight));
        }

        internal void RefreshFromData(FsmStateNodeData data)
        {
            bool isRebound = !ReferenceEquals(Data, data);
            Data = data;
            title = StateMachineEditorTools.GetStateLabel(data);
            PlaceFromData();
            MarkDirtyRepaint();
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


        /// <summary>按默认、内置及容器身份选择节点配色和形状，并区分选中态。</summary>
        private GUIStyle GetStateStyle(bool selected)
        {
            if (Data.isDefaultState)
            {

                if (Data.isSubStateMachine)
                {
                    return StateStyles.Get(selected ? Style.OrangeOnHEX : Style.OrangeHEX);
                }

                return StateStyles.Get(selected ? Style.OrangeOn : Style.Orange);
            }
            else if (Data.IsEntryState)
            {
                if (Data.isSubStateMachine)
                {
                    return StateStyles.Get(selected ? Style.GreenOnHEX : Style.GreenHEX);
                }

                return StateStyles.Get(selected ? Style.GreenOn : Style.Green);
            }
            else if (Data.IsAnyState)
            {
                if (Data.isSubStateMachine)
                {
                    return StateStyles.Get(selected ? Style.MintOnHEX : Style.MintHEX);
                }

                return StateStyles.Get(selected ? Style.MintOn : Style.Mint);
            }
            else if (Data.IsUpState)
            {
                return StateStyles.Get(selected ? Style.RedOnHEX : Style.RedHEX);
            }

            else
            {
                if (Data.isSubStateMachine)
                {
                    return StateStyles.Get(selected ? Style.NormalOnHEX : Style.NormalHEX);
                }

                return StateStyles.Get(selected ? Style.NormalOn : Style.Normal);
            }

        }

        /// <summary>选中后去重安排延迟 Inspector 绑定，避免当前图选择事件尚未完成时切换活动对象。</summary>
        public override void OnSelected()
        {
            base.OnSelected();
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

        /// <summary>取消待执行的延迟选择，并清除节点检查代理中的目标。</summary>
        public override void OnUnselected()
        {
            EditorApplication.delayCall -= DelayCallSelection;
            base.OnUnselected();
            if (!_graphView.Window)
            {
                FsmStateInspectorHelper.Instance.Inspect(Context.Instance.RuntimeFsmController, null, _graphView);
            }
        }


        private void DrawNode(Rect rect)
        {
            if (Event.current.type != EventType.Repaint || !Context.Instance.RuntimeFsmController)
            {
                return;
            }

            bool isDark = EditorGUIUtility.isProSkin;
            if (_labelStyle == null || _isDarkSkin != isDark)
            {
                _isDarkSkin = isDark;
                _labelStyle = new GUIStyle(EditorStyles.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    clipping = TextClipping.Clip,
                    fontSize = 13,
                    padding = new RectOffset()
                };
                _runtimeLabelStyle = new GUIStyle(EditorStyles.whiteMiniLabel)
                {
                    alignment = TextAnchor.MiddleCenter,
                    clipping = TextClipping.Clip,
                    fontSize = 10,
                    padding = new RectOffset()
                };
                _runtimeLabelStyle.normal.textColor = new Color(1f, 1f, 1f, 0.84f);
                _nodeLabel = null;
            }

            string label = StateMachineEditorTools.GetStateLabel(Data);
            string kind = Data.isDefaultState ? "默认状态" : string.Empty;
            if (Data.isSubStateMachine)
            {
                kind = string.IsNullOrEmpty(kind) ? "子状态机" : kind + " · 子状态机";
            }

            var current = GetCurrentState();
            bool isRunning = current != null && current.Data.name == Data.name;
            const string RunningLabel = "运行中";
            if (isRunning)
            {
                kind = string.IsNullOrEmpty(kind) ? RunningLabel : kind + " · " + RunningLabel;
            }

            GUI.Label(rect, GUIContent.none, GetStateStyle(selected));
            string fullLabel = string.IsNullOrEmpty(kind) ? label : label + " · " + kind;
            if (tooltip != fullLabel)
            {
                tooltip = fullLabel;
            }

            float inset = Data.isSubStateMachine || Data.IsUpState ? 16f : 8f;
            const float NameHeight = 17f;
            const float SubtitleHeight = 12f;
            float textTop = rect.center.y - (NameHeight + SubtitleHeight) * 0.5f;
            var name = new Rect(inset, isRunning ? textTop : rect.y,
                Mathf.Max(0, rect.width - inset * 2f), isRunning ? NameHeight : rect.height);
            if (_nodeLabel == null || _measuredName != label || _measuredWidth != name.width)
            {
                _nodeLabel = StateStyles.FitLabel(label, _labelStyle, name.width);
                _measuredName = label;
                _measuredWidth = name.width;
            }

            _nodeLabel.tooltip = fullLabel;
            GUI.Label(name, _nodeLabel, _labelStyle);
            if (isRunning)
            {
                var subtitle = new Rect(name.x, name.yMax, name.width, SubtitleHeight);
                GUI.Label(subtitle, new GUIContent(RunningLabel, fullLabel), _runtimeLabelStyle);
                EditorGUI.DrawRect(new Rect(12, rect.height - 5, Mathf.Max(0, rect.width - 24), 2),
                    new Color(0.34f, 0.78f, 0.49f));
            }
        }

        /// <summary>运行期按当前配置和浏览父层查询宿主当前节点，未绑定宿主时返回 null。</summary>
        private FsmStateNode GetCurrentState()
        {
            if (!Application.isPlaying)
            {
                return null;
            }

            if (Context.Instance.FsmController == null)
            {
                return null;
            }

            if (Context.Instance.FsmController.RuntimeFsmController == null)
            {
                return null;
            }

            if (Context.Instance.RuntimeFsmController == null)
            {
                return null;
            }

            int index = Context.Instance.FsmController.RuntimeFsmController.IndexOf(Context.Instance.RuntimeFsmController);
            FsmStateNode currentStateNode = Context.Instance.FsmController.GetCurrentStateInfo(index, Context.Instance.LayerParent);

            return currentStateNode;

        }


        /// <summary>单击更新检查选择，双击容器进入其浏览层，双击 Up 节点返回上层。</summary>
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
            else if (evt.clickCount == 2)
            {
                if (Data.isSubStateMachine)
                {
                    Context.Instance.AddLayer(Data.name);
                    _graphView.RefreshNodes();
                }

                if (Data.IsUpState)
                {
                    Context.Instance.RemoveLast(Data.Parent);
                    _graphView.RefreshNodes();
                }

            }

        }

    }

}
