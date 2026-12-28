#if UNITY_EDITOR

using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using YLFramework.Attributes;
using YLFramework.Mission;
using YLFramework.Editor.Domain;


namespace YLFramework.Editor.Mission
{
    /// <summary>任务 ID 编辑绘制器，跨项目任务配表检查占用并同步条目资产名称。</summary>
    public class CustomMissionConfigDataIdGui : CustomPropertyGui
    {

        private string _validationMessage;

        /// <summary>创建绘制器，并请求接入 Inspector 在 ID 变化后重载列表树。</summary>
        public CustomMissionConfigDataIdGui() : base(true)
        {
        }

        /// <summary>延迟提交任务 ID。此绘制器会跨表检查占用，运行时则只要求表内唯一。</summary>
        /// <param name="serializedProperty">当前任务的整数 ID 字段，提交后同步所属资产名称。</param>
        public override void OnPropertyGui(SerializedProperty serializedProperty)
        {
            var rect = EditorGUILayout.GetControlRect();
            using var scope = new EditorGUI.PropertyScope(rect, new GUIContent("任务 ID", "在所有任务配表中保持唯一。"),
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
            var mission = (MissionConfigData)property.serializedObject.targetObject;
            if (ContainsId(id, mission))
            {
                return $"任务 ID {id} 已被占用，请输入其他 ID。";
            }
            if (!DomainInspectorFields.EnsureParent(property.serializedObject, owner))
            {
                return "所属配表缺失，无法修改 ID。";
            }

            property.intValue = id;
            property.serializedObject.ApplyModifiedProperties();
            mission.Rename();
            return null;
        }

        private static bool ContainsId(int id, MissionConfigData source)
        {
            foreach (var root in GetAllConfigs())
            {
                if (root.missions == null)
                {
                    continue;
                }
                foreach (var mission in root.missions)
                {
                    if (mission && mission != source && mission.id == id)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>扫描并返回可加载的任务配表资产，结果使用新的列表保存。</summary>
        /// <returns>供跨表 ID 校验使用的根资产新列表，后续扫描不会重填。</returns>
        public static List<MissionsConfig> GetAllConfigs() =>
            DomainAssetOwnership.FindConfigs(new List<MissionsConfig>());

    }

}

#endif
