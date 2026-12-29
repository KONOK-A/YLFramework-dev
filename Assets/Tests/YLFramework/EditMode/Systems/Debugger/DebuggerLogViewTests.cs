#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using YLFramework.Diagnostics;
using YLFramework.Logging;

namespace YLFramework.Tests.Diagnostics
{
    public sealed class DebuggerLogViewTests
    {
        [Test]
        public void ClosingDetailKeepsThePaintedSelectionUntilFilteredOrReset()
        {
            var view = new DebuggerLogView();
            var source = new LogHistorySnapshot(new[] { new LogEntry(7, LogType.Error, "test", "") }, 0, 7, 8);
            var frame = view.Layout(source);
            view.MarkPainted(frame);
            Assert.That(view.IsDetailOpen, Is.False);
            view.Select(0);
            Assert.That(view.IsDetailOpen, Is.True);
            view.CloseDetail();
            Assert.That(view.Selected?.Sequence, Is.EqualTo(7));
            Assert.That(view.Displayed, Is.SameAs(frame));
            Assert.That(view.IsDetailOpen, Is.False);
            view.Select(0);
            view.Toggle(LogType.Error);
            view.Layout(source);
            Assert.That(view.IsDetailOpen, Is.False);
            Assert.That(view.SelectionFiltered, Is.True);
            Assert.That(view.HasHiddenLevels, Is.True);
            view.Reset();
            Assert.That(view.SelectionFiltered, Is.False);
        }

        [Test]
        public void CollapseKeepsAllOriginalRecordsAndSeparatesTruncatedFields()
        {
            string prefix = new string('x', 16384);
            var source = new LogHistorySnapshot(new[]
            {
                new LogEntry(1, LogType.Error, "line\nTwo", "Stack"),
                new LogEntry(2, LogType.Warning, "line\nTwo", "Stack"),
                new LogEntry(3, LogType.Error, "line\nTwo", "other"),
                new LogEntry(4, LogType.Error, "line\nTwo", "Stack"),
                new LogEntry(5, LogType.Error, prefix + "a", ""),
                new LogEntry(6, LogType.Error, prefix + "b", ""),
                new LogEntry(7, LogType.Error, "same", prefix + "a"),
                new LogEntry(8, LogType.Error, "same", prefix + "b")
            }, 0, 8, 0);
            var view = new DebuggerLogView { Collapse = true };
            var rows = view.Layout(source);
            Assert.That(view.Layout(source), Is.SameAs(rows));
            Assert.That(rows.RowCount, Is.EqualTo(7));
            Assert.That(rows[0].Count, Is.EqualTo(2));
            Assert.That(rows.Matches.Count, Is.EqualTo(8));
            Assert.That(rows.Count(LogType.Error), Is.EqualTo(7));
            view.Search = "LINE\ntwo";
            view.Toggle(LogType.Warning);
            var filtered = view.Layout(source);
            Assert.That(filtered.RowCount, Is.EqualTo(2));
            Assert.That(filtered.Matches.Select(entry => entry.Sequence), Is.EqualTo(new long[] { 1, 3, 4 }));
            view.Search = "sTaCk";
            Assert.That(view.Layout(source).Matches.Count, Is.EqualTo(2));
            view.Collapse = false;
            Assert.That(view.Layout(source).RowCount, Is.EqualTo(2));
            Assert.That(rows.RowCount, Is.EqualTo(7));
        }

        [Test]
        public void SelectionCannotFollowReusedRowAndPauseTracksNewMessagesPastEviction()
        {
            var original = new LogHistorySnapshot(new[] { new LogEntry(1, LogType.Log, "first", "") }, 0, 1, 10);
            var view = new DebuggerLogView();
            var frame = view.Layout(original);
            view.Select(0);
            view.SetPaused(true);
            var next = new LogHistorySnapshot(new[] { new LogEntry(519, LogType.Log, "different", "") }, 518, 519, 18);
            Assert.That(frame[0].Entry.Message, Is.EqualTo("first"));
            Assert.That(view.Selected?.Sequence, Is.EqualTo(1));
            view.Layout(next);
            Assert.That(view.Selected, Is.Null);
            Assert.That(view.SelectionExpired, Is.True);
            Assert.That(view.Arrivals, Is.EqualTo(518));
            view.SetPaused(false);
            Assert.That(view.Arrivals, Is.Zero);
            view.Select(0);
            Assert.That(view.Selected?.Message, Is.EqualTo("different"));
            view.Toggle(LogType.Log);
            Assert.That(view.Layout(next).RowCount, Is.Zero);
            Assert.That(view.Selected, Is.Null);
            Assert.That(view.SelectionExpired, Is.False);
            view.Reset();
            Assert.That(view.Selected, Is.Null);
            Assert.That(view.Paused, Is.False);
        }
    }
}
#endif
