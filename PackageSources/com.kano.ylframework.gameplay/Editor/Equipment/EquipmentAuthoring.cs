using System;
using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Domain;
using YLFramework.Editor.Resource;
using YLFramework.Equipment;

namespace YLFramework.Editor.Equipment
{
    /// <summary>为装备作者工具解析数据类型与资源地址，并维护所属资产的编辑操作。</summary>
    internal static class EquipmentAuthoring
    {
        /// <summary>解析配表绑定的具体数据类型；空绑定使用基础类型，失效绑定抛错。</summary>
        internal static Type GetDataType(this EquipmentsConfig root) =>
            DomainTypeRules.DataType<EquipmentConfigData>(root.typeScriptGuid);

        /// <summary>按 ID 重命名所属配表拥有的条目并清缓存，不改动外部借用资产的名称。</summary>
        internal static void Rename(this EquipmentConfigData data)
        {
            if (!data.parent || data.name == data.id.ToString())
            {
                return;
            }

            DomainAssetOwnership.RenameEntry(data.parent, data, data.id.ToString(), EquipmentsConfigController.GetEquipmentConfigDataPath(data.parent));
            data.parent.ClearCache();
        }

        private static Action<string> CaptureAddress(SerializedProperty property, SerializedProperty project)
        {
            var target = property.serializedObject.targetObject;
            bool requiresPrefab = target is EquipmentConfigData && property.depth == 0;
            return ResourceAddressField.Capture(property, project,
                () => DomainRootInspectorGUI.CanEdit(target) &&
                    (target is not EquipmentConfigData || !EditorApplication.isPlayingOrWillChangePlaymode) &&
                    (!requiresPrefab || ((EquipmentConfigData)target).equipmentType == EquipmentType.Asset),
                () =>
                {
                    if (target is EquipmentConfigData data)
                    {
                        EquipmentConfigDataInspector.SaveEditedEntry(data);
                    }
                });
        }

        /// <summary>绘制地址命名空间，选项来自官方 project/path 条目。</summary>
        internal static void DrawProject(SerializedProperty property) =>
            ResourceAddressField.Draw(EditorGUILayout.GetControlRect(), property,
                new GUIContent("Project ID", "资源地址 projectId/path 中的 projectId。"), CaptureAddress);

        /// <summary>从官方条目按命名空间和主资产类型列出地址，不在此验证 Prefab 装备组件。</summary>
        internal static void DrawAddress(SerializedProperty project, SerializedProperty address, Type type) =>
            ResourceAddressField.Draw(EditorGUILayout.GetControlRect(), address,
                new GUIContent("项目内路径", "资源地址 projectId/path 中的 path。"), CaptureAddress, project, type);
    }
}
