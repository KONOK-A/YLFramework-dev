using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>以 IMGUI 绘制过渡边、默认入口和运行时切换提示，同时提供边命中及检查选择。</summary>
    public class FsmTransitionBackground : ImmediateModeElement
    {
        private const float HitDistance = 10f;
        private const float DirectionOffset = 5f;
        private const float MinimumArrowSize = 3.5f;

        private float EdgeSizeMultiplier => Mathf.Clamp(Graph.scale, 0.1f, 1f);

        private float LineWidth => Mathf.Max(1f, 2f * EdgeSizeMultiplier);

        private FsmStateGraphView Graph => parent as FsmStateGraphView;

        private Vector2? _pointerPanelPosition;

        private static Color SelectedEdgeColor => new Color(0.42f, 0.7f, 1f, 1f);

        /// <summary>鼠标距离阈值内最近的过渡，用于悬停加粗及单击选择，不代表正在执行的过渡。</summary>
        public FsmTransitionData CloseTransition
        {
            get; internal set;
        }

        /// <summary>当前选中边的数据引用；要同步 Inspector 应通过选择方法修改。</summary>
        public FsmTransitionData Selection
        {
            get; set;
        }

        private readonly FsmTransitionData _entryToDefault = new FsmTransitionData();
        private readonly Vector3[] _previewPoints = new Vector3[2];
        private readonly Vector3[] _edgePoints = new Vector3[2];
        private readonly Vector3[] _pairedEdgePoints = new Vector3[4];
        private readonly Vector3[] _loopPoints = new Vector3[6];
        private readonly Vector3[] _arrowPoints = new Vector3[4];
        private readonly HashSet<(string From, string To)> _visibleDirections = new HashSet<(string, string)>();

        private static Color DefaultTransitionColor => new Color(0.6f, 0.4f, 0f, 1f);

        private FsmTransitionData _currentChangeTransition;
        private float _currentChangeTransitionTimer = 0;

        private float _lastRealTime;
        private float _deltaTime;

        #region 退出当前子状态
        private FsmStateNode _currentState;
        private bool _isStateExiting = false;
        private string _exitStateParent;
        private string _exitStateName;
        private string _exitStateToName;
        private float _exitStateTimer = 0;
        #endregion

        public FsmTransitionBackground()
        {
            RegisterCallback<DetachFromPanelEvent>(_ => EditorApplication.delayCall -= DelayCallSelection);
        }

        /// <summary>在叠加层局部坐标内重绘配置边、合成入口边和连线预览。</summary>
        protected override void ImmediateRepaint()
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }

            if (Graph == null)
            {
                throw new InvalidOperationException("FsmTransitionBackground 只能添加到 FsmStateGraphView。");
            }

            _deltaTime = Time.realtimeSinceStartup - _lastRealTime;
            _lastRealTime = Time.realtimeSinceStartup;

            if (_deltaTime > 0.2)
            {
                _deltaTime = 0;
            }

            using (new Handles.DrawingScope(Matrix4x4.identity))
            {
                var transitions = GetVisibleTransitions();
                if (transitions != null)
                {
                    foreach (var transition in transitions)
                    {
                        Vector3[] points = GetTransitionPoints(transition);
                        if (points == null)
                        {
                            continue;
                        }

                        DrawTransition(points, transition == Selection ? SelectedEdgeColor : Color.white,
                            transition == CloseTransition);
                        DrawCurrentTransition(transition, points);
                    }
                }

                List<FsmStateNodeData> nodes = Context.Instance.GetCurrentShowStateNodeData();
                if (nodes != null)
                {
                    _entryToDefault.fromStateName = string.Empty;
                    _entryToDefault.toStateName = string.Empty;

                    foreach (var item in nodes)
                    {
                        if (item.IsEntryState)
                        {
                            _entryToDefault.fromStateName = item.name;
                        }

                        if (item.isDefaultState)
                        {
                            _entryToDefault.toStateName = item.name;
                        }
                    }

                    Vector3[] points = GetTransitionPoints(_entryToDefault.fromStateName, _entryToDefault.toStateName);
                    if (points != null)
                    {
                        DrawTransition(points, DefaultTransitionColor, false);
                    }
                }

                DrawMakeTransition();

                DrawStateExitTransition();
            }
        }

        /// <summary>绘制给定路径，低缩放时保留方向箭头的可见尺寸。</summary>
        private void DrawTransition(Vector3[] edgePoints, Color color, bool bold)
        {
            float emphasis = bold ? 1.5f : 1f;
            Handles.color = color;
            Handles.DrawAAPolyLine(LineWidth * emphasis, edgePoints);
            float arrowSize = Mathf.Max(MinimumArrowSize, 5f * EdgeSizeMultiplier * emphasis);
            DrawArrow(edgePoints, arrowSize, Mathf.Max(1f, 2f * EdgeSizeMultiplier));
        }

        private List<FsmTransitionData> GetVisibleTransitions()
        {
            var transitions = Context.Instance.GetCurrentShowTransitionData();
            _visibleDirections.Clear();
            if (transitions != null && EdgeSizeMultiplier < 1f)
            {
                foreach (var transition in transitions)
                {
                    _visibleDirections.Add((transition.fromStateName, transition.toStateName));
                }
            }

            return transitions;
        }

        /// <summary>使用过渡定义中的端点名称取得当前绘制线段。</summary>
        private Vector3[] GetTransitionPoints(FsmTransitionData data)
        {
            return data == null ? null : GetTransitionPoints(data.fromStateName, data.toStateName,
                _visibleDirections.Contains((data.toStateName, data.fromStateName)));
        }

        /// <summary>返回绘制和命中共用的叠加层局部路径，数组供当前调用期间使用。</summary>
        private Vector3[] GetTransitionPoints(string fromStateName, string toStateName, bool separateDirections = false)
        {
            FsmNodeView fromNode = Graph?.GetNode(fromStateName);
            FsmNodeView toNode = Graph?.GetNode(toStateName);

            if (fromNode == null || toNode == null || !(fromNode.layout.width > 0) || !(toNode.layout.width > 0))
            {
                return null;
            }

            Vector2 from = GetNodeViewPosition(fromNode);
            if (fromNode == toNode)
            {
                // 工厂拒绝创建自环，仍为已有配置中的自环提供可见且可选的路径。
                Rect nodeBounds = this.WorldToLocal(fromNode.worldBound);
                float bottom = nodeBounds.yMax + 10f;
                _loopPoints[0] = from + new Vector2(10f, 0f);
                _loopPoints[1] = new Vector2(from.x + 15f, nodeBounds.yMax);
                _loopPoints[2] = new Vector2(from.x + 10f, bottom);
                _loopPoints[3] = new Vector2(from.x - 10f, bottom);
                _loopPoints[4] = new Vector2(from.x - 15f, nodeBounds.yMax);
                _loopPoints[5] = from - new Vector2(10f, 0f);
                return _loopPoints;
            }

            Vector2 to = GetNodeViewPosition(toNode);
            Vector2 delta = to - from;
            if (delta == Vector2.zero)
            {
                return null;
            }

            Vector2 direction = delta.normalized;
            Vector2 normal = Vector2.Perpendicular(direction);
            if (separateDirections)
            {
                // 两条反向线的中段保持屏幕间距，端部回到节点，缩小后仍能看出连接关系。
                var lead = direction * Mathf.Min(8f, delta.magnitude * 0.25f);
                var lane = normal * DirectionOffset;
                _pairedEdgePoints[0] = from;
                _pairedEdgePoints[1] = from + lead + lane;
                _pairedEdgePoints[2] = to - lead + lane;
                _pairedEdgePoints[3] = to;
                return _pairedEdgePoints;
            }

            Vector2 offset = normal * (DirectionOffset * EdgeSizeMultiplier);
            _edgePoints[0] = from + offset;
            _edgePoints[1] = to + offset;
            return _edgePoints;
        }

        private Vector2 GetNodeViewPosition(FsmNodeView node)
        {
            // localBound 已包含节点的父空间变换，面板边界只需转换到叠加层一次。
            return this.WorldToLocal(node.worldBound.center);
        }

        /// <summary>取得叠加层局部箭头中心，可用 LocalToWorld 映射为面板输入位置。</summary>
        internal bool TryGetTransitionArrowPosition(FsmTransitionData transition, out Vector2 position)
        {
            GetVisibleTransitions();
            Vector3[] points = GetTransitionPoints(transition);
            if (points == null)
            {
                position = default;
                return false;
            }

            position = GetArrowCenter(points);
            return true;
        }

        private static Vector3 GetArrowCenter(Vector3[] edgePoints)
        {
            int index = (edgePoints.Length - 1) / 2;
            return (edgePoints[index] + edgePoints[index + 1]) * 0.5f;
        }

        private void DrawArrow(Vector3[] edgePoints, float arrowSize, float outlineWidth)
        {
            int index = (edgePoints.Length - 1) / 2;
            Vector3 direction = (edgePoints[index + 1] - edgePoints[index]).normalized;
            if (direction == Vector3.zero)
            {
                return;
            }

            Vector3 center = GetArrowCenter(edgePoints);
            Vector3 normal = Vector3.Cross(Vector3.forward, direction);
            _arrowPoints[0] = center + direction * arrowSize;
            _arrowPoints[1] = center - direction * arrowSize + normal * arrowSize;
            _arrowPoints[2] = center - direction * arrowSize - normal * arrowSize;
            _arrowPoints[3] = _arrowPoints[0];
            Handles.DrawAAConvexPolygon(_arrowPoints);
            Handles.DrawAAPolyLine(outlineWidth, _arrowPoints);
        }

        /// <summary>用最近一次图输入事件的位置重新命中当前显示层的配置边。</summary>
        /// <returns>最近的过渡；没有命中时为 null。</returns>
        public FsmTransitionData FindClosestTransition()
        {
            return _pointerPanelPosition.HasValue ? FindClosestTransition(_pointerPanelPosition.Value) : null;
        }

        internal FsmTransitionData FindClosestTransition(Vector2 panelPosition)
        {
            return TryGetLocalPointer(panelPosition, out Vector2 localPosition) && Graph.FindNodeAt(panelPosition) == null
                ? FindClosestTransitionLocal(localPosition)
                : null;
        }

        private FsmTransitionData FindClosestTransitionLocal(Vector2 localPosition)
        {
            var transitions = GetVisibleTransitions();
            if (transitions == null)
            {
                return null;
            }

            FsmTransitionData result = null;
            float closestDistance = HitDistance;
            foreach (var transition in transitions)
            {
                Vector3[] edgePoints = GetTransitionPoints(transition);
                if (edgePoints == null)
                {
                    continue;
                }

                for (int i = 1; i < edgePoints.Length; i++)
                {
                    float distance = HandleUtility.DistancePointLine(localPosition, edgePoints[i - 1], edgePoints[i]);
                    if (distance < closestDistance)
                    {
                        closestDistance = distance;
                        result = transition;
                    }
                }
            }

            return result;
        }

        private bool TryGetLocalPointer(Vector2 panelPosition, out Vector2 localPosition)
        {
            if (Graph == null || panel == null || (Graph.Window != null && !Graph.Window.IsCanvasVisible))
            {
                localPosition = default;
                return false;
            }

            localPosition = this.WorldToLocal(panelPosition);
            return ContainsPoint(localPosition);
        }

        internal void SetPointerPosition(Vector2 panelPosition)
        {
            _pointerPanelPosition = panelPosition;
            RefreshPointer();
        }

        internal void RefreshPointer()
        {
            if (!_pointerPanelPosition.HasValue ||
                !TryGetLocalPointer(_pointerPanelPosition.Value, out Vector2 localPosition))
            {
                ClearPointer();
                return;
            }

            Graph.HoverNode = Graph.FindNodeAt(_pointerPanelPosition.Value);
            FsmTransitionData edge = Graph.HoverNode == null ? FindClosestTransitionLocal(localPosition) : null;
            if (edge != CloseTransition || Graph.IsMakingTransition)
            {
                CloseTransition = edge;
                MarkDirtyRepaint();
            }
        }

        internal void ClearPointer()
        {
            _pointerPanelPosition = null;
            if (Graph != null)
            {
                Graph.HoverNode = null;
            }
            if (CloseTransition != null || Graph?.IsMakingTransition == true)
            {
                CloseTransition = null;
                MarkDirtyRepaint();
            }
        }

        /// <summary>更新选中边，独立图通过延迟回调同步检查代理。</summary>
        /// <param name="transition">要选中的过渡，null 表示取消选择。</param>
        public void OnTransitionSelection(FsmTransitionData transition)
        {
            EditorApplication.delayCall -= DelayCallSelection;
            FsmTransitionData previous = Selection;
            Selection = transition;
            if (previous != transition)
            {
                MarkDirtyRepaint();
            }

            if (Graph == null || Graph.Window != null)
            {
                return;
            }

            if (transition != null)
            {
                EditorApplication.delayCall += DelayCallSelection;
            }
            else if (previous != null && FsmTransitionInspectorHelper.Instance.transition == previous)
            {
                FsmTransitionInspectorHelper.Instance.Inspect(Context.Instance.RuntimeFsmController, null);
            }
        }

        /// <summary>预览从来源节点到悬停普通节点或鼠标位置的连线，不创建配置过渡。</summary>
        private void DrawMakeTransition()
        {
            if (!Graph.IsMakingTransition || Graph.MakeTransitionFrom == null || !_pointerPanelPosition.HasValue ||
                !TryGetLocalPointer(_pointerPanelPosition.Value, out Vector2 localPosition))
            {
                return;
            }

            FsmNodeView node = Graph.HoverNode;
            _previewPoints[0] = GetNodeViewPosition(Graph.MakeTransitionFrom);
            _previewPoints[1] = node != null && !node.Data.isBuiltInState ? GetNodeViewPosition(node) : localPosition;
            DrawTransition(_previewPoints, Color.white, false);
        }


        /// <summary>
        /// 为宿主最近记录的过渡绘制一次短暂高亮，不表示过渡仍在执行，也不改变运行时状态。
        /// </summary>
        private void DrawCurrentTransition(FsmTransitionData transition, Vector3[] edgePoints)
        {
            if (Context.Instance.FsmController == null)
            {
                return;
            }

            if (Context.Instance.FsmController.RuntimeFsmController == null)
            {
                return;
            }

            if (Context.Instance.RuntimeFsmController == null)
            {
                return;
            }

            float width = LineWidth;

            if (CloseTransition == transition)
            {
                width *= 1.5f;
            }

            int index = Context.Instance.FsmController.RuntimeFsmController.IndexOf(Context.Instance.RuntimeFsmController);

            FsmTransition currentTransition = Context.Instance.FsmController.GetCurrentTransition(index);
            if (currentTransition == null)
            {
                //lastRealTime = Time.realtimeSinceStartup;
                return;
            }
            if (!transition.Key.Equals(currentTransition.Data.Key))
            {
                return;
            }

            if (_currentChangeTransition != currentTransition.Data)
            {
                _currentChangeTransition = currentTransition.Data;
                _currentChangeTransitionTimer = 0;
            }

            if (_currentChangeTransition.Key.Equals(currentTransition.Data.Key) && _currentChangeTransitionTimer >= 1)
            {
                //lastRealTime = Time.realtimeSinceStartup;
                return;
            }

            FsmStateNodeData from = Context.Instance.RuntimeFsmController.GetStateNodeData(_currentChangeTransition.fromStateName);

            if (from == null || from.Parent != Context.Instance.LayerParent)
            {
                _currentChangeTransitionTimer = 1;
                //lastRealTime = Time.realtimeSinceStartup;
                return;
            }


            _currentChangeTransitionTimer += _deltaTime * 3;

            DrawTransitionProgress(edgePoints, width, _currentChangeTransitionTimer);

        }

        /// <summary>检测浏览父层的当前节点由存在变为空，临时绘制到 Up 节点的退出提示并按时间清除。</summary>
        private void DrawStateExitTransition()
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }

            if (!Application.isPlaying)
            {
                return;
            }

            if (Context.Instance.FsmController == null)
            {
                return;
            }

            if (Context.Instance.FsmController.RuntimeFsmController == null)
            {
                return;
            }

            if (Context.Instance.RuntimeFsmController == null)
            {
                return;
            }

            float width = LineWidth;

            int index = Context.Instance.FsmController.RuntimeFsmController.IndexOf(Context.Instance.RuntimeFsmController);
            FsmStateNode stateNode = Context.Instance.FsmController.GetCurrentStateInfo(index, Context.Instance.LayerParent);

            if (_currentState != null && stateNode == null)
            {
                _isStateExiting = true;
                _exitStateParent = _currentState.Data.Parent;
                _exitStateName = _currentState.Data.name;
                _exitStateTimer = 0;

                List<FsmStateNodeData> nodes = Context.Instance.GetCurrentShowStateNodeData();

                if (nodes != null)
                {
                    foreach (var item in nodes)
                    {
                        if (item.isBuiltInState && item.builtInStateName.Equals(FsmConst.Up))
                        {
                            _exitStateToName = item.name;
                            break;
                        }
                    }
                }

            }

            if (_isStateExiting)
            {
                _exitStateTimer += Time.unscaledDeltaTime * 3;

                Vector3[] edgePoints = GetTransitionPoints(_exitStateName, _exitStateToName);

                if (edgePoints != null)
                {
                    DrawTransitionProgress(edgePoints, width, _exitStateTimer);
                }

                if (_exitStateTimer >= 1 || !_exitStateParent.Equals(Context.Instance.LayerParent))
                {
                    _isStateExiting = false;
                    _exitStateParent = null;
                    _exitStateName = null;
                    _exitStateToName = null;
                    _exitStateTimer = 0;
                }
            }
            _currentState = stateNode;

        }

        private static void DrawTransitionProgress(Vector3[] edgePoints, float width, float progress)
        {
            Handles.color = SelectedEdgeColor;
            float segmentProgress = Mathf.Clamp01(progress) * (edgePoints.Length - 1);
            for (int i = 0; i < edgePoints.Length - 1 && i < segmentProgress; i++)
            {
                Handles.DrawAAPolyLine(width, edgePoints[i],
                    Vector3.Lerp(edgePoints[i], edgePoints[i + 1], segmentProgress - i));
            }
        }

        /// <summary>将当前边选择交给检查代理，代理再次验证其是否仍属于当前配置。</summary>
        private void DelayCallSelection()
        {
            if (panel != null && Graph != null && Graph.Window == null)
            {
                FsmTransitionInspectorHelper.Instance.Inspect(Context.Instance.RuntimeFsmController, Selection);
            }
        }

    }

}
