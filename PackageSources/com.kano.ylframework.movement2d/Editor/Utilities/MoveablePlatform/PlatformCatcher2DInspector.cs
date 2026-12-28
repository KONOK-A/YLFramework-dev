using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using YLFramework.Platform2D;

namespace YLFramework.Editor.Platform2D
{
    /// <summary>编辑平台的局部检测线段，并只读显示最近已完成的检测。</summary>
    [CustomEditor(typeof(PlatformCatcher2D), true, isFallback = true)]
    public class PlatformCatcher2DInspector : UnityEditor.Editor
    {
        private List<SerializedProperty> _extraFields;
        private bool _showExtraFields = true;
        private SerializedProperty _areas;
        private bool _showHits;
        private int _sceneAreaCount;
        private Vector3 _selectedFrom;
        private Vector3 _selectedTo;

        private PlatformCatcher2D Catcher => target as PlatformCatcher2D;

        /// <summary>为播放中的最近命中列表请求持续重绘。</summary>
        /// <returns>处于播放模式且已展开命中列表时返回 true。</returns>
        public override bool RequiresConstantRepaint() => EditorApplication.isPlaying && _showHits;

        private void OnEnable()
        {
            _extraFields = MovementInspectorFields.Collect(serializedObject, typeof(PlatformCatcher2D));
            _areas = serializedObject.FindProperty("areas");
            _areas.isExpanded = true;
        }

        private void OnDisable()
        {
            MovementInspectorFields.Release(_extraFields);
            MovementSceneEditing.Finish(this);
            _areas?.Dispose();
        }

        /// <summary>绘制局部检测线段和 Scene 编辑入口，播放时只读取已缓存的命中。</summary>
        public override void OnInspectorGUI()
        {
            if (!Catcher)
            {
                return;
            }

            serializedObject.Update();
            EditorGUILayout.PropertyField(_areas, new GUIContent("局部检测线段", _areas.tooltip), true);
            if (_areas.isExpanded)
            {
                DrawSceneEditButton();
            }
            else
            {
                MovementSceneEditing.Finish(this);
            }

            MovementInspectorFields.Draw(_extraFields, ref _showExtraFields);
            if (serializedObject.ApplyModifiedProperties())
            {
                SceneView.RepaintAll();
            }

            if (EditorApplication.isPlaying)
            {
                EditorGUILayout.Space();
                DrawHits();
            }
        }

        private void DrawSceneEditButton()
        {
            bool hasInverse = TryGetEndpointMatrices(Catcher.transform, out _, out _);
            if (!hasInverse)
            {
                MovementSceneEditing.Finish(this);
                EditorGUILayout.HelpBox("当前变换无法反算局部坐标。请检查对象及父级是否有零缩放。", MessageType.Warning);
            }

            bool isEditing = MovementSceneEditing.IsEditing(this);
            using var disabled = new EditorGUI.DisabledScope(
                !isEditing && (!hasInverse || !MovementSceneEditing.CanEdit(Catcher) || _areas.arraySize == 0));
            if (GUILayout.Button(isEditing ? "完成编辑" : "编辑线段"))
            {
                if (isEditing)
                {
                    MovementSceneEditing.Finish(this);
                }
                else
                {
                    _sceneAreaCount = _areas.arraySize;
                    MovementSceneEditing.Begin(this, DrawSceneEditing, RememberArea, -1);
                }
            }
        }

        private void DrawHits()
        {
            _showHits = EditorGUILayout.Foldout(_showHits, "最近检测命中", true);
            if (!_showHits)
            {
                return;
            }

            var hits = Catcher.Contacts;
            if (hits == null || hits.Count == 0)
            {
                EditorGUILayout.LabelField("当前没有命中。");
                return;
            }

            using var disabled = new EditorGUI.DisabledScope(true);
            for (int index = 0; index < hits.Count; index++)
            {
                var hit = hits[index];
                EditorGUILayout.ObjectField($"命中 {index + 1}", hit.collider, typeof(Collider2D), true);
                EditorGUILayout.Vector2Field("命中点", hit.point);
            }
        }

