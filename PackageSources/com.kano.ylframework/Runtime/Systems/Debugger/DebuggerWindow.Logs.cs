#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System.Globalization;
using UnityEngine;
using YLFramework.Logging;
using static YLFramework.Diagnostics.DebuggerTheme;

namespace YLFramework.Diagnostics
{
    internal sealed partial class DebuggerWindow
    {
        private const float MinimumRowHeight = 28;
        private static readonly LogType[] Levels =
        {
            LogType.Log, LogType.Warning, LogType.Error, LogType.Assert, LogType.Exception
        };

        // 只格式化视口附近的行。窗口最大高度为 752，32 个槽足够覆盖整屏。
        private readonly (long sequence, GUIContent time, GUIContent preview)[] _visibleRows =
            new (long, GUIContent, GUIContent)[32];
        private readonly string[] _levelLabels = new string[Levels.Length];
        private string _logCounts;
        private string _logStatus;
        private bool _showOptions;
        private bool _showStack;
        private readonly DebuggerLogView _logs = new();
        private DebuggerLogView.Frame _logFrame;
        // 以行计量阅读位置。只有主动拖动时允许出现半行。
        private float _logScroll;
        private float _scrollOrigin;
        private long _pressedSequence;
        private bool _dragged;
        private long _detailSequence;
        private string _detail;
        private Vector2 _detailScroll;
        private Vector2 _messageScroll;
        private float _detailHeight;
        private float _detailWidth;
        private bool _compactDetail;

        private static (string label, Color color) Level(LogType type) => type switch
        {
            LogType.Log => ("消息", SelectedText),
            LogType.Warning => ("警告", Warning),
            LogType.Assert => ("断言", new Color32(239, 159, 111, 255)),
            LogType.Exception => ("异常", new Color32(219, 177, 255, 255)),
            _ => ("错误", Error)
        };

        private void ResetLogView(bool keepFrame = false)
        {
            // 换绑仅影响日志和分享，保留其他页正在编辑的内容。窗口释放时收回所有输入。
            if (_owner == null || _page == Page.Logs || _sharing)
            {
                ResetInteraction(keepFrame);
            }
            _logs.Reset();
            System.Array.Clear(_visibleRows, 0, _visibleRows.Length);
            if (!keepFrame)
            {
                _logFrame = null;
            }
            _detail = null;
            _detailSequence = 0;
            _showStack = false;
            _logScroll = 0;
            _pressedSequence = 0;
        }

        private void PrepareLogs()
        {
            if (History == null)
            {
                return;
            }

            var previous = _logFrame;
            _logFrame = _logs.Layout(History.Read());
            if (previous == _logFrame)
            {
                return;
            }
            _logCounts = $"保留 {_logFrame.Source.Entries.Count}    淘汰 {_logFrame.Source.Evicted}    " +
                $"命中 {_logFrame.Matches.Count}    显示 {_logFrame.RowCount} 行";
            _logStatus = "";
            for (int i = 0; i < Levels.Length; i++)
            {
                var type = Levels[i];
                _levelLabels[i] = $"{Level(type).label}  {_logFrame.Count(type)}";
                if (_logFrame.Count(type) > 0 && type is LogType.Error or LogType.Exception or LogType.Assert)
                {
                    _logStatus += _levelLabels[i] + "    ";
                }
            }
            if (_logFrame.Source.Evicted > 0)
            {
                _logStatus += $"淘汰 {_logFrame.Source.Evicted}";
            }
            if (!_logs.IsDetailOpen)
            {
                _detail = null;
                _detailSequence = 0;
            }
            if (previous == null || !_logs.Paused || previous.RowCount == 0)
            {
                return;
            }

            // 以最上方可见记录为锚点，环形缓冲淘汰旧行时保持同一条记录的位置。
            int top = Mathf.Clamp((int)_logScroll, 0, previous.RowCount - 1);
            long sequence = previous[top].Entry.Sequence;
            int next = 0;
            while (next < _logFrame.RowCount && _logFrame[next].Entry.Sequence < sequence)
            {
                next++;
            }
            _logScroll = Mathf.Max(0, _logScroll + next - top);
        }

