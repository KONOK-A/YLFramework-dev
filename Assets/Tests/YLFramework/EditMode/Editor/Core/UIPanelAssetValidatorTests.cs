using System;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using YLFramework.Editor.Core;
using YLFramework.UI;

namespace YLFramework.Core.Editor.Tests
{
    public sealed class UIPanelAssetValidatorTests
    {
        private string _folder;

        [SetUp]
        public void CreateFolder()
        {
            _folder = "Assets/YLUiValidation-" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(_folder));
        }

        [TearDown]
        public void RemoveFolder() => AssetDatabase.DeleteAsset(_folder);

        [Test]
        public void PrefabRootValidationWorksWithoutASceneAndNamesEachInvalidBinding()
        {
            string path = CopyPrefab(UIPanelAssetValidator.BaseRootPath);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.That(UIPanelAssetValidator.ValidateSelection(prefab), Is.Empty);

            EditPrefab(path, contents =>
            {
                var foreign = new GameObject("Other UI Root", typeof(RectTransform));
                foreign.transform.SetParent(contents.transform, false);
                var canvas = foreign.AddComponent<Canvas>();
                var raycaster = foreign.AddComponent<GraphicRaycaster>();
                foreign.AddComponent<UIRootContext>();
                var foreignLayer = new GameObject("Other Layer", typeof(RectTransform));
                foreignLayer.transform.SetParent(foreign.transform, false);
                var mask = foreignLayer.AddComponent<Image>();

                var data = new SerializedObject(contents.GetComponent<UIRootContext>());
                data.FindProperty("canvas").objectReferenceValue = canvas;
                data.FindProperty("graphicRaycaster").objectReferenceValue = raycaster;
                var layer = data.FindProperty("uiLayers").GetArrayElementAtIndex(0);
                layer.FindPropertyRelative("root").objectReferenceValue = foreignLayer.transform;
                layer.FindPropertyRelative("maskImage").objectReferenceValue = mask;
                layer.FindPropertyRelative("enableMask").boolValue = true;
                data.ApplyModifiedPropertiesWithoutUndo();
            });

            var errors = ValidateWithoutChangingAssets(path);
            string location = $"{path} / {prefab.name}";
            Assert.That(errors, Has.Some.StartsWith($"{location} [canvas]"));
            Assert.That(errors, Has.Some.StartsWith($"{location} [graphicRaycaster]"));
            Assert.That(errors, Has.Some.StartsWith($"{location} [uiLayers[0].root]"));
            Assert.That(errors, Has.Some.StartsWith($"{location} [uiLayers[0].maskImage]"));
            Assert.That(errors, Has.Some.StartsWith($"{location}/Other UI Root [uiLayers]"));
        }

        [Test]
        public void KnownPanelAndPresenterBindingsIdentifyTheSpecificMissingFields()
        {
            string color = CopyPrefab(UIPanelAssetValidator.ColorPath);
            string tips = CopyPrefab(UIPanelAssetValidator.TipsPath);
            string template = CopyPrefab(UIPanelAssetValidator.TemplatePath);
            Assert.That(ValidateWithoutChangingAssets(color), Is.Empty);
            Assert.That(ValidateWithoutChangingAssets(tips), Is.Empty);
            Assert.That(ValidateWithoutChangingAssets(template), Is.Empty);

            EditPrefab(color, contents => ClearBinding(contents.GetComponent<ColorSelectorWindow>(), "closeButton"));
            EditPrefab(tips, contents => ClearBinding(contents.GetComponent<UITipsItem>(), "text"));
            EditPrefab(template, contents =>
            {
                var presenter = contents.GetComponentInChildren<UITipsPresenter>(true);
                ClearBinding(presenter, "uiTipItemPrefab");
                ClearBinding(presenter, "middleTipRoot");
            });

            Assert.That(ValidateWithoutChangingAssets(color), Has.Exactly(1).Contains("[closeButton]"));
            Assert.That(ValidateWithoutChangingAssets(tips), Has.Exactly(1).Contains("[text]"));
            Assert.That(ValidateWithoutChangingAssets(template), Has.Some.Contains("[uiTipItemPrefab]"));
            Assert.That(ValidateWithoutChangingAssets(template), Has.Some.Contains("[middleTipRoot]"));
        }

