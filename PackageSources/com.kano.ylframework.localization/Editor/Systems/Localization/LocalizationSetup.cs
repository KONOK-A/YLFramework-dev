using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Components;
using UnityEngine.UI;
using YLFramework.Localization;
using RuntimeGroup = YLFramework.Localization.LocalizationGroup;

namespace YLFramework.Editor.Localization
{
    /// <summary>诊断本地化组中的配置问题，并提供定位表集合、复制稳定表项引用的编辑器操作。</summary>
    [InitializeOnLoad]
    public static class LocalizationSetup
    {
        // TMP 适配器来自选装程序集。不能仅凭字段名把业务组件当成框架的文本写入者。
        private static readonly Type _tmpTextType =
            Type.GetType("YLFramework.Localization.LocalizeTMPText, YLFramework.Localization.TMP");

        internal static bool IsBuiltInTextBinding(LocalizationBehaviour member) =>
            member is LocalizeText || member.GetType() == _tmpTextType;

        static LocalizationSetup() => EditorApplication.contextualPropertyMenu += AddReferenceActions;

        /// <summary>在编辑器检查本组内容层级、表项引用、UGUI 字体和重复文本写入，不修改配置。</summary>
        /// <param name="group">要检查的组。包含停用成员，跳过归属嵌套组的成员。</param>
        /// <returns>配置问题列表，组缺失时也返回诊断。空列表不保证每个语言都有译文。</returns>
        public static IReadOnlyList<string> ValidateGroup(RuntimeGroup group)
        {
            var errors = new List<string>();
            if (!group)
            {
                errors.Add("请选择本地化组（LocalizationGroup）。");
                return errors;
            }
            var content = group.Content;
            if (!content || content.transform == group.transform || !content.transform.IsChildOf(group.transform))
            {
                errors.Add("内容必须使用独立的子 CanvasGroup。");
            }

            var loading = group.LoadingRoot;
            var failure = group.FailureRoot;
            foreach (var root in new[] { loading, failure })
            {
                if (root && (root == group.gameObject || !root.transform.IsChildOf(group.transform) ||
                    (content && (root.transform.IsChildOf(content.transform) || content.transform.IsChildOf(root.transform)))))
                {
                    errors.Add(root.name + "：加载或失败节点必须位于业务内容之外，且与业务内容互不包含。");
                }
            }

            if (loading && failure && (loading == failure || loading.transform.IsChildOf(failure.transform)
                || failure.transform.IsChildOf(loading.transform)))
            {
                errors.Add("加载提示和失败提示应使用不同的对象，且互不包含。");
            }

            var official = group.GetComponentsInChildren<LocalizeStringEvent>(true);
            foreach (var member in group.GetComponentsInChildren<LocalizationBehaviour>(true))
            {
                if (member.GetComponentInParent<RuntimeGroup>(true) != group)
                {
                    continue;
                }

                var isTextBinding = IsBuiltInTextBinding(member);
                AddBindingIssues(member, isTextBinding, errors);
                if (isTextBinding)
                {
                    foreach (var writer in official)
                    {
                        for (var index = 0; index < writer.OnUpdateString.GetPersistentEventCount(); index++)
                        {
                            var target = writer.OnUpdateString.GetPersistentTarget(index) as Component;
                            var method = writer.OnUpdateString.GetPersistentMethodName(index);
                            if (target && target.gameObject == member.gameObject && (method == "set_text" || method == "SetText"))
                            {
                                errors.Add(member.name + "：LocalizeStringEvent 与 YL 绑定重复写入同一文本。");
                            }
                        }
                    }
                }
            }
            return errors;
        }

        internal static IReadOnlyList<string> ValidateBinding(LocalizationBehaviour member)
        {
            var errors = new List<string>();
            AddBindingIssues(member, IsBuiltInTextBinding(member), errors);
            return errors;
        }

