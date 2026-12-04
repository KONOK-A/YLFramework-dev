using UnityEditor;
using UnityEngine;
using UnityEngine.Audio;
using YLFramework.Audio;

namespace YLFramework.Editor.Audio
{
    /// <summary>编辑 Mixer 控制组件的显式路由、参数和 Snapshot 配置，不直接应用共享 Mixer 状态。</summary>
    [CustomEditor(typeof(AudioMixerController)), CanEditMultipleObjects]
    public sealed class AudioMixerControllerEditor : UnityEditor.Editor
    {
        /// <summary>绘制并提交序列化配置以支持 Undo 和 Prefab Override，然后显示各组件的配置告警。</summary>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            AudioInspectorUtility.Script(serializedObject);
            AudioInspectorUtility.Field(serializedObject, "config", "混音器配置");
            EditorGUILayout.LabelField("路由应用", EditorStyles.boldLabel);
            AudioInspectorUtility.Field(serializedObject, "applyOnAwake", "在 Awake 时应用路由");
            EditorGUILayout.HelpBox("Awake 只负责应用路由。仅控制参数时请关闭自动应用。空输出组会改为直接输出。停用此组件时会保留当前共享路由。", MessageType.Info);
            EditorGUILayout.LabelField("手动控制参数", EditorStyles.boldLabel);
            AudioInspectorUtility.Field(serializedObject, "parameterName", "参数名称");
            EditorGUILayout.HelpBox("请在混音器中手动暴露对应的参数。在 Start 或之后调用 SetParameter 或 SetVolume。音频设置音量与混音器音量相乘。参数由调用方显式写入。", MessageType.Info);
            EditorGUILayout.LabelField("手动切换快照", EditorStyles.boldLabel);
            AudioInspectorUtility.Field(serializedObject, "snapshot", "快照");
            AudioInspectorUtility.Field(serializedObject, "transitionDuration", "过渡时长（秒）");
            AudioInspectorUtility.Field(serializedObject, "snapshots", "快照数组");
            AudioInspectorUtility.Field(serializedObject, "weights", "权重数组");
            EditorGUILayout.HelpBox("单个快照使用 TransitionToSnapshot，混合数组使用 TransitionToSnapshots。过渡由调用方显式触发。两个数组长度须一致，权重须为有限的非负数且总和大于 0。", MessageType.Info);
            serializedObject.ApplyModifiedProperties();
            foreach (var selected in targets)
            {
                using (var serialized = new SerializedObject(selected))
                {
                    DrawWarnings(serialized);
                }
            }
        }

        /// <summary>检查配置引用、快照归属、过渡时长和权重，不试写 Mixer 参数或执行过渡。</summary>
        /// <param name="serialized">单个 AudioMixerController 的序列化视图。</param>
        private static void DrawWarnings(SerializedObject serialized)
        {
            var config = serialized.FindProperty("config").objectReferenceValue as AudioMixerConfig;
            if (!config)
            {
                AudioInspectorUtility.Message(serialized, "缺少混音器配置，Awake 会跳过自动应用。显式调用 Apply 或控制参数、快照时仍会报错。基础音频播放无需混音器。", MessageType.Warning);
                return;
            }
            AudioInspectorUtility.Validate(serialized, config.Validate);
            if (serialized.FindProperty("applyOnAwake").boolValue && !config.MusicGroup && !config.VoiceGroup && !config.SoundGroup)
            {
                AudioInspectorUtility.Message(serialized, "自动应用会将所有分类路由清为直接输出。仅控制参数时请关闭自动应用。", MessageType.Warning);
            }

            var mixer = config.Mixer;
            var parameter = serialized.FindProperty("parameterName").stringValue;
            if (!string.IsNullOrEmpty(parameter) && !mixer)
            {
                AudioInspectorUtility.Message(serialized, "控制参数需要在配置中指定有效的混音器。", MessageType.Error);
            }

            var duration = serialized.FindProperty("transitionDuration").floatValue;
            if (!AudioSoundOptions.IsFinite(duration) || duration < 0f)
            {
                AudioInspectorUtility.Message(serialized, "快照过渡时长须为有限的非负数。", MessageType.Error);
            }

            var snapshot = serialized.FindProperty("snapshot").objectReferenceValue as AudioMixerSnapshot;
            if (snapshot && snapshot.audioMixer != mixer)
            {
                AudioInspectorUtility.Message(serialized, "快照须属于配置指定的混音器。", MessageType.Error);
            }

            var snapshots = serialized.FindProperty("snapshots");
            var weights = serialized.FindProperty("weights");
            if (snapshots.arraySize == 0 && weights.arraySize == 0)
            {
                return;
            }

            if (snapshots.arraySize != weights.arraySize)
            {
                AudioInspectorUtility.Message(serialized, "快照数组和权重数组的长度须一致。", MessageType.Error);
            }

            for (var i = 0; i < snapshots.arraySize; i++)
            {
                var entry = snapshots.GetArrayElementAtIndex(i).objectReferenceValue as AudioMixerSnapshot;
                if (!entry || entry.audioMixer != mixer)
                {
                    AudioInspectorUtility.Message(serialized, $"索引为 {i} 的快照须有效且属于配置指定的混音器。", MessageType.Error);
                }
            }
            double total = 0d;
            for (var i = 0; i < weights.arraySize; i++)
            {
                var weight = weights.GetArrayElementAtIndex(i).floatValue;
                if (!AudioSoundOptions.IsFinite(weight) || weight < 0f)
                {
                    AudioInspectorUtility.Message(serialized, $"索引为 {i} 的权重须为有限的非负数。", MessageType.Error);
                }
                else
                {
                    total += weight;
                }
            }
            if (total <= 0d)
            {
                AudioInspectorUtility.Message(serialized, "快照权重总和须大于 0。", MessageType.Error);
            }
        }
    }
}
