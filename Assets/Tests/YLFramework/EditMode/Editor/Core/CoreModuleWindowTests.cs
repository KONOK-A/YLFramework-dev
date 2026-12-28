using System;
using System.Collections;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Core;

namespace YLFramework.Core.Editor.Tests
{
    public class CoreModuleWindowTests
    {
        private CreateModuleCommand _window;
        private string _folder;
        private VisualElement Root => _window.rootVisualElement;

        [SetUp]
        public void OpenInBusinessFolder()
        {
            string guid = AssetDatabase.CreateFolder("Assets", "YLModuleWindow_" + Guid.NewGuid().ToString("N"));
            Assert.That(guid, Is.Not.Empty);
            _folder = AssetDatabase.GUIDToAssetPath(guid);
            _window = ScriptableObject.CreateInstance<CreateModuleCommand>();
            _window.Show();
            Root.Q<ObjectField>("module-directory").value = AssetDatabase.LoadAssetAtPath<DefaultAsset>(_folder);
        }

        [TearDown]
        public void CloseAndRemoveOwnedFolder()
        {
            if (_window)
            {
                _window.Close();
            }
            if (!string.IsNullOrEmpty(_folder))
            {
                AssetDatabase.DeleteAsset(_folder);
            }
        }

        [UnityTest]
        public IEnumerator DirectoryPickerFillsTheInputAndRetainsItsOwnHitArea()
        {
            var field = Root.Q<ObjectField>("module-directory");
            var selector = field.Q(className: "unity-object-field__selector");
            var display = field.Q(className: "unity-object-field-display");
            for (int frame = 0; frame < 30 && !(selector.worldBound.width > 0); frame++)
            {
                _window.Repaint();
                yield return null;
            }

            Assert.That(selector.worldBound.width, Is.GreaterThanOrEqualTo(20));
            Assert.That(selector.worldBound.height, Is.GreaterThanOrEqualTo(display.worldBound.height - 1));
            Assert.That(selector.worldBound.center.y, Is.EqualTo(display.worldBound.center.y).Within(1));
            Assert.That(selector.panel.Pick(selector.worldBound.center), Is.SameAs(selector));
            Assert.That(field.allowSceneObjects, Is.False);
            Assert.That(AssetDatabase.GetAssetPath(field.value), Is.EqualTo(_folder));
            Assert.That(Directory.GetFileSystemEntries(_folder), Is.Empty);
        }

        [Test]
        public void AssemblyPreviewFollowsTheDefinitionAndIndependentToggleWithoutGeneratingFiles()
        {
            var name = Root.Q<TextField>("module-name");
            var assembly = Root.Q<Label>("module-assembly-preview");
            var independent = Root.Q<Toggle>("module-assembly");
            var status = Root.Q<Label>("form-status");
            name.value = "Inventory";
            Assert.That(assembly.text, Is.EqualTo("Assembly-CSharp"));
            Assert.That(status.text, Does.Contain("沿用程序集").And.Contain("1 个文件"));

            // 用夹具目录中尚未导入的定义核对预览，无须触发程序集重新导入。
            string path = _folder + "/Business.asmdef";
            File.WriteAllText(path, "{\"name\":\"Company.Shop\",\"rootNamespace\":\"Game\",\"references\":[\"YLFramework.Runtime\"]}");
            Invoke("OnProjectChange");
            Assert.That(assembly.text, Is.EqualTo("Company.Shop"));
            independent.value = true;
            Assert.That(assembly.text, Is.EqualTo("Game.Inventory"));
            Assert.That(status.text, Does.Contain("新建程序集").And.Contain("2 个文件"));
            independent.value = false;
            Assert.That(assembly.text, Is.EqualTo("Company.Shop"));
            Assert.That(status.text, Does.Contain("沿用程序集").And.Contain("1 个文件"));
            Assert.That(Directory.GetFileSystemEntries(_folder).Length, Is.EqualTo(1));
        }

