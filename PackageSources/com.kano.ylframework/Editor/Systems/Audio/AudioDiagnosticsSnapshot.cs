using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Audio;
using YLFramework.Audio;

namespace YLFramework.Editor.Audio
{
    /// <summary>在编辑器主线程采集现有 Audio 会话的显示数据，列表在下次采集时复用。</summary>
    internal sealed class AudioDiagnosticsSnapshot
    {
        internal enum SessionState
        {
            EditMode,
            NoSession,
            Running
        }

        internal enum PlaybackKind
        {
            Music,
            OutgoingMusic,
            Voice,
            Sound
        }

        internal enum PlaybackState
        {
            Idle,
            Playing,
            Paused
        }

        private readonly List<PlaybackRow> _rows = new List<PlaybackRow>();
        private readonly List<CategoryRow> _categories = new List<CategoryRow>(3);
        private readonly List<AudioHandle> _sounds = new List<AudioHandle>();

        internal SessionState State
        {
            get; private set;
        }
        internal AudioSoundStats SoundStats
        {
            get; private set;
        }
        internal AudioSoundConcurrency Concurrency
        {
            get; private set;
        }
        internal int CacheCapacity
        {
            get; private set;
        }
        internal ulong SoundSession
        {
            get; private set;
        }
        internal AudioKit.PlaySoundModes PlaySoundMode
        {
            get; private set;
        }
        internal AudioCrossfadeCurve? MusicCurve
        {
            get; private set;
        }
        internal IReadOnlyList<PlaybackRow> Rows => _rows;
        internal IReadOnlyList<CategoryRow> Categories => _categories;

        /// <summary>读取已有分类设置、默认音乐的当前轨与淡出轨、默认语音和活跃音效请求。不会创建播放宿主。</summary>
        internal void Capture(bool isPlaying)
        {
            _rows.Clear();
            _categories.Clear();
            MusicCurve = null;
            State = isPlaying ? SessionState.NoSession : SessionState.EditMode;
            SoundStats = AudioKit.SoundStats;
            Concurrency = AudioKit.CurrentSoundConcurrency;
            CacheCapacity = AudioKit.SoundCacheCapacity;
            SoundSession = AudioKit.SoundSession;
            PlaySoundMode = AudioKit.CurrentPlaySoundMode;

            var settings = AudioKit.CurrentSettings;
            if (!isPlaying || AudioKit.IsClosing || settings == null)
            {
                return;
            }

            var musicGroup = settings.MusicOutputGroup.Value;
            var voiceGroup = settings.VoiceOutputGroup.Value;
            var soundGroup = settings.SoundOutputGroup.Value;
            _categories.Add(new CategoryRow("音乐", settings.IsMusicOn.Value, settings.IsMusicMuted.Value,
                settings.MusicVolume.Value, musicGroup));
            _categories.Add(new CategoryRow("语音", settings.IsVoiceOn.Value, settings.IsVoiceMuted.Value,
                settings.VoiceVolume.Value, voiceGroup));
            _categories.Add(new CategoryRow("音效", settings.IsSoundOn.Value, settings.IsSoundMuted.Value,
                settings.SoundVolume.Value, soundGroup));

            if (!AudioManager.TryGetInstance(out var host) || !host.IsAvailable)
            {
                return;
            }

            State = SessionState.Running;
            var music = host.MusicPlayback;
            MusicCurve = music?.ActiveCurve;
            AddPlayback(host.Music?.Handle ?? default, PlaybackKind.Music, musicGroup, host);
            AddPlayback(music?.Outgoing ?? default, PlaybackKind.OutgoingMusic, musicGroup, host);
            AddPlayback(host.Voice?.Handle ?? default, PlaybackKind.Voice, voiceGroup, host);

            AudioKit.CopyPlayingSounds(_sounds);
            _sounds.RemoveAll(static handle => !handle.IsValid);
            _sounds.Sort(static (left, right) => left.Voice.AdmissionOrder.CompareTo(right.Voice.AdmissionOrder));
            foreach (var handle in _sounds)
            {
                AddPlayback(handle, PlaybackKind.Sound, soundGroup, host);
            }

            _sounds.Clear();
        }

        private void AddPlayback(AudioHandle handle, PlaybackKind kind, AudioMixerGroup categoryGroup,
            AudioManager host)
        {
            if (handle.IsValid)
            {
                _rows.Add(new PlaybackRow(handle, kind, categoryGroup, host));
            }
        }