        private void RememberArea(int index)
        {
            if (index >= 0 && index < _areas.arraySize)
            {
                using var area = _areas.GetArrayElementAtIndex(index);
                using var from = area.FindPropertyRelative("from");
                using var to = area.FindPropertyRelative("to");
                _selectedFrom = from.vector3Value;
                _selectedTo = to.vector3Value;
            }
        }

        private bool IsCurrentArea(int index)
        {
            using var area = _areas.GetArrayElementAtIndex(index);
            using var from = area.FindPropertyRelative("from");
            using var to = area.FindPropertyRelative("to");
            return from.vector3Value.Equals(_selectedFrom) && to.vector3Value.Equals(_selectedTo);
        }

        private void DrawSceneEditing()
        {
            serializedObject.Update();
            if (!_areas.isExpanded || !TryGetEndpointMatrices(Catcher.transform, out var toWorld, out var toLocal))
            {
                MovementSceneEditing.Finish(this);
                return;
            }

            var areas = _areas;
            int selected = MovementSceneEditing.SelectedIndex;
            if (areas.arraySize != _sceneAreaCount || selected >= areas.arraySize ||
                (selected >= 0 && !IsCurrentArea(selected)))
            {
                _sceneAreaCount = areas.arraySize;
                MovementSceneEditing.ClearSelection(Catcher);
                selected = -1;
            }

            for (int index = 0; index < areas.arraySize; index++)
            {
                if (index == selected)
                {
                    continue;
                }

                using var area = areas.GetArrayElementAtIndex(index);
                using var from = area.FindPropertyRelative("from");
                using var to = area.FindPropertyRelative("to");
                var fromWorld = toWorld.MultiplyPoint3x4(from.vector3Value);
                var toWorldPoint = toWorld.MultiplyPoint3x4(to.vector3Value);
                if (MoveableGizmos.IsFinite(fromWorld) && MoveableGizmos.IsFinite(toWorldPoint)
                    && MoveableGizmos.DrawSelectionMarker(fromWorld * 0.5f + toWorldPoint * 0.5f))
                {
                    MovementSceneEditing.Select(this, index);
                }
            }

            selected = MovementSceneEditing.SelectedIndex;
            if (selected < 0 || selected >= areas.arraySize)
            {
                return;
            }

            using var element = areas.GetArrayElementAtIndex(selected);
            using var start = element.FindPropertyRelative("from");
            using var end = element.FindPropertyRelative("to");

            // 线段随平台变换，手柄按世界坐标吸附。只把实际拖动的端点逆变换回局部坐标。
            using var scope = new Handles.DrawingScope(new Color(0.36f, 0.86f, 0.74f), Matrix4x4.identity);
            var startWorld = toWorld.MultiplyPoint3x4(start.vector3Value);
            var endWorld = toWorld.MultiplyPoint3x4(end.vector3Value);
            Vector3 snap = EditorSnapSettings.move;
            bool startChanged = DrawEndpoint(start, startWorld, toLocal, snap);
            bool endChanged = DrawEndpoint(end, endWorld, toLocal, snap);
            if (MoveableGizmos.IsFinite(startWorld) && MoveableGizmos.IsFinite(endWorld))
            {
                MovementSceneLabel.DrawEndpoints(startWorld, endWorld);
            }

            if (startChanged || endChanged)
            {
                _selectedFrom = start.vector3Value;
                _selectedTo = end.vector3Value;
                serializedObject.ApplyModifiedProperties();
            }
        }

        private static bool DrawEndpoint(SerializedProperty endpoint, Vector3 point, Matrix4x4 toLocal, Vector3 snap)
        {
            if (!MoveableGizmos.IsFinite(point))
            {
                return false;
            }

            float size = HandleUtility.GetHandleSize(point) * 0.10f;
            using var changed = new EditorGUI.ChangeCheckScope();
            var moved = Handles.FreeMoveHandle(point, size, snap, Handles.CubeHandleCap);

            return changed.changed && TryWriteEndpoint(endpoint, moved, toLocal);
        }

