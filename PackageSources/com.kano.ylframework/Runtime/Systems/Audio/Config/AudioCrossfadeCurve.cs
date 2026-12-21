using System;
using UnityEngine;

namespace YLFramework.Audio
{
    /// <summary>音乐交叉淡变时两条轨道的过渡增益映射。</summary>
    public enum AudioCrossfadeCurve
    {
        /// <summary>增益线性变化；保留零值以兼容既有序列化数据，需要旧映射时显式选择。</summary>
        [InspectorName("线性")]
        Linear = 0,
        /// <summary>新音乐过渡的默认映射；正弦/余弦增益使不相关的满增益素材更接近恒功率，不保证等响度。</summary>
        [InspectorName("等功率")]
        EqualPower = 1
    }

    /// <summary>缺省音乐的过渡参数快照，直接 Clip 与命名播放使用同一组时钟和曲线。</summary>
    public readonly struct MusicTransition
    {
        private readonly bool _useScaledTime;
        private readonly bool _isLinear;

        /// <summary>交叉淡变的秒数，零表示立即替换全部旧音乐。</summary>
        public float Duration
        {
            get;
        }
        /// <summary>是否使用不受 timeScale 影响的时钟，默认启用。</summary>
        public bool IgnoreTimeScale => !_useScaledTime;
        /// <summary>两轨过渡增益曲线，默认等功率。</summary>
        public AudioCrossfadeCurve Curve => _isLinear ? AudioCrossfadeCurve.Linear : AudioCrossfadeCurve.EqualPower;

        /// <summary>创建已校验的过渡。默认值等价于零时长、非缩放时间、等功率。</summary>
        /// <param name="duration">有限非负的过渡秒数，0 表示立即替换。</param>
        /// <param name="ignoreTimeScale">为 true 时使用非缩放时间。任一有效参与轨暂停时，两轨的过渡进度都会冻结。</param>
        /// <param name="curve">默认按等功率曲线调整两轨增益，也可显式选择线性变化。</param>
        /// <exception cref="ArgumentOutOfRangeException">时长为负数或非有限值，或曲线取值未定义。</exception>
        public MusicTransition(float duration, bool ignoreTimeScale = true,
            AudioCrossfadeCurve curve = AudioCrossfadeCurve.EqualPower)
        {
            if (!AudioSoundOptions.IsFinite(duration) || duration < 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(duration));
            }
            if ((uint)curve > (uint)AudioCrossfadeCurve.EqualPower)
            {
                throw new ArgumentOutOfRangeException(nameof(curve));
            }

            Duration = duration;
            _useScaledTime = !ignoreTimeScale;
            _isLinear = curve == AudioCrossfadeCurve.Linear;
        }
    }
}
