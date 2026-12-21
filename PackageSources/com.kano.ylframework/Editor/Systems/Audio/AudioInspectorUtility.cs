using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Audio;
using YLFramework.Audio;

namespace YLFramework.Editor.Audio
{
    /// <summary>复用音频 Inspector 的序列化绘制、配置检查和多对象列表编辑逻辑。</summary>
    /// <remarks>普通字段绘制由调用方负责 Update 与 Apply；列表增删自行提交并刷新。临时 SerializedObject 由创建方释放。</remarks>
    internal static class AudioInspectorUtility
    {
        /// <summary>以只读方式显示脚本引用，避免在定制 Inspector 中更换组件脚本。</summary>
        /// <param name="serialized">当前检查对象的序列化视图。</param>
        internal static void Script(SerializedObject serialized)
        {
            using (new EditorGUI.DisabledScope(true))
            {
                Field(serialized, "m_Script", "脚本");
            }
        }

        /// <summary>绘制序列化字段及其子项，默认沿用原 Tooltip。</summary>
        /// <param name="serialized">包含目标字段的序列化视图。</param>
        /// <param name="name">字段的序列化路径。</param>
        /// <param name="label">字段的显示标签。</param>
        /// <param name="tooltip">可选的提示覆盖。</param>
        internal static void Field(SerializedObject serialized, string name, string label, string tooltip = null) =>
            Field(serialized.FindProperty(name), label, tooltip);

        /// <summary>按指定标签绘制序列化属性及其子项。</summary>
        internal static void Field(SerializedProperty property, string label, string tooltip = null) =>
            EditorGUILayout.PropertyField(property, new GUIContent(label, tooltip ?? property.tooltip), true);

        internal static bool Section(string title, ref bool isExpanded)
        {
            EditorGUILayout.Space(4f);
            isExpanded = EditorGUILayout.BeginFoldoutHeaderGroup(isExpanded, title);
            EditorGUILayout.EndFoldoutHeaderGroup();
            return isExpanded;
        }

        internal static bool Section(string title, SerializedProperty property)
        {
            EditorGUILayout.Space(4f);
            var rect = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight,
                EditorStyles.foldoutHeader);
            // 标题仍代表父属性，让 Unity 在收起时提供 Prefab 覆盖标记和右键操作。
            using var scope = new EditorGUI.PropertyScope(rect, new GUIContent(title, property.tooltip), property);
            // 展开状态由界面控制，混合值标记留给对应的字段。
            EditorGUI.showMixedValue = false;
            bool wasExpanded = property.isExpanded;
            bool isExpanded = EditorGUI.BeginFoldoutHeaderGroup(rect, wasExpanded, scope.content);
            EditorGUI.EndFoldoutHeaderGroup();
            if (isExpanded != wasExpanded)
            {
                property.isExpanded = isExpanded;
            }

            return isExpanded;
        }

        /// <summary>显示枚举成员原名，按实际数值编辑序列化字段。</summary>
        internal static void TechnicalEnum<T>(SerializedProperty property, string label, string tooltip = null)
            where T : Enum =>
            EditorGUILayout.IntPopup(property, EnumOptions<T>.Labels, EnumOptions<T>.Values,
                new GUIContent(label, tooltip ?? property.tooltip));

        private static class EnumOptions<T> where T : Enum
        {
            internal static readonly GUIContent[] Labels = Array.ConvertAll(Enum.GetNames(typeof(T)),
                name => new GUIContent(name, name));
            internal static readonly int[] Values = Array.ConvertAll((T[])Enum.GetValues(typeof(T)),
                value => Convert.ToInt32(value));
        }

        /// <summary>判断整数条件字段是否匹配；多选混合值时仍展示相关配置。</summary>
        /// <param name="property">整数或枚举条件字段。</param>
        /// <param name="value">要求匹配的序列化数值。</param>
        internal static bool ShowWhen(SerializedProperty property, int value) =>
            property.hasMultipleDifferentValues || property.intValue == value;

