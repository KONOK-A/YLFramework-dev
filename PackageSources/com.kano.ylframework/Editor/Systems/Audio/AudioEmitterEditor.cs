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
        private bool _isMaterialOpen = true;
        private bool _isPlaybackOpen = true;
        private bool _isSpatialOpen;
        private bool _isPolicyOpen;
        private bool _isRouteOpen;
        private bool _isFadeOpen;
        private bool _isEventsOpen;
        private ReorderableList _weightedClips;

        /// <summary>配置加权列表的绘制和增删回调，多选时禁用拖动以保护不同长度的列表。</summary>
        private void OnEnable()
        {
            _weightedClips = new ReorderableList(serializedObject, serializedObject.FindProperty("weightedClips"),
                draggable: targets.Length == 1, displayHeader: true, displayAddButton: true, displayRemoveButton: true);
            _weightedClips.drawHeaderCallback = rect => DrawWeightedColumns(rect);
            _weightedClips.elementHeight = EditorGUIUtility.singleLineHeight + 4f;
            _weightedClips.drawElementCallback = (rect, index, active, focused) =>
            {
                var entry = _weightedClips.serializedProperty.GetArrayElementAtIndex(index);
                rect.y += 2f;
                rect.height = EditorGUIUtility.singleLineHeight;
                var weightRect = WeightColumn(rect);
                rect.xMax = weightRect.x - 4f;
                EditorGUI.PropertyField(rect, entry.FindPropertyRelative("clip"), GUIContent.none);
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

        private void DrawWeightedColumns(Rect rect)
        {
            // 原生列表给行内容两侧各留 1 pt 边框，拖柄占用的宽度已包含左内边距。
            const float RowBorder = 1f;
            rect.xMin += RowBorder;
            rect.xMax -= RowBorder;
            if (_weightedClips.draggable)
            {
                rect.xMin += ReorderableList.Defaults.dragHandleWidth - ReorderableList.Defaults.padding;
            }
            var weight = WeightColumn(rect);
            rect.xMax = weight.x - 4f;
            var clipLabel = new GUIContent("AudioClip",
                targets.Length > 1 ? "多选时可增删条目，单选时可拖动排序。" : null);
            EditorGUI.LabelField(rect, clipLabel);
            EditorGUI.LabelField(weight, new GUIContent("权重", "新条目默认权重为 1。权重为 0 时跳过该条目。"));
        }

        private static Rect WeightColumn(Rect rect)
        {
            float width = Mathf.Min(64f, rect.width * .3f);
            return new Rect(rect.xMax - width, rect.y, width, rect.height);
        }

        /// <summary>绘制基础与高级配置，通过序列化提交保留 Undo 和 Prefab Override，再只读检查各对象。</summary>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            AudioInspectorUtility.Script(serializedObject);
            if (AudioInspectorUtility.Section("素材", ref _isMaterialOpen))
            {
                var weighted = serializedObject.FindProperty("useWeightedRandom");
                AudioInspectorUtility.Field(weighted, "加权抽选", tooltip: "切换时保留普通列表和加权列表。");
                if (AudioInspectorUtility.ShowWhen(weighted))
                {
                    _weightedClips.DoLayoutList();
                }

                if (weighted.hasMultipleDifferentValues || !weighted.boolValue)
                {
                    AudioInspectorUtility.Field(serializedObject, "clips", "AudioClip 列表");
                }
            }

            // 素材折叠时仍可见，不必展开其它配置才能找到无法播放的原因。
            var diagnostics = new AudioInspectorUtility.Diagnostics();
            foreach (var selected in targets)
            {
                using var serialized = new SerializedObject(selected);
                DrawWarnings(serialized, diagnostics);
            }

            if (AudioInspectorUtility.Section("播放", ref _isPlaybackOpen))
            {
                AudioInspectorUtility.Field(serializedObject, "volume", "音量倍率");
                AudioInspectorUtility.Field(serializedObject, "loop", "循环播放");
                AudioInspectorUtility.Field(serializedObject, "playOnAwake", "首次 Start 播放");
            }

            if (AudioInspectorUtility.Section("空间", ref _isSpatialOpen))
            {
                var mode = serializedObject.FindProperty("positionMode");
                AudioInspectorUtility.Field(mode, "位置模式",
                    "2D 播放的音量与世界距离无关。固定位置取每次 Play 时的组件世界坐标。跟随目标会持续更新 3D 位置。");
                if (AudioInspectorUtility.ShowWhen(mode, (int)AudioEmitter.PositionMode.FollowTransform))
                {
                    AudioInspectorUtility.Field(serializedObject, "followTarget", "跟随目标");
                }

                if (mode.hasMultipleDifferentValues || mode.intValue != (int)AudioEmitter.PositionMode.TwoDimensional)
                {
                    AudioInspectorUtility.Field(serializedObject, "minDistance", "最小距离",
                        "听者超过此距离时开始衰减。以世界单位计，范围为 0 到最大距离。");
                    AudioInspectorUtility.Field(serializedObject, "maxDistance", "最大距离",
                        "以世界单位计，须大于 0 且不小于最小距离。Linear 在此距离降到静音。Logarithmic 忽略此值，音量仍随距离衰减。");
                    AudioInspectorUtility.TechnicalEnum<AudioRolloffMode>(serializedObject.FindProperty("rolloffMode"),
                        "衰减模式", "Linear 随距离线性衰减。Logarithmic 近处衰减较快，远处变化较缓。");
                }
            }

            if (AudioInspectorUtility.Section("音效策略", ref _isPolicyOpen))
            {
                AudioInspectorUtility.Field(serializedObject, "pitch", "Pitch", "范围为 (0, 3]。");
                AudioInspectorUtility.Field(serializedObject, "priority", "接纳优先级");
                var inherit = serializedObject.FindProperty("useGlobalPlaySoundMode");
                AudioInspectorUtility.Field(inherit, "继承全局去重");
                if (inherit.hasMultipleDifferentValues || !inherit.boolValue)
                {
                    AudioInspectorUtility.TechnicalEnum<AudioKit.PlaySoundModes>(
                        serializedObject.FindProperty("playSoundMode"), "去重策略",
                        "EveryOne 不去重。另两项分别使用全局或逐 Clip 的帧窗口。");
                }
            }

            if (AudioInspectorUtility.Section("输出路由", ref _isRouteOpen))
            {
                AudioInspectorUtility.Route(serializedObject.FindProperty("outputRoute"));
            }

            if (AudioInspectorUtility.Section("自动淡入淡出", ref _isFadeOpen))
            {
                AudioInspectorUtility.FadeFields(serializedObject.FindProperty("autoFade"));
            }

            if (AudioInspectorUtility.Section("事件", ref _isEventsOpen))
            {
                AudioInspectorUtility.Field(serializedObject, "onStarted", "开始播放时");
            }

            serializedObject.ApplyModifiedProperties();
        }

        /// <summary>检查音效配置、可选 Clip 和空间目标，不随机选曲、播放或自动修复字段。</summary>
        private static void DrawWarnings(SerializedObject serialized, AudioInspectorUtility.Diagnostics diagnostics)
        {
            var emitter = (AudioEmitter)serialized.targetObject;
            if (AudioInspectorUtility.HasMissingOutputGroup(serialized.FindProperty("outputRoute")))
            {
                diagnostics.Add(emitter, "输出组引用已丢失。请在「输出路由」中重新指定或清除。", MessageType.Error);
            }

            var mode = (AudioEmitter.PositionMode)serialized.FindProperty("positionMode").intValue;
            var options = AudioInspectorUtility.Options(serialized);
            diagnostics.Validate(emitter, () =>
            {
                if ((uint)mode > (uint)AudioEmitter.PositionMode.FollowTransform)
                {
                    throw new ArgumentOutOfRangeException("positionMode", "请选择有效的位置模式。");
                }

                options.Validate(mode != AudioEmitter.PositionMode.TwoDimensional);
            });
            var weighted = serialized.FindProperty("useWeightedRandom").boolValue;
            var list = serialized.FindProperty(weighted ? "weightedClips" : "clips");
            var hasCandidate = false;
            for (var i = 0; i < list.arraySize; i++)
            {
                var entry = list.GetArrayElementAtIndex(i);
                var clip = (weighted ? entry.FindPropertyRelative("clip") : entry).objectReferenceValue as AudioClip;
                var weight = weighted ? entry.FindPropertyRelative("weight").floatValue : 1f;
                if (!AudioSoundOptions.IsFinite(weight) || weight < 0f)
                {
                    diagnostics.Add(emitter, $"索引 {i} 的权重须为有限的非负数。", MessageType.Error);
                }

                if (!clip || weight <= 0f || !AudioSoundOptions.IsFinite(weight))
                {
                    continue;
                }

                hasCandidate = true;
                diagnostics.Validate(emitter, () => options.ValidateClip(clip));
            }
            if (!hasCandidate)
            {
                string message = weighted ? "没有正权重的有效 AudioClip。" : "请添加有效的 AudioClip。";
                diagnostics.Add(emitter, message + "调用 Play 会保留现有播放。", MessageType.Warning);
            }

            var target = serialized.FindProperty("followTarget").objectReferenceValue as Transform;
            if (!AudioOutputRoute.HasReference(target))
            {
                target = emitter.transform;
            }

            if (mode == AudioEmitter.PositionMode.FollowTransform && (!target || !target.gameObject.activeInHierarchy))
            {
                diagnostics.Add(emitter, "跟随目标须有效且已激活。调用 Play 会保留现有播放。", MessageType.Warning);
            }
            else if (mode != AudioEmitter.PositionMode.TwoDimensional &&
                !AudioInspectorUtility.FinitePosition(mode == AudioEmitter.PositionMode.FollowTransform ? target.position : emitter.transform.position))
            {
                diagnostics.Add(emitter, "空间播放要求世界坐标为有限值。", MessageType.Error);
            }
        }
    }
}
