using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Testing.Editor;

namespace YLFramework.Tests.Help
{
    using Common = YLFramework.Editor.Common;
    using Editor = YLFramework.Editor.Help;

    public sealed class HelpWindowTests
    {
        private static readonly string[] _editorPackageReferences =
        {
            "YLFramework.Runtime", "UnityEngine.UI", "Unity.Addressables", "Unity.Addressables.Editor", "Unity.ResourceManager"
        };

        private const string First = "__helpkit_test_first";
        private const string Second = "__helpkit_test_second";

        [TestCase(typeof(Editor.HelpWindow))]
        [TestCase(typeof(YLFramework.Editor.Common.SplitWindow))]
        [TestCase(typeof(YLFramework.Editor.Common.TreeViewStateGroup))]
        [TestCase(typeof(YLFramework.Editor.Common.TreeViewStateInfo))]
        public void CurrentEditorStateHasNoRetiredTypeOrFieldReaders(Type type)
        {
            Assert.That(type.GetCustomAttributes(typeof(UnityEngine.Scripting.APIUpdating.MovedFromAttribute), false), Is.Empty);
            Assert.That(type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .SelectMany(field => field.GetCustomAttributes<UnityEngine.Serialization.FormerlySerializedAsAttribute>()), Is.Empty);
        }

