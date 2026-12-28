using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;

namespace YLFramework.Tests.Extensions.Shared
{
    public sealed class EditorSplitTests
    {
        private EditorWindow _previous;
        private Probe _window;

        [SetUp]
        public void CreateWindow()
        {
            _previous = EditorWindow.focusedWindow;
            _window = ScriptableObject.CreateInstance<Probe>();
        }

        [TearDown]
        public void CloseWindow()
        {
            if (_window && _window.rootVisualElement.panel != null)
            {
                _window.Close();
            }
            else if (_window)
            {
                UnityEngine.Object.DestroyImmediate(_window);
            }
            if (_previous)
            {
                _previous.Focus();
            }
        }

        [UnityTest]
        public IEnumerator DividerClampsBothPanesWithoutRewritingTheSavedRatioDuringRepaint()
        {
            // 在挂载前经 Unity 序列化字段写入旧窗口保存的零值，不能按未初始化的默认值处理。
            using (var serialized = new SerializedObject(_window))
            {
                using var ratio = serialized.FindProperty("horizontalSplitPercent");
                Assert.That(ratio, Is.Not.Null);
                ratio.floatValue = 0;
                Assert.That(serialized.ApplyModifiedPropertiesWithoutUndo(), Is.True);
            }
            Assert.That(_window.HorizontalSplitPercent, Is.Zero);
            yield return Open();
            var split = _window.Split;
            foreach (var (saved, expected) in new[] { (0f, 224), (0.5f, 420), (1f, 482) })
            {
                if (saved != 0)
                {
                    _window.HorizontalSplitPercent = saved;
                }
                _window.Repaint();
                yield return WaitFor(() => Mathf.Abs(split.Left.layout.width - expected) <= 1);
                var left = split.Left.worldBound;
                var right = split.Right.worldBound;
                Assert.That(_window.HorizontalSplitPercent, Is.EqualTo(saved));
                Assert.That(left.xMin, Is.EqualTo(split.worldBound.xMin).Within(1));
                Assert.That(right.xMax, Is.EqualTo(split.worldBound.xMax).Within(1));
                Assert.That(right.width, Is.GreaterThanOrEqualTo(350f));
                Assert.That(right.xMin - left.xMax, Is.InRange(-0.5f, 1.5f));
                Assert.That(split.Q("unity-dragline").worldBound.width, Is.GreaterThanOrEqualTo(8f));
            }
        }

        [UnityTest]
        public IEnumerator DividerCommitsOnReleaseAndRemembersRatioAcrossCompactPages()
        {
            _window.HorizontalSplitPercent = 0.5f;
            yield return Open();
            var split = _window.Split;
            yield return WaitFor(() => Mathf.Abs(split.Left.layout.width - 420f) <= 1);
            var start = split.Q(className: "unity-two-pane-split-view__dragline-anchor").worldBound.center;
            var end = start - Vector2.right * 70f;
            Mouse(EventType.MouseDown, start);
            Mouse(EventType.MouseDrag, end);
            yield return WaitFor(() => Mathf.Abs(split.Left.layout.width - 350f) <= 2);
            Assert.That(_window.HorizontalSplitPercent, Is.EqualTo(0.5f));
            Mouse(EventType.MouseUp, end);
            yield return WaitFor(() => Mathf.Abs(_window.HorizontalSplitPercent * 840 - 350) <= 2);
            float saved = _window.HorizontalSplitPercent;

            split.ShowDetails(true);
            Resize(380);
            yield return WaitFor(() => split.IsCompact && split.Right.layout.width > 365 && _window.Panes == "R");
            split.ShowDetails(false);
            yield return WaitFor(() => split.Left.layout.width > 365 && _window.Panes == "L");
            Resize(840);
            yield return WaitFor(() => !split.IsCompact && _window.Panes == "LR" &&
                Mathf.Abs(split.Left.layout.width - 350f) <= 2);
            Assert.That(_window.HorizontalSplitPercent, Is.EqualTo(saved));
        }

