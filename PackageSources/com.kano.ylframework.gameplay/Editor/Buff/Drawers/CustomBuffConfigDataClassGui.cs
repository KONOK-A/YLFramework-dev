#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using YLFramework.Attributes;
using YLFramework.Foundation;
using YLFramework.Buff;

namespace YLFramework.Editor.Buff
{
    /// <summary>为 Buff 定义选择运行脚本，同步类型全名与 GUID，并提供脚本打开和定位入口。</summary>
    public class CustomBuffConfigDataClassGui : CustomPropertyGui
    {
        private string _currentBuffClassFullName;
        private Type _currentBuffClassType;

        /// <summary>显示当前类型并用完整名称作为提示，脚本操作按详情区宽度独立排列。</summary>
        public override void OnPropertyGui(SerializedProperty buffClassFullNameProperty)
        {
            string className = buffClassFullNameProperty.stringValue;
            if (_currentBuffClassFullName != className)
            {
                _currentBuffClassFullName = className;
                _currentBuffClassType = string.IsNullOrEmpty(className) ? null : AssemblyTool.GetType(className);
            }

            string text = _currentBuffClassType?.Name ?? (string.IsNullOrEmpty(className) ? "选择 Buff 脚本" : "脚本未找到");
            var content = new GUIContent(text, string.IsNullOrEmpty(className) ? "选择 BuffBase 的派生脚本。" : className);
            var rect = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), new GUIContent("运行脚本"));
            if (EditorGUI.DropdownButton(rect, content, FocusType.Keyboard, EditorStyles.popup))
            {
                ShowScripts(rect, (BuffConfigData)buffClassFullNameProperty.serializedObject.targetObject, className);
            }

            if (!string.IsNullOrEmpty(className) && _currentBuffClassType == null)
            {
                EditorGUILayout.HelpBox("当前配置的 Buff 脚本类型无法解析。可在上方重新选择。", MessageType.Warning);
            }

            using (new EditorGUI.DisabledScope(_currentBuffClassType == null))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("打开脚本"))
                {
                    OpenAsset(ResolveScriptGuid(buffClassFullNameProperty));
                }
                if (GUILayout.Button("定位脚本"))
                {
                    SelectAsset(ResolveScriptGuid(buffClassFullNameProperty));
                }
            }
        }

        private static string ResolveScriptGuid(SerializedProperty typeProperty)
        {
            using var guid = typeProperty.serializedObject.FindProperty(nameof(BuffConfigData.buffClassGuid));
            return GetGuid(guid.stringValue, typeProperty.stringValue);
        }

        private static void ShowScripts(Rect rect, BuffConfigData buff, string currentType)
        {
            var window = EditorWindow.focusedWindow;
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("无"), string.IsNullOrEmpty(currentType), () =>
            {
                BindScript(buff, null);
                if (window)
                {
                    window.Repaint();
                }
            });

            var scripts = GetAllStatesType();
            if (scripts.Count > 0)
            {
                menu.AddSeparator(string.Empty);
            }
            foreach (var script in scripts)
            {
                var type = script.GetClass();
                menu.AddItem(new GUIContent(type.FullName), currentType == type.FullName, () =>
                {
                    BindScript(buff, script);
                    if (window)
                    {
                        window.Repaint();
                    }
                });
            }
            if (scripts.Count == 0)
            {
                menu.AddDisabledItem(new GUIContent("项目中没有 BuffBase 派生脚本"));
            }
            menu.DropDown(rect);
        }

        private static void BindScript(BuffConfigData buff, MonoScript script)
        {
            if (!buff)
            {
                return;
            }

            string guidValue = script ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(script)) : string.Empty;
            string className = script ? script.GetClass()?.FullName : string.Empty;
            if (script && (string.IsNullOrEmpty(guidValue) || string.IsNullOrEmpty(className)))
            {
                return;
            }

            using var serialized = new SerializedObject(buff);
            using var guid = serialized.FindProperty(nameof(BuffConfigData.buffClassGuid));
            using var type = serialized.FindProperty(nameof(BuffConfigData.buffClassFullName));
            guid.stringValue = guidValue;
            type.stringValue = className;
            serialized.ApplyModifiedProperties();
            AssetDatabase.SaveAssetIfDirty(buff);
        }

        /// <summary>扫描 BuffBase 派生类脚本，不排除抽象类型，也不检查公共无参构造器。</summary>
        public static List<MonoScript> GetAllStatesType()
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

                if (type.IsSubclassOf(typeof(BuffBase)))
                {
                    states.Add(script);
                }
            }

            return states;
        }


        /// <summary>已有 GUID 无效时按类型全名扫描替代脚本，未找到则原样返回 GUID。</summary>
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


        /// <summary>判断 GUID 能否解析到可加载资产，不核对其是否为匹配的 Buff 脚本。</summary>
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

        /// <summary>解析非空脚本 GUID 对应路径并请求打开资产。</summary>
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


        /// <summary>按脚本 GUID 设置编辑器选择并高亮对应资产。</summary>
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
