#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using YLFramework.Diagnostics;
using YLFramework.Logging;
using YLFramework.Resource;

namespace YLFramework.Tests.Diagnostics
{
    public sealed class DebuggerReportTests
    {
        private const string Marker = "private-synthetic-value";
        private LoggerSession _session;
        private LogHistory _history;
        private DebuggerLogView _view;
        private DebuggerResourceView _resources;
        private DebuggerSystemView _system;

        [SetUp]
        public void CreateSession()
        {
            _session = new LoggerSession(Debug.unityLogger.logHandler, new LoggerOptions
            {
                ConsoleFilter = new Dictionary<LogType, bool>()
            });
            _history = new LogHistory(_session);
            _view = new DebuggerLogView();
            _resources = new DebuggerResourceView();
            _system = new DebuggerSystemView();
            _system.Refresh();
        }

        [TearDown]
        public void Release()
        {
            _history.Dispose();
            _session.Dispose();
        }

        [Test]
        public void SummaryIsAnAllowlistEvenWithErrorsAndSensitiveResourceKeys()
        {
            var empty = DebuggerReport.Summary(_system, null, null);
            Assert.That(empty, Does.Contain("未启用 Logging").And.Contain("未采集"));
            Assert.That(DebuggerReport.Summary(_system, _history.Read(), null), Does.Contain("保留 0"));
            _session.LogFormat(LogType.Error, null, Marker);
            var resource = new ResourceDiagnosticsReport(ResourceSystemState.Ready, 0,
                leases: new[] { new ResourceLeaseDiagnostics(6, "Asset", "demo://" + Marker, Marker) },
                scopes: new[] { new ResourceScopeDiagnostics(Marker, false, 1, Marker) }, errors: new[] { Marker },
                drains: new[] { new ResourceDrainDiagnostics("Load", Marker, Marker) });
            string summary = DebuggerReport.Summary(_system, _history.Read(), resource);
            Assert.That(summary, Does.Not.Contain(Marker));
            Assert.That(summary, Does.Not.Contain("demo://"));
            Assert.That(summary, Does.Contain("错误 1").And.Contain("停止阻塞 尚未判定"));
            Assert.That(summary, Does.Contain("待归还句柄 1").And.Contain("清理错误 1"));
            Assert.That(!string.IsNullOrEmpty(_system.Graphics) && summary.Contains(_system.Graphics), Is.False);
            string player = ResourceDiagnosticsText.Summary(resource, localizedState: false);
            string editor = ResourceDiagnosticsText.Summary(resource, localizedState: true);
            Assert.That(player, Does.Contain("服务状态 Ready").And.Not.Contain(Marker));
            Assert.That(editor, Does.Contain("服务状态 可用").And.Not.Contain(Marker));
            Assert.That(editor, Is.EqualTo(player.Replace("服务状态 Ready", "服务状态 可用")));
            Assert.That(summary, Does.EndWith(player));
        }

        [TestCase("CopySelection", 1)]
        [TestCase("CopyMatches", 2)]
        [TestCase("ExportMatches", 2)]
        public void ConfirmationKeepsItsOriginalRangeWhenAllRowsAreEvicted(string operation, int count)
        {
            var action = (ShareAction)Enum.Parse(typeof(ShareAction), operation);
            _session.LogFormat(LogType.Log, null, "match 中文");
            _session.LogFormat(LogType.Log, null, Marker);
            _session.LogFormat(LogType.Log, null, "match 中文");
            _view.Search = "MATCH";
            _view.Collapse = true;
            _view.MarkPainted(_view.Layout(_history.Read()));
            _view.Select(0);
            var confirmation = DebuggerConfirmation.Prepare(action, _history, _view, _resources, _system);
            Assert.That(confirmation.Count, Is.EqualTo(count));
            for (int i = 0; i < 513; i++)
            {
                _session.LogFormat(LogType.Log, null, "match late " + Marker);
            }
            _view.MarkPainted(_view.Layout(_history.Read()));
            Assert.That(_view.Selected, Is.Null);
            Assert.That(confirmation.TryTake(_history, _view, _resources, out string text), Is.True);
            Assert.That(text, Does.Not.Contain(Marker));
            Assert.That(text.Split(new[] { "match 中文" }, StringSplitOptions.None).Length - 1, Is.EqualTo(count));
            Assert.That(confirmation.TryTake(_history, _view, _resources, out _), Is.False);
        }

