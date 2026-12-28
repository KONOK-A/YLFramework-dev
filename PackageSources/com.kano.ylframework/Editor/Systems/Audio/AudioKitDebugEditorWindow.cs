using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;
using UnityEngine.UIElements;
using YLFramework.Audio;
using YLFramework.Editor.Common;
using YLFramework.Editor.Help;
using PlaybackKind = YLFramework.Editor.Audio.AudioDiagnosticsSnapshot.PlaybackKind;
using PlaybackRow = YLFramework.Editor.Audio.AudioDiagnosticsSnapshot.PlaybackRow;
using PlaybackState = YLFramework.Editor.Audio.AudioDiagnosticsSnapshot.PlaybackState;
using SessionState = YLFramework.Editor.Audio.AudioDiagnosticsSnapshot.SessionState;

namespace YLFramework.Editor.Audio
{
    /// <summary>显示现有音频会话的快照。只有显式操作才会切换运行时浮窗或重置音效统计。</summary>
    [MovedFrom(true, "Project.AudioKit.Editor", "Project.AudioKit.Editor", "AudioKitDebugEditorWindow")]
    internal sealed class AudioKitDebugEditorWindow : EditorWindow
    {
        private const double RefreshIntervalSeconds = 0.2;
        private const float WideWindowWidth = 640;
        private readonly AudioDiagnosticsSnapshot _snapshot = new();
        private readonly Dictionary<(AudioVoice Voice, ulong Generation), PlaybackView> _requests = new();
        private readonly List<(AudioVoice Voice, ulong Generation)> _expired = new();
        private readonly Dictionary<string, int> _clipCounts = new();
        private int _nextRequestNumber;
        private double _nextRefreshTimeSeconds;
        private bool _isChangingPlayMode;
        private bool _isWide;
        private ScrollView _body;
        private Button _overlay;
        private Label _status;
        private Label _active;
        private Label _peak;
        private Label _rejected;
        private Label _empty;
        private VisualElement _music;
        private VisualElement _voice;
        private VisualElement _sound;
        private Foldout _categories;
        private Foldout _admission;
        private Foldout _concurrency;
        private Foldout _cache;

        /// <summary>打开或复用音频诊断窗口。</summary>
        [MenuItem("YLFramework/诊断/音频诊断", false, 60)]
        private static void Open() => GetWindow<AudioKitDebugEditorWindow>();

        private void OnEnable()
        {
            titleContent = new GUIContent("YL 音频诊断");
            minSize = new Vector2(360, 240);
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        private void OnDisable()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            _requests.Clear();
            _clipCounts.Clear();
            _snapshot.Capture(false);
            _body?.Clear();
            _body = null;
            _isChangingPlayMode = false;
        }

        private void OnFocus() => Refresh();

        private void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            _isChangingPlayMode = state is PlayModeStateChange.ExitingEditMode or PlayModeStateChange.ExitingPlayMode;
            Refresh();
        }

        private void Update()
        {
            if (EditorApplication.isPlaying && EditorApplication.timeSinceStartup >= _nextRefreshTimeSeconds)
            {
                Refresh();
            }
        }

