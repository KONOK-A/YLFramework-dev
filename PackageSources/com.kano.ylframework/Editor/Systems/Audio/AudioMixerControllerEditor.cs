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
        private bool _isRouteOpen = true;
        private bool _isParameterOpen;
        private bool _isSnapshotOpen;

        /// <summary>绘制并提交序列化配置以支持 Undo 和 Prefab Override，然后显示各组件的配置告警。</summary>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            AudioInspectorUtility.Script(serializedObject);
            if (AudioInspectorUtility.Section("路由", ref _isRouteOpen))
            {
                AudioInspectorUtility.Field(serializedObject, "config", "Mixer 配置");
                AudioInspectorUtility.Field(serializedObject, "applyOnAwake", "Awake 应用路由",
                    "仅自动应用分类路由。只控制参数或 Snapshot 时可关闭。");
            }

            if (AudioInspectorUtility.Section("暴露参数", ref _isParameterOpen))
            {
                AudioInspectorUtility.Field(serializedObject, "parameterName", "参数名称",
                    "填写 Mixer 中已暴露的参数名。在 Start 或之后调用 SetParameter 或 SetVolume。");
            }

            if (AudioInspectorUtility.Section("Snapshot", ref _isSnapshotOpen))
            {
                AudioInspectorUtility.Field(serializedObject, "transitionDuration", "过渡时长（秒）",
                    "单个和混合 Snapshot 共用时长。0 表示立即切换。");
                AudioInspectorUtility.Field(serializedObject, "snapshot", "单个 Snapshot");
                EditorGUILayout.Space(3f);
                EditorGUILayout.LabelField("混合 Snapshot", EditorStyles.boldLabel);
                AudioInspectorUtility.Field(serializedObject, "snapshots", "Snapshot 列表");
                AudioInspectorUtility.Field(serializedObject, "weights", "权重",
                    "与 Snapshot 一一对应，使用有限非负数，且总和大于 0。");
            }

            serializedObject.ApplyModifiedProperties();
            var diagnostics = new AudioInspectorUtility.Diagnostics();
            foreach (var selected in targets)
            {
                using var serialized = new SerializedObject(selected);
                DrawWarnings(serialized, diagnostics);
            }
        }

        /// <summary>检查配置引用、快照归属、过渡时长和权重，不试写 Mixer 参数或执行过渡。</summary>
        private static void DrawWarnings(SerializedObject serialized, AudioInspectorUtility.Diagnostics diagnostics)
        {
            var controller = serialized.targetObject;
            var config = serialized.FindProperty("config").objectReferenceValue as AudioMixerConfig;
            if (!config)
            {
                diagnostics.Add(controller, "请指定 Mixer 配置。缺少配置时 Awake 会跳过应用。", MessageType.Warning);
                return;
            }

            bool isConfigValid = diagnostics.Validate(controller, config.Validate);
            if (isConfigValid && serialized.FindProperty("applyOnAwake").boolValue &&
                !config.MusicGroup && !config.VoiceGroup && !config.SoundGroup)
            {
                diagnostics.Add(controller, "Awake 将把所有分类路由切到 Direct。仅控制参数时请关闭自动应用。",
                    MessageType.Warning);
            }

            var mixer = config.Mixer;
            var parameter = serialized.FindProperty("parameterName").stringValue;
            if (!string.IsNullOrEmpty(parameter) && !mixer)
            {
                diagnostics.Add(controller, "请在配置中指定有效的 Mixer，再控制参数。", MessageType.Error);
            }

            var duration = serialized.FindProperty("transitionDuration").floatValue;
            if (!AudioSoundOptions.IsFinite(duration) || duration < 0f)
            {
                diagnostics.Add(controller, "Snapshot 过渡时长须为有限的非负数。", MessageType.Error);
            }

            var snapshot = serialized.FindProperty("snapshot").objectReferenceValue as AudioMixerSnapshot;
            if (snapshot && snapshot.audioMixer != mixer)
            {
                diagnostics.Add(controller, "Snapshot 须属于配置中的 Mixer。", MessageType.Error);
            }

            var snapshots = serialized.FindProperty("snapshots");
            var weights = serialized.FindProperty("weights");
            if (snapshots.arraySize == 0 && weights.arraySize == 0)
            {
                return;
            }

            if (snapshots.arraySize != weights.arraySize)
            {
                diagnostics.Add(controller, "Snapshot 和权重列表的长度须一致。", MessageType.Error);
            }

            for (var i = 0; i < snapshots.arraySize; i++)
            {
                var entry = snapshots.GetArrayElementAtIndex(i).objectReferenceValue as AudioMixerSnapshot;
                if (!entry || entry.audioMixer != mixer)
                {
                    diagnostics.Add(controller, $"索引 {i} 的 Snapshot 须有效且属于配置中的 Mixer。", MessageType.Error);
                }
            }
            double total = 0d;
            for (var i = 0; i < weights.arraySize; i++)
            {
                var weight = weights.GetArrayElementAtIndex(i).floatValue;
                if (!AudioSoundOptions.IsFinite(weight) || weight < 0f)
                {
                    diagnostics.Add(controller, $"索引 {i} 的权重须为有限的非负数。", MessageType.Error);
                }
                else
                {
                    total += weight;
                }
            }
            if (total <= 0d)
            {
                diagnostics.Add(controller, "Snapshot 权重总和须大于 0。", MessageType.Error);
            }
        }
    }
}
