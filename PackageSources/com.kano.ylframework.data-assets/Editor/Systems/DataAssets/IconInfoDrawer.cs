using UnityEditor;
using UnityEngine;
using YLFramework.DataAssets;
using YLFramework.Editor.Common;

namespace YLFramework.Editor.DataAssets
{
    /// <summary>绘制图标资源定位字段及编辑器预览，不为运行时持有图标资源租约。</summary>
    [CustomPropertyDrawer(typeof(IconInfo))]
    public sealed class IconInfoDrawer : PropertyDrawer
    {
        /// <summary>按是否展开图标字段计算所需高度。</summary>
        /// <param name="property">决定折叠状态的图标属性。</param>
        /// <param name="label">属性标题，不参与高度计算。</param>
        /// <returns>折叠时为一行，展开时为三行加 6 个界面单位。</returns>
        public override float GetPropertyHeight(SerializedProperty property, GUIContent label) =>
            property.isExpanded ? EditorGUIUtility.singleLineHeight * 3 + 6 : EditorGUIUtility.singleLineHeight;

        /// <summary>在序列化属性作用域内编辑资源定位字段，点击有效预览可定位资产。</summary>
        /// <param name="position">属性在 Inspector 内的绘制区域。</param>
        /// <param name="property">保存项目标识与项目内路径的 IconInfo 属性。</param>
        /// <param name="label">折叠栏标题。</param>
        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            using (new EditorGUI.PropertyScope(position, label, property))
            {
                var line = EditorGUIUtility.singleLineHeight;
                using var project = property.FindPropertyRelative(nameof(IconInfo.projectName));
                using var address = property.FindPropertyRelative(nameof(IconInfo.iconName));
                var heading = new Rect(position.x, position.y, position.width, line);
                bool mixed = project.hasMultipleDifferentValues || address.hasMultipleDifferentValues;
                bool empty = string.IsNullOrEmpty(project.stringValue) && string.IsNullOrEmpty(address.stringValue);
                float available = EditorGUI.IndentedRect(heading).width;
                var content = label;
                GUIContent hint = null;
                float hintWidth = 0;
                if (!property.isExpanded && (mixed || empty))
                {
                    hint = mixed ? new GUIContent("—", "选中了不同的图标") : new GUIContent("未设置");
                    hintWidth = EditorStyles.miniLabel.CalcSize(hint).x;
                    if (available < EditorStyles.foldout.CalcSize(label).x + hintWidth + 8)
                    {
                        content = new GUIContent(label);
                        string detail = mixed ? hint.tooltip : hint.text;
                        content.tooltip = string.IsNullOrEmpty(label.tooltip) ? detail : label.tooltip + "\n" + detail;
                        hint = null;
                    }
                }

                if (EditorStyles.foldout.CalcSize(label).x > available)
                {
                    content = new GUIContent(content);
                    ImGuiText.FitLabel(content, EditorStyles.foldout, available);
                    content.tooltip = string.IsNullOrEmpty(content.tooltip) ? label.text : label.text + "\n" + content.tooltip;
                }

                // 混合的是图标引用，折叠栏共用一份展开状态。原生折叠栏会在标题旁额外绘制一个混合标记。
                bool previousMixed = EditorGUI.showMixedValue;
                try
                {
                    EditorGUI.showMixedValue = false;
                    property.isExpanded = EditorGUI.Foldout(heading, property.isExpanded, content, true);
                }
                finally
                {
                    EditorGUI.showMixedValue = previousMixed;
                }
                if (!property.isExpanded || position.height <= line)
                {
                    if (hint != null)
                    {
                        GUI.Label(new Rect(heading.xMax - hintWidth, heading.y, hintWidth, line), hint, EditorStyles.miniLabel);
                    }
                    return;
                }

                var width = Mathf.Max(0, position.width - 48);
                EditorGUI.PropertyField(new Rect(position.x, position.y + line + 2, width, line), project,
                    new GUIContent("Project ID", project.tooltip));
                EditorGUI.PropertyField(new Rect(position.x, position.y + line * 2 + 4, width, line), address,
                    new GUIContent("项目内路径", address.tooltip));
                var preview = mixed ? new GUIContent("—", "选中了不同的图标") :
                    GetPreview(project.stringValue, address.stringValue);
                var previewRect = new Rect(position.xMax - 40, position.y + line + 2, 38, line * 2 + 2);
                if (preview.image && AssetDatabase.Contains(preview.image))
                {
                    if (GUI.Button(previewRect, preview))
                    {
                        EditorGUIUtility.PingObject(preview.image);
                    }
                }
                else
                {
                    GUI.Label(previewRect, preview, EditorStyles.centeredGreyMiniLabel);
                }
            }
        }

        internal static GUIContent GetPreview(string project, string path)
        {
            if (string.IsNullOrEmpty(project) && string.IsNullOrEmpty(path))
            {
                return new GUIContent("—", "未设置图标");
            }
            if (string.IsNullOrEmpty(project) || string.IsNullOrEmpty(path))
            {
                return new GUIContent(EditorGUIUtility.IconContent("console.warnicon.sml").image,
                    "请补全图标的 Project ID 和项目内路径。");
            }
            return EditorAssetTool.GetTextureGuiContent(project, path);
        }
    }
}
