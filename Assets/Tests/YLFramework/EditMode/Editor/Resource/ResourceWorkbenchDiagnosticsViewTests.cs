using System;
using System.Collections;
using System.Diagnostics;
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
using static YLFramework.Tests.Resource.ResourceWorkbenchDeliveryTests;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables")]
    public sealed class ResourceWorkbenchDiagnosticsViewTests
    {
        [UnityTest]
        public IEnumerator StandaloneControlsCanReapplyTheThemeWithoutChangingSiblingPanels()
        {
            var window = ScriptableObject.CreateInstance<DiagnosticsWindow>();
            window.Show();
            try
            {
                var root = window.rootVisualElement;
                var content = new VisualElement();
                var sibling = new VisualElement();
                root.Add(content);
                root.Add(sibling);
                var action = new Button { text = "应用" };
                action.AddToClassList("yl-primary");
                content.Add(action);
                Assert.That(YLEditorTheme.Apply(content), Is.True);
                int sheetCount = content.styleSheets.count;
                Assert.That(YLEditorTheme.Apply(content), Is.True);
                Assert.That(content.styleSheets.count, Is.EqualTo(sheetCount));
                Assert.That(YLEditorTheme.Apply(sibling), Is.True);
                YLEditorTheme.SetDark(sibling, false);

                foreach (bool dark in new[] { true, false, true })
                {
                    YLEditorTheme.SetDark(content, dark);
                    Assert.That(ColorUtility.TryParseHtmlString(dark ? "#316DCA" : "#0969DA", out var primary), Is.True);
                    yield return WaitFor(() => action.resolvedStyle.backgroundColor == primary &&
                        action.resolvedStyle.color == Color.white && action.worldBound.height >= 25f);
                    Assert.That(sibling.ClassListContains("yl-dark"), Is.False);
                    Assert.That(sibling.ClassListContains("yl-light"), Is.True);
                    Assert.That(root.ClassListContains("yl-shell"), Is.False);
                }
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator EventAndSnapshotSearchControlsShareTheWorkbenchTheme()
        {
            var history = new ResourceWorkbenchSnapshotView.State();
            var report = new ResourceDiagnosticsReport(ResourceSystemState.Ready, work: 1);
            history.Record(report, Array.Empty<ResourceDiagnosticsReport>());
            var window = ScriptableObject.CreateInstance<DiagnosticsWindow>();
            window.Show();
            try
            {
                var root = window.rootVisualElement;
                var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(FrameworkPackagePaths.AssetPath(
                    typeof(ResourceWorkbenchWindow).Assembly, "Editor/Systems/Resource/Workbench/ResourceWorkbench.uss"));
                Assert.That(sheet, Is.Not.Null);
                root.styleSheets.Add(sheet);
                root.AddToClassList("yl-shell");
                using var view = new ResourceWorkbenchDiagnosticsView(new ResourceWorkbenchDiagnosticsView.State(), history);
                root.Add(view.Root);
                foreach (var id in new[] { "workbench-event-filter", "workbench-snapshot-filter" })
                {
                    if (id == "workbench-snapshot-filter")
                    {
                        Submit(root.Q<Button>("workbench-diagnostics-snapshots-tab"));
                    }
                    var search = root.Q<ToolbarSearchField>(id);
                    Assert.That(search, Is.Not.Null);
                    if (id == "workbench-event-filter")
                    {
                        Assert.That(search.tooltip, Does.Contain("指纹").And.Contain("迟到标记"));
                    }
                    else
                    {
                        Assert.That(search.tooltip, Is.Null.Or.Empty);
                    }
                    var placeholder = search.parent.Q<Label>(className: "yl-search-placeholder");
                    Assert.That(placeholder.text, Does.Contain("搜索"));
                    Assert.That(placeholder.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                    search.value = "测试筛选";
                    Assert.That(placeholder.style.display.value, Is.EqualTo(DisplayStyle.None));
                    foreach (var isDark in new[] { true, false })
                    {
                        root.EnableInClassList("yl-dark", isDark);
                        root.EnableInClassList("yl-light", !isDark);
                        yield return ResourceWorkbenchViewTests.VerifySearchControls(search, isDark);
                    }
                    if (id == "workbench-snapshot-filter")
                    {
                        var locate = root.Q<Button>("workbench-snapshot-locate");
                        var blockers = root.Q<Toggle>("workbench-snapshot-blockers");
                        Assert.That(blockers.text, Is.EqualTo("仅看停止阻塞"));
                        Assert.That(blockers.value, Is.False);
                        Assert.That(blockers.worldBound.Overlaps(search.worldBound), Is.False);
                        Assert.That(blockers.worldBound.Overlaps(locate.worldBound), Is.False);
                        var metrics = root.Query(className: "yl-snapshot-metric").ToList();
                        var stats = root.Q<Foldout>("workbench-snapshot-stats");
                        Assert.That(stats.value, Is.False);
                        Assert.That(metrics.Count, Is.EqualTo(9));
                        Assert.That(metrics.Count(metric => !stats.Contains(metric)), Is.EqualTo(3));
                        stats.value = true;
                        yield return WaitFor(() => metrics.All(metric => metric.layout.width > 0));
                        Assert.That(locate.worldBound.center.y, Is.EqualTo(search.worldBound.center.y).Within(1));
                        foreach (var metric in metrics)
                        {
                            Assert.That(metric.layout.width, Is.EqualTo(metrics[0].layout.width).Within(1),
                                string.Join(", ", metrics.Select(item => item.layout.ToString())));
                        }
                    }
                    var clear = search.Q(className: "unity-search-field-base__cancel-button");
                    ResourceWorkbenchViewTests.SendPointerClick(clear, 0);
                    yield return WaitFor(() => string.IsNullOrEmpty(search.value));
                    root.Q<Button>("workbench-diagnostics-events-tab").Focus();
                    yield return WaitFor(() => placeholder.style.display.value == DisplayStyle.Flex);
                }
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator EventHeaderTracksVisibleColumnsWhenFilteringRemovesTheScrollbar()
        {
            var state = new ResourceWorkbenchDiagnosticsView.State();
            state.RefreshEvents();
            var events = new ResourceEventRow[80];
            for (int i = 0; i < events.Length; i++)
            {
                events[i] = Row(i + 1, i + 1, i == 0 ? ResourceRequestStatus.Failed : ResourceRequestStatus.Succeeded);
            }
            state.UpdateEvents(events, dropped: 0);
            var window = ScriptableObject.CreateInstance<DiagnosticsWindow>();
            try
            {
                var root = ShowEventPanel(window);
                using var view = new ResourceWorkbenchDiagnosticsView(state, new ResourceWorkbenchSnapshotView.State());
                root.Add(view.Root);
                var list = root.Q<ListView>("workbench-event-list");
                var scroll = list.Q<ScrollView>();
                var header = root.Q(className: "yl-diagnostics-event-header");
                var all = root.Q<Button>("workbench-event-all");
                var failed = root.Q<Button>("workbench-event-failures");
                var search = root.Q("workbench-event-filter");
                foreach (bool filter in new[] { false, true, false })
                {
                    Submit(filter ? failed : all);
                    yield return WaitFor(() => list.itemsSource.Count == (filter ? 1 : events.Length) &&
                        list.GetRootElementForIndex(0)?.layout.width > 0 &&
                        (scroll.verticalScroller.resolvedStyle.display == DisplayStyle.Flex) == !filter);
                    yield return null;
                    var row = list.GetRootElementForIndex(0);
                    Assert.That(header.worldBound.xMin, Is.EqualTo(list.worldBound.xMin).Within(1));
                    Assert.That(header.worldBound.xMax, Is.EqualTo(list.worldBound.xMax).Within(1));
                    foreach (string part in new[] { "sequence", "source", "status", "elapsed", "diagnostic", "late" })
                    {
                        string column = "yl-diagnostics-event-" + part;
                        var title = header.Q<Label>(className: column);
                        var value = row.Q<Label>(className: column);
                        Assert.That(value, Is.Not.Null, column);
                        string bounds = $"{column}，筛选 {filter}，标题 {title.worldBound}，值 {value.worldBound}，" +
                            $"表头 {header.worldBound}，行 {row.worldBound}，内容 {row.contentRect}";
                        Assert.That(value.worldBound.xMin, Is.EqualTo(title.worldBound.xMin).Within(1), bounds);
                        Assert.That(value.worldBound.xMax, Is.EqualTo(title.worldBound.xMax).Within(1), bounds);
                        if (part == "status")
                        {
                            var elapsed = row.Q<Label>(className: "yl-diagnostics-event-elapsed");
                            Assert.That(value.worldBound.center.y, Is.EqualTo(elapsed.worldBound.center.y).Within(1), bounds);
                            Assert.That(elapsed.worldBound.xMin - value.worldBound.xMax, Is.GreaterThanOrEqualTo(6), bounds);
                        }
                    }
                    Assert.That(all.worldBound.center.y, Is.EqualTo(search.worldBound.center.y).Within(1));
                    Assert.That(failed.worldBound.xMin, Is.EqualTo(all.worldBound.xMax).Within(1));
                    Assert.That(failed.parent.worldBound.xMax - failed.worldBound.xMax,
                        Is.EqualTo(all.worldBound.xMin - all.parent.worldBound.xMin).Within(1));
                }
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator CompactEventSelectionKeepsTheMatchingSummaryAndRowInView()
        {
            var state = new ResourceWorkbenchDiagnosticsView.State();
            state.RefreshEvents();
            state.UpdateEvents(new[]
            {
                Row(1, 11, ResourceRequestStatus.Succeeded),
                Row(2, 12, ResourceRequestStatus.Canceled, isLate: true),
                Row(3, 13, ResourceRequestStatus.Failed),
                Row(4, 14, ResourceRequestStatus.Succeeded)
            }, dropped: 2);
            var window = ScriptableObject.CreateInstance<DiagnosticsWindow>();
            try
            {
                var root = ShowEventPanel(window);
                using var view = new ResourceWorkbenchDiagnosticsView(state, new ResourceWorkbenchSnapshotView.State());
                root.Add(view.Root);
                var list = root.Q<ListView>("workbench-event-list");
                var viewport = list.Q<ScrollView>().contentViewport;
                var detail = root.Q<Label>("workbench-event-detail");
                var summary = root.Q("workbench-event-summary") as TextElement;
                var filter = root.Q<ToolbarSearchField>("workbench-event-filter");
                yield return WaitFor(() => list.GetRootElementForIndex(3)?.layout.width > 0);
                var success = list.GetRootElementForIndex(0).Q<Label>(className: "yl-diagnostics-event-status");
                var failure = list.GetRootElementForIndex(1).Q<Label>(className: "yl-diagnostics-event-status");
                Assert.That(success.resolvedStyle.backgroundColor.a, Is.LessThan(failure.resolvedStyle.backgroundColor.a));

                list.SetSelection(1);
                // 最小窗口扣除双行顶栏后，诊断页约有 287 点高度。
                root.style.width = 540;
                root.style.height = 287;
                yield return WaitFor(() => view.Root.ClassListContains("yl-diagnostics-compact"));
                yield return VerifySelection(1, "失败");
                Assert.That(summary.text, Does.Contain("LoadFailed").And.Contain("ScopeLoad").And.Contain("请求 13"));
                var raw = root.Q<ScrollView>("workbench-event-raw");
                var toggle = root.Q<Button>("workbench-event-toggle-raw");
                var arrow = toggle.Q(className: "yl-icon-chevron-right");
                Assert.That(arrow.resolvedStyle.backgroundImage.texture, Is.Not.Null);
                Assert.That(arrow.pickingMode, Is.EqualTo(PickingMode.Ignore));
                Assert.That(toggle.ClassListContains("yl-disclosure-open"), Is.False);
                Assert.That(raw.style.display.value, Is.EqualTo(DisplayStyle.None));
                Submit(toggle);
                yield return WaitFor(() => raw.contentViewport.layout.height > 0 && raw.Contains(detail));
                Assert.That(toggle.ClassListContains("yl-disclosure-open"), Is.True);
                Assert.That(arrow.worldBound.xMax, Is.LessThanOrEqualTo(toggle.worldBound.xMax));
                yield return VerifySelection(1, "失败");
                var more = root.Q<Button>("workbench-event-more");
                Submit(more);
                var clear = root.Q<Button>("workbench-event-clear");
                yield return WaitFor(() => clear.layout.width > 0);
                yield return VerifySelection(1, "失败");
                Assert.That(clear.worldBound.xMax, Is.LessThanOrEqualTo(root.worldBound.xMax));
                Assert.That(raw.contentViewport.layout.height, Is.GreaterThanOrEqualTo(44));
                Assert.That(raw.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax));
                var help = root.Q<Button>("workbench-help-diagnostics");
                Submit(help);
                var note = root.Q<Label>("workbench-help-diagnostics-note");
                yield return WaitFor(() => note.layout.height > 0);
                yield return VerifySelection(1, "失败");
                Assert.That(note.isElided, Is.False);
                Assert.That(raw.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax));
                // 分别计算的浮点边界在 175% 缩放下可能有一个尾数位的舍入误差。
                float scale = EditorGUIUtility.pixelsPerPoint;
                Assert.That(Mathf.RoundToInt(toggle.worldBound.yMax * scale),
                    Is.LessThanOrEqualTo(Mathf.RoundToInt(raw.worldBound.yMin * scale)));
                Submit(help);
                Submit(more);
                Submit(toggle);
                Assert.That(toggle.ClassListContains("yl-disclosure-open"), Is.False);
                Assert.That(toggle.Q(className: "yl-icon-chevron-right"), Is.SameAs(arrow));
                Assert.That(raw.style.display.value, Is.EqualTo(DisplayStyle.None));
                list.SetSelection(2);
                yield return VerifySelection(2, "取消");
                Assert.That(summary.text, Does.Contain("迟到").And.Contain("请求 12").And.Not.Contain("LoadFailed"));

                filter.value = "成功";
                Assert.That(list.itemsSource.Count, Is.EqualTo(2));
                Assert.That(list.selectedIndex, Is.EqualTo(-1));
                Assert.That(detail.text, Is.Empty);
                Assert.That(summary.text, Is.Empty);
                filter.value = "";
                yield return VerifySelection(2, "取消");

                IEnumerator VerifySelection(int index, string status)
                {
                    var item = state.Events[index];
                    Assert.That(list.selectedIndex, Is.EqualTo(index));
                    Assert.That(state.Selected, Is.SameAs(item));
                    Assert.That(detail.text, Is.EqualTo(item.Text));
                    Assert.That(detail.tooltip, Is.Null.Or.Empty);
                    Assert.That(detail.selection.isSelectable, Is.True);
                    Assert.That(summary, Is.Not.Null);
                    yield return null;
                    yield return WaitFor(() => list.GetRootElementForIndex(index) is { } row &&
                        row.layout.height > 0 && row.worldBound.yMin >= viewport.worldBound.yMin - 1 &&
                        row.worldBound.yMax <= viewport.worldBound.yMax + 1 && summary.layout.height > 0,
                        () => $"选中行 {index} {list.GetRootElementForIndex(index)?.worldBound}，视口 {viewport.worldBound}。");
                    Assert.That(summary.text, Does.Contain($"#{item.Row.Sequence}").And.Contain(status)
                        .And.Contain($"{item.Row.ElapsedMilliseconds:F2} ms"));
                    Assert.That(summary.isElided, Is.False);
                    Assert.That(summary.worldBound.yMin, Is.GreaterThanOrEqualTo(list.worldBound.yMax - 1));
                    Assert.That(summary.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax + 1));
                    var visible = list.GetRootElementForIndex(index).Query<Label>().ToList()
                        .FindAll(label => label.layout.width > 0 && label.layout.height > 0 && !label.isElided);
                    Assert.That(visible.Exists(label => label.text.Contains(status)), Is.True);
                    Assert.That(visible.Exists(label => label.text.Contains("迟到")), Is.EqualTo(item.Row.Late));
                }
            }
            finally
            {
                window.Close();
            }
        }

        private static VisualElement ShowEventPanel(DiagnosticsWindow window)
        {
            window.Show();
            var root = window.rootVisualElement;
            root.style.width = 960;
            root.style.height = 500;
            root.styleSheets.Add(AssetDatabase.LoadAssetAtPath<StyleSheet>(FrameworkPackagePaths.AssetPath(
                typeof(ResourceWorkbenchWindow).Assembly, "Editor/Systems/Resource/Workbench/ResourceWorkbench.uss")));
            root.AddToClassList("yl-shell");
            root.AddToClassList("yl-dark");
            return root;
        }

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
        public IEnumerator SelectedSegmentKeepsKeyboardFocusRingUnderThePointerInBothThemes()
        {
            var window = ScriptableObject.CreateInstance<DiagnosticsWindow>();
            window.position = new Rect(40, 40, 950, 600);
            window.wantsMouseMove = true;
            window.Show();
            window.Focus();
            try
            {
                var root = window.rootVisualElement;
                root.AddToClassList("yl-shell");
                var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(FrameworkPackagePaths.AssetPath(
                    typeof(ResourceWorkbenchWindow).Assembly, "Editor/Systems/Resource/Workbench/ResourceWorkbench.uss"));
                Assert.That(sheet, Is.Not.Null);
                root.styleSheets.Add(sheet);
                YLEditorInteraction.BindWindow(root);
                using var view = new ResourceWorkbenchDiagnosticsView(new ResourceWorkbenchDiagnosticsView.State(),
                    new ResourceWorkbenchSnapshotView.State());
                root.Add(view.Root);
                foreach (var (activeId, nextId) in new[]
                {
                    ("workbench-diagnostics-events-tab", "workbench-diagnostics-snapshots-tab"),
                    ("workbench-event-all", "workbench-event-failures")
                })
                {
                    var active = root.Q<Button>(activeId);
                    var next = root.Q<Button>(nextId);
                    bool isHovered = false;
                    active.RegisterCallback<PointerEnterEvent>(_ => isHovered = true);
                    active.RegisterCallback<PointerLeaveEvent>(_ => isHovered = false);
                    yield return WaitFor(() => active.worldBound.height > 0 && next.worldBound.height > 0);
                    foreach (bool isDark in new[] { true, false })
                    {
                        root.EnableInClassList("yl-dark", isDark);
                        root.EnableInClassList("yl-light", !isDark);
                        // 等换肤和窗口激活完成，再按当前命中区域模拟指针与键盘的交接。
                        yield return null;
                        yield return WaitFor(() => EditorWindow.focusedWindow == window &&
                            root.panel.Pick(active.worldBound.center) == active &&
                            root.panel.Pick(next.worldBound.center) == next);
                        window.SendEvent(new Event { type = EventType.MouseMove, mousePosition = next.worldBound.center });
                        next.Focus();
                        yield return WaitFor(() => root.focusController.focusedElement == next);
                        window.SendEvent(new Event { type = EventType.MouseMove, mousePosition = active.worldBound.center });
                        yield return WaitFor(() => isHovered, () => $"Pointer did not enter {activeId}.");
                        window.SendEvent(new Event
                        {
                            type = EventType.KeyDown,
                            keyCode = KeyCode.Tab,
                            character = '\t',
                            modifiers = EventModifiers.Shift
                        });
                        yield return WaitFor(() => root.focusController.focusedElement == active);
                        Assert.That(active.ClassListContains("yl-tab-active"), Is.True);
                        Assert.That(root.ClassListContains("yl-focus-keyboard"), Is.True);
                        Assert.That(ColorUtility.TryParseHtmlString(isDark ? "#8FC9FF" : "#0550AE", out var ring), Is.True);
                        Assert.That(ColorUtility.TryParseHtmlString(isDark ? "#2F486A" : "#DDF4FF", out var selected), Is.True);
                        yield return WaitFor(() => active.resolvedStyle.borderTopColor == ring &&
                            active.resolvedStyle.backgroundColor == selected, () =>
                            $"{activeId} dark={isDark} hover={isHovered}, border=" +
                            $"{ColorUtility.ToHtmlStringRGBA(active.resolvedStyle.borderTopColor)}, fill=" +
                            $"{ColorUtility.ToHtmlStringRGBA(active.resolvedStyle.backgroundColor)}.");
                        Assert.That(isHovered, Is.True, $"{activeId} 暗色={isDark}，键盘切换焦点后指针应仍位于选中项上。");
                    }
                }
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator WorkbenchTogglesEditReservationWithoutRefreshingTheEventProjection()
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
                Assert.That(record.enabledSelf, Is.True);
                Assert.That(record.text, Is.EqualTo("下次运行时录制"));
                Assert.That(record.tooltip, Does.Contain("下次进入 Play Mode").And.Contain("预约也会失效"));
                Assert.That(status.text, Is.EqualTo("未预约"));
                var empty = root.Q<Label>("workbench-event-empty");
                Assert.That(empty.text, Is.EqualTo("暂无请求事件"));
                Assert.That(root.Q<Label>("workbench-event-counts").text, Is.Empty);
                var eventsTab = root.Q<Button>("workbench-diagnostics-events-tab");
                var snapshotsTab = root.Q<Button>("workbench-diagnostics-snapshots-tab");
                Assert.That(eventsTab.tooltip, Does.Contain("会话指纹"));
                Assert.That(snapshotsTab.tooltip, Does.Contain("手动采集").And.Contain("原始资源键、持有者和错误"));
                var help = root.Q<Button>("workbench-help-diagnostics");
                var note = root.Q<Label>("workbench-help-diagnostics-note");
                AssertHelpIcon(help);
                Assert.That(note.style.display.value, Is.EqualTo(DisplayStyle.None));
                Submit(help);
                Assert.That(note.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(note.text, Does.Contain("退出运行时清空请求事件和淘汰计数").And.Contain("手动采集"));
                Assert.That(ResourceEventHistory.IsNextPlayArmed, Is.False);
                Assert.That(root.Q<Button>(record.name), Is.SameAs(record));

                Submit(record);
                Assert.That(ResourceEventHistory.IsNextPlayArmed, Is.True);
                Assert.That(record.text, Is.EqualTo("取消下次录制"));
                Assert.That(record.tooltip, Is.Null.Or.Empty);
                Assert.That(status.text, Is.EqualTo("已预约录制"));
                Assert.That(empty.text, Does.Contain("下次运行").And.Contain("自动录制"));
                Submit(record);
                Assert.That(ResourceEventHistory.IsNextPlayArmed, Is.False);
                Assert.That(record.text, Is.EqualTo("下次运行时录制"));
                Assert.That(status.text, Is.EqualTo("未预约"));
                Assert.That(empty.text, Is.EqualTo("暂无请求事件"));

                Submit(record);
                yield return null;
                Assert.That(ResourceEventHistory.Revision, Is.EqualTo(revision));
                Assert.That(window.DisplayedEvents, Is.SameAs(cached));

                Submit(snapshotsTab);
                Assert.That(root.Q("workbench-event-list"), Is.Null);
                Assert.That(root.Q<Button>(help.name), Is.SameAs(help));
                Assert.That(note.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                var emptySnapshot = root.Q<Label>("workbench-snapshot-empty");
                Assert.That(emptySnapshot.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(emptySnapshot.text, Does.Contain("运行模式").And.Contain("资源服务"));
                Submit(help);
                Assert.That(note.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(root.Q<Label>(emptySnapshot.name), Is.SameAs(emptySnapshot));
                Assert.That(emptySnapshot.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(ResourceEventHistory.IsNextPlayArmed, Is.True);
                Submit(eventsTab);
                Assert.That(root.Q<Button>("workbench-event-record").text, Is.EqualTo("取消下次录制"));
                Assert.That(root.Q<Label>("workbench-event-empty").text, Does.Contain("自动录制"));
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

        [UnityTest]
        public IEnumerator LocalizedStatusAndLateMarkerFilterWithoutChangingClipboardText() =>
            VerifyDiagnosticCopy();

        [UnityTest]
        public IEnumerator DiagnosticCopyCleanupPreservesNewClipboardContents() =>
            VerifyDiagnosticCopy(replacement: "YL-Diagnostic-External-Copy");

        [UnityTest]
        public IEnumerator DiagnosticCopyCleanupPreservesRepeatedCopyOfSameText() =>
            VerifyDiagnosticCopy(repeatCopy: true);

        [Test]
        public void DiagnosticCopyCleanupRestoresPreviousText()
        {
            const string Baseline = "YL-Diagnostic-Baseline";
            using var original = new TestClipboard();
            original.Write(() => EditorGUIUtility.systemCopyBuffer = Baseline);
            original.Write(() =>
            {
                using (var clipboard = new TestClipboard())
                {
                    clipboard.Write(() => EditorGUIUtility.systemCopyBuffer = "YL-Diagnostic-Copy");
                }
            });
            Assert.That(original.ReadText() == Baseline, Is.True);
        }

        private static IEnumerator VerifyDiagnosticCopy(string replacement = null, bool repeatCopy = false)
        {
            var state = new ResourceWorkbenchDiagnosticsView.State();
            state.RefreshEvents();
            state.UpdateEvents(new[]
            {
                Row(sequence: 1, requestId: 11, ResourceRequestStatus.Succeeded),
                Row(sequence: 2, requestId: 12, ResourceRequestStatus.Failed, isLate: true)
            }, dropped: 7);
            var window = ScriptableObject.CreateInstance<DiagnosticsWindow>();
            window.Show();
            try
            {
                using var view = new ResourceWorkbenchDiagnosticsView(state, new ResourceWorkbenchSnapshotView.State());
                window.rootVisualElement.Add(view.Root);
                yield return WaitFor(() => view.Root.panel != null);
                var list = view.Root.Q<ListView>("workbench-event-list");
                var counts = view.Root.Q<Label>("workbench-event-counts");
                var query = view.Root.Q<UnityEditor.UIElements.ToolbarSearchField>("workbench-event-filter");
                var cached = state.DisplayedEvents;
                var all = view.Root.Q<Button>("workbench-event-all");
                var failures = view.Root.Q<Button>("workbench-event-failures");
                Assert.That(failures.parent, Is.SameAs(all.parent));
                Assert.That(all.parent.ClassListContains("yl-diagnostics-filter-track"), Is.True);
                Assert.That(all.ClassListContains("yl-tab-active"), Is.True);
                Assert.That(failures.ClassListContains("yl-tab-active"), Is.False);
                Assert.That(view.Root.Q<Button>("workbench-event-clear").ClassListContains("yl-danger"), Is.True);
                Assert.That(list.ClassListContains("yl-selectable-list"), Is.True);
                Assert.That(counts.text, Is.EqualTo("保留 2 条 · 淘汰 7 条"));

                query.value = "迟到";
                Assert.That(counts.text, Is.EqualTo("命中 1 条 · 保留 2 条 · 淘汰 7 条"));
                Assert.That(list.itemsSource.Count, Is.EqualTo(1));
                Assert.That(list.itemsSource[0], Is.SameAs(state.Events[0]));
                var copy = view.Root.Q<Button>("workbench-event-copy");
                yield return WaitFor(() => copy.layout.width > 0);
                var copyBounds = copy.worldBound;
                string expected = cached[0];
                if (repeatCopy)
                {
                    replacement = expected;
                }
                // 外层负责清理模拟的新复制。两层只在同一次同步命令返回时登记自己的写入。
                using var original = replacement == null ? null : new TestClipboard();
                using var clipboard = new TestClipboard();
                if (original == null)
                {
                    clipboard.Write(() => Submit(copy));
                }
                else
                {
                    original.Write(() => clipboard.Write(() => Submit(copy)));
                }
                yield return AssertClipboardText(clipboard, expected);
                Assert.That(cached[0], Does.EndWith("(late)"));
                var feedback = view.Root.Q<Label>("workbench-copy-feedback");
                Assert.That(feedback.text, Is.EqualTo("已复制筛选结果"));
                Assert.That(feedback.style.position.value, Is.EqualTo(Position.Absolute));
                Assert.That(feedback.pickingMode, Is.EqualTo(PickingMode.Ignore));
                Assert.That(copy.parent.Contains(feedback), Is.False);
                yield return null;
                Assert.That(copy.worldBound, Is.EqualTo(copyBounds));

                query.value = "成功";
                Assert.That(list.itemsSource.Count, Is.EqualTo(1));
                Assert.That(list.itemsSource[0], Is.SameAs(state.Events[1]));
                Assert.That(state.DisplayedEvents, Is.SameAs(cached));

                Submit(failures);
                Assert.That(list.itemsSource, Is.Empty);
                Assert.That(view.Root.Q<Label>("workbench-event-empty").text, Does.Contain("没有匹配的事件"));
                var clearFilters = view.Root.Q<Button>("workbench-event-clear-filters");
                yield return WaitFor(() => clearFilters.layout.height > 0);
                Submit(clearFilters);
                Assert.That(query.value, Is.Empty);
                Assert.That(all.ClassListContains("yl-tab-active"), Is.True);
                Assert.That(list.itemsSource, Is.EqualTo(state.Events));
                Assert.That(counts.text, Is.EqualTo("保留 2 条 · 淘汰 7 条"));
                yield return AssertClipboardText(clipboard, expected);
                if (original != null)
                {
                    original.Write(() => EditorGUIUtility.systemCopyBuffer = replacement);
                    clipboard.Dispose();
                    window.Close();
                    yield return AssertClipboardText(original, replacement);
                }
            }
            finally
            {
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

        private static IEnumerator WaitFor(Func<bool> condition, Func<string> describe = null)
        {
            double deadline = EditorApplication.timeSinceStartup + 10;
            while (!condition() && EditorApplication.timeSinceStartup < deadline)
            {
                yield return null;
            }
            if (!condition())
            {
                Assert.Fail(describe?.Invoke() ?? "The diagnostics Toolkit view did not reach the expected state.");
            }
        }

        private sealed class DiagnosticsWindow : EditorWindow
        {
        }
    }
}