        private static void AddBindingIssues(LocalizationBehaviour member, bool isTextBinding, List<string> errors)
        {
            errors.AddRange(LocalizationReferenceAuthoring.ValidateObject(member));
            if (isTextBinding)
            {
                var reference = GetReferenceField(member, "stringReference")?.GetValue(member) as LocalizedString;
                if (reference == null || reference.IsEmpty)
                {
                    errors.Add(member.name + "：请选择文本表项。");
                }

                var font = GetReferenceField(member, "fontReference")?.GetValue(member) as LocalizedReference;
                var text = member.GetComponent<Text>();
                if ((font == null || font.IsEmpty) && text && !text.font)
                {
                    errors.Add(member.name + "：缺少目标字体和本地化字体表项。");
                }
            }

            if (member is LocalizeSprite sprite && (sprite.SpriteReference == null || sprite.SpriteReference.IsEmpty))
            {
                errors.Add(member.name + "：请选择 Sprite 表项。");
            }
        }

        private static FieldInfo GetReferenceField(LocalizationBehaviour member, string name) =>
            member.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);

        [MenuItem("CONTEXT/LocalizationGroup/YLFramework/本地化/校验当前内容", false, 1000)]
        private static void ValidateSelectedGroup(MenuCommand command)
        {
            var group = command.context as RuntimeGroup;
            var errors = ValidateGroup(group);
            if (errors.Count == 0)
            {
                Debug.Log("本地化内容配置校验通过。", group);
            }
            else
            {
                foreach (var error in errors)
                {
                    Debug.LogWarning(error, group);
                }
            }
        }

        private static void AddReferenceActions(GenericMenu menu, SerializedProperty property)
        {
            var target = property.serializedObject.targetObject;
            if (!target || property.serializedObject.isEditingMultipleObjects)
            {
                return;
            }
            var name = property.propertyPath.Split('.')[0];
            FieldInfo field = null;
            for (var type = target.GetType(); type != null && field == null; type = type.BaseType)
            {
                field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            }
            if (field == null || !typeof(LocalizedReference).IsAssignableFrom(field.FieldType))
            {
                return;
            }
            var selected = field;
            var origin = EditorWindow.focusedWindow;
            menu.AddItem(new GUIContent("YLFramework/本地化/复制 Excel 稳定引用"), false, () =>
                Run(target, () =>
                {
                    var reference = (LocalizedReference)selected.GetValue(target);
                    GUIUtility.systemCopyBuffer = LocalizationReferenceAuthoring.CopyReference(reference);
                    if (origin)
                    {
                        origin.ShowNotification(new GUIContent("已复制 Excel 稳定引用"), 1);
                    }
                }));
            menu.AddItem(new GUIContent("YLFramework/本地化/定位本地化表"), false, () =>
                Run(target, () => LocalizationReferenceAuthoring.PingReference((LocalizedReference)selected.GetValue(target))));
        }

