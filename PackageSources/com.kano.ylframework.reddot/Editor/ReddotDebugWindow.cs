using System;
using UnityEditor;
using UnityEngine;

namespace YLFramework.RedDots.Editor
{
    /// <summary>按需采集红点树的只读快照。</summary>
    public sealed class ReddotDebugWindow : EditorWindow
    {
        private const double SampleInterval = 0.25;
        [SerializeField] private bool autoSample;
        private string _filter = string.Empty;
        private Vector2 _scroll;
        private double _nextSample;
        private double _sampleTime;
        private ReddotDiagnosticSnapshot _snapshot;

        [MenuItem("YLFramework/诊断/红点诊断", false, 61)]
        private static void Open() => GetWindow<ReddotDebugWindow>();

        private void OnEnable()
        {
            titleContent = new GUIContent("YL 红点诊断");
            EditorApplication.update -= OnEditorUpdate;
            EditorApplication.update += OnEditorUpdate;
            _nextSample = 0;
        }

        private void OnDisable() => EditorApplication.update -= OnEditorUpdate;
        private void OnDestroy() => EditorApplication.update -= OnEditorUpdate;

        private void OnEditorUpdate()
        {
            if ((!autoSample && focusedWindow != this) || EditorApplication.isCompiling || EditorApplication.isUpdating ||
                EditorApplication.timeSinceStartup < _nextSample)
            {
                return;
            }
            Sample();
        }

        private void Sample()
        {
            _snapshot = ReddotManager.CaptureDiagnostics();
            _sampleTime = EditorApplication.timeSinceStartup;
            _nextSample = _sampleTime + SampleInterval;
            Repaint();
        }

        private void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                autoSample = GUILayout.Toggle(autoSample, "失焦时继续采样", EditorStyles.toolbarButton);
                using (new EditorGUI.DisabledScope(EditorApplication.isCompiling || EditorApplication.isUpdating))
                {
                    if (GUILayout.Button("采样一次", EditorStyles.toolbarButton))
                    {
                        Sample();
                    }
                }
                GUILayout.Label("筛选路径", EditorStyles.miniLabel);
                _filter = GUILayout.TextField(_filter, EditorStyles.toolbarSearchField, GUILayout.MinWidth(60));
            }
            EditorGUILayout.HelpBox("窗口聚焦时每秒最多采样 4 次。采样只读取现有红点树。", MessageType.Info);
            if (_snapshot == null)
            {
                EditorGUILayout.LabelField("点击窗口或选择“采样一次”查看快照。");
                return;
            }
            using var scroll = new EditorGUILayout.ScrollViewScope(_scroll);
            _scroll = scroll.scrollPosition;
            GUILayout.Label($"代次 {_snapshot.Generation}　快照序号 {_snapshot.CaptureSequence}　" +
                $"采样时间 {_sampleTime:F2} 秒（自编辑器启动）", EditorStyles.wordWrappedLabel);
            GUILayout.Label($"节点 {_snapshot.Nodes.Count}　待刷新 {_snapshot.DirtyNodeCount}　" +
                $"批处理深度 {_snapshot.BatchDepth}　待首次通知 {_snapshot.PendingInitialCount}　" +
                $"正在分发通知 {YesNo(_snapshot.IsFlushing)}", EditorStyles.wordWrappedLabel);
            foreach (var node in _snapshot.Nodes)
            {
                if (_filter.Length != 0 && node.Path.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                var depth = 0;
                foreach (var character in node.Path)
                {
                    if (character == '/')
                    {
                        depth++;
                    }
                }
                using var row = new EditorGUILayout.VerticalScope(EditorStyles.helpBox);
                var previousIndent = EditorGUI.indentLevel;
                try
                {
                    EditorGUI.indentLevel = depth - 1;
                    EditorGUILayout.LabelField(node.Path, EditorStyles.boldLabel);
                    GUILayout.Label($"聚合值 {node.Value}（{AggregationLabel(node.Aggregation)}）　自身值 {node.OwnValue}　" +
                        $"集合登记 {YesNo(node.HasPath)}　租约 {node.LeaseCount}　数值来源 {node.Sources.Count}　" +
                        $"订阅者 {node.SubscriberCount}　待刷新 {YesNo(node.IsDirty)}", EditorStyles.wordWrappedLabel);
                    EditorGUI.indentLevel++;
                    foreach (var source in node.Sources)
                    {
                        EditorGUILayout.LabelField($"来源 [{source.SourceId}]", source.Value.ToString());
                    }
                }
                finally
                {
                    EditorGUI.indentLevel = previousIndent;
                }
            }
        }

        private static string YesNo(bool value) => value ? "是" : "否";

        private static string AggregationLabel(ReddotAggregation rule) => rule switch
        {
            ReddotAggregation.Sum => "求和",
            ReddotAggregation.Any => "任一为正",
            ReddotAggregation.Max => "最大值",
            _ => rule.ToString()
        };
    }
}
