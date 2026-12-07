using System;
using UnityEditor;
using UnityEngine;
using YLFramework.Audio;

namespace YLFramework.Editor.Audio
{
    /// <summary>编辑音乐组件的素材与可选过渡配置，不在检查过程中启动或停止音乐。</summary>
    [CustomEditor(typeof(AudioMusicPlayer)), CanEditMultipleObjects]
    public sealed class AudioMusicPlayerEditor : UnityEditor.Editor
    {
        private bool _isPlaybackOpen = true;
        private bool _isRouteOpen;
        private bool _isFadeOpen;
        private bool _isCrossfadeOpen;

        /// <summary>绘制音乐配置，通过序列化提交保留 Undo 和 Prefab Override，再逐对象校验已启用的选项。</summary>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            AudioInspectorUtility.Script(serializedObject);
            if (AudioInspectorUtility.Section("素材与播放", ref _isPlaybackOpen))
            {
                AudioInspectorUtility.Field(serializedObject, "clip", "AudioClip");
                AudioInspectorUtility.Field(serializedObject, "volume", "音量倍率");
                AudioInspectorUtility.Field(serializedObject, "loop", "循环播放");
                AudioInspectorUtility.Field(serializedObject, "playOnAwake", "首次 Start 播放");
            }

            if (AudioInspectorUtility.Section("输出路由", ref _isRouteOpen))
            {
                AudioInspectorUtility.Route(serializedObject.FindProperty("outputRoute"));
            }

            if (AudioInspectorUtility.Section("自动淡入淡出", ref _isFadeOpen))
            {
                AudioInspectorUtility.FadeFields(serializedObject.FindProperty("autoFade"));
            }

            if (AudioInspectorUtility.Section("交叉淡变", ref _isCrossfadeOpen))
            {
                AudioInspectorUtility.Field(serializedObject, "crossFadeOnPlay", "播放时启用");
                if (AudioInspectorUtility.ShowWhen(serializedObject.FindProperty("crossFadeOnPlay")))
                {
                    AudioInspectorUtility.Field(serializedObject, "crossFadeDuration", "过渡时长（秒）",
                        "旧音乐淡出与新音乐淡入的交叉时间。须为有限非负数，0 表示立即切换。");
                    AudioInspectorUtility.Field(serializedObject, "crossFadeIgnoreTimeScale", "忽略时间缩放",
                        "勾选后按未缩放时间推进交叉淡变。关闭时，交叉淡变计时跟随 Time.timeScale。");
                    AudioInspectorUtility.TechnicalEnum<AudioCrossfadeCurve>(
                        serializedObject.FindProperty("crossFadeCurve"), "过渡曲线",
                        "Linear 按线性增益切换，EqualPower 使用等功率曲线。");
                }
            }

            serializedObject.ApplyModifiedProperties();
            var diagnostics = new AudioInspectorUtility.Diagnostics();
            foreach (var selected in targets)
            {
                using var serialized = new SerializedObject(selected);
                DrawWarnings(serialized, diagnostics);
            }
        }

        private static void DrawWarnings(SerializedObject serialized, AudioInspectorUtility.Diagnostics diagnostics)
        {
            var player = serialized.targetObject;
            if (AudioInspectorUtility.HasMissingOutputGroup(serialized.FindProperty("outputRoute")))
            {
                diagnostics.Add(player, "输出组引用已丢失。请在「输出路由」中重新指定或清除。", MessageType.Error);
            }

            var clip = serialized.FindProperty("clip").objectReferenceValue as AudioClip;
            if (!clip)
            {
                diagnostics.Add(player, "请选择 AudioClip。留空会保留现有音乐。", MessageType.Warning);
            }

            diagnostics.Validate(player, () =>
            {
                var options = AudioInspectorUtility.Options(serialized);
                options.Validate(false);
                if (clip)
                {
                    options.ValidateClip(clip);
                }

                if (!serialized.FindProperty("crossFadeOnPlay").boolValue)
                {
                    return;
                }

                var duration = serialized.FindProperty("crossFadeDuration").floatValue;
                if (!AudioSoundOptions.IsFinite(duration) || duration < 0f)
                {
                    throw new ArgumentOutOfRangeException("crossFadeDuration", "交叉淡变时长须为有限的非负数。");
                }

                if (!Enum.IsDefined(typeof(AudioCrossfadeCurve), serialized.FindProperty("crossFadeCurve").intValue))
                {
                    throw new ArgumentOutOfRangeException("crossFadeCurve", "请选择有效的过渡曲线。");
                }
            });
        }
    }
}