        internal void CreateGUI()
        {
            var root = rootVisualElement;
            _requests.Clear();
            _body = null;
            root.Clear();
            if (!YLEditorTheme.Apply(root))
            {
                return;
            }

            var path = FrameworkPackagePaths.AssetPath(GetType().Assembly, "Editor/Systems/Audio/AudioKitDebugEditorWindow.uss");
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
            if (!sheet)
            {
                root.Add(new HelpBox($"未导入音频诊断样式，请检查 {path}。", HelpBoxMessageType.Error));
                return;
            }

            if (!root.styleSheets.Contains(sheet))
            {
                root.styleSheets.Add(sheet);
            }

            var toolbar = new VisualElement();
            toolbar.AddToClassList("yl-topbar");
            toolbar.AddToClassList("audio-toolbar");
            root.Add(toolbar);
            var help = new Button(() => HelpWindow.Open(AudioKitHelpProvider.ModuleId))
            {
                name = "audio-help",
                text = "AudioKit 帮助"
            };
            help.AddToClassList("yl-secondary");
            toolbar.Add(help);
            _overlay = new Button(ToggleOverlay) { name = "audio-overlay" };
            _overlay.AddToClassList("yl-primary");
            toolbar.Add(_overlay);

            _body = new ScrollView { name = "audio-body" };
            root.Add(_body);
            _body.contentContainer.AddToClassList("audio-content");
            SetWidth(position.width);
            _body.RegisterCallback<GeometryChangedEvent>(evt => SetWidth(evt.newRect.width));
            var heading = new VisualElement { name = "audio-overview-heading" };
            _body.Add(heading);
            AddLabel(heading, "音效概览", "audio-heading");
            var reset = new Button(ResetStatistics)
            {
                name = "audio-reset",
                text = "重置音效统计",
                tooltip = "清零累计音效统计，将峰值重新记为当前有效请求数。"
            };
            reset.AddToClassList("yl-secondary");
            heading.Add(reset);
            var overview = new VisualElement { name = "audio-overview" };
            _body.Add(overview);
            _active = AddMetric(overview, "有效音效请求", "包含暂停、静音和循环中的 Sound 请求。");
            _peak = AddMetric(overview, "峰值", "上次重置统计以来的有效 Sound 请求峰值。");
            _rejected = AddMetric(overview, "累计拒播", "合计去重、全局上限、单 Clip 上限和优先级拒播。");

            AddLabel(_body, "当前播放", "audio-heading");
            _empty = AddLabel(_body, "", "yl-empty-copy");
            _empty.name = "audio-empty";
            _music = AddGroup("音乐");
            _voice = AddGroup("语音");
            _sound = AddGroup("音效");
            _categories = AddSection("分类设置");
            AddLabel(_body, "统计详情", "audio-heading");
            _admission = AddSection("接纳与拒播");
            _concurrency = AddSection("并发与策略");
            _cache = AddSection("缓存与音源");
            _status = AddLabel(root, "", "yl-muted");
            _status.name = "audio-status";
            _status.tooltip = $"Play Mode 下每 {RefreshIntervalSeconds} 秒更新一次，展开播放项可查看详情。";
            Refresh();
        }

        private void SetWidth(float width)
        {
            bool isWide = width >= WideWindowWidth;
            _body?.EnableInClassList("audio-wide", isWide);
            if (_isWide == isWide)
            {
                return;
            }
            _isWide = isWide;
            foreach (var request in _requests.Values)
            {
                request.SetWidth(_isWide);
            }
        }

        private static Label AddLabel(VisualElement parent, string text, string style)
        {
            var label = new Label(text) { enableRichText = false };
            label.AddToClassList(style);
            parent.Add(label);
            return label;
        }

        private static Label AddMetric(VisualElement parent, string title, string hint)
        {
            var metric = new VisualElement { tooltip = hint };
            metric.AddToClassList("audio-metric");
            parent.Add(metric);
            AddLabel(metric, title, "yl-muted");
            return AddLabel(metric, "", "audio-count");
        }

        private VisualElement AddGroup(string title)
        {
            var group = new VisualElement();
            group.AddToClassList("audio-group");
            AddLabel(group, title, "yl-muted");
            var rows = new VisualElement();
            group.Add(rows);
            _body.Add(group);
            return rows;
        }

        private Foldout AddSection(string title)
        {
            var section = new Foldout { text = title, value = false };
            section.AddToClassList("audio-section");
            section.RegisterValueChangedCallback(evt =>
            {
                if (evt.newValue)
                {
                    UpdateStatistics();
                }
            });
            _body.Add(section);
            return section;
        }

        private string OverlayDisabledReason()
        {
            if (_isChangingPlayMode || !EditorApplication.isPlaying || !Application.isPlaying)
            {
                return "进入 Play Mode 后可切换运行时诊断浮窗。";
            }

            if (AudioKit.IsClosing)
            {
                return "音频会话正在关闭。";
            }

            return AudioKitDebugWindow.TryGetInstance(out var window) && !window.isActiveAndEnabled
                ? "运行时诊断宿主已停用。" : null;
        }

        private void ToggleOverlay()
        {
            if (OverlayDisabledReason() == null)
            {
                AudioKitDebugWindow.Toggle();
            }
            Refresh();
        }

        private void ResetStatistics()
        {
            AudioKit.ResetSoundStats();
            Refresh();
            YLEditorFeedback.ShowToast(rootVisualElement, "音效统计已重置");
        }

