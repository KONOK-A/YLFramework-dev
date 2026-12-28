using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.StateMachine;
using YLFramework.Editor.Common;
using TargetIssue = YLFramework.Editor.StateMachine.FsmTransitionFactory.TargetIssue;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>以 Handles 绘制过渡边、默认入口和运行时切换提示，同时提供边命中及检查选择。</summary>
    public class FsmTransitionBackground : ImmediateModeElement
    {
        private const float HitDistance = 10f;
        private float LineWidth => Mathf.Clamp(Graph.scale * 2.25f, 1.25f, 2.6f) * EditorGUIUtility.pixelsPerPoint;

        private FsmStateGraphView Graph => parent as FsmStateGraphView;

        private Vector2? _pointerPanelPosition;

        private static readonly CustomStyleProperty<Color> _edge = new("--fsm-edge");
        private static readonly CustomStyleProperty<Color> _hover = new("--fsm-edge-hover");
        private static readonly CustomStyleProperty<Color> _selected = new("--fsm-edge-selected");
        private static readonly CustomStyleProperty<Color> _entry = new("--fsm-edge-entry");
        private static readonly CustomStyleProperty<Color> _progress = new("--fsm-edge-progress");
        private static readonly CustomStyleProperty<Color> _blocked = new("--fsm-edge-blocked");
        private Color _blockedColor;
        private Color _edgeColor;
        private Color _hoverColor;
        private Color _selectedColor;
        private Color _entryColor;
        private Color _progressColor;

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

        private readonly List<FsmTransitionPath> _paths = new();
        private readonly FsmTransitionPath _preview = new();
        private readonly Vector3[] _entryDash = new Vector3[2];
        private readonly Vector3[] _arrowOutline = new Vector3[3];
        private readonly Vector3[] _triangle = new Vector3[3];
        private readonly HashSet<(string From, string To)> _visibleDirections = new();
        private static readonly CustomStyleProperty<Color> _plate = new("--fsm-plate");
        private static readonly CustomStyleProperty<Color> _activePlate = new("--fsm-active-plate");
        private static readonly CustomStyleProperty<Color> _plateLine = new("--fsm-plate-line");
        private static readonly CustomStyleProperty<Color> _pin = new("--fsm-pin");
        private static readonly CustomStyleProperty<Color> _pinStroke = new("--fsm-pin-stroke");
        private Color _plateColor;
        private Color _activePlateColor;
        private Color _plateLineColor;
        private Color _pinColor;
        private Color _pinStrokeColor;
        private bool _hasEntry;
        private bool _captionScheduled;
        private bool _refreshScheduled;
        private bool _showConditions = true;
        internal IReadOnlyList<FsmTransitionPath> Paths => _paths;

        internal bool ShowConditions
        {
            get => _showConditions;
            set
            {
                if (_showConditions == value)
                {
                    return;
                }
                _showConditions = value;
                foreach (var path in _paths)
                {
                    path.CaptionBounds = Rect.zero;
                }
                RefreshPointer();
                if (value && _pointerPanelPosition.HasValue)
                {
                    // 同一帧关开时旧标签可能还在，仍需重新确认它的布局与命中。
                    RequestCaptionLayout();
                }
                MarkDirtyRepaint();
            }
        }

        // 图中的线位于节点下方。只让贴边的端口跨过节点边框，交互仍由 GraphView 处理。
        internal VisualElement Ports
        {
            get;
        }

        private sealed class PortLayer : ImmediateModeElement
        {
            private readonly FsmTransitionBackground _edges;

            internal PortLayer(FsmTransitionBackground edges)
            {
                _edges = edges;
                pickingMode = PickingMode.Ignore;
                this.StretchToParentSize();
            }

            protected override void ImmediateRepaint()
            {
                if (Event.current.type == EventType.Repaint && _edges.Graph != null)
                {
                    _edges.DrawPorts();
                }
            }
        }

        private const double HighlightDurationSeconds = 1.0 / 3.0;
        private FsmTransitionData _currentChangeTransition;
        private double _transitionStartedAt;
        private float _currentChangeTransitionTimer;
        private FsmStateNodeData _currentState;
        private FsmStateNodeData _exitingState;
        private double _exitStartedAt;

        /// <summary>为状态图创建绘制层。应直接挂在 <see cref="FsmStateGraphView"/> 下，脱离面板时取消延迟选择。</summary>
        public FsmTransitionBackground()
        {
            Ports = new PortLayer(this);
            AddToClassList("yl-fsm-edges");
            RegisterCallback<CustomStyleResolvedEvent>(evt =>
            {
                var palette = evt.customStyle;
                palette.TryGetValue(_blocked, out _blockedColor);
                palette.TryGetValue(_edge, out _edgeColor);
                palette.TryGetValue(_hover, out _hoverColor);
                palette.TryGetValue(_selected, out _selectedColor);
                palette.TryGetValue(_entry, out _entryColor);
                palette.TryGetValue(_progress, out _progressColor);
                palette.TryGetValue(_plate, out _plateColor);
                palette.TryGetValue(_activePlate, out _activePlateColor);
                palette.TryGetValue(_plateLine, out _plateLineColor);
                palette.TryGetValue(_pin, out _pinColor);
                palette.TryGetValue(_pinStroke, out _pinStrokeColor);
                MarkDirtyRepaint();
            });
            RegisterCallback<DetachFromPanelEvent>(_ => EditorApplication.delayCall -= DelayCallSelection);
        }

        /// <summary>在叠加层局部坐标内重绘配置边、合成入口边和连线预览。</summary>
        /// <exception cref="InvalidOperationException">重绘时父元素不是状态图视图。</exception>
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

            var context = Context.Instance;
            var host = Application.isPlaying ? context.FsmController : null;
            var controller = context.RuntimeFsmController;
            int index = host && controller ? host.RuntimeFsmController.IndexOf(controller) : -1;
            double now = EditorApplication.timeSinceStartup;
            var recent = index >= 0 ? host.GetCurrentTransition(index)?.Data : null;
            bool active = index >= 0 && host.isActiveAndEnabled;
            bool highlight = UpdateTransitionHighlight(recent, now) && active;

            using (new Handles.DrawingScope(Matrix4x4.identity))
            {
                PreparePaths();
                foreach (var path in _paths)
                {
                    path.CaptionBounds = Rect.zero;
                    if (!IntersectsViewport(path))
                    {
                        continue;
                    }
                    bool focused = IsEmphasized(path.Edge);
                    Handles.color = focused ? _selectedColor : IsHovered(path.Edge) ? _hoverColor : _edgeColor;
                    Handles.DrawAAPolyLine(focused ? LineWidth * 1.4f : LineWidth, path.Points);
                    if (highlight && path.Edge == recent)
                    {
                        DrawTransitionProgress(path, _currentChangeTransitionTimer);
                    }
                }

                string upName = null;
                FsmNodeView entry = null;
                FsmNodeView target = null;
                bool conflict = false;
                foreach (var node in Graph.StateNodes.Values)
                {
                    if (node.Data.IsEntryState)
                    {
                        entry = node;
                    }
                    else if (node.Data.IsUpState)
                    {
                        upName = node.Data.name;
                    }
                    else if (node.Data.isDefaultState && !node.Data.isBuiltInState)
                    {
                        conflict |= target != null;
                        target = node;
                    }
                }
                _hasEntry = !conflict && entry != null && target != null && DrawEntry(entry, target);
                // 所有线和运行反馈都在方向标下方。圆标重叠时按相反顺序拾取。
                foreach (var path in _paths)
                {
                    if (IntersectsViewport(path))
                    {
                        bool focused = IsEmphasized(path.Edge);
                        var rim = focused || IsHovered(path.Edge) ? _selectedColor : _plateLineColor;
                        DrawArrow(path, rim, focused);
                    }
                }
                UpdateCaptions(controller);
                DrawMakeTransition();

                if (active)
                {
                    string parentLayer = context.LayerParent;
                    var state = host.GetCurrentStateInfo(index, parentLayer)?.Data;
                    var exiting = GetExitingState(state, parentLayer, now, out float progress);
                    if (exiting != null && Graph.GetNode(exiting.name) is { } from && from.Data == exiting &&
                        Graph.GetNode(upName) is { } up)
                    {
                        _preview.Build(this.WorldToLocal(from.BodyBounds), this.WorldToLocal(up.BodyBounds),
                            Graph.scale, paired: false, loop: false);
                        DrawTransitionProgress(_preview, progress);
                    }
                }
                else
                {
                    _currentState = null;
                    _exitingState = null;
                }
            }
        }

        internal static string ConditionCaption(RuntimeFsmController owner, FsmTransitionData edge) =>
            FormatConditions(owner, edge, compact: true);

        internal static string ConditionDetails(RuntimeFsmController owner, FsmTransitionData edge) =>
            FormatConditions(owner, edge, compact: false);

        private static string FormatConditions(RuntimeFsmController owner, FsmTransitionData edge, bool compact)
        {
            if (FsmTransitionInspector.MissingGroups(edge))
            {
                return compact ? "条件缺失" : DescribeConditions(edge);
            }
            int count = edge.conditions.Count;
            int groups = count == 0 ? 0 : 1;
            foreach (var group in edge.groupConditions)
            {
                if (group.conditions.Count > 0)
                {
                    groups++;
                    count += group.conditions.Count;
                }
            }
            if (count == 0)
            {
                return compact && !edge.autoSwitch ? "未设条件" : DescribeConditions(edge);
            }

            // 单项直接返回。只有明确需要多项全文时才拼接，空组不参与过渡判断。
            var text = !compact && count > 1 ? new StringBuilder() : null;
            for (int group = -1; group < edge.groupConditions.Count; group++)
            {
                var conditions = group < 0 ? edge.conditions : edge.groupConditions[group].conditions;
                if (conditions.Count == 0)
                {
                    continue;
                }
                bool wrap = groups > 1 && conditions.Count > 1;
                if (text?.Length > 0)
                {
                    text.Append(" || ");
                }
                if (wrap)
                {
                    text?.Append('(');
                }
                for (int i = 0; i < conditions.Count; i++)
                {
                    var item = conditions[i];
                    var parameter = StateMachineEditorTools.UniqueParameter(owner, item?.parameterName);
                    if (parameter == null || FsmCondition.GetCompare(item.compareType) == null ||
                        float.IsNaN(item.targetValue) || float.IsInfinity(item.targetValue))
                    {
                        return "检查条件";
                    }
                    if (count == 1)
                    {
                        return FsmConditionInspector.ComparisonText(item, parameter.parameterType, compact);
                    }
                    if (i > 0)
                    {
                        text?.Append(" && ");
                    }
                    text?.Append(FsmConditionInspector.ComparisonText(item, parameter.parameterType));
                }
                if (wrap)
                {
                    text?.Append(')');
                }
            }
            return text?.ToString() ?? (groups > 1 ? $"{groups} 组条件" : $"{count} 个条件");
        }

        // 基础组增删会立即保存，下一帧资产脏计数可能已恢复。画布与详情同时核对列表结构。
        internal static (int Dirty, int BaseCount, int GroupCount) ConditionRevision(FsmTransitionData edge, int dirty) =>
            (dirty, edge?.conditions?.Count ?? -1, edge?.groupConditions?.Count ?? -1);

        // 文本用真实的 UI Toolkit 布局。不同 Editor 的即时文本坐标与 Handles 原点有差异。
        private void UpdateCaptions(RuntimeFsmController owner)
        {
            bool visible = _showConditions && Graph.scale >= .75f && !Graph.IsMakingTransition &&
                panel.GetCapturingElement(PointerId.mousePointerId) == null;
            int version = owner ? EditorUtility.GetDirtyCount(owner) : 0;
            int used = 0;
            foreach (var path in _paths)
            {
                if (!visible || path.Length <= 110 || !contentRect.Contains(path.Center))
                {
                    continue;
                }

                var revision = ConditionRevision(path.Edge, version);
                if (path.CaptionFor != path.Edge || path.Version != revision)
                {
                    path.CaptionFor = path.Edge;
                    path.Version = revision;
                    path.Caption = ConditionCaption(owner, path.Edge);
                }
                if (used >= childCount || this[used] is not Label label || label.text != path.Caption)
                {
                    RequestCaptionLayout();
                    used++;
                    continue;
                }

                var size = label.layout.size;
                if (size.x > 0 && size.x <= 200 && size.y > 0)
                {
                    bool horizontal = Mathf.Abs(path.Tangent.x) > Mathf.Abs(path.Tangent.y);
                    var side = horizontal ? new Vector2(0, -Mathf.Sign(path.Tangent.x)) :
                        new Vector2(-Mathf.Sign(path.Tangent.y), 0);
                    float slope = horizontal ? Mathf.Abs(path.Tangent.y) : Mathf.Abs(path.Tangent.x);
                    float gap = path.Radius + 4 + slope * (horizontal ? size.x : size.y) * .5f;
                    var center = path.Center + side * gap + Vector2.Scale(side, size) * .5f;
                    var rect = new Rect(center - size * .5f, size);
                    if (HasCaptionRoom(rect))
                    {
                        path.CaptionBounds = rect;
                    }
                }

                if (!label.style.left.value.value.Equals(path.CaptionBounds.x) ||
                    !label.style.top.value.value.Equals(path.CaptionBounds.y) ||
                    label.visible != (path.CaptionBounds.width > 0) ||
                    label.ClassListContains("yl-fsm-highlight") != IsEmphasized(path.Edge))
                {
                    RequestCaptionLayout();
                }
                used++;
            }
            if (used != childCount)
            {
                RequestCaptionLayout();
            }
        }

        private void RequestCaptionLayout()
        {
            if (_captionScheduled)
            {
                return;
            }
            _captionScheduled = true;
            schedule.Execute(ApplyCaptionLayout);
        }

        private void ApplyCaptionLayout()
        {
            _captionScheduled = false;
            int used = 0;
            if (_showConditions && Graph != null && Graph.scale >= .75f && !Graph.IsMakingTransition &&
                panel.GetCapturingElement(PointerId.mousePointerId) == null)
            {
                foreach (var path in _paths)
                {
                    if (path.Length <= 110 || path.Caption == null || !contentRect.Contains(path.Center))
                    {
                        continue;
                    }
                    if (used == childCount)
                    {
                        var text = new Label { enableRichText = false, pickingMode = PickingMode.Ignore };
                        text.AddToClassList("yl-fsm-caption");
                        Add(text);
                    }
                    var label = (Label)this[used++];
                    path.CaptionLabel = label;
                    label.text = path.Caption;
                    label.style.left = path.CaptionBounds.x;
                    label.style.top = path.CaptionBounds.y;
                    label.visible = path.CaptionBounds.width > 0;
                    label.EnableInClassList("yl-fsm-highlight", IsEmphasized(path.Edge));
                }
            }
            while (childCount > used)
            {
                RemoveAt(childCount - 1);
            }
            RefreshPointerAfterLayout();
            MarkDirtyRepaint();
        }

        private bool HasCaptionRoom(Rect rect)
        {
            rect.xMin -= 3;
            rect.xMax += 3;
            rect.yMin -= 3;
            rect.yMax += 3;
            if (!contentRect.Contains(rect.min) || !contentRect.Contains(rect.max))
            {
                return false;
            }
            foreach (var node in Graph.StateNodes.Values)
            {
                if (rect.Overlaps(this.WorldToLocal(node.BodyBounds)))
                {
                    return false;
                }
            }
            foreach (var path in _paths)
            {
                if (rect.Overlaps(path.CaptionBounds) ||
                    new Rect(path.Center - Vector2.one * path.Radius, Vector2.one * (2 * path.Radius)).Overlaps(rect))
                {
                    return false;
                }
                if (path.Bounds.Overlaps(rect) && path.Crosses(rect))
                {
                    return false;
                }
            }
            return !_hasEntry || !FsmTransitionPath.Crosses(rect, _entryStart, _entryEnd);
        }

        // 路径仍可用于取景和精确查询。屏外则不提交 Handles 的多段线、圆标与端口。
        private bool IntersectsViewport(FsmTransitionPath path)
        {
            const float Padding = 14;
            var bounds = path.Bounds;
            var view = contentRect;
            return bounds.xMax >= -Padding && bounds.xMin <= view.width + Padding &&
                bounds.yMax >= -Padding && bounds.yMin <= view.height + Padding;
        }

        private bool IsHovered(FsmTransitionData edge) => !Graph.IsMakingTransition && edge == Hovered;

        // 有选中边时，其他边的悬浮只提亮线和外圈，实心标记保留给删除操作的目标。
        private bool IsEmphasized(FsmTransitionData edge) => Selection != null ? edge == Selection : IsHovered(edge);

        private void DrawArrow(FsmTransitionPath path, Color rim, bool focused)
        {
            var center = path.Center;
            var direction = path.Tangent;
            float r = path.Radius;
            Disk(center, r + 1, rim);
            Disk(center, r, focused ? _activePlateColor : _plateColor);
            float scale = r * .54f;
            var normal = Vector2.Perpendicular(direction);
            var tail = center - direction * scale;
            _triangle[0] = center + direction * scale;
            _triangle[1] = center + normal * (scale * .8f);
            _triangle[2] = center - normal * (scale * .8f);
            Handles.color = focused ? Color.white : _hoverColor;
            Handles.DrawAAConvexPolygon(_triangle);
            _entryDash[0] = tail;
            _entryDash[1] = center + direction;
            Handles.DrawAAPolyLine(2.2f * EditorGUIUtility.pixelsPerPoint, _entryDash);
        }

        private static void Disk(Vector2 position, float radius, Color color)
        {
            Handles.color = color;
            Handles.DrawSolidDisc(position, Vector3.forward, radius);
        }

        private void DrawPorts()
        {
            using (new Handles.DrawingScope(Matrix4x4.identity))
            {
                foreach (var path in _paths)
                {
                    if (!IntersectsViewport(path))
                    {
                        continue;
                    }
                    var color = IsEmphasized(path.Edge) ? _selectedColor : _pinColor;
                    Socket(path.Points[0], color);
                    Socket(path.Points[^1], color);
                }
                if (_hasEntry)
                {
                    Socket(_entryStart, _entryColor);
                    Socket(_entryEnd, _entryColor);
                }
            }

            void Socket(Vector2 point, Color tint)
            {
                float radius = Mathf.Clamp(4 * Graph.scale, 1.25f, 5.5f);
                Disk(point, radius + 1.3f, _pinStrokeColor);
                Disk(point, radius, tint);
            }
        }

        private Vector2 _entryStart;
        private Vector2 _entryEnd;

        private bool DrawEntry(FsmNodeView from, FsmNodeView to)
        {
            Vector2 direction = (to.BodyBounds.center - from.BodyBounds.center).normalized;
            _entryStart = this.WorldToLocal(from.BorderPoint(Vector2.zero, direction));
            _entryEnd = this.WorldToLocal(to.BorderPoint(Vector2.zero, -direction));
            float distance = Vector2.Dot(_entryEnd - _entryStart, direction);
            if (distance < 1)
            {
                return false;
            }

            Handles.color = _entryColor;
            float arrow = Mathf.Min(Mathf.Clamp(Graph.scale * 4.5f, 3, 6), distance * .25f);
            var normal = Vector2.Perpendicular(direction) * arrow;
            var mid = (_entryStart + _entryEnd) * .5f;
            int count = Mathf.Clamp(Mathf.RoundToInt(distance / 11f), 1, 160);
            float step = distance / count;
            for (int i = 0; i < count; i++)
            {
                _entryDash[0] = _entryStart + direction * (i * step);
                _entryDash[1] = _entryDash[0] + (Vector3)(direction * (.52f * step));
                Handles.DrawAAPolyLine(LineWidth, _entryDash);
            }
            _arrowOutline[0] = mid + normal - direction * arrow;
            _arrowOutline[1] = mid + direction * arrow;
            _arrowOutline[2] = mid - normal - direction * arrow;
            Handles.DrawAAPolyLine(LineWidth, _arrowOutline);
            return true;
        }

        private List<FsmTransitionData> GetVisibleTransitions()
        {
            var transitions = Context.Instance.GetCurrentShowTransitionData();
            _visibleDirections.Clear();
            if (transitions != null)
            {
                foreach (var transition in transitions)
                {
                    if (transition != null)
                    {
                        _visibleDirections.Add((transition.fromStateName, transition.toStateName));
                    }
                }
            }

            return transitions;
        }

        // 按顺序复用采样区，不按索引持有旧选择。首次取景可能早于布局，此时从卡片投影计算边界。
        private void PreparePaths(float fitZoom = 0)
        {
            var edges = GetVisibleTransitions();
            int used = 0;
            float zoom = fitZoom > 0 ? fitZoom : Graph.scale;
            if (edges != null)
            {
                foreach (var edge in edges)
                {
                    if (edge == null || Graph.GetNode(edge.fromStateName) is not { } from ||
                        Graph.GetNode(edge.toStateName) is not { } to)
                    {
                        continue;
                    }
                    if (used == _paths.Count)
                    {
                        _paths.Add(new FsmTransitionPath());
                    }
                    var path = _paths[used];
                    if (path.Edge != edge)
                    {
                        path.CaptionBounds = Rect.zero;
                        path.Edge = edge;
                    }
                    path.Build(Project(from), Project(to), zoom,
                        _visibleDirections.Contains((edge.toStateName, edge.fromStateName)), from == to);
                    if (path.Length > 0)
                    {
                        used++;
                    }
                }
            }
            if (used < _paths.Count)
            {
                _paths.RemoveRange(used, _paths.Count - used);
            }

            Rect Project(FsmNodeView node)
            {
                if (fitZoom <= 0)
                {
                    return this.WorldToLocal(node.BodyBounds);
                }
                var rect = node.DisplayRect;
                return new Rect(rect.position * zoom, rect.size * zoom);
            }
        }

        internal void IncludeOuterEdges(float zoom, ref Vector2 min, ref Vector2 max)
        {
            PreparePaths(zoom);
            foreach (var path in _paths)
            {
                var radius = Vector2.one * (path.Radius + 1);
                min = Vector2.Min(min, Vector2.Min(path.Bounds.min, path.Center - radius) / zoom);
                max = Vector2.Max(max, Vector2.Max(path.Bounds.max, path.Center + radius) / zoom);
            }
        }

        /// <summary>用最近一次图输入事件的位置重新命中当前显示层的配置边。</summary>
        /// <returns>与指针距离小于 10 个局部单位的最近配置边。没有有效指针位置或未命中时返回 null，不包含合成入口边。</returns>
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
            PreparePaths();
            FsmTransitionData result = null;
            float closest = HitDistance;
            foreach (var path in _paths)
            {
                float distance = path.Distance(localPosition, closest);
                if (distance < closest || (distance == closest && result != null && path.Edge == CloseTransition))
                {
                    closest = distance;
                    result = path.Edge;
                }
            }
            return result;
        }

        internal FsmTransitionData HitVisibleTransition(Vector2 panelPosition)
        {
            if (!TryGetLocalPointer(panelPosition, out var point) || Graph.FindNodeAt(panelPosition) != null)
            {
                return null;
            }
            var closest = FindClosestTransitionLocal(point);
            return VisibleDecoration(point) ?? closest;
        }

        // 文字和圆标属于界面热区。公开的近线查询仍然只看原来的十点距离。
        private FsmTransitionData VisibleDecoration(Vector2 point)
        {
            for (int i = _paths.Count - 1; i >= 0; i--)
            {
                var path = _paths[i];
                // 坐标变换至下一次布局之间，只有仍在实际标签范围内的点才能提交。
                if ((_showConditions && path.CaptionBounds.Contains(point) &&
                    path.CaptionLabel is { visible: true } label && label.parent == this && label.layout.Contains(point)) ||
                    (path.Center - point).sqrMagnitude <= path.Radius * path.Radius)
                {
                    return path.Edge;
                }
            }
            return null;
        }

        internal FsmTransitionData Hovered
        {
            get; private set;
        }

        internal void Highlight(FsmTransitionData edge)
        {
            if (Hovered == edge)
            {
                return;
            }
            EmphasizeEndpoints(Hovered, false);
            Hovered = edge;
            EmphasizeEndpoints(edge, true);
            Graph?.Window?.HighlightTransitionRow(edge);
            MarkDirtyRepaint();
        }

        private void EmphasizeEndpoints(FsmTransitionData edge, bool active)
        {
            if (edge == null || Graph == null)
            {
                return;
            }
            Graph.GetNode(edge.fromStateName)?.EnableInClassList("yl-fsm-related", active);
            Graph.GetNode(edge.toStateName)?.EnableInClassList("yl-fsm-related", active);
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

        // 视口变换与标签排版可能在同一帧完成。只重查画布指针，保留来自侧栏的悬浮。
        internal void RefreshPointerAfterLayout()
        {
            if (!_refreshScheduled && _pointerPanelPosition.HasValue)
            {
                _refreshScheduled = true;
                schedule.Execute(() =>
                {
                    _refreshScheduled = false;
                    RefreshPointer();
                });
            }
        }

        private void RefreshPointer()
        {
            if (!_pointerPanelPosition.HasValue)
            {
                return;
            }
            if (!TryGetLocalPointer(_pointerPanelPosition.Value, out Vector2 localPosition))
            {
                ClearPointer();
                return;
            }

            Graph.HoverNode = Graph.FindNodeAt(_pointerPanelPosition.Value);
            CloseTransition = Graph.HoverNode == null ? FindClosestTransitionLocal(localPosition) : null;
            Highlight(Graph.HoverNode == null && !Graph.IsMakingTransition
                ? VisibleDecoration(localPosition) ?? CloseTransition : null);
            if (Graph.IsMakingTransition)
            {
                MarkDirtyRepaint();
            }
        }

        internal void ClearPointer()
        {
            _pointerPanelPosition = null;
            Highlight(null);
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
            var source = Graph.MakeTransitionFrom;
            if (node == source)
            {
                return;
            }
            var finish = node == null ? new Rect(localPosition, Vector2.one) : this.WorldToLocal(node.BodyBounds);
            bool paired = node != null && _visibleDirections.Contains((node.Data.name, source.Data.name));
            _preview.Build(this.WorldToLocal(source.BodyBounds), finish, Graph.scale, paired, loop: false);
            bool valid = node == null || TargetStatus(node) == TargetIssue.None;
            if (_preview.Length > 0)
            {
                Handles.color = valid ? _selectedColor : _blockedColor;
                Handles.DrawAAPolyLine(LineWidth * 1.4f, _preview.Points);
                DrawArrow(_preview, Handles.color, valid);
            }
        }

        private TargetIssue TargetStatus(FsmNodeView target)
        {
            var controller = Context.Instance.RuntimeFsmController;
            var source = Graph.MakeTransitionFrom;
            return Graph.HasCurrentEndpoints(controller, source, target)
                ? FsmTransitionFactory.CheckTarget(controller, source.Data.name, target.Data.name)
                : TargetIssue.Missing;
        }

        internal string PreviewHint()
        {
            string next = Graph.HoverNode == null ? "选择目标状态" : TargetStatus(Graph.HoverNode) switch
            {
                TargetIssue.InvalidNodes => "请检查空节点和重复的端点名称",
                TargetIssue.BuiltIn => "不能连接到内建节点",
                TargetIssue.Same => "请选择其他状态",
                TargetIssue.Duplicate => "已存在同向过渡",
                TargetIssue.None => "单击连接到 " + Graph.HoverNode.Data.DisplayName,
                _ => "目标已变化"
            };
            return next + "  ·  Esc 取消";
        }

        // 绘制层穿透输入。提示由 GraphView 接收，绝不让节点下方的线覆盖节点提示。
        internal void DescribeEdge(TooltipEvent evt)
        {
            if (!_pointerPanelPosition.HasValue || Graph == null || Graph.IsMakingTransition)
            {
                return;
            }
            var position = _pointerPanelPosition.Value;
            var edge = HitVisibleTransition(position);
            if (edge == null)
            {
                return;
            }
            var owner = Context.Instance.RuntimeFsmController;
            evt.tooltip = $"{edge.fromStateName} → {edge.toStateName}\n{ConditionDetails(owner, edge)}";
            evt.rect = new Rect(position - Vector2.one * 5, Vector2.one * 10);
            evt.StopImmediatePropagation();
        }

        internal static string DescribeConditions(FsmTransitionData edge)
        {
            if (FsmTransitionInspector.MissingGroups(edge))
            {
                return "条件数据缺失，请检查过渡详情";
            }

            // 运行时只在所有条件组都为空时使用自动切换标志。
            if (edge.IsEmpty)
            {
                return edge.autoSwitch ? "自动切换" : "未设置条件，未开启自动切换";
            }
            int basic = edge.conditions.Count;
            int extra = edge.groupConditions.Count;
            return extra == 0 ? $"基础条件 {basic} 项" :
                $"基础条件 {basic} 项，附加 {extra} 组（组内全部满足，组间任一）";
        }

        // 两种高亮共用实时时钟。重绘间隔可能比整个动画还长，恢复时先判定是否到期。
        private static float HighlightProgress(double startedAt, double now) =>
            Mathf.Clamp01((float)((now - startedAt) / HighlightDurationSeconds));

        internal bool UpdateTransitionHighlight(FsmTransitionData recent, double now)
        {
            if (_currentChangeTransition != recent)
            {
                _currentChangeTransition = recent;
                _transitionStartedAt = now;
            }
            _currentChangeTransitionTimer = recent == null ? 0f : HighlightProgress(_transitionStartedAt, now);
            return recent != null && _currentChangeTransitionTimer < 1f;
        }

        internal FsmStateNodeData GetExitingState(FsmStateNodeData state, string parentLayer, double now,
            out float progress)
        {
            if (state != null || _exitingState?.Parent != parentLayer)
            {
                _exitingState = null;
            }
            if (state == null && _currentState != null && _currentState.Parent == parentLayer)
            {
                _exitingState = _currentState;
                _exitStartedAt = now;
            }

            _currentState = state;
            progress = _exitingState == null ? 1f : HighlightProgress(_exitStartedAt, now);
            if (progress >= 1f)
            {
                _exitingState = null;
            }
            return _exitingState;
        }

        private void DrawTransitionProgress(FsmTransitionPath path, float progress)
        {
            if (path.Length <= 0)
            {
                return;
            }
            Handles.color = _progressColor;
            float width = LineWidth * 1.55f;
            if (YLEditorInteraction.IsReduced(this))
            {
                Handles.DrawAAPolyLine(width, path.Points);
                return;
            }

            var tip = path.AtDistance(path.Length * Mathf.Clamp01(progress), out int segment);
            var saved = path.Points[segment];
            path.Points[segment] = tip;
            try
            {
                Handles.DrawAAPolyLine(width, segment + 1, path.Points);
            }
            finally
            {
                path.Points[segment] = saved;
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
