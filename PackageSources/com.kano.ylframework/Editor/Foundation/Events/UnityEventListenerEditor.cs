using UnityEditor;
using UnityEngine;
using YLFramework.Events;

namespace YLFramework.Editor.Foundation
{
    /// <summary>为独立监听组件提供中文标签，回调列表仍交给 UnityEvent 的原生绘制器。</summary>
    internal abstract class UnityEventListenerEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            using var field = serializedObject.GetIterator();
            for (bool enter = true; field.NextVisible(enter); enter = false)
            {
                var label = field.name switch
                {
                    "m_Script" => "脚本",
                    "layerMask" => "物理层掩码",
                    nameof(MonoEventListener.onAwake) => "唤醒（Awake）",
                    nameof(MonoEventListener.onStart) => "启动（Start）",
                    nameof(MonoEventListener.onEnable) => "启用时",
                    nameof(MonoEventListener.onDisable) => "停用时",
                    nameof(MonoEventListener.onDestroy) => "销毁时",
                    nameof(AnimationEventListener.animationEvent) => "动画事件",
                    nameof(CollisionEventListener.onCollisionEnter) => "碰撞进入",
                    nameof(CollisionEventListener.onCollisionStay) => "碰撞保持",
                    nameof(CollisionEventListener.onCollisionExit) => "碰撞离开",
                    nameof(CollisionEventListener.onCollision2DEnter) => "碰撞进入（2D）",
                    nameof(CollisionEventListener.onCollision2DStay) => "碰撞保持（2D）",
                    nameof(CollisionEventListener.onCollision2DExit) => "碰撞离开（2D）",
                    nameof(TriggerEventListener.onTriggerEnter) => "进入触发器",
                    nameof(TriggerEventListener.onTriggerStay) => "停留在触发器中",
                    nameof(TriggerEventListener.onTriggerExit) => "离开触发器",
                    nameof(TriggerEventListener.onTriggerEnter2D) => "进入触发器（2D）",
                    nameof(TriggerEventListener.onTriggerStay2D) => "停留在触发器中（2D）",
                    nameof(TriggerEventListener.onTriggerExit2D) => "离开触发器（2D）",
                    _ => field.displayName
                };
                using (new EditorGUI.DisabledScope(field.name == "m_Script"))
                {
                    EditorGUILayout.PropertyField(field, new GUIContent(label, field.tooltip), true);
                }
            }
            serializedObject.ApplyModifiedProperties();
        }
    }

    [CustomEditor(typeof(MonoEventListener)), CanEditMultipleObjects]
    internal sealed class MonoEventListenerEditor : UnityEventListenerEditor
    {
    }

    [CustomEditor(typeof(AnimationEventListener)), CanEditMultipleObjects]
    internal sealed class AnimationEventListenerEditor : UnityEventListenerEditor
    {
    }

    [CustomEditor(typeof(CollisionEventListener)), CanEditMultipleObjects]
    internal sealed class CollisionEventListenerEditor : UnityEventListenerEditor
    {
    }

    [CustomEditor(typeof(TriggerEventListener)), CanEditMultipleObjects]
    internal sealed class TriggerEventListenerEditor : UnityEventListenerEditor
    {
    }
}
