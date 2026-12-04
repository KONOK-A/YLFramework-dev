using System;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using YLFramework.Audio;

namespace YLFramework.Editor.Audio
{
    /// <summary>编辑 AudioEmitter 的素材候选和播放配置，保留隐藏字段并显示逐对象诊断。</summary>
    [CustomEditor(typeof(AudioEmitter)), CanEditMultipleObjects]
    public sealed class AudioEmitterEditor : UnityEditor.Editor
    {
        private static readonly GUIContent[] _rolloffLabels =
        {
            new GUIContent("对数"),
            new GUIContent("线性"),
            new GUIContent("自定义")
        };
        private static readonly int[] _rolloffModes =
        {
            (int)AudioRolloffMode.Logarithmic,
            (int)AudioRolloffMode.Linear,
            (int)AudioRolloffMode.Custom
        };
        private bool _showAdvanced;
        private ReorderableList _weightedClips;

        /// <summary>配置加权列表的绘制和增删回调，多选时禁用拖动以保护不同长度的列表。</summary>
        private void OnEnable()
        {
            _weightedClips = new ReorderableList(serializedObject, serializedObject.FindProperty("weightedClips"), targets.Length == 1, true, true, true);
            _weightedClips.drawHeaderCallback = rect => EditorGUI.LabelField(rect, "加权音频片段");
            _weightedClips.elementHeight = EditorGUIUtility.singleLineHeight + 4f;
            _weightedClips.drawElementCallback = (rect, index, active, focused) =>
            {
                var entry = _weightedClips.serializedProperty.GetArrayElementAtIndex(index);
                rect.y += 2f;
                rect.height = EditorGUIUtility.singleLineHeight;
                var clipRect = new Rect(rect.x, rect.y, rect.width * .65f, rect.height);
                var weightRect = new Rect(clipRect.xMax + 4f, rect.y, rect.width - clipRect.width - 4f, rect.height);
                EditorGUI.PropertyField(clipRect, entry.FindPropertyRelative("clip"), GUIContent.none);
                EditorGUI.PropertyField(weightRect, entry.FindPropertyRelative("weight"), GUIContent.none);
            };
            _weightedClips.onAddCallback = list => AudioInspectorUtility.AddWeightedClip(serializedObject);
            _weightedClips.onRemoveCallback = list =>
            {
                var index = list.index;
                AudioInspectorUtility.RemoveWeightedClip(serializedObject, index);
                list.index = list.count == 0 ? -1 : Mathf.Clamp(index - 1, 0, list.count - 1);
            };
        }

        /// <summary>绘制基础与高级配置，通过序列化提交保留 Undo 和 Prefab Override，再只读检查各对象。</summary>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            AudioInspectorUtility.Script(serializedObject);
            AudioInspectorUtility.Field(serializedObject, "useWeightedRandom", "启用加权抽选");
            var weighted = serializedObject.FindProperty("useWeightedRandom");
            if (AudioInspectorUtility.ShowWhen(weighted))
            {
                _weightedClips.DoLayoutList();
                EditorGUILayout.HelpBox("新增条目的初始权重为 1。权重为 0 的条目不参与抽选。切换抽选方式会保留两份列表。", MessageType.Info);
                if (targets.Length > 1)
                {
                    EditorGUILayout.HelpBox("多选时可编辑、添加和移除条目。请单独选择一个对象进行排序，以保留各列表的长度。", MessageType.Info);
                }
            }
            if (weighted.hasMultipleDifferentValues || !weighted.boolValue)
            {
                AudioInspectorUtility.Field(serializedObject, "clips", "音频片段列表");
            }

            AudioInspectorUtility.Field(serializedObject, "volume", "音量倍率");
            AudioInspectorUtility.Field(serializedObject, "loop", "循环播放");
            AudioInspectorUtility.Field(serializedObject, "playOnAwake", "首次 Start 时播放");
            AudioInspectorUtility.Field(serializedObject, "positionMode", "位置模式");
            var mode = serializedObject.FindProperty("positionMode");
            if (AudioInspectorUtility.ShowWhen(mode, (int)AudioEmitter.PositionMode.FollowTransform))
            {
                AudioInspectorUtility.Field(serializedObject, "followTarget", "跟随目标");
            }

            var configured = false;
            foreach (var selected in targets)
            {
                using (var serialized = new SerializedObject(selected))
                {
                    var options = AudioInspectorUtility.Options(serialized);
                    configured |= AudioInspectorUtility.HasRouteOrFade(serialized) || options.Pitch != 1f || options.Priority != 0 ||
                        !serialized.FindProperty("useGlobalPlaySoundMode").boolValue || options.MinDistance != 1f || options.MaxDistance != 50f ||
                        options.RolloffMode != AudioRolloffMode.Linear || serialized.FindProperty("onStarted").FindPropertyRelative("m_PersistentCalls.m_Calls").arraySize > 0;
                }
            }
            _showAdvanced = EditorGUILayout.Foldout(_showAdvanced, configured ? "高级设置（已配置）" : "高级设置", true);
            if (configured && !_showAdvanced)
            {
                EditorGUILayout.HelpBox("已设置高级选项或事件。展开可查看，收起时保留现有配置。", MessageType.Info);
            }