        [Test]
        public void RemountAndProjectChangesKeepDraftAndUpdatePreviewWithoutWriting()
        {
            var fields = Root.Query(className: "yl-form-field").ToList();
            Assert.That(fields.ConvertAll(field => field.name), Is.EqualTo(new[]
            {
                "module-directory", "module-namespace", "module-name", "module-assembly",
                "module-base", "module-project", "module-scene"
            }));
            Assert.That(Root.Q<TextField>("module-project").label, Does.Contain("资源"));
            Root.Q<TextField>("module-namespace").value = "Test.Inventory";
            Root.Q<TextField>("module-name").value = "Shop";
            Root.Q<Toggle>("module-assembly").value = true;
            Root.Q<Toggle>("module-base").value = true;
            Root.Q<TextField>("module-scene").value = "Scenes/Shop";
            Root.Q<TextField>("module-project").value = "My Game";
            Invoke("OnFocus");
            Invoke("OnProjectChange");
            Invoke("CreateGUI");

            Assert.That(Root.Query<Button>("module-generate").ToList(), Has.Count.EqualTo(1));
            Assert.That(Root.Q<TextField>("module-namespace").value, Is.EqualTo("Test.Inventory"));
            Assert.That(Root.Q<Toggle>("module-base").value, Is.True);
            Assert.That(Root.Q<TextField>("module-scene").value, Is.EqualTo("Scenes/Shop"));
            Assert.That(Root.Q<Label>("module-output").text, Is.EqualTo(_folder + "/Shop"));
            Assert.That(Root.Q<Label>("module-files").text, Does.Contain("Shop.cs").And.Contain("Shop.asmdef"));
            Assert.That(Root.Q<Label>("module-assembly-preview").text, Is.EqualTo("Test.Inventory.Shop"));
            foreach (string name in new[] { "module-output", "module-files", "module-assembly-preview" })
            {
                Assert.That(Root.Q<Label>(name).selection.isSelectable, Is.True, name);
            }
            Assert.That(Root.Q<Label>("module-warning").text, Does.Contain("Provider"));
            Assert.That(Root.Q<Button>("module-generate").enabledSelf, Is.True);

            Root.Q<Toggle>("module-base").value = false;
            Assert.That(Root.Q<TextField>("module-scene").value, Is.EqualTo("Scenes/Shop"));
            Root.Q<TextField>("module-project").value = " ";
            Assert.That(Root.Q<Button>("module-generate").enabledSelf, Is.False);
            Root.Q<TextField>("module-project").value = "";
            Root.Q<TextField>("module-name").value = "class";
            Assert.That(Root.Q<Label>("module-output").text, Is.Null.Or.Empty);
            Assert.That(Root.Q<Button>("module-copy").enabledSelf, Is.False);
            Root.Q<TextField>("module-name").value = "Shop";
            Root.Q<TextField>("module-namespace").value = "Test..Invalid";
            Assert.That(Root.Q<Button>("module-generate").enabledSelf, Is.False);
            Assert.That(Root.Q<Button>("module-copy").tooltip, Is.Null.Or.Empty);
            Assert.That(Directory.GetFileSystemEntries(_folder), Is.Empty);
        }

        [Test]
        public void SubmitRechecksExternalOccupancyAndRecoversWithoutLosingInput()
        {
            Root.Q<TextField>("module-name").value = "Shop";
            Root.Q<TextField>("module-namespace").value = "Test.Inventory";
            Assert.That(Root.Q<Button>("module-generate").enabledSelf, Is.True);
            string target = _folder + "/Shop.cs.meta";
            File.WriteAllText(target, "occupied");
            Invoke("Generate");
            Assert.That(File.ReadAllText(target), Is.EqualTo("occupied"));
            Assert.That(File.Exists(_folder + "/Shop.cs"), Is.False);
            Assert.That(Root.Q<Button>("module-generate").enabledSelf, Is.False);
            Assert.That(Root.Q<Button>("module-copy").enabledSelf, Is.False);
            File.Delete(target);
            Invoke("OnProjectChange");
            Assert.That(Root.Q<TextField>("module-namespace").value, Is.EqualTo("Test.Inventory"));
            Assert.That(Root.Q<Button>("module-generate").enabledSelf, Is.True);
            Assert.That(Root.Q<Button>("module-copy").enabledSelf, Is.True);
        }

