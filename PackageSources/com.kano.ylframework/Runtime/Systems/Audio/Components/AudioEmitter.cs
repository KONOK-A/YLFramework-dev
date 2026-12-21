using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace YLFramework.Audio
{
    /// <summary>从配置的 Clip 中均匀或加权抽选一个音效，按指定空间模式通过 AudioKit 播放。</summary>
    /// <remarks>停用组件会停止循环或跟随播放。2D 和固定位置的单次音效仍可继续，调用方须保持 Clip 可用。</remarks>
    public class AudioEmitter : MonoBehaviour
    {
        /// <summary>每次播放的声音在空间中的定位方式。</summary>
        public enum PositionMode
        {
            /// <summary>2D 播放；忽略空间距离和跟随目标。</summary>
            [InspectorName("2D 播放")]
            TwoDimensional,
            /// <summary>3D 播放，位置取每次 Play 时该组件 Transform 的世界坐标。</summary>
            [InspectorName("固定位置")]
            FixedPosition,
            /// <summary>3D 播放，跟随 followTarget；followTarget 为空时跟随该组件的 Transform。</summary>
            [InspectorName("跟随目标")]
            FollowTransform
        }

        [SerializeField] private List<AudioClip> clips = new List<AudioClip>();
        [SerializeField] private bool useWeightedRandom = false;
        [SerializeField] private List<AudioWeightedClip> weightedClips = new List<AudioWeightedClip>();
        [Tooltip("请求音量倍率。0 为无声，1 为原始音量，可以大于 1。")]
        [SerializeField] private float volume = 1f;
        [SerializeField] private float pitch = 1f;
        [Tooltip("用于音效接纳。0 为普通，数值越大优先级越高。Unity 的 AudioSource.priority 独立配置。")]
        [SerializeField, Min(0)] private int priority = 0;
        [SerializeField] private bool loop;
        [Tooltip("只在首次 Start 时播放。停用会停止自有的循环与跟随音效，并保留固定位置或 2D 的单次音效。")]
        [SerializeField] private bool playOnAwake;
        [Tooltip("在编辑器和运行时默认继承 AudioKit.PlaySoundMode。显式关闭时使用此组件的 playSoundMode 设置。")]
        [SerializeField] private bool useGlobalPlaySoundMode = true;
        [SerializeField] private AudioKit.PlaySoundModes playSoundMode = AudioKit.PlaySoundModes.EveryOne;
        [SerializeField] private PositionMode positionMode;
        [Tooltip("留空时跟随本组件的 Transform。")]
        [SerializeField] private Transform followTarget;
        [SerializeField] private float minDistance = 1f;
        [SerializeField] private float maxDistance = 50f;
        [SerializeField] private AudioRolloffMode rolloffMode = AudioRolloffMode.Linear;
        [Tooltip("可继承音效默认路由、指定混音器组或直接输出。仅混音器组模式接受输出组引用。")]
        [SerializeField] private AudioOutputRoute outputRoute;
        [Tooltip("淡变时长以片段秒数计算。短片段会按比例压缩淡变时长。循环播放不支持尾部淡出。")]
        [SerializeField] private AudioAutoFade autoFade;
        [SerializeField] private UnityEvent onStarted = new UnityEvent();

        /// <summary>每次音效接纳并启动、原句柄纳入本组件追踪后通知一次；允许同步停止或停用组件。</summary>
        /// <remarks>监听者可同步停止或停用组件，抛错会停止本次播放。动态监听者退出时请用 RemoveListener 移除自己的回调。</remarks>
        public UnityEvent Started => onStarted;

        /// <summary>本组件追踪的一次播放身份及停用时是否应停止的责任。</summary>
        private struct Playback
        {
            /// <summary>仅控制原代次的播放句柄。</summary>
            public AudioHandle Handle;
            /// <summary>循环或跟随请求在组件停用时需要停止。</summary>
            public bool StopOnDisable;
        }

        private readonly List<Playback> _playbacks = new List<Playback>();
        private Action<AudioClip, AudioHandle> _startedCallback;

        /// <summary>按配置只在首次 Start 自动播放，不在每次启用时重复触发。</summary>
        private void Start()
        {
            if (playOnAwake)
            {
                Play();
            }
        }

        /// <summary>按该组件的配置选曲并播放。选曲与校验会在替换自有循环播放之前完成。</summary>
        /// <exception cref="ArgumentException">位置、抽选权重或播放选项无效。</exception>
        public void Play()
        {
            var options = AudioPlaybackOptions.Defaults;
            options.Loop = loop;
            options.Volume = volume;
            options.Pitch = pitch;
            options.Priority = priority;
            options.PlaySoundMode = useGlobalPlaySoundMode ? (AudioKit.PlaySoundModes?)null : playSoundMode;
            options.MinDistance = minDistance;
            options.MaxDistance = maxDistance;
            options.RolloffMode = rolloffMode;
            options.OutputRoute = outputRoute;
            options.AutoFade = autoFade;
            if ((uint)positionMode > (uint)PositionMode.FollowTransform)
            {
                throw new ArgumentOutOfRangeException(nameof(positionMode));
            }

            options.Validate(positionMode != PositionMode.TwoDimensional);

            // 先选定一次并完成全部输入校验，再替换自有循环，避免坏候选或配置截断旧播放。
            AudioClip selectedClip;
            if (!(useWeightedRandom
                    ? AudioKit.TrySelectWeightedRandomClip(weightedClips, out selectedClip)
                    : AudioKit.TrySelectRandomClip(clips, out selectedClip)))
            {
                return;
            }

            options.ValidateClip(selectedClip);
            var target = AudioOutputRoute.HasReference(followTarget) ? followTarget : transform;
            if (positionMode == PositionMode.FollowTransform && (!target || !target.gameObject.activeInHierarchy))
            {
                return;
            }

            var position = positionMode == PositionMode.FollowTransform ? target.position : transform.position;
            if (positionMode != PositionMode.TwoDimensional &&
                (!AudioSoundOptions.IsFinite(position.x) || !AudioSoundOptions.IsFinite(position.y) || !AudioSoundOptions.IsFinite(position.z)))
            {
                throw new ArgumentOutOfRangeException(nameof(position));
            }

            if (loop)
            {
                Stop();
            }

            for (var i = _playbacks.Count - 1; i >= 0; i--)
            {
                if (!_playbacks[i].Handle.IsValid)
                {
                    _playbacks.RemoveAt(i);
                }
            }
            if (_startedCallback == null)
            {
                _startedCallback = OnPlaybackStarted;
            }

            _ = AudioKit.PlaySoundWithSnapshot(selectedClip, options, onStarted: _startedCallback,
                spatial: positionMode != PositionMode.TwoDimensional,
                position: positionMode == PositionMode.TwoDimensional ? Vector3.zero : position,
                target: positionMode == PositionMode.FollowTransform ? target : null);
        }

        /// <summary>先追踪实际开始的句柄再投递事件，失败时停止并移除原播放身份。</summary>
        private void OnPlaybackStarted(AudioClip clip, AudioHandle handle)
        {
            _playbacks.Add(new Playback
            {
                Handle = handle,
                StopOnDisable = handle.Voice.Options.Loop || handle.Voice.IsFollowing
            });
            try
            {
                onStarted.Invoke();
            }
            catch
            {
                handle.Stop();
                RemovePlayback(handle);
                throw;
            }
            if (!handle.IsValid)
            {
                RemovePlayback(handle);
            }
        }

        /// <summary>按 Voice 引用和原代次移除追踪，不误删复用后的新播放。</summary>
        private void RemovePlayback(AudioHandle handle)
        {
            for (var i = _playbacks.Count - 1; i >= 0; i--)
            {
                var owned = _playbacks[i].Handle;
                if (ReferenceEquals(owned.Voice, handle.Voice) && owned.Generation == handle.Generation)
                {
                    _playbacks.RemoveAt(i);
                }
            }
        }

        /// <summary>停止该组件仍在追踪的所有声音，并清空追踪列表。</summary>
        public void Stop()
        {
            foreach (var playback in _playbacks)
            {
                playback.Handle.Stop();
            }

            _playbacks.Clear();
        }

        /// <summary>停用时只停止循环和跟随请求，清理失效追踪，允许固定位置和 2D 单次音效继续。</summary>
        private void OnDisable()
        {
            for (var i = _playbacks.Count - 1; i >= 0; i--)
            {
                var playback = _playbacks[i];
                if (playback.StopOnDisable)
                {
                    playback.Handle.Stop();
                }

                if (playback.StopOnDisable || !playback.Handle.IsValid)
                {
                    _playbacks.RemoveAt(i);
                }
            }
        }
    }
}
