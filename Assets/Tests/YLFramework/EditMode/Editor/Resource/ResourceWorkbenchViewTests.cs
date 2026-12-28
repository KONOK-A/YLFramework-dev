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
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Resource;
using YLFramework.Resource;
using YLFramework.Testing.Editor;
using Object = UnityEngine.Object;
using static YLFramework.Tests.Resource.ResourceWorkbenchDeliveryTests;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables")]
    public sealed class ResourceWorkbenchViewTests
    {
        private const string OpenMenu = "YLFramework/资源工作台";
        private const string LocateMenu = "Assets/YLFramework/在资源工作台中定位";
        private const string WorkbenchRoot = "Editor/Systems/Resource/Workbench/";
        private const string DefaultRegistration = AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName;
        private const string LegacyRegistration = AddressableAssetSettingsDefaultObject.kDefaultConfigAssetName;

        private Action _restoreWindowState;

        [TearDown]
        public void RestoreWindowState()
        {
            // Unity 测试运行器可能在嵌套等待抛错后直接停止外层枚举。
            var restore = _restoreWindowState;
            _restoreWindowState = null;
            restore?.Invoke();
        }

        [Test]
        public void WorkbenchMenusRegisterOnlyTheLocalizedRoutes()
        {
            var menuItems = new[] { typeof(ResourceWorkbenchWindow), typeof(ResourceWorkbenchAssetsMenu) }
                .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                .SelectMany(method => method.GetCustomAttributes<MenuItem>())
                .ToArray();

            const string AddMenu = "Assets/YLFramework/添加到资源工作台…";
            var commands = menuItems.Where(menu => !menu.validate).Select(menu => (menu.menuItem, menu.priority));
            Assert.That(commands, Is.EquivalentTo(new[]
            {
                (OpenMenu + " %#r", 10),
                (LocateMenu, 2090),
                (AddMenu, 2091)
            }));
            Assert.That(menuItems.Where(menu => menu.validate).Select(menu => menu.menuItem),
                Is.EquivalentTo(new[] { LocateMenu, AddMenu }));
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
                const string ProjectSettings = "ProjectSettings/EditorBuildSettings.asset";
                const string PlayModeCache = "Library/AddressablesConfig.dat";
                var configBytes = ReadOptionalBytes(ProjectSettings);
                var cacheBytes = ReadOptionalBytes(PlayModeCache);
                var buildTarget = EditorUserBuildSettings.activeBuildTarget;
                Assert.That(ResourceSystem.Current, Is.Null);

                Assert.That(EditorApplication.ExecuteMenuItem(OpenMenu), Is.True);
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                Assert.That(window.titleContent.text, Is.EqualTo("YL 资源工作台"));
                yield return WaitFor(() => window.rootVisualElement.Q("workbench-shell") != null);
                AssertImportedView(window);
                var overview = window.rootVisualElement.Q("workbench-overview-settings");
                Assert.That(overview.Q<Label>(className: "yl-card-copy").text, Does.Contain("创建"));
                Assert.That(overview.Q("workbench-use-default-settings"), Is.Null);
                Assert.That(window.rootVisualElement.Q("workbench-kpi-grid"), Is.Null);
                Assert.That(window.rootVisualElement.Q("workbench-official-tools").Query<Button>().ToList()
                    .Single(button => button.text == "打开分组").ClassListContains("yl-primary"), Is.True);
                using (var serialized = new SerializedObject(window))
                {
                    Assert.That(serialized.FindProperty("settings").objectReferenceValue, Is.Null);
                }

                Assert.That(AddressableAssetSettingsDefaultObject.SettingsExists, Is.False);
                Assert.That(AssetDatabase.FindAssets("t:AddressableAssetSettings"), Is.EquivalentTo(settingsAssets));
                Assert.That(ReadOptionalBytes(ProjectSettings), Is.EqualTo(configBytes));
                Assert.That(ReadOptionalBytes(PlayModeCache), Is.EqualTo(cacheBytes));
                Assert.That(EditorUserBuildSettings.activeBuildTarget, Is.EqualTo(buildTarget));
                Assert.That(ResourceSystem.Current, Is.Null);
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = previousSelection;
                EditorBuildSettings.RemoveConfigObject(DefaultRegistration);
                EditorBuildSettings.RemoveConfigObject(LegacyRegistration);
                if (previousRegistration)
                {
                    EditorBuildSettings.AddConfigObject(DefaultRegistration, previousRegistration, true);
                }
                if (previousLegacyRegistration)
                {
                    EditorBuildSettings.AddConfigObject(LegacyRegistration, previousLegacyRegistration, true);
                }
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
            Assert.That(Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>(), Is.Empty);
            _restoreWindowState = Restore;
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
                const string SceneTemplate = "Assets/Tests/YLFramework/Fixtures/CommonSystem/Scenes/CommonNeutral.unity";
                var scenePath = root + "/Authoring.unity";
                // 加载有路径的独占副本，兼容隔离宿主已打开一个或多个无路径场景。
                Assert.That(AssetDatabase.CopyAsset(SceneTemplate, scenePath), Is.True);
                dirtyScene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
                Assert.That(dirtyScene.IsValid() && dirtyScene.isLoaded, Is.True);
                var sceneRoots = dirtyScene.GetRootGameObjects();
                Assert.That(EditorSceneManager.MarkSceneDirty(dirtyScene), Is.True);
                foreach (var asset in new Object[] { settings, otherGroup, group, schema })
                {
                    AssetDatabase.SaveAssetIfDirty(asset);
                }

                EditorUtility.SetDirty(group);
                EditorUtility.SetDirty(schema);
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
                entries = window.rootVisualElement.Q<MultiColumnListView>("workbench-entries");
                var search = window.rootVisualElement.Q("workbench-search") as INotifyValueChanged<string>;
                search.value = "workbench-test/match";
                yield return WaitFor(() => entries.itemsSource.Count == 1);
                search.value = "workbench-test/absent";
                yield return WaitFor(() => entries.itemsSource.Count == 0);

                Assert.That(EditorUtility.IsDirty(settings), Is.EqualTo(settingsWereDirty));
                Assert.That(EditorUtility.IsDirty(group), Is.True);
                Assert.That(EditorUtility.IsDirty(schema), Is.True);
                Assert.That(dirtyScene.IsValid() && dirtyScene.isLoaded, Is.True);
                Assert.That(dirtyScene.isDirty, Is.True);
                Assert.That(dirtyScene.path, Is.EqualTo(scenePath));
                Assert.That(dirtyScene.GetRootGameObjects(), Is.EqualTo(sceneRoots));
                Assert.That(settings.activeProfileId, Is.EqualTo(profile));
                Assert.That(EditorUserBuildSettings.activeBuildTarget, Is.EqualTo(buildTarget));
                var filesAfter = ReadAuthoringFiles(root);
                Assert.That(filesAfter.Keys, Is.EquivalentTo(pathsAndBytes.Keys));
                foreach (var file in pathsAndBytes)
                {
                    Assert.That(filesAfter[file.Key], Is.EqualTo(file.Value), file.Key);
                }
                Assert.That(ResourceSystem.Current, Is.Null);
            }
            finally
            {
                RestoreWindowState();
            }

            void Restore()
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = previousSelection;
                if (dirtyScene.IsValid() && dirtyScene.isLoaded)
                {
                    EditorSceneManager.CloseScene(dirtyScene, removeScene: true);
                }
                if (previousScene.IsValid() && previousScene.isLoaded && SceneManager.GetActiveScene() != previousScene)
                {
                    SceneManager.SetActiveScene(previousScene);
                }
                if (AssetDatabase.IsValidFolder(root))
                {
                    AssetDatabase.DeleteAsset(root);
                }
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
                for (var index = 0; index < 14; index++)
                {
                    settings.CreateGroup($"Sidebar Scroll {index:00}", false, false, false, null,
                        typeof(BundledAssetGroupSchema));
                }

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
                var entryCount = windowRoot.Q<Label>("workbench-entry-count");
                Assert.That(windowRoot.Q("workbench-search-slot").Contains(searchElement), Is.True);
                Assert.That(tools.Contains(entryCount), Is.True);
                Assert.That(placeholder.text, Is.EqualTo("搜索资源"));
                Assert.That(searchElement.parent.tooltip, Does.Contain("资源地址、路径、标签或 GUID"));
                yield return WaitFor(() => topbar.layout.height >= 34 && topbar.layout.height <= 48,
                    () => $"Top bar height {topbar.layout.height}, root layout {windowRoot.layout}.");
                var stateDot = windowRoot.Q("workbench-validation-dot");
                var validationStatus = windowRoot.Q<Button>("workbench-validation-status");
                Assert.That(stateDot.ClassListContains("yl-status-neutral"), Is.True);
                Assert.That(ReadTooltip(entryCount), Is.Null.Or.Empty);
                Assert.That(ReadTooltip(validationStatus), Is.Null.Or.Empty);
                Submit(windowRoot.Q<Button>("workbench-validate"));
                var result = windowRoot.Q("workbench-problems");
                yield return WaitFor(() => HasFocusWithin(result));
                Assert.That(ColorUtility.TryParseHtmlString(
                    windowRoot.ClassListContains("yl-dark") ? "#7FD6AD" : "#166B32", out var success), Is.True);
                var successIcon = result.Q("workbench-result-icon");
                yield return WaitFor(() => stateDot.resolvedStyle.backgroundColor == success &&
                    successIcon.resolvedStyle.backgroundImage.texture != null &&
                    successIcon.resolvedStyle.unityBackgroundImageTintColor == success,
                    () => $"校验通过的状态点颜色为 {stateDot.resolvedStyle.backgroundColor}，预期 {success}。");
                CheckAndDismissValidationBar(windowRoot, "yl-status-success", "配置检查通过", false);
                Assert.That(validationStatus.text, Is.EqualTo("配置通过"));
                Assert.That(ReadTooltip(validationStatus), Is.EqualTo("查看上次检查结果"));
                Submit(validationStatus);
                settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, null, true, false);
                var recheck = result.Q<Button>("workbench-result-recheck");
                yield return WaitFor(() => recheck.style.display.value == DisplayStyle.Flex);
                Assert.That(validationStatus.text, Is.EqualTo("已过期"));
                var stale = result.Q("workbench-result-icon");
                Assert.That(stale.ClassListContains("yl-icon-triangle-alert"), Is.True);
                Assert.That(stale.ClassListContains("yl-icon-circle-check"), Is.False);
                Assert.That(result.Q<Label>("workbench-result-message").text, Is.EqualTo("配置已变更，原结果已过期"));
                Assert.That(result.Q("workbench-issue-list").style.display.value, Is.EqualTo(DisplayStyle.None));
                Submit(recheck);
                CheckAndDismissValidationBar(windowRoot, "yl-status-success", "配置检查通过", false);
                Submit(validationStatus);
                yield return WaitFor(() => HasFocusWithin(result));
                SendWindowKey(window, KeyCode.Escape, '\0');
                Assert.That(result.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(HasFocusWithin(validationStatus), Is.True);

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
                var headerBand = entries.Q(className: "unity-multi-column-view__header-container");
                var columns = headerBand.Q(className: "unity-multi-column-header");
                var sidebar = windowRoot.Q("workbench-sidebar-views");
                var detailsHeader = windowRoot.Q(className: "yl-authoring-details-header");
                var pane = windowRoot.Q("workbench-entries-pane");
                yield return WaitFor(() => headerBand.layout.height > 0 && tools.layout.width > 0);
                Assert.That(tools.worldBound.yMax, Is.EqualTo(detailsHeader.worldBound.yMax).Within(1));
                Assert.That(headerBand.worldBound.yMin, Is.EqualTo(tools.worldBound.yMax).Within(1));
                Assert.That(headerBand.worldBound.yMax, Is.EqualTo(sidebar.worldBound.yMax).Within(1));
                Assert.That(headerBand.worldBound.xMin, Is.EqualTo(pane.worldBound.xMin).Within(1));
                Assert.That(headerBand.worldBound.xMax, Is.EqualTo(pane.worldBound.xMax).Within(1));
                Assert.That(headerBand.resolvedStyle.borderBottomWidth, Is.EqualTo(tools.resolvedStyle.borderBottomWidth));
                Assert.That(columns.resolvedStyle.borderBottomWidth, Is.Zero, "原生表头不应再叠加一条底线。");
                Assert.That(columns.Query(className: "unity-multi-column-header__column").ToList()
                    .All(column => column.resolvedStyle.borderRightWidth == 0), Is.True);
                var outline = entries.Q(className: "yl-list-outline");
                Assert.That(outline.pickingMode, Is.EqualTo(PickingMode.Ignore));
                Assert.That(outline.worldBound, Is.EqualTo(entries.worldBound));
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

                windowRoot.style.width = 960;
                yield return WaitFor(() => WidthIs(left, 960), () => DescribeSplitWidths(left, right));
                yield return null;
                Assert.That(tools.worldBound.yMax, Is.EqualTo(detailsHeader.worldBound.yMax).Within(1),
                    $"默认三栏布局的工具栏和详情栏应对齐。工具栏宽度 {tools.layout.width}。");
                Assert.That(entries.columns["type"].visible && entries.columns["labels"].visible, Is.True);
                Assert.That(right.fixedPane.worldBound.xMax, Is.EqualTo(left.worldBound.xMax).Within(0.5f / EditorGUIUtility.pixelsPerPoint),
                    "默认三栏的详情右边缘应贴合工作区。");
                windowRoot.style.width = 1280;
                yield return WaitFor(() => WidthIs(left, 1280), () => DescribeSplitWidths(left, right));

                var groupButton = windowRoot.Q<Button>("workbench-group-" + group.Guid);
                Assert.That(ReadTooltip(groupButton), Is.EqualTo(group.Name));
                Assert.That(searchElement.tooltip, Is.Null.Or.Empty);
                var selectedColor = groupButton.resolvedStyle.backgroundColor;
                Assert.That(groupButton.ClassListContains("yl-group-button-active"), Is.True);
                using (var hover = PointerMoveEvent.GetPooled(new Event
                {
                    type = EventType.MouseMove,
                    mousePosition = groupButton.worldBound.center
                }))
                {
                    groupButton.SendEvent(hover);
                }
                yield return null;
                Assert.That(groupButton.resolvedStyle.backgroundColor, Is.EqualTo(selectedColor));
                groupButton.AddToClassList("yl-is-pressed");
                yield return null;
                Assert.That(groupButton.resolvedStyle.backgroundColor, Is.EqualTo(selectedColor));
                groupButton.RemoveFromClassList("yl-is-pressed");
                Assert.That(groupButton.Query<Label>().ToList().Any(label =>
                    label.text == group.Name && label.resolvedStyle.textOverflow == TextOverflow.Ellipsis), Is.True);
                Assert.That(groupButton.Query<Label>().ToList().Any(label => label.text == "2"), Is.True);

                var detailTitle = windowRoot.Q<Label>("group-policy-title");
                Assert.That(detailTitle.text, Is.EqualTo(group.Name));
                Assert.That(detailTitle.resolvedStyle.whiteSpace, Is.EqualTo(WhiteSpace.Normal));
                Assert.That(detailTitle.contentRect.height, Is.GreaterThan(1.5f * detailTitle.resolvedStyle.fontSize));
                var paths = windowRoot.Q("group-policy-paths");
                var pathDetails = paths.GetFirstAncestorOfType<Foldout>();
                Assert.That(pathDetails.value, Is.False);
                pathDetails.value = true;
                yield return WaitFor(() => paths.layout.height > 0 && paths.resolvedStyle.paddingLeft > 0);
                var policyBounds = paths.GetFirstAncestorOfType<ScrollView>().contentContainer[0].worldBound;
                Assert.That(paths.resolvedStyle.paddingLeft, Is.GreaterThan(0));
                var pathTitle = paths.Q<Label>("group-policy-build-path-title");
                var pathValue = paths.Q<Label>("group-policy-build-path-value");
                Assert.That(pathTitle.resolvedStyle.fontSize, Is.GreaterThan(pathValue.resolvedStyle.fontSize));
                Assert.That(pathValue.resolvedStyle.fontSize, Is.EqualTo(11));
                Assert.That(pathValue.resolvedStyle.whiteSpace, Is.EqualTo(WhiteSpace.Normal));

                yield return VerifySidebarLabelFilter(windowRoot, entries, search,
                    LongLabel, group.Guid, otherGroup.Guid, TaggedAddress, PlainAddress, OtherAddress);
                var sidebarSplit = windowRoot.Q<TwoPaneSplitView>("workbench-sidebar-split");
                float savedGroupHeight = sidebarSplit.fixedPane.layout.height;

                Submit(windowRoot.Q<Button>("workbench-group-all"));
                search.value = OtherAddress;
                yield return WaitFor(() => entries.itemsSource.Count == 1 &&
                    entries.Q("workbench-cell-address")?.Q<Label>()?.text == OtherAddress &&
                    entries.Q<Label>(className: "yl-tag-first") is { } tag && tag.text == LongLabel && tag.layout.width > 0,
                    () => DescribeTable(entries));
                Assert.That(entries.columns["group"].visible, Is.True);
                Assert.That(entries.Q("workbench-cell-address").layout.width,
                    Is.GreaterThan(entries.Q("workbench-cell-group").layout.width));
                var onlyTag = entries.Q<Label>(className: "yl-tag-first");
                Assert.That(onlyTag.resolvedStyle.textOverflow, Is.EqualTo(TextOverflow.Ellipsis));
                Assert.That(onlyTag.layout.width, Is.GreaterThan(0));
                Assert.That(entries.Q<Label>(className: "yl-tag-overflow"), Is.Null);

                Submit(windowRoot.Q<Button>("workbench-group-" + group.Guid));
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
                Assert.That(typePill.parent.layout.width, Is.InRange(83f, 97f));
                var pillStyle = typePill.resolvedStyle;
                var availableTextWidth = typePill.parent.contentRect.width - pillStyle.marginRight -
                    pillStyle.paddingLeft - pillStyle.paddingRight - pillStyle.borderLeftWidth - pillStyle.borderRightWidth;
                foreach (var typeName in new[] { nameof(SceneAsset), nameof(GameObject), nameof(Texture2D), nameof(AudioClip) })
                {
                    var width = typePill.MeasureTextSize(typeName, float.NaN, VisualElement.MeasureMode.Undefined,
                        float.NaN, VisualElement.MeasureMode.Undefined).x;
                    Assert.That(availableTextWidth, Is.GreaterThanOrEqualTo(width), typeName);
                }
                var tags = entries.Q("workbench-cell-labels");
                foreach (var label in labels)
                {
                    Assert.That(tags.tooltip, Does.Contain(label));
                }
                var shownLabels = tags.Query<Label>(className: "yl-tag").ToList()
                    .Where(label => !label.ClassListContains("yl-tag-overflow")).ToArray();
                Assert.That(shownLabels, Is.Not.Empty);
                Assert.That(shownLabels.All(label => labels.Contains(label.text)), Is.True);
                Assert.That(tags.Q<Label>(className: "yl-tag-overflow").text, Is.EqualTo("+" + (labels.Length - shownLabels.Length)));

                entries.SetSelection(0);
                var metadata = windowRoot.Q("workbench-detail-metadata");
                Assert.That(metadata.Query<Label>().ToList().Any(label => label.text == taggedPath), Is.True);
                Assert.That(metadata.Query<Label>().ToList().Any(label => label.text == taggedEntry.guid), Is.True);
                var heading = windowRoot.Q(className: "yl-entry-heading");
                var locateDetail = heading.Q<Button>("workbench-detail-locate");
                Assert.That(locateDetail.text, Is.EqualTo("定位"));
                Assert.That(locateDetail.tooltip, Is.EqualTo("在项目中定位"));
                Assert.That(locateDetail.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(heading.Q<Button>("workbench-detail-group").text, Does.Contain(group.Name));
                Assert.That(windowRoot.Q("workbench-detail-copy").Q<Button>("workbench-copy-address"), Is.Not.Null);
                Assert.That(windowRoot.Q("workbench-detail-copy").Q<Button>("workbench-copy-constant"), Is.Not.Null);
                var labelsScroll = windowRoot.Q<ScrollView>("workbench-inline-label-scroll");
                var labelChips = labelsScroll.Q("workbench-inline-labels");
                yield return WaitFor(() => labelsScroll.layout.height > 0 && labelChips.resolvedStyle.flexWrap == Wrap.Wrap);
                Assert.That(labelsScroll.layout.height, Is.LessThanOrEqualTo(121));
                Assert.That(metadata.parent.worldBound.xMin, Is.EqualTo(policyBounds.xMin).Within(1),
                    "切换分组与条目详情时，卡片左边缘应保持稳定。");
                Assert.That(labelChips.Query<Toggle>().ToList(), Is.Empty);
                Assert.That(labelChips.Query<Button>(className: "yl-entry-label-chip--selected").ToList().Select(chip => chip.text),
                    Is.EquivalentTo(labels));
                var visibleLabels = labelChips.Children().OfType<Button>().Where(chip => chip.userData is string).ToArray();
                Assert.That(visibleLabels.Take(labels.Length).Select(chip => chip.text),
                    Is.EqualTo(labels.OrderBy(label => label, StringComparer.Ordinal)));
                var unassigned = visibleLabels.Skip(labels.Length).Select(chip => chip.text).ToArray();
                Assert.That(unassigned, Is.EqualTo(unassigned.OrderBy(label => label, StringComparer.Ordinal)));
                Assert.That(labelChips.Query<Button>().ToList().Single(chip => chip.text == "unused-label")
                    .ClassListContains("yl-entry-label-chip--selected"), Is.False);

                search.value = PlainAddress;
                yield return WaitFor(() => entries.itemsSource.Count == 1 &&
                    entries.Q("workbench-cell-address")?.Q<Label>()?.text == PlainAddress,
                    () => DescribeTable(entries));
                tags = entries.Q("workbench-cell-labels");
                Assert.That(tags.tooltip ?? "", Does.Not.Contain(labels[0]));
                Assert.That(tags.Q<Label>(className: "yl-tag-overflow"), Is.Null);

                var header = entries.Q(className: "unity-multi-column-header");
                Assert.That(header, Is.Not.Null);
                yield return VerifyTheme(windowRoot, header, searchElement, isDark: true);
                yield return VerifyTheme(windowRoot, header, searchElement, isDark: false);
                yield return VerifyTheme(windowRoot, header, searchElement, isDark: true);
                windowRoot.EnableInClassList("yl-dark", EditorGUIUtility.isProSkin);
                windowRoot.EnableInClassList("yl-light", !EditorGUIUtility.isProSkin);

                Navigate(windowRoot, "overview");
                Assert.That(windowRoot.Q("workbench-problems").style.display.value, Is.EqualTo(DisplayStyle.None));
                var grid = windowRoot.Q("workbench-kpi-grid");
                var cards = grid.Query<VisualElement>(className: "yl-kpi-card").ToList();
                Assert.That(cards, Has.Count.EqualTo(4));
                Assert.That(cards.OfType<Button>().Select(card => card.name),
                    Is.EqualTo(new[] { "workbench-authoring-metric", "workbench-startup-policy" }));
                Assert.That(cards.Where(card => card.focusable), Is.EqualTo(cards.OfType<Button>()));
                var chevrons = grid.Query<YLEditorIcon>(className: "yl-kpi-chevron").ToList();
                Assert.That(chevrons.Select(chevron => chevron.parent), Is.EqualTo(cards.OfType<Button>()));
                yield return WaitFor(() => cards.All(card => card.layout.width > 130),
                    () => $"KPI grid {grid.layout}, cards {string.Join(", ", cards.Select(card => card.layout.ToString()))}.");
                var startupMode = grid.Q<Label>(className: "yl-kpi-status");
                var modeWidth = startupMode.MeasureTextSize(startupMode.text, float.NaN, VisualElement.MeasureMode.Undefined,
                    float.NaN, VisualElement.MeasureMode.Undefined).x;
                Assert.That(startupMode.contentRect.width, Is.GreaterThanOrEqualTo(modeWidth), "启动更新检查的四字状态应该完整显示。");
                Assert.That(startupMode.isElided, Is.False);
                foreach (var chevron in chevrons)
                {
                    Assert.That(chevron.ClassListContains("yl-icon-chevron-right"), Is.True);
                    Assert.That(chevron.resolvedStyle.backgroundImage.texture, Is.Not.Null);
                    Assert.That(chevron.pickingMode, Is.EqualTo(PickingMode.Ignore));
                    Assert.That(chevron.layout.width, Is.GreaterThan(0));
                    Assert.That(chevron.worldBound.xMax, Is.LessThan(chevron.parent.worldBound.xMax));
                    Assert.That(chevron.worldBound.xMin, Is.GreaterThan(chevron.parent.worldBound.center.x));
                    Assert.That(chevron.panel.Pick(chevron.worldBound.center), Is.SameAs(chevron.parent));
                }
                Assert.That(cards.Max(card => card.worldBound.yMin) - cards.Min(card => card.worldBound.yMin), Is.LessThan(2));
                Assert.That(cards.Max(card => card.layout.width) - cards.Min(card => card.layout.width), Is.LessThan(2));
                var settingsCard = windowRoot.Q("workbench-overview-settings");
                Assert.That(settingsCard, Is.Not.Null);
                Assert.That(settingsCard.Q(className: "yl-card-copy"), Is.Null);
                Assert.That(windowRoot.Query<Button>().ToList().Single(button => button.text == "检查配置"),
                    Is.SameAs(windowRoot.Q<Button>("workbench-validate")));
                var profileChip = windowRoot.Q("workbench-active-profile");
                var modeChip = windowRoot.Q("resource-play-mode");
                var check = windowRoot.Q("workbench-validate");
                foreach (var chip in new[] { profileChip, modeChip })
                {
                    Assert.That(chip.worldBound.height, Is.EqualTo(check.worldBound.height).Within(1));
                    Assert.That(chip.worldBound.center.y, Is.EqualTo(check.worldBound.center.y).Within(1));
                }
                Assert.That(cards[3].worldBound.xMax, Is.EqualTo(settingsCard.worldBound.xMax).Within(1f / EditorGUIUtility.pixelsPerPoint));
                windowRoot.style.width = 600;
                yield return WaitFor(() => cards[2].worldBound.yMin > cards[0].worldBound.yMin);
                Assert.That(cards[0].layout.height, Is.LessThan(90));
                AssertAlignedMetrics(cards);
                foreach (var endCard in new[] { cards[1], cards[3] })
                {
                    Assert.That(endCard.worldBound.xMax, Is.EqualTo(settingsCard.worldBound.xMax).Within(1f / EditorGUIUtility.pixelsPerPoint));
                }
                windowRoot.style.width = 1280;
                yield return WaitFor(() => cards[2].worldBound.yMin == cards[0].worldBound.yMin);
                AssertAlignedMetrics(cards);
                var officialTools = windowRoot.Q("workbench-official-tools");
                VerifyActionWidths(officialTools);
                Assert.That(officialTools.Query<Button>().ToList().All(action => action.enabledInHierarchy &&
                    action.ClassListContains("yl-tool-action") && action.worldBound.height >= 25), Is.True);

                Submit(windowRoot.Q<Button>("workbench-startup-policy"));
                var constants = windowRoot.Q("workbench-delivery-constants");
                var content = windowRoot.Q("workbench-delivery-content");
                Assert.That(constants, Is.Not.Null);
                Assert.That(content, Is.Not.Null);
                Submit(constants.Q<Button>("workbench-reference-section-toggle"));
                yield return WaitFor(() => constants.layout.width > 0 && content.layout.width > 0,
                    () => $"Delivery cards {constants.layout} and {content.layout}.");
                VerifyActionWidths(constants);
                VerifyActionWidths(content);

                Navigate(windowRoot, "overview");
                Submit(windowRoot.Q<Button>("workbench-authoring-metric"));
                Assert.That(windowRoot.Q("workbench-search"), Is.SameAs(searchElement));
                Assert.That(windowRoot.Q("workbench-search-slot").Contains(searchElement), Is.True);
                Assert.That(search.value, Is.EqualTo(PlainAddress));
                search.value = TaggedAddress;
                var reopened = windowRoot.Q<MultiColumnListView>("workbench-entries");
                yield return WaitFor(() => reopened.itemsSource.Count == 1 &&
                    reopened.Q("workbench-cell-address")?.Q<Label>()?.text == TaggedAddress,
                    () => DescribeTable(reopened));
                var reopenedSplit = windowRoot.Q<TwoPaneSplitView>("workbench-sidebar-split");
                Assert.That(reopenedSplit, Is.Not.SameAs(sidebarSplit));
                yield return WaitFor(() => reopenedSplit.fixedPane != null &&
                    Mathf.Abs(reopenedSplit.fixedPane.layout.height - savedGroupHeight) < 1.5f,
                    () => $"保存的分组高度 {savedGroupHeight}，重开后 {reopenedSplit.fixedPane?.layout.height}。");
                Assert.That(placeholder.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));

                reopened.columns["type"].visible = false;
                reopened.sortColumnDescriptions.Add(new SortColumnDescription("labels", SortDirection.Descending));
                windowRoot.style.width = 540;
                var narrowAuthoring = windowRoot.Q("workbench-authoring");
                yield return WaitFor(() => WidthIs(narrowAuthoring, 540) ||
                    (narrowAuthoring.layout.width > 0 && narrowAuthoring.layout.width < 960),
                    () => $"Narrow authoring layout {narrowAuthoring.layout}, root {windowRoot.layout}.");
                var narrowActions = windowRoot.Q<Button>("workbench-more-actions");
                var narrowTools = windowRoot.Q("workbench-entry-tools");
                Assert.That(narrowActions.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(narrowActions.worldBound.xMax, Is.LessThanOrEqualTo(narrowTools.worldBound.xMax + 1));
                var dropZone = windowRoot.Q("workbench-entry-drop-zone");
                Assert.That(dropZone.worldBound.xMax, Is.EqualTo(narrowAuthoring.worldBound.xMax).Within(0.5f / EditorGUIUtility.pixelsPerPoint),
                    "折叠详情后资源列表的拖放边线不能被裁掉。");
                Assert.That(searchElement.resolvedStyle.width, Is.GreaterThan(80));
                yield return WaitFor(() => !reopened.columns["type"].visible && !reopened.columns["labels"].visible);
                Assert.That(reopened.columns["address"].visible, Is.True);
                Assert.That(reopened.sortedColumns.Single().columnName, Is.EqualTo("labels"));
                Assert.That(ReadTooltip(windowRoot.Q<Button>("workbench-group-" + group.Guid)), Is.EqualTo(group.Name));
                Assert.That(((ResourceWorkbenchQuery.Row)reopened.itemsSource[0]).Address, Is.EqualTo(TaggedAddress));
                Assert.That(search.value, Is.EqualTo(TaggedAddress));
                group.GetSchema<BundledAssetGroupSchema>().IncludeInBuild = false;
                // 等 Schema 的延迟刷新更新分组徽章，再检查配置，避免测量已被替换的旧问题行。
                yield return WaitFor(() => windowRoot.Q("workbench-group-" + group.Guid)
                    .Query<Label>(className: "yl-group-status-warning").ToList().Any(label => label.text == "已排除"));
                Submit(windowRoot.Q<Button>("workbench-validate"));
                yield return WaitFor(() => windowRoot.Q(className: "yl-issue-row")?.layout.height > 0);
                var issue = windowRoot.Q<Foldout>(className: "yl-issue-row");
                Assert.That(issue.value, Is.False);
                issue.value = true;
                var issueActions = issue.Q(className: "yl-issue-actions");
                Assert.That(issueActions, Is.Not.Null);
                var issueDetail = issue.Q<Label>(className: "yl-issue-detail");
                yield return WaitFor(() => issueActions.layout.height > 0);
                Assert.That(searchElement.layout.width, Is.GreaterThan(80f));
                Assert.That(searchElement.worldBound.yMax, Is.LessThanOrEqualTo(narrowActions.worldBound.yMin));
                Assert.That(issueActions.worldBound.yMin, Is.GreaterThanOrEqualTo(issueDetail.worldBound.yMax));
                Assert.That(issueActions.worldBound.xMax, Is.LessThanOrEqualTo(issue.worldBound.xMax + 1));
                var issueTitle = issue.text.Substring("提示 · ".Length);
                yield return AssertClipboardCopy(issueTitle + "\n" + issueDetail.text,
                    () => Submit(issue.Q<Button>("workbench-issue-copy")));
                CheckAndDismissValidationBar(windowRoot, "yl-status-warning", "提示", true);
                Submit(windowRoot.Q<Button>("workbench-toggle-groups"));
                yield return WaitFor(() => windowRoot.Q("workbench-groups").parent.resolvedStyle.display == DisplayStyle.None);
                Submit(validationStatus);
                yield return WaitFor(() => HasFocusWithin(result));
                issue.value = true;
                var locateGroup = issueActions.Query<Button>().ToList().Single(button => button.text == "定位分组");
                locateGroup.Focus();
                yield return WaitFor(() => HasFocusWithin(locateGroup));
                Submit(locateGroup);
                var locatedDrawer = windowRoot.Q("workbench-details-drawer");
                yield return WaitFor(() => HasFocusWithin(locatedDrawer.Q("group-policy-in-build")),
                    () => $"定位分组后的焦点 {windowRoot.focusController.focusedElement}，检查结果 {result.style.display.value}。");
                Assert.That(locatedDrawer.Q<Label>("group-policy-title").text, Is.EqualTo(group.Name));
                Assert.That(result.style.display.value, Is.EqualTo(DisplayStyle.None));
                windowRoot.style.width = 1280;
                yield return WaitFor(() => reopened.columns["labels"].visible);
                Assert.That(reopened.columns["type"].visible, Is.False);
                Assert.That(reopened.sortedColumns.Single().columnName, Is.EqualTo("labels"));

                windowRoot.style.width = 540;
                Navigate(windowRoot, "delivery");
                Submit(validationStatus);
                yield return WaitFor(() => HasFocusWithin(result));
                locateGroup.Focus();
                yield return WaitFor(() => HasFocusWithin(locateGroup));
                Submit(locateGroup);
                yield return WaitFor(() => HasFocusWithin(windowRoot.Q("workbench-details-drawer")?.Q("group-policy-in-build")),
                    () => $"跨页定位后的焦点 {windowRoot.focusController.focusedElement}。");
                Assert.That(result.style.display.value, Is.EqualTo(DisplayStyle.None));
                Submit(validationStatus);
                yield return WaitFor(() => HasFocusWithin(locateGroup) && issue.value &&
                    windowRoot.Q("workbench-details-drawer").resolvedStyle.display == DisplayStyle.None,
                    () => $"从窄窗分组详情返回检查结果的焦点 {windowRoot.focusController.focusedElement}。");
                Submit(windowRoot.Q<Button>("workbench-result-close"));
                yield return WaitFor(() => HasFocusWithin(validationStatus));
                Assert.That(ResourceSystem.Current, Is.Null);
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = previousSelection;
                if (AssetDatabase.IsValidFolder(root))
                {
                    AssetDatabase.DeleteAsset(root);
                }
            }
        }

        [UnityTest]
        public IEnumerator ProjectCommandsUseTheDisplayedSettingsAndLocateInheritedRegistration()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True);
            var previousSelection = Selection.objects;
            var root = "Assets/YLWorkbenchMenu-" + Guid.NewGuid().ToString("N");
            ResourceWorkbenchWindow window = null;
            try
            {
                AssetDatabase.CreateFolder("Assets", Path.GetFileName(root));
                var owner = AddressableAssetSettings.Create(root + "/Config", "Settings", true, true);
                owner.DisableCatalogUpdateOnStartup = true;
                var group = owner.DefaultGroup;
                var folderGuid = AssetDatabase.CreateFolder(root, "Icons");
                var folderAddress = "ui/icons/" + new string('a', 150);
                group.Settings.CreateOrMoveEntry(folderGuid, group).SetAddress(folderAddress);
                var childPath = root + "/Icons/child.txt";
                var freePath = root + "/unregistered.txt";
                File.WriteAllText(childPath, "child");
                File.WriteAllText(freePath, "free");
                AssetDatabase.ImportAsset(childPath, ImportAssetOptions.ForceSynchronousImport);
                AssetDatabase.ImportAsset(freePath, ImportAssetOptions.ForceSynchronousImport);

                var prefabPath = root + "/Panel.prefab";
                var instance = new GameObject("Panel");
                GameObject prefab;
                try
                {
                    prefab = PrefabUtility.SaveAsPrefabAsset(instance, prefabPath);
                }
                finally
                {
                    Object.DestroyImmediate(instance);
                }
                var prefabGuid = AssetDatabase.AssetPathToGUID(prefabPath);
                owner.CreateOrMoveEntry(prefabGuid, group).SetAddress("ui/panel");

                ResourceWorkbenchWindow.OpenForSelection(group);
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var visual = window.rootVisualElement;
                yield return WaitFor(() => visual.Q<MultiColumnListView>("workbench-entries")?.panel != null);
                var table = visual.Q<MultiColumnListView>("workbench-entries");
                var validate = typeof(ResourceWorkbenchAssetsMenu).GetMethod("ValidateWorkbench",
                    BindingFlags.NonPublic | BindingFlags.Static);
                Assert.That(validate, Is.Not.Null);
                var search = (INotifyValueChanged<string>)visual.Q("workbench-search");
                var childGuid = AssetDatabase.AssetPathToGUID(childPath);
                int folderIndex = table.itemsSource.Cast<ResourceWorkbenchQuery.Row>().ToList()
                    .FindIndex(row => row.AssetGuid == folderGuid);
                Assert.That(folderIndex, Is.GreaterThanOrEqualTo(0));
                Button FolderToggle() => table.GetRootElementForIndex(folderIndex)?.Q<Button>("workbench-folder-toggle");
                yield return WaitFor(() => FolderToggle()?.worldBound.width > 0);
                var caption = FolderToggle().parent.Q<Label>(className: "yl-entry-cell-text");
                var disclosure = FolderToggle().Q<YLEditorIcon>();
                Assert.That(disclosure.resolvedStyle.backgroundImage.texture, Is.Not.Null);
                Assert.That(disclosure.pickingMode, Is.EqualTo(PickingMode.Ignore));
                Assert.That(FolderToggle().ClassListContains("yl-folder-expanded"), Is.False);
                Assert.That(caption.text, Is.EqualTo(folderAddress));
                Assert.That(ReadTooltip(caption), Does.Contain(folderAddress).And.Contain(root + "/Icons"));
                Assert.That(ReadTooltip(FolderToggle()), Is.EqualTo("展开继承条目"));
                SendPointerClick(FolderToggle(), 0);
                yield return WaitFor(() => table.itemsSource.Cast<ResourceWorkbenchQuery.Row>()
                    .Any(row => row.AssetGuid == childGuid && row.IsInherited));
                yield return WaitFor(() => FolderToggle()?.worldBound.width > 0);
                Assert.That(ReadTooltip(FolderToggle()), Is.EqualTo("折叠继承条目"));
                Assert.That(FolderToggle().ClassListContains("yl-folder-expanded"), Is.True);
                SendPointerClick(FolderToggle(), 0);
                yield return WaitFor(() => table.itemsSource.Cast<ResourceWorkbenchQuery.Row>()
                    .All(row => row.AssetGuid != childGuid));
                search.value = "CHILD";
                yield return WaitFor(() => table.itemsSource.Cast<ResourceWorkbenchQuery.Row>()
                    .Any(row => row.AssetGuid == childGuid));
                var found = table.itemsSource.Cast<ResourceWorkbenchQuery.Row>().ToArray();
                Assert.That(found.Select(row => row.AssetGuid), Is.EqualTo(new[] { folderGuid, childGuid }));
                Assert.That(found[1].CanEdit, Is.False);
                Assert.That(visual.Q<Label>("workbench-entry-count").text, Is.EqualTo("筛选命中 1 项"));
                search.value = "";
                yield return WaitFor(() => table.itemsSource.Cast<ResourceWorkbenchQuery.Row>()
                    .Any(row => row.AssetGuid == prefabGuid));
                Assert.That(table.itemsSource.Cast<ResourceWorkbenchQuery.Row>().Select(row => row.AssetGuid),
                    Is.EquivalentTo(new[] { folderGuid, prefabGuid }));
                search.value = "child.txt";
                yield return WaitFor(() => table.itemsSource.Cast<ResourceWorkbenchQuery.Row>()
                    .Any(row => row.IsInherited));
                table.SetSelection(0);
                Submit(visual.Query<Button>().ToList().Single(button => button.text == "查看全部成员"));
                Assert.That(search.value, Is.Empty);
                Assert.That(table.itemsSource.Cast<ResourceWorkbenchQuery.Row>().Select(row => row.AssetGuid),
                    Is.EquivalentTo(new[] { folderGuid, childGuid, prefabGuid }));
                search.value = "previous filter";

                Selection.activeObject = prefab;
                Assert.That(validate.Invoke(null, null), Is.True);
                ResourceWorkbenchAssetsMenu.OpenWorkbench();
                yield return WaitFor(() => table.selectedItem is ResourceWorkbenchQuery.Row row && row.AssetGuid == prefabGuid);
                Assert.That(search.value, Is.Empty);

                Selection.activeObject = AssetDatabase.LoadMainAssetAtPath(childPath);
                Assert.That(validate.Invoke(null, null), Is.True);
                ResourceWorkbenchAssetsMenu.OpenWorkbench();
                yield return WaitFor(() => table.selectedItem is ResourceWorkbenchQuery.Row row && row.AssetGuid == folderGuid);
                Navigate(visual, "overview");
                Submit(visual.Q<Button>("workbench-authoring-metric"));
                table = visual.Q<MultiColumnListView>("workbench-entries");
                Assert.That(((ResourceWorkbenchQuery.Row)table.selectedItem).AssetGuid, Is.EqualTo(folderGuid));

                Navigate(visual, "overview");
                Submit(visual.Q<Button>("workbench-startup-policy"));
                Assert.That(visual.Q("workbench-delivery-preflight"), Is.Not.Null);
                Submit(visual.Q<Button>("workbench-validate"));
                Assert.That(visual.Q("workbench-delivery-preflight"), Is.Not.Null);
                Assert.That(visual.Q("workbench-problems").style.display.value, Is.EqualTo(DisplayStyle.Flex));

                var free = AssetDatabase.LoadMainAssetAtPath(freePath);
                Selection.activeObject = free;
                Assert.That(validate.Invoke(null, null), Is.False);
                Assert.That(ResourceWorkbenchAssetsMenu.CanAddSelectedAssets(), Is.True);
                Selection.objects = new Object[] { free, prefab };
                Assert.That(validate.Invoke(null, null), Is.False);
                ResourceWorkbenchAssetsMenu.AddSelectedAssets();
                yield return WaitFor(() => visual.Q("workbench-edit-preview") != null);
                Assert.That(visual.Q("workbench-topbar").enabledInHierarchy, Is.False);
                Assert.That(visual.Q<ListView>("workbench-add-sources").itemsSource.Count, Is.EqualTo(2));
                Submit(visual.Q<Button>("workbench-cancel-edit"));
                Assert.That(visual.Q("workbench-topbar").enabledInHierarchy, Is.True);
                Assert.That(owner.FindAssetEntry(AssetDatabase.AssetPathToGUID(freePath)), Is.Null);
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = previousSelection;
                if (AssetDatabase.IsValidFolder(root))
                {
                    AssetDatabase.DeleteAsset(root);
                }
            }
        }

        [UnityTest]
        public IEnumerator ProfileChipUsesTheWindowThemeAndSwitchesOnlyOnAnExplicitChoice()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True);
            const string Profile = "美术预览 · 正式交付环境与本地构建的长名称";
            var folder = "Assets/YLWorkbenchProfileMenu-" + Guid.NewGuid().ToString("N");
            var selection = Selection.objects;
            ResourceWorkbenchWindow window = null;
            try
            {
                AssetDatabase.CreateFolder("Assets", Path.GetFileName(folder));
                var settings = AddressableAssetSettings.Create(folder + "/Config", "Settings", true, true);
                var original = settings.activeProfileId;
                var alternate = settings.profileSettings.AddProfile(Profile, original);
                AssetDatabase.SaveAssetIfDirty(settings);
                var path = AssetDatabase.GetAssetPath(settings);
                var bytes = File.ReadAllBytes(path);
                ResourceWorkbenchWindow.OpenForSelection(settings);
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var view = window.rootVisualElement;
                window.Focus();
                yield return WaitFor(() => view.Q<Button>("workbench-active-profile")?.worldBound.width > 0);
                var chip = view.Q<Button>("workbench-active-profile");
                foreach (var isDark in new[] { true, false })
                {
                    view.EnableInClassList("yl-dark", isDark);
                    view.EnableInClassList("yl-light", !isDark);
                    chip.Focus();
                    yield return WaitFor(() => HasFocusWithin(chip));
                    Submit(chip);
                    var menu = FindWorkbenchMenu(view);
                    Assert.That(menu, Is.Not.Null);
                    Assert.That(menu.ClassListContains(isDark ? "yl-dark" : "yl-light"), Is.True);
                    ColorUtility.TryParseHtmlString(isDark ? "#2A313C" : "#FFFFFF", out var raised);
                    yield return WaitFor(() => menu.resolvedStyle.backgroundColor == raised,
                        () => $"菜单底色 {menu.resolvedStyle.backgroundColor}，预期 {raised}");
                    var item = MenuItems(menu).Single(row => MenuCaption(row) == Profile);
                    Assert.That(ResourceGroupPolicyEdits.ReadActiveProfileId(settings), Is.EqualTo(original));
                    Assert.That(EditorUtility.IsDirty(settings), Is.False);
                    if (isDark)
                    {
                        yield return WaitFor(() => HasFocusWithin(menu), () =>
                            $"窗口焦点 {EditorWindow.focusedWindow}，当前控件 {view.focusController.focusedElement}。");
                        var menuFocus = (VisualElement)view.focusController.focusedElement;
                        using (var cancel = NavigationCancelEvent.GetPooled())
                        {
                            cancel.target = menuFocus;
                            menuFocus.SendEvent(cancel);
                        }
                        yield return WaitFor(() => FindWorkbenchMenu(view) == null);
                    }
                    else
                    {
                        yield return WaitFor(() => item.layout.height > 0);
                        SendPointerClick(item, 0);
                        yield return WaitFor(() => chip.text.Contains(Profile) && FindWorkbenchMenu(view) == null && chip.isElided);
                        Assert.That(ReadTooltip(chip), Does.Contain(Profile).And.Contain(path));
                    }
                    Assert.That(File.ReadAllBytes(path), Is.EqualTo(bytes));
                }
                Assert.That(ResourceGroupPolicyEdits.ReadActiveProfileId(settings), Is.EqualTo(alternate));
                Undo.PerformUndo();
                yield return WaitFor(() => !chip.text.Contains(Profile));
                Assert.That(ResourceGroupPolicyEdits.ReadActiveProfileId(settings), Is.EqualTo(original));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(bytes));
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = selection;
                if (AssetDatabase.IsValidFolder(folder))
                {
                    AssetDatabase.DeleteAsset(folder);
                }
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
                {
                    window.Close();
                }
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
            const string DefaultFolder = AddressableAssetSettingsDefaultObject.kDefaultConfigFolder;
            const string DefaultObject = DefaultFolder + "/DefaultObject.asset";
            string hiddenDefault = root + "/HostDefaultObject.asset";
            bool hasDefaultFolder = AssetDatabase.IsValidFolder(DefaultFolder);
            bool hasHiddenExistingDefault = false;
            bool hasInstalledLegacyRegistration = false;
            ResourceWorkbenchWindow window = null;
            try
            {
                Assert.That(AssetDatabase.CreateFolder("Assets", Path.GetFileName(root)), Is.Not.Empty);
                Assert.That(AssetDatabase.CreateFolder(root, "Configuration"), Is.Not.Empty);
                Assert.That(AssetDatabase.CreateFolder(root, "Folder"), Is.Not.Empty);
                if (!hasDefaultFolder)
                {
                    Assert.That(AssetDatabase.CreateFolder("Assets", Path.GetFileName(DefaultFolder)), Is.Not.Empty);
                }
                if (File.Exists(DefaultObject))
                {
                    Assert.That(AssetDatabase.MoveAsset(DefaultObject, hiddenDefault), Is.Empty);
                    hasHiddenExistingDefault = true;
                }

                var settings = AddressableAssetSettings.Create(root + "/Configuration", "Settings", true, true);
                settings.DisableCatalogUpdateOnStartup = true;
                var group = settings.DefaultGroup;
                string groupGuid = group.Guid;
                string folderGuid = AssetDatabase.AssetPathToGUID(root + "/Folder");
                var folder = settings.CreateOrMoveEntry(folderGuid, group);
                folder.SetAddress("workbench-test/folder");
                Assert.That(AssetDatabase.CreateFolder(root + "/Folder", "Icons"), Is.Not.Empty);
                string childPath = root + "/Folder/Icons/child.txt";
                File.WriteAllText(childPath, "inherited");
                AssetDatabase.ImportAsset(childPath, ImportAssetOptions.ForceSynchronousImport);
                string childGuid = AssetDatabase.AssetPathToGUID(childPath);
                Assert.That(childGuid, Is.Not.Empty);
                var ownedQuery = new ResourceWorkbenchQuery(settings);
                Assert.That(ownedQuery.FindSourceFolder(group, childGuid)?.AssetGuid, Is.EqualTo(folderGuid));
                var closed = Array.Empty<(AddressableAssetGroup Group, string Guid)>();
                var terms = new[]
                {
                    "child", "CHILD.txt", "Icons/child", root + "/Folder/Icons", childPath, childGuid.ToUpperInvariant()
                };
                foreach (var term in terms)
                {
                    var matches = ownedQuery.FindRows(group, term, null, closed);
                    Assert.That(matches.Select(row => row.AssetGuid), Is.EqualTo(new[] { folderGuid, childGuid }));
                    var match = matches[1];
                    Assert.That(match.SourceGuid, Is.EqualTo(folderGuid));
                    Assert.That(match.AssetGuid, Is.EqualTo(childGuid));
                    Assert.That(match.CanEdit, Is.False);
                    ownedQuery.Sort(matches, "address", descending: true, keepSources: true);
                    Assert.That(matches.Select(row => row.AssetGuid), Is.EqualTo(new[] { folderGuid, childGuid }));
                }
                Assert.That(ownedQuery.FindRows(group, "child", null, closed, showMissingOnly: true), Is.Empty);
                Assert.That(ownedQuery.FindRows(group, "child", new ResourceWorkbenchQuery.LabelFilter("absent"), closed),
                    Is.Empty);
                Assert.That(ownedQuery.FindRows(group, "", null, closed).Select(row => row.AssetGuid),
                    Is.EqualTo(new[] { folderGuid }));

                const string PreviousName = "saved";
                var unrelated = ScriptableObject.CreateInstance<ContentUpdateGroupSchema>();
                unrelated.name = PreviousName;
                string unrelatedPath = root + "/Unrelated.asset";
                AssetDatabase.CreateAsset(unrelated, unrelatedPath);
                AssetDatabase.SaveAssetIfDirty(settings);
                AssetDatabase.SaveAssetIfDirty(group);
                var groupPath = AssetDatabase.GetAssetPath(group);
                Assert.That(File.ReadAllText(groupPath), Does.Contain(folderGuid),
                    "Persist the registered entry before overriding the group's serialized owner.");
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
                hasInstalledLegacyRegistration = true;
                defaultCache.SetValue(null, null);
                Assert.That(AddressableAssetSettingsDefaultObject.SettingsExists, Is.False);
                unrelated.name = "edited";
                EditorUtility.SetDirty(unrelated);

                var bytes = File.ReadAllBytes(unrelatedPath);
                var groupBytes = File.ReadAllBytes(groupPath);
                Assert.That(group.GetAssetEntry(folderGuid), Is.Not.Null,
                    "Removing ownership must leave the registered folder in the fixture.");
                const string ProjectSettings = "ProjectSettings/EditorBuildSettings.asset";
                var registrationBytes = ReadOptionalBytes(ProjectSettings);
                Selection.activeObject = settings;
                ResourceWorkbenchWindow.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var windowRoot = window.rootVisualElement;
                windowRoot.style.width = 900;
                yield return WaitFor(() =>
                    windowRoot.Q<Button>("workbench-view-details")?.resolvedStyle.display == DisplayStyle.Flex &&
                    windowRoot.Q<MultiColumnListView>("workbench-entries")?.itemsSource is IList rows &&
                    rows.OfType<ResourceWorkbenchQuery.Row>().Any(row => row.AssetGuid == folderGuid),
                    () => $"Expected group {groupGuid}, entry {folderGuid}; current table " +
                        DescribeTable(windowRoot.Q<MultiColumnListView>("workbench-entries")));
                var entries = windowRoot.Q<MultiColumnListView>("workbench-entries");
                int folderIndex = ((IEnumerable)entries.itemsSource).OfType<ResourceWorkbenchQuery.Row>()
                    .ToList().FindIndex(row => row.AssetGuid == folderGuid);
                Assert.That(folderIndex, Is.GreaterThanOrEqualTo(0));
                yield return WaitFor(() => entries.GetRootElementForIndex(folderIndex)?.Q("workbench-cell-address") != null);
                var folderToggle = entries.GetRootElementForIndex(folderIndex).Q<Button>("workbench-folder-toggle");
                Assert.That(folderToggle?.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                entries.SetSelection(folderIndex);
                var copy = windowRoot.Q<Button>("workbench-copy-constant");
                Assert.That(copy.enabledSelf, Is.False);
                Assert.That(copy.tooltip, Does.Contain("归属"));
                var details = window.rootVisualElement.Q("workbench-entry-details");
                var showDetails = window.rootVisualElement.Q<Button>("workbench-view-details");
                Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.None));
                Submit(showDetails);
                Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                var expand = details.Query<Button>().ToList().Single(button => button.text == "展开继承条目");
                Submit(expand);
                Assert.That(window.rootVisualElement.Q<HelpBox>("workbench-feedback").text, Does.Contain("归属"));

                var query = new ResourceWorkbenchQuery(settings);
                var expanded = new HashSet<(AddressableAssetGroup Group, string Guid)> { (group, folderGuid) };
                Assert.That(query.FindRows(group, "", null, expanded).Select(row => row.AssetGuid), Is.EqualTo(new[] { folderGuid }));
                Assert.That(query.FindRows(group, "child", null, closed), Is.Empty);
                Assert.That(query.FindSourceFolder(group, childGuid), Is.Null);
                Assert.That(ResourceAddressablesAuthoring.FindEntryByGuid(settings, childGuid), Is.Null);
                Assert.That(() => ResourceAddressablesAuthoring.FindUniqueEntry(settings, "workbench-test/folder/Icons/child.txt"),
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
                Assert.That(File.Exists(DefaultObject), Is.False);
                Assert.That(ReadOptionalBytes(ProjectSettings), Is.EqualTo(registrationBytes));
                Assert.That(File.ReadAllBytes(AssetDatabase.GetAssetPath(group)), Is.EqualTo(groupBytes));
                Assert.That(File.ReadAllBytes(unrelatedPath), Is.EqualTo(bytes));
                Assert.That(EditorUtility.IsDirty(unrelated), Is.True);
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = previousSelection;
                EditorBuildSettings.RemoveConfigObject(DefaultRegistration);
                EditorBuildSettings.RemoveConfigObject(LegacyRegistration);
                if (hasInstalledLegacyRegistration && File.Exists(DefaultObject))
                {
                    AssetDatabase.DeleteAsset(DefaultObject);
                }
                if (hasHiddenExistingDefault)
                {
                    Assert.That(AssetDatabase.MoveAsset(hiddenDefault, DefaultObject), Is.Empty);
                }
                if (previousRegistration)
                {
                    EditorBuildSettings.AddConfigObject(DefaultRegistration, previousRegistration, true);
                }
                if (previousLegacyRegistration)
                {
                    EditorBuildSettings.AddConfigObject(LegacyRegistration, previousLegacyRegistration, true);
                }
                defaultCache.SetValue(null, previousCache);
                if (AssetDatabase.IsValidFolder(root))
                {
                    AssetDatabase.DeleteAsset(root);
                }
                if (!hasDefaultFolder && Directory.Exists(DefaultFolder) && !Directory.EnumerateFileSystemEntries(DefaultFolder).Any())
                {
                    AssetDatabase.DeleteAsset(DefaultFolder);
                }
            }
        }

        [UnityTest]
        public IEnumerator GroupCreationPreviewListsMissingDirectoriesSeparatelyFromAssets()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            const string GroupName = "Preview Standard Group";
            var previousSelection = Selection.objects;
            var root = "Assets/WorkbenchGroupPaths" + Guid.NewGuid().ToString("N");
            ResourceWorkbenchWindow window = null;
            try
            {
                var settings = AddressableAssetSettings.Create(root, "Settings", createDefaultGroups: false, isPersisted: true);
                var groupDirectory = root + "/AssetGroups";
                var schemaDirectory = groupDirectory + "/Schemas";
                Assert.That(settings.groups, Is.Empty);
                Assert.That(Directory.Exists(groupDirectory), Is.False);
                Assert.That(Directory.Exists(schemaDirectory), Is.False);
                var settingsPath = AssetDatabase.GetAssetPath(settings);
                var savedBefore = File.ReadAllBytes(settingsPath);

                Selection.activeObject = settings;
                ResourceWorkbenchWindow.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var view = window.rootVisualElement;
                yield return WaitFor(() => view.Q<Button>("workbench-new-group") != null);
                Submit(view.Q<Button>("workbench-new-group"));
                var dialog = view.Q("workbench-group-lifecycle");
                dialog.Q<TextField>("workbench-group-name").value = GroupName;
                Submit(dialog.Q<Button>("workbench-group-lifecycle-recheck"));

                var paths = dialog.Q("workbench-group-lifecycle-paths");
                Assert.That(paths, Is.Not.Null);
                Assert.That(LabelsIn("workbench-group-lifecycle-settings-asset"), Is.EqualTo(new[]
                {
                    "更新资源设置", settingsPath
                }));
                var assets = LabelsIn("workbench-group-lifecycle-group-assets");
                Assert.That(assets[0], Is.EqualTo("创建分组和标准 Schema"));
                Assert.That(assets.Skip(1), Is.EquivalentTo(new[]
                {
                    groupDirectory + "/" + GroupName + ".asset",
                    schemaDirectory + "/" + GroupName + "_BundledAssetGroupSchema.asset",
                    schemaDirectory + "/" + GroupName + "_ContentUpdateGroupSchema.asset"
                }));
                Assert.That(LabelsIn("workbench-group-lifecycle-new-folders"), Is.EqualTo(new[]
                {
                    "新建目录", groupDirectory, schemaDirectory
                }));
                var listedPaths = paths.Query<Label>(className: "yl-policy-path-value").ToList().Select(label => label.text);
                Assert.That(listedPaths, Is.Unique);
                Assert.That(Directory.Exists(groupDirectory), Is.False);
                Assert.That(Directory.Exists(schemaDirectory), Is.False);
                Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(savedBefore));

                string[] LabelsIn(string sectionName)
                {
                    var section = paths.Q(sectionName);
                    Assert.That(section, Is.Not.Null, sectionName);
                    return section.Query<Label>().ToList().Select(label => label.text).ToArray();
                }
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = previousSelection;
                if (AssetDatabase.IsValidFolder(root))
                {
                    AssetDatabase.DeleteAsset(root);
                }
            }
        }

        [UnityTest]
        public IEnumerator GroupLifecycleKeepsDraftDuringRecheckAndUpdatesDefaultBadges()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            const string GroupName = "Workbench Lifecycle Test";
            var previousSelection = Selection.objects;
            EditorBuildSettings.TryGetConfigObject(DefaultRegistration, out Object previousRegistration);
            EditorBuildSettings.TryGetConfigObject(LegacyRegistration, out Object previousLegacyRegistration);
            var defaultCache = typeof(AddressableAssetSettingsDefaultObject)
                .GetField("s_DefaultSettingsObject", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(defaultCache, Is.Not.Null);
            var previousCache = defaultCache.GetValue(null);
            var previousSettings = previousRegistration ? AddressableAssetSettingsDefaultObject.GetSettings(false) : null;
            var root = "Assets/WorkbenchLifecycleView" + Guid.NewGuid().ToString("N");
            var sentinelPath = root + "/Other.asset";
            ResourceWorkbenchWindow window = null;
            try
            {
                Directory.CreateDirectory(root);
                AssetDatabase.Refresh();
                var settings = AddressableAssetSettings.Create(root, "Settings", true, true);
                var original = settings.DefaultGroup;

                // Write a separate registration to keep the former default asset intact.
                var registration = ScriptableObject.CreateInstance<AddressableAssetSettingsDefaultObject>();
                using (var data = new SerializedObject(registration))
                {
                    data.FindProperty("m_AddressableAssetSettingsGuid").stringValue =
                        AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(settings));
                    data.ApplyModifiedPropertiesWithoutUndo();
                }
                AssetDatabase.CreateAsset(registration, root + "/DefaultObject.asset");
                EditorBuildSettings.RemoveConfigObject(LegacyRegistration);
                EditorBuildSettings.AddConfigObject(DefaultRegistration, registration, true);
                defaultCache.SetValue(null, settings);
                Assert.That(AddressableAssetSettingsDefaultObject.GetSettings(false), Is.SameAs(settings));
                Assert.That(ResourcePlayModeScripts.IsProjectDefault(settings), Is.True);

                Selection.activeObject = settings;
                ResourceWorkbenchWindow.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                yield return WaitFor(() => window.rootVisualElement.Q("workbench-authoring") != null);
                Navigate(window.rootVisualElement, "overview");
                window.rootVisualElement.Q<ObjectField>("workbench-settings").value = null;
                var emptySettings = window.rootVisualElement.Q("workbench-overview-settings");
                var useDefault = emptySettings.Q<Button>("workbench-use-default-settings");
                Assert.That(useDefault, Is.Not.Null);
                Assert.That(emptySettings.Q(className: "yl-card-copy"), Is.Null);
                Assert.That(window.rootVisualElement.Q("workbench-kpi-grid"), Is.Null);
                Assert.That(window.rootVisualElement.Q("workbench-official-tools").Q(className: "yl-primary"), Is.Null);
                Submit(useDefault);
                Assert.That(window.rootVisualElement.Q("workbench-authoring"), Is.Not.Null);
                Navigate(window.rootVisualElement, "overview");
                Assert.That(window.rootVisualElement.Q<ObjectField>("workbench-settings").value, Is.SameAs(settings));
                Assert.That(window.rootVisualElement.Q("workbench-kpi-grid"), Is.Not.Null);

                var sentinel = ScriptableObject.CreateInstance<ContentUpdateGroupSchema>();
                sentinel.name = "Saved";
                AssetDatabase.CreateAsset(sentinel, sentinelPath);
                AssetDatabase.SaveAssets();
                yield return null;

                var saved = File.ReadAllBytes(sentinelPath);
                var groupsBefore = settings.groups.Count;
                var previousGroups = previousSettings ? previousSettings.groups.ToArray() : null;
                string previousSettingsPath = previousSettings ? AssetDatabase.GetAssetPath(previousSettings) : null;
                var previousSettingsBytes = previousSettings ? ReadOptionalBytes(previousSettingsPath) : null;
                sentinel.name = "Edited";
                EditorUtility.SetDirty(sentinel);
                Selection.activeObject = settings;
                ResourceWorkbenchWindow.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var view = window.rootVisualElement;
                yield return WaitFor(() => view.Q<Button>("workbench-new-group") != null);
                var create = view.Q<Button>("workbench-new-group");
                Assert.That(create.ClassListContains("yl-sidebar-action"), Is.True);
                Assert.That(view.Q<Button>("workbench-label-reset").ClassListContains("yl-sidebar-action"), Is.True);
                Assert.That(view.Q<Button>("workbench-group-" + original.Guid)
                    .Q<Label>("workbench-group-default-badge").text, Is.EqualTo("默认"));
                Submit(create);

                var dialog = view.Q("workbench-group-lifecycle");
                Assert.That(dialog.ClassListContains("yl-entry-edit-dialog"), Is.True);
                var nameField = dialog.Q<TextField>("workbench-group-name");
                var pathField = dialog.Q<YLEditorMenu.SelectField<ResourceGroupPolicyEdits.PathTemplate>>("workbench-group-initial-path");
                var packingField = dialog.Q<YLEditorMenu.SelectField<BundledAssetGroupSchema.BundlePackingMode>>("workbench-group-initial-packing");
                yield return WaitFor(() => packingField.layout.height > 0);
                var nameBox = nameField.Q(className: "unity-base-field__input");
                var templateBox = pathField.Q(className: "yl-select-box");
                var packingBox = packingField.Q(className: "yl-select-box");
                Assert.That(templateBox.worldBound.xMin, Is.EqualTo(nameBox.worldBound.xMin).Within(1));
                Assert.That(packingBox.worldBound.xMin, Is.EqualTo(nameBox.worldBound.xMin).Within(1));
                Assert.That(templateBox.worldBound.yMin - nameBox.worldBound.yMax, Is.EqualTo(8).Within(1));
                Assert.That(packingBox.worldBound.yMin - templateBox.worldBound.yMax, Is.EqualTo(8).Within(1));
                nameField.value = GroupName;
                pathField.value = ResourceGroupPolicyEdits.PathTemplate.Remote;
                packingField.value = BundledAssetGroupSchema.BundlePackingMode.PackSeparately;
                var apply = dialog.Q<Button>("workbench-group-lifecycle-apply");
                var recheck = dialog.Q<Button>("workbench-group-lifecycle-recheck");
                Assert.That(apply.enabledSelf, Is.False);
                Submit(recheck);
                Assert.That(recheck.text, Is.EqualTo("重新检查"));
                Assert.That(apply.enabledSelf, Is.False);
                Assert.That(File.ReadAllBytes(sentinelPath), Is.EqualTo(saved));
                Assert.That(EditorUtility.IsDirty(sentinel), Is.True);
                Assert.That(settings.groups.Count, Is.EqualTo(groupsBefore));

                var locate = dialog.Query<Button>("workbench-group-lifecycle-locate").ToList()
                    .Single(button => button.parent.Q<Label>(className: "yl-lifecycle-problem-path")?.text == sentinelPath);
                Assert.That(locate.text, Is.EqualTo("在项目中定位"));
                Assert.That(locate.tooltip, Is.Null.Or.Empty);
                yield return WaitFor(() => locate.layout.width > 0);
                var warning = dialog.Q<HelpBox>();
                Assert.That(warning.worldBound.xMin, Is.EqualTo(locate.worldBound.xMin).Within(1));
                Assert.That(locate.parent.Q<Label>().worldBound.xMin, Is.EqualTo(locate.worldBound.xMin).Within(1));
                Submit(locate);
                Assert.That(Selection.activeObject, Is.SameAs(sentinel));

                const string BuildSettingsPath = "ProjectSettings/EditorBuildSettings.asset";
                var buildSettings = Resources.FindObjectsOfTypeAll<Object>().Single(asset =>
                    asset && AssetDatabase.GetAssetPath(asset) == BuildSettingsPath);
                Assert.That(EditorUtility.IsDirty(buildSettings), Is.False);
                var settingsBytes = File.ReadAllBytes(BuildSettingsPath);
                try
                {
                    // 仅在隔离宿主标记这份干净配置，验证选中操作保留待保存状态。
                    EditorUtility.SetDirty(buildSettings);
                    Submit(recheck);
                    var select = dialog.Query<Button>("workbench-group-lifecycle-locate").ToList()
                        .Single(button => button.parent.Q<Label>(className: "yl-lifecycle-problem-path")?.text == BuildSettingsPath);
                    Assert.That(select.text, Is.EqualTo("选中资产"));
                    Assert.That(select.tooltip, Does.Contain("File → Save Project").And.Not.Contain(BuildSettingsPath));
                    Submit(select);
                    Assert.That(Selection.activeObject, Is.SameAs(buildSettings));
                    Assert.That(EditorUtility.IsDirty(buildSettings), Is.True);
                    Assert.That(File.ReadAllBytes(BuildSettingsPath), Is.EqualTo(settingsBytes));
                }
                finally
                {
                    EditorUtility.ClearDirty(buildSettings);
                }

                AssetDatabase.SaveAssetIfDirty(sentinel);
                Submit(recheck);
                Assert.That(view.Q("workbench-group-lifecycle"), Is.SameAs(dialog));
                Assert.That(nameField.value, Is.EqualTo(GroupName));
                Assert.That(pathField.value, Is.EqualTo(ResourceGroupPolicyEdits.PathTemplate.Remote));
                Assert.That(packingField.value, Is.EqualTo(BundledAssetGroupSchema.BundlePackingMode.PackSeparately));
                Assert.That(dialog.Q("workbench-group-lifecycle-paths"), Is.Not.Null);
                Assert.That(apply.enabledSelf, Is.True);
                Submit(apply);

                yield return WaitFor(() => settings.FindGroup(GroupName) && view.Q("workbench-group-lifecycle") == null,
                    () => string.Join(" · ", dialog.Query<Label>().ToList().Select(label => label.text)));
                var created = settings.FindGroup(GroupName);
                if (previousSettings)
                {
                    Assert.That(previousSettings.groups, Is.EqualTo(previousGroups));
                    Assert.That(ReadOptionalBytes(previousSettingsPath), Is.EqualTo(previousSettingsBytes));
                    Assert.That(EditorUtility.IsDirty(previousSettings), Is.False);
                }
                Assert.That(view.Q<Label>("group-policy-title").text, Is.EqualTo(GroupName));
                Assert.That(created.GetSchema<BundledAssetGroupSchema>().BundleMode,
                    Is.EqualTo(BundledAssetGroupSchema.BundlePackingMode.PackSeparately));
                Submit(view.Q<Button>("group-policy-rename"));
                dialog = view.Q("workbench-group-lifecycle");
                var rename = dialog.Q<TextField>("workbench-group-name");
                rename.value = GroupName + "_Renamed";
                Submit(dialog.Q<Button>("workbench-group-lifecycle-recheck"));
                var paths = dialog.Q<Foldout>("workbench-group-lifecycle-paths");
                Assert.That(paths.value, Is.False);
                Assert.That(dialog.Q<Button>("workbench-group-lifecycle-apply").enabledSelf, Is.True);
                Assert.That(dialog.Query<Label>().ToList().Where(label => !paths.Contains(label)).Select(label => label.text),
                    Has.Some.Contains(GroupName + " → " + rename.value));
                rename.value = GroupName;
                Assert.That(dialog.Q<Button>("workbench-group-lifecycle-apply").enabledSelf, Is.False);
                Assert.That(dialog.Q("workbench-group-lifecycle-result").childCount, Is.Zero);
                Submit(dialog.Q<Button>("workbench-group-lifecycle-cancel"));
                Assert.That(settings.FindGroup(GroupName), Is.SameAs(created));
                Submit(view.Q<Button>("group-policy-set-default"));
                dialog = view.Q("workbench-group-lifecycle");
                Assert.That(dialog.Query<Label>().ToList().Any(label =>
                    label.text.Contains(original.Name + " → " + GroupName)), Is.True);
                Submit(dialog.Q<Button>("workbench-group-lifecycle-apply"));
                yield return WaitFor(() => view.Q("workbench-group-lifecycle") == null &&
                    view.Q<Label>("group-policy-default-badge")?.text == "默认分组");
                Assert.That(view.Q<Button>("workbench-group-" + created.Guid)
                    .Q<Label>("workbench-group-default-badge").text, Is.EqualTo("默认"));
                Assert.That(view.Q<Button>("workbench-group-" + original.Guid)
                    .Q<Label>("workbench-group-default-badge"), Is.Null);
                Assert.That(view.Q<Button>("group-policy-delete").enabledSelf, Is.False);

                Submit(view.Q<Button>("workbench-group-" + original.Guid));
                EditorUtility.SetDirty(original);
                Submit(view.Q<Button>("group-policy-delete"));
                dialog = view.Q("workbench-group-lifecycle");
                apply = dialog.Q<Button>("workbench-group-lifecycle-apply");
                Assert.That(apply.enabledSelf, Is.False);
                AssetDatabase.SaveAssetIfDirty(original);
                Submit(dialog.Q<Button>("workbench-group-lifecycle-recheck"));
                Assert.That(view.Q("workbench-group-lifecycle"), Is.SameAs(dialog));
                Assert.That(apply.enabledSelf, Is.True);
                Submit(dialog.Q<Button>("workbench-group-lifecycle-cancel"));
                Assert.That(view.Q("workbench-group-lifecycle"), Is.Null);
                Assert.That(settings.groups, Does.Contain(original));
                Assert.That(File.Exists(AssetDatabase.GetAssetPath(original)), Is.True);
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = previousSelection;
                EditorBuildSettings.RemoveConfigObject(DefaultRegistration);
                defaultCache.SetValue(null, null);
                try
                {
                    if (AssetDatabase.IsValidFolder(root))
                    {
                        AssetDatabase.DeleteAsset(root);
                    }
                }
                finally
                {
                    if (previousRegistration)
                    {
                        EditorBuildSettings.AddConfigObject(DefaultRegistration, previousRegistration, true);
                    }
                    if (previousLegacyRegistration)
                    {
                        EditorBuildSettings.AddConfigObject(LegacyRegistration, previousLegacyRegistration, true);
                    }
                    defaultCache.SetValue(null, previousCache);
                }
            }
        }

        [UnityTest]
        public IEnumerator EmptyAllEntriesPreselectsOnlyAConfirmedWritableDefaultGroup()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var previousSelection = Selection.objects;
            string root = "Assets/YLWorkbenchDefault-" + Guid.NewGuid().ToString("N");
            ResourceWorkbenchWindow window = null;
            try
            {
                var settings = AddressableAssetSettings.Create(root, "Settings", false, true);
                Selection.activeObject = settings;
                ResourceWorkbenchWindow.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var emptyRoot = window.rootVisualElement;
                yield return WaitFor(() => emptyRoot.Q("workbench-entry-empty")?.layout.width > 0);
                var empty = emptyRoot.Q("workbench-entry-empty");
                Assert.That(empty.Q<Button>("workbench-empty-add-assets"), Is.Null);
                var title = empty.Q<Label>(className: "yl-empty-title");
                var next = empty.Q<Label>(className: "yl-empty-copy");
                Assert.That(next.text, Does.Contain("新建").And.Contain("分组"));
                Assert.That(title.resolvedStyle.whiteSpace, Is.EqualTo(WhiteSpace.NoWrap));
                Assert.That(title.worldBound.yMax, Is.LessThan(next.worldBound.yMin));
                var create = emptyRoot.Q<Button>("workbench-new-group");
                Assert.That(create.enabledInHierarchy, Is.True);
                Submit(create);
                Submit(emptyRoot.Q<Button>("workbench-group-lifecycle-cancel"));
                Assert.That(settings.groups, Is.Empty);
                window.Close();

                var original = settings.CreateGroup("Default", true, false, false, null, typeof(BundledAssetGroupSchema));
                var other = settings.CreateGroup("Other", false, false, false, null, typeof(BundledAssetGroupSchema));
                Selection.activeObject = settings;
                ResourceWorkbenchWindow.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var view = window.rootVisualElement;
                yield return WaitFor(() => view.Q<Button>("workbench-empty-add-assets")?.panel != null);
                Selection.objects = Array.Empty<Object>();
                var add = view.Q<Button>("workbench-empty-add-assets");
                Assert.That(add.ClassListContains("yl-primary"), Is.True);
                Assert.That(view.Q("workbench-entry-empty").Q<Label>(className: "yl-empty-copy").text,
                    Is.EqualTo("拖入资产或文件夹"));
                Assert.That(view.Q("workbench-entry-details").Q(className: "yl-empty-copy"), Is.Null);

                var search = view.Q<ToolbarSearchField>("workbench-search");
                search.value = "no matching entry";
                yield return WaitFor(() => view.Q("workbench-entry-empty").Q("workbench-clear-filters") != null);
                var reset = view.Query<Button>().ToList().Single(button => button.text == "清除全部筛选");
                Submit(reset);
                yield return WaitFor(() => search.value == "" && view.Q<Button>("workbench-empty-add-assets") != null);
                add = view.Q<Button>("workbench-empty-add-assets");
                Submit(add);
                Assert.That(view.Q<YLEditorMenu.SelectField<string>>("workbench-edit-target-group").value, Is.EqualTo(original.Name));
                Submit(view.Q<Button>("workbench-cancel-edit"));
                Submit(view.Q<Button>("workbench-group-" + other.Guid));
                Submit(view.Q<Button>("workbench-add-assets"));
                Assert.That(view.Q<YLEditorMenu.SelectField<string>>("workbench-edit-target-group").value, Is.EqualTo(other.Name));
                Submit(view.Q<Button>("workbench-cancel-edit"));
                Submit(view.Q<Button>("workbench-group-all"));

                using var serialized = new SerializedObject(settings);
                var savedDefault = serialized.FindProperty("m_DefaultGroup");
                Assert.That(savedDefault.stringValue, Is.EqualTo(original.Guid));
                string missingGroupGuid = Guid.NewGuid().ToString("N");
                savedDefault.stringValue = missingGroupGuid;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(ResourceGroupLifecycleEdits.GetDefault(settings).IsFallback, Is.True);
                Submit(view.Q<Button>("workbench-add-assets"));
                Assert.That(view.Q<YLEditorMenu.SelectField<string>>("workbench-edit-target-group").Index, Is.Zero);
                Submit(view.Q<Button>("workbench-cancel-edit"));
                serialized.Update();
                Assert.That(savedDefault.stringValue, Is.EqualTo(missingGroupGuid));

                savedDefault.stringValue = original.Guid;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                using var serializedGroup = new SerializedObject(original);
                serializedGroup.FindProperty("m_ReadOnly").boolValue = true;
                serializedGroup.ApplyModifiedPropertiesWithoutUndo();
                Submit(view.Q<Button>("workbench-add-assets"));
                Assert.That(view.Q<YLEditorMenu.SelectField<string>>("workbench-edit-target-group").Index, Is.Zero);
                Submit(view.Q<Button>("workbench-cancel-edit"));
                serialized.Update();
                Assert.That(savedDefault.stringValue, Is.EqualTo(original.Guid));
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = previousSelection;
                if (AssetDatabase.IsValidFolder(root))
                {
                    AssetDatabase.DeleteAsset(root);
                }
            }
        }

        [UnityTest]
        public IEnumerator MissingAssetFilterCombinesWithLabelAndSearchAndRemovesOnlyRegistration()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var previousSelection = Selection.objects;
            string root = "Assets/YLWorkbenchMissing-" + Guid.NewGuid().ToString("N");
            ResourceWorkbenchWindow window = null;
            try
            {
                Assert.That(AssetDatabase.CreateFolder("Assets", Path.GetFileName(root)), Is.Not.Empty);
                var settings = AddressableAssetSettings.Create(root + "/Configuration", "Settings", true, true);
                var group = settings.CreateGroup("Missing test", false, false, false, null, typeof(BundledAssetGroupSchema));
                var other = settings.DefaultGroup;
                string intactPath = root + "/intact.txt";
                AddEntry(settings, group, intactPath, "missing-test/intact");
                var lost = AddStaleEntry(group, "missing-test/lost");
                var otherLost = AddStaleEntry(other, "missing-test/other-lost");
                string lostGuid = lost.guid;
                string otherLostGuid = otherLost.guid;
                const string LostLabel = "丢失资产";
                settings.AddLabel(LostLabel);
                lost.SetLabel(LostLabel, true);
                AssetDatabase.SaveAssetIfDirty(settings);
                AssetDatabase.SaveAssetIfDirty(group);
                AssetDatabase.SaveAssetIfDirty(other);
                byte[] intactBytes = File.ReadAllBytes(intactPath);
                yield return null;
                Assert.That(AssetDatabase.GUIDToAssetPath(lostGuid), Is.Empty);
                Assert.That(AssetDatabase.GUIDToAssetPath(otherLostGuid), Is.Empty);
                Assert.That(File.ReadAllText(AssetDatabase.GetAssetPath(group)), Does.Contain(lostGuid));
                Assert.That(File.ReadAllText(AssetDatabase.GetAssetPath(other)), Does.Contain(otherLostGuid));
                var saved = ReadAuthoringFiles(root);
                var dirtyBefore = new Object[] { settings, group, other }
                    .ToDictionary(asset => asset, EditorUtility.IsDirty);

                Selection.activeObject = group;
                ResourceWorkbenchWindow.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var view = window.rootVisualElement;
                view.style.width = 1280;
                view.style.height = 700;
                yield return WaitFor(() => view.Q("workbench-authoring")?.layout.width >= 960);
                var entries = view.Q<MultiColumnListView>("workbench-entries");
                var missing = view.Q<Button>("workbench-show-missing-assets");
                var all = view.Q<Button>("workbench-group-all");
                var sourceGroup = view.Q<Button>("workbench-group-" + group.Guid);
                Assert.That(missing.Q<Label>(className: "yl-group-count").text, Is.EqualTo("1"));
                Assert.That(missing.ClassListContains("yl-has-missing-assets"), Is.True);
                Assert.That(view.Q("workbench-filter-chips").style.display.value, Is.EqualTo(DisplayStyle.None));
                Submit(missing);
                yield return VerifySelectedSidebarFilter(missing);
                Assert.That(sourceGroup.ClassListContains("yl-group-button-active"), Is.True);
                Assert.That(entries.itemsSource.Cast<ResourceWorkbenchQuery.Row>().Single().AssetGuid, Is.EqualTo(lostGuid));
                Assert.That(view.Q<Label>("workbench-entry-count").text, Is.EqualTo("筛选命中 1 项"));
                var label = view.Q("workbench-label-options").Children().OfType<Button>()
                    .Single(button => Equals(button.userData, new ResourceWorkbenchQuery.LabelFilter(LostLabel)));
                Submit(label);
                var missingChip = view.Q<Button>("workbench-missing-filter-chip");
                Assert.That(missingChip.Q<Label>(className: "yl-filter-title").text, Is.EqualTo("丢失资产"));
                Assert.That(view.Q<Button>("workbench-label-filter-chip").Q<Label>(className: "yl-filter-title").text,
                    Is.EqualTo("#丢失资产"));
                Submit(missingChip);
                Assert.That(view.Q("workbench-missing-filter-chip"), Is.Null);
                Assert.That(view.Q("workbench-label-filter-chip"), Is.Not.Null);
                Assert.That(entries.itemsSource.Cast<ResourceWorkbenchQuery.Row>().Single().AssetGuid, Is.EqualTo(lostGuid));
                Submit(missing);
                var search = (INotifyValueChanged<string>)view.Q("workbench-search");
                search.value = "intact";
                yield return WaitFor(() => entries.itemsSource.Count == 0);
                Submit(view.Q<Button>("workbench-search-filter-chip"));
                Assert.That(entries.itemsSource.Count, Is.EqualTo(1));
                Submit(view.Q<Button>("workbench-group-filter-chip"));
                Assert.That(missing.Q<Label>(className: "yl-group-count").text, Is.EqualTo("2"));
                Assert.That(entries.itemsSource.Count, Is.EqualTo(1));
                Submit(view.Q<Button>("workbench-label-filter-chip"));
                Assert.That(view.Q("workbench-label-filter-chip"), Is.Null);
                Assert.That(view.Q("workbench-missing-filter-chip"), Is.Not.Null);
                Assert.That(entries.itemsSource.Cast<ResourceWorkbenchQuery.Row>().Select(row => row.AssetGuid),
                    Is.EquivalentTo(new[] { lostGuid, otherLostGuid }));
                Submit(view.Q<Button>("workbench-missing-filter-chip"));
                Assert.That(view.Q("workbench-filter-chips").style.display.value, Is.EqualTo(DisplayStyle.None));
                Submit(missing);
                Submit(all);
                Assert.That(all.ClassListContains("yl-group-button-active"), Is.True);
                Assert.That(missing.ClassListContains("yl-group-button-active"), Is.True);
                Assert.That(entries.itemsSource.Count, Is.EqualTo(2));
                Submit(missing);
                yield return VerifySelectedSidebarRow(all, missing);
                var playerData = settings.groups.SingleOrDefault(candidate => candidate &&
                    candidate.GetSchema<PlayerDataGroupSchema>());
                var playerDataGuids = playerData ? playerData.entries.Select(entry => entry.guid).ToArray() : Array.Empty<string>();
                if (playerData)
                {
                    Assert.That(playerDataGuids, Is.EquivalentTo(new[] { "EditorSceneList", "Resources" }));
                }
                var allRows = entries.itemsSource.Cast<ResourceWorkbenchQuery.Row>().ToArray();
                var registeredGuids = new[] { AssetDatabase.AssetPathToGUID(intactPath), lostGuid, otherLostGuid };
                Assert.That(allRows.Select(row => row.AssetGuid),
                    Is.EquivalentTo(registeredGuids.Concat(playerDataGuids)));
                Assert.That(allRows.Where(row => row.IsMissingAsset).Select(row => row.AssetGuid),
                    Is.EquivalentTo(new[] { lostGuid, otherLostGuid }));
                Submit(missing);
                Submit(view.Q<Button>("workbench-clear-filters"));
                Assert.That(missing.ClassListContains("yl-group-button-active"), Is.False);
                var filesAfter = ReadAuthoringFiles(root);
                Assert.That(filesAfter.Keys, Is.EquivalentTo(saved.Keys));
                foreach (var file in saved)
                {
                    Assert.That(filesAfter[file.Key], Is.EqualTo(file.Value), file.Key);
                }
                foreach (var (asset, wasDirty) in dirtyBefore)
                {
                    Assert.That(EditorUtility.IsDirty(asset), Is.EqualTo(wasDirty), asset.name);
                }

                Submit(view.Q<Button>("workbench-group-" + group.Guid));
                Submit(missing);
                entries.SetSelection(0);
                var actions = view.Q("workbench-detail-actions");
                Assert.That(view.Q<Button>("workbench-detail-locate").style.display.value, Is.EqualTo(DisplayStyle.None));
                var remove = actions.Query<Button>().ToList().Single(button => button.text == "从分组移除");
                Assert.That(remove.enabledSelf, Is.True);
                Submit(remove);
                var apply = view.Q<Button>("workbench-apply-edit");
                yield return WaitFor(() => apply.enabledSelf);
                Submit(apply);
                yield return WaitFor(() => entries.itemsSource.Count == 0);
                Assert.That(group.GetAssetEntry(lostGuid), Is.Null);
                Assert.That(other.GetAssetEntry(otherLostGuid), Is.Not.Null);
                Assert.That(File.ReadAllBytes(intactPath), Is.EqualTo(intactBytes));

                AddressableAssetEntry AddStaleEntry(AddressableAssetGroup target, string address)
                {
                    // 官方删除回调会同步清理登记。直接持久化缺失 GUID 模拟外部变更后遗留的条目。
                    var stale = settings.CreateOrMoveEntry(Guid.NewGuid().ToString("N"), target, postEvent: false);
                    settings.MoveEntry(stale, target, readOnly: false, postEvent: false);
                    stale.SetAddress(address, postEvent: false);
                    Assert.That(stale.ReadOnly, Is.False);
                    return stale;
                }
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = previousSelection;
                if (AssetDatabase.IsValidFolder(root))
                {
                    AssetDatabase.DeleteAsset(root);
                }
            }
        }

        [UnityTest]
        public IEnumerator AuthoringDropAndKeyboardUseTheActiveEntryContext()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var previousSelection = Selection.objects;
            var previousDragObjects = DragAndDrop.objectReferences;
            var previousPaths = DragAndDrop.paths;
            string root = "Assets/YLWorkbenchAuthoring-" + Guid.NewGuid().ToString("N");
            ResourceWorkbenchWindow window = null;
            try
            {
                Assert.That(AssetDatabase.CreateFolder("Assets", Path.GetFileName(root)), Is.Not.Empty);
                Assert.That(AssetDatabase.CreateFolder(root, "Configuration"), Is.Not.Empty);
                var settings = AddressableAssetSettings.Create(root + "/Configuration", "Settings", true, true);
                settings.DisableCatalogUpdateOnStartup = true;
                var group = settings.CreateGroup("Authoring", false, false, false, null, typeof(BundledAssetGroupSchema));
                var excluded = settings.CreateGroup("Excluded", false, false, false, null, typeof(BundledAssetGroupSchema));
                excluded.GetSchema<BundledAssetGroupSchema>().IncludeInBuild = false;
                settings.AddLabel("无标签");
                const string ExistingTag = "已有标签";
                settings.AddLabel(ExistingTag);
                string[] paths = { root + "/a.txt", root + "/b.txt" };
                foreach (var path in paths)
                {
                    File.WriteAllText(path, "entry");
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                }
                var guids = paths.Select(path => AssetDatabase.AssetPathToGUID(path)).ToArray();

                Selection.activeObject = group;
                ResourceWorkbenchWindow.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                window.position = new Rect(10, 10, 1280, 730);
                var view = window.rootVisualElement;
                view.style.width = 1280;
                view.style.height = 700;
                yield return WaitFor(() => view.Q("workbench-authoring")?.layout.width >= 960);
                var entries = view.Q<MultiColumnListView>("workbench-entries");
                var zone = view.Q("workbench-entry-drop-zone");
                Assert.That(entries.itemsSource.Count, Is.Zero);
                var add = view.Q<Button>("workbench-add-assets");
                Selection.objects = Array.Empty<Object>();
                window.Focus();
                yield return WaitFor(() => EditorWindow.focusedWindow == window && !EditorApplication.isUpdating);
                add.Focus();
                yield return WaitFor(() => view.focusController.focusedElement == add);
                Submit(add);
                Assert.That(view.Q("workbench-add-asset-picker"), Is.Not.Null);
                Assert.That(view.Q<Button>("workbench-apply-edit").enabledSelf, Is.False);
                yield return WaitFor(() => view.Q("workbench-edit-preview").Contains(
                    view.focusController.focusedElement as VisualElement),
                    () => $"Focused control was {view.focusController.focusedElement}; Add button layout {add.layout}.");
                SendKey(view.focusController.focusedElement as VisualElement, KeyCode.Escape);
                Assert.That(view.Q("workbench-edit-preview"), Is.Null);
                Assert.That(view.focusController.focusedElement, Is.SameAs(add));

                DragAndDrop.objectReferences = paths.Select(path => AssetDatabase.LoadMainAssetAtPath(path)).ToArray();
                DragAndDrop.paths = Array.Empty<string>();
                Submit(view.Q<Button>("workbench-group-all"));
                DropAssets(zone);
                var picker = view.Q<YLEditorMenu.SelectField<string>>("workbench-edit-target-group");
                Assert.That(picker.value, Is.EqualTo(settings.DefaultGroup.Name));
                Submit(view.Q<Button>("workbench-cancel-edit"));
                Submit(view.Q<Button>("workbench-group-" + group.Guid));
                // 上一次拖放已由 AcceptDrag 接收，新手势重新提供自己的资源。
                DragAndDrop.objectReferences = paths.Select(path => AssetDatabase.LoadMainAssetAtPath(path)).ToArray();
                DragAndDrop.paths = Array.Empty<string>();
                DropAssets(view.Q("workbench-entry-empty"));
                picker = view.Q<YLEditorMenu.SelectField<string>>("workbench-edit-target-group");
                Assert.That(picker.value, Is.EqualTo(group.Name));
                yield return WaitFor(() => view.Q<Button>("workbench-apply-edit").enabledInHierarchy &&
                    HasFocusWithin(view.Q("workbench-edit-preview")));
                Submit(view.Q<Button>("workbench-apply-edit"));
                Assert.That(view.Q("workbench-edit-preview"), Is.Null, "添加后应立即关闭预览并选中新条目。");
                Assert.That(entries.selectedItems.Cast<ResourceWorkbenchQuery.Row>().Select(row => row.AssetGuid),
                    Is.EquivalentTo(guids));
                Assert.That(view.Q<Button>("workbench-group-" + group.Guid).ClassListContains("yl-group-button-active"), Is.True);

                var added = view.Q<HelpBox>("workbench-feedback");
                Assert.That(added.text, Does.Contain("已添加 2 项资源"));
                Assert.That(added.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                var tableFocus = entries.Q<ScrollView>().contentContainer;
                window.Focus();
                tableFocus.Focus();
                SendKey(tableFocus, KeyCode.F2);
                var batch = view.Q("workbench-edit-preview");
                Assert.That(added.style.display.value, Is.EqualTo(DisplayStyle.None), "上一批完成信息不能挤占下一弹窗。");
                var editMode = batch.Q<YLEditorMenu.SelectField<string>>("workbench-edit-address-mode");
                var addressList = batch.Q<ListView>("workbench-edit-address-list");
                yield return WaitFor(() => addressList.Query<TextField>().ToList().Count(field => field.userData is string) == 2);
                var batchFields = addressList.Query<TextField>().ToList().Where(field => field.userData is string).ToArray();
                TextField focusedAddress = null;
                foreach (var field in batchFields)
                {
                    field.RegisterCallback<FocusInEvent>(_ => focusedAddress = field);
                    field.RegisterCallback<FocusOutEvent>(_ => focusedAddress = null);
                }
                editMode.Focus();
                SendWindowKey(window, KeyCode.Tab, '\t');
                yield return null;
                Assert.That(focusedAddress, Is.SameAs(batchFields[0]), "Tab should move from the mode to the first address.");
                SendWindowKey(window, KeyCode.Tab, '\t');
                yield return null;
                Assert.That(focusedAddress, Is.SameAs(batchFields[1]), "Tab should move to the next address once.");
                SendWindowKey(window, KeyCode.Tab, '\t', EventModifiers.Shift);
                yield return null;
                Assert.That(focusedAddress, Is.SameAs(batchFields[0]), "Shift+Tab should return to the preceding address.");
                SendWindowKey(window, KeyCode.Escape, '\u001b');
                yield return WaitFor(() => view.Q("workbench-edit-preview") == null && HasFocusWithin(entries));

                tableFocus.Focus();
                var addresses = entries.selectedItems.Cast<ResourceWorkbenchQuery.Row>().Select(row => row.Address);
                yield return AssertClipboardCopy(string.Join("\n", addresses),
                    () => SendKey(tableFocus, KeyCode.C, EventModifiers.Control));
                var copyFeedback = view.Q<Label>("workbench-copy-feedback");
                Assert.That(copyFeedback.text, Is.EqualTo("已复制地址"));
                Assert.That(copyFeedback.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                yield return WaitFor(() => copyFeedback.style.display.value == DisplayStyle.None);

                entries.SetSelection(0);
                var selected = (ResourceWorkbenchQuery.Row)entries.selectedItem;
                yield return AssertClipboardCopy(selected.Address, () => Submit(view.Q<Button>("workbench-copy-address")));
                Assert.That(copyFeedback.text, Is.EqualTo("已复制地址"));
                var lookup = ResourceCodeGenerator.CreateAddressConstantLookup(settings);
                Assert.That(lookup.TryGetName(group, selected.AssetGuid, selected.Address, out var constant, out var reason),
                    Is.True, reason);
                yield return AssertClipboardCopy(constant, () => Submit(view.Q<Button>("workbench-copy-constant")));
                Assert.That(copyFeedback.text, Is.EqualTo("已复制常量名"));

                tableFocus.Focus();
                SendKey(tableFocus, KeyCode.F2);
                var singleDialog = view.Q("workbench-edit-preview");
                Assert.That(singleDialog, Is.Not.Null);
                Assert.That(singleDialog.Q<YLEditorMenu.SelectField<string>>("workbench-edit-address-mode").Choices,
                    Is.EqualTo(new[] { "逐项编辑", "添加前缀", "替换文字", "简化为文件名" }));
                Submit(singleDialog.Q<Button>("workbench-cancel-edit"));
                var address = view.Q<TextField>("workbench-inline-address");
                address.Focus();
                Assert.That(address, Is.Not.Null);
                Assert.That(view.Q("workbench-detail-metadata").Contains(address), Is.False);
                Assert.That(view.Q("workbench-inline-address-editor").Contains(address), Is.True);
                Assert.That(view.focusController.focusedElement == address ||
                    address.Contains(view.focusController.focusedElement as VisualElement), Is.True);
                const string RenamedAddress = "workbench-test/renamed";
                address.value = RenamedAddress;
                SendKey(address, KeyCode.Delete);
                Assert.That(view.Q("workbench-edit-preview"), Is.Null);
                Assert.That(settings.FindAssetEntry(selected.AssetGuid).address, Is.EqualTo(selected.Address));
                SendKey(address, KeyCode.Return);
                var registeredEntry = settings.FindAssetEntry(selected.AssetGuid);
                Assert.That(registeredEntry.address, Is.EqualTo(RenamedAddress));
                Assert.That(view.Q<Label>("workbench-inline-address-state").text, Is.EqualTo("地址 · 已应用"));

                var otherEntry = settings.FindAssetEntry(guids.Single(guid => guid != selected.AssetGuid));

                var chip = view.Q("workbench-inline-labels").Query<Button>().ToList()
                    .Single(button => button.text == "无标签");
                Assert.That(chip.ClassListContains("yl-entry-label-chip--selected"), Is.False);
                const string DraftAddress = "workbench-test/unapplied";
                SendPointerClick(view.Q("workbench-detail-metadata").Q<Label>(), button: 0);
                address.Focus();
                address.value = DraftAddress;
                yield return WaitFor(() => HasFocusWithin(address));
                address.SelectRange(8, 3);
                Assert.That((address.cursorIndex, address.selectIndex), Is.EqualTo((8, 3)));
                var scroll = view.Q<ScrollView>("workbench-inline-label-scroll");
                var viewport = scroll.scrollOffset;
                var beforeToggle = chip.parent.Children().OfType<Button>().Where(button => button.userData is string).ToArray();
                var originalPoint = chip.worldBound.center;
                Submit(chip);
                Assert.That(settings.FindAssetEntry(selected.AssetGuid).labels, Does.Contain("无标签"));
                yield return null;
                Assert.That(view.Q<TextField>("workbench-inline-address"), Is.SameAs(address));
                Assert.That(address.value, Is.EqualTo(DraftAddress));
                Assert.That((address.cursorIndex, address.selectIndex), Is.EqualTo((8, 3)));
                Assert.That(HasFocusWithin(address), Is.True);
                var point = chip.worldBound.center;
                Assert.That(point, Is.EqualTo(originalPoint));
                yield return WaitFor(() =>
                {
                    point = chip.worldBound.center;
                    var picked = chip.panel?.Pick(point);
                    return picked != null && (picked == chip || chip.Contains(picked));
                }, () => $"标签芯片 {chip.worldBound}、标签视口 {scroll.contentViewport.worldBound}、" +
                    $"点击位置 {point} 的拾取结果为 {chip.panel?.Pick(point)}。");
                Assert.That(HasFocusWithin(address), Is.True);
                address.SelectRange(8, 8);
                window.SendEvent(new Event { type = EventType.MouseDown, mousePosition = point, button = 0, clickCount = 1 });
                window.SendEvent(new Event { type = EventType.MouseUp, mousePosition = point, button = 0, clickCount = 1 });
                Assert.That(settings.FindAssetEntry(selected.AssetGuid).labels, Does.Not.Contain("无标签"));
                Assert.That(HasFocusWithin(address), Is.False);
                address.Focus();
                yield return WaitFor(() => HasFocusWithin(address) && address.cursorIndex == 8,
                    () => $"重新编辑后地址的插入点为 {address.cursorIndex}。");
                address.SelectRange(8, 3);
                Submit(chip);
                Assert.That(settings.FindAssetEntry(selected.AssetGuid).address, Is.EqualTo("workbench-test/renamed"));
                Assert.That(view.Q<ScrollView>("workbench-inline-label-scroll"), Is.SameAs(scroll));
                Assert.That(scroll.scrollOffset, Is.EqualTo(viewport));
                Assert.That(view.Q("workbench-inline-labels").Query<Button>().ToList()
                    .Single(button => button.text == "无标签"), Is.SameAs(chip));
                Assert.That(view.Q<Label>("workbench-inline-label-count").text, Is.EqualTo("已选 1"));
                Assert.That(chip.ClassListContains("yl-entry-label-chip--selected"), Is.True);
                var stable = chip.parent.Children().OfType<Button>().Where(button => button.userData is string).ToArray();
                Assert.That(stable, Is.EqualTo(beforeToggle));
                Assert.That(stable.Select(button => button.text), Is.EquivalentTo(settings.GetLabels()));
                Assert.That(chip.worldBound.center, Is.EqualTo(originalPoint));
                Assert.That(view.Q<Label>("workbench-inline-address-state").text, Is.EqualTo("地址 · 待应用"));

                var activeTagFilter = view.Q("workbench-label-options").Children().OfType<Button>()
                    .Single(button => Equals(button.userData, new ResourceWorkbenchQuery.LabelFilter("无标签")));
                Submit(activeTagFilter);
                Assert.That(entries.selectedItem, Is.TypeOf<ResourceWorkbenchQuery.Row>());
                address.Focus();
                address.SelectRange(8, 3);
                Assert.That((address.cursorIndex, address.selectIndex), Is.EqualTo((8, 3)));
                var clearLabel = view.Q<Button>("workbench-label-reset");
                yield return WaitFor(() => clearLabel.layout.width > 0 &&
                    clearLabel.resolvedStyle.display == DisplayStyle.Flex);
                chip.Focus();
                Assert.That(HasFocusWithin(chip), Is.True);
                Submit(chip);
                Assert.That(entries.itemsSource.Count, Is.Zero);
                Assert.That(view.Q<TextField>("workbench-inline-address"), Is.Null);
                Assert.That(HasFocusWithin(clearLabel), Is.True);
                var groupButtonAfterTagEdit = view.Q<Button>("workbench-group-" + group.Guid);
                yield return WaitFor(() => groupButtonAfterTagEdit.panel == null);
                Assert.That(HasFocusWithin(clearLabel), Is.True);
                Submit(clearLabel);
                Assert.That(HasFocusWithin(view.Q<Button>("workbench-toggle-labels")), Is.True);
                Assert.That(((ResourceWorkbenchQuery.Row)entries.selectedItem).Identity, Is.EqualTo(selected.Identity));
                address = view.Q<TextField>("workbench-inline-address");
                Assert.That(address.value, Is.EqualTo(DraftAddress));
                yield return WaitFor(() => (address.cursorIndex, address.selectIndex) == (8, 3),
                    () => $"恢复后的地址选区为 ({address.cursorIndex}, {address.selectIndex})。");
                chip = view.Q("workbench-inline-labels").Query<Button>().ToList()
                    .Single(button => button.text == "无标签");
                SendKey(view.Q<Label>("workbench-inline-label-count"), KeyCode.Return);
                chip.Focus();
                Submit(chip);
                Assert.That(HasFocusWithin(chip), Is.True);
                Assert.That(chip.ClassListContains("yl-entry-label-chip--selected"), Is.True);

                otherEntry.SetLabel("无标签", true);
                yield return WaitFor(() => entries.itemsSource.Cast<ResourceWorkbenchQuery.Row>()
                    .Any(row => row.AssetGuid == otherEntry.guid && row.Labels.Contains("无标签")));
                activeTagFilter = view.Q("workbench-label-options").Children().OfType<Button>()
                    .Single(button => Equals(button.userData, new ResourceWorkbenchQuery.LabelFilter("无标签")));
                Submit(activeTagFilter);
                Assert.That(entries.itemsSource.Count, Is.EqualTo(2));
                yield return WaitFor(() => clearLabel.resolvedStyle.display == DisplayStyle.Flex);
                chip.Focus();
                Assert.That(HasFocusWithin(chip), Is.True);
                Submit(chip);
                Assert.That(entries.itemsSource.Cast<ResourceWorkbenchQuery.Row>().Single().AssetGuid,
                    Is.EqualTo(otherEntry.guid));
                Assert.That(HasFocusWithin(clearLabel), Is.True);
                groupButtonAfterTagEdit = view.Q<Button>("workbench-group-" + group.Guid);
                yield return WaitFor(() => groupButtonAfterTagEdit.panel == null);
                Assert.That(HasFocusWithin(clearLabel), Is.True);
                Submit(clearLabel);
                Assert.That(((ResourceWorkbenchQuery.Row)entries.selectedItem).Identity, Is.EqualTo(selected.Identity));
                address = view.Q<TextField>("workbench-inline-address");
                Assert.That(address.value, Is.EqualTo(DraftAddress));
                yield return WaitFor(() => (address.cursorIndex, address.selectIndex) == (8, 3));
                chip = view.Q("workbench-inline-labels").Query<Button>().ToList()
                    .Single(button => button.text == "无标签");
                Submit(chip);
                otherEntry.SetLabel("无标签", false);
                yield return WaitFor(() => entries.itemsSource.Cast<ResourceWorkbenchQuery.Row>()
                    .Any(row => row.AssetGuid == otherEntry.guid && !row.Labels.Contains("无标签")));

                Submit(view.Q<Button>("workbench-inline-add-label"));
                var labelInput = view.Q<TextField>("workbench-inline-new-label");
                labelInput.value = "当前输入";
                yield return WaitFor(() => HasFocusWithin(view.Q<TextField>("workbench-inline-new-label")),
                    () => $"标签输入焦点 {view.focusController.focusedElement}，" +
                        $"字段是否仍在详情中 {labelInput == view.Q<TextField>("workbench-inline-new-label")}，" +
                        $"显示状态 {view.Q<TextField>("workbench-inline-new-label")?.resolvedStyle.display}。");
                Assert.That(view.Q<TextField>("workbench-inline-new-label").value, Is.EqualTo("当前输入"));
                labelInput = view.Q<TextField>("workbench-inline-new-label");
                var feedback = view.Q<HelpBox>("workbench-feedback");
                const string Lines = "第一行\r\n第二行";
                using (var clipboard = new TestClipboard())
                {
                    clipboard.Write(() => EditorGUIUtility.systemCopyBuffer = Lines);
                    yield return AssertClipboardText(clipboard, Lines);
                    clipboard.RequireCurrent();
                    window.SendEvent(new Event { type = EventType.ExecuteCommand, commandName = "Paste" });
                    yield return WaitFor(() => feedback.text.Contains("一次只能粘贴一个标签名"));
                    Assert.That(labelInput.value == "当前输入", Is.True);
                    clipboard.RequireCurrent();
                    SendWindowKey(window, KeyCode.V, 'v', EventModifiers.Control);
                    Assert.That(labelInput.value == "当前输入", Is.True);
                }
                labelInput.value = ExistingTag;
                SendKey(labelInput, KeyCode.Return);
                Assert.That(feedback.text, Does.Contain("已存在"));
                Assert.That(settings.GetLabels().Count(label => label == ExistingTag), Is.EqualTo(1));
                Assert.That(settings.FindAssetEntry(selected.AssetGuid).labels, Does.Not.Contain(ExistingTag));
                labelInput.value = "[无效]";
                SendKey(labelInput, KeyCode.Return);
                Assert.That(settings.GetLabels(), Does.Not.Contain("[无效]"));
                Assert.That(labelInput.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                int originalIndex = entries.selectedIndex;
                int otherIndex = entries.itemsSource.Cast<ResourceWorkbenchQuery.Row>().ToList()
                    .FindIndex(row => row.Identity != selected.Identity);
                Assert.That(otherIndex, Is.GreaterThanOrEqualTo(0));
                entries.SetSelection(otherIndex);
                var otherLabelInput = view.Q<TextField>("workbench-inline-new-label");
                Assert.That(otherLabelInput.value, Is.Empty);
                Assert.That(otherLabelInput.style.display.value, Is.EqualTo(DisplayStyle.None));
                entries.SetSelection(originalIndex);
                labelInput = view.Q<TextField>("workbench-inline-new-label");
                Assert.That(labelInput.value, Is.Empty);
                Assert.That(labelInput.style.display.value, Is.EqualTo(DisplayStyle.None));
                Submit(view.Q<Button>("workbench-inline-add-label"));
                yield return WaitFor(() => HasFocusWithin(labelInput));
                const string NewTag = "workbench-新标签";
                labelInput.value = NewTag;
                SendKey(labelInput, KeyCode.Return);
                Assert.That(settings.GetLabels(), Does.Contain(NewTag));
                Assert.That(settings.FindAssetEntry(selected.AssetGuid).labels, Does.Contain(NewTag));
                Undo.PerformUndo();
                Assert.That(settings.GetLabels(), Does.Not.Contain(NewTag));
                Assert.That(settings.FindAssetEntry(selected.AssetGuid).labels, Does.Not.Contain(NewTag));
                Assert.That(settings.FindAssetEntry(selected.AssetGuid).labels, Does.Contain("无标签"));
                yield return WaitFor(() => !view.Q("workbench-inline-labels").Query<Button>().ToList()
                    .Any(button => button.text == NewTag));
                var unlabeled = view.Q<Button>("workbench-label-unlabeled");
                Submit(unlabeled);
                Assert.That(view.Q<Button>("workbench-label-filter-chip").Q<Label>(className: "yl-filter-title").text,
                    Is.EqualTo("无标签"));
                Assert.That(entries.itemsSource.Cast<ResourceWorkbenchQuery.Row>().Single().AssetGuid,
                    Is.Not.EqualTo(selected.AssetGuid));
                var realLabel = view.Q("workbench-label-options").Children().OfType<Button>()
                    .Single(button => Equals(button.userData, new ResourceWorkbenchQuery.LabelFilter("无标签")));
                Submit(realLabel);
                Assert.That(realLabel.ClassListContains("yl-group-button-active"), Is.True);
                Assert.That(unlabeled.ClassListContains("yl-group-button-active"), Is.False);
                Assert.That(entries.itemsSource.Cast<ResourceWorkbenchQuery.Row>().Single().AssetGuid,
                    Is.EqualTo(selected.AssetGuid));
                Assert.That(view.Q<Button>("workbench-label-filter-chip").Q<Label>(className: "yl-filter-title").text,
                    Is.EqualTo("#无标签"));
                var groupChip = view.Q<Button>("workbench-group-filter-chip");
                Assert.That(groupChip.Q<Label>(className: "yl-filter-title").text, Does.Contain(group.Name));
                Assert.That(view.Q<Label>("workbench-entry-count").text, Does.Contain("筛选命中 1 项"));
                var search = (INotifyValueChanged<string>)view.Q("workbench-search");
                search.value = "workbench-test/renamed";
                yield return WaitFor(() => view.Q<Button>("workbench-search-filter-chip") != null);
                Submit(view.Q<Button>("workbench-group-filter-chip"));
                Assert.That(view.Q<Button>("workbench-group-all").ClassListContains("yl-group-button-active"), Is.True);
                Assert.That(view.Q<Button>("workbench-label-filter-chip"), Is.Not.Null);
                Assert.That(view.Q<Button>("workbench-search-filter-chip"), Is.Not.Null);
                Assert.That(entries.itemsSource.Count, Is.EqualTo(1));

                Submit(view.Q<Button>("workbench-group-" + group.Guid));
                Submit(view.Q<Button>("workbench-clear-filters"));
                Assert.That(view.Q<Button>("workbench-group-all").ClassListContains("yl-group-button-active"), Is.True);
                Assert.That(search.value, Is.Empty);
                Assert.That(view.Q("workbench-filter-chips").childCount, Is.Zero);
                var registered = settings.groups.Where(item => item)
                    .SelectMany(item => item.entries).Select(entry => entry.guid).ToArray();
                Assert.That(entries.itemsSource.Cast<ResourceWorkbenchQuery.Row>().Select(row => row.AssetGuid),
                    Is.EquivalentTo(registered));

                var excludedPath = root + "/c.txt";
                AddEntry(settings, excluded, excludedPath, "workbench-test/excluded");
                var excludedGuid = AssetDatabase.AssetPathToGUID(excludedPath);
                Submit(view.Q<Button>("workbench-group-all"));
                Assert.That(entries.columns["group"].visible, Is.True);
                yield return WaitFor(() => entries.itemsSource.Cast<ResourceWorkbenchQuery.Row>()
                    .Any(row => row.AssetGuid == excludedGuid));
                Assert.That(entries.itemsSource.Cast<ResourceWorkbenchQuery.Row>().Select(row => row.AssetGuid),
                    Is.EquivalentTo(registered.Append(excludedGuid)));

                int selectionBeforeSort = entries.itemsSource.Cast<ResourceWorkbenchQuery.Row>().ToList()
                    .FindIndex(row => row.AssetGuid == selected.AssetGuid);
                entries.SetSelection(selectionBeforeSort);
                entries.sortColumnDescriptions.Add(new SortColumnDescription("group", SortDirection.Descending));
                yield return WaitFor(() => entries.sortedColumns.Any(column => column.columnName == "group"));
                Assert.That(entries.sortedColumns.Single().columnName, Is.EqualTo("group"));
                Assert.That(((ResourceWorkbenchQuery.Row)entries.itemsSource[0]).Group.Asset, Is.SameAs(excluded));
                Assert.That(((ResourceWorkbenchQuery.Row)entries.selectedItem).AssetGuid, Is.EqualTo(selected.AssetGuid));
                var searchControl = view.Q("workbench-search");
                var textInput = searchControl.Q<TextField>();
                bool hasInputFocus = false;
                textInput.RegisterCallback<FocusInEvent>(_ => hasInputFocus = true);
                tableFocus.Focus();
                SendKey(tableFocus, KeyCode.F, EventModifiers.Control);
                yield return WaitFor(() =>
                {
                    var focus = view.focusController.focusedElement as VisualElement;
                    return hasInputFocus && (focus == searchControl || searchControl.Contains(focus));
                }, () => $"搜索文本输入焦点 {hasInputFocus}，当前焦点 {view.focusController.focusedElement}");
                tableFocus.Focus();
                SendKey(tableFocus, KeyCode.Delete);
                Assert.That(view.Q("workbench-edit-preview"), Is.Not.Null);
                Submit(view.Q<Button>("workbench-cancel-edit"));

                var selectedIndices = entries.itemsSource.Cast<ResourceWorkbenchQuery.Row>()
                    .Select((row, index) => (Row: row, Index: index))
                    .Where(item => item.Row.Group.Asset == group)
                    .Select(item => item.Index).ToArray();
                entries.SetSelection(selectedIndices);
                var summary = view.Q<Label>("workbench-entry-count");
                search.value = "workbench-test/renamed";
                yield return WaitFor(() => entries.itemsSource.Count == 1);
                Assert.That(entries.selectedIndices.Count(), Is.EqualTo(1));
                view.style.width = 540;
                yield return WaitFor(() => WidthIs(view, 540));
                Assert.That(summary.text, Is.EqualTo("已选 1 项"));
                view.style.width = 1280;
                yield return WaitFor(() => WidthIs(view, 1280));
                Assert.That(summary.text, Is.EqualTo("筛选命中 1 项 · 已选 1 项"));
                search.value = "";
                yield return WaitFor(() => entries.GetRootElementForIndex(selectedIndices[0]) != null);
                Assert.That(entries.selectedIndices, Is.EquivalentTo(selectedIndices));
                var editSelection = view.Q("workbench-detail-edit");
                Assert.That(editSelection.Query<Button>().ToList().Select(button => button.text),
                    Is.EqualTo(new[] { "编辑地址", "编辑标签" }));
                var ownership = view.Q("workbench-detail-actions");
                Assert.That(ownership.Query<Button>().ToList().Select(button => button.text),
                    Is.EqualTo(new[] { "移动到分组", "从分组移除" }));
                Assert.That(ownership.Query<Button>().ToList().All(button => button.enabledInHierarchy), Is.True);
                var cell = entries.GetRootElementForIndex(selectedIndices[0]).Q("workbench-cell-address");
                SendPointerClick(cell, button: 1);
                var menu = FindWorkbenchMenu(view);
                Assert.That(menu, Is.Not.Null);
                Assert.That(entries.selectedIndices, Is.EquivalentTo(selectedIndices));
                var items = MenuItems(menu);
                Assert.That(selectedIndices.Length, Is.GreaterThan(1));
                string count = $"（{selectedIndices.Length} 项）";
                var clicked = (ResourceWorkbenchQuery.Row)cell.userData;
                Assert.That(items.Select(MenuCaption), Is.EqualTo(new[]
                {
                    $"编辑地址{count}…", $"简化地址{count}…", $"编辑标签{count}…", $"移动到分组{count}…",
                    $"复制地址{count}", $"复制常量名{count}", $"定位 · {clicked.Address}", $"从分组移除{count}…"
                }));
                Assert.That(menu.Query<VisualElement>(className: "yl-workbench-menu-separator").ToList().Count,
                    Is.EqualTo(2));
                Assert.That(menu.Query<Label>(className: "yl-workbench-menu-shortcut").ToList().Select(label => label.text),
                    Is.EqualTo(new[] { "F2", "Ctrl+C", "Del" }));
                var copyMenu = items.Single(item => MenuCaption(item) == $"复制地址{count}");
                yield return WaitFor(() => copyMenu.layout.height > 0 && HasFocusWithin(menu));
                var hints = menu.Query<Label>(className: "yl-workbench-menu-shortcut").ToList();
                Assert.That(hints.Max(hint => hint.worldBound.xMax) - hints.Min(hint => hint.worldBound.xMax),
                    Is.LessThanOrEqualTo(1));
                foreach (var hint in hints)
                {
                    var row = items.Single(item => item.Contains(hint));
                    Assert.That(row.worldBound.xMax - hint.worldBound.xMax, Is.InRange(0f, 10f));
                }
                var expectedAddresses = entries.selectedItems.Cast<ResourceWorkbenchQuery.Row>().Select(row => row.Address);
                string expectedClipboard = string.Join("\n", expectedAddresses);
                var authoring = (ResourceWorkbenchAuthoringView)typeof(ResourceWorkbenchWindow)
                    .GetField("_authoring", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                yield return AssertMenuCopy(view, expectedClipboard, "已复制地址", writer => authoring.WriteClipboard = writer,
                    () => SendPointerClick(copyMenu, button: 0));
                yield return WaitFor(() => FindWorkbenchMenu(view) == null);
                Assert.That(copyFeedback.text, Is.EqualTo("已复制地址"));

                var selectedRows = entries.selectedItems.Cast<ResourceWorkbenchQuery.Row>().ToArray();
                var targets = selectedRows.Select(row => Path.GetFileNameWithoutExtension(row.Path)).ToArray();
                var expectedSimplifications = selectedRows.Select((row, index) => $"{row.Path}\n{row.Address} → {targets[index]}")
                    .ToArray();
                var moreActions = view.Q<Button>("workbench-more-actions");
                var simplifyMenuCases = new (Action Open, bool ApplyWithReturn)[]
                {
                    (() => SendPointerClick(cell, button: 1), false),
                    (() => Submit(moreActions), true)
                };
                foreach (var (openMenu, applyWithReturn) in simplifyMenuCases)
                {
                    openMenu();
                    var simplifyMenu = FindWorkbenchMenu(view);
                    Assert.That(simplifyMenu, Is.Not.Null);
                    var simplify = MenuItems(simplifyMenu).Single(item => MenuCaption(item) == $"简化地址{count}…");
                    Assert.That(simplify.enabledSelf, Is.True);
                    yield return WaitFor(() => simplify.layout.height > 0 && HasFocusWithin(simplifyMenu));
                    SendPointerClick(simplify, button: 0);
                    yield return WaitFor(() => view.Q("workbench-edit-preview") != null);
                    var simplifyDialog = view.Q("workbench-edit-preview");
                    Assert.That(simplifyDialog.Q<Label>(className: "yl-entry-edit-title").text, Is.EqualTo("简化资源地址"));
                    Assert.That(simplifyDialog.Q<YLEditorMenu.SelectField<string>>(), Is.Null);
                    Assert.That(simplifyDialog.Q("workbench-edit-address-list"), Is.Null);
                    var keepExtension = simplifyDialog.Q<Toggle>("workbench-keep-extension");
                    Assert.That(keepExtension.label, Is.Empty);
                    Assert.That(keepExtension.text, Is.EqualTo("保留扩展名"));
                    Assert.That(keepExtension.value, Is.False);
                    var preview = simplifyDialog.Q<ListView>("workbench-edit-changes");
                    yield return WaitFor(() => simplifyDialog.Q<Button>("workbench-apply-edit").enabledSelf &&
                        simplifyDialog.focusController.focusedElement == simplifyDialog);
                    Assert.That(preview.itemsSource.Cast<string>(), Is.EquivalentTo(expectedSimplifications));
                    if (applyWithReturn)
                    {
                        SendWindowKey(window, KeyCode.Return, '\n');
                        Assert.That(selectedRows.Select(row => settings.FindAssetEntry(row.AssetGuid).address),
                            Is.EqualTo(targets));
                        var previousGroupButton = view.Q("workbench-group-" + group.Guid);
                        Undo.PerformUndo();
                        yield return WaitFor(() => previousGroupButton.panel == null &&
                            selectedRows.All(row => entries.itemsSource.Cast<ResourceWorkbenchQuery.Row>()
                                .Any(current => current.AssetGuid == row.AssetGuid && current.Address == row.Address)));
                    }
                    else
                    {
                        Submit(simplifyDialog.Q<Button>("workbench-cancel-edit"));
                    }
                    Assert.That(view.Q("workbench-edit-preview"), Is.Null);
                    Assert.That(selectedRows.Select(row => settings.FindAssetEntry(row.AssetGuid).address),
                        Is.EqualTo(selectedRows.Select(row => row.Address)));
                }

                var currentRows = entries.itemsSource.Cast<ResourceWorkbenchQuery.Row>().ToList();
                entries.SetSelection(currentRows.FindIndex(row => row.Identity == selectedRows[0].Identity));
                Submit(moreActions);
                var staleMenu = FindWorkbenchMenu(view);
                Assert.That(staleMenu, Is.Not.Null);
                var staleSimplify = MenuItems(staleMenu).Single(item => MenuCaption(item) == "简化地址…");
                Assert.That(staleSimplify.enabledSelf, Is.True);
                yield return WaitFor(() => staleSimplify.layout.height > 0 && HasFocusWithin(staleMenu));
                entries.SetSelection(currentRows.FindIndex(row => row.Identity == selectedRows[1].Identity));
                Assert.That(((ResourceWorkbenchQuery.Row)entries.selectedItem).Identity, Is.EqualTo(selectedRows[1].Identity));
                Assert.That(FindWorkbenchMenu(view), Is.SameAs(staleMenu));
                SendPointerClick(staleSimplify, button: 0);
                var selectionFeedback = view.Q<HelpBox>("workbench-feedback");
                yield return WaitFor(() => FindWorkbenchMenu(view) == null &&
                    selectionFeedback.text.Contains("资源选区已变化"));
                Assert.That(view.Q("workbench-edit-preview"), Is.Null);
                Assert.That(selectedRows.Select(row => settings.FindAssetEntry(row.AssetGuid).address),
                    Is.EqualTo(selectedRows.Select(row => row.Address)));

                var groupButton = view.Q("workbench-group-" + group.Guid);
                SendPointerClick(groupButton, button: 1);
                var groupMenu = FindWorkbenchMenu(view);
                Assert.That(groupMenu, Is.Not.Null);
                var groupItems = MenuItems(groupMenu);
                Assert.That(groupItems.Select(MenuCaption), Is.EqualTo(new[]
                {
                    "添加资产到该组…", "重命名分组…", "设为默认分组…", "在项目中选中", "删除分组…"
                }));
                var rename = groupItems.Single(item => MenuCaption(item) == "重命名分组…");
                Assert.That(rename.enabledSelf, Is.True);
                yield return WaitFor(() => rename.layout.height > 0 && HasFocusWithin(groupMenu));
                SendPointerClick(rename, button: 0);
                Assert.That(FindWorkbenchMenu(view), Is.Null);
                // 分组刷新可在原生菜单接受点击后、下一个 UI 调度周期前移除原按钮。
                groupButton.RemoveFromHierarchy();
                yield return WaitFor(() => view.Q("workbench-group-lifecycle") != null);
                Assert.That(view.Q<TextField>("workbench-group-name").value, Is.EqualTo(group.Name));
                Submit(view.Q<Button>("workbench-group-lifecycle-cancel"));

                yield return WaitFor(() => entries.GetRootElementForIndex(0) != null);
                SendPointerClick(entries.GetRootElementForIndex(0).Q("workbench-cell-address"), button: 1);
                var excludedMenu = FindWorkbenchMenu(view);
                Assert.That(excludedMenu, Is.Not.Null);
                var disabled = MenuItems(excludedMenu).Single(item => MenuCaption(item) == "复制常量名");
                Assert.That(disabled.enabledSelf, Is.False);
                Assert.That(disabled.tooltip, Does.Contain("已排除出构建"));
                yield return WaitFor(() => HasFocusWithin(excludedMenu));
                var menuFocus = view.focusController.focusedElement as VisualElement;
                using (var cancel = NavigationCancelEvent.GetPooled())
                {
                    cancel.target = menuFocus;
                    menuFocus.SendEvent(cancel);
                }
                yield return WaitFor(() => FindWorkbenchMenu(view) == null);
                var copyConstant = view.Q<Button>("workbench-copy-constant");
                Assert.That(copyConstant.enabledSelf, Is.False);
                Assert.That(copyConstant.tooltip, Does.Contain("已排除出构建"));
                Assert.That(entries.selectedIndices, Is.EqualTo(new[] { 0 }));

                tableFocus.Focus();
                SendKey(tableFocus, KeyCode.F10, EventModifiers.Shift);
                menu = FindWorkbenchMenu(view);
                Assert.That(menu, Is.Not.Null);
                yield return WaitFor(() => HasFocusWithin(menu));
                menuFocus = view.focusController.focusedElement as VisualElement;
                using (var move = NavigationMoveEvent.GetPooled(NavigationMoveEvent.Direction.Down))
                {
                    move.target = menuFocus;
                    menuFocus.SendEvent(move);
                }
                Submit(menuFocus);
                yield return WaitFor(() => FindWorkbenchMenu(view) == null && view.Q("workbench-edit-preview") != null);
                Assert.That(view.Q("workbench-edit-address-mode"), Is.Not.Null);
                Submit(view.Q<Button>("workbench-cancel-edit"));

                var conflictingAddress = view.Q<TextField>("workbench-inline-address");
                conflictingAddress.Focus();
                conflictingAddress.value = "workbench-test/local-draft";
                settings.FindAssetEntry(excludedGuid).SetAddress("workbench-test/changed-externally", postEvent: false);
                SendKey(conflictingAddress, KeyCode.Return);
                Assert.That(view.Q<TextField>("workbench-inline-address"), Is.SameAs(conflictingAddress));
                Assert.That(conflictingAddress.value, Is.EqualTo("workbench-test/local-draft"));
                Assert.That(settings.FindAssetEntry(excludedGuid).address, Is.EqualTo("workbench-test/changed-externally"));
                Assert.That(view.Q("workbench-inline-address-conflict").style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(view.Q<Button>("workbench-apply-address").enabledSelf, Is.False);
                Submit(view.Q<Button>("workbench-reload-inline-address"));
                Assert.That(conflictingAddress.value, Is.EqualTo("workbench-test/changed-externally"));
                Assert.That(view.Q("workbench-inline-address-conflict").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(HasFocusWithin(conflictingAddress), Is.True);

                Submit(view.Q<Button>("workbench-inline-add-label"));
                labelInput = view.Q<TextField>("workbench-inline-new-label");
                yield return WaitFor(() => HasFocusWithin(labelInput));
                const string StaleTag = "标签-旧详情";
                labelInput.value = StaleTag;
                settings.FindAssetEntry(excludedGuid).SetAddress("workbench-test/changed-again", postEvent: false);
                SendKey(labelInput, KeyCode.Return);
                Assert.That(settings.GetLabels(), Does.Not.Contain(StaleTag));
                Assert.That(settings.FindAssetEntry(excludedGuid).labels, Does.Not.Contain(StaleTag));

                Submit(view.Q<Button>("workbench-group-" + excluded.Guid));
                DropAssets(zone);
                picker = view.Q<YLEditorMenu.SelectField<string>>("workbench-edit-target-group");
                Assert.That(picker.value, Is.EqualTo(excluded.Name));
                Submit(view.Q<Button>("workbench-cancel-edit"));

                string spritePath = root + "/sprite.png";
                var texture = new Texture2D(8, 8);
                try
                {
                    File.WriteAllBytes(spritePath, texture.EncodeToPNG());
                }
                finally
                {
                    Object.DestroyImmediate(texture);
                }
                AssetDatabase.ImportAsset(spritePath, ImportAssetOptions.ForceSynchronousImport);
                var importer = (TextureImporter)AssetImporter.GetAtPath(spritePath);
                importer.textureType = TextureImporterType.Sprite;
                importer.spriteImportMode = SpriteImportMode.Single;
                importer.SaveAndReimport();
                var sprite = AssetDatabase.LoadAllAssetsAtPath(spritePath).OfType<Sprite>().Single();
                Assert.That(AssetDatabase.IsSubAsset(sprite), Is.True);

                DragAndDrop.objectReferences = new Object[] { sprite };
                DropAssets(zone);
                var spriteGuid = AssetDatabase.AssetPathToGUID(spritePath);
                var applySprite = view.Q<Button>("workbench-apply-edit");
                Assert.That(applySprite.enabledSelf, Is.False);
                Assert.That(settings.FindAssetEntry(spriteGuid), Is.Null);
                yield return WaitFor(() => view.Q("workbench-add-sources").Query<Button>().ToList()
                    .Any(button => button.text == "选用主资产" && button.style.display.value == DisplayStyle.Flex));
                Submit(view.Q("workbench-add-sources").Query<Button>().ToList()
                    .Single(button => button.text == "选用主资产"));
                yield return WaitFor(() => applySprite.enabledSelf);
                Assert.That(settings.FindAssetEntry(spriteGuid), Is.Null);
                Submit(view.Q<Button>("workbench-cancel-edit"));
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = previousSelection;
                DragAndDrop.objectReferences = previousDragObjects;
                DragAndDrop.paths = previousPaths;
                if (AssetDatabase.IsValidFolder(root))
                {
                    AssetDatabase.DeleteAsset(root);
                }
            }
        }

        [UnityTest]
        public IEnumerator BrowsingDefersGlobalConstantChecksAndCopyRevalidatesBeforeReplacingClipboard()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True);
            var previousSelection = Selection.objects;
            string root = "Assets/YLWorkbenchCopy-" + Guid.NewGuid().ToString("N");
            ResourceWorkbenchWindow window = null;
            try
            {
                AssetDatabase.CreateFolder("Assets", Path.GetFileName(root));
                var settings = AddressableAssetSettings.Create(root + "/Config", "Settings", true, true);
                var group = settings.DefaultGroup;
                AddEntry(settings, group, root + "/first.txt", "route-a");
                AddEntry(settings, group, root + "/second.txt", "route-b");
                var second = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(root + "/second.txt"));
                ResourceWorkbenchWindow.OpenForSelection(group);
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var view = window.rootVisualElement;
                var table = view.Q<MultiColumnListView>("workbench-entries");
                yield return WaitFor(() => table.layout.width > 0 && table.itemsSource.Count == 2);
                table.SetSelection(0);
                var copy = view.Q<Button>("workbench-copy-constant");
                Assert.That(copy.enabledSelf, Is.True);
                const BindingFlags Fields = BindingFlags.NonPublic | BindingFlags.Instance;
                var authoring = typeof(ResourceWorkbenchWindow).GetField("_authoring", Fields).GetValue(window);
                var lookup = authoring.GetType().GetField("_constantLookup", Fields);
                Assert.That(lookup.GetValue(authoring), Is.Null, "浏览条目不应扫描整个工程的发布键。");

                second.SetAddress("route/a", postEvent: false);
                yield return AssertClipboardCopy("keep", () => Submit(copy), initial: "keep");
                Assert.That(copy.enabledSelf, Is.False);
                Assert.That(copy.tooltip, Does.Contain("常量标识符冲突"));

                second.SetAddress("route-b", postEvent: true);
                yield return WaitFor(() => view.Q<Button>("workbench-copy-constant")?.enabledSelf == true);
                yield return AssertClipboardCopy("ResourceNames.Addresses.RouteA",
                    () => Submit(view.Q<Button>("workbench-copy-constant")));

                // 同步更新后又到达的外部通知仍须生效，即使已有一个窗口刷新排队。
                var input = view.Q<TextField>("workbench-inline-address");
                input.value = "route-c";
                Submit(view.Q<Button>("workbench-apply-address"));
                Assert.That(group.entries.Any(entry => entry.address == "route-c"), Is.True);
                second.SetAddress("route-d", postEvent: true);
                yield return WaitFor(() => table.itemsSource.Cast<ResourceWorkbenchQuery.Row>()
                    .Any(row => row.Address == "route-d"));

                var editorPath = root + "/EditorOnly.asset";
                AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<AddressableAssetSettingsDefaultObject>(), editorPath);
                string editorGuid = AssetDatabase.AssetPathToGUID(editorPath);
                settings.CreateOrMoveEntry(editorGuid, group).SetAddress("editor-only");
                yield return WaitFor(() => table.itemsSource.Cast<ResourceWorkbenchQuery.Row>()
                    .Any(row => row.AssetGuid == editorGuid));
                table.SetSelection(table.itemsSource.Cast<ResourceWorkbenchQuery.Row>().ToList()
                    .FindIndex(row => row.AssetGuid == editorGuid));
                Assert.That(view.Q<Button>("workbench-copy-constant").enabledSelf, Is.False);
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = previousSelection;
                if (AssetDatabase.IsValidFolder(root))
                {
                    AssetDatabase.DeleteAsset(root);
                }
            }
        }

        [UnityTest]
        public IEnumerator InlineAddressRejectsInvalidDraftsAndPreservesExternalChanges()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            const string OriginalAddress = "workbench-test/original";
            const string OccupiedAddress = "workbench-test/occupied";
            var previousSelection = Selection.objects;
            string root = "Assets/YLWorkbenchInlineAddress-" + Guid.NewGuid().ToString("N");
            ResourceWorkbenchWindow window = null;
            try
            {
                Assert.That(AssetDatabase.CreateFolder("Assets", Path.GetFileName(root)), Is.Not.Empty);
                Assert.That(AssetDatabase.CreateFolder(root, "Configuration"), Is.Not.Empty);
                var settings = AddressableAssetSettings.Create(root + "/Configuration", "Settings", true, true);
                settings.DisableCatalogUpdateOnStartup = true;
                var group = settings.CreateGroup("Authoring", false, false, false, null, typeof(BundledAssetGroupSchema));
                var path = root + "/original.txt";
                AddEntry(settings, group, path, OriginalAddress);
                AddEntry(settings, group, root + "/occupied.txt", OccupiedAddress);
                AssetDatabase.SaveAssetIfDirty(settings);
                AssetDatabase.SaveAssetIfDirty(group);
                var guid = AssetDatabase.AssetPathToGUID(path);
                var registeredEntry = settings.FindAssetEntry(guid);

                ResourceWorkbenchWindow.OpenForSelection(group);
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                window.position = new Rect(10, 10, 1280, 730);
                window.Focus();
                var view = window.rootVisualElement;
                var entries = view.Q<MultiColumnListView>("workbench-entries");
                yield return WaitFor(() => entries.layout.width > 0 && entries.itemsSource.Count == 2);
                entries.SetSelection(entries.itemsSource.Cast<ResourceWorkbenchQuery.Row>().ToList()
                    .FindIndex(row => row.AssetGuid == guid));
                var address = view.Q<TextField>("workbench-inline-address");
                var addressFeedback = view.Q<HelpBox>("workbench-feedback");
                var addressConflict = view.Q("workbench-inline-address-conflict");
                var applyAddress = view.Q<Button>("workbench-apply-address");
                address.Focus();
                yield return WaitFor(() => HasFocusWithin(address));

                var invalidAddresses = new[]
                {
                    (Value: "", Error: "新地址不能为空"),
                    (Value: OccupiedAddress, Error: $"资源目录键“{OccupiedAddress}”")
                };
                foreach (var (value, error) in invalidAddresses)
                {
                    address.value = value;
                    yield return null;
                    var selection = (Cursor: Math.Min(value.Length, 4), Anchor: Math.Min(value.Length, 1));
                    address.SelectRange(selection.Cursor, selection.Anchor);
                    AssertDraft("输入草稿后");
                    Assert.That(view.Q<Label>("workbench-inline-address-state").text, Is.EqualTo("地址 · 待应用"));

                    var baseline = registeredEntry.address;
                    AssertRejected(baseline, error);
                    Assert.That(addressConflict.style.display.value, Is.EqualTo(DisplayStyle.None));
                    Assert.That(applyAddress.enabledSelf, Is.True);
                    AssertDraft("拒绝无效草稿后");
                    Assert.That(view.Q<Label>("workbench-inline-address-state").text, Is.EqualTo("地址 · 应用失败"));

                    // 先模拟外部修改尚未通知工作台，再通过正常变更事件检验延迟刷新。
                    var externalAddress = baseline + "-external";
                    registeredEntry.SetAddress(externalAddress, postEvent: false);
                    AssertRejected(externalAddress, error);
                    Assert.That(addressConflict.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                    Assert.That(applyAddress.enabledSelf, Is.False);
                    AssertDraft("拒绝冲突提交后");
                    Assert.That(view.Q<Label>("workbench-inline-address-state").text, Is.EqualTo("地址 · 冲突"));

                    var groupButton = view.Q<Button>("workbench-group-" + group.Guid);
                    settings.SetDirty(AddressableAssetSettings.ModificationEvent.EntryModified,
                        registeredEntry, postEvent: true, settingsModified: false);
                    yield return WaitFor(() => groupButton.panel == null);
                    Assert.That(registeredEntry.address, Is.EqualTo(externalAddress));
                    Assert.That(addressConflict.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                    Assert.That(applyAddress.enabledSelf, Is.False);
                    AssertDraft("延迟刷新后");

                    Submit(view.Q<Button>("workbench-reload-inline-address"));
                    Assert.That(address.value, Is.EqualTo(externalAddress));
                    Assert.That(addressConflict.style.display.value, Is.EqualTo(DisplayStyle.None));
                    Assert.That(HasFocusWithin(address), Is.True);

                    void AssertDraft(string step)
                    {
                        Assert.That(view.Q<TextField>("workbench-inline-address"), Is.SameAs(address), step);
                        Assert.That(address.value, Is.EqualTo(value), step);
                        Assert.That(HasFocusWithin(address), Is.True, step);
                        Assert.That((address.cursorIndex, address.selectIndex), Is.EqualTo(selection), step);
                    }
                }

                void AssertRejected(string expectedAddress, string error)
                {
                    var undoGroup = Undo.GetCurrentGroup();
                    var settingsDirty = EditorUtility.GetDirtyCount(settings);
                    var groupDirty = EditorUtility.GetDirtyCount(group);
                    var saved = ReadAuthoringFiles(root);
                    SendKey(address, KeyCode.Return);
                    Assert.That(registeredEntry.address, Is.EqualTo(expectedAddress));
                    Assert.That(addressFeedback.text, Does.Contain(error));
                    Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoGroup));
                    Assert.That(EditorUtility.GetDirtyCount(settings), Is.EqualTo(settingsDirty));
                    Assert.That(EditorUtility.GetDirtyCount(group), Is.EqualTo(groupDirty));
                    var filesAfter = ReadAuthoringFiles(root);
                    Assert.That(filesAfter.Keys, Is.EquivalentTo(saved.Keys));
                    foreach (var file in saved)
                    {
                        Assert.That(filesAfter[file.Key], Is.EqualTo(file.Value), file.Key);
                    }
                }
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = previousSelection;
                if (AssetDatabase.IsValidFolder(root))
                {
                    AssetDatabase.DeleteAsset(root);
                }
            }
        }

        private static void DropAssets(VisualElement target)
        {
            using var drop = DragPerformEvent.GetPooled();
            drop.target = target;
            target.SendEvent(drop);
        }

        private static void SendKey(VisualElement target, KeyCode key, EventModifiers modifiers = EventModifiers.None)
        {
            using var evt = KeyDownEvent.GetPooled(new Event { type = EventType.KeyDown, keyCode = key, modifiers = modifiers });
            evt.target = target;
            target.SendEvent(evt);
        }

        private static void SendWindowKey(EditorWindow window, KeyCode key, char character,
            EventModifiers modifiers = EventModifiers.None) =>
            window.SendEvent(new Event { type = EventType.KeyDown, keyCode = key, character = character, modifiers = modifiers });

        private static bool HasFocusWithin(VisualElement element) =>
            element?.focusController?.focusedElement is VisualElement focused &&
            (element == focused || element.Contains(focused));

        private static VisualElement FindWorkbenchMenu(VisualElement root) => root.panel.visualTree.Q("workbench-menu");

        private static List<VisualElement> MenuItems(VisualElement menu) =>
            menu.Query<VisualElement>(className: "yl-workbench-menu-row").ToList();

        private static string MenuCaption(VisualElement item) =>
            item.Q<Label>(className: "yl-workbench-menu-caption").text;

        private static string ReadTooltip(VisualElement target)
        {
            using var evt = TooltipEvent.GetPooled();
            evt.target = target;
            target.SendEvent(evt);
            return evt.tooltip;
        }

        internal static void SendPointerClick(VisualElement target, int button)
        {
            using var down = PointerDownEvent.GetPooled(new Event
            {
                type = EventType.MouseDown,
                button = button,
                mousePosition = target.worldBound.center
            });
            down.target = target;
            target.SendEvent(down);
            using var up = PointerUpEvent.GetPooled(new Event
            {
                type = EventType.MouseUp,
                button = button,
                mousePosition = target.worldBound.center
            });
            up.target = target;
            target.SendEvent(up);
        }

        private static IEnumerator VerifySidebarLabelFilter(VisualElement root, MultiColumnListView entries,
            INotifyValueChanged<string> search, string labelName, string groupGuid, string otherGroupGuid,
            string taggedAddress, string plainAddress, string otherAddress)
        {
            var groups = root.Q<ScrollView>("workbench-groups");
            var labels = root.Q<ScrollView>("workbench-labels");
            var options = labels.Q("workbench-label-options");
            var clear = root.Q<Button>("workbench-label-reset");
            var all = root.Q<Button>("workbench-group-all");
            var missing = root.Q<Button>("workbench-show-missing-assets");
            Assert.That(clear.style.display.value, Is.EqualTo(DisplayStyle.None));
            var buttons = options.Children().OfType<Button>().ToArray();
            var unlabeled = options.Q<Button>("workbench-label-unlabeled");
            Assert.That(unlabeled.Q(className: "yl-label-symbol"), Is.Null);
            Assert.That(unlabeled.ClassListContains("yl-unlabeled-filter"), Is.True);
            Assert.That(ReadTooltip(unlabeled), Is.Null.Or.Empty);
            Assert.That(ReadTooltip(all), Is.Null.Or.Empty);
            Assert.That(missing.Q<Label>(className: "yl-group-count").text, Is.EqualTo("0"));
            Assert.That(missing.ClassListContains("yl-has-missing-assets"), Is.False);
            Assert.That(options.ElementAt(1).ClassListContains("yl-sidebar-label-divider"), Is.True);
            var label = buttons.Last();
            Assert.That(label.userData, Is.EqualTo(new ResourceWorkbenchQuery.LabelFilter(labelName)));
            Assert.That(ReadTooltip(label), Is.EqualTo(labelName));
            Assert.That(label.Q<Label>(className: "yl-label-symbol").text, Is.EqualTo("#"));
            var caption = label.Q<Label>(className: "yl-group-button-label");
            Assert.That(caption.text, Is.EqualTo(labelName));
            var unlabeledCaption = unlabeled.Q<Label>(className: "yl-group-button-label");
            Assert.That(unlabeledCaption.worldBound.xMin, Is.EqualTo(caption.worldBound.xMin).Within(1));
            Assert.That(caption.resolvedStyle.textOverflow, Is.EqualTo(TextOverflow.Ellipsis));
            Assert.That(caption.resolvedStyle.whiteSpace, Is.EqualTo(WhiteSpace.NoWrap));
            Assert.That(label.Q<Label>(className: "yl-group-count").text, Is.EqualTo("2"));
            var unused = buttons.Single(button =>
                Equals(button.userData, new ResourceWorkbenchQuery.LabelFilter("unused-label")));
            Assert.That(unused.Q<Label>(className: "yl-group-count").text, Is.EqualTo("0"));
            Assert.That(ReadTooltip(unused), Is.Null.Or.Empty);

            yield return VerifySidebarSections(root, groups, labels);
            yield return WaitFor(() => options.layout.height >= buttons.Length * 29 && labels.verticalScroller.highValue > 0);
            labels.scrollOffset = new Vector2(0, labels.verticalScroller.highValue);
            yield return WaitFor(() => label.worldBound.yMax <= labels.contentViewport.worldBound.yMax + 1 &&
                label.worldBound.yMin >= labels.contentViewport.worldBound.yMin - 1 &&
                Mathf.Abs(labels.scrollOffset.y - labels.verticalScroller.highValue) < 1);
            var labelScrollPosition = labels.scrollOffset.y;
            groups.scrollOffset = new Vector2(0, groups.verticalScroller.highValue);
            yield return WaitFor(() => groups.scrollOffset.y > 0);
            Assert.That(labels.scrollOffset.y, Is.EqualTo(labelScrollPosition).Within(1));
            labels.scrollOffset = Vector2.zero;
            yield return WaitFor(() => labels.scrollOffset.y == 0);
            Assert.That(groups.scrollOffset.y, Is.GreaterThan(0));
            labels.scrollOffset = new Vector2(0, labelScrollPosition);

            const string ActiveClass = "yl-group-button-active";
            var selectedGroup = groups.Q<Button>("workbench-group-" + groupGuid);
            yield return VerifySelectedSidebarRow(selectedGroup, groups.Q<Button>("workbench-group-" + otherGroupGuid));
            Assert.That(all.ClassListContains(ActiveClass), Is.False);
            Assert.That(missing.ClassListContains(ActiveClass), Is.False);
            Submit(label);
            Assert.That(clear.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            yield return VerifySelectedSidebarFilter(label);
            Assert.That(entries.itemsSource.Count, Is.EqualTo(1));
            Assert.That(((ResourceWorkbenchQuery.Row)entries.itemsSource[0]).Address, Is.EqualTo(taggedAddress));
            Submit(label);
            Assert.That(clear.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(label.ClassListContains(ActiveClass), Is.False);
            Assert.That(entries.itemsSource.Count, Is.EqualTo(2));
            Assert.That(root.Q("workbench-filter-chips").style.display.value, Is.EqualTo(DisplayStyle.None));

            Submit(label);
            Submit(groups.Q<Button>("workbench-group-" + otherGroupGuid));
            Assert.That(label.ClassListContains(ActiveClass), Is.True);
            Assert.That(entries.itemsSource.Count, Is.EqualTo(1));
            Assert.That(((ResourceWorkbenchQuery.Row)entries.itemsSource[0]).Address, Is.EqualTo(otherAddress));
            Submit(selectedGroup);
            search.value = plainAddress;
            yield return WaitFor(() => entries.itemsSource.Count == 0);
            Assert.That(label.Q<Label>(className: "yl-group-count").text, Is.EqualTo("2"));
            clear.Focus();
            Submit(clear);
            Assert.That(clear.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(root.focusController.focusedElement, Is.SameAs(root.Q<Button>("workbench-toggle-labels")));
            Assert.That(entries.itemsSource.Count, Is.EqualTo(1));
            Assert.That(((ResourceWorkbenchQuery.Row)entries.itemsSource[0]).Address, Is.EqualTo(plainAddress));
            Assert.That(options.Children().Last(), Is.SameAs(label));
            Assert.That(labels.scrollOffset.y, Is.EqualTo(labelScrollPosition).Within(1));

            Submit(label);
            Assert.That(entries.itemsSource.Count, Is.Zero);
            var toggleLabels = root.Q<Button>("workbench-toggle-labels");
            var labelSection = root.Q("workbench-label-filter");
            Submit(toggleLabels);
            yield return WaitFor(() => labelSection.resolvedStyle.display == DisplayStyle.None &&
                clear.resolvedStyle.display == DisplayStyle.Flex && clear.layout.width > 0);
            Submit(clear);
            Assert.That(clear.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(entries.itemsSource.Cast<ResourceWorkbenchQuery.Row>().Single().Address, Is.EqualTo(plainAddress));
            Submit(toggleLabels);
            yield return WaitFor(() => labelSection.resolvedStyle.display == DisplayStyle.Flex);
            search.value = "";
            yield return WaitFor(() => entries.itemsSource.Count == 2);
        }

        private static IEnumerator VerifySidebarSections(VisualElement root, ScrollView groups, ScrollView labels)
        {
            var sidebar = root.Q("workbench-groups-pane");
            var split = sidebar.Q<TwoPaneSplitView>("workbench-sidebar-split");
            var views = sidebar.Q("workbench-sidebar-views");
            var footer = sidebar.Q("workbench-sidebar-footer");
            var groupHeader = sidebar.Q("workbench-groups-header");
            var labelHeader = sidebar.Q("workbench-labels-header");
            var toggleGroups = groupHeader.Q<Button>("workbench-toggle-groups");
            var toggleLabels = labelHeader.Q<Button>("workbench-toggle-labels");
            Assert.That(sidebar.Query<ScrollView>().ToList(), Is.EquivalentTo(new[] { groups, labels }));
            Assert.That(split.viewDataKey, Is.EqualTo(split.name));
            Assert.That(split.orientation, Is.EqualTo(TwoPaneSplitViewOrientation.Vertical));
            Assert.That(groupHeader.Q<Button>("workbench-new-group"), Is.Not.Null);
            Assert.That(labelHeader.Q<Button>("workbench-label-reset"), Is.Not.Null);
            Assert.That(footer.Q<Button>("workbench-new-label"), Is.Not.Null);
            Assert.That(footer.Q<Button>("workbench-manage-labels"), Is.Not.Null);
            Assert.That(sidebar.Q<Label>("workbench-groups-count").text,
                Is.EqualTo(groups.Q("workbench-group-options").childCount.ToString()));
            Assert.That(sidebar.Q<Label>("workbench-labels-count").text,
                Is.EqualTo((labels.Query<Button>(className: "yl-group-button").ToList().Count - 1).ToString()));
            var shortcuts = views.Children().OfType<Button>().ToArray();
            Assert.That(shortcuts.Select(button => button.name),
                Is.EqualTo(new[] { "workbench-group-all", "workbench-show-missing-assets" }));
            Assert.That(shortcuts[0].Q<YLEditorIcon>(className: "yl-icon-list"), Is.Not.Null);
            Assert.That(shortcuts[1].Q<YLEditorIcon>(className: "yl-icon-triangle-alert"), Is.Not.Null);
            var entryCount = groups.Query<Label>(className: "yl-group-count").ToList().Sum(label => int.Parse(label.text));
            Assert.That(shortcuts[0].Q<Label>(className: "yl-group-count").text, Is.EqualTo(entryCount.ToString()));
            Assert.That(shortcuts[1].Q<Label>(className: "yl-group-count").text, Is.EqualTo("0"));
            Assert.That(ReadTooltip(shortcuts[1]), Is.Null.Or.Empty);

            yield return WaitFor(() => split.fixedPane?.layout.height > 75 && split.flexedPane?.layout.height > 75 &&
                GetSplitHandle(split).worldBound.height > 0);
            Assert.That(split.fixedPane.Contains(groups), Is.True);
            Assert.That(split.flexedPane.Contains(labels), Is.True);
            VerifySplitterHitArea(split);
            float oldHeight = split.fixedPane.layout.height;
            // 留出窄窗第二行顶栏和标签区的空间，验证实际可恢复的分栏高度。
            float targetHeight = Mathf.Clamp(oldHeight + 30, 180, split.layout.height - 160);
            float drag = Mathf.Abs(targetHeight - oldHeight) < 1.5f ? -30 : targetHeight - oldHeight;
            DragSplitter(split, drag);
            yield return WaitFor(() => Mathf.Abs(split.fixedPane.layout.height - oldHeight - drag) < 1.5f);
            float groupHeight = split.fixedPane.layout.height;

            var originalWidth = root.style.width;
            foreach (var width in new[] { 1280, 720 })
            {
                root.style.width = width;
                yield return WaitFor(() => WidthIs(root.Q("workbench-authoring"), width));
                float footerBottom = footer.worldBound.yMax;
                float viewsBottom = views.worldBound.yMax;
                var arrow = toggleGroups.Q<YLEditorIcon>(className: "yl-sidebar-arrow");
                Submit(toggleGroups);
                yield return WaitFor(() => split.fixedPane.resolvedStyle.display == DisplayStyle.None &&
                    Near(groupHeader.worldBound.yMin, viewsBottom) &&
                    Near(labelHeader.worldBound.yMin, groupHeader.worldBound.yMax) &&
                    Near(split.flexedPane.worldBound.yMax, footer.worldBound.yMin), DescribeSidebarGeometry);
                Assert.That(groupHeader.worldBound.yMin, Is.EqualTo(viewsBottom).Within(1.5f));
                Assert.That(labelHeader.worldBound.yMin, Is.EqualTo(groupHeader.worldBound.yMax).Within(1.5f));
                Assert.That(split.flexedPane.worldBound.yMax, Is.EqualTo(footer.worldBound.yMin).Within(1.5f));
                Assert.That(toggleGroups.Q<YLEditorIcon>(className: "yl-sidebar-arrow"), Is.SameAs(arrow));
                Assert.That(arrow.ClassListContains("yl-sidebar-arrow-closed"), Is.True);

                Submit(toggleLabels);
                yield return WaitFor(() => split.resolvedStyle.display == DisplayStyle.None &&
                    Near(groupHeader.worldBound.yMin, viewsBottom) &&
                    Near(labelHeader.worldBound.yMin, groupHeader.worldBound.yMax), DescribeSidebarGeometry);
                Assert.That(groupHeader.layout.height, Is.InRange(26f, 36f));
                Assert.That(labelHeader.layout.height, Is.InRange(26f, 36f));
                Assert.That(labelHeader.worldBound.yMin, Is.EqualTo(groupHeader.worldBound.yMax).Within(1.5f));
                Assert.That(footer.worldBound.yMax, Is.EqualTo(footerBottom).Within(1.5f));

                Submit(toggleGroups);
                yield return WaitFor(() => split.flexedPane.resolvedStyle.display == DisplayStyle.None &&
                    Near(split.fixedPane.worldBound.yMin, viewsBottom) &&
                    Near(split.fixedPane.worldBound.yMax, labelHeader.worldBound.yMin) &&
                    Near(labelHeader.worldBound.yMax, footer.worldBound.yMin), DescribeSidebarGeometry);
                Assert.That(split.fixedPane.worldBound.yMin, Is.EqualTo(viewsBottom).Within(1.5f));
                Assert.That(split.fixedPane.worldBound.yMax, Is.EqualTo(labelHeader.worldBound.yMin).Within(1.5f));
                Assert.That(labelHeader.worldBound.yMax, Is.EqualTo(footer.worldBound.yMin).Within(1.5f));

                Submit(toggleLabels);
                yield return WaitFor(() => split.fixedPane.resolvedStyle.display == DisplayStyle.Flex &&
                    split.flexedPane.resolvedStyle.display == DisplayStyle.Flex &&
                    Near(split.fixedPane.layout.height, groupHeight) &&
                    Near(split.fixedPane.worldBound.yMin, viewsBottom) &&
                    Near(labelHeader.worldBound.yMin, split.fixedPane.worldBound.yMax) &&
                    Near(split.flexedPane.worldBound.yMax, footer.worldBound.yMin), DescribeSidebarGeometry);
                Assert.That(split.fixedPane.layout.height, Is.EqualTo(groupHeight).Within(1.5f));
                Assert.That(footer.worldBound.yMax, Is.EqualTo(footerBottom).Within(1.5f));
            }
            // 降低窗口高度会压缩分组区。放大后应恢复用户拖出的高度。
            var originalHeight = root.style.height;
            root.style.width = 540;
            root.style.height = 360;
            yield return WaitFor(() => WidthIs(root.Q("workbench-authoring"), 540) &&
                sidebar.ClassListContains("yl-sidebar-short") && split.fixedPane.layout.height < groupHeight - 1.5f &&
                groups.contentViewport.layout.height > 0 && labels.contentViewport.layout.height > 0, DescribeSidebarGeometry);
            root.style.height = originalHeight;
            root.style.width = originalWidth;
            yield return WaitFor(() => WidthIs(root.Q("workbench-authoring"), originalWidth.value.value) &&
                !sidebar.ClassListContains("yl-sidebar-short") && Near(split.fixedPane.layout.height, groupHeight),
                DescribeSidebarGeometry);

            static bool Near(float first, float second) => Mathf.Abs(first - second) <= 1.5f;

            string DescribeSidebarGeometry() =>
                $"分组目标高度 {groupHeight}，快捷视图 {views.worldBound}，分割器 {split.worldBound}，" +
                $"分组 {split.fixedPane.worldBound} / 标题 {groupHeader.worldBound}，" +
                $"标签 {split.flexedPane.worldBound} / 标题 {labelHeader.worldBound}，页脚 {footer.worldBound}。";
        }

        private static IEnumerator VerifySelectedSidebarRow(Button selected, Button other)
        {
            Assert.That(selected.ClassListContains("yl-group-button-active"), Is.True);
            Assert.That(other.ClassListContains("yl-group-button-active"), Is.False);
            var caption = selected.Q<Label>(className: "yl-group-button-label");
            yield return WaitFor(() => caption.resolvedStyle.unityFontStyleAndWeight == FontStyle.Bold &&
                selected.resolvedStyle.backgroundColor != other.resolvedStyle.backgroundColor);
            var count = selected.Q<Label>(className: "yl-group-count");
            Assert.That(selected.resolvedStyle.borderLeftWidth, Is.EqualTo(3f).Within(0.25f));
            Assert.That(selected.resolvedStyle.borderLeftColor.a, Is.EqualTo(1f));
            Assert.That(count.resolvedStyle.backgroundColor, Is.EqualTo(selected.resolvedStyle.borderLeftColor));
            Assert.That(selected.resolvedStyle.backgroundColor, Is.Not.EqualTo(other.resolvedStyle.backgroundColor));
        }

        private static IEnumerator VerifySelectedSidebarFilter(Button selected)
        {
            Assert.That(selected.ClassListContains("yl-choice-filter"), Is.True);
            Assert.That(selected.ClassListContains("yl-group-button-active"), Is.True);
            var check = selected.Q<YLEditorIcon>(className: "yl-choice-check");
            Assert.That(check.ClassListContains("yl-icon-check"), Is.True);
            yield return WaitFor(() => check.resolvedStyle.visibility == Visibility.Visible &&
                check.resolvedStyle.opacity > 0.99f && check.resolvedStyle.backgroundImage.texture != null,
                () => $"筛选勾选状态 {check.resolvedStyle.opacity}。");
            Assert.That(selected.Q<Label>(className: "yl-group-count").resolvedStyle.backgroundColor,
                Is.Not.EqualTo(selected.resolvedStyle.borderLeftColor));
        }

        [UnityTest]
        public IEnumerator SwitchingToProjectPreservesDrawerAddressDraftAndFocus()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var previousSelection = Selection.objects;
            var previousWindow = EditorWindow.focusedWindow;
            var projectBrowserType = typeof(EditorWindow).Assembly.GetType("UnityEditor.ProjectBrowser");
            Assert.That(projectBrowserType, Is.Not.Null);
            var existingProjectWindows = Resources.FindObjectsOfTypeAll(projectBrowserType);
            var folder = "Assets/YLWorkbenchProjectFocus-" + Guid.NewGuid().ToString("N");
            ResourceWorkbenchWindow window = null;
            EditorWindow project = null;
            string folderGuid = null;
            _restoreWindowState = Restore;
            try
            {
                folderGuid = AssetDatabase.CreateFolder("Assets", Path.GetFileName(folder));
                Assert.That(folderGuid, Is.Not.Empty);
                Assert.That(AssetDatabase.CreateFolder(folder, "Configuration"), Is.Not.Empty);
                var settings = AddressableAssetSettings.Create(folder + "/Configuration", "Settings", true, true);
                var group = settings.DefaultGroup;
                const string RegisteredAddress = "workbench-test/original-address";
                var path = folder + "/entry.txt";
                AddEntry(settings, group, path, RegisteredAddress);
                var asset = AssetDatabase.LoadMainAssetAtPath(path);
                Assert.That(asset, Is.Not.Null);
                var entry = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(path));
                AssetDatabase.SaveAssetIfDirty(group);
                var groupPath = AssetDatabase.GetAssetPath(group);
                var groupBytes = File.ReadAllBytes(groupPath);

                project = EditorWindow.GetWindow(projectBrowserType);
                Assert.That(project, Is.Not.Null);
                // 新建或被其他页签覆盖的 Project 可能还没有完成第一次原生面板更新。
                // 先建立真实可交接的窗口，后续仍须观察到地址框自己的 FocusOut。
                project.ShowTab();
                project.Focus();
                bool hasShownProject = false;
                project.rootVisualElement.schedule.Execute(() => hasShownProject = true);
                yield return WaitFor(() => hasShownProject && EditorWindow.focusedWindow == project &&
                    project.rootVisualElement.layout.width > 0);
                ResourceWorkbenchWindow.OpenForSelection(group);
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                window.ShowTab();
                window.position = new Rect(60, 60, 900, 620);
                window.Focus();
                var root = window.rootVisualElement;
                root.style.width = 900;
                yield return WaitFor(() => EditorWindow.focusedWindow == window &&
                    root.Q("workbench-authoring")?.layout.width < 960 &&
                    root.Q<MultiColumnListView>("workbench-entries")?.itemsSource?.Count == 1);
                var entries = root.Q<MultiColumnListView>("workbench-entries");
                var drawer = root.Q("workbench-details-drawer");
                var tableFocus = entries.Q<ScrollView>().contentContainer;
                entries.SetSelection(0);
                tableFocus.Focus();
                Assert.That(HasFocusWithin(entries), Is.True);
                var trigger = root.Q<Button>("workbench-view-details");
                Submit(trigger);
                yield return WaitFor(() => HasFocusWithin(drawer));
                var address = drawer.Q<TextField>("workbench-inline-address");
                address.Focus();
                yield return WaitFor(() => HasFocusWithin(address));
                Assert.That(address, Is.Not.Null);
                const string Draft = "workbench-test/unsaved-address";
                address.value = Draft;
                var input = root.focusController.focusedElement;
                foreach (var selection in new[] { (Cursor: 8, Anchor: 3), (Cursor: 3, Anchor: 8), (Cursor: 5, Anchor: 5) })
                {
                    // 上一次返焦可能还有跨布局的选区恢复。先等面板完成该轮更新，再模拟下一次用户选择。
                    bool isReady = false;
                    address.schedule.Execute(() => address.schedule.Execute(() => isReady = true));
                    yield return WaitFor(() => isReady && EditorWindow.focusedWindow == window && HasFocusWithin(address));
                    address.SelectRange(selection.Cursor, selection.Anchor);
                    Assert.That((address.cursorIndex, address.selectIndex), Is.EqualTo(selection));

                    // 窗口交接与面板失焦分开验证，不能把原生窗口尚未切换当成抽屉抢焦。
                    bool hasLostFocus = false;
                    void ObserveBlur(FocusOutEvent evt)
                    {
                        hasLostFocus = true;
                    }
                    address.RegisterCallback<FocusOutEvent>(ObserveBlur, TrickleDown.TrickleDown);
                    project.ShowTab();
                    project.Focus();
                    yield return WaitFor(() => EditorWindow.focusedWindow == project && hasLostFocus && !HasFocusWithin(drawer),
                        () => $"窗口 {EditorWindow.focusedWindow?.GetType().Name}，输入框失焦 {hasLostFocus}，" +
                            $"面板焦点 {root.focusController.focusedElement}，选区 {selection}。");
                    address.UnregisterCallback<FocusOutEvent>(ObserveBlur, TrickleDown.TrickleDown);
                    var hasReclaimedFocus = false;
                    void ObserveFocus(FocusInEvent evt)
                    {
                        hasReclaimedFocus = true;
                    }
                    drawer.RegisterCallback<FocusInEvent>(ObserveFocus, TrickleDown.TrickleDown);
                    Selection.activeObject = Selection.activeObject == asset ? group : asset;
                    yield return null;
                    yield return null;
                    Assert.That(EditorWindow.focusedWindow, Is.SameAs(project));
                    drawer.UnregisterCallback<FocusInEvent>(ObserveFocus, TrickleDown.TrickleDown);
                    Assert.That(hasReclaimedFocus, Is.False, "Changing the Project selection returned focus to the drawer.");
                    Assert.That(HasFocusWithin(drawer), Is.False, "The inactive Workbench reclaimed drawer focus.");
                    Assert.That(drawer.style.display.value, Is.EqualTo(DisplayStyle.Flex));

                    window.ShowTab();
                    window.Focus();
                    yield return WaitFor(() => EditorWindow.focusedWindow == window && HasFocusWithin(address));
                    Assert.That(root.focusController.focusedElement, Is.SameAs(input));
                    Assert.That(drawer.Q<TextField>("workbench-inline-address"), Is.SameAs(address));
                    Assert.That(address.value, Is.EqualTo(Draft));
                    yield return WaitFor(() => HasFocusWithin(address) &&
                        (address.cursorIndex, address.selectIndex) == selection,
                        () => $"返回资源工作台后地址选区为 ({address.cursorIndex}, {address.selectIndex})，期望 {selection}。");
                    Assert.That(entry.address, Is.EqualTo(RegisteredAddress));
                }

                SendWindowKey(window, KeyCode.X, 'x');
                var continuedDraft = Draft.Insert(5, "x");
                yield return WaitFor(() => address.value == continuedDraft,
                    () => $"从 Project 返回后继续输入得到 {address.value}，期望 {continuedDraft}。");
                Assert.That((address.cursorIndex, address.selectIndex), Is.EqualTo((6, 6)));
                // 单独模拟仅收到窗口通知、原生面板没有同步失焦的分支。上面的真实窗口交接仍须全部通过。
                var authoring = (ResourceWorkbenchAuthoringView)typeof(ResourceWorkbenchWindow)
                    .GetField("_authoring", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(window);
                address.SelectRange(7, 2);
                authoring.SetDetailsWindowFocus(false);
                yield return WaitFor(() => !HasFocusWithin(address));
                authoring.SetDetailsWindowFocus(true);
                yield return WaitFor(() => HasFocusWithin(address) &&
                    (address.cursorIndex, address.selectIndex) == (7, 2));
                Assert.That(address.value, Is.EqualTo(continuedDraft));

                SendWindowKey(window, KeyCode.Escape, '\u001b');
                Assert.That(drawer.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(HasFocusWithin(trigger), Is.True);
                Assert.That(root.focusController.focusedElement, Is.SameAs(trigger));
                Assert.That(entry.address, Is.EqualTo(RegisteredAddress));
                Assert.That(File.ReadAllBytes(groupPath), Is.EqualTo(groupBytes));
            }
            finally
            {
                RestoreWindowState();
            }

            void Restore()
            {
                Selection.objects = previousSelection;
                if (window)
                {
                    window.Close();
                }
                if (project && !existingProjectWindows.Contains(project))
                {
                    project.Close();
                }
                if (previousWindow)
                {
                    previousWindow.ShowTab();
                    previousWindow.Focus();
                }
                if (!string.IsNullOrEmpty(folderGuid) && AssetDatabase.IsValidFolder(folder))
                {
                    Assert.That(AssetDatabase.AssetPathToGUID(folder), Is.EqualTo(folderGuid));
                    Assert.That(AssetDatabase.DeleteAsset(folder), Is.True);
                }
            }
        }

        private static IEnumerator VerifyDetailsDrawer(ResourceWorkbenchWindow window, AddressableAssetGroup group,
            MultiColumnListView entries)
        {
            window.position = new Rect(40, 40, 1040, 680);
            window.Focus();
            var root = window.rootVisualElement;
            var authoring = root.Q("workbench-authoring");
            var details = authoring.Q("workbench-entry-details");
            var close = details.Q<Button>("workbench-close-details");
            var groupButton = authoring.Q<Button>("workbench-group-" + group.Guid);
            var pane = authoring.Q("workbench-details-pane");
            var drawer = authoring.Q("workbench-details-drawer");
            Assert.That(groupButton.enabledInHierarchy, Is.True);

            var previousWidth = root.style.width;
            root.style.width = 1000;
            yield return WaitFor(() => authoring.layout.width >= 960 && details.parent == pane);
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
            Assert.That(buildStatus.text, Is.EqualTo(group.GetSchema<BundledAssetGroupSchema>().IncludeInBuild
                ? "参与构建" : "已排除"));
            Assert.That(details.Q("group-policy-pending").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            var draftValue = draft.value;

            root.style.width = 900;
            yield return WaitFor(() => authoring.layout.width < 960 && details.parent == drawer);
            Assert.That(details.parent, Is.SameAs(drawer));
            Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(close.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(details.Q<Toggle>("group-policy-in-build"), Is.SameAs(draft));
            Assert.That(draft.value, Is.EqualTo(draftValue));

            root.style.width = 1000;
            yield return WaitFor(() => authoring.layout.width >= 960 && details.parent == pane);
            Assert.That(details.parent, Is.SameAs(pane));
            Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(close.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(details.Q<Toggle>("group-policy-in-build").value, Is.EqualTo(draftValue));

            root.style.width = 900;
            yield return WaitFor(() => authoring.layout.width < 960 && details.parent == drawer);
            Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.None));
            Submit(authoring.Q<Button>("workbench-group-" + group.Guid));
            Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.None));
            var show = authoring.Q<Button>("workbench-view-details");
            Assert.That(show.text, Is.EqualTo("分组设置"));
            Submit(show);
            Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(details.parent, Is.SameAs(drawer));
            yield return WaitFor(() => HasFocusWithin(details));
            Assert.That(HasFocusWithin(close), Is.True);
            var tableFocus = entries.Q<ScrollView>().contentContainer;
            tableFocus.Focus();
            Assert.That(HasFocusWithin(entries), Is.False);
            SendKey(tableFocus, KeyCode.Delete);
            SendKey(tableFocus, KeyCode.F2);
            Assert.That(authoring.Q("workbench-edit-preview"), Is.Null);
            yield return WaitFor(() => HasFocusWithin(close));
            SendKey(close, KeyCode.Tab, EventModifiers.Shift);
            Assert.That(HasFocusWithin(details), Is.True);
            SendKey(authoring.focusController.focusedElement as VisualElement, KeyCode.Escape);
            Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(HasFocusWithin(show), Is.True);

            entries.SetSelection(0);
            yield return null;
            Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(show.text, Is.EqualTo("查看详情"));
            Submit(show);
            Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(details.Q("workbench-detail-metadata"), Is.Not.Null);
            yield return WaitFor(() => HasFocusWithin(close));
            var inlineBox = details.Q("workbench-inline-address").Q(className: "unity-base-field__input");
            var inlineApply = details.Q("workbench-apply-address");
            yield return WaitFor(() => inlineBox.layout.width > 0 && inlineApply.layout.height > 0);
            Assert.That(inlineApply.worldBound.center.y, Is.EqualTo(inlineBox.worldBound.center.y).Within(1));
            Assert.That(inlineApply.worldBound.xMin - inlineBox.worldBound.xMax, Is.EqualTo(6).Within(1),
                $"地址框 {inlineBox.worldBound}，应用按钮 {inlineApply.worldBound}");
            SendKey(tableFocus, KeyCode.Delete);
            SendKey(tableFocus, KeyCode.F2);
            Assert.That(authoring.Q("workbench-edit-preview"), Is.Null);
            Assert.That(HasFocusWithin(close), Is.True);

            var remove = details.Q("workbench-detail-actions").Query<Button>().ToList()
                .Single(button => button.text == "从分组移除");
            var groupEntryGuids = group.entries.Select(entry => entry.guid).ToArray();
            yield return VerifyDrawerModalKeyboard(window, drawer, close, remove, group);
            Assert.That(group.entries.Select(entry => entry.guid), Is.EquivalentTo(groupEntryGuids));

            var shade = authoring.Q("workbench-details-shade");
            SendPointerClick(shade, button: 0);
            Assert.That(drawer.ClassListContains("yl-drawer-exit"), Is.True);
            Assert.That(shade.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(HasFocusWithin(show), Is.True);
            yield return WaitFor(() => shade.style.display.value == DisplayStyle.None);
            Assert.That(drawer.ClassListContains("yl-drawer-exit"), Is.False);

            var addressColumn = entries.columns["address"];
            addressColumn.width = 340;
            root.style.width = 540;
            yield return WaitFor(() => !entries.columns["type"].visible && !entries.columns["labels"].visible);
            root.style.width = 1200;
            yield return WaitFor(() => entries.columns["type"].visible && entries.columns["labels"].visible &&
                entries.GetRootElementForIndex(0)?.Q(className: "yl-entry-cell-type")?.layout.width > 0);
            Assert.That(entries.selectedIndex, Is.EqualTo(0));
            Assert.That(entries.GetRootElementForIndex(0).Q("workbench-cell-labels"), Is.Not.Null);
            Assert.That(addressColumn.width, Is.EqualTo(new Length(340)));
            yield return WaitFor(() => Mathf.Abs(entries.GetRootElementForIndex(0).Q("workbench-cell-address")
                .layout.width - 340f) <= 1f, () => DescribeTable(entries));
            var scroller = entries.Q<ScrollView>().horizontalScroller;
            yield return WaitFor(() => scroller.resolvedStyle.display == DisplayStyle.None,
                () => $"恢复宽窗后仍有横向滚动，范围 {scroller.highValue}。");
            root.style.width = 900;
            yield return WaitFor(() => details.parent == drawer);

            tableFocus.Focus();
            SendKey(tableFocus, KeyCode.F2);
            var addressDialog = authoring.Q("workbench-edit-preview");
            Assert.That(addressDialog, Is.Not.Null);
            Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.None));
            yield return WaitFor(() => HasFocusWithin(addressDialog));
            SendWindowKey(window, KeyCode.Escape, '\0');
            Assert.That(authoring.Q("workbench-edit-preview"), Is.Null);
            Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(HasFocusWithin(entries), Is.True);

            Submit(show);
            Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.Flex));

            Navigate(root, "overview");
            Navigate(root, "authoring");
            var restored = root.Q("workbench-authoring");
            Assert.That(restored, Is.Not.SameAs(authoring));
            details = restored.Q("workbench-entry-details");
            yield return WaitFor(() => details.parent == restored.Q("workbench-details-drawer"));
            Assert.That(details.style.display.value, Is.EqualTo(DisplayStyle.None));
            var restoredEntries = restored.Q<MultiColumnListView>("workbench-entries");
            Assert.That(restoredEntries.selectedIndex, Is.EqualTo(0));
            yield return WaitFor(() =>
            {
                var cell = restoredEntries.GetRootElementForIndex(0)?.Q("workbench-cell-address");
                var hit = cell?.panel?.Pick(cell.worldBound.center);
                return cell != null && cell.worldBound.width > 0 && cell.worldBound.height > 0 &&
                    (hit == cell || (hit != null && cell.Contains(hit)));
            });
            var row = restoredEntries.GetRootElementForIndex(0).Q("workbench-cell-address");
            using var doubleClick = PointerDownEvent.GetPooled(new Event
            {
                type = EventType.MouseDown,
                mousePosition = row.worldBound.center,
                clickCount = 2,
                button = 0
            });
            doubleClick.target = row;
            row.SendEvent(doubleClick);
            using var release = PointerUpEvent.GetPooled(new Event
            {
                type = EventType.MouseUp,
                mousePosition = row.worldBound.center,
                clickCount = 2,
                button = 0
            });
            release.target = row;
            row.SendEvent(release);
            yield return WaitFor(() => details.style.display.value == DisplayStyle.Flex);
            Assert.That(details.Q("workbench-detail-metadata"), Is.Not.Null);
            root.style.width = previousWidth;
        }

        private static IEnumerator VerifyDrawerModalKeyboard(ResourceWorkbenchWindow window, VisualElement drawer,
            Button close, Button remove, AddressableAssetGroup group)
        {
            var root = window.rootVisualElement;
            var previousHeight = root.style.height;
            root.style.height = 290;
            try
            {
                var details = drawer.Q("workbench-entry-details");
                var body = details.Children().OfType<ScrollView>().Single();
                var actions = drawer.Q("workbench-detail-actions");
                var last = actions.Children().OfType<Button>().Last();
                body.scrollOffset = Vector2.zero;
                yield return WaitFor(() => root.layout.height <= 292 && body.verticalScroller.highValue > 0 &&
                    last.worldBound.yMax > body.contentViewport.worldBound.yMax + 1);
                close.Focus();
                SendWindowKey(window, KeyCode.Tab, '\t', EventModifiers.Shift);
                yield return WaitFor(() => HasFocusWithin(last) && IsWithinScrollViewport(body, last));

                SendWindowKey(window, KeyCode.Tab, '\t');
                Assert.That(HasFocusWithin(close), Is.True);
                SendWindowKey(window, KeyCode.Tab, '\t');
                var first = details.Q<Button>("workbench-detail-group");
                yield return WaitFor(() => HasFocusWithin(first) && IsWithinScrollViewport(body, first));
                SendWindowKey(window, KeyCode.Tab, '\t');
                var locate = details.Q<Button>("workbench-detail-locate");
                yield return WaitFor(() => HasFocusWithin(locate) && IsWithinScrollViewport(body, locate));

                var move = actions.Children().OfType<Button>().Single(button => button.text == "移动到分组");
                move.Focus();
                Submit(move);
                var moveDialog = root.Q("workbench-edit-preview");
                var moveBody = moveDialog.Q<ScrollView>("workbench-edit-scroll");
                var target = moveBody.Q<YLEditorMenu.SelectField<string>>("workbench-edit-target-group");
                var cancel = moveDialog.Q<Button>("workbench-cancel-edit");
                yield return WaitFor(() => HasFocusWithin(moveDialog) && target.layout.height > 0);
                cancel.Focus();
                var targetHeight = target.layout.height;
                moveBody.style.maxHeight = targetHeight + 4;
                var destination = target.Choices.ToList().FindIndex(choice => choice != target.value && choice != group.Name);
                Assert.That(destination, Is.GreaterThan(0));
                target.Index = destination;
                var preview = moveDialog.Q("workbench-edit-changes");
                yield return WaitFor(() => HasFocusWithin(cancel) && moveBody.verticalScroller.highValue > 0 &&
                    preview.resolvedStyle.display == DisplayStyle.Flex && preview.layout.height > 0 &&
                    Mathf.Abs(moveBody.contentViewport.layout.height - targetHeight - 4) <= 1,
                    () => $"焦点 {root.focusController.focusedElement}，预览 {preview.layout}，" +
                        $"目标 {target.layout}，视口 {moveBody.contentViewport.layout}。");
                moveBody.scrollOffset = new Vector2(0, moveBody.verticalScroller.highValue);
                yield return WaitFor(() => !IsWithinScrollViewport(moveBody, target),
                    () => $"滚动 {moveBody.scrollOffset.y}/{moveBody.verticalScroller.highValue}，" +
                        $"目标 {target.worldBound}，视口 {moveBody.contentViewport.worldBound}。");
                var packingTab = moveDialog.Q<Button>("workbench-preview-packing");
                var changesTab = moveDialog.Q<Button>("workbench-preview-entries");
                SendWindowKey(window, KeyCode.Tab, '\t', EventModifiers.Shift);
                yield return WaitFor(() => HasFocusWithin(preview) && moveBody.contentViewport.worldBound.Overlaps(preview.worldBound));
                foreach (var stop in new VisualElement[] { packingTab, changesTab, target })
                {
                    SendWindowKey(window, KeyCode.Tab, '\t', EventModifiers.Shift);
                    yield return WaitFor(() => HasFocusWithin(stop) && IsWithinScrollViewport(moveBody, stop),
                        () => $"逆向 Tab 应聚焦 {stop.name}，当前焦点 {root.focusController.focusedElement}。");
                }
                foreach (var stop in new[] { changesTab, packingTab })
                {
                    SendWindowKey(window, KeyCode.Tab, '\t');
                    yield return WaitFor(() => HasFocusWithin(stop) && IsWithinScrollViewport(moveBody, stop),
                        () => $"正向 Tab 应聚焦 {stop.name}，当前焦点 {root.focusController.focusedElement}。");
                }
                SendWindowKey(window, KeyCode.Tab, '\t');
                yield return WaitFor(() => HasFocusWithin(preview) && moveBody.contentViewport.worldBound.Overlaps(preview.worldBound));
                SendWindowKey(window, KeyCode.Tab, '\t');
                Assert.That(HasFocusWithin(cancel), Is.True);
                SendWindowKey(window, KeyCode.Escape, '\0');
                Assert.That(root.Q("workbench-edit-preview"), Is.Null);
                Assert.That(HasFocusWithin(move), Is.True);

                // 用实际窗口事件验证标题、说明、遮罩和焦点丢失后的弹窗按键。
                foreach (var area in new[] { "标题", "说明", "遮罩" })
                {
                    window.Focus();
                    yield return WaitFor(() => EditorWindow.focusedWindow == window && !EditorApplication.isUpdating);
                    remove.Focus();
                    Submit(remove);
                    var dialog = root.Q("workbench-edit-preview");
                    var apply = dialog.Q<Button>("workbench-apply-edit");
                    var removePreview = dialog.Q("workbench-edit-changes");
                    yield return WaitFor(() => HasFocusWithin(dialog) && apply.enabledInHierarchy &&
                        removePreview.resolvedStyle.display == DisplayStyle.Flex && removePreview.layout.height > 0 &&
                        !dialog.ClassListContains("yl-modal-enter"),
                        () => $"{area}，窗口 {EditorWindow.focusedWindow?.GetType().Name}，焦点 {root.focusController.focusedElement}，" +
                            $"可应用 {apply.enabledInHierarchy}，预览 {removePreview.resolvedStyle.display}/{removePreview.layout.height}。");
                    yield return null;
                    var overlay = dialog.parent;
                    var hitTarget = area switch
                    {
                        "标题" => dialog.Q<Label>(className: "yl-entry-edit-title"),
                        "说明" => dialog.Q<ScrollView>("workbench-edit-scroll").Query<Label>().ToList()
                            .Single(label => label.text.Contains("保留项目中的原始资源")),
                        _ => overlay
                    };
                    var point = hitTarget == overlay
                        ? overlay.worldBound.min + new Vector2(8, overlay.worldBound.height / 2)
                        : hitTarget.worldBound.center;
                    var picked = root.panel.Pick(point);
                    Assert.That(picked, Is.SameAs(hitTarget), $"{area}在 {point} 的拾取结果为 {picked}。");
                    VisualElement downTarget = null;
                    VisualElement upTarget = null;
                    EventCallback<PointerDownEvent> onDown = evt => downTarget = evt.target as VisualElement;
                    EventCallback<PointerUpEvent> onUp = evt => upTarget = evt.target as VisualElement;
                    root.RegisterCallback(onDown, TrickleDown.TrickleDown);
                    root.RegisterCallback(onUp, TrickleDown.TrickleDown);
                    try
                    {
                        window.SendEvent(new Event
                        {
                            type = EventType.MouseDown,
                            mousePosition = point,
                            button = 0,
                            clickCount = 1
                        });
                        window.SendEvent(new Event
                        {
                            type = EventType.MouseUp,
                            mousePosition = point,
                            button = 0,
                            clickCount = 1
                        });
                    }
                    finally
                    {
                        root.UnregisterCallback(onDown, TrickleDown.TrickleDown);
                        root.UnregisterCallback(onUp, TrickleDown.TrickleDown);
                    }
                    yield return null;
                    if (area == "说明")
                    {
                        // 模拟面板重新交还焦点给弹窗根节点，验证按键仍受上一次指针操作保护。
                        dialog.Focus();
                        Assert.That(root.focusController.focusedElement, Is.SameAs(dialog));
                    }
                    var focus = root.focusController.focusedElement;
                    string click = $"{area} {point}，拾取 {picked}，按下 {downTarget}，抬起 {upTarget}，焦点 {focus}。";
                    Assert.That(downTarget, Is.SameAs(hitTarget), click);
                    Assert.That(upTarget, Is.SameAs(hitTarget), click);
                    Assert.That(root.Q("workbench-edit-preview"), Is.SameAs(dialog), click);
                    int entryCount = group.entries.Count;
                    SendWindowKey(window, KeyCode.Return, '\r');
                    window.SendEvent(new Event { type = EventType.KeyUp, keyCode = KeyCode.Return, character = '\r' });
                    Assert.That(group.entries.Count, Is.EqualTo(entryCount), click);
                    Assert.That(root.Q("workbench-edit-preview"), Is.SameAs(dialog), click);
                    Assert.That(apply.enabledInHierarchy, Is.True);
                    if (area == "说明")
                    {
                        apply.Focus();
                        Submit(apply);
                        Assert.That(group.entries.Count, Is.EqualTo(entryCount), click);
                        Assert.That(root.Q("workbench-edit-preview"), Is.SameAs(dialog), click);
                    }
                    if (hitTarget == overlay)
                    {
                        root.focusController.focusedElement?.Blur();
                        Assert.That(HasFocusWithin(overlay), Is.False);
                    }
                    SendWindowKey(window, KeyCode.Escape, '\u001b');
                    Assert.That(root.Q("workbench-edit-preview"), Is.Null);
                    Assert.That(drawer.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                    Assert.That(HasFocusWithin(remove), Is.True);
                }
            }
            finally
            {
                root.style.height = previousHeight;
            }
        }

        private static bool IsWithinScrollViewport(ScrollView scroll, VisualElement element)
        {
            var viewport = scroll.contentViewport.worldBound;
            var bounds = element.worldBound;
            return bounds.height > 0 && bounds.yMin >= viewport.yMin - 1 && bounds.yMax <= viewport.yMax + 1;
        }

        private static void CheckAndDismissValidationBar(VisualElement root, string state, string message, bool hasIssues)
        {
            var bar = root.Q("workbench-problems");
            Assert.That(bar.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(bar.Q<Label>("workbench-result-message").text, Does.Contain(message));
            var icon = bar.Q("workbench-result-icon");
            Assert.That(icon.ClassListContains("yl-icon-circle-check"), Is.EqualTo(state == "yl-status-success"));
            Assert.That(icon.ClassListContains("yl-icon-triangle-alert"), Is.EqualTo(state == "yl-status-warning"));
            Assert.That(icon.ClassListContains("yl-icon-circle-x"), Is.EqualTo(state == "yl-status-error"));
            Assert.That(bar.Q("workbench-issue-list").style.display.value,
                Is.EqualTo(hasIssues ? DisplayStyle.Flex : DisplayStyle.None));
            Submit(bar.Q<Button>("workbench-result-close"));
            Assert.That(bar.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(root.Q("workbench-validation-dot").ClassListContains(state), Is.True);
            var status = root.Q<Button>("workbench-validation-status");
            Assert.That(status, Is.Not.Null, "The dismissed result can be reopened from the toolbar.");
            Submit(status);
            Assert.That(bar.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(bar.Q<Label>("workbench-result-message").text, Does.Contain(message));
            Submit(bar.Q<Button>("workbench-result-close"));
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
            bool isVertical = split.orientation == TwoPaneSplitViewOrientation.Vertical;
            Assert.That(isVertical ? anchor.resolvedStyle.height : anchor.resolvedStyle.width, Is.EqualTo(1).Within(0.5f));
            Assert.That(anchor.resolvedStyle.backgroundColor.a, Is.EqualTo(1f));
            Assert.That(hotZone.resolvedStyle.backgroundColor.a, Is.Zero);
            Assert.That(isVertical ? hotZone.worldBound.height : hotZone.worldBound.width, Is.GreaterThanOrEqualTo(8f));
            foreach (var offset in new[] { -3f, 3f })
            {
                var axis = isVertical ? Vector2.up : Vector2.right;
                var picked = split.panel.Pick(hotZone.worldBound.center + axis * offset);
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
            var axis = split.orientation == TwoPaneSplitViewOrientation.Vertical ? Vector2.up : Vector2.right;
            var finish = start + axis * distance;
            using var down = PointerDownEvent.GetPooled(new Event
            {
                type = EventType.MouseDown,
                mousePosition = start,
                button = 0
            });
            down.target = handle;
            handle.SendEvent(down);
            using var move = PointerMoveEvent.GetPooled(new Event
            {
                type = EventType.MouseDrag,
                mousePosition = finish,
                button = 0
            });
            move.target = handle;
            handle.SendEvent(move);
            Assert.That(handle.ClassListContains("yl-split-dragging"), Is.True);
            using var up = PointerUpEvent.GetPooled(new Event
            {
                type = EventType.MouseUp,
                mousePosition = finish,
                button = 0
            });
            up.target = handle;
            handle.SendEvent(up);
        }

        private static IEnumerator VerifyTheme(VisualElement root, VisualElement header, VisualElement search, bool isDark)
        {
            root.EnableInClassList("yl-dark", isDark);
            root.EnableInClassList("yl-light", !isDark);
            ColorUtility.TryParseHtmlString(isDark ? "#212830" : "#FFFFFF", out var headerColor);
            ColorUtility.TryParseHtmlString(isDark ? "#1C222B" : "#FFFFFF", out var searchColor);
            yield return WaitFor(() => header.resolvedStyle.backgroundColor == headerColor &&
                search.resolvedStyle.backgroundColor == searchColor,
                () => $"Dark theme {isDark}, header {header.resolvedStyle.backgroundColor}, search {search.resolvedStyle.backgroundColor}.");
            var title = header.Q<Label>(className: "unity-multi-column-header__column__title");
            Assert.That(title.worldBound.center.y, Is.EqualTo(header.worldBound.center.y).Within(1),
                "表头文字应与同一行的排序箭头垂直居中。");
            var add = root.Q<Button>("workbench-add-assets");
            var edit = root.Q<Button>("workbench-edit-addresses");
            Assert.That(add.resolvedStyle.backgroundColor.a, Is.EqualTo(1f));
            Assert.That(edit.enabledInHierarchy, Is.False);
            Assert.That(edit.resolvedStyle.borderTopColor.a, Is.Zero, "未选择时工具栏不应显示成排描边。");
            Assert.That(edit.worldBound.height, Is.EqualTo(add.worldBound.height).Within(1f));
            foreach (string name in new[] { "workbench-toggle-group-search", "workbench-group-all", "workbench-show-missing-assets" })
            {
                var icon = root.Q<Button>(name).Q<YLEditorIcon>();
                Assert.That(icon.resolvedStyle.backgroundImage.texture, Is.Not.Null, name);
                var tint = name == "workbench-show-missing-assets"
                    ? (isDark ? "#F2C46D" : "#7D4E00")
                    : (isDark ? "#ADB6C2" : "#59636E");
                Assert.That(ColorUtility.TryParseHtmlString(tint, out var expected), Is.True);
                Assert.That(icon.resolvedStyle.unityBackgroundImageTintColor == expected, Is.True, name);
            }
            foreach (string name in new[] { "workbench-new-group", "workbench-more-actions" })
            {
                var command = root.Q<Button>(name);
                var glyph = command.Q<YLEditorIcon>();
                var text = command.MeasureTextSize(command.text, 0, VisualElement.MeasureMode.Undefined,
                    0, VisualElement.MeasureMode.Undefined);
                Assert.That(command.contentRect.width + 1, Is.GreaterThanOrEqualTo(text.x), name);
                Assert.That(glyph.worldBound.center.y, Is.EqualTo(command.worldBound.center.y).Within(1), name);
                Assert.That(glyph.pickingMode, Is.EqualTo(PickingMode.Ignore));
            }
            yield return VerifySearchControls((ToolbarSearchField)search, isDark);
        }

        internal static IEnumerator VerifySearchControls(ToolbarSearchField search, bool isDark)
        {
            Assert.That(search.ClassListContains("yl-search"), Is.True);
            Assert.That(search.parent.ClassListContains("yl-search-wrapper"), Is.True);
            var hint = search.parent.Q<Label>(className: "yl-search-placeholder");
            var magnifier = search.Q(className: "unity-search-field-base__search-button");
            var clear = search.Q(className: "unity-search-field-base__cancel-button");
            Assert.That(hint, Is.Not.Null);
            Assert.That(hint.pickingMode, Is.EqualTo(PickingMode.Ignore));
            Assert.That(magnifier, Is.Not.Null);
            Assert.That(clear, Is.Not.Null);
            Assert.That(ColorUtility.TryParseHtmlString(isDark ? "#9198A1" : "#677380", out var color), Is.True);
            string previousQuery = search.value;
            try
            {
                if (HasFocusWithin(search))
                {
                    search.focusController.focusedElement.Blur();
                }
                search.value = "";
                yield return WaitFor(() => hint.resolvedStyle.display == DisplayStyle.Flex &&
                    hint.worldBound.width > 0 && hint.resolvedStyle.color == color,
                    () => $"搜索框 {search.name} 的占位提示 {hint.worldBound}，颜色 {hint.resolvedStyle.color}。");
                Assert.That(hint.worldBound.xMin - search.parent.worldBound.xMin, Is.EqualTo(28f).Within(1f));

                search.value = string.IsNullOrEmpty(previousQuery) ? "搜索" : previousQuery;
                yield return WaitFor(() => hint.resolvedStyle.display == DisplayStyle.None && clear.layout.width > 0 &&
                    !clear.ClassListContains("unity-search-field-base__cancel-button--off") &&
                    !clear.resolvedStyle.backgroundImage.Equals(default(Background)) &&
                    magnifier.resolvedStyle.unityBackgroundImageTintColor == color &&
                    clear.resolvedStyle.unityBackgroundImageTintColor == color,
                    () => $"{search.name}, 值“{search.value}”, 清除按钮 {string.Join(" ", clear.GetClasses())}, " +
                        $"贴图 {clear.resolvedStyle.backgroundImage}, 左边距 {clear.resolvedStyle.marginLeft}。");
                foreach (var icon in new[] { magnifier, clear })
                {
                    Assert.That(icon.resolvedStyle.backgroundImage, Is.Not.EqualTo(default(Background)), icon.name);
                    // 放大清除按钮的热区，保持两端控件各占 26 点，输入文字和占位符不移动。
                    float size = icon == clear ? 20f : 14f;
                    Assert.That(icon.layout.width, Is.EqualTo(size).Within(0.5f));
                    Assert.That(icon.layout.height, Is.EqualTo(size).Within(0.5f));
                    float scale = EditorGUIUtility.pixelsPerPoint;
                    float left = Mathf.Round((icon == clear ? 3f : 8f) * scale) / scale;
                    float right = Mathf.Round((icon == clear ? 3f : 4f) * scale) / scale;
                    Assert.That(icon.resolvedStyle.marginLeft, Is.EqualTo(left));
                    Assert.That(icon.resolvedStyle.marginRight, Is.EqualTo(right));
                    Assert.That(icon.worldBound.center.y, Is.EqualTo(search.worldBound.center.y).Within(1f));
                }
            }
            finally
            {
                search.value = previousQuery;
            }
        }

        private static void Navigate(VisualElement root, string page)
        {
#if UNITY_6000_0_OR_NEWER
            root.Q<TabView>("workbench-pages").activeTab = root.Q<Tab>("workbench-tab-" + page);
#else
            Submit(root.Q<Button>("workbench-tab-" + page));
#endif
        }

        private static void AssertAlignedMetrics(List<VisualElement> cards)
        {
            foreach (var className in new[] { "yl-kpi-caption", "yl-kpi-value" })
            {
                var offsets = cards.Select(card => card.Q<Label>(className: className).worldBound.center.y - card.worldBound.yMin).ToArray();
                Assert.That(offsets.Max() - offsets.Min(), Is.LessThanOrEqualTo(1.1f), className);
            }
        }

        private static void VerifyActionWidths(VisualElement card)
        {
            Assert.That(card.layout.width, Is.LessThanOrEqualTo(980));
            var actions = card.Query<Button>().ToList();
            Assert.That(actions, Is.Not.Empty);
            Assert.That(actions.All(button => button.layout.width > 0 && button.layout.width < card.layout.width * 0.65f), Is.True);
        }

        private static void Submit(VisualElement target)
        {
            using var submit = NavigationSubmitEvent.GetPooled();
            submit.target = target;
            target.SendEvent(submit);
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
            {
                yield return null;
            }
            Assert.That(condition(), Is.True,
                () => $"Workbench view did not reach the expected state at line {callerLine}. {describeActual?.Invoke()}");
        }
    }
}
