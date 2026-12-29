using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using YLFramework.Core.Tests;
using YLFramework.Editor.Core;
using Object = UnityEngine.Object;

namespace YLFramework.Core.Editor.Tests
{
    public sealed class UIBindingTests
    {
        private GameObject _root;
        private UIBindingTarget _target;
        private string _folder;

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("Inventory", typeof(RectTransform));
            _target = _root.AddComponent<UIBindingTarget>();
        }

        [TearDown]
        public void TearDown()
        {
            if (_target)
            {
                Undo.ClearUndo(_target);
            }
            Object.DestroyImmediate(_root);
            if (_folder != null)
            {
                Assert.That(AssetDatabase.DeleteAsset(_folder), Is.True);
                _folder = null;
            }
        }

        [Test]
        public void ScanKeepsViewAndItemRootsButOmitsTheirContentsAndTheExcludedBranch()
        {
            var gold = Child(_root, "Gold");
            var silver = Child(_root, "Silver");
            var goldView = gold.AddComponent<YLCoreSmokePanel>();
            var silverItem = silver.AddComponent<UIBindingTarget>();
            var first = Child(gold, "Buy").AddComponent<Button>();
            var second = Child(silver, "Buy").AddComponent<Button>();
            var ignored = Child(_root, "Ignored");
            var hidden = Child(_root, "Close");
            hidden.SetActive(false);
            var close = hidden.AddComponent<Button>();
            var audioA = hidden.AddComponent<AudioSource>();
            var audioB = hidden.AddComponent<AudioSource>();

            var scan = UIComponentScanner.Scan(_root, silver.transform, ignored.transform);
            Assert.That(new Component[] { goldView, silverItem, close, audioA, audioB }, Is.SubsetOf(scan));
            Assert.That(scan, Has.No.Member(first));
            Assert.That(scan, Has.No.Member(second));
            // Transform 实现了 IEnumerable。两个叶节点的子序列都为空，须按对象身份判断。
            Assert.That(scan.Any(component => component == ignored.transform), Is.False);
            Assert.That(scan.Any(component => component == hidden.transform), Is.True);
            Assert.That(UIComponentScanner.Describe(_root, audioA), Is.Not.EqualTo(UIComponentScanner.Describe(_root, audioB)));
            var repeated = UIComponentScanner.Scan(_root, silver.transform, ignored.transform);
            Assert.That(repeated.Count, Is.EqualTo(scan.Count));
            for (int i = 0; i < scan.Count; i++)
            {
                Assert.That(repeated[i], Is.SameAs(scan[i]));
            }
            Assert.That(UIComponentScanner.Scan(silver), Does.Contain(second));
        }

        [Test]
        public void ExistingValuesAmbiguousNamesAndAssetsAreNeverSelected()
        {
            var present = Child(_root, "Present B").AddComponent<Button>();
            _target.presentButton = present;
            Child(_root, "Present Button").AddComponent<Button>();
            var first = Child(_root, "Buy").AddComponent<Button>();
            var second = Child(_root, "Buy").AddComponent<Button>();
            var close = Child(_root, "Close Button").AddComponent<Button>();
            Child(_root, "Content");
            Child(_root, "Item Prefab");
            Child(_root, "Record Prefab").AddComponent<UIBindingTarget>();
            var presenter = _root.AddComponent<UITipsPresenter>();
            Child(_root, "uiTipItemPrefab");
            Child(_root, "Middle Tip Root");

            var preview = new UIBindingPreview(_target);
            Assert.That(preview.Fields.Select(item => item.Name), Is.EquivalentTo(new[]
            {
                "closeButton", "buyButton", "presentButton", "content", "actions", "shortcuts", "itemPrefab", "recordPrefab"
            }));
            Assert.That(preview.Fields.Where(item => item.IsSelected).Select(item => item.Name),
                Is.EqualTo(new[] { "closeButton" }));
            Assert.That(Field(preview, "closeButton").Proposed.Single(), Is.SameAs(close));
            Assert.That(Field(preview, "presentButton").Current.Single(), Is.SameAs(present));
            Assert.That(new[] { first, second }, Is.SubsetOf(Field(preview, "buyButton").Candidates));
            Assert.That(Field(preview, "buyButton").Paths.Distinct().Count(), Is.EqualTo(5));
            foreach (string name in new[] { "buyButton", "content", "itemPrefab", "recordPrefab", "presentButton" })
            {
                Assert.That(Field(preview, name).Proposed, Is.Empty, name);
            }

            var tips = new UIBindingPreview(presenter);
            Assert.That(tips.Fields.Select(item => item.Name), Does.Not.Contain("uiTipItemPrefab"));
            Assert.That(Field(tips, "middleTipRoot").IsSelected, Is.True);
            Assert.That(_target.closeButton, Is.Null);
        }

