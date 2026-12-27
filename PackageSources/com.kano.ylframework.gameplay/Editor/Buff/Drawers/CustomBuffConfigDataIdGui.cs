#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using YLFramework.Attributes;
using YLFramework.Buff;
using YLFramework.Editor.Domain;

namespace YLFramework.Editor.Buff
{
    /// <summary>跨全部源 Buff 配表校验 ID 占用，并在有效改动后同步条目资产名称。</summary>
    public class CustomBuffConfigDataIdGui : CustomPropertyGui
    {
        private string _validationMessage;

        /// <summary>创建 ID 绘制器，请求接入 Inspector 在值改变后重载 Buff 树。</summary>
        public CustomBuffConfigDataIdGui() : base(true)
        {
        }

        /// <summary>延迟提交未占用的 ID，应用字段修改后请求资产改名并清空父配表查找缓存。</summary>
        /// <param name="serializedProperty">当前 Buff 定义中的整数 ID 字段。</param>
        public override void OnPropertyGui(SerializedProperty serializedProperty)
        {
            var rect = EditorGUILayout.GetControlRect();
            using var scope = new EditorGUI.PropertyScope(rect, new GUIContent("Buff ID", "在所有 Buff 配表中保持唯一。"),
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
            var buff = (BuffConfigData)property.serializedObject.targetObject;
            if (IsIdTaken(id, buff))
            {
                return $"Buff ID {id} 已被占用，请输入其他 ID。";
            }
            if (!DomainInspectorFields.EnsureParent(property.serializedObject, owner))
            {
                return "所属配表缺失，无法修改 ID。";
            }

            property.intValue = id;
            property.serializedObject.ApplyModifiedProperties();
            buff.Rename();
            return null;
        }

        private static bool IsIdTaken(int id, BuffConfigData current)
        {
            foreach (var root in GetAllConfigs())
            {
                if (root.buffs == null)
                {
                    continue;
                }
                foreach (var buff in root.buffs)
                {
                    if (buff && buff != current && buff.id == id)
                    {
                        return true;
                    }
                }
            }
            return false;
        }


        /// <summary>扫描可加载的 Buff 配表，供跨表 ID 占用检查。</summary>
        /// <returns>本次扫描的新列表，不会被后续扫描清空。</returns>
        public static List<BuffsConfig> GetAllConfigs() =>
            DomainAssetOwnership.FindConfigs(new List<BuffsConfig>());
    }


}
#endif
