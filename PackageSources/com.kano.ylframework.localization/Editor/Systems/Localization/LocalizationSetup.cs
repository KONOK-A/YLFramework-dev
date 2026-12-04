using System;
using System.Reflection;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Components;
using UnityEngine.UI;
using YLFramework.Localization;
using RuntimeGroup = YLFramework.Localization.LocalizationGroup;

namespace YLFramework.Editor.Localization
{
    /// <summary>为当前本地化组提供诊断，并为官方引用提供定位和稳定身份复制。</summary>
    [InitializeOnLoad]
    public static class LocalizationSetup
    {
        static LocalizationSetup() => EditorApplication.contextualPropertyMenu += AddReferenceActions;

        /// <summary>只读检查当前组、官方引用、字体和同目标重复写入，不扫描或修复全项目。</summary>
        public static IReadOnlyList<string> ValidateGroup(RuntimeGroup group)
        {
            var errors = new List<string>();
            if (!group)
            {
                errors.Add("请选择本地化组（LocalizationGroup）。");
                return errors;
            }
            if (!group.Content || group.Content.transform == group.transform || !group.Content.transform.IsChildOf(group.transform))
                errors.Add("内容必须使用独立的子 CanvasGroup。");
            foreach (var root in new[] { group.LoadingRoot, group.FailureRoot })
                if (root && (root == group.gameObject || !root.transform.IsChildOf(group.transform) ||
                    (group.Content && (root.transform.IsChildOf(group.Content.transform) || group.Content.transform.IsChildOf(root.transform)))))
                    errors.Add(root.name + "：加载或失败节点必须位于业务内容之外，且与业务内容互不包含。");
            var official = group.GetComponentsInChildren<LocalizeStringEvent>(true);
            foreach (var member in group.GetComponentsInChildren<LocalizationBehaviour>(true))
            {
                if (member.GetComponentInParent<RuntimeGroup>(true) != group)
                    continue;
                errors.AddRange(LocalizationReferenceAuthoring.ValidateObject(member));
                var stringField = member.GetType().GetField("_stringReference", BindingFlags.Instance | BindingFlags.NonPublic);
                var text = member.GetComponent<Text>();
                if (stringField != null)
                {
                    if (!(stringField.GetValue(member) is LocalizedString reference) || reference.IsEmpty)
                        errors.Add(member.name + "：请选择必填的字符串表项。");
                    var fontField = member.GetType().GetField("_fontReference", BindingFlags.Instance | BindingFlags.NonPublic);
                    var font = fontField?.GetValue(member) as LocalizedReference;
                    if ((font == null || font.IsEmpty) && text && !text.font)
                        errors.Add(member.name + "：缺少原字体和本地化字体引用。");
                    foreach (var writer in official)
                        for (var index = 0; index < writer.OnUpdateString.GetPersistentEventCount(); index++)
                        {
                            var target = writer.OnUpdateString.GetPersistentTarget(index) as Component;
                            var method = writer.OnUpdateString.GetPersistentMethodName(index);
                            if (target && target.gameObject == member.gameObject && (method == "set_text" || method == "SetText"))
                                errors.Add(member.name + "：官方 LocalizeStringEvent 与 YL 绑定重复写入同一文本。");
                        }
                }
                if (member is LocalizeSprite sprite && (sprite.SpriteReference == null || sprite.SpriteReference.IsEmpty))
                    errors.Add(member.name + "：请选择必填的 Sprite 表项。");
            }
            return errors;
        }

        [MenuItem("CONTEXT/LocalizationGroup/YLFramework/本地化/校验当前内容", false, 1000)]
        private static void ValidateSelectedGroup(MenuCommand command)
        {
            var group = command.context as RuntimeGroup;
            var errors = ValidateGroup(group);
            if (errors.Count == 0)
                Debug.Log("本地化内容配置校验通过。", group);
            else
                foreach (var error in errors)
                    Debug.LogWarning(error, group);
        }

        private static void AddReferenceActions(GenericMenu menu, SerializedProperty property)
        {
            var target = property.serializedObject.targetObject;
            if (!target || property.serializedObject.isEditingMultipleObjects)
                return;
            var name = property.propertyPath.Split('.')[0];
            FieldInfo field = null;
            for (var type = target.GetType(); type != null && field == null; type = type.BaseType)
                field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (field == null || !typeof(LocalizedReference).IsAssignableFrom(field.FieldType))
                return;
            var selected = field;
            menu.AddItem(new GUIContent("YLFramework/本地化/复制 Excel 稳定引用"), false, () =>
                Run(target, () => GUIUtility.systemCopyBuffer = LocalizationReferenceAuthoring.CopyReference((LocalizedReference)selected.GetValue(target))));
            menu.AddItem(new GUIContent("YLFramework/本地化/定位本地化表"), false, () =>
                Run(target, () => LocalizationReferenceAuthoring.PingReference((LocalizedReference)selected.GetValue(target))));
        }

        private static void Run(UnityEngine.Object target, Action action)
        {
            if (!target)
                return;
            try
            {
                action();
            }
            catch (Exception error) { EditorUtility.DisplayDialog("本地化引用", error.Message, "关闭"); }
        }
    }

    [CustomEditor(typeof(RuntimeGroup)), CanEditMultipleObjects]
    internal sealed class LocalizationGroupInspector : UnityEditor.Editor
    {
        public override void OnInspectorGUI() => LocalizationBindingInspector.DrawFields(serializedObject);
    }

    [CustomEditor(typeof(LocalizationBehaviour), true, isFallback = true), CanEditMultipleObjects]
    internal sealed class LocalizationBindingInspector : UnityEditor.Editor
    {
        public override void OnInspectorGUI() => DrawFields(serializedObject);

        // 只覆盖本地化字段的显示文案，引用选择继续走 Unity Localization 的 PropertyDrawer。
        internal static void DrawFields(SerializedObject binding)
        {
            binding.Update();
            using var property = binding.GetIterator();
            var enterChildren = true;
            while (property.NextVisible(enterChildren))
            {
                enterChildren = false;
                var label = property.name switch
                {
                    "m_Script" => "脚本",
                    "_content" => "内容 CanvasGroup",
                    "_loadingRoot" => "加载提示节点",
                    "_failureRoot" => "失败提示节点",
                    "_autoStart" => "自动启动",
                    "_stringReference" => "字符串表引用",
                    "_fontReference" => "字体表引用",
                    "_spriteReference" => "Sprite 表引用",
                    _ => property.displayName
                };
                using var scriptReadOnly = new EditorGUI.DisabledScope(property.name == "m_Script");
                EditorGUILayout.PropertyField(property, new GUIContent(label, property.tooltip), true);
            }
            binding.ApplyModifiedProperties();
        }
    }
}
