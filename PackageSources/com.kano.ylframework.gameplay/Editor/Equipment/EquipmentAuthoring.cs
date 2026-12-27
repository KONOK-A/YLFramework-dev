using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using YLFramework.Editor.Domain;
using YLFramework.Editor.Resource;
using YLFramework.Editor.Common;
using YLFramework.Equipment;
using YLFramework.Resource;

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
        // GenericMenu 会晚于 Inspector 的绘制提交。释放绘制游标后仅通过目标和路径取回属性。
        private static Action<string> CaptureAddress(SerializedProperty property, SerializedProperty project = null)
        {
            var target = property.serializedObject.targetObject;
            string path = property.propertyPath;
            string original = property.stringValue;
            string projectPath = project?.propertyPath;
            string projectId = project?.stringValue;
            bool requiresPrefab = target is EquipmentConfigData && property.depth == 0;
            return value =>
            {
                if (!DomainRootInspectorGUI.CanEdit(target) ||
                    target is EquipmentConfigData && EditorApplication.isPlayingOrWillChangePlaymode ||
                    requiresPrefab && ((EquipmentConfigData)target).equipmentType != EquipmentType.Asset)
                {
                    return;
                }

                using var serialized = new SerializedObject(target);
                using var field = serialized.FindProperty(path);
                using var currentProject = projectPath != null ? serialized.FindProperty(projectPath) : null;
                if (field.stringValue != original || currentProject?.stringValue != projectId)
                {
                    return;
                }

                field.stringValue = value;
                if (serialized.ApplyModifiedProperties() && target is EquipmentConfigData data)
                {
                    EquipmentConfigDataInspector.SaveEditedEntry(data);
                }
            };
        }

        /// <summary>绘制地址命名空间，选项来自官方 project/path 条目。</summary>
        internal static void DrawProject(SerializedProperty property)
        {
            EditorGUILayout.PropertyField(property, new GUIContent("Project ID", "资源地址 projectId/path 中的 projectId。"));
            if (!EditorGUILayout.DropdownButton(new GUIContent("选择 Project ID"), FocusType.Passive))
            {
                return;
            }

            try
            {
                var menu = new GenericMenu();
                var projects = GetProjects(AddressableAssetSettingsDefaultObject.Settings);
                var select = CaptureAddress(property);
                foreach (string project in projects)
                {
                    menu.AddItem(new GUIContent(project), project == property.stringValue, () => select(project));
                }
                if (projects.Count == 0)
                {
                    menu.AddDisabledItem(new GUIContent("没有可选的 Project ID"));
                }
                menu.ShowAsContext();
            }
            catch (Exception error)
            {
                EditorUtility.DisplayDialog("选择 Project ID 失败", error.Message, "关闭");
            }
        }

        internal static SortedSet<string> GetProjects(AddressableAssetSettings settings)
        {
            var projects = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var entry in GetEntries(settings))
            {
                int separator = entry.address.IndexOf('/');
                if (separator <= 0)
                {
                    continue;
                }
                try
                {
                    var address = new ResourceAddress(entry.address.Substring(0, separator), entry.address.Substring(separator + 1));
                    projects.Add(address.ProjectId);
                }
                catch (ArgumentException)
                {
                    // 官方也允许不采用 project/path 的地址，这些不属于本选择器的命名空间。
                }
            }
            return projects;
        }

        /// <summary>从官方条目按命名空间和主资产类型列出地址，不在此验证 Prefab 装备组件。</summary>
        internal static void DrawAddress(SerializedProperty project, SerializedProperty address, Type type)
        {
            EditorGUILayout.PropertyField(address, new GUIContent("项目内路径", "资源地址 projectId/path 中的 path。"));
            if (!EditorGUILayout.DropdownButton(new GUIContent("选择资源路径"), FocusType.Passive))
            {
                return;
            }

            var menu = new GenericMenu();
            try
            {
                var paths = GetAddresses(AddressableAssetSettingsDefaultObject.Settings, project.stringValue, type);
                var select = CaptureAddress(address, project);
                foreach (string path in paths)
                {
                    menu.AddItem(new GUIContent(path), path == address.stringValue, () => select(path));
                }
                if (paths.Length == 0)
                {
                    menu.AddDisabledItem(new GUIContent("当前 Project ID 下没有匹配的资源"));
                }
                menu.ShowAsContext();
            }
            catch (Exception error)
            {
                EditorUtility.DisplayDialog("选择资源路径失败", error.Message, "关闭");
            }
        }

        /// <summary>只读解析正式条目；地址歧义拒绝，不修改全局配置或回退到旧构建映射。</summary>
        internal static string[] GetAddresses(AddressableAssetSettings settings, string projectId, Type type)
        {
            _ = new ResourceAddress(projectId, "selection");
            if (type == null)
            {
                throw new ArgumentNullException(nameof(type));
            }
            string prefix = projectId + "/";
            var paths = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var entry in GetEntries(settings))
            {
                if (!entry.address.StartsWith(prefix, StringComparison.Ordinal) ||
                    !type.IsAssignableFrom(AssetDatabase.GetMainAssetTypeAtPath(entry.AssetPath)))
                {
                    continue;
                }
                _ = ResourceAddressablesAuthoring.FindUniqueEntry(settings, entry.address);
                string path = entry.address.Substring(prefix.Length);
                _ = new ResourceAddress(projectId, path);
                paths.Add(path);
            }
            return paths.ToArray();
        }

        private static List<AddressableAssetEntry> GetEntries(AddressableAssetSettings settings)
        {
            if (!settings)
            {
                throw new InvalidOperationException("请先创建官方 Addressables 设置，再选择装备地址。");
            }
            var entries = new List<AddressableAssetEntry>();
            settings.GetAllAssets(entries, false);
            return entries;
        }
    }
}