        private static string DescribeOutputGroup(AudioMixerGroup group)
        {
            if (group)
            {
                var mixer = group.audioMixer;
                return group.name + " / " + (mixer ? mixer.name : "缺少混音器");
            }

            return AudioOutputRoute.HasReference(group) ? "缺少输出组" : "直接输出";
        }

        internal readonly struct PlaybackRow
        {
            internal (AudioVoice Voice, ulong Generation) Key
            {
                get;
            }
            internal PlaybackKind Kind
            {
                get;
            }
            internal PlaybackState State
            {
                get;
            }
            internal string ClipName
            {
                get;
            }
            internal float PlaybackTimeSeconds
            {
                get;
            }
            internal float DurationSeconds
            {
                get;
            }
            internal float Progress
            {
                get;
            }
            internal bool HasSource
            {
                get;
            }
            internal float Volume
            {
                get;
            }
            internal float Pitch
            {
                get;
            }
            internal float SpatialBlend
            {
                get;
            }
            internal float TransitionGain
            {
                get;
            }
            internal int ClipId
            {
                get;
            }
            internal int ClipRequestCount
            {
                get;
            }
            internal int Priority
            {
                get;
            }
            internal int? EffectiveClipLimit
            {
                get;
            }
            internal AudioOutputRoute.RouteMode RouteMode
            {
                get;
            }
            internal string RequestedGroup
            {
                get;
            }
            internal string ActualGroup
            {
                get;
            }
            internal bool IsRequestedGroupUnavailable
            {
                get;
            }

            /// <summary>在句柄已校验后复制请求与音源的当前显示值。</summary>
            internal PlaybackRow(AudioHandle handle, PlaybackKind kind, AudioMixerGroup categoryGroup,
                AudioManager host)
            {
                var voice = handle.Voice;
                var source = voice.Source;
                var clip = voice.Clip;
                var hasSource = source != null;
                var time = voice.PlaybackTime;
                var duration = voice.Duration;
                // 声部会复用。窗口用声部和代次数共同标识一行，避免把旧请求的展开状态带给新声音。
                Key = (voice, handle.Generation);
                Kind = kind;
                HasSource = hasSource;
                State = voice.IsPaused ? PlaybackState.Paused :
                    hasSource && source.isPlaying ? PlaybackState.Playing : PlaybackState.Idle;
                ClipName = clip ? clip.name : "无片段";
                PlaybackTimeSeconds = time;
                DurationSeconds = duration;
                Progress = duration > 0f ? Mathf.Clamp01(time / duration) : 0f;
                Volume = hasSource ? source.volume : 0f;
                Pitch = hasSource ? source.pitch : 0f;
                SpatialBlend = hasSource ? source.spatialBlend : 0f;
                TransitionGain = voice.TransitionGain;
                ClipId = voice.ClipId;
                ClipRequestCount = voice.IsSound ? host.GetSoundCount(voice.ClipId) : 0;
                EffectiveClipLimit = voice.IsSound && clip ? AudioKit.GetEffectiveClipSoundLimit(clip) : (int?)null;
                Priority = voice.Priority;

                // 请求的路由可能继承分类设置，也可能指定了已失效的组。与音源上的实际输出分列，才能看出差异。
                var route = voice.Options.OutputRoute;
                RouteMode = route.Mode;
                var requestedGroup = route.Mode switch
                {
                    AudioOutputRoute.RouteMode.Inherit => categoryGroup,
                    AudioOutputRoute.RouteMode.MixerGroup => route.Group,
                    _ => null
                };
                bool isRequestedGroupUnavailable = !requestedGroup &&
                    (route.Mode == AudioOutputRoute.RouteMode.MixerGroup ||
                        AudioOutputRoute.HasReference(requestedGroup));
                IsRequestedGroupUnavailable = isRequestedGroupUnavailable;
                RequestedGroup = isRequestedGroupUnavailable ? "缺少输出组" : DescribeOutputGroup(requestedGroup);
                ActualGroup = hasSource ? DescribeOutputGroup(source.outputAudioMixerGroup) : "音源不可用";
            }
        }

        internal readonly struct CategoryRow
        {
            internal string Title
            {
                get;
            }
            internal bool IsEnabled
            {
                get;
            }
            internal bool IsMuted
            {
                get;
            }
            internal float Volume
            {
                get;
            }
            internal string OutputGroup
            {
                get;
            }

            internal CategoryRow(string title, bool isEnabled, bool isMuted, float volume, AudioMixerGroup group)
            {
                Title = title;
                IsEnabled = isEnabled;
                IsMuted = isMuted;
                Volume = volume;
                OutputGroup = DescribeOutputGroup(group);
            }
        }
    }
}
