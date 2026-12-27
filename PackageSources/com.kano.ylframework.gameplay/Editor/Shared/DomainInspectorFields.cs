using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YLFramework.Buff;
using YLFramework.Editor.Buff;
using YLFramework.Editor.Common;
using YLFramework.Equipment;
using YLFramework.Foundation;
using YLFramework.Mission;
using YLFramework.Skill;

namespace YLFramework.Editor.Domain
{
    /// <summary>统一领域配表的字段收集、归属核对和原生绘制，派生字段沿用 Unity 和业务定义。</summary>
    internal static class DomainInspectorFields
    {
        private static GUIStyle _descriptionStyle;

        /// <summary>登记可见字段。隐藏字段的副本立即释放，不再交给 Inspector 分类。</summary>
        internal static bool TryCollectVisibleField(SerializedProperty field,
            Dictionary<string, SerializedProperty> fields)
        {
            if (field.GetAttribute<HideInInspector>() != null)
            {
                field.Dispose();
                return false;
            }

            fields.Add(field.name, field);
            return true;
        }

        // 解除登记后资产及其 parent 仍可能存在。详情和菜单提交时以原表中的实际引用为准。
        internal static bool CanEditEntry(UnityEngine.Object target, ScriptableObject owner)
        {
            if (!DomainRootInspectorGUI.CanEdit(target) ||
                (target is EquipmentConfigData && EditorApplication.isPlayingOrWillChangePlaymode))
            {
                return false;
            }
            if (ReferenceEquals(owner, null))
            {
                return true;
            }
            if (!DomainRootInspectorGUI.CanEdit(owner))
            {
                return false;
            }
            return (owner, target) switch
            {
                (SkillsConfig root, SkillConfigData data) =>
                    (!data.parent || data.parent == root) && root.skills?.Contains(data) == true,
                (BuffsConfig root, BuffConfigData data) =>
                    (!data.parent || data.parent == root) && root.buffs?.Contains(data) == true,
                (MissionsConfig root, MissionConfigData data) =>
                    (!data.parent || data.parent == root) && root.missions?.Contains(data) == true,
                (BuffSystemSettings root, EffectData data) =>
                    root == BuffSystemSettings.Instance && root.ContainsEffect(data) && EffectAuthoring.CanEditAsset(data),
                (EquipmentsConfig root, EquipmentConfigData data) => root.Equipments?.Contains(data) == true,
                _ => false
            };
        }

        // 旧定义可能没有 parent。只在提交编辑时补齐，且不改挂已归属其他表的条目。
        internal static bool EnsureParent(SerializedObject serialized, ScriptableObject owner)
        {
            using var parent = serialized.FindProperty("parent");
            if (ReferenceEquals(owner, null))
            {
                return parent.objectReferenceValue;
            }
            if (!CanEditEntry(serialized.targetObject, owner) || serialized.targetObject is EquipmentConfigData)
            {
                return false;
            }
            if (parent.objectReferenceValue)
            {
                return parent.objectReferenceValue == owner;
            }
            parent.objectReferenceValue = owner;
            return true;
        }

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

        // 不同配表的派生类型可能复用字段名，按所属类型和完整字段路径匹配。
        internal static string LabelFor(SerializedProperty property) =>
            (property.serializedObject.targetObject, property.propertyPath) switch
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

        internal static void Draw(SerializedProperty property, bool includeChildren = false)
        {
            var text = LabelFor(property);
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
            bool canBind = DomainTypeRules.CanBind(baseType, _currentType);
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

        internal static void AddCreationItems(GenericMenu menu, string prefix, Func<Type> getParent,
            Type defaultType, Type runtimeBase, Action<Type, (string Guid, string FullName)> create) =>
            AddCreationItems((label, action) =>
            {
                if (action == null)
                {
                    menu.AddDisabledItem(new GUIContent(label));
                }
                else
                {
                    menu.AddItem(new GUIContent(label), false, action.Invoke);
                }
            }, prefix, getParent, defaultType, runtimeBase, create);

        internal static void AddCreationItems(YLEditorMenu menu, string prefix, Func<Type> getParent,
            Type defaultType, Type runtimeBase, Action<Type, (string Guid, string FullName)> create) =>
            AddCreationItems((label, action) => menu.Add(label, action, action == null ? label : null),
                prefix, getParent, defaultType, runtimeBase, create);

        private static void AddCreationItems(Action<string, Action> add, string prefix, Func<Type> getParent,
            Type defaultType, Type runtimeBase, Action<Type, (string Guid, string FullName)> create)
        {
            Type parent;
            try
            {
                parent = getParent();
            }
            catch (InvalidOperationException error)
            {
                add(prefix + error.Message, null);
                return;
            }

            var types = DomainScriptIndex.DerivedTypes(parent).Prepend(parent)
                .Where(DomainTypeRules.IsConcrete).Distinct().ToArray();
            if (types.Length != 1)
            {
                foreach (var type in types)
                {
                    string label = type == defaultType ? "基础配置" : type.FullName;
                    add(prefix + label, () => Create(type, default));
                }
                return;
            }

            var only = types[0];
            add(prefix + "空白配置", () => Create(only, default));
            foreach (var group in Candidates(runtimeBase))
            {
                if (group.Count() != 1)
                {
                    add(prefix + group.Key + "（类型全名重复）", null);
                    continue;
                }

                var choice = (group.First().Guid, group.Key);
                add(prefix + group.Key, () => Create(only, choice));
            }

            void Create(Type type, (string Guid, string FullName) script)
            {
                try
                {
                    if (!string.IsNullOrEmpty(script.Guid) && !Matches(runtimeBase, script.Guid, script.FullName))
                    {
                        throw new InvalidOperationException("运行脚本已变更，请重新选择。");
                    }
                    create(type, script);
                }
                catch (InvalidOperationException error)
                {
                    EditorUtility.DisplayDialog("无法新建条目", error.Message, "确定");
                }
            }
        }

        internal static IEnumerable<IGrouping<string, (string Guid, Type Type)>> Candidates(Type baseType) =>
            DomainScriptIndex.Scripts.Where(item => DomainTypeRules.CanBind(baseType, item.Type))
                .GroupBy(item => item.Type.FullName).OrderBy(group => group.Key, StringComparer.Ordinal);

        private static bool Matches(Type baseType, string guid, string fullName)
        {
            var script = AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(guid));
            var selected = script ? script.GetClass() : null;
            return DomainTypeRules.CanBind(baseType, selected) && selected.FullName == fullName;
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
            foreach (var group in Candidates(baseType))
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
                if (TryBind(target, namePath, guidPath, baseType, guid, fullName) && window)
                {
                    window.Repaint();
                }
            }
        }

        internal static bool TryBind(UnityEngine.Object target, string namePath, string guidPath, Type baseType,
            string guid, string fullName, ScriptableObject owner = null)
        {
            if (!DomainRootInspectorGUI.CanEdit(target) ||
                (!string.IsNullOrEmpty(guid) && !Matches(baseType, guid, fullName)))
            {
                return false;
            }

            using var serialized = new SerializedObject(target);
            using var key = serialized.FindProperty(guidPath);
            using var type = serialized.FindProperty(namePath);
            key.stringValue = guid;
            type.stringValue = fullName;
            if (!ReferenceEquals(owner, null) && serialized.hasModifiedProperties &&
                !DomainInspectorFields.EnsureParent(serialized, owner))
            {
                return false;
            }
            if (!serialized.ApplyModifiedProperties())
            {
                return false;
            }
            AssetDatabase.SaveAssetIfDirty(target);
            return true;
        }
    }
}
