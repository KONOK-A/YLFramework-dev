using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using YLFramework.DataAssets;

namespace YLFramework.Editor.DataAssets
{
    /// <summary>配置根检查器，展示类型绑定、数据诊断、作者窗口及目标资产保存入口。</summary>
    [CustomEditor(typeof(ScriptableObjectConfigs), true)]
    public sealed class ScriptableObjectConfigsInspector : UnityEditor.Editor
    {
        /// <summary>编辑根显示字段与类型约束，并提供显式保存入口；工作簿操作由可选Excel作者面板负责。</summary>
        public override void OnInspectorGUI()
        {
            var root = (ScriptableObjectConfigs)target;
            bool canEdit = ScriptableObjectConfigsController.CanEditRoot(root);
            DrawSettings(serializedObject, root, canEdit);
            DrawDiagnostics(root);
            if (GUILayout.Button("打开通用数据配置"))
            {
                ConfigsWindow.Open(root);
            }
            using (new EditorGUI.DisabledScope(!canEdit))
            {
                if (GUILayout.Button("保存配表及自有条目"))
                {
                    ScriptableObjectConfigsController.Save(root);
                }
            }
        }

        // 配表设置同时供主窗口与独立 Inspector 使用。
        internal static bool DrawSettings(SerializedObject data, ScriptableObjectConfigs root, bool canEdit)
        {
            data.Update();
            bool changed = false;
            using (new EditorGUI.DisabledScope(!canEdit))
            {
                using var displayName = data.FindProperty(nameof(ScriptableObjectConfigs.displayName));
                EditorGUILayout.PropertyField(displayName, new GUIContent("显示名称", displayName.tooltip));
                EditorGUILayout.LabelField(new GUIContent("资产名", "ScriptableObjectManager.GetConfig 使用此资产名查询。"),
                    new GUIContent(root.name, AssetDatabase.GetAssetPath(root)));
                DrawPropertiesExcluding(data, "m_Script", nameof(ScriptableObjectConfigs.displayName),
                    nameof(ScriptableObjectConfigs.configs), nameof(ScriptableObjectConfigs.typeScriptGuid));
                if (canEdit)
                {
                    changed = data.ApplyModifiedProperties();
                }
            }

            EditorGUILayout.Space(8);
            GUIContent typeLabel;
            bool invalidBinding = false;
            try
            {
                var type = root.GetDataType();
                typeLabel = new GUIContent(type.Name, type.FullName);
            }
            catch (InvalidOperationException error)
            {
                invalidBinding = true;
                typeLabel = new GUIContent("绑定失效", error.Message);
            }
            EditorGUILayout.LabelField(new GUIContent("条目基类"), typeLabel);

            using var readOnly = new EditorGUI.DisabledScope(!canEdit);
            var script = AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(root.typeScriptGuid));
            var bindingLabel = new GUIContent("基类脚本",
                "留空时用 ScriptableObjectData 作为条目基类。新建菜单列出可实例化的基类及派生类。");
            EditorGUI.BeginChangeCheck();
            var next = (MonoScript)EditorGUILayout.ObjectField(bindingLabel, script, typeof(MonoScript), false);
            bool bindingChanged = EditorGUI.EndChangeCheck();
            if (invalidBinding && GUILayout.Button("清除无效绑定"))
            {
                next = null;
                bindingChanged = true;
            }
            if (!canEdit || !bindingChanged)
            {
                return changed;
            }
            try
            {
                ScriptableObjectConfigsController.SetDataType(root, next);
                return true;
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException)
            {
                EditorUtility.DisplayDialog("绑定条目基类失败", error.Message, "关闭");
                return changed;
            }
        }

        /// <summary>显示根诊断及条目定位按钮，解除引用须由作者明确点击并通过槽位快照校验。</summary>
        public static void DrawDiagnostics(ScriptableObjectConfigs root)
        {
            Action<DataAssetDiagnostic> unlink = null;
            if (ScriptableObjectConfigsController.CanEditRoot(root))
            {
                unlink = issue =>
                {
                    ScriptableObjectConfigsController.RemoveReference(root, issue.Row, issue.SlotAsset);
                    GUIUtility.ExitGUI();
                };
            }
            DrawDiagnostics(ScriptableObjectConfigsController.Validate(root),
                issue => EditorGUIUtility.PingObject(issue.Asset), unlink, false);
        }

        internal static void DrawDiagnostics(IReadOnlyList<DataAssetDiagnostic> issues, Action<DataAssetDiagnostic> locate,
            Action<DataAssetDiagnostic> unlink, bool locateInList)
        {
            string locateLabel = locateInList ? "定位列表行" : "定位资产";
            foreach (var issue in issues)
            {
                string message = issue.Row >= 0 ? $"第 {issue.Row + 1} 行 · {issue.Message}" : issue.Message;
                EditorGUILayout.HelpBox(message, MessageType.Error);
                if (issue.Row < 0)
                {
                    continue;
                }
                using var row = new EditorGUILayout.HorizontalScope();
                if ((issue.Asset || locateInList) && GUILayout.Button(locateLabel, EditorStyles.miniButton))
                {
                    locate(issue);
                }
                if (unlink != null && GUILayout.Button("解除引用（可撤销）", EditorStyles.miniButton))
                {
                    unlink(issue);
                }
            }
        }

        /// <summary>将配置根的资产打开操作转交作者窗口，其他资产仍由默认处理器处理。</summary>
        [UnityEditor.Callbacks.OnOpenAsset]
        private static bool OnOpenAsset(int instanceId, int line)
        {
            var root = EditorUtility.InstanceIDToObject(instanceId) as ScriptableObjectConfigs;
            if (!root)
            {
                return false;
            }

            ConfigsWindow.Open(root);
            return true;
        }
    }
}