        [Test]
        public void IdentityFailureKeepsDetailsUntilTheDraftChanges()
        {
            Root.Q<TextField>("module-namespace").value = "YLFramework.Editor.Core";
            Root.Q<TextField>("module-name").value = nameof(CreateModuleCommand);
            Invoke("Generate");
            Assert.That(Root.Q<Label>("form-error-text").text, Does.Contain(_folder).And.Contain("CreateModuleCommand"));
            Root.Q<Foldout>("form-details").value = true;
            Invoke("OnFocus");
            Assert.That(Root.Q<Foldout>("form-details").value, Is.True);
            Root.Q<TextField>("module-name").value = "OtherModule";
            Assert.That(Root.Q<Label>("form-error-text").text, Is.Null.Or.Empty);
            Assert.That(Root.Q<Button>("module-generate").enabledSelf, Is.True);
            Assert.That(Directory.GetFileSystemEntries(_folder), Is.Empty);
        }

        [Test]
        public void FieldErrorsFollowTheInputThatNeedsCorrection()
        {
            var directory = Root.Q<ObjectField>("module-directory");
            var moduleName = Root.Q<TextField>("module-name");
            var moduleNamespace = Root.Q<TextField>("module-namespace");
            moduleName.value = "Shop";
            moduleNamespace.value = "Shop..Invalid";
            Assert.That(Root.Q<Label>("module-namespace-issue")?.text, Does.Contain("命名空间"));
            Assert.That(Root.Q<Label>("module-issue").text, Is.Null.Or.Empty);

            directory.value = null;
            Assert.That(Root.Q<Label>("module-directory-issue")?.text, Does.Contain("Assets"));
            Assert.That(Root.Q<Button>("module-generate").enabledSelf, Is.False);
            directory.value = AssetDatabase.LoadAssetAtPath<DefaultAsset>(_folder);
            Assert.That(Root.Q<Label>("module-directory-issue").text, Is.Null.Or.Empty);
            Assert.That(Root.Q<Label>("module-namespace-issue").text, Is.Null.Or.Empty);
            Assert.That(Root.Q<Button>("module-generate").enabledSelf, Is.True);
            Assert.That(Directory.GetFileSystemEntries(_folder), Is.Empty);
        }

        [Test]
        public void SuggestedNamespaceCanRestoreTheManualDraftOnlyOnce()
        {
            var moduleNamespace = Root.Q<TextField>("module-namespace");
            moduleNamespace.value = "Shop.Inventory";
            Root.Q<TextField>("module-name").value = "Shop";
            Root.Q<Toggle>("module-assembly").value = true;
            Root.Q<ObjectField>("module-directory").value = AssetDatabase.LoadAssetAtPath<DefaultAsset>("Assets");
            Assert.That(moduleNamespace.value, Is.EqualTo("Game"));
            Invoke("OnFocus");
            Invoke("CreateGUI");
            var restore = Root.Q<Button>("module-namespace-restore");
            Assert.That(restore, Is.Not.Null);
            Assert.That(restore.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Invoke("RestoreNamespace");
            Assert.That(Root.Q<TextField>("module-namespace").value, Is.EqualTo("Shop.Inventory"));
            Assert.That(Root.Q<Label>("module-assembly-preview").text, Is.EqualTo("Shop.Inventory.Shop"));
            Assert.That(restore.style.display.value, Is.EqualTo(DisplayStyle.None));
            Root.Q<TextField>("module-namespace").value = "Other.Name";
            Invoke("RestoreNamespace");
            Assert.That(Root.Q<TextField>("module-namespace").value, Is.EqualTo("Other.Name"));
        }

        private void Invoke(string method)
        {
            typeof(CreateModuleCommand).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(_window, null);
        }
    }
}
