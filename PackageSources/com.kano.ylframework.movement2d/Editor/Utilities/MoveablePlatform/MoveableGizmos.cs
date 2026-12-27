using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using YLFramework.Platform2D;

namespace YLFramework.Editor
{
    internal static class MovementSceneLabel
    {
        // 标签布局使用 GUI 点。
        private const float EdgeGap = 6f;
        private const float AnchorGap = 7f;
        private const float LabelGap = 2f;
        private const float HorizontalPadding = 4f;
        private const float VerticalPadding = 1f;
        private static readonly Color _background = new Color(0.09f, 0.11f, 0.13f, 0.78f);
        private static GUIStyle _labelStyle;

        internal static bool TryGetViewport(out Rect viewport)
        {
            viewport = default;
            var view = SceneView.currentDrawingSceneView;
            if (Event.current?.type != EventType.Repaint || !view || !Camera.current)
            {
                return false;
            }

            // Handles 的 GUI 坐标以相机绘制区域的左上角为原点。
            viewport = new Rect(Vector2.zero, view.cameraViewport.size);
            return viewport.width > 0f && viewport.height > 0f;
        }

        internal static bool TryProject(Vector3 point, Rect viewport, out Vector2 anchor)
        {
            var projected = HandleUtility.WorldToGUIPointWithDepth(point);
            anchor = projected;
            return projected.z > 0f && viewport.Contains(anchor);
        }

        internal static void Draw(Vector3 point, string label)
        {
            if (TryGetViewport(out var viewport) && TryProject(point, viewport, out var anchor))
            {
                Draw(viewport, anchor, label);
            }
        }

        internal static void DrawEndpoints(Vector3 start, Vector3 end)
        {
            if (!TryGetViewport(out var viewport))
            {
                return;
            }

            bool hasStart = TryProject(start, viewport, out var startAnchor);
            bool hasEnd = TryProject(end, viewport, out var endAnchor);
            bool startOnLeft = hasStart && hasEnd && startAnchor.x <= endAnchor.x;
            var startRect = hasStart ? Draw(viewport, startAnchor, "起点", startOnLeft) : default;
            if (hasEnd)
            {
                Draw(viewport, endAnchor, "终点", hasStart && !startOnLeft, startRect);
            }
        }

        internal static Rect Draw(Rect viewport, Vector2 anchor, string label, bool preferLeft = false,
            Rect otherLabel = default)
        {
            var content = new GUIContent(label);
            var style = _labelStyle ??= new GUIStyle(EditorStyles.whiteMiniLabel)
            {
                // 中文字形的部分笔画可能被 IMGUI 的文字裁剪框切掉。
                clipping = TextClipping.Overflow,
                wordWrap = false
            };
            Vector2 size = style.CalcSize(content);
            float textWidth = Mathf.Ceil(size.x);
            float textHeight = Mathf.Ceil(size.y);
            float width = textWidth + HorizontalPadding * 2f;
            float height = textHeight + VerticalPadding * 2f;
            float minX = viewport.xMin + EdgeGap;
            float maxX = viewport.xMax - EdgeGap - width;
            float minY = viewport.yMin + EdgeGap;
            float maxY = viewport.yMax - EdgeGap - height;
            if (maxX < minX || maxY < minY)
            {
                return default;
            }

            float left = anchor.x - AnchorGap - width;
            float right = anchor.x + AnchorGap;
            float x = preferLeft ? left : right;
            if (x < minX || x > maxX)
            {
                x = preferLeft ? right : left;
            }

            float above = anchor.y - AnchorGap - height;
            float below = anchor.y + AnchorGap;
            bool fitsAbove = above >= minY;
            var rect = new Rect(Mathf.Clamp(x, minX, maxX), Mathf.Clamp(fitsAbove ? above : below, minY, maxY),
                width, height);
            if (otherLabel.width > 0f && rect.Overlaps(otherLabel))
            {
                rect.y = Mathf.Clamp(fitsAbove ? below : above, minY, maxY);
                if (rect.Overlaps(otherLabel))
                {
                    // 角落里翻转后仍可能相交，沿已有标签上下寻找空位。
                    float beforeOther = otherLabel.yMin - height - LabelGap;
                    rect.y = beforeOther >= minY ? beforeOther : otherLabel.yMax + LabelGap;
                    if (rect.y > maxY)
                    {
                        return default;
                    }
                }
            }

            Handles.BeginGUI();
            try
            {
                EditorGUI.DrawRect(rect, _background);
                GUI.Label(new Rect(rect.x + HorizontalPadding, rect.y + VerticalPadding, textWidth, textHeight), content,
                    style);
            }
            finally
            {
                Handles.EndGUI();
            }

            return rect;
        }
    }
}