        [TestCase("cancel")]
        [TestCase("clear")]
        [TestCase("filter")]
        [TestCase("session")]
        [TestCase("selection")]
        [TestCase("resource")]
        public void InvalidatedRequestCannotBeReused(string change)
        {
            _session.LogFormat(LogType.Warning, null, "original");
            _session.LogFormat(LogType.Warning, null, "another");
            _view.MarkPainted(_view.Layout(_history.Read()));
            _view.Select(0);
            var confirmation = DebuggerConfirmation.Prepare(ShareAction.CopySelection, _history, _view, _resources, _system);
            switch (change)
            {
                case "cancel":
                    confirmation.Cancel();
                    break;
                case "clear":
                    _history.Clear();
                    break;
                case "filter":
                    _view.Search = "another";
                    break;
                case "session":
                    _history.Dispose();
                    _history = new LogHistory(_session);
                    break;
                case "selection":
                    _view.Select(1);
                    break;
                case "resource":
                    var report = new ResourceDiagnosticsReport(ResourceSystemState.Ready, work: 0);
                    _resources.Record(report, Array.Empty<ResourceDiagnosticsReport>());
                    break;
            }
            Assert.That(confirmation.TryTake(_history, _view, _resources, out string text), Is.False);
            Assert.That(text, Is.Null);
        }

        [Test]
        public void OnlyAnActualResourceChangeInvalidatesThePendingExport()
        {
            var before = new ResourceDiagnosticsReport(ResourceSystemState.Ready, work: 4);
            var latest = new ResourceDiagnosticsReport(ResourceSystemState.ShuttingDown, work: 2);
            _resources.Record(latest, new[] { before, latest });
            _session.LogFormat(LogType.Log, null, "displayed");
            _view.MarkPainted(_view.Layout(_history.Read()));
            var export = DebuggerConfirmation.Prepare(ShareAction.ExportMatches, _history, _view, _resources, _system);

            _resources.Move(1);
            _resources.Move(0);
            _resources.Filter("", onlyBlockers: false);
            Assert.That(_resources.Capture(), Is.False, "No resource startup in this fixture.");
            Assert.That(export.TryTake(_history, _view, _resources, out var text), Is.True);
            Assert.That(text, Does.Contain("服务状态 ShuttingDown").And.Contain("待完成工作 2"));

            export = DebuggerConfirmation.Prepare(ShareAction.ExportMatches, _history, _view, _resources, _system);
            _resources.Move(-1);
            Assert.That(_resources.Selected, Is.SameAs(before));
            Assert.That(export.TryTake(_history, _view, _resources, out _), Is.False);

            export = DebuggerConfirmation.Prepare(ShareAction.ExportMatches, _history, _view, _resources, _system);
            _resources.Filter("", onlyBlockers: true);
            Assert.That(export.TryTake(_history, _view, _resources, out _), Is.False);
        }

        [Test]
        public void ShareUsesTheLastPaintedFrameEvenIfMouseUpFollowsANewerLayout()
        {
            _session.LogFormat(LogType.Log, null, "already displayed");
            var painted = _view.Layout(_history.Read());
            Assert.That(_view.Displayed, Is.Null);
            _view.MarkPainted(painted);
            _session.LogFormat(LogType.Log, null, Marker);
            var pendingLayout = _view.Layout(_history.Read());
            Assert.That(pendingLayout.RowCount, Is.EqualTo(2));
            var intent = DebuggerConfirmation.Prepare(ShareAction.CopyMatches, _history, _view, _resources, _system);
            Assert.That(intent.TryTake(_history, _view, _resources, out var text), Is.True);
            Assert.That(text, Does.Contain("already displayed").And.Not.Contain(Marker));
            _view.MarkPainted(pendingLayout);
            Assert.That(_view.Displayed.Matches.Count, Is.EqualTo(2));
            _view.Reset();
            _view.MarkPainted(pendingLayout);
            Assert.That(_view.Displayed, Is.Null);
        }

