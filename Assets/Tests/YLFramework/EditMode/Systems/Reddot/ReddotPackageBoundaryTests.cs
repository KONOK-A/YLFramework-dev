#if UNITY_EDITOR
using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.RedDots;

namespace YLFramework.Tests.Extensions.Domain
{
    [Category("YL.Module.Reddot")]
    [Category("YL.Module.Domain")]
    public sealed class ReddotPackageBoundaryTests
    {
        private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        [Test]
        public void OriginalTypesHaveOnePackageOwner()
        {
            Assert.That(typeof(ReddotManager).FullName, Is.EqualTo("YLFramework.RedDots.ReddotManager"));
            Assert.That(typeof(Reddot).FullName, Is.EqualTo("YLFramework.RedDots.Reddot"));
            Assert.That(typeof(ReddotManager).Assembly.GetName().Name, Is.EqualTo("YLFramework.RedDots"));
            Assert.That(typeof(Reddot).Assembly, Is.SameAs(typeof(ReddotManager).Assembly));
        }

        [Test]
        public void OriginalComponentAndManagerGuidsMoveWithoutRegeneratingIdentity()
        {
            const string Root = "Packages/com.kano.ylframework.reddot/Runtime/Systems/Reddot/";
            Assert.That(AssetDatabase.AssetPathToGUID(Root + "Reddot.cs"), Is.EqualTo("3ff4191f5232945449bde5c92a1b497d"));
            Assert.That(AssetDatabase.AssetPathToGUID(Root + "ReddotManager.cs"), Is.EqualTo("13f96a08d4b3e054986887b7cb3422b4"));
            Assert.That(AssetDatabase.AssetPathToGUID("Packages/com.kano.ylframework/Runtime/Systems/Reddot/Reddot.cs"), Is.Empty);
        }

