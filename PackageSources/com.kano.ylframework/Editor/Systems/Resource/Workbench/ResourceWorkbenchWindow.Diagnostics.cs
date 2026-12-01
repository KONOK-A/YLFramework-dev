using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YLFramework.Resource;

namespace YLFramework.Editor.Resource
{
    public sealed partial class ResourceWorkbenchWindow
    {
        private Vector2 _diagnosticsScroll;
        private string _diagnosticsFilter = "";
        private ResourceDiagnosticsReport _snapshot;
        private IReadOnlyList<ResourceDiagnosticsReport> _history;
        private bool _showHistory;
        private long _displayRevision = -1;
        internal string[] DisplayedEvents { get; private set; } = Array.Empty<string>();

        private void UpdateDisplayedEvents()
        {
            if (_displayRevision == ResourceEventHistory.Revision) return;
            DisplayedEvents = ResourceEventHistory.Read().Reverse().Select(FormatEvent).ToArray();
            _displayRevision = ResourceEventHistory.Revision;
        }

        private void DrawEvents()
        {
            GUILayout.Label("请求事件", EditorStyles.boldLabel);
            EditorGUILayout.LabelField($"最近 {ResourceEventHistory.Count} 条，已淘汰 {ResourceEventHistory.Dropped} 条。资产定位与提供、官方交付、场景句柄显示工作结果；批次子项、实例创建与租用、图片排队与缓存等子操作仅显示请求终态。", EditorStyles.wordWrappedLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!EditorApplication.isPlaying ||
                    (!ResourceEventHistory.IsRecording && ResourceSystem.Current == null)))
                {
                    if (GUILayout.Button(ResourceEventHistory.IsRecording ? "停止录制" : "开始录制", GUILayout.ExpandWidth(false)))
                        ResourceEventHistory.SetRecording(!ResourceEventHistory.IsRecording);
                }
                if (GUILayout.Button("清空事件", GUILayout.ExpandWidth(false)))
                    ResourceEventHistory.Clear();
            }
            UpdateDisplayedEvents();
            foreach (var line in DisplayedEvents)
                EditorGUILayout.LabelField(line, EditorStyles.wordWrappedLabel);
        }

        private static string FormatEvent(ResourceEventRow row)
        {
            string Fingerprint(ulong value) => value == 0 ? "(empty)" : value.ToString("X16");
            string diagnostic = row.DiagnosticId == 0 ? "" : $" Snapshot DiagnosticId {row.DiagnosticId}";
            return $"#{row.Sequence} session {row.SessionId} request {row.RequestId}{diagnostic} load {row.LoadId} work {row.WorkId} | " +
                $"{row.Source} {row.Phase} {row.Kind} {row.Role} | key {Fingerprint(row.KeyFingerprint)} owner {Fingerprint(row.OwnerFingerprint)} | " +
                $"{row.ElapsedMilliseconds:F2} ms | {row.Status} {row.Error}{(row.Late ? " (late)" : "")}";
        }

        private void DrawDiagnostics()
        {
            using var scroll = new EditorGUILayout.ScrollViewScope(_diagnosticsScroll);
            _diagnosticsScroll = scroll.scrollPosition;
            using var column = new EditorGUILayout.VerticalScope(GUILayout.MaxWidth(940));
            GUILayout.Space(8);
            DrawEvents();
            EditorGUILayout.HelpBox("责任快照包含原始资源键、持有者和错误详情。请在分享前脱敏。", MessageType.Info);
            bool canCapture = EditorApplication.isPlaying && ResourceSystem.Current != null;
            using (new EditorGUI.DisabledScope(!canCapture))
            {
                if (GUILayout.Button("采集责任快照（只读）", GUILayout.ExpandWidth(false)))
                {
                    Run(() =>
                    {
                        var resources = ResourceSystem.Current;
                        if (resources == null)
                        {
                            return;
                        }
                        _snapshot = resources.GetDiagnostics();
                        _history = resources.GetDiagnosticsHistory();
                        _feedback.style.display = UnityEngine.UIElements.DisplayStyle.None;
                    });
                }
            }
            if (!canCapture)
            {
                EditorGUILayout.LabelField("当前没有活动的资源会话。此前采集的快照仍可查看。", EditorStyles.wordWrappedLabel);
            }
            if (_snapshot == null)
            {
                return;
            }

            _diagnosticsFilter = EditorGUILayout.TextField("持有者 / 作用域 / 资源键", _diagnosticsFilter);
            EditorGUILayout.LabelField(_snapshot.CapturedAtUtc.ToString("u") + "   " + Summary(_snapshot), EditorStyles.wordWrappedLabel);
            DrawRows("请求", _snapshot.Requests, row => $"#{row.Id} {row.Operation} | {row.Key} | {row.Owner} | {row.Status}", row => row.Error);
            DrawRows("资源作用域", _snapshot.Scopes, row => $"{row.Owner} | 租约 {row.LeaseCount} | {(row.Closing ? "正在关闭" : "使用中")}", row => row.Error);
            DrawRows("资源租约", _snapshot.Leases, row => $"#{row.Id} {row.Kind} | {row.Key} | {row.Owner} | " +
                $"{(row.Internal ? "内部" : "外部")} / {(row.Settled ? "已结算" : row.Disposed ? "正在关闭" : "持有中")}");
            DrawRows("预制体池", _snapshot.Pools, row => $"{row.Key} | {row.Policy} | {row.Scene} | {(row.Retired ? "已停用" : "使用中")} | " +
                $"空闲 {row.IdleCount} · 活跃 {row.ActiveCount} · 清理 {row.CleanupCount} · 转换 {row.Transitions}");
            DrawRows("场景操作", _snapshot.Scenes, row => $"#{row.Sequence} {row.Key} | {row.Owner} | {row.Scene} | {row.State}", row => row.Error);
            DrawRows("等待归还的句柄", _snapshot.DrainingHandles, row => $"{row.Operation} | {row.Key} | {row.Owner}");
            DrawRows("清理错误", _snapshot.Errors, error => error);
            _showHistory = EditorGUILayout.Foldout(_showHistory, $"快照历史（{_history?.Count ?? 0}）", true);
            if (_showHistory && _history != null)
            {
                foreach (var item in _history)
                {
                    EditorGUILayout.LabelField(item.CapturedAtUtc.ToString("u") + "   " + Summary(item), EditorStyles.wordWrappedLabel);
                }
            }
        }

        private static string Summary(ResourceDiagnosticsReport report) =>
            $"{report.State} | {report.RequestCount} 个请求 · {report.ScopeCount} 个作用域 · {report.LeaseCount} 个租约 · " +
            $"{report.PendingWorkCount} 项工作 · {report.DrainingHandleCount} 个待归还句柄";

        private void DrawRows<T>(string title, IReadOnlyList<T> rows, Func<T, string> label, Func<T, string> error = null)
        {
            const int Limit = 100;
            GUILayout.Label($"{title} ({rows.Count})", EditorStyles.boldLabel);
            var shown = 0;
            foreach (var row in rows)
            {
                var text = label(row);
                var cause = error?.Invoke(row);
                if (!string.IsNullOrEmpty(_diagnosticsFilter) && text.IndexOf(_diagnosticsFilter, StringComparison.OrdinalIgnoreCase) < 0 &&
                    (cause == null || cause.IndexOf(_diagnosticsFilter, StringComparison.OrdinalIgnoreCase) < 0))
                {
                    continue;
                }
                if (shown == Limit)
                {
                    EditorGUILayout.LabelField($"已显示前 {Limit} 项。可按持有者或资源键缩小范围。", EditorStyles.wordWrappedLabel);
                    break;
                }
                shown++;
                EditorGUILayout.LabelField(new GUIContent(text, text), EditorStyles.wordWrappedLabel);
                if (!string.IsNullOrEmpty(cause))
                {
                    EditorGUILayout.HelpBox(cause, MessageType.Error);
                }
            }
            if (shown == 0)
            {
                EditorGUILayout.LabelField("没有匹配的责任记录。");
            }
        }
    }
}