        [TearDown]
        public void RemoveTestProviders()
        {
            Editor.HelpRegistry.Unregister(First);
            Editor.HelpRegistry.Unregister(Second);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CurrentWindowStateRetainsSelectedPagesWidthsAndBooleanDefaults(bool initialized)
        {
            var window = ScriptableObject.CreateInstance<Editor.HelpWindow>();
            string folder = "Assets/Tests/YLFramework/EditMode/Editor/Help/CurrentWindow-" + Guid.NewGuid().ToString("N");
            Assert.That(AssetDatabase.CreateFolder("Assets/Tests/YLFramework/EditMode/Editor/Help", Path.GetFileName(folder)), Is.Not.Empty);
            try
            {
                var names = new[]
                {
                    ("mModuleId", "moduleId", "legacy-module"), ("mSearch", "search", "legacy-query"),
                    ("mGuideId", "guideId", "legacy-guide"), ("mApiId", "apiId", "legacy-api"),
                    ("mAboutId", "aboutId", "legacy-about"), ("mMemberSearch", "memberSearch", "legacy-member"),
                    ("mApiCategory", "apiCategory", "legacy-category")
                };
                var serialized = new SerializedObject(window);
                foreach (var entry in names)
                {
                    serialized.FindProperty(entry.Item2).stringValue = entry.Item3;
                }

                serialized.FindProperty("tab").intValue = 2;
                serialized.FindProperty("sidebarWidth").floatValue = 271;
                serialized.FindProperty("hasInitializedGroups").boolValue = initialized;
                serialized.FindProperty("collapsedGroups").arraySize = 1;
                serialized.FindProperty("collapsedGroups").GetArrayElementAtIndex(0).stringValue = "guide:legacy";
                serialized.ApplyModifiedPropertiesWithoutUndo();
                string path = folder + "/Window.asset";
                window.hideFlags = HideFlags.None;
                AssetDatabase.CreateAsset(window, path);
                EditorUtility.SetDirty(window);
                AssetDatabase.SaveAssetIfDirty(window);
                string guid = AssetDatabase.AssetPathToGUID(path);
                var metadata = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path + ".meta"));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                serialized = new SerializedObject(AssetDatabase.LoadAssetAtPath<Editor.HelpWindow>(path));
                foreach (var entry in names)
                {
                    Assert.That(serialized.FindProperty(entry.Item2).stringValue, Is.EqualTo(entry.Item3));
                }
                Assert.That(serialized.FindProperty("tab").intValue, Is.EqualTo(2));
                Assert.That(serialized.FindProperty("sidebarWidth").floatValue, Is.EqualTo(271));
                Assert.That(serialized.FindProperty("hasInitializedGroups").boolValue, Is.EqualTo(initialized));
                Assert.That(serialized.FindProperty("collapsedGroups").arraySize, Is.EqualTo(1));
                Assert.That(serialized.FindProperty("collapsedGroups").GetArrayElementAtIndex(0).stringValue, Is.EqualTo("guide:legacy"));
                Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid));
                Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path + ".meta")), Is.EqualTo(metadata));
            }
            finally
            {
                Assert.That(AssetDatabase.DeleteAsset(folder), Is.True);
                if (window)
                {
                    UnityEngine.Object.DestroyImmediate(window);
                }
            }
        }

        [TestCase(0f)]
        [TestCase(0.57f)]
        public void CurrentSplitWindowRatioRetainsExplicitValuesAcrossReimport(float ratio)
        {
            var window = ScriptableObject.CreateInstance<YLFramework.Editor.Common.SplitWindow>();
            string folder = "Assets/Tests/YLFramework/EditMode/Editor/Help/CurrentSplit-" + Guid.NewGuid().ToString("N");
            Assert.That(AssetDatabase.CreateFolder("Assets/Tests/YLFramework/EditMode/Editor/Help", Path.GetFileName(folder)), Is.Not.Empty);
            try
            {
                Assert.That(window.HorizontalSplitPercent, Is.EqualTo(0.3f));
                var serialized = new SerializedObject(window);
                var property = serialized.FindProperty("horizontalSplitPercent");
                Assert.That(property, Is.Not.Null, "The persistent ratio must use the current field name.");
                property.floatValue = ratio;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                string path = folder + "/Window.asset";
                window.hideFlags = HideFlags.None;
                AssetDatabase.CreateAsset(window, path);
                EditorUtility.SetDirty(window);
                AssetDatabase.SaveAssetIfDirty(window);
                string guid = AssetDatabase.AssetPathToGUID(path);
                var metadata = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path + ".meta"));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                var restored = AssetDatabase.LoadAssetAtPath<YLFramework.Editor.Common.SplitWindow>(path);
                Assert.That(restored.HorizontalSplitPercent, Is.EqualTo(ratio));
                EditorUtility.SetDirty(restored);
                AssetDatabase.SaveAssetIfDirty(restored);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                Assert.That(AssetDatabase.LoadAssetAtPath<YLFramework.Editor.Common.SplitWindow>(path).HorizontalSplitPercent, Is.EqualTo(ratio));
                Assert.That(File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(path)), Does.Not.Contain("  horizontal_split_percent:"));
                Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid));
                Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path + ".meta")), Is.EqualTo(metadata));
            }
            finally
            {
                Assert.That(AssetDatabase.DeleteAsset(folder), Is.True);
                if (window)
                {
                    UnityEngine.Object.DestroyImmediate(window);
                }
            }
        }

        [Test]
        public void CurrentCommonTreeStateSurvivesFormalSaveUnloadAndColdReimport()
        {
            string folder = "Assets/Tests/YLFramework/EditMode/Editor/Help/CurrentCommon-" + Guid.NewGuid().ToString("N");
            Assert.That(AssetDatabase.CreateFolder("Assets/Tests/YLFramework/EditMode/Editor/Help", Path.GetFileName(folder)), Is.Not.Empty);
            try
            {
                string path = folder + "/State.asset";
                var input = ScriptableObject.CreateInstance<EditorCommonStateFixture>();
                input.group = new YLFramework.Editor.Common.TreeViewStateGroup();
                input.group.Get(42).selectedIDs = new List<int> { 73 };
                input.group.Get(42).expandedIDs = new List<int> { 99 };
                input.info = new YLFramework.Editor.Common.TreeViewStateInfo(17, input.group.Get(17));
                input.info.treeViewState.selectedIDs = new List<int> { 5 };
                AssetDatabase.CreateAsset(input, path);
                EditorUtility.SetDirty(input);
                AssetDatabase.SaveAssetIfDirty(input);
                string guid = AssetDatabase.AssetPathToGUID(path);
                var metadata = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path + ".meta"));
                Assert.That(guid, Is.Not.EqualTo("8b22906969d1b5148831d1f8485b23da"));
                Resources.UnloadAsset(input);
                for (int pass = 0; pass < 2; pass++)
                {
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                    var state = AssetDatabase.LoadAssetAtPath<EditorCommonStateFixture>(path);
                    Assert.That(state, Is.Not.Null);
                    Assert.That(state.group, Is.Not.Null);
                    Assert.That(state.info, Is.Not.Null);
                    Assert.That(state.group.Get(42).selectedIDs, Is.EqualTo(new[] { 73 }));
                    Assert.That(state.group.Get(42).expandedIDs, Is.EqualTo(new[] { 99 }));
                    Assert.That(state.info.id, Is.EqualTo(17));
                    Assert.That(state.info.treeViewState, Is.Not.Null);
                    Assert.That(state.info.treeViewState.selectedIDs, Is.EqualTo(new[] { 5 }));
                    Assert.That(state.group.Get(17).selectedIDs, Is.EqualTo(new[] { 5 }));
                    Assert.That(File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(path)), Does.Contain("ns: YLFramework.Editor.Common"));
                    Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid));
                    Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path + ".meta")), Is.EqualTo(metadata));
                    EditorUtility.SetDirty(state);
                    AssetDatabase.SaveAssetIfDirty(state);
                    Resources.UnloadAsset(state);
                }
            }
            finally
            {
                Assert.That(AssetDatabase.DeleteAsset(folder), Is.True);
            }
        }

        [Test]
        public void CurrentSplitWindowAssetPreservesItsIdentityAndRatioAcrossFormalSaves()
        {
            string folder = "Assets/Tests/YLFramework/EditMode/Editor/Help/CurrentSplitAsset-" + Guid.NewGuid().ToString("N");
            Assert.That(AssetDatabase.CreateFolder("Assets/Tests/YLFramework/EditMode/Editor/Help", Path.GetFileName(folder)), Is.Not.Empty);
            YLFramework.Editor.Common.SplitWindow window = null;
            try
            {
                string path = folder + "/Window.asset";
                window = ScriptableObject.CreateInstance<YLFramework.Editor.Common.SplitWindow>();
                window.hideFlags = HideFlags.None;
                var input = new SerializedObject(window);
                input.FindProperty("horizontalSplitPercent").floatValue = 0.57f;
                input.ApplyModifiedPropertiesWithoutUndo();
                AssetDatabase.CreateAsset(window, path);
                EditorUtility.SetDirty(window);
                AssetDatabase.SaveAssetIfDirty(window);
                string guid = AssetDatabase.AssetPathToGUID(path);
                var metadata = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path + ".meta"));
                Assert.That(guid, Is.Not.EqualTo("15a3cfad3e8049f40b4239b8b2404e17"));
                for (int pass = 0; pass < 2; pass++)
                {
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                    window = AssetDatabase.LoadAssetAtPath<YLFramework.Editor.Common.SplitWindow>(path);
                    Assert.That(window, Is.Not.Null);
                    Assert.That(window.HorizontalSplitPercent, Is.EqualTo(0.57f));
                    Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid));
                    Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path + ".meta")), Is.EqualTo(metadata));
                    EditorUtility.SetDirty(window);
                    AssetDatabase.SaveAssetIfDirty(window);
                }
            }
            finally
            {
                Assert.That(AssetDatabase.DeleteAsset(folder), Is.True);
                if (window)
                {
                    UnityEngine.Object.DestroyImmediate(window);
                }
            }
        }

        [Test]
        public void RegistryIsExplicitLazyAndReplacesDuplicateIds()
        {
            var count = Editor.HelpRegistry.GetModules().Length;
            var created = 0;
            Editor.HelpRegistry.Register(First, "第一个模块", () =>
            {
                created++;
                return new Editor.HelpModule();
            });
            Editor.HelpRegistry.Register(First, "新的名称", () =>
            {
                created += 10;
                return new Editor.HelpModule();
            });
            Assert.That(created, Is.Zero);
            var modules = Editor.HelpRegistry.GetModules();
            Assert.That(modules.Length, Is.EqualTo(count + 1));
            Assert.That(modules.Single(module => module.Id == First).DisplayName, Is.EqualTo("新的名称"));
            modules.Single(module => module.Id == First).Create();
            Assert.That(created, Is.EqualTo(10));
            Assert.That(Editor.HelpRegistry.Unregister(First), Is.True);
            Assert.That(Editor.HelpRegistry.Unregister(First), Is.False);
        }

        [Test]
        public void RegistryRejectsAnEmptyFactoryResultWithoutCachingIt()
        {
            bool ready = false;
            Editor.HelpRegistry.Register(First, "临时模块", () => ready ? PageModule("恢复页") : null);
            var registration = Editor.HelpRegistry.GetModules().Single(item => item.Id == First);
            Assert.Throws<InvalidOperationException>(() => registration.Create());
            ready = true;
            Assert.That(registration.Create().Guides.Single().Title, Is.EqualTo("恢复页"));
        }

        [TestCase(true, false)]
        [TestCase(true, true)]
        [TestCase(false, false)]
        [TestCase(false, true)]
        public void HelpFactoryFailureCanRecover(bool sameId, bool returnsNull)
        {
            Editor.HelpRegistry.Register(First, "原模块", () => PageModule("旧页"));
            var window = ScriptableObject.CreateInstance<Editor.HelpWindow>();
            try
            {
                window.SelectModule(First);
                UpdateResults(window);
                Assert.That(window.titleContent.text, Does.Contain("原模块"));
                Assert.That(Visible(window).Single().Title, Is.EqualTo("旧页"));
                int attempts = 0;
                bool repaired = false;
                string target = sameId ? First : Second;
                Editor.HelpRegistry.Register(target, "更新模块", () =>
                {
                    attempts++;
                    if (repaired)
                    {
                        return PageModule("新页");
                    }
                    if (returnsNull)
                    {
                        return null;
                    }
                    throw new InvalidOperationException("测试工厂异常");
                });
                Assert.That(attempts, Is.Zero);
                if (sameId)
                {
                    Assert.DoesNotThrow(() => Invoke(window, "LoadModule"));
                }
                else
                {
                    Assert.DoesNotThrow(() => window.SelectModule(target));
                }

                Assert.That(attempts, Is.EqualTo(1));
                Assert.That(window.titleContent.text, Does.Not.Contain("原模块"));
                Assert.That(Get<string>(window, "_loadError"), Is.Not.Null.And.Not.Empty);
                Assert.That(Get<Editor.HelpModule>(window, "_module"), Is.Null);
                Assert.That(Get<Editor.HelpApiType[]>(window, "_index"), Is.Empty);
                Assert.That(Visible(window), Is.Empty);
                Invoke(window, "LoadModule");
                Assert.That(attempts, Is.EqualTo(1), "Repainting must not repeatedly run a failing factory.");

                repaired = true;
                window.SelectModule(target);
                UpdateResults(window);
                Assert.That(attempts, Is.EqualTo(2));
                Assert.That(Get<string>(window, "_loadError"), Is.Null.Or.Empty);
                Assert.That(Get<Editor.HelpRegistration>(window, "_registration").Id, Is.EqualTo(target));
                Assert.That(Get<string>(window, "moduleId"), Is.EqualTo(target));
                Assert.That(window.titleContent.text, Does.Contain("更新模块"));
                Assert.That(Visible(window).Single().Title, Is.EqualTo("新页"));
                Invoke(window, "LoadModule");
                Assert.That(attempts, Is.EqualTo(2));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(window);
            }
        }

        [Test]
        public void WindowSwitchDoesNotReuseSearchOrSameIdPagesFromAnotherModule()
        {
            Editor.HelpRegistry.Register(First, "模块甲", () => PageModule("甲模块的等待"));
            Editor.HelpRegistry.Register(Second, "模块乙", () => PageModule("乙模块的播放"));
            var window = ScriptableObject.CreateInstance<Editor.HelpWindow>();
            try
            {
                window.SelectModule(First);
                Set(window, "search", "等待");
                UpdateResults(window);
                Assert.That(Visible(window).Single().Title, Is.EqualTo("甲模块的等待"));
                Set(window, "tab", 1);
                window.SelectModule(Second);
                Assert.That(Get<string>(window, "search"), Is.Empty);
                Assert.That(Get<int>(window, "tab"), Is.Zero);
                UpdateResults(window);
                Assert.That(Visible(window).Single().Title, Is.EqualTo("乙模块的播放"));
                Set(window, "search", "等待");
                UpdateResults(window);
                Assert.That(Visible(window), Is.Empty);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(window);
            }
        }

        [Test]
        public void SearchRanksEachPageIndependentlyAndKeepsTheOriginalOrderForTies()
        {
            var pages = new[]
            {
                new Editor.HelpPage("summary", "调用", "示例", "等待"),
                new Editor.HelpPage("z", "等待乙", "示例", ""),
                new Editor.HelpPage("excluded", "播放", "示例", ""),
                new Editor.HelpPage("a", "等待甲", "示例", "")
            };
            Editor.HelpRegistry.Register(First, "搜索顺序", () => new Editor.HelpModule
            {
                Guides = pages,
                About = pages.Reverse().ToArray()
            });
            var window = ScriptableObject.CreateInstance<Editor.HelpWindow>();
            try
            {
                window.SelectModule(First);
                Set(window, "search", "等待");
                UpdateResults(window);
                Assert.That(Visible(window).Select(page => page.Id), Is.EqualTo(new[] { "z", "a", "summary" }));
                var about = Get<Editor.HelpPage[]>(window, "_visibleAbout");
                Assert.That(about.Select(page => page.Id), Is.EqualTo(new[] { "a", "z", "summary" }));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(window);
            }
        }

        [Test]
        public void RemovingAllProvidersLeavesACompleteEmptyWindow()
        {
            var saved = Editor.HelpRegistry.GetModules();
            Editor.HelpWindow window = null;
            try
            {
                foreach (var module in saved)
                {
                    Editor.HelpRegistry.Unregister(module.Id);
                }

                Editor.HelpRegistry.Register(First, "临时模块", () => PageModule("临时指南"));
                window = ScriptableObject.CreateInstance<Editor.HelpWindow>();
                window.SelectModule(First);
                UpdateResults(window);
                Assert.That(Visible(window).Length, Is.EqualTo(1));
                Editor.HelpRegistry.Unregister(First);
                Invoke(window, "LoadModule");
                UpdateResults(window);
                Assert.That(Get<Editor.HelpModule>(window, "_module"), Is.Null);
                Assert.That(Visible(window), Is.Empty);
                Assert.That(Get<Editor.HelpApiType[]>(window, "_index"), Is.Empty);
            }
            finally
            {
                if (window)
                {
                    UnityEngine.Object.DestroyImmediate(window);
                }

                Editor.HelpRegistry.Unregister(First);
                foreach (var module in saved)
                {
                    Editor.HelpRegistry.Register(module.Id, module.DisplayName, module.Create);
                }
            }
        }

        [Test]
        public void CommonWindowHasOneMenuAndBelongsToTheEditorMainAssembly()
        {
            var type = typeof(Editor.HelpWindow);
            Assert.That(type.Assembly.GetName().Name, Is.EqualTo("YLFramework.Editor"));
            var menus = TypeCache.GetMethodsWithAttribute<MenuItem>()
                .Where(method => method.DeclaringType.Assembly == type.Assembly)
                .SelectMany(method => method.GetCustomAttributes<MenuItem>(),
                    (method, menu) => (Path: menu.menuItem, menu.validate, method.DeclaringType))
                .Where(menu => menu.Path.StartsWith("YLFramework/", StringComparison.Ordinal) &&
                    menu.Path.EndsWith("/帮助", StringComparison.Ordinal));
            Assert.That(menus, Is.EqualTo(new[] { ("YLFramework/帮助", false, type) }));
            var references = type.Assembly.GetReferencedAssemblies().Select(assembly => assembly.Name).ToArray();
            CollectionAssert.IsSubsetOf(_editorPackageReferences, references);
            Assert.That(references.All(name => _editorPackageReferences.Contains(name) ||
                new[] { "mscorlib", "netstandard", "System", "System.Core", "System.Xml", "System.Xml.Linq",
                    "Newtonsoft.Json" }.Contains(name) || name.StartsWith("UnityEngine.", StringComparison.Ordinal) ||
                name.StartsWith("UnityEditor.", StringComparison.Ordinal)), Is.True, string.Join(", ", references));
        }

        [Test]
        public void CurrentHelpBoundaryAndScriptIdentityArePreserved()
        {
            const string AssemblyPath = "Packages/com.kano.ylframework/Editor/Help/YLFramework.Editor.Help.asmdef";
            Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(AssemblyPath)), Is.False);
            Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(AssemblyPath + ".meta")), Is.False);
            Assert.That(AssetDatabase.AssetPathToGUID("Packages/com.kano.ylframework/Editor/YLFramework.Editor.asmdef"),
                Is.EqualTo("62b3fd14a5c704743835cacd6a6870a1"));
            Assert.That(AssetDatabase.AssetPathToGUID("Packages/com.kano.ylframework/Editor/Help/HelpWindow.cs"),
                Is.EqualTo("e42278efa6283704aa34a807cacdfff0"));
            var definition = JsonUtility.FromJson<HelpAssemblyDefinition>(File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical("Packages/com.kano.ylframework/Editor/YLFramework.Editor.asmdef")));
            CollectionAssert.AreEquivalent(_editorPackageReferences, definition.references);
            CollectionAssert.AreEqual(new[] { "Editor" }, definition.includePlatforms);
            Assert.That(definition.overrideReferences, Is.True);
            CollectionAssert.AreEqual(new[] { "Newtonsoft.Json.dll" }, definition.precompiledReferences);
            Assert.That(typeof(HelpWindowTests).Assembly.GetName().Name, Is.EqualTo("YLFramework.Tests.EditMode"));
            Assert.That(typeof(Editor.HelpWindow).GetCustomAttributesData()
                .Where(attribute => attribute.AttributeType == typeof(UnityEngine.Scripting.APIUpdating.MovedFromAttribute)), Is.Empty);
        }

        [Serializable]
        private sealed class HelpAssemblyDefinition
        {
            public string[] references;
            public string[] includePlatforms;
            public bool overrideReferences;
            public string[] precompiledReferences;
        }

        [TestCase(132, 700, 160)]
        [TestCase(230, 700, 214)]
        [TestCase(260, 800, 260)]
        [TestCase(500, 1200, 360)]
        public void WideSidebarKeepsReaderSpace(float requested, float width, float expected)
        {
            var sidebar = Editor.HelpWindow.ClampSidebar(requested, width);
            Assert.That(sidebar, Is.EqualTo(expected));
            Assert.That(width - sidebar - 6, Is.GreaterThanOrEqualTo(480));
        }

        [UnityTest]
        public IEnumerator HeaderAlignsControlsAndReservesSpaceForTheActiveLayout()
        {
            Editor.HelpRegistry.Register(First, "布局", () => PageModule("指南"));
            var window = ScriptableObject.CreateInstance<Editor.HelpWindow>();
            var previous = EditorWindow.focusedWindow;
            try
            {
                window.SelectModule(First);
                window.ShowUtility();
                var root = window.rootVisualElement;
                var pane = root.Q<Button>("help-pane");
                var reader = root.Q<ScrollView>("help-reader");
                var directory = root.Q<ScrollView>("help-directory");
                var handle = root.Q(className: "unity-two-pane-split-view__dragline-anchor");
                var module = root.Q("help-module");
                var back = root.Q("help-back");
                var search = root.Q("ProjectHelpSearch");
                var tabs = Enumerable.Range(0, 3).Select(i => root.Q("help-tab-" + i)).ToArray();
                foreach (var width in new[] { 440, 699, 700, 1200, 440 })
                {
                    window.position = new Rect(100, 100, width, 400);
                    bool compact = width < 700;
                    yield return Until(() => Mathf.Abs(root.layout.width - width) < 1 &&
                        reader.layout.width > 0 && (reader.layout.width > width - 60) == compact &&
                        (pane.resolvedStyle.display == DisplayStyle.Flex) == compact);
                    foreach (var control in tabs.Concat(new[] { back, module, search }))
                    {
                        var rect = control.worldBound;
                        Assert.That(rect.height, Is.GreaterThanOrEqualTo(22));
                        Assert.That(rect.xMin, Is.GreaterThanOrEqualTo(root.worldBound.xMin));
                        Assert.That(rect.xMax, Is.LessThanOrEqualTo(root.worldBound.xMax));
                        Assert.That(rect.yMax, Is.LessThanOrEqualTo(reader.worldBound.yMin));
                    }
                    Assert.That(back.worldBound.center.y, Is.EqualTo(module.worldBound.center.y).Within(2));
                    Assert.That(back.worldBound.xMax, Is.LessThanOrEqualTo(module.worldBound.xMin));
                    if (compact)
                    {
                        Assert.That(module.worldBound.yMax, Is.LessThanOrEqualTo(tabs[0].worldBound.yMin));
                    }
                    else
                    {
                        Assert.That(module.worldBound.xMax, Is.LessThanOrEqualTo(tabs[0].worldBound.xMin));
                        Assert.That(module.worldBound.center.y, Is.EqualTo(tabs[0].worldBound.center.y).Within(2));
                    }
                    Assert.That(tabs[0].worldBound.xMax, Is.LessThanOrEqualTo(tabs[1].worldBound.xMin));
                    Assert.That(tabs[1].worldBound.xMax, Is.LessThanOrEqualTo(tabs[2].worldBound.xMin));
                    if (compact)
                    {
                        Assert.That(module.worldBound.xMax, Is.LessThanOrEqualTo(pane.worldBound.xMin));
                        Assert.That(pane.worldBound.xMax, Is.LessThanOrEqualTo(root.worldBound.xMax));
                        Assert.That(pane.worldBound.width, Is.GreaterThanOrEqualTo(40));
                        Click(window, pane.worldBound.center);
                        yield return Until(() => pane.text == "正文" && directory.layout.width > width - 60);
                        Click(window, pane.worldBound.center);
                        yield return Until(() => pane.text == "目录" && reader.layout.width > width - 60);
                        Assert.That(tabs[2].worldBound.xMax, Is.LessThanOrEqualTo(search.worldBound.xMin));
                        Assert.That(tabs[0].worldBound.center.y, Is.EqualTo(search.worldBound.center.y).Within(2));
                    }
                    else
                    {
                        Assert.That(tabs[2].worldBound.xMax, Is.LessThanOrEqualTo(search.worldBound.xMin));
                        Assert.That(reader.layout.width, Is.GreaterThanOrEqualTo(480));
                        yield return Until(() => Mathf.Abs(handle.worldBound.xMin - directory.worldBound.xMax) < 2);
                        Assert.That(root.Q("help-page-shared").worldBound.xMax, Is.LessThanOrEqualTo(handle.worldBound.xMin));
                    }
                    Assert.That(Get<float>(window, "sidebarWidth"), Is.EqualTo(230));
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

        [UnityTest]
        public IEnumerator ClickingAClampedDirectoryKeepsTheStoredSidebarWidth()
        {
            Editor.HelpRegistry.Register(First, "布局", () => PageModule("指南"));
            var previous = EditorWindow.focusedWindow;
            var window = ScriptableObject.CreateInstance<Editor.HelpWindow>();
            try
            {
                using (var serialized = new SerializedObject(window))
                {
                    serialized.FindProperty("sidebarWidth").floatValue = 360;
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }
                window.SelectModule(First);
                window.ShowUtility();
                var root = window.rootVisualElement;
                var directory = root.Q("help-directory");
                var divider = root.Q(className: "unity-two-pane-split-view__dragline-anchor");
                window.position = new Rect(64, 80, 1000, 440);
                yield return Until(() => Mathf.Abs(directory.layout.width - 360) < 1);
                window.position = new Rect(64, 80, 700, 440);
                yield return Until(() => Mathf.Abs(root.layout.width - 700) < 1 &&
                    directory.layout.width < 221 && Mathf.Abs(divider.worldBound.xMin - directory.worldBound.xMax) < 2);
                Click(window, divider.worldBound.center);
                yield return null;
                Assert.That(Get<float>(window, "sidebarWidth"), Is.EqualTo(360));
                window.position = new Rect(64, 80, 1000, 440);
                yield return Until(() => Mathf.Abs(directory.layout.width - 360) < 1);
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

        [UnityTest]
        public IEnumerator WideReaderLimitsParagraphsAndTheirHighlightsButLeavesCodeFullWidth()
        {
            const string Summary = "音频请求的说明";
            const string Paragraph = "下面是这个模块的说明。";
            Editor.HelpRegistry.Register(First, "音频", () => new Editor.HelpModule
            {
                Guides = new[]
                {
                    new Editor.HelpPage("shared", "播放", "音频", Summary, new[]
                    {
                        Editor.HelpBlock.Paragraph("", Paragraph),
                        Editor.HelpBlock.Code("控制", "", "AudioKit.PauseMusic();")
                    })
                }
            });
            var window = ScriptableObject.CreateInstance<Editor.HelpWindow>();
            var previous = EditorWindow.focusedWindow;
            try
            {
                window.SelectModule(First);
                window.ShowUtility();
                var root = window.rootVisualElement;
                var search = root.Q<ToolbarSearchField>("ProjectHelpSearch");
                var reader = root.Q<ScrollView>("help-reader");
                foreach (string query in new[] { "", "说明" })
                {
                    window.position = new Rect(60, 60, 440, 360);
                    yield return Until(() => reader.worldBound.width is > 380 and < 460);
                    window.position = new Rect(60, 60, 1340, 620);
                    yield return Until(() => reader.worldBound.width > 930);
                    search.value = query;
                    yield return Until(() => reader.Q("help-code-scroll")?.worldBound.width > 870 &&
                        Get<object>(window, "_restore") == null);
                    var paragraphs = reader.Query<Label>(className: "help-body").ToList();
                    Assert.That(paragraphs.Select(label => label.text), Is.EqualTo(new[] { Summary, Paragraph }));
                    foreach (var body in paragraphs)
                    {
                        Assert.That(body.worldBound.width, Is.EqualTo(820).Within(1));
                        if (query.Length != 0)
                        {
                            Assert.That(body.parent.Q(className: "help-match").worldBound.width,
                                Is.EqualTo(body.worldBound.width).Within(1));
                        }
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

        [UnityTest]
        public IEnumerator ShortCodeFitsWithoutNestedVerticalScrollingAndWideNavigationUsesOneRow()
        {
            var code = string.Join("\n", Enumerable.Repeat("AudioKit.PauseMusic();", 12));
            Editor.HelpRegistry.Register(First, "音频", () => new Editor.HelpModule
            {
                Guides = new[]
                {
                    new Editor.HelpPage("shared", "播放", "音频", "音频操作", new[]
                    {
                        Editor.HelpBlock.Code("控制", "播放中", code)
                    })
                }
            });
            var window = ScriptableObject.CreateInstance<Editor.HelpWindow>();
            var previous = EditorWindow.focusedWindow;
            try
            {
                window.SelectModule(First);
                window.ShowUtility();
                window.position = new Rect(60, 60, 980, 620);
                var root = window.rootVisualElement;
                var scroll = root.Q<ScrollView>("help-code-scroll");
                yield return Until(() => Mathf.Abs(root.layout.width - 980) < 1 &&
                    scroll.contentViewport.layout.height > 0 && Get<object>(window, "_restore") == null);
                yield return null;
                Assert.That(root.Q("help-back").worldBound.center.y,
                    Is.EqualTo(root.Q("ProjectHelpSearch").worldBound.center.y).Within(2));
                Assert.That(scroll.Q("help-code").worldBound.yMax,
                    Is.LessThanOrEqualTo(scroll.contentViewport.worldBound.yMax + 1));
                Assert.That(scroll.verticalScroller.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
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
        public void HighlightInvalidationIncludesSameQueryRefreshAndModuleSwitch()
        {
            Editor.HelpRegistry.Register(First, "模块甲", () => PageModule("等待甲"));
            Editor.HelpRegistry.Register(Second, "模块乙", () => PageModule("等待乙"));
            var window = ScriptableObject.CreateInstance<Editor.HelpWindow>();
            try
            {
                window.SelectModule(First);
                Set(window, "search", "等待");
                UpdateResults(window);
                var highlight = Get<Editor.HelpSearchHighlight>(window, "_highlights");
                var ranges = highlight.GetRanges("等待原文");
                Assert.That(ranges, Is.Not.Empty);
                Set(window, "_filterKey", null);
                UpdateResults(window);
                Assert.That(highlight.GetRanges("等待原文"), Is.Not.SameAs(ranges));
                Set(window, "search", " \t ");
                UpdateResults(window);
                Assert.That(highlight.GetRanges("等待原文"), Is.Empty);
                Set(window, "search", "等待");
                UpdateResults(window);
                window.SelectModule(Second);
                Assert.That(highlight.GetRanges("等待原文"), Is.Empty);
                Assert.That(window.minSize, Is.EqualTo(new Vector2(440, 360)));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(window);
            }
        }

        [UnityTest]
        public IEnumerator ReadingStylesHaveSeparateHierarchyAndRebuildWithoutChangingSharedStyles()
        {
            var shared = new[] { EditorStyles.label, EditorStyles.foldout, EditorStyles.popup,
                EditorStyles.toolbarButton, EditorStyles.toolbarSearchField, EditorStyles.helpBox };
            var heights = shared.Select(style => style.fixedHeight).ToArray();
            var fonts = shared.Select(style => style.fontSize).ToArray();
            const string Title = "标题 <color> 屏幕";
            const string Summary = "屏幕上的 <color> 是原文。\n第二行显示屏幕的宽度。";
            Editor.HelpRegistry.Register(First, "排版", () => new Editor.HelpModule
            {
                Guides = new[]
                {
                    new Editor.HelpPage("shared", Title, "入门", Summary, Editor.HelpBlock.Paragraph("使用", "正文"))
                }
            });
            var window = ScriptableObject.CreateInstance<Editor.HelpWindow>();
            var previous = EditorWindow.focusedWindow;
            try
            {
                window.SelectModule(First);
                window.ShowUtility();
                window.position = new Rect(100, 100, 900, 520);
                var root = window.rootVisualElement;
                yield return Until(() => Mathf.Abs(root.layout.width - 900) < 1);
                var original = root.Q<Label>(className: "help-title");
                Invoke(window, "CreateGUI");
                yield return Until(() => root.Q<Label>(className: "help-title")?.layout.height > 0);
                var title = root.Q<Label>(className: "help-title");
                Assert.That(title, Is.Not.SameAs(original));
                Assert.That(title.text, Is.EqualTo(Title));
                Assert.That(title.selection.isSelectable, Is.True);
                Assert.That(title.enableRichText, Is.False);
                Assert.That(root.Query("ProjectHelpSearch").ToList(), Has.Count.EqualTo(1));
                Assert.That(root.Query<IMGUIContainer>().ToList(), Is.Empty);
                var sizes = new[] { "help-title", "help-heading", "help-body", "help-small" }
                    .Select(name => root.Q<Label>(className: name).resolvedStyle.fontSize);
                Assert.That(sizes, Is.EqualTo(new[] { 24f, 18f, 15f, 12f }));
                var search = root.Q<ToolbarSearchField>("ProjectHelpSearch");
                float originalHeight = title.layout.height;
                search.value = "屏幕";
                var selected = root.Q<Label>(className: "help-title");
                Assert.That(selected.text, Is.EqualTo(Title));
                Assert.That(selected.selection.isSelectable, Is.True);
                Assert.That(selected.enableRichText, Is.False);
                var overlay = selected.parent.Q(className: "help-match");
                var body = root.Q<Label>(className: "help-body");
                var caption = root.Q<Label>(className: "help-caption");
                yield return Until(() => selected.layout.height > 0 && overlay.layout.height > 0 && body.layout.height > 0);
                Assert.That(overlay.pickingMode, Is.EqualTo(PickingMode.Ignore));
                yield return Until(() => overlay.Q(className: "help-match-background")?.layout.width > 0);
                var mark = overlay.Q(className: "help-match-background");
                Assert.That(mark.layout.height, Is.GreaterThan(0));
                Assert.That(mark.resolvedStyle.backgroundColor.a, Is.GreaterThan(0));
                Assert.That(mark.resolvedStyle.opacity, Is.GreaterThan(0));
                Assert.That(mark.worldBound.xMin, Is.GreaterThan(selected.worldBound.xMin));
                Assert.That(mark.worldBound.xMax, Is.LessThanOrEqualTo(selected.worldBound.xMax));
                Assert.That(selected.layout.height, Is.EqualTo(originalHeight).Within(1));
                Assert.That(overlay.worldBound.y, Is.EqualTo(selected.worldBound.y).Within(1));
                Assert.That(overlay.layout.height, Is.EqualTo(selected.layout.height).Within(1));
                Assert.That(selected.worldBound.yMax, Is.LessThanOrEqualTo(body.worldBound.yMin));
                Assert.That(caption.layout.height, Is.GreaterThan(0));
                Assert.That(body.text, Is.EqualTo(Summary));
                var highlights = body.parent.Q(className: "help-match");
                yield return Until(() => highlights.childCount == 2 && highlights[1].layout.height > 0);
#if !UNITY_6000_3_OR_NEWER
                var measurement = body.parent.Q<Label>(className: "help-measure");
                Assert.That(measurement.selection.isSelectable, Is.True);
                Assert.That(measurement.tabIndex, Is.EqualTo(-1));
                Assert.That(measurement.pickingMode, Is.EqualTo(PickingMode.Ignore));
#endif
                Assert.That(highlights[0].worldBound.x, Is.EqualTo(body.worldBound.x).Within(1));
                Assert.That(highlights[1].worldBound.x, Is.GreaterThan(highlights[0].worldBound.x));
                Assert.That(highlights[1].worldBound.y, Is.GreaterThan(highlights[0].worldBound.y));
                Assert.That(highlights[1].worldBound.yMax, Is.LessThanOrEqualTo(body.worldBound.yMax + 2));
                search.value = "无结果";
                Assert.That(root.Q("help-empty"), Is.Not.Null);
                search.value = "";
                Click(window, root.Q("help-tab-2").worldBound.center);
                Assert.That(root.Q<Label>("help-empty").text, Does.Contain("未提供关于"));
                Assert.That(shared.Select(style => style.fixedHeight), Is.EqualTo(heights));
                Assert.That(shared.Select(style => style.fontSize), Is.EqualTo(fonts));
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

        [TestCase("屏幕与屏幕", "屏幕", 0, 2, 3, 5)]
        [TestCase("屏幕屏幕", "屏幕", 0, 4)]
        [TestCase("屏幕", "屏幕 Delay", 0, 2)]
        [TestCase("屏幕 Delay", "屏幕\t\r\nDelay", 0, 2, 3, 8)]
        [TestCase("Delay delay DELAY", "delay DELAY", 0, 5, 6, 11, 12, 17)]
        [TestCase("banana", "ana nan", 1, 6)]
        [TestCase("Task<T> <color> a+b", "Task<T> <color> a+b", 0, 7, 8, 15, 16, 19)]
        [TestCase("屏幕 Delay", "不存在")]
        [TestCase("屏幕 Delay", " \t\r\n")]
        public void HighlightRangesUseLiteralCaseInsensitiveOverlappingTerms(string text, string query, params int[] expected)
        {
            var highlight = new Editor.HelpSearchHighlight();
            var original = text;
            highlight.SetQuery(query);
            Assert.That(highlight.GetRanges(text).SelectMany(range => new[] { range.Start, range.End }), Is.EqualTo(expected));
            Assert.That(text, Is.EqualTo(original));
            highlight.SetQuery("");
            Assert.That(highlight.GetRanges(text), Is.Empty);
        }

        [UnityTest]
        public IEnumerator HighlightGeometryUsesActualFontAcrossWrappedAndExplicitLines()
        {
            var probe = ScriptableObject.CreateInstance<RenderingProbe>();
            var previous = EditorWindow.focusedWindow;
            try
            {
                probe.Draw = () =>
                {
                    var style = new GUIStyle(EditorStyles.label)
                    {
                        fontSize = 14,
                        wordWrap = true,
                        richText = false,
                        alignment = TextAnchor.UpperLeft,
                        padding = new RectOffset(0, 0, 3, 4)
                    };
                    foreach (var text in new[] { "屏幕屏幕屏幕屏幕屏幕", "Delay\r\n屏幕 Delay", "Delay\n屏幕 Delay", "A\r\nB\r\nC", "A\U0001F600B", "Task<T> a+b <color>" })
                    {
#if UNITY_6000_2_OR_NEWER
                        // 明确列出预期元素索引，不复用被测产品的转换算法。
                        var cursorIndices = text switch
                        {
                            "Delay\r\n屏幕 Delay" => new[] { 0, 1, 2, 3, 4, 5, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14 },
                            "A\r\nB\r\nC" => new[] { 0, 1, 1, 2, 3, 3, 4, 5 },
                            "A\U0001F600B" => new[] { 0, 1, 1, 2, 3 },
                            _ => null
                        };
                        int CursorIndex(int sourceIndex) => cursorIndices == null ? sourceIndex : cursorIndices[sourceIndex];
#else
                        int CursorIndex(int sourceIndex) => sourceIndex;
#endif
                        foreach (var width in new[] { 32f, 71f, 240f })
                        {
                            var rect = new Rect(12, 12, width, style.CalcHeight(new GUIContent(text), width));
                            var fragments = Editor.HelpSearchHighlight.BuildFragments(text, style, rect,
                                new[] { new Editor.HelpSearchHighlight.Range(0, text.Length) });
                            Assert.That(fragments, Is.Not.Empty);
                            foreach (var fragment in fragments)
                            {
                                Assert.That(fragment.xMin, Is.GreaterThanOrEqualTo(rect.xMin));
                                Assert.That(fragment.xMax, Is.LessThanOrEqualTo(rect.xMax));
                                Assert.That(fragment.yMin, Is.GreaterThanOrEqualTo(rect.yMin));
                                Assert.That(fragment.yMax, Is.LessThanOrEqualTo(rect.yMax));
                                Assert.That(fragment.height, Is.LessThanOrEqualTo(style.lineHeight + 0.01f));
                            }
                            var content = new GUIContent(text);
                            for (var i = 0; i < text.Length; i++)
                            {
                                if (char.IsWhiteSpace(text[i]) || (i > 0 && char.IsLowSurrogate(text[i]) && char.IsHighSurrogate(text[i - 1])))
                                {
                                    continue;
                                }

                                var cursor = style.GetCursorPixelPosition(rect, content, CursorIndex(i));
                                var covered = fragments.Any(fragment => Mathf.Abs(fragment.y - cursor.y) < 0.5f &&
                                    cursor.x >= fragment.xMin - 0.5f && cursor.x < fragment.xMax);
                                if (!covered)
                                {
                                    var unwrapped = new GUIStyle(style) { wordWrap = false };
                                    var first = Math.Max(0, i - 1);
                                    var carets = Enumerable.Range(first, Math.Min(text.Length, i + 1) - first + 1)
                                        .Select(index => $"{index}->{CursorIndex(index)}:wrapped={style.GetCursorPixelPosition(rect, content, CursorIndex(index)):F3},unwrapped={unwrapped.GetCursorPixelPosition(rect, content, CursorIndex(index)):F3}");
                                    Assert.Fail($"Missing glyph {i} at {width}; text={text.Replace("\r", "\\r").Replace("\n", "\\n")}; rect={rect:F3}; lineHeight={style.lineHeight}; font={style.font}; clipping={style.clipping}; fixed={style.fixedWidth}/{style.fixedHeight}; dpi={EditorGUIUtility.pixelsPerPoint}\n" +
                                        string.Join("; ", carets) + "\nfragments=" + string.Join("; ", fragments.Select(fragment => fragment.ToString("F3"))));
                                }
                            }

                            var singleRanges = text switch
                            {
                                "Delay\r\n屏幕 Delay" => new[] { new Editor.HelpSearchHighlight.Range(7, 8), new Editor.HelpSearchHighlight.Range(14, 15) },
                                "A\r\nB\r\nC" => new[] { new Editor.HelpSearchHighlight.Range(3, 4), new Editor.HelpSearchHighlight.Range(6, 7) },
                                "A\U0001F600B" => new[] { new Editor.HelpSearchHighlight.Range(3, 4) },
                                _ => Array.Empty<Editor.HelpSearchHighlight.Range>()
                            };
                            foreach (var range in singleRanges)
                            {
                                var single = Editor.HelpSearchHighlight.BuildFragments(text, style, rect, new[] { range });
                                Assert.That(single, Has.Length.EqualTo(1), $"Single match [{range.Start},{range.End}) at {width}");
                                var start = style.GetCursorPixelPosition(rect, content, CursorIndex(range.Start));
                                var end = style.GetCursorPixelPosition(rect, content, CursorIndex(range.End));
                                Assert.That(single[0].width, Is.GreaterThan(0));
                                Assert.That(single[0].xMin, Is.EqualTo(start.x).Within(0.5f));
                                Assert.That(single[0].yMin, Is.EqualTo(start.y).Within(0.5f));
                                Assert.That(single[0].xMax, Is.EqualTo(end.x).Within(0.5f));
                            }

                            var lineBreak = text.IndexOf("\r\n", StringComparison.Ordinal);
                            if (lineBreak >= 0)
                            {
                                Assert.That(Editor.HelpSearchHighlight.BuildFragments(text, style, rect,
                                    new[] { new Editor.HelpSearchHighlight.Range(lineBreak, lineBreak + 2) }), Is.Empty);
                            }
                        }
                    }

                    var highlight = new Editor.HelpSearchHighlight();
                    highlight.SetQuery("屏幕");
                    var size = new Vector2(90, 200);
                    var cached = highlight.GetFragments("屏幕屏幕屏幕", style, size);
                    Assert.That(highlight.GetFragments("屏幕屏幕屏幕", style, size), Is.SameAs(cached));
                    var translated = Editor.HelpSearchHighlight.BuildFragments("屏幕屏幕屏幕", style,
                        new Rect(new Vector2(47, 83), size), highlight.GetRanges("屏幕屏幕屏幕"));
                    Assert.That(translated.Length, Is.EqualTo(cached.Length));
                    for (var i = 0; i < cached.Length; i++)
                    {
                        Assert.That(translated[i].x - cached[i].x, Is.EqualTo(47).Within(0.01f));
                        Assert.That(translated[i].y - cached[i].y, Is.EqualTo(83).Within(0.01f));
                        Assert.That(translated[i].width, Is.EqualTo(cached[i].width).Within(0.01f));
                        Assert.That(translated[i].height, Is.EqualTo(cached[i].height).Within(0.01f));
                    }
                    var boundaryText = "屏幕屏幕屏幕";
                    var boundaryRect = new Rect(0, 0, 32, 200);
                    for (var i = 0; i < boundaryText.Length - 1; i++)
                    {
                        var a = style.GetCursorPixelPosition(boundaryRect, new GUIContent(boundaryText), i);
                        var b = style.GetCursorPixelPosition(boundaryRect, new GUIContent(boundaryText), i + 1);
                        if (Mathf.Abs(a.y - b.y) < 0.5f)
                        {
                            continue;
                        }

                        var fragment = Editor.HelpSearchHighlight.BuildFragments(boundaryText, style, boundaryRect,
                            new[] { new Editor.HelpSearchHighlight.Range(i, i + 1) }).Single();
                        var glyphWidth = style.CalcSize(new GUIContent(boundaryText.Substring(i, 1))).x - style.padding.horizontal;
                        Assert.That(fragment.xMax, Is.EqualTo(a.x + glyphWidth).Within(0.5f));
                    }
                    Assert.That(highlight.GetFragments("屏幕屏幕屏幕", style, new Vector2(32, 200)), Is.Not.SameAs(cached));
                    highlight.ClearGeometry();
                    Assert.That(highlight.GetFragments("屏幕屏幕屏幕", style, size), Is.Not.SameAs(cached));
                    highlight.Clear();
                    Assert.That(highlight.GetFragments("屏幕屏幕屏幕", style, size), Is.Empty);
                };
                probe.ShowUtility();
                probe.Repaint();
                for (var frame = 0; frame < 30 && !probe.Completed; frame++)
                {
                    yield return null;
                }

                Assert.That(probe.Completed, Is.True, "No IMGUI Repaint received");
                if (probe.Failure != null)
                {
                    throw probe.Failure;
                }
            }
            finally
            {
                probe.Close();
                if (previous)
                {
                    previous.Focus();
                }
            }
        }

        private sealed class RenderingProbe : EditorWindow
        {
            internal Action Draw;
            internal bool Once = true;
            internal bool Completed;
            internal int Repaints;
            internal Exception Failure;
            private void OnGUI()
            {
                if (Once && (Completed || Event.current.type != EventType.Repaint))
                {
                    return;
                }

                try
                {
                    Draw();
                }
                catch (ExitGUIException)
                {
                    Completed = true;
                    throw;
                }
                catch (Exception exception)
                {
                    Failure = exception;
                }
                if (Event.current.type == EventType.Repaint)
                {
                    Repaints++;
                }

                Completed = true;
            }
        }

        [UnityTest]
        public IEnumerator HighlightKeepsNativeSelectionAndScrolledCodeCopyUnmodified()
        {
            var probe = ScriptableObject.CreateInstance<RenderingProbe>();
            var previous = EditorWindow.focusedWindow;
            var text = "Task<T> Delay(string label = \"屏幕 <color> a+b\");";
            var code = new string(' ', 18) + text + "\n" + text;
            const string ShortCode = "int value = 1;";
            var first = Vector2.zero;
            var last = Vector2.zero;
            try
            {
                probe.Once = false;
                var style = new GUIStyle(EditorStyles.label)
                {
                    fontSize = 14,
                    richText = false,
                    wordWrap = true,
                    alignment = TextAnchor.UpperLeft,
                    padding = new RectOffset()
                };
                var unwrapped = new GUIStyle(style) { wordWrap = false };
                var wrappedRenderer = new Common.CSharpCodeRenderer(style, EditorGUIUtility.isProSkin);
                var codeRenderer = new Common.CSharpCodeRenderer(unwrapped, EditorGUIUtility.isProSkin);
                var highlight = new Editor.HelpSearchHighlight();
                highlight.SetQuery("Task<T> 屏幕 <color> a+b");
                probe.Draw = () =>
                {
                    var selectionColor = GUI.skin.settings.selectionColor;
                    var rect = new Rect(10, 10, 290, 90);
                    first = style.GetCursorPixelPosition(rect, new GUIContent(text), 0) + new Vector2(1, style.lineHeight * 0.5f);
                    last = style.GetCursorPixelPosition(rect, new GUIContent(text), text.Length) + new Vector2(2, style.lineHeight * 0.5f);
                    highlight.Draw(rect, text, style, new Color(1, 0.8f, 0.2f, 0.32f));
                    wrappedRenderer.DrawSelectable(rect, text);
                    var scroll = GUI.BeginScrollView(new Rect(10, 110, 290, 80), new Vector2(65, 5), new Rect(0, 0, 800, 160));
                    var codeRect = new Rect(new Vector2(8, 5), codeRenderer.GetNaturalSize(code));
                    var viewport = new Rect(scroll, new Vector2(290, 80));
                    var visible = codeRenderer.GetVisibleRuns(codeRect, code, viewport);
                    highlight.DrawVisibleCode(codeRect, code, unwrapped, visible, new Color(1, 0.8f, 0.2f, 0.32f));
                    codeRenderer.DrawSelectable(codeRect, code, visible, new Rect(8, 5, 780, codeRect.height));
                    GUI.EndScrollView();

                    var shortRect = new Rect(new Vector2(10, 198), codeRenderer.GetNaturalSize(ShortCode));
                    var shortSelection = new Rect(shortRect.position, new Vector2(290, shortRect.height));
                    var shortVisible = codeRenderer.GetVisibleRuns(shortRect, ShortCode, shortSelection);
                    codeRenderer.DrawSelectable(shortRect, ShortCode, shortVisible, shortSelection);
                    Assert.That(GUI.skin.settings.selectionColor, Is.EqualTo(selectionColor));
                };
                probe.position = new Rect(100, 100, 330, 250);
                probe.ShowUtility();
                probe.Focus();
                probe.Repaint();
                for (var frame = 0; frame < 30 && probe.Repaints == 0; frame++)
                {
                    yield return null;
                }

                Assert.That(probe.Repaints, Is.GreaterThan(0));
                if (probe.Failure != null)
                {
                    throw probe.Failure;
                }

                using var clipboard = new TestClipboard();
                clipboard.Write(() => EditorGUIUtility.systemCopyBuffer = "__helpkit_copy_sentinel");
                probe.SendEvent(new Event { type = EventType.MouseDown, button = 0, clickCount = 1, mousePosition = first });
                probe.SendEvent(new Event { type = EventType.MouseDrag, button = 0, mousePosition = last });
                probe.SendEvent(new Event { type = EventType.MouseUp, button = 0, mousePosition = last });
                clipboard.Write(() => probe.SendEvent(EditorGUIUtility.CommandEvent("Copy")));
                Assert.That(clipboard.ReadText() == text, Is.True);
                probe.SendEvent(new Event { type = EventType.MouseDown, button = 0, clickCount = 1, mousePosition = new Vector2(80, 132) });
                probe.SendEvent(new Event { type = EventType.MouseUp, button = 0, mousePosition = new Vector2(80, 132) });
                probe.SendEvent(EditorGUIUtility.CommandEvent("SelectAll"));
                clipboard.Write(() => probe.SendEvent(EditorGUIUtility.CommandEvent("Copy")));
                Assert.That(clipboard.ReadText() == code, Is.True);
                probe.SendEvent(new Event { type = EventType.MouseDown, button = 0, clickCount = 1, mousePosition = new Vector2(260, 205) });
                probe.SendEvent(new Event { type = EventType.MouseUp, button = 0, mousePosition = new Vector2(260, 205) });
                probe.SendEvent(EditorGUIUtility.CommandEvent("SelectAll"));
                clipboard.Write(() => probe.SendEvent(EditorGUIUtility.CommandEvent("Copy")));
                Assert.That(clipboard.ReadText() == ShortCode, Is.True);
                if (probe.Failure != null)
                {
                    throw probe.Failure;
                }
            }
            finally
            {
                probe.Close();
                if (previous)
                {
                    previous.Focus();
                }
            }
        }

        [UnityTest]
        public IEnumerator LabelFittingKeepsTextElementsAndPreservesTheOriginalTooltip()
        {
            yield return RunGuiAction(() =>
            {
                const string Prefix = "A\u0301\U0001F600";
                const string Title = Prefix + "WWWWWW";
                var style = EditorStyles.label;
                var label = new GUIContent(Title, "详情");
                Common.ImGuiText.FitLabel(label, style, style.CalcSize(label).x);
                Assert.That(label.text, Is.EqualTo(Title));

                float width = style.CalcSize(new GUIContent(Prefix + "…")).x;
                Common.ImGuiText.FitLabel(label, style, width);
                Assert.That(label.text, Is.EqualTo(Prefix + "…"));
                Assert.That(label.tooltip, Is.EqualTo("详情"));

                Common.ImGuiText.FitLabel(label, style, 0);
                Assert.That(label.text, Is.EqualTo("…"));
                Common.ImGuiText.FitLabel(label, style, 0, hideIfTooNarrow: true);
                Assert.That(label.text, Is.Empty);
            });
        }

        [UnityTest]
        public IEnumerator CSharpCodeViewportKeepsPartialRowsAtBothEdges()
        {
            const string Row = "\tconst string Label = \"屏幕\U0001F600\"; // match";
            const int RowCount = 80;
            const int Middle = 47;
            var source = string.Join("\r\n", Enumerable.Repeat(Row, RowCount));
            var rowLength = Row.Length + 2;

            yield return RunGuiAction(() =>
            {
                var style = new GUIStyle(EditorStyles.label)
                {
                    alignment = TextAnchor.UpperLeft,
                    padding = new RectOffset(),
                    wordWrap = false
                };
                var renderer = new Common.CSharpCodeRenderer(style, EditorGUIUtility.isProSkin);
                var size = renderer.GetNaturalSize(source);
                var rect = new Rect(new Vector2(10, 8), size);
                var cursor = new Common.ImGuiTextCursor(source, style, new Rect(Vector2.zero, size));
                var top = rect.y + cursor.GetPosition(Middle * rowLength + 1).y;
                var next = rect.y + cursor.GetPosition((Middle + 1) * rowLength + 1).y;
                var viewport = Rect.MinMaxRect(rect.x + 10, top + 2, rect.xMax, next + 2);
                var visible = renderer.GetVisibleRuns(rect, source, viewport);
                Assert.That(visible.IsEmpty, Is.False);
                Assert.That(visible.SourceStart, Is.InRange((Middle - 1) * rowLength, Middle * rowLength + 1));
                Assert.That(visible.SourceEnd, Is.InRange((Middle + 1) * rowLength + Row.Length, (Middle + 2) * rowLength));
                viewport.width *= 0.5f;
                Assert.That(renderer.GetVisibleRuns(rect, source, viewport).Runs, Is.SameAs(visible.Runs));
                viewport.y = rect.yMax + 5;
                Assert.That(renderer.GetVisibleRuns(rect, source, viewport).IsEmpty, Is.True);
            });
        }

        [UnityTest]
        public IEnumerator CSharpColorsKeepLiteralSourceAndFollowWrappedPositions()
        {
            const string Source = "#if UNITY_EDITOR\r\npublic abstract class Module<T>\r\n" +
                "\tconst string Tag = \"</color>\"; // 屏幕\U0001F600\r\n    int Count = 0x2A;";
            var tokens = Common.CSharpSyntax.Tokenize(Source)
                .Select(token => (Source.Substring(token.Start, token.Length), token.Kind))
                .ToArray();
            Assert.That(tokens, Does.Contain(("#if UNITY_EDITOR", Common.CSharpTokenKind.Directive)));
            Assert.That(tokens, Does.Contain(("public", Common.CSharpTokenKind.Keyword)));
            Assert.That(tokens, Does.Contain(("Module", Common.CSharpTokenKind.Type)));
            Assert.That(tokens, Does.Contain(("\"</color>\"", Common.CSharpTokenKind.String)));
            Assert.That(tokens, Does.Contain(("// 屏幕\U0001F600", Common.CSharpTokenKind.Comment)));
            Assert.That(tokens, Does.Contain(("0x2A", Common.CSharpTokenKind.Number)));

            yield return RunGuiAction(() =>
            {
                var style = new GUIStyle(EditorStyles.label)
                {
                    fontSize = 14,
                    richText = false,
                    wordWrap = true,
                    alignment = TextAnchor.UpperLeft,
                    padding = new RectOffset()
                };
                var renderer = new Common.CSharpCodeRenderer(style, EditorGUIUtility.isProSkin);
                var width = new Vector2(128, 340);
                var runs = renderer.GetRuns(Source, width);
                Assert.That(renderer.GetRuns(Source, width), Is.SameAs(runs));
                Assert.That(runs.Select(run => run.Position.y).Distinct().Count(), Is.GreaterThan(4));
                Assert.That(string.Concat(runs.SelectMany(run => run.Content.text).Where(ch => !char.IsWhiteSpace(ch))),
                    Is.EqualTo(string.Concat(Source.Where(ch => !char.IsWhiteSpace(ch)))));
                var declaration = runs.Single(run => run.Kind == Common.CSharpTokenKind.Type &&
                    run.Content.text == "Module");
                var match = Editor.HelpSearchHighlight.BuildFragments(Source, style, new Rect(Vector2.zero, width),
                    new[] { new Editor.HelpSearchHighlight.Range(Source.IndexOf("Module", StringComparison.Ordinal),
                        Source.IndexOf("Module", StringComparison.Ordinal) + "Module".Length) }).Single();
                var paintedStyle = new GUIStyle(style) { wordWrap = false, clipping = TextClipping.Overflow };
                var paintedRect = new Rect(declaration.Position, width - declaration.Position);
                var paintedCaret = paintedStyle.GetCursorPixelPosition(paintedRect, declaration.Content, 0);
                Assert.That(paintedCaret.x, Is.EqualTo(match.xMin).Within(0.5f));
                Assert.That(paintedCaret.y, Is.EqualTo(match.yMin).Within(0.5f));
                Assert.That(renderer.GetRuns(Source, new Vector2(540, 340)), Is.Not.SameAs(runs));
            });
        }

        [UnityTest]
        public IEnumerator ActualReaderKeepsRawBlocksHistoryAndBothCodeScrollAxes()
        {
            var type = typeof(Fixtures.ApiFixture<>);
            var notice = string.Concat(Enumerable.Repeat("等待提示 Delay 屏幕。", 12));
            var code = string.Join("\r\n", Enumerable.Repeat("Task<T> Delay 屏幕 <color> a+b " + new string('x', 180), 35));
            var documentation = new Editor.HelpDocumentation("等待 Delay Run 摘要", "Run 返回原文", "Run 备注原文",
                new[] { new Editor.HelpParameter("value", "Run 参数原文") }, new[] { new Editor.HelpParameter("T", "Run 类型参数原文") });
            Editor.HelpRegistry.Register(First, "窗口集成验证", () => new Editor.HelpModule
            {
                Guides = new[]
                {
                    new Editor.HelpPage("shared", "等待甲", "测试", "等待摘要 Delay", new[]
                    {
                        Editor.HelpBlock.Notice("等待提示", notice), Editor.HelpBlock.Code("Delay 代码", "原文只读", code),
                        Editor.HelpBlock.Link("等待链接 Delay", "next")
                    }) { RelatedTypes = new[] { type } },
                    new Editor.HelpPage("next", "等待乙", "测试", "等待摘要 Delay", new[] { Editor.HelpBlock.Paragraph("", "等待正文 Delay") })
                },
                ApiTypes = new[] { new Editor.HelpApiTypeDefinition(type, "测试 API") },
                Documentation = _ => documentation
            });
            var window = ScriptableObject.CreateInstance<Editor.HelpWindow>();
            var previous = EditorWindow.focusedWindow;
            try
            {
                window.SelectModule(First);
                Set(window, "search", "等待 Delay");
                Set(window, "_filterKey", null);
                window.ShowUtility();
                window.position = new Rect(100, 100, 800, 700);
                var root = window.rootVisualElement;
                var reader = root.Q<ScrollView>("help-reader");
                var highlight = Get<Editor.HelpSearchHighlight>(window, "_highlights");
                var ranges = Get<Dictionary<string, Editor.HelpSearchHighlight.Range[]>>(highlight, "_ranges");
                // 代码块只在可见区域的 Repaint 中测量命中。等待新页面完成滚动还原再定位。
                var block = reader.Q<ScrollView>("help-code-scroll");
                yield return Until(() => Mathf.Abs(root.layout.width - 800) < 1 &&
                    block.layout.height > 0 && Get<object>(window, "_restore") == null);
                reader.ScrollTo(block);
                window.Repaint();
                yield return Until(() => ranges.ContainsKey(code));

                Assert.That(ranges.ContainsKey(notice), Is.True, "Notice did not use the original text highlighter");
                Assert.That(ranges.ContainsKey(code), Is.True, "Code did not use the original text highlighter");
                Assert.That(ranges.ContainsKey("等待链接 Delay"), Is.True);
                var originalRanges = ranges[notice];
                var collapsed = Get<List<string>>(window, "collapsedGroups");
                var searching = Get<HashSet<string>>(window, "_searchCollapsed");
                var details = Get<HashSet<string>>(window, "_detailExpanded");
                collapsed.Add("saved-normal");
                searching.Add("saved-search");
                details.Add("saved-detail");
                var next = root.Q<Button>("help-page-next");
                yield return Until(() => next.layout.height > 0);
                Click(window, next.worldBound.center);
                Assert.That(Get<string>(window, "guideId"), Is.EqualTo("next"));
                Assert.That(highlight.GetRanges(notice), Is.Not.SameAs(originalRanges));
                collapsed.Remove("saved-normal");
                searching.Remove("saved-search");
                Click(window, root.Q("help-back").worldBound.center);
                Assert.That(Get<string>(window, "guideId"), Is.EqualTo("shared"));
                Assert.That(Get<List<string>>(window, "collapsedGroups").Contains("saved-normal"), Is.True);
                Assert.That(searching.Contains("saved-search"), Is.True);
                Assert.That(details.Contains("saved-detail"), Is.True);
                var scrolling = root.Q<ScrollView>("help-code-scroll");
                foreach (var width in new[] { 440f, 800f, 1200f })
                {
                    window.position = new Rect(100, 100, width, 700);
                    yield return Until(() => Mathf.Abs(root.layout.width - width) < 1 &&
                        Get<object>(window, "_restore") == null &&
                        scrolling.horizontalScroller.highValue > 0 && scrolling.verticalScroller.highValue > 0 &&
                        Mathf.Abs(reader.layout.width - (width == 440f ? width : width - 230)) < 8);
                    scrolling.scrollOffset = new Vector2(10000, 10000);
                    yield return null;
                    Assert.That(scrolling.scrollOffset.x, Is.GreaterThan(0), "Code must still scroll horizontally");
                    Assert.That(scrolling.scrollOffset.y, Is.GreaterThan(0), "Code must still scroll vertically");
                    Assert.That(reader.layout.width, Is.GreaterThanOrEqualTo(400));
                }
                var copy = root.Q<Button>("help-copy");
                reader.ScrollTo(copy);
                yield return null;
                using (var clipboard = new TestClipboard())
                {
                    clipboard.Write(() => Click(window, copy.worldBound.center));
                    Assert.That(clipboard.ReadText() == code, Is.True);
                }
                Click(window, root.Q("help-tab-1").worldBound.center);
                Assert.That(Get<int>(window, "tab"), Is.EqualTo(1));
                var api = Get<Editor.HelpApiType[]>(window, "_index")[0];
                var entry = api.Entries.First(member => member.Name == "Run");
                details.Add(api.Id + "\n" + entry.Signature);
                root.Q<ToolbarSearchField>("ProjectHelpSearch").value = "Run";
                yield return Until(() => ranges.ContainsKey(api.Declaration) && reader.Q("help-signature")?.layout.height > 0);
                reader.ScrollTo(reader.Q("help-signature"));
                window.Repaint();
                yield return Until(() => ranges.ContainsKey(entry.Signature) && ranges.ContainsKey(documentation.Returns));

                Assert.That(ranges.ContainsKey(api.Declaration), Is.True);
                Assert.That(ranges.ContainsKey(entry.Signature), Is.True);
                Assert.That(ranges.ContainsKey("Run 参数原文"), Is.True);
                Assert.That(ranges.ContainsKey("Run 类型参数原文"), Is.True);
                Assert.That(ranges.ContainsKey(documentation.Returns), Is.True);
                Assert.That(ranges.ContainsKey(documentation.Remarks), Is.True);
                Assert.That(code, Does.Contain("<color>").And.Contain("\r\n"));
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

        [UnityTest]
        public IEnumerator BackRestoresReaderAndCodePositionAfterLayout()
        {
            var code = string.Join("\n", Enumerable.Repeat("int value = 1; // " + new string('x', 180), 60));
            Editor.HelpRegistry.Register(First, "滚动恢复", () => new Editor.HelpModule
            {
                Guides = new[]
                {
                    new Editor.HelpPage("first", "原页", "使用指南", "示例",
                        Editor.HelpBlock.Code("代码", "", code), Editor.HelpBlock.Code("未滚动", "", "int n = 1;")),
                    new Editor.HelpPage("second", null, "使用指南", "短页")
                }
            });
            var window = ScriptableObject.CreateInstance<Editor.HelpWindow>();
            var previous = EditorWindow.focusedWindow;
            try
            {
                window.SelectModule(First);
                window.ShowUtility();
                window.position = new Rect(100, 100, 900, 400);
                var root = window.rootVisualElement;
                var reader = root.Q<ScrollView>("help-reader");
                var block = reader.Q<ScrollView>("help-code-scroll");
                yield return Until(() => Mathf.Abs(root.layout.width - 900) < 1 &&
                    reader.verticalScroller.highValue > 40 && block.horizontalScroller.highValue > 75 &&
                    block.verticalScroller.highValue > 90 && Get<object>(window, "_restore") == null);
                Assert.That(root.Q("help-tab-0").parent.ClassListContains("yl-tab-active"), Is.True);
                Assert.That(reader.Query<Label>(className: "help-small").ToList()
                    .Any(label => label.text == "使用指南"), Is.False, "正文不再重复当前页签。");
                reader.scrollOffset = new Vector2(0, 40);
                block.scrollOffset = new Vector2(75, 90);
                Click(window, root.Q("help-page-first").worldBound.center);
                Assert.That(Get<ICollection>(window, "_history").Count, Is.Zero);
                Assert.That(reader.Q<ScrollView>("help-code-scroll"), Is.SameAs(block));

                Assert.That(root.Q("help-page-second").Q<Label>().text, Is.EqualTo("second"));
                Click(window, root.Q("help-page-second").worldBound.center);
                yield return Until(() => reader.Q("help-code-scroll") == null && reader.scrollOffset.y == 0);
                var offsets = Get<Dictionary<string, Vector2>>(window, "_codeScroll");
                Assert.That(offsets, Has.Count.EqualTo(1), "未滚动的代码块不需要保存位置。");
                Click(window, root.Q("help-back").worldBound.center);
                yield return Until(() => reader.Q("help-code-scroll")?.layout.height > 0 &&
                    Get<object>(window, "_restore") == null);
                var restored = reader.Q<ScrollView>("help-code-scroll");
                Assert.That(reader.scrollOffset.y, Is.EqualTo(40).Within(1));
                Assert.That(restored.scrollOffset.x, Is.EqualTo(75).Within(1));
                Assert.That(restored.scrollOffset.y, Is.EqualTo(90).Within(1));
                Assert.That(Get<ICollection>(window, "_history").Count, Is.Zero);

                restored.scrollOffset = Vector2.zero;
                Click(window, root.Q("help-page-second").worldBound.center);
                yield return Until(() => reader.Q("help-code-scroll") == null && Get<object>(window, "_restore") == null);
                Assert.That(offsets, Is.Empty, "滚回原点后清除上次记录。");
                Click(window, root.Q("help-back").worldBound.center);
                yield return Until(() => reader.Q("help-code-scroll")?.layout.height > 0 &&
                    Get<object>(window, "_restore") == null);
                Assert.That(reader.Q<ScrollView>("help-code-scroll").scrollOffset, Is.EqualTo(Vector2.zero));
                Assert.That(reader.scrollOffset.y, Is.EqualTo(40).Within(1));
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

        [UnityTest]
        public IEnumerator FirstBuildTracksRegistrationFromFactoryAndLaterChanges()
        {
            int calls = 0;
            Editor.HelpRegistry.Register(First, "主模块", () =>
            {
                calls++;
                Editor.HelpRegistry.Register(Second, "加载时注册", () => PageModule("附加页"));
                return PageModule("主页");
            });
            var window = ScriptableObject.CreateInstance<Editor.HelpWindow>();
            try
            {
                Set(window, "moduleId", First);
                window.ShowUtility();
                var choices = Get<List<Editor.HelpRegistration>>(window, "_choices");
                yield return Until(() => choices.Any(item => item.Id == Second));
                Editor.HelpRegistry.Register(Second, "更新的提供方", () => PageModule("更新页"));
                yield return Until(() => choices.Any(item => item.Id == Second && item.DisplayName == "更新的提供方"));
                Assert.That(calls, Is.EqualTo(1));
                Assert.That(Get<string>(window, "moduleId"), Is.EqualTo(First));
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator RetryUsesTheSelectedFactoryOnlyOncePerClick()
        {
            int attempts = 0;
            Editor.HelpRegistry.Register(First, "恢复", () =>
            {
                if (++attempts == 1)
                {
                    throw new InvalidOperationException("测试加载失败");
                }
                return PageModule("已恢复");
            });
            var window = ScriptableObject.CreateInstance<Editor.HelpWindow>();
            var previous = EditorWindow.focusedWindow;
            try
            {
                window.SelectModule(First);
                Assert.That(attempts, Is.EqualTo(1), "选择模块时只能执行一次工厂。");
                window.ShowUtility();
                var root = window.rootVisualElement;
                yield return Until(() => root.Q("help-retry")?.layout.height > 0);
                Assert.That(attempts, Is.EqualTo(1));
                Assert.That(root.Q<Label>(className: "help-error").text, Does.Contain("测试加载失败"));
                Click(window, root.Q("help-retry").worldBound.center);
                yield return Until(() => root.Q<Label>(className: "help-title")?.text == "已恢复");
                Assert.That(root.Q("help-retry"), Is.Null);
                Assert.That(attempts, Is.EqualTo(2));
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

        [UnityTest]
        public IEnumerator CompactSearchReturnsToDirectoryAfterOpeningAlreadySelectedResult()
        {
            Editor.HelpRegistry.Register(First, "搜索验证", () => new Editor.HelpModule
            {
                Guides = new[]
                {
                    new Editor.HelpPage("intro", "Intro", "指南", "", Array.Empty<Editor.HelpBlock>()),
                    new Editor.HelpPage("result", "OnlyResult", "指南", "", Array.Empty<Editor.HelpBlock>())
                }
            });
            var window = ScriptableObject.CreateInstance<Editor.HelpWindow>();
            var previous = EditorWindow.focusedWindow;
            try
            {
                window.SelectModule(First);
                window.ShowUtility();
                window.position = new Rect(100, 100, 440, 360);
                window.Focus();
                window.Repaint();
                var root = window.rootVisualElement;
                var reader = root.Q<ScrollView>("help-reader");
                yield return Until(() => reader.layout.width >= 400f && reader.layout.width <= 440f);

                Assert.That(Get<string>(window, "guideId"), Is.EqualTo("intro"));
                var search = root.Q<ToolbarSearchField>("ProjectHelpSearch");
                Click(window, search.Q<TextField>().worldBound.center);
                foreach (char character in "OnlyResult")
                {
                    window.SendEvent(new Event { type = EventType.KeyDown, character = character });
                }

                yield return null;
                Assert.That(Get<string>(window, "guideId"), Is.EqualTo("result"));
                Assert.That(Get<bool>(window, "_isDirectoryVisible"), Is.True);
                var result = root.Q<Button>("help-page-result");
                yield return Until(() => result.layout.height > 0);
                Click(window, result.worldBound.center);
                Assert.That(Get<bool>(window, "_isDirectoryVisible"), Is.False);

                window.SendEvent(new Event
                {
                    type = EventType.KeyDown,
                    keyCode = KeyCode.LeftArrow,
                    modifiers = EventModifiers.Alt
                });
                Assert.That(Get<bool>(window, "_isDirectoryVisible"), Is.True);
                Assert.That(Get<string>(window, "search"), Is.EqualTo("OnlyResult"));
                Assert.That(Get<string>(window, "guideId"), Is.EqualTo("result"));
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

        [UnityTest]
        public IEnumerator CompactSearchAndMemberJumpReturnToTheSearchResults()
        {
            Editor.HelpRegistry.Register(First, "搜索验证", () => new Editor.HelpModule
            {
                ApiTypes = new[] { new Editor.HelpApiTypeDefinition(typeof(Fixtures.ApiFixture<>), "测试 API") }
            });
            var window = ScriptableObject.CreateInstance<Editor.HelpWindow>();
            var previous = EditorWindow.focusedWindow;
            try
            {
                window.SelectModule(First);
                Set(window, "tab", 1);
                window.ShowUtility();
                window.position = new Rect(100, 100, 440, 360);
                window.Focus();
                window.Repaint();
                var root = window.rootVisualElement;
                var reader = root.Q<ScrollView>("help-reader");
                yield return Until(() => reader.layout.width >= 400f && reader.layout.width <= 440f);

                Assert.That(window.position.width, Is.EqualTo(440f).Within(1f));
                Assert.That(reader.layout.width, Is.GreaterThanOrEqualTo(400f));
                Assert.That(Get<bool>(window, "_isDirectoryVisible"), Is.False);
                yield return Until(() => Get<object>(window, "_restore") == null);
                var local = root.Q<ToolbarSearchField>("ProjectHelpMemberSearch");
                local.value = "label";
                var methods = reader.Q<Button>("help-category-方法");
                yield return null;
                reader.ScrollTo(methods);
                yield return null;
                Click(window, methods.worldBound.center);
                Assert.That(Get<string>(window, "memberSearch"), Is.EqualTo("label"));
                Assert.That(Get<string>(window, "apiCategory"), Is.EqualTo("方法"));
                Assert.That(reader.Q<ToolbarSearchField>("ProjectHelpMemberSearch"), Is.SameAs(local));
                Assert.That(reader.Query<Button>("help-member-toggle").ToList().Single().tooltip, Does.Contain("Run"));
                var search = root.Q<ToolbarSearchField>("ProjectHelpSearch");
                Click(window, search.Q<TextField>().worldBound.center);
                foreach (char character in "Run")
                {
                    window.SendEvent(new Event { type = EventType.KeyDown, character = character });
                }

                Assert.That(Get<string>(window, "search"), Is.EqualTo("Run"));
                Assert.That(Get<bool>(window, "_isDirectoryVisible"), Is.True);
                Assert.That(Get<ICollection>(window, "_history").Count, Is.Zero);
                yield return null;

                var type = Get<Editor.HelpApiType[]>(window, "_index").Single();
                var entry = type.Entries.Single(member => member.Name == "Run");
                var member = root.Query<Button>(className: "help-member-result").ToList()
                    .Single(button => button.tooltip.Contains(entry.Signature));
                yield return Until(() => member.layout.height > 0);
                var directory = root.Q<ScrollView>("help-directory");
                directory.ScrollTo(member);
                yield return null;
                Click(window, member.worldBound.center);
                yield return Until(() => reader.Q("help-signature")?.layout.height > 0 && reader.scrollOffset.y > 0);
                Assert.That(Get<bool>(window, "_isDirectoryVisible"), Is.False);
                Assert.That(Get<string>(window, "search"), Is.EqualTo("Run"));
                Assert.That(Get<HashSet<string>>(window, "_detailExpanded"), Does.Contain(type.Id + "\n" + entry.Signature));

                window.Focus();
                window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.LeftArrow, modifiers = EventModifiers.Alt });
                Assert.That(Get<bool>(window, "_isDirectoryVisible"), Is.True);
                Assert.That(Get<string>(window, "search"), Is.EqualTo("Run"));
                Assert.That(Get<string>(window, "apiId"), Is.EqualTo(type.Id));
                Assert.That(Get<string>(window, "memberSearch"), Is.EqualTo("label"));
                Assert.That(Get<string>(window, "apiCategory"), Is.EqualTo("方法"));
                Assert.That(Get<ICollection>(window, "_history").Count, Is.Zero);

                yield return null;
                Click(window, search.Q(className: "unity-search-field-base__cancel-button").worldBound.center);
                Assert.That(Get<string>(window, "search"), Is.Empty);
                Assert.That(Get<bool>(window, "_isDirectoryVisible"), Is.True);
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

        private static IEnumerator Until(Func<bool> ready, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
        {
            // 批处理测试迭代多次才可能分发一次实际的窗口布局或重绘。
            double deadline = EditorApplication.timeSinceStartup + 5;
            while (!ready() && EditorApplication.timeSinceStartup < deadline)
            {
                yield return null;
            }
            Assert.That(ready(), Is.True, $"第 {line} 行等待帮助窗口布局或状态变更超时。");
        }

        private static void Click(EditorWindow window, Vector2 position)
        {
            window.SendEvent(new Event { type = EventType.MouseDown, button = 0, clickCount = 1, mousePosition = position });
            window.SendEvent(new Event { type = EventType.MouseUp, button = 0, mousePosition = position });
        }

        private static IEnumerator RunGuiAction(Action action)
        {
            var probe = ScriptableObject.CreateInstance<RenderingProbe>();
            try
            {
                probe.Draw = () =>
                {
                    try
                    {
                        action();
                    }
                    catch (TargetInvocationException exception) when (exception.InnerException is ExitGUIException)
                    {
                        throw exception.InnerException;
                    }
                };
                probe.ShowUtility();
                probe.Repaint();
                for (var frame = 0; frame < 30 && !probe.Completed; frame++)
                {
                    yield return null;
                }

                Assert.That(probe.Completed, Is.True);
                if (probe.Failure != null)
                {
                    throw probe.Failure;
                }
            }
            finally
            {
                probe.Close();
            }
        }

        private static Editor.HelpModule PageModule(string title) => new Editor.HelpModule
        {
            Guides = new[] { new Editor.HelpPage("shared", title, "入门", "中文使用说明",
                Editor.HelpBlock.Paragraph("使用", "同一页面标识只属于当前模块。")) }
        };

        private static FieldInfo Field(string name) => typeof(Editor.HelpWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
        private static T Get<T>(object instance, string name) => (T)instance.GetType()
            .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(instance);
        private static void Set(Editor.HelpWindow window, string name, object value) => Field(name).SetValue(window, value);
        private static void Invoke(Editor.HelpWindow window, string name) => typeof(Editor.HelpWindow)
            .GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(window, null);
        private static void UpdateResults(Editor.HelpWindow window) => Invoke(window, "UpdateResults");
        private static Editor.HelpPage[] Visible(Editor.HelpWindow window) => Get<Editor.HelpPage[]>(window, "_visibleTopics");
    }
}