        private void DrawLogs(Rect area)
        {
            var frame = _logFrame;
            if (frame == null)
            {
                _theme.Center(new Rect(area.x, area.center.y - 31, area.width, 30), "未启用 Logging", Text);
                _theme.Center(new Rect(area.x, area.center.y, area.width, 30),
                    "请由应用启用 LoggerManager，接入后开始记录", Muted);
                return;
            }

            float x = area.x;
            float y = area.y;
            float w = area.width;
            float right = area.xMax;
            if (_logs.IsDetailOpen && DebuggerLayout.UseSinglePane(w))
            {
                DrawDetail(area);
                return;
            }
            bool compact = w < 540;
            float pauseWidth = compact ? 102 : 116;
            float pauseX = right - 64 - pauseWidth;
            float searchWidth = compact ? w : Mathf.Min(440, pauseX - x - 132);
            _logs.Search = _theme.Search(new Rect(x, y, searchWidth, 30), "YL.Debugger.Search",
                _logs.Search, "搜索正文与调用栈");
            if (compact)
            {
                y += 36;
            }
            float optionsX = compact ? x : x + searchWidth + 8;
            string options = _logs.HasHiddenLevels || _logs.Collapse ? "筛选中" : "筛选与选项";
            if (_theme.Button(new Rect(optionsX, y, 112, 30), options, ButtonKind.Section,
                selected: _showOptions, ink: _logs.HasHiddenLevels || _logs.Collapse ? SelectedText : Text))
            {
                _showOptions = !_showOptions;
            }
            string pause = _logs.Paused ? $"恢复 +{_logs.Arrivals}" : "暂停滚动";
            if (_theme.Button(new Rect(pauseX, y, pauseWidth, 30), pause, selected: _logs.Paused))
            {
                _logs.SetPaused(!_logs.Paused);
            }
            if (_theme.Button(new Rect(right - 58, y, 58, 30), "清空", enabled: frame.Source.Entries.Count > 0))
            {
                History.Clear();
                ResetLogView(keepFrame: true);
                return;
            }

            float statusX = optionsX + 116;
            string status = _logs.SelectionExpired ? "所选日志已淘汰    " + _logStatus :
                _logs.SelectionFiltered ? "所选日志已筛除    " + _logStatus : _logStatus;
            if (status.Length > 0)
            {
                if (pauseX - statusX < 320)
                {
                    y += 32;
                    statusX = x;
                }
                _theme.Label(new Rect(statusX, y, right - statusX, 30), status, Warning, small: true);
            }
            y += 36;
            if (_showOptions)
            {
                y = DrawLogOptions(x, y, w);
            }
            area.yMin = y;
            var panes = DebuggerLayout.LogPanes(area, _logs.IsDetailOpen);
            if (panes.list.width > 0)
            {
                DrawRows(panes.list, frame);
            }
            if (panes.detail.width > 0)
            {
                DrawDetail(panes.detail);
            }
            if (Event.current.type == EventType.Repaint)
            {
                _logs.MarkPainted(frame);
            }
        }

        private float DrawLogOptions(float x, float y, float width)
        {
            float step = Mathf.Min(102, width / Levels.Length);
            for (int i = 0; i < Levels.Length; i++)
            {
                var type = Levels[i];
                if (_theme.Button(new Rect(x + i * step, y, step - 2, 30), _levelLabels[i],
                    ButtonKind.Toggle, selected: _logs.IsIncluded(type), ink: Level(type).color))
                {
                    _logs.Toggle(type);
                }
            }
            bool wrap = width < 766;
            float left = wrap ? x : x + step * Levels.Length + 12;
            if (wrap)
            {
                y += 34;
            }
            if (_theme.Button(new Rect(left, y, 118, 30), "折叠重复日志", ButtonKind.Toggle, selected: _logs.Collapse))
            {
                _logs.Collapse = !_logs.Collapse;
            }
            if (_theme.Button(new Rect(left + 126, y, 118, 30), "采集错误栈", ButtonKind.Toggle, selected: _captureErrorStack))
            {
                _captureErrorStack = !_captureErrorStack;
                History.CaptureErrorStack = _captureErrorStack;
            }
            y += 32;
            _theme.Label(new Rect(x, y, width, 24), _logCounts, Muted, small: true);
            bool narrow = width < 490;
            _theme.Label(new Rect(narrow ? left + 250 : x + 300, narrow ? y - 30 : y, 180, 24),
                _loggingStatus, Muted, small: true);
            return y + 29;
        }