namespace YLFramework.Editor.Platform2D
{
    /// <summary>协调本包 Inspector 显式启动的 Scene 编辑，一次只把交互交给一个 Inspector。</summary>
    [InitializeOnLoad]
    internal static class MovementSceneEditing
    {
        private static UnityEditor.Editor _owner;
        private static Component _target;
        private static Action _drawScene;
        private static Action<int> _selectRow;
        private static (int ViewId, int Control, bool Cancelled) _capture;

        static MovementSceneEditing()
        {
            Selection.selectionChanged += FinishIfInvalid;
            EditorApplication.playModeStateChanged += _ => Finish();
            Undo.undoRedoPerformed += () => Select(-1);
            SceneView.beforeSceneGui += MoveableGizmos.ClearPendingLabel;
            SceneView.duringSceneGui += HandleSceneGUI;
        }

        internal static int SelectedIndex { get; private set; } = -1;

        internal static bool CanEdit(Component component) =>
            component && !EditorApplication.isPlayingOrWillChangePlaymode
            && !EditorUtility.IsPersistent(component) && component.gameObject.scene.IsValid()
            && Selection.count == 1 && Selection.activeGameObject == component.gameObject
            && StageUtility.GetStageHandle(component.gameObject) == StageUtility.GetCurrentStageHandle();

        internal static bool IsEditing(UnityEditor.Editor owner) =>
            _drawScene != null && ReferenceEquals(_owner, owner);

        internal static bool IsEditingTarget(Component component) =>
            _drawScene != null && component && _target == component;

        internal static bool CanShowLabels(Component component) => _drawScene != null
            ? IsEditingTarget(component)
            : Selection.activeGameObject == component.gameObject;

        internal static void Begin(UnityEditor.Editor owner, Action drawScene, Action<int> selectRow, int selectedIndex)
        {
            if (!owner || owner.targets.Length != 1 || !(owner.target is Component component) || !CanEdit(component))
            {
                return;
            }

            Finish();
            _owner = owner;
            _target = component;
            _drawScene = drawScene;
            _selectRow = selectRow;
            Select(selectedIndex);
        }

        internal static void Select(UnityEditor.Editor owner, int index)
        {
            if (IsEditing(owner))
            {
                Select(index);
            }
        }

        internal static void Select(Component component, int index)
        {
            if (IsEditingTarget(component) && _owner && _owner.target == component)
            {
                Select(index);
            }
        }

        internal static void ClearSelection(Component component)
        {
            if (IsEditingTarget(component))
            {
                Select(-1);
            }
        }

        internal static void Finish(UnityEditor.Editor owner)
        {
            if (IsEditing(owner))
            {
                Finish();
            }
        }

        internal static void FinishForTarget(Component component)
        {
            if (IsEditingTarget(component))
            {
                Finish();
            }
        }

        private static void Select(int index)
        {
            if (_owner)
            {
                if (SelectedIndex != index && _capture.Control != 0)
                {
                    _capture.Cancelled = true;
                }
                SelectedIndex = index;
                _selectRow(index);
                _owner.Repaint();
                SceneView.RepaintAll();
            }
        }

        private static void FinishIfInvalid()
        {
            // Undo 可能重发当前选区。编辑对象仍有效时，由撤销回调单独清除行选择。
            if (_drawScene != null && (!_owner || _owner.target != _target || !CanEdit(_target)))
            {
                Finish();
            }
        }

        private static void Finish()
        {
            if (_drawScene == null)
            {
                return;
            }

            // 选择变动或 Inspector 停用时可能正在另一个窗口绘制。等原 SceneView 再次处理事件才归还捕获。
            _capture.Cancelled = true;
            Select(-1);
            SelectedIndex = -1;
            _owner = null;
            _target = null;
            _drawScene = null;
            _selectRow = null;
        }

        private static bool TryEndHandleCapture(int viewId, int hotControl, bool focused)
        {
            if (_capture.ViewId != viewId || _capture.Control == 0)
            {
                return false;
            }

            bool ownsControl = _capture.Control == hotControl;
            if (ownsControl && focused && !_capture.Cancelled)
            {
                return false;
            }

            // Unity 已经释放或其他工具已接管时，只丢弃记录。
            _capture = default;
            return ownsControl;
        }

        private static void TrackHandleCapture(int viewId, int before, int after)
        {
            if (before == 0 && after != 0)
            {
                _capture = (viewId, after, false);
            }
            else if (viewId == _capture.ViewId && after != _capture.Control)
            {
                _capture = default;
            }
        }