        private void Refresh()
        {
            if (_body == null)
            {
                return;
            }

            _nextRefreshTimeSeconds = EditorApplication.timeSinceStartup + RefreshIntervalSeconds;
            ulong previousSession = _snapshot.SoundSession;
            _snapshot.Capture(EditorApplication.isPlaying && !_isChangingPlayMode);
            if (previousSession != _snapshot.SoundSession)
            {
                _requests.Clear();
                _nextRequestNumber = 0;
                _music.Clear();
                _voice.Clear();
                _sound.Clear();
            }

            var reason = OverlayDisabledReason();
            _overlay.SetEnabled(reason == null);
            _overlay.text = AudioKitDebugWindow.IsVisible ? "隐藏运行时诊断" : "显示运行时诊断";
            _overlay.tooltip = reason ?? "切换运行时诊断浮窗，不改变快捷键开关。";
            string status = _isChangingPlayMode ? "正在切换播放模式" :
                _snapshot.State == SessionState.EditMode ? "编辑模式" :
                EditorApplication.isPaused ? "Play Mode · 编辑器已暂停" : "Play Mode · 自动刷新";
            if (_snapshot.State != SessionState.EditMode && reason != null)
            {
                status += "  ·  " + reason;
            }
            _status.text = status;

            var stats = _snapshot.SoundStats;
            long rejected = stats.DedupRejectedCount + stats.GlobalRejectedCount +
                stats.ClipRejectedCount + stats.PriorityRejectedCount;
            _active.text = stats.ActiveCount.ToString();
            _peak.text = stats.PeakActiveCount.ToString();
            _rejected.text = rejected.ToString();
            _rejected.EnableInClassList("yl-warning", rejected != 0);
            UpdatePlayback();
            UpdateStatistics();
        }

