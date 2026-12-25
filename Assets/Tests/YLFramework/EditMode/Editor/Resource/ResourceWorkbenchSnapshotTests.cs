using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Resource;
using YLFramework.Resource;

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
            string clipboard = EditorGUIUtility.systemCopyBuffer;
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
                Submit(reopened.Root.Q<Button>("workbench-snapshot-copy"));
                string copied = EditorGUIUtility.systemCopyBuffer;
                Assert.That(copied, Does.Contain("UTC").And.Contain("服务状态 已关闭").And.Contain("请求 2"));
                foreach (string secret in new[] { Key, Owner, Url, Cause })
                {
                    Assert.That(copied, Does.Not.Contain(secret));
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
                EditorGUIUtility.systemCopyBuffer = clipboard;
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
                var cause = resolved.Q<Label>(className: "yl-snapshot-row-error");
                Assert.That(cause.text, Is.EqualTo(ErrorText));
                Assert.That(cause.enableRichText, Is.False);
                Assert.That(view.Root.Query<Foldout>().ToList().Count, Is.EqualTo(8));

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
            var report = new ResourceDiagnosticsReport(ResourceSystemState.Ready, 0, null, scopes, null,
                Enumerable.Repeat(request, 10000), null, null, null);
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
                new[] { new ResourceLeaseDiagnostics(1, "Asset", Query, "owner", false, false, false) },
                new[]
                {
                    new ResourceScopeDiagnostics("other", false, 0, ""),
                    new ResourceScopeDiagnostics("first-scope", false, 0, Query)
                },
                new[] { Query },
                new[] { new ResourceRequestDiagnostics(2, ("Load", "other", "owner"), ResourceRequestStatus.Pending, "") },
                new[] { new ResourcePoolDiagnostics(Query, default, "scene", false, 0, 0, 0, 0) },
                new[] { new ResourceSceneDiagnostics(1, "scene-key", "owner", "Loading", "scene", false, Query) },
                new[] { new ResourceDrainDiagnostics("Load", Query, "owner") });
            var state = new ResourceWorkbenchSnapshotView.State { Filter = Query };
            state.ExpandedSections.Clear();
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
                    scroll.focusController.focusedElement == scopeRows[0]);
                var target = scopeRows[0];
                Assert.That(scope.value, Is.True);
                Assert.That(target.Q<Label>().text, Does.Contain("first-scope"));
                Assert.That(target.ClassListContains("yl-snapshot-row--located"), Is.True);
                Assert.That(scroll.scrollOffset.y, Is.GreaterThan(0));
                Assert.That(target.worldBound.yMin, Is.GreaterThanOrEqualTo(scroll.contentViewport.worldBound.yMin - 1));
                Assert.That(target.worldBound.yMax, Is.LessThanOrEqualTo(scroll.contentViewport.worldBound.yMax + 1));
                yield return WaitFor(() => !target.ClassListContains("yl-snapshot-row--located"));
                Assert.That(target.ClassListContains("yl-snapshot-location-fading"), Is.False);
                Assert.That(scroll.focusController.focusedElement, Is.SameAs(target));
                Assert.That(target.focusable, Is.True);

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

        private static ResourceDiagnosticsReport CreateReport(ResourceSystemState state, params ResourceRequestDiagnostics[] rows) =>
            new(state, 3, null, null, null, rows, null, null, null);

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
