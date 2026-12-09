using UnityEditor;
using UnityEngine;
using YLFramework.Events;

namespace YLFramework.Editor.Foundation
{
    /// <summary>统一监听器的物理过滤与事件文案。</summary>
    internal static class ListenerInspectorFields
    {
        internal const string CollisionEnter = "开始碰撞";
        internal const string CollisionStay = "持续碰撞";
        internal const string CollisionExit = "结束碰撞";
        internal const string TriggerEnter = "进入触发区域";
        internal const string TriggerStay = "停留在触发区域";
        internal const string TriggerExit = "离开触发区域";

        private static readonly GUIContent _physicalLayer = new GUIContent("对方物理层",
            "按对方 GameObject 所在的 Layer 筛选物理回调。3D 和 2D 共用此设置。");

        internal static void DrawPhysicalFilter(SerializedProperty mask)
        {
            EditorGUILayout.PropertyField(mask, _physicalLayer);
            if (HasUniformEmptyMask(mask))
            {
                EditorGUILayout.HelpBox("当前不会转发物理事件。", MessageType.Info);
            }
        }

        internal static bool HasUniformEmptyMask(SerializedProperty mask) =>
            !mask.hasMultipleDifferentValues && mask.intValue == 0;

        internal static void DrawDimension(bool is2D)
        {
            EditorGUILayout.Space(5);
            EditorGUILayout.LabelField(is2D ? "2D" : "3D", EditorStyles.boldLabel);
        }

        internal static void DrawEvent(SerializedProperty property, GUIContent label)
        {
            var rect = EditorGUILayout.GetControlRect(true, EditorGUI.GetPropertyHeight(property, label, true));
            EditorGUI.PropertyField(rect, property, label, true);
            if (!string.IsNullOrEmpty(label.tooltip))
            {
                // UnityEvent 的原生标题只读取文字，悬浮提示由标题区域显示。
                var heading = new Rect(rect.x, rect.y, rect.width, EditorGUIUtility.singleLineHeight);
                GUI.Label(heading, new GUIContent(string.Empty, label.tooltip), GUIStyle.none);
            }
        }
    }

    /// <summary>为独立监听组件整理分组，使用 UnityEvent 的原生字段。</summary>
    internal abstract class UnityEventListenerEditor : UnityEditor.Editor
    {
        private static readonly GUIContent _clipFunction =
            new GUIContent("Function", "在 AnimationClip 的 Animation Event 中选择此函数。");
        private static readonly GUIContent _copyFunction =
            new GUIContent("复制函数名", "复制 AnimationClip 中使用的 Function 名称。");

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            using (var script = serializedObject.FindProperty("m_Script"))
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.PropertyField(script, new GUIContent("脚本"));
            }

            using (var filter = serializedObject.FindProperty("layerMask"))
            {
                if (filter != null)
                {
                    EditorGUILayout.Space(5);
                    ListenerInspectorFields.DrawPhysicalFilter(filter);
                }
            }
            if (target is AnimationEventListener)
            {
                DrawClipBinding();
            }
            else if (target is MonoEventListener)
            {
                EditorGUILayout.Space(5);
                EditorGUILayout.LabelField("生命周期", EditorStyles.boldLabel);
            }

            using var field = serializedObject.GetIterator();
            for (bool enter = true; field.NextVisible(enter); enter = false)
            {
                if (field.name is "m_Script" or "layerMask")
                {
                    continue;
                }

                if (field.name is nameof(CollisionEventListener.onCollisionEnter) or nameof(TriggerEventListener.onTriggerEnter))
                {
                    ListenerInspectorFields.DrawDimension(false);
                }
                else if (field.name is nameof(CollisionEventListener.onCollision2DEnter) or
                         nameof(TriggerEventListener.onTriggerEnter2D))
                {
                    ListenerInspectorFields.DrawDimension(true);
                }
                ListenerInspectorFields.DrawEvent(field, LabelFor(field));
            }
            serializedObject.ApplyModifiedProperties();
        }

        private static GUIContent LabelFor(SerializedProperty field) => field.name switch
        {
            nameof(MonoEventListener.onAwake) => new GUIContent("Awake", "此组件收到 Unity 的 Awake 消息时调用。"),
            nameof(MonoEventListener.onStart) => new GUIContent("Start", "此组件启用后的第一次 Update 之前调用。"),
            nameof(MonoEventListener.onEnable) => new GUIContent("OnEnable", "此组件处于激活层级并启用时调用。"),
            nameof(MonoEventListener.onDisable) => new GUIContent("OnDisable", "此组件停用或离开激活层级时调用。"),
            nameof(MonoEventListener.onDestroy) => new GUIContent("OnDestroy", "此组件收到 Unity 的 OnDestroy 消息时调用。"),
            nameof(AnimationEventListener.animationEvent) => new GUIContent("动画事件", field.tooltip),
            nameof(CollisionEventListener.onCollisionEnter) or nameof(CollisionEventListener.onCollision2DEnter) =>
                new GUIContent(ListenerInspectorFields.CollisionEnter, field.tooltip),
            nameof(CollisionEventListener.onCollisionStay) or nameof(CollisionEventListener.onCollision2DStay) =>
                new GUIContent(ListenerInspectorFields.CollisionStay, field.tooltip),
            nameof(CollisionEventListener.onCollisionExit) or nameof(CollisionEventListener.onCollision2DExit) =>
                new GUIContent(ListenerInspectorFields.CollisionExit, field.tooltip),
            nameof(TriggerEventListener.onTriggerEnter) or nameof(TriggerEventListener.onTriggerEnter2D) =>
                new GUIContent(ListenerInspectorFields.TriggerEnter, field.tooltip),
            nameof(TriggerEventListener.onTriggerStay) or nameof(TriggerEventListener.onTriggerStay2D) =>
                new GUIContent(ListenerInspectorFields.TriggerStay, field.tooltip),
            nameof(TriggerEventListener.onTriggerExit) or nameof(TriggerEventListener.onTriggerExit2D) =>
                new GUIContent(ListenerInspectorFields.TriggerExit, field.tooltip),
            _ => new GUIContent(field.displayName, field.tooltip)
        };

        private static void DrawClipBinding()
        {
            const string FunctionName = nameof(AnimationEventListener.OnAnimationEvent);
            const float CopyWidth = 82;
            EditorGUILayout.Space(5);
            EditorGUILayout.LabelField("AnimationClip 绑定", EditorStyles.boldLabel);
            EditorGUILayout.LabelField(_clipFunction);
            using (new EditorGUILayout.HorizontalScope())
            {
                float height = EditorGUIUtility.singleLineHeight;
                EditorGUILayout.SelectableLabel(FunctionName, EditorStyles.textField, GUILayout.Height(height));
                if (GUILayout.Button(_copyFunction, GUILayout.Width(CopyWidth), GUILayout.Height(height)))
                {
                    EditorGUIUtility.systemCopyBuffer = FunctionName;
                }
            }
            EditorGUILayout.LabelField("String 参数会原样传给回调。", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(5);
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
