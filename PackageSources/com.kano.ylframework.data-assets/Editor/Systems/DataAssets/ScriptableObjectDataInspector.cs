using UnityEditor;
using UnityEngine;
using YLFramework.DataAssets;

namespace YLFramework.Editor.DataAssets
{
    /// <summary>配置条目检查器，只允许编辑由条目声明父根实际拥有的资产。</summary>
    [CustomEditor(typeof(ScriptableObjectData), true)]
    public sealed class ScriptableObjectDataInspector : UnityEditor.Editor
    {
        /// <summary>显示只读父根，校验所有权后编辑身份与序列化字段，并使相关根索引失效。</summary>
        public override void OnInspectorGUI()
        {
            var data = (ScriptableObjectData)target;
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.ObjectField("所属配置根", data.parent, typeof(ScriptableObjectConfigs), false);
            }

            var owned = ScriptableObjectConfigsController.IsOwned(data.parent, data);
            if (!owned)
            {
                EditorGUILayout.HelpBox("此条目不归当前引用的配置根所有，在这里仅供查看。解除引用会保留外部资产。", MessageType.Warning);
            }

            using (new EditorGUI.DisabledScope(!owned))
            {
                EditorGUI.BeginChangeCheck();
                var id = EditorGUILayout.DelayedIntField("ID", data.id);
                var displayName = EditorGUILayout.DelayedTextField("名称", data.configName);
                if (EditorGUI.EndChangeCheck())
                {
                    try
                    {
                        ScriptableObjectConfigsController.RenameData(data.parent, data, id, displayName);
                    }
                    catch (System.InvalidOperationException error)
                    {
                        EditorUtility.DisplayDialog("通用数据条目标识", error.Message, "关闭");
                    }
                }
                serializedObject.Update();
                var icon = serializedObject.FindProperty(nameof(ScriptableObjectData.icon));
                var description = serializedObject.FindProperty(nameof(ScriptableObjectData.description));
                EditorGUILayout.PropertyField(icon, new GUIContent("图标", icon.tooltip), true);
                EditorGUILayout.PropertyField(description, new GUIContent("说明", description.tooltip), true);
                DrawPropertiesExcluding(serializedObject, "m_Script", "parent", "id", "configName",
                    nameof(ScriptableObjectData.icon), nameof(ScriptableObjectData.description));
                if (serializedObject.ApplyModifiedProperties() && data.parent)
                {
                    data.parent.ClearCache();
                }
            }
        }
    }
}