        private void DrawRows(Rect area, DebuggerLogView.Frame frame)
        {
            Fill(area, Surface);
            const float Header = 27;
            bool showTime = area.width > 410;
            float levelX = area.x + (showTime ? 108 : 10);
            Fill(new Rect(area.x, area.y, area.width, Header), Panel);
            if (showTime)
            {
                _theme.Label(new Rect(area.x + 10, area.y, 96, Header), "时间 (UTC)", Muted, small: true);
            }
            _theme.Label(new Rect(levelX, area.y, 42, Header), "级别", Muted, small: true);
            _theme.Label(new Rect(levelX + 43, area.y, area.xMax - levelX - 46, Header), "内容", Muted, small: true);
            Fill(new Rect(area.x, area.y + Header - 1, area.width, 1), Line);
            area.yMin += Header;
            if (frame.RowCount == 0)
            {
                if (_pressedSequence != 0)
                {
                    ReleasePointer();
                    _pressedSequence = 0;
                }
                _theme.Center(area, frame.Source.Entries.Count == 0 ? "暂无日志" : "筛选无结果，请调整条件", Muted);
                return;
            }

            int visibleCount = Mathf.Max(1, Mathf.FloorToInt(area.height / MinimumRowHeight));
            float rowHeight = area.height / visibleCount;
            float maximum = Mathf.Max(0, frame.RowCount - visibleCount);
            _logScroll = _logs.Paused ? Mathf.Clamp(_logScroll, 0, maximum) : maximum;
            HandleLogPointer(area, frame, maximum, rowHeight);
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }
            GUI.BeginGroup(area);
            try
            {
                int first = (int)_logScroll;
                for (int i = first; i < frame.RowCount; i++)
                {
                    float y = (i - _logScroll) * rowHeight;
                    if (y >= area.height)
                    {
                        break;
                    }
                    var row = frame[i];
                    ref var visible = ref _visibleRows[i % _visibleRows.Length];
                    if (visible.sequence != row.Entry.Sequence)
                    {
                        string message = row.Entry.Message;
                        if (message.Length > 180)
                        {
                            message = message.Substring(0, char.IsHighSurrogate(message[179]) ? 179 : 180) + "…";
                        }
                        visible.sequence = row.Entry.Sequence;
                        visible.time ??= new GUIContent();
                        visible.preview ??= new GUIContent();
                        visible.time.text = row.Entry.TimestampUtc.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
                        visible.preview.text = message.Replace('\r', ' ').Replace('\n', ' ');
                    }
                    var rect = new Rect(0, y, area.width, rowHeight);
                    bool selected = _logs.Selected?.Sequence == row.Entry.Sequence;
                    var (label, color) = Level(row.Entry.Type);
                    if (selected || rect.Contains(Event.current.mousePosition))
                    {
                        Fill(rect, selected ? Selected : Hover);
                    }
                    else if (i % 2 == 0)
                    {
                        Fill(rect, Stripe);
                    }
                    if (selected)
                    {
                        Fill(new Rect(0, y, 3, rowHeight), Accent, 1);
                    }
                    float left = 10;
                    if (showTime)
                    {
                        _theme.Label(new Rect(left, y, 96, rowHeight), visible.time, Muted, small: true);
                        left += 98;
                    }
                    _theme.Label(new Rect(left, y, 42, rowHeight), label, color, small: true);
                    left += 43;
                    float end = area.width - 12;
                    if (row.Count > 1)
                    {
                        end -= 42;
                        _theme.Center(new Rect(end, y, 42, rowHeight), "×" + row.Count, Accent);
                    }
                    _theme.Label(new Rect(left, y, end - left, rowHeight), visible.preview, Text);
                }
                if (maximum > 0)
                {
                    float thumb = Mathf.Max(22, area.height * visibleCount / frame.RowCount);
                    Fill(new Rect(area.width - 6, _logScroll / maximum * (area.height - thumb), 5, thumb), Muted, 2);
                }
            }
            finally
            {
                GUI.EndGroup();
            }
        }

        private void HandleLogPointer(Rect area, DebuggerLogView.Frame frame, float maximum, float rowHeight)
        {
            int id = GUIUtility.GetControlID(FocusType.Passive, area);
            var evt = Event.current;
            bool inside = area.Contains(_windowPointer);
            int row = Mathf.FloorToInt(_logScroll + (_windowPointer.y - area.y) / rowHeight);
            long sequence = inside && row >= 0 && row < frame.RowCount ? frame[row].Entry.Sequence : 0;
            switch (evt.GetTypeForControl(id))
            {
                case EventType.ScrollWheel when inside && maximum > 0:
                    _logs.SetPaused(true);
                    _logScroll = Mathf.Clamp(_logScroll + evt.delta.y, 0, maximum);
                    evt.Use();
                    break;
                case EventType.MouseDown when inside && evt.button == 0:
                    GUI.FocusControl(null);
                    GUIUtility.hotControl = _pointer = id;
                    _dragOrigin = _windowPointer;
                    _scrollOrigin = _logScroll;
                    _pressedSequence = sequence;
                    _dragged = false;
                    evt.Use();
                    break;
                case EventType.MouseDrag when GUIUtility.hotControl == id:
                    _dragged |= (_dragOrigin - _windowPointer).sqrMagnitude > 16;
                    if (_dragged)
                    {
                        _logs.SetPaused(true);
                        _logScroll = Mathf.Clamp(_scrollOrigin + (_dragOrigin.y - _windowPointer.y) / rowHeight, 0, maximum);
                    }
                    evt.Use();
                    break;
                case EventType.MouseUp when GUIUtility.hotControl == id:
                    ReleasePointer();
                    if (!_dragged && sequence > 0 && sequence == _pressedSequence && History.Contains(sequence))
                    {
                        _logs.Select(row);
                    }
                    _pressedSequence = 0;
                    evt.Use();
                    break;
            }
        }

