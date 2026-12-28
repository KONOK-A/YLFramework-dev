using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.StateMachine;
using YLFramework.StateMachine;
using YLFramework.Testing.EditorFixtures;
using Object = UnityEngine.Object;

namespace YLFramework.Tests.Extensions.Behavior
{
    [Category("YL.Module.StateMachine")]
    public sealed class FsmDetailsTests
    {
        private RuntimeFsmController _controller;
        private FsmTransitionData _edge;
        private DetailHost _window;
        private ScriptableObject _helper;
        private UnityEditor.Editor _editor;

        private sealed class DetailHost : EditorWindow
        {
        }

        [SetUp]
        public void Open()
        {
            _controller = ScriptableObject.CreateInstance<RuntimeFsmController>();
            _controller.states.Add(new FsmStateNodeData { name = "Idle", isDefaultState = true });
            _controller.states.Add(new FsmStateNodeData { name = "Run" });
            _controller.parameters.Add(new FsmParameterData { name = "Speed", parameterType = ParameterType.Float });
            _edge = new FsmTransitionData { fromStateName = "Idle", toStateName = "Run" };
            _controller.transitions.Add(_edge);
            _window = ScriptableObject.CreateInstance<DetailHost>();
            _window.ShowUtility();
            _window.position = new Rect(50, 50, 280, 560);
            YLEditorTheme.Apply(_window.rootVisualElement);
        }

        [TearDown]
        public void Close()
        {
            if (_editor)
            {
                Object.DestroyImmediate(_editor);
            }
            if (_helper)
            {
                Object.DestroyImmediate(_helper);
            }
            if (_window)
            {
                _window.Close();
            }
            if (_controller)
            {
                Undo.ClearUndo(_controller);
                Object.DestroyImmediate(_controller);
            }
        }

        [UnityTest]
        public IEnumerator StateDraftCommitsToTheOriginalStateAndRejectsAnExternalRename()
        {
            var state = _controller.states[0];
            var helper = ScriptableObject.CreateInstance<FsmStateInspectorHelper>();
            _helper = helper;
            helper.node = state;
            helper.controller = _controller;
            _editor = UnityEditor.Editor.CreateEditor(helper);
            var inspector = (FsmStateInspector)_editor;
            var root = _window.rootVisualElement;
            inspector.BuildDetails(root);
            yield return null;
            var name = root.Q<TextField>("fsm-state-name");
            name.Focus();
            name.value = "Walk";
            Assert.That(state.name, Is.EqualTo("Idle"));
            inspector.RefreshDetails();
            Assert.That(name.value, Is.EqualTo("Walk"));
            inspector.CancelNameEdit();
            Assert.That(name.value, Is.EqualTo("Idle"));
            name.value = "Rest";
            inspector.CommitNameEdit();
            Assert.That(state.name, Is.EqualTo("Rest"));
            Assert.That(_edge.fromStateName, Is.EqualTo("Rest"));
            name.value = "Stale";
            state.name = "External";
            inspector.CommitNameEdit();
            Assert.That(state.name, Is.EqualTo("External"));
            Assert.That(name.value, Is.EqualTo("External"));
            Object.DestroyImmediate(_editor);
            name.value = "Detached";
            name.Blur();
            Assert.That(state.name, Is.EqualTo("External"));
        }

        private FsmTransitionInspector ShowTransition()
        {
            var helper = ScriptableObject.CreateInstance<FsmTransitionInspectorHelper>();
            _helper = helper;
            helper.controller = _controller;
            helper.transition = _edge;
            _editor = UnityEditor.Editor.CreateEditor(helper);
            var inspector = (FsmTransitionInspector)_editor;
            inspector.BuildDetails(_window.rootVisualElement);
            return inspector;
        }

