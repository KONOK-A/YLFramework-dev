#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Linq;
using NUnit.Framework;
using YLFramework.Diagnostics;
using YLFramework.Resource;

namespace YLFramework.Tests.Diagnostics
{
    public sealed class DebuggerResourceViewTests
    {
        [Test]
        public void OneInitialSectionAndFilteredRowsKeepTheirSourceIdentity()
        {
            const string Key = "Characters/Preview/Outfit/Warrior/Hero";
            var leases = new[]
            {
                new ResourceLeaseDiagnostics(1, "Asset", "Lobby/Hero", "A"),
                new ResourceLeaseDiagnostics(2, "AssetLease`1", Key, null, blocksShutdown: true)
            };
            var report = new ResourceDiagnosticsReport(ResourceSystemState.ShuttingDown, 1, leases,
                errors: new[] { "cleanup" }, hasShutdownAssessment: true);
            var view = new DebuggerResourceView();
            view.Record(new ResourceDiagnosticsReport(ResourceSystemState.Ready, 0), Array.Empty<ResourceDiagnosticsReport>());
            view.Record(report, new[] { report });
            var first = view.Groups.Single(group => group.Expanded);
            Assert.That(first.Title, Is.EqualTo("清理错误"));
            view.Toggle(first);
            view.Filter("Characters/Preview", true);
            var group = view.Groups.Single(item => item.Title == "资源租约");
            Assert.That(group.Filtered.SourceIndex(0), Is.EqualTo(1));
            Assert.That(group.Preview(1), Does.StartWith("#2 ").And.Contain("Warrior/Hero")
                .And.Not.Contain("Characters/Preview").And.Contain("未标注").And.Contain("停止阻塞"));
            Assert.That(view.Detail(group, 1), Does.Contain(Key).And.Contain("AssetLease`1"));
            Assert.That(view.Total, Is.EqualTo(3));
            Assert.That(view.Matches, Is.EqualTo(1));
            view.Record(report, new[] { report });
            Assert.That(view.Groups.Any(item => item.Expanded), Is.False);
            Assert.That(view.Groups.Contains(group), Is.False);
        }

        [Test]
        public void OnlyBlockersUsesSnapshotIdentityAndIntersectsSearchEvenWithoutAService()
        {
            var leases = new[]
            {
                new ResourceLeaseDiagnostics(10, "Asset", "Town", "same", internalPin: true),
                new ResourceLeaseDiagnostics(11, "Asset", "Town", "same", hasScope: true),
                new ResourceLeaseDiagnostics(12, "AssetLease`1", "Town", "same", blocksShutdown: true),
                new ResourceLeaseDiagnostics(13, "Asset", "Base", "same", disposed: true, blocksShutdown: true)
            };
            var blocked = new ResourceDiagnosticsReport(ResourceSystemState.ShuttingDown, 0, leases,
                errors: new[] { "Town" }, hasShutdownAssessment: true);
            var view = new DebuggerResourceView();
            Assert.That(view.Capture(), Is.False);
            Assert.That(view.Selected, Is.Null);
            view.Record(blocked, Array.Empty<ResourceDiagnosticsReport>());
            Assert.That(view.Selected, Is.SameAs(blocked));
            Assert.That(view.CanGoBack, Is.False);
            view.Filter("", onlyBlockers: true);
            Assert.That(view.Sections.Single().Rows.Count, Is.EqualTo(2));
            Assert.That(view.Sections.Single().Rows[0], Does.StartWith("#12 AssetLease ").And.Contain("独立持有")
                .And.Contain("停止阻塞").And.Contain("same").And.Not.Contain("`1"));
            Assert.That(view.Sections.Single().Rows[1], Does.Contain("#13 ").And.Contain("归还中"));
            view.Filter("tOwN", onlyBlockers: true);
            Assert.That(view.Sections.Single().Rows.Single(), Does.Contain("#12 "));
            Assert.That(view.Capture(), Is.False);
            Assert.That(view.Selected.ShutdownBlockerCount, Is.EqualTo(2));
            view.Filter("Town", onlyBlockers: false);
            Assert.That(view.Sections.Sum(section => section.Rows.Count), Is.EqualTo(4));
        }