        [TestCase(0, 1, true)]
        [TestCase(4, 5, true)]
        [TestCase(4, 1, false)]
        [TestCase(-1, 5, false)]
        public void ExternalTipsLayerMustFitThePresentersRoot(int layer, int layerCount, bool isValid)
        {
            string template = CopyPrefab(UIPanelAssetValidator.TemplatePath);
            string tips = CopyPrefab(UIPanelAssetValidator.TipsVariantPath);
            EditPrefab(tips, contents =>
            {
                var data = new SerializedObject(contents.GetComponent<UITipsItem>());
                data.FindProperty("settings.layer").intValue = layer;
                data.ApplyModifiedPropertiesWithoutUndo();
            });
            EditPrefab(template, contents =>
            {
                var presenter = contents.GetComponentInChildren<UITipsPresenter>(true);
                var root = new SerializedObject(presenter.GetComponentInParent<UIRootContext>(true));
                root.FindProperty("uiLayers").arraySize = layerCount;
                root.ApplyModifiedPropertiesWithoutUndo();
                var data = new SerializedObject(presenter);
                data.FindProperty("uiTipItemPrefab").objectReferenceValue = AssetDatabase.LoadAssetAtPath<GameObject>(tips);
                data.ApplyModifiedPropertiesWithoutUndo();
            });

            byte[] before = File.ReadAllBytes(tips);
            var errors = ValidateWithoutChangingAssets(template);
            Assert.That(File.ReadAllBytes(tips), Is.EqualTo(before));
            if (isValid)
            {
                Assert.That(errors, Is.Empty);
            }
            else
            {
                Assert.That(errors, Has.Exactly(1).Contains("[uiTipItemPrefab.settings.layer]"));
                Assert.That(errors, Has.Some.Contains(tips));
            }
        }

        [Test]
        public void MissingScriptOnAPrefabChildIsReportedWithItsHierarchyPath()
        {
            string path = CopyPrefab(UIPanelAssetValidator.ColorPath);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var selector = prefab.GetComponentInChildren<ColorSelector>(true);
            var script = MonoScript.FromMonoBehaviour(selector);
            string scriptGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(script));
            string hierarchy = AnimationUtility.CalculateTransformPath(selector.transform, prefab.transform);
            string original = File.ReadAllText(path);
            string missing = original.Replace($"guid: {scriptGuid}", $"guid: {Guid.NewGuid():N}");
            Assert.That(missing, Is.Not.EqualTo(original));
            File.WriteAllText(path, missing);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);

            Assert.That(ValidateWithoutChangingAssets(path), Has.Some.StartsWith($"{path} / {prefab.name}/{hierarchy} [m_Script]"));
        }

        private string CopyPrefab(string source)
        {
            string path = _folder + "/" + Path.GetFileName(source);
            Assert.That(AssetDatabase.CopyAsset(source, path), Is.True);
            return path;
        }

        private static void EditPrefab(string path, Action<GameObject> edit)
        {
            var contents = PrefabUtility.LoadPrefabContents(path);
            try
            {
                edit(contents);
                PrefabUtility.SaveAsPrefabAsset(contents, path);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }
        }

        private static void ClearBinding(Component component, string field)
        {
            var data = new SerializedObject(component);
            data.FindProperty(field).objectReferenceValue = null;
            data.ApplyModifiedPropertiesWithoutUndo();
        }

        private static string[] ValidateWithoutChangingAssets(string path)
        {
            byte[] asset = File.ReadAllBytes(path);
            byte[] meta = File.ReadAllBytes(path + ".meta");
            var scene = SceneManager.GetActiveScene();
            bool wasDirty = scene.isDirty;
            var target = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            bool wasAssetDirty = EditorUtility.IsDirty(target);

            var errors = UIPanelAssetValidator.ValidateSelection(target);

            Assert.That(File.ReadAllBytes(path), Is.EqualTo(asset));
            Assert.That(File.ReadAllBytes(path + ".meta"), Is.EqualTo(meta));
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(scene));
            Assert.That(scene.isDirty, Is.EqualTo(wasDirty));
            Assert.That(EditorUtility.IsDirty(target), Is.EqualTo(wasAssetDirty));
            return errors;
        }
    }
}
