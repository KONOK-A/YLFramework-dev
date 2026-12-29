#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System.Collections.Generic;
using YLFramework.Logging;

namespace YLFramework.Diagnostics
{
    internal enum ShareAction
    {
        CopySelection,
        CopyMatches,
        ExportMatches
    }

    // 发起时只制作一次文本。确认时不再读取活跃日志，也不会把新快照混入旧报告。
    internal sealed class DebuggerConfirmation
    {
        private readonly LogHistory _origin;
        private readonly int _clearVersion;
        private readonly int _logRevision;
        private readonly int _resourceRevision;
        private string _text;

        internal readonly ShareAction Action;
        internal readonly int Count;
        internal readonly long First;
        internal readonly long Last;

        private DebuggerConfirmation(ShareAction action, LogHistory history, DebuggerLogView logs,
            DebuggerResourceView resources, IReadOnlyList<LogEntry> entries, string text)
        {
            Action = action;
            Count = entries.Count;
            First = entries[0].Sequence;
            Last = entries[Count - 1].Sequence;
            _origin = history;
            _clearVersion = history.ClearVersion;
            _logRevision = logs.Revision;
            _resourceRevision = resources.Revision;
            _text = text;
        }

        internal static DebuggerConfirmation Prepare(ShareAction action, LogHistory history,
            DebuggerLogView logs, DebuggerResourceView resources, DebuggerSystemView system)
        {
            var frame = logs.Displayed;
            if (history == null || frame == null)
            {
                return null;
            }

            IReadOnlyList<LogEntry> entries = frame.Matches;
            if (action == ShareAction.CopySelection)
            {
                if (!(logs.Selected is LogEntry entry))
                {
                    return null;
                }
                entries = new[] { entry };
            }
            // 同一绑定按序淘汰，最早一条仍在即可覆盖整个筛选范围。
            if (entries.Count == 0 || !history.Contains(entries[0].Sequence))
            {
                return null;
            }

            string text = DebuggerReport.Details(entries);
            if (action == ShareAction.ExportMatches)
            {
                text = DebuggerReport.Summary(system, frame.Source, resources.Selected) + "\n\n筛选日志（含原文）\n" + text;
            }
            return new DebuggerConfirmation(action, history, logs, resources, entries, text);
        }

        internal bool TryTake(LogHistory history, DebuggerLogView logs, DebuggerResourceView resources, out string text)
        {
            bool valid = _origin == history && _clearVersion == _origin.ClearVersion &&
                _logRevision == logs.Revision && _resourceRevision == resources.Revision;
            text = valid ? _text : null;
            Cancel();
            return text != null;
        }

        internal void Cancel() => _text = null;
    }
}
#endif
