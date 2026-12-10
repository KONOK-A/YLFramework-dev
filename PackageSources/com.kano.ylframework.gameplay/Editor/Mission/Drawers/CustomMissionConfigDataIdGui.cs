#if UNITY_EDITOR

using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using YLFramework.Attributes;
using YLFramework.Mission;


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

        public override void OnPropertyGui(SerializedProperty serializedProperty)
        {
            var rect = EditorGUILayout.GetControlRect();
            using var scope = new EditorGUI.PropertyScope(rect, new GUIContent("任务 ID", "在所有任务配表中保持唯一。"),
                serializedProperty);
            EditorGUI.BeginChangeCheck();
            int id = EditorGUI.DelayedIntField(rect, scope.content, serializedProperty.intValue);
            if (EditorGUI.EndChangeCheck())
            {
                var mission = (MissionConfigData)serializedProperty.serializedObject.targetObject;
                if (ContainsId(id, mission))
                {
                    _validationMessage = $"任务 ID {id} 已被占用，请输入其他 ID。";
                }
                else
                {
                    _validationMessage = null;
                    serializedProperty.intValue = id;
                    serializedProperty.serializedObject.ApplyModifiedProperties();
                    mission.Rename();
                }
            }

            if (!string.IsNullOrEmpty(_validationMessage))
            {
                EditorGUILayout.HelpBox(_validationMessage, MessageType.Error);
            }
        }

        private static bool ContainsId(int id, MissionConfigData source)
        {
            foreach (var root in GetAllConfigs())
            {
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
        public static List<MissionsConfig> GetAllConfigs()
        {
            List<MissionsConfig> allConfigs = new List<MissionsConfig>();

            string[] guids = AssetDatabase.FindAssets(string.Format("t:{0}", typeof(MissionsConfig).FullName));
            if (guids == null || guids.Length == 0)
            {
                return allConfigs;
            }

            foreach (var item in guids)
            {
                string assetpath = AssetDatabase.GUIDToAssetPath(item);
                if (string.IsNullOrEmpty(assetpath))
                {
                    continue;
                }

                MissionsConfig config = AssetDatabase.LoadAssetAtPath<MissionsConfig>(assetpath);
                if (config == null)
                {
                    continue;
                }

                allConfigs.Add(config);
            }

            return allConfigs;
        }

    }

}

#endif
