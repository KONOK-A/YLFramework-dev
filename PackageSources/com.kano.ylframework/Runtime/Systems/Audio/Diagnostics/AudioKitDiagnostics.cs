using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Audio
{
    /// <summary>被动读取音频状态的 IMGUI 诊断界面，仅提供显式统计重置，不初始化播放或创建监听器。</summary>
    public static class AudioKitDiagnostics
    {
        private static readonly List<AudioHandle> _sounds = new List<AudioHandle>();
        /// <summary>在当前 GUILayout 区域绘制被动诊断界面；唯一的写操作是显式的 Sound 统计重置。</summary>
        /// <param name="scrollPosition">由调用方保留并由本次绘制更新的滚动位置。</param>
        public static void Draw(ref Vector2 scrollPosition)
        {
            var settings = AudioKit.CurrentSettings;
            scrollPosition = GUILayout.BeginScrollView(scrollPosition);
            DrawSoundStats();
            var capacity = AudioKit.CurrentSoundConcurrency;
            GUILayout.Label($"音效上限：{FormatLimit(capacity.Limit)} / 单片段默认上限：{FormatLimit(capacity.DefaultClipLimit)}");
            string overflow = capacity.OverflowPolicy switch
            {
                SoundOverflowPolicy.RejectNew => "拒绝新请求",
                SoundOverflowPolicy.StopOldest => "停止最早接纳的请求",
                SoundOverflowPolicy.StopLowestPriority => "替换低优先级请求",
                _ => capacity.OverflowPolicy.ToString()
            };
            GUILayout.Label("超限策略：" + overflow);
            if (!Application.isPlaying || settings == null)
            {
                GUILayout.Label("AudioKit 尚未初始化播放。");
                GUILayout.EndScrollView();
                return;
            }
            DrawPlayer("音乐", AudioKit.Music);
            DrawPlayer("语音", AudioKit.Voice);
            if (AudioManager.TryGetInstance(out var host))
            {
                DrawPlayer("音乐淡出尾轨", host.MusicPlayback.Outgoing);
                string curve = host.MusicPlayback.CurrentCurve switch
                {
                    AudioCrossfadeCurve.Linear => "线性",
                    AudioCrossfadeCurve.EqualPower => "等功率",
                    _ => host.MusicPlayback.CurrentCurve.ToString()
                };
                GUILayout.Label("音乐过渡曲线：" + curve);
            }
            DrawCategory("音乐", settings.IsMusicOn.Value, settings.MusicVolume.Value, settings.IsMusicMuted.Value);
            DrawCategory("语音", settings.IsVoiceOn.Value, settings.VoiceVolume.Value, settings.IsVoiceMuted.Value);
            DrawCategory("音效", settings.IsSoundOn.Value, settings.SoundVolume.Value, settings.IsSoundMuted.Value);
            string soundMode = AudioKit.PlaySoundMode switch
            {
                AudioKit.PlaySoundModes.EveryOne => "允许全部",
                AudioKit.PlaySoundModes.IgnoreSameSoundInGlobalFrames => "共享帧窗口去重",
                AudioKit.PlaySoundModes.IgnoreSameSoundInSoundFrames => "按音频片段的帧窗口去重",
                _ => AudioKit.PlaySoundMode.ToString()
            };
            GUILayout.Label("音效去重策略：" + soundMode);
            DrawGroup("音乐默认输出组", settings.MusicOutputGroup.Value);
            DrawGroup("语音默认输出组", settings.VoiceOutputGroup.Value);
            DrawGroup("音效默认输出组", settings.SoundOutputGroup.Value);
            AudioKit.CopyPlayingSounds(_sounds);
            GUILayout.Label("音效请求数：" + _sounds.Count);
            foreach (var handle in _sounds)
            {
                DrawPlayer("音效", handle);
            }

            _sounds.Clear();
            GUILayout.EndScrollView();
        }
        /// <summary>将零容量显示为不限，其余显示实际数值。</summary>
        private static string FormatLimit(int limit) => limit == 0 ? "不限" : limit.ToString();

        private static void DrawCategory(string title, bool enabled, float volume, bool muted) =>
            GUILayout.Label($"{title}：{(enabled ? "开启" : "关闭")} / 音量 {volume} / {(muted ? "静音" : "未静音")}");

        /// <summary>绘制 Sound 累计统计和当前资源量，并处理显式重置按钮。</summary>
        private static void DrawSoundStats()
        {
            if (GUILayout.Button("重置音效统计"))
            {
                AudioKit.ResetSoundStats();
            }

            var stats = AudioKit.SoundStats;
            GUILayout.Label($"活跃音效：{stats.ActiveCount} / 峰值：{stats.PeakActiveCount}");
            GUILayout.Label($"已接纳：{stats.AdmittedCount} / 启动失败：{stats.StartFailureCount}");
            GUILayout.Label($"拒播次数：去重 {stats.DedupRejectedCount} / 全局上限 {stats.GlobalRejectedCount}");
            GUILayout.Label($"拒播次数：片段上限 {stats.ClipRejectedCount} / 优先级 {stats.PriorityRejectedCount}");
            GUILayout.Label($"抢占：{stats.StolenCount} / 裁剪：{stats.TrimmedCount}");
            GUILayout.Label($"音效缓存：{stats.CachedCount} / 容量：{AudioKit.SoundCacheCapacity}");
            GUILayout.Label($"缓存命中：{stats.CacheHitCount} / 未命中：{stats.CacheMissCount}");
            GUILayout.Label($"自有音源：{stats.OwnedSourceCount} / 已创建：{stats.SourceCreatedCount}");
            GUILayout.Label("音源释放请求：" + stats.SourceReleasedCount);
        }
        /// <summary>按有效原句柄显示播放、预算、进度和路由，不创建缺失的播放对象。</summary>
        private static void DrawPlayer(string title, AudioHandle handle)
        {
            if (!handle.IsValid)
            {
                GUILayout.Label(title + "：无");
                return;
            }
            var source = handle.Voice.Source;
            GUILayout.Label($"{title}：{(source && source.clip ? source.clip.name : "无片段")}");
            GUILayout.Label($"播放中：{(handle.IsPlaying ? "是" : "否")} / 暂停：{(handle.IsPaused ? "是" : "否")}");
            if (handle.Voice.IsSound)
            {
                var clip = source ? source.clip : null;
                GUILayout.Label($"片段实例 ID：{handle.Voice.ClipId} / 活跃请求：{AudioKit.GetSoundCount(clip)}");
                GUILayout.Label($"生效上限：{(clip ? FormatLimit(AudioKit.GetEffectiveClipSoundLimit(clip)) : "无")} / 优先级：{handle.Voice.Priority}");
            }
            GUILayout.Label($"时间：{handle.Time:F2}s / 时长：{handle.Duration:F2}s / 进度：{handle.Progress:F3}");
            if (source)
            {
                GUILayout.Label($"音量：{source.volume} / 音高：{source.pitch}");
                GUILayout.Label($"空间混合：{source.spatialBlend} / 过渡增益：{handle.Voice.TransitionGain}");
                var route = handle.Voice.Options.OutputRoute;
                string mode = route.Mode switch
                {
                    AudioOutputRoute.RouteMode.Inherit => "继承分类默认路由",
                    AudioOutputRoute.RouteMode.MixerGroup => "混音器组",
                    AudioOutputRoute.RouteMode.Direct => "直接输出",
                    _ => route.Mode.ToString()
                };
                DrawGroup($"输出（{mode}）", source.outputAudioMixerGroup);
                var requestedGroup = route.Group;
                if (AudioOutputRoute.HasReference(requestedGroup) && !requestedGroup)
                {
                    GUILayout.Label("请求指定的混音器组已失效。");
                }
            }
        }
        /// <summary>区分有效组、已销毁引用和直接输出，展示路由诊断信息。</summary>
        private static void DrawGroup(string title, UnityEngine.Audio.AudioMixerGroup group)
        {
            GUILayout.Label(title + "：" + (group ? group.name + " / " + (group.audioMixer ? group.audioMixer.name : "缺少混音器") :
                AudioOutputRoute.HasReference(group) ? "缺少输出组" : "直接输出"));
        }
    }
}
