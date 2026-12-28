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
using YLFramework.Testing.EditorFixtures;

namespace YLFramework.Tests.Extensions.Behavior
{
    [Category("YL.Module.StateMachine")]
    public sealed class FsmEditorWindowTests
    {
        [UnityTest]
        public IEnumerator OpeningTheStillSelectedAssetSwitchesBackFromAnotherGraph()
        {
            Assert.That(FsmPreferences.SessionOnly, Is.True, "状态机窗口测试需要会话隔离。");
            Assert.That(EditorWindow.HasOpenInstances<FsmEditorWindow>(), Is.False);
            var previous = EditorWindow.focusedWindow;
            var selection = Selection.instanceIDs;
            var snapshot = new GraphSelectionSnapshot();
            var instance = typeof(Context).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic);
            var previousContext = instance.GetValue(null);
            var selected = ScriptableObject.CreateInstance<RuntimeFsmController>();
            var other = ScriptableObject.CreateInstance<RuntimeFsmController>();
            FsmEditorWindow window = null;
            try
            {
                instance.SetValue(null, null);
                GraphSelectionSnapshot.SetHost(0, 0);
                var state = new FsmStateNodeData { name = "Idle", isDefaultState = true };
                const string Script = "Assets/Tests/YLFramework/Fixtures/StateMachine/Runtime/StateMachinePlayerState.cs";
                var script = AssetDatabase.LoadAssetAtPath<MonoScript>(Script);
                state.AddStateScript(script);
                state.stateScripts[0].className = "OldStateName";
                selected.states.Add(state);
                other.states.Add(new FsmStateNodeData { name = "Run", isDefaultState = true });
                AssetDatabase.CreateAsset(selected, $"Assets/__FsmSelected_{Guid.NewGuid():N}.asset");
                AssetDatabase.CreateAsset(other, $"Assets/__FsmOther_{Guid.NewGuid():N}.asset");
                Selection.activeObject = selected;
                // 独立宿主不会保证在窗口创建前派发 selectionChanged。
                Context.Instance.RuntimeFsmControllerGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(selected));
                window = EditorWindow.GetWindow<FsmEditorWindow>();
                window.Show();
                window.position = new Rect(40, 60, 1040, 640);
                for (int frame = 0; frame < 4; frame++)
                {
                    yield return null;
                }
                var root = window.rootVisualElement;
                var field = root.Q<ObjectField>("fsm-controller");
                Assert.That(field.value, Is.SameAs(selected));
                var caption = field.Q<Label>(className: "unity-object-field-display__label");
                Assert.That(caption.text, Is.EqualTo(selected.name));
                Assert.That(field.tooltip, Is.EqualTo(AssetDatabase.GetAssetPath(selected)));
                Assert.That(caption.resolvedStyle.unityTextAlign, Is.EqualTo(TextAnchor.MiddleLeft));
                Assert.That(caption.worldBound.center.y, Is.EqualTo(field.worldBound.center.y).Within(1f));
                var graph = root.Q<FsmStateGraphView>();
                Assert.That(graph.GetNode("Idle"), Is.Not.Null);
                var bounds = graph.GetNode("Idle").BodyBounds;
                Assert.That(graph.worldBound.xMax - bounds.xMax, Is.GreaterThan(22f));
                Assert.That(Vector2.Distance(bounds.center, graph.worldBound.center), Is.LessThan(2f));
                Assert.That(root.Q<Label>("fsm-current-layer").isElided, Is.False,
                    "宽窗中基础层名称不应在侧栏布局后被省略。");
                field.value = other;
                yield return null;
                Assert.That(caption.text, Is.EqualTo(other.name));
                Assert.That(field.tooltip, Is.EqualTo(AssetDatabase.GetAssetPath(other)));
                Assert.That(graph.GetNode("Run"), Is.Not.Null);
                Assert.That(Selection.activeObject, Is.SameAs(selected));
                Assert.That(selected.states[0].stateScripts[0].className, Is.EqualTo("OldStateName"));

