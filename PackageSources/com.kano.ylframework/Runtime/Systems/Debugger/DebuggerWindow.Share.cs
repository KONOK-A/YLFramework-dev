#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.IO;
using UnityEngine;
using YLFramework.Logging;
using static YLFramework.Diagnostics.DebuggerTheme;

namespace YLFramework.Diagnostics
{
    internal sealed partial class DebuggerWindow
    {
        private bool _sharing;
        private bool _showOriginal;
        private DebuggerConfirmation _pending;
        private string _notice;
        private bool _succeeded;
        private Vector2 _noticeScroll;

        private void EndShare()
        {
            _sharing = false;
            _showOriginal = false;
            _releaseFocus = true;
            _pending?.Cancel();
            _pending = null;
            _notice = null;
            _noticeScroll = Vector2.zero;
        }

        private void Prompt(ShareAction action)
        {
            _sharing = true;
            _releaseFocus = true;
            _pending = DebuggerConfirmation.Prepare(action, History, _logs, ResourceView, SystemView);
            if (_pending == null)
            {
                _succeeded = false;
                _notice = "日志已失效，请返回列表重新选择";
            }
        }

        private void Confirm()
        {
            var request = _pending;
            _pending = null;
            if (request == null || !ReferenceEquals(LoggerManager.Current, History?.Session) ||
                !request.TryTake(History, _logs, ResourceView, out string text))
            {
                _succeeded = false;
                _notice = "当前选择已变化，请重新确认";
                return;
            }
            if (request.Action == ShareAction.ExportMatches)
            {
                SaveReport(text);
            }
            else
            {
                Copy(text);
            }
        }

        private void Copy(string text)
        {
            _succeeded = DebuggerReport.TryCopyToClipboard(text, out _notice);
        }

        private void SaveReport(string text)
        {
            string root = Application.persistentDataPath;
            string directory = string.IsNullOrEmpty(root) ? null : Path.Combine(root, "YLFramework", "Diagnostics");
            WriteReport(directory, text);
        }

        private void WriteReport(string directory, string text)
        {
            _succeeded = DebuggerReport.TrySave(directory, text, DateTime.UtcNow, out _notice);
        }

        private void DrawShare(Rect area)
        {
            var evt = Event.current;
            if (!Application.isMobilePlatform && evt.type == EventType.KeyDown && evt.keyCode == KeyCode.Escape)
            {
                EndShare();
                evt.Use();
                return;
            }

            float width = Mathf.Min(508, area.width);
            float panelHeight = _notice == null && _pending == null && !_showOriginal ? 178 : 284;
            float x = area.center.x - width / 2;
            float y = area.center.y - panelHeight / 2;
            Box(new Rect(x, y, width, panelHeight), Panel, ControlLine, 6);
            x += 18;
            width -= 36;
            y += 14;
            float half = (width - 8) / 2;
            var back = new Rect(x, y + 218, half, 32);
            var accept = new Rect(x + half + 8, y + 218, half, 32);
            if (_notice != null)
            {
                _theme.Label(new Rect(x, y, width, 35), _succeeded ? "操作完成" : "未完成",
                    _succeeded ? Success : Error);
                Fill(new Rect(x, y + 39, width, 1), Line);
                float height = Mathf.Max(57, _theme.Details.CalcHeight(new GUIContent(_notice), width - 24));
                _noticeScroll = GUI.BeginScrollView(new Rect(x, y + 48, width, 144), _noticeScroll,
                    new Rect(0, 0, width - 24, height));
                try
                {
                    GUI.TextArea(new Rect(0, 0, width - 24, height), _notice, _theme.Details);
                }
                finally
                {
                    GUI.EndScrollView();
                }
                if (_theme.Button(accept, "返回", ButtonKind.Primary))
                {
                    EndShare();
                }
                return;
            }
            if (_pending != null)
            {
                bool export = _pending.Action == ShareAction.ExportMatches;
                string title = _pending.Action switch
                {
                    ShareAction.CopySelection => "确认复制选中详情",
                    ShareAction.CopyMatches => "确认复制筛选日志",
                    _ => "确认导出含日志的报告"
                };
                _theme.Heading(new Rect(x, y, width, 32), title);
                Fill(new Rect(x, y + 39, width, 1), Line);
                string range = _pending.Count == 1 ? $"#{_pending.First}" : $"#{_pending.First} ～ #{_pending.Last}";
                _theme.Label(new Rect(x, y + 49, width, 30), $"已固定 {_pending.Count} 条   ·   {range}", SelectedText);
                _theme.Label(new Rect(x, y + 82, width, 28), "仅包含确认前选定的日志，后续新增不会写入。", Muted);
                Fill(new Rect(x, y + 123, width, 68), WarningSurface, 5);
                _theme.Label(new Rect(x + 10, y + 130, width - 20, 25), "原文和调用栈可能含路径、账号等敏感信息。", Warning);
                _theme.Label(new Rect(x + 10, y + 155, width - 20, 25), "请核对分享范围，或取消后改用脱敏摘要。", Text);
                if (_theme.Button(back, "取消"))
                {
                    EndShare();
                    return;
                }
                if (_theme.Button(accept, export ? "确认导出" : "确认复制", ButtonKind.Primary))
                {
                    Confirm();
                }
                return;
            }

            var matches = _logs.Displayed?.Matches;
            bool canUseLog = History != null && ReferenceEquals(History.Session, LoggerManager.Current);
            bool hasRows = canUseLog && matches?.Count > 0 && History.Contains(matches[0].Sequence);
            bool hasSelection = canUseLog && _logs.Selected.HasValue && History.Contains(_logs.Selected.Value.Sequence);
            _theme.Heading(new Rect(x, y, width, 32), "脱敏摘要");
            _theme.Label(new Rect(x, y + 30, width, 26), "仅含版本、性能和计数，不含正文、资源键或持有者。", Muted, small: true);
            if (_theme.Button(new Rect(x, y + 65, half, 32), "导出脱敏报告", ButtonKind.Primary))
            {
                SaveReport(DebuggerReport.Summary(SystemView, History?.Read(), ResourceView.Selected));
            }
            if (_theme.Button(new Rect(x + half + 8, y + 65, half, 32), "复制脱敏摘要"))
            {
                Copy(DebuggerReport.Summary(SystemView, History?.Read(), ResourceView.Selected));
            }
            Fill(new Rect(x, y + 110, width, 1), Line);
            var original = new Rect(x, y + 115, width, 32);
            if (!hasRows && !hasSelection)
            {
                _theme.Label(original, canUseLog ? "没有可分享的日志，请返回日志页检查筛选" : "未启用 Logging，可先导出脱敏报告", Muted);
                return;
            }
            if (_theme.Button(original, "含日志原文和调用栈，需确认", ButtonKind.Section,
                selected: _showOriginal, ink: Warning))
            {
                _showOriginal = !_showOriginal;
                return;
            }
            if (!_showOriginal)
            {
                return;
            }
            // 原文操作与下一页的确认按钮错开，连续点击同一点不能代替确认。
            if (hasRows && _theme.Button(new Rect(x, y + 155, half, 32), "导出含日志报告"))
            {
                Prompt(ShareAction.ExportMatches);
                return;
            }
            if (hasRows && _theme.Button(new Rect(x + half + 8, y + 155, half, 32), "复制筛选日志"))
            {
                Prompt(ShareAction.CopyMatches);
                return;
            }
            if (hasSelection && _theme.Button(back, "复制选中详情"))
            {
                Prompt(ShareAction.CopySelection);
                return;
            }
            if (_theme.Button(accept, "返回"))
            {
                EndShare();
            }
        }
    }
}
#endif
