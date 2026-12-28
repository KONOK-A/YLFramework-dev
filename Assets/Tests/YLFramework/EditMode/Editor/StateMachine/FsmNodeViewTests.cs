using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.StateMachine;
using YLFramework.StateMachine;
using YLFramework.Testing.EditorFixtures;

namespace YLFramework.Tests.Extensions.Behavior
{
    [Category("YL.Module.StateMachine")]
    public sealed class FsmNodeViewTests
    {
        private sealed class CanvasHost : EditorWindow
        {
        }

        private static readonly FieldInfo _contextField =
            typeof(Context).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic);
        private GraphSelectionSnapshot _selectionSnapshot;
        private object _previousContext;

        private void IsolateEmptyCanvas()
        {
            _selectionSnapshot = new GraphSelectionSnapshot();
            _previousContext = _contextField.GetValue(null);
            _contextField.SetValue(null, null);
            GraphSelectionSnapshot.SetHost(0, 0);
            FsmPreferences.ControllerGuid = string.Empty;
            Assert.That(Context.Instance.RuntimeFsmController, Is.Null);
        }

        [TearDown]
        public void RestoreCanvasContext()
        {
            if (_selectionSnapshot != null)
            {
                _contextField.SetValue(null, _previousContext);
                _selectionSnapshot.Restore();
                _selectionSnapshot = null;
                _previousContext = null;
            }
        }

