#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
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
            tree.GetType().GetMethod("SetSelection", new[] { typeof(IList<int>), typeof(TreeViewSelectionOptions) })
                .Invoke(tree, new object[] { new[] { selected.Id }, TreeViewSelectionOptions.None });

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
            var rows = (IEnumerable)tree.GetType().GetMethod("GetRows", Type.EmptyTypes).Invoke(tree, null);
            return rows.Cast<object>().Select(row =>
            {
                var type = row.GetType();
                var data = (ReddotDiagnosticNode)type.GetProperty("Data", InstanceMembers).GetValue(row);
                return ((int)type.GetProperty("id").GetValue(row), data.Path);
            }).ToArray();
        }

        private static void SetDiagnosticRowExpanded(object tree, string path, bool isExpanded)
        {
            var row = ReadDiagnosticRows(tree).Single(item => item.Path == path);
            tree.GetType().GetMethod("SetExpanded", new[] { typeof(int), typeof(bool) })
                .Invoke(tree, new object[] { row.Id, isExpanded });
        }

        private static int ReadMatchCount(object tree) =>
            (int)tree.GetType().GetProperty("MatchCount", InstanceMembers).GetValue(tree);

        private static IList<int> ReadDiagnosticSelection(object tree) =>
            (IList<int>)tree.GetType().GetMethod("GetSelection", Type.EmptyTypes).Invoke(tree, null);
    }
}
#endif
