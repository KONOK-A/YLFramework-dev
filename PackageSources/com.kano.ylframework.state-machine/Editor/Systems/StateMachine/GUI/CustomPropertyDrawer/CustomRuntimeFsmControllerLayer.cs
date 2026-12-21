using System;
using UnityEditor;
using UnityEngine;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>按 Inspector 宽度绘制源配置层，字段编辑由所属 SerializedObject 提交。</summary>
    [CustomPropertyDrawer(typeof(RuntimeFsmControllerLayer))]
    public class CustomRuntimeFsmControllerLayer : PropertyDrawer
    {
        private const float StackedViewWidth = 360f;
        private const float StackedLabelWidth = 72f;
        private const float ColumnGap = 6f;
        private static readonly GUIContent _nameLabel = new GUIContent("层名",
            "同一宿主内使用唯一名称，供代码按层名查询当前状态或移除该层。");
        private static readonly GUIContent _configurationLabel = new GUIContent("配置资产",
            "绑定该层使用的 RuntimeFsmController 源资产。运行时每层使用独立副本。");
        private static readonly GUIContent _nameFieldHelp = new GUIContent(string.Empty, _nameLabel.tooltip);
        private static readonly GUIContent _configurationFieldHelp = new GUIContent(string.Empty, _configurationLabel.tooltip);

        private static bool IsStacked => EditorGUIUtility.currentViewWidth < StackedViewWidth;

        internal static float RowHeight => IsStacked
            ? EditorGUIUtility.singleLineHeight * 2f + EditorGUIUtility.standardVerticalSpacing
            : EditorGUIUtility.singleLineHeight;

        /// <summary>显示层名与配置资产，保留原生混合值及 Prefab 属性菜单。</summary>
        /// <param name="rect">整行的绘制范围，窄栏需为上下两个字段预留高度。</param>
        /// <param name="property">包含层名和配置资产引用的序列化层。</param>
        /// <param name="label">整层的属性标签，用于 Unity 的属性作用域。</param>
        public override void OnGUI(Rect rect, SerializedProperty property, GUIContent label)
        {
            using var scope = new EditorGUI.PropertyScope(rect, label, property);
            var name = property.FindPropertyRelative("name");
            var controller = property.FindPropertyRelative("controller");
            var line = new Rect(rect.x, rect.y, rect.width, EditorGUIUtility.singleLineHeight);

            if (IsStacked)
            {
                float savedLabelWidth = EditorGUIUtility.labelWidth;
                try
                {
                    EditorGUIUtility.labelWidth = Mathf.Min(savedLabelWidth, StackedLabelWidth);
                    DrawLayerName(line, name, _nameLabel);
                    line.y += line.height + EditorGUIUtility.standardVerticalSpacing;
                    EditorGUI.PropertyField(line, controller, _configurationLabel);
                }
                finally
                {
                    EditorGUIUtility.labelWidth = savedLabelWidth;
                }

                return;
            }

            float nameWidth = Mathf.Max(0f, (line.width - ColumnGap) * .36f);
            var nameRect = new Rect(line.x, line.y, nameWidth, line.height);
            var configurationRect = new Rect(nameRect.xMax + ColumnGap, line.y,
                Mathf.Max(0f, line.width - nameWidth - ColumnGap), line.height);
            DrawLayerName(nameRect, name, GUIContent.none);
            EditorGUI.PropertyField(configurationRect, controller, GUIContent.none);
            // 宽栏两列没有文字标签，沿用原输入框范围提供提示。
            GUI.Label(nameRect, _nameFieldHelp, GUIStyle.none);
            GUI.Label(configurationRect, _configurationFieldHelp, GUIStyle.none);
        }

        private static void DrawLayerName(Rect rect, SerializedProperty name, GUIContent label)
        {
            using var scope = new EditorGUI.PropertyScope(rect, label, name);
            using var change = new EditorGUI.ChangeCheckScope();
            string value = EditorGUI.DelayedTextField(rect, scope.content, name.stringValue);
            if (!change.changed)
            {
                return;
            }

            string error = ValidateLayerName(name, value);
            if (error == null)
            {
                name.stringValue = value;
            }
            else
            {
                ShowLayerMessage(error);
            }
        }

        internal static void ShowLayerMessage(string message)
        {
            var window = EditorWindow.focusedWindow;
            if (window)
            {
                window.ShowNotification(new GUIContent(message));
            }
        }

        internal static string ValidateLayerName(SerializedProperty name, string value)
        {
            string path = name.propertyPath;
            if (!path.StartsWith(FsmControllerInspector.LayersPath + ".Array.data[", StringComparison.Ordinal))
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                return "层名不能为空。";
            }

            foreach (var selected in name.serializedObject.targetObjects)
            {
                if (!selected)
                {
                    continue;
                }

                using var source = new SerializedObject(selected);
                using var layers = source.FindProperty(FsmControllerInspector.LayersPath);
                for (int i = 0; i < layers.arraySize; i++)
                {
                    var siblingName = layers.GetArrayElementAtIndex(i).FindPropertyRelative("name");
                    if (siblingName.propertyPath != path && siblingName.stringValue == value)
                    {
                        return $"「{selected.name}」已有同名层「{value}」。";
                    }
                }
            }

            return null;
        }

        /// <summary>按当前 Inspector 宽度为单行或双行布局预留高度。</summary>
        /// <param name="property">待绘制的配置层，字段值不影响高度。</param>
        /// <param name="label">配置层的属性标签，不参与高度计算。</param>
        /// <returns>单行高度，或两行高度加 Unity 标准行间距。</returns>
        public override float GetPropertyHeight(SerializedProperty property, GUIContent label) => RowHeight;
    }
}