        private static void Run(UnityEngine.Object target, Action action)
        {
            if (!target)
            {
                return;
            }
            try
            {
                action();
            }
            catch (Exception error)
            {
                EditorUtility.DisplayDialog("本地化引用", error.Message, "关闭");
            }
        }
    }

    [CustomEditor(typeof(RuntimeGroup)), CanEditMultipleObjects]
    internal sealed class LocalizationGroupInspector : UnityEditor.Editor
    {
        private readonly LocalizationInspectorCheck _check = new();

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            LocalizationInspectorCheck.DrawScript(serializedObject);
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("会话与内容", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("content"),
                new GUIContent("内容 CanvasGroup", "指定本组专用的子 CanvasGroup。内容就绪后恢复其显示和交互。"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("autoStart"),
                new GUIContent("自动开始会话", "普通 GameObject 在 Start 时开启会话。Panel 通常在 OnOpen 调用 BeginSession。"));

            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("状态提示", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("loadingRoot"),
                new GUIContent("加载提示", "可选。请选择本组下的独立对象，与内容 CanvasGroup 和失败提示互不包含。"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("failureRoot"),
                new GUIContent("失败提示", "可选。请选择本组下的独立对象，与内容 CanvasGroup 和加载提示互不包含。"));

            _check.Draw(serializedObject, "检查配置", serializedObject.ApplyModifiedProperties());
            if (RequiresConstantRepaint() && target is RuntimeGroup group)
            {
                string status = group.State switch
                {
                    LocalizationGroupState.Loading => "加载中",
                    LocalizationGroupState.Ready => "已就绪",
                    LocalizationGroupState.Failed => "失败",
                    _ => "未开始"
                };
                LocalizationInspectorCheck.DrawRuntime(status, group.Error);
            }
        }

        public override bool RequiresConstantRepaint() =>
            !serializedObject.isEditingMultipleObjects && LocalizationInspectorCheck.IsPlayingTarget(target as RuntimeGroup);
    }

    [CustomEditor(typeof(LocalizationBehaviour), true, isFallback = true), CanEditMultipleObjects]
    internal sealed class LocalizationBindingInspector : UnityEditor.Editor
    {
        private readonly LocalizationInspectorCheck _check = new();

        internal static string BindingLabel(LocalizationBehaviour member, string fieldName) => fieldName switch
        {
            "stringReference" when LocalizationSetup.IsBuiltInTextBinding(member) => "文本表项",
            "fontReference" when LocalizationSetup.IsBuiltInTextBinding(member) => "字体表项",
            "spriteReference" when member is LocalizeSprite => "Sprite 表项",
            _ => null
        };

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            LocalizationInspectorCheck.DrawScript(serializedObject);
            using var property = serializedObject.GetIterator();
            bool enterChildren = true;
            bool hasBindingFields = false;
            while (property.NextVisible(enterChildren))
            {
                enterChildren = false;
                if (property.name == "m_Script")
                {
                    continue;
                }

                string label = BindingLabel((LocalizationBehaviour)target, property.name);
                if (label == null)
                {
                    EditorGUILayout.PropertyField(property, true);
                    continue;
                }

                if (!hasBindingFields)
                {
                    EditorGUILayout.Space(6f);
                    EditorGUILayout.LabelField("表项绑定", EditorStyles.boldLabel);
                    hasBindingFields = true;
                }

                // Unity Localization 的 PropertyDrawer 负责选择表项和编辑本地变量。
                EditorGUILayout.PropertyField(property, new GUIContent(label, property.tooltip), true);
            }

            _check.Draw(serializedObject, "检查表项", serializedObject.ApplyModifiedProperties());
            if (RequiresConstantRepaint() && target is LocalizationBehaviour binding)
            {
                string status = binding.Error != null ? "失败" : binding.IsReady ? "会话已就绪" : "会话未就绪";
                LocalizationInspectorCheck.DrawRuntime(status, binding.Error);
            }
        }

        public override bool RequiresConstantRepaint() =>
            !serializedObject.isEditingMultipleObjects
            && LocalizationInspectorCheck.IsPlayingTarget(target as LocalizationBehaviour);
    }

    internal sealed class LocalizationInspectorCheck
    {
        private List<string> _issues;
        private bool _showIssues = true;

        internal static bool IsPlayingTarget(Component component) =>
            component && !EditorUtility.IsPersistent(component) && component.gameObject.scene.IsValid()
            && Application.IsPlaying(component.gameObject);

        internal static void DrawScript(SerializedObject data)
        {
            using var disabled = new EditorGUI.DisabledScope(true);
            EditorGUILayout.PropertyField(data.FindProperty("m_Script"), new GUIContent("脚本"));
        }

        internal void Draw(SerializedObject data, string buttonLabel, bool hasChanges)
        {
            if (hasChanges)
            {
                _issues = null;
            }

            EditorGUILayout.Space(6f);
            if (GUILayout.Button(buttonLabel))
            {
                _issues = new List<string>();
                _showIssues = true;
                foreach (var value in data.targetObjects)
                {
                    if (!value)
                    {
                        continue;
                    }

                    var issues = value is RuntimeGroup group
                        ? LocalizationSetup.ValidateGroup(group)
                        : LocalizationSetup.ValidateBinding((LocalizationBehaviour)value);
                    foreach (string issue in issues)
                    {
                        _issues.Add(data.isEditingMultipleObjects ? value.name + " · " + issue : issue);
                    }
                }
            }

            if (_issues == null)
            {
                return;
            }

            if (_issues.Count == 0)
            {
                EditorGUILayout.LabelField("上次检查通过", EditorStyles.miniLabel);
                return;
            }

            _showIssues = EditorGUILayout.Foldout(_showIssues, $"上次检查发现 {_issues.Count} 项问题", true);
            if (_showIssues)
            {
                foreach (string issue in _issues)
                {
                    EditorGUILayout.HelpBox(issue, MessageType.Warning);
                }
            }
        }

        internal static void DrawRuntime(string status, Exception error)
        {
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("运行状态", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("本地化会话", status);
            if (error != null)
            {
                EditorGUILayout.HelpBox(error.Message, MessageType.Error);
            }
        }
    }
}
