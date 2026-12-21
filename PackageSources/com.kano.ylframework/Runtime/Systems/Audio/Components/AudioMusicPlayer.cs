using System;
using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Audio
{
    /// <summary>按组件配置通过 AudioKit 播放单个音乐 Clip，可用交叉淡变切换曲目。</summary>
    /// <remarks>Stop 和停用只停止本组件仍持有的播放。Clip 为空时调用 Play 不影响现有音乐。</remarks>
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

        private readonly List<AudioHandle> _ownedHandles = new List<AudioHandle>(2);

        /// <summary>按配置仅在首次 Start 自动播放音乐。</summary>
        private void Start()
        {
            if (playOnAwake)
            {
                Play();
            }
        }

        /// <summary>先校验配置，再替换当前音乐或开始交叉淡变。</summary>
        /// <exception cref="ArgumentException">过渡参数、音量、路由或自动淡变配置无效。</exception>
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
            options.Validate(spatial: false);
            options.ValidateClip(clip);

            // 交叉淡变自己接管退场的旧曲。先停止原句柄会截断两曲重叠的部分。
            if (!crossFadeOnPlay)
            {
                Stop();
            }

            var handle = crossFadeOnPlay
                ? AudioKit.CrossFadeMusicWithSnapshot(clip,
                    new MusicTransition(crossFadeDuration, crossFadeIgnoreTimeScale, crossFadeCurve), options)
                : AudioKit.PlaySlotWithSnapshot(clip, music: true, options, started: null, finished: null);
            // 连续过渡时本组件可能同时持有新曲和尾轨，停用时两者都要停止。
            for (var i = _ownedHandles.Count - 1; i >= 0; i--)
            {
                if (!_ownedHandles[i].IsValid)
                {
                    _ownedHandles.RemoveAt(i);
                }
            }
            if (handle.IsValid)
            {
                _ownedHandles.Add(handle);
            }
        }

        /// <summary>停止本组件仍追踪的音乐和尾轨，随后清空句柄列表。</summary>
        public void Stop()
        {
            foreach (var handle in _ownedHandles)
            {
                handle.Stop();
            }

            _ownedHandles.Clear();
        }

        /// <summary>停用时停止本组件仍持有的当前曲目和尾轨身份，不控制其他所有者的播放。</summary>
        private void OnDisable()
        {
            Stop();
        }
    }
}
