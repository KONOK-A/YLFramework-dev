using System.Collections.Generic;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using YLFramework.Editor.Common;
using YLFramework.Platform2D;

namespace YLFramework.Editor.Platform2D
{
    /// <summary>编辑移动参数及路径源，并为世界坐标路径提供显式的 Scene 编辑。</summary>
    [CustomEditor(typeof(Moveable), true)]
    public class MoveableInspector : UnityEditor.Editor
    {
        private List<SerializedProperty> _properties;
        private UnityEventDrawer _eventDrawer;
        private SerializedProperty _positionType;
        private SerializedProperty _onStartRun;
        private SerializedProperty _onMove;
        private SerializedProperty _onPause;
        private SerializedProperty _onStop;
        private SerializedProperty _worldNodePositions;
        private SerializedProperty _transformNodes;
        private ReorderableList _worldNodes;
        private bool _showWorldNodes = true;
        private bool _showMovement = true;
        private bool _showEvents;
        private int _sceneNodeCount;
        private Vector3 _selectedWorldPoint;

        private Moveable Moveable => target as Moveable;

        private void OnEnable()
        {
            _eventDrawer = new UnityEventDrawer();
            _properties = serializedObject.GetAllSerializedProperty();
            _positionType = serializedObject.FindProperty("positionType");
            _onStartRun = serializedObject.FindProperty("onStartRun");
            _onMove = serializedObject.FindProperty("onMove");
            _onPause = serializedObject.FindProperty("onPause");
            _onStop = serializedObject.FindProperty("onStop");
            _worldNodePositions = serializedObject.FindProperty("positions");
            _worldNodes = CreateWorldNodeList(_worldNodePositions);
            _transformNodes = serializedObject.FindProperty("transforms");
            Undo.undoRedoPerformed += ClearListSelection;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= ClearListSelection;
            MovementSceneEditing.Finish(this);

            _eventDrawer = null;
            _worldNodes = null;
            _positionType?.Dispose();
            _onStartRun?.Dispose();
            _onMove?.Dispose();
            _onPause?.Dispose();
            _onStop?.Dispose();
            _worldNodePositions?.Dispose();
            _transformNodes?.Dispose();
            if (_properties != null)
            {
                foreach (var property in _properties)
                {
                    property.Dispose();
                }

                _properties = null;
            }
        }

        /// <summary>编辑路径源、移动参数及事件。切换路径来源时结束当前 Scene 编辑，不重建已启动的路径快照。</summary>
        public override void OnInspectorGUI()
        {
            if (!Moveable)
            {
                return;
            }

            serializedObject.Update();
            DrawPathSource();

            EditorGUILayout.Space();
            _showMovement = EditorGUILayout.Foldout(_showMovement, "移动参数", true);
            if (_showMovement)
            {
                DrawMovementFields();
            }

            EditorGUILayout.Space();
            _showEvents = EditorGUILayout.Foldout(_showEvents, "事件", true);
            if (_showEvents)
            {
                MovementInspectorEvents.Draw(_eventDrawer, _onStartRun, "开始移动时");
                MovementInspectorEvents.Draw(_eventDrawer, _onMove, "提交位置前", "onMove · 参数为本次目标世界坐标。");
                MovementInspectorEvents.Draw(_eventDrawer, _onPause, "暂停或恢复时");
                MovementInspectorEvents.Draw(_eventDrawer, _onStop, "停止移动时");
            }

            if (serializedObject.ApplyModifiedProperties())
            {
                if (MovementSceneEditing.IsEditing(this))
                {
                    SelectWorldRow(MovementSceneEditing.SelectedIndex);
                }
                SceneView.RepaintAll();
            }
        }

        private void DrawPathSource()
        {
            using (var changed = new EditorGUI.ChangeCheckScope())
            {
                EditorGUILayout.PropertyField(_positionType, new GUIContent("路径来源", _positionType.tooltip));
                if (changed.changed)
                {
                    MovementSceneEditing.FinishForTarget(Moveable);
                    ClearListSelection();
                }
            }

            switch ((PositionType)_positionType.intValue)
            {
                case PositionType.Positions:
                    DrawWorldNodes();
                    break;
                case PositionType.Transforms:
                    DrawTransformNodes();
                    break;
            }

            if (TryMeasurePath(serializedObject, out int count, out float distance, out string error))
            {
                EditorGUILayout.LabelField($"节点 {count} 个 · 单程距离 {distance:G6}");
            }
            else
            {
                EditorGUILayout.HelpBox(error, MessageType.Error);
            }
        }

        private void DrawWorldNodes()
        {
            _showWorldNodes = DrawNodeFoldout(_worldNodes.serializedProperty, _showWorldNodes, "世界坐标路径");
            if (!_showWorldNodes)
            {
                MovementSceneEditing.Finish(this);
                _worldNodes.index = -1;
                return;
            }

            _worldNodes.DoLayoutList();
            bool isEditing = MovementSceneEditing.IsEditing(this);
            using var disabled = new EditorGUI.DisabledScope(
                !isEditing && (!MovementSceneEditing.CanEdit(Moveable) || _worldNodes.count == 0));
            if (GUILayout.Button(isEditing ? "完成编辑" : "编辑路径"))
            {
                if (isEditing)
                {
                    MovementSceneEditing.Finish(this);
                }
                else
                {
                    _sceneNodeCount = _worldNodes.count;
                    MovementSceneEditing.Begin(this, DrawSceneEditing, SelectWorldRow, _worldNodes.index);
                }
            }
        }