        [Test]
        public void StaleDisplayedRowsAreNotEligibleForANewConfirmation()
        {
            Assert.That(DebuggerConfirmation.Prepare(ShareAction.CopyMatches, _history, _view, _resources, _system), Is.Null);
            _session.LogFormat(LogType.Log, null, "old");
            _view.MarkPainted(_view.Layout(_history.Read()));
            _view.Select(0);
            _history.Clear();
            _session.LogFormat(LogType.Log, null, "replacement");
            Assert.That(DebuggerConfirmation.Prepare(ShareAction.CopySelection, _history, _view, _resources, _system), Is.Null);
            Assert.That(DebuggerConfirmation.Prepare(ShareAction.CopyMatches, _history, _view, _resources, _system), Is.Null);
        }

        [Test]
        public void SameClockTickCreatesTwoUtf8FilesAndRejectsAFileAsTheParent()
        {
            string root = Path.Combine(Path.GetTempPath(), "yl-debugger-" + Guid.NewGuid().ToString("N"));
            var time = new DateTime(2030, 4, 3, 2, 1, 0, DateTimeKind.Utc);
            string first = null;
            string second = null;
            try
            {
                _session.LogFormat(LogType.Log, null, "诊断" + new string('x', 20000));
                _view.MarkPainted(_view.Layout(_history.Read()));
                var intent = DebuggerConfirmation.Prepare(ShareAction.ExportMatches, _history, _view, _resources, _system);
                Assert.That(intent.TryTake(_history, _view, _resources, out var report), Is.True);
                Assert.That(report, Does.Contain("已截断"));
                Assert.That(Directory.Exists(root), Is.False);
                Assert.That(DebuggerReport.TrySave(root, report, time, out first), Is.True);
                Assert.That(DebuggerReport.TrySave(root, "second", time, out second), Is.True);
                Assert.That(first, Is.Not.EqualTo(second));
                Assert.That(DebuggerReport.TrySave(first, "invalid", time, out var error), Is.False);
                Assert.That(error, Does.Contain("导出失败"));
                CollectionAssert.AreEqual(new UTF8Encoding(false).GetBytes(report), File.ReadAllBytes(first));
                Assert.That(File.ReadAllText(second), Is.EqualTo("second"));
                Assert.That(DebuggerReport.TrySave("", "never relative", time, out _), Is.False);
            }
            finally
            {
                if (first != null && first.StartsWith(root, StringComparison.Ordinal))
                {
                    File.Delete(first);
                }
                if (second != null && second.StartsWith(root, StringComparison.Ordinal))
                {
                    File.Delete(second);
                }
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: false);
                }
            }
        }

        [Test]
        public void ClipboardReadsAgainOnlyWhenTemporarilyEmptyAndNeverWritesTwice()
        {
            int writes = 0;
            int reads = 0;
            Assert.That(DebuggerReport.TryCopy("原文", _ => writes++,
                () => ++reads == 1 ? string.Empty : "原文", out _), Is.True);
            Assert.That(writes, Is.EqualTo(1));
            Assert.That(reads, Is.EqualTo(2));

            reads = 0;
            Assert.That(DebuggerReport.TryCopy("原文", _ => writes++,
                () => ++reads == 1 ? "其他文本" : "原文", out _), Is.False);
            Assert.That(writes, Is.EqualTo(2));
            Assert.That(reads, Is.EqualTo(1));
            Assert.That(DebuggerReport.TryCopy("原文", _ => writes++, () => string.Empty, out _), Is.False);
            Assert.That(writes, Is.EqualTo(3));
            Assert.That(_history.Read().Entries, Is.Empty);
        }

        [Test]
        public void ClipboardFailureIsReportedWithoutSendingAnotherLog()
        {
            Assert.That(DebuggerReport.TryCopy("test", _ => throw new InvalidOperationException(Marker),
                () => "unused", out var notice), Is.False);
            Assert.That(notice, Does.Contain("复制失败").And.Not.Contain(Marker));
            Assert.That(DebuggerReport.TryCopy("test", _ => { }, () => "other", out _), Is.False);
            string stored = null;
            Assert.That(DebuggerReport.TryCopy("test", text => stored = text, () => stored, out _), Is.True);
            Assert.That(stored, Is.EqualTo("test"));
            Assert.That(_history.Read().Entries, Is.Empty);
        }
    }
}
#endif
