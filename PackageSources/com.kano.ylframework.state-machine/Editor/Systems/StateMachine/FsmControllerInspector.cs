using UnityEditor;
using UnityEngine;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>以序列化属性绘制状态机组件的配置层和停用选项。</summary>
    [CustomEditor(typeof(FsmController), true, isFallback = true), CanEditMultipleObjects]
    internal sealed class FsmControllerInspector : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.UpdateIfRequiredOrScript();
            var property = serializedObject.GetIterator();
            bool enterChildren = true;
            while (property.NextVisible(enterChildren))
            {
                var label = property.name switch
                {
                    "m_Script" => "脚本",
                    "runtimeFsmControllerLayers" => "配置层",
                    "resetOnDisable" => "停用时重置",
                    _ => null
                };
                using (new EditorGUI.DisabledScope(property.name == "m_Script"))
                {
                    if (label == null)
                    {
                        EditorGUILayout.PropertyField(property, true);
                    }
                    else
                    {
                        EditorGUILayout.PropertyField(property, new GUIContent(label, property.tooltip), true);
                    }
                }
                enterChildren = false;
            }
            serializedObject.ApplyModifiedProperties();
        }
    }
}