        [UnityTest]
        public IEnumerator EscapeCancelsTheCurrentDragAndAllowsTheNextDrag()
        {
            _window.HorizontalSplitPercent = 0.5f;
            yield return Open();
            var split = _window.Split;
            var handle = split.Q(className: "unity-two-pane-split-view__dragline-anchor");
            yield return WaitFor(() => Mathf.Abs(split.Left.layout.width - 420f) <= 1);
            var start = handle.worldBound.center;
            var end = start - Vector2.right * 70f;
            Mouse(EventType.MouseDown, start);
            Mouse(EventType.MouseDrag, end);
            yield return WaitFor(() => Mathf.Abs(split.Left.layout.width - 350f) <= 2);
            _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Escape });
            _window.SendEvent(new Event { type = EventType.KeyUp, keyCode = KeyCode.Escape });
            Mouse(EventType.MouseDrag, end - Vector2.right * 10);
            Mouse(EventType.MouseUp, end);
            yield return WaitFor(() => Mathf.Abs(split.Left.layout.width - 420f) <= 1);
            Assert.That(_window.HorizontalSplitPercent, Is.EqualTo(0.5f));
            Assert.That(handle.ClassListContains("yl-split-dragging"), Is.False);
            Assert.That(split.panel.GetCapturingElement(PointerId.mousePointerId), Is.Null);
            Mouse(EventType.MouseDown, start);
            Mouse(EventType.MouseDrag, end);
            Mouse(EventType.MouseUp, end);
            yield return WaitFor(() => Mathf.Abs(_window.HorizontalSplitPercent * 840 - 350) <= 2);
        }

        [UnityTest]
        public IEnumerator ReplacingOnePaneLeavesTheOtherInteractiveWithoutDoubleInput()
        {
            _window.ReplaceLeft = true;
            yield return Open();
            yield return WaitFor(() => !_window.Split.Left.visible && _window.CustomButton.width > 0 &&
                _window.RightButton.worldBound.width > 0);
            Click(_window.rootVisualElement.LocalToWorld(_window.CustomButton.center));
            Click(_window.RightButton.worldBound.center);
            yield return null;
            Assert.That(_window.ExternalClicks, Is.EqualTo(1));
            Assert.That(_window.LeftClicks, Is.Zero);
            Assert.That(_window.RightClicks, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator PickerHighlightsTheEnterTargetWithoutSkippingTheFirstArrowOrWritingOnFilter()
        {
            yield return Open();
            var rows = new List<string>();
            var list = new ListView
            {
                itemsSource = rows,
                fixedItemHeight = 26,
                makeItem = () => new Label(),
                bindItem = (item, index) => ((Label)item).text = rows[index]
            };
            int changes = 0;
            var submitted = new List<string>();
            list.selectionChanged += _ => changes++;
            var content = YLEditorPicker.Add(_window.Split.Right, "choices", "搜索", list, Filter,
                index => submitted.Add(rows[index]), () => Assert.Fail("未按 Esc 时不应关闭"));
            Filter("");
            var search = content.Q<ToolbarSearchField>();
            yield return WaitFor(() => list.GetRootElementForIndex(2)?.worldBound.height > 0 && SearchHasFocus(search));
            Assert.That(list.selectedIndex, Is.Zero);
            Assert.That(changes, Is.Zero);
            yield return WaitFor(() => list.Q(className: "unity-collection-view__item--selected")
                ?.resolvedStyle.borderLeftColor.a > 0);

            Press(search, KeyCode.DownArrow);
            Assert.That(list.selectedIndex, Is.Zero);
            Press(search, KeyCode.DownArrow);
            Assert.That(list.selectedItem, Is.EqualTo("AttackSpeed"));
            Assert.That(submitted, Is.Empty);
            Press(search, KeyCode.Return);
            int previousChanges = changes;
            search.value = "无结果";
            Assert.That(list.selectedIndex, Is.EqualTo(-1));
            Press(search, KeyCode.KeypadEnter);
            search.value = "Speed";
            Assert.That(list.selectedIndex, Is.Zero);
            Assert.That(changes, Is.EqualTo(previousChanges));
            Press(search, KeyCode.KeypadEnter);
            CollectionAssert.AreEqual(new[] { "AttackSpeed", "MoveSpeed" }, submitted);

            void Filter(string query)
            {
                rows.Clear();
                if (query != "无结果")
                {
                    rows.AddRange(new[] { "MoveSpeed", "AttackSpeed", "✓ AnimationSpeed" });
                }
                list.RefreshItems();
            }
        }

        [UnityTest]
        public IEnumerator ReplacedCandidateNeedsASeparatePressEvenIfTheListDidNotResize()
        {
            yield return Open();
            var rows = new List<string> { "旧对象", "新对象", "另一项" };
            var list = new ListView(rows, 26, () => new Label(),
                (item, index) => ((Label)item).text = rows[index]);
            var submitted = new List<string>();
            var content = YLEditorPicker.Add(_window.Split.Right, "replaced", "", list, _ => { }, index =>
            {
                submitted.Add(rows[index]);
                if (submitted.Count == 1)
                {
                    list.SetSelectionWithoutNotify(Array.Empty<int>());
                    rows.RemoveAt(0);
                    list.RefreshItems();
                }
            }, () => Assert.Fail("替换候选不关闭列表"));
            var search = content.Q<ToolbarSearchField>();
            yield return WaitFor(() => list.GetRootElementForIndex(2)?.worldBound.height > 0 && SearchHasFocus(search));
            Press(search, KeyCode.KeypadEnter);
            Assert.That(list.selectedItem, Is.EqualTo("新对象"));
            Press(search, KeyCode.KeypadEnter);
            CollectionAssert.AreEqual(new[] { "旧对象" }, submitted);
            using (var up = KeyUpEvent.GetPooled('\0', KeyCode.KeypadEnter, EventModifiers.None))
            {
                up.target = search;
                search.SendEvent(up);
            }
            Press(search, KeyCode.DownArrow);
            Assert.That(list.selectedIndex, Is.Zero);
            Press(search, KeyCode.KeypadEnter);
            CollectionAssert.AreEqual(new[] { "旧对象", "新对象" }, submitted);
        }

        [UnityTest]
        public IEnumerator PickerCopiesOpeningInputAndMotionWithoutDependingOnParentClasses()
        {
            yield return Open();
            var source = _window.rootVisualElement;
            YLEditorTheme.SetDark(source, !EditorGUIUtility.isProSkin);
            YLEditorInteraction.UseKeyboard(_window.RightButton);
            source.AddToClassList("yl-reduced-motion");
            Assert.That(EditorWindow.focusedWindow, Is.SameAs(_window));
            var popup = new VisualElement();
            var list = new ListView { itemsSource = Array.Empty<string>() };
            var content = YLEditorPicker.Add(popup, "choices", "", list, _ => { }, _ => { }, () => { });
            Assert.That(content.ClassListContains("yl-dark"), Is.EqualTo(!EditorGUIUtility.isProSkin));
            Assert.That(YLEditorInteraction.IsKeyboard(content), Is.True);
            Assert.That(YLEditorInteraction.IsReduced(content), Is.True);
        }

        [UnityTest]
        public IEnumerator SharedIconsKeepTheirTexturesAndLeaveInputToTheControls()
        {
            yield return Open();
            var right = _window.Split.Right;
            var heading = new Label("设置");
            right.Add(heading);
            YLEditorFeedback.AddSectionHelp(right, heading, "section-help", "说明");
            var help = right.Q<Button>("section-help");
            var search = YLEditorSearch.Add(right, "search", "搜索");
            var clear = search.Q<Button>(className: "unity-search-field-base__cancel-button");
            var mark = YLEditorPicker.CreateCurrentMark("current");
            right.Add(mark);
            var icon = help.Q<YLEditorIcon>();
            yield return WaitFor(() => icon.worldBound.width > 0 && mark.worldBound.width > 0);
            var helpTexture = icon.resolvedStyle.backgroundImage.texture;
            Assert.That(helpTexture.name, Is.EqualTo("circle-question-mark"));
            Assert.That(helpTexture.filterMode, Is.EqualTo(FilterMode.Bilinear));
            Assert.That(helpTexture.mipmapCount, Is.EqualTo(1));
            Assert.That(icon.pickingMode, Is.EqualTo(PickingMode.Ignore));
            Assert.That(help.panel.Pick(icon.worldBound.center), Is.SameAs(help));
            Assert.That(icon.worldBound.center.x, Is.EqualTo(help.worldBound.center.x).Within(1));
            Assert.That(icon.worldBound.center.y, Is.EqualTo(help.worldBound.center.y).Within(1));
            Assert.That(mark.resolvedStyle.visibility, Is.EqualTo(Visibility.Hidden));
            var slot = mark.worldBound.width;
            YLEditorPicker.SetCurrentMark(mark, true);
            search.value = "hero";
            yield return WaitFor(() => clear.resolvedStyle.backgroundImage.texture &&
                mark.resolvedStyle.visibility == Visibility.Visible);
            Assert.That(clear.resolvedStyle.backgroundImage.texture.name, Is.EqualTo("x"));
            Assert.That(mark.worldBound.width, Is.EqualTo(slot));
            Assert.That(mark.resolvedStyle.backgroundImage.texture.name, Is.EqualTo("check"));
            search.value = "";
            yield return WaitFor(() => !clear.resolvedStyle.backgroundImage.texture);
            var magnifier = search.Q(className: "unity-search-field-base__search-button");
            Assert.That(magnifier.resolvedStyle.backgroundImage.texture.name, Is.EqualTo("search"));
        }

        [UnityTest]
        public IEnumerator DisclosureArrowHighlightsAndRestoresInBothPositions()
        {
            yield return Open();
            var foldout = new Foldout { text = "路径设置" };
            _window.Split.Right.Add(foldout);
            var arrow = foldout.Q(className: "unity-foldout__checkmark");
            var caption = foldout.Q<Label>(className: "unity-foldout__text");
            yield return WaitFor(() => arrow.worldBound.width > 0 && caption.worldBound.width > 0);
            foreach (bool expanded in new[] { true, false })
            {
                foldout.value = expanded;
                Mouse(EventType.MouseMove, _window.RightButton.worldBound.center);
                yield return WaitFor(() => arrow.resolvedStyle.unityBackgroundImageTintColor.a > 0 &&
                    arrow.resolvedStyle.unityBackgroundImageTintColor != caption.resolvedStyle.color);
                var normal = arrow.resolvedStyle.unityBackgroundImageTintColor;
                Mouse(EventType.MouseMove, arrow.worldBound.center);
                yield return WaitFor(() => arrow.resolvedStyle.unityBackgroundImageTintColor == caption.resolvedStyle.color);
                Mouse(EventType.MouseMove, _window.RightButton.worldBound.center);
                yield return WaitFor(() => arrow.resolvedStyle.unityBackgroundImageTintColor == normal);
                Assert.That(foldout.value, Is.EqualTo(expanded));
            }
        }

        [UnityTest]
        public IEnumerator FeedbackLeavesTheFooterActionsVisible()
        {
            yield return Open();
            var root = _window.rootVisualElement;
            var footer = new VisualElement();
            footer.AddToClassList("yl-topbar");
            footer.style.justifyContent = Justify.FlexEnd;
            var submit = new Button { text = "应用全部变更…" };
            footer.Add(submit);
            root.Add(footer);
            YLEditorFeedback.ShowToast(_window.RightButton, "已复制全文");
            var feedback = root.Q<Label>("workbench-copy-feedback");
            yield return WaitFor(() => feedback.worldBound.height > 0 && submit.worldBound.height > 0);
            Assert.That(footer.worldBound.yMax, Is.EqualTo(root.worldBound.yMax).Within(1));
            Assert.That(feedback.worldBound.Overlaps(submit.worldBound), Is.False);
            Assert.That(feedback.pickingMode, Is.EqualTo(PickingMode.Ignore));
        }

        [UnityTest]
        public IEnumerator ReusingFeedbackReplacesOldSeverityAndDismissesWithoutRetainingState()
        {
            yield return Open();
            var root = _window.rootVisualElement;
            foreach (bool dark in new[] { true, false })
            {
                YLEditorTheme.SetDark(root, dark);
                YLEditorFeedback.ShowToast(_window.RightButton, "参数内容无效，请重新复制", YLEditorFeedback.FeedbackKind.Error);
                var message = root.Q<Label>("workbench-copy-feedback");
                yield return WaitFor(() => ColorUtility.ToHtmlStringRGB(message.resolvedStyle.color) ==
                    (dark ? "FFAFAD" : "B4232C"));
                Assert.That(message.text, Is.EqualTo("参数内容无效，请重新复制"));

                YLEditorFeedback.ShowToast(_window.RightButton, "已复制全文");
                yield return WaitFor(() => ColorUtility.ToHtmlStringRGB(message.resolvedStyle.color) ==
                    (dark ? "7FD6AD" : "166B32"));
                Assert.That(message.text, Is.EqualTo("已复制全文"));
                Assert.That(message.ClassListContains("yl-feedback-error"), Is.False);

                YLEditorFeedback.ShowToast(root, "条目已在其他位置修改", YLEditorFeedback.FeedbackKind.Warning);
                yield return WaitFor(() => ColorUtility.ToHtmlStringRGB(message.resolvedStyle.color) ==
                    (dark ? "F2C46D" : "7D4E00"));
                YLEditorFeedback.ShowToast(root, "未发生变化", YLEditorFeedback.FeedbackKind.Info);
                yield return WaitFor(() => message.ClassListContains("yl-feedback-info") &&
                    !message.ClassListContains("yl-feedback-warning"));
                Assert.That(root.Query<Label>("workbench-copy-feedback").ToList().Count, Is.EqualTo(1));
                Assert.That(message.text, Is.EqualTo("未发生变化"));
                YLEditorFeedback.DismissToast(root);
                Assert.That(message.style.display.value, Is.EqualTo(DisplayStyle.None));
            }
        }

        [UnityTest]
        public IEnumerator TooltipRechecksClippingAndDoesNotRepeatTheRecycledCaption()
        {
            yield return Open();
            var label = new Label("完整可见");
            label.style.whiteSpace = WhiteSpace.NoWrap;
            label.style.overflow = Overflow.Hidden;
            label.style.textOverflow = TextOverflow.Ellipsis;
            _window.Split.Right.Add(label);
            label.tooltip = label.text;
            YLEditorInteraction.ShowClippedText(label, label, tooltipIncludesFullText: true);
            yield return WaitFor(() => label.worldBound.width > 200 && !label.isElided);
            Assert.That(Hint(), Is.Null.Or.Empty);
            // 标题没变，只调整宽度，仍须在缩窄时给出原文，放宽时再次隐藏。
            label.style.width = 24;
            yield return WaitFor(() => label.worldBound.width <= 25);
            Assert.That(Hint(), Is.EqualTo("完整可见"));
            label.style.width = 260;
            yield return WaitFor(() => label.worldBound.width >= 259 && !label.isElided);
            Assert.That(Hint(), Is.Null.Or.Empty);
            label.text = label.tooltip = "很长的候选名称，需要省略显示";
            label.style.width = 60;
            yield return WaitFor(() => label.worldBound.width <= 61);
            Assert.That(Hint(), Is.EqualTo(label.text));
            label.tooltip = "路径/" + label.text;
            Assert.That(Hint(), Is.EqualTo("路径/" + label.text));
            Assert.That(label.tooltip, Is.EqualTo("路径/" + label.text));
            label.style.width = 360;
            yield return WaitFor(() => label.worldBound.width >= 359 && !label.isElided);
            Assert.That(Hint(), Is.EqualTo("路径/" + label.text));
            label.text = label.tooltip = "新条目";
            Assert.That(Hint(), Is.Null.Or.Empty);

            string Hint()
            {
                using var evt = TooltipEvent.GetPooled();
                evt.target = label;
                label.SendEvent(evt);
                return evt.tooltip;
            }
        }

        [UnityTest]
        public IEnumerator ReorderingShowsTheInvalidTargetAndClearsItWithoutCommitting()
        {
            yield return Open();
            var list = new ListView
            {
                itemsSource = new[] { "A", "B", "C" },
                fixedItemHeight = 26,
                makeItem = () => new Label(),
                bindItem = (element, index) => ((Label)element).text = index.ToString()
            };
            list.style.flexGrow = 1;
            _window.Split.Right.Add(list);
            int commits = 0;
            using var drag = new YLEditorReorder(list, index => index == 0, slot => slot < 2, _ => commits++);
            yield return WaitFor(() => list.GetRootElementForIndex(2)?.worldBound.height > 0);
            var from = list.GetRootElementForIndex(0).worldBound.center;
            var blocked = list.GetRootElementForIndex(2).worldBound.center;
            Mouse(EventType.MouseDown, from);
            Mouse(EventType.MouseDrag, blocked);
            var reason = list.Q<Label>(className: "yl-drop-rejected");
            Assert.That(reason, Is.Not.Null);
            yield return WaitFor(() => reason.worldBound.height > 0);
            Assert.That(reason.pickingMode, Is.EqualTo(PickingMode.Ignore));
            Assert.That(list.Q(className: "yl-insertion-line").style.display.value, Is.EqualTo(DisplayStyle.None));
            Mouse(EventType.MouseUp, blocked);
            Assert.That(reason.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(commits, Is.Zero);
        }

        // 2022 的列表可能先完成布局，按键仍会路由至当前有焦点的控件。等待选择器自行聚焦。
        private static bool SearchHasFocus(ToolbarSearchField search) =>
            search.focusController?.focusedElement is VisualElement focused &&
            (focused == search || search.Contains(focused));

        private static void Press(VisualElement target, KeyCode key)
        {
            using var evt = KeyDownEvent.GetPooled('\0', key, EventModifiers.None);
            evt.target = target;
            target.SendEvent(evt);
        }

        private IEnumerator Open()
        {
            _window.ShowUtility();
            _window.Focus();
            Resize(840);
            yield return WaitFor(() => _window.Split?.Right.layout.height > 0 && _window.Panes == "LR");
        }

        private void Resize(int width)
        {
            _window.position = new Rect(48, 48, width, 400);
            _window.Repaint();
        }

        private IEnumerator WaitFor(Func<bool> ready, [CallerLineNumber] int line = 0)
        {
            // EditMode 批处理可能在一次面板调度前就跑完数十帧。
            double deadline = EditorApplication.timeSinceStartup + 3;
            while (!ready() && EditorApplication.timeSinceStartup < deadline)
            {
                yield return null;
            }
            var split = _window.Split;
            var focus = _window.rootVisualElement.focusController?.focusedElement;
            Assert.That(ready(), Is.True, $"第 {line} 行等待窗口状态超时。焦点 {focus?.GetType().Name}，窗口 {_window.position.size}，" +
                $"比例 {_window.HorizontalSplitPercent}，重绘 {_window.Panes}，分栏 {split?.layout}，" +
                $"左栏 {split?.Left.layout}，设定宽度 {split?.Left.style.width}，右栏 {split?.Right.layout}。");
        }

        private void Click(Vector2 point)
        {
            Mouse(EventType.MouseDown, point);
            Mouse(EventType.MouseUp, point);
        }

        private void Mouse(EventType type, Vector2 point) =>
            _window.SendEvent(new Event { type = type, mousePosition = point, button = 0, clickCount = 1 });

        private sealed class Probe : SplitWindow
        {
            internal YLEditorSplit Split;
            internal bool ReplaceLeft;
            internal Rect CustomButton;
            internal Button RightButton;
            internal int ExternalClicks;
            internal int LeftClicks;
            internal int RightClicks;
            internal string Panes;

            private void CreateGUI()
            {
                var root = rootVisualElement;
                root.Clear();
                YLEditorTheme.Apply(root);
                Split = new YLEditorSplit(this);
                root.Add(Split);
                RightButton = new Button(() => RightClicks++) { text = "默认右栏" };
                Split.Left.Add(new Button(() => LeftClicks++) { text = "默认左栏" });
                Split.Right.Add(RightButton);
            }

            protected override void OnGUI()
            {
                Panes = "";
                Split?.DrawExtensions(DrawGuiLeft, DrawGuiRight);
            }

            protected override void DrawGuiLeft(Rect rect)
            {
                Panes += "L";
                if (!ReplaceLeft)
                {
                    Split.UseLeft();
                    return;
                }

                CustomButton = new Rect(rect.x + 6, rect.y + 4, 140, 20);
                if (GUI.Button(CustomButton, "外部左栏"))
                {
                    ExternalClicks++;
                }
            }

            protected override void DrawGuiRight(Rect rect)
            {
                Panes += "R";
                Split.UseRight();
            }
        }
    }
}