        private static void HandleSceneGUI(SceneView view)
        {
            var sceneEvent = Event.current;
            var eventType = sceneEvent.type;
            if (eventType == EventType.Repaint)
            {
                MoveableGizmos.DrawPendingLabel(view);
            }
            else if (view.drawGizmos && (eventType is EventType.MouseMove or EventType.MouseEnterWindow
                or EventType.MouseLeaveWindow))
            {
                var selection = Selection.activeGameObject;
                if (selection && (selection.GetComponent<Moveable>() || selection.GetComponent<PlatformCatcher2D>()))
                {
                    view.Repaint();
                }
            }

            FinishIfInvalid();
            if (_capture.Control != 0 &&
                TryEndHandleCapture(view.GetInstanceID(), GUIUtility.hotControl, EditorWindow.focusedWindow == view))
            {
                GUIUtility.hotControl = 0;
                EditorGUIUtility.SetWantsMouseJumping(0);
            }
            if (_drawScene == null)
            {
                return;
            }

            bool isMouseButtonEvent = eventType == EventType.MouseDown || eventType == EventType.MouseDrag
                || eventType == EventType.MouseUp;
            bool isNavigation = isMouseButtonEvent && sceneEvent.button != 0
                || eventType == EventType.MouseDown && (sceneEvent.alt || UnityEditor.Tools.viewToolActive);
            if (!isNavigation)
            {
                int before = GUIUtility.hotControl;
                _drawScene();
                if (isMouseButtonEvent && (eventType == EventType.MouseDown || before != 0))
                {
                    TrackHandleCapture(view.GetInstanceID(), before, GUIUtility.hotControl);
                }
                return;
            }

            // 保留 Unity 控件 ID 的分配顺序，且把导航事件原样交还给 Scene View。
            sceneEvent.type = EventType.Ignore;
            try
            {
                _drawScene();
            }
            finally
            {
                sceneEvent.type = eventType;
            }
        }
    }

    /// <summary>提供路径和线段的只读预览，交互由当前编辑会话绘制。</summary>
    internal static class MoveableGizmos
    {
        private const float HoverRadiusPoints = 12f;
        private static readonly Color _selectedColor = new Color(0.98f, 0.76f, 0.32f);
        private static readonly Color _previewColor = new Color(0.73f, 0.78f, 0.70f, 0.56f);
        private static readonly Color _editColor = new Color(0.36f, 0.86f, 0.74f);
        private static (SceneView View, float DistanceSquared, Vector2 Anchor, int Index, bool IsArea) _pendingLabel;

        internal static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        internal static bool IsFinite(Vector3 point) =>
            IsFinite(point.x) && IsFinite(point.y) && IsFinite(point.z);

        internal static bool DrawSelectionMarker(Vector3 point)
        {
            using var scope = new Handles.DrawingScope(_editColor, Matrix4x4.identity);
            float size = HandleUtility.GetHandleSize(point) * 0.07f;
            return Handles.Button(point, Quaternion.identity, size, size, Handles.DotHandleCap);
        }

        internal static string PathLabel(int index) => $"节点 {index + 1}";

        internal static string AreaLabel(int index) => $"检测线段 {index + 1}";

        internal static void ClearPendingLabel(SceneView view)
        {
            if (_pendingLabel.View == view)
            {
                _pendingLabel = default;
            }
        }

        internal static void DrawPendingLabel(SceneView view)
        {
            if (_pendingLabel.View != view)
            {
                return;
            }

            var pending = _pendingLabel;
            _pendingLabel = default;
            if (MovementSceneLabel.TryGetViewport(out var viewport))
            {
                string text = pending.IsArea ? AreaLabel(pending.Index) : PathLabel(pending.Index);
                MovementSceneLabel.Draw(viewport, pending.Anchor, text);
            }
        }

        private static bool TryGetLabelContext(Component component, int activeIndex, out Rect viewport,
            out Vector2 hoverPoint)
        {
            hoverPoint = default;
            if (!MovementSceneLabel.TryGetViewport(out viewport) || !MovementSceneEditing.CanShowLabels(component))
            {
                return false;
            }

            if (activeIndex >= 0)
            {
                return true;
            }

            hoverPoint = Event.current.mousePosition;
            return EditorWindow.mouseOverWindow == SceneView.currentDrawingSceneView && viewport.Contains(hoverPoint);
        }

