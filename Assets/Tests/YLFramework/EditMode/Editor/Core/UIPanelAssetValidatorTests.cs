using System;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Events;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using YLFramework.Core.Tests;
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

        [Test]
        public void GeneralCheckKeepsOptionalReferencesEmptyAndAcceptsOverloadedPersistentMethods()
        {
            var root = new GameObject("Item", typeof(RectTransform));
            try
            {
                var item = root.AddComponent<UIBindingTarget>();
                UnityEventTools.AddPersistentListener(item.clicked, item.Select);
                UnityEventTools.AddPersistentListener<int>(item.changed, item.Select);
                var button = UIBindingTests.Child(root, "Buy").AddComponent<Button>();
                UnityEventTools.AddPersistentListener(button.onClick, item.Select);
                string path = _folder + "/Item.prefab";
                var asset = PrefabUtility.SaveAsPrefabAsset(root, path);
                Assert.That(UIPanelAssetValidator.ValidateSelection(asset), Has.Some.Contains("[PanelBase / UIRootContext]"));
                Assert.That(ValidateWithoutChangingAssets(path, general: true), Is.Empty);

                EditPrefab(path, contents =>
                {
                    using var data = new SerializedObject(contents.GetComponent<UIBindingTarget>());
                    data.FindProperty("changed.m_PersistentCalls.m_Calls.Array.data[0].m_MethodName").stringValue = "Removed";
                    data.FindProperty("clicked.m_PersistentCalls.m_Calls.Array.data[0].m_Target").objectReferenceValue = null;
                    data.ApplyModifiedPropertiesWithoutUndo();
                });
                string[] issues = ValidateWithoutChangingAssets(path, general: true);
                Assert.That(issues, Has.Some.Contains("[UIBindingTarget.changed[0]]").And.Contains("Removed"));
                Assert.That(issues, Has.Some.Contains("[UIBindingTarget.clicked[0]]"));
                var reopened = AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<UIBindingTarget>();
                Assert.That(reopened.changed.GetPersistentMethodName(0), Is.EqualTo("Removed"));
                Assert.That(reopened.GetComponentInChildren<Button>().onClick.GetPersistentTarget(0), Is.SameAs(reopened));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void ChecksDerivedPersistentEventOnceInCyclicManagedReference()
        {
            var root = new GameObject("Action");
            try
            {
                var item = root.AddComponent<UIBindingTarget>();
                var action = new UIBindingTarget.ClickAction();
                item.action = action;
                action.next = action;
                UnityEventTools.AddPersistentListener(action.clicked, item.Select);
                string path = _folder + "/Action.prefab";
                Assert.That(PrefabUtility.SaveAsPrefabAsset(root, path), Is.Not.Null);
                Assert.That(ValidateWithoutChangingAssets(path, general: true), Is.Empty);

                EditPrefab(path, contents =>
                {
                    using var data = new SerializedObject(contents.GetComponent<UIBindingTarget>());
                    var method = data.FindProperty("action.clicked.m_PersistentCalls.m_Calls.Array.data[0].m_MethodName");
                    method.stringValue = "Removed";
                    data.ApplyModifiedPropertiesWithoutUndo();
                });
                var reopened = AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<UIBindingTarget>();
                var saved = (UIBindingTarget.ClickAction)reopened.action;
                Assert.That(saved.next, Is.SameAs(saved));
                Assert.That(saved.clicked.GetPersistentMethodName(0), Is.EqualTo("Removed"));
                var issues = ValidateWithoutChangingAssets(path, general: true);
                Assert.That(issues, Has.Length.EqualTo(1));
                Assert.That(issues[0], Does.Contain("[UIBindingTarget.action.clicked[0]]").And.Contain("Removed"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [TestCase(nameof(UIBindingTarget.SelectBoxed))]
        [TestCase(nameof(UIBindingTarget.SelectGeneric))]
        public void RejectsUnusableIntegerListenersButKeepsStaticAndOverloadedMethods(string method)
        {
            var root = new GameObject("Listener");
            try
            {
                var item = root.AddComponent<UIBindingTarget>();
                UnityEventTools.AddPersistentListener(item.clicked, Canvas.ForceUpdateCanvases);
                UnityEventTools.AddPersistentListener<int>(item.changed, item.Select);
                string path = _folder + "/Listener.prefab";
                Assert.That(PrefabUtility.SaveAsPrefabAsset(root, path), Is.Not.Null);
                Assert.That(ValidateWithoutChangingAssets(path, general: true), Is.Empty);

                EditPrefab(path, contents =>
                {
                    using var data = new SerializedObject(contents.GetComponent<UIBindingTarget>());
                    data.FindProperty("changed.m_PersistentCalls.m_Calls.Array.data[0].m_MethodName").stringValue = method;
                    data.ApplyModifiedPropertiesWithoutUndo();
                });
                var issues = ValidateWithoutChangingAssets(path, general: true);
                Assert.That(issues, Has.Length.EqualTo(1));
                Assert.That(issues[0], Does.Contain("[UIBindingTarget.changed[0]]").And.Contain(method));
                var reopened = AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<UIBindingTarget>();
                Assert.That(reopened.changed.GetPersistentMethodName(0), Is.EqualTo(method));
                Assert.That(reopened.clicked.GetPersistentMethodName(0), Is.EqualTo(nameof(Canvas.ForceUpdateCanvases)));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void MissingSceneReferenceIsReportedWithoutRewritingTheFieldOrDirtyingTheScene()
        {
            var root = new GameObject("Item");
            try
            {
                var item = root.AddComponent<UIBindingTarget>();
                item.content = UIBindingTests.Child(root, "Content");
                UnityEngine.Object.DestroyImmediate(item.content);
                using var data = new SerializedObject(item);
                int missingId = data.FindProperty("content").objectReferenceInstanceIDValue;
                Assert.That(missingId, Is.Not.Zero);
                bool dirty = root.scene.isDirty;
                Assert.That(UIPanelAssetValidator.ValidateReferences(root), Has.Some.Contains("UIBindingTarget.content"));
                data.Update();
                Assert.That(data.FindProperty("content").objectReferenceInstanceIDValue, Is.EqualTo(missingId));
                Assert.That(root.scene.isDirty, Is.EqualTo(dirty));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void OptionalCursorsCanBeClearedButWindowStillNeedsItsSelector()
        {
            string path = CopyPrefab(UIPanelAssetValidator.ColorPath);
            EditPrefab(path, contents =>
            {
                var selector = contents.GetComponentInChildren<ColorSelector>(true);
                ClearBinding(selector, "innerCursor");
                ClearBinding(selector, "outerCursor");
            });
            Assert.That(ValidateWithoutChangingAssets(path, general: true), Is.Empty);
            EditPrefab(path, contents => ClearBinding(contents.GetComponent<ColorSelectorWindow>(), "selector"));
            Assert.That(ValidateWithoutChangingAssets(path, general: true), Has.Exactly(1).Contains("[selector]"));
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

        private static string[] ValidateWithoutChangingAssets(string path, bool general = false)
        {
            byte[] asset = File.ReadAllBytes(path);
            byte[] meta = File.ReadAllBytes(path + ".meta");
            var scene = SceneManager.GetActiveScene();
            bool wasDirty = scene.isDirty;
            var target = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            bool wasAssetDirty = EditorUtility.IsDirty(target);

            var errors = general ? UIPanelAssetValidator.ValidateReferences(target) : UIPanelAssetValidator.ValidateSelection(target);

            Assert.That(File.ReadAllBytes(path), Is.EqualTo(asset));
            Assert.That(File.ReadAllBytes(path + ".meta"), Is.EqualTo(meta));
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(scene));
            Assert.That(scene.isDirty, Is.EqualTo(wasDirty));
            Assert.That(EditorUtility.IsDirty(target), Is.EqualTo(wasAssetDirty));
            return errors;
        }
    }
}
