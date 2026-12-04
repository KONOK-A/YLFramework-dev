#if UNITY_EDITOR

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using YLFramework.Attributes;
using YLFramework.Foundation;
using YLFramework.Mission;


namespace YLFramework.Editor.Mission
{
    /// <summary>为任务定义选择运行脚本，维护类型全名与脚本 GUID，并提供打开和定位入口。</summary>
    public class CustomMissionConfigDataClassGui : CustomPropertyGui
    {

        private string _currentMissionTypeName;
        private Type _currentMissionType;

        /// <summary>显示运行脚本，提供打开与定位入口，并在选择后更新脚本 GUID 和全名。</summary>
        public override void OnPropertyGui(SerializedProperty classFullNameProperty)
        {
            string className = classFullNameProperty.stringValue;
            if (_currentMissionTypeName != className)
            {
                _currentMissionTypeName = className;
                _currentMissionType = string.IsNullOrEmpty(className) ? null : AssemblyTool.GetType(className);
            }

            string text = _currentMissionType?.Name ?? (string.IsNullOrEmpty(className) ? "选择任务脚本" : "脚本未找到");
            var content = new GUIContent(text, string.IsNullOrEmpty(className) ? "选择 MissionBase 的派生脚本。" : className);
            var rect = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), new GUIContent("运行脚本"));
            if (EditorGUI.DropdownButton(rect, content, FocusType.Keyboard, EditorStyles.popup))
            {
                ShowScripts(rect, (MissionConfigData)classFullNameProperty.serializedObject.targetObject, className);
            }

            if (!string.IsNullOrEmpty(className) && _currentMissionType == null)
            {
                EditorGUILayout.HelpBox("当前配置的任务脚本类型无法解析，请重新选择。", MessageType.Warning);
            }

            using var guid = classFullNameProperty.serializedObject.FindProperty(nameof(MissionConfigData.missionTypeGuid));
            using (new EditorGUI.DisabledScope(_currentMissionType == null))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("打开脚本"))
                {
                    OpenAsset(GetGuid(guid.stringValue, className));
                }
                if (GUILayout.Button("定位脚本"))
                {
                    SelectAsset(GetGuid(guid.stringValue, className));
                }
            }
        }

        private static void ShowScripts(Rect rect, MissionConfigData mission, string currentName)
        {
            var window = EditorWindow.focusedWindow;
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("清除绑定"), string.IsNullOrEmpty(currentName), () => BindScript(mission, null, window));
            menu.AddSeparator(string.Empty);
            foreach (var script in GetAllMissionTypes())
            {
                var type = script.GetClass();
                menu.AddItem(new GUIContent(type.FullName), type.FullName == currentName,
                    () => BindScript(mission, script, window));
            }
            menu.DropDown(rect);
        }

        private static void BindScript(MissionConfigData mission, MonoScript script, EditorWindow window)
        {
            if (!mission)
            {
                return;
            }

            using var serialized = new SerializedObject(mission);
            using var guid = serialized.FindProperty(nameof(MissionConfigData.missionTypeGuid));
            using var name = serialized.FindProperty(nameof(MissionConfigData.missionTypeClassFullName));
            guid.stringValue = script ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(script)) : string.Empty;
            name.stringValue = script ? script.GetClass()?.FullName ?? string.Empty : string.Empty;
            serialized.ApplyModifiedProperties();
            AssetDatabase.SaveAssetIfDirty(mission);
            if (window)
            {
                window.Repaint();
            }
        }

        /// <summary>扫描 MissionBase 派生类脚本作为候选，不检查抽象性或公共无参构造器。</summary>
        public static List<MonoScript> GetAllMissionTypes()
        {
            List<MonoScript> states = new List<MonoScript>();

            string[] scripts = AssetDatabase.FindAssets("t:Script");

            foreach (var item in scripts)
            {
                string path = AssetDatabase.GUIDToAssetPath(item);
                MonoScript script = AssetDatabase.LoadAssetAtPath<MonoScript>(path);

                if (script == null)
                {
                    continue;
                }

                Type type = script.GetClass();

                if (type == null)
                {
                    continue;
                }

                if (type.IsSubclassOf(typeof(MissionBase)))
                {
                    states.Add(script);
                }
            }

            return states;
        }

        /// <summary>现有 GUID 无效时按类型全名扫描脚本，未找到替代项则原样返回 GUID。</summary>
        private static string GetGuid(string guid, string classFullName)
        {
            if (!IsValid(guid) && !string.IsNullOrEmpty(classFullName))
            {
                string[] paths = AssetDatabase.FindAssets("t:Script");
                foreach (var item in paths)
                {
                    string assetPath = AssetDatabase.GUIDToAssetPath(item);
                    MonoScript script = AssetDatabase.LoadAssetAtPath<MonoScript>(assetPath);
                    if (script != null && script.GetClass() != null && script.GetClass().FullName.Equals(classFullName))
                    {
                        return item;
                    }
                }
            }

            return guid;
        }


        /// <summary>判断 GUID 是否能解析到可加载资产，不核验其类型与任务脚本是否一致。</summary>
        private static bool IsValid(string guid)
        {
            string assetPath = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(assetPath))
            {
                return false;
            }

            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(assetPath) == null)
            {
                return false;
            }

            return true;
        }

        /// <summary>解析脚本 GUID 的资产路径，并请求 Unity 打开该资产。</summary>
        public static void OpenAsset(string guid)
        {
            if (string.IsNullOrEmpty(guid))
            {
                return;
            }

            string assetPath = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(assetPath))
            {
                return;
            }

            AssetDatabase.OpenAsset(AssetDatabase.LoadAssetAtPath(assetPath, typeof(UnityEngine.Object)));
        }


        /// <summary>按 GUID 定位资产，设置当前编辑器选择并高亮。</summary>
        public static void SelectAsset(string guid)
        {
            if (string.IsNullOrEmpty(guid))
            {
                return;
            }

            string assetPath = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(assetPath))
            {
                return;
            }

            UnityEngine.Object obj = AssetDatabase.LoadAssetAtPath(assetPath, typeof(UnityEngine.Object));
            Selection.activeObject = obj;
            EditorGUIUtility.PingObject(obj);
        }


    }

}

#endif
