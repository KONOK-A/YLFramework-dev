using UnityEditor;
using UnityEngine;
using YLFramework.UI;

namespace YLFramework.Editor.UI
{
    [CustomEditor(typeof(UIList))]
    [CanEditMultipleObjects]
    internal sealed class UIListInspector : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            using (new EditorGUI.DisabledScope(true))
            {
                Draw("m_Script", "Script");
            }

            using (new EditorGUI.DisabledScope(Application.isPlaying))
            {
                Draw(nameof(UIList.content), "Content", "列表独占条目布局，不会移除其他子物体。");
                Draw(nameof(UIList.itemPrefab), "Item Prefab", "从 Project 拖入独立条目 Prefab 的根节点。");
                Draw(nameof(UIList.scrollRect), "Scroll Rect", "Normal 可选，Virtual 必需。");
                var mode = Draw(nameof(UIList.mode), "Mode");
                if (mode.hasMultipleDifferentValues || mode.intValue == (int)UIListMode.Virtual)
                {
                    Draw(nameof(UIList.buffer), "Buffer", "可见范围前后各保留的额外行数，横向按列计算。");
                }
                Draw(nameof(UIList.selection), "Selection", "在绘制方法中用 SetSelected 响应点击。");

                EditorGUILayout.Space();
                var layout = Draw(nameof(UIList.layout), "Layout");
                bool mixed = layout.hasMultipleDifferentValues;
                bool grid = layout.intValue == (int)UIListLayout.Grid;
                if (mixed || grid)
                {
                    Draw(nameof(UIList.columns), "Columns");
                    Draw(nameof(UIList.cellSize), "Cell Size");
                    Draw(nameof(UIList.spacing), "Spacing");
                }
                if (mixed || !grid)
                {
                    var dynamicSize = Draw(nameof(UIList.dynamicSize), "Dynamic Size",
                        "从条目根读取首选尺寸，尚未测量的条目使用估算值。");
                    if (!mixed)
                    {
                        bool horizontal = layout.intValue == (int)UIListLayout.Horizontal;
                        string axis = horizontal ? ".x" : ".y";
                        string size = horizontal ? "Width" : "Height";
                        Draw(nameof(UIList.cellSize) + axis, dynamicSize.boolValue ? "Estimated " + size : size);
                        Draw(nameof(UIList.spacing) + axis, "Spacing");
                    }
                }
                Draw(nameof(UIList.padding), "Padding");
            }
            serializedObject.ApplyModifiedProperties();

            foreach (var inspected in targets)
            {
                var list = (UIList)inspected;
                string issue = list.GetConfigurationError();
                if (issue != null)
                {
                    EditorGUILayout.HelpBox($"{list.name} · {issue}", MessageType.Warning);
                }
                if (Application.isPlaying)
                {
                    EditorGUILayout.LabelField(list.name,
                        $"数据 {list.Count}    在用 {list.ActiveCount}    空闲 {list.IdleCount}    累计 {list.CreatedCount}");
                }
            }
        }

        private SerializedProperty Draw(string path, string label, string tooltip = null)
        {
            var property = serializedObject.FindProperty(path);
            EditorGUILayout.PropertyField(property, new GUIContent(label, tooltip), true);
            return property;
        }
    }
}
