#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using UnityEngine;
using YLFramework.Logging;

namespace YLFramework.Diagnostics
{
    internal sealed class DebuggerLogView
    {
        internal readonly struct Row
        {
            internal readonly LogEntry Entry;
            internal readonly int Count;

            internal Row(Row first)
            {
                Entry = first.Entry;
                Count = first.Count + 1;
            }

            internal Row(LogEntry entry)
            {
                Entry = entry;
                Count = 1;
            }
        }

        // 同一轮 IMGUI 事件共用这份投影。原文列表供分享使用，折叠不改变其顺序。
        internal sealed class Frame
        {
            private readonly int[] _counts = new int[5];
            private readonly List<Row> _collapsed;
            internal readonly IReadOnlyList<LogEntry> Matches;
            internal readonly LogHistorySnapshot Source;

            internal int RowCount => _collapsed?.Count ?? Matches.Count;

            // 没有折叠时一条命中就是一行，无需每次为 512 条原文再建一份 Row 列表。
            internal Row this[int index] => _collapsed == null ? new Row(Matches[index]) : _collapsed[index];

            internal Frame(LogHistorySnapshot source, DebuggerLogView filter)
            {
                Source = source;
                // 默认视图直接复用只读原文。筛选后才需要单独的未折叠结果。
                bool filtered = filter._hiddenTypes != 0 || filter._search.Length > 0;
                _collapsed = filter.Collapse ? new List<Row>(source.Entries.Count) : null;
                var matches = filtered ? new List<LogEntry>() : null;
                var groups = filter.Collapse ? new Dictionary<(LogType, string, string), int>() : null;
                for (int i = 0; i < source.Entries.Count; i++)
                {
                    var entry = source.Entries[i];
                    if ((uint)entry.Type < _counts.Length)
                    {
                        _counts[(int)entry.Type]++;
                    }
                    if (filtered && !filter.Matches(entry))
                    {
                        continue;
                    }

                    matches?.Add(entry);
                    if (groups == null)
                    {
                        continue;
                    }

                    if (!entry.IsMessageTruncated && !entry.IsStackTruncated)
                    {
                        var key = (entry.Type, entry.Message, entry.StackTrace);
                        if (groups.TryGetValue(key, out int index))
                        {
                            _collapsed[index] = new Row(_collapsed[index]);
                            continue;
                        }
                        groups.Add(key, _collapsed.Count);
                    }
                    _collapsed.Add(new Row(entry));
                }
                Matches = matches?.AsReadOnly() ?? source.Entries;
            }

            internal int Count(LogType type) => _counts[(int)type];
        }

        private int _hiddenTypes;
        private string _search = string.Empty;
        private bool _collapse;
        private bool _dirty;
        private long _pausedAt;
        private Frame _frame;

        private Frame _painted;
        internal Frame Displayed => _dirty ? null : _painted;

        // 按下到松开之间可能已经进入下一次 Layout。分享范围只能来自实际画过的记录。
        internal void MarkPainted(Frame frame)
        {
            if (frame == _frame && !_dirty)
            {
                _painted = frame;
            }
        }

        internal int Revision { get; private set; }
        internal LogEntry? Selected { get; private set; }
        internal bool IsDetailOpen { get; private set; }
        internal bool HasHiddenLevels => _hiddenTypes != 0;
        internal bool SelectionFiltered { get; private set; }
        internal bool SelectionExpired { get; private set; }
        internal bool Paused { get; private set; }
        internal long Arrivals => Paused && _frame != null ? _frame.Source.LatestSequence - _pausedAt : 0;

        internal string Search
        {
            get => _search;
            set
            {
                if (_search != value)
                {
                    _search = value ?? string.Empty;
                    Revision++;
                    _dirty = true;
                }
            }
        }

        internal bool Collapse
        {
            get => _collapse;
            set
            {
                if (_collapse != value)
                {
                    _collapse = value;
                    Revision++;
                    _dirty = true;
                }
            }
        }

        internal bool IsIncluded(LogType type) => (_hiddenTypes & (1 << (int)type)) == 0;

        internal void Toggle(LogType type)
        {
            Revision++;
            _hiddenTypes ^= 1 << (int)type;
            _dirty = true;
        }

        private bool Matches(LogEntry entry) => IsIncluded(entry.Type) &&
            (_search.Length == 0 || entry.Message.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0 ||
             entry.StackTrace.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0);

        internal Frame Layout(LogHistorySnapshot source)
        {
            if (_frame?.Source == source && !_dirty)
            {
                return _frame;
            }

            _frame = new Frame(source, this);
            _dirty = false;
            if (Selected is LogEntry selected)
            {
                for (int i = 0; i < _frame.RowCount; i++)
                {
                    if (_frame[i].Entry.Sequence == selected.Sequence)
                    {
                        return _frame;
                    }
                }
                SelectionExpired = source.Entries.Count == 0 || source.Entries[0].Sequence > selected.Sequence;
                SelectionFiltered = !SelectionExpired;
                Selected = null;
                CloseDetail();
            }
            return _frame;
        }

        internal void Select(int index)
        {
            Revision++;
            Selected = _frame[index].Entry;
            IsDetailOpen = true;
            SelectionFiltered = false;
            SelectionExpired = false;
        }

        internal void CloseDetail() => IsDetailOpen = false;

        internal void SetPaused(bool paused)
        {
            if (paused == Paused)
            {
                return;
            }
            Paused = paused;
            _pausedAt = _frame?.Source.LatestSequence ?? 0;
        }

        internal void Reset()
        {
            Revision++;
            Selected = null;
            CloseDetail();
            SelectionFiltered = false;
            SelectionExpired = false;
            Paused = false;
            _frame = null;
            _painted = null;
        }
    }
}
#endif
