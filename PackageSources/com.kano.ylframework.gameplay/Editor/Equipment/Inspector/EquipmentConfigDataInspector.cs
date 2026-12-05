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
        private static readonly HashSet<string> _builtInFields = new()
        {
            "m_Script", nameof(EquipmentConfigData.parent), nameof(EquipmentConfigData.id),
            nameof(EquipmentConfigData.equipmentName), nameof(EquipmentConfigData.icon),
            nameof(EquipmentConfigData.description), nameof(EquipmentConfigData.equipmentType),
            nameof(EquipmentConfigData.equipmentClassFullName), nameof(EquipmentConfigData.equipmentClassGuid),
            nameof(EquipmentConfigData.projectName), nameof(EquipmentConfigData.assetName)
        };

        private readonly Dictionary<string, CustomPropertyGui> _drawers = new()
        {
            [nameof(EquipmentConfigData.parent)] = new CustomEquipmentConfigDataParentGui(),
            [nameof(EquipmentConfigData.id)] = new CustomEquipmentConfigDataIdGui(),
            [nameof(EquipmentConfigData.icon)] = new CustomEquipmentConfigDataIconGui(),
            [nameof(EquipmentConfigData.equipmentClassFullName)] = new CustomEquipmentConfigDataClassGui(),
            [nameof(EquipmentConfigData.projectName)] = new CustomEquipmentConfigDataProjectNameGui(),
            [nameof(EquipmentConfigData.assetName)] = new CustomEquipmentConfigDataAssetNameGui()
        };

        private bool _showBasics = true;
        private bool _showIcon;
        private bool _showMode = true;
        private bool _showSource = true;
        private bool _showCustom = true;

        /// <summary>仅在未运行且未切换 PlayMode 时应用序列化编辑，清除所属配表缓存并保存当前定义。</summary>
        public override void OnInspectorGUI() => DrawInspector(false);

        internal void DrawWindowGUI() => DrawInspector(true);

        private void DrawInspector(bool grouped)
        {
            if (!target)
            {
                return;
            }

            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                serializedObject.Update();
                if (grouped)
                {
                    DrawSections();
                }
                else
                {
                    DrawVisibleFields(false);
                }

                if (serializedObject.ApplyModifiedProperties())
                {
                    var data = (EquipmentConfigData)target;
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

        private void DrawSections()
        {
            _showBasics = DrawSection(_showBasics, "基础信息");
            if (_showBasics)
            {
                DrawProperty(serializedObject.FindProperty(nameof(EquipmentConfigData.equipmentName)));
                DrawProperty(serializedObject.FindProperty(nameof(EquipmentConfigData.id)));
                DrawProperty(serializedObject.FindProperty(nameof(EquipmentConfigData.parent)));
                var icon = ((EquipmentConfigData)target).icon;
                string address = string.IsNullOrEmpty(icon?.iconName) ? "未设置" : $"{icon.projectName}/{icon.iconName}";
                using (new EditorGUI.IndentLevelScope())
                {
                    _showIcon = EditorGUILayout.Foldout(_showIcon, new GUIContent($"装备图标    {address}", address), true);
                }
                if (_showIcon)
                {
                    DrawProperty(serializedObject.FindProperty(nameof(EquipmentConfigData.icon)));
                }
                using var description = serializedObject.FindProperty(nameof(EquipmentConfigData.description));
                DomainInspectorFields.DrawDescription(description);
            }

            var type = serializedObject.FindProperty(nameof(EquipmentConfigData.equipmentType));
            _showMode = DrawSection(_showMode, "来源设置");
            if (_showMode)
            {
                DrawProperty(type);
            }

            bool usePrefab = type.intValue == (int)EquipmentType.Asset;
            bool useScript = type.intValue == (int)EquipmentType.Script;
            if (usePrefab || useScript)
            {
                _showSource = DrawSection(_showSource, usePrefab ? "资源配置" : "脚本绑定");
                if (_showSource)
                {
                    if (usePrefab)
                    {
                        DrawProperty(serializedObject.FindProperty(nameof(EquipmentConfigData.projectName)));
                        DrawProperty(serializedObject.FindProperty(nameof(EquipmentConfigData.assetName)));
                    }
                    else
                    {
                        DrawProperty(serializedObject.FindProperty(nameof(EquipmentConfigData.equipmentClassFullName)));
                    }
                }
            }

            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Script"),
                    new GUIContent("配置脚本", "定义当前装备数据的字段。"));
            }
            DrawVisibleFields(true);
        }

        private static bool DrawSection(bool expanded, string label)
        {
            EditorGUILayout.Space(6);
            expanded = EditorGUILayout.BeginFoldoutHeaderGroup(expanded, label);
            EditorGUILayout.EndFoldoutHeaderGroup();
            return expanded;
        }

        private void DrawVisibleFields(bool derivedOnly)
        {
            using var iterator = serializedObject.GetIterator();
            bool enter = true;
            bool hasCustom = false;
            while (iterator.NextVisible(enter))
            {
                enter = false;
                if (derivedOnly)
                {
                    if (_builtInFields.Contains(iterator.name))
                    {
                        continue;
                    }
                    if (!hasCustom)
                    {
                        hasCustom = true;
                        _showCustom = DrawSection(_showCustom, "自定义属性");
                        if (!_showCustom)
                        {
                            return;
                        }
                    }
                }
                DrawProperty(iterator.Copy());
            }
        }

        private void DrawProperty(SerializedProperty property)
        {
            if (_drawers.TryGetValue(property.name, out var drawer))
            {
                drawer.OnPropertyGui(property);
                return;
            }

            using (new EditorGUI.DisabledScope(property.name == "m_Script"))
            {
                DomainInspectorFields.Draw(property, true);
            }
        }

    }
}
