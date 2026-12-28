using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YLFramework.Editor.Resource
{
    /// <summary>Inspector 保留原生序列化文本框，仅在打开选择菜单时读取 Addressables。</summary>
    internal static partial class ResourceAddressField
    {
        private const int ButtonWidth = 20;
        private const string StylePath = "Packages/com.kano.ylframework/Editor/Common/UI/Styles/";
        private static Texture2D _chevron;
        private static Texture2D _circleDot;
        private static GUIStyle _textField;
        private static GUIStyle _sourceStyle;

        internal static void Draw(Rect position, SerializedProperty property, GUIContent label,
            Func<SerializedProperty, SerializedProperty, Action<string>> capture,
            SerializedProperty project = null, Type assetType = null)
        {
            bool isProject = assetType == null;
            using var scope = new EditorGUI.PropertyScope(position, label, property);
            var button = new Rect(position.xMax - ButtonWidth, position.y, ButtonWidth, position.height);

            // 保留原生边框和光标滚动，文本始终为内嵌的选择入口留位。
            if (_sourceStyle != EditorStyles.textField)
            {
                _sourceStyle = EditorStyles.textField;
                _textField = new GUIStyle(_sourceStyle);
                _textField.padding.right += ButtonWidth;
            }

            float labelWidth = EditorGUIUtility.labelWidth;
            try
            {
                EditorGUIUtility.labelWidth = Mathf.Clamp(position.width - ButtonWidth - 40, 1, labelWidth);
                // 鼠标按下时让按钮优先命中，不改变文本框在 Tab 顺序中的位置。
                var textRect = position;
                if (Event.current.type == EventType.MouseDown && button.Contains(Event.current.mousePosition))
                {
                    textRect.xMax = button.x;
                }
                using var change = new EditorGUI.ChangeCheckScope();
                string value = EditorGUI.TextField(textRect, scope.content, property.stringValue, _textField);
                if (change.changed)
                {
                    property.stringValue = value;
                }
                if (!property.hasMultipleDifferentValues && Event.current.type == EventType.Repaint)
                {
                    textRect.xMin += EditorGUIUtility.labelWidth;
                    textRect.xMax = button.x;
                    GUI.Label(textRect, new GUIContent("", value), GUIStyle.none);
                }
            }
            finally
            {
                EditorGUIUtility.labelWidth = labelWidth;
            }

            bool multiple = property.serializedObject.isEditingMultipleObjects;
            using var disabled = new EditorGUI.DisabledScope(multiple);
            string hint = multiple ? "请单选后选择资源" : isProject ? "选择 Project ID" : "选择资源路径";
            if (!multiple && EditorGUI.DropdownButton(button, new GUIContent("", hint), FocusType.Keyboard, EditorStyles.iconButton))
            {
                ShowMenu(button, property.stringValue, project?.stringValue, assetType, capture(property, project));
            }
            if (Event.current.type == EventType.Repaint)
            {
                if (multiple)
                {
                    GUI.Label(button, new GUIContent("", hint), GUIStyle.none);
                }
                DrawIcon(button, isProject);
            }
        }

        private static void DrawIcon(Rect button, bool isProject)
        {
            ref var icon = ref (isProject ? ref _chevron : ref _circleDot);
            if (!icon)
            {
                icon = AssetDatabase.LoadAssetAtPath<Texture2D>(StylePath +
                    (isProject ? "Disclosure.png" : "Icons/circle-dot.png"));
            }
            var rect = new Rect(button.center.x - 7, button.center.y - 7, 14, 14);
            var matrix = GUI.matrix;
            try
            {
                if (isProject)
                {
                    GUIUtility.RotateAroundPivot(90, button.center);
                }
                var color = EditorStyles.label.normal.textColor;
                if (!GUI.enabled)
                {
                    color.a *= 0.45f;
                }
                else if (button.Contains(Event.current.mousePosition))
                {
                    color = EditorStyles.linkLabel.normal.textColor;
                }
                GUI.DrawTexture(rect, icon, ScaleMode.ScaleToFit, true, 0, color, 0, 0);
            }
            finally
            {
                GUI.matrix = matrix;
            }
        }

        private static void ShowMenu(Rect button, string current, string projectId, Type assetType, Action<string> select)
        {
            string[] choices;
            try
            {
                choices = ResourceAddressablesAuthoring.GetAddressChoices(projectId, assetType);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            {
                EditorUtility.DisplayDialog(assetType == null ? "选择 Project ID 失败" : "选择资源路径失败", error.Message, "关闭");
                return;
            }

            var menu = new GenericMenu();
            foreach (string choice in choices)
            {
                menu.AddItem(new GUIContent(choice), choice == current, () => select(choice));
            }
            if (choices.Length == 0)
            {
                menu.AddDisabledItem(new GUIContent(assetType == null ? "没有可选的 Project ID" : "当前 Project ID 下没有匹配的资源"));
            }
            menu.DropDown(button);
        }

        // 菜单可晚于本轮绘制提交，不能保留宿主的 SerializedProperty 或覆盖其后发生的编辑。
        internal static Action<string> Capture(SerializedProperty property, SerializedProperty project,
            Func<bool> canEdit, Action applied = null)
        {
            bool multiple = property.serializedObject.isEditingMultipleObjects;
            var target = property.serializedObject.targetObject;
            var selection = Selection.objects;
            int version = EditorUtility.GetDirtyCount(target);
            string path = property.propertyPath;
            string original = property.stringValue;
            string projectPath = project?.propertyPath;
            string projectId = project?.stringValue;
            return value =>
            {
                if (multiple || !target || (target.hideFlags & HideFlags.NotEditable) != 0 ||
                    EditorUtility.GetDirtyCount(target) != version || !selection.SequenceEqual(Selection.objects) ||
                    PrefabUtility.IsPartOfImmutablePrefab(target) ||
                    (EditorUtility.IsPersistent(target) && !AssetDatabase.IsOpenForEdit(target)) || !canEdit())
                {
                    return;
                }

                using var serialized = new SerializedObject(target);
                using var field = serialized.FindProperty(path);
                using var currentProject = projectPath != null ? serialized.FindProperty(projectPath) : null;
                if (field == null || !field.editable || field.stringValue != original ||
                    currentProject?.stringValue != projectId)
                {
                    return;
                }
                field.stringValue = value;
                if (serialized.ApplyModifiedProperties())
                {
                    applied?.Invoke();
                }
            };
        }
    }
}