        internal static bool TryGetEndpointMatrices(Transform transform, out Matrix4x4 toWorld, out Matrix4x4 toLocal)
        {
            toWorld = default;
            toLocal = default;
            if (!transform)
            {
                return false;
            }

            // 父级零缩放可能在旋转后的矩阵中表现为数值上近似共线，直接检查缩放来源。
            for (var current = transform; current; current = current.parent)
            {
                var scale = current.localScale;
                if (scale.x == 0 || scale.y == 0 || scale.z == 0 || !MoveableGizmos.IsFinite(scale))
                {
                    return false;
                }
            }

            toWorld = transform.localToWorldMatrix;
            float determinant = toWorld.determinant;
            if (determinant == 0 || !MoveableGizmos.IsFinite(determinant))
            {
                return false;
            }

            toLocal = transform.worldToLocalMatrix;
            for (int index = 0; index < 16; index++)
            {
                if (!MoveableGizmos.IsFinite(toWorld[index]) || !MoveableGizmos.IsFinite(toLocal[index]))
                {
                    return false;
                }
            }

            return true;
        }

        internal static bool TryWriteEndpoint(SerializedProperty endpoint, Vector3 worldPoint, Matrix4x4 toLocal)
        {
            var point = toLocal.MultiplyPoint3x4(worldPoint);
            if (!MoveableGizmos.IsFinite(point) || point.Equals(endpoint.vector3Value))
            {
                return false;
            }

            endpoint.vector3Value = point;
            return true;
        }
    }

    [CustomPropertyDrawer(typeof(Area))]
    internal sealed class PlatformDetectionAreaDrawer : PropertyDrawer
    {
        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            float height = EditorGUIUtility.singleLineHeight;
            if (property.isExpanded)
            {
                height += ChildHeight(property, "from") + ChildHeight(property, "to");
            }

            return height;
        }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            var header = new Rect(position.x, position.y, position.width, EditorGUIUtility.singleLineHeight);
            string path = property.propertyPath;
            int start = path.LastIndexOf('[');
            int index = -1;
            string name = "检测线段";
            if (start >= 0 && path[path.Length - 1] == ']'
                && int.TryParse(path.Substring(start + 1, path.Length - start - 2), out int parsedIndex))
            {
                index = parsedIndex;
                name = MoveableGizmos.AreaLabel(index);
            }

            if (index >= 0 && path.StartsWith("areas.Array.data[", StringComparison.Ordinal) &&
                property.serializedObject.targetObject is PlatformCatcher2D catcher &&
                MovementSceneEditing.IsEditingTarget(catcher))
            {
                if (Event.current.type == EventType.MouseDown && Event.current.button == 0 &&
                    position.Contains(Event.current.mousePosition))
                {
                    MovementSceneEditing.Select(catcher, index);
                }
                if (Event.current.type == EventType.Repaint && MovementSceneEditing.SelectedIndex == index)
                {
                    var color = EditorGUIUtility.isProSkin
                        ? new Color(0.22f, 0.42f, 0.38f, 0.65f) : new Color(0.32f, 0.67f, 0.59f, 0.35f);
                    EditorGUI.DrawRect(header, color);
                }
            }

            using var scope = new EditorGUI.PropertyScope(position, new GUIContent(name, label.tooltip), property);
            property.isExpanded = EditorGUI.Foldout(header, property.isExpanded, scope.content, true);
            if (!property.isExpanded)
            {
                return;
            }

            using var indent = new EditorGUI.IndentLevelScope();
            header.y += header.height + EditorGUIUtility.standardVerticalSpacing;
            DrawEndpoint(ref header, property, "from", "局部起点");
            DrawEndpoint(ref header, property, "to", "局部终点");
        }

        private static float ChildHeight(SerializedProperty property, string name)
        {
            using var child = property.FindPropertyRelative(name);
            return EditorGUI.GetPropertyHeight(child, true) + EditorGUIUtility.standardVerticalSpacing;
        }

        private static void DrawEndpoint(ref Rect row, SerializedProperty property, string name, string label)
        {
            using var child = property.FindPropertyRelative(name);
            row.height = EditorGUI.GetPropertyHeight(child, true);
            EditorGUI.PropertyField(row, child, new GUIContent(label), true);
            row.y += row.height + EditorGUIUtility.standardVerticalSpacing;
        }
    }
}
