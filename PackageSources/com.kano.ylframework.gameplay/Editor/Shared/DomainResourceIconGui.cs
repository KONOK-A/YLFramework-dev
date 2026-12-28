using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Common;
using YLFramework.Editor.Equipment;

namespace YLFramework.Editor.Domain
{
    /// <summary>从 Addressables 条目选择图标的 Project ID 和项目内路径。</summary>
    /// <remarks>Inspector 持有序列化属性。预览只借用已有纹理，不负责销毁或卸载。</remarks>
    internal sealed class DomainResourceIconGui : YLFramework.Attributes.CustomPropertyGui
    {
        /// <summary>绘制图标字段和项目下拉菜单，选择后提交序列化修改，点击预览只定位资产。</summary>
        /// <param name="property">包含 projectName 与 iconName 子字段的当前序列化属性，由宿主 Inspector 准备。</param>
        public override void OnPropertyGui(SerializedProperty property)
        {
            EditorGUILayout.LabelField("图标", EditorStyles.boldLabel);
            using var project = property.FindPropertyRelative("projectName");
            using var icon = property.FindPropertyRelative("iconName");
            using var group = new EditorGUILayout.HorizontalScope();
            using (new EditorGUILayout.VerticalScope())
            {
                EquipmentAuthoring.DrawProject(project);
                EquipmentAuthoring.DrawAddress(project, icon, typeof(UnityEngine.Object));
            }
            if (project.hasMultipleDifferentValues || icon.hasMultipleDifferentValues)
            {
                return;
            }
            var preview = EditorAssetTool.GetIconPreview(project.stringValue, icon.stringValue);
            if (!preview.IsEmpty)
            {
                var content = preview.ToGUIContent();
                bool canLocate = preview.Asset && AssetDatabase.Contains(preview.Asset);
                if (canLocate && string.IsNullOrEmpty(content.tooltip))
                {
                    content.tooltip = $"{project.stringValue}/{icon.stringValue}\n点击定位资产";
                }
                using var disabled = new EditorGUI.DisabledScope(!canLocate);
                if (GUILayout.Button(content, GUILayout.Width(48), GUILayout.Height(48)))
                {
                    EditorGUIUtility.PingObject(preview.Asset);
                }
            }
        }
    }
}
