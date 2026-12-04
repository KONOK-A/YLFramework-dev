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
        /// <summary>绘制组播放配置与事件，通过序列化提交保留 Undo 和 Prefab Override，再逐对象显示诊断。</summary>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            AudioInspectorUtility.Script(serializedObject);
            AudioInspectorUtility.Field(serializedObject, "library", "音频库");
            AudioInspectorUtility.Field(serializedObject, "groupName", "素材组名称");
            EditorGUILayout.LabelField("所属控制通道", EditorStyles.boldLabel);
            AudioInspectorUtility.Field(serializedObject, "channelName", "通道名称");
            AudioInspectorUtility.Field(serializedObject, "category", "音频分类");
            AudioInspectorUtility.Field(serializedObject, "channelMode", "通道模式");
            AudioInspectorUtility.Field(serializedObject, "borrowedSource", "借用音源（可选）");
            EditorGUILayout.HelpBox("借用音源留空时使用框架自有音源。借用要求采用独占模式，且音源已激活、启用并停止。借用前请调用 Stop 并解除原来的控制关系，重复使用同一音源时也需这样操作。按名称加载时不预占音源，提交播放时会再次检查。", MessageType.Info);
            AudioInspectorUtility.Field(serializedObject, "persistenceId", "稳定持久化 ID（可选）");
            EditorGUILayout.HelpBox("素材组名称用于选择素材。每个有效所有者的通道名称必须全局唯一。通道名称和显式持久化 ID 仅接受 ASCII 字母、数字及 . _ - /。持久化 ID 留空时不会保存偏好。请为不同 Prefab 实例使用不同的 ID。", MessageType.Info);
            AudioInspectorUtility.Field(serializedObject, "autoPlay", "自动播放");
            EditorGUILayout.HelpBox("手动模式可通过 UnityEvent 调用 Play、PlayGroup 或 Stop。首次启动模式仅在首次 Start 时播放。每次启用模式还会在之后每次重新启用时播放。停用会停止自己的播放并取消等待中的加载，销毁时会释放通道。首次注册时记录通道身份和配置，播放中保持该记录。", MessageType.Info);
            AudioInspectorUtility.Field(serializedObject, "loadAsync", "异步加载命名音频");
            var options = serializedObject.FindProperty("options");
            EditorGUILayout.LabelField("播放选项", EditorStyles.boldLabel);
            AudioInspectorUtility.Field(options.FindPropertyRelative("Loop"), "循环播放");
            AudioInspectorUtility.Field(options.FindPropertyRelative("Volume"), "音量倍率");
            AudioInspectorUtility.Field(options.FindPropertyRelative("Pitch"), "音高");
            AudioInspectorUtility.Field(options.FindPropertyRelative("AutoPauseWhenTimeScaleZero"), "时间缩放为 0 时暂停");

            if (AudioInspectorUtility.ShowWhen(serializedObject.FindProperty("category"), (int)AudioCategory.Sound))
            {
                AudioInspectorUtility.Field(options.FindPropertyRelative("Priority"), "音效接纳优先级");
            }

            EditorGUILayout.HelpBox("框架自有音源采用 2D 播放。借用音源保留调用方配置的空间曲线和滤镜。此处没有空间距离或衰减设置。音效继承全局去重策略。外部 Provider 条目需要在代码中调用 SetProvider。音乐和语音忽略音效优先级与去重策略。音乐的循环播放由调用方配置。", MessageType.Info);
            var route = options.FindPropertyRelative("OutputRoute");
            if (AudioInspectorUtility.Field(route, "输出路由", includeChildren: false))
            {
                using var indent = new EditorGUI.IndentLevelScope();
                AudioInspectorUtility.Field(route.FindPropertyRelative("Mode"), "路由模式");
                AudioInspectorUtility.Field(route.FindPropertyRelative("Group"), "输出组");
            }

            var fade = options.FindPropertyRelative("AutoFade");
            if (AudioInspectorUtility.Field(fade, "自动淡变", includeChildren: false))
            {
                using var indent = new EditorGUI.IndentLevelScope();
                AudioInspectorUtility.FadeFields(fade);
            }
            EditorGUILayout.HelpBox("淡入和淡出以片段秒数计算，短片段会压缩淡变时长。循环播放不支持尾部淡出。切换模式会保留隐藏值。发现无效路由时会提示手动处理。", MessageType.Info);
            AudioInspectorUtility.Field(serializedObject, "onStarted", "开始播放时");
            serializedObject.ApplyModifiedProperties();
            foreach (var selected in targets)
            {
                using (var serialized = new SerializedObject(selected))
                {
                    foreach (var warning in GetWarnings(serialized))
                    {
                        AudioInspectorUtility.Message(serialized, warning, MessageType.Warning);
                    }
                }
            }
        }

        /// <summary>只读检查素材组、通道身份、借源可观察状态与播放配置，不加载素材或写入持久设置。</summary>
        /// <param name="serialized">单个 AudioGroupPlayer 的序列化视图。</param>
        /// <remarks>不查询运行时借用登记或通道占用表；音源未播放不代表可借用，通道名合法也不代表当前唯一。</remarks>
        internal static List<string> GetWarnings(SerializedObject serialized)
        {
            var warnings = new List<string>();
            var library = serialized.FindProperty("library").objectReferenceValue as AudioClipLibrary;
            var name = serialized.FindProperty("groupName").stringValue;
            if (!library)
            {
                warnings.Add("请选择有效的音频库。缺少素材时会保留现有播放。");
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                warnings.Add("素材组名称不能为空或全为空白。");
            }
            else if (library)
            {
                warnings.AddRange(AudioClipLibraryEditor.GetWarnings(library, name));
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

            var value = serialized.FindProperty("options");
            var route = value.FindPropertyRelative("OutputRoute");
            var group = route.FindPropertyRelative("Group");
            if (!group.objectReferenceValue && group.objectReferenceInstanceIDValue != 0)
            {
                warnings.Add("输出组（OutputRoute.Group）引用已丢失。请重新指定或清除该引用。");
            }

            var fade = value.FindPropertyRelative("AutoFade");
            var options = new AudioSoundOptions
            {
                Loop = value.FindPropertyRelative("Loop").boolValue,
                Volume = value.FindPropertyRelative("Volume").floatValue,
                Pitch = value.FindPropertyRelative("Pitch").floatValue,
                Priority = category == AudioCategory.Sound ? value.FindPropertyRelative("Priority").intValue : 0,
                OutputRoute = new AudioOutputRoute { Mode = (AudioOutputRoute.RouteMode)route.FindPropertyRelative("Mode").intValue, Group = group.objectReferenceValue as AudioMixerGroup },
                AutoFade = new AudioAutoFade(fade.FindPropertyRelative("FadeInSeconds").floatValue, fade.FindPropertyRelative("FadeOutSeconds").floatValue)
            };
            try
            {
                options.Validate(false);
            }
            catch (ArgumentException exception)
            {
                warnings.Add(exception.Message);
            }
            if (library && library.groups != null)
            {
                foreach (var material in library.groups)
                {
                    if (material == null || material.name != name || material.entries == null)
                    {
                        continue;
                    }

                    foreach (var entry in material.entries)
                    {
                        if (entry == null || entry.source != AudioClipSource.Clip || !entry.clip ||
                            material.selection == AudioClipSelectionMode.Weighted && entry.weight <= 0f)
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