        [UnityTest]
        public IEnumerator RestoringWideDiagnosticLayoutKeepsTheDragTargetAtTheActualPaneBoundary()
        {
            var type = Type.GetType("YLFramework.RedDots.Editor.ReddotDebugWindow, YLFramework.RedDots.Editor", true);
            var previous = EditorWindow.focusedWindow;
            var window = (EditorWindow)ScriptableObject.CreateInstance(type);
            try
            {
                window.ShowUtility();
                var root = window.rootVisualElement;
                var split = root.Q<TwoPaneSplitView>("reddot-split");
                var left = root.Q("reddot-tree-pane");
                var right = root.Q("reddot-detail-pane");
                var handle = split.Q(className: "unity-two-pane-split-view__dragline-anchor");
                var ratio = type.GetField("splitRatio", InstanceMembers);
                float initial = (float)ratio.GetValue(window);
                foreach (int width in new[] { 380, 640, 641, 820 })
                {
                    window.position = new Rect(64, 80, width, 460);
                    for (int frame = 0; frame < 40 && !(Mathf.Abs(split.layout.width - width) < 1); frame++)
                    {
                        window.Repaint();
                        yield return null;
                    }
                    yield return null;
                    Assert.That(split.layout.width, Is.EqualTo(width).Within(1));
                    Assert.That((float)ratio.GetValue(window), Is.EqualTo(initial));
                }

                float seam = right.worldBound.xMin;
                Assert.That(seam, Is.EqualTo(left.worldBound.xMax).Within(2));
                Assert.That(handle.worldBound.center.x, Is.EqualTo(seam).Within(2));
                var hit = root.panel.Pick(new Vector2(seam, handle.worldBound.center.y));
                Assert.That(hit == handle || hit != null && handle.Contains(hit), Is.True);

                ratio.SetValue(window, 0.6f);
                foreach (int width in new[] { 1000, 640, 1000 })
                {
                    window.position = new Rect(64, 80, width, 460);
                    float wanted = width == 640 ? 320 : 600;
                    for (int frame = 0; frame < 80 && (Mathf.Abs(split.layout.width - width) > 1 ||
                        Mathf.Abs(left.layout.width - wanted) > 6); frame++)
                    {
                        window.Repaint();
                        yield return null;
                    }
                    yield return null;
                    Assert.That(left.layout.width, Is.InRange(wanted - 6, wanted + 1));
                    if (width != 640)
                    {
                        continue;
                    }
                    foreach (int button in new[] { 1, 0 })
                    {
                        var point = handle.worldBound.center;
                        var picked = root.panel.Pick(point);
                        Assert.That(picked == handle || picked != null && handle.Contains(picked), Is.True);
                        window.SendEvent(new Event { type = EventType.MouseDown, button = button, mousePosition = point });
                        window.SendEvent(new Event { type = EventType.MouseUp, button = button, mousePosition = point });
                        yield return null;
                        Assert.That((float)ratio.GetValue(window), Is.EqualTo(0.6f));
                    }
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
        }

        [Test]
        public void DiagnosticWindowSamplesOnlyOnRequestOrOptInAndDetachesOnDisableDestroy()
        {
            var type = Type.GetType("YLFramework.RedDots.Editor.ReddotDebugWindow, YLFramework.RedDots.Editor", true);
            var window = (EditorWindow)ScriptableObject.CreateInstance(type);
            try
            {
                Assert.That(window.titleContent.text, Is.EqualTo("YL 红点诊断"));
                Assert.That(EditorWindow.focusedWindow, Is.Not.SameAs(window));
                Assert.That(EditorApplication.update?.GetInvocationList().Count(callback => ReferenceEquals(callback.Target, window)) ?? 0, Is.EqualTo(1));
                var before = ReddotManager.CaptureDiagnostics();
                type.GetMethod("OnEditorUpdate", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
                var after = ReddotManager.CaptureDiagnostics();
                Assert.That(after.CaptureSequence, Is.EqualTo(before.CaptureSequence + 1), "A hidden, opt-out window must not scan the tree.");
                type.GetMethod("Sample", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
                Assert.That(ReddotManager.CaptureDiagnostics().CaptureSequence, Is.EqualTo(after.CaptureSequence + 2));
                using (var serialized = new SerializedObject(window))
                {
                    serialized.FindProperty("autoSample").boolValue = true;
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }
                var nextSample = type.GetField("_nextSampleTimeSeconds", BindingFlags.Instance | BindingFlags.NonPublic);
                nextSample.SetValue(window, EditorApplication.timeSinceStartup + 60);
                var beforeThrottle = ReddotManager.CaptureDiagnostics();
                type.GetMethod("OnEditorUpdate", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
                var throttled = ReddotManager.CaptureDiagnostics();
                Assert.That(throttled.CaptureSequence, Is.EqualTo(beforeThrottle.CaptureSequence + 1));
                nextSample.SetValue(window, 0d);
                type.GetMethod("OnEditorUpdate", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
                Assert.That(ReddotManager.CaptureDiagnostics().CaptureSequence, Is.EqualTo(throttled.CaptureSequence + 2));
                type.GetMethod("OnDisable", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
                Assert.That(EditorApplication.update?.GetInvocationList().Any(callback => ReferenceEquals(callback.Target, window)) ?? false, Is.False);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(window);
            }
            Assert.That(EditorApplication.update?.GetInvocationList().Any(callback => ReferenceEquals(callback.Target, window)) ?? false, Is.False);
        }

        [Test]
        public void DiagnosticTreeKeepsAncestorsAndCountsOnlyDirectSearchMatches()
        {
            var root = "诊断筛选-" + Guid.NewGuid().ToString("N");
            using var positive = ReddotManager.RegisterSource(root + "/Mail/Gift", "positive", 5);
            using var zero = ReddotManager.RegisterSource(root + "/mail/Gift", "zero");
            using var unrelated = ReddotManager.RegisterSource(root + "/Mailbox", "unrelated", 3);
            var tree = CreateDiagnosticTree();

            ApplyDiagnosticSnapshot(tree, root, "GIFT", false);
            Assert.That(ReadDiagnosticRows(tree).Select(row => row.Path), Is.EqualTo(new[]
            {
                root + "/", root + "/Mail/", root + "/Mail/Gift/", root + "/mail/", root + "/mail/Gift/"
            }));
            Assert.That(ReadMatchCount(tree), Is.EqualTo(2));

            ApplyDiagnosticSnapshot(tree, root, "gift", true);
            Assert.That(ReadDiagnosticRows(tree).Select(row => row.Path),
                Is.EqualTo(new[] { root + "/", root + "/Mail/", root + "/Mail/Gift/" }));
            Assert.That(ReadMatchCount(tree), Is.EqualTo(1));

            positive.SetValue(0);
            ApplyDiagnosticSnapshot(tree, root, "gift", true);
            Assert.That(ReadDiagnosticRows(tree), Is.Empty);
            positive.SetValue(5);
            ApplyDiagnosticSnapshot(tree, root, "gift", true);
            SetDiagnosticRowExpanded(tree, root + "/Mail/", false);
            Assert.That(ReadDiagnosticRows(tree).Select(row => row.Path),
                Is.EqualTo(new[] { root + "/", root + "/Mail/" }));

            using var withSpace = ReddotManager.RegisterSource(root + "/Mail/Bonus Gift", "space", 2);
            ApplyDiagnosticSnapshot(tree, root, " Gift/", false);
            Assert.That(ReadDiagnosticRows(tree).Select(row => row.Path),
                Is.EqualTo(new[] { root + "/", root + "/Mail/", root + "/Mail/Bonus Gift/" }));
        }

        [Test]
        public void DiagnosticTreePreservesIdentityAndRestoresExpansionAfterSearch()
        {
            var root = "诊断展开-" + Guid.NewGuid().ToString("N");
            using var gift = ReddotManager.RegisterSource(root + "/Mail/Gift", "gift", 1);
            var tree = CreateDiagnosticTree();
            ApplyDiagnosticSnapshot(tree, root, string.Empty, false);
            SetDiagnosticRowExpanded(tree, root + "/", true);
            SetDiagnosticRowExpanded(tree, root + "/Mail/", true);
            var selected = ReadDiagnosticRows(tree).Single(row => row.Path == root + "/Mail/Gift/");
            ReadView(tree).SetSelectionByIdWithoutNotify(new[] { selected.Id });

            using var earlier = ReddotManager.RegisterSource(root + "/Archive/Message", "earlier", 1);
            gift.SetValue(7);
            ApplyDiagnosticSnapshot(tree, root, string.Empty, false);
            Assert.That(ReadDiagnosticRows(tree).Single(row => row.Path == selected.Path).Id, Is.EqualTo(selected.Id));
            Assert.That(ReadDiagnosticSelection(tree), Is.EqualTo(new[] { selected.Id }));

            ApplyDiagnosticSnapshot(tree, root, "message", false);
            Assert.That(ReadDiagnosticSelection(tree), Is.Empty);
            Assert.That(ReadDiagnosticRows(tree).Select(row => row.Path),
                Does.Contain(root + "/Archive/Message/"));

            ApplyDiagnosticSnapshot(tree, root, string.Empty, false);
            var paths = ReadDiagnosticRows(tree).Select(row => row.Path).ToArray();
            Assert.That(paths, Does.Contain(selected.Path));
            Assert.That(paths, Does.Not.Contain(root + "/Archive/Message/"));
        }

        [Test]
        public void DiagnosticWindowDefersReplacementDuringPressAndClearsSamePathAcrossGenerations()
        {
            const string Path = "Mailbox/Event/Gifts";
            var type = Type.GetType("YLFramework.RedDots.Editor.ReddotDebugWindow, YLFramework.RedDots.Editor", true);
            var window = (EditorWindow)ScriptableObject.CreateInstance(type);
            try
            {
                ReddotManager.Reset();
                using var first = ReddotManager.RegisterSource(Path, "mail\\gift\n\t", 3);
                type.GetMethod("CreateGUI", InstanceMembers).Invoke(window, null);
                var sample = type.GetMethod("Sample", InstanceMembers);
                sample.Invoke(window, null);
                var root = window.rootVisualElement;
                var tree = type.GetField("_tree", InstanceMembers).GetValue(window);
                Assert.That(root.Query<TreeView>("reddot-tree").ToList(), Is.EqualTo(new[] { ReadView(tree) }));
                type.GetMethod("SetFilter", InstanceMembers).Invoke(window, new object[] { "gifts", true });
                var selected = ReadDiagnosticRows(tree).Single(row => row.Path == Path + "/");
                ReadView(tree).SetSelectionById(selected.Id);
                Assert.That(root.Q<Label>("reddot-path").text, Is.EqualTo(Path + "/"));
                var clock = root.Q<Label>("reddot-time");
                Assert.That(clock.text, Does.Match(@"^\d\d:\d\d:\d\d$"));
                Assert.That(root.Q<Label>("reddot-status").text, Does.Not.Contain(clock.text));
                var aggregate = root.Q<Label>("reddot-aggregate");
                Assert.That(aggregate.text, Is.EqualTo("3"));
                var source = root.Q<Label>("reddot-source");
                Assert.That(source.text, Is.EqualTo(@"mail\\gift\n\t"));
                Assert.That(source.tooltip, Is.EqualTo("mail\\gift\n\t"));
                first.SetValue(5);
                sample.Invoke(window, null);
                Assert.That(root.Q<Label>("reddot-source"), Is.SameAs(source));
                Assert.That(root.Q<Label>("reddot-time"), Is.SameAs(clock));
                Assert.That(root.Q<Label>("reddot-aggregate"), Is.SameAs(aggregate));
                Assert.That(aggregate.text, Is.EqualTo("5"));
                Assert.That(ReadDiagnosticSelection(tree), Is.EqualTo(new[] { selected.Id }));

                const string LongId = "mail/weekly/events/registration/rewards/server/primary";
                using (ReddotManager.RegisterSource(Path, LongId, 42))
                {
                    sample.Invoke(window, null);
                    var sources = root.Query<Label>("reddot-source").ToList();
                    Assert.That(sources, Has.Count.EqualTo(2));
                    var header = root.Q("reddot-sources-title");
                    Assert.That(header.Q<Label>(className: "reddot-number").text, Is.EqualTo("贡献值"));
                    var second = sources.Single(label => label.text == LongId);
                    Assert.That(second.tooltip, Is.EqualTo(LongId));
                    Assert.That(second.parent.Q<Label>(className: "reddot-number").text, Is.EqualTo("42"));
                    Assert.That(aggregate.text, Is.EqualTo("47"));
                }
                sample.Invoke(window, null);
                Assert.That(root.Query<Label>("reddot-source").ToList(), Has.Count.EqualTo(1));
                Assert.That(aggregate.text, Is.EqualTo("5"));

                var press = type.GetField("_isPointerDown", InstanceMembers);
                press.SetValue(window, true);
                ReddotManager.Reset();
                using var next = ReddotManager.RegisterSource(Path, "new source", 1);
                sample.Invoke(window, null);
                Assert.That(ReadDiagnosticSelection(tree), Is.EqualTo(new[] { selected.Id }));
                Assert.That(root.Q<Label>("reddot-source"), Is.SameAs(source));
                press.SetValue(window, false);
                type.GetMethod("OnEditorUpdate", InstanceMembers).Invoke(window, null);
                Assert.That(ReadDiagnosticSelection(tree), Is.Empty);
                Assert.That(ReadDiagnosticRows(tree).Single(row => row.Path == Path + "/").Id, Is.Not.EqualTo(selected.Id));
                Assert.That(root.Q<ScrollView>("reddot-details").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(root.Q<Toggle>("reddot-positive").value, Is.True);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(window);
                ReddotManager.Reset();
            }
        }

        [Test]
        public void ChangingOneVisibleNodeHighlightsOnlyThatValueUntilTheRowIsReused()
        {
            var name = "值变化-" + Guid.NewGuid().ToString("N");
            using var left = ReddotManager.RegisterSource(name + "/Mailbox", "mail", 1);
            using var right = ReddotManager.RegisterSource(name + "/Shop", "shop", 2);
            object tree = CreateDiagnosticTree();
            ApplyDiagnosticSnapshot(tree, name, name, false);
            TreeView view = ReadView(tree);
            int index = Array.FindIndex(ReadDiagnosticRows(tree), pair => pair.Path == name + "/Mailbox/");
            Assert.That(index, Is.GreaterThanOrEqualTo(0));
            var row = view.makeItem();
            view.bindItem(row, index);
            var number = row.Q<Label>("reddot-value");
            Assert.That(number.text, Is.EqualTo("1"));
            Assert.That(number.ClassListContains("reddot-changed"), Is.False);
            left.SetValue(4);
            ApplyDiagnosticSnapshot(tree, name, name, false);
            Assert.That(number.text, Is.EqualTo("4"));
            Assert.That(number.ClassListContains("reddot-changed"), Is.True);
            view.unbindItem(row, index);
            Assert.That(number.ClassListContains("reddot-changed"), Is.False);
            view.bindItem(row, index);
            Assert.That(number.ClassListContains("reddot-changed"), Is.False);
            row.AddToClassList("yl-reduced-motion");
            left.SetValue(3);
            ApplyDiagnosticSnapshot(tree, name, name, false);
            Assert.That(number.text, Is.EqualTo("3"));
            Assert.That(number.ClassListContains("reddot-changed"), Is.False);
            view.unbindItem(row, index);
        }

        private static object CreateDiagnosticTree()
        {
            var type = Type.GetType("YLFramework.RedDots.Editor.ReddotDiagnosticTree, YLFramework.RedDots.Editor");
            Assert.That(type, Is.Not.Null, "The diagnostic window needs an Editor tree projection.");
            return Activator.CreateInstance(type, true);
        }

        private static void ApplyDiagnosticSnapshot(object tree, string root, string filter, bool isPositiveOnly)
        {
            var nodes = ReddotManager.CaptureDiagnostics().Nodes
                .Where(node => node.Path.StartsWith(root + "/", StringComparison.Ordinal)).ToArray();
            tree.GetType().GetMethod("SetSnapshot", InstanceMembers)
                .Invoke(tree, new object[] { nodes, filter, isPositiveOnly });
        }

        private static (int Id, string Path)[] ReadDiagnosticRows(object tree)
        {
            var view = ReadView(tree);
            var nodeType = tree.GetType().GetNestedType("Node", BindingFlags.NonPublic);
            var itemAt = typeof(TreeView).GetMethods().Single(method =>
                method.Name == "GetItemDataForIndex" && method.IsGenericMethodDefinition).MakeGenericMethod(nodeType);
            var dataProperty = nodeType.GetProperty("Data", InstanceMembers);
            return Enumerable.Range(0, view.viewController.GetItemsCount()).Select(index =>
            {
                var row = itemAt.Invoke(view, new object[] { index });
                var data = (ReddotDiagnosticNode)dataProperty.GetValue(row);
                return (view.GetIdForIndex(index), data.Path);
            }).ToArray();
        }

        private static void SetDiagnosticRowExpanded(object tree, string path, bool isExpanded)
        {
            var row = ReadDiagnosticRows(tree).Single(item => item.Path == path);
            if (isExpanded)
            {
                ReadView(tree).ExpandItem(row.Id);
            }
            else
            {
                ReadView(tree).CollapseItem(row.Id);
            }
        }

        private static int ReadMatchCount(object tree) =>
            (int)tree.GetType().GetProperty("MatchCount", InstanceMembers).GetValue(tree);

        private static TreeView ReadView(object tree) =>
            (TreeView)tree.GetType().GetProperty("View", InstanceMembers).GetValue(tree);

        private static int[] ReadDiagnosticSelection(object tree) => ReadView(tree).selectedIds.ToArray();
    }
}
#endif
