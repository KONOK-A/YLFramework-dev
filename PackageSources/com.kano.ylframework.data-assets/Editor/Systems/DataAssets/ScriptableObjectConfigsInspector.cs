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
            serializedObject.Update();
            var displayName = serializedObject.FindProperty(nameof(ScriptableObjectConfigs.displayName));
            EditorGUILayout.PropertyField(displayName, new GUIContent("显示名称", displayName.tooltip));
            DrawPropertiesExcluding(serializedObject, "m_Script", nameof(ScriptableObjectConfigs.displayName), "configs", "typeScriptGuid");
            serializedObject.ApplyModifiedProperties();
            var script = AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(root.typeScriptGuid));
            EditorGUI.BeginChangeCheck();
            var next = (MonoScript)EditorGUILayout.ObjectField("数据类型", script, typeof(MonoScript), false);
            if (EditorGUI.EndChangeCheck())
            {
                try
                {
                    ScriptableObjectConfigsController.SetDataType(root, next);
                }
                catch (System.Exception error) when (error is System.ArgumentException || error is System.InvalidOperationException)
                {
                    EditorUtility.DisplayDialog("配置数据类型", error.Message, "关闭");
                }
            }
            if (!script && !string.IsNullOrEmpty(root.typeScriptGuid) && GUILayout.Button("清除无效的类型绑定"))
            {
                ScriptableObjectConfigsController.SetDataType(root, null);
            }

            EditorGUILayout.HelpBox("类型绑定为空时，可使用 ScriptableObjectData 及其所有具体派生类。绑定脚本后，可使用所绑定的类型及其派生类。", MessageType.Info);
            DrawDiagnostics(root);
            if (GUILayout.Button("打开通用数据配置"))
            {
                ConfigsWindow.Open(root);
            }

            if (GUILayout.Button("保存配置根及所属条目"))
            {
                ScriptableObjectConfigsController.Save(root);
            }
        }

        /// <summary>显示根诊断及条目定位按钮，解除引用须由作者明确点击并通过槽位快照校验。</summary>
        public static void DrawDiagnostics(ScriptableObjectConfigs root)
        {
            foreach (var issue in ScriptableObjectConfigsController.Validate(root))
            {
                EditorGUILayout.HelpBox((issue.Row >= 0 ? "第 " + issue.Row + " 行：" : string.Empty) + issue.Message, MessageType.Error);
                GUILayout.BeginHorizontal();
                if (issue.Asset && GUILayout.Button("定位条目"))
                {
                    EditorGUIUtility.PingObject(issue.Asset);
                }

                var unlink = issue.Row >= 0 && GUILayout.Button("解除引用（可撤销）");
                GUILayout.EndHorizontal();
                if (unlink)
                {
                    ScriptableObjectConfigsController.RemoveReference(root, issue.Row, issue.Asset);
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
