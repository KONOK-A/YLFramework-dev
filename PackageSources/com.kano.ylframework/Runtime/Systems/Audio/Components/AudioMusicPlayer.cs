using System;
using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Audio
{
    /// <summary>序列化的音乐所有者：通过 AudioKit 播放单个 Clip，并追踪自己持有的 lease。</summary>
    /// <remarks>Play 会替换当前音乐，可选择用 Crossfade 过渡。Stop 和 OnDisable 只停止该组件仍在追踪的 lease；Clip 为空时不会影响正在播放的音乐。</remarks>
    public class AudioMusicPlayer : MonoBehaviour
    {
        [SerializeField] private AudioClip clip;
        [SerializeField] private bool loop = true;
        [Tooltip("只在首次 Start 时播放。停用会停止组件自有的音乐和淡出尾轨。")]
        [SerializeField] private bool playOnAwake = true;
        [Tooltip("请求音量倍率。0 为无声，1 为原始音量，可以大于 1。")]
        [SerializeField] private float volume = 1f;
        [Tooltip("可继承音乐默认路由、指定混音器组或直接输出。仅混音器组模式接受输出组引用。")]
        [SerializeField] private AudioOutputRoute outputRoute;
        [Tooltip("淡变时长以片段秒数计算。短片段会按比例压缩淡变时长。循环播放不支持尾部淡出。")]
        [SerializeField] private AudioAutoFade autoFade;
        [Tooltip("调用 Play 时交叉淡变。停用此组件也会停止自有的淡出尾轨。")]
        [SerializeField] private bool crossFadeOnPlay = false;
        [SerializeField] private float crossFadeDuration = 1f;
        [SerializeField] private bool crossFadeIgnoreTimeScale = true;
        [Tooltip("新建组件在编辑器和运行时默认使用等功率曲线。已明确保存的线性曲线会保留。启用交叉淡变时才使用此配置。")]
        [SerializeField] private AudioCrossfadeCurve crossFadeCurve = AudioCrossfadeCurve.EqualPower;

        private readonly List<AudioHandle> _owned = new List<AudioHandle>(2);

        /// <summary>按配置仅在首次 Start 自动播放音乐。</summary>
        private void Start()
        {
            if (playOnAwake)
            {
                Play();
            }
        }

        /// <summary>开始播放配置的 Clip，可选择对当前音乐做 Crossfade。配置校验会在替换该组件现有 lease 之前完成。</summary>
        public void Play()
        {
            if (!clip)
            {
                return;
            }

            if (crossFadeOnPlay)
            {
                if (!AudioSoundOptions.IsFinite(crossFadeDuration) || crossFadeDuration < 0f)
                {
                    throw new ArgumentOutOfRangeException(nameof(crossFadeDuration));
                }

                if ((uint)crossFadeCurve > (uint)AudioCrossfadeCurve.EqualPower)
                {
                    throw new ArgumentOutOfRangeException(nameof(crossFadeCurve));
                }
            }

            var options = AudioPlaybackOptions.Defaults;
            options.Loop = loop;
            options.Volume = volume;
            options.OutputRoute = outputRoute;
            options.AutoFade = autoFade;
            options.Validate(false);
            options.ValidateClip(clip);

            // Crossfade 自身会管理退场的旧音乐；若这里先停止已追踪的 lease，会截断重叠过渡。
            if (!crossFadeOnPlay)
            {
                Stop();
            }

            var handle = crossFadeOnPlay
                ? AudioKit.CrossFadeMusicWithSnapshot(clip,
                    new MusicTransition(crossFadeDuration, crossFadeIgnoreTimeScale, crossFadeCurve), options)
                : AudioKit.PlaySlotWithSnapshot(clip, true, options, null, null);
            // 保留该 lease 供 Stop/OnDisable 使用，并移除已经结束的 lease。
            for (var i = _owned.Count - 1; i >= 0; i--)
            {
                if (!_owned[i].IsValid)
                {
                    _owned.RemoveAt(i);
                }
            }
            if (handle.IsValid)
            {
                _owned.Add(handle);
            }
        }

        /// <summary>停止该组件仍在追踪的所有音乐 lease，并清空追踪列表。</summary>
        public void Stop()
        {
            foreach (var handle in _owned)
            {
                handle.Stop();
            }

            _owned.Clear();
        }

        /// <summary>停用时停止本组件仍持有的当前曲目和尾轨身份，不控制其他所有者的播放。</summary>
        private void OnDisable()
        {
            Stop();
        }
    }
}
