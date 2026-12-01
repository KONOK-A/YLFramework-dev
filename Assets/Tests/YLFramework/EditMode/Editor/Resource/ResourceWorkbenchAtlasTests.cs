using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.UIElements;
using UnityEditor.U2D;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.U2D;
using UnityEngine.UIElements;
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
                Submit(dialog.Q<Button>("workbench-atlas-import-selection"));
                Assert.That(dialog.Q<ObjectField>("workbench-atlas-source-0").value, Is.SameAs(_texture));
                Assert.That(dialog.Q<Label>("workbench-atlas-feedback").text, Does.Contain("跳过 1 项"));
                Submit(dialog.Q<Button>("workbench-atlas-add-source"));
                var secondSource = dialog.Q<ObjectField>("workbench-atlas-source-1");
                Assert.That(secondSource, Is.Not.Null);
                secondSource.value = AssetDatabase.LoadAllAssetsAtPath(_sourcePath).OfType<Sprite>().Single();
                Assert.That(secondSource.value, Is.TypeOf<Sprite>());
                Submit(dialog.Q<Button>("workbench-atlas-remove-source-1"));
                Assert.That(dialog.Q<ObjectField>("workbench-atlas-source-1"), Is.Null);

                const string AtlasAddress = "atlas/workbench/created";
                dialog.Q<TextField>("workbench-atlas-address").value = AtlasAddress;
                dialog.Q<TextField>("workbench-atlas-path").value = _output;
                var groupPath = AssetDatabase.GetAssetPath(_group);
                var groupBytes = File.ReadAllBytes(groupPath);
                var groupDirty = EditorUtility.IsDirty(_group);
                var initialFiles = Directory.GetFiles(_root, "*", SearchOption.AllDirectories);
                Submit(dialog.Q<Button>("workbench-atlas-recheck"));
                Assert.That(dialog.Q<Button>("workbench-atlas-submit").enabledSelf, Is.True);
                Assert.That(File.Exists(_output) || File.Exists(_output + ".meta"), Is.False);
                Assert.That(Directory.GetFiles(_root, "*", SearchOption.AllDirectories), Is.EquivalentTo(initialFiles));
                Assert.That(File.ReadAllBytes(groupPath), Is.EqualTo(groupBytes));
                Assert.That(EditorUtility.IsDirty(_group), Is.EqualTo(groupDirty));

                Submit(dialog.Q<Button>("workbench-atlas-cancel"));
                Assert.That(root.Q("workbench-atlas-create-dialog"), Is.Null);
                Assert.That(Directory.GetFiles(_root, "*", SearchOption.AllDirectories), Is.EquivalentTo(initialFiles));

                Submit(launch);
                dialog = root.Q("workbench-atlas-create-dialog");
                Submit(dialog.Q<Button>("workbench-atlas-import-selection"));
                dialog.Q<TextField>("workbench-atlas-address").value = AtlasAddress;
                dialog.Q<TextField>("workbench-atlas-path").value = _output;
                Submit(dialog.Q<Button>("workbench-atlas-recheck"));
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
            }
            finally
            {
                if (workbench)
                {
                    workbench.Close();
                }
                Selection.objects = originalSelection;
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

        private static IEnumerator WaitFor(Func<bool> condition)
        {
            var deadline = EditorApplication.timeSinceStartup + 30;
            while (!condition())
            {
                Assert.That(EditorApplication.timeSinceStartup, Is.LessThan(deadline));
                yield return null;
            }
        }

        private static void Submit(Button button)
        {
            Assert.That(button, Is.Not.Null);
            Assert.That(button.enabledInHierarchy, Is.True, button.name);
            using var evt = NavigationSubmitEvent.GetPooled();
            evt.target = button;
            button.SendEvent(evt);
        }
    }
}