        private void DrawTransformNodes()
        {
            MovementSceneEditing.Finish(this);
            var label = new GUIContent("Transform 路径节点", _transformNodes.tooltip);
            EditorGUILayout.PropertyField(_transformNodes, label, true);
            if (!_transformNodes.isExpanded)
            {
                return;
            }

            var sceneView = SceneView.lastActiveSceneView;
            var button = EditorGUILayout.GetControlRect();
            using var disabled = new EditorGUI.DisabledScope(!sceneView || _transformNodes.arraySize == 0);
            if (!EditorGUI.DropdownButton(button, new GUIContent("定位节点"), FocusType.Keyboard))
            {
                return;
            }

            var menu = new GenericMenu();
            for (int index = 0; index < _transformNodes.arraySize; index++)
            {
                using var property = _transformNodes.GetArrayElementAtIndex(index);
                var node = property.objectReferenceValue as Transform;
                string name = MoveableGizmos.PathLabel(index);
                if (node && MoveableGizmos.IsFinite(node.position))
                {
                    string objectName = node.name.Replace('/', '／');
                    menu.AddItem(new GUIContent($"{name} · {objectName}"), false, () =>
                    {
                        if (sceneView && node && MoveableGizmos.IsFinite(node.position))
                        {
                            sceneView.Frame(new Bounds(node.position, Vector3.one), false);
                        }
                    });
                }
                else
                {
                    menu.AddDisabledItem(new GUIContent($"{name} · 引用不可用"));
                }
            }
            menu.DropDown(button);
        }

        private static bool DrawNodeFoldout(SerializedProperty nodes, bool expanded, string title)
        {
            var rect = EditorGUILayout.GetControlRect();
            using var scope = new EditorGUI.PropertyScope(rect, new GUIContent(title), nodes);
            return EditorGUI.Foldout(rect, expanded, scope.content, true);
        }

        private void DrawMovementFields()
        {
            foreach (var property in _properties)
            {
                switch (property.name)
                {
                    case "positionType":
                    case "positions":
                    case "transforms":
                    case "onStartRun":
                    case "onMove":
                    case "onPause":
                    case "onStop":
                        continue;
                }

                using var disabled = new EditorGUI.DisabledScope(property.IsScript());
                string label = property.name switch
                {
                    "m_Script" => "脚本",
                    "speed" => "移动速度",
                    "updateMode" => "固定步长",
                    "moveType" => "移动模式",
                    "delay" => "启动延迟（秒）",
                    "runOnAwake" => "Awake 时自动启动",
                    _ => property.displayName
                };
                string tooltip = property.name == "updateMode"
                    ? "UpdateMode · FixedUpdate 中使用受时间缩放影响或未缩放的固定步长。"
                    : property.tooltip;
                EditorGUILayout.PropertyField(property, new GUIContent(label, tooltip), true);
            }
        }

        private ReorderableList CreateWorldNodeList(SerializedProperty property)
        {
            var list = new ReorderableList(serializedObject, property,
                draggable: true, displayHeader: false, displayAddButton: true, displayRemoveButton: true);
            float line = EditorGUIUtility.singleLineHeight;
            float spacing = EditorGUIUtility.standardVerticalSpacing;
            list.elementHeight = line * 2 + spacing + 4;
            list.drawElementCallback = (rect, index, _, _) => DrawWorldNodeRow(list, rect, index);
            list.onAddCallback = AddWorldNode;
            list.onChangedCallback = ClearListSelection;
            list.onSelectCallback = selected => MovementSceneEditing.Select(this, selected.index);
            list.index = -1;
            return list;
        }

        private void DrawWorldNodeRow(ReorderableList list, Rect rect, int index)
        {
            if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && rect.Contains(Event.current.mousePosition))
            {
                list.index = index;
                MovementSceneEditing.Select(this, index);
            }

            using var element = list.serializedProperty.GetArrayElementAtIndex(index);
            rect.y += 2;
            rect.height = EditorGUIUtility.singleLineHeight;
            EditorGUI.LabelField(rect, MoveableGizmos.PathLabel(index));
            rect.y += rect.height + EditorGUIUtility.standardVerticalSpacing;
            EditorGUI.PropertyField(rect, element, GUIContent.none, false);
        }

        private void AddWorldNode(ReorderableList list)
        {
            var nodes = list.serializedProperty;
            int index = nodes.arraySize;
            Vector3 point = Moveable.transform.position;
            if (index > 0)
            {
                using var last = nodes.GetArrayElementAtIndex(index - 1);
                point = last.vector3Value + Vector3.right;
                if (index > 1)
                {
                    using var previous = nodes.GetArrayElementAtIndex(index - 2);
                    point = last.vector3Value + (last.vector3Value - previous.vector3Value).normalized;
                }
            }

            nodes.InsertArrayElementAtIndex(index);
            using var element = nodes.GetArrayElementAtIndex(index);
            element.vector3Value = point;
        }

