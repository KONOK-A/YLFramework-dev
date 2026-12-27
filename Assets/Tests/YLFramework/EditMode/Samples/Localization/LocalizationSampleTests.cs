using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Localization;
using LocalizationGroup = YLFramework.Localization.LocalizationGroup;
using Text = UnityEngine.UI.Text;

namespace YLFramework.Tests.Localization.Samples
{
    public class LocalizationSampleTests
    {
        private readonly List<string> _preparedScenes = new List<string>();

        [SetUp]
        public void PrepareOnlyUtfOwnedEmptyScenes()
        {
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!string.IsNullOrEmpty(scene.path))
                    continue;
                var root = Directory.GetParent(Application.dataPath).FullName;
                if (!Application.isBatchMode || !File.Exists(Path.Combine(root, ".yl-owner.json")) || scene.rootCount != 0)
                    throw new InvalidOperationException("The sample fixture may only save a UTF-created empty scene in its owned host.");
                var path = AssetDatabase.GenerateUniqueAssetPath("Assets/YLTestingProfile/LocalizationSampleFixture.unity");
                Assert.That(EditorSceneManager.SaveScene(scene, path), Is.True);
                _preparedScenes.Add(path);
            }
        }

        [TearDown]
        public void CleanupOwnedSceneFiles()
        {
            foreach (var path in _preparedScenes)
                AssetDatabase.DeleteAsset(path);
            _preparedScenes.Clear();
        }

        [UnityTest]
        public IEnumerator FolderInputStaysAlignedWithItsPickerWhenValidationAppears()
        {
            var window = OpenWizard();
            try
            {
                var root = window.rootVisualElement;
                var field = root.Q<TextField>("sample-folder");
                var picker = root.Q<Button>("sample-folder-parent");
                var issue = root.Q<Label>("sample-folder-issue");
                string initial = field.value;
                foreach (string folder in new[] { initial, "Assets/../Invalid", initial })
                {
                    field.value = folder;
                    window.Repaint();
                    yield return null;
                    Assert.That(issue.resolvedStyle.display, Is.EqualTo(folder == initial ? DisplayStyle.None : DisplayStyle.Flex));
                    Assert.That(root.Q<Label>("sample-folder-hint").resolvedStyle.display,
                        Is.EqualTo(folder == initial ? DisplayStyle.Flex : DisplayStyle.None));
                    Assert.That(field.worldBound.width, Is.Positive);
                    Assert.That(picker.worldBound.height, Is.Positive);
                    Assert.That(field.worldBound.xMax, Is.LessThan(picker.worldBound.xMin));
                    Assert.That(field.worldBound.center.y, Is.EqualTo(picker.worldBound.center.y).Within(1f));
                }
            }
            finally
            {
                window.Close();
            }
        }

        [Test]
        public void ImportedWizardPreservesDraftAndRechecksInvalidInputsWithoutCreatingAssets()
        {
            var window = OpenWizard();
            var root = window.rootVisualElement;
            string folder = "Assets/__YLWizard_" + Guid.NewGuid().ToString("N");
            try
            {
                string initial = root.Q<TextField>("sample-folder").value;
                Assert.That(initial, Does.StartWith("Assets/YLLocalizationDemo_"));
                Invoke(window, "CreateGUI");
                Assert.That(root.Q<TextField>("sample-folder").value, Is.EqualTo(initial));
                root.Q<TextField>("sample-folder").value = "Assets/../Invalid";
                Assert.That(root.Q<Button>("sample-create").enabledSelf, Is.False);
                root.Q<TextField>("sample-folder").value = folder;
                root.Q<Foldout>("sample-fonts").value = true;
                var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                Assert.That(font, Is.Not.Null);
                root.Q<ObjectField>("sample-english").value = font;
                Invoke(window, "CreateGUI");
                Assert.That(root.Q<TextField>("sample-folder").value, Is.EqualTo(folder));
                Assert.That(root.Q<Foldout>("sample-fonts").value, Is.True);
                Assert.That(root.Q<ObjectField>("sample-english").value, Is.EqualTo(font));
                Assert.That(root.Q<Label>("sample-font-issue").text, Does.Contain("Font"));
                Assert.That(root.Q<Button>("sample-create").enabledSelf, Is.False);
                root.Q<ObjectField>("sample-english").value = null;
                Assert.That(root.Q<Button>("sample-create").enabledSelf, Is.True);
                Assert.That(Directory.Exists(folder) || File.Exists(folder + ".meta"), Is.False);
            }
            finally
            {
                window.Close();
            }
        }

        [Test]
        public void WizardPreviewsFolderAndProjectImpactWithoutSavingOrCreatingIt()
        {
            var original = SceneManager.GetActiveScene();
            bool dirty = original.isDirty;
            var window = OpenWizard();
            try
            {
                var root = window.rootVisualElement;
                string target = "Assets/__YLWizard_" + Guid.NewGuid().ToString("N");
                root.Q<TextField>("sample-folder").value = target;
                Assert.That(root.Q<Label>("sample-output")?.text, Is.EqualTo(target));
                Assert.That(root.Q<Label>("sample-output").selection.isSelectable, Is.True);
                Assert.That(root.Q<Label>("sample-impact")?.text, Does.Contain("Addressables").And.Contain("Localization"));
                Assert.That(root.Q<Button>("sample-folder-parent")?.enabledInHierarchy, Is.True);
                var choose = window.GetType().GetMethod("SetParentFolder", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(choose, Is.Not.Null);
                choose.Invoke(window, new object[] { "" });
                Assert.That(root.Q<TextField>("sample-folder").value, Is.EqualTo(target), "Cancelled selection");
                choose.Invoke(window, new object[] { "Assets/Samples" });
                Assert.That(root.Q<TextField>("sample-folder").value, Is.EqualTo("Assets/Samples/" + Path.GetFileName(target)));
                Assert.That(Directory.Exists(target) || File.Exists(target + ".meta"), Is.False);
                Assert.That(Directory.Exists(root.Q<TextField>("sample-folder").value), Is.False);
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(original));
                Assert.That(original.isDirty, Is.EqualTo(dirty));
            }
            finally
            {
                window.Close();
            }
        }

        private static EditorWindow OpenWizard()
        {
            var type = Type.GetType("YLFramework.Localization.Samples.Editor.LocalizationSampleWindow, YLFramework.Localization.Sample.Editor");
            Assert.That(type, Is.Not.Null);
            var window = (EditorWindow)ScriptableObject.CreateInstance(type);
            window.Show();
            return window;
        }

        private static void Invoke(EditorWindow window, string method)
        {
            window.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(window, null);
        }

        [Test]
        public void ImportedSampleBuildsItsOwnSceneWithoutOverwritingOrSavingOtherScenes()
        {
            var type = Type.GetType("YLFramework.Localization.Samples.Editor.LocalizationSampleBuilder, YLFramework.Localization.Sample.Editor");
            Assert.That(type, Is.Not.Null, "The actual imported sample must provide a complete UI builder, not only snippets.");
            var folder = "Assets/__YLLocalizationSample_" + Guid.NewGuid().ToString("N");
            var original = SceneManager.GetActiveScene();
            try
            {
                var path = (string)type.GetMethod("Create").Invoke(null, new object[] { folder, null, null });
                Assert.That(path, Is.EqualTo(folder + "/LocalizationDemo.unity"));
                Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(path), Is.Not.Null);
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(original));
                var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                try
                {
                    var canvas = scene.GetRootGameObjects()[0];
                    var groups = canvas.GetComponentsInChildren<LocalizationGroup>(true);
                    Assert.That(groups.Length, Is.EqualTo(1));
                    Assert.That(groups[0].Content.transform, Is.Not.EqualTo(groups[0].transform));
                    Assert.That(groups[0].LoadingRoot, Is.Not.Null);
                    Assert.That(groups[0].FailureRoot, Is.Not.Null);
                    var icons = groups[0].GetComponentsInChildren<LocalizeSprite>(true);
                    Assert.That(icons.Length, Is.EqualTo(1));
                    Assert.That(icons[0].SpriteReference.IsEmpty, Is.False);
                    Assert.That(groups[0].GetComponentsInChildren<LocalizeText>(true).Length, Is.GreaterThanOrEqualTo(2));

                    using var example = new SerializedObject(canvas.GetComponent("LocalizationUIExample"));
                    AssertCounterBindings(example, groups[0]);
                    Assert.That(example.FindProperty("status").objectReferenceValue,
                        Is.EqualTo(canvas.transform.Find("Content status").GetComponent<Text>()));
                }
                finally
                {
                    EditorSceneManager.CloseScene(scene, true);
                }

                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(folder + "/LocalizedCounterPanel.prefab");
                Assert.That(prefab, Is.Not.Null);
                using var panel = new SerializedObject(prefab.GetComponent("LocalizedCounterPanel"));
                AssertCounterBindings(panel, prefab.GetComponent<LocalizationGroup>());
                var error = Assert.Throws<System.Reflection.TargetInvocationException>(() => type.GetMethod("Create").Invoke(null, new object[] { folder, null, null }));
                Assert.That(error.InnerException, Is.TypeOf<InvalidOperationException>());
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }

        private static void AssertCounterBindings(SerializedObject owner, LocalizationGroup group)
        {
            Assert.That(group.AutoStart, Is.False);
            Assert.That(owner.FindProperty("group").objectReferenceValue, Is.EqualTo(group));
            var counter = owner.FindProperty("counter").objectReferenceValue as LocalizeText;
            Assert.That(counter, Is.Not.Null);
            Assert.That(counter.transform.IsChildOf(group.Content.transform), Is.True);
            Assert.That(counter.StringReference.TableEntryReference.Key, Is.EqualTo("count"));
        }

        [Test]
        public void UntitledScenesAreRejectedBeforeAnyAuthoringOutputIsCreated()
        {
            var type = Type.GetType("YLFramework.Localization.Samples.Editor.LocalizationSampleBuilder, YLFramework.Localization.Sample.Editor");
            Assert.That(type, Is.Not.Null);
            var folder = "Assets/__YLLocalizationUntitled_" + Guid.NewGuid().ToString("N");
            var previous = SceneManager.GetActiveScene();
            var untitled = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            try
            {
                var error = Assert.Throws<System.Reflection.TargetInvocationException>(() => type.GetMethod("Create").Invoke(null, new object[] { folder, null, null }));
                Assert.That(error.InnerException.Message, Does.Contain("未命名场景"));
                Assert.That(AssetDatabase.IsValidFolder(folder), Is.False);
                Assert.That(untitled.path, Is.Empty);
                Assert.That(untitled.isLoaded, Is.True);
            }
            finally
            {
                EditorSceneManager.CloseScene(untitled, true);
                SceneManager.SetActiveScene(previous);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void BuiltInFontsAreRejectedBeforeAnyAuthoringOutputIsCreated()
        {
            var type = Type.GetType("YLFramework.Localization.Samples.Editor.LocalizationSampleBuilder, YLFramework.Localization.Sample.Editor");
            Assert.That(type, Is.Not.Null);
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            Assert.That(font, Is.Not.Null);
            var folder = "Assets/__YLLocalizationBuiltInFont_" + Guid.NewGuid().ToString("N");
            try
            {
                var error = Assert.Throws<System.Reflection.TargetInvocationException>(() =>
                    type.GetMethod("Create").Invoke(null, new object[] { folder, font, font }));
                Assert.That(error.InnerException, Is.TypeOf<ArgumentException>());
                Assert.That(error.InnerException.Message, Does.Contain("Font"));
                Assert.That(Directory.Exists(folder), Is.False);
                Assert.That(File.Exists(folder + ".meta"), Is.False);
            }
            finally
            {
                if (AssetDatabase.IsValidFolder(folder))
                {
                    AssetDatabase.DeleteAsset(folder);
                }
            }
        }

        [TestCase("CON")]
        [TestCase("NUL.asset")]
        public void WindowsDeviceNamesAreRejectedBeforeAnyOutput(string name)
        {
            if (Application.platform != RuntimePlatform.WindowsEditor)
            {
                Assert.Ignore("Windows file system constraints");
            }

            var type = Type.GetType("YLFramework.Localization.Samples.Editor.LocalizationSampleBuilder, YLFramework.Localization.Sample.Editor");
            Assert.That(type, Is.Not.Null);
            string folder = "Assets/" + name;
            var error = Assert.Throws<System.Reflection.TargetInvocationException>(() =>
                type.GetMethod("Create").Invoke(null, new object[] { folder, null, null }));
            Assert.That(error.InnerException, Is.TypeOf<InvalidOperationException>());
            Assert.That(error.InnerException.Message, Does.Contain("Windows"));
            Assert.That(AssetDatabase.IsValidFolder(folder), Is.False);
        }

        [Test]
        public void SampleSaveScopeExcludesBuiltInPackagesButProtectsLocalAndUnresolvedPaths()
        {
            var type = Type.GetType("YLFramework.Localization.Samples.Editor.LocalizationSampleBuilder, YLFramework.Localization.Sample.Editor", true);
            var method = type.GetMethod("IsInSaveScope", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null);
            var inScope = (Func<string, bool>)method.CreateDelegate(typeof(Func<string, bool>));
            var owner = new GameObject("EventSystem script lookup");
            owner.SetActive(false);
            try
            {
                var script = MonoScript.FromMonoBehaviour(owner.AddComponent<UnityEngine.EventSystems.EventSystem>());
                string path = AssetDatabase.GetAssetPath(script);
                Assert.That(path, Does.StartWith("Packages/com.unity.ugui/"));
                Assert.That(inScope(path), Is.False);
                Assert.That(inScope("Assets/Unrelated.asset"), Is.True);
                Assert.That(inScope("Packages/com.kano.ylframework.localization/package.json"), Is.True);
                Assert.That(inScope("Packages/com.example.unresolved/Unrelated.asset"), Is.True);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(owner);
            }
        }

        [Test, Order(-10)]
        public void UnrelatedDirtyPersistentAssetsCannotBeSavedIndirectlyByOfficialGroupCreation()
        {
            var type = Type.GetType("YLFramework.Localization.Samples.Editor.LocalizationSampleBuilder, YLFramework.Localization.Sample.Editor");
            Assert.That(type, Is.Not.Null);
            var scope = "Assets/__YLLocalizationDirty_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(scope));
            var path = scope + "/Unrelated.asset";
            var asset = ScriptableObject.CreateInstance<DirtySampleAsset>();
            asset.value = 17;
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssetIfDirty(asset);
            var before = File.ReadAllBytes(path);
            asset.value = 99;
            EditorUtility.SetDirty(asset);
            var output = scope + "/Generated";
            try
            {
                var window = OpenWizard();
                try
                {
                    var root = window.rootVisualElement;
                    root.Q<TextField>("sample-folder").value = output;
                    Invoke(window, "ConfirmCreation");
                    Assert.That(root.Q<Label>("form-error-text").text, Does.Contain(path).And.Contain(output));
                    Assert.That(root.Q<TextField>("sample-folder").value, Is.EqualTo(output));
                    Assert.That(Directory.Exists(output) || File.Exists(output + ".meta"), Is.False);
                    root.Q<TextField>("sample-folder").value = output + "Retry";
                    Assert.That(root.Q<Label>("form-error-text").text, Is.Null.Or.Empty);
                }
                finally
                {
                    window.Close();
                }
                var error = Assert.Throws<System.Reflection.TargetInvocationException>(() => type.GetMethod("Create").Invoke(null, new object[] { output, null, null }));
                Assert.That(error.InnerException.Message, Does.Contain(path));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
                Assert.That(EditorUtility.IsDirty(asset), Is.True);
                Assert.That(AssetDatabase.IsValidFolder(output), Is.False);
            }
            finally { AssetDatabase.DeleteAsset(scope); }
        }

        public sealed class DirtySampleAsset : ScriptableObject
        {
            public int value;
        }
    }
}