        private void DrawDetail(Rect area)
        {
            Fill(area, Surface);
            Fill(new Rect(area.x, area.y, area.width, 1), Line);
            if (!(_logs.Selected is LogEntry entry))
            {
                return;
            }
            if (_detailSequence != entry.Sequence)
            {
                _showStack = false;
            }
            var (label, color) = Level(entry.Type);
            bool small = area.width < 370;
            bool truncated = entry.IsMessageTruncated || entry.IsStackTruncated;
            if (_theme.Button(new Rect(area.xMax - 94, area.y + 6, 86, 30),
                DebuggerLayout.UseSinglePane(_window.width - 32) ? "返回列表" : "收起详情"))
            {
                _logs.CloseDetail();
                _releaseFocus = true;
                return;
            }
            float textWidth = area.width - (truncated ? 168 : 110);
            string header = small ? $"{label}  #{entry.Sequence}" : $"{label}  #{entry.Sequence}   ·   线程 {entry.ThreadId}";
            _theme.Label(new Rect(area.x + 10, area.y + 4, textWidth, 27), header, color, small);
            if (truncated)
            {
                _theme.Label(new Rect(area.xMax - 154, area.y + 4, 56, 27), "已截断", Warning, small: true);
            }
            string stamp = entry.TimestampUtc.ToString(small ? "HH:mm:ss.fff 'UTC'" : "yyyy-MM-dd HH:mm:ss.fff 'UTC'",
                CultureInfo.InvariantCulture);
            _theme.Label(new Rect(area.x + 10, area.y + 30, area.width - 20, 24), stamp, Muted, small: true);
            bool eligible = History.Contains(entry.Sequence) && ReferenceEquals(LoggerManager.Current, History.Session);
            Fill(new Rect(area.x, area.yMax - 45, area.width, 1), Line);
            if (_theme.Button(new Rect(area.xMax - 123, area.yMax - 38, 114, 30),
                "复制选中详情", enabled: eligible))
            {
                Prompt(ShareAction.CopySelection);
                return;
            }
            if (entry.StackTrace.Length > 0 &&
                _theme.Button(new Rect(area.x + 6, area.yMax - 38, 138, 30), _showStack ? "返回正文" : "观察时调用栈",
                    ButtonKind.Section, selected: _showStack))
            {
                _showStack = !_showStack;
                if (_showStack)
                {
                    _messageScroll = _detailScroll;
                }
                _detailScroll = _showStack ? Vector2.zero : _messageScroll;
                _detail = null;
            }
            var viewport = new Rect(area.x + 6, area.y + 57, area.width - 12, area.height - 104);
            if (_detail == null || _detailSequence != entry.Sequence || _compactDetail != small)
            {
                if (_detailSequence != entry.Sequence)
                {
                    _detailScroll = Vector2.zero;
                }
                _detailSequence = entry.Sequence;
                _compactDetail = small;
                string suffix = entry.StackTrace.Length > 0 ? "" :
                    entry.Type == LogType.Exception ? "\n\n异常文本含原异常提供的信息" : "\n\n未采集观察栈";
                string metadata = small ? $"{entry.TimestampUtc:yyyy-MM-dd}   ·   线程 {entry.ThreadId}\n\n" : "";
                _detail = _showStack ? "观察时调用栈\n" + entry.StackTrace : metadata + entry.Message + suffix;
                _detailWidth = 0;
            }
            float width = viewport.width - 18;
            if (_detailWidth != width)
            {
                _detailWidth = width;
                _detailHeight = _theme.Details.CalcHeight(new GUIContent(_detail), width);
            }
            _detailScroll = GUI.BeginScrollView(viewport, _detailScroll, new Rect(0, 0, width, _detailHeight));
            try
            {
                // 保留选择与系统复制。忽略编辑结果，记录本身始终只读。
                GUI.TextArea(new Rect(0, 0, width, _detailHeight), _detail, _theme.Details);
            }
            finally
            {
                GUI.EndScrollView();
            }
        }
    }
}
#endif
