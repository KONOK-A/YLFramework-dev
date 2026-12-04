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
        private bool _showAdvanced;

        /// <summary>绘制音乐配置，通过序列化提交保留 Undo 和 Prefab Override，再逐对象校验已启用的选项。</summary>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            AudioInspectorUtility.Script(serializedObject);
            AudioInspectorUtility.Field(serializedObject, "clip", "音频片段");
            AudioInspectorUtility.Field(serializedObject, "volume", "音量倍率");
            AudioInspectorUtility.Field(serializedObject, "loop", "循环播放");
            AudioInspectorUtility.Field(serializedObject, "playOnAwake", "首次 Start 时播放");
            var configured = false;
            foreach (var selected in targets)
            {
                using (var serialized = new SerializedObject(selected))
                {
                    configured |= AudioInspectorUtility.HasRouteOrFade(serialized) || serialized.FindProperty("crossFadeOnPlay").boolValue ||
                        serialized.FindProperty("crossFadeDuration").floatValue != 1f || !serialized.FindProperty("crossFadeIgnoreTimeScale").boolValue ||
                        serialized.FindProperty("crossFadeCurve").intValue != (int)AudioCrossfadeCurve.EqualPower;
                }
            }
            _showAdvanced = EditorGUILayout.Foldout(_showAdvanced, configured ? "高级设置（已配置）" : "高级设置", true);
            if (configured && !_showAdvanced)
            {
                EditorGUILayout.HelpBox("已设置高级选项。展开可查看路由、淡变和过渡，收起时保留现有配置。", MessageType.Info);
            }

            if (_showAdvanced)
            {
                AudioInspectorUtility.Route(serializedObject);
                AudioInspectorUtility.Fade(serializedObject);
                AudioInspectorUtility.Field(serializedObject, "crossFadeOnPlay", "播放时交叉淡变");
                if (AudioInspectorUtility.ShowWhen(serializedObject.FindProperty("crossFadeOnPlay")))
                {
                    AudioInspectorUtility.Field(serializedObject, "crossFadeDuration", "过渡时长（秒）");
                    AudioInspectorUtility.Field(serializedObject, "crossFadeIgnoreTimeScale", "忽略时间缩放");
                    AudioInspectorUtility.Field(serializedObject, "crossFadeCurve", "过渡曲线");
                }
            }
            serializedObject.ApplyModifiedProperties();
            foreach (var selected in targets)
            {
                using (var serialized = new SerializedObject(selected))
                {
                    AudioInspectorUtility.RouteWarnings(serialized);
                    var clip = serialized.FindProperty("clip").objectReferenceValue as AudioClip;
                    if (!clip)
                    {
                        AudioInspectorUtility.Message(serialized, "请选择要播放的音频片段。音频片段为空时会保留现有音乐。", MessageType.Warning);
                    }

                    AudioInspectorUtility.Validate(serialized, () =>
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
                            throw new ArgumentOutOfRangeException("crossFadeDuration", "请选择有效的交叉淡变时长。");
                        }

                        if (!Enum.IsDefined(typeof(AudioCrossfadeCurve), serialized.FindProperty("crossFadeCurve").intValue))
                        {
                            throw new ArgumentOutOfRangeException("crossFadeCurve", "请选择有效的过渡曲线。");
                        }
                    });
                }
            }
        }
    }
}