        /// <summary>判断布尔条件字段是否开启；多选混合值时仍展示相关配置。</summary>
        /// <param name="property">布尔条件字段。</param>
        internal static bool ShowWhen(SerializedProperty property) =>
            property.hasMultipleDifferentValues || property.boolValue;

        /// <summary>路由模式混合时保护各对象原有的组引用。统一为 Inherit 或 Direct 后，可显式清除隐藏的引用。</summary>
        internal static void Route(SerializedProperty route)
        {
            var mode = route.FindPropertyRelative("Mode");
            var group = route.FindPropertyRelative("Group");
            TechnicalEnum<AudioOutputRoute.RouteMode>(mode, "路由模式",
                "Inherit 跟随分类输出组，MixerGroup 使用指定组，Direct 直接输出。");
            if (mode.hasMultipleDifferentValues)
            {
                foreach (var target in route.serializedObject.targetObjects)
                {
                    using var selected = new SerializedObject(target);
                    if (selected.FindProperty(mode.propertyPath).intValue == (int)AudioOutputRoute.RouteMode.MixerGroup)
                    {
                        using var disabled = new EditorGUI.DisabledScope(true);
                        Field(group, "输出组", tooltip: "先统一路由模式，再编辑或清除输出组。");
                        break;
                    }
                }
            }
            else if (mode.intValue == (int)AudioOutputRoute.RouteMode.MixerGroup)
            {
                Field(group, "输出组");
            }
            else if ((mode.intValue is (int)AudioOutputRoute.RouteMode.Inherit or (int)AudioOutputRoute.RouteMode.Direct) &&
                (group.objectReferenceInstanceIDValue != 0 || group.hasMultipleDifferentValues) &&
                GUILayout.Button(new GUIContent("清除隐藏的输出组", "当前路由模式要求输出组为空。")))
            {
                group.objectReferenceValue = null;
            }
        }

        /// <summary>绘制按 Clip 时间计算的首尾淡变字段。</summary>
        internal static void FadeFields(SerializedProperty fade)
        {
            Field(fade.FindPropertyRelative("FadeInSeconds"), "淡入（秒）",
                tooltip: "以 Clip 秒数计算，0 表示关闭。短 Clip 会压缩淡变时长。");
            Field(fade.FindPropertyRelative("FadeOutSeconds"), "尾部淡出（秒）",
                tooltip: "以 Clip 秒数计算，0 表示关闭。循环播放时须为 0。");
        }

        /// <summary>从序列化字段构造独立的检查用配置，不提交播放或反写组件。</summary>
        /// <param name="serialized">AudioMusicPlayer 或 AudioEmitter 的序列化视图。</param>
        internal static AudioSoundOptions Options(SerializedObject serialized)
        {
            var options = AudioSoundOptions.Defaults;
            options.Loop = serialized.FindProperty("loop").boolValue;
            options.Volume = serialized.FindProperty("volume").floatValue;
            var route = serialized.FindProperty("outputRoute");
            options.OutputRoute = new AudioOutputRoute
            {
                Mode = (AudioOutputRoute.RouteMode)route.FindPropertyRelative("Mode").intValue,
                Group = route.FindPropertyRelative("Group").objectReferenceValue as AudioMixerGroup
            };
            var fade = serialized.FindProperty("autoFade");
            options.AutoFade = new AudioAutoFade(fade.FindPropertyRelative("FadeInSeconds").floatValue,
                fade.FindPropertyRelative("FadeOutSeconds").floatValue);
            if (serialized.targetObject is AudioEmitter)
            {
                options.Pitch = serialized.FindProperty("pitch").floatValue;
                options.Priority = serialized.FindProperty("priority").intValue;
                options.PlaySoundMode = serialized.FindProperty("useGlobalPlaySoundMode").boolValue
                    ? (AudioKit.PlaySoundModes?)null
                    : (AudioKit.PlaySoundModes)serialized.FindProperty("playSoundMode").intValue;
                options.MinDistance = serialized.FindProperty("minDistance").floatValue;
                options.MaxDistance = serialized.FindProperty("maxDistance").floatValue;
                options.RolloffMode = (AudioRolloffMode)serialized.FindProperty("rolloffMode").intValue;
            }
            return options;
        }

