#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using YLFramework.Logging;

namespace YLFramework.Tests.Logging
{
    public sealed class LogHistoryTests
    {
        private sealed class Sink : ILogHandler
        {
            internal int Calls;

            public void LogException(Exception exception, UnityEngine.Object context) => Calls++;

            public void LogFormat(LogType type, UnityEngine.Object context, string format, params object[] args) => Calls++;
        }

        private static LoggerSession CreateSession() => new(new Sink(), new LoggerOptions());

        [Test]
        public void TextBudgetEvictsOldestAndClearingNeverReusesASelection()
        {
            using var session = CreateSession();
            using var history = new LogHistory(session);
            var full = new string('中', 16384);
            for (int i = 0; i < 65; i++)
            {
                session.LogFormat(LogType.Log, null, "{0}", full);
            }

            var previous = history.Read();
            Assert.That(previous.Entries.Count, Is.EqualTo(64));
            Assert.That(previous.TextBytes, Is.EqualTo(2 * 1024 * 1024));
            Assert.That(previous.Evicted, Is.EqualTo(1));
            Assert.That(previous.Entries[0].IsMessageTruncated, Is.False);
            Assert.That(history.Contains(1), Is.False);
            Assert.That(history.Contains(2), Is.True);
            history.Clear();
            Assert.That(history.Read().TextBytes, Is.Zero);
            Assert.That(history.Read().Evicted, Is.Zero);
            Assert.That(history.Read().Entries, Is.Empty);
            session.LogFormat(LogType.Warning, null, "new");
            Assert.That(history.Contains(2), Is.False);
            Assert.That(history.Read().Entries.Single().Sequence, Is.EqualTo(66));
            Assert.That(previous.Entries[0].Sequence, Is.EqualTo(2));
        }

        [Test]
        public void TruncationIsFieldSpecificAndPreservesSurrogatePairs()
        {
            string marker = "…[已截断]";
            string text = new string('x', 16384 - marker.Length - 1) + "🎮" + new string('z', 32);
            var entry = new LogEntry(1, LogType.Assert, text, marker);
            Assert.That(entry.IsMessageTruncated, Is.True);
            Assert.That(entry.IsStackTruncated, Is.False);
            Assert.That(entry.Message.Length, Is.EqualTo(16383));
            Assert.That(entry.Message, Does.EndWith("x" + marker));
            var stack = new LogEntry(2, LogType.Error, null, text);
            Assert.That(stack.IsMessageTruncated, Is.False);
            Assert.That(stack.IsStackTruncated, Is.True);
            Assert.That(stack.StackTrace, Is.EqualTo(entry.Message));
            Assert.That(stack.TextBytes, Is.EqualTo(32766));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void FirstWorkerErrorUsesTheInitialStackPolicy(bool captureErrorStack)
        {
            using var session = CreateSession();
            using var history = new LogHistory(session, captureErrorStack);
            var writer = Task.Run(() => session.LogFormat(LogType.Error, null, "first"));
            Assert.That(writer.Wait(5000), Is.True, "首条工作线程日志未按时完成。");
            var entry = history.Read().Entries.Single();
            Assert.That(entry.StackTrace.Length > 0, Is.EqualTo(captureErrorStack));
        }

        [Test]
        public void CapturesAllFiveTypesIndependentlyOfFiltersAndDistinguishesObservedStacks()
        {
            var sink = new Sink();
            using var session = new LoggerSession(sink, new LoggerOptions
            {
                ConsoleFilter = new Dictionary<LogType, bool>()
            });
            using var history = new LogHistory(session);
            session.LogFormat(LogType.Error, null, "default");
            history.CaptureErrorStack = true;
            foreach (var type in new[] { LogType.Log, LogType.Warning, LogType.Assert, LogType.Error })
            {
                session.LogFormat(type, null, "{0}", type);
            }
            var error = new InvalidOperationException("synthetic");
            session.LogException(error, null);
            var entries = history.Read().Entries;
            Assert.That(entries.Select(e => e.Type), Is.EqualTo(new[]
            {
                LogType.Error, LogType.Log, LogType.Warning, LogType.Assert, LogType.Error, LogType.Exception
            }));
            Assert.That(entries.Take(3).All(e => e.StackTrace.Length == 0), Is.True);
            Assert.That(entries[3].StackTrace, Is.Not.Empty);
            Assert.That(entries[4].StackTrace, Is.Not.Empty);
            Assert.That(entries[5].Message, Is.EqualTo(error.ToString()));
            Assert.That(entries[5].StackTrace, Is.Empty);
            Assert.That(entries[5].TimestampUtc.Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(sink.Calls, Is.Zero);
            Assert.That(session.LastError, Is.Null);
            Assert.That(session.LogFilePath, Is.Null);
        }

        [Test]
        public void ListenerSnapshotCannotDeliverOldMessagesAfterRebinding()
        {
            using var session = CreateSession();
            LogHistory previous = null;
            LogHistory current = null;
            session.OnLogEvent += (_, message) =>
            {
                if (message == "before")
                {
                    previous.Dispose();
                    current = new LogHistory(session);
                }
            };
            using (previous = new LogHistory(session))
            {
                session.LogFormat(LogType.Log, null, "before");
                using (current)
                {
                    Assert.That(current.Read().Entries, Is.Empty);
                    Assert.That(previous.Read().Entries, Is.Empty);
                    session.LogFormat(LogType.Log, null, "after");
                    Assert.That(current.Read().Entries.Single().Message, Is.EqualTo("after"));
                    Assert.That(session.LastError, Is.Null);
                }
            }
        }

        [Test]
        public void ConcurrentWritersHaveOrderedSequencesAndCanFinishWhileUnsubscribing()
        {
            using var session = CreateSession();
            using var history = new LogHistory(session);
            int mainThread = Thread.CurrentThread.ManagedThreadId;
            var producers = Enumerable.Range(0, 4).Select(index => Task.Run(() =>
            {
                for (int i = 0; i < 150; i++)
                {
                    session.LogFormat(LogType.Log, null, "{0}/{1}", index, i);
                }
            })).ToArray();
            Assert.That(Task.WaitAll(producers, 5000), Is.True);
            var entries = history.Read().Entries;
            Assert.That(entries.Select(e => e.Sequence), Is.EqualTo(Enumerable.Range(89, 512).Select(i => (long)i)));
            Assert.That(entries.All(e => e.ThreadId != mainThread), Is.True);

            using var started = new ManualResetEventSlim();
            var writer = Task.Run(() =>
            {
                started.Set();
                for (int i = 0; i < 512; i++)
                {
                    session.LogFormat(LogType.Log, null, "concurrent");
                }
            });
            Assert.That(started.Wait(5000), Is.True);
            Assert.That(Task.WaitAll(new[] { writer, Task.Run(history.Dispose) }, 5000), Is.True);
            Assert.That(history.Read().Entries, Is.Empty);
            Assert.That(session.LastError, Is.Null);
        }
    }
}
#endif
