using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Resource;
using YLFramework.Resource;
using Object = UnityEngine.Object;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables")]
    public sealed class ResourceWorkbenchViewTests
    {
        private const string OpenMenu = "YLFramework/Resource/工作台 %#r";
        private const string RecordMenu = "YLFramework/Resource/录制下次运行";
        private const string LocateMenu = "Assets/YLFramework/在资源工作台中定位";
        private const string WorkbenchRoot = "Editor/Systems/Resource/Workbench/";
        private const string DefaultRegistration = AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName;
        private const string LegacyRegistration = AddressableAssetSettingsDefaultObject.kDefaultConfigAssetName;

        [Test]
        public void WorkbenchMenusRegisterOnlyTheLocalizedRoutes()
        {
            var menuItems = new[] { typeof(ResourceWorkbenchWindow), typeof(ResourceWorkbenchAssetsMenu) }
                .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                .SelectMany(method => method.CustomAttributes)
                .Where(attribute => attribute.AttributeType == typeof(MenuItem))
                .Select(attribute => (
                    Path: (string)attribute.ConstructorArguments[0].Value,
                    Validate: attribute.ConstructorArguments.Count > 1 && (bool)attribute.ConstructorArguments[1].Value))
                .ToArray();

            Assert.That(menuItems, Is.EquivalentTo(new[]
            {
                (OpenMenu, false),
                (RecordMenu, false),
                (RecordMenu, true),
                (LocateMenu, false),
                (LocateMenu, true)
            }));
        }

        [UnityTest]
        public IEnumerator OpenWithoutSettingsImportsTheViewWithoutCreatingConfiguration()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var previousSelection = Selection.objects;
            EditorBuildSettings.TryGetConfigObject(DefaultRegistration, out Object previousRegistration);
            EditorBuildSettings.TryGetConfigObject(LegacyRegistration, out Object previousLegacyRegistration);
            var defaultCache = typeof(AddressableAssetSettingsDefaultObject)
                .GetField("s_DefaultSettingsObject", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(defaultCache, Is.Not.Null);
            var previousCache = defaultCache.GetValue(null);
            ResourceWorkbenchWindow window = null;
            try
            {
                Selection.objects = Array.Empty<Object>();
                EditorBuildSettings.RemoveConfigObject(DefaultRegistration);
                EditorBuildSettings.RemoveConfigObject(LegacyRegistration);
                defaultCache.SetValue(null, null);
                Assert.That(AddressableAssetSettingsDefaultObject.SettingsExists, Is.False);

                var settingsAssets = AssetDatabase.FindAssets("t:AddressableAssetSettings");
                const string projectSettings = "ProjectSettings/EditorBuildSettings.asset";
                const string playModeCache = "Library/AddressablesConfig.dat";
                var configBytes = ReadOptionalBytes(projectSettings);
                var cacheBytes = ReadOptionalBytes(playModeCache);
                var buildTarget = EditorUserBuildSettings.activeBuildTarget;
                Assert.That(ResourceSystem.Current, Is.Null);

                ResourceWorkbenchWindow.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                yield return WaitFor(() => window.rootVisualElement.Q("workbench-shell") != null);
                AssertImportedView(window);
                using (var serialized = new SerializedObject(window))
                {
                    Assert.That(serialized.FindProperty("settings").objectReferenceValue, Is.Null);
                }

                Assert.That(AddressableAssetSettingsDefaultObject.SettingsExists, Is.False);
                Assert.That(AssetDatabase.FindAssets("t:AddressableAssetSettings"), Is.EquivalentTo(settingsAssets));
                Assert.That(ReadOptionalBytes(projectSettings), Is.EqualTo(configBytes));
                Assert.That(ReadOptionalBytes(playModeCache), Is.EqualTo(cacheBytes));
                Assert.That(EditorUserBuildSettings.activeBuildTarget, Is.EqualTo(buildTarget));
                Assert.That(ResourceSystem.Current, Is.Null);
            }
            finally
            {
                if (window)
                    window.Close();
                Selection.objects = previousSelection;
                EditorBuildSettings.RemoveConfigObject(DefaultRegistration);
                EditorBuildSettings.RemoveConfigObject(LegacyRegistration);
                if (previousRegistration)
                    EditorBuildSettings.AddConfigObject(DefaultRegistration, previousRegistration, true);
                if (previousLegacyRegistration)
                    EditorBuildSettings.AddConfigObject(LegacyRegistration, previousLegacyRegistration, true);
                defaultCache.SetValue(null, previousCache);
            }
        }

        [UnityTest]
        public IEnumerator LocateGroupAndSearchPreserveDirtyAuthoringAssetsAndScene()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var previousSelection = Selection.objects;
            var previousScene = SceneManager.GetActiveScene();
            var root = "Assets/YLWorkbenchView-" + Guid.NewGuid().ToString("N");
            ResourceWorkbenchWindow window = null;
            Scene dirtyScene = default;
            try
            {
                Assert.That(AssetDatabase.CreateFolder("Assets", Path.GetFileName(root)), Is.Not.Empty);
                Assert.That(AssetDatabase.CreateFolder(root, "Configuration"), Is.Not.Empty);
                var settings = AddressableAssetSettings.Create(root + "/Configuration", "Settings", true, true);
                settings.DisableCatalogUpdateOnStartup = true;
                var otherGroup = settings.DefaultGroup;
                var group = settings.CreateGroup("Workbench UI", false, false, false, null, typeof(BundledAssetGroupSchema));
                AddEntry(settings, otherGroup, root + "/other.txt", "workbench-test/other");
                AddEntry(settings, group, root + "/match.txt", "workbench-test/match");
                AddEntry(settings, group, root + "/remaining.txt", "workbench-test/remaining");
                var schema = group.GetSchema<BundledAssetGroupSchema>();
                dirtyScene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                Assert.That(EditorSceneManager.SaveScene(dirtyScene, root + "/Authoring.unity"), Is.True);
                foreach (var asset in new Object[] { settings, otherGroup, group, schema })
                    AssetDatabase.SaveAssetIfDirty(asset);

                EditorUtility.SetDirty(group);
                EditorUtility.SetDirty(schema);
                EditorSceneManager.MarkSceneDirty(dirtyScene);
                var pathsAndBytes = ReadAuthoringFiles(root);
                var profile = settings.activeProfileId;
                var buildTarget = EditorUserBuildSettings.activeBuildTarget;
                var settingsWereDirty = EditorUtility.IsDirty(settings);
                Selection.objects = new Object[] { group };

                ResourceWorkbenchAssetsMenu.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                yield return WaitFor(() => window.rootVisualElement.Q<MultiColumnListView>("workbench-entries")?.itemsSource != null);
                AssertImportedView(window);
                var entries = window.rootVisualElement.Q<MultiColumnListView>("workbench-entries");
                yield return WaitFor(() => entries.itemsSource.Count == 2);
                yield return VerifyDetailsDrawer(window, group, entries);
                var search = window.rootVisualElement.Q("workbench-search") as INotifyValueChanged<string>;
                search.value = "workbench-test/match";
                yield return WaitFor(() => entries.itemsSource.Count == 1);
                search.value = "workbench-test/absent";
                yield return WaitFor(() => entries.itemsSource.Count == 0);

                Assert.That(EditorUtility.IsDirty(settings), Is.EqualTo(settingsWereDirty));
                Assert.That(EditorUtility.IsDirty(group), Is.True);
                Assert.That(EditorUtility.IsDirty(schema), Is.True);
                Assert.That(dirtyScene.isDirty, Is.True);
                Assert.That(settings.activeProfileId, Is.EqualTo(profile));
                Assert.That(EditorUserBuildSettings.activeBuildTarget, Is.EqualTo(buildTarget));
                var filesAfter = ReadAuthoringFiles(root);
                Assert.That(filesAfter.Keys, Is.EquivalentTo(pathsAndBytes.Keys));
                foreach (var file in pathsAndBytes)
                    Assert.That(filesAfter[file.Key], Is.EqualTo(file.Value), file.Key);
                Assert.That(ResourceSystem.Current, Is.Null);
            }
            finally
            {
                if (window)
                    window.Close();
                Selection.objects = previousSelection;
                if (dirtyScene.IsValid() && dirtyScene.isLoaded)
                    EditorSceneManager.CloseScene(dirtyScene, true);
                if (previousScene.IsValid() && previousScene.isLoaded && SceneManager.GetActiveScene() != previousScene)
                    SceneManager.SetActiveScene(previousScene);
                if (AssetDatabase.IsValidFolder(root))
                    AssetDatabase.DeleteAsset(root);
            }
        }

        [UnityTest]
        public IEnumerator MountedWorkbenchSharesItsThemeAndKeepsSearchAcrossPages()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var previousSelection = Selection.objects;
            string root = "Assets/YLWorkbenchPolish-" + Guid.NewGuid().ToString("N");
            ResourceWorkbenchWindow window = null;
            try
            {
                Assert.That(AssetDatabase.CreateFolder("Assets", Path.GetFileName(root)), Is.Not.Empty);
                Assert.That(AssetDatabase.CreateFolder(root, "Configuration"), Is.Not.Empty);
                var settings = AddressableAssetSettings.Create(root + "/Configuration", "Settings", true, true);
                settings.DisableCatalogUpdateOnStartup = true;
                var group = settings.CreateGroup("A long group name for testing constrained sidebar width",
                    false, false, false, null, typeof(BundledAssetGroupSchema));
                string taggedPath = root + "/tagged.txt";
                const string TaggedAddress = "workbench-polish/tagged";
                const string PlainAddress = "workbench-polish/plain";
                AddEntry(settings, group, taggedPath, TaggedAddress);
                AddEntry(settings, group, root + "/plain.txt", PlainAddress);
                var taggedEntry = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(taggedPath));
                const string LongLabel = "yl-core-resource/reference-label-that-needs-more-room-than-the-workbench-sidebar/views";
                var labels = Enumerable.Range(1, 14).Select(index => $"tag-{index:00}").Append(LongLabel).ToArray();
                foreach (var label in labels)
                {
                    settings.AddLabel(label);
                    taggedEntry.SetLabel(label, true);
                }
                settings.AddLabel("unused-label");
                var otherGroup = settings.DefaultGroup;
                const string OtherAddress = "workbench-polish/elsewhere";
                string otherPath = root + "/elsewhere.txt";
                AddEntry(settings, otherGroup, otherPath, OtherAddress);
                settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(otherPath)).SetLabel(LongLabel, true);

                Selection.activeObject = group;
                ResourceWorkbenchAssetsMenu.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                yield return WaitFor(() => window.rootVisualElement.Q("workbench-shell")?.panel != null);
                var windowRoot = window.rootVisualElement;
                window.position = new Rect(10, 10, 1280, 730);
                windowRoot.style.width = 1280;
                windowRoot.style.height = 700;
                yield return WaitFor(() => windowRoot.Q<TwoPaneSplitView>("workbench-right-split")?.fixedPane != null,
                    () => $"Root layout {windowRoot.layout}, right split {windowRoot.Q<TwoPaneSplitView>("workbench-right-split")?.layout}.");
                AssertImportedView(window);

                var topbar = windowRoot.Q("workbench-topbar");
                var entries = windowRoot.Q<MultiColumnListView>("workbench-entries");
                var tools = windowRoot.Q("workbench-entry-tools");
                var searchElement = windowRoot.Q("workbench-search");
                var search = (INotifyValueChanged<string>)searchElement;
                var placeholder = windowRoot.Q<Label>("workbench-search-placeholder");
                Assert.That(windowRoot.Q("workbench-search-slot").Contains(searchElement), Is.True);
                Assert.That(tools.Contains(windowRoot.Q<Label>("workbench-entry-count")), Is.True);
                Assert.That(placeholder.text, Is.EqualTo("搜索资源地址、路径、标签或 GUID"));
                yield return WaitFor(() => topbar.layout.height >= 34 && topbar.layout.height <= 48,
                    () => $"Top bar height {topbar.layout.height}, root layout {windowRoot.layout}.");
                var stateDot = windowRoot.Q("workbench-validation-dot");
                Assert.That(stateDot.ClassListContains("yl-status-neutral"), Is.True);
                Submit(windowRoot.Q<Button>("workbench-validate"));
                CheckAndDismissValidationBar(windowRoot, "yl-status-success", "配置检查通过", false);

                var left = windowRoot.Q<TwoPaneSplitView>("workbench-left-split");
                var right = windowRoot.Q<TwoPaneSplitView>("workbench-right-split");
                Assert.That(left.flexedPane, Is.SameAs(right));
                Assert.That(left.fixedPaneInitialDimension, Is.EqualTo(220));
                Assert.That(right.fixedPaneInitialDimension, Is.EqualTo(320));
                Assert.That(left.fixedPane.style.minWidth.value.value, Is.EqualTo(180));
                Assert.That(right.fixedPane.style.minWidth.value.value, Is.EqualTo(260));
                yield return WaitFor(() => left.fixedPane?.layout.width >= 178 && right.fixedPane?.layout.width >= 258,
                    () => DescribeSplitWidths(left, right));
                VerifySplitterHitArea(left);
                VerifySplitterHitArea(right);
                // The native splitters store their widths across window sessions. Test the clamps and
                // dragging from a known width even when the isolated test host is reused.
                DragSplitter(left, -1280);
                yield return WaitFor(() => PaneReachesWidth(left.fixedPane, 180), () => DescribeSplitWidths(left, right));
                // Widths are logical panel points. Unity adds the drag anchor's occupied width and
                // the drag line's horizontal offset to the right-hand clamp in both supported versions.
                var rightHandle = GetSplitHandle(right);
                var dragLine = rightHandle.Q(className: "unity-two-pane-split-view__dragline");
                Assert.That(dragLine, Is.Not.Null);
                var rightClamp = 260 + rightHandle.worldBound.width + Mathf.Abs(dragLine.resolvedStyle.left);
                DragSplitter(right, 1280);
                yield return WaitFor(() => PaneReachesWidth(right.fixedPane, rightClamp),
                    () => $"Native right clamp {rightClamp}. {DescribeSplitWidths(left, right)}");
                DragSplitter(left, 40);
                yield return WaitFor(() => PaneReachesWidth(left.fixedPane, 220), () => DescribeSplitWidths(left, right));
                DragSplitter(right, right.fixedPane.resolvedStyle.width - 320);
                yield return WaitFor(() => PaneReachesWidth(right.fixedPane, 320), () => DescribeSplitWidths(left, right));

                var groupButton = windowRoot.Q<Button>("workbench-group-" + group.Guid);
                Assert.That(groupButton.tooltip, Does.Contain(group.Name));
                Assert.That(groupButton.Query<Label>().ToList().Any(label =>
                    label.text == group.Name && label.resolvedStyle.textOverflow == TextOverflow.Ellipsis), Is.True);
                Assert.That(groupButton.Query<Label>().ToList().Any(label => label.text == "2"), Is.True);

                var detailTitle = windowRoot.Q<Label>("group-policy-title");
                Assert.That(detailTitle.text, Is.EqualTo(group.Name));
                Assert.That(detailTitle.resolvedStyle.whiteSpace, Is.EqualTo(WhiteSpace.Normal));
                Assert.That(detailTitle.contentRect.height, Is.GreaterThan(1.5f * detailTitle.resolvedStyle.fontSize));
                var paths = windowRoot.Q("group-policy-paths");
                Assert.That(paths.resolvedStyle.paddingLeft, Is.GreaterThan(0));
                var pathTitle = paths.Q<Label>("group-policy-build-path-title");
                var pathValue = paths.Q<Label>("group-policy-build-path-value");
                Assert.That(pathTitle.resolvedStyle.fontSize, Is.GreaterThan(pathValue.resolvedStyle.fontSize));
                Assert.That(pathValue.resolvedStyle.fontSize, Is.EqualTo(11));
                Assert.That(pathValue.resolvedStyle.whiteSpace, Is.EqualTo(WhiteSpace.Normal));

                yield return VerifySidebarLabelFilter(windowRoot, entries, search,
                    LongLabel, group.Guid, otherGroup.Guid, TaggedAddress, PlainAddress, OtherAddress);

                search.value = TaggedAddress;
                yield return WaitFor(() => entries.itemsSource.Count == 1 &&
                    entries.Q("workbench-cell-address")?.Q<Label>()?.text == TaggedAddress &&
                    entries.Q<Label>(className: "yl-tag-overflow")?.text.StartsWith("+", StringComparison.Ordinal) == true,
                    () => DescribeTable(entries));
                var address = entries.Q("workbench-cell-address");
                var icon = address.Q<Image>(className: "yl-entry-icon");
                Assert.That(icon.image, Is.Not.Null);
                Assert.That(icon.resolvedStyle.width, Is.EqualTo(16).Within(1));
                Assert.That(address.Q<Label>().resolvedStyle.textOverflow, Is.EqualTo(TextOverflow.Ellipsis));
                Assert.That(address.Q<Label>().resolvedStyle.fontSize, Is.EqualTo(13).Within(0.25));
                var typePill = entries.Q<Label>(className: "yl-type-pill");
                Assert.That(typePill.text, Is.EqualTo(nameof(TextAsset)));
                var pillStyle = typePill.resolvedStyle;
                var availableTextWidth = typePill.parent.contentRect.width - pillStyle.marginRight -
                    pillStyle.paddingLeft - pillStyle.paddingRight - pillStyle.borderLeftWidth - pillStyle.borderRightWidth;
                foreach (var typeName in new[] { nameof(SceneAsset), nameof(GameObject) })
                {
                    var width = typePill.MeasureTextSize(typeName, float.NaN, VisualElement.MeasureMode.Undefined,
                        float.NaN, VisualElement.MeasureMode.Undefined).x;
                    Assert.That(availableTextWidth, Is.GreaterThanOrEqualTo(width), typeName);
                }
                var tags = entries.Q("workbench-cell-labels");
                foreach (var label in labels)
                    Assert.That(tags.tooltip, Does.Contain(label));
                var shownLabels = tags.Query<Label>(className: "yl-tag").ToList()
                    .Where(label => !label.ClassListContains("yl-tag-overflow")).ToArray();
                Assert.That(shownLabels, Is.Not.Empty);
                Assert.That(shownLabels.All(label => labels.Contains(label.text)), Is.True);
                Assert.That(tags.Q<Label>(className: "yl-tag-overflow").text, Is.EqualTo("+" + (labels.Length - shownLabels.Length)));

                entries.SetSelection(0);
                var metadata = windowRoot.Q("workbench-detail-metadata");
                Assert.That(metadata.Query<Label>().ToList().Any(label => label.text == taggedPath), Is.True);
                Assert.That(metadata.Query<Label>().ToList().Any(label => label.text == taggedEntry.guid), Is.True);
                Assert.That(windowRoot.Q("workbench-detail-actions").Query<Button>().ToList()
                    .Any(button => button.text == "在项目中定位"), Is.True);

                search.value = PlainAddress;
                yield return WaitFor(() => entries.itemsSource.Count == 1 &&
                    entries.Q("workbench-cell-address")?.Q<Label>()?.text == PlainAddress,
                    () => DescribeTable(entries));
                tags = entries.Q("workbench-cell-labels");
                Assert.That(tags.tooltip ?? "", Does.Not.Contain(labels[0]));
                Assert.That(tags.Q<Label>(className: "yl-tag-overflow"), Is.Null);

                var header = entries.Q(className: "unity-multi-column-header");
                Assert.That(header, Is.Not.Null);
                yield return VerifyTheme(windowRoot, header, searchElement, dark: true);
                yield return VerifyTheme(windowRoot, header, searchElement, dark: false);
                windowRoot.EnableInClassList("yl-dark", EditorGUIUtility.isProSkin);
                windowRoot.EnableInClassList("yl-light", !EditorGUIUtility.isProSkin);

                Navigate(windowRoot, "overview");
                Assert.That(windowRoot.Q("workbench-problems").style.display.value, Is.EqualTo(DisplayStyle.None));
                var grid = windowRoot.Q("workbench-kpi-grid");
                var cards = grid.Query<VisualElement>(className: "yl-kpi-card").ToList();
                Assert.That(cards, Has.Count.EqualTo(4));
                yield return WaitFor(() => cards.All(card => card.layout.width > 130),
                    () => $"KPI grid {grid.layout}, cards {string.Join(", ", cards.Select(card => card.layout.ToString()))}.");
                Assert.That(cards.Max(card => card.worldBound.yMin) - cards.Min(card => card.worldBound.yMin), Is.LessThan(2));
                Assert.That(cards.Max(card => card.layout.width) - cards.Min(card => card.layout.width), Is.LessThan(2));
                var settingsCard = windowRoot.Q("workbench-overview-settings");
                Assert.That(settingsCard, Is.Not.Null);
                Assert.That(cards[3].worldBound.xMax, Is.EqualTo(settingsCard.worldBound.xMax).Within(1f / EditorGUIUtility.pixelsPerPoint));
                windowRoot.style.width = 600;
                yield return WaitFor(() => cards[2].worldBound.yMin > cards[0].worldBound.yMin);
                foreach (var endCard in new[] { cards[1], cards[3] })
                    Assert.That(endCard.worldBound.xMax, Is.EqualTo(settingsCard.worldBound.xMax).Within(1f / EditorGUIUtility.pixelsPerPoint));
                windowRoot.style.width = 1280;
                yield return WaitFor(() => cards[2].worldBound.yMin == cards[0].worldBound.yMin);
                VerifyActionWidths(windowRoot.Q("workbench-official-tools"));

                Navigate(windowRoot, "delivery");
                var constants = windowRoot.Q("workbench-delivery-constants");
                var content = windowRoot.Q("workbench-delivery-content");
                Assert.That(constants, Is.Not.Null);
                Assert.That(content, Is.Not.Null);
                yield return WaitFor(() => constants.layout.width > 0 && content.layout.width > 0,
                    () => $"Delivery cards {constants.layout} and {content.layout}.");
                VerifyActionWidths(constants);
                VerifyActionWidths(content);

                Navigate(windowRoot, "authoring");
                Assert.That(windowRoot.Q("workbench-search"), Is.SameAs(searchElement));
                Assert.That(windowRoot.Q("workbench-search-slot").Contains(searchElement), Is.True);
                search.value = TaggedAddress;
                var reopened = windowRoot.Q<MultiColumnListView>("workbench-entries");
                yield return WaitFor(() => reopened.itemsSource.Count == 1 &&
                    reopened.Q("workbench-cell-address")?.Q<Label>()?.text == TaggedAddress,
                    () => DescribeTable(reopened));
                Assert.That(placeholder.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));

                windowRoot.style.width = 540;
                var narrowAuthoring = windowRoot.Q("workbench-authoring");
                yield return WaitFor(() => WidthIs(narrowAuthoring, 540) ||
                    (narrowAuthoring.layout.width > 0 && narrowAuthoring.layout.width < 960),
                    () => $"Narrow authoring layout {narrowAuthoring.layout}, root {windowRoot.layout}.");
                var narrowActions = windowRoot.Q<Button>("workbench-more-actions");
                var narrowTools = windowRoot.Q("workbench-entry-tools");
                Assert.That(narrowActions.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(narrowActions.worldBound.xMax, Is.LessThanOrEqualTo(narrowTools.worldBound.xMax + 1));
                Assert.That(searchElement.resolvedStyle.width, Is.GreaterThan(80));
                group.GetSchema<BundledAssetGroupSchema>().IncludeInBuild = false;
                Submit(windowRoot.Q<Button>("workbench-validate"));
                CheckAndDismissValidationBar(windowRoot, "yl-status-warning", "提示", true);
                Assert.That(ResourceSystem.Current, Is.Null);
            }
            finally
            {
                if (window)
                    window.Close();
                Selection.objects = previousSelection;
                if (AssetDatabase.IsValidFolder(root))
                    AssetDatabase.DeleteAsset(root);
            }
        }

        [UnityTest]
        public IEnumerator PublicAssetsEntryOpensWorkbenchWithNoSelectionOrOrdinaryAssets()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var previousSelection = Selection.objects;
            ResourceWorkbenchWindow window = null;
            var ordinary = new TextAsset("Ordinary selection");
            try
            {
                var validate = typeof(ResourceWorkbenchAssetsMenu).GetMethod("ValidateWorkbench",
                    BindingFlags.Static | BindingFlags.NonPublic);
                Assert.That(validate, Is.Not.Null);
                var settings = AddressableAssetSettingsDefaultObject.GetSettings(false);
                Assert.That(settings, Is.Not.Null, "The test host must provision default Addressables settings.");
                Selection.activeObject = settings;
                Assert.That(validate.Invoke(null, null), Is.EqualTo(true));

                foreach (var selection in new[] { Array.Empty<Object>(), new Object[] { ordinary } })
                {
                    Selection.objects = selection;
                    Assert.That(Selection.objects, Is.EquivalentTo(selection));
                    Assert.That(validate.Invoke(null, null), Is.EqualTo(false));
                    ResourceWorkbenchAssetsMenu.OpenWorkbench();
                    window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                    yield return WaitFor(() => window.rootVisualElement.Q("workbench-shell") != null);
                    using (var serialized = new SerializedObject(window))
                    {
                        Assert.That(serialized.FindProperty("settings").objectReferenceValue, Is.SameAs(settings));
                    }
                    window.Close();
                    window = null;
                }
            }
            finally
            {
                if (window)
                    window.Close();
                Selection.objects = previousSelection;
                Object.DestroyImmediate(ordinary);
            }
        }

        [UnityTest]
        public IEnumerator BrowsingOwnerlessFolderDoesNotMigrateLegacyRegistrationOrSaveUnrelatedAsset()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var previousSelection = Selection.objects;
            EditorBuildSettings.TryGetConfigObject(DefaultRegistration, out Object previousRegistration);
            EditorBuildSettings.TryGetConfigObject(LegacyRegistration, out Object previousLegacyRegistration);
            var defaultCache = typeof(AddressableAssetSettingsDefaultObject)
                .GetField("s_DefaultSettingsObject", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(defaultCache, Is.Not.Null);
            var previousCache = defaultCache.GetValue(null);
            string root = "Assets/YLWorkbenchOwner-" + Guid.NewGuid().ToString("N");
            const string defaultFolder = AddressableAssetSettingsDefaultObject.kDefaultConfigFolder;
            const string defaultObject = defaultFolder + "/DefaultObject.asset";
            string hiddenDefault = root + "/HostDefaultObject.asset";
            bool hadDefaultFolder = AssetDatabase.IsValidFolder(defaultFolder);
            bool hiddenExistingDefault = false;
            bool installedLegacyRegistration = false;
            ResourceWorkbenchWindow window = null;
            try
            {
                Assert.That(AssetDatabase.CreateFolder("Assets", Path.GetFileName(root)), Is.Not.Empty);
                Assert.That(AssetDatabase.CreateFolder(root, "Configuration"), Is.Not.Empty);
                Assert.That(AssetDatabase.CreateFolder(root, "Folder"), Is.Not.Empty);
                if (!hadDefaultFolder)
                    Assert.That(AssetDatabase.CreateFolder("Assets", Path.GetFileName(defaultFolder)), Is.Not.Empty);
                if (File.Exists(defaultObject))
                {
                    Assert.That(AssetDatabase.MoveAsset(defaultObject, hiddenDefault), Is.Empty);
                    hiddenExistingDefault = true;
                }

                var settings = AddressableAssetSettings.Create(root + "/Configuration", "Settings", true, true);
                settings.DisableCatalogUpdateOnStartup = true;
                var group = settings.DefaultGroup;
                string groupGuid = group.Guid;
                string folderGuid = AssetDatabase.AssetPathToGUID(root + "/Folder");
                var folder = settings.CreateOrMoveEntry(folderGuid, group);
                folder.SetAddress("workbench-test/folder");
                string childPath = root + "/Folder/child.txt";
                File.WriteAllText(childPath, "inherited");
                AssetDatabase.ImportAsset(childPath, ImportAssetOptions.ForceSynchronousImport);
                string childGuid = AssetDatabase.AssetPathToGUID(childPath);
                Assert.That(childGuid, Is.Not.Empty);
                var ownedQuery = new ResourceWorkbenchQuery(settings);
                Assert.That(ownedQuery.FindSourceFolder(group, childGuid)?.AssetGuid, Is.EqualTo(folderGuid));

                const string previousName = "saved";
                var unrelated = ScriptableObject.CreateInstance<ContentUpdateGroupSchema>();
                unrelated.name = previousName;
                string unrelatedPath = root + "/Unrelated.asset";
                AssetDatabase.CreateAsset(unrelated, unrelatedPath);
                AssetDatabase.SaveAssetIfDirty(settings);
                using (var data = new SerializedObject(group))
                {
                    var owner = data.FindProperty("m_Settings");
                    Assert.That(owner.objectReferenceValue, Is.SameAs(settings));
                    owner.objectReferenceValue = null;
                    data.ApplyModifiedPropertiesWithoutUndo();
                }
                AssetDatabase.SaveAssetIfDirty(group);
                yield return null;

                EditorBuildSettings.RemoveConfigObject(DefaultRegistration);
                EditorBuildSettings.RemoveConfigObject(LegacyRegistration);
                EditorBuildSettings.AddConfigObject(LegacyRegistration, settings, true);
                installedLegacyRegistration = true;
                defaultCache.SetValue(null, null);
                Assert.That(AddressableAssetSettingsDefaultObject.SettingsExists, Is.False);
                unrelated.name = "edited";
                EditorUtility.SetDirty(unrelated);

                var bytes = File.ReadAllBytes(unrelatedPath);
                var groupBytes = File.ReadAllBytes(AssetDatabase.GetAssetPath(group));
                const string projectSettings = "ProjectSettings/EditorBuildSettings.asset";
                var registrationBytes = ReadOptionalBytes(projectSettings);
                Selection.activeObject = settings;
                ResourceWorkbenchWindow.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                yield return WaitFor(() => window.rootVisualElement.Q<MultiColumnListView>("workbench-entries")?.itemsSource != null);

                var entries = window.rootVisualElement.Q<MultiColumnListView>("workbench-entries");
                int folderIndex = ((IEnumerable)entries.itemsSource).OfType<ResourceWorkbenchQuery.Row>()
                    .ToList().FindIndex(row => row.AssetGuid == folderGuid);
                Assert.That(folderIndex, Is.GreaterThanOrEqualTo(0));
                entries.SetSelection(folderIndex);
                var details = window.rootVisualElement.Q("workbench-entry-details");
                Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.Flex),
                    "Selecting an entry opens its details on a narrow window.");
                var expand = details.Query<Button>().ToList().Single(button => button.text == "展开继承条目");
                Submit(expand);
                Assert.That(window.rootVisualElement.Q<HelpBox>("workbench-feedback").text, Does.Contain("归属"));

                var query = new ResourceWorkbenchQuery(settings);
                var expanded = new HashSet<(AddressableAssetGroup Group, string Guid)> { (group, folderGuid) };
                Assert.That(query.FindRows(group, "", null, expanded).Select(row => row.AssetGuid), Is.EqualTo(new[] { folderGuid }));
                Assert.That(query.FindSourceFolder(group, childGuid), Is.Null);
                Assert.That(ResourceAddressablesAuthoring.FindEntryByGuid(settings, childGuid), Is.Null);
                Assert.That(() => ResourceAddressablesAuthoring.FindUniqueEntry(settings, "workbench-test/folder/child.txt"),
                    Throws.InvalidOperationException);
                Submit(window.rootVisualElement.Q<Button>("workbench-validate"));
                Assert.That(window.rootVisualElement.Q("workbench-problems").Query<Button>().ToList()
                    .Any(button => button.text == "定位分组"), Is.True);
                CheckAndDismissValidationBar(window.rootVisualElement, "yl-status-error", "错误", true);
                using (var data = new SerializedObject(group))
                {
                    Assert.That(data.FindProperty("m_Settings").objectReferenceValue, Is.Null, groupGuid);
                }
                Assert.That(AddressableAssetSettingsDefaultObject.SettingsExists, Is.False);
                Assert.That(EditorBuildSettings.TryGetConfigObject(LegacyRegistration, out Object legacy), Is.True);
                Assert.That(legacy, Is.SameAs(settings));
                Assert.That(File.Exists(defaultObject), Is.False);
                Assert.That(ReadOptionalBytes(projectSettings), Is.EqualTo(registrationBytes));
                Assert.That(File.ReadAllBytes(AssetDatabase.GetAssetPath(group)), Is.EqualTo(groupBytes));
                Assert.That(File.ReadAllBytes(unrelatedPath), Is.EqualTo(bytes));
                Assert.That(EditorUtility.IsDirty(unrelated), Is.True);
            }
            finally
            {
                if (window)
                    window.Close();
                Selection.objects = previousSelection;
                EditorBuildSettings.RemoveConfigObject(DefaultRegistration);
                EditorBuildSettings.RemoveConfigObject(LegacyRegistration);
                if (installedLegacyRegistration && File.Exists(defaultObject))
                    AssetDatabase.DeleteAsset(defaultObject);
                if (hiddenExistingDefault)
                    Assert.That(AssetDatabase.MoveAsset(hiddenDefault, defaultObject), Is.Empty);
                if (previousRegistration)
                    EditorBuildSettings.AddConfigObject(DefaultRegistration, previousRegistration, true);
                if (previousLegacyRegistration)
                    EditorBuildSettings.AddConfigObject(LegacyRegistration, previousLegacyRegistration, true);
                defaultCache.SetValue(null, previousCache);
                if (AssetDatabase.IsValidFolder(root))
                    AssetDatabase.DeleteAsset(root);
                if (!hadDefaultFolder && Directory.Exists(defaultFolder) && !Directory.EnumerateFileSystemEntries(defaultFolder).Any())
                    AssetDatabase.DeleteAsset(defaultFolder);
            }
        }

        private static IEnumerator VerifySidebarLabelFilter(VisualElement root, MultiColumnListView entries,
            INotifyValueChanged<string> search, string labelName, string groupGuid, string otherGroupGuid,
            string taggedAddress, string plainAddress, string otherAddress)
        {
            var sidebar = root.Q<ScrollView>("workbench-groups");
            var filter = sidebar.Q("workbench-label-filter");
            var options = filter.Q("workbench-label-options");
            var clear = filter.Q<Button>("workbench-label-reset");
            Assert.That(filter.hierarchy.parent, Is.SameAs(sidebar.contentContainer));
            Assert.That(options.Query<ScrollView>().ToList(), Is.Empty);
            Assert.That(clear.style.display.value, Is.EqualTo(DisplayStyle.None));
            var buttons = options.Children().OfType<Button>().ToArray();
            var label = buttons.Last();
            Assert.That(label.userData, Is.EqualTo(labelName));
            Assert.That(label.tooltip, Is.EqualTo(labelName));
            var caption = label.Q<Label>(className: "yl-group-button-label");
            Assert.That(caption.text, Is.EqualTo(labelName));
            Assert.That(caption.resolvedStyle.textOverflow, Is.EqualTo(TextOverflow.Ellipsis));
            Assert.That(caption.resolvedStyle.whiteSpace, Is.EqualTo(WhiteSpace.NoWrap));
            Assert.That(label.Q<Label>(className: "yl-group-count").text, Is.EqualTo("2"));
            var unused = buttons.Single(button => Equals(button.userData, "unused-label"));
            Assert.That(unused.Q<Label>(className: "yl-group-count").text, Is.EqualTo("0"));

            sidebar.style.maxHeight = 260;
            yield return WaitFor(() => options.layout.height > 144 && sidebar.verticalScroller.highValue > 0);
            sidebar.ScrollTo(label);
            yield return WaitFor(() => label.worldBound.yMax <= sidebar.contentViewport.worldBound.yMax + 1 &&
                label.worldBound.yMin >= sidebar.contentViewport.worldBound.yMin - 1);
            var scrollPosition = sidebar.scrollOffset.y;
            Assert.That(scrollPosition, Is.GreaterThan(0));
            const string ActiveClass = "yl-group-button-active";
            Submit(label);
            Assert.That(clear.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(label.ClassListContains(ActiveClass), Is.True);
            Assert.That(entries.itemsSource.Count, Is.EqualTo(1));
            Assert.That(((ResourceWorkbenchQuery.Row)entries.itemsSource[0]).Address, Is.EqualTo(taggedAddress));
            Submit(label);
            Assert.That(clear.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(label.ClassListContains(ActiveClass), Is.False);
            Assert.That(entries.itemsSource.Count, Is.EqualTo(2));

            Submit(label);
            Submit(sidebar.Q<Button>("workbench-group-" + otherGroupGuid));
            Assert.That(label.ClassListContains(ActiveClass), Is.True);
            Assert.That(entries.itemsSource.Count, Is.EqualTo(1));
            Assert.That(((ResourceWorkbenchQuery.Row)entries.itemsSource[0]).Address, Is.EqualTo(otherAddress));
            Submit(sidebar.Q<Button>("workbench-group-" + groupGuid));
            search.value = plainAddress;
            yield return WaitFor(() => entries.itemsSource.Count == 0);
            Assert.That(label.Q<Label>(className: "yl-group-count").text, Is.EqualTo("2"));
            Submit(clear);
            Assert.That(clear.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(entries.itemsSource.Count, Is.EqualTo(1));
            Assert.That(((ResourceWorkbenchQuery.Row)entries.itemsSource[0]).Address, Is.EqualTo(plainAddress));
            Assert.That(options.Children().Last(), Is.SameAs(label));
            Assert.That(sidebar.scrollOffset.y, Is.EqualTo(scrollPosition).Within(1));
            sidebar.style.maxHeight = StyleKeyword.Null;
            search.value = "";
            yield return WaitFor(() => entries.itemsSource.Count == 2);
        }

        private static IEnumerator VerifyDetailsDrawer(ResourceWorkbenchWindow window, AddressableAssetGroup group,
            MultiColumnListView entries)
        {
            var authoring = window.rootVisualElement.Q("workbench-authoring");
            var details = authoring.Q("workbench-entry-details");
            var close = details.Q<Button>("workbench-close-details");
            var groupButton = authoring.Q<Button>("workbench-group-" + group.Guid);
            var pane = authoring.Q("workbench-details-pane");
            var drawer = authoring.Q("workbench-details-drawer");
            Assert.That(groupButton.enabledInHierarchy, Is.True);

            ResizeAuthoring(authoring, 959, 960);
            Submit(authoring.Q<Button>("workbench-group-" + group.Guid));
            Assert.That(details.parent, Is.SameAs(pane));
            Assert.That(close.style.display.value, Is.EqualTo(DisplayStyle.None));
            var draft = details.Q<Toggle>("group-policy-in-build");
            Assert.That(draft, Is.Not.Null);
            var title = details.Q<Label>("group-policy-title");
            Assert.That(title.text, Is.EqualTo(group.Name));
            var buildStatus = details.Q<Label>("group-policy-build-status");
            Assert.That(buildStatus.text, Is.EqualTo(draft.value ? "参与构建" : "已排除"));
            var paths = details.Q("group-policy-paths");
            Assert.That(paths.ClassListContains("yl-policy-path-block"), Is.True);
            Assert.That(paths.Q<Label>("group-policy-build-path-title").text, Does.Contain("构建路径"));
            Assert.That(paths.Q<Label>("group-policy-load-path-title").text, Does.Contain("加载路径"));
            draft.value = !draft.value;
            Assert.That(buildStatus.text, Is.EqualTo(draft.value ? "参与构建" : "已排除"));
            var draftValue = draft.value;

            ResizeAuthoring(authoring, 960, 959);
            Assert.That(details.parent, Is.SameAs(drawer));
            Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(close.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(details.Q<Toggle>("group-policy-in-build"), Is.SameAs(draft));
            Assert.That(draft.value, Is.EqualTo(draftValue));

            Submit(close);
            Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.None));
            ResizeAuthoring(authoring, 959, 960);
            Assert.That(details.parent, Is.SameAs(pane));
            Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(close.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(details.Q<Toggle>("group-policy-in-build").value, Is.EqualTo(draftValue));

            ResizeAuthoring(authoring, 960, 959);
            Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.None));
            Submit(authoring.Q<Button>("workbench-group-" + group.Guid));
            Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(details.parent, Is.SameAs(drawer));

            Submit(close);
            entries.SetSelection(0);
            yield return null;
            Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(details.Q("workbench-detail-metadata"), Is.Not.Null);
        }

        private static void CheckAndDismissValidationBar(VisualElement root, string state, string message, bool hasIssues)
        {
            var bar = root.Q("workbench-problems");
            Assert.That(bar.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(bar.Q<Label>("workbench-result-message").text, Does.Contain(message));
            Assert.That(bar.Q<Image>("workbench-result-icon").image, Is.Not.Null);
            Assert.That(bar.Q("workbench-issue-list").style.display.value,
                Is.EqualTo(hasIssues ? DisplayStyle.Flex : DisplayStyle.None));
            Submit(bar.Q<Button>("workbench-result-close"));
            Assert.That(bar.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(root.Q("workbench-validation-dot").ClassListContains(state), Is.True);
        }

        private static bool WidthIs(VisualElement element, float width) =>
            element != null && Mathf.Abs(element.layout.width - width) <= 2f;

        private static bool PaneReachesWidth(VisualElement pane, float width) =>
            pane != null && Mathf.Abs(pane.layout.width - width) <= 1f / EditorGUIUtility.pixelsPerPoint;

        private static string DescribeSplitWidths(TwoPaneSplitView left, TwoPaneSplitView right) =>
            $"Split layouts {left.layout} / {right.layout}, fixed pane widths {left.fixedPane?.layout.width} / {right.fixedPane?.layout.width}.";

        private static string DescribeTable(MultiColumnListView table) =>
            $"Table {table.layout}, {table.itemsSource?.Count} items, bound address " +
            $"'{table.Q("workbench-cell-address")?.Q<Label>()?.text}', overflow '{table.Q<Label>(className: "yl-tag-overflow")?.text}'.";

        private static void VerifySplitterHitArea(TwoPaneSplitView split)
        {
            var anchor = GetSplitHandle(split);
            var hotZone = anchor.Q(className: "unity-two-pane-split-view__dragline");
            Assert.That(anchor.resolvedStyle.width, Is.EqualTo(1).Within(0.5f));
            Assert.That(anchor.resolvedStyle.backgroundColor.a, Is.EqualTo(1f));
            Assert.That(hotZone.resolvedStyle.backgroundColor.a, Is.Zero);
            Assert.That(hotZone.worldBound.width, Is.GreaterThanOrEqualTo(8f));
            foreach (var offset in new[] { -3f, 3f })
            {
                var picked = split.panel.Pick(hotZone.worldBound.center + Vector2.right * offset);
                Assert.That(picked == anchor || anchor.Contains(picked), Is.True,
                    $"Splitter did not receive input at offset {offset} (picked {picked?.name}).");
            }
        }

        private static VisualElement GetSplitHandle(TwoPaneSplitView split)
        {
            var handle = split.hierarchy.Children()
                .SingleOrDefault(child => child.ClassListContains("unity-two-pane-split-view__dragline-anchor"));
            Assert.That(handle, Is.Not.Null);
            return handle;
        }

        private static void DragSplitter(TwoPaneSplitView split, float distance)
        {
            var handle = GetSplitHandle(split);
            var start = handle.worldBound.center;
            var finish = start + new Vector2(distance, 0);
            using var down = PointerDownEvent.GetPooled(new Event
                { type = EventType.MouseDown, mousePosition = start, button = 0 });
            down.target = handle;
            handle.SendEvent(down);
            using var move = PointerMoveEvent.GetPooled(new Event
                { type = EventType.MouseDrag, mousePosition = finish, button = 0 });
            move.target = handle;
            handle.SendEvent(move);
            Assert.That(handle.ClassListContains("yl-split-dragging"), Is.True);
            using var up = PointerUpEvent.GetPooled(new Event
                { type = EventType.MouseUp, mousePosition = finish, button = 0 });
            up.target = handle;
            handle.SendEvent(up);
        }

        private static IEnumerator VerifyTheme(VisualElement root, VisualElement header, VisualElement search, bool dark)
        {
            root.EnableInClassList("yl-dark", dark);
            root.EnableInClassList("yl-light", !dark);
            ColorUtility.TryParseHtmlString(dark ? "#22252A" : "#F5F6F7", out var headerColor);
            ColorUtility.TryParseHtmlString(dark ? "#1B1D21" : "#FFFFFF", out var searchColor);
            yield return WaitFor(() => header.resolvedStyle.backgroundColor == headerColor &&
                search.resolvedStyle.backgroundColor == searchColor,
                () => $"Dark theme {dark}, header {header.resolvedStyle.backgroundColor}, search {search.resolvedStyle.backgroundColor}.");
        }

        private static void Navigate(VisualElement root, string page)
        {
#if UNITY_6000_0_OR_NEWER
            root.Q<TabView>("workbench-pages").activeTab = root.Q<Tab>("workbench-tab-" + page);
#else
            Submit(root.Q<Button>("workbench-tab-" + page));
#endif
        }

        private static void VerifyActionWidths(VisualElement card)
        {
            Assert.That(card.layout.width, Is.LessThanOrEqualTo(980));
            var actions = card.Query<Button>().ToList();
            Assert.That(actions, Is.Not.Empty);
            Assert.That(actions.All(button => button.layout.width > 0 && button.layout.width < card.layout.width * 0.65f), Is.True);
        }

        private static void ResizeAuthoring(VisualElement authoring, float oldWidth, float newWidth)
        {
            using var resize = GeometryChangedEvent.GetPooled(new Rect(0, 0, oldWidth, 640), new Rect(0, 0, newWidth, 640));
            resize.target = authoring;
            authoring.SendEvent(resize);
        }

        private static void Submit(Button button)
        {
            using var submit = NavigationSubmitEvent.GetPooled();
            submit.target = button;
            button.SendEvent(submit);
        }

        private static void AssertImportedView(ResourceWorkbenchWindow window)
        {
            var root = window.rootVisualElement;
            Assert.That(root.name, Is.EqualTo("yl-workbench"));
            Assert.That(root.ClassListContains("yl-dark"), Is.EqualTo(EditorGUIUtility.isProSkin));
            Assert.That(root.ClassListContains("yl-light"), Is.EqualTo(!EditorGUIUtility.isProSkin));

            var assembly = typeof(ResourceWorkbenchWindow).Assembly;
            var layout = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(FrameworkPackagePaths.AssetPath(assembly, WorkbenchRoot + "ResourceWorkbench.uxml"));
            var style = AssetDatabase.LoadAssetAtPath<StyleSheet>(FrameworkPackagePaths.AssetPath(assembly, WorkbenchRoot + "ResourceWorkbench.uss"));
            Assert.That(layout, Is.Not.Null);
            Assert.That(style, Is.Not.Null);
            Assert.That(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(layout)), Has.Length.EqualTo(32));
            Assert.That(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(style)), Has.Length.EqualTo(32));
            var shell = root.Q("workbench-shell");
            Assert.That(shell, Is.Not.Null);
            Assert.That(root.styleSheets.Contains(style) || shell.styleSheets.Contains(style), Is.True);
            Assert.That(root.Q("workbench-search"), Is.InstanceOf<INotifyValueChanged<string>>());
            Assert.That(root.Q<Button>("resource-play-mode"), Is.Not.Null);
            Assert.That(root.Q<Button>("workbench-validate"), Is.Not.Null);
        }

        private static void AddEntry(AddressableAssetSettings settings, AddressableAssetGroup group, string assetPath, string address)
        {
            File.WriteAllText(assetPath, address);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
            var guid = AssetDatabase.AssetPathToGUID(assetPath);
            Assert.That(guid, Is.Not.Empty);
            settings.CreateOrMoveEntry(guid, group).SetAddress(address);
        }

        private static Dictionary<string, byte[]> ReadAuthoringFiles(string root) =>
            Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path, File.ReadAllBytes, StringComparer.Ordinal);

        private static byte[] ReadOptionalBytes(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;

        private static IEnumerator WaitFor(Func<bool> condition, Func<string> describeActual = null,
            [CallerLineNumber] int callerLine = 0)
        {
            var timeout = EditorApplication.timeSinceStartup + 10d;
            while (!condition() && EditorApplication.timeSinceStartup < timeout)
                yield return null;
            Assert.That(condition(), Is.True,
                () => $"Workbench view did not reach the expected state at line {callerLine}. {describeActual?.Invoke()}");
        }
    }
}
