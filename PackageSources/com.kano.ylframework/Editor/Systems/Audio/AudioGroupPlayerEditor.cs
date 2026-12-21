using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Audio;
using YLFramework.Audio;

namespace YLFramework.Editor.Audio
{
    /// <summary>编辑组播放器的素材、通道和借源配置，不在 Inspector 中登记通道或接管音源。</summary>
    [CustomEditor(typeof(AudioGroupPlayer)), CanEditMultipleObjects]
    public sealed class AudioGroupPlayerEditor : UnityEditor.Editor
    {
        private bool _isMaterialOpen = true;
        private bool _isChannelOpen = true;
        private bool _isPlaybackOpen = true;
        private bool _isOwnershipOpen;
        private bool _isPolicyOpen;
        private bool _isEventsOpen;

        /// <summary>绘制组播放配置与事件，通过序列化提交保留 Undo 和 Prefab Override，再逐对象显示诊断。</summary>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            AudioInspectorUtility.Script(serializedObject);
            if (AudioInspectorUtility.Section("素材", ref _isMaterialOpen))
            {
                AudioInspectorUtility.Field(serializedObject, "library", "音频库");
                AudioInspectorUtility.Field(serializedObject, "groupName", "组名称",
                    "组名区分大小写。ExternalProvider 需要在代码中调用 SetProvider。");
            }

            if (AudioInspectorUtility.Section("通道", ref _isChannelOpen))
            {
                AudioInspectorUtility.Field(serializedObject, "channelName", "通道名称",
                    "已登记的通道名必须唯一。只允许 ASCII 字母、数字及 . _ - /。");
                AudioInspectorUtility.Field(serializedObject, "category", "分类");
                AudioInspectorUtility.Field(serializedObject, "channelMode", "通道模式",
                    "Exclusive 替换本通道的请求，Overlap 允许独立请求并存。");
            }

            var options = serializedObject.FindProperty("options");
            if (AudioInspectorUtility.Section("播放", ref _isPlaybackOpen))
            {
                AudioInspectorUtility.Field(serializedObject, "autoPlay", "自动播放",
                    "手动可通过 UnityEvent 调用 Play、PlayGroup 或 Stop。首次启动在第一次 Start 执行。");
                AudioInspectorUtility.Field(serializedObject, "loadAsync", "异步加载", "适用于按名称加载的素材。");
                AudioInspectorUtility.Field(options.FindPropertyRelative("Loop"), "循环播放");
                AudioInspectorUtility.Field(options.FindPropertyRelative("Volume"), "音量倍率",
                    tooltip: "0 为无声，1 为原始音量，允许大于 1。");
                AudioInspectorUtility.Field(options.FindPropertyRelative("Pitch"), "Pitch", tooltip: "范围为 (0, 3]。");
            }

            if (AudioInspectorUtility.Section("借用与持久化", ref _isOwnershipOpen))
            {
                AudioInspectorUtility.Field(serializedObject, "borrowedSource", "借用 AudioSource",
                    "仅 Exclusive 支持借用。音源须启用、停止并让渡控制。留空使用框架 2D 音源。");
                AudioInspectorUtility.Field(serializedObject, "persistenceId", "持久化 ID",
                    "留空不保存通道偏好。填写时须使用各实例独立、稳定的 ID，字符规则与通道名相同。");
            }

            if (AudioInspectorUtility.Section("播放策略", ref _isPolicyOpen))
            {
                AudioInspectorUtility.Field(options.FindPropertyRelative("AutoPauseWhenTimeScaleZero"),
                    "零 timeScale 暂停",
                    "Time.timeScale 为 0 时自动暂停。时间恢复后解除自动暂停，手动暂停仍需手动恢复。");
                if (AudioInspectorUtility.ShowWhen(serializedObject.FindProperty("category"), (int)AudioCategory.Sound))
                {
                    AudioInspectorUtility.Field(options.FindPropertyRelative("Priority"), "接纳优先级",
                        tooltip: "仅 Sound 生效，数值越大越优先。Sound 继承 AudioKit 的全局去重策略。");
                }
            }

            var route = options.FindPropertyRelative("OutputRoute");
            if (AudioInspectorUtility.Section("输出路由", route))
            {
                AudioInspectorUtility.Route(route);
            }

            var fade = options.FindPropertyRelative("AutoFade");
            if (AudioInspectorUtility.Section("自动淡入淡出", fade))
            {
                AudioInspectorUtility.FadeFields(fade);
            }

            if (AudioInspectorUtility.Section("事件", ref _isEventsOpen))
            {
                AudioInspectorUtility.Field(serializedObject, "onStarted", "开始播放时");
            }

            serializedObject.ApplyModifiedProperties();
            var diagnostics = new AudioInspectorUtility.Diagnostics();
            foreach (var selected in targets)
            {
                using var serialized = new SerializedObject(selected);
                foreach (var warning in GetWarnings(serialized))
                {
                    diagnostics.Add(selected, warning, MessageType.Warning);
                }
            }
        }

