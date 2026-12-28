using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build.DataBuilders;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Resource;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables")]
    public sealed class ResourceWorkbenchNavigationTests
    {
        [UnityTest]
        public IEnumerator SelectedLabelShowsThePressedColorWhileThePointerStillHovers()
        {
            var window = OpenWindow();
            try
            {
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q("workbench-shell")?.worldBound.height > 200, "工作台进入布局");
                var shell = root.Q("workbench-shell");
                int calls = 0;
                var chip = ResourceWorkbenchAuthoringView.Button("标签", "yl-entry-label-chip", () => calls++);
                chip.AddToClassList("yl-entry-label-chip--selected");
                chip.style.position = Position.Absolute;
                chip.style.left = 100;
                chip.style.top = 100;
                shell.Add(chip);
                yield return WaitFor(() => chip.worldBound.height > 0, "标签进入布局");
                var point = chip.worldBound.center;
                var away = point + Vector2.down * 80;
                Assert.That(chip.panel.Pick(point), Is.SameAs(chip));
                bool dark = root.ClassListContains("yl-dark");
                string pressed = dark ? "3D4654" : "DFE5EC";
                string hover = dark ? "39567F" : "C5E6FF";
                string ColorCode() => ColorUtility.ToHtmlStringRGB(chip.resolvedStyle.backgroundColor);

                window.SendEvent(new Event { type = EventType.MouseMove, mousePosition = point });
                yield return WaitFor(() => ColorCode() == hover, "已选标签悬停", ColorCode);
                window.SendEvent(new Event { type = EventType.MouseDown, mousePosition = point, button = 0 });
                yield return WaitFor(() => ColorCode() == pressed, "按下必须覆盖悬停", ColorCode);
                window.SendEvent(new Event { type = EventType.MouseDrag, mousePosition = away, button = 0 });
                window.SendEvent(new Event { type = EventType.MouseUp, mousePosition = away, button = 0 });
                yield return WaitFor(() => ColorCode() != pressed, "移出后释放按压");
                Assert.That(calls, Is.Zero);
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator TabsKeepSelectionSeparateFromKeyboardFocusAndIgnoreSecondaryClicks()
        {
            var window = OpenWindow();
            try
            {
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q("workbench-tabs")?.layout.width > 0, "workbench layout");
                var overview = GetTabHeader(root, "overview");
                var authoring = GetTabHeader(root, "authoring");
                var delivery = GetTabHeader(root, "delivery");
                var diagnostics = GetTabHeader(root, "diagnostics");
                var beforeTabs = new Button();
                root.Insert(0, beforeTabs);
                beforeTabs.Focus();
                yield return WaitFor(() => HasFocus(beforeTabs), "control before the tabs");

                SendKey(beforeTabs, KeyCode.Tab, '\t');
                yield return WaitFor(() => HasFocus(overview), "Tab focus on the active header");
                Assert.That(root.ClassListContains("yl-focus-keyboard"), Is.True);
                Assert.That(IsActive(root, "overview"), Is.True);
                Assert.That(authoring.tabIndex, Is.EqualTo(-1));

                SendKey(overview, KeyCode.RightArrow);
                yield return WaitFor(() => HasFocus(authoring), "Right Arrow focuses the adjacent header");
                Assert.That(IsActive(root, "overview"), Is.True);
                SendKey(authoring, KeyCode.LeftArrow);
                yield return WaitFor(() => HasFocus(overview), "Left Arrow returns to the first header");
                SendKey(overview, KeyCode.LeftArrow);
                yield return WaitFor(() => HasFocus(diagnostics), "Left Arrow wraps the tab strip");
                Assert.That(IsActive(root, "overview"), Is.True);
                Assert.That(diagnostics.tabIndex, Is.Zero);
                Assert.That(overview.tabIndex, Is.EqualTo(-1));

                SendKey(diagnostics, KeyCode.Return, '\n', EventModifiers.Control);
                Assert.That(IsActive(root, "overview"), Is.True);
                SendKey(diagnostics, KeyCode.Return, '\n');
                Assert.That(IsActive(root, "diagnostics"), Is.True);
                Assert.That(HasFocus(diagnostics), Is.True);

                var help = root.Q<Button>("workbench-help-diagnostics");
                var note = root.Q("workbench-help-diagnostics-note");
                help.Focus();
                yield return WaitFor(() => HasFocus(help), "diagnostics help focus");
                SendKey(help, KeyCode.Return, '\n');
                Assert.That(help.ClassListContains("yl-help-button-open"), Is.True);
                Assert.That(note.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(note.ClassListContains("yl-help-enter"), Is.False);
                SendKey(help, KeyCode.Return, '\n');
                Assert.That(help.ClassListContains("yl-help-button-open"), Is.False);
                Assert.That(note.style.display.value, Is.EqualTo(DisplayStyle.None));
                diagnostics.Focus();
                yield return WaitFor(() => HasFocus(diagnostics), "diagnostics header focus");

                SendKey(diagnostics, KeyCode.LeftArrow);
                yield return WaitFor(() => HasFocus(delivery), "Left Arrow focuses the delivery tab");
                Assert.That(IsActive(root, "diagnostics"), Is.True);
                SendKey(delivery, KeyCode.Space, ' ');
                Assert.That(IsActive(root, "delivery"), Is.True);

                SendPointer(authoring, EventType.MouseDown, button: 1);
                SendPointer(authoring, EventType.MouseUp, button: 1);
                Assert.That(IsActive(root, "delivery"), Is.True);
                Assert.That(root.ClassListContains("yl-focus-keyboard"), Is.False);

                SendPointer(authoring, EventType.MouseDown);
                Assert.That(authoring.ClassListContains("yl-is-pressed"), Is.True);
#if UNITY_6000_0_OR_NEWER
                Assert.That(IsActive(root, "authoring"), Is.True);
#else
                Assert.That(IsActive(root, "delivery"), Is.True);
#endif
                SendPointer(authoring, EventType.MouseUp);
                Assert.That(authoring.ClassListContains("yl-is-pressed"), Is.False);
                Assert.That(IsActive(root, "authoring"), Is.True);

                SendPointer(authoring, EventType.MouseDown);
                Assert.That(authoring.ClassListContains("yl-is-pressed"), Is.True);
                SendKey(authoring, KeyCode.Escape);
                Assert.That(authoring.ClassListContains("yl-is-pressed"), Is.False);
                Assert.That(root.ClassListContains("yl-focus-keyboard"), Is.True);
                SendPointer(authoring, EventType.MouseUp);
                Assert.That(IsActive(root, "authoring"), Is.True);

                var field = new TextField();
                root.Add(field);
                field.Focus();
                yield return WaitFor(() => HasFocusWithin(field), "text editor focus");
                var input = (VisualElement)field.focusController.focusedElement;
                SendKey(input, KeyCode.LeftArrow);
                Assert.That(HasFocusWithin(field), Is.True);
                Assert.That(IsActive(root, "authoring"), Is.True);
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator OverflowingTabsRevealKeyboardFocusAndAllowPointerNavigation()
        {
            var window = OpenWindow();
            try
            {
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q("workbench-tabs")?.layout.width > 0, "workbench layout");
                var topbar = root.Q("workbench-topbar");
                var tabs = new[]
                {
                    (Header: GetTabHeader(root, "overview"), Title: "总览"),
                    (Header: GetTabHeader(root, "authoring"), Title: "资源编排"),
                    (Header: GetTabHeader(root, "delivery"), Title: "构建与交付"),
                    (Header: GetTabHeader(root, "diagnostics"), Title: "运行诊断")
                };
                var overview = tabs[0].Header;
                var diagnostics = tabs[^1].Header;
                var scroll = root.Q<ScrollView>("workbench-tab-scroll");
                Assert.That(scroll, Is.Not.Null);
                var viewport = scroll.contentViewport;
                var layoutTolerance = 1f / EditorGUIUtility.pixelsPerPoint;
                // 宿主复用时上个窗口可能以最小尺寸关闭。先核对宽窗单行顶栏，再测缩窄后的高度变化。
                window.position = new Rect(80, 80, 1100, 640);
                yield return WaitFor(() => root.layout.width >= 1000 && topbar.worldBound.height < 48 &&
                    tabs.All(tab => IsTabVisible(tab.Header)), "wide tab layout", DescribeBounds);
                AssertTabTitlesFit();
                foreach (var tab in tabs)
                {
                    AssertPickable(tab.Header);
                }
                var widePosition = window.position;
                float topbarHeight = topbar.worldBound.height;
                var tabsContainer = root.Q("workbench-tabs");
                var narrowPosition = new Rect(widePosition.x, widePosition.y, window.minSize.x, widePosition.height);
                window.position = narrowPosition;
                overview.Focus();
                yield return WaitFor(() => topbar.worldBound.height > topbarHeight + 20f && HasFocus(overview),
                    "narrow tab layout", DescribeBounds);
                Assert.That(tabs.All(tab => IsTabVisible(tab.Header)), Is.True, DescribeBounds());
                Assert.That(topbar.worldBound.height, Is.GreaterThan(topbarHeight + 20f));
                var lastTabText = new Vector2(diagnostics.worldBound.xMax - 16f, diagnostics.worldBound.center.y);
                Assert.That(ResourceWorkbenchFocus.IsInside(diagnostics, root.panel.Pick(lastTabText)), Is.True,
                    "窄窗下，原生滚动箭头不能遮住最后一个页签。");
                var platform = root.Q<Label>("workbench-context");
                Assert.That(platform.worldBound.yMin, Is.GreaterThanOrEqualTo(tabsContainer.worldBound.yMax));
                Assert.That(platform.worldBound.width, Is.GreaterThan(0f));
                // 进一步限制页签栏，覆盖停靠空间不足时的滚动和焦点交互。
                float lastTabEdge = diagnostics.worldBound.xMax - overview.worldBound.xMin;
                float constrainedWidth = lastTabEdge - overview.worldBound.width * 0.5f;
                tabsContainer.style.width = constrainedWidth;
                tabsContainer.style.alignSelf = Align.FlexStart;
                yield return WaitFor(() => IsTabVisible(overview) && !IsTabVisible(diagnostics),
                    "narrow viewport with a clipped last tab", DescribeBounds);
                AssertTabTitlesFit();
                Assert.That(viewport.worldBound.width, Is.GreaterThan(tabs.Max(tab => tab.Header.worldBound.width)));
                AssertPickable(root.Q<Button>("workbench-validate"));

                SendKey(overview, KeyCode.LeftArrow);
                yield return WaitFor(() => HasFocus(diagnostics), "Left Arrow wraps to the last tab");
                root.panel.Pick(viewport.worldBound.center);
                Assert.That(IsTabVisible(diagnostics), Is.True, DescribeBounds());
                Assert.That(IsActive(root, "overview"), Is.True);
                SendKey(diagnostics, KeyCode.Return, '\n');
                Assert.That(IsActive(root, "diagnostics"), Is.True);

                SendKey(diagnostics, KeyCode.RightArrow);
                yield return WaitFor(() => HasFocus(overview), "Right Arrow wraps to the first tab");
                root.panel.Pick(viewport.worldBound.center);
                Assert.That(IsTabVisible(overview), Is.True, DescribeBounds());
                Assert.That(IsActive(root, "diagnostics"), Is.True);
                SendKey(overview, KeyCode.Space, ' ');
                Assert.That(IsActive(root, "overview"), Is.True);

                var next = root.Q<Button>("workbench-tabs-next");
                var previous = root.Q<Button>("workbench-tabs-previous");
                Assert.That(next.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(previous.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                for (int i = 0; i < 4 && !IsTabVisible(diagnostics); i++)
                {
                    float oldOffset = scroll.scrollOffset.x;
                    ClickVisible(next);
                    Assert.That(scroll.scrollOffset.x, Is.GreaterThan(oldOffset));
                    yield return null;
                }

                Assert.That(IsTabVisible(diagnostics), Is.True, DescribeBounds());
                Assert.That(IsActive(root, "overview"), Is.True);
                ClickVisible(diagnostics);
                Assert.That(IsActive(root, "diagnostics"), Is.True);
                float rightOffset = scroll.scrollOffset.x;
                ClickVisible(previous);
                Assert.That(scroll.scrollOffset.x, Is.LessThan(rightOffset));
                Assert.That(IsActive(root, "diagnostics"), Is.True);

                tabsContainer.style.width = StyleKeyword.Null;
                tabsContainer.style.alignSelf = StyleKeyword.Null;
                window.position = widePosition;
                yield return WaitFor(() => next.resolvedStyle.display == DisplayStyle.None &&
                    previous.resolvedStyle.display == DisplayStyle.None && IsTabVisible(overview) &&
                    IsTabVisible(diagnostics), "wide viewport restores all tabs and hides overflow buttons",
                    DescribeBounds);
                Assert.That(scroll.verticalScroller.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                Assert.That(scroll.horizontalScroller.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                AssertPickable(root.Q<Button>("workbench-validate"));

                diagnostics.Focus();
                yield return WaitFor(() => HasFocus(diagnostics), "focus the last tab before resizing");
                tabsContainer.style.width = constrainedWidth;
                tabsContainer.style.alignSelf = Align.FlexStart;
                window.position = narrowPosition;
                yield return WaitFor(() => next.resolvedStyle.display == DisplayStyle.Flex && HasFocus(diagnostics) &&
                    IsTabVisible(diagnostics) && !IsTabVisible(overview), "resize reveals the focused tab",
                    DescribeBounds);
                Assert.That(IsActive(root, "diagnostics"), Is.True);
                var profile = root.Q<Button>("workbench-active-profile");
                AssertPickable(profile);
                SendKey(diagnostics, KeyCode.Tab, '\t');
                yield return WaitFor(() => HasFocus(profile), "Tab goes directly to the profile button");
                SendKey(profile, KeyCode.Tab, '\t', EventModifiers.Shift);
                yield return WaitFor(() => HasFocus(diagnostics) && IsTabVisible(diagnostics),
                    "Shift+Tab returns to the selected tab", DescribeBounds);

                bool IsTabVisible(VisualElement header)
                {
                    var bounds = header.worldBound;
                    var visible = viewport.worldBound;
                    return bounds.width > 0f && bounds.height > 0f &&
                        bounds.xMin >= visible.xMin - layoutTolerance && bounds.xMax <= visible.xMax + layoutTolerance &&
                        bounds.yMin >= visible.yMin - layoutTolerance && bounds.yMax <= visible.yMax + layoutTolerance;
                }

                void AssertTabTitlesFit()
                {
                    foreach (var (header, title) in tabs)
                    {
#if UNITY_6000_0_OR_NEWER
                        var text = header.Q<Label>(className: Tab.tabHeaderLabelUssClassName);
                        var underline = header.Q(className: "unity-tab__header-underline");
#else
                        var text = (Button)header;
                        var underline = header.parent.Q(className: "yl-tab-underline");
#endif
                        Assert.That(text, Is.Not.Null, header.name);
                        Assert.That(underline.worldBound.center.x, Is.EqualTo(header.worldBound.center.x).Within(1), title);
                        Assert.That(text.text, Is.EqualTo(title), header.name);
                        Assert.That(text.resolvedStyle.visibility, Is.EqualTo(Visibility.Visible), title);
                        var width = text.MeasureTextSize(title, float.NaN, VisualElement.MeasureMode.Undefined,
                            float.NaN, VisualElement.MeasureMode.Undefined).x;
                        Assert.That(width, Is.GreaterThan(0f), title);
                        Assert.That(text.contentRect.width + layoutTolerance, Is.GreaterThanOrEqualTo(width), title);
                    }
                }

                string DescribeBounds() =>
                    $"window={root.layout}, topbar={topbar.worldBound}, focus={root.focusController.focusedElement}, " +
                    $"viewport={viewport.worldBound}, overview={overview.worldBound}, diagnostics={diagnostics.worldBound}";

                void AssertPickable(VisualElement element)
                {
                    var picked = root.panel.Pick(element.worldBound.center);
                    Assert.That(picked == element || (picked != null && element.Contains(picked)), Is.True,
                        $"{element.name} is covered by {picked?.name}");
                }

                void ClickVisible(VisualElement element)
                {
                    AssertPickable(element);
                    SendPointer(element, EventType.MouseDown);
                    SendPointer(element, EventType.MouseUp);
                }
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator MenuTracksPointerPressOpenAndKeyboardCandidateIndependently()
        {
            var window = OpenWindow();
            try
            {
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q("workbench-tabs")?.layout.width > 0, "workbench layout");
                var profile = root.Q<Button>("workbench-active-profile");
                var mode = root.Q<Button>("resource-play-mode");
                Assert.That(profile.ClassListContains("yl-menu-trigger"), Is.True);
                Assert.That(mode.ClassListContains("yl-menu-trigger"), Is.True);

                var anchor = new Button { text = "Test menu" };
                int invoked = 0;
                bool hadFocusWhenInvoked = false;
                anchor.clicked += () =>
                {
                    var menu = new YLEditorMenu();
                    menu.Add("Current", null, "Unavailable", isChecked: true);
                    menu.AddSeparator();
                    menu.Add("Remove", () =>
                    {
                        invoked++;
                        hadFocusWhenInvoked = HasFocus(anchor);
                    }, shortcut: "Del", isDangerous: true);
                    menu.Add("Other", null, "Unavailable");
                    menu.Open(anchor);
                };
                YLEditorMenu.BindTrigger(anchor);
                root.Insert(0, anchor);
                yield return WaitFor(() => anchor.layout.width > 0, "menu anchor layout");

                SendPointer(anchor, EventType.MouseDown);
                Assert.That(anchor.ClassListContains("yl-is-pressed"), Is.True);
                Assert.That(anchor.ClassListContains("yl-menu-trigger-open"), Is.False);
                SendPointer(anchor, EventType.MouseUp);
                var popup = FindPopup(root);
                Assert.That(popup, Is.Not.Null);
                Assert.That(anchor.ClassListContains("yl-menu-trigger-open"), Is.True);
                Assert.That(anchor.ClassListContains("yl-is-pressed"), Is.False);

                var menuContent = popup.Q<ScrollView>().contentContainer;
                yield return WaitFor(() => HasFocus(menuContent), "native menu focus");
                var current = menuContent[0];
                var remove = menuContent[2];
                var caption = remove.Q<Label>(className: "yl-workbench-menu-caption");
                var hint = remove.Q<Label>(className: "yl-workbench-menu-shortcut");
                Assert.That(current.enabledSelf, Is.False);
                Assert.That(current.ClassListContains("yl-workbench-menu-row--disabled"), Is.True);
                var reason = popup.Query<Label>(className: "yl-workbench-menu-reason").ToList().Single();
                Assert.That(reason.text, Is.EqualTo("Unavailable"));
                Assert.That(current.Contains(reason), Is.True);
                Assert.That(menuContent[3].tooltip, Is.EqualTo(reason.text));
                yield return WaitFor(() => reason.layout.height > 0 && current.worldBound.Contains(reason.worldBound.center),
                    "disabled reason visible without hovering");
                Assert.That(reason.worldBound.yMax, Is.LessThanOrEqualTo(current.worldBound.yMax + 0.5f));
                Assert.That(reason.worldBound.yMax, Is.LessThanOrEqualTo(remove.worldBound.yMin));
                Assert.That(remove.ClassListContains("yl-workbench-menu-row--dangerous"), Is.True);
                Assert.That(caption.text, Is.EqualTo("Remove"));
                Assert.That(hint.text, Is.EqualTo("Del"));
                Assert.That(hint.parent, Is.SameAs(caption.parent));
#if UNITY_6000_0_OR_NEWER
                Assert.That(caption.parent.ClassListContains("yl-workbench-menu-content"), Is.True);
#else
                Assert.That(caption.parent, Is.SameAs(remove));
                Assert.That(remove.ClassListContains("yl-workbench-menu-content"), Is.False);
#endif

                SendKey(menuContent, KeyCode.DownArrow);
                Assert.That(popup.ClassListContains("yl-focus-keyboard"), Is.True);
                Assert.That(root.ClassListContains("yl-focus-keyboard"), Is.True);
                SendKey(menuContent, KeyCode.Return, '\n');
                yield return WaitFor(() => invoked == 1, "enabled menu command");
                Assert.That(hadFocusWhenInvoked, Is.True);
                Assert.That(FindPopup(root), Is.Null);
                Assert.That(anchor.ClassListContains("yl-menu-trigger-open"), Is.False);

                SendKey(anchor, KeyCode.Return, '\n');
                popup = FindPopup(root);
                Assert.That(popup, Is.Not.Null);
                Assert.That(popup.ClassListContains("yl-menu-enter"), Is.False);
                menuContent = popup.Q<ScrollView>().contentContainer;
                yield return WaitFor(() => HasFocus(menuContent), "keyboard-opened menu focus");
                remove = menuContent[2];
                yield return WaitFor(() => CanPickMenuRow(remove), "pointer can reach the enabled menu row");
                foreach (int button in new[] { 1, 2 })
                {
                    SendMenuPointer(window, remove, EventType.MouseMove);
                    SendMenuPointer(window, remove, EventType.MouseDown, button);
                    Assert.That(remove.ClassListContains("yl-is-pressed"), Is.False);
                    SendMenuPointer(window, remove, EventType.MouseUp, button);
                    yield return null;
                    Assert.That(invoked, Is.EqualTo(1), $"Mouse button {button} invoked the command.");
                    Assert.That(FindPopup(root), Is.SameAs(popup));
                }
                SendMenuPointer(window, remove, EventType.MouseDown);
                Assert.That(remove.ClassListContains("yl-is-pressed"), Is.True);
                SendMenuPointer(window, remove, EventType.MouseUp);
                yield return WaitFor(() => invoked == 2, "primary mouse click invokes the menu command");
                Assert.That(hadFocusWhenInvoked, Is.True);
                Assert.That(FindPopup(root), Is.Null);

                SendKey(anchor, KeyCode.Return, '\n');
                menuContent = FindPopup(root).Q<ScrollView>().contentContainer;
                yield return WaitFor(() => HasFocus(menuContent), "reopened menu receives focus");
                SendKey(menuContent, KeyCode.Escape);
                yield return WaitFor(() => HasFocus(anchor) && FindPopup(root) == null, "Escape restores the anchor");
                Assert.That(anchor.ClassListContains("yl-menu-trigger-open"), Is.False);
                Assert.That(invoked, Is.EqualTo(2));
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator MenuCommandFollowsItsOwnerWhenTheTriggerIsReplaced()
        {
            var window = OpenWindow();
            try
            {
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q("workbench-shell")?.layout.height > 200, "shell layout");
                var owner = new VisualElement();
                var shell = root.Q("workbench-shell");
                shell.Add(owner);
                int commands = 0;
                foreach (var change in new[] { "replaced", "reattached", "disabled" })
                {
                    var anchor = new Button { text = "选项" };
                    anchor.style.position = Position.Absolute;
                    anchor.style.top = 16;
                    shell.Add(anchor);
                    yield return WaitFor(() => anchor.worldBound.width > 0, "button layout");
                    var menu = new YLEditorMenu();
                    menu.Add("编辑", () => commands++);
                    menu.Open(anchor, anchor.worldBound.center, actionOwner: owner);
                    var row = FindPopup(root).Q(className: "yl-workbench-menu-row");
                    yield return WaitFor(() => CanPickMenuRow(row), "menu ready");
                    SendMenuPointer(window, row, EventType.MouseDown);
                    SendMenuPointer(window, row, EventType.MouseUp);
                    Assert.That(FindPopup(root), Is.Null);
                    anchor.RemoveFromHierarchy();
                    if (change == "reattached")
                    {
                        owner.RemoveFromHierarchy();
                        shell.Add(owner);
                    }
                    else if (change == "disabled")
                    {
                        owner.SetEnabled(false);
                    }
                    bool nextUpdate = false;
                    shell.schedule.Execute(() => nextUpdate = true);
                    yield return WaitFor(() => nextUpdate, "pending command dispatched");
                    yield return null;
                    Assert.That(commands, Is.EqualTo(1), change);
                }
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator ThrowingMenuCommandIsNotDispatchedAgain()
        {
            var window = OpenWindow();
            try
            {
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q("workbench-shell")?.layout.height > 200, "shell layout");
                var shell = root.Q("workbench-shell");
                int calls = 0;
                var menu = new YLEditorMenu();
                menu.Add("执行", () =>
                {
                    calls++;
                    if (calls == 1)
                    {
                        throw new InvalidOperationException("menu-command-failed-after-write");
                    }
                });
                menu.Open(shell, shell.worldBound.center);
                var row = FindPopup(root).Q(className: "yl-workbench-menu-row");
                yield return WaitFor(() => CanPickMenuRow(row), "menu ready");
                LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex(
                    "InvalidOperationException: menu-command-failed-after-write"));
                SendMenuPointer(window, row, EventType.MouseDown);
                SendMenuPointer(window, row, EventType.MouseUp);
                yield return WaitFor(() => calls > 0, "first command dispatched");
                bool nextUpdate = false;
                shell.schedule.Execute(() => nextUpdate = true);
                yield return WaitFor(() => nextUpdate, "a later scheduler update");
                Assert.That(calls, Is.EqualTo(1));
                Assert.That(FindPopup(root), Is.Null);
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator PointerMenuUsesTheAvailableSideAndScrollsOnlyWhenNeitherSideFits()
        {
            var window = OpenWindow();
            try
            {
                window.position = new Rect(80, 80, 540, 360);
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q("workbench-shell")?.layout.width is > 0 and <= 541 &&
                    root.layout.height is > 0 and <= 361, "compact workbench");
                var anchor = new VisualElement
                {
                    focusable = true,
                    style = { position = Position.Absolute, right = 8, width = 72, height = 26 }
                };
                root.Add(anchor);
                anchor.RegisterCallback<PointerUpEvent>(evt =>
                {
                    if (evt.button != 1)
                    {
                        return;
                    }
                    var menu = new YLEditorMenu();
                    for (int i = 0; i < 8; i++)
                    {
                        if (i is 4 or 7)
                        {
                            menu.AddSeparator();
                        }
                        menu.Add($"操作 {i + 1}（2 项）…", () => { }, isDangerous: i == 7);
                    }
                    menu.Open(anchor, (Vector2)evt.position);
                    evt.StopImmediatePropagation();
                });

                foreach (float fraction in new[] { 0.8f, 0.1f, 0.5f })
                {
                    float top = root.layout.height * fraction;
                    anchor.style.top = top;
                    yield return WaitFor(() => Mathf.Abs(anchor.layout.y - top) < 1 && CanPickMenuRow(anchor),
                        "context target");
                    anchor.Focus();
                    var point = anchor.worldBound.center;
                    SendMenuPointer(window, anchor, EventType.MouseDown, 1);
                    SendMenuPointer(window, anchor, EventType.MouseUp, 1);
                    var popup = FindPopup(root);
                    Assert.That(popup, Is.Not.Null);
                    var scroll = popup.Q<ScrollView>();
                    var rows = popup.Query(className: "yl-workbench-menu-row").ToList();
                    Assert.That(rows, Has.Count.EqualTo(8));
                    yield return WaitFor(() => HasFocusWithin(popup) && rows[^1].layout.height > 0,
                        "context menu layout");
                    yield return null;
                    var panel = root.panel.visualTree.worldBound;
                    var viewport = scroll.contentViewport.LocalToWorld(scroll.contentViewport.contentRect);
                    string geometry = $"pointer={point}, panel={panel}, popup={popup.worldBound}, viewport={viewport}";
                    Assert.That(popup.worldBound.xMin, Is.GreaterThanOrEqualTo(panel.xMin - 1), geometry);
                    Assert.That(popup.worldBound.xMax, Is.LessThanOrEqualTo(panel.xMax + 1), geometry);
                    Assert.That(popup.worldBound.yMin, Is.GreaterThanOrEqualTo(panel.yMin - 1), geometry);
                    Assert.That(popup.worldBound.yMax, Is.LessThanOrEqualTo(panel.yMax + 1), geometry);
                    var scroller = scroll.verticalScroller;
                    if (fraction == 0.5f)
                    {
                        // 指针在中部时，八行在任一侧都放不下，仍须能滚动到最后一行。
                        float available = Mathf.Max(point.y - panel.yMin, panel.yMax - point.y);
                        Assert.That(scroll.contentContainer.layout.height, Is.GreaterThan(available), geometry);
                        Assert.That(popup.worldBound.height,
                            Is.GreaterThan(available - rows[0].layout.height), geometry);
                        Assert.That(scroller.highValue, Is.GreaterThan(0), geometry);
                        Assert.That(scroller.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), geometry);
                        scroller.value = scroller.highValue;
                        yield return WaitFor(() => scroll.scrollOffset.y > 0 && CanPickMenuRow(rows[^1]),
                            "last command");
                    }
                    else
                    {
                        Assert.That(fraction > 0.5f ? popup.worldBound.yMax : popup.worldBound.yMin,
                            Is.EqualTo(point.y).Within(1), geometry);
                        Assert.That(scroller.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), geometry);
                        Assert.That(rows[0].worldBound.yMin, Is.GreaterThanOrEqualTo(viewport.yMin - 1), geometry);
                        Assert.That(rows[^1].worldBound.yMax, Is.LessThanOrEqualTo(viewport.yMax + 1), geometry);
                        Assert.That(rows.All(CanPickMenuRow), Is.True, geometry);
                    }
                    SendKey(scroll.contentContainer, KeyCode.Escape);
                    yield return WaitFor(() => FindPopup(root) == null && HasFocus(anchor),
                        "context menu closes and returns focus");
                }
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator MenuReleasesClosedPopupsAndClosesWhenItsAnchorDetaches()
        {
            var window = OpenWindow();
            try
            {
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q("workbench-tabs")?.layout.width > 0, "workbench layout");
                var anchor = new Button { text = "Test context menu" };
                root.Insert(0, anchor);
                anchor.Focus();
                yield return WaitFor(() => anchor.layout.width > 0 && HasFocus(anchor), "context menu anchor");
                int anchorChildren = anchor.hierarchy.childCount;
                int scopeChildren = root.hierarchy.childCount;
                var closedPopups = new WeakReference[6];
                for (int i = 0; i < closedPopups.Length; i++)
                {
                    closedPopups[i] = OpenContextMenu(anchor);
                    yield return WaitFor(() => FindPopup(root)?.Q<ScrollView>().contentContainer is { } content &&
                        HasFocus(content),
                        "context menu focus");
                    SendKey(FindPopup(root).Q<ScrollView>().contentContainer, KeyCode.Escape);
                    yield return WaitFor(() => FindPopup(root) == null && HasFocus(anchor) &&
                        anchor.hierarchy.childCount == anchorChildren && root.hierarchy.childCount == scopeChildren,
                        "context menu restores its anchor and removes the temporary target from the window");
                }

                yield return null;
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                Assert.That(closedPopups.Count(popup => popup.IsAlive), Is.Zero,
                    "Closed popups are still retained while the anchor is alive.");

                OpenContextMenu(anchor);
                yield return WaitFor(() => FindPopup(root)?.Q<ScrollView>().contentContainer is { } content &&
                    HasFocus(content),
                    "final context menu focus");
                Assert.That(anchor.ClassListContains("yl-context-anchor-open"), Is.True);
                anchor.RemoveFromHierarchy();
                Assert.That(FindPopup(root), Is.Null);
                Assert.That(anchor.ClassListContains("yl-context-anchor-open"), Is.False);
                Assert.That(anchor.hierarchy.childCount, Is.EqualTo(anchorChildren));
                Assert.That(root.hierarchy.childCount, Is.EqualTo(scopeChildren - 1));

                // 从行菜单切换整页时，宿主可能早于代理目标的延迟清理被清空。
                var page = new VisualElement();
                YLEditorInteraction.BindWindow(page);
                root.Insert(0, page);
                page.Add(anchor);
                yield return WaitFor(() => anchor.worldBound.width > 0, "rebuilt page anchor");
                OpenContextMenu(anchor);
                yield return WaitFor(() => FindPopup(root)?.Q<ScrollView>().contentContainer is { } content &&
                    HasFocus(content), "page menu focus");
                SendKey(FindPopup(root).Q<ScrollView>().contentContainer, KeyCode.Escape);
                page.Clear();
                yield return null;
                Assert.That(page.hierarchy.childCount, Is.Zero);
                Assert.That(anchor.panel, Is.Null);
                Assert.That(FindPopup(root), Is.Null);
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator SecondaryClicksCannotChangeActiveProfileOrPlayMode()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            const string Alternate = "Other Profile";
            string folder = "Assets/YLWorkbenchMenu-" + Guid.NewGuid().ToString("N");
            string cachePath = ResourcePlayModeScripts.CachePath;
            byte[] cacheBefore = ReadMenuCache(cachePath);
            var cacheStamp = File.GetLastWriteTimeUtc(cachePath);
            ResourceWorkbenchWindow window = null;
            try
            {
                AssetDatabase.CreateFolder("Assets", Path.GetFileName(folder));
                var profileSettings = AddressableAssetSettings.Create(folder + "/Config", "Settings", true, true);
                string activeProfile = ResourceActiveProfiles.Read(profileSettings).ActiveId;
                profileSettings.profileSettings.AddProfile(Alternate, activeProfile);
                AssetDatabase.SaveAssetIfDirty(profileSettings);
                ResourceWorkbenchWindow.OpenForSelection(profileSettings);
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                window.Focus();
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q<Button>("workbench-active-profile")?.layout.width > 0,
                    "Profile menu trigger");
                var chip = root.Q<Button>("workbench-active-profile");
                Assert.That(chip.enabledInHierarchy, Is.True);
                yield return VerifySecondaryClicks(window, chip, Alternate,
                    () => Assert.That(ResourceActiveProfiles.Read(profileSettings).ActiveId, Is.EqualTo(activeProfile)));

                var projectSettings = AddressableAssetSettingsDefaultObject.GetSettings(false);
                yield return WaitFor(() => ResourcePlayModeScripts.CanSwitch(projectSettings), "editable Play Mode menu");
                ResourceWorkbenchWindow.OpenForSelection(projectSettings);
                var mode = root.Q<Button>("resource-play-mode");
                yield return WaitFor(() => mode.enabledInHierarchy && mode.layout.width > 0, "Play Mode menu trigger");
                byte[] previousCache = ReadMenuCache(cachePath);
                int packedIndex = projectSettings.DataBuilders.FindIndex(builder => builder is BuildScriptPackedPlayMode);
                Assert.That(packedIndex, Is.GreaterThanOrEqualTo(0));
                bool hasCachedIndex = ResourcePlayModeCache.TryReadInstalledFormat(cachePath, out int cachedIndex);
                Assert.That(hasCachedIndex || previousCache == null, Is.True, "Fixture uses the installed preference format.");
                string modeCaption = hasCachedIndex && cachedIndex == packedIndex
                    ? "Use Asset Database (fastest)"
                    : "Use Existing Build (requires built groups)";
                string previousLabel = mode.text;
                yield return VerifySecondaryClicks(window, mode, modeCaption, () =>
                {
                    Assert.That(mode.text, Is.EqualTo(previousLabel));
                    Assert.That(ReadMenuCache(cachePath), Is.EqualTo(previousCache));
                });
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                if (AssetDatabase.IsValidFolder(folder))
                {
                    AssetDatabase.DeleteAsset(folder);
                }
                if (cacheBefore == null)
                {
                    File.Delete(cachePath);
                }
                else if (!cacheBefore.SequenceEqual(ReadMenuCache(cachePath) ?? Array.Empty<byte>()))
                {
                    File.WriteAllBytes(cachePath, cacheBefore);
                    File.SetLastWriteTimeUtc(cachePath, cacheStamp);
                }
            }
        }

        private static IEnumerator VerifySecondaryClicks(EditorWindow window, Button anchor, string caption, Action verify)
        {
            anchor.Focus();
            yield return WaitFor(() => HasFocus(anchor), "selector has focus");
            float closedWidth = anchor.worldBound.width;
            int childCount = anchor.hierarchy.childCount;
            SendKey(anchor, KeyCode.Return, '\n');
            var popup = FindPopup(anchor);
            Assert.That(popup, Is.Not.Null);
            var row = popup.Query(className: "yl-workbench-menu-row").ToList()
                .Single(item => item.Q<Label>(className: "yl-workbench-menu-caption").text == caption);
            Assert.That(row.enabledInHierarchy, Is.True);
            var content = popup.Q<ScrollView>().contentContainer;
            yield return WaitFor(() => HasFocus(content) && CanPickMenuRow(row), "selector item is focusable and clickable");
            Assert.That(anchor.worldBound.width, Is.EqualTo(closedWidth).Within(0.5f / EditorGUIUtility.pixelsPerPoint),
                "Opening the menu must preserve the text button's measured width.");
            Assert.That(anchor.hierarchy.childCount, Is.EqualTo(childCount), "Keep the real trigger's text layout intact.");
            foreach (int button in new[] { 1, 2 })
            {
                SendMenuPointer(window, row, EventType.MouseMove);
                SendMenuPointer(window, row, EventType.MouseDown, button);
                SendMenuPointer(window, row, EventType.MouseUp, button);
                yield return null;
                verify();
                Assert.That(FindPopup(anchor), Is.SameAs(popup));
            }
            SendKey(content, KeyCode.Escape);
            yield return WaitFor(() => FindPopup(anchor) == null && HasFocus(anchor), "selector restores focus on Escape");
        }

        private static byte[] ReadMenuCache(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference OpenContextMenu(VisualElement anchor)
        {
            var menu = new YLEditorMenu();
            menu.Add("Test command", () => { });
            var bounds = anchor.worldBound;
            menu.Open(anchor, new Vector2(bounds.xMin, bounds.yMax));
            var popup = FindPopup(anchor);
            Assert.That(popup, Is.Not.Null);
            return new WeakReference(popup);
        }

        private static bool CanPickMenuRow(VisualElement row)
        {
            var hit = row.panel?.Pick(row.worldBound.center);
            return row.layout.height > 0 && hit != null && (hit == row || row.Contains(hit));
        }

        private static void SendMenuPointer(EditorWindow window, VisualElement row, EventType type, int button = 0)
        {
            Assert.That(CanPickMenuRow(row), Is.True);
            window.SendEvent(new Event
            {
                type = type,
                button = button,
                clickCount = type == EventType.MouseMove ? 0 : 1,
                mousePosition = row.worldBound.center
            });
        }

        [UnityTest]
        public IEnumerator SelectedRowsKeepTheirMarkerAndUseTheInactivePaletteWhenFocusLeaves()
        {
            var window = OpenWindow();
            try
            {
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q("workbench-shell")?.layout.width > 0, "workbench layout");
                var shell = root.Q("workbench-shell");
                var table = new ListView(new[] { "一", "二", "三" }, 28, () => new Label(),
                    (element, index) => ((Label)element).text = index.ToString())
                {
                    selectionType = SelectionType.Multiple
                };
                table.style.height = 90;
                table.style.flexShrink = 0;
                YLEditorInteraction.BindCollection(table);
                shell.Insert(0, table);
                var outside = root.Q<Button>("workbench-validate");
                var input = table.Q<ScrollView>().contentContainer;
                yield return WaitFor(() => table.Query(className: "unity-collection-view__item").ToList().Count >= 2,
                    "recycled rows bound");
                table.SetSelection(new[] { 0, 1 });
                // USS 的 2 个逻辑像素在编辑器面板内会对齐到最近的物理像素。
                float pixelsPerPoint = EditorGUIUtility.pixelsPerPoint;
                float markerWidth = Mathf.Round(2f * pixelsPerPoint) / pixelsPerPoint;

                foreach (bool isDark in new[] { true, false })
                {
                    root.EnableInClassList("yl-dark", isDark);
                    root.EnableInClassList("yl-light", !isDark);
                    input.Focus();
                    yield return WaitFor(() => table.ClassListContains("yl-collection-focused") && HasFocusWithin(table),
                        "focus inside selection");
                    var rows = table.Query(className: "unity-collection-view__item--selected").ToList();
                    Assert.That(rows.Count, Is.EqualTo(2));
                    var accent = ReadColor(isDark ? "#478BE6" : "#0969DA");
                    var active = ReadColor(isDark ? "#2F486A" : "#DDF4FF");
                    var hover = ReadColor(isDark ? "#39567F" : "#C5E6FF");
                    yield return WaitFor(() => rows.All(row => Mathf.Approximately(row.resolvedStyle.borderLeftWidth, markerWidth) &&
                        row.resolvedStyle.borderLeftColor == accent &&
                        (row.resolvedStyle.backgroundColor == active || row.resolvedStyle.backgroundColor == hover)),
                        "focused multi-selection in the active theme", DescribeRows);

                    outside.Focus();
                    var inactive = ReadColor(isDark ? "#2D3B4B" : "#E7EDF5");
                    yield return WaitFor(() => HasFocus(outside) && !table.ClassListContains("yl-collection-focused") &&
                        rows.All(row => Mathf.Approximately(row.resolvedStyle.borderLeftWidth, markerWidth) &&
                            row.resolvedStyle.borderLeftColor == accent &&
                            row.resolvedStyle.backgroundColor == inactive), "persistent inactive selection", DescribeRows);
                    Assert.That(table.selectedIndices, Is.EquivalentTo(new[] { 0, 1 }));

                    string DescribeRows() => $"Dark={isDark}, list={string.Join(" ", table.GetClasses())}, " +
                        string.Join(" / ", rows.Select(row => $"width={row.resolvedStyle.borderLeftWidth}, " +
                            $"border={ColorUtility.ToHtmlStringRGBA(row.resolvedStyle.borderLeftColor)}, " +
                            $"fill={ColorUtility.ToHtmlStringRGBA(row.resolvedStyle.backgroundColor)}, " +
                            $"classes={string.Join(" ", row.GetClasses())}"));
                }
            }
            finally
            {
                window.Close();
            }
        }

        private static Color ReadColor(string hex)
        {
            Assert.That(ColorUtility.TryParseHtmlString(hex, out var color), Is.True);
            return color;
        }

        [UnityTest]
        public IEnumerator SelectMenuTracksInputBoundsAboveAndBelowAndRestoresKeyboardFocus()
        {
            var window = OpenWindow();
            try
            {
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q("workbench-shell")?.layout.height > 200, "shell layout");
                var host = new VisualElement();
                host.style.position = Position.Absolute;
                host.style.left = 12;
                host.style.width = 480;
                host.style.top = 50;
                root.Q("workbench-shell").Add(host);
                var choices = new[] { "完整资产路径", "文件名" }.ToList();
                var field = new YLEditorMenu.SelectField<string>("新条目地址", choices, choices[0], name => name);
                host.Add(field);
                var box = field.Q(className: "yl-select-box");
                yield return WaitFor(() => box.worldBound.width > 216, "input layout");
                int changes = 0;
                field.RegisterValueChangedCallback(_ => changes++);
                field.SetValueWithoutNotify("文件名");
                Assert.That(changes, Is.Zero, "静默更新显示文字不能触发选择回调。");
                field.value = "完整资产路径";
                Assert.That(changes, Is.EqualTo(1), "一次改选只发出一次通知。");
                foreach (bool flip in new[] { false, true })
                {
                    if (flip)
                    {
                        // 第二次让输入框越过面板右缘，同时验证横向夹紧和向上翻转。
                        host.style.left = root.layout.width - 430;
                        host.style.top = root.layout.height - 48;
                        yield return WaitFor(() => box.worldBound.yMax > root.worldBound.yMax - 60, "lower anchor");
                        ResourceWorkbenchViewTests.SendPointerClick(box, 0);
                    }
                    else
                    {
                        field.Focus();
                        SendKey(field, KeyCode.Return, '\n');
                    }
                    var popup = FindPopup(root);
                    Assert.That(popup, Is.Not.Null);
                    var scroll = popup.Q<ScrollView>();
                    if (flip)
                    {
                        // 用非整数间距覆盖内层开销，避免测试依赖本机缩放和 Unity 默认皮肤。
                        scroll.style.marginTop = 1.5f;
                        scroll.style.paddingBottom = 2.25f;
                        scroll.contentViewport.style.borderTopWidth = 1;
                        scroll.contentViewport.style.paddingBottom = 1.5f;
                    }
                    yield return WaitFor(() => popup.layout.height > 40 && HasFocusWithin(popup), "menu layout");
                    yield return null;
                    if (!flip)
                    {
                        // 父容器重排不改变输入框局部布局，仍须跟随它的面板坐标。
                        float previous = popup.worldBound.yMin;
                        host.style.top = 90;
                        yield return WaitFor(() => popup.worldBound.yMin > previous + 35f &&
                            Mathf.Abs(popup.worldBound.yMin - box.worldBound.yMax) <= 1f, "move menu with its host");
                    }
                    string geometry = $"flip={flip}, box={box.worldBound}, popup={popup.worldBound}, " +
                        $"overlay={popup.parent.worldBound}, panel={root.panel.visualTree.worldBound}";
                    Assert.That(popup.worldBound.width, Is.EqualTo(box.worldBound.width).Within(1), geometry);
                    var panelBounds = root.panel.visualTree.worldBound;
                    if (flip)
                    {
                        Assert.That(box.worldBound.xMax, Is.GreaterThan(panelBounds.xMax), geometry);
                        Assert.That(popup.worldBound.xMax, Is.EqualTo(panelBounds.xMax).Within(1), geometry);
                    }
                    else
                    {
                        Assert.That(popup.worldBound.xMin, Is.EqualTo(box.worldBound.xMin).Within(1), geometry);
                    }
                    Assert.That(flip ? popup.worldBound.yMax : popup.worldBound.yMin,
                        Is.EqualTo(flip ? box.worldBound.yMin : box.worldBound.yMax).Within(1), geometry);
                    var rows = popup.Query(className: "yl-workbench-menu-row").ToList();
                    Assert.That(rows.Count, Is.EqualTo(2));
                    Assert.That(scroll.verticalScroller.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), geometry);
                    Assert.That(scroll.verticalScrollerVisibility, Is.EqualTo(ScrollerVisibility.Hidden));
                    var viewport = scroll.contentViewport.LocalToWorld(scroll.contentViewport.contentRect);
                    Assert.That(rows[0].worldBound.yMin, Is.GreaterThanOrEqualTo(viewport.yMin - 1), geometry);
                    Assert.That(rows[1].worldBound.yMax, Is.LessThanOrEqualTo(viewport.yMax + 1), geometry);
                    Assert.That(scroll.contentContainer.layout.height, Is.LessThanOrEqualTo(viewport.height + 1), geometry);
                    int next = flip ? 0 : 1;
                    ResourceWorkbenchViewTests.SendPointerClick(rows[next], 0);
                    yield return WaitFor(() => field.Index == next && HasFocus(field), "selection and focus");
                    Assert.That(field.value, Is.EqualTo(field.Choices[next]));
                    Assert.That(FindPopup(root), Is.Null);
                }

                // 列表重排后旧行的值仍然存在，不能按旧位置提交到新列表。
                SendKey(field, KeyCode.Return, '\n');
                var staleMenu = FindPopup(root);
                yield return WaitFor(() => staleMenu.layout.height > 40 && HasFocusWithin(staleMenu), "old choices");
                var oldRow = staleMenu.Query(className: "yl-workbench-menu-row").ToList()[1];
                int previousChanges = changes;
                choices.Reverse();
                ResourceWorkbenchViewTests.SendPointerClick(oldRow, 0);
                yield return WaitFor(() => FindPopup(root) == null && HasFocus(field), "dismiss changed choices");
                Assert.That(field.value, Is.EqualTo("完整资产路径"));
                Assert.That(changes, Is.EqualTo(previousChanges));
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator GroupSearchKeepsEntryFiltersAndRevealsLocatedGroups()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            string folder = "Assets/YLGroupSearch-" + Guid.NewGuid().ToString("N");
            ResourceWorkbenchWindow window = null;
            try
            {
                var settings = AddressableAssetSettings.Create(folder, "Settings", false, true);
                var groups = Enumerable.Range(1, 18).Select(index => settings.CreateGroup($"Panel_{index:00}",
                    index == 1, false, false, null, typeof(BundledAssetGroupSchema))).ToArray();
                ResourceWorkbenchWindow.OpenForSelection(groups[^1]);
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                window.position = new Rect(80, 80, 1150, 600);
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q<ScrollView>("workbench-groups")?.verticalScroller.highValue > 0,
                    "scrollable group list");
                yield return WaitFor(LastGroupVisible, "initial navigation reveals the last group");
                var list = root.Q<ScrollView>("workbench-groups");
                list.scrollOffset = Vector2.zero;
                window.position = new Rect(80, 80, 540, 360);
                yield return WaitFor(() => root.Q("workbench-group-filter-chip")?.layout.height > 0, "compact scope");
                var chip = root.Q<Button>("workbench-group-filter-chip");
                var chipTitle = chip.Q<Label>(className: "yl-filter-title");
                Assert.That(chipTitle.text, Does.Contain(groups[^1].Name));
                Assert.That(chipTitle.layout.width, Is.GreaterThan(48));
                Assert.That(chip.tooltip, Does.Contain(groups[^1].Name));
                var clearGroup = chip.Q<YLEditorIcon>(className: "yl-filter-remove");
                Assert.That(clearGroup, Is.Not.Null);
                Assert.That(clearGroup.ClassListContains("yl-icon-x"), Is.True);
                Assert.That(clearGroup.resolvedStyle.backgroundImage.texture, Is.Not.Null);
                Assert.That(clearGroup.worldBound.xMin, Is.GreaterThan(chipTitle.worldBound.xMax));
                Assert.That(clearGroup.pickingMode, Is.EqualTo(PickingMode.Ignore));
                Assert.That(chip.panel.Pick(clearGroup.worldBound.center), Is.SameAs(chip));
                var collapse = root.Q<Button>("workbench-toggle-groups");
                ResourceWorkbenchViewTests.SendPointerClick(collapse, 0);
                yield return WaitFor(() => root.Q("workbench-group-section").resolvedStyle.display == DisplayStyle.None,
                    "collapsed scope");
                Assert.That(root.Q("workbench-group-filter-chip").Q<Label>(className: "yl-filter-title").text,
                    Does.Contain(groups[^1].Name));
                ResourceWorkbenchViewTests.SendPointerClick(collapse, 0);
                window.position = new Rect(80, 80, 1150, 600);
                yield return WaitFor(() => root.Q("workbench-group-filter-chip") == null, "wide scope restored");
                ResourceWorkbenchWindow.OpenForSelection(groups[0]);
                var entries = root.Q<ToolbarSearchField>("workbench-search");
                entries.value = "unchanged";
                var toggle = root.Q<Button>("workbench-toggle-group-search");
                Assert.That(toggle, Is.Not.Null);
                ResourceWorkbenchViewTests.SendPointerClick(toggle, 0);
                var search = root.Q<ToolbarSearchField>("workbench-group-search");
                yield return WaitFor(() => HasFocusWithin(search), "group search focus");
                Assert.That(search.parent.ClassListContains("yl-search-wrapper--focused"), Is.True);
                var options = root.Q("workbench-group-options");
                search.value = "pANEL_03";
                yield return WaitFor(() => options.Children().Where(row => row.resolvedStyle.display == DisplayStyle.Flex)
                    .Select(row => row.userData).SequenceEqual(new object[] { groups[2] }), "matching group");
                var clearSearch = search.Q(className: "unity-search-field-base__cancel-button");
                yield return WaitFor(() => clearSearch.resolvedStyle.backgroundImage.texture,
                    "分组过滤先于原生搜索框的清除按钮样式刷新");
                Assert.That(clearSearch.resolvedStyle.backgroundImage.texture.name, Is.EqualTo("x"));
                var magnifier = search.Q(className: "unity-search-field-base__search-button");
                Assert.That(magnifier.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                Assert.That(entries.value, Is.EqualTo("unchanged"));
                Assert.That(options.Q("workbench-group-" + groups[0].Guid).ClassListContains("yl-group-button-active"), Is.True);
                search.value = "unknown";
                var clearGroups = root.Q<Button>("workbench-groups-empty");
                yield return WaitFor(() => clearGroups?.layout.height > 0, "empty group search");
                ResourceWorkbenchViewTests.SendPointerClick(clearGroups, 0);
                yield return WaitFor(() => string.IsNullOrEmpty(search.value) && HasFocusWithin(search) &&
                    clearGroups.resolvedStyle.display == DisplayStyle.None, "clear group filter in place");
                Assert.That(entries.value, Is.EqualTo("unchanged"));
                search.value = "unknown";
                yield return WaitFor(() => clearGroups.layout.height > 0, "no hits again");
                ResourceWorkbenchViewTests.SendPointerClick(root.Q<Button>("workbench-toggle-groups"), 0);
                yield return WaitFor(() => root.Q("workbench-group-section").resolvedStyle.display == DisplayStyle.None,
                    "collapse filtered group list");
                Assert.That(search.value, Is.Empty);
                Assert.That(search.parent.style.display.value, Is.EqualTo(DisplayStyle.None));
                ResourceWorkbenchWindow.OpenForSelection(groups[^1]);
                yield return WaitFor(LastGroupVisible, "external navigation reveals the last group");
                yield return VerifyTargetGroupSearch(root, groups[^1].Name, groups[3].Name);

                bool LastGroupVisible()
                {
                    var scroll = root.Q<ScrollView>("workbench-groups");
                    var target = scroll.Q<Button>("workbench-group-" + groups[^1].Guid);
                    return target.ClassListContains("yl-group-button-active") && target.layout.height > 0 &&
                        scroll.scrollOffset.y > 0 && target.worldBound.yMin >= scroll.contentViewport.worldBound.yMin - 1 &&
                        target.worldBound.yMax <= scroll.contentViewport.worldBound.yMax + 1;
                }
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                if (AssetDatabase.IsValidFolder(folder))
                {
                    AssetDatabase.DeleteAsset(folder);
                }
            }
        }

        private static IEnumerator VerifyTargetGroupSearch(VisualElement root, string initialName, string chosenName)
        {
            ResourceWorkbenchViewTests.SendPointerClick(root.Q<Button>("workbench-add-assets"), 0);
            var field = root.Q<YLEditorMenu.SelectField<string>>("workbench-edit-target-group");
            yield return WaitFor(() => field.layout.width > 0, "add target field");
            field.Focus();
            SendKey(field, KeyCode.Return, '\n');
            var popup = FindPopup(root);
            var filter = popup.Q<ToolbarSearchField>("workbench-menu-group-search");
            Assert.That(filter, Is.Not.Null);
            yield return WaitFor(() => HasFocusWithin(filter), "group picker search focus");
            Assert.That(filter.parent.ClassListContains("yl-search-wrapper--focused"), Is.True);
            filter.value = "分组";
            SendKey(filter, KeyCode.Return, '\n');
            yield return WaitFor(() => popup.Q("workbench-menu-empty").layout.height > 0,
                "the target placeholder is not a matching group");
            Assert.That(popup.Q(className: "yl-menu-first-match"), Is.Null);
            Assert.That(field.value, Is.EqualTo(initialName));
            filter.value = chosenName.ToLowerInvariant();
            var rows = popup.Query(className: "yl-workbench-menu-row").ToList();
            yield return WaitFor(() => rows.Count(row => row.enabledSelf) == 1 &&
                CanPickMenuRow(rows.Single(row => row.enabledSelf)),
                "one selectable group");
            var match = rows.Single(row => row.enabledSelf);
            Assert.That(match.Q<Label>(className: "yl-workbench-menu-caption").text, Is.EqualTo(chosenName));
            Assert.That(popup.Q(className: "yl-menu-first-match"), Is.SameAs(match));
            SendKey(filter, KeyCode.Return, '\n');
            yield return WaitFor(() => field.value == chosenName && FindPopup(root) == null && HasFocus(field),
                "filtered target selection and focus return");

            ResourceWorkbenchViewTests.SendPointerClick(field.Q(className: "yl-select-box"), 0);
            popup = FindPopup(root);
            filter = popup.Q<ToolbarSearchField>("workbench-menu-group-search");
            yield return WaitFor(() => HasFocusWithin(filter), "reopened group search");
            Assert.That(filter.value, Is.Null.Or.Empty);
            filter.value = initialName;
            var original = popup.Query(className: "yl-workbench-menu-row").ToList().Single(row => row.enabledSelf);
            yield return WaitFor(() => CanPickMenuRow(original), "filtered row is clickable");
            SendKey(filter, KeyCode.DownArrow);
            yield return WaitFor(() => HasFocus(popup.Q<ScrollView>().contentContainer), "group search transfers focus to menu");
            Assert.That(filter.parent.ClassListContains("yl-search-wrapper--focused"), Is.False);
            Assert.That(popup.Q(className: "yl-menu-first-match"), Is.Null);
            ResourceWorkbenchViewTests.SendPointerClick(original, 0);
            yield return WaitFor(() => field.value == initialName && FindPopup(root) == null && HasFocus(field),
                "pointer selection after filtering");
        }

        [UnityTest]
        public IEnumerator GroupMenuMarksOnlyTheMatchThatEnterWillChoose()
        {
            var window = OpenWindow();
            try
            {
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q("workbench-shell")?.layout.height > 200, "shell layout");
                var names = Enumerable.Range(1, 7).Select(index => "Panel_" + index).ToList();
                names.Insert(0, "请选择目标分组");
                names.Add("UI_Shared");
                var field = ResourceWorkbenchMenu.CreateGroupField("目标分组", names, "Panel_1");
                field.style.position = Position.Absolute;
                field.style.left = 12;
                field.style.top = 48;
                field.style.width = 360;
                root.Q("workbench-shell").Add(field);
                yield return WaitFor(() => field.layout.height > 0, "group selector layout");
                field.Focus();
                SendKey(field, KeyCode.Return, '\n');
                var popup = FindPopup(root);
                Assert.That(popup.Q("workbench-menu-group-search"), Is.Null, "eight groups without a search field");
                var content = popup.Q<ScrollView>().contentContainer;
                yield return WaitFor(() => HasFocus(content), "group list focus");
                SendKey(content, KeyCode.Escape);
                yield return WaitFor(() => FindPopup(root) == null && HasFocus(field), "closed short menu");

                names.Add("UI_Shop");
                field.style.width = 700;
                yield return WaitFor(() => field.layout.width > 650, "wide group selector");
                SendKey(field, KeyCode.Return, '\n');
                popup = FindPopup(root);
                var filter = popup.Q<ToolbarSearchField>("workbench-menu-group-search");
                Assert.That(filter, Is.Not.Null, "nine groups with a search field");
                yield return WaitFor(() => HasFocusWithin(filter), "search focus");
                filter.value = "ui_sho";
                var rows = popup.Query(className: "yl-workbench-menu-row").ToList();
                yield return WaitFor(() => CanPickMenuRow(rows[^1]), "last group after filtering");
                Assert.That(filter.worldBound.width, Is.GreaterThan(440));
                Assert.That(filter.worldBound.yMin, Is.GreaterThanOrEqualTo(field.worldBound.yMax - 1));
                Assert.That(filter.worldBound.yMax, Is.LessThanOrEqualTo(rows[^1].worldBound.yMin + 1));
                Assert.That(filter.worldBound.xMin, Is.EqualTo(rows[^1].worldBound.xMin).Within(1));
                Assert.That(filter.worldBound.xMax, Is.EqualTo(rows[^1].worldBound.xMax).Within(1));
                Assert.That(popup.Q(className: "yl-menu-first-match"), Is.SameAs(rows[^1]));
                filter.value = " ";
                Assert.That(popup.Q(className: "yl-menu-first-match"), Is.Null);
                SendKey(filter, KeyCode.Return, '\n');
                yield return null;
                Assert.That(FindPopup(root), Is.SameAs(popup));
                Assert.That(HasFocusWithin(filter), Is.True);
                Assert.That(field.value, Is.EqualTo("Panel_1"), "empty search must not submit the placeholder");

                filter.value = "ui_s";
                yield return WaitFor(() => CanPickMenuRow(rows[^2]) && CanPickMenuRow(rows[^1]), "both matches visible");
                var first = popup.Query(className: "yl-menu-first-match").ToList().Single();
                Assert.That(first, Is.SameAs(rows[^2]));
                Assert.That(first.Q<Label>(className: "yl-workbench-menu-caption").text, Is.EqualTo("UI_Shared"));
                SendKey(filter, KeyCode.KeypadEnter, '\n');
                yield return WaitFor(() => field.value == "UI_Shared" && FindPopup(root) == null && HasFocus(field),
                    "visible first match selected");

                // 为无原生标签栏的测试宿主也留出窗口上沿，验证长列表上弹后首个候选仍能点击。
                root.style.translate = new Translate(0, 24);
                field.style.top = root.layout.height * 0.65f;
                names.AddRange(Enumerable.Range(1, 40).Select(index => "Zone_" + index));
                yield return WaitFor(() => field.worldBound.yMin > root.worldBound.center.y, "lower group selector");
                SendKey(field, KeyCode.Return, '\n');
                popup = FindPopup(root);
                filter = popup.Q<ToolbarSearchField>("workbench-menu-group-search");
                yield return WaitFor(() => HasFocusWithin(filter), "upward search focus");
                filter.value = "Zone_";
                first = popup.Q(className: "yl-menu-first-match");
                var scroll = popup.Q<ScrollView>();
                yield return WaitFor(() => scroll.verticalScroller.highValue > 0 && CanPickMenuRow(first),
                    "first filtered group above the trigger");
                Assert.That(first.worldBound.yMin, Is.GreaterThanOrEqualTo(root.worldBound.yMin - 1));
                Assert.That(filter.worldBound.yMax, Is.LessThanOrEqualTo(field.worldBound.yMin + 1));
                Assert.That(filter.worldBound.xMax, Is.EqualTo(first.worldBound.xMax).Within(1));
                ResourceWorkbenchViewTests.SendPointerClick(first, 0);
                yield return WaitFor(() => field.value == "Zone_1" && FindPopup(root) == null && HasFocus(field),
                    "first filtered group selected and focus restored");
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator LongSelectMenuScrollsToAndSelectsTheLastGroup()
        {
            var window = OpenWindow();
            try
            {
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q("workbench-shell")?.layout.height > 200, "shell layout");
                var groups = Enumerable.Range(1, 100).Select(index => $"分组 {index}").ToList();
                var field = new YLEditorMenu.SelectField<string>("目标分组", groups, groups[0], name => name);
                field.style.position = Position.Absolute;
                field.style.left = 12;
                field.style.top = 48;
                field.style.width = 360;
                root.Q("workbench-shell").Add(field);
                yield return WaitFor(() => field.layout.height > 0, "group selector layout");
                field.Focus();
                SendKey(field, KeyCode.Return, '\n');
                var popup = FindPopup(root);
                Assert.That(popup, Is.Not.Null);
                var scroll = popup.Q<ScrollView>();
                yield return WaitFor(() => HasFocusWithin(popup) && scroll.verticalScroller.highValue > 0 &&
                    scroll.verticalScroller.resolvedStyle.display == DisplayStyle.Flex, "long menu scrollbar");
                Assert.That(scroll.verticalScrollerVisibility, Is.EqualTo(ScrollerVisibility.Auto));
                Assert.That(popup.worldBound.yMax, Is.LessThanOrEqualTo(root.panel.visualTree.worldBound.yMax + 1));
                var last = scroll.contentContainer[groups.Count - 1];
                Assert.That(last.worldBound.yMin, Is.GreaterThan(scroll.contentViewport.worldBound.yMax));
                scroll.verticalScroller.value = scroll.verticalScroller.highValue;
                yield return WaitFor(() => scroll.scrollOffset.y > 0 && CanPickMenuRow(last), "last group is reachable");
                ResourceWorkbenchViewTests.SendPointerClick(last, 0);
                yield return WaitFor(() => field.value == groups[^1] && FindPopup(root) == null && HasFocus(field),
                    "last group selection and focus return");
            }
            finally
            {
                window.Close();
            }
        }

        private static ResourceWorkbenchWindow OpenWindow()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var window = ScriptableObject.CreateInstance<ResourceWorkbenchWindow>();
            window.position = new Rect(80, 80, 1000, 640);
            window.Show();
            window.Focus();
            return window;
        }

        private static VisualElement GetTabHeader(VisualElement root, string page)
        {
            string name = "workbench-tab-" + page;
#if UNITY_6000_0_OR_NEWER
            var header = root.Q<Tab>(name).tabHeader;
#else
            var header = root.Q<Button>(name);
#endif
            Assert.That(header.ClassListContains("yl-tab-key-target"), Is.True);
            return header;
        }

        private static bool IsActive(VisualElement root, string page)
        {
#if UNITY_6000_0_OR_NEWER
            return root.Q<TabView>("workbench-pages").activeTab == root.Q<Tab>("workbench-tab-" + page);
#else
            return GetTabHeader(root, page).parent.ClassListContains("yl-tab-active");
#endif
        }

        private static bool HasFocus(VisualElement target) => target.focusController?.focusedElement == target;

        private static bool HasFocusWithin(VisualElement target) =>
            target.focusController?.focusedElement is VisualElement focused &&
            (focused == target || target.Contains(focused));

        private static VisualElement FindPopup(VisualElement root) => root.panel.visualTree.Q("workbench-menu");

        private static void SendKey(VisualElement target, KeyCode key, char character = '\0',
            EventModifiers modifiers = EventModifiers.None)
        {
            using var evt = KeyDownEvent.GetPooled(new Event
            {
                type = EventType.KeyDown,
                keyCode = key,
                character = character,
                modifiers = modifiers
            });
            evt.target = target;
            target.SendEvent(evt);
        }

        private static void SendPointer(VisualElement target, EventType type, int button = 0)
        {
            var native = new Event { type = type, button = button, mousePosition = target.worldBound.center };
            using EventBase evt = type == EventType.MouseDown
                ? PointerDownEvent.GetPooled(native)
                : PointerUpEvent.GetPooled(native);
            evt.target = target;
            target.SendEvent(evt);
        }

        private static IEnumerator WaitFor(Func<bool> condition, string step, Func<string> details = null)
        {
            double deadline = EditorApplication.timeSinceStartup + 10d;
            while (EditorApplication.timeSinceStartup < deadline && !condition())
            {
                yield return null;
            }
            if (!condition())
            {
                Assert.Fail(details == null ? step : $"{step}: {details()}");
            }
        }
    }
}