        [Test]
        public void CaptionsRepresentTheStoredComparisonWithoutChangingTheDefinition()
        {
            var controller = ScriptableObject.CreateInstance<RuntimeFsmController>();
            try
            {
                var parameter = new FsmParameterData { name = "发现目标", parameterType = ParameterType.Bool };
                controller.AddParameters(parameter);
                var condition = new FsmConditionData
                {
                    parameterName = parameter.name,
                    compareType = CompareType.Equal,
                    targetValue = 1
                };
                var edge = new FsmTransitionData { conditions = { condition } };
                string Caption() => FsmTransitionBackground.ConditionCaption(controller, edge);

                string Details() => FsmTransitionBackground.ConditionDetails(controller, edge);
                Assert.That(Caption(), Is.EqualTo("发现目标"));
                Assert.That(Details(), Is.EqualTo("发现目标 == true"));
                condition.targetValue = 0;
                Assert.That(Caption(), Is.EqualTo("!发现目标"));
                Assert.That(Details(), Is.EqualTo("发现目标 == false"));
                condition.compareType = CompareType.NotEqual;
                condition.targetValue = 1;
                Assert.That(Caption(), Is.EqualTo("发现目标 != 1"));
                parameter.parameterType = ParameterType.Trigger;
                condition.compareType = CompareType.Equal;
                condition.targetValue = 0;
                Assert.That(Caption(), Is.EqualTo("发现目标 == 0"));
                Assert.That(Details(), Is.EqualTo("发现目标 == 0"));
                condition.targetValue = 1;
                Assert.That(Caption(), Is.EqualTo("发现目标"));
                Assert.That(Details(), Is.EqualTo("发现目标 (Trigger)"));
                parameter.parameterType = ParameterType.Int;
                condition.compareType = CompareType.Greater;
                condition.targetValue = 1.5f;
                Assert.That(Caption(), Is.EqualTo("发现目标 > 1.5"));
                Assert.That(Details(), Is.EqualTo("发现目标 > 1.5"));
                Assert.That(condition.targetValue, Is.EqualTo(1.5f));
                controller.parameters.Add(new FsmParameterData { name = parameter.name });
                Assert.That(Caption(), Does.Contain("检查"));
                controller.parameters.RemoveAt(1);
                condition.compareType = (CompareType)42;
                Assert.That(Caption(), Does.Contain("检查"));
                condition.compareType = CompareType.Equal;
                parameter.parameterType = (ParameterType)99;
                Assert.That(Caption(), Is.EqualTo("检查条件"));
                parameter.parameterType = ParameterType.Bool;
                parameter.name = condition.parameterName = " ";
                Assert.That(Caption(), Is.EqualTo("检查条件"));
                parameter.name = condition.parameterName = "目标";
                edge.conditions.Add(new FsmConditionData { parameterName = "已移除" });
                Assert.That(Caption(), Is.EqualTo("检查条件"));
                edge.conditions[1].parameterName = parameter.name;
                Assert.That(Caption(), Is.EqualTo("2 个条件"));
                Assert.That(Details(), Is.EqualTo("目标 == 1.5 && 目标 > 0"));
                edge.conditions = null;
                Assert.That(Caption(), Does.Contain("缺失"));
                Assert.That(Details(), Does.Contain("缺失"));
                Assert.That(edge.conditions, Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(controller);
            }
        }

        [Test]
        public void FullConditionsKeepAndWithinOrAcrossNonEmptyGroups()
        {
            var controller = ScriptableObject.CreateInstance<RuntimeFsmController>();
            try
            {
                controller.AddParameters(new FsmParameterData { name = "HasTarget", parameterType = ParameterType.Bool });
                controller.AddParameters(new FsmParameterData { name = "Speed", parameterType = ParameterType.Float });
                controller.AddParameters(new FsmParameterData { name = "Attack", parameterType = ParameterType.Trigger });
                var edge = new FsmTransitionData { autoSwitch = true };
                edge.groupConditions.Add(new GroupCondition());
                Assert.That(FsmTransitionBackground.ConditionDetails(controller, edge), Is.EqualTo("自动切换"));
                edge.conditions.Add(new FsmConditionData { parameterName = "HasTarget", compareType = CompareType.Equal });
                Assert.That(FsmTransitionBackground.ConditionCaption(controller, edge), Is.EqualTo("!HasTarget"));
                edge.conditions.Add(new FsmConditionData { parameterName = "Speed", compareType = CompareType.Greater, targetValue = 5 });
                var group = new GroupCondition();
                edge.groupConditions.Add(group);
                group.conditions.Add(new FsmConditionData { parameterName = "Attack", compareType = CompareType.Equal, targetValue = 1 });
                Assert.That(FsmTransitionBackground.ConditionCaption(controller, edge), Is.EqualTo("2 组条件"));
                Assert.That(FsmTransitionBackground.ConditionDetails(controller, edge),
                    Is.EqualTo("(HasTarget == false && Speed > 5.0) || Attack (Trigger)"));
                group.conditions[0].parameterName = "Missing";
                Assert.That(FsmTransitionBackground.ConditionDetails(controller, edge), Does.Contain("检查条件"));
            }
            finally
            {
                Object.DestroyImmediate(controller);
            }
        }

        [Test]
        public void EdgeHintUsesAutomaticSwitchOnlyWhileAllGroupsAreEmpty()
        {
            var edge = new FsmTransitionData { autoSwitch = true };
            var group = new GroupCondition();
            edge.groupConditions.Add(group);
            Assert.That(FsmTransitionBackground.DescribeConditions(edge), Is.EqualTo("自动切换"));
            group.conditions.Add(new FsmConditionData { parameterName = "速度" });
            Assert.That(FsmTransitionBackground.DescribeConditions(edge), Does.Contain("附加 1 组").And.Not.Contain("自动切换"));
            edge.groupConditions.Clear();
            edge.conditions.Add(new FsmConditionData { parameterName = "触发" });
            Assert.That(FsmTransitionBackground.DescribeConditions(edge), Is.EqualTo("基础条件 1 项"));
            edge.conditions.Clear();
            edge.autoSwitch = false;
            Assert.That(FsmTransitionBackground.DescribeConditions(edge), Does.Contain("未开启"));
            edge.groupConditions.Add(null);
            Assert.That(FsmTransitionBackground.DescribeConditions(edge), Does.Contain("数据缺失"));
        }

        [Test]
        public void TransitionHighlightsExpireAcrossSlowFramesAndOnlyRestartOnChange()
        {
            var background = new FsmTransitionBackground();
            var first = new FsmTransitionData { fromStateName = "A", toStateName = "B" };
            var second = new FsmTransitionData { fromStateName = "B", toStateName = "A" };
            Assert.That(background.UpdateTransitionHighlight(null, 0), Is.False);
            Assert.That(background.UpdateTransitionHighlight(first, 1), Is.True);
            Assert.That(background.UpdateTransitionHighlight(first, 1.25), Is.True);
            Assert.That(background.UpdateTransitionHighlight(first, 1.5), Is.False);
            Assert.That(background.UpdateTransitionHighlight(first, 10), Is.False);
            Assert.That(background.UpdateTransitionHighlight(second, 10), Is.True);
            Assert.That(background.UpdateTransitionHighlight(second, 20), Is.False);
            Assert.That(background.UpdateTransitionHighlight(null, 20), Is.False);
            Assert.That(background.UpdateTransitionHighlight(second, 21), Is.True);
        }

        [Test]
        public void ExitHighlightStopsOnTimeoutReentryOrLeavingTheLayer()
        {
            var background = new FsmTransitionBackground();
            var state = new FsmStateNodeData { name = "A", parents = new() { "组" } };
            Assert.That(background.GetExitingState(state, "组", 0, out _), Is.Null);
            Assert.That(background.GetExitingState(null, "组", 1, out var start), Is.SameAs(state));
            Assert.That(start, Is.Zero);
            Assert.That(background.GetExitingState(null, "组", 1.25, out var progress), Is.SameAs(state));
            Assert.That(progress, Is.EqualTo(.75f).Within(.001f));
            Assert.That(background.GetExitingState(null, "组", 1.5, out _), Is.Null);
            Assert.That(background.GetExitingState(null, "组", 10, out _), Is.Null);

            Assert.That(background.GetExitingState(state, "组", 11, out _), Is.Null);
            Assert.That(background.GetExitingState(null, "组", 12, out _), Is.SameAs(state));
            Assert.That(background.GetExitingState(state, "组", 12.1, out _), Is.Null);
            Assert.That(background.GetExitingState(null, "其他", 12.2, out _), Is.Null);
            Assert.That(background.GetExitingState(null, "组", 12.3, out _), Is.Null);
        }

        [Test]
        public void OppositeDirectionsSeparateArrowHeadsWithinTheVisibleSegment()
        {
            var left = new Rect(0, 0, 168, 74);
            var right = new Rect(352, 0, 184, 74);
            var forward = new FsmTransitionPath();
            var reverse = new FsmTransitionPath();
            forward.Build(left, right, 1, paired: true, loop: false);
            reverse.Build(right, left, 1, paired: true, loop: false);
            Assert.That(forward.Center.x, Is.EqualTo(260f).Within(.02f));
            Assert.That(reverse.Center.x, Is.EqualTo(260f).Within(.02f));
            Assert.That(forward.Center.y + forward.Radius, Is.LessThan(left.center.y));
            Assert.That(reverse.Center.y - reverse.Radius, Is.GreaterThan(left.center.y));
            Assert.That(forward.Tangent.x, Is.GreaterThan(.99f));
            Assert.That(reverse.Tangent.x, Is.LessThan(-.99f));
            Assert.That(forward.Points[0].x, Is.EqualTo(left.xMax));
            Assert.That(forward.Points[^1].x, Is.EqualTo(right.xMin));
        }

        [Test]
        public void CurveMidpointAndHitUseTheSameArc()
        {
            var path = new FsmTransitionPath();
            var a = new Rect(20, 50, 145, 36);
            var b = new Rect(420, 250, 184, 74);
            path.Build(a, b, 1, paired: false, loop: false);
            Assert.That(path.Points[0], Is.EqualTo(new Vector3(165, 68, 0)));
            Assert.That(path.Points[^1], Is.EqualTo(new Vector3(512, 250, 0)));
            Assert.That(path.Distance(path.Center, 10), Is.LessThan(.01f));
            Assert.That(path.Distance(new Vector2(338.5f, 159), 10), Is.GreaterThan(10));
            Assert.That(path.Tangent.x, Is.Positive);
            Assert.That(path.Tangent.y, Is.Positive);

            float walked = 0;
            for (int i = 1; i < path.Points.Length; i++)
            {
                var current = path.Points[i];
                var last = path.Points[i - 1];
                if (current.x >= path.Center.x)
                {
                    walked += Vector2.Distance(last, path.Center);
                    break;
                }
                walked += Vector2.Distance(last, current);
            }
            Assert.That(walked, Is.EqualTo(path.Length / 2).Within(.1f));
            path.Build(a, a, 1, paired: false, loop: true);
            Assert.That(path.Center.y - path.Radius, Is.GreaterThan(a.yMax));
            Assert.That(path.Distance(path.Center, 10), Is.LessThan(.01f));
            path.Build(a, a, 1, paired: false, loop: false);
            Assert.That(path.Length, Is.Zero);
        }

        [TestCase(20, 0, 40)]
        [TestCase(0, 20, 40)]
        [TestCase(160, 80, 74)]
        [TestCase(100, 40, 40)]
        [TestCase(168, 30, 74)]
        public void OffsetShortEdgesAndTheirArrowsStayOutsideBothCards(int dx, int dy, int height)
        {
            var path = new FsmTransitionPath();
            foreach (float zoom in new[] { .1f, 1f, 3f })
            {
                var a = new Rect(0, 0, 168 * zoom, height * zoom);
                var b = new Rect(new Vector2(dx, dy) * zoom, a.size);
                path.Build(a, b, zoom, paired: true, loop: false);
                var forward = path.Center;
                path.Build(b, a, zoom, paired: true, loop: false);
                Assert.That(Vector2.Distance(forward, path.Center), Is.GreaterThan(2 * path.Radius));
                foreach (var (from, to) in new[] { (a, b), (b, a) })
                {
                    path.Build(from, to, zoom, paired: true, loop: false);
                    foreach (var card in new[] { a, b })
                    {
                        for (int i = 1; i < path.Points.Length - 1; i++)
                        {
                            Assert.That(card.Contains(path.Points[i]), Is.False, $"缩放 {zoom}，第 {i} 个采样点");
                        }
                        var closest = Vector2.Max(card.min, Vector2.Min(card.max, path.Center));
                        Assert.That(Vector2.Distance(path.Center, closest), Is.GreaterThan(path.Radius));
                    }
                }
            }
        }

        [UnityTest]
        public IEnumerator CaptionAndHitAreaDisappearTogether()
        {
            Assert.That(FsmPreferences.SessionOnly, Is.True);
            IsolateEmptyCanvas();
            var controller = ScriptableObject.CreateInstance<RuntimeFsmController>();
            var window = ScriptableObject.CreateInstance<CanvasHost>();
            var context = Context.Instance;
            try
            {
                controller.AddState(new FsmStateNodeData { name = "巡逻", rect = new Rect(0, 80, 200, 40) });
                controller.AddState(new FsmStateNodeData { name = "战斗", rect = new Rect(390, 80, 200, 40) });
                controller.AddTransition(new FsmTransitionData { fromStateName = "巡逻", toStateName = "战斗" });
                controller.AddTransition(new FsmTransitionData { fromStateName = "战斗", toStateName = "巡逻" });
                context.RuntimeFsmController = controller;
                window.ShowUtility();
                window.position = new Rect(30, 70, 680, 380);
                var root = window.rootVisualElement;
                Assert.That(YLEditorTheme.Apply(root), Is.True);
                var graph = new FsmStateGraphView { style = { flexGrow = 1, marginTop = 50 } };
                root.Add(graph);
                graph.UpdateViewTransform(new Vector3(30, 35, 0), Vector3.one);
                var edges = graph.Transition;
                double until = EditorApplication.timeSinceStartup + 3;
                while (EditorApplication.timeSinceStartup < until &&
                       (edges.childCount != 2 || !edges[0].visible || edges[0].layout.x <= 0 ||
                           edges.Paths.Count != 2 || edges.Paths[0].CaptionBounds.width <= 0))
                {
                    window.Repaint();
                    yield return null;
                }

                Assert.That(edges.childCount, Is.EqualTo(2));
                Assert.That(edges[0].visible, Is.True);
                var path = edges.Paths[0];
                var caption = edges[0].worldBound.center;
                Assert.That(Vector2.Distance(caption, edges.LocalToWorld(path.CaptionBounds.center)), Is.LessThan(1),
                    $"实际文字 {edges[0].layout}，目标 {path.CaptionBounds}");
                Assert.That(edges.FindClosestTransition(caption), Is.Null, "文字不扩大公开近线查询的距离。");
                Assert.That(edges[0].worldBound.Overlaps(edges[1].worldBound), Is.False);

                Assert.That(edges.HitVisibleTransition(caption), Is.SameAs(path.Edge));
                var patrol = graph.GetNode("巡逻");
                graph.AddToSelection(patrol);
                graph.SelectTransition(path.Edge);
                Assert.That(graph.selection, Is.Empty);
                Assert.That(edges.Selection, Is.SameAs(path.Edge));
                graph.ReturnFromTransition();
                Assert.That(graph.selection, Is.EquivalentTo(new[] { patrol }));
                Assert.That(edges.Selection, Is.Null);
                edges.SetPointerPosition(caption);
                Assert.That(edges.Hovered, Is.SameAs(path.Edge));
                Assert.That(edges.CloseTransition, Is.Null);

                edges.ShowConditions = false;
                Assert.That(edges.Hovered, Is.Null);
                Assert.That(edges.HitVisibleTransition(caption), Is.Null);
                Assert.That(patrol.ClassListContains("yl-fsm-related"), Is.False);
                Assert.That(path.CaptionBounds, Is.EqualTo(Rect.zero));
                Assert.That(edges.FindClosestTransition(edges.LocalToWorld(path.Center)), Is.SameAs(path.Edge));
                edges.ShowConditions = true;
                until = EditorApplication.timeSinceStartup + 2;
                while (EditorApplication.timeSinceStartup < until && edges.Hovered == null)
                {
                    window.Repaint();
                    yield return null;
                }
                Assert.That(edges.HitVisibleTransition(caption), Is.SameAs(path.Edge));
                Assert.That(edges.Hovered, Is.SameAs(path.Edge), "恢复条件文字后，静止指针也应恢复联动。");
                Assert.That(patrol.ClassListContains("yl-fsm-related"), Is.True);
                Assert.That(FsmTransitionPath.Crosses(new Rect(2, 4, 20, 20), new Vector2(0, 14),
                    new Vector2(35, 14)), Is.True, "交叉线穿过候选文字框时须隐藏文字。");

                // 基础条件增删会立即保存。两次绘制可能读到同一脏计数，仍需更新屏幕上的文字。
                controller.parameters.Add(new FsmParameterData { name = "Seen", parameterType = ParameterType.Bool });
                var item = new FsmConditionData { parameterName = "Seen", compareType = CompareType.Equal };
                path.Edge.conditions.Add(item);
                yield return ExpectCaption("!Seen");
                var other = new FsmConditionData { parameterName = "Seen", compareType = CompareType.Equal, targetValue = 1 };
                path.Edge.groupConditions.Add(new GroupCondition { conditions = { other } });
                yield return ExpectCaption("2 组条件");
                path.Edge.conditions.Clear();
                yield return ExpectCaption("Seen");

                IEnumerator ExpectCaption(string expected)
                {
                    double deadline = EditorApplication.timeSinceStartup + 2;
                    while (EditorApplication.timeSinceStartup < deadline &&
                        (path.CaptionLabel?.text != expected || !path.CaptionLabel.visible))
                    {
                        window.Repaint();
                        yield return null;
                    }
                    Assert.That(path.CaptionLabel?.text, Is.EqualTo(expected));
                    Assert.That(path.CaptionLabel.visible, Is.True);
                }
            }
            finally
            {
                window.Close();
                context.RuntimeFsmController = null;
                Object.DestroyImmediate(controller);
            }
        }

        [UnityTest]
        public IEnumerator CrossingDirectionMarkersPickTheTopmostArrow()
        {
            Assert.That(FsmPreferences.SessionOnly, Is.True);
            IsolateEmptyCanvas();
            var controller = ScriptableObject.CreateInstance<RuntimeFsmController>();
            var window = ScriptableObject.CreateInstance<CanvasHost>();
            try
            {
                Add("左", 0, 180);
                Add("右", 460, 180);
                Add("上", 230, 0);
                Add("下", 230, 360);
                var right = new FsmTransitionData { fromStateName = "左", toStateName = "右" };
                var down = new FsmTransitionData { fromStateName = "上", toStateName = "下" };
                controller.AddTransition(right);
                controller.AddTransition(down);
                Context.Instance.RuntimeFsmController = controller;
                window.ShowUtility();
                window.position = new Rect(30, 70, 760, 500);
                var graph = new FsmStateGraphView { style = { flexGrow = 1 } };
                window.rootVisualElement.Add(graph);
                graph.UpdateViewTransform(new Vector3(40, 40, 0), Vector3.one);
                yield return null;
                yield return null;

                var edges = graph.Transition;
                var center = (graph.GetNode("左").BodyBounds.center + graph.GetNode("右").BodyBounds.center) / 2;
                edges.SetPointerPosition(center);
                Assert.That(Vector2.Distance(edges.Paths[0].Center, edges.Paths[1].Center), Is.LessThan(1));
                Assert.That(edges.Hovered, Is.SameAs(down));
                Assert.That(edges.HitVisibleTransition(center), Is.SameAs(down));
                Assert.That(edges.HitVisibleTransition(center + Vector2.left * 60), Is.SameAs(right));

                void Add(string name, float x, float y)
                {
                    controller.AddState(new FsmStateNodeData { name = name, rect = new Rect(x, y, 200, 40) });
                }
            }
            finally
            {
                window.Close();
                Context.Instance.RuntimeFsmController = null;
                Object.DestroyImmediate(controller);
            }
        }

        [UnityTest]
        public IEnumerator ShortPairedEdgesKeepTheirOwnHitPathAtMinimumZoom()
        {
            Assert.That(FsmPreferences.SessionOnly, Is.True);
            var context = Context.Instance;
            var previous = context.RuntimeFsmController;
            var controller = ScriptableObject.CreateInstance<RuntimeFsmController>();
            var window = ScriptableObject.CreateInstance<CanvasHost>();
            try
            {
                controller.states.Add(new FsmStateNodeData { name = "A", rect = new Rect(0, 0, 200, 40) });
                controller.states.Add(new FsmStateNodeData { name = "B", rect = new Rect(220, 0, 200, 40) });
                var forward = new FsmTransitionData { fromStateName = "A", toStateName = "B" };
                var reverse = new FsmTransitionData { fromStateName = "B", toStateName = "A" };
                controller.transitions.Add(forward);
                controller.transitions.Add(reverse);
                controller.states.Add(new FsmStateNodeData { name = "C", rect = new Rect(600, 0, 200, 40) });
                controller.states.Add(new FsmStateNodeData { name = "D", rect = new Rect(600, 60, 200, 40) });
                var down = new FsmTransitionData { fromStateName = "C", toStateName = "D" };
                var up = new FsmTransitionData { fromStateName = "D", toStateName = "C" };
                controller.transitions.Add(down);
                controller.transitions.Add(up);
                context.RuntimeFsmController = controller;
                Assert.That(context.RuntimeFsmController, Is.SameAs(controller));
                window.ShowUtility();
                window.position = new Rect(50, 80, 520, 300);
                var root = window.rootVisualElement;
                Assert.That(YLEditorTheme.Apply(root), Is.True);
                var graph = new FsmStateGraphView { style = { flexGrow = 1 } };
                root.Add(graph);
                graph.UpdateViewTransform(new Vector3(140, 100, 0), new Vector3(.1f, .1f, 1));
                for (int frame = 0; frame < 5; frame++)
                {
                    window.Repaint();
                    yield return null;
                }

                var edges = graph.Transition;
                var a = graph.GetNode("A").BodyBounds;
                var b = graph.GetNode("B").BodyBounds;
                Assert.That(b.xMin - a.xMax, Is.EqualTo(5.2f).Within(.25f));
                CheckHorizontal(a, b);

                // 同时保留仅两点间距的最小缩放场景。
                var node = graph.GetNode("B");
                node.Data.rect = new Rect(188, 0, 200, 40);
                node.PlaceFromData();
                yield return null;
                yield return null;
                b = node.BodyBounds;
                Assert.That(b.xMin - a.xMax, Is.EqualTo(2).Within(.25f));
                CheckHorizontal(a, b);
                var c = graph.GetNode("C").BodyBounds;
                var d = graph.GetNode("D").BodyBounds;
                var vertical = (c.center + d.center) * .5f;
                float side = c.width * .5f + 7;
                Assert.That(edges.FindClosestTransition(vertical - Vector2.right * side), Is.SameAs(down));
                Assert.That(edges.FindClosestTransition(vertical + Vector2.right * side), Is.SameAs(up));
                Assert.That(edges.FindClosestTransition(vertical - Vector2.right * (side + 9.7f)), Is.SameAs(down));
                Assert.That(edges.FindClosestTransition(vertical + Vector2.right * (side + 10.2f)), Is.Null);

                // 长边在远景下也必须保留两个分离的方向标，不能由后绘制的一侧垄断两个圆心。
                node.Data.rect = new Rect(400, 0, 200, 40);
                node.PlaceFromData();
                yield return null;
                yield return null;
                edges.SetPointerPosition(vertical);
                var first = edges.Paths[0];
                var second = edges.Paths[1];
                Assert.That(Vector2.Distance(first.Center, second.Center), Is.GreaterThan(first.Radius + second.Radius));
                Assert.That(edges.HitVisibleTransition(edges.LocalToWorld(first.Center)), Is.SameAs(forward));
                Assert.That(edges.HitVisibleTransition(edges.LocalToWorld(second.Center)), Is.SameAs(reverse));

                void CheckHorizontal(Rect left, Rect right)
                {
                    var mid = (left.center + right.center) * .5f;
                    float offset = left.height * .5f + 7;
                    foreach (int sign in new[] { -1, 1 })
                    {
                        var expected = sign < 0 ? forward : reverse;
                        var axis = Vector2.up * sign;
                        Assert.That(edges.FindClosestTransition(mid + axis * offset), Is.SameAs(expected));
                        Assert.That(edges.FindClosestTransition(mid + axis * (offset + 9.7f)), Is.SameAs(expected));
                        Assert.That(edges.FindClosestTransition(mid + axis * (offset + 10.2f)), Is.Null);
                    }
                    Assert.That(edges.FindClosestTransition(mid - Vector2.right * 4f), Is.Null, "节点优先。");
                }
            }
            finally
            {
                window.Close();
                context.RuntimeFsmController = previous;
                Object.DestroyImmediate(controller);
            }
        }

        [TestCase("A")]
        [TestCase("B")]
        [TestCase("")]
        [TestCase(null)]
        public void InvalidNodesCannotPoisonTheIndexOrCreateAnEdgeOnRetry(string extraName)
        {
            Assert.That(FsmPreferences.SessionOnly, Is.True);
            var context = Context.Instance;
            var previous = context.RuntimeFsmController;
            var controller = ScriptableObject.CreateInstance<RuntimeFsmController>();
            try
            {
                controller.states.Add(new FsmStateNodeData { name = "A" });
                controller.states.Add(new FsmStateNodeData { name = "B" });
                controller.states.Add(extraName == null ? null : new FsmStateNodeData { name = extraName });
                context.RuntimeFsmController = controller;
                Assert.That(context.RuntimeFsmController, Is.SameAs(controller));
                var graph = new FsmStateGraphView();
                int dirty = EditorUtility.GetDirtyCount(controller);
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    graph.StartMakeTransition(graph.GetNode("A"));
                    Assert.That(graph.IsMakingTransition, Is.True);
                    graph.HoverNode = graph.GetNode("B");
                    Assert.That(graph.Transition.PreviewHint(), Does.Contain("检查").And.Contain("Esc"));
                    graph.StopMakeTransition(graph.HoverNode);
                    Assert.That(graph.IsMakingTransition, Is.False);
                    Assert.That(controller.transitions, Is.Empty);
                    Assert.That(EditorUtility.GetDirtyCount(controller), Is.EqualTo(dirty));
                }

                // 修复原始列表后首次索引应读到新对象，不能误用预览填到一半的旧映射。
                controller.states.RemoveAt(2);
                controller.states[0] = new FsmStateNodeData { name = "A" };
                Assert.That(controller.GetStateNodeData("A"), Is.SameAs(controller.states[0]));
                graph.StartMakeTransition(graph.GetNode("B"));
                graph.HoverNode = graph.GetNode("A");
                Assert.That(graph.Transition.PreviewHint(), Does.Contain("已变化"));
                graph.StopMakeTransition(graph.HoverNode);
                Assert.That(controller.transitions, Is.Empty);
                Assert.That(EditorUtility.GetDirtyCount(controller), Is.EqualTo(dirty));
            }
            finally
            {
                context.RuntimeFsmController = previous;
                Undo.ClearUndo(controller);
                Object.DestroyImmediate(controller);
            }
        }

