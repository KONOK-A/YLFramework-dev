using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YLFramework.Buff;
using YLFramework.Editor.Buff;
using YLFramework.Equipment;
using YLFramework.Foundation;
using YLFramework.Mission;
using YLFramework.Skill;

namespace YLFramework.Editor.Domain
{
    /// <summary>统一领域配表自有字段的显示文案，未知派生字段沿用 Unity 和业务定义。</summary>
    internal static class DomainInspectorFields
    {
        private static GUIStyle _descriptionStyle;

        /// <summary>配置详情使用同一块可换行的描述输入区，只有实际编辑才写回序列化属性。</summary>
        internal static bool DrawDescription(SerializedProperty field)
        {
            float line = EditorGUIUtility.singleLineHeight;
            var rect = EditorGUILayout.GetControlRect(false, line * 4);
            using var scope = new EditorGUI.PropertyScope(rect, new GUIContent("描述", field.tooltip), field);
            EditorGUI.LabelField(new Rect(rect.x, rect.y, rect.width, line), scope.content);
            rect.yMin += line;
            _descriptionStyle ??= new GUIStyle(EditorStyles.textArea) { wordWrap = true };
            EditorGUI.BeginChangeCheck();
            string value = EditorGUI.TextArea(rect, field.stringValue, _descriptionStyle);
            if (!EditorGUI.EndChangeCheck())
            {
                return false;
            }
            field.stringValue = value;
            return true;
        }

        internal static void Draw(SerializedProperty property, bool includeChildren = false)
        {
            // 不同配表的派生类型可以复用 mode、type 等名称，按所属类型和完整字段路径匹配。
            var text = (property.serializedObject.targetObject, property.propertyPath) switch
            {
                (_, "m_Script") => "脚本",
                (SkillsConfig or BuffsConfig or MissionsConfig or EquipmentsConfig, "displayName") => "显示名称",
                (SkillsConfig or BuffsConfig or MissionsConfig or EquipmentsConfig, "startId") => "起始 ID",
                (SkillConfigData or BuffConfigData or MissionConfigData or EquipmentConfigData, "parent") => "所属配表",
                (SkillConfigData or BuffConfigData or MissionConfigData or EquipmentConfigData or EffectData, "id") => "ID",
                (SkillConfigData or BuffConfigData or MissionConfigData or EquipmentConfigData, "icon") => "图标",
                (SkillConfigData or BuffConfigData or MissionConfigData or EquipmentConfigData or EffectData, "description") => "说明",
                (SkillConfigData or BuffConfigData, "duration") => "持续时间（秒）",
                (SkillsConfig, nameof(SkillsConfig.skills)) => "技能列表",
                (SkillConfigData, nameof(SkillConfigData.skillName)) => "技能名称",
                (SkillConfigData, nameof(SkillConfigData.cooldownSeconds)) => "冷却时间（秒）",
                (SkillConfigData, nameof(SkillConfigData.simultaneousSkillIds)) => "可同时释放的技能 ID",
                (SkillConfigData, nameof(SkillConfigData.allowCancellation)) => "允许主动取消",
                (SkillConfigData, nameof(SkillConfigData.skillClassFullName)) => "技能脚本类型",
                (BuffsConfig, nameof(BuffsConfig.buffs)) => "Buff 列表",
                (BuffConfigData, nameof(BuffConfigData.buffName)) => "Buff 名称",
                (BuffConfigData, nameof(BuffConfigData.mode)) => "同 ID Buff 处理",
                (BuffConfigData, nameof(BuffConfigData.effects)) => "效果列表",
                (BuffConfigData, nameof(BuffConfigData.buffClassFullName)) => "Buff 脚本类型",
                (EffectData, nameof(EffectData.effectName)) => "效果名称",
                (EffectData, nameof(EffectData.type)) => "效果分类",
                (MissionConfigData, nameof(MissionConfigData.missionName)) => "任务名称",
                (MissionConfigData, nameof(MissionConfigData.conditions)) => "完成条件",
                (MissionConfigData, nameof(MissionConfigData.rewards)) => "奖励",
                (MissionConfigData, nameof(MissionConfigData.missionTypeClassFullName)) => "任务脚本类型",
                (MissionConfigData, nameof(MissionConfigData.resetParamOnCompleted)) => "完成后重置参数",
                (EquipmentConfigData, nameof(EquipmentConfigData.equipmentName)) => "装备名称",
                (EquipmentConfigData, nameof(EquipmentConfigData.equipmentType)) => "实例来源",
                (BuffSystemSettings, "allEffectDataWithType") => "效果脚本类型分组",
                _ => null
            };
            if (text == null)
            {
                EditorGUILayout.PropertyField(property, includeChildren);
                return;
            }

            EditorGUILayout.PropertyField(property, new GUIContent(text, property.tooltip), includeChildren);
        }