        /// <summary>只读检查素材组、通道身份、借源可观察状态与播放配置，不加载素材或写入持久设置。</summary>
        /// <param name="serialized">单个 AudioGroupPlayer 的序列化视图。</param>
        /// <returns>当前配置的警告列表。通过静态检查仍可能因通道占用或音源已被借用而无法播放。</returns>
        internal static List<string> GetWarnings(SerializedObject serialized)
        {
            var warnings = new List<string>();
            var library = serialized.FindProperty("library").objectReferenceValue as AudioClipLibrary;
            var groupName = serialized.FindProperty("groupName").stringValue;
            if (!library)
            {
                warnings.Add("请选择有效的音频库。缺少素材时会保留现有播放。");
            }

            if (string.IsNullOrWhiteSpace(groupName))
            {
                warnings.Add("素材组名称不能为空或全为空白。");
            }
            else if (library)
            {
                warnings.AddRange(AudioClipLibraryEditor.GetWarnings(library, groupName));
            }

            try
            {
                AudioChannel.ValidateIdentity(serialized.FindProperty("channelName").stringValue, "channelName");
            }
            catch (ArgumentException exception)
            {
                warnings.Add(exception.Message);
            }
            var id = serialized.FindProperty("persistenceId").stringValue;
            if (!string.IsNullOrEmpty(id))
            {
                try
                {
                    AudioChannel.ValidateIdentity(id, "persistenceId");
                }
                catch (ArgumentException exception)
                {
                    warnings.Add(exception.Message);
                }
            }

            var category = (AudioCategory)serialized.FindProperty("category").intValue;
            if ((uint)category > (uint)AudioCategory.Sound)
            {
                warnings.Add("未知的音频分类。");
            }

            if ((uint)serialized.FindProperty("channelMode").intValue > (uint)AudioChannelMode.Overlap)
            {
                warnings.Add("未知的通道模式。");
            }

            var borrowed = serialized.FindProperty("borrowedSource");
            var source = borrowed.objectReferenceValue as AudioSource;
            if (!source && borrowed.objectReferenceInstanceIDValue != 0)
            {
                warnings.Add("借用音源引用已丢失。请指定有效音源或清除该引用。");
            }

            if (source)
            {
                if (serialized.FindProperty("channelMode").intValue == (int)AudioChannelMode.Overlap)
                {
                    warnings.Add("借用音源需要独占（Exclusive）模式。重叠（Overlap）模式不支持借用同一音源。");
                }

                if (!source.isActiveAndEnabled)
                {
                    warnings.Add("提交播放时，借用音源须处于激活及启用状态。");
                }

                if (source.isPlaying)
                {
                    warnings.Add("借用音源正在播放。请先调用 Stop 并解除原来的控制关系。");
                }
            }
            if ((uint)serialized.FindProperty("autoPlay").intValue > (uint)AudioGroupAutoPlay.EveryEnable)
            {
                warnings.Add("未知的自动播放模式。");
            }

            var optionFields = serialized.FindProperty("options");
            var route = optionFields.FindPropertyRelative("OutputRoute");
            var outputGroup = route.FindPropertyRelative("Group");
            if (AudioInspectorUtility.HasMissingOutputGroup(route))
            {
                warnings.Add("输出组引用已丢失。请在「输出路由」中重新指定或清除。");
            }

            var fade = optionFields.FindPropertyRelative("AutoFade");
            var options = new AudioSoundOptions
            {
                Loop = optionFields.FindPropertyRelative("Loop").boolValue,
                Volume = optionFields.FindPropertyRelative("Volume").floatValue,
                Pitch = optionFields.FindPropertyRelative("Pitch").floatValue,
                Priority = category == AudioCategory.Sound ? optionFields.FindPropertyRelative("Priority").intValue : 0,
                OutputRoute = new AudioOutputRoute
                {
                    Mode = (AudioOutputRoute.RouteMode)route.FindPropertyRelative("Mode").intValue,
                    Group = outputGroup.objectReferenceValue as AudioMixerGroup
                },
                AutoFade = new AudioAutoFade(fade.FindPropertyRelative("FadeInSeconds").floatValue,
                    fade.FindPropertyRelative("FadeOutSeconds").floatValue)
            };
            try
            {
                options.Validate(spatial: false);
            }
            catch (ArgumentException exception)
            {
                warnings.Add(exception.Message);
            }
            if (library && library.groups != null)
            {
                foreach (var group in library.groups)
                {
                    if (group == null || group.name != groupName || group.entries == null)
                    {
                        continue;
                    }

                    foreach (var entry in group.entries)
                    {
                        if (entry == null || entry.source != AudioClipSource.Clip || !entry.clip ||
                            group.selection == AudioClipSelectionMode.Weighted && entry.weight <= 0f)
                        {
                            continue;
                        }

                        try
                        {
                            options.ValidateClip(entry.clip);
                        }
                        catch (ArgumentException exception)
                        {
                            warnings.Add(exception.Message);
                        }
                    }
                }
            }

            return warnings;
        }
    }
}