        [TestCase("  Scenes/Town   ", 1)]
        [TestCase("ASSETLEASE`1", 1)]
        [TestCase("    ", 2)]
        public void SearchMatchesOriginalLeaseTypeAndTrimsOnlyTheQuery(string input, int expected)
        {
            var snapshot = new ResourceDiagnosticsReport(ResourceSystemState.ShuttingDown, 0, new[]
            {
                new ResourceLeaseDiagnostics(1, "AssetLease`1", "Scenes/Town", null, hasScope: true),
                new ResourceLeaseDiagnostics(2, "AssetLease`1", "Scenes/Town", null, blocksShutdown: true),
                new ResourceLeaseDiagnostics(3, "Asset", "Hero", "Main", blocksShutdown: true)
            }, hasShutdownAssessment: true);
            var view = new DebuggerResourceView();
            view.Record(snapshot, new[] { snapshot });
            view.Filter(input, onlyBlockers: true);
            Assert.That(view.Search, Is.EqualTo(input));
            Assert.That(view.Matches, Is.EqualTo(expected));
            Assert.That(view.Sections.Single().Rows[0], Does.StartWith("#2 AssetLease ").And.Not.Contain("`1"));
        }

        [Test]
        public void MissingOwnersHaveAnExplicitLabelAcrossResourceSections()
        {
            var snapshot = new ResourceDiagnosticsReport(ResourceSystemState.Ready, 0,
                requests: new[]
                {
                    new ResourceRequestDiagnostics(1, ("Load", "Town", null), ResourceRequestStatus.Pending, "")
                },
                scenes: new[] { new ResourceSceneDiagnostics(1, "Town", "", "Loading", "Town", false, "") },
                drains: new[] { new ResourceDrainDiagnostics("Load", "Town", null) });
            var view = new DebuggerResourceView();
            view.Record(snapshot, Array.Empty<ResourceDiagnosticsReport>());
            Assert.That(view.Sections.Count, Is.EqualTo(3));
            foreach (var section in view.Sections)
            {
                Assert.That(section.Rows.Single(), Does.Contain("未标注").And.Not.EndWith("|"), section.Title);
            }
            view.Filter("未标注", onlyBlockers: false);
            Assert.That(view.Matches, Is.EqualTo(3));
            Assert.That(snapshot.Requests.Single().Owner, Is.Null.Or.Empty);
        }

        [Test]
        public void RepeatedSearchAndReusedIdsNeverBringBackRowsFromAnotherSnapshot()
        {
            var prior = new ResourceDiagnosticsReport(ResourceSystemState.Ready, work: 0, leases: new[]
            {
                new ResourceLeaseDiagnostics(1, "Asset", "Previous", null)
            });
            var next = new ResourceDiagnosticsReport(ResourceSystemState.ShuttingDown, work: 0, leases: new[]
            {
                new ResourceLeaseDiagnostics(1, "Asset", "Next", "Shop", blocksShutdown: true),
                new ResourceLeaseDiagnostics(2, "Asset", "Next", "Shop", hasScope: true)
            }, hasShutdownAssessment: true);
            var view = new DebuggerResourceView();
            view.Record(next, new[] { prior, next });
            for (int i = 0; i < 3; i++)
            {
                view.Filter(" Shop ", onlyBlockers: true);
                Assert.That(view.Sections.Single().Rows.Single(), Does.StartWith("#1 "));
                view.Filter("missing", onlyBlockers: false);
                Assert.That(view.Sections, Is.Empty);
                view.Filter("", onlyBlockers: false);
                Assert.That(view.Matches, Is.EqualTo(2));
                view.Move(-1);
                Assert.That(view.Sections.Single().Rows.Single(), Does.Contain("Previous").And.Not.Contain("Next"));
                view.Move(1);
                Assert.That(view.Sections.Single().Rows.All(row => row.Contains("Next")), Is.True);
            }
        }

        [Test]
        public void HistoryDoesNotDuplicateCurrentAndReadyNeverClaimsZeroBlockers()
        {
            var ready = new ResourceDiagnosticsReport(ResourceSystemState.Ready, 0, new[]
            {
                new ResourceLeaseDiagnostics(1, "AssetLease`1", "key", null, requestHeld: true)
            });
            var empty = new ResourceDiagnosticsReport(ResourceSystemState.ShuttingDown, 1, hasShutdownAssessment: true);
            var view = new DebuggerResourceView();
            view.Record(empty, new[] { ready, empty });
            Assert.That(view.CanGoForward, Is.False);
            Assert.That(view.Assessment, Is.EqualTo("0"));
            view.Move(-1);
            Assert.That(view.Selected, Is.SameAs(ready));
            Assert.That(view.CanGoBack, Is.False);
            Assert.That(view.Assessment, Is.EqualTo("尚未判定"));
            Assert.That(view.Sections.Single().Rows.Single(),
                Does.Contain("请求暂存").And.Contain("AssetLease").And.Contain("未标注").And.Not.Contain("`1"));
            view.Filter("", onlyBlockers: true);
            Assert.That(view.Sections, Is.Empty);
            view.Move(1);
            Assert.That(view.Selected, Is.SameAs(empty));
            Assert.That(view.Sections, Is.Empty);
            Assert.That(view.Assessment, Is.EqualTo("0"));
        }
    }
}
#endif
