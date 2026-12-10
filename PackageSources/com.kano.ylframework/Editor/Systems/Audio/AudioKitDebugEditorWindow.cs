using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEditor;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;
using YLFramework.Audio;
using YLFramework.Editor.Help;
using PlaybackKind = YLFramework.Editor.Audio.AudioDiagnosticsSnapshot.PlaybackKind;
using PlaybackRow = YLFramework.Editor.Audio.AudioDiagnosticsSnapshot.PlaybackRow;
using PlaybackState = YLFramework.Editor.Audio.AudioDiagnosticsSnapshot.PlaybackState;
using SessionState = YLFramework.Editor.Audio.AudioDiagnosticsSnapshot.SessionState;

namespace YLFramework.Editor.Audio
{
    /// <summary>在编辑器中展示被动音频快照，保留按请求展开的播放诊断。</summary>
    [MovedFrom(true, "Project.AudioKit.Editor", "Project.AudioKit.Editor", "AudioKitDebugEditorWindow")]
    internal sealed class AudioKitDebugEditorWindow : EditorWindow
    {
        private const double RefreshIntervalSeconds = 0.2;
        private const float WideWindowWidth = 640;
        private const float Inset = 8;
        private const float ToolbarPadding = 6;
        private const float ToolbarControlHeight = 20;
        private const float ToolbarHeight = ToolbarControlHeight + ToolbarPadding * 2;
        private const float FooterHeight = 22;
        private const float MetricHeight = 40;
        private const float MetricGap = 6;
        private const float PlaybackRowHeight = 22;
        private const float PlaybackTimeWidth = 126;

        [Flags]
        private enum Section
        {
            Categories = 1,
            Requests = 2,
            Concurrency = 4,
            CacheAndSources = 8
        }

        private readonly AudioDiagnosticsSnapshot _snapshot = new AudioDiagnosticsSnapshot();
        private readonly HashSet<(AudioVoice Voice, ulong Generation)> _expandedRows =
            new HashSet<(AudioVoice Voice, ulong Generation)>();
        private readonly HashSet<(AudioVoice Voice, ulong Generation)> _liveKeys =
            new HashSet<(AudioVoice Voice, ulong Generation)>();
        private (int ControlId, (AudioVoice Voice, ulong Generation) Request) _playbackPress;
        private readonly GUIContent _rowTitle = new GUIContent();
        private readonly GUIContent _titleMeasure = new GUIContent();
        private double _nextRefreshTimeSeconds;
        private ulong _lastSoundSession;
        private Vector2 _scrollPosition;
        private Section _expandedSections;
        private bool _isRefreshPending = true;
        private bool _isSessionChangePending = true;
        private bool _isWide;
        private GUIStyle _toolbarStyle;
        private GUIStyle _bodyStyle;
        private GUIStyle _detailsStyle;
        private GUIStyle _playbackFoldout;
        private GUIStyle _timingStyle;

        /// <summary>打开或复用音频诊断窗口。</summary>
        [MenuItem("YLFramework/诊断/音频诊断", false, 60)]
        private static void Open() => GetWindow<AudioKitDebugEditorWindow>();

        private void OnEnable()
        {
            titleContent = new GUIContent("YL 音频诊断");
            minSize = new Vector2(360, 240);
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            _isSessionChangePending = true;
            RequestRefresh();
        }

        private void OnDisable()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            _expandedRows.Clear();
            _liveKeys.Clear();
            _playbackPress = default;
            _snapshot.Capture(false);
        }

        private void OnFocus() => RequestRefresh();

