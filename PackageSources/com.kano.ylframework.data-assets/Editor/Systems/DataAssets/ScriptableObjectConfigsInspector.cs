using System;
using UnityEditor;
using UnityEngine;
using YLFramework.DataAssets;

namespace YLFramework.Editor.DataAssets
{
    /// <summary>配置根检查器，展示类型绑定、数据诊断、作者窗口及目标资产保存入口。</summary>
    [CustomEditor(typeof(ScriptableObjectConfigs), true)]
    public sealed class ScriptableObjectConfigsInspector : UnityEditor.Editor
    {
        /// <summary>编辑配表显示字段与基类绑定，显示诊断和显式保存入口。</summary>
        public override void OnInspectorGUI()
        {
            var root = (ScriptableObjectConfigs)target;
            bool canEdit = ScriptableObjectConfigsController.CanEditRoot(root);
            if (!canEdit)
            {
                EditorGUILayout.HelpBox("当前配表只读。", MessageType.Info);
            }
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

        internal static bool IsCustomField(SerializedProperty property) =>
            property.propertyPath is not ("m_Script" or nameof(ScriptableObjectConfigs.displayName)
                or nameof(ScriptableObjectConfigs.configs) or nameof(ScriptableObjectConfigs.typeScriptGuid));

        private static void DrawSettings(SerializedObject data, ScriptableObjectConfigs root, bool canEdit)
        {
            data.Update();
            using (new EditorGUI.DisabledScope(!canEdit))
            {
                using var displayName = data.FindProperty(nameof(ScriptableObjectConfigs.displayName));
                EditorGUILayout.PropertyField(displayName, new GUIContent("显示名称", displayName.tooltip));
                EditorGUILayout.LabelField(new GUIContent("资产名", "ScriptableObjectManager.GetConfig 使用此资产名查询。"),
                    new GUIContent(root.name, AssetDatabase.GetAssetPath(root)));
            }
            using var property = data.GetIterator();
            bool enter = true;
            while (property.NextVisible(enter))
            {
                enter = false;
                if (!IsCustomField(property))
                {
                    continue;
                }
                if (canEdit)
                {
                    EditorGUILayout.PropertyField(property, true);
                }
                else
                {
                    ScriptableObjectDataInspector.DrawReadOnlyProperty(property);
                }
            }
            if (canEdit)
            {
                data.ApplyModifiedProperties();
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
                return;
            }
            try
            {
                ScriptableObjectConfigsController.SetDataType(root, next);
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException)
            {
                EditorUtility.DisplayDialog("绑定条目基类失败", error.Message, "关闭");
            }
        }

        /// <summary>显示配表诊断及定位操作，点击解除引用时重新核对原槽位。</summary>
        /// <param name="root">待诊断的配表，只有可编辑的根才提供解除引用操作。</param>
        /// <exception cref="InvalidOperationException">解除引用时根或槽位已失效。</exception>
        public static void DrawDiagnostics(ScriptableObjectConfigs root)
        {
            bool canEdit = ScriptableObjectConfigsController.CanEditRoot(root);
            foreach (var issue in ScriptableObjectConfigsController.Validate(root))
            {
                string message = issue.Row >= 0 ? $"第 {issue.Row + 1} 行 · {issue.Message}" : issue.Message;
                EditorGUILayout.HelpBox(message, MessageType.Error);
                if (issue.Row < 0)
                {
                    continue;
                }
                using var row = new EditorGUILayout.HorizontalScope();
                if (issue.Asset && GUILayout.Button("定位资产", EditorStyles.miniButton))
                {
                    EditorGUIUtility.PingObject(issue.Asset);
                }
                if (canEdit && GUILayout.Button("解除引用（可撤销）", EditorStyles.miniButton))
                {
                    ScriptableObjectConfigsController.RemoveReference(root, issue.Row, issue.SlotAsset);
                    GUIUtility.ExitGUI();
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
