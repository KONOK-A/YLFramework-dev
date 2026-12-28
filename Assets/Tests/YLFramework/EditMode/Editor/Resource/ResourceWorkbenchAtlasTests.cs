using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.UIElements;
using UnityEditor.U2D;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.U2D;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Resource;
using Object = UnityEngine.Object;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables")]
    public sealed class ResourceWorkbenchAtlasTests
    {
        private string _root;
        private string _sourcePath;
        private string _output;
        private AddressableAssetSettings _settings;
        private AddressableAssetGroup _group;
        private Texture2D _texture;

        [SetUp]
        public void SetUp()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var name = "YLWorkbenchAtlas-" + Guid.NewGuid().ToString("N");
            Assert.That(AssetDatabase.CreateFolder("Assets", name), Is.Not.Empty);
            _root = "Assets/" + name;
            _settings = AddressableAssetSettings.Create(_root + "/Config", "Settings", true, true);
            _group = _settings.DefaultGroup;
            _sourcePath = _root + "/AtlasSource.png";
            _output = _root + "/Created.spriteatlasv2";
            var texture = new Texture2D(4, 4);
            try
            {
                texture.SetPixels(Enumerable.Repeat(Color.cyan, 16).ToArray());
                texture.Apply();
                File.WriteAllBytes(_sourcePath, texture.EncodeToPNG());
            }
            finally
            {
                Object.DestroyImmediate(texture);
            }
            AssetDatabase.ImportAsset(_sourcePath, ImportAssetOptions.ForceSynchronousImport);
            var importer = (TextureImporter)AssetImporter.GetAtPath(_sourcePath);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.SaveAndReimport();
            _texture = AssetDatabase.LoadAssetAtPath<Texture2D>(_sourcePath);
            Assert.That(_texture, Is.Not.Null);
        }

        [TearDown]
        public void TearDown()
        {
            if (_settings)
            {
                Undo.ClearUndo(_settings);
                foreach (var group in _settings.groups.Where(group => group))
                {
                    Undo.ClearUndo(group);
                }
            }
            if (AssetDatabase.IsValidFolder(_root))
            {
                Assert.That(AssetDatabase.DeleteAsset(_root), Is.True);
            }
        }

        [UnityTest]
        public IEnumerator AtlasWizardPreviewsWithoutWritesAndLocatesCreatedEntryUnderAnActiveFilter()
        {
            var originalSelection = Selection.objects;
            ResourceWorkbenchWindow workbench = null;
            EditorWindow inspector = null;
            try
            {
                var source = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(_sourcePath), _group, postEvent: false);
                source.SetAddress("atlas/source-fixture", postEvent: false);
                ResourceWorkbenchWindow.OpenForSelection(_group);
                workbench = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var root = workbench.rootVisualElement;
                root.style.width = 1400;
                root.style.height = 700;
                yield return WaitFor(() => root.Q<Button>("workbench-create-atlas")?.resolvedStyle.display == DisplayStyle.Flex);
                var table = root.Q<MultiColumnListView>("workbench-entries");
                Assert.That(table.itemsSource.Count, Is.EqualTo(1));
                var search = root.Q<ToolbarSearchField>("workbench-search");
                search.value = "a filter that hides the atlas";
                yield return WaitFor(() => table.itemsSource.Count == 0);
                Selection.objects = new Object[] { _texture, _settings };
                Button launch = root.Q<Button>("workbench-create-atlas");

                Submit(launch);
                var dialog = root.Q("workbench-atlas-create-dialog");
                Assert.That(dialog, Is.Not.Null);
                Assert.That(dialog.Q<ObjectField>("workbench-atlas-source-0").value, Is.SameAs(_texture));
                Assert.That(dialog.Q<ObjectField>("workbench-atlas-source-1"), Is.Null);
                var outputPath = dialog.Q<TextField>("workbench-atlas-path");
                Assert.That(outputPath.value, Is.EqualTo(_root + "/" + ResourceAtlasGenerator.DefaultFileName));
                Assert.That(dialog.Q("workbench-atlas-recheck"), Is.Null);
                Assert.That(dialog.Q<TextField>("workbench-atlas-address").value, Is.EqualTo("NewSpriteAtlas"));
                Assert.That(dialog.Q<Button>("workbench-atlas-submit").enabledSelf, Is.True);
                yield return VerifyWizardLayout(dialog);
                Submit(dialog.Q<Button>("workbench-atlas-import-selection"));
                Assert.That(dialog.Q<ObjectField>("workbench-atlas-source-1"), Is.Null);
                Assert.That(dialog.Q<Label>("workbench-atlas-source-notice").text, Does.Contain("跳过 1 项"));
                outputPath.value = _output;
                Assert.That(dialog.Q<TextField>("workbench-atlas-address").value, Is.EqualTo("Created"));
                Submit(dialog.Q<Button>("workbench-atlas-add-source"));
                var secondSource = dialog.Q<ObjectField>("workbench-atlas-source-1");
                Assert.That(secondSource, Is.Not.Null);
                secondSource.value = AssetDatabase.LoadAllAssetsAtPath(_sourcePath).OfType<Sprite>().Single();
                Assert.That(secondSource.value, Is.TypeOf<Sprite>());
                Submit(dialog.Q<Button>("workbench-atlas-remove-source-1"));
                Assert.That(dialog.Q<ObjectField>("workbench-atlas-source-1"), Is.Null);
                var remaining = dialog.Q<ObjectField>("workbench-atlas-source-0");
                yield return WaitFor(() => remaining.focusController?.focusedElement is VisualElement focused &&
                    (focused == remaining || remaining.Contains(focused)));
                Assert.That(outputPath.value, Is.EqualTo(_output));

                const string AtlasAddress = "atlas/workbench/created";
                dialog.Q<TextField>("workbench-atlas-address").value = AtlasAddress;
                var schema = _group.GetSchema<BundledAssetGroupSchema>();
                schema.IncludeAddressInCatalog = false;
                var groupPath = AssetDatabase.GetAssetPath(_group);
                var groupBytes = File.ReadAllBytes(groupPath);
                var groupDirty = EditorUtility.IsDirty(_group);
                var initialFiles = Directory.GetFiles(_root, "*", SearchOption.AllDirectories);
                var sourceMetadata = File.ReadAllBytes(_sourcePath + ".meta");
                outputPath.value = _sourcePath;
                yield return WaitFor(() => dialog.Q<Label>("workbench-atlas-feedback").ClassListContains("yl-error"));
                Assert.That(dialog.Q<Button>("workbench-atlas-submit").enabledSelf, Is.False);
                outputPath.value = _output;
                Assert.That(dialog.Q<TextField>("workbench-atlas-address").value, Is.EqualTo(AtlasAddress));
                yield return WaitFor(() => dialog.Q<Button>("workbench-atlas-submit").enabledSelf);
                Assert.That(dialog.Q<Label>("workbench-atlas-publication-warning").text, Does.Contain("关闭地址键"));
                Assert.That(dialog.Q<Button>("workbench-atlas-submit").enabledSelf, Is.True);
                Assert.That(File.ReadAllBytes(_sourcePath + ".meta"), Is.EqualTo(sourceMetadata));
                Assert.That(File.Exists(_output) || File.Exists(_output + ".meta"), Is.False);
                Assert.That(Directory.GetFiles(_root, "*", SearchOption.AllDirectories), Is.EquivalentTo(initialFiles));
                Assert.That(File.ReadAllBytes(groupPath), Is.EqualTo(groupBytes));
                Assert.That(EditorUtility.IsDirty(_group), Is.EqualTo(groupDirty));

                Submit(dialog.Q<Button>("workbench-atlas-cancel"));
                Assert.That(root.Q("workbench-atlas-create-dialog"), Is.Null);
                Assert.That(Directory.GetFiles(_root, "*", SearchOption.AllDirectories), Is.EquivalentTo(initialFiles));

                schema.IncludeInBuild = false;
                Submit(launch);
                dialog = root.Q("workbench-atlas-create-dialog");
                Assert.That(dialog.Q<Label>("workbench-atlas-publication-warning").text, Does.Contain("排除出构建"));
                schema.IncludeInBuild = true;
                schema.IncludeAddressInCatalog = true;
                dialog.Q<TextField>("workbench-atlas-address").value = AtlasAddress;
                dialog.Q<TextField>("workbench-atlas-path").value = _output;
                yield return WaitFor(() => dialog.Q<Button>("workbench-atlas-submit").enabledSelf);
                Submit(dialog.Q<Button>("workbench-atlas-submit"));
                Assert.That(root.Q("workbench-atlas-create-dialog"), Is.Null);
                var guid = AssetDatabase.AssetPathToGUID(_output);
                Assert.That(guid, Has.Length.EqualTo(32));
                Assert.That(_group.GetAssetEntry(guid).address, Is.EqualTo(AtlasAddress));
                yield return WaitFor(() => root.Q<MultiColumnListView>("workbench-entries")?.selectedItem is
                    ResourceWorkbenchQuery.Row row && row.AssetGuid == guid);
                Assert.That(search.value, Is.Empty);
                var atlas = AssetDatabase.LoadAssetAtPath<SpriteAtlas>(_output);
                Assert.That(atlas, Is.Not.Null);
                Assert.That(atlas.IsIncludeInBuild(), Is.False);

                var propertyEditorType = typeof(EditorWindow).Assembly.GetType("UnityEditor.PropertyEditor");
                Assert.That(propertyEditorType, Is.Not.Null);
                var existingInspectors = Resources.FindObjectsOfTypeAll(propertyEditorType);
                var atlasBytes = File.ReadAllBytes(_output);
                var atlasMetadata = File.ReadAllBytes(_output + ".meta");
                Submit(root.Q<Button>("workbench-edit-atlas-sources"));
                inspector = Resources.FindObjectsOfTypeAll(propertyEditorType).Except(existingInspectors)
                    .OfType<EditorWindow>().Single();
                var tracker = propertyEditorType.GetProperty("tracker").GetValue(inspector) as ActiveEditorTracker;
                var atlasImporter = AssetImporter.GetAtPath(_output);
                yield return WaitFor(() => tracker.activeEditors.Any(editor => editor && editor.target == atlasImporter));
                Assert.That(File.ReadAllBytes(_output), Is.EqualTo(atlasBytes));
                Assert.That(File.ReadAllBytes(_output + ".meta"), Is.EqualTo(atlasMetadata));
            }
            finally
            {
                if (inspector)
                {
                    inspector.Close();
                }
                if (workbench)
                {
                    workbench.Close();
                }
                Selection.objects = originalSelection;
            }
        }

        [UnityTest]
        public IEnumerator AtlasWizardRegistersInTheFilteredGroupEvenWhenItsNameMatchesADisambiguatedLabel()
        {
            yield return WaitForEditor();
            var selection = Selection.objects;
            ResourceWorkbenchWindow window = null;
            try
            {
                var placeholder = CreateGroup("选择目标分组");
                var target = CreateGroup($"选择目标分组 [{placeholder.Guid}]");
                _settings.CreateGroup("Locked", false, true, false, null, typeof(BundledAssetGroupSchema));
                int count = _settings.groups.Count(group => ResourceEntryEdits.IsAtlasTarget(_settings, group));
                for (int i = count; i < 9; i++)
                {
                    CreateGroup($"Atlas_{i}");
                }

                ResourceWorkbenchWindow.OpenForSelection(_group);
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var root = window.rootVisualElement;
                root.style.width = 1400;
                root.style.height = 700;
                yield return WaitFor(() => root.Q<Button>("workbench-create-atlas")?.resolvedStyle.display == DisplayStyle.Flex);
                Selection.objects = new Object[] { _texture };
                Submit(root.Q<Button>("workbench-create-atlas"));
                var dialog = root.Q("workbench-atlas-create-dialog");
                var field = dialog.Q<YLEditorMenu.SelectField<string>>("workbench-atlas-group");
                Assert.That(field.Choices, Has.Count.EqualTo(10));
                Assert.That(field.Choices, Does.Not.Contain("Locked"));
                Assert.That(field.Choices.Distinct().Count(), Is.EqualTo(field.Choices.Count));
                dialog.Q<TextField>("workbench-atlas-path").value = _output;
                yield return ChooseGroupFromMenu(field, target.Name);
                Assert.That(File.Exists(_output), Is.False);

                var submit = dialog.Q<Button>("workbench-atlas-submit");
                yield return WaitFor(() => submit.enabledInHierarchy);
                Submit(submit);
                var guid = AssetDatabase.AssetPathToGUID(_output);
                Assert.That(guid, Has.Length.EqualTo(32));
                Assert.That(target.GetAssetEntry(guid), Is.Not.Null);
                Assert.That(placeholder.GetAssetEntry(guid), Is.Null);
                Assert.That(_group.GetAssetEntry(guid), Is.Null);
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = selection;
            }

            AddressableAssetGroup CreateGroup(string name) =>
                _settings.CreateGroup(name, false, false, false, null, typeof(BundledAssetGroupSchema));
        }

        internal static IEnumerator ChooseGroupFromMenu(YLEditorMenu.SelectField<string> field, string name)
        {
            yield return WaitFor(() => field.worldBound.height > 0);
            field.Focus();
            Submit(field);
            var menu = field.panel.visualTree.Q("workbench-menu");
            var search = menu.Q<ToolbarSearchField>("workbench-menu-group-search");
            Assert.That(search, Is.Not.Null);
            yield return WaitFor(() => ResourceWorkbenchFocus.IsInside(search, field.focusController.focusedElement as VisualElement));
            var initial = field.value;
            search.value = "missing-" + Guid.NewGuid().ToString("N");
            var enter = new Event { type = EventType.KeyDown, keyCode = KeyCode.Return, character = '\n' };
            using (var key = KeyDownEvent.GetPooled(enter))
            {
                key.target = search;
                search.SendEvent(key);
            }
            yield return null;
            Assert.That(menu.panel, Is.Not.Null);
            Assert.That(field.value, Is.EqualTo(initial));

            search.value = name;
            var row = menu.Query(className: "yl-workbench-menu-row").ToList().Single(item =>
                item.Q<Label>(className: "yl-workbench-menu-caption").text == name);
            yield return WaitFor(() => row.worldBound.height > 0 &&
                ResourceWorkbenchFocus.IsInside(row, row.panel?.Pick(row.worldBound.center)));
            ResourceWorkbenchViewTests.SendPointerClick(row, 0);
            yield return WaitFor(() => menu.panel == null && field.value == name);
        }

        [UnityTest]
        public IEnumerator AtlasWizardRechecksAnExternallyOccupiedPathOnFocusWithoutLosingInput()
        {
            yield return WaitForEditor();
            var selection = Selection.objects;
            ResourceWorkbenchWindow window = null;
            try
            {
                ResourceWorkbenchWindow.OpenForSelection(_group);
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var root = window.rootVisualElement;
                root.style.width = 1400;
                root.style.height = 700;
                yield return WaitFor(() => root.Q<Button>("workbench-create-atlas")?.resolvedStyle.display == DisplayStyle.Flex);
                var authoring = (ResourceWorkbenchAuthoringView)typeof(ResourceWorkbenchWindow)
                    .GetField("_authoring", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(window);
                Selection.objects = new Object[] { _texture };
                Submit(root.Q<Button>("workbench-create-atlas"));
                var dialog = root.Q("workbench-atlas-create-dialog");
                var submit = dialog.Q<Button>("workbench-atlas-submit");
                var feedback = dialog.Q<Label>("workbench-atlas-feedback");
                const string AtlasAddress = "atlas/keep-draft";
                dialog.Q<TextField>("workbench-atlas-path").value = _output;
                dialog.Q<TextField>("workbench-atlas-address").value = AtlasAddress;
                yield return WaitFor(() => submit.enabledSelf);
                Assert.That(dialog.Q("workbench-atlas-requirement").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));

                authoring.SetDetailsWindowFocus(false);
                Assert.That(File.Exists(_output) || File.Exists(_output + ".meta"), Is.False);
                var external = new SpriteAtlasAsset();
                try
                {
                    SpriteAtlasAsset.Save(external, _output);
                }
                finally
                {
                    Object.DestroyImmediate(external);
                }
                AssetDatabase.ImportAsset(_output, ImportAssetOptions.ForceSynchronousImport);
                var atlasBytes = File.ReadAllBytes(_output);
                var metadata = File.ReadAllBytes(_output + ".meta");
                authoring.SetDetailsWindowFocus(true);
                Assert.That(submit.enabledSelf, Is.False, "回到工作台时必须立即禁用创建按钮。");
                yield return WaitFor(() => feedback.ClassListContains("yl-error"));
                Assert.That(feedback.text, Does.Contain(_output));
                Assert.That(submit.enabledSelf, Is.False);
                var problem = dialog.Q<Button>("workbench-atlas-problem");
                Assert.That(problem, Is.Not.Null);
                Assert.That(dialog.Q<ScrollView>(className: "yl-entry-edit-scroll").Contains(problem), Is.False);
                Submit(problem);
                yield return WaitFor(() => feedback.focusController.focusedElement == feedback);
                Assert.That(root.Q("workbench-atlas-create-dialog"), Is.SameAs(dialog));
                Assert.That(dialog.Q<TextField>("workbench-atlas-path").value, Is.EqualTo(_output));
                Assert.That(dialog.Q<TextField>("workbench-atlas-address").value, Is.EqualTo(AtlasAddress));
                Assert.That(dialog.Q<ObjectField>("workbench-atlas-source-0").value, Is.SameAs(_texture));
                var group = dialog.Q<YLEditorMenu.SelectField<string>>("workbench-atlas-group");
                Assert.That(group.value, Is.EqualTo(_group.Name));
                Submit(dialog.Q<Button>("workbench-atlas-cancel"));
                Assert.That(File.ReadAllBytes(_output), Is.EqualTo(atlasBytes));
                Assert.That(File.ReadAllBytes(_output + ".meta"), Is.EqualTo(metadata));
                Assert.That(_settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(_output)), Is.Null);
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = selection;
            }
        }

        [Test]
        public void SuggestedPathSkipsExistingAssetAndOrphanMetaInTheCommonSourceFolder()
        {
            Assert.That(AssetDatabase.CreateFolder(_root, "Nested"), Is.Not.Empty);
            var folder = AssetDatabase.LoadAssetAtPath<DefaultAsset>(_root + "/Nested");
            var occupied = _root + "/" + ResourceAtlasGenerator.DefaultFileName;
            var orphan = _root + "/NewSpriteAtlas 1.spriteatlasv2.meta";
            File.WriteAllText(occupied, "existing asset");
            File.WriteAllText(orphan, "existing metadata");
            try
            {
                var before = Directory.GetFiles(_root, "*", SearchOption.AllDirectories);
                var suggested = ResourceAtlasGenerator.SuggestNewPath(new Object[] { folder, _texture });
                Assert.That(suggested, Is.EqualTo(_root + "/NewSpriteAtlas 2.spriteatlasv2"));
                Assert.That(Directory.GetFiles(_root, "*", SearchOption.AllDirectories), Is.EquivalentTo(before));
                Assert.That(File.ReadAllText(occupied), Is.EqualTo("existing asset"));
                Assert.That(File.ReadAllText(orphan), Is.EqualTo("existing metadata"));
            }
            finally
            {
                File.Delete(occupied);
                File.Delete(orphan);
            }
        }

        [UnityTest]
        public IEnumerator PreviewChecksExactCatalogKeysAndImplicitFolderRegistration()
        {
            yield return WaitForEditor();
            var folder = _root + "/Grouped";
            Assert.That(AssetDatabase.CreateFolder(_root, "Grouped"), Is.Not.Empty);
            var label = "atlas/published-label";
            _settings.AddLabel(label, false);
            var folderEntry = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(folder), _group, postEvent: false);
            folderEntry.SetAddress("atlas/folder", postEvent: false);
            Assert.That(folderEntry.SetLabel(label, true, postEvent: false), Is.True);
            var child = folder + "/Child.txt";
            File.WriteAllText(child, "Packable fixture");
            AssetDatabase.ImportAsset(child, ImportAssetOptions.ForceSynchronousImport);
            var assetsBefore = Directory.GetFiles(_root, "*", SearchOption.AllDirectories);

            var error = Assert.Throws<InvalidOperationException>(() => Preview(_output, label));
            Assert.That(error.Message, Does.Contain(label));
            error = Assert.Throws<InvalidOperationException>(() => Preview(_output, "atlas/folder/Child.txt"));
            Assert.That(error.Message, Does.Contain("atlas/folder/Child.txt"));
            error = Assert.Throws<InvalidOperationException>(() => Preview(folder + "/New.spriteatlasv2", "atlas/new"));
            Assert.That(error.Message, Does.Contain(folder));
            Assert.Throws<ArgumentException>(() => Preview(_output, "atlas/[malformed]"));

            const string UnusedLabel = "atlas/registered-but-unused";
            _settings.AddLabel(UnusedLabel, false);
            Assert.That(ResourceAtlasGenerator.ValidateCreate(_output, new Object[] { _texture, _texture }, _group, UnusedLabel),
                Is.EqualTo(new[] { _texture }));
            Assert.That(Directory.GetFiles(_root, "*", SearchOption.AllDirectories), Is.EquivalentTo(assetsBefore));
        }

        [UnityTest]
        public IEnumerator FailedRegistrationAndUndoPreserveAssetsWithTheOfficialGroupsWindowOpen()
        {
            yield return WaitForEditor();
            var registrationKey = AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName;
            EditorBuildSettings.TryGetConfigObject(registrationKey, out Object previousRegistration);
            var cache = typeof(AddressableAssetSettingsDefaultObject).GetField("s_DefaultSettingsObject", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(cache, Is.Not.Null);
            var previousSettings = cache.GetValue(null);
            EditorWindow groupsWindow = null;
            var sentinelPath = _root + "/Unrelated.anim";
            var sentinel = new AnimationClip { frameRate = 30 };
            var failure = new InvalidOperationException("Fixture rejected the atlas registration.");
            try
            {
                var registration = ScriptableObject.CreateInstance<AddressableAssetSettingsDefaultObject>();
                AssetDatabase.CreateAsset(registration, _root + "/Config/WorkbenchRegistration.asset");
                using (var serialized = new SerializedObject(registration))
                {
                    serialized.FindProperty("m_AddressableAssetSettingsGuid").stringValue =
                        AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(_settings));
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }
                AssetDatabase.SaveAssetIfDirty(registration);
                EditorBuildSettings.AddConfigObject(registrationKey, registration, true);
                cache.SetValue(null, null);
                Assert.That(AddressableAssetSettingsDefaultObject.GetSettings(false), Is.SameAs(_settings));
                var groupsType = typeof(AddressableAssetSettings).Assembly.GetType("UnityEditor.AddressableAssets.GUI.AddressableAssetsWindow");
                Assert.That(groupsType, Is.Not.Null);
                Assert.That(Resources.FindObjectsOfTypeAll(groupsType), Is.Empty);
                Assert.That(EditorApplication.ExecuteMenuItem("Window/Asset Management/Addressables/Groups"), Is.True);
                groupsWindow = (EditorWindow)Resources.FindObjectsOfTypeAll(groupsType).Single();
                yield return WaitFor(() => GroupsTreeIsReady(groupsWindow));
                AssetDatabase.CreateAsset(sentinel, sentinelPath);
                AssetDatabase.SaveAssetIfDirty(sentinel);
                var sentinelBytes = File.ReadAllBytes(sentinelPath);
                sentinel.frameRate = 41;
                EditorUtility.SetDirty(sentinel);
                var sourceBytes = File.ReadAllBytes(_sourcePath);
                var sourceGuid = AssetDatabase.AssetPathToGUID(_sourcePath);
                var initialFiles = Directory.GetFiles(_root, "*", SearchOption.AllDirectories);
                var groupsBefore = _group.entries.Count;
                var wasDirty = EditorUtility.IsDirty(_group);
                const string AtlasAddress = "atlas/undo";

                AddressableAssetSettings.OnModificationGlobal += RejectAtlasRegistration;
                try
                {
                    Assert.That(Assert.Throws<InvalidOperationException>(() => Create(AtlasAddress)), Is.SameAs(failure));
                }
                finally
                {
                    AddressableAssetSettings.OnModificationGlobal -= RejectAtlasRegistration;
                }
                Assert.That(Directory.GetFiles(_root, "*", SearchOption.AllDirectories), Is.EquivalentTo(initialFiles));
                Assert.That(File.Exists(_output) || File.Exists(_output + ".meta"), Is.False);
                Assert.That(_group.entries.Count, Is.EqualTo(groupsBefore));
                Assert.That(EditorUtility.IsDirty(_group), Is.EqualTo(wasDirty));
                Assert.That(File.ReadAllBytes(sentinelPath), Is.EqualTo(sentinelBytes));
                Assert.That(EditorUtility.IsDirty(sentinel), Is.True);

                var atlas = Create(AtlasAddress);
                var guid = AssetDatabase.AssetPathToGUID(_output);
                var atlasBytes = File.ReadAllBytes(_output);
                var metadata = File.ReadAllBytes(_output + ".meta");
                Assert.That(_group.GetAssetEntry(guid).address, Is.EqualTo(AtlasAddress));
                Undo.PerformUndo();
                Assert.That(_settings.FindAssetEntry(guid), Is.Null);
                Assert.That(AssetDatabase.LoadAssetAtPath<SpriteAtlas>(_output), Is.SameAs(atlas));
                Undo.PerformRedo();
                Assert.That(_settings.FindAssetEntry(guid).address, Is.EqualTo(AtlasAddress));
                Assert.That(AssetDatabase.AssetPathToGUID(_output), Is.EqualTo(guid));
                Assert.That(File.ReadAllBytes(_output), Is.EqualTo(atlasBytes));
                Assert.That(File.ReadAllBytes(_output + ".meta"), Is.EqualTo(metadata));
                Assert.That(File.ReadAllBytes(_sourcePath), Is.EqualTo(sourceBytes));
                Assert.That(AssetDatabase.AssetPathToGUID(_sourcePath), Is.EqualTo(sourceGuid));
                Assert.That(EditorUtility.IsDirty(sentinel), Is.True);
                Assert.That(File.ReadAllBytes(sentinelPath), Is.EqualTo(sentinelBytes));
            }
            finally
            {
                if (groupsWindow)
                {
                    groupsWindow.Close();
                }
                if (sentinel)
                {
                    EditorUtility.ClearDirty(sentinel);
                }
                if (previousRegistration)
                {
                    EditorBuildSettings.AddConfigObject(registrationKey, previousRegistration, true);
                }
                else
                {
                    EditorBuildSettings.RemoveConfigObject(registrationKey);
                }
                cache.SetValue(null, previousSettings);
            }

            void RejectAtlasRegistration(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object data)
            {
                if (settings == _settings && change == AddressableAssetSettings.ModificationEvent.BatchModification &&
                    data is string[] guids && guids.Any(guid => AssetDatabase.GUIDToAssetPath(guid) == _output))
                {
                    throw failure;
                }
            }
        }

        private bool GroupsTreeIsReady(EditorWindow window)
        {
            const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var editor = window.GetType().GetField("m_GroupEditor", InstanceMembers)?.GetValue(window);
            if (editor == null || _settings.OnModification?.GetInvocationList()
                .Any(callback => ReferenceEquals(callback.Target, editor)) != true)
            {
                window.Repaint();
                return false;
            }
            var state = editor.GetType().GetField("m_TreeState", InstanceMembers)?.GetValue(editor) as
                UnityEditor.AddressableAssets.GUI.AddressableAssetEntryTreeViewState;
            bool isReady = state?.sortOrderList != null &&
                new System.Collections.Generic.HashSet<string>(state.sortOrderList, StringComparer.Ordinal)
                    .SetEquals(_settings.groups.Where(group => group).Select(group => group.Guid));
            if (!isReady)
            {
                window.Repaint();
            }
            return isReady;
        }

        private Object[] Preview(string path, string address) =>
            ResourceAtlasGenerator.ValidateCreate(path, new Object[] { _texture }, _group, address);

        private SpriteAtlas Create(string address) =>
            ResourceAtlasGenerator.Create(_output, new Object[] { _texture }, _group, address);

        private static IEnumerator WaitForEditor() =>
            WaitFor(() => !EditorApplication.isCompiling && !EditorApplication.isUpdating && !BuildPipeline.isBuildingPlayer);

        [UnityTest]
        public IEnumerator EmptyWizardUsesConfirmedDefaultAndRechecksDroppedSpritesWithoutWriting()
        {
            var selection = Selection.objects;
            var window = ScriptableObject.CreateInstance<ResourceWorkbenchWindow>();
            try
            {
                Selection.objects = Array.Empty<Object>();
                window.Show();
                var dialog = ResourceAtlasCreateView.Create(_settings, null, (_, _) => Assert.Fail(), () => { });
                window.rootVisualElement.Add(dialog);
                var group = dialog.Q<YLEditorMenu.SelectField<string>>("workbench-atlas-group");
                Assert.That(group.value, Is.EqualTo(_group.Name));
                Assert.That(dialog.Q<ObjectField>(), Is.Null);
                var submit = dialog.Q<Button>("workbench-atlas-submit");
                Assert.That(submit.enabledSelf, Is.False);
                var feedback = dialog.Q("workbench-atlas-feedback");
                Assert.That(feedback.ClassListContains("yl-error"), Is.False);
                Assert.That(feedback.style.display.value, Is.EqualTo(DisplayStyle.None));
                var drop = dialog.Q("workbench-atlas-drop");
                DragAndDrop.PrepareStartDrag();
                DragAndDrop.objectReferences = new Object[] { _settings };
                SendDrop(DragUpdatedEvent.GetPooled());
                Assert.That(drop.ClassListContains("yl-entry-drop-target"), Is.False);
                var sprite = AssetDatabase.LoadAllAssetsAtPath(_sourcePath).OfType<Sprite>().Single();
                DragAndDrop.objectReferences = new Object[] { sprite };
                SendDrop(DragUpdatedEvent.GetPooled());
                Assert.That(drop.ClassListContains("yl-entry-drop-target"), Is.True);
                SendDrop(DragPerformEvent.GetPooled());
                Assert.That(drop.ClassListContains("yl-entry-drop-target"), Is.False);
                Assert.That(dialog.Q<ObjectField>("workbench-atlas-source-0").value, Is.SameAs(sprite));
                var path = dialog.Q<TextField>("workbench-atlas-path");
                Assert.That(path.value, Is.EqualTo(_root + "/" + ResourceAtlasGenerator.DefaultFileName));
                Assert.That(submit.enabledSelf, Is.True);
                group.Index = 0;
                Assert.That(submit.enabledSelf, Is.False);
                group.value = _group.Name;
                Assert.That(submit.enabledSelf, Is.True);
                Assert.That(File.Exists(path.value), Is.False);
                yield return null;

                void SendDrop(EventBase evt)
                {
                    using (evt)
                    {
                        evt.target = drop;
                        drop.SendEvent(evt);
                    }
                }
            }
            finally
            {
                DragAndDrop.PrepareStartDrag();
                window.Close();
                Selection.objects = selection;
            }
        }

        private static IEnumerator VerifyWizardLayout(VisualElement dialog)
        {
            var path = dialog.Q<TextField>("workbench-atlas-path");
            var group = dialog.Q<YLEditorMenu.SelectField<string>>("workbench-atlas-group");
            var address = dialog.Q<TextField>("workbench-atlas-address");
            var pathBox = path.Q(className: "unity-base-field__input");
            var groupBox = group.Q(className: "yl-select-box");
            var addressBox = address.Q(className: "unity-base-field__input");
            var browse = dialog.Q("workbench-atlas-browse");
            var drop = dialog.Q("workbench-atlas-drop");
            var add = dialog.Q("workbench-atlas-add-source");
            var title = add.parent.Q<Label>(className: "yl-card-title");
            Assert.That(address.tooltip, Does.Contain("文件名").And.Contain("手动"));
            Assert.That(dialog.Q(className: "yl-form-hint"), Is.Null);
            var impact = dialog.Q<Label>("workbench-atlas-impact");
            Assert.That(impact, Is.Not.Null);
            Assert.That(impact.text, Does.Contain("撤销").And.Contain("保留"));
            var scroll = dialog.Q<ScrollView>(className: "yl-entry-edit-scroll");
            Assert.That(scroll.Contains(impact), Is.False);
            var originalWidth = dialog.style.width;
            foreach (int width in new[] { 680, 380 })
            {
                dialog.style.width = width;
                yield return WaitFor(() => Mathf.Abs(dialog.layout.width - width) <= 1 && pathBox.layout.height > 0);
                // 比较面板坐标，允许不同 DPI 下相邻边缘的像素取整。
                float left = pathBox.worldBound.xMin;
                float right = drop.worldBound.xMax;
                Assert.That(groupBox.worldBound.xMin, Is.EqualTo(left).Within(1), "目标分组");
                Assert.That(addressBox.worldBound.xMin, Is.EqualTo(left).Within(1), "登记地址");
                Assert.That(impact.worldBound.yMin, Is.GreaterThanOrEqualTo(scroll.worldBound.yMax - 1), "撤销提示");
                Assert.That(impact.worldBound.yMax, Is.LessThanOrEqualTo(dialog.Q("workbench-atlas-submit").worldBound.yMin + 1));
                Assert.That(impact.isElided, Is.False);
                Assert.That(title.worldBound.center.y, Is.EqualTo(add.worldBound.center.y).Within(1), "来源标题");
                Assert.That(browse.worldBound.center.y, Is.EqualTo(pathBox.worldBound.center.y).Within(1), "浏览按钮");
                foreach (var control in new[] { add, browse, groupBox, addressBox,
                    dialog.Q("workbench-atlas-remove-source-0"), dialog.Q("workbench-atlas-submit") })
                {
                    Assert.That(control.worldBound.xMax, Is.EqualTo(right).Within(1), control.name);
                    Assert.That(control.worldBound.height, Is.EqualTo(pathBox.worldBound.height).Within(1), control.name);
                }
                float gap = groupBox.worldBound.yMin - pathBox.worldBound.yMax;
                Assert.That(gap, Is.GreaterThan(0));
                Assert.That(addressBox.worldBound.yMin - groupBox.worldBound.yMax, Is.EqualTo(gap).Within(1));
            }
            dialog.style.width = originalWidth;
        }

        private static IEnumerator WaitFor(Func<bool> condition)
        {
            var deadline = EditorApplication.timeSinceStartup + 30;
            while (!condition())
            {
                Assert.That(EditorApplication.timeSinceStartup, Is.LessThan(deadline));
                yield return null;
            }
        }

        private static void Submit(VisualElement target)
        {
            Assert.That(target, Is.Not.Null);
            Assert.That(target.enabledInHierarchy, Is.True, target.name);
            using var evt = NavigationSubmitEvent.GetPooled();
            evt.target = target;
            target.SendEvent(evt);
        }
    }
}
