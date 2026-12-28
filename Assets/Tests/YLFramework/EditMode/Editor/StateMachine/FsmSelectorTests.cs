using System;
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.StateMachine;
using YLFramework.StateMachine;
using Object = UnityEngine.Object;

namespace YLFramework.Tests.Extensions.Behavior
{
    [Category("YL.Module.StateMachine")]
    public sealed class FsmSelectorTests
    {
        private sealed class Host : EditorWindow
        {
        }

        private Host _window;
        private RuntimeFsmController _controller;
        private EditorWindow _previous;

        [SetUp]
        public void Open()
        {
            Assert.That(FsmPreferences.SessionOnly, Is.True, "状态机窗口测试需要会话隔离。");
            _previous = EditorWindow.focusedWindow;
            _controller = ScriptableObject.CreateInstance<RuntimeFsmController>();
            _window = ScriptableObject.CreateInstance<Host>();
            _window.ShowUtility();
            _window.position = new Rect(64, 80, 360, 300);
            _window.Focus();
        }

        [TearDown]
        public void Close()
        {
            if (_window)
            {
                _window.Close();
            }
            if (_controller)
            {
                Undo.ClearUndo(_controller);
                Object.DestroyImmediate(_controller);
            }
            if (_previous)
            {
                _previous.Focus();
            }
        }

        [Test]
        public void TransitionPreviewDistinguishesExistingEdgesWithoutModifyingTheGraph()
        {
            _controller.states.Add(new FsmStateNodeData { name = "A" });
            _controller.states.Add(new FsmStateNodeData { name = "B" });
            _controller.transitions.Add(new FsmTransitionData { fromStateName = "A", toStateName = "B" });
            int dirty = EditorUtility.GetDirtyCount(_controller);
            Assert.That(FsmTransitionFactory.CheckTarget(_controller, "A", "B"),
                Is.EqualTo(FsmTransitionFactory.TargetIssue.Duplicate));
            Assert.That(FsmTransitionFactory.CheckTarget(_controller, "A", "A"),
                Is.EqualTo(FsmTransitionFactory.TargetIssue.Same));
            Assert.That(FsmTransitionFactory.CheckTarget(_controller, "B", "A"),
                Is.EqualTo(FsmTransitionFactory.TargetIssue.None));
            Assert.That(FsmTransitionFactory.CheckTarget(_controller, "Gone", "A"),
                Is.EqualTo(FsmTransitionFactory.TargetIssue.Missing));
            Assert.That(_controller.transitions, Has.Count.EqualTo(1));
            Assert.That(EditorUtility.GetDirtyCount(_controller), Is.EqualTo(dirty));
        }

        [UnityTest]
        public IEnumerator ParameterPanelRequiresSelectionAndSeparatesNameDraftsFromUndo()
        {
            var context = Context.Instance;
            var previous = context.RuntimeFsmController;
            var original = new FsmParameterData { name = "体力", parameterType = ParameterType.Float };
            var second = new FsmParameterData { name = "层数", parameterType = ParameterType.Int };
            var transition = new FsmTransitionData();
            var condition = new FsmConditionData { parameterName = original.name };
            transition.conditions.Add(condition);
            _controller.parameters.Add(original);
            _controller.parameters.Add(second);
            _controller.transitions.Add(transition);
            try
            {
                context.RuntimeFsmController = _controller;
                Assert.That(context.RuntimeFsmController, Is.SameAs(_controller));
                using var layer = new ParamLayer();
                var root = _window.rootVisualElement;
                YLEditorTheme.Apply(root);
                root.Add(layer.Root);
                var list = root.Q<ListView>("fsm-parameter-list");
                var remove = root.Q<Button>("fsm-parameter-remove");
                yield return WaitFor(() => list.GetRootElementForIndex(1)?.worldBound.height > 0);
                Assert.That(remove.enabledInHierarchy, Is.False);
                Assert.That(list.selectedIndex, Is.EqualTo(-1));

                // 分别在两行激活输入，避免连续四击被操作系统合并成同一组。
                var secondRow = list.GetRootElementForIndex(1);
                var discarded = secondRow.Q<TextField>("fsm-parameter-rename");
                DoubleClick(secondRow.Q<Label>("fsm-parameter-name"));
                yield return WaitFor(() => discarded.worldBound.width > 0);
                discarded.value = "已取消";
                Key(discarded, KeyCode.Escape);
                yield return WaitFor(() => discarded.resolvedStyle.display == DisplayStyle.None);
                Assert.That(second.name, Is.EqualTo("层数"));
                Assert.That(original.name, Is.EqualTo("体力"));
                Assert.That(condition.parameterName, Is.EqualTo("体力"));

                var row = list.GetRootElementForIndex(0);
                var field = row.Q<TextField>("fsm-parameter-rename");
                DoubleClick(row.Q<Label>("fsm-parameter-name"));
                yield return WaitFor(() => field.worldBound.width > 0);
                field.value = "耐力";
                Key(field, KeyCode.Return);
                Assert.That(second.name, Is.EqualTo("层数"));
                Assert.That(original.name, Is.EqualTo("耐力"));
                Assert.That(condition.parameterName, Is.EqualTo("耐力"));
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                layer.Refresh(true);
                Assert.That(_controller.parameters[0].name, Is.EqualTo("体力"));
                Assert.That(_controller.transitions[0].conditions[0].parameterName, Is.EqualTo("体力"));
                list.SetSelection(1);
                Assert.That(remove.enabledInHierarchy, Is.True);
                layer.ClearSelection();
                Assert.That(remove.enabledInHierarchy, Is.False);
                list.SetSelection(1);
                Click(remove);
                Assert.That(_controller.parameters.Count, Is.EqualTo(1));
                Assert.That(_controller.parameters[0].name, Is.EqualTo("体力"));
                Assert.That(remove.enabledInHierarchy, Is.False);
            }
            finally
            {
                context.RuntimeFsmController = previous;
            }
        }