        internal static bool HasMissingOutputGroup(SerializedProperty route)
        {
            var group = route.FindPropertyRelative("Group");
            return !group.objectReferenceValue && group.objectReferenceInstanceIDValue != 0;
        }

        /// <summary>首条诊断出现时绘制标题。同一对象的重复问题只显示一次。</summary>
        internal sealed class Diagnostics
        {
            private readonly HashSet<(UnityEngine.Object Target, string Message, MessageType Type)> _messages = new();

            internal bool Validate(UnityEngine.Object target, Action validation)
            {
                try
                {
                    validation();
                    return true;
                }
                catch (ArgumentException exception)
                {
                    Add(target, exception.Message, MessageType.Error);
                    return false;
                }
            }

            internal void Add(UnityEngine.Object target, string message, MessageType type)
            {
                if (!_messages.Add((target, message, type)))
                {
                    return;
                }

                if (_messages.Count == 1)
                {
                    EditorGUILayout.Space(6f);
                    EditorGUILayout.LabelField("配置诊断", EditorStyles.boldLabel);
                }

                EditorGUILayout.HelpBox(target.name + ": " + message, type);
            }
        }

        /// <summary>检查位置的三个分量是否均为有限值。</summary>
        /// <param name="position">待检查的位置。</param>
        internal static bool FinitePosition(Vector3 position) => AudioSoundOptions.IsFinite(position.x) &&
            AudioSoundOptions.IsFinite(position.y) && AudioSoundOptions.IsFinite(position.z);

        /// <summary>为各选中对象独立追加空 Clip、权重为 1 的条目，并通过序列化提交记录 Undo。</summary>
        /// <param name="selection">需要追加条目的多对象序列化视图。</param>
        internal static void AddWeightedClip(SerializedObject selection)
        {
            // 多选列表长度可能不同，分别追加可避免截短较长列表或继承末项的零权重。
            selection.ApplyModifiedProperties();
            Undo.SetCurrentGroupName("添加加权音频片段");
            foreach (var target in selection.targetObjects)
            {
                using (var serialized = new SerializedObject(target))
                {
                    var list = serialized.FindProperty("weightedClips");
                    var index = list.arraySize;
                    list.InsertArrayElementAtIndex(index);
                    var entry = list.GetArrayElementAtIndex(index);
                    entry.FindPropertyRelative("clip").objectReferenceValue = null;
                    entry.FindPropertyRelative("weight").floatValue = 1f;
                    serialized.ApplyModifiedProperties();
                }
            }
            selection.Update();
        }

        /// <summary>删除各选中对象存在的指定条目，通过序列化提交记录 Undo 后刷新共享视图。</summary>
        /// <param name="selection">需要删除条目的多对象序列化视图。</param>
        /// <param name="index">待删除的条目索引；越界对象不处理。</param>
        internal static void RemoveWeightedClip(SerializedObject selection, int index)
        {
            selection.ApplyModifiedProperties();
            Undo.SetCurrentGroupName("移除加权音频片段");
            foreach (var target in selection.targetObjects)
            {
                using (var serialized = new SerializedObject(target))
                {
                    var list = serialized.FindProperty("weightedClips");
                    if (index < 0 || index >= list.arraySize)
                    {
                        continue;
                    }

                    list.DeleteArrayElementAtIndex(index);
                    serialized.ApplyModifiedProperties();
                }
            }
            selection.Update();
        }
    }
}
