using UnityEditor;
using UnityEngine;
using YLFramework.Platform2D;

namespace YLFramework.Editor.Platform2D
{

    /// <summary>为平台捕获区域提供 Scene 端点操作柄，区域数据仍保存为捕获器的局部坐标。</summary>
    [CustomEditor(typeof(PlatformCatcher2D))]
    public class PlatformCatcher2DInspector : UnityEditor.Editor
    {
        private PlatformCatcher2D _catcher;

        private Vector3 _snap = new Vector3(0.1f, 0.1f, 0.01f);

        /// <summary>缓存当前 Inspector 所编辑的平台捕获器。</summary>
        private void OnEnable()
        {
            _catcher = target as PlatformCatcher2D;
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Script"), new GUIContent("脚本"));
            }
            DrawField("areas", "局部检测线段");
            DrawField("Contacts", "最近接触");
            serializedObject.ApplyModifiedProperties();
        }

        private void DrawField(string name, string label)
        {
            using var property = serializedObject.FindProperty(name);
            EditorGUILayout.PropertyField(property, new GUIContent(label, property.tooltip), true);
        }

        /// <summary>把有效区域端点转换到世界坐标供拖动，再通过序列化属性应用回局部坐标。</summary>
        private void OnSceneGUI()
        {

            if (_catcher.areas == null || _catcher.areas.Length == 0)
            {
                return;
            }

            serializedObject.Update();

            for (int i = 0; i < _catcher.areas.Length; i++)
            {
                Area item = _catcher.areas[i];

                Vector3 from = _catcher.transform.localToWorldMatrix.MultiplyPoint(item.from);
                Vector3 to = _catcher.transform.localToWorldMatrix.MultiplyPoint(item.to);

                float size = HandleUtility.GetHandleSize(to) * 0.1f;

                Handles.color = Color.green;

                EditorGUI.BeginChangeCheck();

                from = Handles.FreeMoveHandle(from, size, _snap, Handles.CubeHandleCap);


                if (EditorGUI.EndChangeCheck())
                {
                    // 操作柄返回世界坐标，写回局部端点才能继续随平台的平移、旋转和缩放移动。
                    serializedObject.FindProperty("areas").GetArrayElementAtIndex(i).FindPropertyRelative("from").vector3Value = _catcher.transform.worldToLocalMatrix.MultiplyPoint(from);
                    serializedObject.ApplyModifiedProperties();
                }

                EditorGUI.BeginChangeCheck();

                to = Handles.FreeMoveHandle(to, size, Vector3.one * 0.1f, Handles.CubeHandleCap);

                if (EditorGUI.EndChangeCheck())
                {
                    serializedObject.FindProperty("areas").GetArrayElementAtIndex(i).FindPropertyRelative("to").vector3Value = _catcher.transform.worldToLocalMatrix.MultiplyPoint(to);
                    serializedObject.ApplyModifiedProperties();
                }

            }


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
            var path = property.propertyPath;
            int start = path.LastIndexOf('[');
            string name = start >= 0 && path[path.Length - 1] == ']'
                ? "检测线段 " + path.Substring(start + 1, path.Length - start - 2)
                : "检测线段";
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