        private static void ConsiderLabel(Rect viewport, Vector2 hoverPoint, Vector3 point, int index, int activeIndex,
            bool isArea)
        {
            if ((activeIndex >= 0 && index != activeIndex) || !MovementSceneLabel.TryProject(point, viewport, out var anchor))
            {
                return;
            }

            var view = SceneView.currentDrawingSceneView;
            float distanceSquared = activeIndex >= 0 ? 0f : (anchor - hoverPoint).sqrMagnitude;
            float nearestDistanceSquared = _pendingLabel.View == view ? _pendingLabel.DistanceSquared
                : HoverRadiusPoints * HoverRadiusPoints;
            if (distanceSquared < nearestDistanceSquared)
            {
                // 节点与线段由不同的 Gizmo 回调提供候选，在 Scene GUI 阶段统一显示最近的一个。
                _pendingLabel = (view, distanceSquared, anchor, index, isArea);
            }
        }

        [DrawGizmo(GizmoType.Selected | GizmoType.NonSelected)]
        private static void DrawPath(Moveable moveable, GizmoType type)
        {
            if (!moveable)
            {
                return;
            }

            bool isSelected = Selection.Contains(moveable.gameObject);
            bool isEditing = MovementSceneEditing.IsEditingTarget(moveable);
            using var scope = new Handles.DrawingScope(isSelected ? _selectedColor : _previewColor, Matrix4x4.identity);
            int count = moveable.PositionType switch
            {
                PositionType.Positions => moveable.Positions?.Count ?? 0,
                PositionType.Transforms => moveable.Transforms?.Count ?? 0,
                _ => 0
            };

            bool hasPrevious = false;
            var previous = Vector3.zero;
            for (int index = 0; index < count; index++)
            {
                bool hasPoint = TryGetPathPoint(moveable, index, out var point);
                if (hasPoint && hasPrevious && IsFinite(Vector3.Distance(previous, point)))
                {
                    Handles.DrawLine(previous, point, isSelected ? 2f : 1f);
                }

                hasPrevious = hasPoint;
                previous = point;
            }

            if (!isSelected)
            {
                return;
            }

            int activeIndex = isEditing ? MovementSceneEditing.SelectedIndex : -1;
            bool canShowLabel = TryGetLabelContext(moveable, activeIndex, out var viewport, out var hoverPoint);
            for (int index = 0; index < count; index++)
            {
                if (!TryGetPathPoint(moveable, index, out var point))
                {
                    continue;
                }

                if (!isEditing)
                {
                    DrawPreviewMarker(point);
                }

                if (canShowLabel)
                {
                    ConsiderLabel(viewport, hoverPoint, point, index, activeIndex, isArea: false);
                }
            }
        }

        private static bool TryGetPathPoint(Moveable moveable, int index, out Vector3 point)
        {
            if (moveable.PositionType == PositionType.Positions)
            {
                point = moveable.Positions[index];
                return IsFinite(point);
            }

            var node = moveable.Transforms[index];
            point = node ? node.position : Vector3.zero;
            return node && IsFinite(point);
        }

        [DrawGizmo(GizmoType.Selected | GizmoType.NonSelected)]
        private static void DrawCatcher(PlatformCatcher2D catcher, GizmoType type)
        {
            if (!catcher || !Selection.Contains(catcher.gameObject) || catcher.areas == null)
            {
                return;
            }

            bool isEditing = MovementSceneEditing.IsEditingTarget(catcher);
            int activeIndex = isEditing ? MovementSceneEditing.SelectedIndex : -1;
            bool canShowLabel = TryGetLabelContext(catcher, activeIndex, out var viewport, out var hoverPoint)
                && (activeIndex < 0 || !PlatformCatcher2DInspector.TryGetEndpointMatrices(catcher.transform, out _, out _));
            var matrix = catcher.transform.localToWorldMatrix;
            for (int index = 0; index < catcher.areas.Length; index++)
            {
                if (!TryGetWorldArea(catcher.areas[index], matrix, out var from, out var to))
                {
                    continue;
                }

                bool isActive = index == activeIndex;
                using var scope = new Handles.DrawingScope(isActive ? _editColor : _selectedColor, Matrix4x4.identity);
                Handles.DrawLine(from, to, 2f);
                var point = from * 0.5f + to * 0.5f;
                if (!isEditing)
                {
                    DrawPreviewMarker(point);
                }

                if (canShowLabel)
                {
                    ConsiderLabel(viewport, hoverPoint, point, index, activeIndex, isArea: true);
                }
            }
        }

        private static bool TryGetWorldArea(Area area, Matrix4x4 matrix, out Vector3 from, out Vector3 to)
        {
            from = matrix.MultiplyPoint3x4(area.from);
            to = matrix.MultiplyPoint3x4(area.to);
            return IsFinite(from) && IsFinite(to);
        }

        private static void DrawPreviewMarker(Vector3 point)
        {
            Handles.DotHandleCap(0, point, Quaternion.identity, HandleUtility.GetHandleSize(point) * 0.045f,
                EventType.Repaint);
        }
    }
}
