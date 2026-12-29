#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Threading;
using UnityEngine;

namespace YLFramework.Logging
{
    internal readonly struct LogEntry
    {
        private const int MaxFieldLength = 16384;
        private const string TruncationMarker = "…[已截断]";

        internal readonly long Sequence;
        internal readonly DateTime TimestampUtc;
        internal readonly LogType Type;
        internal readonly string Message;
        internal readonly string StackTrace;
        internal readonly int ThreadId;
        internal readonly bool IsMessageTruncated;
        internal readonly bool IsStackTruncated;

        internal int TextBytes => (Message.Length + StackTrace.Length) * sizeof(char);

        internal LogEntry(long sequence, LogType type, string message, string stackTrace)
        {
            Sequence = sequence;
            TimestampUtc = DateTime.UtcNow;
            ThreadId = Thread.CurrentThread.ManagedThreadId;
            Type = type;
            Message = Limit(message, out IsMessageTruncated);
            StackTrace = Limit(stackTrace, out IsStackTruncated);
        }

        private static string Limit(string value, out bool truncated)
        {
            value ??= string.Empty;
            truncated = value.Length > MaxFieldLength;
            if (!truncated)
            {
                return value;
            }

            int length = MaxFieldLength - TruncationMarker.Length;
            if (char.IsHighSurrogate(value[length - 1]))
            {
                length--;
            }
            return value.Substring(0, length) + TruncationMarker;
        }
    }
}
#endif
