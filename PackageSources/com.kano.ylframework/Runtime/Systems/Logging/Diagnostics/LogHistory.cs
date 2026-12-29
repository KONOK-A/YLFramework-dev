#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Logging
{
    internal sealed class LogHistorySnapshot
    {
        internal readonly IReadOnlyList<LogEntry> Entries;
        internal readonly long Evicted;
        internal readonly long LatestSequence;
        internal readonly int TextBytes;

        internal LogHistorySnapshot(LogEntry[] entries, long evicted, long latestSequence, int textBytes)
        {
            Entries = Array.AsReadOnly(entries);
            Evicted = evicted;
            LatestSequence = latestSequence;
            TextBytes = textBytes;
        }
    }

    // 一份历史只订阅一次会话。退订前已经取得的委托快照只能到达这份历史。
    internal sealed class LogHistory : IDisposable
    {
        private const int Capacity = 512;
        private const int MaxTextBytes = 2 * 1024 * 1024;
        private readonly object _gate = new();
        private readonly LogEntry[] _entries = new LogEntry[Capacity];
        private int _head;
        private int _count;
        private int _textBytes;
        private long _evicted;
        private long _sequence;
        private bool _isClosed;
        private volatile bool _captureErrorStack;
        private LogHistorySnapshot _snapshot;

        internal LoggerSession Session { get; }
        internal DateTime StartedUtc { get; }
        internal int ClearVersion { get; private set; }

        internal bool CaptureErrorStack
        {
            get => _captureErrorStack;
            set => _captureErrorStack = value;
        }

        internal LogHistory(LoggerSession session, bool captureErrorStack = false)
        {
            Session = session ?? throw new ArgumentNullException(nameof(session));
            StartedUtc = DateTime.UtcNow;
            // 订阅后其他线程即可投递第一条日志。
            _captureErrorStack = captureErrorStack;
            Session.OnLogEvent += HandleLog;
        }

        private void HandleLog(LogType type, string message)
        {
            // 事件已在 LoggerSession 的锁内。此处仅采集当前线程的托管信息。
            string stack = _captureErrorStack && (type == LogType.Error || type == LogType.Assert)
                ? Environment.StackTrace : string.Empty;
            lock (_gate)
            {
                if (_isClosed)
                {
                    return;
                }

                var entry = new LogEntry(++_sequence, type, message, stack);
                while (_count == Capacity || _textBytes + entry.TextBytes > MaxTextBytes)
                {
                    _textBytes -= _entries[_head].TextBytes;
                    _entries[_head] = default;
                    _head = (_head + 1) % Capacity;
                    _count--;
                    _evicted++;
                }
                _entries[(_head + _count) % Capacity] = entry;
                _textBytes += entry.TextBytes;
                _count++;
                _snapshot = null;
            }
        }

        internal LogHistorySnapshot Read()
        {
            lock (_gate)
            {
                if (_snapshot != null)
                {
                    return _snapshot;
                }

                var copy = new LogEntry[_count];
                int first = Math.Min(_count, Capacity - _head);
                Array.Copy(_entries, _head, copy, 0, first);
                Array.Copy(_entries, 0, copy, first, _count - first);
                _snapshot = new LogHistorySnapshot(copy, _evicted, _sequence, _textBytes);
                return _snapshot;
            }
        }

        internal bool Contains(long sequence)
        {
            lock (_gate)
            {
                return sequence > _sequence - _count && sequence <= _sequence;
            }
        }

        internal void Clear()
        {
            lock (_gate)
            {
                Reset();
            }
        }

        private void Reset()
        {
            // 清空后不复用序号，旧画面中的选区无法指向新日志。
            ClearVersion++;
            Array.Clear(_entries, 0, Capacity);
            _head = 0;
            _count = 0;
            _textBytes = 0;
            _evicted = 0;
            _snapshot = null;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_isClosed)
                {
                    return;
                }
                _isClosed = true;
                Reset();
            }
            // 退订会获取会话锁，必须放在历史锁外。
            Session.OnLogEvent -= HandleLog;
        }
    }
}
#endif