        [UnityTest]
        public IEnumerator MixedConditionsKeepTypedValuesAndOnlyMarkNonemptyGroups()
        {
            var root = _window.rootVisualElement;
            _controller.parameters.Add(new FsmParameterData { name = "Ammo", parameterType = ParameterType.Int });
            _controller.parameters.Add(new FsmParameterData { name = "OnHit", parameterType = ParameterType.Trigger });
            var inspector = ShowTransition();
            Assert.That(root.Q<Toggle>("fsm-transition-auto"), Is.Not.Null);
            Assert.That(root.Q("fsm-add-options"), Is.Null);
            var speed = new FsmConditionData { parameterName = "Speed", compareType = CompareType.Greater, targetValue = 5 };
            var ammo = new FsmConditionData { parameterName = "Ammo", compareType = CompareType.Equal };
            var hit = new FsmConditionData { parameterName = "OnHit", compareType = CompareType.Equal, targetValue = 1 };
            _edge.conditions.Add(speed);
            _edge.conditions.Add(ammo);
            _edge.groupConditions.Add(new GroupCondition());
            _edge.groupConditions.Add(new GroupCondition { conditions = { hit } });
            EditorUtility.SetDirty(_controller);
            inspector.RefreshDetails();
            double deadline = EditorApplication.timeSinceStartup + 2;
            while (root.Query<Button>("fsm-condition-parameter").ToList().Count < 3 &&
                EditorApplication.timeSinceStartup < deadline)
            {
                yield return null;
            }

            var lists = root.Query<ListView>("fsm-conditions").ToList();
            Assert.That(lists.Count, Is.EqualTo(2));
            Assert.That(lists[0].reorderable, Is.True);
            Assert.That(lists[1].reorderable, Is.False);
            Assert.That(root.Query<Label>("fsm-and").ToList().Count(l => l.text == "AND"), Is.EqualTo(1));
            Assert.That(root.Query("fsm-or").ToList().Count, Is.EqualTo(1));
            Assert.That(root.Q("fsm-transition-auto"), Is.Null);
            Assert.That(root.Query("fsm-add-condition").ToList().Count, Is.EqualTo(2));
            Assert.That(root.Q("fsm-add-group"), Is.Not.Null);
            var compare = lists[0].Query<YLEditorMenu.SelectField<CompareType>>().ToList();
            Assert.That(compare[0].Choices.Count, Is.EqualTo(2));
            Assert.That(compare[1].Choices.Count, Is.EqualTo(4));
            compare[1].value = CompareType.NotEqual;
            var number = lists[0].Q<FloatField>("fsm-condition-value");
            Assert.That(number.value, Is.EqualTo(5));
            number.value = 5.5f;
            lists[0].Q<IntegerField>("fsm-condition-value").value = 3;
            Assert.That(lists[1].Q("fsm-condition-value"), Is.Null);
            Assert.That(lists[1].Query<Label>().ToList().Any(l => l.text == "Trigger"), Is.True);
            Assert.That(FsmTransitionBackground.ConditionDetails(_controller, _edge),
                Is.EqualTo("(Speed > 5.5 && Ammo != 3) || OnHit (Trigger)"));
            Assert.That(hit.targetValue, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator InvalidParametersBlockStaleEditsAndRecoverWhenRepaired()
        {
            var condition = new FsmConditionData { parameterName = "Speed", targetValue = 7 };
            _edge.conditions.Add(condition);
            var inspector = ShowTransition();
            var root = _window.rootVisualElement;
            yield return WaitForValue();

            var original = root.Q<FloatField>("fsm-condition-value");
            _controller.parameters.Add(new FsmParameterData { name = "Speed" });
            original.value = 11;
            Assert.That(condition.targetValue, Is.EqualTo(7));
            CheckInvalid("重复");
            _controller.parameters[1] = null;
            CheckInvalid("缺失");
            _controller.parameters[1] = new FsmParameterData { name = "" };
            CheckInvalid("空名称");

            _controller.parameters.RemoveAt(1);
            EditorUtility.SetDirty(_controller);
            inspector.RefreshDetails();
            yield return WaitForValue();
            Assert.That(root.Q<HelpBox>(), Is.Null);
            root.Q<FloatField>("fsm-condition-value").value = 9;
            Assert.That(condition.targetValue, Is.EqualTo(9));

            void CheckInvalid(string reason)
            {
                EditorUtility.SetDirty(_controller);
                inspector.RefreshDetails();
                Assert.That(root.Q<HelpBox>()?.text, Does.Contain(reason));
                Assert.That(root.Q("fsm-condition-value"), Is.Null);
                Assert.That(_edge.conditions.Single(), Is.SameAs(condition));
                Assert.That(condition.targetValue, Is.EqualTo(7));
            }

            IEnumerator WaitForValue()
            {
                for (int i = 0; i < 60 && root.Q<FloatField>("fsm-condition-value") == null; i++)
                {
                    yield return null;
                }
                Assert.That(root.Q<FloatField>("fsm-condition-value"), Is.Not.Null);
            }
        }

        [Test]
        public void LiveComparisonReadsCurrentValueWithoutTriggerSideEffects()
        {
            var speed = _controller.parameters.Single();
            var item = new FsmConditionData
            {
                parameterName = speed.name,
                compareType = CompareType.Greater,
                targetValue = 1.5f
            };
            speed.Value = 1;
            Assert.That(FsmTransitionInspector.MatchesCurrent(speed, item), Is.False);
            speed.Value = 2;
            Assert.That(FsmTransitionInspector.MatchesCurrent(speed, item), Is.True);
            speed.parameterType = ParameterType.Trigger;
            item.compareType = CompareType.Equal;
            item.targetValue = 1;
            speed.Value = 1;
            int changes = 0;
            speed.ValueChanged += () => changes++;
            Assert.That(FsmTransitionInspector.MatchesCurrent(speed, item), Is.True);
            Assert.That(speed.Value, Is.EqualTo(1));
            Assert.That(changes, Is.Zero);
            item.compareType = (CompareType)99;
            Assert.That(FsmTransitionInspector.MatchesCurrent(speed, item), Is.Null);
            Assert.That(FsmTransitionInspector.MatchesCurrent(null, item), Is.Null);
            Assert.That(FsmEditorWindow.IsRuntimePreview(_controller), Is.False);
        }

        [UnityTest]
        public IEnumerator BoolDetailSeparatesTheNameFromTheTargetAndUpdatesTheFullHint()
        {
            var flag = _controller.parameters.Single();
            flag.name = "发现目标";
            flag.parameterType = ParameterType.Bool;
            var condition = new FsmConditionData { parameterName = flag.name, compareType = CompareType.Equal };
            _edge.conditions.Add(condition);
            ShowTransition();
            var root = _window.rootVisualElement;
            double deadline = EditorApplication.timeSinceStartup + 2;
            while (root.Q<Button>("fsm-condition-false") == null && EditorApplication.timeSinceStartup < deadline)
            {
                yield return null;
            }

            var yes = root.Q<Button>("fsm-condition-true");
            var no = root.Q<Button>("fsm-condition-false");
            var selector = root.Q<Button>("fsm-condition-parameter");
            Assert.That(root.Q("fsm-and"), Is.Null);
            Assert.That(root.Q("fsm-transition-auto"), Is.Null);
            var options = root.Q<Button>("fsm-add-options");
            Assert.That(options, Is.Not.Null);
            foreach (var button in new[] { selector, options })
            {
                var arrow = button.Q<YLEditorIcon>(className: "yl-icon-down");
                Assert.That(arrow, Is.Not.Null, button.name);
                Assert.That(arrow.pickingMode, Is.EqualTo(PickingMode.Ignore));
            }
            Assert.That(selector.text, Is.EqualTo(flag.name));
            Assert.That(no.ClassListContains("fsm-active"), Is.True);
            Assert.That(selector.tooltip, Does.Contain("发现目标 == false"));
            Submit(yes);
            Assert.That(condition.targetValue, Is.EqualTo(1));
            Assert.That(yes.ClassListContains("fsm-active"), Is.True);
            Assert.That(no.ClassListContains("fsm-active"), Is.False);
            Assert.That(selector.text, Is.EqualTo(flag.name));
            Assert.That(selector.tooltip, Does.Contain("发现目标 == true"));
            Assert.That(FsmTransitionBackground.ConditionCaption(_controller, _edge), Is.EqualTo("发现目标"));
            Submit(no);
            Assert.That(condition.targetValue, Is.Zero);
            Assert.That(selector.tooltip, Does.Contain("发现目标 == false"));
            Assert.That(FsmTransitionBackground.ConditionCaption(_controller, _edge), Is.EqualTo("!发现目标"));
            Assert.That(condition.parameterName, Is.EqualTo(flag.name));
            Assert.That(flag.Value, Is.Zero);
        }

        [UnityTest]
        public IEnumerator CorrectedLegacyTargetsRestoreTypedControlsWithoutReselecting()
        {
            var ammo = new FsmParameterData { name = "Ammo", parameterType = ParameterType.Int, value = 1 };
            var flag = new FsmParameterData { name = "Ready", parameterType = ParameterType.Bool };
            _controller.AddParameters(ammo);
            _controller.AddParameters(flag);
            var numeric = new FsmConditionData { parameterName = "Speed", targetValue = 1.5f };
            var special = new FsmConditionData
            {
                parameterName = "Ready",
                compareType = CompareType.NotEqual,
                targetValue = 1
            };
            _edge.conditions.Add(numeric);
            _edge.conditions.Add(special);
            FsmSelectParamWindow.Assign(_controller, numeric, ammo.name, ammo);
            FsmConditionFactory.SetComparison(_controller, numeric, CompareType.Equal);
            var inspector = ShowTransition();
            var root = _window.rootVisualElement;
            yield return WaitForRows(() => root.Query<Button>("fsm-condition-parameter").ToList().Count == 2);
            var list = root.Q<ListView>("fsm-conditions");
            var first = list.GetRootElementForIndex(0);
            Assert.That(first.Q<Label>("fsm-current-comparison").text, Is.EqualTo("Ammo == 1.5"));
            Assert.That(FsmTransitionInspector.MatchesCurrent(ammo, numeric), Is.False);
            var field = first.Q<FloatField>("fsm-condition-value");
            Assert.That(field.value, Is.EqualTo(1.5f));
            field.value = 1;
            inspector.RefreshDetails();
            yield return WaitForRows(() => root.Q<IntegerField>("fsm-condition-value") != null);
            list = root.Q<ListView>("fsm-conditions");
            Assert.That(list.GetRootElementForIndex(0).Q<IntegerField>("fsm-condition-value")?.value, Is.EqualTo(1));
            Assert.That(FsmTransitionInspector.MatchesCurrent(ammo, numeric), Is.True);

            var second = list.GetRootElementForIndex(1);
            Assert.That(second.Q<Label>("fsm-current-comparison").text, Is.EqualTo("Ready != 1"));
            second.Q<YLEditorMenu.SelectField<CompareType>>().value = CompareType.Equal;
            inspector.RefreshDetails();
            yield return WaitForRows(() => root.Q<Button>("fsm-condition-true") != null);
            Assert.That(root.Q<Button>("fsm-condition-true")?.ClassListContains("fsm-active"), Is.True);
            Assert.That(root.Q("fsm-current-comparison"), Is.Null);
            Assert.That(special.targetValue, Is.EqualTo(1));

            IEnumerator WaitForRows(System.Func<bool> ready)
            {
                double limit = EditorApplication.timeSinceStartup + 2;
                while (!ready() && EditorApplication.timeSinceStartup < limit)
                {
                    yield return null;
                }
            }
        }

        [UnityTest]
        public IEnumerator MissingGroupsRecoverWithoutReplacingOrCoercingLegacyConditions()
        {
            var condition = new FsmConditionData
            {
                parameterName = "Speed",
                compareType = CompareType.Greater,
                targetValue = 1.5f
            };
            var parameter = _controller.parameters.Single();
            parameter.parameterType = ParameterType.Int;
            _edge.conditions.Add(condition);
            var inspector = ShowTransition();
            var root = _window.rootVisualElement;
            yield return CheckComparison("> 1.5");
            parameter.parameterType = ParameterType.Bool;
            condition.compareType = CompareType.NotEqual;
            condition.targetValue = 1;
            yield return CheckComparison("!= 1");
            parameter.parameterType = ParameterType.Trigger;
            condition.compareType = CompareType.Equal;
            condition.targetValue = 0;
            yield return CheckComparison("== 0");
            var basic = _edge.conditions;
            var extra = _edge.groupConditions;
            _edge.conditions = null;
            CheckMissing();
            Assert.That(_edge.conditions, Is.Null);
            _edge.conditions = basic;
            _edge.groupConditions = null;
            CheckMissing();
            Assert.That(_edge.groupConditions, Is.Null);
            _edge.groupConditions = extra;
            var group = new GroupCondition { conditions = null };
            extra.Add(group);
            CheckMissing();
            Assert.That(group.conditions, Is.Null);
            extra.Clear();
            yield return CheckComparison("== 0");
            Assert.That(root.Q<HelpBox>(), Is.Null);

            IEnumerator CheckComparison(string text)
            {
                var saved = condition.targetValue;
                EditorUtility.SetDirty(_controller);
                inspector.RefreshDetails();
                for (int i = 0; i < 60 && root.Q("fsm-current-comparison") == null; i++)
                {
                    yield return null;
                }
                Assert.That(root.Q<Label>("fsm-current-comparison")?.text, Does.Contain(text));
                Assert.That(_edge.conditions.Single(), Is.SameAs(condition));
                Assert.That(condition.targetValue, Is.EqualTo(saved));
            }

            void CheckMissing()
            {
                EditorUtility.SetDirty(_controller);
                inspector.RefreshDetails();
                Assert.That(root.Q<HelpBox>()?.text, Does.Contain("缺失"));
                Assert.That(root.Q("fsm-condition-value"), Is.Null);
            }
        }

        [UnityTest]
        public IEnumerator ConditionNavigationKeepsTheEditedGroupAndParameterIdentity()
        {
            Assert.That(FsmPreferences.SessionOnly, Is.True);
            Assert.That(EditorWindow.HasOpenInstances<FsmEditorWindow>(), Is.False);
            var snapshot = new GraphSelectionSnapshot();
            var instance = typeof(Context).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic);
            var previousContext = instance.GetValue(null);
            FsmEditorWindow window = null;
            try
            {
                instance.SetValue(null, null);
                GraphSelectionSnapshot.SetHost(0, 0);
                _controller.states.Add(new FsmStateNodeData { name = "Walk" });
                var group = new GroupCondition();
                group.conditions.Add(new FsmConditionData { parameterName = "Speed", targetValue = 1 });
                group.conditions.Add(new FsmConditionData { parameterName = "Speed", targetValue = 2 });
                _edge.groupConditions.Add(group);
                Context.Instance.RuntimeFsmController = _controller;
                window = ScriptableObject.CreateInstance<FsmEditorWindow>();
                window.ShowUtility();
                window.position = new Rect(40, 60, 1040, 640);
                yield return null;
                var root = window.rootVisualElement;
                var graph = root.Q<FsmStateGraphView>();
                graph.SelectTransition(_edge);
                var parameters = root.Q<ListView>("fsm-parameter-list");
                Assert.That(parameters.selectedIndex, Is.EqualTo(-1));

                // 在点击和菜单派发命令之间更改数据。先验同组换位、移除组，再验正常跳转及整条过渡移除。
                for (int pass = 0; pass < 4; pass++)
                {
                    double deadline = EditorApplication.timeSinceStartup + 3;
                    while (root.Q("fsm-condition-more")?.worldBound.width is not > 0 &&
                        EditorApplication.timeSinceStartup < deadline)
                    {
                        yield return null;
                    }

                    var endpoint = root.Q<Button>("fsm-jump-to");
                    Submit(root.Q<Button>("fsm-condition-more"));
                    var menu = root.panel.visualTree.Q("workbench-menu");
                    Assert.That(menu, Is.Not.Null);
                    var jump = menu.Query<Label>(className: "yl-workbench-menu-caption").ToList()
                        .Single(l => l.text == "查看参数");
                    // 菜单的首轮布局可能还在调整位置。只向「查看参数」这一行发出点击。
                    var row = menu.Query<VisualElement>(className: "yl-workbench-menu-row").ToList()
                        .Single(item => item.Contains(jump));
                    bool HitsJump() => jump.worldBound.height > 0 && jump.panel?.Pick(jump.worldBound.center) is { } hit &&
                        (hit == row || row.Contains(hit));
                    while (menu.panel != null && !HitsJump() && EditorApplication.timeSinceStartup < deadline)
                    {
                        yield return null;
                    }
                    Assert.That(jump.panel, Is.Not.Null, $"第 {pass + 1} 次菜单应保持打开");
                    Assert.That(HitsJump(), Is.True, $"第 {pass + 1} 次应命中查看参数");
                    var p = jump.worldBound.center;
                    window.SendEvent(new Event { type = EventType.MouseMove, mousePosition = p });
                    window.SendEvent(new Event { type = EventType.MouseDown, button = 0, clickCount = 1, mousePosition = p });
                    window.SendEvent(new Event { type = EventType.MouseUp, button = 0, clickCount = 1, mousePosition = p });
                    switch (pass)
                    {
                        case 0:
                            group.conditions.Reverse();
                            break;
                        case 1:
                            _edge.groupConditions.Clear();
                            break;
                        case 3:
                            _controller.transitions.Clear();
                            Submit(endpoint);
                            Assert.That(graph.Transition.Selection, Is.SameAs(_edge), "原过渡已移除，禁止跳转");
                            break;
                    }

                    yield return null;
                    yield return null;
                    Assert.That(menu.panel, Is.Null);
                    // 菜单先关闭和恢复焦点，命令再由 UI Toolkit 异步派发。
                    while (pass == 2 && parameters.selectedIndex < 0 && EditorApplication.timeSinceStartup < deadline)
                    {
                        yield return null;
                    }
                    Assert.That(parameters.selectedIndex, Is.EqualTo(pass == 2 ? 0 : -1),
                        $"第 {pass + 1} 次命令只能定位仍在原位置的条件");
                    if (pass == 0)
                    {
                        group.conditions.Reverse();
                    }
                    else if (pass == 1)
                    {
                        _edge.groupConditions.Add(group);
                    }
                    else if (pass == 2)
                    {
                        Submit(root.Q<Button>("fsm-sidebar-details"));
                        _edge.toStateName = "Walk";
                        Submit(endpoint);
                        Assert.That(graph.Transition.Selection, Is.SameAs(_edge), "原终点仍在图中，但过渡已改指其他状态");
                        _edge.toStateName = "Run";
                        Submit(endpoint);
                        Assert.That(graph.GetNode("Run").selected, Is.True);
                        graph.SelectTransition(_edge);
                    }
                }
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                instance.SetValue(null, previousContext);
                snapshot.Restore();
            }
        }

        private static void Submit(Button button)
        {
            Assert.That(button?.panel, Is.Not.Null);
            using var submit = NavigationSubmitEvent.GetPooled();
            submit.target = button;
            button.SendEvent(submit);
        }

        [UnityTest]
        public IEnumerator ReorderedConditionsFollowTheirOwnEdgeAndIgnoreRemovedGroups()
        {
            var previous = new FsmTransitionData { fromStateName = "Run", toStateName = "Idle" };
            _controller.transitions.Insert(0, previous);
            var group = new GroupCondition();
            _edge.groupConditions.Add(group);
            group.conditions.Add(new FsmConditionData { parameterName = "Speed", targetValue = 3 });
            group.conditions.Add(new FsmConditionData { parameterName = "Speed", targetValue = 7 });
            var inspector = ShowTransition();
            var root = _window.rootVisualElement;
            var list = root.Q<ListView>("fsm-conditions");
            for (int i = 0; i < 60 && list.GetRootElementForIndex(0)?.Q<FloatField>() == null; i++)
            {
                yield return null;
            }
            var before = list.GetRootElementForIndex(0).Q<FloatField>("fsm-condition-value");
            Assert.That(before.value, Is.EqualTo(3));
            _controller.transitions.Remove(previous);
            list.viewController.Move(0, 1);
            yield return null;
            inspector.RefreshDetails();
            var live = _controller.transitions.Single();
            Assert.That(((FsmTransitionInspectorHelper)_helper).transition, Is.SameAs(live));
            var moved = live.groupConditions.Single();
            Assert.That(moved.conditions.Select(c => c.targetValue), Is.EqualTo(new float[] { 7, 3 }));
            before.value = 11;
            Assert.That(moved.conditions[1].targetValue, Is.EqualTo(3));

            list = root.Q<ListView>("fsm-conditions");
            for (int i = 0; i < 60 && list.GetRootElementForIndex(0)?.Q<FloatField>() == null; i++)
            {
                yield return null;
            }
            var row = list.GetRootElementForIndex(0);
            var input = row.Q<FloatField>("fsm-condition-value");
            Assert.That(input.value, Is.EqualTo(7));
            input.value = 9;
            Assert.That(moved.conditions[0].targetValue, Is.EqualTo(9));
            live.groupConditions.Clear();
            input.value = 12;
            Assert.That(moved.conditions[0].targetValue, Is.EqualTo(9));
            Assert.That(live.conditions, Is.Empty);
        }
    }
}