        [Test]
        public void ExplicitCollectionChoicesFollowHierarchyAndPreserveEventsThroughUndoAndRedo()
        {
            var first = Child(_root, "First").AddComponent<Button>();
            var close = Child(_root, "Close").AddComponent<Button>();
            var last = Child(_root, "Last").AddComponent<Button>();
            _target.shortcuts.Add(last);
            UnityEventTools.AddPersistentListener(_target.clicked, _target.Select);
            UnityEventTools.AddPersistentListener(close.onClick, _target.Select);

            var preview = new UIBindingPreview(_target);
            Assert.That(Field(preview, "actions").Current, Is.Empty);
            Assert.That(Field(preview, "shortcuts").IsSelected, Is.False);
            Field(preview, "actions").Collect(new[] { last, first });
            Field(preview, "shortcuts").Collect(new[] { close, first });
            var content = Field(preview, "content");
            content.Proposed = new Object[] { first.gameObject };
            content.IsSelected = true;
            Undo.IncrementCurrentGroup();
            Assert.That(UIBindingWriter.Apply(preview), Is.EqualTo(4));
            Undo.FlushUndoRecordObjects();
            Assert.That(_target.actions, Is.EqualTo(new[] { first, last }));
            Assert.That(_target.shortcuts, Is.EqualTo(new[] { first, close }));
            Assert.That(_target.content, Is.SameAs(first.gameObject));
            Assert.That(_target.closeButton, Is.SameAs(close));
            Assert.That(UIBindingWriter.Apply(new UIBindingPreview(_target)), Is.Zero);

            Undo.PerformUndo();
            Assert.That(_target.closeButton, Is.Null);
            Assert.That(_target.actions, Is.Empty);
            Assert.That(_target.shortcuts, Is.EqualTo(new[] { last }));
            Undo.PerformRedo();
            Assert.That(_target.closeButton, Is.SameAs(close));
            Assert.That(_target.actions, Is.EqualTo(new[] { first, last }));
            Assert.That(_target.clicked.GetPersistentTarget(0), Is.SameAs(_target));
            Assert.That(close.onClick.GetPersistentMethodName(0), Is.EqualTo(nameof(UIBindingTarget.Select)));
        }

        [Test]
        public void ApplyingRechecksOwnershipAmbiguityAndChangesBeforeWritingAnyField()
        {
            var close = Child(_root, "Close").AddComponent<Button>();
            var buy = Child(_root, "Buy").AddComponent<Button>();
            var preview = new UIBindingPreview(_target);
            _target.buyButton = close;
            Assert.Throws<InvalidOperationException>(() => UIBindingWriter.Apply(preview));
            Assert.That(_target.buyButton, Is.SameAs(close));
            Assert.That(_target.closeButton, Is.Null);
            _target.buyButton = null;
            var extra = Child(_root, "Buy").AddComponent<Button>();
            Assert.Throws<InvalidOperationException>(() => UIBindingWriter.Apply(preview));
            Assert.That(_target.closeButton, Is.Null);
            Object.DestroyImmediate(extra.gameObject);

            buy.transform.SetParent(null);
            try
            {
                Assert.Throws<InvalidOperationException>(() => UIBindingWriter.Apply(preview));
                Assert.That(_target.closeButton, Is.Null);
                var values = new Dictionary<string, Component> { ["closeButton"] = close, ["buyButton"] = buy };
                Assert.Throws<InvalidOperationException>(() => UIBindingWriter.AssignNew(_target, values));
                Assert.That(_target.closeButton, Is.Null);
                _target.shortcuts.Add(buy);
                var foreign = new UIBindingPreview(_target);
                Assert.That(Field(foreign, "shortcuts").IsLocked, Is.True);
                Assert.That(UIBindingWriter.Apply(foreign), Is.EqualTo(1));
                Assert.That(_target.shortcuts.Single(), Is.SameAs(buy));
            }
            finally
            {
                Object.DestroyImmediate(buy.gameObject);
            }
        }