        internal static void DrawReadOnly(SerializedObject serialized)
        {
            serialized.UpdateIfRequiredOrScript();
            using (new EditorGUI.DisabledScope(true))
            {
                var property = serialized.GetIterator();
                bool enterChildren = true;
                while (property.NextVisible(enterChildren))
                {
                    Draw(property, true);
                    enterChildren = false;
                }

                serialized.ApplyModifiedProperties();
            }
        }
    }

    /// <summary>三个运行脚本字段共用的选择和定位逻辑；各领域决定能否清空绑定。</summary>
    internal sealed class DomainScriptField
    {
        private string _currentName;
        private Type _currentType;

        internal void Draw(SerializedProperty name, string guidPath, Type baseType, string label, string clearLabel)
        {
            string fullName = name.stringValue;
            if (_currentName != fullName)
            {
                _currentName = fullName;
                _currentType = string.IsNullOrEmpty(fullName) ? null : AssemblyTool.GetType(fullName);
            }

            string text = _currentType?.Name ?? (string.IsNullOrEmpty(fullName) ? $"选择{label}脚本" : "脚本未找到");
            bool canBind = DomainScriptIndex.CanBind(baseType, _currentType);
            var content = new GUIContent(text, string.IsNullOrEmpty(fullName) ? $"选择可实例化的 {baseType.Name} 脚本。" : fullName);
            var rect = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), new GUIContent("运行脚本"));
            if (EditorGUI.DropdownButton(rect, content, FocusType.Keyboard, EditorStyles.popup))
            {
                ShowScripts(rect, name, guidPath, baseType, clearLabel);
            }
            if (!string.IsNullOrEmpty(fullName) && !canBind)
            {
                EditorGUILayout.HelpBox($"当前配置的{label}脚本无法解析或实例化，请重新选择。", MessageType.Warning);
            }

            using (new EditorGUI.DisabledScope(!canBind))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("打开脚本"))
                {
                    DomainRootInspectorGUI.OpenAsset(ResolveGuid());
                }
                if (GUILayout.Button("定位脚本"))
                {
                    DomainRootInspectorGUI.SelectAsset(ResolveGuid());
                }
            }

            string ResolveGuid()
            {
                using var guid = name.serializedObject.FindProperty(guidPath);
                return new DomainScriptIndex(baseType, DomainScriptIndex.Scripts).Resolve(guid.stringValue, fullName).Guid;
            }
        }

        private static void ShowScripts(Rect rect, SerializedProperty name, string guidPath, Type baseType, string clearLabel)
        {
            // 弹出菜单的回调可能晚于本次 Inspector 绘制，不在闭包中保留 SerializedProperty。
            var target = name.serializedObject.targetObject;
            string namePath = name.propertyPath;
            string currentName = name.stringValue;
            var window = EditorWindow.focusedWindow;
            var menu = new GenericMenu();
            if (clearLabel != null)
            {
                menu.AddItem(new GUIContent(clearLabel), string.IsNullOrEmpty(currentName), () => Bind("", ""));
                menu.AddSeparator(string.Empty);
            }

            int initialItems = menu.GetItemCount();
            var entries = DomainScriptIndex.Scripts.Where(item => DomainScriptIndex.CanBind(baseType, item.Type))
                .GroupBy(item => item.Type.FullName).OrderBy(group => group.Key, StringComparer.Ordinal);
            foreach (var group in entries)
            {
                if (group.Count() > 1)
                {
                    menu.AddDisabledItem(new GUIContent(group.Key + "（类型全名重复）"));
                    continue;
                }

                var entry = group.First();
                menu.AddItem(new GUIContent(group.Key), currentName == group.Key, () => Bind(entry.Guid, group.Key));
            }
            if (menu.GetItemCount() == initialItems)
            {
                menu.AddDisabledItem(new GUIContent($"项目中没有可实例化的 {baseType.Name} 脚本"));
            }
            menu.DropDown(rect);

            void Bind(string guid, string fullName)
            {
                if (!DomainRootInspectorGUI.CanEdit(target))
                {
                    return;
                }
                if (!string.IsNullOrEmpty(guid))
                {
                    var script = AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(guid));
                    var selected = script ? script.GetClass() : null;
                    if (!DomainScriptIndex.CanBind(baseType, selected) || selected.FullName != fullName)
                    {
                        return;
                    }
                }

                using var serialized = new SerializedObject(target);
                using var key = serialized.FindProperty(guidPath);
                using var type = serialized.FindProperty(namePath);
                key.stringValue = guid;
                type.stringValue = fullName;
                if (serialized.ApplyModifiedProperties())
                {
                    AssetDatabase.SaveAssetIfDirty(target);
                }
                if (window)
                {
                    window.Repaint();
                }
            }
        }
    }
}
