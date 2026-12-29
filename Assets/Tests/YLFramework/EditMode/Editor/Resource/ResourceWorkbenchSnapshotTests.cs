using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Resource;
using YLFramework.Resource;
using YLFramework.Testing.Editor;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables")]
    public sealed class ResourceWorkbenchSnapshotTests
    {
        [Test]
        public void EditModeKeepsTheCapturedReportWhenHistoryCapacityIsZero()
        {
            var state = new ResourceWorkbenchSnapshotView.State();
            using (var empty = new ResourceWorkbenchSnapshotView(state))
            {
                var root = empty.Root;
                var capture = root.Q<Button>("workbench-snapshot-capture");
                Assert.That(capture.enabledSelf, Is.False);
                Assert.That(capture.tooltip, Does.Contain("只读").And.Contain("待归还句柄"));
                Assert.That(root.Q("workbench-snapshot-privacy").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(root.Q("workbench-snapshot-availability").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(root.Q("workbench-snapshot-history").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(root.Q<Button>("workbench-snapshot-copy").enabledSelf, Is.False);
                var message = root.Q<Label>("workbench-snapshot-empty");
                Assert.That(message.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(message.text, Does.Contain("运行模式").And.Contain("资源服务").And.Not.Contain("已采集"));
            }

            var report = CreateReport(ResourceSystemState.Ready);
            state.Record(report, Array.Empty<ResourceDiagnosticsReport>());
            using var view = new ResourceWorkbenchSnapshotView(state);
            Assert.That(view.Root.Q<Button>("workbench-snapshot-capture").enabledSelf, Is.False);
            Assert.That(view.Root.Q<Button>("workbench-snapshot-copy").enabledSelf, Is.True);
            var availability = view.Root.Q<Label>("workbench-snapshot-availability");
            Assert.That(availability.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(availability.text, Does.Contain("编辑态").And.Contain("已采集"));
            var privacy = view.Root.Q<Label>("workbench-snapshot-privacy");
            Assert.That(privacy.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(privacy.text, Does.Contain("原始资源键、持有者和错误").And.Contain("分享前请脱敏"));
            Assert.That(view.Root.Q("workbench-snapshot-empty").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(view.Root.Q<Label>("workbench-snapshot-summary").text, Does.Contain("最新采集"));
            Assert.That(view.Root.Q<Foldout>("workbench-snapshot-history").text, Is.EqualTo("快照历史（0）"));
            Assert.That(view.Root.Q<Button>("workbench-snapshot-history-newer").enabledSelf, Is.False);
            Assert.That(view.Root.Q<Button>("workbench-snapshot-history-older").enabledSelf, Is.False);
            Assert.That(state.Selected, Is.SameAs(report));
        }

        [UnityTest]
        public IEnumerator HistorySelectionIsPagedAndCopiesOnlyTheSelectedSummary()
        {
            const string Key = "sensitive-key";
            const string Owner = "sensitive-owner";
            const string Url = "https://example.invalid/dont-copy";
            const string Cause = "sensitive-cause";
            var previous = CreateReport(ResourceSystemState.Closed, new[]
            {
                new ResourceRequestDiagnostics(1, ("Load", Key, Owner), ResourceRequestStatus.Failed, Url),
                new ResourceRequestDiagnostics(2, ("Load", Key, Owner), ResourceRequestStatus.Failed, Cause)
            });
            var latest = CreateReport(ResourceSystemState.Ready);
            var history = new[] { previous }
                .Concat(Enumerable.Range(0, 11).Select(_ => CreateReport(ResourceSystemState.Ready)))
                .Append(latest).ToArray();
            var state = new ResourceWorkbenchSnapshotView.State { IsHistoryExpanded = true };
            state.Record(latest, history);
            var window = OpenWindow();
            try
            {
                using (var view = new ResourceWorkbenchSnapshotView(state))
                {
                    window.rootVisualElement.Add(view.Root);
                    yield return WaitFor(() => view.Root.panel != null);
                    var foldout = view.Root.Q<Foldout>("workbench-snapshot-history");
                    var newer = foldout.Q<Button>("workbench-snapshot-history-newer");
                    var older = foldout.Q<Button>("workbench-snapshot-history-older");
                    Assert.That(foldout.text, Is.EqualTo("快照历史（13）"));
                    Assert.That(foldout.Query<Button>(className: "yl-snapshot-history-row").ToList().Count, Is.EqualTo(12));
                    Assert.That(foldout.Q("workbench-snapshot-history-0"), Is.Null);
                    Assert.That(newer.enabledSelf, Is.False);
                    view.Root.AddToClassList("yl-focus-keyboard");
                    older.Focus();
                    yield return WaitFor(() => view.Root.focusController.focusedElement == older);

                    Submit(older);
                    Assert.That(foldout.Q<Button>("workbench-snapshot-history-older"), Is.SameAs(older));
                    Assert.That(foldout.Q<Button>("workbench-snapshot-history-newer"), Is.SameAs(newer));
                    Assert.That(older.enabledSelf, Is.False);
                    yield return WaitFor(() => view.Root.focusController.focusedElement == newer);
                    Assert.That(foldout.Query<Button>(className: "yl-snapshot-history-row").ToList().Count, Is.EqualTo(1));
                    Submit(foldout.Q<Button>("workbench-snapshot-history-0"));
                    Assert.That(state.Selected, Is.SameAs(previous));
                    Assert.That(state.History.Count, Is.EqualTo(13));
                    Assert.That(view.Root.Q<Label>("workbench-snapshot-summary").text, Does.Contain("历史快照"));
                    Assert.That(foldout.Q<Button>("workbench-snapshot-history-0")
                        .ClassListContains("yl-snapshot-history-row--selected"), Is.True);
                    window.rootVisualElement.Remove(view.Root);
                }

                using var reopened = new ResourceWorkbenchSnapshotView(state);
                window.rootVisualElement.Add(reopened.Root);
                yield return WaitFor(() => reopened.Root.panel != null);
                Assert.That(reopened.Root.Q<Label>("workbench-snapshot-summary").text, Does.Contain("历史快照"));
                Assert.That(reopened.Root.Q("workbench-snapshot-privacy").style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(reopened.Root.Q<Button>("workbench-snapshot-history-0"), Is.Not.Null);
                using var clipboard = new TestClipboard();
                clipboard.Write(() => Submit(reopened.Root.Q<Button>("workbench-snapshot-copy")));
                string copied = clipboard.ReadText();
                Assert.That(copied.Contains("UTC") && copied.Contains("服务状态 已关闭") && copied.Contains("请求 2"),
                    Is.True, "快照摘要未包含 UTC 时间、服务状态或请求数。");
                foreach (string secret in new[] { Key, Owner, Url, Cause })
                {
                    Assert.That(copied.Contains(secret), Is.False, "快照摘要包含未脱敏信息。");
                }

                var feedback = reopened.Root.Q<Label>("workbench-copy-feedback");
                Assert.That(feedback.text, Is.EqualTo("已复制资源持有快照摘要"));
                Assert.That(feedback.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(feedback.style.position.value, Is.EqualTo(Position.Absolute));
                Assert.That(feedback.pickingMode, Is.EqualTo(PickingMode.Ignore));
                yield return WaitFor(() => feedback.style.display.value == DisplayStyle.None);
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator LongSnapshotCaptionsKeepTheRequestAndSceneNumbers()
        {
            const string Operation = "CheckForCatalogUpdatesAsync";
            const string Key = "Scenes/VeryLongPath/World/Town";
            var report = new ResourceDiagnosticsReport(ResourceSystemState.Ready, 0,
                requests: new[] { new ResourceRequestDiagnostics(35, (Operation, Key, "owner"), ResourceRequestStatus.Pending, "") },
                scenes: new[]
                {
                    new ResourceSceneDiagnostics(41, Key, "owner", "Loading", "Town", false, ""),
                    new ResourceSceneDiagnostics(42, Key, "owner", "Loading", "Town", false, "")
                });
            var state = new ResourceWorkbenchSnapshotView.State();
            state.Record(report, Array.Empty<ResourceDiagnosticsReport>());
            var window = OpenWindow();
            try
            {
                using var view = new ResourceWorkbenchSnapshotView(state);
                window.rootVisualElement.Add(view.Root);
                view.Root.Q<Foldout>("workbench-snapshot-scenes").value = true;
                var requests = view.Root.Q("workbench-snapshot-requests-rows");
                var scenes = view.Root.Q("workbench-snapshot-scenes-rows");
                yield return WaitFor(() => requests.childCount == 1 && scenes.childCount == 2);
                Assert.That(requests[0].Q<Label>().text, Does.StartWith("#35 ").And.Contain("UpdatesAsync"));
                Assert.That(scenes[0].Q<Label>().text, Does.StartWith("#41 ").And.Contain("World/Town"));
                Assert.That(scenes[1].Q<Label>().text, Does.StartWith("#42 ").And.Contain("World/Town"));
                view.Root.Q<ToolbarSearchField>("workbench-snapshot-filter").value = "#42";
                yield return WaitFor(() => scenes.childCount == 1);
                ((Foldout)scenes[0]).value = true;
                Assert.That(((Label)scenes[0][0]).text, Does.Contain("#42 " + Key));
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator SnapshotFilterIncludesErrorsAndLimitsDisplayedMatches()
        {
            const string ErrorText = "<b>cause-only</b>";
            var matching = Enumerable.Range(1, 125).Select(index =>
                new ResourceRequestDiagnostics(index, ("Load", "matching-key", "owner"), ResourceRequestStatus.Pending, ""));
            var rows = matching.Append(
                new ResourceRequestDiagnostics(126, ("Load", "another-key", "owner"), ResourceRequestStatus.Failed, ErrorText));
            var state = new ResourceWorkbenchSnapshotView.State { Filter = "matching-key" };
            state.Record(CreateReport(ResourceSystemState.Ready, rows.ToArray()), Array.Empty<ResourceDiagnosticsReport>());
            var window = OpenWindow();
            try
            {
                using var view = new ResourceWorkbenchSnapshotView(state);
                window.rootVisualElement.Add(view.Root);
                yield return WaitFor(() => view.Root.panel != null);
                var resolved = view.Root.Q("workbench-snapshot-requests-rows");
                var status = view.Root.Q<Label>("workbench-snapshot-requests-status");
                var results = view.Root.Q<Label>("workbench-snapshot-results");
                var section = view.Root.Q<Foldout>("workbench-snapshot-requests");
                yield return WaitFor(() => resolved.childCount == 100 && status.text.Contains("共 125 条"));
                Assert.That(section.text, Does.Contain("命中 125 / 126"));
                Assert.That(results.text, Does.Contain("命中 125 / 126"));

                var input = view.Root.Q<ToolbarSearchField>("workbench-snapshot-filter");
                input.value = "";
                yield return WaitFor(() => status.text.Contains("共 126 条"));
                Assert.That(results.text, Is.EqualTo("共 126 条记录"));
                Assert.That(resolved.childCount, Is.EqualTo(100));

                input.value = "discarded-query";
                input.value = "CAUSE-ONLY";
                Assert.That(resolved.childCount, Is.Zero);
                Assert.That(results.text, Is.EqualTo("正在筛选…"));
                Assert.That(view.Root.Q<Button>("workbench-snapshot-locate").enabledSelf, Is.False);
                yield return WaitFor(() => resolved.childCount == 1 && status.style.display.value == DisplayStyle.None);
                Assert.That(results.text, Does.Contain("命中 1 / 126"));
                Assert.That(resolved.Q<Label>(className: "yl-snapshot-row-error"), Is.Null);
                ((Foldout)resolved[0]).value = true;
                var cause = resolved.Q<Label>(className: "yl-snapshot-row-error");
                Assert.That(cause.text, Is.EqualTo(ErrorText));
                Assert.That(cause.enableRichText, Is.False);
                Assert.That(view.Root.Query<Foldout>(className: "yl-snapshot-section").ToList().Count, Is.EqualTo(9));

                input.value = "";
                view.Dispose();
                double until = EditorApplication.timeSinceStartup + 0.25;
                yield return WaitFor(() => EditorApplication.timeSinceStartup >= until);
                Assert.That(resolved.childCount, Is.Zero, "Disposing the view cancels a pending scan.");
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator SearchingManyRequestsDoesNotDelayACountInAFoldedSection()
        {
            const string Query = "scope-match";
            var request = new ResourceRequestDiagnostics(
                1, ("Load", "other-key", "owner"), ResourceRequestStatus.Pending, "");
            var scopes = new[] { new ResourceScopeDiagnostics(Query, false, 0, null) };
            var report = new ResourceDiagnosticsReport(ResourceSystemState.Ready, 0,
                scopes: scopes, requests: Enumerable.Repeat(request, 10000));
            var state = new ResourceWorkbenchSnapshotView.State { Filter = Query };
            state.Record(report, Array.Empty<ResourceDiagnosticsReport>());
            var window = OpenWindow();
            try
            {
                using var view = new ResourceWorkbenchSnapshotView(state);
                window.rootVisualElement.Add(view.Root);
                yield return WaitFor(() => view.Root.panel != null);
                var scope = view.Root.Q<Foldout>("workbench-snapshot-scopes");
                var scopeRows = view.Root.Q("workbench-snapshot-scopes-rows");
                yield return WaitFor(() => scope.text.Contains("命中 1 / 1"));
                Assert.That(scope.value, Is.False);
                Assert.That(scopeRows.childCount, Is.Zero);
                Assert.That(view.Root.Q<Label>("workbench-snapshot-requests-status").text, Is.EqualTo("正在筛选…"));
                Assert.That(view.Root.Q("workbench-snapshot-requests-rows").childCount, Is.Zero);
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator FoldedSectionsAreCountedAndLocateRevealsTheFirstMatchingRow()
        {
            const string Query = "needle";
            var report = new ResourceDiagnosticsReport(ResourceSystemState.Ready, 0,
                leases: new[] { new ResourceLeaseDiagnostics(1, "Asset", Query, "owner") },
                scopes: new[]
                {
                    new ResourceScopeDiagnostics("other", false, 0, ""),
                    new ResourceScopeDiagnostics("first-scope", false, 0, Query)
                },
                errors: new[] { Query },
                requests: new[]
                {
                    new ResourceRequestDiagnostics(2, ("Load", "other", "owner"), ResourceRequestStatus.Pending, "")
                },
                pools: new[] { new ResourcePoolDiagnostics(Query, default, "scene", false, 0, 0, 0, 0) },
                scenes: new[] { new ResourceSceneDiagnostics(1, "scene-key", "owner", "Loading", "scene", false, Query) },
                drains: new[] { new ResourceDrainDiagnostics("Load", Query, "owner") });
            var state = new ResourceWorkbenchSnapshotView.State { Filter = Query };
            state.Record(report, Array.Empty<ResourceDiagnosticsReport>());
            var window = OpenWindow();
            try
            {
                using var view = new ResourceWorkbenchSnapshotView(state);
                var scroll = (ScrollView)view.Root;
                scroll.style.height = 175;
                window.rootVisualElement.Add(scroll);
                var locate = scroll.Q<Button>("workbench-snapshot-locate");
                var results = scroll.Q<Label>("workbench-snapshot-results");
                yield return WaitFor(() => results.text.Contains("命中 6 / 8") && scroll.verticalScroller.highValue > 0);
                Assert.That(ExpandedSections(scroll), Is.EqualTo(new[] { "workbench-snapshot-errors" }));
                scroll.Q<Foldout>("workbench-snapshot-errors").value = false;

                foreach (string sectionId in new[] { "requests", "scopes", "leases", "pools", "scenes", "draining-handles", "errors" })
                {
                    var section = scroll.Q<Foldout>("workbench-snapshot-" + sectionId);
                    string count = sectionId == "scopes" ? "1 / 2" : sectionId == "requests" ? "0 / 1" : "1 / 1";
                    Assert.That(section.text, Does.Contain($"命中 {count}"));
                    Assert.That(section.value, Is.False);
                    Assert.That(section.Q(section.name + "-rows").childCount, Is.Zero);
                }
                Assert.That(scroll.Query<VisualElement>(className: "yl-snapshot-row").ToList(), Is.Empty);

                var scope = scroll.Q<Foldout>("workbench-snapshot-scopes");
                var scopeRows = scope.Q(scope.name + "-rows");
                // 键盘导航从已激活窗口的按钮出发，避免窗口首次激活打断行焦点。
                window.Focus();
                yield return WaitFor(() => EditorWindow.focusedWindow == window);
                locate.Focus();
                yield return WaitFor(() => scroll.focusController.focusedElement == locate);
                scroll.AddToClassList("yl-focus-keyboard");
                Submit(locate);
                yield return WaitFor(() => scopeRows.childCount == 1 &&
                    scroll.focusController.focusedElement == scopeRows[0].Q<Toggle>());
                var target = scopeRows[0];
                Assert.That(scope.value, Is.True);
                Assert.That(target.Q<Label>().text, Does.Contain("first-scope"));
                Assert.That(target.ClassListContains("yl-snapshot-row--located"), Is.True);
                Assert.That(scroll.scrollOffset.y, Is.GreaterThan(0));
                Assert.That(target.worldBound.yMin, Is.GreaterThanOrEqualTo(scroll.contentViewport.worldBound.yMin - 1));
                Assert.That(target.worldBound.yMax, Is.LessThanOrEqualTo(scroll.contentViewport.worldBound.yMax + 1));
                yield return WaitFor(() => !target.ClassListContains("yl-snapshot-row--located"));
                Assert.That(target.ClassListContains("yl-snapshot-location-fading"), Is.False);
                Assert.That(scroll.focusController.focusedElement, Is.SameAs(target.Q<Toggle>()));
                Assert.That(target.Q<Toggle>().focusable, Is.True);

                Submit(locate);
                Assert.That(target.ClassListContains("yl-snapshot-row--located"), Is.True);
                scope.value = false;
                Assert.That(target.ClassListContains("yl-snapshot-row--located"), Is.False);
                Assert.That(target.ClassListContains("yl-snapshot-location-fading"), Is.False);
                Assert.That(scopeRows.childCount, Is.Zero);
                Assert.That(scope.text, Does.Contain("命中 1 / 2"));
                var query = scroll.Q<ToolbarSearchField>("workbench-snapshot-filter");
                query.value = "unknown";
                yield return WaitFor(() => results.text.Contains("命中 0 / 8"));
                Assert.That(locate.enabledSelf, Is.False);
                Assert.That(scroll.Query<VisualElement>(className: "yl-snapshot-row").ToList(), Is.Empty);
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator FirstPopulatedSnapshotRespectsUserCollapseAcrossHistoryAndRefresh()
        {
            var state = new ResourceWorkbenchSnapshotView.State { IsHistoryExpanded = true };
            var empty = CreateReport(ResourceSystemState.Ready);
            state.Record(empty, Array.Empty<ResourceDiagnosticsReport>());
            using (var blank = new ResourceWorkbenchSnapshotView(state))
            {
                Assert.That(ExpandedSections(blank.Root), Is.Empty);
                Assert.That(blank.Root.Query<Button>(className: "yl-snapshot-metric").ToList(), Is.Empty);
            }

            var lease = new ResourceDiagnosticsReport(ResourceSystemState.Ready, 0,
                leases: new[] { new ResourceLeaseDiagnostics(1, "Asset", "Shop", "owner") });
            var errors = new ResourceDiagnosticsReport(ResourceSystemState.Closed, 0, errors: new[] { "cleanup" });
            var history = new[] { errors, lease };
            state.Record(lease, history);
            var window = OpenWindow();
            try
            {
                using var view = new ResourceWorkbenchSnapshotView(state);
                var root = view.Root;
                window.rootVisualElement.Add(root);
                yield return WaitFor(() => root.Q("workbench-snapshot-leases-rows").childCount == 1);
                Assert.That(ExpandedSections(root), Is.EqualTo(new[] { "workbench-snapshot-leases" }));
                Assert.That(root.Query<Button>(className: "yl-snapshot-metric").ToList().Select(button => button.name),
                    Is.EqualTo(new[] { "workbench-snapshot-metric-leases" }));

                root.Q<Foldout>("workbench-snapshot-leases").value = false;
                Submit(root.Q<Button>("workbench-snapshot-history-0"));
                Assert.That(state.Selected, Is.SameAs(errors));
                Assert.That(ExpandedSections(root), Is.Empty);
                Assert.That(root.Q<Label>("workbench-snapshot-summary").text, Does.Contain("清理错误"));
                Assert.That(root.Query<Button>(className: "yl-snapshot-metric").ToList(), Is.Empty);
                root.Q<ToolbarSearchField>("workbench-snapshot-filter").value = "cleanup";
                yield return WaitFor(() => root.Q<Button>("workbench-snapshot-locate").enabledSelf);
                Assert.That(ExpandedSections(root), Is.Empty);

                root.RemoveFromHierarchy();
                state.Record(errors, new[] { lease, errors });
                using var refreshed = new ResourceWorkbenchSnapshotView(state);
                Assert.That(ExpandedSections(refreshed.Root), Is.Empty);
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator SnapshotMetricsLocateTheirOwnSectionsAndKeepTheActiveFilter()
        {
            var report = new ResourceDiagnosticsReport(ResourceSystemState.Ready, 3,
                leases: new[] { new ResourceLeaseDiagnostics(1, "Asset", "Shop", "owner") },
                scopes: new[] { new ResourceScopeDiagnostics("owner", false, 1, null) },
                requests: new[]
                {
                    new ResourceRequestDiagnostics(2, ("Load", "Login", "owner"), ResourceRequestStatus.Pending, "")
                },
                drains: new[] { new ResourceDrainDiagnostics("Load", "Shop", "owner") });
            var state = new ResourceWorkbenchSnapshotView.State();
            state.Record(report, Array.Empty<ResourceDiagnosticsReport>());
            var window = OpenWindow();
            try
            {
                using var view = new ResourceWorkbenchSnapshotView(state);
                var root = view.Root;
                window.rootVisualElement.Add(root);
                window.Focus();
                yield return WaitFor(() => EditorWindow.focusedWindow == window && root.panel != null);
                Assert.That(ExpandedSections(root), Is.EqualTo(new[] { "workbench-snapshot-leases" }));
                root.Q<Foldout>("workbench-snapshot-stats").value = true;
                Assert.That(root.Query<Label>(className: "yl-kpi-caption").ToList().Select(label => label.text),
                    Does.Contain("采集时状态"));
                Assert.That(root.Query<Button>(className: "yl-snapshot-metric").ToList(), Has.Count.EqualTo(4));
                root.AddToClassList("yl-focus-keyboard");
                foreach (string metric in new[] { "requests", "scopes", "leases", "handles" })
                {
                    string id = metric == "handles" ? "draining-handles" : metric;
                    var action = root.Q<Button>("workbench-snapshot-metric-" + metric);
                    var section = root.Q<Foldout>("workbench-snapshot-" + id);
                    var rows = section.Q(section.name + "-rows");
                    Assert.That(action.focusable, Is.True);
                    Assert.That(action.Q<Label>(className: "yl-kpi-value").text, Is.EqualTo("1"));
                    action.Focus();
                    Submit(action);
                    yield return WaitFor(() => rows.childCount == 1 && root.focusController.focusedElement == rows[0].Q<Toggle>());
                    Assert.That(section.value, Is.True, id);
                    section.value = false;
                }

                var filter = root.Q<ToolbarSearchField>("workbench-snapshot-filter");
                filter.value = "Login";
                var locate = root.Q<Button>("workbench-snapshot-locate");
                yield return WaitFor(() => locate.enabledSelf);
                var leases = root.Q<Foldout>("workbench-snapshot-leases");
                var button = root.Q<Button>("workbench-snapshot-metric-leases");
                button.Focus();
                Submit(button);
                yield return WaitFor(() => root.focusController.focusedElement == leases.Q<Toggle>());
                Assert.That(leases.Q(leases.name + "-rows").childCount, Is.Zero);
                Assert.That(state.Filter, Is.EqualTo("Login"));
                Assert.That(filter.value, Is.EqualTo("Login"));
                Assert.That(locate.enabledSelf, Is.True);
                Submit(locate);
                var requests = root.Q("workbench-snapshot-requests-rows");
                yield return WaitFor(() => requests.childCount == 1 && root.focusController.focusedElement == requests[0].Q<Toggle>());
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator RequestMetricWaitsForTheLastMatchingRequestWithoutTakingFocus()
        {
            const string Query = "late-match";
            const int RequestCount = 2048;
            var requests = Enumerable.Range(1, RequestCount).Select(index => new ResourceRequestDiagnostics(
                index, ("Load", index == RequestCount ? Query : "other", "owner"), ResourceRequestStatus.Pending, ""));
            var report = new ResourceDiagnosticsReport(ResourceSystemState.Ready, 0,
                scopes: new[] { new ResourceScopeDiagnostics(Query, false, 0, null) }, requests: requests);
            var state = new ResourceWorkbenchSnapshotView.State();
            state.Record(report, Array.Empty<ResourceDiagnosticsReport>());
            var window = OpenWindow();
            try
            {
                using var view = new ResourceWorkbenchSnapshotView(state);
                var root = view.Root;
                window.rootVisualElement.Add(root);
                window.Focus();
                yield return WaitFor(() => EditorWindow.focusedWindow == window && root.panel != null);
                root.AddToClassList("yl-focus-keyboard");
                root.Q<Foldout>("workbench-snapshot-stats").value = true;
                var section = root.Q<Foldout>("workbench-snapshot-requests");
                section.value = false;
                var metric = root.Q<Button>("workbench-snapshot-metric-requests");
                var scopeMetric = root.Q<Button>("workbench-snapshot-metric-scopes");
                var scope = root.Q<Foldout>("workbench-snapshot-scopes");
                var filter = root.Q<ToolbarSearchField>("workbench-snapshot-filter");
                Assert.That(metric.enabledInHierarchy, Is.True);
                filter.value = Query;
                Assert.That(metric.enabledInHierarchy, Is.False, "等待首批筛选时还不能确定请求是否命中。");

                yield return WaitFor(() => scope.text.Contains("命中 1 / 1"));
                Assert.That(section.text, Does.Contain("正在筛选"));
                Assert.That(metric.enabledInHierarchy, Is.False);
                Assert.That(scopeMetric.enabledInHierarchy, Is.True);
                scopeMetric.Focus();
                yield return WaitFor(() => root.focusController.focusedElement == scopeMetric);
                yield return WaitFor(() => section.text.Contains($"命中 1 / {RequestCount}"));
                Assert.That(metric.enabledInHierarchy, Is.True);
                Assert.That(root.focusController.focusedElement, Is.SameAs(scopeMetric));
                Assert.That(section.value, Is.False);

                metric.Focus();
                Submit(metric);
                var rows = section.Q(section.name + "-rows");
                yield return WaitFor(() => rows.childCount == 1 && root.focusController.focusedElement == rows[0].Q<Toggle>());
                Assert.That(section.value, Is.True);
                Assert.That(rows[0].Q<Label>().text, Does.Contain(Query));
                Assert.That(filter.value, Is.EqualTo(Query));

                filter.value = "other";
                yield return WaitFor(() => rows.childCount > 0);
                Assert.That(section.text, Does.Contain("正在筛选"));
                Assert.That(metric.enabledInHierarchy, Is.True, "已有首条匹配时无需等待该分区计数完成。");
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator RequestMetricLocatesTheCollapsedHeadingOnlyAfterNoMatchesAreConfirmed()
        {
            var request = new ResourceRequestDiagnostics(
                1, ("Load", "other", "owner"), ResourceRequestStatus.Pending, "");
            var state = new ResourceWorkbenchSnapshotView.State { Filter = "no-match", HasSectionChoice = true };
            state.Record(CreateReport(ResourceSystemState.Ready, request), Array.Empty<ResourceDiagnosticsReport>());
            var window = OpenWindow();
            try
            {
                using var view = new ResourceWorkbenchSnapshotView(state);
                var root = view.Root;
                root.Q<Foldout>("workbench-snapshot-stats").value = true;
                var metric = root.Q<Button>("workbench-snapshot-metric-requests");
                Assert.That(metric.enabledSelf, Is.False);
                window.rootVisualElement.Add(root);
                window.Focus();
                yield return WaitFor(() => EditorWindow.focusedWindow == window && root.panel != null);
                root.AddToClassList("yl-focus-keyboard");
                var results = root.Q<Label>("workbench-snapshot-results");
                yield return WaitFor(() => results.text.Contains("命中 0 / 1"));
                Assert.That(root.Q<Button>("workbench-snapshot-locate").enabledInHierarchy, Is.False);
                var section = root.Q<Foldout>("workbench-snapshot-requests");
                metric.Focus();
                Submit(metric);
                yield return WaitFor(() => root.focusController.focusedElement == section.Q<Toggle>());
                Assert.That(section.value, Is.False);
                Assert.That(section.Q(section.name + "-rows").childCount, Is.Zero);
                Assert.That(root.Q<ToolbarSearchField>("workbench-snapshot-filter").value, Is.EqualTo("no-match"));
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        [Category("YL.Window")]
        public IEnumerator WorkbenchShowsBlockersAcrossFullAndCompactLayouts()
        {
            var window = ScriptableObject.CreateInstance<ResourceWorkbenchWindow>();
            try
            {
                // 只给本次窗口填入已采集的值。页面、导航、样式和焦点仍由真实工作台建立。
                const string Owner = "大厅 · 预览";
                var report = new ResourceDiagnosticsReport(ResourceSystemState.ShuttingDown, 3, new[]
                {
                    new ResourceLeaseDiagnostics(1, "Asset", "Hero", Owner, internalPin: true),
                    new ResourceLeaseDiagnostics(2, "Asset", "Hero", Owner, hasScope: true),
                    new ResourceLeaseDiagnostics(3, "AssetLease`1", "Characters/Preview/Outfit/Warrior/Hero",
                        owner: null, blocksShutdown: true),
                    new ResourceLeaseDiagnostics(4, "SceneLease", "Scenes/Town", Owner,
                        disposed: true, blocksShutdown: true)
                }, scopes: new[] { new ResourceScopeDiagnostics(Owner, false, 1, null) }, hasShutdownAssessment: true);
                var field = typeof(ResourceWorkbenchWindow).GetField("_diagnosticSnapshots",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                Assert.That(field, Is.Not.Null);
                var snapshots = (ResourceWorkbenchSnapshotView.State)field.GetValue(window);
                snapshots.Record(report, new[] { report });
                window.ShowUtility();
                window.position = new Rect(40, 40, 950, 690);
                window.Focus();
                var root = window.rootVisualElement;
                yield return WaitFor(() => EditorWindow.focusedWindow == window &&
                    root.Q("workbench-tab-diagnostics")?.panel != null);
                YLEditorTheme.SetDark(root, true);
#if UNITY_6000_0_OR_NEWER
                root.Q<TabView>("workbench-pages").activeTab = root.Q<Tab>("workbench-tab-diagnostics");
#else
                Submit(root.Q<Button>("workbench-tab-diagnostics"));
#endif
                yield return WaitFor(() => root.Q<Button>("workbench-diagnostics-snapshots-tab")?.panel != null);
                Submit(root.Q<Button>("workbench-diagnostics-snapshots-tab"));
                var page = root.Q("workbench-diagnostics");
                var toggle = page.Q<Toggle>("workbench-snapshot-blockers");
                var search = page.Q<ToolbarSearchField>("workbench-snapshot-filter");
                var locate = page.Q<Button>("workbench-snapshot-locate");
                var results = page.Q<Label>("workbench-snapshot-results");
                var rows = page.Q("workbench-snapshot-leases-rows");
                yield return WaitFor(() => page.worldBound.width >= 700 && toggle.worldBound.width > 0 &&
                    !results.text.Contains("正在筛选"));
                // 2022 的工具栏可能先于分帧生成的记录绘制。等末行排好后再拍首屏。
                yield return WaitFor(() => rows.childCount == 4 && rows[3].worldBound.height > 0);
                yield return YLTestEntry.CaptureSettledWindow(window, "workbench-initial-dark", rows[3]);
                Assert.That(ExpandedSections(root), Is.EqualTo(new[] { "workbench-snapshot-leases" }));
                Assert.That(page.Q<Foldout>("workbench-snapshot-stats").value, Is.False);
                Assert.That(rows.childCount, Is.EqualTo(4));
                foreach (var row in rows.Children())
                {
                    Assert.That(row.Q<Label>().worldBound.xMin - row.worldBound.xMin, Is.LessThan(55),
                        "摘要紧邻行前的展开箭头。");
                }
                window.position = new Rect(40, 40, 560, 700);
                YLEditorTheme.SetDark(root, false);
                yield return WaitFor(() => page.ClassListContains("yl-diagnostics-compact"));
                yield return YLTestEntry.CaptureSettledWindow(window, "workbench-initial-light", toggle);
                Assert.That(page.Q("workbench-snapshot-history").resolvedStyle.display, Is.EqualTo(DisplayStyle.None),
                    "只有当前报告时不显示历史导航。");
                window.position = new Rect(40, 40, 950, 690);
                YLEditorTheme.SetDark(root, true);
                yield return WaitFor(() => !page.ClassListContains("yl-diagnostics-compact") &&
                    Mathf.Abs(toggle.worldBound.center.y - search.worldBound.center.y) <= 1);
                ResourceWorkbenchViewTests.SendPointerClick(toggle, 0);
                yield return WaitFor(() => toggle.value && locate.enabledSelf && results.text.Contains("命中 2 / 5"));
                Assert.That(toggle.worldBound.center.y, Is.EqualTo(search.worldBound.center.y).Within(1),
                    "宽窗应能在搜索行直接切换阻塞筛选。");
                Assert.That(results.worldBound.center.y, Is.EqualTo(toggle.worldBound.center.y).Within(1));
                Assert.That(locate.worldBound.Overlaps(toggle.worldBound), Is.False);
                AssertLocateButtonFits(locate);
                locate.Focus();
                Submit(locate);
                yield return WaitFor(() => rows.childCount == 2 && root.focusController.focusedElement == rows[0].Q<Toggle>());
                Assert.That(rows[0].Q<Label>().text, Does.StartWith("#3 ").And.Contain("Warrior/Hero")
                    .And.Contain("AssetLease").And.Not.Contain("`1").And.Contain("未标注").And.Contain("独立持有"));
                Assert.That(rows[1].Q<Label>().text, Does.StartWith("#4 ").And.Contain("归还中"));
                yield return YLTestEntry.CaptureSettledWindow(window, "workbench-blockers-dark", rows[0]);

                var entry = (Foldout)rows[0];
                Assert.That(entry.value, Is.False);
                Assert.That(entry.Q<Label>().text, Does.Not.Contain("Characters/Preview"));
                ResourceWorkbenchViewTests.SendPointerClick(entry.Q<Toggle>(), 0);
                yield return WaitFor(() => entry.value && entry.childCount == 2 && entry[1].worldBound.height > 0);
                Assert.That(((Label)entry[0]).text, Does.Contain("Characters/Preview/Outfit/Warrior/Hero"));
                Assert.That(((Label)entry[1]).text, Does.Contain("AssetLease`1"));
                Assert.That(entry[1].worldBound.yMax, Is.LessThanOrEqualTo(rows[1].worldBound.yMin + 1));
                yield return YLTestEntry.CaptureSettledWindow(window, "workbench-expanded-dark", entry);
                ResourceWorkbenchViewTests.SendPointerClick(entry.Q<Toggle>(), 0);
                yield return WaitFor(() => !entry.value && rows.childCount == 2);
                Assert.That(snapshots.ExpandedSections.Contains("leases"), Is.True);
                search.value = "  AssetLease`1  ";
                yield return WaitFor(() => !results.text.Contains("正在筛选") && results.text.Contains("/ 5"));
                Assert.That(results.text, Does.Contain("命中 1 / 5"));
                yield return WaitFor(() => rows.childCount == 1);
                Assert.That(rows[0].Q<Label>().text, Does.StartWith("#3 ").And.Not.Contain("`1"));
                search.value = "   ";
                yield return WaitFor(() => results.text.Contains("命中 2 / 5") && rows.childCount == 2);

                window.position = new Rect(40, 40, 560, 700);
                YLEditorTheme.SetDark(root, false);
                search.value = "Town";
                yield return WaitFor(() => page.ClassListContains("yl-diagnostics-compact") &&
                    results.text.Contains("命中 1 / 5") && rows.childCount == 1);
                Assert.That(rows[0].Q<Label>().text, Does.StartWith("#4 "));
                Assert.That(toggle.worldBound.yMin, Is.GreaterThanOrEqualTo(search.worldBound.yMax));
                Assert.That(toggle.worldBound.Overlaps(locate.worldBound), Is.False);
                Assert.That(results.worldBound.xMax, Is.LessThanOrEqualTo(page.worldBound.xMax + 1));
                Assert.That(results.worldBound.Overlaps(toggle.worldBound), Is.False);
                AssertLocateButtonFits(locate);
                ResourceWorkbenchViewTests.SendPointerClick(locate, 0);
                yield return WaitFor(() => root.focusController.focusedElement == rows[0].Q<Toggle>());
                yield return YLTestEntry.CaptureSettledWindow(window, "workbench-blockers-light", rows[0]);

                Submit(page.Q<Button>("workbench-diagnostics-events-tab"));
                Submit(page.Q<Button>("workbench-diagnostics-snapshots-tab"));
                window.position = new Rect(40, 40, 950, 690);
                yield return WaitFor(() => !page.ClassListContains("yl-diagnostics-compact") &&
                    page.Q<Label>("workbench-snapshot-results").text.Contains("命中 1 / 5"));
                Assert.That(page.Q<Toggle>("workbench-snapshot-blockers").value, Is.True);
                Assert.That(page.Q<ToolbarSearchField>("workbench-snapshot-filter").value, Is.EqualTo("Town"));
                var restored = page.Q<Toggle>("workbench-snapshot-blockers");
                var restoredSearch = page.Q<ToolbarSearchField>("workbench-snapshot-filter");
                yield return WaitFor(() => Mathf.Abs(restored.worldBound.center.y - restoredSearch.worldBound.center.y) <= 1);
                Assert.That(snapshots.History.Count, Is.EqualTo(1));
            }
            finally
            {
                window.Close();
            }
        }

        private static void AssertLocateButtonFits(Button locate)
        {
            var icon = locate.Q(className: "yl-icon-locate");
            Assert.That(icon, Is.Not.Null);
            Assert.That(icon.pickingMode, Is.EqualTo(PickingMode.Ignore));
            Assert.That(icon.worldBound.xMax, Is.LessThanOrEqualTo(locate.LocalToWorld(locate.contentRect.min).x + 1));
            var size = locate.MeasureTextSize(locate.text, 0, VisualElement.MeasureMode.Undefined,
                0, VisualElement.MeasureMode.Undefined);
            Assert.That(locate.contentRect.width + 1, Is.GreaterThanOrEqualTo(size.x), "定位按钮须容纳图标和全文。");
        }

        [UnityTest]
        [Category("YL.Window")]
        public IEnumerator SnapshotBlockerFilterKeepsMetricsAndFocus()
        {
            // 键、Owner 与“停止阻塞”文本都可能重复。仅依据采样时的租约责任筛选。
            const string Owner = "大厅 · 停止阻塞";
            var report = new ResourceDiagnosticsReport(ResourceSystemState.ShuttingDown, 3, new[]
            {
                new ResourceLeaseDiagnostics(1, "Asset", "Hero", Owner, internalPin: true),
                new ResourceLeaseDiagnostics(2, "Asset", "Hero", Owner, hasScope: true),
                new ResourceLeaseDiagnostics(3, "Asset", "Hero", Owner, blocksShutdown: true),
                new ResourceLeaseDiagnostics(4, "Scene", "Town", Owner, disposed: true, blocksShutdown: true)
            }, scopes: new[] { new ResourceScopeDiagnostics(Owner, false, 1, null) },
                requests: new[]
                {
                    new ResourceRequestDiagnostics(5, ("Load", "Hero", Owner), ResourceRequestStatus.Pending, "")
                },
                hasShutdownAssessment: true);
            var state = new ResourceWorkbenchSnapshotView.State { HasSectionChoice = true };
            state.Record(report, Array.Empty<ResourceDiagnosticsReport>());
            var window = ScriptableObject.CreateInstance<SnapshotWindow>();
            try
            {
                window.ShowUtility();
                window.position = new Rect(40, 40, 950, 690);
                window.Focus();
                var root = window.rootVisualElement;
                var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(FrameworkPackagePaths.AssetPath(
                    typeof(ResourceWorkbenchWindow).Assembly, "Editor/Systems/Resource/Workbench/ResourceWorkbench.uss"));
                Assert.That(sheet, Is.Not.Null);
                root.styleSheets.Add(sheet);
                root.AddToClassList("yl-shell");
                root.AddToClassList("yl-focus-keyboard");
                YLEditorTheme.SetDark(root, true);
                var page = new ResourceWorkbenchDiagnosticsView.State { IsSnapshotSelected = true };
                using var view = new ResourceWorkbenchDiagnosticsView(page, state);
                root.Add(view.Root);
                yield return WaitFor(() => EditorWindow.focusedWindow == window && view.Root.worldBound.width > 700);
                var toggle = root.Q<Toggle>("workbench-snapshot-blockers");
                var filter = root.Q<ToolbarSearchField>("workbench-snapshot-filter");
                var results = root.Q<Label>("workbench-snapshot-results");
                string BlockerCount() => root.Q("workbench-snapshot-blocker-count").Q<Label>(className: "yl-kpi-value").text;
                var metric = root.Q<Button>("workbench-snapshot-metric-leases");
                var locate = root.Q<Button>("workbench-snapshot-locate");
                var rows = root.Q("workbench-snapshot-leases-rows");
                Assert.That(toggle.value, Is.False);
                Assert.That(BlockerCount(), Is.EqualTo("2"));
                toggle.value = true;
                yield return WaitFor(() => results.text.Contains("命中 2 / 6"));
                Assert.That(rows.childCount, Is.Zero, "折叠时仍统计阻塞项，但不应创建明细。");
                Assert.That(root.Q<Foldout>("workbench-snapshot-requests").text, Does.Contain("命中 0 / 1"));
                var scope = root.Q<Foldout>("workbench-snapshot-scopes");
                var scopeMetric = root.Q<Button>("workbench-snapshot-metric-scopes");
                var stats = root.Q<Foldout>("workbench-snapshot-stats");
                stats.value = true;
                yield return WaitFor(() => scopeMetric.worldBound.height > 0);
                Submit(scopeMetric);
                yield return WaitFor(() => root.focusController.focusedElement == scope.Q<Toggle>());
                stats.value = false;
                Assert.That(scope.value, Is.False);

                locate.Focus();
                Submit(locate);
                yield return WaitFor(() => rows.childCount == 2 && root.focusController.focusedElement == rows[0].Q<Toggle>());
                Assert.That(rows[0].Q<Label>().text, Does.StartWith("#3 ").And.Contain("独立持有"));
                Assert.That(rows[1].Q<Label>().text, Does.StartWith("#4 ").And.Contain("归还中"));
                Assert.That(metric.Q<Label>(className: "yl-kpi-value").text, Is.EqualTo("4"));
                yield return YLTestEntry.CaptureSettledWindow(window, "blockers-dark-wide", rows[0]);

                window.position = new Rect(40, 40, 560, 700);
                YLEditorTheme.SetDark(root, false);
                filter.value = "missing";
                yield return WaitFor(() => results.text.Contains("命中 0 / 6"));
                Assert.That(locate.enabledSelf, Is.False);
                filter.value = "tOwN";
                yield return WaitFor(() => results.text.Contains("命中 1 / 6") && rows.childCount == 1 &&
                    view.Root.ClassListContains("yl-diagnostics-compact"));
                Assert.That(rows[0].Q<Label>().text, Does.StartWith("#4 "));
                Assert.That(BlockerCount(), Is.EqualTo("2"));
                Assert.That(metric.Q<Label>(className: "yl-kpi-value").text, Is.EqualTo("4"));
                Assert.That(toggle.worldBound.width, Is.Positive);
                Assert.That(toggle.worldBound.xMax, Is.LessThanOrEqualTo(root.worldBound.xMax));
                Assert.That(toggle.worldBound.Overlaps(filter.worldBound), Is.False);
                Assert.That(toggle.worldBound.Overlaps(locate.worldBound), Is.False);
                metric.Focus();
                Submit(metric);
                yield return WaitFor(() => root.focusController.focusedElement == rows[0].Q<Toggle>());
                yield return YLTestEntry.CaptureSettledWindow(window, "blockers-light-compact", rows[0]);

                Submit(root.Q<Button>("workbench-diagnostics-events-tab"));
                Submit(root.Q<Button>("workbench-diagnostics-snapshots-tab"));
                Assert.That(root.Q<Toggle>("workbench-snapshot-blockers").value, Is.True);
                Assert.That(root.Q<ToolbarSearchField>("workbench-snapshot-filter").value, Is.EqualTo("tOwN"));
                yield return WaitFor(() => root.Q<Label>("workbench-snapshot-results").text.Contains("命中 1 / 6"));
                Assert.That(state.Selected, Is.SameAs(report));
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator BlockerFilterCountsAllMatchesAndCancelsStaleHistoryScans()
        {
            var blockers = Enumerable.Range(1, 121).Select(i =>
                new ResourceLeaseDiagnostics(i, "Asset", "Shared", "owner", blocksShutdown: true));
            var busy = new ResourceDiagnosticsReport(ResourceSystemState.ShuttingDown, 0,
                leases: blockers, hasShutdownAssessment: true);
            var unknown = new ResourceDiagnosticsReport(ResourceSystemState.ShuttingDown, 0, new[]
            {
                new ResourceLeaseDiagnostics(1, "Asset", "Shared", "owner", requestHeld: true)
            });
            var drained = new ResourceDiagnosticsReport(ResourceSystemState.ShuttingDown, 0,
                hasShutdownAssessment: true);
            var state = new ResourceWorkbenchSnapshotView.State { IsHistoryExpanded = true };
            state.Record(busy, new[] { unknown, drained, busy });
            var window = OpenWindow();
            try
            {
                using var view = new ResourceWorkbenchSnapshotView(state);
                var root = view.Root;
                window.rootVisualElement.Add(root);
                var toggle = root.Q<Toggle>("workbench-snapshot-blockers");
                var filter = root.Q<ToolbarSearchField>("workbench-snapshot-filter");
                var results = root.Q<Label>("workbench-snapshot-results");
                string BlockerCount() => root.Q("workbench-snapshot-blocker-count").Q<Label>(className: "yl-kpi-value").text;
                toggle.value = true;
                var rows = root.Q("workbench-snapshot-leases-rows");
                yield return WaitFor(() => rows.childCount == 100 && results.text.Contains("命中 121 / 121"));
                Assert.That(root.Q<Label>("workbench-snapshot-leases-status").text, Does.Contain("共 121 条"));
                filter.value = "stale filter";
                Submit(root.Q<Button>("workbench-snapshot-history-0"));
                Assert.That(BlockerCount(), Is.EqualTo("尚未判定"));
                Assert.That(results.text, Does.Contain("尚未判定"));
                Assert.That(root.Q<Button>("workbench-snapshot-locate").enabledSelf, Is.False);
                Submit(root.Q<Button>("workbench-snapshot-history-1"));
                Assert.That(BlockerCount(), Is.EqualTo("0"));
                Assert.That(results.text, Does.Contain("无停止阻塞"));
                Submit(root.Q<Button>("workbench-snapshot-history-2"));
                filter.value = "discarded";
                toggle.value = false;
                filter.value = "";
                Submit(root.Q<Button>("workbench-snapshot-history-0"));
                var current = root.Q("workbench-snapshot-leases-rows");
                yield return WaitFor(() => current.childCount == 1);
                Assert.That(current[0].Q<Label>().text, Does.Contain("请求暂存"));
                Assert.That(results.text, Is.EqualTo("共 1 条记录"));
                Assert.That(state.History.Count, Is.EqualTo(3));
            }
            finally
            {
                window.Close();
            }
        }

        private static string[] ExpandedSections(VisualElement root) =>
            root.Q("workbench-snapshot-details").Query<Foldout>(className: "yl-snapshot-section").ToList()
                .Where(section => section.value).Select(section => section.name).ToArray();

        private static ResourceDiagnosticsReport CreateReport(ResourceSystemState state, params ResourceRequestDiagnostics[] rows) =>
            new(state, 3, requests: rows);

        private static SnapshotWindow OpenWindow()
        {
            var window = ScriptableObject.CreateInstance<SnapshotWindow>();
            window.Show();
            return window;
        }

        private static void Submit(Button button)
        {
            Assert.That(button, Is.Not.Null);
            Assert.That(button.enabledInHierarchy, Is.True);
            using var submit = NavigationSubmitEvent.GetPooled();
            submit.target = button;
            button.SendEvent(submit);
        }

        private static IEnumerator WaitFor(Func<bool> condition)
        {
            double deadline = EditorApplication.timeSinceStartup + 10;
            while (!condition() && EditorApplication.timeSinceStartup < deadline)
            {
                yield return null;
            }
            Assert.That(condition(), Is.True, "The snapshot view did not reach the expected state.");
        }

        private sealed class SnapshotWindow : EditorWindow
        {
        }
    }
}