        [Test]
        public void VariantAndSceneInstanceChangeOnlyTheirOwnReferences()
        {
            string path = CreatePrefab();
            byte[] original = File.ReadAllBytes(path);
            var source = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(source);
            string variantPath = _folder + "/Variant.prefab";
            try
            {
                var variant = PrefabUtility.SaveAsPrefabAsset(instance, variantPath);
                Assert.That(PrefabUtility.GetPrefabAssetType(variant), Is.EqualTo(PrefabAssetType.Variant));
                var target = instance.GetComponent<UIBindingTarget>();
                Assert.That(UIBindingWriter.Apply(new UIBindingPreview(target)), Is.EqualTo(1));
                using var data = new SerializedObject(target);
                Assert.That(data.FindProperty("closeButton").prefabOverride, Is.True);
                Assert.That(data.FindProperty("buyButton").prefabOverride, Is.False);
                Assert.That(source.GetComponent<UIBindingTarget>().closeButton, Is.Null);

                var asset = variant.GetComponent<UIBindingTarget>();
                Assert.That(UIBindingWriter.Apply(new UIBindingPreview(asset)), Is.EqualTo(1));
                AssetDatabase.ImportAsset(variantPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                var reopened = AssetDatabase.LoadAssetAtPath<GameObject>(variantPath).GetComponent<UIBindingTarget>();
                Assert.That(reopened.closeButton, Is.SameAs(reopened.GetComponentInChildren<Button>()));
                Assert.That(reopened.clicked.GetPersistentTarget(0), Is.SameAs(reopened));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));
            }
            finally
            {
                Object.DestroyImmediate(instance);
            }
        }

        [Test]
        public void PrefabStageUsesItsOwnInstanceWithoutSavingOrEditingTheOpenAsset()
        {
            string path = CreatePrefab();
            byte[] original = File.ReadAllBytes(path);
            var selection = Selection.objects;
            Assert.That(PrefabStageUtility.GetCurrentPrefabStage(), Is.Null);
            var stage = PrefabStageUtility.OpenPrefab(path);
            try
            {
                var script = stage.prefabContentsRoot.GetComponent<UIBindingTarget>();
                Assert.That(UIBindingWriter.CanEdit(AssetDatabase.LoadAssetAtPath<GameObject>(path), out _), Is.False);
                Assert.That(UIBindingWriter.Apply(new UIBindingPreview(script)), Is.EqualTo(1));
                Assert.That(script.closeButton, Is.SameAs(script.GetComponentInChildren<Button>()));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));
            }
            finally
            {
                if (stage && PrefabStageUtility.GetCurrentPrefabStage() == stage)
                {
                    stage.ClearDirtiness();
                    StageUtility.GoToMainStage();
                }
                Selection.objects = selection;
            }
        }

        private string CreatePrefab()
        {
            _folder = "Assets/YLBinding-" + Guid.NewGuid().ToString("N");
            Assert.That(AssetDatabase.CreateFolder("Assets", Path.GetFileName(_folder)), Is.Not.Empty);
            Child(_root, "Close").AddComponent<Button>();
            UnityEventTools.AddPersistentListener(_target.clicked, _target.Select);
            string path = _folder + "/Panel.prefab";
            Assert.That(PrefabUtility.SaveAsPrefabAsset(_root, path), Is.Not.Null);
            return path;
        }

        internal static GameObject Child(GameObject parent, string name)
        {
            var child = new GameObject(name, typeof(RectTransform));
            if (child.scene != parent.scene)
            {
                SceneManager.MoveGameObjectToScene(child, parent.scene);
            }
            child.transform.SetParent(parent.transform, false);
            return child;
        }

        private static UIBindingField Field(UIBindingPreview preview, string name) =>
            preview.Fields.Single(field => field.Name == name);
    }
}
