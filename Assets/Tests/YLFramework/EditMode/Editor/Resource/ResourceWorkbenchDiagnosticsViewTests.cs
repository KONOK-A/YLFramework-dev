using System;
using System.Collections;
using System.Diagnostics;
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
    public sealed class ResourceWorkbenchDiagnosticsViewTests
    {
        [Test]
        public void EventProjectionReusesRowsAndHandlesSequenceReuse()
        {
            var state = new ResourceWorkbenchDiagnosticsView.State();
            var first = Row(sequence: 1, requestId: 11, ResourceRequestStatus.Succeeded);
            var failed = Row(sequence: 2, requestId: 12, ResourceRequestStatus.Failed, isLate: true);
            Assert.That(state.UpdateEvents(new[] { first, failed }, 0), Is.True);
            var original = state.DisplayedEvents;
            var selected = state.Events[0];
            state.Selected = selected;

            Assert.That(state.UpdateEvents(new[] { first, failed }, 0), Is.False);
            Assert.That(state.DisplayedEvents, Is.SameAs(original));
            Assert.That(original[0], Does.StartWith("#2 session 1 request 12 Snapshot DiagnosticId 5 load 18 work 23"));
            Assert.That(original[0], Does.Contain("key 0000000000000ACE owner 000000000000002A"));
            Assert.That(original[0], Does.EndWith("Failed LoadFailed (late)"));

            var next = Row(sequence: 3, requestId: 13, ResourceRequestStatus.Pending);
            Assert.That(state.UpdateEvents(new[] { failed, next }, 1), Is.True);
            Assert.That(state.Dropped, Is.EqualTo(1));
            Assert.That(state.Events[1], Is.SameAs(selected));
            Assert.That(state.DisplayedEvents[1], Is.SameAs(original[0]));
            Assert.That(state.Selected, Is.SameAs(selected));

            var afterClear = Row(sequence: 1, requestId: 14, ResourceRequestStatus.Succeeded);
            var afterClearNext = Row(sequence: 2, requestId: 15, ResourceRequestStatus.Succeeded);
            Assert.That(state.UpdateEvents(new[] { afterClear, afterClearNext }, 0), Is.True);
            Assert.That(state.Dropped, Is.Zero);
            Assert.That(state.Selected, Is.Null);
            Assert.That(state.DisplayedEvents[0], Does.Contain("request 15").And.Not.Contain("(late)"));
        }

        [UnityTest]
        public IEnumerator EditReservationUsesTheMenuFlagWithoutRefreshingTheEventProjection()
        {
            bool wasArmed = ResourceEventHistory.IsNextPlayArmed;
            ResourceWorkbenchWindow window = null;
            try
            {
                ResourceEventHistory.SetNextPlayRecording(false);
                window = ScriptableObject.CreateInstance<ResourceWorkbenchWindow>();
                window.ShowUtility();
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q("workbench-tab-diagnostics")?.panel != null);
#if UNITY_6000_0_OR_NEWER
                root.Q<TabView>("workbench-pages").activeTab = root.Q<Tab>("workbench-tab-diagnostics");
#else
                Submit(root.Q<Button>("workbench-tab-diagnostics"));
#endif
                yield return WaitFor(() => root.Q<Button>("workbench-event-record")?.panel != null);
                var record = root.Q<Button>("workbench-event-record");
                var status = root.Q<Label>("workbench-event-record-status");
                var cached = window.DisplayedEvents;
                var revision = ResourceEventHistory.Revision;
                Assert.That(root.Q<IMGUIContainer>("workbench-diagnostics"), Is.Null);
                Assert.That(record.text, Is.EqualTo("预约下次运行"));
                Submit(record);
                Assert.That(ResourceEventHistory.IsNextPlayArmed, Is.True);
                Assert.That(record.text, Is.EqualTo("取消预约"));
                Assert.That(status.text, Is.EqualTo("已预约下次运行"));
                Submit(record);
                Assert.That(ResourceEventHistory.IsNextPlayArmed, Is.False);

                ResourceWorkbenchWindow.ArmNextPlay();
                yield return WaitFor(() => record.text == "取消预约");
                Assert.That(ResourceEventHistory.Revision, Is.EqualTo(revision));
                Assert.That(window.DisplayedEvents, Is.SameAs(cached));

                Submit(root.Q<Button>("workbench-diagnostics-snapshots-tab"));
                Assert.That(root.Q("workbench-event-list"), Is.Null);
                Submit(root.Q<Button>("workbench-diagnostics-events-tab"));
                Assert.That(root.Q<Button>("workbench-event-record").text, Is.EqualTo("取消预约"));
                Assert.That(window.DisplayedEvents, Is.SameAs(cached));
            }
            finally
            {
                ResourceEventHistory.SetNextPlayRecording(wasArmed);
                if (window)
                {
                    window.Close();
                }
            }
        }

        private static ResourceEventRow Row(long sequence, long requestId, ResourceRequestStatus status, bool isLate = false)
        {
            var trace = new ResourceEventTrace
            {
                SessionId = 1,
                Source = ResourceEventSource.ScopeLoad,
                Id = requestId,
                LoadId = 18,
                WorkId = 23,
                DiagnosticId = 5,
                KeyFingerprint = 0xACE,
                OwnerFingerprint = 0x2A,
                Started = Stopwatch.GetTimestamp()
            };
            ResourceError? error = status == ResourceRequestStatus.Failed ? ResourceError.LoadFailed : null;
            return new ResourceEventRow(sequence, trace, ResourceEventKind.Terminal, status, error, isLate);
        }

        private static void Submit(Button button)
        {
            Assert.That(button, Is.Not.Null);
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
            Assert.That(condition(), Is.True, "The diagnostics Toolkit view did not reach the expected state.");
        }
    }
}
