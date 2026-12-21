using UnityEditor;
using UnityEngine;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>显示状态机配置概览，并提供打开图编辑器的入口。</summary>
    [CustomEditor(typeof(RuntimeFsmController))]
    internal sealed class FsmConfigurationInspector : UnityEditor.Editor
    {
        private bool _isOverviewOpen = true;

        public override void OnInspectorGUI()
        {
            var controller = (RuntimeFsmController)target;
            if (!controller)
            {
                return;
            }

            serializedObject.UpdateIfRequiredOrScript();
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Script"), new GUIContent("脚本"));
            }

            EditorGUILayout.Space(4f);
            string path = AssetDatabase.GetAssetPath(controller);
            string guid = string.IsNullOrEmpty(path) ? string.Empty : AssetDatabase.AssetPathToGUID(path);
            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(guid)))
            {
                var open = new GUIContent("打开状态机编辑器",
                    string.IsNullOrEmpty(guid) ? "请在项目窗口选择源配置资产。" : null);
                if (GUILayout.Button(open, GUILayout.Height(24f)))
                {
                    // 只在显式打开时刷新绑定，避免 Inspector 重绘时给仅供查看的资产写入新的类型名。
                    controller.RefreshStateScripts();
                    Context.Instance.RuntimeFsmControllerGuid = guid;
                    Context.Instance.FsmControllerInstanceId = 0;
                    EditorWindow.GetWindow<FsmEditorWindow>().Show();
                }
            }

            EditorGUILayout.Space(4f);
            _isOverviewOpen = EditorGUILayout.BeginFoldoutHeaderGroup(_isOverviewOpen, "配置概览");
            EditorGUILayout.EndFoldoutHeaderGroup();
            if (_isOverviewOpen)
            {
                EditorGUILayout.LabelField("节点", controller.states?.Count.ToString() ?? "—");
                EditorGUILayout.LabelField("过渡", controller.transitions?.Count.ToString() ?? "—");
                EditorGUILayout.LabelField("参数", controller.parameters?.Count.ToString() ?? "—");
            }

            DrawPropertiesExcluding(serializedObject, "m_Script");
            serializedObject.ApplyModifiedProperties();

            if (controller.ValidateConfiguration(out string error))
            {
                return;
            }

            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("配置诊断", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(error, MessageType.Error);
            if (GUILayout.Button("复制错误", GUILayout.Height(22f)))
            {
                EditorGUIUtility.systemCopyBuffer = error;
            }
        }
    }
}