        [Test]
        public void NodeRolesStayLegibleWhenSelectedAndRunning()
        {
            Assert.That(FsmPreferences.SessionOnly, Is.True);
            IsolateEmptyCanvas();
            var controller = ScriptableObject.CreateInstance<RuntimeFsmController>();
            var context = Context.Instance;
            try
            {
                var parent = new FsmStateNodeData { name = "战斗", isDefaultState = true, isSubStateMachine = true };
                var chase = new FsmStateNodeData { name = "追击", parents = new() { parent.name }, isDefaultState = true };
                var guard = new FsmStateNodeData { name = "警戒", parents = new() { parent.name } };
                controller.AddState(parent);
                controller.AddState(chase);
                controller.AddState(guard);
                context.RuntimeFsmController = controller;
                var node = new FsmStateGraphView().GetNode(parent.name);
                var detail = node.Q<Label>("fsm-node-detail");
                Assert.That(detail.text, Is.EqualTo("追击"));
                Assert.That(detail.enableRichText, Is.False);
                node.SetRunning(true);
                node.AddToClassList("yl-fsm-selected");
                Assert.That(node.tooltip, Does.Contain("默认").And.Contain("运行中").And.Contain("追击"));
                Assert.That(node.Q<Button>("fsm-node-enter"), Is.Not.Null);

                guard.isDefaultState = true;
                node.RefreshLabel();
                Assert.That(detail.text, Does.Contain("冲突"));
                chase.isDefaultState = false;
                node.RefreshLabel();
                Assert.That(detail.text, Is.EqualTo("警戒"));
                guard.isDefaultState = false;
                node.RefreshLabel();
                Assert.That(detail.text, Is.EqualTo("未设置默认状态"));
                Assert.That(node.tooltip, Does.Not.Contain("追击"));
                Assert.That(controller.states.Count, Is.EqualTo(3));
            }
            finally
            {
                context.RuntimeFsmController = null;
                Object.DestroyImmediate(controller);
            }
        }