            if (_showAdvanced)
            {
                AudioInspectorUtility.Field(serializedObject, "pitch", "音高");
                AudioInspectorUtility.Field(serializedObject, "priority", "接纳优先级（0 为普通）");
                AudioInspectorUtility.Field(serializedObject, "useGlobalPlaySoundMode", "使用全局音效去重策略");
                var inherit = serializedObject.FindProperty("useGlobalPlaySoundMode");
                if (inherit.hasMultipleDifferentValues || !inherit.boolValue)
                {
                    AudioInspectorUtility.Field(serializedObject, "playSoundMode", "音效去重策略");
                }

                if (mode.hasMultipleDifferentValues || mode.intValue != (int)AudioEmitter.PositionMode.TwoDimensional)
                {
                    EditorGUILayout.LabelField("空间距离（世界单位）", EditorStyles.boldLabel);
                    AudioInspectorUtility.Field(serializedObject, "minDistance", "最小距离");
                    AudioInspectorUtility.Field(serializedObject, "maxDistance", "最大距离");
                    EditorGUILayout.IntPopup(serializedObject.FindProperty("rolloffMode"), _rolloffLabels, _rolloffModes,
                        new GUIContent("衰减模式"));
                }
                AudioInspectorUtility.Route(serializedObject);
                AudioInspectorUtility.Fade(serializedObject);
                AudioInspectorUtility.Field(serializedObject, "onStarted", "开始播放时");
            }
            serializedObject.ApplyModifiedProperties();
            foreach (var selected in targets)
            {
                using (var serialized = new SerializedObject(selected))
                {
                    DrawWarnings(serialized);
                }
            }
        }

        /// <summary>检查音效配置、可选 Clip 和空间目标，不随机选曲、播放或自动修复字段。</summary>
        /// <param name="serialized">单个 AudioEmitter 的序列化视图。</param>
        private static void DrawWarnings(SerializedObject serialized)
        {
            AudioInspectorUtility.RouteWarnings(serialized);
            var mode = (AudioEmitter.PositionMode)serialized.FindProperty("positionMode").intValue;
            var options = AudioInspectorUtility.Options(serialized);
            AudioInspectorUtility.Validate(serialized, () =>
            {
                if ((uint)mode > (uint)AudioEmitter.PositionMode.FollowTransform)
                {
                    throw new ArgumentOutOfRangeException("positionMode", "请选择有效的位置模式。");
                }

                options.Validate(mode != AudioEmitter.PositionMode.TwoDimensional);
            });
            var weighted = serialized.FindProperty("useWeightedRandom").boolValue;
            var list = serialized.FindProperty(weighted ? "weightedClips" : "clips");
            var candidate = false;
            for (var i = 0; i < list.arraySize; i++)
            {
                var entry = list.GetArrayElementAtIndex(i);
                var clip = (weighted ? entry.FindPropertyRelative("clip") : entry).objectReferenceValue as AudioClip;
                var weight = weighted ? entry.FindPropertyRelative("weight").floatValue : 1f;
                if (!AudioSoundOptions.IsFinite(weight) || weight < 0f)
                {
                    AudioInspectorUtility.Message(serialized, $"索引为 {i} 的权重须为有限的非负数。", MessageType.Error);
                }

                if (!clip || weight <= 0f || !AudioSoundOptions.IsFinite(weight))
                {
                    continue;
                }

                candidate = true;
                AudioInspectorUtility.Validate(serialized, () => options.ValidateClip(clip));
            }
            if (!candidate)
            {
                AudioInspectorUtility.Message(serialized, "没有权重大于 0 的有效音频片段。调用 Play 会保留现有播放。", MessageType.Warning);
            }

            var emitter = (AudioEmitter)serialized.targetObject;
            var target = serialized.FindProperty("followTarget").objectReferenceValue as Transform;
            if (!AudioOutputRoute.HasReference(target))
            {
                target = emitter.transform;
            }

            if (mode == AudioEmitter.PositionMode.FollowTransform && (!target || !target.gameObject.activeInHierarchy))
            {
                AudioInspectorUtility.Message(serialized, "跟随目标须有效且处于激活状态。调用 Play 会保留现有播放。", MessageType.Warning);
            }
            else if (mode != AudioEmitter.PositionMode.TwoDimensional &&
                !AudioInspectorUtility.FinitePosition(mode == AudioEmitter.PositionMode.FollowTransform ? target.position : emitter.transform.position))
            {
                AudioInspectorUtility.Message(serialized, "空间播放要求世界坐标为有限值。", MessageType.Error);
            }
        }
    }
}