        private void UpdatePlayback()
        {
            _empty.text = _snapshot.State switch
            {
                SessionState.EditMode => "进入 Play Mode 后查看播放请求。",
                SessionState.NoSession => "尚无音频会话。",
                _ => "暂无播放请求。"
            };
            _empty.style.display = _snapshot.Rows.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;

            _clipCounts.Clear();
            foreach (var row in _snapshot.Rows)
            {
                _clipCounts.TryGetValue(row.ClipName, out int count);
                _clipCounts[row.ClipName] = count + 1;
            }

            // 一个折叠控件只属于一个请求。声部复用时直接卸下旧控件，释放事件不会操作新行。
            foreach (var request in _requests.Values)
            {
                request.IsPresent = false;
            }
            foreach (var row in _snapshot.Rows)
            {
                if (!_requests.TryGetValue(row.Key, out var request))
                {
                    request = new PlaybackView(++_nextRequestNumber);
                    request.SetWidth(_isWide);
                    _requests.Add(row.Key, request);
                }
                request.IsPresent = true;
                request.Update(row, _snapshot.MusicCurve, _clipCounts[row.ClipName] > 1);
            }
            foreach (var pair in _requests)
            {
                if (!pair.Value.IsPresent)
                {
                    pair.Value.Foldout.RemoveFromHierarchy();
                    _expired.Add(pair.Key);
                }
            }
            foreach (var key in _expired)
            {
                _requests.Remove(key);
            }
            _expired.Clear();

            int music = 0;
            int voice = 0;
            int sound = 0;
            foreach (var row in _snapshot.Rows)
            {
                var (group, index) = row.Kind switch
                {
                    PlaybackKind.Music or PlaybackKind.OutgoingMusic => (_music, music++),
                    PlaybackKind.Voice => (_voice, voice++),
                    _ => (_sound, sound++)
                };
                var foldout = _requests[row.Key].Foldout;
                if (index >= group.childCount || group[index] != foldout)
                {
                    group.Insert(index, foldout);
                }
            }
            _music.parent.style.display = music > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            _voice.parent.style.display = voice > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            _sound.parent.style.display = sound > 0 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void UpdateStatistics()
        {
            _categories.style.display = _snapshot.Categories.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            if (_categories.value)
            {
                foreach (var category in _snapshot.Categories)
                {
                    string enabled = category.IsEnabled ? "开启" : "关闭";
                    string muted = category.IsMuted ? "已静音" : "未静音";
                    SetValue(_categories, category.Title, $"{enabled} · 音量 {category.Volume:F2} · {muted}");
                    SetValue(_categories, $"{category.Title}默认输出组", category.OutputGroup);
                }
            }

            var stats = _snapshot.SoundStats;
            if (_admission.value)
            {
                SetValue(_admission, "已接纳 / 启动失败", $"{stats.AdmittedCount} / {stats.StartFailureCount}",
                    "已接纳包含随后启动失败的请求。");
                SetValue(_admission, "去重 / 全局上限拒播", $"{stats.DedupRejectedCount} / {stats.GlobalRejectedCount}");
                SetValue(_admission, "Clip 上限 / 优先级拒播", $"{stats.ClipRejectedCount} / {stats.PriorityRejectedCount}");
                SetValue(_admission, "抢占 / 缩容裁剪", $"{stats.StolenCount} / {stats.TrimmedCount}");
            }
            if (_concurrency.value)
            {
                var limits = _snapshot.Concurrency;
                SetValue(_concurrency, "全局上限", FormatLimit(limits.Limit));
                SetValue(_concurrency, "单 Clip 默认上限", FormatLimit(limits.DefaultClipLimit));
                SetValue(_concurrency, "超限策略", limits.OverflowPolicy.ToString());
                SetValue(_concurrency, "默认去重策略", _snapshot.PlaySoundMode.ToString(),
                    "AudioKit.PlaySoundMode，可由 AudioSoundOptions.PlaySoundMode 覆盖。");
            }
            if (_cache.value)
            {
                string capacity = _snapshot.CacheCapacity == 0 ? "0（禁用）" : _snapshot.CacheCapacity.ToString();
                SetValue(_cache, "闲置缓存 / 容量", $"{stats.CachedCount} / {capacity}");
                SetValue(_cache, "缓存命中 / 未命中", $"{stats.CacheHitCount} / {stats.CacheMissCount}");
                SetValue(_cache, "自有音源 / 累计创建", $"{stats.OwnedSourceCount} / {stats.SourceCreatedCount}");
                SetValue(_cache, "音源释放请求", stats.SourceReleasedCount.ToString());
            }
        }

        private static void SetValue(Foldout parent, string caption, string value, string tooltip = null,
            bool visible = true, bool warning = false)
        {
            var label = parent.contentContainer.Q<Label>(caption);
            if (label == null)
            {
                var row = new VisualElement { tooltip = tooltip };
                row.AddToClassList("audio-value");
                parent.Add(row);
                AddLabel(row, caption, "yl-muted");
                label = AddLabel(row, "", "audio-data");
                if (warning)
                {
                    label.AddToClassList("yl-warning");
                }
                label.name = caption;
            }
            label.parent.style.display = visible && value != null ? DisplayStyle.Flex : DisplayStyle.None;
            label.text = value;
        }

        private static string FormatLimit(int limit) => limit == 0 ? "不限" : limit.ToString();

        private sealed class PlaybackView
        {
            internal readonly Foldout Foldout = new() { name = "audio-request", value = false };
            internal bool IsPresent;
            private readonly Label _number;
            private readonly VisualElement _track;
            private readonly VisualElement _fill;
            private readonly Label _state;
            private readonly Label _time;
            private PlaybackRow _row;
            private AudioCrossfadeCurve? _curve;
            private bool _isWide;

            internal PlaybackView(int number)
            {
                Foldout.text = " ";
                var toggle = Foldout.Q<Toggle>();
                var caption = toggle.Q<Label>(className: "unity-foldout__text");
                caption.enableRichText = false;
                YLEditorInteraction.ShowClippedText(toggle, caption);
                // 序号跟随请求而非行号。同名请求出现、交换位置或声部被复用时保留原来请求的身份。
                _number = AddLabel(caption.parent, "#" + number, "yl-muted");
                _number.name = "audio-counter";
                _number.style.display = DisplayStyle.None;
                _number.tooltip = "同名请求的会话内序号";
                _track = new VisualElement { name = "audio-progress", pickingMode = PickingMode.Ignore };
                _fill = new VisualElement { name = "audio-fill", pickingMode = PickingMode.Ignore };
                _track.Add(_fill);
                toggle.Add(_track);
                _state = AddLabel(toggle, "", "audio-state");
                _time = AddLabel(toggle, "", "audio-time");
                _state.pickingMode = PickingMode.Ignore;
                YLEditorInteraction.ShowClippedText(_time, _time);
                Foldout.RegisterValueChangedCallback(evt =>
                {
                    if (evt.newValue)
                    {
                        UpdateDetails();
                    }
                });
            }

            internal void SetWidth(bool isWide)
            {
                _isWide = isWide;
                if (Foldout.value)
                {
                    UpdateDetails();
                }
            }

            internal void Update(PlaybackRow row, AudioCrossfadeCurve? curve, bool duplicateName)
            {
                if (_row.ClipName != row.ClipName || _row.Kind != row.Kind)
                {
                    string title = row.Kind switch
                    {
                        PlaybackKind.Music => $"当前轨 · {row.ClipName}",
                        PlaybackKind.OutgoingMusic => $"淡出轨 · {row.ClipName}",
                        _ => row.ClipName
                    };
                    Foldout.text = string.IsNullOrEmpty(title) ? "未命名片段" : title;
                }
                // 同名的另一条停止后，仍能确认剩下的是哪个请求。新一代请求有自己的 PlaybackView。
                if (duplicateName)
                {
                    _number.style.display = DisplayStyle.Flex;
                }
                _track.style.display = row.DurationSeconds > 0 ? DisplayStyle.Flex : DisplayStyle.None;
                _fill.style.width = Length.Percent(row.Progress * 100f);
                _fill.EnableInClassList("audio-paused", row.State == PlaybackState.Paused);
                _state.text = row.State switch
                {
                    PlaybackState.Playing => "播放中",
                    PlaybackState.Paused => "已暂停",
                    _ => "未播放"
                };
                _state.EnableInClassList("yl-muted", row.State == PlaybackState.Playing && !row.IsRequestedGroupUnavailable);
                _state.EnableInClassList("yl-warning", row.State == PlaybackState.Paused || !row.HasSource || row.IsRequestedGroupUnavailable);
                _time.text = row.DurationSeconds > 0f ? $"{row.PlaybackTimeSeconds:F2} / {row.DurationSeconds:F2} s" : "—";
                _row = row;
                _curve = curve;
                if (Foldout.value)
                {
                    UpdateDetails();
                }
            }

            private void UpdateDetails()
            {
                SetValue(Foldout, "播放位置 / 时长", _time.text, visible: !_isWide);
                SetValue(Foldout, "进度", _row.DurationSeconds > 0f ? $"{_row.Progress:P1}" : "—");
                SetValue(Foldout, "音量 / 音高", _row.HasSource ? $"{_row.Volume:F2} / {_row.Pitch:F2}" : null);
                SetValue(Foldout, "空间混合 / 过渡增益", _row.HasSource
                    ? $"{_row.SpatialBlend:F2} / {_row.TransitionGain:F2}" : null);
                SetValue(Foldout, "AudioSource", _row.HasSource ? null : "音源不可用", warning: true);
                string route = _row.RouteMode == AudioOutputRoute.RouteMode.Direct
                    ? _row.RouteMode.ToString() : $"{_row.RouteMode} · {_row.RequestedGroup}";
                SetValue(Foldout, "请求路由", route);
                SetValue(Foldout, "实际输出组", _row.ActualGroup);
                SetValue(Foldout, "路由警告", _row.IsRequestedGroupUnavailable ? "请求的输出组已失效。" : null, warning: true);
                if (_row.Kind == PlaybackKind.Sound)
                {
                    string limit = _row.EffectiveClipLimit.HasValue ? FormatLimit(_row.EffectiveClipLimit.Value) : "—";
                    SetValue(Foldout, "Clip 实例 ID", _row.ClipId.ToString());
                    SetValue(Foldout, "同 Clip 请求 / 上限", $"{_row.ClipRequestCount} / {limit}");
                    SetValue(Foldout, "接纳优先级", _row.Priority.ToString(), "AudioSoundOptions.Priority，数值越大越优先。");
                }
                else if (_row.Kind is PlaybackKind.Music or PlaybackKind.OutgoingMusic)
                {
                    SetValue(Foldout, "过渡曲线", _curve?.ToString());
                }
            }
        }
    }
}
