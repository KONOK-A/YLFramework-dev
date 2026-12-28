using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Build.Layout;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Resource;
using YLFramework.Testing.Editor;
using Object = UnityEngine.Object;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables")]
    public sealed class ResourceWorkbenchDeliveryTests
    {
        private const string DefaultRegistration = AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName;
        private const string LegacyRegistration = AddressableAssetSettingsDefaultObject.kDefaultConfigAssetName;
        private const string ProbeWarning = "探针仅提醒普通构建";
        private const string ProbeCompression = "测试压缩设置";
        private static string _probeSettingsPath;
        private static bool _shouldFailProbe;
        private static bool _showOtherNotice;
        private FieldInfo _defaultCache;
        private object _previousCache;
        private Object _previousRegistration;
        private Object _previousLegacyRegistration;
        private Object[] _previousSelection;
        private string _root;
        private AddressableAssetSettings _settings;
        private ResourceWorkbenchWindow _window;

        [SetUp]
        public void SetUp()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            _previousSelection = Selection.objects;
            _defaultCache = typeof(AddressableAssetSettingsDefaultObject).GetField("s_DefaultSettingsObject",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(_defaultCache, Is.Not.Null);
            _previousCache = _defaultCache.GetValue(null);
            EditorBuildSettings.TryGetConfigObject(DefaultRegistration, out _previousRegistration);
            EditorBuildSettings.TryGetConfigObject(LegacyRegistration, out _previousLegacyRegistration);

            var name = "YLWorkbenchDelivery-" + Guid.NewGuid().ToString("N");
            _root = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", name));
            Assert.That(_root, Is.Not.Empty);
            AssetDatabase.CreateFolder(_root, "Configuration");
            _settings = AddressableAssetSettings.Create(_root + "/Configuration", "Settings", true, true);
            _settings.DisableCatalogUpdateOnStartup = true;
            SaveConfiguration();

            var registration = ScriptableObject.CreateInstance<AddressableAssetSettingsDefaultObject>();
            using var serialized = new SerializedObject(registration);
            serialized.FindProperty("m_AddressableAssetSettingsGuid").stringValue =
                AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(_settings));
            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.CreateAsset(registration, _root + "/Configuration/DefaultObject.asset");
            EditorBuildSettings.RemoveConfigObject(LegacyRegistration);
            EditorBuildSettings.AddConfigObject(DefaultRegistration, registration, true);
            _defaultCache.SetValue(null, null);
        }

        [TearDown]
        public void TearDown()
        {
            if (_window)
            {
                _window.Close();
            }
            if (_defaultCache == null)
            {
                return;
            }
            try
            {
                Selection.objects = _previousSelection;
                EditorBuildSettings.RemoveConfigObject(DefaultRegistration);
                if (_previousRegistration)
                {
                    EditorBuildSettings.AddConfigObject(DefaultRegistration, _previousRegistration, true);
                }
                if (_previousLegacyRegistration)
                {
                    EditorBuildSettings.AddConfigObject(LegacyRegistration, _previousLegacyRegistration, true);
                }
                if (!string.IsNullOrEmpty(_root))
                {
                    AssetDatabase.DeleteAsset(_root);
                }
            }
            finally
            {
                _defaultCache.SetValue(null, _previousCache);
            }
        }

        [Test]
        public void DuplicateObjectsCountDistinctPhysicalBundlesAndKeepEveryKnownSource()
        {
            const ulong MiB = 1024 * 1024;
            var (layout, report, files) = DuplicateFixture(0, 0, 1, 2);
            foreach (var file in files)
            {
                file.OtherAssets[0].Objects.Add(new BuildLayout.ObjectData
                {
                    LocalIdentifierInFile = 11,
                    SerializedSize = MiB,
                    StreamedSize = 3 * MiB
                });
            }
            DeclareDuplicate(report, 11, files[0], files[0], files[1], files[2]);
            DeclareDuplicate(report, 11, files[2], files[3]);
            layout.DuplicatedAssets.Add(report);

            var analysis = new ResourceBuildAnalysis(layout, "", "");
            var duplicates = analysis.Duplicates;
            var item = duplicates.Single();
            Assert.That(analysis.Duplicates, Is.SameAs(duplicates));
            Assert.That(item.Guid, Is.EqualTo(report.AssetGuid));
            Assert.That(item.Path, Is.EqualTo("Assets/Skin.png"));
            Assert.That(item.TypeName, Is.EqualTo("Texture2D"));
            Assert.That(item.Bundles.Count, Is.EqualTo(3));
            Assert.That(item.HasReliableSource, Is.True, item.SourceIssue);
            var first = item.Bundles.Single(bundle => bundle.Data == files[0].Bundle);
            Assert.That(item.Sources(first).Select(source => source.AssetPath),
                Is.EquivalentTo(new[] { "Assets/Panel0.prefab", "Assets/Panel1.prefab" }));
            var part = item.Objects.Single();
            Assert.That(part.LocalId, Is.EqualTo(11));
            Assert.That(part.SerializedSize, Is.EqualTo(MiB));
            Assert.That(part.StreamedSize, Is.EqualTo(3 * MiB));
            Assert.That(part.Bundles.Count, Is.EqualTo(3));
            Assert.That(item.ExtraBytes, Is.EqualTo(8 * MiB));
            Assert.That(item.KnownBytes, Is.EqualTo(8 * MiB));
            Assert.That(item.UnknownObjects, Is.Zero);
        }

        [Test]
        public void NeitherReferencesNorDifferentObjectsOfOneAssetAreCopiesAcrossBundles()
        {
            var (layout, report, files) = DuplicateFixture(0, 0, 1, 2);
            files[0].Bundle.Dependencies = new() { files[3].Bundle };
            files[2].Bundle.Dependencies = new() { files[3].Bundle };
            files[0].OtherAssets[0].ReferencingAssets.Add(files[1].Assets[0]);
            Assert.That(new ResourceBuildAnalysis(layout, "", "").Duplicates, Is.Empty);

            DeclareDuplicate(report, 1, files[0], files[1]);
            DeclareDuplicate(report, 2, files[2], files[2]);
            DeclareDuplicate(report, 3, files[3]);
            Assert.That(new ResourceBuildAnalysis(layout, "", "").Duplicates, Is.Empty);
        }

        [Test]
        public void MixedObjectSizesReportOnlyTheComparableSubtotalAndNeverMultiplyTheWholeAtlas()
        {
            var (layout, report, files) = DuplicateFixture(0, 1, 2);
            foreach (var file in files)
            {
                var asset = file.OtherAssets[0];
                asset.ObjectCount = 3;
                asset.SerializedSize = 4096;
                asset.Objects.Add(new BuildLayout.ObjectData { LocalIdentifierInFile = 1, SerializedSize = 30 });
                asset.Objects.Add(new BuildLayout.ObjectData { LocalIdentifierInFile = 2, StreamedSize = 15 });
                asset.Objects.Add(new BuildLayout.ObjectData { LocalIdentifierInFile = 3, SerializedSize = 20 });
            }
            DeclareDuplicate(report, 1, files[0], files[1], files[2]);
            DeclareDuplicate(report, 2, files[0], files[1]);
            DeclareDuplicate(report, 3, files[1], files[2]);
            files[2].OtherAssets[0].Objects[2].SerializedSize = 28;
            var item = new ResourceBuildAnalysis(layout, "", "").Duplicates.Single();
            Assert.That(item.Objects.Count, Is.EqualTo(3));
            Assert.That(item.Bundles.Count, Is.EqualTo(3));
            Assert.That(item.Objects.Single(part => part.LocalId == 1).ExtraBytes, Is.EqualTo(60UL));
            Assert.That(item.Objects.Single(part => part.LocalId == 2).ExtraBytes, Is.EqualTo(15UL));
            Assert.That(item.Objects.Single(part => part.LocalId == 3).ExtraBytes, Is.Null);
            Assert.That(item.ExtraBytes, Is.Null);
            Assert.That(item.KnownBytes, Is.EqualTo(75UL));
            Assert.That(item.UnknownObjects, Is.EqualTo(1));
        }

        [Test]
        public void LayoutWithoutInlineObjectsUsesOnlyUnambiguousSingleObjectSizes()
        {
            var (layout, report, files) = DuplicateFixture(0, 1);
            DeclareDuplicate(report, 2800000, files);
            var single = new ResourceBuildAnalysis(layout, "", "").Duplicates.Single();
            Assert.That(single.ExtraBytes, Is.EqualTo(43916UL));
            var included = report.DuplicatedObjects.Single().IncludedInBundleFiles;
            included.Add(new BuildLayout.File { Name = "missing" });
            var unresolved = new ResourceBuildAnalysis(layout, "", "").Duplicates.Single();
            Assert.That(unresolved.ExtraBytes, Is.Null);
            Assert.That(unresolved.HasReliableSource, Is.False);
            included.RemoveAt(included.Count - 1);

            files[1].OtherAssets[0].ObjectCount = 2;
            Assert.That(new ResourceBuildAnalysis(layout, "", "").Duplicates.Single().ExtraBytes, Is.Null);
            files[1].OtherAssets[0].ObjectCount = 1;
            DeclareDuplicate(report, 21300001, files);
            var slices = new ResourceBuildAnalysis(layout, "", "").Duplicates.Single();
            Assert.That(slices.UnknownObjects, Is.EqualTo(2));
            Assert.That(slices.ExtraBytes, Is.Null);
            Assert.That(slices.HasReliableSource, Is.False);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void PackagesRemainVisibleAsSourcesWithoutExpandingExtractionScope(bool mixed)
        {
            var (layout, report, files) = DuplicateFixture(0, 1);
            DeclareDuplicate(report, 2800000, files);
            files[0].Assets[0].AssetPath = "Packages/example/UI/Login.prefab";
            if (!mixed)
            {
                files[1].Assets[0].AssetPath = "Packages/example/UI/Shop.prefab";
            }
            var analysis = new ResourceBuildAnalysis(layout, "", "");
            var item = analysis.Duplicates.Single();
            Assert.That(item.Bundles.SelectMany(item.Sources), Is.EquivalentTo(files.Select(file => file.Assets.Single())));
            Assert.That(item.HasReliableSource, Is.False);
            Assert.That(item.SourceIssue, Does.Contain("Packages"));
        }

        [Test]
        public void LinkedReportWithoutDuplicatesStillDetectsReplacement()
        {
            var path = Path.GetFullPath(_root + "/EmptyLayout.json");
            new BuildLayout().WriteToFile(path, prettyPrint: false);
            var empty = new ResourceBuildAnalysis(new BuildLayout(), path, ResourceDeliveryChecks.ReadArchiveHash(path),
                _settings, new Dictionary<BuildLayout.Bundle, string>());
            empty.CheckContext(_settings);
            Assert.That(empty.ReadOnlyReason, Is.Null);
            File.WriteAllText(path, "{}");
            empty.CheckContext(_settings);
            Assert.That(empty.ReadOnlyReason, Does.Contain("重新构建"));
            Assert.That(empty.Duplicates, Is.Empty);
        }

        [Test]
        public void HeaderWithoutLayoutCannotMasqueradeAsAnEmptyBuild()
        {
            var path = Path.GetFullPath(_root + "/Header.json");
            File.WriteAllText(path, "{\"UnityVersion\":\"test\",\"PackageVersion\":\"test\",\"AddressablesEditorSettings\":{}}");
            Assert.Throws<InvalidDataException>(() => ResourceBuildLayoutReader.Read(path));
            var layout = new BuildLayout
            {
                UnityVersion = Application.unityVersion,
                PackageVersion = "test",
                AddressablesEditorSettings = new BuildLayout.AddressablesEditorData()
            };
            layout.WriteToFile(path, prettyPrint: false);
            Assert.That(ResourceBuildLayoutReader.Read(path).Bundles, Is.Empty);
        }

        [Test]
        public void UnsavedShopComponentChangeBlocksExtractionWithoutSavingThePrefab()
        {
            var analysis = CreateExtractionFixture(_settings, _root);
            var draft = analysis.PrepareExtraction(_settings, analysis.Duplicates);
            Assert.That(draft.Review(_settings.DefaultGroup).Errors, Is.Empty);
            var path = _root + "/ShopPanel.prefab";
            var before = File.ReadAllBytes(path);
            var image = AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<UnityEngine.UI.RawImage>();
            var texture = image.texture;
            Assert.That(texture, Is.Not.Null);
            try
            {
                image.texture = null;
                EditorUtility.SetDirty(image);
                Assert.Throws<InvalidOperationException>(() => draft.Apply());
                Assert.That(_settings.DefaultGroup.entries, Is.Empty);
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
                Assert.That(image.texture, Is.Null);
                Assert.That(EditorUtility.IsDirty(image), Is.True);
                Assert.That(analysis.ReadOnlyReason, Does.Contain("重新构建"));
            }
            finally
            {
                image.texture = texture;
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            }
        }

        [Test]
        public void UnresolvedCopiesRemainVisibleButDoNotClaimReliableProjectSources()
        {
            var (layout, report, files) = DuplicateFixture(0, 1);
            DeclareDuplicate(report, 7, files);
            var data = files[1].OtherAssets[0];
            data.ReferencingAssets.Clear();
            var noSource = new ResourceBuildAnalysis(layout, "", "").Duplicates.Single();
            Assert.That(noSource.HasReliableSource, Is.False);
            Assert.That(noSource.SourceIssue, Is.Not.Empty);
            Assert.That(noSource.Sources(noSource.Bundles.Single(bundle => bundle.Data == files[0].Bundle)).Count,
                Is.EqualTo(1));
            data.ReferencingAssets.Add(files[1].Assets[0]);
            data.AssetPath = "Assets/Another.png";
            var conflict = new ResourceBuildAnalysis(layout, "", "").Duplicates.Single();
            Assert.That(conflict.HasReliableSource, Is.False);
            Assert.That(conflict.Path, Is.Null.Or.Empty);
            files[1].OtherAssets.Clear();
            var incomplete = new ResourceBuildAnalysis(layout, "", "").Duplicates.Single();
            Assert.That(incomplete.ExtraBytes, Is.Null);
            Assert.That(incomplete.HasReliableSource, Is.False);
            report.AssetGuid = "generated";
            var generated = new ResourceBuildAnalysis(layout, "", "").Duplicates.Single();
            Assert.That(generated.HasReliableSource, Is.False);
            Assert.That(generated.Path, Is.Null.Or.Empty);
        }

        private static (BuildLayout Layout, BuildLayout.AssetDuplicationData Report, BuildLayout.File[] Files)
            DuplicateFixture(params int[] bundleIndices)
        {
            var layout = new BuildLayout();
            var report = new BuildLayout.AssetDuplicationData { AssetGuid = Guid.NewGuid().ToString("N") };
            layout.DuplicatedAssets.Add(report);
            var bundles = bundleIndices.Distinct().ToDictionary(index => index, index =>
            {
                var group = new BuildLayout.Group { Guid = Guid.NewGuid().ToString("N"), Name = "Group" + index };
                var bundle = new BuildLayout.Bundle { Group = group, Name = "same.bundle" };
                layout.Groups.Add(group);
                group.Bundles.Add(bundle);
                return bundle;
            });
            var files = new BuildLayout.File[bundleIndices.Length];
            for (int index = 0; index < bundleIndices.Length; index++)
            {
                var bundle = bundles[bundleIndices[index]];
                var file = new BuildLayout.File { Name = "file" + index, Bundle = bundle };
                files[index] = file;
                bundle.Files.Add(file);
                var source = new BuildLayout.ExplicitAsset
                {
                    Guid = Guid.NewGuid().ToString("N"),
                    AssetPath = $"Assets/Panel{index}.prefab",
                    File = file,
                    Bundle = bundle
                };
                file.Assets.Add(source);
                file.OtherAssets.Add(new BuildLayout.DataFromOtherAsset
                {
                    File = file,
                    AssetGuid = report.AssetGuid,
                    AssetPath = "Assets/Skin.png",
                    MainAssetType = UnityEditor.AddressableAssets.Build.Layout.AssetType.Texture2D,
                    ObjectCount = 1,
                    SerializedSize = 212,
                    StreamedSize = 43704,
                    ReferencingAssets = { source }
                });
            }
            return (layout, report, files);
        }

        private static void DeclareDuplicate(BuildLayout.AssetDuplicationData asset, long id,
            params BuildLayout.File[] files)
        {
            var part = new BuildLayout.ObjectDuplicationData { LocalIdentifierInFile = id };
            part.IncludedInBundleFiles.AddRange(files);
            asset.DuplicatedObjects.Add(part);
        }

        [UnityTest]
        public IEnumerator UnresolvedFileCannotBeReportedAsNoDuplicates()
        {
            yield return OpenDelivery();
            var (layout, report, files) = DuplicateFixture(0, 0);
            DeclareDuplicate(report, 2800000, files);
            var page = _window.rootVisualElement.Q("workbench-page");
            using var view = new ResourceWorkbenchAnalysisView(_settings, () => { }, () => { });
            page.Add(view.Root);
            try
            {
                var sameBundle = ShowEmptyResult();
                Assert.That(sameBundle, Does.Contain("没有跨包重复"));
                var included = report.DuplicatedObjects.Single().IncludedInBundleFiles;
                included[1] = new BuildLayout.File { Name = "unresolved" };
                Assert.That(ShowEmptyResult(), Does.Contain("不完整").And.Not.Contain("没有跨包重复"));
                included[0] = null;
                Assert.That(ShowEmptyResult(), Does.Contain("不完整"));
            }
            finally
            {
                view.Root.RemoveFromHierarchy();
            }

            string ShowEmptyResult()
            {
                var analysis = new ResourceBuildAnalysis(layout, "", "");
                view.Show(analysis);
                Submit(view.Root.Q<Button>("workbench-analysis-duplicates"));
                Assert.That(analysis.Duplicates, Is.Empty);
                Assert.That(view.Root.Q<Button>("workbench-analysis-extract").enabledInHierarchy, Is.False);
                Assert.That(view.Root.Q("workbench-analysis-detail").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(view.Root.Q<Label>("workbench-analysis-summary").text, Does.Not.Contain("0 B"));
                return view.Root.Q(className: "yl-analysis-empty").Q<Label>().text;
            }
        }

        [UnityTest]
        public IEnumerator AnalysisContextMenusCopyTheClickedRowAndShowFeedback()
        {
            var (layout, report, files) = DuplicateFixture(0, 1);
            files[1].Bundle.Name = "ui_shop_assets_0123456789abcdef.bundle";
            DeclareDuplicate(report, 2800000, files);
            yield return OpenDelivery();
            var root = _window.rootVisualElement;
            var page = root.Q("workbench-page");
            var delivery = page[0];
            delivery.style.display = DisplayStyle.None;
            using var view = new ResourceWorkbenchAnalysisView(_settings, () => { }, () => { });
            page.Add(view.Root);
            try
            {
                view.Show(new ResourceBuildAnalysis(layout, "", ""));
                var bundles = view.Root.Q<MultiColumnListView>("workbench-analysis-bundles");
                var second = (ResourceBuildAnalysis.Bundle)bundles.itemsSource[1];
                yield return CopyFromRow(bundles, 1, "复制完整包名", second.Data.Name, "已复制完整包名");
                Submit(view.Root.Q<Button>("workbench-analysis-duplicates"));
                var duplicates = view.Root.Q<MultiColumnListView>("workbench-analysis-repeated");
                yield return CopyFromRow(duplicates, 0, "复制资产路径", "Assets/Skin.png", "已复制资产路径");
            }
            finally
            {
                view.Root.RemoveFromHierarchy();
                delivery.style.display = DisplayStyle.Flex;
            }

            IEnumerator CopyFromRow(MultiColumnListView table, int index, string command, string expected, string feedback)
            {
                yield return WaitFor(() =>
                    table.GetRootElementForIndex(index)?.Q(className: "yl-analysis-cell")?.layout.width > 0);
                var selected = table.selectedItem;
                var cell = table.GetRootElementForIndex(index).Q(className: "yl-analysis-cell");
                Assert.That(cell.userData, Is.SameAs(table.itemsSource[index]));
                ResourceWorkbenchViewTests.SendPointerClick(cell, button: 1);
                var menu = root.panel.visualTree.Q("workbench-menu");
                Assert.That(menu, Is.Not.Null, command);
                var row = menu.Query(className: "yl-workbench-menu-row").ToList()
                    .Single(item => item.Q<Label>(className: "yl-workbench-menu-caption").text == command);
                yield return WaitFor(() => row.layout.height > 0 &&
                    ResourceWorkbenchFocus.IsInside(menu, root.focusController.focusedElement as VisualElement));
                ResourceWorkbenchViewTests.SendPointerClick(row, button: 1);
                yield return null;
                Assert.That(menu.panel, Is.Not.Null);
                Assert.That(table.selectedItem, Is.SameAs(selected));
                yield return AssertMenuCopy(root, expected, feedback, writer => view.WriteClipboard = writer,
                    () => ResourceWorkbenchViewTests.SendPointerClick(row, 0));
                Assert.That(menu.panel, Is.Null);
                Assert.That(table.selectedItem, Is.SameAs(selected));
                var toast = root.Q<Label>("workbench-copy-feedback");
                Assert.That(toast, Is.Not.Null);
                Assert.That(toast.text, Is.EqualTo(feedback));
                Assert.That(toast.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            }
        }

        [UnityTest]
        public IEnumerator ReadOnlyRefreshKeepsTheSourceBundleAndItsReturnLink()
        {
            var analysis = CreateExtractionFixture(_settings, _root);
            yield return OpenDelivery();
            var page = _window.rootVisualElement.Q("workbench-page");
            var delivery = page[0];
            delivery.style.display = DisplayStyle.None;
            using var view = new ResourceWorkbenchAnalysisView(_settings, () => { }, () => { });
            var root = view.Root;
            page.Add(root);
            try
            {
                view.Show(analysis);
                Submit(root.Q<Button>("workbench-analysis-duplicates"));
                Submit(root.Q<Button>("workbench-analysis-all"));
                var extract = root.Q<Button>("workbench-analysis-extract");
                Assert.That(extract.enabledInHierarchy, Is.True);
                var title = root.Q<Label>("workbench-analysis-detail-title");
                var original = title.text;
                var detail = root.Q("workbench-analysis-detail");
                Assert.That(detail.Query<Label>().ToList().Select(label => label.text), Does.Contain("引用来源 · UI_Panels"));
                var sources = detail.Query<Button>("workbench-analysis-source-bundle").ToList();
                Assert.That(sources, Has.Count.EqualTo(2));
                Assert.That(sources.Select(button => button.text), Has.Some.Contains("LoginPanel").And.Some.Contains("ShopPanel"));
                Assert.That(sources.All(button => button.parent.Q<Button>("workbench-copy-path") != null), Is.True);
                Submit(root.Q<Button>("workbench-analysis-source-bundle"));
                var bundle = title.text;
                Assert.That(bundle, Is.Not.EqualTo(original));
                var firstLink = root.Q<Button>("workbench-copy-path");
                Assert.That(firstLink, Is.Not.Null);
                Assert.That(detail.Query<Label>(className: "yl-form-section").ToList().Select(label => label.text),
                    Has.None.EndsWith("  0"));
                analysis.Invalidate();
                view.CheckReport();
                Assert.That(extract.enabledInHierarchy, Is.False);
                view.CheckReport();
                Assert.That(title.text, Is.EqualTo(bundle));
                Assert.That(root.Q<Button>("workbench-copy-path"), Is.SameAs(firstLink));
                Submit(root.Q<Button>("workbench-analysis-previous"));
                var notice = root.Q<Label>("workbench-analysis-status");
                Assert.That(notice.text, Does.Contain("重新构建"));
                Assert.That(notice.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(root.Q("workbench-analysis-eligibility").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(title.text, Is.EqualTo(original));
                Assert.That(root.Q("workbench-analysis-previous").style.display.value, Is.EqualTo(DisplayStyle.None));
            }
            finally
            {
                root.RemoveFromHierarchy();
                delivery.style.display = DisplayStyle.Flex;
            }
        }

        [UnityTest]
        public IEnumerator ShrinkingWithSearchFocusedDoesNotLeaveHiddenHistory()
        {
            yield return OpenDelivery();
            var previousPosition = _window.position;
            _window.position = new Rect(40, 40, 1150, 680);
            var (layout, report, files) = DuplicateFixture(0, 1);
            DeclareDuplicate(report, 2800000, files);
            var page = _window.rootVisualElement.Q("workbench-page");
            var delivery = page[0];
            delivery.style.display = DisplayStyle.None;
            var back = 0;
            using var view = new ResourceWorkbenchAnalysisView(_settings, () => back++, () => { });
            var root = view.Root;
            page.Add(root);
            try
            {
                view.Show(new ResourceBuildAnalysis(layout, "", ""));
                Submit(root.Q<Button>("workbench-analysis-duplicates"));
                var details = root.Q("workbench-analysis-detail");
                yield return WaitFor(() => root.layout.width >= 960 && details.layout.height > 0);
                Submit(root.Q<Button>("workbench-analysis-source-bundle"));
                var title = root.Q<Label>("workbench-analysis-detail-title");
                Assert.That(title.text, Does.Contain("Panel"));
                _window.Focus();
                SendAnalysisKey(root, KeyCode.F, EventModifiers.Control);
                var search = root.Q("workbench-analysis-search");
                yield return WaitFor(() => ResourceWorkbenchFocus.IsInside(search, root.focusController.focusedElement as VisualElement));
                _window.position = new Rect(40, 40, 540, 360);
                yield return WaitFor(() => details.resolvedStyle.display == DisplayStyle.None);
                SendAnalysisKey(root, KeyCode.Escape);
                Assert.That(back, Is.EqualTo(1));
                Assert.That(title.text, Is.EqualTo("Skin.png"));
            }
            finally
            {
                root.RemoveFromHierarchy();
                delivery.style.display = DisplayStyle.Flex;
                _window.position = previousPosition;
            }
        }

        private static void SendAnalysisKey(VisualElement root, KeyCode code, EventModifiers modifiers = EventModifiers.None)
        {
            var panel = root.panel.visualTree;
            using var key = KeyDownEvent.GetPooled(new Event { type = EventType.KeyDown, keyCode = code, modifiers = modifiers });
            key.target = panel;
            panel.SendEvent(key);
        }

        [Test]
        public void GroupSelectionRemainsUnambiguousWhenANameMatchesTheGeneratedCaption()
        {
            const string Placeholder = "请选择目标分组";
            var first = Guid.NewGuid().ToString("N");
            var second = Guid.NewGuid().ToString("N");
            var captions = ResourceWorkbenchMenu.GroupChoices(new[]
            {
                (first, Placeholder),
                (second, $"{Placeholder}  [{first}]")
            }, Placeholder);
            var field = new YLEditorMenu.SelectField<string>("目标分组", captions, captions[0], name => name);
            field.Index = 2;
            Assert.That(field.Index, Is.EqualTo(2));
            Assert.That(captions.Distinct().Count(), Is.EqualTo(3));
        }

        [UnityTest]
        public IEnumerator DuplicateTabKeepsBundleSelectionFiltersAndReadOnlyReportBoundaries()
        {
            yield return OpenDelivery();
            var (layout, report, files) = DuplicateFixture(0, 1);
            DeclareDuplicate(report, 2800000, files);
            var view = new ResourceWorkbenchAnalysisView(_settings, () => { }, () => { });
            var root = _window.rootVisualElement;
            _window.position = new Rect(40, 40, 1150, 680);
            var page = root.Q("workbench-page");
            var delivery = page[0];
            delivery.style.display = DisplayStyle.None;
            page.Add(view.Root);
            try
            {
                view.Show(new ResourceBuildAnalysis(layout, "", ""));
                var search = (INotifyValueChanged<string>)root.Q("workbench-analysis-search");
                var bundles = root.Q<MultiColumnListView>("workbench-analysis-bundles");
                search.value = "Panel1";
                yield return WaitFor(() => bundles.itemsSource?.Count == 1);
                Submit(root.Q<Button>("workbench-analysis-duplicates"));
                var table = root.Q<MultiColumnListView>("workbench-analysis-repeated");
                yield return WaitFor(() => table.layout.height > 0);
                Assert.That(table.itemsSource.Count, Is.EqualTo(1));
                Assert.That(search.value, Is.Empty);
                Assert.That(table.columns["check"].visible, Is.False);
                Assert.That(root.Q<Label>("workbench-analysis-context").text, Does.Contain("只读"));
                Assert.That(table.columns["size"].title, Does.Contain("估算"));
                Assert.That(root.Q("workbench-analysis-eligibility").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(root.Q<Button>("workbench-analysis-extract").enabledInHierarchy, Is.False);
                Assert.That(root.Q<Label>("workbench-analysis-detail-title").text, Is.EqualTo("Skin.png"));
                Assert.That(root.Q<Button>("workbench-analysis-locate"), Is.Null);
                var assetActions = root.Q(className: "yl-analysis-asset-info");
                Assert.That(assetActions.Q<Button>("workbench-copy-path").enabledInHierarchy, Is.True);
                var sources = root.Query<Button>("workbench-analysis-source-bundle").ToList();
                Assert.That(sources.Count, Is.EqualTo(2));
                Submit(sources[1]);
                Submit(root.Q<Button>("workbench-analysis-previous"));
                Assert.That(root.Q<Label>("workbench-analysis-detail-title").text, Is.EqualTo("Skin.png"));

                // 直接关闭二级详情后再拉宽，双栏必须回到原高亮行，不能留下空的返回栈。
                _window.position = new Rect(40, 40, 540, 360);
                var details = root.Q<Button>("workbench-analysis-details");
                yield return WaitFor(() => details.resolvedStyle.display == DisplayStyle.Flex && !table.columns["group"].visible);
                Submit(details);
                Submit(root.Q<Button>("workbench-analysis-source-bundle"));
                Assert.That(root.Q<Label>("workbench-analysis-detail-title").text, Does.Contain("Panel"));
                Submit(root.Q<Button>("workbench-analysis-close-detail"));
                _window.position = new Rect(40, 40, 1150, 680);
                yield return WaitFor(() => details.resolvedStyle.display == DisplayStyle.None && table.columns["group"].visible);
                Assert.That(root.Q<Label>("workbench-analysis-detail-title").text, Is.EqualTo("Skin.png"));
                Assert.That(root.Q("workbench-analysis-previous").style.display.value, Is.EqualTo(DisplayStyle.None));
                search.value = "Skin";
                yield return WaitFor(() => root.Q<Label>("workbench-analysis-detail-title").text == "Skin.png");
                Submit(root.Q<Button>("workbench-analysis-packages"));
                Assert.That(search.value, Is.EqualTo("Panel1"));
                Assert.That(bundles.itemsSource.Count, Is.EqualTo(1));
                Submit(root.Q<Button>("workbench-analysis-duplicates"));
                Assert.That(search.value, Is.EqualTo("Skin"));
                view.Show(new ResourceBuildAnalysis(new BuildLayout(), "", ""));
                Submit(root.Q<Button>("workbench-analysis-duplicates"));
                Assert.That(root.Q<MultiColumnListView>("workbench-analysis-repeated").itemsSource.Count, Is.Zero);
                Assert.That(root.Q<Button>("workbench-analysis-source-bundle"), Is.Null);
                Assert.That(root.Q<Button>("workbench-analysis-extract").enabledInHierarchy, Is.False);
            }
            finally
            {
                view.Dispose();
                view.Root.RemoveFromHierarchy();
                delivery.style.display = DisplayStyle.Flex;
            }
        }

        [UnityTest]
        public IEnumerator GroupFilterKeepsDistinctGroupsEvenWhenNamesMatchThePlaceholder()
        {
            yield return OpenDelivery();
            var (layout, report, files) = DuplicateFixture(0, 1);
            DeclareDuplicate(report, 2800000, files);
            foreach (var group in layout.Groups)
            {
                group.Name = "全部分组";
            }
            var page = _window.rootVisualElement.Q("workbench-page");
            var delivery = page[0];
            delivery.style.display = DisplayStyle.None;
            using var view = new ResourceWorkbenchAnalysisView(_settings, () => { }, () => { });
            page.Add(view.Root);
            try
            {
                view.Show(new ResourceBuildAnalysis(layout, "", ""));
                var groups = view.Root.Q<YLEditorMenu.SelectField<string>>("workbench-analysis-group");
                var table = view.Root.Q<MultiColumnListView>("workbench-analysis-bundles");
                Assert.That(groups.Choices.Distinct().Count(), Is.EqualTo(3));
                groups.Index = 1;
                Assert.That(table.itemsSource.Count, Is.EqualTo(1));
                var first = table.itemsSource[0];
                groups.Index = 2;
                Assert.That(table.itemsSource.Count, Is.EqualTo(1));
                Assert.That(table.itemsSource[0], Is.Not.SameAs(first));
                Submit(view.Root.Q<Button>("workbench-analysis-duplicates"));
                Submit(view.Root.Q<Button>("workbench-analysis-packages"));
                Assert.That(groups.Index, Is.EqualTo(2));
            }
            finally
            {
                view.Root.RemoveFromHierarchy();
                delivery.style.display = DisplayStyle.Flex;
            }
        }

        [UnityTest]
        public IEnumerator ExtractionDefaultsToWritableGroupAndSupportsKeyboardBatchSelection()
        {
            var analysis = CreateExtractionFixture(_settings, _root, () =>
            {
                _settings.CreateGroup("A_Block", false, false, false, null, typeof(BundledAssetGroupSchema));
                var placeholderGroup = _settings.CreateGroup("请选择目标分组", false, false, false, null, typeof(BundledAssetGroupSchema));
                _settings.CreateGroup($"请选择目标分组  [{placeholderGroup.Guid}]", false, false, false, null,
                    typeof(BundledAssetGroupSchema));
                for (int i = 0; i < 7; i++)
                {
                    _settings.CreateGroup($"Shared_{i}", false, false, false, null, typeof(BundledAssetGroupSchema));
                }
            });
            yield return OpenDelivery();
            var page = _window.rootVisualElement.Q("workbench-page");
            var delivery = page[0];
            var file = AssetDatabase.GetAssetPath(_settings.FindGroup("A_Block"));
            var attributes = File.GetAttributes(file);
            using var view = new ResourceWorkbenchAnalysisView(_settings, () => { }, () => { });
            delivery.style.display = DisplayStyle.None;
            page.Add(view.Root);
            try
            {
                File.SetAttributes(file, attributes | FileAttributes.ReadOnly);
                var root = view.Root;
                view.Show(analysis);
                Submit(root.Q<Button>("workbench-analysis-duplicates"));
                Submit(root.Q<Button>("workbench-analysis-all"));
                Submit(root.Q<Button>("workbench-analysis-extract"));
                yield return WaitFor(() => root.Q("workbench-extraction")?.layout.height > 0);
                var target = root.Q<YLEditorMenu.SelectField<string>>("workbench-extraction-target");
                var list = root.Q<ListView>("workbench-extraction-items");
                var dialog = root.Q("workbench-extraction");
                bool writableDefault = target.value != "A_Block" && target.Index > 0;
                bool uniqueOptions = target.Choices.Distinct().Count() == target.Choices.Count;
                bool reachable = ResourceWorkbenchFocus.ModalFocusTargets(dialog).Contains(list);
                Assert.That((writableDefault, uniqueOptions, reachable), Is.EqualTo((true, true, true)),
                    "Expected a writable default, distinct group choices and a focusable extraction list.");
                var first = root.Q<TextField>("workbench-extraction-address");
                var original = first.value;
                list.SetSelection(1);
                Assert.That(first.value, Is.Not.EqualTo(original));
                first.value = "shared/second";
                list.SetSelection(0);
                Assert.That(first.value, Is.EqualTo(original));
                list.SetSelection(1);
                Assert.That(first.value, Is.EqualTo("shared/second"));
                Submit(root.Q<Button>("workbench-extraction-cancel"));
                Assert.That(_settings.FindGroup("A_Block").entries, Is.Empty);
                var back = root.Q<Button>("workbench-analysis-back");
                Assert.That(back.text, Is.EqualTo("返回构建与交付"));
                Assert.That(back.Q<YLEditorIcon>(className: "yl-icon-arrow-left"), Is.Not.Null);
                var extract = root.Q<Button>("workbench-analysis-extract");
                yield return WaitFor(() => root.focusController.focusedElement == extract);
                Submit(extract);
                target = root.Q<YLEditorMenu.SelectField<string>>("workbench-extraction-target");
                var collision = $"请选择目标分组  [{_settings.FindGroup("请选择目标分组").Guid}]";
                yield return ResourceWorkbenchAtlasTests.ChooseGroupFromMenu(target, collision);
                var apply = root.Q<Button>("workbench-extraction-apply");
                yield return WaitFor(() => apply.enabledInHierarchy && apply.layout.width > 0);
                apply.Focus();
                Submit(apply);
                var rows = root.Q<MultiColumnListView>("workbench-analysis-repeated");
                yield return WaitFor(() => ResourceWorkbenchFocus.IsInside(rows, root.focusController.focusedElement as VisualElement));
                Assert.That(extract.enabledInHierarchy, Is.False);
                Assert.That(analysis.Duplicates.All(item => _settings.FindAssetEntry(item.Guid) != null), Is.True);
                Assert.That(_settings.FindGroup(collision).entries, Has.Count.EqualTo(2));
                Assert.That(_settings.FindGroup("请选择目标分组").entries, Is.Empty);
                var notice = root.Q<Label>("workbench-analysis-status");
                Assert.That(notice.text, Does.Contain("保存").And.Contain("重新构建").And.Contain("提取前"));
                Assert.That(root.Query<Label>().ToList().Count(label => label.text == notice.text), Is.EqualTo(1));
                Assert.That(root.Q<Button>("workbench-analysis-back").text, Does.Contain("返回并检查配置"));
            }
            finally
            {
                File.SetAttributes(file, attributes);
                view.Root.RemoveFromHierarchy();
                delivery.style.display = DisplayStyle.Flex;
            }
        }

        [UnityTest]
        public IEnumerator ExtractionSelectionIsLimitedToEligibleFilteredAssetsAndShowsHiddenChecks()
        {
            var analysis = CreateExtractionFixture(_settings, _root);
            yield return OpenDelivery();
            _window.position = new Rect(40, 40, 1180, 720);
            var root = _window.rootVisualElement;
            var view = new ResourceWorkbenchAnalysisView(_settings, () => { }, () => { });
            var page = root.Q("workbench-page");
            var delivery = page[0];
            delivery.style.display = DisplayStyle.None;
            page.Add(view.Root);
            try
            {
                view.Show(analysis);
                Submit(root.Q<Button>("workbench-analysis-duplicates"));
                var rows = root.Q<MultiColumnListView>("workbench-analysis-repeated");
                yield return WaitFor(() => rows.itemsSource?.Count == 2 && rows.layout.height > 0);
                var extract = root.Q<Button>("workbench-analysis-extract");
                var selected = root.Q<Label>("workbench-analysis-selection");
                var search = (INotifyValueChanged<string>)root.Q("workbench-analysis-search");
                rows.SetSelection(1);
                Assert.That(extract.enabledInHierarchy, Is.False, "Highlighting a row must not check it.");
                Assert.That(root.Q("workbench-analysis-eligibility").style.display.value, Is.EqualTo(DisplayStyle.None));
                search.value = "Icon";
                // 搜索正在防抖时也按当前文字全选，不能趁视图尚未刷新多勾上一批结果。
                Submit(root.Q<Button>("workbench-analysis-all"));
                yield return WaitFor(() => rows.itemsSource.Count == 1);
                Assert.That(selected.text, Does.Contain("已选 1 项"));
                search.value = "no matching asset";
                yield return WaitFor(() => rows.itemsSource.Count == 0);
                Assert.That(root.Q("workbench-analysis-detail").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(selected.text, Does.Contain("筛选外 1"));
                Assert.That(extract.enabledInHierarchy, Is.True);
                search.value = "Background";
                yield return WaitFor(() => rows.itemsSource.Count == 1 && selected.text.Contains("筛选外 1"));
                Assert.That(root.Q("workbench-analysis-detail").style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Submit(root.Q<Button>("workbench-analysis-all"));
                Assert.That(selected.text, Does.Contain("已选 2 项").And.Contain("筛选外 1"));
                search.value = "";
                yield return WaitFor(() => rows.itemsSource.Count == 2 && !selected.text.Contains("筛选外"));
                search.value = "Icon";
                Submit(extract);
                var heading = root.Q("workbench-extraction").Q(className: "yl-entry-edit-title");
                Assert.That(heading.Q<Label>(className: "yl-muted").text, Does.Contain("筛选外 1 项"),
                    "输入新筛选后立即提取，弹窗必须按最新文字核对范围。");
                var items = root.Q<ListView>("workbench-extraction-items");
                Assert.That(items.itemsSource.Cast<ResourceBuildAnalysis.Duplicate>().Select(item => item.Path),
                    Is.EquivalentTo(analysis.Duplicates.Select(item => item.Path)));
                var address = root.Q<TextField>("workbench-extraction-address");
                address.value = "shared/revised";
                Submit(root.Q<Button>("workbench-extraction-create"));
                Assert.That(root.Q("workbench-extraction"), Is.Null);
                Submit(root.Q<Button>("workbench-group-lifecycle-cancel"));
                Assert.That(address.value, Is.EqualTo("shared/revised"));
                Assert.That(root.Q("workbench-group-lifecycle"), Is.Null);
                Submit(root.Q<Button>("workbench-extraction-cancel"));
                Assert.That(selected.text, Does.Contain("已选 2 项"));
                Submit(root.Q<Button>("workbench-analysis-none"));
                Assert.That(extract.enabledInHierarchy, Is.False);
                Assert.That(_settings.DefaultGroup.entries, Is.Empty);
            }
            finally
            {
                view.Dispose();
                view.Root.RemoveFromHierarchy();
                delivery.style.display = DisplayStyle.Flex;
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ASharedObjectCannotExpandIntoAnEntireMultiAssetFile(bool duplicateChild)
        {
            var analysis = CreateExtractionFixture(_settings, _root, () =>
            {
                var path = _root + "/Textures/Background.asset";
                var main = AssetDatabase.LoadMainAssetAtPath(path);
                var child = new Texture2D(2, 2);
                AssetDatabase.AddObjectToAsset(child, main);
                AssetDatabase.SaveAssetIfDirty(main);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            });
            var path = _root + "/Textures/Background.asset";
            var entries = AssetDatabase.LoadAllAssetsAtPath(path);
            Assert.That(entries, Has.Length.EqualTo(2));
            if (duplicateChild)
            {
                var part = entries.Single(AssetDatabase.IsSubAsset);
                Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(part, out string guid, out long id), Is.True);
                var duplicate = analysis.Layout.DuplicatedAssets.Single(item => item.AssetGuid == guid);
                duplicate.DuplicatedObjects.Single().LocalIdentifierInFile = id;
                analysis = new ResourceBuildAnalysis(analysis.Layout, analysis.ReportPath, analysis.Digest, _settings,
                    new Dictionary<BuildLayout.Bundle, string>());
            }
            var excluded = analysis.Duplicates.Single(item => item.Path == path);
            Assert.That(analysis.ExtractionIssue(excluded), Is.Not.Empty);
            Assert.Throws<InvalidOperationException>(() => analysis.PrepareExtraction(_settings, new[] { excluded }));
            var eligible = analysis.Duplicates.Single(item => item != excluded);
            Assert.That(analysis.ExtractionIssue(eligible), Is.Null);
        }

        [Test]
        public void ExtractionRequiresAReviewedBatchAndRollsBackRejectedNotification()
        {
            var analysis = CreateExtractionFixture(_settings, _root);
            var target = _settings.DefaultGroup;
            var items = analysis.Duplicates;
            Assert.That(items.Count, Is.EqualTo(2));
            Assert.That(items.Select(analysis.ExtractionIssue), Is.All.Null);
            Assert.Throws<InvalidOperationException>(() =>
                analysis.PrepareExtraction(_settings, Array.Empty<ResourceBuildAnalysis.Duplicate>()));
            var draft = analysis.PrepareExtraction(_settings, items.Append(items[0]));
            var conflict = items.ToDictionary(item => item.Guid, _ => "duplicate-key");
            Assert.That(draft.Review(target, conflict).Errors, Is.Not.Empty);
            Assert.Throws<InvalidOperationException>(() => draft.Apply());
            Assert.That(target.entries, Is.Empty);

            var preview = draft.Review(target);
            Assert.That(preview.Errors, Is.Empty);
            Assert.That(preview.Rows.Count, Is.EqualTo(2));
            var fault = new InvalidOperationException("Reject the extraction notification.");
            AddressableAssetSettings.OnModificationGlobal += Reject;
            try
            {
                Assert.That(Assert.Throws<InvalidOperationException>(() => draft.Apply()), Is.SameAs(fault));
            }
            finally
            {
                AddressableAssetSettings.OnModificationGlobal -= Reject;
            }
            Assert.That(target.entries, Is.Empty);
            Assert.That(items.All(item => _settings.FindAssetEntry(item.Guid) == null), Is.True);
            Assert.That(EditorUtility.IsDirty(target), Is.False);

            void Reject(AddressableAssetSettings sender, AddressableAssetSettings.ModificationEvent kind, object data)
            {
                if (sender == _settings && kind == AddressableAssetSettings.ModificationEvent.BatchModification)
                {
                    Assert.That(items.All(item => target.GetAssetEntry(item.Guid) != null), Is.True);
                    throw fault;
                }
            }
        }

        private ResourceBuildAnalysis CreateRemoteExtractionFixture()
        {
            _settings.profileSettings.SetValue(_settings.activeProfileId, AddressableAssetSettings.kRemoteLoadPath,
                "https://assets.invalid/[BuildTarget]");
            var remote = _settings.DefaultGroup;
            var schema = remote.GetSchema<BundledAssetGroupSchema>();
            Assert.That(schema.BuildPath.SetVariableByName(_settings, AddressableAssetSettings.kRemoteBuildPath), Is.True);
            Assert.That(schema.LoadPath.SetVariableByName(_settings, AddressableAssetSettings.kRemoteLoadPath), Is.True);
            return CreateExtractionFixture(_settings, _root);
        }

        [UnityTest]
        public IEnumerator ExtractionShowsNetworkRiskOnlyForAValidPreviewAndNeverKeepsOldApproval()
        {
            var analysis = CreateRemoteExtractionFixture();
            var remote = _settings.DefaultGroup;
            yield return OpenDelivery();
            var previousBounds = _window.position;
            _window.position = new Rect(40, 40, 540, 360);
            var page = _window.rootVisualElement.Q("workbench-page");
            var delivery = page[0];
            delivery.style.display = DisplayStyle.None;
            using var view = new ResourceWorkbenchAnalysisView(_settings, () => { }, () => { });
            var root = view.Root;
            page.Add(root);
            try
            {
                view.Show(analysis);
                Submit(root.Q<Button>("workbench-analysis-duplicates"));
                Submit(root.Q<Button>("workbench-analysis-all"));
                Submit(root.Q<Button>("workbench-analysis-extract"));
                var dialog = root.Q("workbench-extraction");
                dialog.Q<YLEditorMenu.SelectField<string>>("workbench-extraction-target").value = remote.Name;
                var apply = dialog.Q<Button>("workbench-extraction-apply");
                var risk = dialog.Q<Toggle>("workbench-extraction-risk");
                var warning = dialog.Q<Label>("workbench-extraction-warning");
                var feedback = dialog.Q<Label>("workbench-extraction-feedback");
                Assert.That(feedback.text, Does.Contain("新增 2").And.Contain("保留").And.Contain("引用"));
                Assert.That(warning.text, Does.Contain("UI_Panels"));
                Assert.That(risk.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(apply.enabledInHierarchy, Is.False);
                risk.value = true;
                Assert.That(apply.enabledInHierarchy, Is.True);
                var address = dialog.Q<TextField>("workbench-extraction-address");
                var items = dialog.Q<ListView>("workbench-extraction-items");
                address.value = ((ResourceBuildAnalysis.Duplicate)items.itemsSource[1]).Path;
                Assert.That(apply.enabledInHierarchy, Is.False);
                Assert.That(risk.value, Is.False);
                yield return WaitFor(() => feedback.ClassListContains("yl-error"));
                Assert.That(feedback.text, Is.Not.Empty);
                Assert.That(warning.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(risk.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(dialog.Query<Label>().ToList().Any(label => label.text.Contains("提取后请")), Is.False);
                address.value = "shared/reviewed";
                yield return WaitFor(() => risk.style.display.value == DisplayStyle.Flex);
                Assert.That(apply.enabledInHierarchy, Is.False);
                var scroll = dialog.Q<ScrollView>(className: "yl-entry-edit-scroll");
                var review = dialog.Q<Button>("workbench-extraction-review-risk");
                risk.value = true;
                address.value = "LoginPanel";
                items.SetSelection(1);
                address.value = "ShopPanel";
                Assert.That(risk.value, Is.False);
                Assert.That(apply.enabledInHierarchy, Is.False);
                yield return WaitFor(() => dialog.Q<Button>("workbench-extraction-problems")?.text?.Contains("2") == true &&
                    feedback.ClassListContains("yl-error"), () => feedback.text);
                var problems = dialog.Q<Button>("workbench-extraction-problems");
                Assert.That(problems.text, Does.Contain("冲突").Or.Contain("问题"));
                Assert.That(scroll.Contains(problems), Is.False);
                int previous = -1;
                for (int i = 0; i < 2; i++)
                {
                    yield return WaitFor(() => problems.enabledInHierarchy && problems.layout.height > 0);
                    Assert.That(dialog.worldBound.Contains(problems.worldBound.center), Is.True);
                    Submit(problems);
                    yield return WaitFor(() => items.selectedIndex != previous &&
                        ResourceWorkbenchFocus.IsInside(address, root.focusController.focusedElement as VisualElement) &&
                        scroll.contentViewport.worldBound.Contains(address.worldBound.center));
                    previous = items.selectedIndex;
                    Assert.That(previous, Is.InRange(0, 1));
                    var problemBounds = items.GetRootElementForIndex(previous).worldBound;
                    var inner = items.Q<ScrollView>().contentViewport.worldBound;
                    var outer = scroll.contentViewport.worldBound;
                    Assert.That(problemBounds.yMin, Is.GreaterThanOrEqualTo(Mathf.Max(inner.yMin, outer.yMin) - 1));
                    Assert.That(problemBounds.yMax, Is.LessThanOrEqualTo(Mathf.Min(inner.yMax, outer.yMax) + 1));
                    Assert.That(address.value, Is.EqualTo(previous == 0 ? "LoginPanel" : "ShopPanel"));
                    Assert.That(problems.text, Does.Contain("2"));
                    Assert.That(items.Query(className: "yl-preview-conflict").ToList(), Has.Count.EqualTo(2));
                    Assert.That(items.GetRootElementForIndex(0).Query<Label>().ToList().Last().text, Does.EndWith("LoginPanel"));
                    Assert.That(items.GetRootElementForIndex(1).Query<Label>().ToList().Last().text, Does.EndWith("ShopPanel"));
                    Assert.That(apply.enabledInHierarchy || risk.value, Is.False);
                }

                address.value = "shared/one";
                yield return WaitFor(() => problems.enabledInHierarchy && problems.text.Contains("1") && !problems.text.Contains("2"));
                Submit(problems);
                yield return WaitFor(() => items.selectedIndex == 1 - previous);
                Assert.That(apply.enabledInHierarchy, Is.False);
                address.value = "shared/two";
                yield return WaitFor(() => risk.resolvedStyle.display == DisplayStyle.Flex);
                Assert.That(risk.value, Is.False);
                Assert.That(apply.enabledInHierarchy, Is.False);
                Assert.That(problems.panel == null || problems.resolvedStyle.display == DisplayStyle.None, Is.True);
                Assert.That(analysis.Duplicates.All(item => _settings.FindAssetEntry(item.Guid) == null), Is.True);

                int invalid = items.selectedIndex;
                risk.value = true;
                address.value = "";
                items.SetSelection(1 - invalid);
                Assert.That(risk.value || apply.enabledInHierarchy, Is.False);
                yield return WaitFor(() => problems.text.Contains("1") &&
                    items.GetRootElementForIndex(invalid)?.Q(className: "yl-preview-conflict") != null, () => feedback.text);
                var problemRow = items.GetRootElementForIndex(invalid);
                Assert.That(problemRow.Query<Label>().ToList().Any(label => label.text == "地址无效"), Is.True);
                Submit(problems);
                yield return WaitFor(() => items.selectedIndex == invalid &&
                    ResourceWorkbenchFocus.IsInside(address, root.focusController.focusedElement as VisualElement));
                Assert.That(address.value, Is.Empty);
                address.value = "shared/two";
                yield return WaitFor(() => risk.resolvedStyle.display == DisplayStyle.Flex);
                Assert.That(risk.value || apply.enabledInHierarchy, Is.False);
                Assert.That(problemRow.Q(className: "yl-preview-conflict"), Is.Null);
                yield return WaitFor(() => scroll.verticalScroller.highValue > warning.layout.y);
                scroll.scrollOffset = new Vector2(0, scroll.verticalScroller.highValue);
                yield return WaitFor(() => review.resolvedStyle.display == DisplayStyle.Flex &&
                    warning.worldBound.yMin < scroll.contentViewport.worldBound.yMin);
                Submit(review);
                yield return WaitFor(() => review.resolvedStyle.display == DisplayStyle.None &&
                    risk.worldBound.yMax <= scroll.contentViewport.worldBound.yMax);
                Assert.That(warning.worldBound.yMin, Is.GreaterThanOrEqualTo(scroll.contentViewport.worldBound.yMin - 1));
                Assert.That(risk.value, Is.False);
                Assert.That(apply.enabledInHierarchy, Is.False);
                Assert.That(remote.entries, Is.Empty);
                Submit(dialog.Q<Button>("workbench-extraction-cancel"));
            }
            finally
            {
                _window.position = previousBounds;
                root.RemoveFromHierarchy();
                delivery.style.display = DisplayStyle.Flex;
            }
        }

        [Test]
        public void OnlyConfirmedNetworkRiskAllowsMovingSharedDataOutOfLocalBundles()
        {
            var analysis = CreateRemoteExtractionFixture();
            var remote = _settings.DefaultGroup;
            var selected = analysis.Duplicates.First();
            var draft = analysis.PrepareExtraction(_settings, new[] { selected });
            Assert.That(draft.Review(remote).Errors, Is.Empty);
            Assert.That(draft.RemoteWarning, Does.Contain("UI_Panels"));
            Assert.Throws<InvalidOperationException>(() => draft.Apply());
            Assert.That(remote.entries, Is.Empty);

            Assert.That(draft.Review(remote).Errors, Is.Empty);
            Assert.That(draft.Apply(allowRemote: true), Is.EqualTo(1));
            Assert.That(remote.entries.Single().guid, Is.EqualTo(selected.Guid));
            Assert.That(remote.GetAssetEntry(selected.Guid).address, Is.EqualTo(selected.Path));
            Assert.Throws<InvalidOperationException>(() => draft.Apply(allowRemote: true));
            Assert.That(analysis.Duplicates.Count, Is.EqualTo(2), "A successful edit cannot rewrite the report.");
            Assert.That(analysis.ExtractionIssue(selected), Is.Not.Empty);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RemovingShopReferenceInvalidatesTheOriginalReportEvenWhenIdentitiesStayTheSame(bool afterPreview)
        {
            var analysis = CreateExtractionFixture(_settings, _root);
            var target = _settings.DefaultGroup;
            var shop = _root + "/ShopPanel.prefab";
            var shopGuid = AssetDatabase.AssetPathToGUID(shop);
            var background = analysis.Duplicates.Single(item =>
                item.Path.EndsWith("/Background.asset", StringComparison.Ordinal));
            var original = _settings.currentHash;
            var settingsBytes = File.ReadAllBytes(AssetDatabase.GetAssetPath(_settings));
            ResourceBuildAnalysis.Extraction draft = null;
            if (afterPreview)
            {
                draft = analysis.PrepareExtraction(_settings, analysis.Duplicates);
                Assert.That(draft.Review(target).Errors, Is.Empty);
            }

            using (var contents = new PrefabUtility.EditPrefabContentsScope(shop))
            {
                contents.prefabContentsRoot.GetComponent<UnityEngine.UI.RawImage>().texture = null;
            }
            AssetDatabase.ImportAsset(shop, ImportAssetOptions.ForceSynchronousImport);
            Assert.That(AssetDatabase.GetDependencies(shop), Does.Not.Contain(background.Path));
            Assert.That(AssetDatabase.AssetPathToGUID(shop), Is.EqualTo(shopGuid));
            Assert.That(AssetDatabase.GUIDToAssetPath(background.Guid), Is.EqualTo(background.Path));
            Assert.That(File.ReadAllBytes(AssetDatabase.GetAssetPath(_settings)), Is.EqualTo(settingsBytes));
            Assert.That(_settings.currentHash, Is.EqualTo(original));

            if (afterPreview)
            {
                Assert.Throws<InvalidOperationException>(() => draft.Apply());
                Assert.Throws<InvalidOperationException>(() => draft.Apply());
            }
            Assert.Throws<InvalidOperationException>(() => analysis.PrepareExtraction(_settings, analysis.Duplicates));
            Assert.That(target.entries, Is.Empty);
            Assert.That(analysis.ExtractionIssue(background), Is.Not.Empty);
        }

        [Test]
        public void ExplicitAndInheritedEntriesRetainOwnershipWhenAReportStillMarksThemAsDuplicated()
        {
            var target = _settings.DefaultGroup;
            var analysis = CreateExtractionFixture(_settings, _root, () =>
            {
                var explicitId = AssetDatabase.AssetPathToGUID(_root + "/Textures/Background.asset");
                var folderId = AssetDatabase.AssetPathToGUID(_root + "/Textures");
                _settings.CreateOrMoveEntry(explicitId, target).SetAddress("existing");
                _settings.CreateOrMoveEntry(folderId, target).SetAddress("inherited");
            });
            foreach (var item in analysis.Duplicates)
            {
                Assert.That(analysis.ExtractionIssue(item), Does.Contain("登记").Or.Contain("文件夹"));
            }
            Assert.Throws<InvalidOperationException>(() => analysis.PrepareExtraction(_settings, analysis.Duplicates));
            Assert.That(target.entries.Select(entry => entry.address), Is.EquivalentTo(new[] { "existing", "inherited" }));
        }

        [UnityTest]
        public IEnumerator IneligibleRowExplainsItsOwnRestrictionWhileOtherRowsRemainActionable()
        {
            var analysis = CreateExtractionFixture(_settings, _root, () =>
            {
                var id = AssetDatabase.AssetPathToGUID(_root + "/Textures/Background.asset");
                _settings.CreateOrMoveEntry(id, _settings.DefaultGroup).SetAddress("existing");
            });
            yield return OpenDelivery();
            var page = _window.rootVisualElement.Q("workbench-page");
            var delivery = page[0];
            delivery.style.display = DisplayStyle.None;
            using var view = new ResourceWorkbenchAnalysisView(_settings, () => { }, () => { });
            page.Add(view.Root);
            try
            {
                view.Show(analysis);
                Submit(view.Root.Q<Button>("workbench-analysis-duplicates"));
                var rows = view.Root.Q<MultiColumnListView>("workbench-analysis-repeated");
                var items = rows.itemsSource.Cast<ResourceBuildAnalysis.Duplicate>().ToList();
                int blocked = items.FindIndex(item => item.Path.EndsWith("/Background.asset", StringComparison.Ordinal));
                Assert.That(blocked, Is.GreaterThanOrEqualTo(0));
                rows.SetSelection(blocked);
                var reason = view.Root.Q<Label>("workbench-analysis-eligibility");
                Assert.That(reason.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(reason.text, Does.Contain("登记"));
                Assert.That(view.Root.Q<Label>("workbench-analysis-selection").text, Does.Contain("当前可提取 1 项"));
                Submit(view.Root.Q<Button>("workbench-analysis-all"));
                Assert.That(view.Root.Q<Label>("workbench-analysis-selection").text, Does.Contain("已选 1 项"));
                Assert.That(view.Root.Q<Button>("workbench-analysis-extract").enabledInHierarchy, Is.True);
            }
            finally
            {
                view.Root.RemoveFromHierarchy();
                delivery.style.display = DisplayStyle.Flex;
            }
        }

        [Test]
        public void UnsupportedExcludedOrReadOnlyDestinationsNeverReceiveSharedEntries()
        {
            var special = _settings.CreateGroup("Special", false, false, false, null);
            var readOnly = _settings.CreateGroup("ReadOnly", false, true, false, null, typeof(BundledAssetGroupSchema));
            var excluded = _settings.CreateGroup("Excluded", false, false, false, null, typeof(BundledAssetGroupSchema));
#if YL_ADDRESSABLES_5
            excluded.IncludeInBuild = false;
#else
            excluded.GetSchema<BundledAssetGroupSchema>().IncludeInBuild = false;
#endif
            var analysis = CreateExtractionFixture(_settings, _root);
            var draft = analysis.PrepareExtraction(_settings, analysis.Duplicates);
            foreach (var target in new[] { special, readOnly, excluded })
            {
                Assert.That(draft.Review(_settings.DefaultGroup).Errors, Is.Empty);
                Assert.Throws<InvalidOperationException>(() => draft.Review(target), target.Name);
                Assert.Throws<InvalidOperationException>(() => draft.Apply(), target.Name);
                Assert.That(target.entries, Is.Empty);
            }
            Assert.That(_settings.DefaultGroup.entries, Is.Empty);
        }

        [Test]
        public void ReplacingTheReportAfterExtractionPreviewBlocksAllSelectedItems()
        {
            var analysis = CreateExtractionFixture(_settings, _root);
            var draft = analysis.PrepareExtraction(_settings, analysis.Duplicates);
            Assert.That(draft.Review(_settings.DefaultGroup).Errors, Is.Empty);
            File.WriteAllText(analysis.ReportPath, "{}");
            Assert.Throws<InvalidOperationException>(() => draft.Apply());
            var stale = Assert.Throws<InvalidOperationException>(() => draft.Review(_settings.DefaultGroup));
            Assert.That(stale.Message, Does.Contain("重新构建"));
            Assert.That(_settings.DefaultGroup.entries, Is.Empty);
        }

        // 仅模拟布局中的重复关系。源文件、对象标识、Prefab 引用和分组均来自本轮隔离宿主。
        internal static ResourceBuildAnalysis CreateExtractionFixture(AddressableAssetSettings settings, string root,
            Action beforeCapture = null)
        {
            var panels = settings.CreateGroup("UI_Panels", false, false, false, null, typeof(BundledAssetGroupSchema));
            var schema = panels.GetSchema<BundledAssetGroupSchema>();
            schema.BundleMode = BundledAssetGroupSchema.BundlePackingMode.PackSeparately;
            var (layout, backgroundReport, files) = DuplicateFixture(0, 1);
            var group = layout.Groups[0];
            group.Name = panels.Name;
            group.Guid = panels.Guid;
            group.PackingMode = schema.BundleMode.ToString();
            files[1].Bundle.Group = group;
            group.Bundles.Add(files[1].Bundle);
            layout.Groups.RemoveAt(1);
            var iconReport = new BuildLayout.AssetDuplicationData();
            layout.DuplicatedAssets.Add(iconReport);
            Assert.That(AssetDatabase.CreateFolder(root, "Textures"), Is.Not.Empty);
            var background = AddTexture("Background", backgroundReport);
            var icon = AddTexture("Icon", iconReport);
            AddPanel("LoginPanel", files[0]);
            AddPanel("ShopPanel", files[1]);
            beforeCapture?.Invoke();
            foreach (var assetGroup in settings.groups.Where(candidate => candidate))
            {
                foreach (var rule in assetGroup.Schemas.Where(rule => rule))
                {
                    AssetDatabase.SaveAssetIfDirty(rule);
                }
                AssetDatabase.SaveAssetIfDirty(assetGroup);
            }
            AssetDatabase.SaveAssetIfDirty(settings);

            // SDK 保存时会重排分组。模拟构建前让官方按已保存的顺序重新计算缓存。
            settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, null, false, false);
            layout.BuildTarget = EditorUserBuildSettings.activeBuildTarget;
            layout.UnityVersion = Application.unityVersion;
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(BuildLayout).Assembly);
            layout.PackageVersion = $"{package.name}: {package.version}";
            layout.BuildScript = settings.ActivePlayerDataBuilder.Name;
            layout.AddressablesEditorSettings = new BuildLayout.AddressablesEditorData
            {
                SettingsHash = settings.currentHash.ToString(),
                ActiveProfile = new BuildLayout.Profile
                {
                    Id = settings.activeProfileId,
                    Name = settings.profileSettings.GetProfileName(settings.activeProfileId)
                }
            };
            var reportPath = Path.GetFullPath(root + "/SyntheticLayout.json");
            layout.WriteToFile(reportPath, prettyPrint: false);
            return new ResourceBuildAnalysis(layout, reportPath, ResourceDeliveryChecks.ReadArchiveHash(reportPath), settings,
                new Dictionary<BuildLayout.Bundle, string>());

            Texture2D AddTexture(string name, BuildLayout.AssetDuplicationData record)
            {
                var texture = new Texture2D(4, 4);
                var path = $"{root}/Textures/{name}.asset";
                AssetDatabase.CreateAsset(texture, path);
                Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(texture, out string guid, out long id), Is.True);
                record.AssetGuid = guid;
                DeclareDuplicate(record, id, files);
                return texture;
            }

            void AddPanel(string name, BuildLayout.File file)
            {
                string prefabPath = $"{root}/{name}.prefab";
                var panel = new GameObject(name, typeof(RectTransform), typeof(UnityEngine.UI.RawImage));
                try
                {
                    panel.GetComponent<UnityEngine.UI.RawImage>().texture = background;
                    var child = new GameObject("Icon", typeof(RectTransform), typeof(UnityEngine.UI.RawImage));
                    child.transform.SetParent(panel.transform, false);
                    child.GetComponent<UnityEngine.UI.RawImage>().texture = icon;
                    Assert.That(PrefabUtility.SaveAsPrefabAsset(panel, prefabPath), Is.Not.Null);
                }
                finally
                {
                    Object.DestroyImmediate(panel);
                }
                var source = file.Assets.Single();
                source.AssetPath = prefabPath;
                source.Guid = AssetDatabase.AssetPathToGUID(prefabPath);
                source.GroupGuid = panels.Guid;
                settings.CreateOrMoveEntry(source.Guid, panels).SetAddress(name);
                file.Bundle.Name = name + ".bundle";
                file.Bundle.LoadPath = "{UnityEngine.AddressableAssets.Addressables.RuntimePath}/" + file.Bundle.Name;
                file.OtherAssets.Clear();
                var dependencies = AssetDatabase.GetDependencies(prefabPath);
                foreach (var texture in new[] { background, icon })
                {
                    var path = AssetDatabase.GetAssetPath(texture);
                    Assert.That(dependencies, Does.Contain(path));
                    file.OtherAssets.Add(new BuildLayout.DataFromOtherAsset
                    {
                        File = file,
                        AssetGuid = AssetDatabase.AssetPathToGUID(path),
                        AssetPath = path,
                        MainAssetType = UnityEditor.AddressableAssets.Build.Layout.AssetType.Texture2D,
                        ObjectCount = 1,
                        SerializedSize = 64,
                        ReferencingAssets = { source }
                    });
                }
            }
        }

        [Test]
        public void MatchingFileNamesUseOnlyTheNecessaryParentsAcrossTheWholeReport()
        {
            var (layout, first, files) = DuplicateFixture(0, 1);
            var other = new BuildLayout.AssetDuplicationData { AssetGuid = Guid.NewGuid().ToString("N") };
            layout.DuplicatedAssets.Add(other);
            DeclareDuplicate(first, 2800000, files);
            DeclareDuplicate(other, 2800000, files);
            var directories = new[] { "Login", "Shop" };
            for (int i = 0; i < files.Length; i++)
            {
                var file = files[i];
                file.Assets[0].AssetPath = $"Assets/UI/{directories[i]}/Panel.prefab";
                file.OtherAssets[0].AssetPath = "Assets/UI/Login/Icons/Background.png";
                file.OtherAssets.Add(new BuildLayout.DataFromOtherAsset
                {
                    File = file,
                    AssetGuid = other.AssetGuid,
                    AssetPath = "Assets/UI/Shop/Icons/Background.png",
                    ObjectCount = 1,
                    ReferencingAssets = { file.Assets[0] }
                });
            }

            var analysis = new ResourceBuildAnalysis(layout, "", "");
            Assert.That(analysis.Bundles.Select(bundle => bundle.Caption),
                Is.EquivalentTo(new[] { "Login/Panel.prefab", "Shop/Panel.prefab" }));
            Assert.That(analysis.Duplicates.Select(item => analysis.AssetName(item.Path)),
                Is.EquivalentTo(new[] { "Login/Icons/Background.png", "Shop/Icons/Background.png" }));
            Assert.That(analysis.AssetName("Assets/Other/Ordinary.prefab"), Is.EqualTo("Ordinary.prefab"));
            Assert.That(analysis.Duplicates.All(item => item.Bundles.Count == 2), Is.True);
        }

        [Test]
        public void BundleIndexUsesPhysicalReferencesAndSeparatesUnknownSizes()
        {
            const ulong MiB = 1024 * 1024;
            var first = new BuildLayout.Group { Guid = "1", Name = "UI" };
            var second = new BuildLayout.Group { Guid = "2", Name = "Other" };
            var login = new BuildLayout.Bundle
            {
                Group = first,
                Name = "same.bundle",
                FileSize = 8 * MiB,
                LoadPath = "{UnityEngine.AddressableAssets.Addressables.RuntimePath}/same.bundle"
            };
            var shop = new BuildLayout.Bundle
            {
                Group = second,
                Name = "same.bundle",
                FileSize = 12 * MiB,
                LoadPath = "https://assets.invalid/same.bundle?version=2#test"
            };
            var shared = new BuildLayout.Bundle { Name = "common.bundle" };
            var layout = new BuildLayout();
            first.Bundles.Add(login);
            second.Bundles.Add(shop);
            layout.Groups.Add(first);
            layout.Groups.Add(second);
            layout.BuiltInBundles.Add(shared);
            login.Dependencies = new() { shop, shop };
            shop.Dependencies = new() { shared };
            shared.Dependencies = new() { login };
            var analysis = new ResourceBuildAnalysis(layout, "", "");
            Assert.That(analysis.IsLinked, Is.False);
            Assert.That(analysis.Bundles.Count, Is.EqualTo(3));
            var panel = analysis.Bundles.Single(bundle => bundle.Data == login);
            var store = analysis.Bundles.Single(bundle => bundle.Data == shop);
            var common = analysis.Bundles.Single(bundle => bundle.Data == shared);
            Assert.That(panel.Caption, Is.EqualTo("UI · same"));
            Assert.That(store.Caption, Is.EqualTo("Other · same"));
            Assert.That(common.Caption, Is.EqualTo("common"));
            Assert.That(panel.Dependencies, Is.EqualTo(new[] { store }));
            Assert.That(panel.Dependents, Is.EqualTo(new[] { common }));
            Assert.That(store.Dependents, Is.EqualTo(new[] { panel }));
            Assert.That(store.Location, Is.EqualTo("远端"));
            Assert.That(store.LoadPath, Is.EqualTo("https://assets.invalid/same.bundle"));
            Assert.That(panel.Location, Is.EqualTo("本地"));
            Assert.That(common.Location, Is.EqualTo("未知"));
            Assert.That(common.Size, Is.Null);
            Assert.That(ResourceBuildAnalysis.Total(analysis.Bundles.Select(bundle => bundle.Size)),
                Is.EqualTo("已知 20 MiB · 1 个包大小未知"));
            Assert.That(ResourceBuildAnalysis.Total(new ulong?[] { null, null }), Is.EqualTo("2 个包大小未知"));
            var empty = _root + "/verified.bundle";
            File.WriteAllBytes(empty, Array.Empty<byte>());
            Assert.That(new ResourceBuildAnalysis.Bundle(shared, empty).Size, Is.EqualTo(0UL));
            Assert.That(ResourceBuildAnalysis.SizeText(0UL), Is.EqualTo("0 B"));
            Assert.That(ResourceBuildAnalysis.SizeText(null), Is.EqualTo("未知"));
            File.WriteAllBytes(empty, new byte[] { 1 });
            Assert.That(new ResourceBuildAnalysis.Bundle(shared, empty).Size, Is.Null);
            Assert.That(new ResourceBuildAnalysis.Bundle(shared, _root + "/missing.bundle").Size, Is.Null);
        }

        [UnityTest]
        public IEnumerator DeliveryOffersManualAnalysisAndKeepsAnUnlinkedReceiptReadOnly()
        {
            var enabled = ProjectConfigData.GenerateBuildLayout;
            var paths = ProjectConfigData.BuildReportFilePaths.ToArray();
            yield return OpenDelivery();
            var root = _window.rootVisualElement;
            Assert.That(root.Q<Button>("workbench-import-analysis"), Is.Not.Null);
            Assert.That(root.Q("workbench-open-analysis"), Is.Null);
            var notice = root.Q<Label>("workbench-analysis-notice");
            Assert.That(notice.text, Is.EqualTo("暂无构建报告"));
            Assert.That(root.Q<Label>("workbench-help-analysis-note").style.display.value, Is.EqualTo(DisplayStyle.None));
            _window.RecordBuildReceipt(_settings, CreateReceipt(_root + "/Manual.bin"), DateTimeOffset.Now);
            Assert.That(root.Q("workbench-delivery-report"), Is.Not.Null);
            Assert.That(root.Q("workbench-open-analysis"), Is.Null);
            Assert.That(root.Q<Label>("workbench-analysis-notice").text, Does.Contain("报告").And.Not.Contain("Preferences"));
            _window.RecordBuildReceipt(_settings, CreateReceipt(_root + "/Manual.bin"), DateTimeOffset.Now, paths);
            Assert.That(root.Q<Label>("workbench-analysis-notice").text, Is.EqualTo("未找到与本次构建对应的新报告。"));
            Assert.That(root.Q("workbench-open-analysis"), Is.Null);
            Assert.That(root.Q<Button>("workbench-import-analysis").enabledInHierarchy, Is.True);
            Assert.That(ProjectConfigData.GenerateBuildLayout, Is.EqualTo(enabled));
            Assert.That(ProjectConfigData.BuildReportFilePaths, Is.EqualTo(paths));
        }

        [UnityTest]
        public IEnumerator ReportTableFiltersByAssetPathAndKeepsTheDeliveryDraftWhenReturning()
        {
            yield return OpenDelivery();
            var root = _window.rootVisualElement;
            var archive = Path.GetFullPath(_root + "/Pending.bin");
            root.Q<TextField>("workbench-full-path").value = archive;
            var report = new BuildLayout { BuildTarget = BuildTarget.StandaloneWindows64 };
            var first = new BuildLayout.Group { Guid = "a", Name = "Login" };
            var other = new BuildLayout.Group { Guid = "b", Name = "Shop" };
            report.Groups.Add(first);
            report.Groups.Add(other);
            var main = new BuildLayout.Bundle { Name = "test.bundle", FileSize = 1024, Group = first };
            var file = new BuildLayout.File { Name = "content", Bundle = main };
            main.Files.Add(file);
            file.Assets.Add(new BuildLayout.ExplicitAsset { AssetPath = "Assets/UI/SignIn.prefab", Guid = "missing" });
            first.Bundles.Add(main);
            var small = new BuildLayout.Bundle { Name = "shop.bundle", FileSize = 12, Group = other };
            other.Bundles.Add(small);
            var missing = new BuildLayout.Bundle { Name = "unknown.bundle", Group = first };
            first.Bundles.Add(missing);
            main.Dependencies = new() { small };
            missing.Dependencies = null;
            var closeCount = 0;
            var view = new ResourceWorkbenchAnalysisView(_settings, () => closeCount++, () => { });
            var page = root.Q("workbench-page");
            var previous = page[0];
            previous.style.display = DisplayStyle.None;
            page.Add(view.Root);
            try
            {
                view.Show(new ResourceBuildAnalysis(report, "", ""));
                var table = root.Q<MultiColumnListView>("workbench-analysis-bundles");
                yield return WaitFor(() => table?.layout.height > 0 && table.itemsSource?.Count == 3);
                SendAnalysisKey(root, KeyCode.F, EventModifiers.Control);
                var input = root.Q("workbench-analysis-search");
                yield return WaitFor(() => ResourceWorkbenchFocus.IsInside(input, root.focusController.focusedElement as VisualElement));
                var hint = input.parent.Q<Label>(className: "yl-search-placeholder");
                yield return WaitFor(() => hint.resolvedStyle.display == DisplayStyle.None, () => "搜索框取得焦点后仍显示占位文字。");
                Assert.That(input.parent.ClassListContains("yl-search-wrapper--focused"), Is.True);
                Assert.That(table.itemsSource.Cast<ResourceBuildAnalysis.Bundle>().Select(row => row.Data),
                    Is.EqualTo(new[] { main, small, missing }));
                table.SetSelection(0);
                yield return WaitFor(() => root.Q("workbench-analysis-dependency") != null);
                Submit(root.Q<Button>("workbench-analysis-dependency"));
                Assert.That(root.Q<Label>("workbench-analysis-detail-title").text, Does.Contain("shop"));
                Submit(root.Q<Button>("workbench-analysis-previous"));
                Assert.That(table.selectedIndex, Is.EqualTo(0));

                var search = (INotifyValueChanged<string>)root.Q("workbench-analysis-search");
                search.value = "UI/SignIn";
                yield return WaitFor(() => table.itemsSource.Count == 1);
                Assert.That(((ResourceBuildAnalysis.Bundle)table.itemsSource[0]).Data, Is.SameAs(main));
                search.value = "absent";
                yield return WaitFor(() => table.itemsSource.Count == 0);
                Assert.That(search.value, Is.EqualTo("absent"));
                Submit(root.Q<Button>("workbench-analysis-clear"));
                yield return WaitFor(() => table.itemsSource.Count == 3);
                Assert.That(search.value, Is.Empty);
                yield return WaitFor(() => ResourceWorkbenchFocus.IsInside(input, root.focusController.focusedElement as VisualElement));
                Assert.That(hint.style.display.value, Is.EqualTo(DisplayStyle.None));
                yield return FocusForInput(root.Q<Button>("workbench-analysis-back"));
                Assert.That(input.parent.ClassListContains("yl-search-wrapper--focused"), Is.False);
                Assert.That(hint.style.display.value, Is.EqualTo(DisplayStyle.Flex));

                _window.position = new Rect(40, 40, 1200, 720);
                yield return WaitFor(() => table.columns["location"].visible && table.layout.width >= 650);
                table.sortColumnDescriptions.Clear();
                foreach (string key in new[] { "location", "count", "dependencies" })
                {
                    var column = table.columns[key];
                    column.width = column.minWidth;
                    table.sortColumnDescriptions.Add(new SortColumnDescription(key, SortDirection.Descending));
                }
                yield return WaitFor(() => table.sortedColumns.Count() == 3);
                yield return null;
                var titles = table.Query<Label>(className: "unity-multi-column-header__column__title").ToList();
                foreach (string caption in new[] { "位置", "包内资产", "依赖包" })
                {
                    var title = titles.Single(label => label.text == caption);
                    Assert.That(title.layout.width, Is.GreaterThan(0f), caption);
                    Assert.That(title.isElided, Is.False, $"多列排序时缩至最小宽度仍应能读到{caption}。");
                }

                view.Read(_root + "/Missing.json");
                yield return WaitFor(() => root.Q("workbench-analysis-retry") != null);
                Assert.That(root.Q("workbench-analysis-bundles"), Is.Null);
                Submit(root.Q<Button>("workbench-analysis-back"));
                Assert.That(closeCount, Is.EqualTo(1));
                Assert.That(root.Q<TextField>("workbench-full-path").value, Is.EqualTo(archive));
            }
            finally
            {
                view.Dispose();
                view.Root.RemoveFromHierarchy();
                previous.style.display = DisplayStyle.Flex;
            }
        }

        [UnityTest]
        public IEnumerator DeliveryPathRowsKeepControlsTogetherAndHelpStartsClosed()
        {
            yield return OpenDelivery();
            var root = _window.rootVisualElement;
            var preflight = root.Q("workbench-delivery-preflight");
            var passed = preflight.Q<Foldout>("workbench-delivery-passed-checks");
            Assert.That(passed.value, Is.False);
            Assert.That(preflight.parent[0], Is.SameAs(preflight));
            var constantsForm = root.Q("workbench-reference-settings");
            Assert.That(constantsForm.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Submit(root.Q<Button>("workbench-reference-section-toggle"));
            yield return WaitFor(() => constantsForm.layout.height > 0);
            var bar = root.Q("workbench-reference-bar");
            var preview = root.Q<Button>("workbench-reference-preview");
            var write = root.Q<Button>("workbench-reference-write");
            Assert.That(preview.parent, Is.SameAs(write.parent));
            Assert.That(preview.parent.parent, Is.SameAs(bar));
            Assert.That(write.ClassListContains("yl-primary"), Is.True);
            var codeSummary = root.Q<Label>("workbench-reference-summary");
            Assert.That(codeSummary.text, Is.EqualTo("尚未预览"));
            Assert.That(codeSummary.tooltip, Is.Null.Or.Empty);
            AssertCodeReviewUnavailable(bar, "请先预览代码");

            var directory = root.Q<TextField>("workbench-reference-directory");
            var browse = root.Q<Button>("workbench-reference-browse");
            var locate = root.Q<Button>("workbench-reference-locate");
            var full = root.Q<TextField>("workbench-full-path");
            var chooseFull = root.Q<Button>("workbench-full-browse");
            var update = root.Q<TextField>("workbench-update-path");
            var chooseUpdate = root.Q<Button>("workbench-update-browse");
            var fullBuild = root.Q<Button>("workbench-full-build");
            var updateBuild = root.Q<Button>("workbench-update-build");
            Assert.That(root.Q<Label>("workbench-full-build-heading").text, Is.EqualTo("全量构建"));
            Assert.That(root.Q<Label>("workbench-update-build-heading").text, Is.EqualTo("内容更新"));
            Assert.That(fullBuild.text, Is.EqualTo("构建并归档"));
            Assert.That(updateBuild.text, Is.EqualTo("构建更新"));
            Assert.That(CheckDetail(root, "Configuration"), Is.EqualTo("待检查"));
            Assert.That(browse.text, Is.EqualTo("浏览…"));
            Assert.That(locate.text, Is.EqualTo("定位"));
            Assert.That(chooseFull.text, Is.EqualTo("选择…"));
            Assert.That(chooseUpdate.text, Is.EqualTo("选择…"));
            Assert.That(root.Q("workbench-delivery-full").Contains(fullBuild), Is.True);
            Assert.That(root.Q("workbench-delivery-update").Contains(updateBuild), Is.True);
            Assert.That(directory.tooltip, Does.Contain("Assets"));
            Assert.That(full.tooltip, Does.Contain("新建").And.Contain(".bin"));
            Assert.That(update.tooltip, Does.Contain("历史").And.Contain(".bin"));
            Assert.That(browse.tooltip, Is.Null.Or.Empty);
            Assert.That(chooseFull.tooltip, Is.Null.Or.Empty);
            Assert.That(chooseUpdate.tooltip, Is.Null.Or.Empty);
            Assert.That(root.Q("workbench-delivery-controlled").tooltip, Does.Contain("签名与信任"));
            Assert.That(root.Q("workbench-build-check-Profile").tooltip, Does.Contain("构建和加载路径"));

#if UNITY_6000_0_OR_NEWER
            var pixelsPerPoint = bar.scaledPixelsPerPoint;
#else
            var pixelsPerPoint = EditorGUIUtility.pixelsPerPoint;
#endif
            var tolerance = 1f / pixelsPerPoint;
            // 使用同一面板上的独立 1px 边框作为参考，跟随 Unity 的物理像素取整。
            var borderReference = new VisualElement { pickingMode = PickingMode.Ignore };
            borderReference.style.position = Position.Absolute;
            borderReference.style.visibility = Visibility.Hidden;
            borderReference.style.width = 12;
            borderReference.style.height = 12;
            borderReference.style.borderTopWidth = 1;
            bar.parent.Add(borderReference);
            yield return WaitFor(() => borderReference.resolvedStyle.borderTopWidth > 0);
            var expectedBorderPixels = borderReference.resolvedStyle.borderTopWidth * pixelsPerPoint;
            borderReference.RemoveFromHierarchy();

            var previousInputWidth = float.PositiveInfinity;
            foreach (var width in new[] { 1280, 540 })
            {
                root.style.width = width;
                yield return WaitFor(() => Mathf.Abs(root.layout.width - width) <= tolerance && write.layout.width > 0);
                var input = AssertPathRow(directory, browse);
                Assert.That(locate.parent, Is.SameAs(directory.parent));
                Assert.That(locate.layout.xMin, Is.GreaterThanOrEqualTo(browse.layout.xMax - tolerance));
                Assert.That(locate.layout.xMax, Is.LessThanOrEqualTo(directory.parent.contentRect.xMax + tolerance));
                Assert.That(input.layout.width, Is.LessThan(previousInputWidth));
                previousInputWidth = input.layout.width;
                var fullInput = AssertPathRow(full, chooseFull);
                var updateInput = AssertPathRow(update, chooseUpdate);
                Assert.That(fullInput.worldBound.xMin, Is.EqualTo(input.worldBound.xMin).Within(1));
                Assert.That(updateInput.worldBound.xMin, Is.EqualTo(input.worldBound.xMin).Within(1));
                AssertBuildAction(chooseFull, fullBuild, sameRow: width == 1280);
                AssertBuildAction(chooseUpdate, updateBuild, sameRow: width == 1280);
                if (width == 1280)
                {
                    Assert.That(chooseUpdate.worldBound.xMin, Is.EqualTo(chooseFull.worldBound.xMin).Within(tolerance));
                    Assert.That(updateBuild.worldBound.xMin, Is.EqualTo(fullBuild.worldBound.xMin).Within(tolerance));
                }
                var style = bar.resolvedStyle;
                Assert.That(style.flexWrap, Is.EqualTo(Wrap.Wrap));
                var borders = new[] { style.borderTopWidth, style.borderRightWidth, style.borderBottomWidth, style.borderLeftWidth };
                Assert.That(borders.Select(border => border * pixelsPerPoint),
                    Is.All.EqualTo(expectedBorderPixels).Within(0.01f), $"状态操作条宽度 {width}，面板缩放 {pixelsPerPoint}");
                Assert.That(preview.parent.layout.xMax, Is.LessThanOrEqualTo(bar.contentRect.xMax + tolerance));
            }

            AssertHelp("workbench-delivery-constants", "workbench-help-code", "生成 ResourceNames 类",
                "YLFramework.Generated.ResourceNames（.asmdef）", "独立输出目录", "未知或手写文件可能属于项目", "预览只读取数据");
            AssertHelp("workbench-delivery-full", "workbench-help-build", "新的 .bin 路径", "覆盖旧归档", "制作更新的基线");
            AssertHelp("workbench-delivery-update", "workbench-help-update", "可信历史归档", "远端 Catalog", "目标 Player");
            AssertHelp("workbench-report-options", "workbench-help-analysis", "Debug Build Layout", "查看构建分析",
                "从文件打开的报告仅供查看");
            Assert.That(root.Q<Label>("workbench-help-build-note").text,
                Does.Not.Contain("Debug Build Layout").And.Not.Contain("远端 Catalog"));

            void AssertBuildAction(Button chooser, Button build, bool sameRow)
            {
                Assert.That(build.layout.width, Is.GreaterThan(0));
                Assert.That(build.isElided, Is.False, build.text);
                Assert.That(build.worldBound.xMax, Is.LessThanOrEqualTo(root.worldBound.xMax + tolerance));
                if (sameRow)
                {
                    Assert.That(build.worldBound.xMin, Is.GreaterThan(chooser.worldBound.xMax));
                    Assert.That(build.worldBound.center.y, Is.EqualTo(chooser.worldBound.center.y).Within(1));
                }
                else
                {
                    Assert.That(build.worldBound.yMin, Is.GreaterThan(chooser.worldBound.yMax));
                }
            }

            VisualElement AssertPathRow(TextField field, Button chooser)
            {
                Assert.That(chooser.parent, Is.SameAs(field.parent));
                var input = field.Q(className: "unity-base-field__input");
                Assert.That(input.layout.width, Is.GreaterThan(0));
                Assert.That(input.layout.xMin, Is.GreaterThanOrEqualTo(field.labelElement.layout.xMax - tolerance));
                Assert.That(chooser.layout.xMin - field.layout.xMax, Is.InRange(-tolerance, 6f + tolerance));
                Assert.That(chooser.worldBound.height, Is.EqualTo(input.worldBound.height).Within(1));
                Assert.That(chooser.layout.center.y, Is.EqualTo(field.layout.center.y).Within(tolerance));
                return input;
            }

            void AssertHelp(string cardName, string helpName, params string[] explanations)
            {
                var card = root.Q(cardName);
                var help = card.Q<Button>(helpName);
                var note = card.Q<Label>(helpName + "-note");
                AssertHelpIcon(help);
                Assert.That(help.parent, Is.SameAs(card.Q(className: "yl-help-heading-content").parent));
                Assert.That(note.style.display.value, Is.EqualTo(DisplayStyle.None));
                Submit(help);
                Assert.That(note.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                foreach (var explanation in explanations)
                {
                    Assert.That(note.text, Does.Contain(explanation));
                }
                Submit(help);
                Assert.That(note.style.display.value, Is.EqualTo(DisplayStyle.None));
            }
        }

        [UnityTest]
        public IEnumerator CodePreviewPreservesDiskAndRequiresAReviewAfterInputsChange()
        {
            const string Address = @"delivery/<color=red>literal</color></noparse><br>/\u0000after";
            const string EscapedAddressSuffix = @"\\u0000after";
            const string LabelName = "delivery-label";
            var path = _root + "/entry.txt";
            File.WriteAllText(path, Address);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var entry = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(path), _settings.DefaultGroup, postEvent: false);
            entry.SetAddress(Address, false);
            _settings.AddLabel(LabelName, false);
            entry.SetLabel(LabelName, true, false, false);
            SaveConfiguration();

            yield return OpenDelivery(openConstants: true);
            var root = _window.rootVisualElement;
            root.style.width = 1280;
            var preflight = root.Q("workbench-delivery-preflight");
            preflight.Q<Foldout>("workbench-delivery-passed-checks").value = true;
            var titles = preflight.Query<Label>(className: "yl-delivery-check-title").ToList();
            Assert.That(titles.Select(title => title.text), Does.Contain("分组 / Schema 保存状态"));
            yield return WaitFor(() => root.layout.width >= 1280 && titles.All(title => title.layout.width > 0));
            var layoutTolerance = 1f / EditorGUIUtility.pixelsPerPoint;
            foreach (var title in titles)
            {
                var width = title.MeasureTextSize(title.text, float.NaN, VisualElement.MeasureMode.Undefined,
                    float.NaN, VisualElement.MeasureMode.Undefined).x;
                Assert.That(title.layout.width, Is.EqualTo(144f).Within(layoutTolerance), title.text);
                Assert.That(title.contentRect.width + layoutTolerance, Is.GreaterThanOrEqualTo(width), title.text);
            }

            var field = root.Q<TextField>("workbench-reference-directory");
            var output = _root + "/References";
            field.value = output;
            using (var serialized = new SerializedObject(_window))
            {
                Assert.That(serialized.FindProperty("referenceDirectory").stringValue, Is.EqualTo(output));
            }
            var settingsPath = AssetDatabase.GetAssetPath(_settings);
            var settingsBefore = File.ReadAllBytes(settingsPath);
            Submit(root.Q<Button>("workbench-reference-preview"));
            var summary = root.Q<Label>("workbench-reference-summary");
            Assert.That(summary.text, Does.Contain("地址 1 个").And.Contain("标签 1 个").And.Contain("将新建文件"));
            var toggle = root.Q<Button>("workbench-reference-toggle-code");
            var bar = root.Q("workbench-reference-bar");
            var codePanel = root.Q<ScrollView>("workbench-reference-code");
            Assert.That(toggle.enabledSelf, Is.True);
            Assert.That(toggle.parent, Is.SameAs(summary.parent));
            Assert.That(toggle.parent.parent, Is.SameAs(bar));
            Assert.That(codePanel.parent.parent, Is.SameAs(bar.parent));
            Assert.That(codePanel.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            AssertCodeToggle(toggle, expanded: true);
            Assert.That(bar.Q<Foldout>(), Is.Null);
            var code = codePanel.Q<Label>(className: "yl-delivery-code-text");
            var highlight = codePanel.Q<Label>("workbench-reference-code-highlight");
            var generatedCode = ResourceCodeGenerator.PreviewReferences(_settings, output).Source;
            Assert.That(code.enableRichText, Is.False);
            Assert.That(code.selection.isSelectable, Is.True);
            Assert.That(generatedCode, Does.Contain(EscapedAddressSuffix).And.Contain(LabelName));
            Assert.That(code.text, Is.EqualTo(generatedCode.Replace(@"\", @"\\")));
            Assert.That(highlight.enableRichText, Is.True);
            Assert.That(highlight.pickingMode, Is.EqualTo(PickingMode.Ignore));
            Assert.That(highlight.selection.isSelectable, Is.False);
            Assert.That(highlight.focusable, Is.False);
            Assert.That(Directory.Exists(output) || File.Exists(output + ".meta"), Is.False);

            var copy = bar.Q<Button>("workbench-reference-copy");
            Assert.That(copy.enabledSelf, Is.True);
            var previewAction = bar.Q<Button>("workbench-reference-preview");
            var writeAction = bar.Q<Button>("workbench-reference-write");
            yield return WaitFor(() => copy.layout.width > 0 && previewAction.layout.width > 0 && writeAction.layout.width > 0);
            Assert.That(writeAction.worldBound.center.y, Is.EqualTo(previewAction.worldBound.center.y).Within(layoutTolerance),
                () => $"右侧操作组 {writeAction.parent.worldBound}，预览 {previewAction.worldBound}，写入 {writeAction.worldBound}。");
            Assert.That(writeAction.worldBound.center.y, Is.EqualTo(copy.worldBound.center.y).Within(layoutTolerance),
                () => $"状态条 {bar.worldBound}，左组 {copy.parent.worldBound}，右组 {writeAction.parent.worldBound}，" +
                    $"复制 {copy.worldBound}，写入 {writeAction.worldBound}。");
            Assert.That(writeAction.worldBound.xMin, Is.GreaterThan(copy.worldBound.xMax));
            root.style.width = 540;
            yield return WaitFor(() => Mathf.Abs(root.layout.width - 540f) <= layoutTolerance);
            Assert.That(writeAction.worldBound.center.y, Is.EqualTo(previewAction.worldBound.center.y).Within(layoutTolerance));
            foreach (var action in bar.Query<Button>().ToList())
            {
                Assert.That(action.worldBound.xMin, Is.GreaterThanOrEqualTo(bar.worldBound.xMin - layoutTolerance));
                Assert.That(action.worldBound.xMax, Is.LessThanOrEqualTo(bar.worldBound.xMax + layoutTolerance));
            }

            Submit(toggle);
            Assert.That(codePanel.style.display.value, Is.EqualTo(DisplayStyle.None));
            AssertCodeToggle(toggle, expanded: false);
            yield return null;
            var copyBounds = copy.worldBound;
            yield return AssertClipboardCopy(generatedCode, () => Submit(copy));
            var copyFeedback = root.Q<Label>("workbench-copy-feedback");
            Assert.That(copyFeedback.text, Is.EqualTo("已复制代码到剪贴板"));
            Assert.That(copyFeedback.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(copyFeedback.pickingMode, Is.EqualTo(PickingMode.Ignore));
            Assert.That(bar.Contains(copyFeedback), Is.False);
            yield return null;
            Assert.That(Vector2.Distance(copy.worldBound.position, copyBounds.position), Is.LessThanOrEqualTo(layoutTolerance));
            Assert.That(Vector2.Distance(copy.worldBound.size, copyBounds.size), Is.LessThanOrEqualTo(layoutTolerance));
            Assert.That(codePanel.style.display.value, Is.EqualTo(DisplayStyle.None));
            yield return AssertClipboardCopy(generatedCode, () => Submit(copy));
            Assert.That(root.Q<Label>("workbench-copy-feedback"), Is.SameAs(copyFeedback));

            Submit(toggle);
            AssertCodeToggle(toggle, expanded: true);
            Assert.That(codePanel.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            yield return WaitFor(() => code.contentRect.width > 0 && highlight.contentRect.width > 0);
            Assert.That(highlight.contentRect.width, Is.EqualTo(code.contentRect.width).Within(layoutTolerance));
            Assert.That(highlight.worldBound.position, Is.EqualTo(code.worldBound.position));
            yield return FocusForInput(code);
            yield return AssertEscapedCodeCopy(code, generatedCode, EscapedAddressSuffix);
            foreach (var width in new[] { 140f, 320f })
            {
                var originalSize = code.MeasureTextSize(code.text, width, VisualElement.MeasureMode.Exactly,
                    0, VisualElement.MeasureMode.Undefined);
                var highlightedSize = highlight.MeasureTextSize(highlight.text, width, VisualElement.MeasureMode.Exactly,
                    0, VisualElement.MeasureMode.Undefined);
                Assert.That(highlightedSize.y, Is.EqualTo(originalSize.y).Within(layoutTolerance));
            }
            yield return VerifySelectionColors(root, field, code, highlight);
            Assert.That(codePanel.parent.layout.yMin, Is.GreaterThanOrEqualTo(bar.layout.yMax - layoutTolerance));
            Submit(toggle);
            Assert.That(codePanel.style.display.value, Is.EqualTo(DisplayStyle.None));

            entry.SetAddress("delivery/changed", false);
            field.value = _root + "/OtherOutput";
            Assert.That(root.Q<Label>("workbench-reference-summary").text, Is.EqualTo("尚未预览"));
            AssertCodeReviewUnavailable(bar, "请先预览代码");
            field.value = Path.GetFullPath(output) + Path.DirectorySeparatorChar;
            Assert.That(root.Q<Label>("workbench-reference-summary").text, Does.Contain("将新建文件"));
            Assert.That(bar.Q<Button>("workbench-reference-toggle-code").enabledSelf, Is.True);
            Assert.That(bar.Q<Button>("workbench-reference-copy").enabledSelf, Is.True);
            Submit(root.Q<Button>("workbench-reference-write"));
            Assert.That(root.Q<ScrollView>("workbench-reference-code").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(root.Q<Label>(className: "yl-delivery-code-text").text, Does.Contain("delivery/changed"));
            Assert.That(root.Q<Label>("workbench-reference-message").text,
                Does.Contain("待生成的常量代码已变化").And.Contain("已更新预览"));
            Assert.That(Directory.Exists(output) || File.Exists(output + ".meta"), Is.False);
            Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(settingsBefore));

            var occupied = _root + "/Occupied";
            Directory.CreateDirectory(occupied);
            var foreign = occupied + "/author.txt";
            File.WriteAllText(foreign, "作者文件");
            var original = File.ReadAllBytes(foreign);
            field.value = occupied;
            Submit(root.Q<Button>("workbench-reference-preview"));
            var message = root.Q<Label>("workbench-reference-message");
            Assert.That(message.ClassListContains("yl-delivery-message-error"), Is.True);
            Assert.That(message.text, Does.Contain("author.txt"));
            var conflictToggle = bar.Q<Button>("workbench-reference-toggle-code");
            var conflictCopy = bar.Q<Button>("workbench-reference-copy");
            Assert.That(conflictToggle.enabledSelf, Is.True);
            Assert.That(conflictCopy.enabledSelf, Is.True);
            var conflictCode = root.Q<ScrollView>("workbench-reference-code");
            Assert.That(conflictCode.style.display.value, Is.EqualTo(DisplayStyle.None));
            Submit(conflictToggle);
            Assert.That(conflictCode.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            var conflictSource = conflictCode.Q<Label>(className: "yl-delivery-code-text").text;
            Assert.That(conflictSource, Does.Contain("delivery/changed"));
            yield return AssertClipboardCopy(conflictSource, () => Submit(conflictCopy));
            Assert.That(root.Q<Label>("workbench-copy-feedback").style.display.value, Is.EqualTo(DisplayStyle.Flex));

            var write = root.Q<Button>("workbench-reference-write");
            Assert.That(write.enabledSelf, Is.True);
            Submit(write);
            Assert.That(message.text, Does.Contain("author.txt"));
            Assert.That(bar.Q<Button>("workbench-reference-copy").enabledSelf, Is.True);
            Assert.That(File.ReadAllBytes(foreign), Is.EqualTo(original));
            Assert.That(Directory.GetFiles(occupied).Select(Path.GetFileName), Is.EqualTo(new[] { "author.txt" }));

            entry.SetAddress(" ", false);
            field.value = output;
            Submit(root.Q<Button>("workbench-reference-preview"));
            Assert.That(message.ClassListContains("yl-delivery-message-error"), Is.True);
            Assert.That(message.text, Does.Contain($"条目「{path}」需要非空地址"));
            AssertCodeReviewUnavailable(bar, "处理受阻项后再预览代码");
            Assert.That(Directory.Exists(output) || File.Exists(output + ".meta"), Is.False);
        }

        [UnityTest]
        public IEnumerator RepreviewingTheSameDirectoryKeepsTheExpandedCodeAndScrollPosition()
        {
            var entries = Enumerable.Range(0, 70).Select(index =>
            {
                var asset = _root + $"/preview-{index}.txt";
                File.WriteAllText(asset, "preview");
                AssetDatabase.ImportAsset(asset, ImportAssetOptions.ForceSynchronousImport);
                var entry = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(asset), _settings.DefaultGroup, postEvent: false);
                entry.SetAddress($"preview/original-{index}", false);
                return entry;
            }).ToArray();
            SaveConfiguration();
            yield return OpenDelivery(openConstants: true);

            var root = _window.rootVisualElement;
            var heading = root.Q<Button>("workbench-reference-section-toggle");
            var caption = heading.MeasureTextSize(heading.text, 0, VisualElement.MeasureMode.Undefined,
                0, VisualElement.MeasureMode.Undefined);
            Assert.That(heading.contentRect.width + 1, Is.GreaterThanOrEqualTo(caption.x));
            var directory = root.Q<TextField>("workbench-reference-directory");
            var output = _root + "/References";
            directory.value = output;
            var preview = root.Q<Button>("workbench-reference-preview");
            Submit(preview);
            var toggle = root.Q<Button>("workbench-reference-toggle-code");
            var code = root.Q<ScrollView>("workbench-reference-code");
            Assert.That(code.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            var source = code.Q<Label>(className: "yl-delivery-code-text");
            var highlight = code.Q<Label>("workbench-reference-code-highlight");
            yield return WaitFor(() => code.verticalScroller.highValue > 100);
            code.scrollOffset = new Vector2(0, 75);
            yield return WaitFor(() => Mathf.Abs(code.scrollOffset.y - 75) < 1);

            yield return FocusForInput(source);
            source.selection.SelectRange(2, 12);
            var selection = (source.selection.cursorIndex, source.selection.selectIndex);
            Assert.That(selection.cursorIndex, Is.Not.EqualTo(selection.selectIndex));
            Submit(preview);
            Assert.That(root.Q<ScrollView>("workbench-reference-code"), Is.SameAs(code));
            yield return null;
            Assert.That((source.selection.cursorIndex, source.selection.selectIndex), Is.EqualTo(selection));
            Assert.That(code.scrollOffset.y, Is.EqualTo(75f).Within(1f));

            directory.value = Path.GetFullPath(output) + Path.DirectorySeparatorChar;
            entries[25].SetAddress("preview/current-25", false);
            Submit(preview);
            Assert.That(root.Q<ScrollView>("workbench-reference-code"), Is.SameAs(code));
            Assert.That(root.Q<Label>(className: "yl-delivery-code-text"), Is.SameAs(source));
            Assert.That(root.Q<Label>("workbench-reference-code-highlight"), Is.SameAs(highlight));
            Assert.That(root.Q<Button>("workbench-reference-toggle-code"), Is.SameAs(toggle));
            AssertCodeToggle(toggle, expanded: true);
            Assert.That(code.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(source.text, Does.Contain("preview/current-25").And.Not.Contain("preview/original-25"));
            Assert.That(highlight.text, Does.Contain("preview/current-25").And.Not.Contain("preview/original-25"));
            yield return null;
            Assert.That(code.scrollOffset.y, Is.EqualTo(75f).Within(1f));

            yield return AssertClipboardCopy(source.text, () => Submit(root.Q<Button>("workbench-reference-copy")));

            directory.value = _root + "/OtherReferences";
            Assert.That(root.Q<ScrollView>("workbench-reference-code"), Is.Null);
            Submit(preview);
            var other = root.Q<ScrollView>("workbench-reference-code");
            Assert.That(other, Is.Not.SameAs(code));
            Assert.That(other.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            AssertCodeToggle(toggle, expanded: true);
            Assert.That(Directory.Exists(output), Is.False);
        }

        [UnityTest]
        public IEnumerator GenerateWritesOnFirstClickAndReconfirmsChangesToOwnedOutput()
        {
            yield return OpenDelivery(openConstants: true);
            var root = _window.rootVisualElement;
            var output = Path.GetFullPath(_root + "/FirstGeneratedReferences");
            var source = Path.Combine(output, ResourceReferenceOutput.SourceName);
            var assembly = Path.Combine(output, ResourceReferenceOutput.AssemblyName + ".asmdef");
            root.Q<TextField>("workbench-reference-directory").value = output;
            Assert.That(root.Q<Label>("workbench-reference-summary").text, Is.EqualTo("尚未预览"));
            Assert.That(Directory.Exists(output), Is.False);

            var foreign = Path.Combine(output, "author.txt");
            // 在返回编辑器并执行延迟导入前核对生成文件，清理本用例的输出。
            try
            {
                Directory.CreateDirectory(output);
                File.WriteAllText(foreign, "作者文件");
                var write = root.Q<Button>("workbench-reference-write");
                Submit(write);
                Assert.That(root.Q<Label>("workbench-reference-message").text, Does.Contain("author.txt"));
                Assert.That(File.Exists(source), Is.False);
                Assert.That(write.enabledSelf, Is.True);

                File.Delete(foreign);
                Directory.Delete(output);
                Submit(write);
                Assert.That(root.Q<Label>("workbench-reference-message").text, Does.Contain("已写入常量代码"));
                Assert.That(File.Exists(source), Is.True);
                Assert.That(File.ReadAllText(assembly), Is.EqualTo(ResourceReferenceOutput.AssemblyDefinition));
                var sourceBefore = File.ReadAllBytes(source);
                Submit(root.Q<Button>("workbench-reference-preview"));
                var prior = ResourceCodeGenerator.PreviewReferences(_settings, output);
                var code = root.Q<ScrollView>("workbench-reference-code");
                Assert.That(code.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Submit(root.Q<Button>("workbench-reference-toggle-code"));
                Assert.That(code.style.display.value, Is.EqualTo(DisplayStyle.None));
                File.WriteAllText(source + ".meta", "fileFormatVersion: 2\nguid: " + Guid.NewGuid().ToString("N") + "\n");
                var metaBefore = File.ReadAllBytes(source + ".meta");
                Assert.Throws<ResourceReferenceOutput.OutputChangedException>(
                    () => ResourceCodeGenerator.GenerateReviewedReferences(output, prior));

                Submit(root.Q<Button>("workbench-reference-write"));
                Assert.That(root.Q<Label>("workbench-reference-message").text,
                    Does.Contain("受管输出已变化").And.Contain("已更新预览"));
                Assert.That(code.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(File.ReadAllBytes(source), Is.EqualTo(sourceBefore));
                Assert.That(File.ReadAllBytes(source + ".meta"), Is.EqualTo(metaBefore));
                Submit(root.Q<Button>("workbench-reference-write"));
                Assert.That(root.Q<Label>("workbench-reference-message").text, Does.Contain("常量与现有文件一致"));
                Assert.That(File.ReadAllBytes(source), Is.EqualTo(sourceBefore));
            }
            finally
            {
                File.Delete(foreign);
                File.Delete(source);
                File.Delete(source + ".meta");
                File.Delete(assembly);
                File.Delete(assembly + ".meta");
                if (Directory.Exists(output) && !Directory.EnumerateFileSystemEntries(output).Any())
                {
                    Directory.Delete(output);
                    File.Delete(output + ".meta");
                }
            }
        }

        [UnityTest]
        public IEnumerator ReferenceDirectoryLocationTracksProjectChangesAndRejectsAssetsRoot()
        {
            const string FolderName = "ExternalReferences";
            var path = _root + "/" + FolderName;
            yield return OpenDelivery(openConstants: true);
            var root = _window.rootVisualElement;
            var field = root.Q<TextField>("workbench-reference-directory");
            var locate = root.Q<Button>("workbench-reference-locate");

            foreach (var invalid in new[] { "Assets", Application.dataPath, Application.dataPath + "/", path + "/../.." })
            {
                Assert.That(Assert.Throws<InvalidOperationException>(
                    () => ResourceWorkbenchWindow.ReferenceDirectoryAssetPath(invalid)).Message,
                    Does.Contain("Assets 下的子目录"));
                field.value = invalid;
                Assert.That(locate.enabledSelf, Is.False);
            }

            Assert.That(ResourceWorkbenchWindow.ReferenceDirectoryAssetPath(Path.GetFullPath(path)), Is.EqualTo(path));
            field.value = path;
            Assert.That(locate.enabledSelf, Is.False);
            Assert.That(AssetDatabase.CreateFolder(_root, FolderName), Is.Not.Empty);
            yield return WaitFor(() => locate.enabledSelf);
            Assert.That(field.value, Is.EqualTo(path));
            Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
            yield return WaitFor(() => !locate.enabledSelf);
            Assert.That(field.value, Is.EqualTo(path));
        }

        [UnityTest]
        public IEnumerator ConfigurationResultsFollowTheWindowAcrossPagesAndExpireTogether()
        {
            yield return OpenDelivery();
            var root = _window.rootVisualElement;
            var status = root.Q<Button>("workbench-validation-status");
            var problems = root.Q("workbench-problems");
            Assert.That(status.text, Is.EqualTo("未检查"));
            Assert.That(CheckDetail(root, "Configuration"), Is.EqualTo("待检查"));

            SelectPage(root, "overview");
            Submit(root.Q<Button>("workbench-validate"));
            Assert.That(status.text, Is.EqualTo("配置通过"));
            Submit(root.Q<Button>("workbench-result-close"));
            SelectPage(root, "delivery");
            Assert.That(CheckDetail(root, "Configuration"), Does.Contain("配置检查通过"));

            _settings.DisableCatalogUpdateOnStartup = false;
            _settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, null, true, true);
            yield return WaitFor(() => status.text == "已过期");
            Assert.That(CheckDetail(root, "Configuration"), Is.EqualTo("已过期"));
            Assert.That(root.Q("workbench-build-locate-Configuration"), Is.Null);
            Submit(root.Q<Button>("workbench-delivery-recheck"));
            Assert.That(status.text, Is.EqualTo("1 错误"));
            Assert.That(problems.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(CheckDetail(root, "Configuration"), Does.Contain("发现 1 项错误"));
            Assert.That(CheckDetail(root, "SettingsSaved"), Does.Contain("受阻"));
            Submit(status);
            Assert.That(problems.Q<Foldout>("workbench-issue").text, Does.Contain("启动时仍会自动检查"));

            _settings.DisableCatalogUpdateOnStartup = true;
            Submit(root.Q<Button>("workbench-validate"));
            Assert.That(status.text, Is.EqualTo("配置通过"));
            Assert.That(CheckDetail(root, "Configuration"), Does.Contain("配置检查通过"));
            Assert.That(problems.Q("workbench-issue"), Is.Null);
            Assert.That(root.Q("workbench-build-locate-Configuration"), Is.Null);
            Assert.That(CheckDetail(root, "SettingsSaved"), Does.Contain("受阻"));
        }

        [UnityTest]
        public IEnumerator ReopeningProblemsRestoresTheLocatedActionAcrossPagesUntilTheCheckExpires()
        {
            RegisterMissingAssets(28);
            yield return null;
            yield return OpenDelivery();
            var root = _window.rootVisualElement;
            root.style.width = 1200;
            root.style.height = 720;
            SelectPage(root, "overview");
            var validate = root.Q<Button>("workbench-validate");
            var status = root.Q<Button>("workbench-validation-status");
            var list = root.Q<ScrollView>("workbench-issue-list");
            List<Foldout> Issues() => list.Query<Foldout>("workbench-issue").ToList();
            Submit(validate);
            yield return WaitFor(() => list.contentViewport.layout.height > 0 && Issues().Count == 24);
            Button lastAction = null;
            string lastGuid = null;
            foreach (int number in new[] { 2, 26 })
            {
                if (number > Issues().Count)
                {
                    Submit(list.contentContainer.Children().OfType<Button>().Single());
                    yield return WaitFor(() => Issues().Count == 28);
                }
                var row = Issues()[number - 1];
                var action = row.Query<Button>().ToList().Single(button => button.text == "定位条目");
                row.value = true;
                yield return FocusForInput(action);
                list.ScrollTo(action);
                yield return WaitFor(() => list.contentViewport.worldBound.Contains(action.worldBound.center));
                float offset = list.scrollOffset.y;
                Submit(action);
                var entries = root.Q<MultiColumnListView>("workbench-entries");
                yield return WaitFor(() => entries?.selectedItem is ResourceWorkbenchQuery.Row &&
                    list.parent.resolvedStyle.display == DisplayStyle.None);
                var selected = (ResourceWorkbenchQuery.Row)entries.selectedItem;
                Assert.That(selected.IsMissingAsset, Is.True);
                Assert.That(row.text, Does.Contain(selected.Address));
                Submit(status);
                yield return WaitFor(() => root.focusController.focusedElement == action &&
                    list.contentViewport.worldBound.Contains(action.worldBound.center),
                    () => $"第 {number} 项未恢复。列表偏移 {offset} → {list.scrollOffset.y}，" +
                        $"焦点 {(root.focusController.focusedElement as VisualElement)?.name}，检查状态 {status.text}，" +
                        $"视口 {list.contentViewport.worldBound}，目标 {action.worldBound}。");
                Assert.That(list.scrollOffset.y, Is.EqualTo(offset).Within(1f));
                Assert.That(row.value, Is.True);
                lastAction = action;
                lastGuid = selected.AssetGuid;
            }

            // 结果开合很快时，稍后执行的定位不得夺走用户主动移到其他控件的焦点。
            var close = root.Q<Button>("workbench-result-close");
            Submit(close);
            Submit(status);
            Submit(close);
            Submit(status);
            validate.Focus();
            yield return null;
            yield return null;
            Assert.That(root.focusController.focusedElement, Is.SameAs(validate));
            Submit(close);
            Submit(status);
            yield return WaitFor(() => root.focusController.focusedElement == lastAction);
            Assert.That(_settings.RemoveAssetEntry(lastGuid), Is.True);
            var recheck = root.Q<Button>("workbench-result-recheck");
            yield return WaitFor(() => list.resolvedStyle.display == DisplayStyle.None &&
                root.focusController.focusedElement == recheck);
            Submit(recheck);
            yield return WaitFor(() => Issues().Count == 24 && root.focusController.focusedElement == Issues()[0].Q<Toggle>());
            Assert.That(lastAction.panel, Is.Null);
            Assert.That(Issues().All(issue => !issue.value), Is.True);
            Assert.That(list.scrollOffset.y, Is.Zero.Within(1f));
            Submit(list.contentContainer.Children().OfType<Button>().Single());
            Assert.That(Issues().Count, Is.EqualTo(27));
            Assert.That(Issues()[25].value, Is.False, "替换旧第 26 项的问题不得继承它的展开和定位状态。");
        }

        [UnityTest]
        public IEnumerator MissingLocationWithoutANotificationRequiresARecheckAndDoesNotFollowOtherSettings()
        {
            RegisterMissingAssets(2);
            AssetDatabase.CreateFolder(_root, "OtherSettings");
            var other = AddressableAssetSettings.Create(_root + "/OtherSettings", "Settings", true, true);
            yield return null;
            yield return OpenDelivery();
            var root = _window.rootVisualElement;
            var list = root.Q<ScrollView>("workbench-issue-list");
            var status = root.Q<Button>("workbench-validation-status");
            Submit(root.Q<Button>("workbench-validate"));
            var row = list.Q<Foldout>("workbench-issue");
            row.value = true;
            var action = row.Query<Button>().ToList().Single(button => button.text == "定位条目");
            yield return FocusForInput(action);
            Submit(action);
            var table = root.Q<MultiColumnListView>("workbench-entries");
            yield return WaitFor(() => table.selectedItem is ResourceWorkbenchQuery.Row);
            var selected = (ResourceWorkbenchQuery.Row)table.selectedItem;
            Assert.That(_settings.RemoveAssetEntry(selected.AssetGuid, postEvent: false), Is.True);
            Submit(status);
            Assert.That(list.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(root.Q("workbench-result-recheck").style.display.value, Is.EqualTo(DisplayStyle.Flex));

            ResourceWorkbenchWindow.OpenForSelection(other);
            yield return null;
            Assert.That(action.panel, Is.Null);
            Assert.That(list.childCount, Is.Zero);
            Assert.That(root.Q("workbench-problems").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(status.enabledSelf, Is.False);
        }

        [UnityTest]
        public IEnumerator LocatingAFormerFolderMemberWithoutANotificationRequiresARecheck() =>
            VerifyFormerFolderMemberRequiresRecheck(reopenAfterRegistration: false);

        [UnityTest]
        public IEnumerator ReopeningProblemsAfterSilentFolderMemberRegistrationRequiresARecheck() =>
            VerifyFormerFolderMemberRequiresRecheck(reopenAfterRegistration: true);

        private IEnumerator VerifyFormerFolderMemberRequiresRecheck(bool reopenAfterRegistration)
        {
            var folderGuid = AssetDatabase.CreateFolder(_root, "Panels");
            var childGuid = ImportText("Panels/Shop.txt");
            var peerGuid = ImportText("Other.txt");
            var group = _settings.DefaultGroup;
            var other = _settings.CreateGroup("Other", false, false, false, null, typeof(BundledAssetGroupSchema));
            _settings.CreateOrMoveEntry(folderGuid, group, postEvent: false).SetAddress("UI", postEvent: false);
            _settings.CreateOrMoveEntry(peerGuid, other, postEvent: false).SetAddress("UI/Shop.txt", postEvent: false);
            SaveConfiguration();
            yield return null;
            yield return OpenDelivery();

            var root = _window.rootVisualElement;
            var list = root.Q<ScrollView>("workbench-issue-list");
            var status = root.Q<Button>("workbench-validation-status");
            Submit(root.Q<Button>("workbench-validate"));
            // 两个分组的检查顺序可能不同，按成员身份选择冲突中的定位按钮。
            var conflict = ResourceAddressablesAuthoring.Inspect(_settings).Issues
                .Single(issue => issue.Code == ResourceAuthoringIssueCode.AmbiguousKey);
            var target = conflict.Targets.Single(item => item.AssetGuid == childGuid && item.SourceAssetGuid == folderGuid);
            var row = list.Query<Foldout>("workbench-issue").ToList().Single(item => item.text.Contains(conflict.Title));
            row.value = true;
            var action = row.Query<Button>().ToList().Single(button => button.text == target.Label);
            yield return FocusForInput(action);
            Submit(action);
            var table = root.Q<MultiColumnListView>("workbench-entries");
            yield return WaitFor(() => table.selectedItem is ResourceWorkbenchQuery.Row selected &&
                selected.AssetGuid == childGuid && selected.SourceGuid == folderGuid);
            if (!reopenAfterRegistration)
            {
                Submit(status);
                yield return WaitFor(() => root.focusController.focusedElement == action);
            }

            // 同帧操作旧结果，不能依赖稍后到达的刷新通知。
            _settings.CreateOrMoveEntry(childGuid, other, postEvent: false);
            Assert.That(other.GetAssetEntry(childGuid), Is.Not.Null);
            Assert.That(group.GetAssetEntry(folderGuid), Is.Not.Null);
            Submit(reopenAfterRegistration ? status : action);
            Assert.That(status.text, Is.EqualTo("已过期"));
            Assert.That(root.Q("workbench-problems").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(list.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(root.Q("workbench-result-recheck").style.display.value, Is.EqualTo(DisplayStyle.Flex));

            string ImportText(string name)
            {
                var path = _root + "/" + name;
                File.WriteAllText(path, "panel");
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                return AssetDatabase.AssetPathToGUID(path);
            }
        }

        private void RegisterMissingAssets(int count)
        {
            // 直接登记不存在的 GUID，避免删除真实资产时 Addressables 自动移除登记。
            var group = _settings.DefaultGroup;
            for (int i = 1; i <= count; i++)
            {
                var entry = _settings.CreateOrMoveEntry(Guid.NewGuid().ToString("N"), group, postEvent: false);
                _settings.MoveEntry(entry, group, readOnly: false, postEvent: false);
                entry.SetAddress($"UI/Archive/Panel_{i:00}", postEvent: false);
            }
            SaveConfiguration();
        }

        [UnityTest]
        public IEnumerator SkippedBuildInspectionCannotPublishSuccessOrReuseAnotherSettingsResult()
        {
            yield return OpenDelivery();
            var root = _window.rootVisualElement;
            Submit(root.Q<Button>("workbench-delivery-recheck"));
            var status = root.Q<Button>("workbench-validation-status");
            Assert.That(status.text, Is.EqualTo("配置通过"));

            AssetDatabase.CreateFolder(_root, "OtherSettings");
            var other = AddressableAssetSettings.Create(_root + "/OtherSettings", "Settings", true, true);
            Selection.activeObject = other;
            ResourceWorkbenchWindow.OpenWorkbench();
            SelectPage(root, "delivery");
            Submit(root.Q<Button>("workbench-delivery-recheck"));
            Assert.That(CheckDetail(root, "ProjectSettings"), Does.Contain("受阻"));
            Assert.That(CheckDetail(root, "Configuration"), Is.EqualTo("待检查"));
            Assert.That(status.text, Is.EqualTo("未检查"));
            Assert.That(status.enabledSelf, Is.False);
            Assert.That(root.Q("workbench-problems").style.display.value, Is.EqualTo(DisplayStyle.None));
        }

        [UnityTest]
        public IEnumerator FallbackDefaultGroupCheckNavigatesToTheGroupInAuthoring()
        {
            var fallback = _settings.DefaultGroup;
            var settingsPath = AssetDatabase.GetAssetPath(_settings);
            var before = File.ReadAllBytes(settingsPath);
            SetDefaultGroupId(string.Empty);
            yield return OpenDelivery();

            var root = _window.rootVisualElement;
            Submit(root.Q<Button>("workbench-delivery-recheck"));
            Assert.That(CheckDetail(root, "DefaultGroup"), Does.Contain("受阻"));
            Assert.That(CheckDetail(root, "Configuration"), Does.Contain("配置检查通过"));
            Assert.That(root.Q<Button>("workbench-build-locate-Configuration"), Is.Null);
            Assert.That(root.Q<Button>("workbench-full-build").enabledSelf, Is.False);
            Submit(root.Q<Button>("workbench-build-locate-DefaultGroup"));
            Assert.That(root.Q("workbench-authoring"), Is.Not.Null);
            Assert.That(root.Q<Label>("group-policy-title").text, Is.EqualTo(fallback.Name));
            Assert.That(root.Q<Button>("group-policy-set-default"), Is.Not.Null);
            var feedback = root.Q<HelpBox>("workbench-feedback");
            Assert.That(feedback.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(feedback.text, Does.Contain("设为默认分组"));
            // 默认分组本身仍受阻。共享的配置检查结果更新顶栏，不能弹出通过面板盖住分组操作指引。
            Assert.That(root.Q<Button>("workbench-validation-status").text, Is.EqualTo("配置通过"));
            Assert.That(root.Q("workbench-problems").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(ResourceGroupLifecycleEdits.GetDefault(_settings), Is.EqualTo((fallback, true)));
            AssertDefaultGroupId(string.Empty);
            Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(before));
        }

        [UnityTest]
        public IEnumerator MissingDefaultGroupWithoutFallbackOffersCreationGuidance()
        {
            _settings.groups.Clear();
            SetDefaultGroupId(string.Empty);
            yield return OpenDelivery();

            var root = _window.rootVisualElement;
            Assert.That(CheckDetail(root, "DefaultGroup"), Does.Contain("受阻"));
            Submit(root.Q<Button>("workbench-build-locate-DefaultGroup"));
            Assert.That(root.Q("workbench-authoring"), Is.Not.Null);
            var feedback = root.Q<HelpBox>("workbench-feedback");
            Assert.That(feedback.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(feedback.text, Does.Contain("新建可写标准分组").And.Contain("设为默认分组"));
            Assert.That(_settings.groups, Is.Empty);
            AssertDefaultGroupId(string.Empty);
        }

        [UnityTest]
        public IEnumerator DefaultGroupBlockAndConfigurationErrorsHaveIndependentActions()
        {
            var fallback = _settings.DefaultGroup;
            _settings.DisableCatalogUpdateOnStartup = false;
            SaveConfiguration();
            var settingsPath = AssetDatabase.GetAssetPath(_settings);
            var before = File.ReadAllBytes(settingsPath);
            SetDefaultGroupId("obsolete-default-group");
            yield return OpenDelivery();

            var root = _window.rootVisualElement;
            Submit(root.Q<Button>("workbench-delivery-recheck"));
            Assert.That(CheckDetail(root, "DefaultGroup"), Does.Contain("受阻"));
            Assert.That(CheckDetail(root, "Configuration"), Does.Contain("发现 1 项错误"));

            var defaultAction = root.Q<Button>("workbench-build-locate-DefaultGroup");
            var configurationAction = root.Q<Button>("workbench-build-locate-Configuration");
            Assert.That(defaultAction.text, Is.EqualTo("前往资源编排"));
            Assert.That(configurationAction.text, Is.EqualTo("查看问题"));
            Submit(defaultAction);
            Assert.That(root.Q<Label>("group-policy-title").text, Is.EqualTo(fallback.Name));

            yield return OpenDelivery();
            Submit(root.Q<Button>("workbench-delivery-recheck"));
            Submit(root.Q<Button>("workbench-build-locate-Configuration"));
            Assert.That(root.Q("workbench-delivery-preflight"), Is.Not.Null);
            Assert.That(root.Q<Label>("workbench-result-message").text, Is.EqualTo("配置检查发现 1 个错误"));
            var issue = root.Q<Foldout>("workbench-issue");
            Assert.That(issue.text, Does.Contain("启动时仍会自动检查 Catalog 更新"));
            issue.value = true;
            Assert.That(issue.Q<Label>(className: "yl-issue-detail").text, Does.Contain("Only update catalogs manually"));
            Selection.activeObject = fallback;
            Submit(issue.Query<Button>().ToList().Single(button => button.text == "在项目中选中 Settings"));
            Assert.That(Selection.activeObject, Is.SameAs(_settings));
            Assert.That(root.Q("workbench-problems").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(ResourceGroupLifecycleEdits.GetDefault(_settings), Is.EqualTo((fallback, true)));
            AssertDefaultGroupId("obsolete-default-group");
            Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(before));
        }

        [UnityTest]
        public IEnumerator ReadOnlyExtensionAdvisoriesAreVisibleInBothBuildAreasAndDoNotBlockConfirmation()
        {
            var previousScene = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            try
            {
                Assert.That(EditorSceneManager.SaveScene(scene, _root + "/ExtensionProbe.unity"), Is.True);
                Assert.That(_settings.DisableCatalogUpdateOnStartup, Is.True);
                _settings.BuildRemoteCatalog = false;
                SaveConfiguration();
                yield return OpenDelivery();
                var root = _window.rootVisualElement;
                AssertDeliveryOrder(root, hasExtension: false);
                Assert.That(root.Q("workbench-delivery-build-notices"), Is.Null);
                var status = root.Q("workbench-delivery-controlled").Q<Label>(className: "yl-delivery-check-detail");
                Assert.That(status.text, Is.EqualTo("仅手动检查 · 远端 Catalog 关闭"));

                _settings.BuildRemoteCatalog = true;
                EditorUtility.SetDirty(_settings);
                SaveConfiguration();
                Assert.That(EditorUtility.IsDirty(_settings), Is.False);
                _probeSettingsPath = AssetDatabase.GetAssetPath(_settings);
                var settingsBytes = File.ReadAllBytes(_probeSettingsPath);
                var settingsMetaBytes = File.ReadAllBytes(_probeSettingsPath + ".meta");
                Submit(root.Q<Button>("workbench-delivery-recheck"));
                AssertDeliveryOrder(root, hasExtension: true);
                Assert.That(status.text, Is.EqualTo("仅手动检查 · 远端 Catalog 开启"));

                var card = root.Q("workbench-delivery-extension");
                Assert.That(card.Q<Label>(className: "yl-card-title").text, Is.EqualTo("工作台测试扩展"));
                var rows = card.Query("workbench-delivery-extension-row").ToList();
                Assert.That(rows.Count, Is.EqualTo(3));
                Assert.That(rows[0].Q(className: "yl-delivery-dot-blocked"), Is.Not.Null);
                Assert.That(rows[0].Q<Label>(className: "yl-delivery-check-detail").text, Is.EqualTo("只读定位探针"));
                Assert.That(rows[1].Q<Button>("workbench-delivery-extension-locate"), Is.Null);

                var locate = rows[0].Q<Button>("workbench-delivery-extension-locate");
                var detail = rows[0].Q<Label>(className: "yl-delivery-check-detail");
                var peer = rows[1].Q<Label>(className: "yl-delivery-check-detail");
                var originalText = detail.text;
                var originalWidth = root.style.width;
                detail.text = "第一行检查结果\n第二行说明\n第三行处理建议";
                root.style.width = 1280;
                yield return WaitFor(() => root.layout.width >= 1279 && detail.layout.height > locate.layout.height);
                Assert.That(detail.worldBound.xMin, Is.EqualTo(peer.worldBound.xMin).Within(1));
                Assert.That(locate.worldBound.center.y, Is.EqualTo(detail.worldBound.center.y).Within(1));
                root.style.width = 540;
                yield return WaitFor(() => root.layout.width <= 541 && locate.worldBound.yMin >= detail.worldBound.yMax);
                Assert.That(detail.worldBound.xMin, Is.EqualTo(peer.worldBound.xMin).Within(1));
                Assert.That(locate.worldBound.xMax, Is.EqualTo(detail.worldBound.xMax).Within(1));
                detail.text = originalText;
                root.style.width = originalWidth;

                var expectedGroup = _settings.DefaultGroup;
                Submit(locate);
                Assert.That(Selection.activeObject, Is.SameAs(expectedGroup));
                var ordinaryNotice = root.Q("workbench-delivery-full").Q("workbench-delivery-build-notice");
                Assert.That(ordinaryNotice.Q<Label>().text, Does.Contain(ProbeWarning));
                var updateNotice = root.Q("workbench-delivery-update").Q("workbench-delivery-build-notice");
                Assert.That(updateNotice.Q<Label>().text, Is.EqualTo(ordinaryNotice.Q<Label>().text));

                var archive = Path.GetFullPath(_root + "/UnwrittenState.bin");
                root.Q<TextField>("workbench-full-path").value = archive;
                var build = root.Q<Button>("workbench-full-build");
                Assert.That(build.enabledInHierarchy, Is.True, Rows(root));
                Submit(build);
                var dialog = root.Q("workbench-build-confirmation");
                Assert.That(dialog, Is.Not.Null, Rows(root));
                var dialogNotice = dialog.Q("workbench-delivery-build-notice");
                Assert.That(dialogNotice.Q<Label>().text, Is.EqualTo(ordinaryNotice.Q<Label>().text));
                var values = dialog.Query<Label>(className: "yl-delivery-fact-value").ToList();
                yield return WaitFor(() => values.Count == 4 && values.All(value => value.layout.width > 0));
                Assert.That(values.Max(value => value.worldBound.xMin) - values.Min(value => value.worldBound.xMin),
                    Is.LessThanOrEqualTo(1));
                _window.position = new Rect(40, 40, 540, 360);
                yield return WaitFor(() => root.layout.width <= 541 && root.layout.height <= 361 &&
                    dialogNotice.layout.height > 0);
                AssertFixedBuildNotice(dialog, dialogNotice);
                var notices = dialog.Query("workbench-delivery-build-notice").ToList();
                Assert.That(notices.Count, Is.EqualTo(2));
                Assert.That(notices[1].Q<Label>().text, Does.Contain("请核对历史版本"));
                AssertFixedBuildNotice(dialog, notices[1]);
                AssertFixedBuildNotice(dialog, dialog.Q("workbench-build-impact"));
                Submit(dialog.Q<Button>("workbench-build-cancel"));
                var viewport = build.GetFirstAncestorOfType<ScrollView>().contentViewport;
                var result = root.Q<Label>("workbench-full-message");
                yield return WaitFor(() => result.layout.height > 0 && result.worldBound.yMax <= viewport.worldBound.yMax + 1 &&
                    build.worldBound.yMin >= viewport.worldBound.yMin - 1);
                Assert.That(result.text, Does.Contain("已取消"));

                _showOtherNotice = true;
                Submit(root.Q<Button>("workbench-delivery-recheck"));
                Submit(build);
                var combined = root.Q("workbench-build-confirmation");
                var warnings = combined.Query("workbench-delivery-build-notice").ToList();
                Assert.That(warnings.Count, Is.EqualTo(3), "不同来源的提醒与原文都应保留。");
                yield return WaitFor(() => warnings.All(row => row.layout.height > 0));
                var first = warnings.Single(row => row.Q<Label>().text.Contains(ProbeWarning));
                var other = warnings.Single(row => row.Q<Label>().text.Contains("独立交付提醒"));
                AssertFixedBuildNotice(combined, first);
                AssertFixedBuildNotice(combined, other);
                Assert.That(combined.Q<Button>("workbench-build-confirm").enabledInHierarchy, Is.True);
                Submit(combined.Q<Button>("workbench-build-cancel"));
                _showOtherNotice = false;
                _shouldFailProbe = true;
                Submit(root.Q<Button>("workbench-delivery-recheck"));
                AssertDeliveryOrder(root, hasExtension: true);
                var failedCard = root.Q("workbench-delivery-extension");
                Assert.That(failedCard.Q<Label>(className: "yl-card-title").text, Is.EqualTo("扩展报告暂不可用"));
                Assert.That(failedCard.Q("workbench-delivery-extension-row"), Is.Null);
                Assert.That(root.Q("workbench-delivery-build-notices"), Is.Null);
                Assert.That(build.enabledInHierarchy, Is.True, Rows(root));

                Assert.That(EditorUtility.IsDirty(_settings), Is.False);
                Assert.That(File.ReadAllBytes(_probeSettingsPath), Is.EqualTo(settingsBytes));
                Assert.That(File.ReadAllBytes(_probeSettingsPath + ".meta"), Is.EqualTo(settingsMetaBytes));
                Assert.That(File.Exists(archive), Is.False);

                _probeSettingsPath = null;
                Submit(root.Q<Button>("workbench-delivery-recheck"));
                AssertDeliveryOrder(root, hasExtension: false);
            }
            finally
            {
                _showOtherNotice = false;
                _shouldFailProbe = false;
                _probeSettingsPath = null;
                if (scene.IsValid() && scene.isLoaded)
                {
                    EditorSceneManager.CloseScene(scene, true);
                }
                if (previousScene.IsValid() && previousScene.isLoaded)
                {
                    SceneManager.SetActiveScene(previousScene);
                }
            }
        }

        private static void AssertDeliveryOrder(VisualElement root, bool hasExtension)
        {
            var constants = root.Q("workbench-delivery-constants");
            Assert.That(constants.parent.Children().Select(child => child.name), Is.EqualTo(new[]
            {
                "workbench-delivery-preflight",
                "workbench-delivery-extension-slot",
                "workbench-delivery-content",
                "workbench-delivery-receipt",
                "workbench-delivery-constants"
            }));
            var extension = root.Q("workbench-delivery-extension-slot");
            Assert.That(extension.style.display.value, Is.EqualTo(hasExtension ? DisplayStyle.Flex : DisplayStyle.None));
            Assert.That(extension.childCount, Is.EqualTo(hasExtension ? 1 : 0));
            Assert.That(root.Q("workbench-delivery-content").Children().Select(child => child.name), Is.EqualTo(new[]
            {
                "workbench-delivery-full",
                "workbench-delivery-update"
            }));
        }

        [UnityTest]
        public IEnumerator ExtensionReportFollowsTwoUnsavedInspectorSchemaEditsWithoutLeavingDelivery()
        {
            var schema = _settings.DefaultGroup.GetSchema<BundledAssetGroupSchema>();
            var path = AssetDatabase.GetAssetPath(schema);
            var assetBytes = File.ReadAllBytes(path);
            var metaBytes = File.ReadAllBytes(path + ".meta");
            _probeSettingsPath = AssetDatabase.GetAssetPath(_settings);
            try
            {
                yield return OpenDelivery();
                var root = _window.rootVisualElement;
                var preflight = root.Q("workbench-delivery-preflight");
                using var data = new SerializedObject(schema);
                var compression = data.FindProperty("m_Compression");
                var original = compression.intValue;
                Assert.That(CompressionReportValue(root), Is.EqualTo(original.ToString()));

                for (var offset = 1; offset <= 2; offset++)
                {
                    data.Update();
                    var next = (original + offset) % 3;
                    compression.intValue = next;
                    // 与 Inspector 的记录路径一致，不发送 Addressables 通知，也不保存资产。
                    Assert.That(data.ApplyModifiedProperties(), Is.True);
                    yield return WaitFor(() => CompressionReportValue(root) == next.ToString());
                    Assert.That(root.Q("workbench-delivery-preflight"), Is.SameAs(preflight));
                    Assert.That(EditorUtility.IsDirty(schema), Is.True);
                    Assert.That(File.ReadAllBytes(path), Is.EqualTo(assetBytes));
                    Assert.That(File.ReadAllBytes(path + ".meta"), Is.EqualTo(metaBytes));
                }
            }
            finally
            {
                _probeSettingsPath = null;
                Undo.ClearUndo(schema);
            }
        }

        private static string CompressionReportValue(VisualElement root) =>
            root.Query("workbench-delivery-extension-row").ToList()
                .FirstOrDefault(row => row.Q<Label>(className: "yl-delivery-check-title")?.text == ProbeCompression)
                ?.Q<Label>(className: "yl-delivery-check-detail").text;

        private static void AssertFixedBuildNotice(VisualElement dialog, VisualElement notice)
        {
            var scroll = dialog.Q<ScrollView>(className: "yl-entry-edit-scroll");
            var confirm = dialog.Q<Button>("workbench-build-confirm");
            Assert.That(notice, Is.Not.Null);
            Assert.That(scroll.Contains(notice), Is.False, notice.name);
            Assert.That(notice.worldBound.height, Is.GreaterThan(0), notice.name);
            Assert.That(notice.worldBound.yMin, Is.GreaterThanOrEqualTo(dialog.worldBound.yMin));
            Assert.That(notice.worldBound.yMax, Is.LessThanOrEqualTo(confirm.worldBound.yMin));
            Assert.That(dialog.worldBound.Contains(confirm.worldBound.center), Is.True);
        }

        [UnityTest]
        public IEnumerator ConfirmationShowsDisabledLayoutOnlyWhenNeededWithoutChangingThePreference()
        {
            var original = ProjectConfigData.GenerateBuildLayout;
            try
            {
                yield return OpenDelivery();
                var root = _window.rootVisualElement;
                _window.position = new Rect(40, 40, 540, 360);
                root.Q<TextField>("workbench-full-path").value = _root + "/Layout.bin";
                foreach (var enabled in new[] { false, true })
                {
                    ProjectConfigData.GenerateBuildLayout = enabled;
                    Submit(root.Q<Button>("workbench-full-build"));
                    var dialog = root.Q("workbench-build-confirmation");
                    Assert.That(dialog, Is.Not.Null, Rows(root));
                    var link = dialog.Q<Button>("workbench-open-layout-preferences");
                    Assert.That(link != null, Is.EqualTo(!enabled));
                    if (!enabled)
                    {
                        Assert.That(link.enabledInHierarchy, Is.True);
                        yield return WaitFor(() => link.layout.width > 0 && link.GetFirstAncestorOfType<ScrollView>()
                            .contentViewport.worldBound.Contains(link.worldBound.center));
                        Assert.That(dialog.Query<Label>().ToList().Any(label => label.text.Contains("未开启构建报告")), Is.True);
                    }
                    var confirm = dialog.Q<Button>("workbench-build-confirm");
                    yield return WaitFor(() => confirm.layout.height > 0);
                    Assert.That(confirm.enabledInHierarchy, Is.True);
                    AssertFixedBuildNotice(dialog, dialog.Q("workbench-build-impact"));
                    Submit(dialog.Q<Button>("workbench-build-cancel"));
                    Assert.That(ProjectConfigData.GenerateBuildLayout, Is.EqualTo(enabled));
                }
            }
            finally
            {
                ProjectConfigData.GenerateBuildLayout = original;
            }
        }

        [UnityTest]
        public IEnumerator PreviousFullArchiveIsFlaggedBeforeConfirmationAndANewPathUnblocksBuild()
        {
            yield return OpenDelivery();
            var root = _window.rootVisualElement;
            var field = root.Q<TextField>("workbench-full-path");
            var build = root.Q<Button>("workbench-full-build");
            var status = root.Q<Label>("workbench-full-availability");
            var previous = _root + "/Existing.bin";
            File.WriteAllText(previous, "previous");
            field.value = previous;
            _window.RecordBuildReceipt(_settings, CreateReceipt(Path.GetFullPath(previous)), DateTimeOffset.Now);
            Assert.That(build.enabledSelf, Is.False);
            Assert.That(status.text, Does.Contain("新").And.Contain("归档"));
            Assert.That(field.value, Is.EqualTo(previous));
            var update = CreateReceipt(Path.GetFullPath(_root + "/Input.bin"));
            update.IsContentUpdate = true;
            _window.RecordBuildReceipt(_settings, update, DateTimeOffset.Now);
            Assert.That(build.enabledSelf, Is.False, "更新回执不改变已使用的全量归档。");
            field.value = _root + "/Next.bin";
            Assert.That(build.enabledSelf, Is.True);
            Assert.That(status.text, Is.Empty);
            field.value = Path.GetFullPath(previous);
            Assert.That(build.enabledSelf, Is.False);
            Assert.That(File.ReadAllText(previous), Is.EqualTo("previous"));
            File.Delete(previous);
            yield return WaitFor(() => build.enabledSelf && status.text.Length == 0, () => Rows(root));
        }

        [UnityTest]
        public IEnumerator EscapeAfterClickingTheBuildBackdropCancelsAndRestoresTheTrigger()
        {
            yield return OpenDelivery();
            _window.position = new Rect(40, 40, 1100, 740);
            _window.Focus();
            var root = _window.rootVisualElement;
            var archive = Path.GetFullPath(Path.Combine(_root, "EscapeConfirmation.bin"));
            var field = root.Q<TextField>("workbench-full-path");
            field.value = archive;
            var trigger = root.Q<Button>("workbench-full-build");
            var settingsBytes = File.ReadAllBytes(AssetDatabase.GetAssetPath(_settings));
            yield return WaitFor(() => trigger.enabledInHierarchy, () => Rows(root));
            Submit(trigger);
            var dialog = root.Q("workbench-build-confirmation");
            Assert.That(dialog, Is.Not.Null);
            var cancel = dialog.Q<Button>("workbench-build-cancel");
            yield return WaitFor(() => dialog.layout.width > 0 && root.focusController.focusedElement == cancel);

            var overlay = dialog.parent;
            var point = overlay.worldBound.min + new Vector2(2f, 2f);
            Assert.That(dialog.worldBound.Contains(point), Is.False);
            var hit = root.panel.Pick(point);
            Assert.That(hit == overlay || overlay.Contains(hit), Is.True);
            _window.SendEvent(new Event { type = EventType.MouseDown, button = 0, clickCount = 1, mousePosition = point });
            _window.SendEvent(new Event { type = EventType.MouseUp, button = 0, clickCount = 1, mousePosition = point });
            Assert.That(root.Q("workbench-build-confirmation"), Is.SameAs(dialog));
            Assert.That(YLEditorInteraction.IsPointer(overlay), Is.True);
            _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Escape, character = '\u001b' });
            yield return WaitFor(() => root.Q("workbench-build-confirmation") == null && root.focusController.focusedElement == trigger);
            Assert.That(YLEditorInteraction.IsKeyboard(trigger), Is.True);
            var canceled = root.Q<Label>("workbench-full-message");
            Assert.That(canceled.text, Does.Contain("已取消"));
            Assert.That(canceled.ClassListContains("yl-delivery-message-error"), Is.False);
            Assert.That(canceled.ClassListContains("yl-delivery-message-success"), Is.False);
            Assert.That(field.value, Is.EqualTo(archive));
            Assert.That(File.Exists(archive), Is.False);
            Assert.That(File.ReadAllBytes(AssetDatabase.GetAssetPath(_settings)), Is.EqualTo(settingsBytes));
        }

        [UnityTest]
        public IEnumerator BuildConfirmationCanBeCanceledAndRechecksDirtyScenesBeforeWriting()
        {
            var previousScene = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            var scenePath = _root + "/Authoring.unity";
            try
            {
                Assert.That(EditorSceneManager.SaveScene(scene, scenePath), Is.True);
                yield return OpenDelivery();
                var root = _window.rootVisualElement;
                var archive = Path.GetFullPath(_root + "/ContentState.bin");
                var settingsPath = AssetDatabase.GetAssetPath(_settings);
                var settingsBefore = File.ReadAllBytes(settingsPath);
                var before = File.ReadAllBytes(scenePath);
                var validate = root.Q<Button>("workbench-delivery-recheck");
                var field = root.Q<TextField>("workbench-full-path");
                var start = root.Q<Button>("workbench-full-build");
                field.value = archive;
                _window.RecordBuildReceipt(_settings, CreateReceipt(archive), DateTimeOffset.Now);
                var history = root.Q("workbench-delivery-report");
                Assert.That(history, Is.Not.Null);
                Submit(validate);
                Assert.That(CheckDetail(root, "Configuration"), Does.Contain("配置检查通过"));
                _settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, null, true, false);
                yield return WaitFor(() => CheckDetail(root, "Configuration").Contains("已过期"));

                root.AddToClassList("yl-focus-keyboard");
                Submit(start);
                var dialog = root.Q("workbench-build-confirmation");
                Assert.That(dialog, Is.Not.Null, Rows(root));
                Assert.That(root.Q<Button>("workbench-validation-status").text, Is.EqualTo("配置通过"));
                Assert.That(CheckDetail(root, "Configuration"), Does.Contain("配置检查通过"));
                Assert.That(dialog.Query<Label>().ToList().Any(label => label.text == archive), Is.True);
                Submit(dialog.Q<Button>("workbench-build-cancel"));
                Assert.That(root.Q("workbench-build-confirmation"), Is.Null);
                Assert.That(root.focusController.focusedElement, Is.SameAs(start));
                Assert.That(field.value, Is.EqualTo(archive));
                Assert.That(File.Exists(archive), Is.False);
                Assert.That(root.Q<Label>("workbench-full-message").text, Does.Contain("已取消"));
                Assert.That(root.Q("workbench-delivery-report"), Is.SameAs(history));

                Submit(start);
                dialog = root.Q("workbench-build-confirmation");
                Assert.That(dialog, Is.Not.Null, Rows(root));
                var confirm = dialog.Q<Button>("workbench-build-confirm");
                yield return FocusForInput(confirm);
                Submit(confirm);
                var buildStatus = root.Q<Label>("workbench-full-message");
                var heading = root.Q<Label>("workbench-full-build-heading");
                Assert.That(buildStatus.text, Does.Contain("正在构建"));
                Assert.That(start.enabledSelf, Is.False);
                Assert.That(heading.tabIndex, Is.EqualTo(-1));
                Assert.That(root.focusController.focusedElement, Is.SameAs(heading));
                Assert.That(root.Q("workbench-build-confirmation"), Is.Null);
                EditorSceneManager.MarkSceneDirty(scene);
                yield return WaitFor(() => buildStatus.text.Contains("构建条件已变化"));
                Assert.That(root.focusController.focusedElement, Is.SameAs(heading));
                Assert.That(CheckDetail(root, "ScenesSaved"), Does.Contain("受阻").And.Contain("Authoring"));
                Assert.That(root.Q<Label>("workbench-update-message").text, Is.Empty);
                Assert.That(root.Q("workbench-delivery-report"), Is.SameAs(history));
                Assert.That(scene.isDirty, Is.True);
                Assert.That(File.ReadAllBytes(scenePath), Is.EqualTo(before));
                Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(settingsBefore));
                Assert.That(File.Exists(archive) || File.Exists(archive + ".meta"), Is.False);
            }
            finally
            {
                if (scene.IsValid() && scene.isLoaded)
                {
                    EditorSceneManager.CloseScene(scene, true);
                }
                if (previousScene.IsValid() && previousScene.isLoaded && SceneManager.GetActiveScene() != previousScene)
                {
                    SceneManager.SetActiveScene(previousScene);
                }
            }
        }

        [UnityTest]
        public IEnumerator ReplacingAConfirmedArchiveAtTheSamePathRequiresNewConfirmation()
        {
            _settings.BuildRemoteCatalog = true;
            SaveConfiguration();
            yield return OpenDelivery();

            var root = _window.rootVisualElement;
            var archive = Path.GetFullPath(Path.Combine("Temp", Path.GetFileName(_root) + "-UpdateState.bin"));
            File.WriteAllBytes(archive, new byte[] { 1, 2, 3, 4 });
            try
            {
                var time = File.GetLastWriteTimeUtc(archive);
                root.Q<TextField>("workbench-full-path").value = Path.GetFullPath(_root + "/NewState.bin");
                root.Q<TextField>("workbench-update-path").value = archive;
                var full = root.Q<Button>("workbench-full-build");
                var update = root.Q<Button>("workbench-update-build");
                Assert.That(full.enabledSelf, Is.True, Rows(root));
                Assert.That(update.enabledSelf, Is.True, Rows(root));
                Submit(update);
                var dialog = root.Q("workbench-build-confirmation");
                Assert.That(dialog, Is.Not.Null, Rows(root));
                Assert.That(dialog.Query<Label>().ToList().Any(label => label.text == archive), Is.True);

                var replacement = new byte[] { 1, 2, 3, 5 };
                root.AddToClassList("yl-focus-keyboard");
                var confirm = dialog.Q<Button>("workbench-build-confirm");
                yield return FocusForInput(confirm);
                Submit(confirm);

                var buildStatus = root.Q<Label>("workbench-update-message");
                Assert.That(buildStatus.text, Does.Contain("正在构建"));
                Assert.That(full.enabledSelf, Is.False);
                Assert.That(update.enabledSelf, Is.False);
                Assert.That(root.focusController.focusedElement, Is.SameAs(root.Q<Label>("workbench-update-build-heading")));
                File.WriteAllBytes(archive, replacement);
                File.SetLastWriteTimeUtc(archive, time);
                Assert.That(root.Q("workbench-build-confirmation"), Is.Null);
                yield return WaitFor(() => buildStatus.text.Contains("确认后归档内容已变化"), () => buildStatus.text);
                Assert.That(full.enabledSelf, Is.True, Rows(root));
                Assert.That(update.enabledSelf, Is.True, Rows(root));
                Assert.That(root.focusController.focusedElement, Is.SameAs(update));
                Assert.That(root.Q<Label>("workbench-full-message").text, Is.Empty);
                Assert.That(root.Q("workbench-delivery-report"), Is.Null);
                Assert.That(File.ReadAllBytes(archive), Is.EqualTo(replacement));
            }
            finally
            {
                File.Delete(archive);
            }
        }

        [UnityTest]
        public IEnumerator SameNameBuilderReplacementInTheConfirmedSlotRequiresNewConfirmation() =>
            RejectChangedConfirmation(replaceBuilder: true);

        [UnityTest]
        public IEnumerator ModificationBeforeDeferredRefreshRequiresNewConfirmation() =>
            RejectChangedConfirmation(replaceBuilder: false);

        [UnityTest]
        public IEnumerator SavedAddressChangeBeforeDeferredBuildRequiresNewConfirmationWithoutAnEvent() =>
            RejectChangedConfirmation(replaceBuilder: false, silentChange: true);

        private IEnumerator RejectChangedConfirmation(bool replaceBuilder, bool silentChange = false)
        {
            var asset = _root + "/confirmed-entry.txt";
            File.WriteAllText(asset, "confirmed build");
            AssetDatabase.ImportAsset(asset, ImportAssetOptions.ForceSynchronousImport);
            var entry = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(asset), _settings.DefaultGroup, postEvent: false);
            entry.SetAddress("before-confirmation", false);
            _settings.BuildRemoteCatalog = false;
            SaveConfiguration();
            var index = _settings.ActivePlayerDataBuilderIndex;
            var original = _settings.DataBuilders[index];
            var replacement = Object.Instantiate(original);
            replacement.name = original.name;
            AssetDatabase.CreateFolder(_root, "Replacement");
            AssetDatabase.CreateAsset(replacement, _root + "/Replacement/" + original.name + ".asset");
            Assert.That(replacement.name, Is.EqualTo(original.name));
            Assert.That(replacement, Is.Not.SameAs(original));
            yield return OpenDelivery();
            yield return null;

            var root = _window.rootVisualElement;
            var archive = Path.GetFullPath(_root + "/StaleConfirmation.bin");
            root.Q<TextField>("workbench-full-path").value = archive;
            var completed = 0;
            BuildScript.buildCompleted += CountBuild;
            try
            {
                Submit(root.Q<Button>("workbench-full-build"));
                if (silentChange)
                {
                    // 与 RunBuild 进入同一轮 delayCall，先保存合法的不同地址，来不及收到项目变更通知。
                    EditorApplication.delayCall += QueueAddressChange;
                }
                Submit(root.Q<Button>("workbench-build-confirm"));
                var status = root.Q<Label>("workbench-full-message");
                Assert.That(status.text, Does.Contain("正在构建"), Rows(root));
                if (replaceBuilder)
                {
                    _settings.DataBuilders[index] = replacement;
                    Assert.That(_settings.ActivePlayerDataBuilderIndex, Is.EqualTo(index));
                    Assert.That(ResourceEditorOperations.InspectBuild(_settings).Builder, Is.SameAs(replacement));
                }
                else if (!silentChange)
                {
                    // 让构建回调先排队，配置通知触发的下一轮界面刷新排在它之后。
                    EditorApplication.delayCall += ChangeConfiguration;
                }
                yield return WaitForDeferredBuild();
                if (!replaceBuilder)
                {
                    Assert.That(entry.address, Is.EqualTo("after-confirmation"));
                }
                Assert.That(completed, Is.Zero, status.text);
                Assert.That(File.Exists(archive), Is.False);
                Assert.That(status.text, Does.Contain("重新确认"), status.text);
                Assert.That(root.Q("workbench-delivery-report"), Is.Null);
            }
            finally
            {
                EditorApplication.delayCall -= QueueAddressChange;
                EditorApplication.delayCall -= ChangeConfiguration;
                BuildScript.buildCompleted -= CountBuild;
                _settings.DataBuilders[index] = original;
            }

            void QueueAddressChange() => EditorApplication.delayCall += ChangeConfiguration;

            void ChangeConfiguration()
            {
                entry.SetAddress("after-confirmation", false);
                SaveConfiguration();
                if (!silentChange)
                {
                    _settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, null, true, false);
                }
            }

            void CountBuild(AddressableAssetBuildResult result)
            {
                if (result is AddressablesPlayerBuildResult)
                {
                    completed++;
                }
            }
        }

        [UnityTest]
        public IEnumerator ConfirmedBuildRunsOnceWhenNavigatingAwayAndLeavesAReceipt()
        {
            var asset = _root + "/build-entry.txt";
            File.WriteAllText(asset, "workbench build");
            AssetDatabase.ImportAsset(asset, ImportAssetOptions.ForceSynchronousImport);
            var entry = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(asset), _settings.DefaultGroup, postEvent: false);
            entry.SetAddress("workbench/build-entry", false);
            _settings.BuildRemoteCatalog = false;
            SaveConfiguration();
            yield return OpenDelivery();
            yield return null;

            var root = _window.rootVisualElement;
            var archive = Path.GetFullPath(_root + "/ContentState.bin");
            root.Q<TextField>("workbench-full-path").value = archive;
            var full = root.Q<Button>("workbench-full-build");
            Assert.That(full.enabledSelf, Is.True, Rows(root));
            int buildsCompleted = 0;
            bool generate = ProjectConfigData.GenerateBuildLayout;
            var reports = ProjectConfigData.BuildReportFilePaths.ToArray();
            string createdPath = null;
            BuildScript.buildCompleted += CountBuild;
            try
            {
                ProjectConfigData.GenerateBuildLayout = true;
                Submit(full);
                Submit(root.Q<Button>("workbench-build-confirm"));
                Assert.That(root.Q<Label>("workbench-full-message").text, Does.Contain("正在构建"));
                Assert.That(full.enabledSelf, Is.False);
                Submit(full);
                Assert.That(root.Q("workbench-build-confirmation"), Is.Null);
                Assert.That(buildsCompleted, Is.Zero);
                SelectPage(root, "diagnostics");
                Assert.That(root.Q("workbench-diagnostics"), Is.Not.Null);
                Assert.That(root.Q("workbench-delivery-preflight"), Is.Null);
                yield return WaitFor(() => File.Exists(archive),
                    () => "The build did not archive its state after leaving Delivery.");
                Assert.That(root.Q("workbench-diagnostics"), Is.Not.Null);

                SelectPage(root, "delivery");
                yield return WaitFor(() => root.Q("workbench-delivery-report") != null);
                var receipt = root.Q("workbench-delivery-report");
                Assert.That(receipt.Query<Label>().ToList().Select(label => label.text),
                    Does.Contain("普通全量构建").And.Contain(archive));
                var status = root.Q<Label>("workbench-full-message");
                Assert.That(status.text, Is.EqualTo("已构建并归档。"));
                Assert.That(status.ClassListContains("yl-delivery-message-success"), Is.True);
                yield return WaitForDeferredBuild();
                Assert.That(buildsCompleted, Is.EqualTo(1));
                Assert.That(root.Q<Button>("workbench-open-analysis"), Is.Not.Null,
                    root.Q<Label>("workbench-analysis-notice")?.text);
                // 必须既有已关联的工作台回执，又能在原位置找到构建完成时唯一追加的记录。
                var current = ProjectConfigData.BuildReportFilePaths;
                if (createdPath != null && current.SequenceEqual(reports.Append(createdPath)))
                {
                    ProjectConfigData.RemoveBuildReportFilePathAtIndex(reports.Length);
                }
            }
            finally
            {
                BuildScript.buildCompleted -= CountBuild;
                ProjectConfigData.GenerateBuildLayout = generate;
            }

            void CountBuild(AddressableAssetBuildResult result)
            {
                if (result is AddressablesPlayerBuildResult)
                {
                    buildsCompleted++;
                    var paths = ProjectConfigData.BuildReportFilePaths;
                    if (paths.Count == reports.Length + 1 && !reports.Contains(paths[reports.Length]))
                    {
                        createdPath = paths[reports.Length];
                    }
                }
            }
        }

        [UnityTest]
        public IEnumerator ReturningToDeliveryShowsWhyTheConfirmedBuildWasBlocked()
        {
            yield return OpenDelivery();
            var root = _window.rootVisualElement;
            var archive = Path.GetFullPath(Path.Combine("Temp", Path.GetFileName(_root) + "-BlockedState.bin"));
            var existingState = new byte[] { 2, 4, 6 };
            try
            {
                root.Q<TextField>("workbench-full-path").value = archive;
                Submit(root.Q<Button>("workbench-full-build"));
                Submit(root.Q<Button>("workbench-build-confirm"));
                Assert.That(root.Q<Label>("workbench-full-message").text, Does.Contain("正在构建"));

                SelectPage(root, "diagnostics");
                Assert.That(root.Q("workbench-delivery-preflight"), Is.Null);
                File.WriteAllBytes(archive, existingState);
                yield return WaitForDeferredBuild();

                SelectPage(root, "delivery");
                var status = root.Q<Label>("workbench-full-message");
                Assert.That(status.text, Does.Contain("内容状态归档路径已占用，请选择新的路径").And.Contain(archive));
                Assert.That(status.ClassListContains("yl-delivery-message-error"), Is.True);
                Assert.That(root.Q<Label>("workbench-update-message").text, Is.Empty);
                Assert.That(root.Q("workbench-delivery-report"), Is.Null);
                Assert.That(File.ReadAllBytes(archive), Is.EqualTo(existingState));

                root.Q<TextField>("workbench-full-path").value = archive + "-new.bin";
                SelectPage(root, "overview");
                SelectPage(root, "delivery");
                Assert.That(root.Q<Label>("workbench-full-message").text, Is.Empty);
            }
            finally
            {
                File.Delete(archive);
            }
        }

        [UnityTest]
        public IEnumerator RebuildingTheWindowCancelsAConfirmedBuildBeforeItCanStart()
        {
            yield return OpenDelivery();
            var root = _window.rootVisualElement;
            var archive = Path.GetFullPath(_root + "/ContentState.bin");
            root.Q<TextField>("workbench-full-path").value = archive;
            Submit(root.Q<Button>("workbench-full-build"));
            Submit(root.Q<Button>("workbench-build-confirm"));
            Assert.That(root.Q<Label>("workbench-full-message").text, Does.Contain("正在构建"));

            _window.CreateGUI();
            yield return WaitForDeferredBuild();
            Assert.That(root.Q<TextField>("workbench-full-path").value, Is.EqualTo(archive));
            Assert.That(root.Q<Button>("workbench-full-build").enabledSelf, Is.True, Rows(root));
            Assert.That(root.Q<Label>("workbench-full-message").text, Is.Empty);
            Assert.That(root.Q("workbench-delivery-report"), Is.Null);
            Assert.That(File.Exists(archive), Is.False);
        }

        private static IEnumerator WaitForDeferredBuild()
        {
            int callbacks = 0;
            EditorApplication.delayCall += Advance;
            try
            {
                yield return WaitFor(() => callbacks == 3);
            }
            finally
            {
                EditorApplication.delayCall -= Advance;
            }
            void Advance()
            {
                callbacks++;
                if (callbacks < 3)
                {
                    EditorApplication.delayCall += Advance;
                }
            }
        }

        [UnityTest]
        public IEnumerator ReceiptsDistinguishArchiveRolesAndUseTheActualOutputDirectory()
        {
            yield return OpenDelivery();
            var target = _window.rootVisualElement.Q("workbench-delivery-receipt");
            var output = Path.GetFullPath(_root + "/runtime-settings.json");
            File.WriteAllText(output, "{}");
            var archive = Path.GetFullPath(_root + "/ContentState.bin");
            string opened = null;
            string copied = null;
            string error = null;
            foreach (bool isUpdate in new[] { false, true })
            {
                target.Clear();
                var report = new ResourceEditorBuildReport
                {
                    Result = new AddressablesPlayerBuildResult { OutputPath = output },
                    IsContentUpdate = isUpdate,
                    Target = BuildTarget.StandaloneWindows64,
                    ProfileId = "frozen-profile-id",
                    ProfileName = "构建时环境",
                    SettingsGuid = "frozen-settings-guid",
                    ContentStatePath = archive
                };
                var completedAt = DateTimeOffset.Now;
                ResourceWorkbenchWindow.AddBuildReceipt(target, report, completedAt, value => error = value,
                    value => opened = value, value => copied = value);
                var receipt = target.Q("workbench-delivery-report");
                Assert.That(receipt, Is.Not.Null);
                var details = receipt.Q<Foldout>("workbench-receipt-details");
                Assert.That(details, Is.Not.Null);
                Assert.That(details.value, Is.False);
                var summary = string.Join(" ", receipt.Query<Label>().ToList()
                    .Where(label => !details.Contains(label)).Select(label => label.text));
                Assert.That(summary, Does.Contain(isUpdate ? "输入归档" : "新建归档"));
                Assert.That(summary, Does.Contain("构建时环境").And.Contain("Windows").And.Contain("未执行上传、部署或 Player 验证")
                    .And.Not.Contain(report.ProfileId).And.Not.Contain(report.SettingsGuid)
                    .And.Not.Contain(archive).And.Not.Contain(output));
                Assert.That(details.Contains(receipt.Q<Button>("workbench-delivery-copy-report")), Is.False);
                Assert.That(details.Contains(receipt.Q<Button>("workbench-delivery-open-output")), Is.False);
                details.value = true;
                var files = details.Query<Label>().ToList().Select(label => label.text);
                Assert.That(files, Does.Contain(report.SettingsGuid).And.Contain(report.ProfileId)
                    .And.Contain(output).And.Contain(archive));
                Assert.That(receipt.Query<Label>().ToList().Select(label => label.text),
                    Does.Contain(isUpdate ? "使用的输入归档" : "本次新建归档"));
                var outputLabel = receipt.Query<Label>(className: "yl-delivery-fact-value").ToList()
                    .Single(label => label.text == output);
                Assert.That(outputLabel.selection.isSelectable, Is.True);
                Assert.That(outputLabel.tooltip, Is.Null.Or.Empty);
                details.value = false;
                Submit(receipt.Q<Button>("workbench-delivery-open-output"));
                Assert.That(opened, Is.EqualTo(Path.GetDirectoryName(output)));
                Submit(receipt.Q<Button>("workbench-delivery-copy-report"));
                var copyFeedback = _window.rootVisualElement.Q<Label>("workbench-copy-feedback");
                Assert.That(copyFeedback.text, Is.EqualTo("已复制构建回执摘要"));
                Assert.That(copyFeedback.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(receipt.Contains(copyFeedback), Is.False);
                Assert.That(copied, Does.Contain(isUpdate ? "普通内容更新" : "普通全量构建")
                    .And.Contain(completedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture))
                    .And.Contain("构建时环境").And.Contain("frozen-profile-id").And.Contain("frozen-settings-guid")
                    .And.Contain(output).And.Contain(archive).And.Contain("未执行上传、部署或 Player 验证"));
                Assert.That(error, Is.Null);
            }
            File.Delete(output);
            Submit(target.Q<Button>("workbench-delivery-open-output"));
            Assert.That(error, Does.Contain("输出已移动或删除"));
        }

        [UnityTest]
        public IEnumerator BuildActionsAndDraftsTrackEachCardAndTheSelectedSettings()
        {
            _settings.BuildRemoteCatalog = false;
            SaveConfiguration();
            yield return OpenDelivery();
            var root = _window.rootVisualElement;
            var full = Path.GetFullPath(_root + "/NewState.bin");
            var update = Path.GetFullPath(_root + "/PreviousState.bin");
            File.WriteAllBytes(update, new byte[] { 1, 2, 3 });
            Assert.That(root.Q<Button>("workbench-full-build").enabledSelf, Is.False);
            Assert.That(root.Q<Label>("workbench-full-availability").text, Does.Contain("新归档"));
            Assert.That(root.Q<TextField>("workbench-full-path").label, Does.Contain("新归档").And.Contain(".bin"));
            Assert.That(root.Q<TextField>("workbench-update-path").label, Does.Contain("历史归档").And.Contain(".bin"));
            root.Q<TextField>("workbench-update-path").value = update;
            Assert.That(root.Q<Button>("workbench-update-build").enabledSelf, Is.False);
            var availability = root.Q<Label>("workbench-update-availability");
            Assert.That(availability.text, Does.Contain("内容更新不可用").And.Contain("开启并保存远端 Catalog"));
            Assert.That(availability.ClassListContains("yl-delivery-message-error"), Is.False);
            var settingsAction = root.Q<Button>("workbench-update-settings");
            Assert.That(settingsAction, Is.Not.Null);
            yield return WaitFor(() => settingsAction.enabledInHierarchy && settingsAction.layout.height > 0);

            root.Q<TextField>("workbench-full-path").value = full;
            Assert.That(root.Q<Button>("workbench-full-build").enabledSelf, Is.True, Rows(root));
            Assert.That(root.Q<Label>("workbench-full-availability").text, Is.Empty);
            Assert.That(root.Q<Button>("workbench-update-build").enabledSelf, Is.False);
            _settings.BuildRemoteCatalog = true;
            EditorUtility.SetDirty(_settings);
            SaveConfiguration();
            yield return WaitFor(() => root.Q<Button>("workbench-update-build").enabledSelf, () => Rows(root));
            yield return WaitFor(() => settingsAction.panel == null || settingsAction.resolvedStyle.display == DisplayStyle.None ||
                settingsAction.layout.height == 0);
            Assert.That(availability.text, Is.Empty);
            var fullField = root.Q<TextField>("workbench-full-path");
            Assert.That(PathHint(fullField), Does.Contain(full));
            fullField.value = "";
            Assert.That(PathHint(fullField), Does.Not.Contain(full).And.Contain("新建"));
            Assert.That(root.Q<Button>("workbench-full-build").enabledSelf, Is.False);
            Assert.That(root.Q<Button>("workbench-update-build").enabledSelf, Is.True);
            fullField.value = full;

            var completedAt = DateTimeOffset.Now.AddHours(-1);
            _window.RecordBuildReceipt(_settings, CreateReceipt(full), completedAt);
            SelectPage(root, "overview");
            yield return WaitFor(() => root.Q("workbench-delivery-receipt") == null);
            SelectPage(root, "delivery");
            yield return WaitFor(() => root.Q("workbench-delivery-report") != null);
            AssertDraftsAndHistory();
            _window.CreateGUI();
            yield return WaitFor(() => root.Q("workbench-delivery-report") != null);
            AssertDraftsAndHistory();

            AssetDatabase.CreateFolder(_root, "OtherSettings");
            var other = AddressableAssetSettings.Create(_root + "/OtherSettings", "Settings", true, true);
            Assert.That(other.name, Is.EqualTo(_settings.name), "Settings display names cannot identify delivery sessions.");
            Selection.activeObject = other;
            ResourceWorkbenchWindow.OpenWorkbench();
            SelectPage(root, "delivery");
            Assert.That(root.Q<TextField>("workbench-full-path").value, Is.Empty);
            Assert.That(root.Q<TextField>("workbench-update-path").value, Is.Empty);
            Assert.That(root.Q("workbench-delivery-report"), Is.Null);
            root.Q<TextField>("workbench-update-path").value = Path.GetFullPath(_root + "/OtherState.bin");

            yield return OpenDelivery();
            AssertDraftsAndHistory();

            static string PathHint(TextField field)
            {
                var input = field.Q(className: "unity-base-field__input").Q<TextElement>();
                using var evt = TooltipEvent.GetPooled();
                evt.target = input;
                input.SendEvent(evt);
                return evt.tooltip;
            }

            void AssertDraftsAndHistory()
            {
                Assert.That(root.Q<TextField>("workbench-full-path").value, Is.EqualTo(full));
                Assert.That(root.Q<TextField>("workbench-update-path").value, Is.EqualTo(update));
                Assert.That(PathHint(root.Q<TextField>("workbench-full-path")), Does.Contain(full));
                Assert.That(PathHint(root.Q<TextField>("workbench-update-path")), Does.Contain(update));
                var receipt = root.Q("workbench-delivery-report");
                Assert.That(receipt.Q<Label>(className: "yl-card-title").text, Does.Contain("历史回执"));
                Assert.That(receipt.Query<Label>().ToList().Select(label => label.text),
                    Does.Contain(completedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)));
            }
        }

        [UnityTest]
        public IEnumerator ArchiveBrowsePreferenceOnlyRecordsAValidatedSelectionDirectory()
        {
            var project = Path.GetDirectoryName(Application.dataPath);
            var key = ResourceWorkbenchWindow.ArchiveDirectoryPreferenceKey(project);
            Assert.That(key, Is.Not.EqualTo(ResourceWorkbenchWindow.ArchiveDirectoryPreferenceKey(project + "-other")));
            Assert.That(key, Does.Not.Contain(project));
            var hadPrevious = EditorPrefs.HasKey(key);
            var previous = EditorPrefs.GetString(key);
            try
            {
                EditorPrefs.DeleteKey(key);
                yield return OpenDelivery();
                var root = _window.rootVisualElement;
                var archive = Path.GetFullPath(_root + "/NewState.bin");
                root.Q<TextField>("workbench-full-path").value = archive;
                Assert.That(ResourceWorkbenchWindow.ReadArchiveBrowseDirectory(), Is.Empty);
                Assert.That(ResourceWorkbenchWindow.AcceptArchiveBrowseSelection(_settings, "", false), Is.Null);
                Assert.Throws<ArgumentException>(() =>
                    ResourceWorkbenchWindow.AcceptArchiveBrowseSelection(_settings, _root + "/Wrong.txt", false));
                Assert.That(EditorPrefs.HasKey(key), Is.False);
                Assert.That(ResourceWorkbenchWindow.AcceptArchiveBrowseSelection(_settings, archive, false), Is.EqualTo(archive));
                Assert.That(ResourceWorkbenchWindow.ReadArchiveBrowseDirectory(), Is.EqualTo(Path.GetDirectoryName(archive)));
                Assert.That(EditorPrefs.GetString(key), Is.EqualTo(Path.GetDirectoryName(archive)));

                var archived = Directory.CreateDirectory(Path.GetFullPath(_root + "/Archived")).FullName;
                var update = Path.Combine(archived, "PreviousState.bin");
                Assert.Throws<FileNotFoundException>(() =>
                    ResourceWorkbenchWindow.AcceptArchiveBrowseSelection(_settings, update, true));
                Assert.That(EditorPrefs.GetString(key), Is.EqualTo(Path.GetDirectoryName(archive)));
                File.WriteAllBytes(update, new byte[] { 1, 2, 3 });
                Assert.That(ResourceWorkbenchWindow.AcceptArchiveBrowseSelection(_settings, update, true), Is.EqualTo(update));
                Assert.That(EditorPrefs.GetString(key), Is.EqualTo(archived));

                var missing = Path.GetFullPath(_root + "/MissingDirectory");
                EditorPrefs.SetString(key, missing);
                Assert.That(ResourceWorkbenchWindow.ReadArchiveBrowseDirectory(), Is.Empty);
                Assert.That(EditorPrefs.GetString(key), Is.EqualTo(missing));
            }
            finally
            {
                if (hadPrevious)
                {
                    EditorPrefs.SetString(key, previous);
                }
                else
                {
                    EditorPrefs.DeleteKey(key);
                }
            }
        }

        [UnityTest]
        public IEnumerator PreflightSaveOnlyTouchesTheExplicitResourceConfigurationScope()
        {
            var previousScene = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            var scenePath = _root + "/DirtyAuthoring.unity";
            try
            {
                Assert.That(EditorSceneManager.SaveScene(scene, scenePath), Is.True);
                var peer = _settings.CreateGroup("Peer", false, false, false, null, typeof(BundledAssetGroupSchema));
                var peerSchema = peer.GetSchema<BundledAssetGroupSchema>();
                SaveConfiguration();
                yield return OpenDelivery();
                var root = _window.rootVisualElement;
                var settingsPath = AssetDatabase.GetAssetPath(_settings);
                var schema = _settings.DefaultGroup.GetSchema<BundledAssetGroupSchema>();
                var schemaPath = AssetDatabase.GetAssetPath(schema);
                var settingsBefore = File.ReadAllBytes(settingsPath);
                var schemaBefore = File.ReadAllBytes(schemaPath);
                var sceneBefore = File.ReadAllBytes(scenePath);
                _settings.BuildRemoteCatalog = !_settings.BuildRemoteCatalog;
                EditorUtility.SetDirty(_settings);
                using var data = new SerializedObject(schema);
                var compression = data.FindProperty("m_Compression");
                compression.intValue = (compression.intValue + 1) % 3;
                Assert.That(data.ApplyModifiedProperties(), Is.True);
                EditorSceneManager.MarkSceneDirty(scene);

                const string SettingsSave = "workbench-build-save-SettingsSaved";
                const string GroupsSave = "workbench-build-save-GroupsAndSchemasSaved";
                yield return WaitFor(() => root.Q<Button>(SettingsSave) != null && root.Q<Button>(GroupsSave) != null);
                Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(settingsBefore));
                Assert.That(File.ReadAllBytes(schemaPath), Is.EqualTo(schemaBefore));

                var settingsSave = root.Q<Button>(SettingsSave);
                yield return FocusForInput(settingsSave);
                Submit(settingsSave);
                Assert.That(root.focusController.focusedElement, Is.SameAs(root.Q<Button>("workbench-delivery-recheck")));
                Assert.That(CheckDetail(root, "SettingsSaved"), Does.Contain("已保存"));
                Assert.That(CheckDetail(root, "Configuration"), Does.Contain("配置检查通过"));
                Assert.That(File.ReadAllBytes(settingsPath), Is.Not.EqualTo(settingsBefore));
                Assert.That(File.ReadAllBytes(schemaPath), Is.EqualTo(schemaBefore));
                Assert.That(EditorUtility.IsDirty(schema), Is.True);
                Assert.That(scene.isDirty, Is.True);

                var groupsSave = root.Q<Button>(GroupsSave);
                var peerPath = AssetDatabase.GetAssetPath(peerSchema);
                var peerBefore = File.ReadAllBytes(peerPath);
                Assert.That(groupsSave.text, Is.EqualTo("保存资源配置"));
                Assert.That(groupsSave.tooltip, Does.Contain(schemaPath).And.Not.Contain(peerPath));
                using (var peerData = new SerializedObject(peerSchema))
                {
                    var peerCompression = peerData.FindProperty("m_Compression");
                    peerCompression.intValue = (peerCompression.intValue + 1) % 3;
                    Assert.That(peerData.ApplyModifiedProperties(), Is.True);
                }

                Submit(groupsSave);
                Assert.That(EditorUtility.IsDirty(peerSchema), Is.True);
                Assert.That(File.ReadAllBytes(peerPath), Is.EqualTo(peerBefore));
                Assert.That(File.ReadAllBytes(schemaPath), Is.Not.EqualTo(schemaBefore));
                var refreshed = root.Q<Button>(GroupsSave);
                Assert.That(refreshed.tooltip, Does.Contain(peerPath).And.Not.Contain(schemaPath));
                Submit(refreshed);
                Assert.That(EditorUtility.IsDirty(peerSchema), Is.False);
                Assert.That(File.ReadAllBytes(peerPath), Is.Not.EqualTo(peerBefore));
                Assert.That(CheckDetail(root, "GroupsAndSchemasSaved"), Does.Contain("已保存"));
                Assert.That(File.ReadAllBytes(schemaPath), Is.Not.EqualTo(schemaBefore));
                Assert.That(root.Q<Label>("workbench-delivery-preflight-message").text, Does.Contain("已保存资源配置"));
                Assert.That(CheckDetail(root, "ScenesSaved"), Does.Contain("受阻"));
                Assert.That(scene.isDirty, Is.True);
                Assert.That(File.ReadAllBytes(scenePath), Is.EqualTo(sceneBefore));
            }
            finally
            {
                if (scene.IsValid() && scene.isLoaded)
                {
                    EditorSceneManager.CloseScene(scene, true);
                }
                if (previousScene.IsValid() && previousScene.isLoaded && SceneManager.GetActiveScene() != previousScene)
                {
                    SceneManager.SetActiveScene(previousScene);
                }
            }
        }

        private ResourceEditorBuildReport CreateReceipt(string archive) => new()
        {
            Result = new AddressablesPlayerBuildResult { OutputPath = Path.GetFullPath(_root + "/runtime-settings.json") },
            Target = BuildTarget.StandaloneWindows64,
            ProfileId = "historical-profile",
            ProfileName = "历史构建环境",
            SettingsGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(_settings)),
            ContentStatePath = archive
        };

        private IEnumerator FocusForInput(VisualElement control)
        {
            _window.Focus();
            yield return WaitFor(() => EditorWindow.focusedWindow == _window && control.panel != null &&
                control.enabledInHierarchy && control.layout.width > 0 && control.layout.height > 0,
                () => $"控件尚未就绪 {control.name}，工作台焦点 {EditorWindow.focusedWindow == _window}，" +
                    $"已挂载 {control.panel != null}，启用 {control.enabledInHierarchy}，布局 {control.layout}。");
            control.Focus();
            yield return WaitFor(() => control.focusController?.focusedElement == control,
                () => $"控件未取得焦点 {control.name}，当前焦点 {control.focusController?.focusedElement?.GetType().Name}。");
        }

#if UNITY_EDITOR_WIN
        // Windows 提供剪贴板序号，才可区分文字完全相同的两次复制。
        [TestCase("previous")]
#endif
        [TestCase("later")]
        public void DeferredMenuCopyRejectsAChangedClipboardEvenWhenTextMatches(string replacement)
        {
            using var original = new TestClipboard();
            original.Write(() => EditorGUIUtility.systemCopyBuffer = "previous");
            using (var pending = new TestClipboard())
            {
                pending.RequireCurrent();
                // 夹具代表在点击与菜单派发之间发生的另一次复制。
                original.Write(() => EditorGUIUtility.systemCopyBuffer = replacement);
                var origin = new VisualElement();
                Assert.Throws<InvalidOperationException>(() =>
                    YLEditorFeedback.CopyToClipboard(origin, "menu-copy", "已复制", pending.WriteText));
                Assert.That(origin.Q("workbench-copy-feedback"), Is.Null);
            }
            Assert.That(original.ReadText() == replacement, Is.True);
        }

        internal static void AssertHelpIcon(Button help)
        {
            Assert.That(help.text, Is.Null.Or.Empty);
            Assert.That(help.tooltip, Is.EqualTo("展开说明"));
            var icon = help.Q<YLEditorIcon>();
            Assert.That(icon, Is.Not.Null);
            Assert.That(icon.ClassListContains("yl-icon-circle-question-mark"), Is.True);
            Assert.That(icon.pickingMode, Is.EqualTo(PickingMode.Ignore));
        }

        internal static IEnumerator AssertMenuCopy(VisualElement root, string expected, string feedback,
            Action<Action<string>> setWriter, Action click)
        {
            using var clipboard = new TestClipboard();
            clipboard.WriteText("menu-copy-sentinel");
            yield return AssertClipboardText(clipboard, "menu-copy-sentinel");
            int writes = 0;
            setWriter(text =>
            {
                writes++;
                Assert.That(writes, Is.EqualTo(1), "同一次选择不得重复写入。");
                clipboard.WriteText(text);
            });
            try
            {
                click();
                yield return WaitFor(() => root.Q<Label>("workbench-copy-feedback")?.text == feedback,
                    () => "菜单未发出预期的复制反馈。");
                Assert.That(writes, Is.EqualTo(1));
                yield return AssertClipboardText(clipboard, expected);
            }
            finally
            {
                setWriter(null);
            }
        }

        internal static IEnumerator AssertClipboardCopy(string expected, Action copy, string initial = null)
        {
            using var clipboard = new TestClipboard();
            if (initial != null)
            {
                clipboard.Write(() => EditorGUIUtility.systemCopyBuffer = initial);
                yield return AssertClipboardText(clipboard, initial);
            }

            if (initial != null && expected == initial)
            {
                // 复制被拒绝时，连同文重写也不允许。
                clipboard.RequireCurrent();
                copy();
                clipboard.RequireCurrent();
            }
            else
            {
                clipboard.Write(copy);
            }
            yield return AssertClipboardText(clipboard, expected);
        }

        internal static IEnumerator AssertClipboardText(TestClipboard clipboard, string expected)
        {
            // 只重试短暂的空读，不重发复制或回显其他应用的文本。
            var deadline = EditorApplication.timeSinceStartup + 0.25d;
            string actual = clipboard.ReadText();
            while (actual != expected && string.IsNullOrEmpty(actual) &&
                EditorApplication.timeSinceStartup < deadline)
            {
                yield return null;
                actual = clipboard.ReadText();
            }

            Assert.That(actual == expected, Is.True,
                string.IsNullOrEmpty(actual) ? "未读到工作台复制的内容。" : "剪贴板内容与预期不符。");
        }

        private static IEnumerator AssertEscapedCodeCopy(Label code, string generatedCode, string suffix)
        {
            var start = generatedCode.IndexOf(suffix, StringComparison.Ordinal);
            yield return AssertClipboardCopy(suffix, () => SelectAndCopy(false));
            // 复现两次命令之间焦点离开预览的情形。
            code.Blur();
            yield return AssertClipboardCopy(generatedCode, () => SelectAndCopy(true));

            void SelectAndCopy(bool selectAll)
            {
                // 两次复制之间可能丢失焦点，在发送原生命令的同一帧建立选区。
                code.Focus();
                Assert.That(code.focusController.focusedElement, Is.SameAs(code));
                if (selectAll)
                {
                    code.selection.SelectAll();
                }
                else
                {
                    code.selection.SelectRange(start, start + suffix.Length);
                }
                Assert.That(code.selection.cursorIndex, Is.Not.EqualTo(code.selection.selectIndex));

                using var copy = ExecuteCommandEvent.GetPooled("Copy");
                copy.target = code;
                code.SendEvent(copy);
            }
        }

        private static IEnumerator VerifySelectionColors(VisualElement root, TextField field, Label code, Label highlight)
        {
            const float ColorTolerance = 1f / 255;
            var originalDarkTheme = root.ClassListContains("yl-dark");
            var originalLightTheme = root.ClassListContains("yl-light");
            Assert.That(originalDarkTheme, Is.EqualTo(EditorGUIUtility.isProSkin));
            Assert.That(originalLightTheme, Is.EqualTo(!EditorGUIUtility.isProSkin));
            try
            {
                foreach (var (isDarkTheme, expectedAlpha) in new[] { (true, 0.36f), (false, 0.26f) })
                {
                    root.EnableInClassList("yl-dark", isDarkTheme);
                    root.EnableInClassList("yl-light", !isDarkTheme);
                    field.SelectAll();
                    code.selection.SelectAll();
                    var keywordColor = ColorUtility.ToHtmlStringRGB(CSharpCodePalette.ColorFor(CSharpTokenKind.Keyword, isDarkTheme));

                    // 读取绘制实际使用的颜色，同时验证输入框和可选中的只读文本。
#pragma warning disable CS0618
                    yield return WaitFor(() =>
                            Mathf.Abs(field.textSelection.selectionColor.a - expectedAlpha) <= ColorTolerance &&
                            Mathf.Abs(code.selection.selectionColor.a - expectedAlpha) <= ColorTolerance &&
                            highlight.text.Contains($"<color=#{keywordColor}>", StringComparison.Ordinal),
                        () => $"Dark theme {isDarkTheme}, input {field.textSelection.selectionColor}, " +
                            $"code preview {code.selection.selectionColor}.");
#pragma warning restore CS0618
                }
            }
            finally
            {
                root.EnableInClassList("yl-dark", originalDarkTheme);
                root.EnableInClassList("yl-light", originalLightTheme);
            }
        }

        private void SetDefaultGroupId(string id)
        {
            // 只改变读取时可见的字段，避免 SDK 在保存夹具时自行补齐默认分组。
            var field = typeof(AddressableAssetSettings).GetField("m_DefaultGroup", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            field.SetValue(_settings, id);
            AssertDefaultGroupId(id);
        }

        private void AssertDefaultGroupId(string id)
        {
            using var serialized = new SerializedObject(_settings);
            Assert.That(serialized.FindProperty("m_DefaultGroup").stringValue, Is.EqualTo(id));
        }

        private void SaveConfiguration()
        {
            foreach (var group in _settings.groups.Where(group => group))
            {
                foreach (var schema in group.Schemas.Where(schema => schema))
                {
                    AssetDatabase.SaveAssetIfDirty(schema);
                }
                AssetDatabase.SaveAssetIfDirty(group);
            }
            AssetDatabase.SaveAssetIfDirty(_settings);
        }

        private IEnumerator OpenDelivery(bool openConstants = false)
        {
            Selection.activeObject = _settings;
            ResourceWorkbenchWindow.OpenWorkbench();
            _window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
            var root = _window.rootVisualElement;
            yield return WaitFor(() => root.Q("workbench-tab-delivery") != null, () => "交付页签未挂载。");
            SelectPage(root, "delivery");
            yield return WaitFor(() => root.Q("workbench-delivery-preflight") != null, () => "交付预检未挂载。");
            if (openConstants && root.Q("workbench-reference-settings").style.display.value == DisplayStyle.None)
            {
                Submit(root.Q<Button>("workbench-reference-section-toggle"));
            }
        }

        private static void SelectPage(VisualElement root, string name)
        {
#if UNITY_6000_0_OR_NEWER
            root.Q<TabView>("workbench-pages").activeTab = root.Q<Tab>("workbench-tab-" + name);
#else
            Submit(root.Q<Button>("workbench-tab-" + name));
#endif
        }

        private static void AssertCodeToggle(Button toggle, bool expanded)
        {
            Assert.That(toggle.text, Is.EqualTo(expanded ? "收起代码" : "查看代码"));
            var chevron = toggle.Q<YLEditorIcon>(className: "yl-icon-chevron-right");
            Assert.That(chevron.pickingMode, Is.EqualTo(PickingMode.Ignore));
            Assert.That(toggle.ClassListContains("yl-disclosure-open"), Is.EqualTo(expanded));
        }

        private static void AssertCodeReviewUnavailable(VisualElement bar, string hint)
        {
            var summary = bar.Q<Label>("workbench-reference-summary");
            var toggle = bar.Q<Button>("workbench-reference-toggle-code");
            var copy = bar.Q<Button>("workbench-reference-copy");
            Assert.That(toggle.parent, Is.SameAs(summary.parent));
            Assert.That(copy.parent, Is.SameAs(summary.parent));
            AssertCodeToggle(toggle, expanded: false);
            Assert.That(copy.text, Is.EqualTo("复制代码"));
            Assert.That(toggle.enabledSelf, Is.False);
            Assert.That(copy.enabledSelf, Is.False);
            Assert.That(toggle.tooltip, Does.Contain(hint));
            Assert.That(copy.tooltip, Does.Contain(hint));
            Assert.That(bar.parent.Q("workbench-reference-code"), Is.Null);
        }

        private static string CheckDetail(VisualElement root, string kind) =>
            root.Q("workbench-build-check-" + kind).Q<Label>(className: "yl-delivery-check-detail").text;

        private static string Rows(VisualElement root) => string.Join("\n",
            root.Query<Label>(className: "yl-delivery-check-detail").ToList().Select(label => label.text));

        private static void Submit(Button button)
        {
            Assert.That(button, Is.Not.Null);
            using var submit = NavigationSubmitEvent.GetPooled();
            submit.target = button;
            button.SendEvent(submit);
        }

        private static IEnumerator WaitFor(Func<bool> test, Func<string> failureMessage = null)
        {
            var timeout = EditorApplication.timeSinceStartup + 10d;
            while (!test() && EditorApplication.timeSinceStartup < timeout)
            {
                yield return null;
            }
            Assert.That(test(), Is.True, () => failureMessage?.Invoke() ?? "The delivery view did not reach the expected state.");
        }

        public sealed class OtherNoticeExtension : IResourceWorkbenchExtension
        {
            public string Title => "独立交付提醒";

            public void InspectDelivery(ResourceWorkbenchDeliveryContext context, IResourceWorkbenchReport report)
            {
                if (_showOtherNotice && context.SettingsAssetPath == _probeSettingsPath)
                {
                    report.AddBuildNotice("此操作不会发布。", HelpBoxMessageType.Warning);
                }
            }
        }

        public sealed class AdvisoryProbeExtension : IResourceWorkbenchExtension
        {
            public string Title => "工作台测试扩展";

            public void InspectDelivery(ResourceWorkbenchDeliveryContext context, IResourceWorkbenchReport report)
            {
                if (context.SettingsAssetPath != _probeSettingsPath)
                {
                    return;
                }

                report.AddRow("测试分组", "只读定位探针", HelpBoxMessageType.Error, context.ConfirmedDefaultGroupAssetPath);
                report.AddRow("不可定位", "相对路径探针", HelpBoxMessageType.Info, "Assets/../ProjectSettings/ProjectSettings.asset");
                var group = AssetDatabase.LoadAssetAtPath<AddressableAssetGroup>(context.ConfirmedDefaultGroupAssetPath);
                using var data = new SerializedObject(group.GetSchema<BundledAssetGroupSchema>());
                var value = data.FindProperty("m_Compression").intValue;
                report.AddRow(ProbeCompression, value.ToString(), HelpBoxMessageType.None);
                report.AddBuildNotice(ProbeWarning, HelpBoxMessageType.Warning);
                report.AddBuildNotice("请核对历史版本。", HelpBoxMessageType.Warning);
                if (_shouldFailProbe)
                {
                    throw new InvalidOperationException();
                }
            }
        }
    }
}
