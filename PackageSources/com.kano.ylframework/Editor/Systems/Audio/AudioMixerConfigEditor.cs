using UnityEditor;
using YLFramework.Audio;

namespace YLFramework.Editor.Audio
{
    /// <summary>编辑分类 Mixer 路由资产；保存配置与应用全局路由是不同操作。</summary>
    [CustomEditor(typeof(AudioMixerConfig)), CanEditMultipleObjects]
    public sealed class AudioMixerConfigEditor : UnityEditor.Editor
    {
        private const string OutputGroupHint = "留空使用 Direct。修改资产后需显式应用。";
        private bool _isMixerOpen = true;
        private bool _isOutputsOpen = true;

        /// <summary>以支持 Undo 的序列化方式提交 Mixer 与组引用，逐资产校验但不应用路由。</summary>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            AudioInspectorUtility.Script(serializedObject);
            if (AudioInspectorUtility.Section("Mixer", ref _isMixerOpen))
            {
                AudioInspectorUtility.Field(serializedObject, "mixer", "AudioMixer");
            }

            if (AudioInspectorUtility.Section("分类输出组", ref _isOutputsOpen))
            {
                AudioInspectorUtility.Field(serializedObject, "musicGroup", "音乐输出组", OutputGroupHint);
                AudioInspectorUtility.Field(serializedObject, "voiceGroup", "语音输出组", OutputGroupHint);
                AudioInspectorUtility.Field(serializedObject, "soundGroup", "音效输出组", OutputGroupHint);
            }

            serializedObject.ApplyModifiedProperties();
            var diagnostics = new AudioInspectorUtility.Diagnostics();
            foreach (var selected in targets)
            {
                var config = (AudioMixerConfig)selected;
                if (diagnostics.Validate(config, config.Validate) &&
                    !config.MusicGroup && !config.VoiceGroup && !config.SoundGroup)
                {
                    diagnostics.Add(config, "输出组均为空。应用后所有分类将切到 Direct。", MessageType.Warning);
                }
            }
        }
    }
}
