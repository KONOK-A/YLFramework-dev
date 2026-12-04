using System;
using UnityEngine;
using UnityEngine.Audio;

namespace YLFramework.Audio
{
    /// <summary>可选的分类路由配置；须显式应用，编辑资产本身不会更新正在使用的路由。</summary>
    [CreateAssetMenu(fileName = "AudioMixerConfig", menuName = "YLFramework/音频/混音器配置", order = 19)]
    public sealed class AudioMixerConfig : ScriptableObject
    {
        [Tooltip("指定任一输出组后须填写混音器。暴露参数由调用方手动绑定。")]
        [SerializeField] private AudioMixer mixer;
        [Tooltip("留空时直接输出。所选输出组须属于本配置的混音器。")]
        [SerializeField] private AudioMixerGroup musicGroup;
        [Tooltip("留空时直接输出。所选输出组须属于本配置的混音器。")]
        [SerializeField] private AudioMixerGroup voiceGroup;
        [Tooltip("留空时直接输出。所选输出组须属于本配置的混音器。")]
        [SerializeField] private AudioMixerGroup soundGroup;

        /// <summary>原生 Mixer；所有分类输出组都为空时可不配置。</summary>
        public AudioMixer Mixer => mixer;
        /// <summary>Music 的默认输出组；null 表示直接输出。</summary>
        public AudioMixerGroup MusicGroup => musicGroup;
        /// <summary>Voice 的默认输出组；null 表示直接输出。</summary>
        public AudioMixerGroup VoiceGroup => voiceGroup;
        /// <summary>Sound 的默认输出组；null 表示直接输出。</summary>
        public AudioMixerGroup SoundGroup => soundGroup;

        /// <summary>在应用任何分类路由前校验 Mixer 和全部组的存活及归属。</summary>
        internal void Validate()
        {
            if (AudioOutputRoute.HasReference(mixer) && !mixer)
            {
                throw new ArgumentException("配置的混音器已被销毁。", nameof(mixer));
            }

            ValidateGroup(musicGroup, nameof(musicGroup));
            ValidateGroup(voiceGroup, nameof(voiceGroup));
            ValidateGroup(soundGroup, nameof(soundGroup));
        }

        /// <summary>允许空组直接输出，但已填写的组必须存活且属于配置中的 Mixer。</summary>
        private void ValidateGroup(AudioMixerGroup group, string parameterName)
        {
            if (!AudioOutputRoute.HasReference(group))
            {
                return;
            }

            if (!group)
            {
                throw new ArgumentException("配置的输出组已被销毁。", parameterName);
            }

            if (!mixer)
            {
                throw new ArgumentException("指定输出组时须同时配置混音器。", parameterName);
            }

            if (group.audioMixer != mixer)
            {
                throw new ArgumentException("输出组须属于配置指定的混音器。", parameterName);
            }
        }
    }
}