                Assert.That(AssetDatabase.OpenAsset(selected), Is.True);
                yield return null;
                Assert.That(Context.Instance.RuntimeFsmController, Is.SameAs(selected));
                Assert.That(field.value, Is.SameAs(selected));
                Assert.That(graph.GetNode("Run"), Is.Null);
                var idle = graph.GetNode("Idle");
                Assert.That(idle, Is.Not.Null);
                Assert.That(selected.states[0].stateScripts[0].className, Is.EqualTo(script.GetClass().FullName));
                Assert.That(AssetDatabase.OpenAsset(selected), Is.True);
                yield return null;
                Assert.That(graph.GetNode("Idle"), Is.SameAs(idle));
                field.value = null;
                Assert.That(caption.text, Is.EqualTo("选择配置"));
                Assert.That(field.tooltip, Is.EqualTo("选择或拖入状态机配置"));
                yield return null;
                Assert.That(caption.text, Is.EqualTo("选择配置"));
                Assert.That(Selection.activeObject, Is.SameAs(selected));
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.instanceIDs = selection;
                instance.SetValue(null, previousContext);
                snapshot.Restore();
                DeleteFixture(selected);
                DeleteFixture(other);
                if (previous)
                {
                    previous.Focus();
                }
            }
        }

        private static void DeleteFixture(RuntimeFsmController fixture)
        {
            Undo.ClearUndo(fixture);
            string path = AssetDatabase.GetAssetPath(fixture);
            if (string.IsNullOrEmpty(path))
            {
                UnityEngine.Object.DestroyImmediate(fixture);
                return;
            }
            Assert.That(AssetDatabase.LoadMainAssetAtPath(path), Is.SameAs(fixture));
            Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
        }

        [UnityTest]
        public IEnumerator SavedGraphRefreshesLayerAndParameterLinksWithoutChangingTheSelection()
        {
            Assert.That(FsmPreferences.SessionOnly, Is.True);
            Assert.That(EditorWindow.HasOpenInstances<FsmEditorWindow>(), Is.False);
            var previous = EditorWindow.focusedWindow;
            var snapshot = new GraphSelectionSnapshot();
            var instance = typeof(Context).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic);
            var previousContext = instance.GetValue(null);
            var controller = ScriptableObject.CreateInstance<RuntimeFsmController>();
            FsmEditorWindow window = null;
            try
            {
                instance.SetValue(null, null);
                GraphSelectionSnapshot.SetHost(0, 0);
                var flag = new FsmParameterData { name = "Ready", parameterType = ParameterType.Bool };
                controller.parameters.Add(flag);
                var alternate = new FsmParameterData { name = "Ammo", parameterType = ParameterType.Int };
                controller.parameters.Add(alternate);
                controller.states.Add(new FsmStateNodeData { name = "Idle", isDefaultState = true });
                controller.states.Add(new FsmStateNodeData { name = "Run", rect = new Rect(360, 40, 200, 40) });
                var edge = new FsmTransitionData { fromStateName = "Idle", toStateName = "Run" };
                controller.transitions.Add(edge);
                AssetDatabase.CreateAsset(controller, $"Assets/__FsmLinks_{Guid.NewGuid():N}.asset");
                Context.Instance.RuntimeFsmController = controller;
                window = ScriptableObject.CreateInstance<FsmEditorWindow>();
                window.ShowUtility();
                window.position = new Rect(50, 60, 1040, 640);
                yield return null;
                var root = window.rootVisualElement;
                var graph = root.Q<FsmStateGraphView>();
                var details = root.Q<Button>("fsm-sidebar-details");
                using (var submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = details;
                    details.SendEvent(submit);
                }
                yield return null;
                var states = root.Q<Foldout>("fsm-detail-states");
                Assert.That(states.childCount, Is.EqualTo(2));
                Assert.That(graph.selection, Is.Empty);
                Assert.That(EditorUtility.IsDirty(controller), Is.False);
                graph.CreateAtViewCenter(isSubStateMachine: false);
                Assert.That(controller.states, Has.Count.EqualTo(3));
                Assert.That(EditorUtility.IsDirty(controller), Is.False);
                yield return WaitFor(() => states.childCount == 3);
                var newRow = states.childCount == 3 ? states[2] : null;
                Assert.That(graph.selection, Is.Empty);

                // 和锁定的过渡 Inspector 共用基础组增删命令，整个过程不切换选中的参数。
                window.SelectParameter(controller, flag);
                var links = root.Q<Foldout>("fsm-param-relations");
                Assert.That(links.childCount, Is.Zero);
                FsmConditionFactory.CreateCondition(controller, edge);
                Assert.That(EditorUtility.IsDirty(controller), Is.False);
                yield return WaitFor(() => links.childCount != 0);
                var linked = links.childCount == 1 ? links[0].userData : null;
                FsmSelectParamWindow.Assign(controller, edge.conditions[0], alternate.name, alternate);
                AssetDatabase.SaveAssetIfDirty(controller);
                yield return WaitFor(() => links.childCount == 0);
                Assert.That(links.childCount, Is.Zero, "同数量换绑时仍应移除旧引用");
                FsmSelectParamWindow.Assign(controller, edge.conditions[0], flag.name, flag);
                AssetDatabase.SaveAssetIfDirty(controller);
                yield return WaitFor(() => links.childCount == 1);
                Assert.That(links.childCount, Is.EqualTo(1), "恢复绑定时应重新显示引用");
                FsmConditionFactory.DeleteCondition(controller, edge, 0);
                Assert.That(EditorUtility.IsDirty(controller), Is.False);
                yield return WaitFor(() => links.childCount == 0);
                Assert.That(root.Q<ListView>("fsm-parameter-list").selectedIndex, Is.Zero);
                Assert.That(links.childCount, Is.Zero, "移除最后一个条件后不保留失效跳转");
                Assert.That(newRow?.userData, Is.SameAs(controller.states[2]),
                    $"当前层显示 {states.childCount} 个状态，关联已刷新={linked == edge}");
                Assert.That(linked, Is.SameAs(edge), "基础条件立即保存后应出现指向原过渡的关联");

                FsmConditionFactory.CreateCondition(controller, edge);
                yield return WaitFor(() => links.childCount == 1);
                Assert.That(links.childCount, Is.EqualTo(1));
                using (var submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = links[0];
                    links[0].SendEvent(submit);
                }
                graph.UpdateViewTransform(new Vector3(45, 165), Vector3.one);
                yield return WaitFor(() => Shows("Ready", "!Ready"));
                Assert.That(Shows("Ready", "!Ready"), Is.True, "选中过渡后先确认实际标题及原始绑定");
                var transform = graph.contentViewContainer.LocalToWorld(Vector2.zero);
                var item = edge.conditions[0];

                // 原生 Inspector 修回旧资产的非常规比较，保存与写入之间没有下一帧。
                FsmConditionFactory.SetComparison(controller, item, CompareType.NotEqual);
                yield return SaveAndWait("Ready", "Ready != 0");
                Assert.That(Shows("Ready", "Ready != 0"), Is.True);
                Assert.That(root.Q<Label>("fsm-current-comparison")?.text, Is.EqualTo("Ready != 0"));
                FsmConditionFactory.SetComparison(controller, item, CompareType.Equal);
                yield return SaveAndWait("Ready", "!Ready");
                Assert.That(Shows("Ready", "!Ready"), Is.True);
                Assert.That(root.Q<Button>("fsm-condition-false")?.ClassListContains("fsm-active"), Is.True);

                FsmSelectParamWindow.Assign(controller, item, alternate.name, alternate);
                yield return SaveAndWait("Ammo", "Ammo > 0");
                Assert.That(Shows("Ammo", "Ammo > 0"), Is.True, "同帧保存后画布与详情应同时切换绑定");
                Assert.That(root.Q<IntegerField>("fsm-condition-value")?.value, Is.Zero);
                Assert.That(root.Q("fsm-condition-false"), Is.Null);
                FsmConditionFactory.SetTargetValue(controller, item, 1.5f);
                yield return SaveAndWait("Ammo", "Ammo > 1.5");
                Assert.That(Shows("Ammo", "Ammo > 1.5"), Is.True);
                Assert.That(root.Q<FloatField>("fsm-condition-value")?.value, Is.EqualTo(1.5f));
                FsmConditionFactory.SetTargetValue(controller, item, 1);
                yield return SaveAndWait("Ammo", "Ammo > 1");
                Assert.That(Shows("Ammo", "Ammo > 1"), Is.True);
                Assert.That(root.Q<IntegerField>("fsm-condition-value")?.value, Is.EqualTo(1));
                Assert.That(root.Q("fsm-current-comparison"), Is.Null);
                Assert.That(graph.contentViewContainer.LocalToWorld(Vector2.zero), Is.EqualTo(transform));

                IEnumerator SaveAndWait(string name, string caption)
                {
                    AssetDatabase.SaveAssetIfDirty(controller);
                    Assert.That(EditorUtility.IsDirty(controller), Is.False);
                    return WaitFor(() => Shows(name, caption));
                }

                bool Shows(string name, string caption)
                {
                    var background = graph.Transition;
                    return background.Selection == edge && root.Q<Button>("fsm-condition-parameter")?.text == name &&
                        background.Paths.Count == 1 && background.Paths[0].CaptionLabel?.text == caption;
                }

                static IEnumerator WaitFor(Func<bool> ready)
                {
                    double deadline = EditorApplication.timeSinceStartup + 2;
                    while (!ready() && EditorApplication.timeSinceStartup < deadline)
                    {
                        yield return null;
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
                DeleteFixture(controller);
                if (previous)
                {
                    previous.Focus();
                }
            }
        }

        [UnityTest]
        public IEnumerator SelectedTransitionTitleFollowsAnExternalStateRename()
        {
            Assert.That(FsmPreferences.SessionOnly, Is.True);
            Assert.That(EditorWindow.HasOpenInstances<FsmEditorWindow>(), Is.False);
            var previous = EditorWindow.focusedWindow;
            var snapshot = new GraphSelectionSnapshot();
            var instance = typeof(Context).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic);
            var previousContext = instance.GetValue(null);
            var controller = ScriptableObject.CreateInstance<RuntimeFsmController>();
            FsmEditorWindow window = null;
            try
            {
                instance.SetValue(null, null);
                GraphSelectionSnapshot.SetHost(0, 0);
                var source = new FsmStateNodeData { name = "A", isDefaultState = true };
                var target = new FsmStateNodeData { name = "B", rect = new Rect(340, 0, 200, 40) };
                var edge = new FsmTransitionData { fromStateName = "A", toStateName = "B" };
                controller.states.Add(source);
                controller.states.Add(target);
                controller.transitions.Add(edge);
                Context.Instance.RuntimeFsmController = controller;
                window = ScriptableObject.CreateInstance<FsmEditorWindow>();
                window.ShowUtility();
                window.position = new Rect(40, 60, 1040, 640);
                yield return null;
                var root = window.rootVisualElement;
                var graph = root.Q<FsmStateGraphView>();
                var sourceNode = graph.GetNode(source.name);
                graph.AddToSelection(sourceNode);
                double wait = EditorApplication.timeSinceStartup + 2;
                while (root.Q("fsm-detail-relations") == null && EditorApplication.timeSinceStartup < wait)
                {
                    yield return null;
                }
                var row = root.Q<Button>(className: "fsm-relation");
                Assert.That(row.userData, Is.SameAs(edge));
                graph.Transition.Highlight(edge);
                Assert.That(row.ClassListContains("fsm-highlight"), Is.True);
                Assert.That(sourceNode.selected, Is.True);
                Assert.That(graph.Transition.Selection, Is.Null);
                graph.Transition.Highlight(null);
                Assert.That(row.ClassListContains("fsm-highlight"), Is.False);
                var add = root.Q("fsm-state-add-script");
                sourceNode.SetPosition(new Rect(40, 60, 200, 40));
                double refresh = EditorApplication.timeSinceStartup + .15;
                while (EditorApplication.timeSinceStartup < refresh)
                {
                    yield return null;
                }
                Assert.That(root.Q("fsm-state-add-script"), Is.SameAs(add));
                Assert.That(root.Q<Button>(className: "fsm-relation"), Is.SameAs(row));
                graph.SelectTransition(edge);
                // 复用 Inspector 的改名命令。端点名称变化后，选择仍是同一条过渡。
                foreach (var (from, to) in new[] { ("A", "B"), ("C", "B"), ("C", "D") })
                {
                    if (source.name != from)
                    {
                        Rename(source, from);
                    }
                    if (target.name != to)
                    {
                        Rename(target, to);
                    }
                    Assert.That(edge.fromStateName, Is.EqualTo(from));
                    Assert.That(edge.toStateName, Is.EqualTo(to));

                    // 窗口每 100 ms 刷新一次详情。断言留在持有窗口的迭代器，失败时也会进入 finally。
                    double deadline = EditorApplication.timeSinceStartup + 2;
                    while (EditorApplication.timeSinceStartup < deadline &&
                        (root.Q<Label>("fsm-from")?.text != from || root.Q<Label>("fsm-to")?.text != to))
                    {
                        yield return null;
                    }
                    Assert.That(graph.Transition.Selection, Is.SameAs(edge));
                    Assert.That(root.Q<Label>("fsm-from").text, Is.EqualTo(from));
                    Assert.That(root.Q<Label>("fsm-to").text, Is.EqualTo(to));
                    var header = root.Q("fsm-detail-header");
                    Assert.That(header.Q<Button>("fsm-jump-from").Q<Label>("fsm-from").text, Is.EqualTo(from));
                    Assert.That(header.Q<Button>("fsm-jump-to").Q<Label>("fsm-to").text, Is.EqualTo(to));
                    Assert.That(root.Q("fsm-edge-links"), Is.Null);
                }

                void Rename(FsmStateNodeData node, string name)
                {
                    string before = node.name;
                    Assert.That(FsmStateNodeFactory.Rename(controller, node, name), Is.True);
                    graph.RenameState(before, name);
                    Assert.That(graph.GetNode(name).Data, Is.SameAs(node));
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
                Undo.ClearUndo(controller);
                UnityEngine.Object.DestroyImmediate(controller);
                if (previous)
                {
                    previous.Focus();
                }
            }
            Assert.That(EditorWindow.HasOpenInstances<FsmEditorWindow>(), Is.False);
        }

        [UnityTest]
        public IEnumerator SplitterClampsReleasesCaptureAndKeepsTheActivePaneAfterRebuild()
        {
            Assert.That(FsmPreferences.SessionOnly, Is.True, "状态机窗口测试需要会话隔离。");
            Assert.That(EditorWindow.HasOpenInstances<FsmEditorWindow>(), Is.False);
            var previous = EditorWindow.focusedWindow;
            var window = ScriptableObject.CreateInstance<FsmEditorWindow>();
            try
            {
                window.ShowUtility();
                window.Focus();
                var root = window.rootVisualElement;
                Resize(960, 560);
                yield return WaitFor(() => root.Q("fsm-sidebar")?.layout.width > 240);
                AssertIcon("fsm-create", "plus");
                AssertIcon("fsm-create", "chevron-right");
                AssertIcon("fsm-save", "save");
                AssertIcon("fsm-preview", "info");
                Assert.That(root.Q<Button>("fsm-preview").text, Is.EqualTo("预览说明"));
                AssertIcon("fsm-collapse", "panel-right-close");
                var splitter = root.Q("fsm-splitter");
                var start = splitter.worldBound.center;
                var end = start - Vector2.right * 300;
                Mouse(EventType.MouseDown, start);
                Mouse(EventType.MouseDrag, end);
                yield return WaitFor(() => Mathf.Abs(root.Q("fsm-sidebar").layout.width - 460) <= 1);
                Assert.That(splitter.HasPointerCapture(PointerId.mousePointerId), Is.True);
                Resize(719, 480);
                yield return WaitFor(() => window.PercentOfParam == 0 && Visible("fsm-page-tabs"));
                Assert.That(splitter.HasPointerCapture(PointerId.mousePointerId), Is.False);
                Mouse(EventType.MouseUp, end);
                Assert.That(Visible("fsm-graph"), Is.True);

                Click("fsm-page-parameters");
                yield return WaitFor(() => Visible("fsm-parameters") && !Visible("fsm-graph"));
                Resize(360, 280);
                yield return WaitFor(() => root.layout.width <= 361);
                var create = root.Q<Button>("fsm-create");
                yield return WaitFor(() => create.Q(className: "yl-icon-plus").resolvedStyle.display == DisplayStyle.None);
                AssertIcon("fsm-create", "chevron-right");
                Assert.That(create.isElided, Is.False);
                Click("fsm-page-details");
                yield return WaitFor(() => Visible("fsm-details") && !Visible("fsm-parameters"));
                var oldGraph = root.Q<FsmStateGraphView>();
                typeof(FsmEditorWindow).GetMethod("CreateGUI", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(window, null);
                yield return WaitFor(() => Visible("fsm-details"));
                Assert.That(oldGraph.panel, Is.Null);
                Assert.That(root.Query<FsmStateGraphView>().ToList(), Has.Count.EqualTo(1));
                Assert.That(root.Query<Button>("fsm-save").ToList(), Has.Count.EqualTo(1));

                Resize(720, 480);
                yield return WaitFor(() => Visible("fsm-graph") && Visible("fsm-details"));
                Assert.That(root.Q("fsm-canvas").layout.width, Is.GreaterThanOrEqualTo(419));
                Assert.That(root.Q("fsm-sidebar").layout.width, Is.InRange(291f, 293f));
                Resize(960, 560);
                yield return WaitFor(() => Mathf.Abs(root.Q("fsm-sidebar").layout.width - 460) <= 1);
                Assert.That(window.PercentOfParam, Is.EqualTo(460f / 960).Within(.002f));
                Click("fsm-sidebar-parameters");
                yield return WaitFor(() => Visible("fsm-parameters") && !Visible("fsm-details"));

                var graph = root.Q<FsmStateGraphView>();
                graph.UpdateViewTransform(new Vector3(37, 20, 0), new Vector3(.8f, .8f, 1));
                Click("fsm-collapse");
                yield return WaitFor(() => !Visible("fsm-sidebar") && Visible("fsm-expand"));
                Assert.That(window.PercentOfParam, Is.Zero);
                Assert.That(Visible("fsm-splitter"), Is.False);
                AssertIcon("fsm-expand", "panel-right-open");
                Click("fsm-expand");
                yield return WaitFor(() => Visible("fsm-parameters") && !Visible("fsm-details"));
                Assert.That(root.Q("fsm-sidebar").layout.width, Is.EqualTo(460).Within(1));
                Assert.That(graph.scale, Is.EqualTo(.8f).Within(.001f));

                void AssertIcon(string name, string glyph)
                {
                    var button = root.Q<Button>(name);
                    var icon = button.Q<YLEditorIcon>(className: "yl-icon-" + glyph);
                    Assert.That(icon, Is.Not.Null, name);
                    Assert.That(icon.resolvedStyle.backgroundImage.texture, Is.Not.Null, name);
                    Assert.That(icon.pickingMode, Is.EqualTo(PickingMode.Ignore), name);
                    Assert.That(icon.worldBound.width, Is.GreaterThan(0), name);
                    Assert.That(button.worldBound.Contains(icon.worldBound.center), Is.True, name);
                }

                bool Visible(string name)
                {
                    var pane = root.Q(name);
                    for (var ancestor = pane; ancestor != null; ancestor = ancestor.parent)
                    {
                        if (ancestor.resolvedStyle.display == DisplayStyle.None)
                        {
                            return false;
                        }
                    }
                    return pane.worldBound.width > 0 && pane.worldBound.height > 0;
                }

                void Resize(float width, float height)
                {
                    window.position = new Rect(48, 48, width, height);
                    window.Repaint();
                }

                void Click(string name)
                {
                    var button = root.Q<Button>(name);
                    Assert.That(Visible(name) && root.worldBound.Contains(button.worldBound.center), Is.True, name);
                    var point = button.worldBound.center;
                    Mouse(EventType.MouseDown, point);
                    Mouse(EventType.MouseUp, point);
                }

                void Mouse(EventType type, Vector2 point) =>
                    window.SendEvent(new Event { type = type, mousePosition = point, button = 0, clickCount = 1 });

                IEnumerator WaitFor(Func<bool> ready, [CallerLineNumber] int line = 0)
                {
                    for (int i = 0; i < 90 && !ready(); i++)
                    {
                        yield return null;
                    }
                    Assert.That(ready(), Is.True, $"第 {line} 行等待窗口刷新超时。窗口 {root.layout}，" +
                        $"画布 {root.Q("fsm-canvas")?.layout}，侧栏 {root.Q("fsm-sidebar")?.layout}。");
                }
            }
            finally
            {
                window.Close();
                if (previous)
                {
                    previous.Focus();
                }
            }
            Assert.That(EditorWindow.HasOpenInstances<FsmEditorWindow>(), Is.False);
        }
    }
}