        private void ClearListSelection(ReorderableList list) => ClearListSelection();

        private void ClearListSelection()
        {
            _worldNodes.index = -1;
            MovementSceneEditing.ClearSelection(Moveable);
            SceneView.RepaintAll();
        }

        private void SelectWorldRow(int index)
        {
            _worldNodes.index = index;
            var nodes = _worldNodes.serializedProperty;
            if (index >= 0 && index < nodes.arraySize)
            {
                using var point = nodes.GetArrayElementAtIndex(index);
                _selectedWorldPoint = point.vector3Value;
            }
        }

        private void DrawSceneEditing()
        {
            serializedObject.Update();
            if (!_showWorldNodes || (PositionType)_positionType.intValue != PositionType.Positions)
            {
                MovementSceneEditing.Finish(this);
                return;
            }

            var nodes = _worldNodes.serializedProperty;
            // 另一处 Inspector 可能已增删或重排路径。同一下标不一定仍指向选中点，确认数量和坐标后再交给手柄。
            if (nodes.arraySize != _sceneNodeCount)
            {
                _sceneNodeCount = nodes.arraySize;
                ClearListSelection();
            }

            int selected = MovementSceneEditing.SelectedIndex;
            if (selected >= 0 && selected < nodes.arraySize)
            {
                using var point = nodes.GetArrayElementAtIndex(selected);
                if (!point.vector3Value.Equals(_selectedWorldPoint))
                {
                    ClearListSelection();
                    selected = -1;
                }
            }

            for (int index = 0; index < nodes.arraySize; index++)
            {
                using var node = nodes.GetArrayElementAtIndex(index);
                var point = node.vector3Value;
                if (index != selected && MoveableGizmos.IsFinite(point) && MoveableGizmos.DrawSelectionMarker(point))
                {
                    MovementSceneEditing.Select(this, index);
                }
            }

            selected = MovementSceneEditing.SelectedIndex;
            if (selected < 0 || selected >= nodes.arraySize)
            {
                return;
            }

            using var element = nodes.GetArrayElementAtIndex(selected);
            var position = element.vector3Value;
            if (!MoveableGizmos.IsFinite(position))
            {
                return;
            }

            using var scope = new Handles.DrawingScope(Matrix4x4.identity);
            using var changed = new EditorGUI.ChangeCheckScope();
            var moved = Handles.PositionHandle(position, Quaternion.identity);
            if (changed.changed && MoveableGizmos.IsFinite(moved))
            {
                element.vector3Value = moved;
                serializedObject.ApplyModifiedProperties();
                _selectedWorldPoint = moved;
            }
        }

        internal static bool TryMeasurePath(SerializedObject snapshot, out int count, out float distance, out string error)
        {
            count = 0;
            distance = 0;
            using var speed = snapshot.FindProperty("speed");
            if (!MoveableGizmos.IsFinite(speed.floatValue) || speed.floatValue <= 0)
            {
                error = "移动速度必须为有限正数。";
                return false;
            }

            using var delay = snapshot.FindProperty("delay");
            if (!MoveableGizmos.IsFinite(delay.floatValue) || delay.floatValue < 0)
            {
                error = "启动延迟必须为有限非负数。";
                return false;
            }

            using var source = snapshot.FindProperty("positionType");
            var type = (PositionType)source.intValue;
            if (type != PositionType.Positions && type != PositionType.Transforms)
            {
                error = "请选择有效的路径来源。";
                return false;
            }

            bool usesTransforms = type == PositionType.Transforms;
            using var nodes = snapshot.FindProperty(usesTransforms ? "transforms" : "positions");
            count = nodes.arraySize;
            if (count == 0)
            {
                error = "路径为空，请添加起始节点。";
                return false;
            }

            var previous = Vector3.zero;
            for (int index = 0; index < count; index++)
            {
                using var element = nodes.GetArrayElementAtIndex(index);
                Vector3 point;
                if (usesTransforms)
                {
                    var node = element.objectReferenceValue as Transform;
                    if (!node)
                    {
                        error = $"{MoveableGizmos.PathLabel(index)} 缺少 Transform。";
                        return false;
                    }

                    point = node.position;
                }
                else
                {
                    point = element.vector3Value;
                }

                if (!MoveableGizmos.IsFinite(point))
                {
                    error = $"{MoveableGizmos.PathLabel(index)} 的坐标必须有限。";
                    return false;
                }

                if (index > 0)
                {
                    distance += Vector3.Distance(previous, point);
                    if (!MoveableGizmos.IsFinite(distance))
                    {
                        error = $"累计距离在 {MoveableGizmos.PathLabel(index)} 处超出范围。";
                        return false;
                    }
                }

                previous = point;
            }

            error = null;
            return true;
        }
    }
}
