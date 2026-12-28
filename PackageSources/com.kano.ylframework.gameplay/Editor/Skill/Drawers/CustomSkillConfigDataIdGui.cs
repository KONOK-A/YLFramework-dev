#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using YLFramework.Attributes;
using YLFramework.Skill;
using YLFramework.Editor.Domain;

namespace YLFramework.Editor.Skill
{
    /// <summary>跨全部源技能配表校验 ID 占用，并在有效改动后同步条目资产名称。</summary>
    public class CustomSkillConfigDataIdGui : CustomPropertyGui
    {
        private string _validationMessage;

        /// <summary>创建 ID 绘制器，请求接入 Inspector 在值改变后重载技能树。</summary>
        public CustomSkillConfigDataIdGui() : base(true)
        {
        }

        /// <summary>延迟提交未占用的 ID，应用字段修改后请求资产改名并清空父配表查找缓存。</summary>
        /// <param name="serializedProperty">当前技能条目的整数 ID 字段。</param>
        public override void OnPropertyGui(SerializedProperty serializedProperty)
        {
            var rect = EditorGUILayout.GetControlRect();
            using var scope = new EditorGUI.PropertyScope(rect, new GUIContent("技能 ID", "在所有技能配表中保持唯一。"),
                serializedProperty);
            EditorGUI.BeginChangeCheck();
            int id = EditorGUI.DelayedIntField(rect, scope.content, serializedProperty.intValue);
            if (EditorGUI.EndChangeCheck())
            {
                _validationMessage = SetId(serializedProperty, id);
            }

            if (!string.IsNullOrEmpty(_validationMessage))
            {
                EditorGUILayout.HelpBox(_validationMessage, MessageType.Error);
            }
        }

        internal static string SetId(SerializedProperty property, int id, ScriptableObject owner = null)
        {
            var skill = (SkillConfigData)property.serializedObject.targetObject;
            if (IsIdTaken(id, skill))
            {
                return $"技能 ID {id} 已被占用，请输入其他 ID。";
            }
            if (!DomainInspectorFields.EnsureParent(property.serializedObject, owner))
            {
                return "所属配表缺失，无法修改 ID。";
            }

            property.intValue = id;
            property.serializedObject.ApplyModifiedProperties();
            skill.Rename();
            return null;
        }

        private static bool IsIdTaken(int id, SkillConfigData current)
        {
            foreach (var root in GetAllConfigs())
            {
                if (root.skills == null)
                {
                    continue;
                }
                foreach (var skill in root.skills)
                {
                    if (skill && skill != current && skill.id == id)
                    {
                        return true;
                    }
                }
            }
            return false;
        }


        /// <summary>扫描并返回新的可加载技能源配表列表，用于全局 ID 占用检查。</summary>
        internal static List<SkillsConfig> GetAllConfigs() =>
            DomainAssetOwnership.FindConfigs(new List<SkillsConfig>());
    }


}
#endif
