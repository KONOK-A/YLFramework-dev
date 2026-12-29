using System;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using YLFramework.Core;
using YLFramework.Core.Tests;
using YLFramework.Editor.Core;
using YLFramework.UI;

namespace YLFramework.Core.Editor.Tests
{
    public sealed class UIWindowTemplatesTests
    {
        private string _folder;

        [SetUp]
        public void CreateFolder()
        {
            string guid = AssetDatabase.CreateFolder("Assets", "TemplateCopy-" + Guid.NewGuid().ToString("N"));
            _folder = AssetDatabase.GUIDToAssetPath(guid);
            Assert.That(_folder, Does.StartWith("Assets/TemplateCopy-"));
        }

        [TearDown]
        public void RemoveFolder()
        {
            if (!string.IsNullOrEmpty(_folder))
            {
                AssetDatabase.DeleteAsset(_folder);
            }
        }

        [TestCase("Window", 0, false, false, true)]
        [TestCase("FullScreen", 1, true, false, true)]
        [TestCase("Modal", 2, false, true, true)]
        [TestCase("Hud", 3, false, false, false)]
        public void LayoutIsIndependentAndPresetBelongsToTheRealPanel(string layout, int preset, bool covers,
            bool modal, bool top)
        {
            string source = UIWindowTemplates.LayoutRoot + layout + ".prefab";
            string path = _folder + "/MyView.prefab";
            var copy = UIWindowTemplates.Copy(source, path);
            Assert.That(AssetDatabase.AssetPathToGUID(path), Is.Not.EqualTo(AssetDatabase.AssetPathToGUID(source)));
            Assert.That(copy.GetComponent<View>(), Is.Null);
            Assert.That(copy.GetComponent<RectTransform>(), Is.Not.Null);
            if (!top)
            {
                var graphics = copy.GetComponentsInChildren<Graphic>(true);
                Assert.That(graphics, Is.Not.Empty);
                Assert.That(Array.TrueForAll(graphics, graphic => !graphic.raycastTarget), Is.True);
            }

            var edit = PrefabUtility.LoadPrefabContents(path);
            try
            {
                var panel = edit.AddComponent<YLCoreSmokePanel>();
                using var data = new SerializedObject(panel);
                data.FindProperty("settings.priority").intValue = 17;
                data.FindProperty("settings.instanceMode").intValue = (int)PanelInstanceMode.Multiple;
                data.ApplyModifiedPropertiesWithoutUndo();
                UIWindowTemplates.ApplyPreset(panel, (UIWindowPreset)preset);
                Assert.That(PrefabUtility.SaveAsPrefabAsset(edit, path), Is.Not.Null);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(edit);
            }

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var reloaded = AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<YLCoreSmokePanel>();
            using var updated = new SerializedObject(reloaded);
            Assert.That(updated.FindProperty("settings.priority").intValue, Is.EqualTo(17));
            Assert.That(updated.FindProperty("settings.instanceMode").intValue, Is.EqualTo((int)PanelInstanceMode.Multiple));
            Assert.That(updated.FindProperty("settings.coversRoot").boolValue, Is.EqualTo(covers));
            Assert.That(updated.FindProperty("settings.modal").boolValue, Is.EqualTo(modal));
            Assert.That(updated.FindProperty("settings.participatesInTop").boolValue, Is.EqualTo(top));
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(source).GetComponent<View>(), Is.Null);
            Assert.Throws<IOException>(() => UIWindowTemplates.Copy(source, path));
        }

        [Test]
        public void ShippedPrefabAndUncommittedChildrenAreNeverOverwritten()
        {
            var original = AssetDatabase.LoadAssetAtPath<GameObject>(UIWindowTemplates.ControlsRoot + "Dialog.prefab");
            Assert.Throws<InvalidOperationException>(() =>
                UIWindowTemplates.ApplyPreset(original.GetComponent<DialogPanel>(), UIWindowPreset.Default));
            using var originalData = new SerializedObject(original.GetComponent<DialogPanel>());
            Assert.That(originalData.FindProperty("settings.modal").boolValue, Is.True);

            var copy = UIWindowTemplates.Copy(UIWindowTemplates.LayoutRoot + "Window.prefab", _folder + "/Existing.prefab");
            var child = copy.GetComponentInChildren<Button>();
            Assert.That(child, Is.Not.Null);
            EditorUtility.SetDirty(child);
            Assert.Throws<InvalidOperationException>(() => UIScriptGenerator.CheckTarget(copy, true));
            Assert.That(EditorUtility.IsDirty(child), Is.True);
        }

        [Test]
        public void DialogHeadingBodyAndButtonsDoNotOverlap()
        {
            var card = CopyControl("Dialog").transform.Find("Card");
            var title = (RectTransform)card.Find("Title");
            var message = (RectTransform)card.Find("Message");
            var actions = (RectTransform)card.Find("Actions");
            Assert.That(title.localPosition.y + title.rect.yMin, Is.GreaterThan(message.localPosition.y + message.rect.yMax));
            Assert.That(message.localPosition.y + message.rect.yMin, Is.GreaterThan(actions.localPosition.y + actions.rect.yMax));
        }

        [TestCase((int)UIWindowPreset.Default, false, true)]
        [TestCase((int)UIWindowPreset.FullScreen, true, true)]
        [TestCase((int)UIWindowPreset.Hud, false, false)]
        public void DisplayPresetsPreserveRequiredDialogModality(int preset, bool coversRoot, bool participatesInTop)
        {
            var dialog = CopyControl("Dialog");
            var panel = dialog.GetComponent<DialogPanel>();
            UIWindowTemplates.ApplyPreset(panel, (UIWindowPreset)preset);
            using var data = new SerializedObject(panel);
            Assert.That(data.FindProperty("settings.modal").boolValue, Is.True);
            Assert.That(data.FindProperty("settings.coversRoot").boolValue, Is.EqualTo(coversRoot));
            Assert.That(data.FindProperty("settings.participatesInTop").boolValue, Is.EqualTo(participatesInTop));
            Assert.That(UIPanelAssetValidator.ValidateReferences(dialog), Is.Empty);
        }

        [Test]
        public void CopiesKeepControlBindingsAndDiagnoseBrokenLocalAndExternalTargets()
        {
            Assert.That(UIPanelAssetValidator.ValidateAssets(), Does.Contain("通过"));
            var dialog = CopyControl("Dialog");
            var list = CopyControl("UIList");
            Assert.That(dialog.GetComponent<DialogPanel>(), Is.Not.Null);
            Assert.That(list.GetComponent<UIList>(), Is.Not.Null);
            Assert.That(UIPanelAssetValidator.ValidateReferences(dialog), Is.Empty);
            Assert.That(UIPanelAssetValidator.ValidateReferences(list), Is.Empty);
            CheckBrokenField(dialog.GetComponent<DialogPanel>(), "confirmButton", "confirmButton");
            CheckBrokenField(list.GetComponent<UIList>(), "itemPrefab", "Item Prefab");
            Assert.That(UIPanelAssetValidator.ValidateAssets(), Does.Contain("通过"));
        }

        private GameObject CopyControl(string name) =>
            UIWindowTemplates.Copy(UIWindowTemplates.ControlsRoot + name + ".prefab", _folder + "/" + name + ".prefab");

        private static void CheckBrokenField(Component owner, string field, string message)
        {
            using var data = new SerializedObject(owner);
            data.FindProperty(field).objectReferenceValue = null;
            data.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(UIPanelAssetValidator.ValidateReferences(owner.gameObject), Has.Some.Contains(message));
        }
    }
}