        [Test]
        public void NestedDefaultKeepsItsRoleInTheHintInsteadOfAnotherCaption()
        {
            Assert.That(FsmPreferences.SessionOnly, Is.True);
            var data = new FsmStateNodeData { name = "守卫", isDefaultState = true, isSubStateMachine = true };
            var node = new FsmNodeView(data, new FsmStateGraphView());
            node.SetRunning(true);
            Assert.That(node.tooltip, Does.Contain("守卫").And.Contain("默认").And.Contain("子状态机").And.Contain("运行中"));
            Assert.That(node.Q<Label>("fsm-node-kind"), Is.Null);
            node.RefreshFromData(new FsmStateNodeData { name = "巡逻", rect = data.rect });
            node.SetRunning(false);
            Assert.That(node.tooltip, Is.Null.Or.Empty, "完整显示的普通短名无需原样重复。");
        }

        [UnityTest]
        public IEnumerator VisualBoundsPreserveLegacyAnchorAndUndo()
        {
            Assert.That(FsmPreferences.SessionOnly, Is.True);
            IsolateEmptyCanvas();
            var controller = ScriptableObject.CreateInstance<RuntimeFsmController>();
            var window = ScriptableObject.CreateInstance<CanvasHost>();
            var context = Context.Instance;
            try
            {
                var legacy = new Rect(-37, 55, 170, 33);
                controller.AddState(new FsmStateNodeData { name = "巡逻", rect = legacy, isDefaultState = true });
                controller.AddState(new FsmStateNodeData { name = "战斗", rect = new Rect(-37, 115, 200, 40) });
                context.RuntimeFsmController = controller;
                int version = EditorUtility.GetDirtyCount(controller);
                window.ShowUtility();
                window.position = new Rect(50, 80, 540, 300);
                var graph = new FsmStateGraphView { style = { flexGrow = 1 } };
                window.rootVisualElement.Add(graph);
                graph.UpdateViewTransform(new Vector3(140, 60, 0), Vector3.one);
                yield return null;
                yield return null;
                var patrol = graph.GetNode("巡逻");
                var combat = graph.GetNode("战斗");
                Assert.That(patrol.BodyBounds.Overlaps(combat.BodyBounds), Is.False);
                Assert.That(patrol.BodyBounds.height, Is.LessThanOrEqualTo(41));
                graph.AddToSelection(patrol);
                graph.RefreshNodesAfterUndo();
                Assert.That(patrol.Data.rect, Is.EqualTo(legacy));
                Assert.That(EditorUtility.GetDirtyCount(controller), Is.EqualTo(version));

                Undo.IncrementCurrentGroup();
                combat.SetPosition(new Rect(211, 115, 100, 70));
                Undo.FlushUndoRecordObjects();
                yield return null;
                yield return null;
                Assert.That(combat.Data.rect, Is.EqualTo(new Rect(200, 100, 200, 40)));
                Assert.That(patrol.BodyBounds.height, Is.EqualTo(74).Within(1));
                var center = patrol.BodyBounds.center;
                var anchor = graph.contentViewContainer.WorldToLocal(center);
                Assert.That(Vector2.Distance(anchor, legacy.position + new Vector2(100, 20)), Is.LessThan(1f));
                Assert.That(graph.FindNodeAt(center + Vector2.up * 32), Is.SameAs(patrol));
                Assert.That(graph.FindNodeAt(center - Vector2.up * 32), Is.SameAs(patrol));
                Assert.That(graph.FindNodeAt(center + Vector2.right * 95), Is.Null);
                Assert.That(patrol.Overlaps(new Rect(100, -10, -5, 2)), Is.True);
                Assert.That(patrol.Overlaps(new Rect(2, 10, 4, 4)), Is.False);

                Undo.PerformUndo();
                graph.RefreshNodesAfterUndo();
                yield return null;
                Assert.That(graph.GetNode("巡逻").Data.rect, Is.EqualTo(legacy));
                Assert.That(graph.GetNode("战斗").Data.rect, Is.EqualTo(new Rect(-37, 115, 200, 40)));
                Undo.PerformRedo();
                graph.RefreshNodesAfterUndo();
                Assert.That(graph.GetNode("战斗").Data.rect, Is.EqualTo(new Rect(200, 100, 200, 40)));
                Assert.That(FsmNodeView.SnapToGrid(new Rect(-39, 39, 0, 0)), Is.EqualTo(new Rect(-20, 20, 200, 40)));

                // SelectionDragger 取消时只会回传图上的逻辑槽，旧数据可能有自己的宽高和非网格坐标。
                yield return null;
                patrol = graph.GetNode("巡逻");
                graph.ClearSelection();
                graph.AddToSelection(patrol);
                graph.Focus();
                var originalLayout = patrol.GetPosition();
                var start = patrol.BodyBounds.center;
                var delta = new Vector2(61, 43);
                window.SendEvent(new Event { type = EventType.MouseDown, button = 0, clickCount = 1, mousePosition = start });
                window.SendEvent(new Event { type = EventType.MouseDrag, button = 0, mousePosition = start + delta, delta = delta });
                Assert.That(patrol.Data.rect, Is.Not.EqualTo(legacy));
                window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Escape });
                window.SendEvent(new Event { type = EventType.MouseUp, button = 0, mousePosition = start + delta });
                Assert.That(patrol.Data.rect, Is.EqualTo(legacy));
                yield return null;
                Assert.That(patrol.GetPosition(), Is.EqualTo(originalLayout));
            }
            finally
            {
                window.Close();
                context.RuntimeFsmController = null;
                Undo.ClearUndo(controller);
                Object.DestroyImmediate(controller);
            }
        }

        [Test]
        public void NewStateLeavesRoomForVisibleCards()
        {
            var center = new Rect(60, 80, 200, 40);
            var list = new System.Collections.Generic.List<FsmStateNodeData>
            {
                new() { name = "已有节点", rect = new Rect(60, 80, 140, 27) }
            };
            var created = FsmStateGraphView.FindFreeNodeRect(center, list);
            Assert.That(created.size, Is.EqualTo(center.size));
            Assert.That(created.x % FsmNodeView.GridSize, Is.Zero);
            Assert.That(created.y % FsmNodeView.GridSize, Is.Zero);
            Assert.That(FsmNodeView.VisualRect(created, FsmNodeView.NestedSize).Overlaps(
                FsmNodeView.VisualRect(list[0].rect, FsmNodeView.StateSize)), Is.False);
            Assert.That(list[0].rect, Is.EqualTo(new Rect(60, 80, 140, 27)));
        }

        [UnityTest]
        public IEnumerator InspectingAChildFromItsParentKeepsTheLabelAndViewportInSync()
        {
            Assert.That(FsmPreferences.SessionOnly, Is.True);
            IsolateEmptyCanvas();
            var controller = ScriptableObject.CreateInstance<RuntimeFsmController>();
            var window = ScriptableObject.CreateInstance<CanvasHost>();
            var helper = ScriptableObject.CreateInstance<FsmStateInspectorHelper>();
            FsmStateInspector inspector = null;
            try
            {
                var parent = new FsmStateNodeData
                {
                    name = "战斗",
                    isSubStateMachine = true,
                    rect = new Rect(30, 50, 200, 40)
                };
                var child = new FsmStateNodeData
                {
                    name = "追击",
                    parents = new() { parent.name },
                    isDefaultState = true,
                    rect = new Rect(5000, 5000, 200, 40)
                };
                controller.AddState(parent);
                controller.AddState(child);
                Context.Instance.RuntimeFsmController = controller;
                window.ShowUtility();
                window.position = new Rect(50, 80, 680, 400);
                var graph = new FsmStateGraphView { style = { flexGrow = 1 } };
                window.rootVisualElement.Add(graph);
                graph.UpdateViewTransform(Vector3.zero, Vector3.one);
                yield return null;
                yield return null;

                // Inspector 保留子状态的代理，图上只显示父层。
                var node = graph.GetNode(parent.name);
                helper.controller = controller;
                helper.grap = graph;
                helper.node = child;
                inspector = (FsmStateInspector)UnityEditor.Editor.CreateEditor(helper);
                var fields = new VisualElement { style = { position = Position.Absolute, width = 250 } };
                window.rootVisualElement.Add(fields);
                inspector.BuildDetails(fields);
                fields.Q<TextField>("fsm-state-name").value = "追踪";
                inspector.CommitNameEdit();
                Assert.That(child.name, Is.EqualTo("追踪"));
                Assert.That(node.Q<Label>("fsm-node-detail").text, Is.EqualTo("追踪"));
                Assert.That(node.tooltip, Does.Contain("追踪"));
                fields.RemoveFromHierarchy();

                graph.EnterLayer(node, child);
                yield return WaitForCenter(child);
                Assert.That(graph.GetNode(child.name).selected, Is.True);
                Assert.That(child.rect, Is.EqualTo(new Rect(5000, 5000, 200, 40)));
                graph.ReturnToLayer(0);
                yield return WaitForCenter(parent);
                Assert.That(parent.rect, Is.EqualTo(new Rect(30, 50, 200, 40)));

                IEnumerator WaitForCenter(FsmStateNodeData state)
                {
                    var target = graph.GetNode(state.name);
                    Assert.That(target.Data, Is.SameAs(state));
                    double deadline = EditorApplication.timeSinceStartup + 2;
                    do
                    {
                        yield return null;
                    }
                    while (EditorApplication.timeSinceStartup < deadline &&
                        Vector2.Distance(target.BodyBounds.center, graph.worldBound.center) > 2);
                    Assert.That(Vector2.Distance(target.BodyBounds.center, graph.worldBound.center), Is.LessThan(2));
                    Assert.That(graph.scale, Is.EqualTo(1).Within(.01f));
                }
            }
            finally
            {
                Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(helper);
                window.Close();
                Context.Instance.RuntimeFsmController = null;
                Undo.ClearUndo(controller);
                Object.DestroyImmediate(controller);
            }
        }

        [UnityTest]
        public IEnumerator CardTooltipCoversBothRowsAndEnterNavigatesFromKeyboardFocus()
        {
            Assert.That(FsmPreferences.SessionOnly, Is.True);
            IsolateEmptyCanvas();
            var window = ScriptableObject.CreateInstance<CanvasHost>();
            var controller = ScriptableObject.CreateInstance<RuntimeFsmController>();
            var context = Context.Instance;
            try
            {
                var parent = new FsmStateNodeData
                {
                    name = "战斗",
                    rect = new Rect(60, 60, 200, 40),
                    isSubStateMachine = true
                };
                controller.AddState(parent);
                controller.AddState(new FsmStateNodeData
                {
                    name = "追击",
                    parents = new() { parent.name },
                    rect = parent.rect,
                    isDefaultState = true
                });
                context.RuntimeFsmController = controller;
                window.ShowUtility();
                window.position = new Rect(50, 80, 520, 300);
                var graph = new FsmStateGraphView { style = { flexGrow = 1 } };
                window.rootVisualElement.Add(graph);
                graph.UpdateViewTransform(Vector3.zero, Vector3.one);
                yield return null;
                yield return null;
                var node = graph.GetNode(parent.name);
                using (var hint = TooltipEvent.GetPooled())
                {
                    hint.target = node;
                    node.SendEvent(hint);
                    Assert.That(hint.tooltip, Does.Contain("追击"));
                    Assert.That(hint.rect, Is.EqualTo(node.BodyBounds));
                }

                graph.AddToSelection(node);
                graph.UpdateViewTransform(new Vector3(250, 130, 0), Vector3.one);
                yield return WaitForLayout(520, new Vector2(410, 210));
                var before = node.BodyBounds;
                window.position = new Rect(50, 80, 300, 175);
                // 可见卡片在可用空间中的相对位置保持不变。两版的原生布局和更新回调先后不同。
                var free = new Vector2(520, 300) - before.size;
                var fraction = new Vector2(before.xMin / free.x, before.yMin / free.y);
                var expected = Vector2.Scale(fraction, new Vector2(300, 175) - before.size) + before.size * .5f;
                yield return WaitForLayout(300, expected);
                Assert.That(graph.worldBound.Contains(node.BodyBounds.center), Is.True);
                Assert.That(graph.scale, Is.EqualTo(1).Within(.01f));
                window.position = new Rect(50, 80, 520, 300);
                yield return WaitForLayout(520, before.center);
                Assert.That(Vector2.Distance(node.BodyBounds.center, before.center), Is.LessThan(2f));
                Assert.That(node.Data.rect, Is.EqualTo(new Rect(60, 60, 200, 40)));

                var enter = node.Q<Button>("fsm-node-enter");
                enter.Focus();
                yield return null;
                Assert.That(enter.panel.focusController.focusedElement, Is.SameAs(enter));
                window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return });
                window.SendEvent(new Event { type = EventType.KeyUp, keyCode = KeyCode.Return });
                yield return null;
                Assert.That(graph.GetNode("追击"), Is.Not.Null);
                Assert.That(context.LayerParent, Is.EqualTo(parent.name));
                Assert.That(controller.states.Count, Is.EqualTo(2));

                IEnumerator WaitForLayout(float width, Vector2 center)
                {
                    double deadline = EditorApplication.timeSinceStartup + 2;
                    while (EditorApplication.timeSinceStartup < deadline &&
                        (Mathf.Abs(graph.worldBound.width - width) > 1 ||
                         Vector2.Distance(node.BodyBounds.center, center) >= 2))
                    {
                        window.Repaint();
                        yield return null;
                    }
                    Assert.That(graph.worldBound.width, Is.EqualTo(width).Within(1));
                    Assert.That(Vector2.Distance(node.BodyBounds.center, center), Is.LessThan(2),
                        $"视口 {graph.worldBound}，目标 {center}，实际 {node.BodyBounds}，选中 {node.selected}");
                }
            }
            finally
            {
                window.Close();
                context.RuntimeFsmController = null;
                Object.DestroyImmediate(controller);
            }
        }

        [UnityTest]
        public IEnumerator FitLayerCentersTheLongAxisWithoutChangingAuthoredRects()
        {
            Assert.That(FsmPreferences.SessionOnly, Is.True);
            IsolateEmptyCanvas();
            var window = ScriptableObject.CreateInstance<CanvasHost>();
            try
            {
                window.ShowUtility();
                window.position = new Rect(50, 80, 660, 360);
                var root = window.rootVisualElement;
                Assert.That(YLEditorTheme.Apply(root), Is.True);
                var graph = new FsmStateGraphView { style = { flexGrow = 1 } };
                root.Add(graph);
                var rectA = new Rect(-100, 25, 170, 30);
                var rectB = new Rect(460, 125, 200, 40);
                var a = Add("落地", rectA);
                var b = Add("冲刺", rectB);
                for (int frame = 0; frame < 4; frame++)
                {
                    yield return null;
                }
                Assert.That(graph.StateNodes.Count, Is.EqualTo(2));
                Assert.That(graph.FitLayer(), Is.EqualTo(EventPropagation.Stop));
                for (int frame = 0; frame < 4; frame++)
                {
                    window.Repaint();
                    yield return null;
                }
                Assert.That(a.BodyBounds.xMin - graph.worldBound.xMin, Is.InRange(24f, 32f));
                Assert.That(graph.worldBound.xMax - b.BodyBounds.xMax, Is.InRange(24f, 32f));
                var center = (a.BodyBounds.center + b.BodyBounds.center) / 2;
                Assert.That(Vector2.Distance(center, graph.worldBound.center), Is.LessThan(2f));
                Assert.That(a.Data.rect, Is.EqualTo(rectA));
                Assert.That(b.Data.rect, Is.EqualTo(rectB));

                // 普通状态的四条直边应包住名称，过渡线只能从外轮廓开始。
                Rect bounds = b.BodyBounds;
                Assert.That(b.BorderPoint(Vector2.zero, Vector2.left).x, Is.EqualTo(bounds.xMin).Within(1f));
                Assert.That(b.BorderPoint(Vector2.zero, Vector2.right).x, Is.EqualTo(bounds.xMax).Within(1f));
                Assert.That(b.BorderPoint(Vector2.zero, Vector2.up).y, Is.EqualTo(bounds.yMax).Within(1f));
                Assert.That(b.BorderPoint(Vector2.zero, Vector2.down).y, Is.EqualTo(bounds.yMin).Within(1f));

                FsmNodeView Add(string name, Rect position)
                {
                    var node = new FsmNodeView(new FsmStateNodeData { name = name, rect = position }, graph);
                    node.PlaceFromData();
                    graph.AddElement(node);
                    graph.StateNodes.Add(name, node);
                    return node;
                }
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator NodeLabelsAndGridFollowTheLocalPaletteWithoutMovingTheHitArea()
        {
            Assert.That(FsmPreferences.SessionOnly, Is.True, "图测试必须在会话隔离的宿主运行。");
            IsolateEmptyCanvas();
            var window = ScriptableObject.CreateInstance<CanvasHost>();
            try
            {
                window.ShowUtility();
                window.position = new Rect(60, 60, 520, 300);
                var root = window.rootVisualElement;
                Assert.That(YLEditorTheme.Apply(root), Is.True);
                var graph = new FsmStateGraphView();
                graph.style.flexGrow = 1;
                root.Add(graph);
                graph.UpdateViewTransform(Vector3.zero, Vector3.one);
                var data = new FsmStateNodeData
                {
                    name = "候选状态 <b>保持原文</b> · 名称很长时仍可区分选中的子状态机",
                    isDefaultState = true,
                    isSubStateMachine = true,
                    rect = new Rect(60, 60, FsmConst.StateNodeWith, FsmConst.StateNodeHeight)
                };
                var node = new FsmNodeView(data, graph);
                node.PlaceFromData();
                graph.AddElement(node);
                graph.StateNodes.Add(data.name, node);
                var body = node.Q("fsm-node-body");
                var title = node.Q<Label>("fsm-node-name");
                Assert.That(node.Q<Label>("fsm-node-kind"), Is.Null);
                var bar = node.Q("fsm-node-bar");
                var grid = graph.Q<GridBackground>();
                var transition = graph.Q<FsmTransitionBackground>();
                Assert.That(node.Q<IMGUIContainer>(), Is.Null);
                Assert.That(transition.pickingMode, Is.EqualTo(PickingMode.Ignore));

                foreach (bool dark in new[] { true, false })
                {
                    YLEditorTheme.SetDark(root, dark);
                    node.SetRunning(dark);
                    for (int frame = 0; frame < 4; frame++)
                    {
                        window.Repaint();
                        yield return null;
                    }

                    Assert.That(grid.customStyle.TryGetValue(new CustomStyleProperty<float>("--spacing"), out var step), Is.True);
                    Assert.That(step, Is.EqualTo(FsmNodeView.GridSize));
                    Assert.That(grid.customStyle.TryGetValue(new CustomStyleProperty<Color>("--line-color"), out var line), Is.True);
                    Assert.That(grid.customStyle.TryGetValue(new CustomStyleProperty<Color>("--grid-background-color"), out var background), Is.True);
                    Assert.That(Mathf.Abs(background.grayscale - line.grayscale), Is.GreaterThan(0.035f));
                    Assert.That(background.grayscale < 0.5f, Is.EqualTo(dark));
                    Assert.That(transition.customStyle.TryGetValue(new CustomStyleProperty<Color>("--fsm-edge-entry"), out var edge), Is.True);
                    Assert.That(edge.a, Is.EqualTo(1f));
                    Assert.That(node.customStyle.TryGetValue(new CustomStyleProperty<Color>("--fsm-default"), out var marker), Is.True);
                    Assert.That(marker, Is.EqualTo(edge));
                    Assert.That(node.customStyle.TryGetValue(new CustomStyleProperty<Color>("--fsm-surface"), out var fill), Is.True);
                    Assert.That(fill, Is.Not.EqualTo(background));
                    Assert.That(transition.customStyle.TryGetValue(new CustomStyleProperty<Color>("--fsm-edge"), out var stroke), Is.True);
                    Assert.That(Mathf.Abs(background.grayscale - stroke.grayscale) * stroke.a, Is.GreaterThan(0.3f));
                    Assert.That(body.worldBound.width, Is.EqualTo(184).Within(1));
                    Assert.That(body.worldBound.height, Is.EqualTo(74).Within(1));
                    Assert.That(root.panel.Pick(body.worldBound.center), Is.SameAs(node));
                    Assert.That(title.isElided, Is.True);
                    Assert.That(title.enableRichText, Is.False);
                    Assert.That(title.worldBound.width, Is.GreaterThan(0));
                    Assert.That(title.worldBound.xMin - body.worldBound.xMin, Is.GreaterThan(30));
                    Assert.That(body.worldBound.xMax - title.worldBound.xMax, Is.GreaterThan(30));
                    Assert.That(node.tooltip, Does.StartWith(data.name).And.Contain("默认").And.Contain("子状态机"));
                    Assert.That(bar.worldBound.height > 0, Is.EqualTo(dark));
                    Assert.That(node.ClassListContains("yl-fsm-running"), Is.EqualTo(dark));
                    if (dark)
                    {
                        Assert.That(title.worldBound.yMax, Is.LessThanOrEqualTo(bar.worldBound.yMin));
                        Assert.That(bar.worldBound.yMax, Is.LessThanOrEqualTo(body.worldBound.yMax));
                    }
                    Assert.That(node.tooltip.Contains("运行中"), Is.EqualTo(dark));

                    // 选择不重染类型色，过渡应附着在卡片的可见侧边。
                    var titleBounds = title.worldBound;
                    node.AddToClassList("yl-fsm-selected");
                    yield return null;
                    yield return null;
                    Assert.That(node.customStyle.TryGetValue(new CustomStyleProperty<Color>("--fsm-surface"), out var selected), Is.True);
                    Assert.That(selected, Is.EqualTo(fill));
                    Assert.That(title.worldBound, Is.EqualTo(titleBounds), "选择不能引起标题抖动。");
                    Assert.That(node.Q("fsm-node-rim").worldBound.width, Is.GreaterThan(body.worldBound.width));
                    Assert.That(node.customStyle.TryGetValue(new CustomStyleProperty<Color>("--fsm-ring"), out var ring), Is.True);
                    Assert.That(ring, Is.Not.EqualTo(marker));
                    var edgePoint = node.BorderPoint(Vector2.zero, new Vector2(1, .2f).normalized);
                    Assert.That(edgePoint.x, Is.EqualTo(body.worldBound.xMax).Within(1));
                    node.RemoveFromClassList("yl-fsm-selected");
                }

                // 缩小后立刻清空指针，回差区应维持紧凑样式，放大后还原标题与网格。
                foreach (var (zoom, compact) in new[] { (.44f, true), (.47f, true), (.51f, false), (.1f, true), (3f, false), (1f, false) })
                {
                    graph.UpdateViewTransform(Vector3.zero, new Vector3(zoom, zoom, 1));
                    graph.ClearPointerFeedback();
                    var display = compact ? DisplayStyle.None : DisplayStyle.Flex;
                    var spacing = new CustomStyleProperty<float>("--spacing");
                    float expectedStep = (compact ? 5 : 1) * FsmNodeView.GridSize;
                    double deadline = EditorApplication.timeSinceStartup + 2;
                    while (EditorApplication.timeSinceStartup < deadline &&
                        (!Mathf.Approximately(graph.scale, zoom) || title.resolvedStyle.display != display ||
                            !grid.customStyle.TryGetValue(spacing, out var currentStep) || currentStep != expectedStep))
                    {
                        window.Repaint();
                        yield return null;
                    }
                    Assert.That(graph.scale, Is.EqualTo(zoom).Within(.001f));
                    Assert.That(node.BodyBounds.width, Is.EqualTo(184 * zoom).Within(1f));
                    Assert.That(title.resolvedStyle.display, Is.EqualTo(display), $"缩放 {zoom} 时的节点标题");
                    Assert.That(grid.customStyle.TryGetValue(spacing, out var actualStep), Is.True);
                    Assert.That(actualStep, Is.EqualTo(expectedStep));
                    Assert.That(node.tooltip, Does.StartWith(data.name));
                    Assert.That(graph.HoverNode, Is.Null);
                }
                node.RefreshFromData(new FsmStateNodeData { name = "巡逻", rect = data.rect });
                yield return null;
                yield return null;
                Assert.That(title.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(title.text, Is.EqualTo("巡逻"));
                Assert.That(node.tooltip, Is.Null.Or.Empty);
                Assert.That(node.ClassListContains("yl-fsm-default"), Is.False);
                Assert.That(node.ClassListContains("yl-fsm-nested"), Is.False);
                Assert.That(node.Q("fsm-node-enter"), Is.Null);
                node.RefreshFromData(data);
                Assert.That(node.Query("fsm-node-enter").ToList().Count, Is.EqualTo(1));
            }
            finally
            {
                window.Close();
            }
        }
    }
}