        [UnityTest]
        public IEnumerator AddingFirstParameterSelectsItsNameAndExposesTheBoolDefault()
        {
            var context = Context.Instance;
            var previous = context.RuntimeFsmController;
            try
            {
                context.RuntimeFsmController = _controller;
                using var layer = new ParamLayer();
                var root = _window.rootVisualElement;
                YLEditorTheme.Apply(root);
                root.Add(layer.Root);
                var add = root.Q<Button>("fsm-parameter-add");
                var empty = root.Q<Label>("fsm-parameter-empty");
                yield return WaitFor(() => add.worldBound.width > 0 && empty.worldBound.height > 0);
                Assert.That(empty.text, Does.Contain("添加参数"));
                Click(add);
                var menu = root.panel.visualTree.Q("workbench-menu");
                Assert.That(menu, Is.Not.Null);
                var choices = menu.Query<Label>(className: "yl-workbench-menu-caption").ToList();
                CollectionAssert.AreEquivalent(Enum.GetNames(typeof(ParameterType)),
                    choices.ConvertAll(item => item.text));
                var choice = choices.Find(item => item.text == "Bool");
                yield return WaitFor(() => choice.worldBound.height > 0 &&
                    menu.panel?.Pick(choice.worldBound.center) is { } hit && menu.Contains(hit));
                _window.SendEvent(new Event { type = EventType.MouseMove, mousePosition = choice.worldBound.center });
                Click(choice);

                yield return WaitFor(() => root.Q<TextField>("fsm-parameter-rename")?.worldBound.width > 0);
                var field = root.Q<TextField>("fsm-parameter-rename");

                Assert.That(_controller.parameters, Has.Count.EqualTo(1));
                var flag = _controller.parameters[0];
                Assert.That(layer.Selected, Is.SameAs(flag));
                Assert.That(flag.parameterType, Is.EqualTo(ParameterType.Bool));
                Assert.That(field.value, Is.EqualTo(flag.name));
                // ListView 会把焦点报告为自身。从窗口输入，验证文本确实送到已全选的名称框。
                foreach (char ch in "可行动")
                {
                    _window.SendEvent(new Event { type = EventType.KeyDown, character = ch });
                    _window.SendEvent(new Event { type = EventType.KeyUp, character = ch });
                }
                Assert.That(field.value, Is.EqualTo("可行动"));
                _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return });
                _window.SendEvent(new Event { type = EventType.KeyUp, keyCode = KeyCode.Return });
                Assert.That(flag.name, Is.EqualTo("可行动"));
                Assert.That(root.Q<Label>("fsm-parameter-type").text, Is.EqualTo("Bool"));
                var toggle = root.Q<Toggle>("fsm-parameter-value");
                Assert.That(toggle.label, Is.EqualTo("False"));
                toggle.value = true;
                Assert.That(flag.Value, Is.EqualTo(1));
                Assert.That(toggle.label, Is.EqualTo("True"));
            }
            finally
            {
                context.RuntimeFsmController = previous;
            }
        }

        [Test]
        public void RenamingUsesLiveNamesEvenAfterAnInspectorChange()
        {
            var first = FsmParameterFactory.CreateParameter(_controller, ParameterType.Int);
            var second = FsmParameterFactory.CreateParameter(_controller, ParameterType.Float);
            Assert.That(_controller.GetParameterData(first.name), Is.SameAs(first));
            string original = first.name;
            second.name = "Speed";
            LogAssert.Expect(LogType.Error, "参数名称已经存在!");
            FsmParameterFactory.RenameParameter(_controller, first, "Speed");
            Assert.That(first.name, Is.EqualTo(original));
            LogAssert.Expect(LogType.Error, "参数名称不能为空!");
            FsmParameterFactory.RenameParameter(_controller, first, "  ");
            Assert.That(first.name, Is.EqualTo(original));

            first.name = "Speed";
            var condition = new FsmConditionData { parameterName = "Speed" };
            _controller.transitions.Add(new FsmTransitionData { conditions = { condition } });
            FsmParameterFactory.RenameParameter(_controller, first, "Ammo");
            Assert.That(first.name, Is.EqualTo("Ammo"));
            Assert.That(condition.parameterName, Is.EqualTo("Speed"), "修复重名时保留原引用");
            Assert.That(_controller.GetParameterData("Speed"), Is.SameAs(second));
        }

        [UnityTest]
        public IEnumerator PollingLeavesAnActiveNumericDraftIntact()
        {
            var context = Context.Instance;
            var previous = context.RuntimeFsmController;
            try
            {
                var number = FsmParameterFactory.CreateParameter(_controller, ParameterType.Float);
                context.RuntimeFsmController = _controller;
                using var layer = new ParamLayer();
                var root = _window.rootVisualElement;
                root.Add(layer.Root);
                yield return WaitFor(() => root.Q<FloatField>("fsm-parameter-value")?.worldBound.width > 0);
                var field = root.Q<FloatField>("fsm-parameter-value");
                field.Focus();
                field.SelectAll();
                _window.SendEvent(new Event { type = EventType.KeyDown, character = '7' });
                _window.SendEvent(new Event { type = EventType.KeyUp, character = '7' });
                Assert.That(field.text, Is.EqualTo("7"));
                number.Value = 4;
                layer.Refresh(false);
                Assert.That(field.text, Is.EqualTo("7"));
                Assert.That(number.Value, Is.EqualTo(4));
                _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return });
                _window.SendEvent(new Event { type = EventType.KeyUp, keyCode = KeyCode.Return });
                Assert.That(number.Value, Is.EqualTo(7));
                root.Q<Button>("fsm-parameter-add").Focus();
                number.Value = 3.25f;
                layer.Refresh(false);
                Assert.That(field.value, Is.EqualTo(3.25f));
            }
            finally
            {
                context.RuntimeFsmController = previous;
            }
        }

        [UnityTest]
        public IEnumerator TriggerDefaultsShowADashAndAllowClearingAnExistingValueWithUndo()
        {
            var context = Context.Instance;
            var previous = context.RuntimeFsmController;
            _controller.parameters.Add(new FsmParameterData { name = "冲刺", parameterType = ParameterType.Trigger });
            _controller.parameters.Add(new FsmParameterData
            {
                name = "跳跃",
                parameterType = ParameterType.Trigger,
                value = 1
            });
            try
            {
                context.RuntimeFsmController = _controller;
                using var layer = new ParamLayer();
                var root = _window.rootVisualElement;
                YLEditorTheme.Apply(root);
                root.Add(layer.Root);
                var list = root.Q<ListView>("fsm-parameter-list");
                yield return WaitFor(() => list.GetRootElementForIndex(1)?.worldBound.height > 0);
                var idle = list.GetRootElementForIndex(0);
                Assert.That(idle.Q<Label>("fsm-parameter-type").text, Is.EqualTo("Trigger"));
                Assert.That(idle.Q<Label>("fsm-parameter-value").text, Is.EqualTo("—"));
                Assert.That(idle.Q<Toggle>(), Is.Null);
                var legacy = list.GetRootElementForIndex(1);
                var toggle = legacy.Q<Toggle>("fsm-parameter-value");
                Assert.That(toggle.label, Is.EqualTo("True"));
                Assert.That(_controller.parameters[1].Value, Is.EqualTo(1));
                toggle.value = false;
                Assert.That(_controller.parameters[1].Value, Is.Zero);
                Assert.That(legacy.Q<Label>("fsm-parameter-value").text, Is.EqualTo("—"));
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                layer.Refresh(true);
                Assert.That(_controller.parameters[0].Value, Is.Zero);
                Assert.That(_controller.parameters[1].Value, Is.EqualTo(1));
                Assert.That(list.GetRootElementForIndex(1).Q<Toggle>("fsm-parameter-value").value, Is.True);
            }
            finally
            {
                context.RuntimeFsmController = previous;
            }
        }

        [Test]
        public void ParameterPickerRequiresUniqueBindingEvenWhenTypeSearchHidesTheDuplicate()
        {
            var condition = new FsmConditionData { parameterName = "速度" };
            var transition = new FsmTransitionData();
            transition.conditions.Add(condition);
            _controller.transitions.Add(transition);
            _controller.parameters.Add(new FsmParameterData { name = "速度", parameterType = ParameterType.Float });
            var picker = new FsmSelectParamWindow(240, condition, _controller);
            try
            {
                var root = _window.rootVisualElement;
                picker.BuildContent(root);
                var list = root.Q<ListView>("fsm-param-picker-list");
                var search = root.Q<ToolbarSearchField>("fsm-param-picker-search");
                var row = list.makeItem();
                list.bindItem(row, 0);
                var mark = row.Q<YLEditorIcon>("fsm-candidate-current");
                Assert.That(mark.ClassListContains("yl-icon-check"), Is.True);
                Assert.That(mark.style.visibility.value, Is.EqualTo(Visibility.Visible));

                _controller.parameters.Add(new FsmParameterData { name = "速度", parameterType = ParameterType.Int });
                search.value = "Float";
                Assert.That(list.itemsSource.Count, Is.EqualTo(1));
                list.bindItem(row, 0);
                Assert.That(mark.style.visibility.value, Is.EqualTo(Visibility.Hidden));
                Assert.That(condition.parameterName, Is.EqualTo("速度"));
            }
            finally
            {
                picker.OnClose();
            }
        }

        [UnityTest]
        public IEnumerator ParameterPickerSkipsDuplicateBindingsEvenWhenOnlyOneMatchesTheFilter()
        {
            _controller.parameters.Add(new FsmParameterData { name = "速度", parameterType = ParameterType.Int });
            _controller.parameters.Add(new FsmParameterData { name = "速度", parameterType = ParameterType.Float });
            var direction = new FsmParameterData { name = "方向", parameterType = ParameterType.Bool };
            _controller.parameters.Add(direction);
            FsmParameterData applied = null;
            var picker = new FsmSelectParamWindow(240, null, _controller)
            {
                MayApply = () => true,
                AddSelected = parameter => applied = parameter
            };
            try
            {
                var root = _window.rootVisualElement;
                picker.BuildContent(root);
                var list = root.Q<ListView>("fsm-param-picker-list");
                var search = root.Q<ToolbarSearchField>("fsm-param-picker-search");
                yield return WaitFor(() => list.GetRootElementForIndex(2)?.worldBound.height > 0);
                Assert.That(list.selectedIndex, Is.EqualTo(2));
                Click(list.GetRootElementForIndex(0));
                Assert.That(applied, Is.Null);
                Assert.That(list.selectedIndex, Is.EqualTo(2));
                search.Focus();
                search.value = "Float";
                Assert.That(list.itemsSource.Count, Is.EqualTo(1));
                Assert.That(list.selectedIndex, Is.EqualTo(-1));
                Key(search, KeyCode.Return);
                Assert.That(applied, Is.Null);
                _window.SendEvent(new Event { type = EventType.KeyUp, keyCode = KeyCode.Return });
                search.value = "";
                Key(search, KeyCode.UpArrow);
                Assert.That(list.selectedIndex, Is.EqualTo(2));
                Key(search, KeyCode.Return);
                Assert.That(applied, Is.SameAs(direction));
            }
            finally
            {
                picker.OnClose();
            }
        }

        [UnityTest]
        public IEnumerator ParameterPickerShowsActualEnterCandidateAndExplainsReplacement()
        {
            var condition = new FsmConditionData { parameterName = "巡逻速度" };
            var transition = new FsmTransitionData();
            transition.conditions.Add(condition);
            _controller.transitions.Add(transition);
            _controller.parameters.Add(new FsmParameterData { name = "追击速度" });
            _controller.parameters.Add(new FsmParameterData { name = "普通速度" });
            _controller.parameters.Add(new FsmParameterData { name = "巡逻速度" });
            var root = _window.rootVisualElement;
            var picker = new FsmSelectParamWindow(320, condition, _controller);
            picker.BuildContent(root);
            var list = root.Q<ListView>("fsm-param-picker-list");
            var search = root.Q<ToolbarSearchField>("fsm-param-picker-search");
            search.value = "速度";
            yield return WaitFor(() => list.GetRootElementForIndex(2)?.worldBound.height > 0);
            Assert.That(list.selectedIndex, Is.Zero);
            var first = list.GetRootElementForIndex(0);
            var bound = list.GetRootElementForIndex(2);
            Assert.That(first.Q<Label>("fsm-candidate-name").text, Is.EqualTo("追击速度"));
            var candidateMark = first.Q<YLEditorIcon>("fsm-candidate-current");
            var boundMark = bound.Q<YLEditorIcon>("fsm-candidate-current");
            Assert.That(candidateMark.resolvedStyle.visibility, Is.EqualTo(Visibility.Hidden));
            Assert.That(bound.Q<Label>("fsm-candidate-name").text, Is.EqualTo("巡逻速度"));
            Assert.That(boundMark.resolvedStyle.visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(boundMark.resolvedStyle.backgroundImage.texture, Is.Not.Null);
            Assert.That(boundMark.pickingMode, Is.EqualTo(PickingMode.Ignore));
            Assert.That(boundMark.worldBound.width, Is.GreaterThan(0));
            Assert.That(candidateMark.worldBound.width, Is.EqualTo(boundMark.worldBound.width).Within(1));
            Assert.That(condition.parameterName, Is.EqualTo("巡逻速度"));
            _controller.parameters[0] = new FsmParameterData { name = "替代速度" };
            search.Focus();
            _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return });
            Assert.That(condition.parameterName, Is.EqualTo("巡逻速度"));
            Assert.That(root.Q<Label>("fsm-param-issue")?.text, Does.Contain("变化"));
            Assert.That(list.selectedIndex, Is.Zero);
            _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return });
            Assert.That(condition.parameterName, Is.EqualTo("巡逻速度"), "按住回车不能接受刚替换的参数。");
            _window.SendEvent(new Event { type = EventType.KeyUp, keyCode = KeyCode.Return });
            Assert.That(condition.parameterName, Is.EqualTo("巡逻速度"));

            // 使第二行失效，验证刷新时清除旧索引，并恢复隐式首项的方向键语义。
            Key(search, KeyCode.DownArrow);
            Assert.That(list.selectedIndex, Is.Zero);
            Key(search, KeyCode.DownArrow);
            Assert.That(list.selectedIndex, Is.EqualTo(1));
            _controller.parameters.RemoveAt(1);
            _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return });
            Assert.That(list.itemsSource.Count, Is.EqualTo(2));
            Assert.That(list.selectedIndex, Is.Zero);
            Assert.That(condition.parameterName, Is.EqualTo("巡逻速度"));
            _window.SendEvent(new Event { type = EventType.KeyUp, keyCode = KeyCode.Return });
            _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return });
            Assert.That(condition.parameterName, Is.EqualTo("替代速度"));
            picker.OnClose();
        }

        [UnityTest]
        public IEnumerator ParameterPickerChecksCurrentCandidateAndConditionBeforeAssigningTrigger()
        {
            var condition = new FsmConditionData { parameterName = "速度", compareType = CompareType.Greater };
            var group = new GroupCondition();
            group.conditions.Add(condition);
            var transition = new FsmTransitionData();
            transition.groupConditions.Add(group);
            _controller.transitions.Add(transition);
            _controller.parameters.Add(new FsmParameterData { name = "速度" });
            _controller.parameters.Add(new FsmParameterData { name = "完成", parameterType = ParameterType.Trigger });
            var root = _window.rootVisualElement;
            for (int pass = 0; pass < 5; pass++)
            {
                var picker = new FsmSelectParamWindow(320, condition, _controller);
                picker.BuildContent(root);
                var list = root.Q<ListView>("fsm-param-picker-list");
                var search = root.Q<ToolbarSearchField>("fsm-param-picker-search");
                search.value = "完成";
                _window.Focus();
                yield return WaitFor(() => list.GetRootElementForIndex(0)?.worldBound.height > 0);
                Assert.That(list.itemsSource.Count, Is.EqualTo(1));

                // 2022 会按实际焦点路由键盘事件。每次重挂后先在新选框内完成一次导航。
                search.Focus();
                Assert.That(EditorWindow.focusedWindow, Is.SameAs(_window));
                _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.DownArrow });
                Assert.That(list.selectedIndex, Is.Zero, $"第 {pass + 1} 次打开未选中匹配的参数。");
                if (pass == 0)
                {
                    _controller.parameters[1] = new FsmParameterData { name = "完成", parameterType = ParameterType.Trigger };
                }
                else if (pass == 1)
                {
                    group.conditions.Clear();
                }
                else if (pass == 2)
                {
                    picker.MayApply = () => false;
                }
                else if (pass == 3)
                {
                    picker.OnClose();
                }
                Assert.That(EditorWindow.focusedWindow, Is.SameAs(_window));
                _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return });
                if (pass == 1)
                {
                    AssertNotification("条件已变化，请重新选择。");
                    group.conditions.Add(condition);
                }
                if (pass < 4)
                {
                    Assert.That(condition.parameterName, Is.EqualTo("速度"));
                    Assert.That(condition.compareType, Is.EqualTo(CompareType.Greater));
                }
                picker.OnClose();
                root.Clear();
            }
            Assert.That(condition.parameterName, Is.EqualTo("完成"));
            Assert.That(condition.compareType, Is.EqualTo(CompareType.Equal));
            Assert.That(condition.targetValue, Is.EqualTo(1));
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.That(_controller.transitions[0].groupConditions[0].conditions[0].parameterName, Is.EqualTo("速度"));
        }

        [UnityTest]
        public IEnumerator NewGroupWaitsForAConfirmedParameterAndUndoesWithItsFirstCondition()
        {
            var transition = new FsmTransitionData();
            _controller.transitions.Add(transition);
            var trigger = new FsmParameterData { name = "ForceReturn", parameterType = ParameterType.Trigger };
            _controller.parameters.Add(new FsmParameterData { name = "巡逻速度" });
            _controller.parameters.Add(trigger);
            var root = _window.rootVisualElement;
            var originalDirty = EditorUtility.GetDirtyCount(_controller);

            FsmSelectParamWindow OpenPicker()
            {
                var picker = new FsmSelectParamWindow(230, null, _controller)
                {
                    MayApply = () => _controller.transitions.Contains(transition),
                    AddSelected = parameter => FsmConditionFactory.AddSelected(_controller, transition, null,
                        parameter, newGroup: true)
                };
                picker.BuildContent(root);
                return picker;
            }

            var draft = OpenPicker();
            var search = root.Q<ToolbarSearchField>("fsm-param-picker-search");
            yield return WaitFor(() => search.worldBound.width > 0);
            Key(search, KeyCode.Escape);
            Key(search, KeyCode.Return);
            Assert.That(transition.groupConditions, Is.Empty);
            Assert.That(EditorUtility.GetDirtyCount(_controller), Is.EqualTo(originalDirty));
            draft.OnClose();
            root.Clear();

            var picker = OpenPicker();
            var list = root.Q<ListView>("fsm-param-picker-list");
            search = root.Q<ToolbarSearchField>("fsm-param-picker-search");
            foreach (string query in new[] { "触发器", "trIGger", "return" })
            {
                search.value = query;
                yield return WaitFor(() => list.GetRootElementForIndex(0)?.worldBound.height > 0);
                Assert.That(list.itemsSource.Count, Is.EqualTo(1));
                var candidate = list.GetRootElementForIndex(0);
                Assert.That(candidate.Q<Label>("fsm-candidate-name").text, Is.EqualTo(trigger.name));
                Assert.That(candidate.Q<Label>("fsm-candidate-type").text, Is.EqualTo("Trigger"));
                var mark = candidate.Q<YLEditorIcon>("fsm-candidate-current");
                Assert.That(mark.style.visibility.value, Is.EqualTo(Visibility.Hidden));
            }

            // 同名参数的类型发生变化时，按 Enter 只刷新，须再次核对后才可写入。
            trigger.parameterType = ParameterType.Int;
            search.Focus();
            _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return });
            _window.SendEvent(new Event { type = EventType.KeyUp, keyCode = KeyCode.Return });
            Assert.That(transition.groupConditions, Is.Empty);
            Assert.That(root.Q<Label>("fsm-param-issue").text, Does.Contain("变化"));
            Assert.That(EditorUtility.GetDirtyCount(_controller), Is.EqualTo(originalDirty));
            trigger.parameterType = ParameterType.Trigger;
            search.value = "ForceReturn";
            Assert.That(list.selectedIndex, Is.Zero);
            _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return });
            picker.OnClose();
            Assert.That(transition.conditions, Is.Empty);
            Assert.That(transition.groupConditions, Has.Count.EqualTo(1));
            var group = transition.groupConditions[0];
            Assert.That(group.conditions, Has.Count.EqualTo(1));
            Assert.That(group.conditions[0].parameterName, Is.EqualTo(trigger.name));
            Assert.That(group.conditions[0].compareType, Is.EqualTo(CompareType.Equal));
            Assert.That(group.conditions[0].targetValue, Is.EqualTo(1));

            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.That(_controller.transitions[0].groupConditions, Is.Empty);
            Assert.That(_controller.parameters[1].parameterType, Is.EqualTo(ParameterType.Trigger));
        }

        [TestCase(ParameterType.Bool, CompareType.Equal, 0f)]
        [TestCase(ParameterType.Float, CompareType.Greater, 0f)]
        [TestCase(ParameterType.Int, CompareType.Greater, 0f)]
        [TestCase(ParameterType.Trigger, CompareType.Equal, 1f)]
        public void SelectedParameterSetsConditionDefaultsInTheChosenGroup(ParameterType type,
            CompareType comparison, float target)
        {
            var transition = new FsmTransitionData();
            var group = new GroupCondition();
            transition.groupConditions.Add(group);
            _controller.transitions.Add(transition);
            _controller.parameters.Add(new FsmParameterData { name = "首个参数" });
            var parameter = new FsmParameterData { name = "Guard_自定义", parameterType = type, value = 1 };
            _controller.parameters.Add(parameter);

            FsmConditionFactory.AddSelected(_controller, transition, group, parameter, newGroup: false);
            Assert.That(transition.conditions, Is.Empty);
            Assert.That(transition.groupConditions, Has.Count.EqualTo(1));
            Assert.That(group.conditions, Has.Count.EqualTo(1));
            var condition = group.conditions[0];
            Assert.That(condition.parameterName, Is.EqualTo(parameter.name));
            Assert.That(condition.compareType, Is.EqualTo(comparison));
            Assert.That(condition.targetValue, Is.EqualTo(target));
            Assert.That(parameter.value, Is.EqualTo(1));
        }

        [Test]
        public void SelectionRejectsAmbiguousMissingAndInvalidParameters()
        {
            var condition = new FsmConditionData { parameterName = "Speed", targetValue = 7 };
            var transition = new FsmTransitionData();
            transition.conditions.Add(condition);
            _controller.transitions.Add(transition);
            _controller.parameters.Add(new FsmParameterData { name = "Speed" });
            _controller.parameters.Add(new FsmParameterData { name = "Shield" });
            _controller.parameters.Add(new FsmParameterData { name = "Shield" });
            _controller.parameters.Add(new FsmParameterData { name = "Invalid", parameterType = (ParameterType)99 });
            _controller.parameters.Add(new FsmParameterData { name = " " });
            int dirty = EditorUtility.GetDirtyCount(_controller);
            foreach (string name in new[] { "Shield", "Missing", "Invalid", " " })
            {
                FsmSelectParamWindow.Assign(_controller, condition, name);
                Assert.That(condition.parameterName, Is.EqualTo("Speed"));
                Assert.That(condition.targetValue, Is.EqualTo(7));
            }
            Assert.That(EditorUtility.GetDirtyCount(_controller), Is.EqualTo(dirty));
        }

        [TestCase(7f, 0f)]
        [TestCase(1f, 1f)]
        [TestCase(0f, 0f)]
        public void SwitchingToBoolMatchesTheDisplayedValueAndUndoesTheWholeChange(float original, float expected)
        {
            var condition = new FsmConditionData
            {
                parameterName = "速度",
                compareType = CompareType.Greater,
                targetValue = original
            };
            var transition = new FsmTransitionData();
            transition.conditions.Add(condition);
            _controller.transitions.Add(transition);
            _controller.parameters.Add(new FsmParameterData { name = "速度" });
            var flag = new FsmParameterData { name = "着地", parameterType = ParameterType.Bool };
            _controller.parameters.Add(flag);

            FsmSelectParamWindow.Assign(_controller, condition, flag.name, flag);
            Assert.That(condition.parameterName, Is.EqualTo(flag.name));
            Assert.That(condition.compareType, Is.EqualTo(CompareType.Equal));
            Assert.That(condition.targetValue, Is.EqualTo(expected));
            var comparer = FsmCondition.GetCompare(condition.compareType);
            Assert.That(comparer.Matches(flag, condition.targetValue), Is.EqualTo(expected == 0));
            flag.Value = 1;
            Assert.That(comparer.Matches(flag, condition.targetValue), Is.EqualTo(expected == 1));
            flag.Value = 0;

            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            var restored = _controller.transitions[0].conditions[0];
            Assert.That(restored.parameterName, Is.EqualTo("速度"));
            Assert.That(restored.compareType, Is.EqualTo(CompareType.Greater));
            Assert.That(restored.targetValue, Is.EqualTo(original));
        }

        [UnityTest]
        public IEnumerator StatePickerCancelsScriptDraftAndAddsOnlyToTheOriginalNode()
        {
            var node = new FsmStateNodeData { name = "巡逻" };
            _controller.states.Add(node);
            var root = _window.rootVisualElement;
            var picker = new FsmSelectStateWindow(new Rect(0, 0, 320, 300), _controller, node);
            try
            {
                YLEditorTheme.Apply(root);
                root.AddToClassList("yl-reduced-motion");
                picker.BuildContent(root);
                root.RemoveFromClassList("yl-reduced-motion");
                var page = root.Q("fsm-state-picker");
                var form = root.Q("fsm-state-form");
                var list = root.Q<ListView>("fsm-state-picker-list");
                var search = root.Q<ToolbarSearchField>("fsm-state-picker-search");
                search.value = "StateMachinePlayerState";
                yield return WaitFor(() => list.GetRootElementForIndex(0)?.worldBound.height > 0);
                var add = root.Q<Button>("fsm-state-new");
                Click(add);
                var name = root.Q<TextField>("FsmNewStateScriptName");
                bool NameHasFocus() => name.worldBound.width > 0 &&
                    root.focusController.focusedElement is VisualElement focused && (name == focused || name.Contains(focused));
                yield return WaitFor(NameHasFocus);
                var back = root.Q<Button>("fsm-state-back");
                Assert.That(back.contentRect.width, Is.GreaterThanOrEqualTo(24));
                Assert.That(back.worldBound.height, Is.GreaterThanOrEqualTo(25));
                Assert.That(back.worldBound.center.y, Is.EqualTo(back.parent.worldBound.center.y).Within(1f));
                var arrow = back.Q<YLEditorIcon>();
                Assert.That(arrow.ClassListContains("yl-icon-arrow-left"), Is.True);
                Assert.That(back.worldBound.Contains(arrow.worldBound.min), Is.True);
                Assert.That(back.worldBound.Contains(arrow.worldBound.max), Is.True);
                Assert.That(root.panel.Pick(arrow.worldBound.center), Is.SameAs(back));
                Assert.That(form.ClassListContains("yl-input-pointer"), Is.True);
                Assert.That(form.ClassListContains("yl-focus-keyboard"), Is.False);
                Assert.That(form.ClassListContains("yl-reduced-motion"), Is.True);
                name.value = "CancelledFixture";
                _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return });
                var pending = typeof(FsmSelectStateWindow).GetField("_requestedScriptName",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(pending.GetValue(picker), Is.EqualTo(name.value));
                _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Escape });
                Assert.That(pending.GetValue(picker), Is.Null);
                Assert.That(search.value, Is.EqualTo("StateMachinePlayerState"));
                yield return WaitFor(() => list.GetRootElementForIndex(0)?.worldBound.height > 0 &&
                    root.focusController.focusedElement == add);
                Assert.That(root.focusController.focusedElement, Is.SameAs(add));
                Assert.That(page.ClassListContains("yl-focus-keyboard"), Is.True);
                Assert.That(page.ClassListContains("yl-input-pointer"), Is.False);
                Assert.That(page.ClassListContains("yl-reduced-motion"), Is.True);
                Assert.That(list.itemsSource.Count, Is.GreaterThan(0));
                _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return });
                Assert.That(node.stateScripts, Is.Empty, "新建按钮上的回车不能选中已有脚本。");
                yield return WaitFor(NameHasFocus);
                Assert.That(form.ClassListContains("yl-focus-keyboard"), Is.True);
                Assert.That(form.ClassListContains("yl-input-pointer"), Is.False);
                Assert.That(name.value, Is.Empty);
                _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Escape });
                yield return WaitFor(() => list.GetRootElementForIndex(0)?.worldBound.height > 0);
                _controller.states.Remove(node);
                list.Focus();
                Key(list, KeyCode.Return);
                Assert.That(node.stateScripts, Is.Empty);
                AssertNotification("状态已变化，请重新选择。");
                _window.SendEvent(new Event { type = EventType.KeyUp, keyCode = KeyCode.Return });
                _controller.states.Add(node);
                Key(list, KeyCode.Return);
                Assert.That(node.stateScripts.Count, Is.EqualTo(1));
                Assert.That(node.stateScripts[0].className, Does.EndWith(".StateMachinePlayerState"));
                Assert.That(AssetDatabase.GUIDToAssetPath(node.stateScripts[0].guid), Does.EndWith("StateMachinePlayerState.cs"));
            }
            finally
            {
                picker.OnClose();
            }
        }

        [UnityTest]
        public IEnumerator StatePickerRequiresAnotherPressAfterTheSelectedScriptIsLost()
        {
            var node = new FsmStateNodeData { name = "巡逻" };
            _controller.states.Add(node);
            var root = _window.rootVisualElement;
            var picker = new FsmSelectStateWindow(new Rect(0, 0, 320, 300), _controller, node);
            try
            {
                picker.BuildContent(root);
                var list = root.Q<ListView>("fsm-state-picker-list");
                var search = root.Q<ToolbarSearchField>("fsm-state-picker-search");
                search.value = "StateMachinePlayerState";
                yield return WaitFor(() => list.GetRootElementForIndex(0)?.worldBound.height > 0);
                search.Focus();
                Assert.That(list.selectedIndex, Is.Zero);
                // 只让弹窗当前行失效，保留原始脚本资产供重新筛选。
                list.itemsSource[0] = null;
                _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.KeypadEnter });
                Assert.That(node.stateScripts, Is.Empty);
                Assert.That(root.Q<Label>("fsm-state-issue")?.text, Does.Contain("变化"));
                Assert.That(list.selectedIndex, Is.Zero);
                Assert.That(list.selectedItem, Is.InstanceOf<MonoScript>());
                _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.KeypadEnter });
                Assert.That(node.stateScripts, Is.Empty, "按住小键盘回车不能接受刚刷新的脚本。");
                _window.SendEvent(new Event { type = EventType.KeyUp, keyCode = KeyCode.KeypadEnter });
                Assert.That(node.stateScripts, Is.Empty);
                _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.KeypadEnter });
                Assert.That(node.stateScripts, Has.Count.EqualTo(1));
                Assert.That(node.stateScripts[0].className, Does.EndWith(".StateMachinePlayerState"));
            }
            finally
            {
                picker.OnClose();
            }
        }

        private void AssertNotification(string expected)
        {
            var field = typeof(EditorWindow).GetField("m_Notification", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That((field?.GetValue(_window) as GUIContent)?.text, Is.EqualTo(expected));
            _window.RemoveNotification();
        }

        private static IEnumerator WaitFor(Func<bool> ready, [CallerLineNumber] int line = 0)
        {
            double deadline = EditorApplication.timeSinceStartup + 5;
            while (!ready() && EditorApplication.timeSinceStartup < deadline)
            {
                yield return null;
            }
            Assert.That(ready(), Is.True, $"第 {line} 行未能显示参数或选择器控件。");
        }

        private static void Key(VisualElement target, KeyCode key)
        {
            using var evt = KeyDownEvent.GetPooled('\0', key, EventModifiers.None);
            evt.target = target;
            target.SendEvent(evt);
        }

        private void DoubleClick(VisualElement target)
        {
            Click(target);
            Click(target, 2);
        }

        private void Click(VisualElement target, int count = 1)
        {
            var p = target.worldBound.center;
            Assert.That(_window.rootVisualElement.worldBound.Contains(p), Is.True);
            _window.SendEvent(new Event { type = EventType.MouseDown, button = 0, clickCount = count, mousePosition = p });
            _window.SendEvent(new Event { type = EventType.MouseUp, button = 0, clickCount = count, mousePosition = p });
        }
    }
}
