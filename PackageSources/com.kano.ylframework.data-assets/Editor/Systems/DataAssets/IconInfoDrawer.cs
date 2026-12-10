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
        /// <summary>折叠时只保留标题，展开后为地址字段和预览留出两行。</summary>
        public override float GetPropertyHeight(SerializedProperty property, GUIContent label) =>
            property.isExpanded ? EditorGUIUtility.singleLineHeight * 3 + 6 : EditorGUIUtility.singleLineHeight;

        /// <summary>在序列化属性作用域中编辑定位字段，点击有图像的预览时定位该编辑器资产。</summary>
        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            using (new EditorGUI.PropertyScope(position, label, property))
            {
                var line = EditorGUIUtility.singleLineHeight;
                using var project = property.FindPropertyRelative(nameof(IconInfo.projectName));
                using var address = property.FindPropertyRelative(nameof(IconInfo.iconName));
                var heading = new Rect(position.x, position.y, position.width, line);
                property.isExpanded = EditorGUI.Foldout(heading, property.isExpanded, label, true);
                if (!property.isExpanded || position.height <= line)
                {
                    if (string.IsNullOrEmpty(project.stringValue) && string.IsNullOrEmpty(address.stringValue))
                    {
                        GUI.Label(new Rect(heading.x + 62, heading.y, Mathf.Max(0, heading.width - 62), line),
                            "未设置", EditorStyles.miniLabel);
                    }
                    return;
                }

                var width = Mathf.Max(0, position.width - 48);
                EditorGUI.PropertyField(new Rect(position.x, position.y + line + 2, width, line), project,
                    new GUIContent("Project ID", project.tooltip));
                EditorGUI.PropertyField(new Rect(position.x, position.y + line * 2 + 4, width, line), address,
                    new GUIContent("项目内路径", address.tooltip));
                var preview = GetPreview(project.stringValue, address.stringValue);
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
