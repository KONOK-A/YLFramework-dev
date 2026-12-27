using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using YLFramework.Attributes;
using YLFramework.Editor.Domain;
using YLFramework.Equipment;

namespace YLFramework.Editor.Equipment
{
    /// <summary>编辑装备定义及派生字段，按模式选择专用绘制器，并在修改后维护缓存与资产命名。</summary>
    [CustomEditor(typeof(EquipmentConfigData), true)]
    public sealed class EquipmentConfigDataInspector : UnityEditor.Editor
    {
        private readonly Dictionary<string, CustomPropertyGui> _drawers = new()
        {
            [nameof(EquipmentConfigData.parent)] = new CustomEquipmentConfigDataParentGui(),
            [nameof(EquipmentConfigData.id)] = new CustomEquipmentConfigDataIdGui(),
            [nameof(EquipmentConfigData.icon)] = new DomainResourceIconGui(),
            [nameof(EquipmentConfigData.equipmentClassFullName)] = new CustomEquipmentConfigDataClassGui(),
            [nameof(EquipmentConfigData.projectName)] = new CustomEquipmentConfigDataProjectNameGui(),
            [nameof(EquipmentConfigData.assetName)] = new CustomEquipmentConfigDataAssetNameGui()
        };

        /// <summary>仅在未运行且未切换 PlayMode 时应用序列化编辑，清除所属配表缓存并保存当前定义。</summary>
        public override void OnInspectorGUI()
        {
            if (!target)
            {
                return;
            }

            using var disabled = new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode);
            serializedObject.Update();
            using var iterator = serializedObject.GetIterator();
            bool enter = true;
            while (iterator.NextVisible(enter))
            {
                enter = false;
                if (_drawers.TryGetValue(iterator.name, out var drawer))
                {
                    using var property = iterator.Copy();
                    drawer.OnPropertyGui(property);
                    continue;
                }

                using var script = new EditorGUI.DisabledScope(iterator.name == "m_Script");
                DomainInspectorFields.Draw(iterator, true);
            }
            if (serializedObject.ApplyModifiedProperties())
            {
                SaveEditedEntry((EquipmentConfigData)target);
            }
        }

        internal static void SaveEditedEntry(EquipmentConfigData data)
        {
            if (data.parent)
            {
                data.parent.ClearCache();
            }

            data.Rename();
            EditorUtility.SetDirty(data);
            AssetDatabase.SaveAssetIfDirty(data);
        }
    }
}