        private void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            _nextRefreshTimeSeconds = 0d;
            _isSessionChangePending = true;
            RequestRefresh();
        }

        private void Update()
        {
            if (!EditorApplication.isPlaying || EditorApplication.timeSinceStartup < _nextRefreshTimeSeconds)
            {
                return;
            }

            _nextRefreshTimeSeconds = EditorApplication.timeSinceStartup + RefreshIntervalSeconds;
            RequestRefresh();
        }

        private void RequestRefresh()
        {
            _isRefreshPending = true;
            Repaint();
        }

        // IMGUI 的 Layout 和后续绘制使用同一组行，避免播放结束或声部复用改变当前布局。
        private void RefreshLayout()
        {
            _isWide = position.width >= WideWindowWidth;
            if (!_isRefreshPending && EditorApplication.isPlaying)
            {
                return;
            }

            _isRefreshPending = false;
            _snapshot.Capture(EditorApplication.isPlaying);
            if (_isSessionChangePending || _lastSoundSession != _snapshot.SoundSession)
            {
                _expandedRows.Clear();
                ReleasePlaybackPress();
                _isSessionChangePending = false;
            }

            _lastSoundSession = _snapshot.SoundSession;
            if (_expandedRows.Count > 0)
            {
                foreach (var row in _snapshot.Rows)
                {
                    _liveKeys.Add(row.Key);
                }

                _expandedRows.RemoveWhere(key => !_liveKeys.Contains(key));
                _liveKeys.Clear();
            }
        }

        private void OnGUI()
        {
            if (Event.current.type == EventType.Layout)
            {
                RefreshLayout();
            }

            DrawToolbar(position.width);
            var body = new Rect(0, ToolbarHeight, position.width,
                Mathf.Max(0, position.height - ToolbarHeight - FooterHeight));
            _bodyStyle ??= new GUIStyle { padding = new RectOffset((int)Inset, (int)Inset, 8, 8) };
            using (new GUILayout.AreaScope(body))
            using (var scroll = new EditorGUILayout.ScrollViewScope(_scrollPosition))
            using (new EditorGUILayout.VerticalScope(_bodyStyle))
            {
                _scrollPosition = scroll.scrollPosition;
                DrawOverview();
                EditorGUILayout.Space(12);
                DrawPlayback();
                EditorGUILayout.Space(12);
                DrawStatistics();
            }

            if (Event.current.rawType == EventType.MouseUp && Event.current.button == 0)
            {
                ReleasePlaybackPress();
            }

            DrawFooter(position.width, position.height);
        }

        private void DrawToolbar(float width)
        {
            _toolbarStyle ??= new GUIStyle(EditorStyles.toolbar) { fixedHeight = 0 };
            GUI.Box(new Rect(0, 0, width, ToolbarHeight), GUIContent.none, _toolbarStyle);

            const float HelpWidth = 88;
            const float OverlayWidth = 118;
            const float ResetWidth = 106;
            const float Gap = 6;

            float scale = Mathf.Clamp01((width - Inset * 2 - Gap * 2) / (HelpWidth + OverlayWidth + ResetWidth));
            var help = new Rect(Inset, ToolbarPadding, HelpWidth * scale, ToolbarControlHeight);
            var overlay = new Rect(help.xMax + Gap, help.y, OverlayWidth * scale, help.height);
            var reset = new Rect(width - Inset - ResetWidth * scale, help.y, ResetWidth * scale, help.height);

            if (GUI.Button(help, new GUIContent("AudioKit 帮助")))
            {
                HelpWindow.Open(AudioKitHelpProvider.ModuleId);
                GUIUtility.ExitGUI();
            }

            using (new EditorGUI.DisabledScope(!EditorApplication.isPlaying || AudioKit.IsClosing))
            {
                string label = AudioKitDebugWindow.IsVisible ? "隐藏运行时诊断" : "显示运行时诊断";
                if (GUI.Button(overlay, new GUIContent(label, "切换 Play Mode 中的运行时诊断浮窗。")))
                {
                    AudioKitDebugWindow.Toggle();
                    Repaint();
                }
            }

            var resetLabel = new GUIContent("重置音效统计", "清零累计音效统计，将峰值重新记为当前有效请求数。");
            if (GUI.Button(reset, resetLabel))
            {
                AudioKit.ResetSoundStats();
                RequestRefresh();
            }
        }

        private void DrawOverview()
        {
            var stats = _snapshot.SoundStats;
            long rejected = stats.DedupRejectedCount + stats.GlobalRejectedCount +
                stats.ClipRejectedCount + stats.PriorityRejectedCount;

            EditorGUILayout.LabelField("音效概览", EditorStyles.boldLabel);
            var card = default(Rect);
            if (_isWide)
            {
                var metrics = GUILayoutUtility.GetRect(0f, MetricHeight, GUILayout.ExpandWidth(true));
                float cardWidth = Mathf.Max(0, (metrics.width - MetricGap * 2) / 3);
                card = new Rect(metrics.x, metrics.y, cardWidth, metrics.height);
            }

            DrawMetric(card, "有效音效请求", stats.ActiveCount, "包含暂停、静音和循环中的 Sound 请求。");
            card.x += card.width + MetricGap;
            DrawMetric(card, "峰值", stats.PeakActiveCount, "上次重置统计以来的有效 Sound 请求峰值。");
            card.x += card.width + MetricGap;
            DrawMetric(card, "累计拒播", rejected, "合计去重、全局上限、单 Clip 上限和优先级拒播。");
        }

        private void DrawMetric(Rect card, string label, long value, string tooltip)
        {
            var title = new GUIContent(label, tooltip);
            if (!_isWide)
            {
                DrawValue(title, value.ToString());
                return;
            }

            GUI.Box(card, GUIContent.none, EditorStyles.helpBox);
            var caption = new Rect(card.x + 7, card.y + 3, Mathf.Max(0, card.width - 14), 16);
            var count = new Rect(caption.x, caption.yMax, caption.width, 18);
            GUI.Label(caption, title, EditorStyles.miniLabel);
            GUI.Label(count, value.ToString(), EditorStyles.boldLabel);
        }

        private void DrawPlayback()
        {
            EditorGUILayout.LabelField("当前播放", EditorStyles.boldLabel);
            string empty = _snapshot.State switch
            {
                SessionState.EditMode => "进入 Play Mode 后查看播放请求。",
                SessionState.NoSession => "尚无音频会话。",
                _ => _snapshot.Rows.Count == 0 ? "暂无播放请求。" : null
            };
            if (empty != null)
            {
                EditorGUILayout.HelpBox(empty, MessageType.Info);
            }
            else
            {
                string previousGroup = null;
                foreach (var row in _snapshot.Rows)
                {
                    string group = row.Kind switch
                    {
                        PlaybackKind.Music or PlaybackKind.OutgoingMusic => "音乐",
                        PlaybackKind.Voice => "语音",
                        _ => "音效"
                    };
                    if (group != previousGroup)
                    {
                        EditorGUILayout.Space(3);
                        EditorGUILayout.LabelField(group, EditorStyles.boldLabel);
                        previousGroup = group;
                    }

                    DrawPlaybackRow(row);
                }
            }

            if (_snapshot.Categories.Count > 0 && DrawSection(Section.Categories, "分类设置"))
            {
                using var content = new EditorGUILayout.VerticalScope(DetailsStyle);
                foreach (var category in _snapshot.Categories)
                {
                    string enabled = category.IsEnabled ? "开启" : "关闭";
                    string muted = category.IsMuted ? "已静音" : "未静音";
                    DrawValue(category.Title, $"{enabled} · 音量 {category.Volume:F2} · {muted}");
                    DrawValue("默认输出组", category.OutputGroup);
                }
            }
        }

        private void DrawPlaybackRow(PlaybackRow row)
        {
            var area = EditorGUILayout.GetControlRect(false, PlaybackRowHeight);
            string title = row.Kind switch
            {
                PlaybackKind.Music => $"当前轨 · {row.ClipName}",
                PlaybackKind.OutgoingMusic => $"淡出轨 · {row.ClipName}",
                _ => row.ClipName
            };
            string state = row.State switch
            {
                PlaybackState.Playing => "播放中",
                PlaybackState.Paused => "已暂停",
                _ => "未播放"
            };

            float timingWidth = _isWide ? PlaybackTimeWidth : 0;
            var stateRect = new Rect(area.xMax - timingWidth - 54, area.y, 54, area.height);
            var foldRect = new Rect(area.x, area.y, Mathf.Max(0, stateRect.x - area.x - 6), area.height);
            _playbackFoldout ??= new GUIStyle(EditorStyles.foldout) { clipping = TextClipping.Clip };
            _rowTitle.text = FitTitle(title, Mathf.Max(0, foldRect.width - 17));
            _rowTitle.tooltip = title;
            bool isExpanded = _expandedRows.Contains(row.Key);
            if (DrawRowFoldout(foldRect, row, isExpanded) != isExpanded)
            {
                if (isExpanded)
                {
                    _expandedRows.Remove(row.Key);
                }
                else
                {
                    _expandedRows.Add(row.Key);
                }

                Repaint();
                GUIUtility.ExitGUI();
            }

            GUI.Label(stateRect, state, EditorStyles.miniLabel);
            if (_isWide)
            {
                string timing = FormatTiming(row);
                _timingStyle ??= new GUIStyle(EditorStyles.miniLabel)
                {
                    alignment = TextAnchor.MiddleRight,
                    clipping = TextClipping.Clip
                };
                GUI.Label(new Rect(area.xMax - timingWidth, area.y, timingWidth, area.height),
                    new GUIContent(timing, timing), _timingStyle);
            }

            if (isExpanded)
            {
                DrawPlaybackDetails(row);
            }
        }

        private bool DrawRowFoldout(Rect rect, PlaybackRow row, bool isExpanded)
        {
            var mouseEvent = Event.current;
            var eventType = mouseEvent.type;
            int previousHotControl = GUIUtility.hotControl;
            // Foldout 的标题宽度受 Inspector 默认标签宽度约束，这里按播放行本身计算。
            float previousWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = rect.width;
            bool isNowExpanded;
            try
            {
                isNowExpanded = EditorGUI.Foldout(rect, isExpanded, _rowTitle, true, _playbackFoldout);
            }
            finally
            {
                EditorGUIUtility.labelWidth = previousWidth;
            }

            int hotControl = GUIUtility.hotControl;
            if (eventType == EventType.MouseDown && mouseEvent.button == 0 && hotControl != 0 &&
                hotControl != previousHotControl)
            {
                _playbackPress = (hotControl, row.Key);
            }

            if (eventType != EventType.MouseUp || isNowExpanded == isExpanded)
            {
                return isNowExpanded;
            }

            // 列表刷新后 Unity 可能把同一控件 ID 分给另一个请求。
            bool isPressedRequest = previousHotControl != 0 && _playbackPress == (previousHotControl, row.Key);
            if (!isPressedRequest && GUIUtility.keyboardControl == previousHotControl)
            {
                GUIUtility.keyboardControl = 0;
            }

            ReleasePlaybackPress();
            return isPressedRequest ? isNowExpanded : isExpanded;
        }

        private void ReleasePlaybackPress()
        {
            if (_playbackPress.ControlId != 0 && GUIUtility.hotControl == _playbackPress.ControlId)
            {
                GUIUtility.hotControl = 0;
            }

            _playbackPress = default;
        }

        private string FitTitle(string title, float width)
        {
            _titleMeasure.text = title;
            if (EditorStyles.label.CalcSize(_titleMeasure).x <= width)
            {
                return title;
            }

            var offsets = StringInfo.ParseCombiningCharacters(title);
            int first = 1;
            int last = offsets.Length - 1;
            string fitted = "…";
            while (first <= last)
            {
                int length = (first + last) / 2;
                _titleMeasure.text = title.Substring(0, offsets[length]) + "…";
                if (EditorStyles.label.CalcSize(_titleMeasure).x <= width)
                {
                    fitted = _titleMeasure.text;
                    first = length + 1;
                }
                else
                {
                    last = length - 1;
                }
            }

            return fitted;
        }

        private void DrawPlaybackDetails(PlaybackRow row)
        {
            using var content = new EditorGUILayout.VerticalScope(DetailsStyle);
            DrawValue("播放位置 / 时长", FormatTiming(row));
            string progress = row.DurationSeconds > 0f ? $"{row.Progress:P1}" : "—";
            DrawValue("进度", progress);
            if (row.HasSource)
            {
                DrawValue("音量 / 音高", $"{row.Volume:F2} / {row.Pitch:F2}");
                DrawValue("空间混合 / 过渡增益", $"{row.SpatialBlend:F2} / {row.TransitionGain:F2}");
            }
            else
            {
                DrawValue("AudioSource", "音源不可用");
            }

            string requestedRoute = row.RouteMode == AudioOutputRoute.RouteMode.Direct
                ? row.RouteMode.ToString()
                : $"{row.RouteMode} · {row.RequestedGroup}";
            DrawValue("请求路由", requestedRoute);
            DrawValue("实际输出组", row.ActualGroup);
            if (row.IsRequestedGroupUnavailable)
            {
                EditorGUILayout.HelpBox("请求的输出组已失效。", MessageType.Warning);
            }

            if (row.Kind == PlaybackKind.Sound)
            {
                DrawValue("Clip 实例 ID", row.ClipId.ToString());
                string limit = row.EffectiveClipLimit.HasValue ? FormatLimit(row.EffectiveClipLimit.Value) : "—";
                DrawValue("同 Clip 请求 / 上限", $"{row.ClipRequestCount} / {limit}");
                DrawValue(new GUIContent("接纳优先级", "AudioSoundOptions.Priority，数值越大越优先。"),
                    row.Priority.ToString());
            }
            else if (row.Kind is PlaybackKind.Music or PlaybackKind.OutgoingMusic &&
                _snapshot.MusicCurve is AudioCrossfadeCurve curve)
            {
                DrawValue("过渡曲线", curve.ToString());
            }
        }

        private void DrawStatistics()
        {
            EditorGUILayout.LabelField("统计详情", EditorStyles.boldLabel);
            var stats = _snapshot.SoundStats;
            if (DrawSection(Section.Requests, "接纳与拒播"))
            {
                using var content = new EditorGUILayout.VerticalScope(DetailsStyle);
                DrawValue(new GUIContent("已接纳 / 启动失败", "已接纳包含随后启动失败的请求。"),
                    $"{stats.AdmittedCount} / {stats.StartFailureCount}");
                DrawValue("去重 / 全局上限拒播", $"{stats.DedupRejectedCount} / {stats.GlobalRejectedCount}");
                DrawValue("Clip 上限 / 优先级拒播", $"{stats.ClipRejectedCount} / {stats.PriorityRejectedCount}");
                DrawValue("抢占 / 缩容裁剪", $"{stats.StolenCount} / {stats.TrimmedCount}");
            }

            if (DrawSection(Section.Concurrency, "并发与策略"))
            {
                using var content = new EditorGUILayout.VerticalScope(DetailsStyle);
                var limits = _snapshot.Concurrency;
                DrawValue("全局上限", FormatLimit(limits.Limit));
                DrawValue("单 Clip 默认上限", FormatLimit(limits.DefaultClipLimit));
                DrawValue("超限策略", limits.OverflowPolicy.ToString());
                DrawValue(new GUIContent("默认去重策略", "AudioKit.PlaySoundMode，可由 AudioSoundOptions.PlaySoundMode 覆盖。"),
                    _snapshot.PlaySoundMode.ToString());
            }

            if (DrawSection(Section.CacheAndSources, "缓存与音源"))
            {
                using var content = new EditorGUILayout.VerticalScope(DetailsStyle);
                string capacity = _snapshot.CacheCapacity == 0 ? "0（禁用）" : _snapshot.CacheCapacity.ToString();
                DrawValue("闲置缓存 / 容量", $"{stats.CachedCount} / {capacity}");
                DrawValue("缓存命中 / 未命中", $"{stats.CacheHitCount} / {stats.CacheMissCount}");
                DrawValue("自有音源 / 累计创建", $"{stats.OwnedSourceCount} / {stats.SourceCreatedCount}");
                DrawValue("音源释放请求", stats.SourceReleasedCount.ToString());
            }
        }

        private GUIStyle DetailsStyle => _detailsStyle ??= new GUIStyle { padding = new RectOffset(14, 2, 4, 5) };

        private bool DrawSection(Section section, string title)
        {
            bool isExpanded = (_expandedSections & section) != 0;
            bool isNowExpanded = EditorGUILayout.BeginFoldoutHeaderGroup(isExpanded, title);
            EditorGUILayout.EndFoldoutHeaderGroup();
            if (isNowExpanded != isExpanded)
            {
                _expandedSections = isNowExpanded ? _expandedSections | section : _expandedSections & ~section;
                Repaint();
                GUIUtility.ExitGUI();
            }

            return isExpanded;
        }

        private static void DrawValue(string label, string value) => DrawValue(new GUIContent(label), value);

        private static void DrawValue(GUIContent label, string value)
        {
            using var row = new EditorGUILayout.HorizontalScope();
            GUILayout.Label(label, EditorStyles.miniLabel, GUILayout.Width(126));
            GUILayout.Label(new GUIContent(value, value), EditorStyles.wordWrappedLabel, GUILayout.MinWidth(0));
        }

        private static string FormatTiming(PlaybackRow row) => row.DurationSeconds > 0f
            ? $"{row.PlaybackTimeSeconds:F2} / {row.DurationSeconds:F2} s" : "—";

        private static string FormatLimit(int limit) => limit == 0 ? "不限" : limit.ToString();

        private void DrawFooter(float width, float height)
        {
            var rect = new Rect(0, Mathf.Max(0, height - FooterHeight), width, FooterHeight);
            GUI.Box(rect, GUIContent.none, _toolbarStyle);
            string label = _snapshot.State == SessionState.EditMode ? "编辑模式" :
                EditorApplication.isPaused ? "Play Mode · 编辑器已暂停" : "Play Mode";
            var labelRect = new Rect(Inset, rect.y, Mathf.Max(0, width - Inset * 2), rect.height);
            GUI.Label(labelRect, label, EditorStyles.miniLabel);
        }
    }
}
