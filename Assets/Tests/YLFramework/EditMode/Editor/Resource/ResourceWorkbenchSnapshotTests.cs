using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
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
                Assert.That(root.Q<Button>("workbench-snapshot-capture").enabledSelf, Is.False);
                Assert.That(root.Q<Button>("workbench-snapshot-copy").enabledSelf, Is.False);
                Assert.That(root.Q<Label>("workbench-snapshot-empty").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            }

            var report = CreateReport(ResourceSystemState.Ready);
            state.Record(report, Array.Empty<ResourceDiagnosticsReport>());
            using var view = new ResourceWorkbenchSnapshotView(state);
            Assert.That(view.Root.Q<Button>("workbench-snapshot-capture").enabledSelf, Is.False);
            Assert.That(view.Root.Q<Button>("workbench-snapshot-copy").enabledSelf, Is.True);
            Assert.That(view.Root.Q<Label>("workbench-snapshot-availability").text, Does.Contain("编辑态"));
            Assert.That(view.Root.Q<Label>("workbench-snapshot-privacy").text, Does.Contain("分享前请脱敏"));
            Assert.That(view.Root.Q<Label>("workbench-snapshot-summary").text, Does.Contain("最新采集"));
            Assert.That(view.Root.Q<Foldout>("workbench-snapshot-history").text, Is.EqualTo("快照历史（0）"));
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
                    Assert.That(foldout.text, Is.EqualTo("快照历史（13）"));
                    Assert.That(foldout.Query<Button>(className: "yl-snapshot-history-row").ToList().Count, Is.EqualTo(12));
                    Assert.That(foldout.Q("workbench-snapshot-history-0"), Is.Null);

                    Submit(foldout.Q<Button>("workbench-snapshot-history-older"));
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
                Assert.That(reopened.Root.Q<Button>("workbench-snapshot-history-0"), Is.Not.Null);
                Submit(reopened.Root.Q<Button>("workbench-snapshot-copy"));
                string copied = EditorGUIUtility.systemCopyBuffer;
                Assert.That(copied, Does.Contain("UTC").And.Contain("服务状态 已关闭").And.Contain("请求 2"));
                foreach (string secret in new[] { Key, Owner, Url, Cause })
                {
                    Assert.That(copied, Does.Not.Contain(secret));
                }

                var feedback = reopened.Root.Q<Label>("workbench-snapshot-copy-feedback");
                Assert.That(feedback.text, Is.EqualTo("已复制责任快照摘要"));
                Assert.That(feedback.style.display.value, Is.EqualTo(DisplayStyle.Flex));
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
            var matching = Enumerable.Range(1, 100).Select(index =>
                new ResourceRequestDiagnostics(index, ("Load", "matching-key", "owner"), ResourceRequestStatus.Pending, ""));
            var rows = matching.Append(
                new ResourceRequestDiagnostics(101, ("Load", "another-key", "owner"), ResourceRequestStatus.Failed, ErrorText));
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
                yield return WaitFor(() => resolved.childCount == 100 && status.style.display.value == DisplayStyle.None);

                var input = view.Root.Q<TextField>("workbench-snapshot-filter");
                input.value = "";
                yield return WaitFor(() => status.text.Contains("已显示前 100 条"));
                Assert.That(resolved.childCount, Is.EqualTo(100));

                input.value = "discarded-query";
                input.value = "CAUSE-ONLY";
                yield return WaitFor(() => resolved.childCount == 1 && status.style.display.value == DisplayStyle.None);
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
        public IEnumerator SearchingManyRequestsDoesNotDelayAQuickMatchInAnotherExpandedSection()
        {
            const string Query = "scope-match";
            var request = new ResourceRequestDiagnostics(
                1, ("Load", "other-key", "owner"), ResourceRequestStatus.Pending, "");
            var scopes = new[] { new ResourceScopeDiagnostics(Query, false, 0, null) };
            var report = new ResourceDiagnosticsReport(ResourceSystemState.Ready, 0, null, scopes, null,
                Enumerable.Repeat(request, 10000), null, null, null);
            var state = new ResourceWorkbenchSnapshotView.State { Filter = Query };
            state.Record(report, Array.Empty<ResourceDiagnosticsReport>());
            state.ExpandedSections.Add("scopes");
            var window = OpenWindow();
            try
            {
                using var view = new ResourceWorkbenchSnapshotView(state);
                window.rootVisualElement.Add(view.Root);
                yield return WaitFor(() => view.Root.panel != null);
                var scopeRows = view.Root.Q("workbench-snapshot-scopes-rows");
                yield return WaitFor(() => scopeRows.childCount == 1);
                Assert.That(scopeRows.Q<Label>().text, Does.Contain(Query));
                Assert.That(view.Root.Q<Label>("workbench-snapshot-requests-status").text, Is.EqualTo("正在筛选…"));
                Assert.That(view.Root.Q("workbench-snapshot-requests-rows").childCount, Is.Zero);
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
