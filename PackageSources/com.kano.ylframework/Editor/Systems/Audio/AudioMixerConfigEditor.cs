using UnityEditor;
using UnityEngine;
using YLFramework.Audio;

namespace YLFramework.Editor.Audio
{
    /// <summary>编辑分类 Mixer 路由资产；保存配置与应用全局路由是不同操作。</summary>
    [CustomEditor(typeof(AudioMixerConfig)), CanEditMultipleObjects]
    public sealed class AudioMixerConfigEditor : UnityEditor.Editor
    {
        /// <summary>以支持 Undo 的序列化方式提交 Mixer 与组引用，逐资产校验但不应用路由。</summary>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            AudioInspectorUtility.Script(serializedObject);
            AudioInspectorUtility.Field(serializedObject, "mixer", "混音器");
            EditorGUILayout.LabelField("分类路由", EditorStyles.boldLabel);
            AudioInspectorUtility.Field(serializedObject, "musicGroup", "音乐输出组");
            AudioInspectorUtility.Field(serializedObject, "voiceGroup", "语音输出组");
            AudioInspectorUtility.Field(serializedObject, "soundGroup", "音效输出组");
            EditorGUILayout.HelpBox("混音器路由为可选配置。输出组留空时使用直接输出。应用此资产会替换全部三个分类路由。编辑资产后需显式应用。", MessageType.Info);
            serializedObject.ApplyModifiedProperties();
            foreach (var selected in targets)
            {
                using (var serialized = new SerializedObject(selected))
                {
                    var config = (AudioMixerConfig)selected;
                    AudioInspectorUtility.Validate(serialized, config.Validate);
                    if (!config.MusicGroup && !config.VoiceGroup && !config.SoundGroup)
                    {
                        AudioInspectorUtility.Message(serialized, "所有输出组均为空。应用后全部分类会改为直接输出。", MessageType.Warning);
                    }
                }
            }
        }
    }
}
