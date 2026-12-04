using UnityEditor;
using UnityEngine;

namespace YLFramework.RedDots.Editor
{
    /// <summary>使用组件的原始序列化字段和提示编辑红点绑定。</summary>
    [CustomEditor(typeof(Reddot)), CanEditMultipleObjects]
    internal sealed class ReddotEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Script"), new GUIContent("脚本"));
            }
            var path = serializedObject.FindProperty("path");
            var indicator = serializedObject.FindProperty("indicator");
            EditorGUILayout.PropertyField(path, new GUIContent("红点路径", path.tooltip));
            EditorGUILayout.PropertyField(indicator, new GUIContent("指示对象", indicator.tooltip));
            serializedObject.ApplyModifiedProperties();
        }
    }
}
