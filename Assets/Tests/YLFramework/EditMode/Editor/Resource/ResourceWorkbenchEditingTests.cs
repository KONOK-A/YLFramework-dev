using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.GUI;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Resource;
using AddressRule = YLFramework.Editor.Resource.ResourceEntryCollector.AddressRule;
using CollectionMode = YLFramework.Editor.Resource.ResourceEntryCollector.Mode;
using Filter = YLFramework.Editor.Resource.ResourceEntryCollector.Filter;
using Object = UnityEngine.Object;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables")]
    public sealed class ResourceWorkbenchEditingTests
    {
        private const BindingFlags GroupsTreeFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private string _root;
        private string _assetFolder;
        private AddressableAssetSettings _settings;
        private AddressableAssetGroup _source;
        private AddressableAssetGroup _destination;

        [SetUp]
        public void SetUp()
        {
            string name = "YLWorkbenchEdits-" + Guid.NewGuid().ToString("N");
            Assert.That(AssetDatabase.CreateFolder("Assets", name), Has.Length.EqualTo(32));
            _root = "Assets/" + name;
            Assert.That(AssetDatabase.CreateFolder(_root, "Content"), Has.Length.EqualTo(32));
            _assetFolder = _root + "/Content";
            _settings = AddressableAssetSettings.Create(_root + "/Config", "Settings", true, true);
            _source = _settings.CreateGroup("Source", false, false, false, null, typeof(BundledAssetGroupSchema));
            _destination = _settings.CreateGroup("Destination", false, false, false, null, typeof(BundledAssetGroupSchema));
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

        [Test]
        public void AddMoveLabelAndUnregisterOperateOnOfficialGroupsWithoutDeletingTheAsset()
        {
            var guid = Asset("texture");
            var path = AssetDatabase.GUIDToAssetPath(guid);
            var register = new ResourceEntryEdits.Edit { TargetGroup = _source };
            var draft = Capture(guid);
            Assert.That(draft.Preview(register).Errors, Is.Empty);
            Assert.That(draft.Apply(register), Is.EqualTo(1));
            Assert.That(_source.GetAssetEntry(guid).address, Is.EqualTo(path));

            var moveAndLabel = new ResourceEntryEdits.Edit
            {
                TargetGroup = _destination,
                Addresses = Addresses((guid, "assets/texture")),
                NewLabel = "stage",
                AddLabels = new[] { "stage" }
            };
            draft = Capture(guid);
            var preview = draft.Preview(moveAndLabel);
            Assert.That(preview.Errors, Is.Empty);
            Assert.That(preview.NewLabel, Is.EqualTo("stage"));
            var row = preview.Rows.Single();
            Assert.That(row.OldGroup, Is.SameAs(_source));
            Assert.That(row.NewGroup, Is.SameAs(_destination));
            Assert.That(row.OldAddress, Is.EqualTo(path));
            Assert.That(row.NewAddress, Is.EqualTo("assets/texture"));
            Assert.That(row.NewLabels, Is.EqualTo(new[] { "stage" }));
            Assert.That(draft.Apply(moveAndLabel), Is.EqualTo(1));
            Assert.That(_source.GetAssetEntry(guid), Is.Null);
            Assert.That(_destination.GetAssetEntry(guid).labels, Does.Contain("stage"));
            Assert.That(_settings.FindAssetEntry(guid).parentGroup, Is.SameAs(_destination));

            Undo.PerformUndo();
            Assert.That(_settings.FindAssetEntry(guid).parentGroup, Is.SameAs(_source));
            Assert.That(_source.GetAssetEntry(guid).address, Is.EqualTo(path));
            Assert.That(_source.GetAssetEntry(guid).labels, Does.Not.Contain("stage"));
            Assert.That(_destination.GetAssetEntry(guid), Is.Null);
            Assert.That(_settings.GetLabels(), Does.Not.Contain("stage"));
            Undo.PerformRedo();
            Assert.That(_settings.FindAssetEntry(guid).parentGroup, Is.SameAs(_destination));
            Assert.That(_source.GetAssetEntry(guid), Is.Null);
            Assert.That(_destination.GetAssetEntry(guid).address, Is.EqualTo("assets/texture"));
            Assert.That(_destination.GetAssetEntry(guid).labels, Does.Contain("stage"));
            Assert.That(_settings.GetLabels(), Does.Contain("stage"));

            Assert.That(Capture(guid).Apply(new ResourceEntryEdits.Edit { Remove = true }), Is.EqualTo(1));
            Assert.That(_destination.GetAssetEntry(guid), Is.Null);
            Assert.That(AssetDatabase.GUIDToAssetPath(guid), Is.EqualTo(path));
            Assert.That(File.Exists(path), Is.True);
            Undo.PerformUndo();
            Assert.That(_destination.GetAssetEntry(guid).guid, Is.EqualTo(guid));
        }

        [Test]
        public void RegistrationCanUseFilenamesAndMovesExistingAddressesUnchangedInOneUndo()
        {
            var existing = Asset("already-registered");
            var added = Asset("new.content");
            var folder = AssetDatabase.CreateFolder(_assetFolder, "Dotted.folder");
            Register(existing, _source, "custom/already-registered");
            var path = AssetDatabase.GUIDToAssetPath(added);
            var contents = File.ReadAllBytes(path);
            var guids = new[] { existing, added, folder };
            var draft = Capture(guids);
            var edit = new ResourceEntryEdits.Edit { TargetGroup = _destination };

            Assert.That(draft.Preview(edit).Rows.Single(row => row.Guid == added).NewAddress, Is.EqualTo(path));
            edit.UseFilenameForNewEntries = true;
            Assert.That(draft.Preview(edit).Rows.Single(row => row.Guid == added).NewAddress, Is.EqualTo("new.content"));
            edit.KeepExtension = true;
            Assert.That(draft.Preview(edit).Rows.Single(row => row.Guid == added).NewAddress, Is.EqualTo("new.content.txt"));
            edit.UseFilenameForNewEntries = false;
            Assert.That(draft.Preview(edit).Rows.Single(row => row.Guid == added).NewAddress, Is.EqualTo(path));
            edit.UseFilenameForNewEntries = true;
            edit.KeepExtension = false;
            var preview = draft.Preview(edit);
            Assert.That(preview.Errors, Is.Empty);
            Assert.That(preview.Rows.Select(row => row.NewAddress),
                Is.EqualTo(new[] { "custom/already-registered", "new.content", "Dotted.folder" }));
            Assert.That(preview.Rows.First().OldGroup, Is.EqualTo(_source));
            Assert.That(preview.Rows.First().NewGroup, Is.EqualTo(_destination));
            Assert.That(_source.GetAssetEntry(existing).address, Is.EqualTo("custom/already-registered"));
            Assert.That(_destination.GetAssetEntry(added), Is.Null);
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(contents));

            Assert.That(draft.Apply(edit, preview), Is.EqualTo(3));
            Assert.That(_destination.GetAssetEntry(existing).address, Is.EqualTo("custom/already-registered"));
            Assert.That(_destination.GetAssetEntry(added).address, Is.EqualTo("new.content"));
            Assert.That(_destination.GetAssetEntry(folder).address, Is.EqualTo("Dotted.folder"));
            var noOp = Capture(guids);
            var undoGroup = Undo.GetCurrentGroup();
            Assert.That(noOp.Preview(edit).HasChanges, Is.False);
            Assert.That(noOp.Apply(edit), Is.Zero);
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoGroup));

            Undo.PerformUndo();
            Assert.That(_source.GetAssetEntry(existing).address, Is.EqualTo("custom/already-registered"));
            Assert.That(guids.Select(guid => _destination.GetAssetEntry(guid)), Is.All.Null);
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(contents));
            Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(added));
        }

        [Test]
        public void RegistrationSourcesSkipSubAssetsUntilTheirMainAssetIsExplicitlyChosen()
        {
            var path = _assetFolder + "/Container.asset";
            var source = new TextAsset("main") { name = "main" };
            var child = new TextAsset("child") { name = "child" };
            AssetDatabase.CreateAsset(source, path);
            AssetDatabase.AddObjectToAsset(child, source);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var mainAsset = AssetDatabase.LoadMainAssetAtPath(path);
            var subAsset = AssetDatabase.LoadAllAssetsAtPath(path).Single(AssetDatabase.IsSubAsset);
            var guid = AssetDatabase.AssetPathToGUID(path);
            var before = File.ReadAllBytes(path);

            Assert.That(ResourceEntryEdits.TryGetRegistrationSource(subAsset, out var rejected,
                out var reason, out var suggested), Is.False);
            Assert.That(rejected, Is.Null);
            Assert.That(reason, Does.Contain("跳过子资产").And.Contain(subAsset.name));
            Assert.That(suggested, Is.EqualTo(mainAsset));
            Assert.That(_settings.FindAssetEntry(guid), Is.Null);

            Assert.That(ResourceEntryEdits.TryGetRegistrationSource(suggested, out var accepted,
                out reason, out _), Is.True);
            Assert.That(accepted, Is.EqualTo(guid));
            Assert.That(reason, Is.Null);
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
        }

        [Test]
        public void ProjectDropsKeepPrefabChildrenAndRejectUnavailableOrOutsidePaths()
        {
            var prefabPath = _assetFolder + "/Container.prefab";
            var root = new GameObject("main");
            try
            {
                var child = new GameObject("child");
                child.transform.SetParent(root.transform);
                PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
                var mainAsset = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
                var prefabChild = mainAsset.transform.GetChild(0).gameObject;
                var packagePath = "Packages/com.kano.ylframework/Prefabs/YLFramework.prefab";
                var packageAsset = AssetDatabase.LoadMainAssetAtPath(packagePath);
                Assert.That(packageAsset, Is.Not.Null);

                var skipped = new List<string>();
                Assert.That(ResourceEntryEditView.ReadDroppedSources(new Object[] { prefabChild, root, packageAsset, null },
                    new[] { prefabPath }, skipped), Is.EqualTo(new[] { prefabChild }));
                Assert.That(skipped, Has.Count.EqualTo(3));
                Assert.That(ResourceEntryEdits.TryGetRegistrationSource(prefabChild, out var guid, out _, out var parent),
                    Is.False);
                Assert.That(guid, Is.Null);
                Assert.That(parent, Is.EqualTo(mainAsset));

                skipped.Clear();
                Assert.That(ResourceEntryEditView.ReadDroppedSources(Array.Empty<Object>(),
                    new[] { packagePath, _assetFolder + "/missing.prefab", null, Path.GetFullPath(prefabPath), prefabPath },
                    skipped), Is.EqualTo(new[] { mainAsset }));
                Assert.That(skipped, Has.Count.EqualTo(4));
                Assert.That(ResourceEntryEditView.ReadDroppedSources(null, null), Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void IconPreviewSeparatesTheSourceFromPlaceholdersAndClearsRecycledRows()
        {
            var resolver = EditorAssetTool.PreviewResolver;
            var view = new Image();
            var source = new TextAsset("预览目标");
            try
            {
                EditorAssetTool.PreviewResolver = (_, _) => throw new InvalidOperationException("地址冲突");
                Assert.That(EditorAssetTool.GetIconPreview(null, "").IsEmpty, Is.True);
                var partial = EditorAssetTool.GetIconPreview("ui", "");
                Assert.That(partial.Error, Does.Contain("补全"));
                var missing = EditorAssetTool.GetIconPreview("ui", "hero");
                Assert.That(missing.Asset, Is.Null);
                Assert.That(missing.Hint, Does.Contain("地址冲突"));
                Assert.That(missing.ToGUIContent().image, Is.Not.Null);
                YLEditorIcon.BindPreview(view, missing);
                Assert.That(view.ClassListContains("yl-icon-triangle-alert"), Is.True);
                Assert.That(view.image, Is.Null);

                var noTexture = new EditorAssetTool.IconPreview(source, null);
                YLEditorIcon.BindPreview(view, noTexture);
                Assert.That(view.ClassListContains("yl-icon-image-off"), Is.True);
                Assert.That(view.ClassListContains("yl-icon-triangle-alert"), Is.False);
                EditorAssetTool.PreviewResolver = (_, _) => source;
                var resolved = EditorAssetTool.GetIconPreview("ui", "hero");
                Assert.That(resolved.Asset, Is.SameAs(source));
                Assert.That(resolved.Image, Is.Not.SameAs(source));

                EditorAssetTool.PreviewResolver = (_, _) => Texture2D.whiteTexture;
                YLEditorIcon.BindPreview(view, EditorAssetTool.GetIconPreview("ui", "hero"));
                Assert.That(view.image, Is.SameAs(Texture2D.whiteTexture));
                Assert.That(view.ClassListContains("yl-icon-image-off"), Is.False);
                Assert.That(view.ClassListContains("yl-icon-triangle-alert"), Is.False);
                Assert.That(view.tooltip, Is.Null.Or.Empty);
                YLEditorIcon.BindPreview(view, default);
                Assert.That(view.image, Is.Null);

                EditorAssetTool.PreviewResolver = (_, _) => throw new NotSupportedException();
                Assert.Throws<NotSupportedException>(() => EditorAssetTool.GetIconPreview("ui", "hero"));
            }
            finally
            {
                EditorAssetTool.PreviewResolver = resolver;
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void IconPreviewUsesOnlyTheRegisteredProjectAddressAndHonorsExplicitOverrides()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            const string DefaultKey = AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName;
            EditorBuildSettings.TryGetConfigObject(DefaultKey, out Object previous);
            var resolver = EditorAssetTool.PreviewResolver;
            var path = _assetFolder + "/Icon.asset";
            AssetDatabase.CreateAsset(new Texture2D(2, 2), path);
            var guid = AssetDatabase.AssetPathToGUID(path);
            Register(guid, _source, "inventory/icons/star");
            var registration = ScriptableObject.CreateInstance<AddressableAssetSettingsDefaultObject>();
            AssetDatabase.CreateAsset(registration, _root + "/PreviewRegistration.asset");
            using (var serialized = new SerializedObject(registration))
            {
                serialized.FindProperty("m_AddressableAssetSettingsGuid").stringValue =
                    AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(_settings));
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            AssetDatabase.SaveAssetIfDirty(registration);
            AssetDatabase.SaveAssetIfDirty(_settings);
            AssetDatabase.SaveAssetIfDirty(_source);
            try
            {
                EditorBuildSettings.AddConfigObject(DefaultKey, registration, true);
                // 导入时 Unity 可能重建托管包装对象。预览应返回磁盘资产当前的主纹理。
                var image = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                Assert.That(image != null, Is.True);
                Assert.That(EditorAssetTool.GetTexture2D("inventory", "icons/star"), Is.SameAs(image));
                Assert.That(EditorAssetTool.GetTextureGuiContent("Inventory", "icons/star").tooltip, Is.Not.Empty);
                Assert.That(EditorUtility.IsDirty(_settings) || EditorUtility.IsDirty(_source), Is.False);

                var duplicate = Asset("duplicate-icon");
                Register(duplicate, _destination, "inventory/icons/star");
                Assert.Throws<InvalidOperationException>(() => EditorAssetTool.GetTexture2D("inventory", "icons/star"));
                _destination.GetAssetEntry(duplicate).SetAddress("other/icons/star", postEvent: false);
                var preview = EditorAssetTool.GetTextureGuiContent("inventory", "icons/star");
                Assert.That(preview.image, Is.SameAs(AssetDatabase.LoadAssetAtPath<Texture2D>(path)));
                Assert.That(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(preview.image)), Is.EqualTo(guid));

                EditorBuildSettings.RemoveConfigObject(DefaultKey);
                Assert.That(EditorAssetTool.GetTextureGuiContent("inventory", "icons/star").tooltip, Is.Not.Empty);
                Assert.That(EditorBuildSettings.TryGetConfigObject(DefaultKey, out Object _), Is.False);
                EditorAssetTool.PreviewResolver = (project, address) => Texture2D.whiteTexture;
                Assert.That(EditorAssetTool.GetTexture2D("inventory", "icons/star"), Is.SameAs(Texture2D.whiteTexture));
            }
            finally
            {
                EditorAssetTool.PreviewResolver = resolver;
                EditorBuildSettings.RemoveConfigObject(DefaultKey);
                if (previous)
                {
                    EditorBuildSettings.AddConfigObject(DefaultKey, previous, true);
                }
            }
        }

        [Test]
        public void RegistrationValidationReadsTheDefaultDirectoryWithoutLoadingTheOfficialSettingsCache()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            const string DefaultKey = AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName;
            const string LegacyKey = AddressableAssetSettingsDefaultObject.kDefaultConfigAssetName;
            EditorBuildSettings.TryGetConfigObject(DefaultKey, out Object previousDefault);
            EditorBuildSettings.TryGetConfigObject(LegacyKey, out Object previousLegacy);
            var cache = typeof(AddressableAssetSettingsDefaultObject).GetField("s_DefaultSettingsObject",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(cache, Is.Not.Null);
            var previousCache = cache.GetValue(null);

            try
            {
                var settingsPath = AssetDatabase.GetAssetPath(_settings);
                var configurationDirectory = Path.GetDirectoryName(settingsPath).Replace('\\', '/');
                var protectedGuid = Asset("inside-configuration", configurationDirectory);
                var candidateGuid = Asset("outside-configuration");
                var folderGuid = AssetDatabase.CreateFolder(_assetFolder, "RegisteredFolder");
                var folderPath = AssetDatabase.GUIDToAssetPath(folderGuid);
                var memberGuid = Asset("member", folderPath);
                var memberPath = AssetDatabase.GUIDToAssetPath(memberGuid);
                const string FolderAddress = "readonly-folder";
                const string MemberAddress = FolderAddress + "/member.txt";
                Register(folderGuid, _source, FolderAddress);
                var groupPath = AssetDatabase.GetAssetPath(_source);
                const string ResourceKey = "readonly-registration-conflict";
                Assert.That(AssetDatabase.CreateFolder(_root, "Resources"), Is.Not.Empty);
                var builtInGuid = Asset(ResourceKey, _root + "/Resources");
                var builtInPath = AssetDatabase.GUIDToAssetPath(builtInGuid);
                var builtInBytes = File.ReadAllBytes(builtInPath);
                var builtInMeta = File.ReadAllBytes(builtInPath + ".meta");
                var protectedAsset = AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(protectedGuid));
                var candidate = AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(candidateGuid));
                var registration = ScriptableObject.CreateInstance<AddressableAssetSettingsDefaultObject>();
                using (var data = new SerializedObject(registration))
                {
                    data.FindProperty("m_AddressableAssetSettingsGuid").stringValue = AssetDatabase.AssetPathToGUID(settingsPath);
                    data.ApplyModifiedPropertiesWithoutUndo();
                }
                var registrationPath = _root + "/ReadOnlyRegistration.asset";
                AssetDatabase.CreateAsset(registration, registrationPath);
                AssetDatabase.SaveAssetIfDirty(_settings);
                AssetDatabase.SaveAssetIfDirty(_source);
                var originalSettings = File.ReadAllBytes(settingsPath);
                var originalRegistration = File.ReadAllBytes(registrationPath);
                var originalGroup = File.ReadAllBytes(groupPath);
                var memberBytes = File.ReadAllBytes(memberPath);
                var memberMeta = File.ReadAllBytes(memberPath + ".meta");
                EditorBuildSettings.AddConfigObject(DefaultKey, registration, true);
                EditorBuildSettings.AddConfigObject(LegacyKey, _settings, true);
                cache.SetValue(null, null);

                Assert.That(ResourceEntryEdits.TryGetRegistrationSource(protectedAsset, out _, out _, out _), Is.False);
                Assert.That(ResourceEntryEdits.TryGetRegistrationSource(candidate, out var accepted, out _, out _), Is.True);
                Assert.That(accepted, Is.EqualTo(candidateGuid));
                var draft = Capture(candidateGuid);
                var edit = new ResourceEntryEdits.Edit { TargetGroup = _source };
                var preview = draft.Preview(edit);
                Assert.That(preview.Errors, Is.Empty);
                Assert.That(preview.HasChanges, Is.True);
                if (_settings.groups.Any(group => group && group.GetAssetEntry("Resources") != null))
                {
                    edit.Addresses = Addresses((candidateGuid, ResourceKey));
                    var collision = draft.Preview(edit);
                    Assert.That(collision.Errors, Has.Some.Contains(ResourceKey));
                    var occupied = collision.Conflicts.Values.Single(issue => issue.Key == ResourceKey);
                    Assert.That(occupied.Existing, Is.True);
                    Assert.That(occupied.Second.Guid, Is.EqualTo(builtInGuid));
                    var builtIn = ResourceAddressablesAuthoring.FindEntryByGuid(_settings, builtInGuid);
                    Assert.That(builtIn?.address, Is.EqualTo(ResourceKey));
                    Assert.That(builtIn?.ParentEntry?.guid, Is.EqualTo("Resources"));
                    Assert.That(ResourceAddressablesAuthoring.FindUniqueEntry(_settings, ResourceKey).guid, Is.EqualTo(builtInGuid));
                }

                var query = new ResourceWorkbenchQuery(_settings);
                Assert.That(query.FindSourceFolder(_source, memberGuid)?.AssetGuid, Is.EqualTo(folderGuid));
                var visibleMember = query.FindRows(_source, "", null, new[] { (_source, folderGuid) })
                    .Single(row => row.AssetGuid == memberGuid);
                Assert.That(visibleMember.Address, Is.EqualTo(MemberAddress));
                Assert.That(visibleMember.SourceGuid, Is.EqualTo(folderGuid));
                Assert.That(ResourceAddressablesAuthoring.FindEntryByGuid(_settings, memberGuid)?.address, Is.EqualTo(MemberAddress));
                Assert.That(ResourceAddressablesAuthoring.FindUniqueEntry(_settings, memberGuid).address, Is.EqualTo(MemberAddress));
                Assert.That(ResourceAddressablesAuthoring.FindUniqueEntry(_settings, MemberAddress).guid, Is.EqualTo(memberGuid));
                Assert.That(ResourceAddressablesAuthoring.Inspect(_settings).Addresses, Does.Contain(MemberAddress));

                Assert.That(cache.GetValue(null), Is.Null);
                Assert.That(EditorBuildSettings.TryGetConfigObject(DefaultKey, out Object currentDefault), Is.True);
                Assert.That(currentDefault, Is.SameAs(registration));
                Assert.That(EditorBuildSettings.TryGetConfigObject(LegacyKey, out Object currentLegacy), Is.True);
                Assert.That(currentLegacy, Is.SameAs(_settings));
                Assert.That(EditorUtility.IsDirty(_settings), Is.False);
                Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(originalSettings));
                Assert.That(File.ReadAllBytes(registrationPath), Is.EqualTo(originalRegistration));
                Assert.That(File.ReadAllBytes(builtInPath), Is.EqualTo(builtInBytes));
                Assert.That(File.ReadAllBytes(builtInPath + ".meta"), Is.EqualTo(builtInMeta));
                Assert.That(EditorUtility.IsDirty(_source), Is.False);
                Assert.That(File.ReadAllBytes(groupPath), Is.EqualTo(originalGroup));
                Assert.That(File.ReadAllBytes(memberPath), Is.EqualTo(memberBytes));
                Assert.That(File.ReadAllBytes(memberPath + ".meta"), Is.EqualTo(memberMeta));
            }
            finally
            {
                RestoreRegistration(DefaultKey, previousDefault);
                RestoreRegistration(LegacyKey, previousLegacy);
                cache.SetValue(null, previousCache);
            }

            static void RestoreRegistration(string key, Object previous)
            {
                EditorBuildSettings.RemoveConfigObject(key);
                if (previous)
                {
                    EditorBuildSettings.AddConfigObject(key, previous, true);
                }
            }
        }

        [Test]
        public void BatchAddressSimplificationUsesAssetPathsAndChecksNewConflicts()
        {
            var first = Asset("physical.name");
            var second = Asset("existing");
            var folder = AssetDatabase.CreateFolder(_assetFolder, "Physical.folder");
            var firstPath = AssetDatabase.GUIDToAssetPath(first);
            var originalContents = File.ReadAllBytes(firstPath);
            Register(first, _source, "unrelated/virtual.name");
            Register(second, _destination, "physical.name");
            Register(folder, _source, "virtual.folder");
            var draft = Capture(first, folder);
            var edit = new ResourceEntryEdits.Edit { SimplifyAddresses = true, RequiresExistingEntry = true };

            var preview = draft.Preview(edit);
            Assert.That(preview.Errors, Has.Some.Contains("physical.name"));
            Assert.That(preview.Rows.Select(row => row.NewAddress), Is.EqualTo(new[] { "physical.name", "Physical.folder" }));
            Assert.Throws<InvalidOperationException>(() => draft.Apply(edit));
            edit.KeepExtension = true;
            preview = draft.Preview(edit);
            Assert.That(preview.Errors, Is.Empty);
            Assert.That(preview.Rows.Select(row => row.NewAddress), Is.EqualTo(new[] { "physical.name.txt", "Physical.folder" }));
            Assert.That(_source.GetAssetEntry(first).address, Is.EqualTo("unrelated/virtual.name"));
            Assert.That(_source.GetAssetEntry(folder).address, Is.EqualTo("virtual.folder"));

            edit.KeepExtension = false;
            _destination.GetAssetEntry(second).SetAddress("other/address", postEvent: false);
            preview = draft.Preview(edit);
            Assert.That(preview.Errors, Is.Empty);
            Assert.That(draft.Apply(edit, preview), Is.EqualTo(2));
            Assert.That(_source.GetAssetEntry(first).address, Is.EqualTo("physical.name"));
            Assert.That(_source.GetAssetEntry(folder).address, Is.EqualTo("Physical.folder"));
            Assert.That(AssetDatabase.GUIDToAssetPath(first), Is.EqualTo(firstPath));
            Assert.That(File.ReadAllBytes(firstPath), Is.EqualTo(originalContents));
            Assert.That(AssetDatabase.GUIDToAssetPath(folder), Is.EqualTo(_assetFolder + "/Physical.folder"));
            Undo.PerformUndo();
            Assert.That(_source.GetAssetEntry(first).address, Is.EqualTo("unrelated/virtual.name"));
            Assert.That(_source.GetAssetEntry(folder).address, Is.EqualTo("virtual.folder"));
        }

        [Test]
        public void FinalBatchStateAllowsAddressSwapAndReportsBothOwnersOfNewConflict()
        {
            var first = Asset("first");
            var second = Asset("second");
            Register(first, _source, "swap/one");
            Register(second, _destination, "swap/two");
            var swap = new ResourceEntryEdits.Edit { Addresses = Addresses((first, "swap/two"), (second, "swap/one")) };
            var draft = Capture(first, second);
            Assert.That(draft.Preview(swap).Errors, Is.Empty);
            Assert.That(draft.Apply(swap), Is.EqualTo(2));
            Assert.That(_source.GetAssetEntry(first).address, Is.EqualTo("swap/two"));
            Assert.That(_destination.GetAssetEntry(second).address, Is.EqualTo("swap/one"));
            Undo.PerformUndo();
            Assert.That(_source.GetAssetEntry(first).address, Is.EqualTo("swap/one"));
            Assert.That(_destination.GetAssetEntry(second).address, Is.EqualTo("swap/two"));
            Undo.PerformRedo();

            var duplicate = new ResourceEntryEdits.Edit { Addresses = Addresses((first, "swap/one")) };
            draft = Capture(first);
            var occupied = draft.Preview(duplicate);
            string issue = occupied.Errors.Single();
            var conflict = occupied.Conflicts[issue];
            Assert.That(conflict.Existing, Is.True);
            Assert.That(conflict.First.Guid, Is.EqualTo(first));
            Assert.That(conflict.Second.Guid, Is.EqualTo(second));
            Assert.That(issue, Does.Contain("swap/one").And.Contain("first.txt").And.Contain("second.txt"));
            Assert.That(() => draft.Apply(duplicate), Throws.InvalidOperationException);
            Assert.That(_source.GetAssetEntry(first).address, Is.EqualTo("swap/two"));
            Assert.That(_destination.GetAssetEntry(second).address, Is.EqualTo("swap/one"));
        }

        [UnityTest]
        public IEnumerator OpenOfficialGroupsRefreshesAfterBatchUndoAndRedoWithoutSavingUnrelatedAssets()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var first = Asset("groups-first");
            var second = Asset("groups-second");
            var observed = Asset("groups-observed");
            Register(first, _source, "groups/first");
            Register(second, _source, "groups/second");
            Register(observed, _source, "groups/observed");
            var foreign = AddressableAssetSettings.Create(_root + "/ForeignConfig", "Settings", true, true);
            var foreignSource = foreign.DefaultGroup;
            var foreignDestination = foreign.CreateGroup("Foreign Destination", false, false, false, null, typeof(BundledAssetGroupSchema));
            var foreignGuid = Asset("foreign");
            foreign.CreateOrMoveEntry(foreignGuid, foreignSource, postEvent: false).SetAddress("groups/foreign", postEvent: false);
            var authoring = new Object[] { _settings, _source, _destination };
            var foreignAuthoring = new Object[] { foreign, foreignSource, foreignDestination };
            foreach (var edited in authoring.Concat(foreignAuthoring))
            {
                AssetDatabase.SaveAssetIfDirty(edited);
            }

            var sentinelPath = _root + "/Unrelated.asset";
            var undoPath = _root + "/UnrelatedUndo.asset";
            var sentinel = new AnimationClip { frameRate = 30 };
            var undoAsset = new AnimationClip { frameRate = 30 };
            AssetDatabase.CreateAsset(sentinel, sentinelPath);
            AssetDatabase.CreateAsset(undoAsset, undoPath);
            AssetDatabase.SaveAssetIfDirty(sentinel);
            AssetDatabase.SaveAssetIfDirty(undoAsset);

            const string registrationKey = AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName;
            EditorBuildSettings.TryGetConfigObject(registrationKey, out Object previousRegistration);
            var cachedSettings = typeof(AddressableAssetSettingsDefaultObject)
                .GetField("s_DefaultSettingsObject", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(cachedSettings, Is.Not.Null);
            var previousCache = cachedSettings.GetValue(null);
            var previousSelection = Selection.objects;
            var groupsWindowType = typeof(AddressableAssetSettings).Assembly.GetType("UnityEditor.AddressableAssets.GUI.AddressableAssetsWindow");
            Assert.That(groupsWindowType, Is.Not.Null);
            Assert.That(Resources.FindObjectsOfTypeAll(groupsWindowType), Is.Empty);
            EditorWindow groupsWindow = null;
            ResourceWorkbenchWindow workbench = null;
            try
            {
                var registration = ScriptableObject.CreateInstance<AddressableAssetSettingsDefaultObject>();
                AssetDatabase.CreateAsset(registration, _root + "/Registration.asset");
                using (var serialized = new SerializedObject(registration))
                {
                    serialized.FindProperty("m_AddressableAssetSettingsGuid").stringValue =
                        AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(_settings));
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }
                AssetDatabase.SaveAssetIfDirty(registration);
                EditorBuildSettings.AddConfigObject(registrationKey, registration, true);
                cachedSettings.SetValue(null, null);
                Assert.That(AddressableAssetSettingsDefaultObject.GetSettings(false), Is.SameAs(_settings));
                Assert.That(EditorApplication.ExecuteMenuItem("Window/Asset Management/Addressables/Groups"), Is.True);
                groupsWindow = (EditorWindow)Resources.FindObjectsOfTypeAll(groupsWindowType).Single();
                yield return WaitForGroups(groupsWindow, _source, first, second);
                Selection.activeObject = _settings;
                ResourceWorkbenchWindow.OpenWorkbench();
                workbench = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                yield return null;

                var savedBytes = File.ReadAllBytes(sentinelPath);
                sentinel.frameRate = 41;
                EditorUtility.SetDirty(sentinel);
                AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);

                // The open Groups window still shows the default settings while the workbench edits another asset.
                ResourceWorkbenchWindow.OpenForSelection(foreign);
                var groupsEditor = GetGroupsEditor(groupsWindow);
                var defaultSubscriptions = _settings.OnModification;
                Assert.That(defaultSubscriptions.GetInvocationList().Any(callback => ReferenceEquals(callback.Target, groupsEditor)), Is.True);
                var foreignBytes = foreignAuthoring.ToDictionary(asset => asset, asset => File.ReadAllBytes(AssetDatabase.GetAssetPath(asset)));
                var crossSettingsEntry = _source.GetAssetEntry(observed);
                var crossSettingsNotifications = 0;
                var foreignRejection = new InvalidOperationException("Fixture rejected the non-default settings batch.");
                Undo.IncrementCurrentGroup();
                Undo.RegisterCompleteObjectUndo(undoAsset, "Undo before the non-default batch");
                undoAsset.frameRate = 43;
                Undo.IncrementCurrentGroup();
                _settings.OnModification += ObserveCrossSettings;
                foreign.OnModification += RejectAfterCrossSettingsNotification;
                try
                {
                    var foreignEdit = new ResourceEntryEdits.Edit { TargetGroup = foreignDestination };
                    var error = Assert.Throws<InvalidOperationException>(() => ResourceEntryEdits.Capture(foreign, new[] { foreignGuid }).Apply(foreignEdit));
                    Assert.That(error, Is.SameAs(foreignRejection));
                    Assert.That(crossSettingsNotifications, Is.EqualTo(1));
                }
                finally
                {
                    foreign.OnModification -= RejectAfterCrossSettingsNotification;
                    _settings.OnModification -= ObserveCrossSettings;
                }
                Assert.That(_settings.OnModification, Is.EqualTo(defaultSubscriptions));
                Assert.That(foreignDestination.GetAssetEntry(foreignGuid), Is.Null);
                Assert.That(foreign.FindAssetEntry(foreignGuid), Is.SameAs(foreignSource.GetAssetEntry(foreignGuid)));
                foreach (var asset in foreignAuthoring)
                {
                    Assert.That(File.ReadAllBytes(AssetDatabase.GetAssetPath(asset)), Is.EqualTo(foreignBytes[asset]), asset.name);
                }
                AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);
                Undo.PerformUndo();
                yield return null;
                Assert.That(undoAsset.frameRate, Is.EqualTo(30));
                Assert.That(GroupsTreeContains(groupsWindow, _source, first, second, observed), Is.True);
                AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);
                ResourceWorkbenchWindow.OpenForSelection(_settings);

                var edit = new ResourceEntryEdits.Edit
                {
                    TargetGroup = _destination,
                    NewLabel = "workbench-groups-test",
                    AddLabels = new[] { "workbench-groups-test" }
                };
                var authoringBytes = authoring.ToDictionary(asset => asset, asset => File.ReadAllBytes(AssetDatabase.GetAssetPath(asset)));
                var nestedEntry = _source.GetAssetEntry(observed);
                var nestedGlobalCount = 0;
                var nestedInstanceCount = 0;
                var rejectBatch = true;
                var rejection = new InvalidOperationException("Fixture rejected the batch after the nested notification.");
                AddressableAssetSettings.OnModificationGlobal += ObserveNestedGlobally;
                _settings.OnModification += NotifyEntryDuringBatch;
                _settings.OnModification += ObserveNestedOnInstance;
                try
                {
                    var error = Assert.Throws<InvalidOperationException>(() => Capture(first, second).Apply(edit));
                    Assert.That(error, Is.SameAs(rejection));
                    Assert.That(nestedGlobalCount, Is.EqualTo(1));
                    Assert.That(nestedInstanceCount, Is.EqualTo(1));
                    Assert.That(_settings.FindAssetEntry(first), Is.SameAs(_source.GetAssetEntry(first)));
                    Assert.That(_settings.FindAssetEntry(second), Is.SameAs(_source.GetAssetEntry(second)));
                    Assert.That(_destination.GetAssetEntry(first), Is.Null);
                    Assert.That(_destination.GetAssetEntry(second), Is.Null);
                    Assert.That(_settings.GetLabels(), Does.Not.Contain(edit.NewLabel));
                    AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);
                    foreach (var asset in authoring)
                    {
                        Assert.That(File.ReadAllBytes(AssetDatabase.GetAssetPath(asset)), Is.EqualTo(authoringBytes[asset]), asset.name);
                    }
                    yield return WaitForGroups(groupsWindow, _source, first, second, observed);
                    AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);

                    rejectBatch = false;
                    Assert.That(Capture(first, second).Apply(edit), Is.EqualTo(2));
                    Assert.That(nestedGlobalCount, Is.EqualTo(2));
                    Assert.That(nestedInstanceCount, Is.EqualTo(2));
                }
                finally
                {
                    _settings.OnModification -= ObserveNestedOnInstance;
                    _settings.OnModification -= NotifyEntryDuringBatch;
                    AddressableAssetSettings.OnModificationGlobal -= ObserveNestedGlobally;
                }
                AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);
                yield return WaitForGroups(groupsWindow, _destination, first, second);
                AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);
                Assert.That(_settings.GetLabels(), Does.Contain(edit.NewLabel));
                Assert.That(_destination.GetAssetEntry(first).labels, Does.Contain(edit.NewLabel));
                Assert.That(_destination.GetAssetEntry(second).labels, Does.Contain(edit.NewLabel));

                Undo.PerformUndo();
                yield return WaitForGroups(groupsWindow, _source, first, second);
                AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);
                Assert.That(_settings.GetLabels(), Does.Not.Contain(edit.NewLabel));
                Assert.That(_source.GetAssetEntry(first).labels, Does.Not.Contain(edit.NewLabel));
                Assert.That(_source.GetAssetEntry(second).labels, Does.Not.Contain(edit.NewLabel));

                Undo.PerformRedo();
                yield return WaitForGroups(groupsWindow, _destination, first, second);
                AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);
                Assert.That(_settings.GetLabels(), Does.Contain(edit.NewLabel));
                Assert.That(_destination.GetAssetEntry(first).labels, Does.Contain(edit.NewLabel));
                Assert.That(_destination.GetAssetEntry(second).labels, Does.Contain(edit.NewLabel));

                workbench.Close();
                yield return null;
                Undo.IncrementCurrentGroup();
                Undo.RegisterCompleteObjectUndo(undoAsset, "Undo independent fixture");
                undoAsset.frameRate = 42;
                Undo.IncrementCurrentGroup();
                var unrelatedNotifications = 0;
                AddressableAssetSettings.OnModificationGlobal += CountUnrelatedNotifications;
                try
                {
                    Undo.PerformUndo();
                    yield return null;
                }
                finally
                {
                    AddressableAssetSettings.OnModificationGlobal -= CountUnrelatedNotifications;
                }
                Assert.That(undoAsset.frameRate, Is.EqualTo(30));
                Assert.That(unrelatedNotifications, Is.Zero, "An independent undo must not notify Addressables listeners.");
                Assert.That(GroupsTreeContains(groupsWindow, _destination, first, second), Is.True);
                AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);

                var treeState = (AddressableAssetEntryTreeViewState)groupsEditor.GetType()
                    .GetField("m_TreeState", GroupsTreeFields).GetValue(groupsEditor);
                var originalOrder = treeState.sortOrderList;
                var staleOrder = originalOrder.Where(guid => guid != _destination.Guid).ToList();
                Assert.That(staleOrder.Count, Is.EqualTo(originalOrder.Count - 1));
                try
                {
                    // The SDK saves all dirty assets if a reload detects incomplete sorting data.
                    treeState.sortOrderList = staleOrder;
                    var rename = new ResourceEntryEdits.Edit { Addresses = Addresses((first, "groups/renamed")) };
                    Assert.That(Capture(first).Apply(rename), Is.EqualTo(1));
                    yield return null;
                    Assert.That(_destination.GetAssetEntry(first).address, Is.EqualTo("groups/renamed"));
                    AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);
                }
                finally
                {
                    treeState.sortOrderList = originalOrder;
                }

                AssetDatabase.SaveAssetIfDirty(sentinel);
                Assert.That(File.ReadAllBytes(sentinelPath), Is.Not.EqualTo(savedBytes));

                void CountUnrelatedNotifications(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent _, object data)
                {
                    if (settings == _settings)
                    {
                        unrelatedNotifications++;
                    }
                }

                void ObserveCrossSettings(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object data)
                {
                    if (settings == _settings && change == AddressableAssetSettings.ModificationEvent.EntryModified)
                    {
                        Assert.That(data, Is.SameAs(crossSettingsEntry));
                        crossSettingsNotifications++;
                    }
                }

                void RejectAfterCrossSettingsNotification(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object data)
                {
                    if (settings == foreign && change == AddressableAssetSettings.ModificationEvent.BatchModification)
                    {
                        Assert.That(foreign.FindAssetEntry(foreignGuid), Is.SameAs(foreignDestination.GetAssetEntry(foreignGuid)));
                        _settings.SetDirty(AddressableAssetSettings.ModificationEvent.EntryModified,
                            crossSettingsEntry, postEvent: true, settingsModified: false);
                        throw foreignRejection;
                    }
                }

                void NotifyEntryDuringBatch(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object data)
                {
                    if (settings == _settings && change == AddressableAssetSettings.ModificationEvent.BatchModification)
                    {
                        settings.SetDirty(AddressableAssetSettings.ModificationEvent.EntryModified,
                            nestedEntry, postEvent: true, settingsModified: false);
                        if (rejectBatch)
                        {
                            throw rejection;
                        }
                    }
                }

                void ObserveNestedGlobally(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object data)
                {
                    if (settings == _settings && change == AddressableAssetSettings.ModificationEvent.EntryModified)
                    {
                        Assert.That(data, Is.SameAs(nestedEntry));
                        nestedGlobalCount++;
                    }
                }

                void ObserveNestedOnInstance(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object data)
                {
                    if (settings == _settings && change == AddressableAssetSettings.ModificationEvent.EntryModified)
                    {
                        Assert.That(data, Is.SameAs(nestedEntry));
                        nestedInstanceCount++;
                    }
                }
            }
            finally
            {
                if (workbench)
                {
                    workbench.Close();
                }
                if (groupsWindow)
                {
                    groupsWindow.Close();
                }
                Selection.objects = previousSelection;
                EditorBuildSettings.RemoveConfigObject(registrationKey);
                if (previousRegistration)
                {
                    EditorBuildSettings.AddConfigObject(registrationKey, previousRegistration, true);
                }
                cachedSettings.SetValue(null, previousCache);
                Undo.ClearUndo(undoAsset);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FirstFailedBatchRestoresOfficialLookupAndEveryAffectedAsset(bool addLabel) =>
            VerifyFirstFailedBatch(addLabel, reopenExistingSettings: true);

        [Test]
        public void FailedLabelEditOnFreshSettingsPreservesProviderConfigurationThroughUndoAndRedo() =>
            VerifyFirstFailedBatch(addLabel: true, reopenExistingSettings: false);

        private void VerifyFirstFailedBatch(bool addLabel, bool reopenExistingSettings)
        {
            const string Label = "rollback-label";
            var first = Asset("rollback-first");
            var guids = new List<string> { first };
            Register(first, _source, "rollback/first");
            if (reopenExistingSettings)
            {
                var second = Asset("rollback-second");
                Register(second, _source, "rollback/second");
                guids.Add(second);
            }
            var edited = new Object[] { _settings, _source, _destination };
            foreach (var asset in edited)
            {
                AssetDatabase.SaveAssetIfDirty(asset);
            }
            if (reopenExistingSettings)
            {
                // Reopen actual authoring assets so the saved configuration and Undo restore use the SDK's same entry order.
                var firstEntry = _source.GetAssetEntry(first);
                var paths = edited.Select(AssetDatabase.GetAssetPath).ToArray();
                foreach (var asset in edited.Reverse())
                {
                    Resources.UnloadAsset(asset);
                }
                foreach (var path in paths.Reverse())
                {
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                }
                _settings = AssetDatabase.LoadAssetAtPath<AddressableAssetSettings>(paths[0]);
                _source = AssetDatabase.LoadAssetAtPath<AddressableAssetGroup>(paths[1]);
                _destination = AssetDatabase.LoadAssetAtPath<AddressableAssetGroup>(paths[2]);
                Assert.That(_settings.groups, Has.Member(_source));
                Assert.That(_settings.groups, Has.Member(_destination));
                Assert.That(_source.GetAssetEntry(first), Is.Not.SameAs(firstEntry));
                edited = new Object[] { _settings, _source, _destination };
            }
            var savedBytes = edited.ToDictionary(asset => asset, asset => File.ReadAllBytes(AssetDatabase.GetAssetPath(asset)));
            var draft = Capture(guids.ToArray());
            var edit = new ResourceEntryEdits.Edit
            {
                TargetGroup = _destination,
                NewLabel = addLabel ? Label : null,
                AddLabels = addLabel ? new[] { Label } : Array.Empty<string>()
            };
            Assert.That(draft.Preview(edit).Errors, Is.Empty);
            AssertLookupsMatch(_source, hasLabel: false);
            var savedJson = edited.ToDictionary(asset => asset, EditorJsonUtility.ToJson);
            if (!reopenExistingSettings)
            {
                var version = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(AddressableAssetSettings).Assembly).version;
                if (version == "5.0.0")
                {
                    var rawSettings = ParseSerializedObject(savedJson[_settings]);
                    Assert.That((string)rawSettings["m_AssetBundleProviderType"]["m_ClassName"], Is.Null.Or.Empty);
                    Assert.That((string)rawSettings["m_BundledAssetProviderType"]["m_ClassName"], Is.Null.Or.Empty);
                }
            }
            var fault = new InvalidOperationException("Fixture rejected the completed batch.");
            bool observedAttempt = false;
            AddressableAssetSettings.OnModificationGlobal += RejectBatch;
            try
            {
                Assert.That(Assert.Throws<InvalidOperationException>(() => draft.Apply(edit)), Is.SameAs(fault));
            }
            finally
            {
                AddressableAssetSettings.OnModificationGlobal -= RejectBatch;
            }

            Assert.That(observedAttempt, Is.True);
            AssertLookupsMatch(_source, hasLabel: false);
            Assert.That(_destination.entries, Is.Empty);
            Assert.That(_settings.GetLabels(), Does.Not.Contain(Label));
            foreach (var asset in edited)
            {
                var before = savedJson[asset];
                var after = EditorJsonUtility.ToJson(asset);
                Assert.That(after, Is.EqualTo(before), DescribeSerializationDifference(asset, before, after));
                Assert.That(File.ReadAllBytes(AssetDatabase.GetAssetPath(asset)), Is.EqualTo(savedBytes[asset]));
                Assert.That(EditorUtility.IsDirty(asset), Is.False, asset.name);
            }

            // Retry in the order provided by the reloaded official source group.
            var retrySelection = _source.entries.Select(entry => entry.guid).ToArray();
            Assert.That(retrySelection, Is.EquivalentTo(guids));
            Assert.That(Capture(retrySelection).Apply(edit), Is.EqualTo(guids.Count));
            AssertLookupsMatch(_destination, hasLabel: addLabel);
            Assert.That(_settings.GetLabels().Contains(Label), Is.EqualTo(addLabel));
            var committedSettingsJson = EditorJsonUtility.ToJson(_settings);
            Undo.PerformUndo();
            AssertLookupsMatch(_source, hasLabel: false);
            Assert.That(_settings.GetLabels(), Does.Not.Contain(Label));
            var undoneSettingsJson = EditorJsonUtility.ToJson(_settings);
            Assert.That(undoneSettingsJson, Is.EqualTo(savedJson[_settings]),
                DescribeSerializationDifference(_settings, savedJson[_settings], undoneSettingsJson));
            Undo.PerformRedo();
            AssertLookupsMatch(_destination, hasLabel: addLabel);
            var redoneSettingsJson = EditorJsonUtility.ToJson(_settings);
            Assert.That(redoneSettingsJson, Is.EqualTo(committedSettingsJson),
                DescribeSerializationDifference(_settings, committedSettingsJson, redoneSettingsJson));

            void RejectBatch(AddressableAssetSettings sender, AddressableAssetSettings.ModificationEvent change, object _)
            {
                if (sender == _settings && change == AddressableAssetSettings.ModificationEvent.BatchModification)
                {
                    AssertLookupsMatch(_destination, hasLabel: addLabel);
                    observedAttempt = true;
                    throw fault;
                }
            }

            void AssertLookupsMatch(AddressableAssetGroup owner, bool hasLabel)
            {
                foreach (var guid in guids)
                {
                    var mappedEntry = owner.GetAssetEntry(guid);
                    Assert.That(mappedEntry, Is.Not.Null);
                    Assert.That(_settings.FindAssetEntry(guid), Is.SameAs(mappedEntry));
                    Assert.That(mappedEntry.parentGroup, Is.SameAs(owner));
                    Assert.That(mappedEntry.labels.Contains(Label), Is.EqualTo(hasLabel));
                }
            }
        }

        [Test]
        public void AStaleDraftAndAnInvalidMixedBatchLeaveAllEntriesUnchanged()
        {
            var first = Asset("first");
            var second = Asset("second");
            Register(first, _source, "first");
            Register(second, _source, "second");
            var draft = Capture(first, second);
            var move = new ResourceEntryEdits.Edit { TargetGroup = _destination };
            Assert.That(draft.Preview(move).Errors, Is.Empty);
            _source.GetAssetEntry(second).SetAddress("other-editor");
            Assert.That(draft.Preview(move).Errors.Single(), Does.Contain("已变化").And.Contain("second.txt"));
            Assert.That(() => draft.Apply(move), Throws.InvalidOperationException);
            Assert.That(_source.GetAssetEntry(first).address, Is.EqualTo("first"));
            Assert.That(_source.GetAssetEntry(second).address, Is.EqualTo("other-editor"));
            Assert.That(_destination.entries, Is.Empty);

            var readOnly = _settings.CreateGroup("Read only", false, true, false, null, typeof(BundledAssetGroupSchema));
            Assert.That(Capture(first).Preview(new ResourceEntryEdits.Edit { TargetGroup = readOnly }).Errors,
                Has.Some.Contains("可写"));
            var invalid = new ResourceEntryEdits.Edit { Addresses = Addresses((first, "okay"), (second, "bad[key]")) };
            Assert.That(() => Capture(first, second).Apply(invalid), Throws.InvalidOperationException);
            Assert.That(_source.GetAssetEntry(first).address, Is.EqualTo("first"));
            Assert.That(_source.GetAssetEntry(second).address, Is.EqualTo("other-editor"));
        }

        [Test]
        public void InheritedSelectionIndexKeepsSourceOwnershipAndRebuildsAfterExplicitRegistration()
        {
            var first = AssetDatabase.CreateFolder(_assetFolder, "First");
            var second = AssetDatabase.CreateFolder(_assetFolder, "Second");
            var last = Asset("z", _assetFolder + "/First");
            var other = Asset("a", _assetFolder + "/First");
            Register(first, _source, "first");
            Register(second, _source, "second");

            var query = new ResourceWorkbenchQuery(_settings);
            var rows = query.FindRows(_source, "", null, new[] { (_source, first) });
            Assert.That(rows.Where(row => row.IsInherited).Select(row => row.AssetGuid),
                Is.EqualTo(new[] { other, last }));
            foreach (var row in rows.Where(row => row.IsInherited))
            {
                Assert.That(query.ContainsIdentity(_source, row.AssetGuid, first), Is.True);
                Assert.That(query.ContainsIdentity(_source, row.AssetGuid, second), Is.False);
                Assert.That(query.ContainsIdentity(_destination, row.AssetGuid, first), Is.False);
                Assert.That(query.ReadSource(row).AssetGuid, Is.EqualTo(first));
            }

            Register(last, _destination, "explicit");
            query = new ResourceWorkbenchQuery(_settings);
            Assert.That(query.ContainsIdentity(_source, last, first), Is.False);
            Assert.That(query.ContainsIdentity(_source, other, first), Is.True);
            Assert.That(query.ContainsIdentity(_destination, last, null), Is.True);
        }

        [Test]
        public void FolderMembersAreReadOnlyAndProjectedAddressesIncludeInheritedMembers()
        {
            Assert.That(AssetDatabase.CreateFolder(_assetFolder, "Folder"), Has.Length.EqualTo(32));
            var folderPath = _assetFolder + "/Folder";
            var folder = AssetDatabase.AssetPathToGUID(folderPath);
            var inherited = Asset("inherited", folderPath);
            var outside = Asset("outside");
            Register(folder, _source, "old-folder");
            Register(outside, _destination, "new-folder/inherited.txt");
            AssetDatabase.SaveAssetIfDirty(_source);
            AssetDatabase.SaveAssetIfDirty(_destination);
            var groupJson = EditorJsonUtility.ToJson(_source);
            var groupBytes = File.ReadAllBytes(AssetDatabase.GetAssetPath(_source));
            var rename = new ResourceEntryEdits.Edit { Addresses = Addresses((folder, "new-folder")) };

            var renamed = Capture(folder).Preview(rename);
            Assert.That(renamed.IsInConflict(folder), Is.True);
            Assert.That(renamed.Conflicts.Values.Single().First.Guid, Is.EqualTo(inherited));
            Assert.That(renamed.Errors.Single(),
                Does.Contain("new-folder/inherited.txt").And.Contain("outside.txt"));
            Assert.That(Capture(inherited).Preview(new ResourceEntryEdits.Edit { TargetGroup = _destination }).Errors.Single(),
                Does.Contain("继承").And.Contain("Folder"));
            Assert.That(_source.GetAssetEntry(inherited), Is.Null);
            Assert.That(_source.GetAssetEntry(folder).address, Is.EqualTo("old-folder"));
            Assert.That(EditorJsonUtility.ToJson(_source), Is.EqualTo(groupJson));
            Assert.That(EditorUtility.IsDirty(_source), Is.False);
            Assert.That(File.ReadAllBytes(AssetDatabase.GetAssetPath(_source)), Is.EqualTo(groupBytes));

            Register(inherited, _destination, "explicit/inherited");
            _destination.GetAssetEntry(outside).SetAddress("old-folder/inherited.txt");
            var removal = new ResourceEntryEdits.Edit { Remove = true };
            Assert.That(Capture(inherited).Preview(removal).Errors.Single(),
                Does.Contain("old-folder/inherited.txt").And.Contain("outside.txt"));
            Assert.That(_destination.GetAssetEntry(inherited), Is.Not.Null);
        }

        [TestCase("address", true)]
        [TestCase("guid", true)]
        [TestCase("label", true)]
        [TestCase("scene-label", false)]
        [TestCase("scene-address", true)]
        [TestCase("folder-child", true)]
#if YL_ADDRESSABLES_5
        [TestCase("folder-key", true)]
        [TestCase("hidden-child", false)]
#endif
        public void PreviewAndBuildAgree(string source, bool conflicts)
        {
            _settings.DisableCatalogUpdateOnStartup = true;
            var first = Asset("first");
            var key = "published";
            if (source.StartsWith("scene-", StringComparison.Ordinal))
            {
                var path = _assetFolder + "/Sample.unity";
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                try
                {
                    Assert.That(EditorSceneManager.SaveScene(scene, path), Is.True);
                }
                finally
                {
                    EditorSceneManager.CloseScene(scene, true);
                }
                first = AssetDatabase.AssetPathToGUID(path);
            }
            if (source is "folder-child" or "folder-key" or "hidden-child")
            {
                first = AssetDatabase.CreateFolder(_assetFolder, "Published");
                Asset("member", _assetFolder + "/Published");
#if YL_ADDRESSABLES_5
                var schema = _source.GetSchema<BundledAssetGroupSchema>();
                schema.IncludeFolderKeysInCatalog = true;
                schema.IncludeAddressesForFolderChildren = source != "hidden-child";
#endif
            }
            var label = source is "label" or "scene-label";
            Register(first, _source, label ? "different" : key);
            if (label)
            {
                _settings.AddLabel(key, postEvent: false);
                Assert.That(_source.GetAssetEntry(first).SetLabel(key, true, postEvent: false), Is.True);
            }
            if (source == "guid")
            {
                key = first;
            }
            if (source is "folder-child" or "hidden-child")
            {
                key += "/member.txt";
            }

            var second = Asset("second");
            Register(second, _destination, "before");
            Assert.That(ResourceAddressablesAuthoring.Validate(_settings), Is.Empty);
            var preview = Capture(second).Preview(new ResourceEntryEdits.Edit { Addresses = Addresses((second, key)) });
            Assert.That(_destination.GetAssetEntry(second).address, Is.EqualTo("before"));
            _destination.GetAssetEntry(second).SetAddress(key, false);
            var errors = ResourceAddressablesAuthoring.Validate(_settings);
            Assert.That(preview.Errors.Any(), Is.EqualTo(conflicts), string.Join("\n", preview.Errors));
            Assert.That(preview.IsInConflict(second), Is.EqualTo(conflicts), source);
            Assert.That(errors.Any(), Is.EqualTo(conflicts), string.Join("\n", errors));
            if (conflicts)
            {
                Assert.That(preview.Errors.Single(), Does.Contain(key));
                Assert.That(errors.Single(), Does.Contain(key));
            }
        }

        [Test]
        public void SharedTagsAreLegalAndOnlyEmittedKeysConflict()
        {
            var first = Asset("first");
            var second = Asset("second");
            Register(first, _source, "lookup");
            Register(second, _destination, "second");
            var tag = new ResourceEntryEdits.Edit { NewLabel = "shared", AddLabels = new[] { "shared" } };
            Assert.That(Capture(first, second).Apply(tag), Is.EqualTo(2));
            Assert.That(_source.GetAssetEntry(first).labels, Does.Contain("shared"));
            Assert.That(_destination.GetAssetEntry(second).labels, Does.Contain("shared"));

            tag = new ResourceEntryEdits.Edit { NewLabel = "lookup", AddLabels = new[] { "lookup" } };
            Assert.That(Capture(first).Apply(tag), Is.EqualTo(1));
            Assert.That(Capture(second).Preview(tag).Errors.Single(), Does.Contain("lookup"));
            _destination.GetSchema<BundledAssetGroupSchema>().IncludeLabelsInCatalog = false;
            Assert.That(Capture(second).Apply(tag), Is.EqualTo(1));
            Assert.That(_destination.GetAssetEntry(second).labels, Does.Contain("lookup"));
        }

        [Test]
        public void UnchangedEditKeepsOwnersCleanAndDoesNotNotifyTheOfficialSettings()
        {
            var guid = Asset("same");
            Register(guid, _source, "same");
            _settings.AddLabel("shared", postEvent: false);
            _source.GetAssetEntry(guid).SetLabel("shared", true, postEvent: false);
            AssetDatabase.SaveAssetIfDirty(_settings);
            AssetDatabase.SaveAssetIfDirty(_source);
            var edit = new ResourceEntryEdits.Edit
            {
                TargetGroup = _source,
                Addresses = Addresses((guid, "same")),
                NewLabel = "shared",
                AddLabels = new[] { "shared" }
            };

            var changes = 0;
            AddressableAssetSettings.OnModificationGlobal += OnModification;
            try
            {
                Assert.That(Capture(guid).Preview(edit).Rows.Single().Changed, Is.False);
                Assert.That(Capture(guid).Apply(edit), Is.Zero);
                Assert.That(changes, Is.Zero);
                Assert.That(EditorUtility.IsDirty(_settings), Is.False);
                Assert.That(EditorUtility.IsDirty(_source), Is.False);

                var removal = new ResourceEntryEdits.Edit { RemoveLabels = new[] { "shared" } };
                Assert.That(Capture(guid).Apply(removal), Is.EqualTo(1));
                Assert.That(changes, Is.EqualTo(1));
                Assert.That(_source.GetAssetEntry(guid).labels, Does.Not.Contain("shared"));
                Assert.That(_settings.GetLabels(), Does.Contain("shared"));
            }
            finally
            {
                AddressableAssetSettings.OnModificationGlobal -= OnModification;
            }

            void OnModification(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object data)
            {
                if (settings == _settings)
                {
                    changes++;
                }
            }
        }

        [UnityTest]
        public IEnumerator AddDialogCollectsOnlyMatchingMainAssetsFromFolders()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var selection = Selection.objects;
            ResourceWorkbenchWindow window = null;
            try
            {
                var folder = AssetDatabase.CreateFolder(_assetFolder, "Nested");
                var direct = Asset("direct");
                var nested = Asset("nested", _assetFolder + "/Nested");
                var other = _assetFolder + "/other.asset";
                AssetDatabase.CreateAsset(new Texture2D(4, 4), other);
                Selection.activeObject = _source;
                ResourceWorkbenchAssetsMenu.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var root = window.rootVisualElement;
                yield return WaitForDialogLayout(() => root.Q("workbench-shell")?.panel != null, "workbench panel");

                var query = new ResourceWorkbenchQuery(_settings);
                var dialog = ResourceEntryEditView.Create(_settings, ResourceEntryEditView.Operation.Add, null,
                    query.Groups.Where(group => group.CanEdit).ToArray(), query.Labels, _destination,
                    new[] { AssetDatabase.LoadMainAssetAtPath(_assetFolder) },
                    (changed, group) => Assert.That(changed, Is.EquivalentTo(new[] { direct, nested })), () => { });
                root.Q("workbench-shell").Add(ResourceWorkbenchAuthoringView.CreateModal(dialog, () => { }));
                var apply = dialog.Q<Button>("workbench-apply-edit");
                var preview = dialog.Q<ListView>("workbench-edit-changes");
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "original folder registration");
                var mode = dialog.Q<YLEditorMenu.SelectField<CollectionMode>>("workbench-add-collection");
                Assert.That(mode, Is.Not.Null, "The Add dialog must offer a folder expansion mode.");
                var depth = dialog.Q<IntegerField>("workbench-add-depth");
                Assert.That(depth, Is.Not.Null, "The Add dialog must allow selecting an exact folder depth.");
                Assert.That(depth.value, Is.EqualTo(1));
                Assert.That(depth.parent.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(mode.value, Is.EqualTo(CollectionMode.KeepFolders));
                mode.value = CollectionMode.DirectFolders;
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "direct subfolders");
                Assert.That(preview.itemsSource.Cast<string>().Single(), Does.StartWith(AssetDatabase.GUIDToAssetPath(folder) + "\n"));
                mode.value = CollectionMode.FoldersAtDepth;
                Assert.That(depth.parent.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(depth.tooltip, Does.Contain("直接子文件夹").And.Contain("第 1 层"));
                Assert.That(depth.parent.Q(className: "yl-depth-hint"), Is.Null);
                var relative = dialog.Q<YLEditorMenu.SelectField<AddressRule>>("workbench-add-address-mode");
                relative.value = AddressRule.Relative;
                Assert.That(dialog.Q("workbench-keep-extension").style.display.value, Is.EqualTo(DisplayStyle.None));
                depth.value = -1;
                Assert.That(depth.value, Is.EqualTo(1));
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy && depth.layout.width > 0, "first depth");
                window.Focus();
                depth.Focus();
                yield return WaitForDialogLayout(() => HasFocus(depth), "delayed folder depth");
                depth.SelectAll();
                SendEditKey(window, KeyCode.None, '2');
                Assert.That(depth.value, Is.EqualTo(1), "层级的文字输入应等待确认。");
                SendEditKey(window, KeyCode.Return, '\n');
                SendEditKey(window, KeyCode.Return, '\n', EventType.KeyUp);
                yield return WaitForDialogLayout(() => depth.value == 2, "accepted folder depth");
                Assert.That(_destination.entries, Is.Empty, "目录层级回车仅完成字段输入。");
                yield return WaitForDialogLayout(() => dialog.Query<Label>().ToList()
                    .Any(label => label.text?.Contains("没有第 2 层文件夹") == true), "no matching folders");
                Assert.That(apply.enabledInHierarchy, Is.False);
                var shop = AssetDatabase.CreateFolder(_assetFolder + "/Nested", "Shop");
                PressEditButton(dialog.Q<Button>("workbench-add-rescan"));
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "second-level folder");
                Assert.That(preview.itemsSource.Cast<string>().Single(), Does.Contain("Nested/Shop"));
                AssetDatabase.CreateFolder(_assetFolder + "/Nested", "Login");
                PressEditButton(apply);
                Assert.That(_destination.entries, Is.Empty);
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "rechecked folders");
                Assert.That(preview.itemsSource.Count, Is.EqualTo(2));
                Assert.That(_settings.FindAssetEntry(shop), Is.Null);
                mode.value = CollectionMode.DirectAssets;
                var filter = dialog.Q<YLEditorMenu.SelectField<Filter>>("workbench-add-type");
                filter.value = Filter.TextAsset;
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "top-level main assets");
                Assert.That(preview.itemsSource.Cast<string>().Single(), Does.Contain("/direct.txt"));
                mode.value = CollectionMode.RecursiveAssets;
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "recursive TextAssets");
                Assert.That(preview.itemsSource.Count, Is.EqualTo(2));
                Assert.That(_destination.entries, Is.Empty);
                PressEditButton(apply);
                Assert.That(_destination.entries.Select(entry => entry.guid), Is.EquivalentTo(new[] { direct, nested }));
                Assert.That(_settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(other)), Is.Null);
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

        [UnityTest]
        public IEnumerator CollectionPreviewBoundsErrorsAndExplainsEmptyFilters()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var selection = Selection.objects;
            ResourceWorkbenchWindow window = null;
            try
            {
                AssetDatabase.CreateFolder(_assetFolder, "Nested");
                for (var i = 0; i < 12; i++)
                {
                    Asset($"Panel{i}");
                    Asset($"Panel{i}", _assetFolder + "/Nested");
                }

                Selection.activeObject = _source;
                ResourceWorkbenchAssetsMenu.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var root = window.rootVisualElement;
                yield return WaitForDialogLayout(() => root.Q("workbench-shell")?.panel != null, "workbench panel");
                var query = new ResourceWorkbenchQuery(_settings);
                var dialog = ResourceEntryEditView.Create(_settings, ResourceEntryEditView.Operation.Add, null,
                    query.Groups.Where(group => group.CanEdit).ToArray(), query.Labels, _destination,
                    new[] { AssetDatabase.LoadMainAssetAtPath(_assetFolder) },
                    (_, _) => Assert.Fail("Invalid previews cannot be submitted."), () => { });
                root.Q("workbench-shell").Add(ResourceWorkbenchAuthoringView.CreateModal(dialog, () => { }));
                var apply = dialog.Q<Button>("workbench-apply-edit");
                var preview = dialog.Q<ListView>("workbench-edit-changes");
                var messages = dialog.Q("workbench-edit-messages");
                var mode = dialog.Q<YLEditorMenu.SelectField<CollectionMode>>("workbench-add-collection");
                var filter = dialog.Q<YLEditorMenu.SelectField<Filter>>("workbench-add-type");
                var address = dialog.Q<YLEditorMenu.SelectField<AddressRule>>("workbench-add-address-mode");
                mode.value = CollectionMode.RecursiveAssets;
                address.value = AddressRule.Filename;
                yield return WaitForDialogLayout(() => preview.itemsSource?.Count == 24, "conflicting filenames");
                Assert.That(messages.Query<Label>(className: "yl-error").ToList(), Has.Count.EqualTo(8));
                Assert.That(messages.Q<Label>("workbench-collection-summary").text, Does.Contain("问题 12"));
                var problem = dialog.Q<Button>("workbench-edit-problem");
                Assert.That(problem, Is.Not.Null);
                Assert.That(problem.text, Does.Contain("12"));
                var firstIssue = messages.Q<Label>(className: "yl-error");
                Assert.That(messages.Query<Button>("workbench-conflict-asset").ToList(), Has.Count.EqualTo(16));
                Assert.That(messages.Query<Label>().ToList().Any(item => item.text.Contains("同批")), Is.True);
                PressEditButton(problem);
                yield return WaitForDialogLayout(() => HasFocus(firstIssue) &&
                    dialog.Q<ScrollView>("workbench-edit-scroll").contentViewport.worldBound.Contains(firstIssue.worldBound.center),
                    "visible conflict key");
                var viewport = dialog.Q<ScrollView>("workbench-edit-scroll").contentViewport;
                var owners = messages.Query<Button>("workbench-conflict-asset").ToList().Take(2);
                yield return WaitForDialogLayout(() => owners.All(button => viewport.worldBound.Contains(button.worldBound.center)),
                    "both publishers of the first conflict");
                Assert.That(apply.enabledInHierarchy, Is.False);

                filter.value = Filter.Prefab;
                yield return WaitForDialogLayout(() => preview.itemsSource == null, "empty Prefab filter");
                var summary = messages.Q<Label>("workbench-collection-summary");
                Assert.That(summary, Is.Not.Null, "The scan summary must remain visible for an empty filter.");
                Assert.That(summary.text, Does.Contain("扫描 24").And.Contain("已过滤 24"));
                Assert.That(messages.Query<Label>().ToList().Select(label => label.text),
                    Has.Some.Contains("类型不符").And.Some.Contains("Prefab"));
                Assert.That(apply.enabledInHierarchy, Is.False);
                Assert.That(_destination.entries, Is.Empty);

                filter.value = Filter.TextAsset;
                address.value = AddressRule.Relative;
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "distinct relative addresses");
                Assert.That(problem.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(messages.Q<Button>("workbench-conflict-asset"), Is.Null);
                // 保持来源不变，令其他分组在预览之后占用这些地址。
                for (var i = 0; i < 12; i++)
                {
                    Register(Asset($"Other{i}", _root), _source, $"Panel{i}");
                }
                PressEditButton(apply);
                yield return WaitForDialogLayout(() => messages.Q<Label>("workbench-collection-summary")?.text
                    .Contains("问题 12") == true, "rejected stale collection");
                var conflicts = messages.Query<Label>().ToList().Where(label => label.text.Contains("资源目录键")).ToArray();
                Assert.That(conflicts, Has.Length.EqualTo(8));
                Assert.That(conflicts.Select(label => label.text), Has.None.Contains("\n"));
                Assert.That(messages.Query<Label>().ToList().Any(item => item.text.Contains("已占用")), Is.True);
                Assert.That(apply.enabledInHierarchy, Is.False);
                Assert.That(_destination.entries, Is.Empty);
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
        public void RecursiveCollectionFiltersEditorSourcesAndDeduplicatesOverlappingRoots()
        {
            var root = AssetDatabase.AssetPathToGUID(_assetFolder);
            var subFolder = AssetDatabase.CreateFolder(_assetFolder, "Nested");
            var single = Asset("entry", _assetFolder + "/Nested");
            var later = Asset("other");
            AssetDatabase.CreateFolder(_assetFolder, "Editor");
            Asset("editor-only", _assetFolder + "/Editor");
            var path = _assetFolder + "/picture.png";
            var image = new Texture2D(8, 8);
            try
            {
                File.WriteAllBytes(path, image.EncodeToPNG());
            }
            finally
            {
                Object.DestroyImmediate(image);
            }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.SaveAndReimport();

            var sources = new[] { subFolder, root, single };
            var result = ResourceEntryCollector.Collect(sources, ResourceEntryCollector.Mode.RecursiveAssets,
                ResourceEntryCollector.Filter.TextAsset);
            Assert.That(result.Items.Select(item => item.Guid), Is.EqualTo(new[] { single, later }));
            var sprites = ResourceEntryCollector.Collect(sources, ResourceEntryCollector.Mode.RecursiveAssets,
                ResourceEntryCollector.Filter.Sprite);
            Assert.That(sprites.Items.Single().Guid, Is.EqualTo(AssetDatabase.AssetPathToGUID(path)));
            Assert.That(sprites.Items.Single().Path, Is.EqualTo(path));
            Assert.That(_source.entries, Is.Empty);
            Assert.That(_destination.entries, Is.Empty);
        }

        [UnityTest]
        public IEnumerator CollectionShowsOnlyRelevantCountsAndKeepsFullSourcePathsAccessible()
        {
            yield return ShowCollectionPreview(CheckSummary);

            IEnumerator CheckSummary(VisualElement dialog)
            {
                var summary = dialog.Q<Label>("workbench-collection-summary");
                Assert.That(summary.text, Is.EqualTo("新增 1 项"));
                Assert.That(summary.tooltip, Does.Contain("扫描 1"));
                var packing = dialog.Q<Label>("workbench-packing-summary");
                Assert.That(packing.text, Does.Contain("预计").And.Not.Contain("正式构建"));
                Assert.That(packing.tooltip, Does.Contain("正式构建"));
                var list = dialog.Q<ListView>("workbench-edit-changes");
                string path = _assetFolder + "/new.txt";
                Assert.That(list.itemsSource.Cast<string>().Single(), Is.EqualTo(path + "\n新增 · 使用资产路径"));
                yield return WaitForDialogLayout(() => list.Q(className: "yl-change-preview") != null, "first change");
                var row = list.Q(className: "yl-change-preview");
                Assert.That(row.Q<Label>().text, Is.EqualTo("new.txt"));
                Assert.That(row.Q<Label>().tooltip, Is.EqualTo(path));
                PressEditButton(dialog.Q<Button>("workbench-preview-packing"));
                yield return WaitForDialogLayout(() => list.Query<Label>().ToList().Any(item => item.text.Contains("包")),
                    "packing preview");
                Assert.That(list.Q(className: "yl-change-preview").Q<Label>().tooltip, Is.EqualTo(path));
            }
        }

        [UnityTest]
        public IEnumerator PackingSummaryDistinguishesRegisteredSkipsFromEnabledScenes()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var scene = _assetFolder + "/Installed.unity";
            Assert.That(AssetDatabase.CopyAsset(ResourceAddressablesTestContent.Root + "/OwnedScene.unity", scene), Is.True);
            var original = EditorBuildSettings.scenes;
            try
            {
                EditorBuildSettings.scenes = original.Append(new EditorBuildSettingsScene(scene, true)).ToArray();
                Register(Asset("existing"), _source, "original");
                yield return ShowCollectionPreview(CheckSummary);
            }
            finally
            {
                EditorBuildSettings.scenes = original;
            }

            IEnumerator CheckSummary(VisualElement dialog)
            {
                Assert.That(dialog.Q<Label>("workbench-collection-summary").text, Does.Contain("跳过 2"));
                PressEditButton(dialog.Q<Button>("workbench-preview-packing"));
                var rows = dialog.Q<ListView>("workbench-edit-changes").itemsSource.Cast<string>();
                Assert.That(rows.Count(row => row.Contains("跳过")), Is.EqualTo(2));
                Assert.That(dialog.Q<Label>("workbench-packing-summary").text, Does.Contain("跳过 1 项已登记"));
                yield break;
            }
        }

        [UnityTest]
        public IEnumerator TargetLabelWarningIgnoresSkippedRegistrations()
        {
            var existing = Asset("existing");
            Register(existing, _source, "original");
            _settings.AddLabel("Chapter");
            Assert.That(_source.GetAssetEntry(existing).SetLabel("Chapter", true), Is.True);
            yield return ShowCollectionPreview(CheckLabel);

            IEnumerator CheckLabel(VisualElement dialog)
            {
                var policy = dialog.Q<Label>("workbench-target-policy");
                Assert.That(policy.text, Does.Not.Contain("不发布标签"));
                dialog.Q<Toggle>("workbench-add-skip-registered").value = false;
                yield return WaitForDialogLayout(() => dialog.Q<Button>("workbench-apply-edit").enabledInHierarchy,
                    "move the labelled entry");
                Assert.That(policy.text, Does.Contain("不发布标签"));
            }
        }

        [UnityTest]
        public IEnumerator TargetLabelWarningIgnoresHiddenCollectionLabels()
        {
            _settings.AddLabel("Chapter");
            yield return ShowCollectionPreview(CheckLabel);

            IEnumerator CheckLabel(VisualElement dialog)
            {
                var policy = dialog.Q<Label>("workbench-target-policy");
                var apply = dialog.Q<Button>("workbench-apply-edit");
                var labels = dialog.Q<ListView>("workbench-edit-label-list");
                Toggle Chapter() => labels.Query<Toggle>().ToList().FirstOrDefault(toggle => toggle.text == "Chapter");
                yield return WaitForDialogLayout(() => Chapter() != null, "collection label");
                Chapter().value = true;
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "labelled files");
                Assert.That(policy.text, Does.Contain("不发布标签"));
                dialog.Q<YLEditorMenu.SelectField<CollectionMode>>("workbench-add-collection").value =
                    CollectionMode.KeepFolders;
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "unlabelled folder");
                Assert.That(policy.text, Does.Not.Contain("不发布标签"));
            }
        }

        [UnityTest]
        public IEnumerator AddDialogPreviewsCustomAddressAndChecksConflictsBeforeRegistering()
        {
            var first = Asset("LoginPanel");
            Register(Asset("other"), _source, "UI/Other");
            yield return ShowAddDialog(AssetDatabase.GUIDToAssetPath(first), CheckAddress,
                (changed, _) => Assert.That(changed, Is.EqualTo(new[] { first })));

            IEnumerator CheckAddress(VisualElement dialog)
            {
                var mode = dialog.Q<YLEditorMenu.SelectField<AddressRule>>("workbench-add-address-mode");
                var apply = dialog.Q<Button>("workbench-apply-edit");
                var changes = dialog.Q<ListView>("workbench-edit-changes");
                var custom = dialog.Q<TextField>("workbench-add-custom-address");
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "default asset path");
                Assert.That(mode.value, Is.EqualTo(AddressRule.FullPath));
                Assert.That(custom, Is.Not.Null);
                Assert.That(custom.style.display.value, Is.EqualTo(DisplayStyle.None));
                mode.value = mode.Choices.Last();
                Assert.That(custom.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(dialog.Q("workbench-keep-extension").style.display.value, Is.EqualTo(DisplayStyle.None));
                yield return WaitForDialogLayout(() => dialog.Q(className: "yl-error") != null, "empty custom address");
                Assert.That(apply.enabledInHierarchy, Is.False);
                custom.value = "UI/Other";
                yield return WaitForDialogLayout(() => dialog.Query<Label>(className: "yl-error").ToList()
                    .Any(label => label.text.Contains("UI/Other")), "conflicting key");
                Assert.That(apply.enabledInHierarchy, Is.False);
                Assert.That(_destination.entries, Is.Empty);
                custom.value = "UI/Login";
                mode.value = AddressRule.Filename;
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "filename without hidden custom input");
                Assert.That(changes.itemsSource.Cast<string>().Single(), Does.EndWith("新增 → LoginPanel"));
                mode.value = mode.Choices.Last();
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "restored custom address");
                Assert.That(changes.itemsSource.Cast<string>().Single(), Does.EndWith("新增 → UI/Login"));
                var picker = dialog.Q<ObjectField>("workbench-add-asset-picker");
                picker.value = AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(first));
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "same asset picked again");
                Assert.That(custom.value, Is.EqualTo("UI/Login"));
                PressEditButton(apply);
                Assert.That(_destination.GetAssetEntry(first).address, Is.EqualTo("UI/Login"));
                Undo.PerformUndo();
                Assert.That(_destination.GetAssetEntry(first), Is.Null);
            }
        }

        [UnityTest]
        public IEnumerator AddDialogDiscardsCustomAddressIfAnotherEditorRegistersTheAsset()
        {
            var login = Asset("Login");
            yield return ShowAddDialog(AssetDatabase.GUIDToAssetPath(login), CheckRegistration,
                (changed, _) => Assert.That(changed, Is.EqualTo(new[] { login })));

            IEnumerator CheckRegistration(VisualElement dialog)
            {
                var mode = dialog.Q<YLEditorMenu.SelectField<AddressRule>>("workbench-add-address-mode");
                var apply = dialog.Q<Button>("workbench-apply-edit");
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "new entry");
                mode.value = mode.Choices.Last();
                var custom = dialog.Q<TextField>("workbench-add-custom-address");
                Assert.That(custom, Is.Not.Null);
                custom.value = "UI/Login";
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "custom address");
                Register(login, _source, "already/registered");
                PressEditButton(apply);
                Assert.That(_destination.entries, Is.Empty);
                // 此时应用按钮已失焦。明确向地址规则发送选择事件，在下一次预览前打开菜单。
                using (var open = NavigationSubmitEvent.GetPooled())
                {
                    open.target = mode;
                    mode.SendEvent(open);
                }
                var menu = dialog.panel.visualTree.Q("workbench-menu");
                Assert.That(menu, Is.Not.Null);
                var stale = menu.Query(className: "yl-workbench-menu-row").ToList().Last();
                Assert.That(stale.Q<Label>(className: "yl-workbench-menu-caption").text, Is.EqualTo("自定义"));
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "updated move preview");
                Assert.That(mode.Choices, Is.EqualTo(new[] { AddressRule.FullPath, AddressRule.Filename }));
                Assert.That(custom.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(stale.panel, Is.SameAs(dialog.panel));
                ResourceWorkbenchViewTests.SendPointerClick(stale, 0);
                yield return WaitForDialogLayout(() => menu.panel == null, "close stale address menu");
                yield return null;
                Assert.That(mode.value, Is.EqualTo(AddressRule.FullPath));
                PressEditButton(apply);
                Assert.That(_destination.GetAssetEntry(login).address, Is.EqualTo("already/registered"));
            }
        }

        [UnityTest]
        public IEnumerator AddDialogKeepsThePickerAvailableAndDistinguishesEqualFilenamesByParent()
        {
            var login = CreateIcon("登录");
            var shop = CreateIcon("商店");
            yield return ShowAddDialog(login, CheckSources, (_, _) => Assert.Fail("Browsing must not register assets."));

            string CreateIcon(string parent)
            {
                AssetDatabase.CreateFolder(_assetFolder, parent);
                AssetDatabase.CreateFolder(_assetFolder + "/" + parent, "Icons");
                return AssetDatabase.GUIDToAssetPath(Asset("Icon", $"{_assetFolder}/{parent}/Icons"));
            }

            IEnumerator CheckSources(VisualElement dialog)
            {
                var picker = dialog.Q<ObjectField>("workbench-add-asset-picker");
                var sources = dialog.Q<ListView>("workbench-add-sources");
                picker.value = AssetDatabase.LoadMainAssetAtPath(shop);
                picker.value = AssetDatabase.LoadMainAssetAtPath(login);
                yield return WaitForDialogLayout(() => sources.itemsSource.Count == 2 &&
                    sources.GetRootElementForIndex(1) != null, "two distinct paths");
                Assert.That(picker.value, Is.Null);
                Assert.That(picker.label, Is.EqualTo("已选 2 项"));
                var prompt = picker.Q<Label>("workbench-source-prompt");
                Assert.That(prompt.text, Is.EqualTo("继续添加…"));
                Assert.That(prompt.pickingMode, Is.EqualTo(PickingMode.Ignore));
                var display = picker.Q(className: "unity-object-field-display");
                var selector = picker.Q(className: "unity-object-field__selector");
                Assert.That(display.visible && selector.visible, Is.True);
                Assert.That(selector.worldBound.center.y, Is.EqualTo(display.worldBound.center.y).Within(1));
                Assert.That(selector.worldBound.height, Is.GreaterThanOrEqualTo(display.worldBound.height - 1));
                Assert.That(selector.worldBound.width, Is.GreaterThanOrEqualTo(20));
                Assert.That(selector.panel.Pick(selector.worldBound.center), Is.SameAs(selector));
                Assert.That(display.Query<Image>().ToList().Any(image => image.image && image.visible &&
                    image.resolvedStyle.display != DisplayStyle.None && image.worldBound.Overlaps(prompt.worldBound)), Is.False);
                var first = sources.GetRootElementForIndex(0).Q<Label>("workbench-source-name");
                var second = sources.GetRootElementForIndex(1).Q<Label>("workbench-source-name");
                Assert.That(first.text, Is.EqualTo("Icon.txt"));
                Assert.That(second.text, Is.EqualTo(first.text));
                var loginParent = sources.GetRootElementForIndex(0).Q<Label>("workbench-source-folder");
                var shopParent = sources.GetRootElementForIndex(1).Q<Label>("workbench-source-folder");
                Assert.That(loginParent.text, Is.EqualTo("登录/Icons"));
                Assert.That(shopParent.text, Is.EqualTo("商店/Icons"));
                yield return WaitForDialogLayout(() => loginParent.layout.width > 0 && shopParent.layout.width > 0, "parents");
                Assert.That(loginParent.worldBound.xMin, Is.EqualTo(shopParent.worldBound.xMin).Within(1));
                Assert.That(first.tooltip, Is.EqualTo(login));
                Assert.That(second.tooltip, Is.EqualTo(shop));
                PressEditButton(sources.GetRootElementForIndex(0).Q<Button>("workbench-remove-source"));
                yield return WaitForDialogLayout(() => sources.itemsSource.Count == 1 &&
                    sources.GetRootElementForIndex(0)?.Q<Label>("workbench-source-name")?.tooltip == shop, "one source");
                Assert.That(picker.label, Is.EqualTo("已选 1 项"));
                Assert.That(sources.GetRootElementForIndex(0).Q<Label>("workbench-source-name").text, Is.EqualTo("Icon.txt"));
                Assert.That(_destination.entries, Is.Empty);
            }
        }

        [UnityTest]
        public IEnumerator EqualSubAssetNamesShowTheirOwnMainFilesWithoutRegisteringEitherOwner()
        {
            var first = CreateChild("Login");
            var second = CreateChild("Shop");
            yield return ShowAddDialog(AssetDatabase.GetAssetPath(first), CheckSources,
                (_, _) => Assert.Fail("Choosing a main asset must not commit the preview."));

            Object CreateChild(string folder)
            {
                AssetDatabase.CreateFolder(_assetFolder, folder);
                var path = $"{_assetFolder}/{folder}/Icons.asset";
                var main = new TextAsset("main") { name = "Icons" };
                AssetDatabase.CreateAsset(main, path);
                AssetDatabase.AddObjectToAsset(new TextAsset("child") { name = "Small" }, main);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                return AssetDatabase.LoadAllAssetsAtPath(path).Single(AssetDatabase.IsSubAsset);
            }

            IEnumerator CheckSources(VisualElement dialog)
            {
                var picker = dialog.Q<ObjectField>("workbench-add-asset-picker");
                var sources = dialog.Q<ListView>("workbench-add-sources");
                var apply = dialog.Q<Button>("workbench-apply-edit");
                yield return WaitForDialogLayout(() => sources.GetRootElementForIndex(0) != null && apply.enabledInHierarchy,
                    "original parent");
                PressEditButton(sources.GetRootElementForIndex(0).Q<Button>("workbench-remove-source"));
                picker.value = first;
                picker.value = second;
                yield return WaitForDialogLayout(() => sources.GetRootElementForIndex(1) != null &&
                    dialog.Q<Label>(className: "yl-error") != null, "two skipped sub-assets");
                Assert.That(apply.enabledInHierarchy, Is.False);
                for (int index = 0; index < 2; index++)
                {
                    var item = sources.GetRootElementForIndex(index);
                    var location = item.Q<Label>("workbench-source-folder");
                    Assert.That(location.text, Is.EqualTo(index == 0 ? "Login/Icons.asset" : "Shop/Icons.asset"));
                    Assert.That(location.tooltip, Is.EqualTo(AssetDatabase.GetAssetPath(index == 0 ? first : second)));
                }
                var chooseShop = sources.GetRootElementForIndex(1).Query<Button>().ToList()
                    .Single(button => button.text == "选用主资产");
                PressEditButton(chooseShop);
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "explicit main asset");
                var preview = dialog.Q<ListView>("workbench-edit-changes").itemsSource.Cast<string>().Single();
                Assert.That(preview, Does.StartWith(AssetDatabase.GetAssetPath(second)));
                Assert.That(_destination.entries, Is.Empty);
            }
        }

        [UnityTest]
        public IEnumerator SingleAddressDraftBelongsToItsOriginalSourceAndRespectsAnExplicitNewRule()
        {
            var first = Asset("Login");
            var second = Asset("Shop");
            yield return ShowAddDialog(AssetDatabase.GUIDToAssetPath(first), CheckDraft,
                (_, _) => Assert.Fail("Browsing address rules must not apply the dialog."));

            IEnumerator CheckDraft(VisualElement dialog)
            {
                var mode = dialog.Q<YLEditorMenu.SelectField<AddressRule>>("workbench-add-address-mode");
                var field = dialog.Q<TextField>("workbench-add-custom-address");
                var picker = dialog.Q<ObjectField>("workbench-add-asset-picker");
                var sources = dialog.Q<ListView>("workbench-add-sources");
                var apply = dialog.Q<Button>("workbench-apply-edit");
                var preview = dialog.Q<ListView>("workbench-edit-changes");
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "first source");
                mode.value = AddressRule.Custom;
                field.value = "UI/Original";
                yield return Add(second);
                Assert.That(preview.itemsSource.Cast<string>(), Has.None.Contains("UI/Original"));
                yield return Remove(1);
                Assert.That(mode.value, Is.EqualTo(AddressRule.Custom));
                Assert.That(field.value, Is.EqualTo("UI/Original"));
                Assert.That(preview.itemsSource.Cast<string>().Single(), Does.EndWith("新增 → UI/Original"));

                yield return Add(second);
                mode.value = AddressRule.Filename;
                yield return Remove(1);
                Assert.That(mode.value, Is.EqualTo(AddressRule.Filename));
                Assert.That(preview.itemsSource.Cast<string>().Single(), Does.EndWith("新增 → Login"));

                mode.value = AddressRule.Custom;
                field.value = "UI/Changed";
                yield return Add(second);
                yield return Remove(0);
                Assert.That(mode.value, Is.EqualTo(AddressRule.FullPath));
                Assert.That(field.value, Is.Empty);
                yield return Add(first);
                yield return Remove(0);
                Assert.That(mode.value, Is.EqualTo(AddressRule.FullPath));
                Assert.That(field.value, Is.Empty, "重新添加已移除的原资产不能复活旧草稿。");
                Assert.That(_destination.entries, Is.Empty);

                IEnumerator Add(string guid)
                {
                    picker.value = AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(guid));
                    yield return WaitForDialogLayout(() => sources.GetRootElementForIndex(1) != null &&
                        sources.itemsSource.Count == 2 && apply.enabledInHierarchy, "batch preview");
                    Assert.That(mode.Choices, Has.No.Member(AddressRule.Custom));
                }

                IEnumerator Remove(int index)
                {
                    var row = sources.GetRootElementForIndex(index);
                    PressEditButton(row.Q<Button>("workbench-remove-source"));
                    yield return WaitForDialogLayout(() => sources.itemsSource.Count == 1 &&
                        apply.enabledInHierarchy, "single source preview");
                }
            }
        }

        [UnityTest]
        public IEnumerator ReplacingAnAddSourceAtTheSamePathNeverAppliesTheOldAddress()
        {
            var first = Asset("Login");
            var path = AssetDatabase.GUIDToAssetPath(first);
            yield return ShowAddDialog(path, CheckReplacement, (_, _) => Assert.Fail("The previous asset was removed."));

            IEnumerator CheckReplacement(VisualElement dialog)
            {
                var mode = dialog.Q<YLEditorMenu.SelectField<AddressRule>>("workbench-add-address-mode");
                var custom = dialog.Q<TextField>("workbench-add-custom-address");
                var apply = dialog.Q<Button>("workbench-apply-edit");
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "original source");
                mode.value = AddressRule.Custom;
                custom.value = "UI/Original";
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "custom preview");
                // Unity 有时会为刚删除又重建的同路径文件恢复原 GUID，先导入独立资产再替换。
                var replacement = Asset("Replacement");
                Assert.That(replacement, Is.Not.EqualTo(first));
                Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
                Assert.That(AssetDatabase.MoveAsset(AssetDatabase.GUIDToAssetPath(replacement), path), Is.Empty);
                Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(replacement));
                PressEditButton(apply);
                Assert.That(_destination.entries, Is.Empty);
                dialog.Q<ObjectField>("workbench-add-asset-picker").value = AssetDatabase.LoadMainAssetAtPath(path);
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "new asset preview");
                Assert.That(mode.value, Is.EqualTo(AddressRule.FullPath));
                Assert.That(custom.value, Is.Empty);
                Assert.That(_settings.FindAssetEntry(replacement), Is.Null);
            }
        }

        [UnityTest]
        public IEnumerator AddingMultipleAssetsRequiresASeparateConfirmationAfterPrefixReturn() =>
            CheckPrefixReturn(expandedFolder: false);

        [UnityTest]
        public IEnumerator ExpandingOneFolderRequiresASeparateConfirmationAfterPrefixReturn() =>
            CheckPrefixReturn(expandedFolder: true);

        private IEnumerator CheckPrefixReturn(bool expandedFolder)
        {
            var login = Asset("Login");
            var shop = Asset("Shop");
            var path = expandedFolder ? _assetFolder : AssetDatabase.GUIDToAssetPath(login);
            var expected = new[] { login, shop };
            int commits = 0;
            foreach (var pending in new[] { true, false })
            {
                foreach (var key in new[] { KeyCode.Return, KeyCode.KeypadEnter })
                {
                    commits = 0;
                    yield return ShowAddDialog(path, dialog => CheckKeys(dialog, key, pending), (changed, group) =>
                    {
                        commits++;
                        Assert.That(changed, Is.EquivalentTo(expected));
                        Assert.That(group, Is.SameAs(_destination));
                    });
                }
            }

            IEnumerator CheckKeys(VisualElement dialog, KeyCode key, bool pending)
            {
                var window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                window.rootVisualElement.style.width = 540;
                window.rootVisualElement.style.height = 360;
                window.Focus();
                if (expandedFolder)
                {
                    dialog.Q<YLEditorMenu.SelectField<CollectionMode>>("workbench-add-collection").value =
                        CollectionMode.RecursiveAssets;
                }
                else
                {
                    dialog.Q<ObjectField>("workbench-add-asset-picker").value =
                        AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(shop));
                }
                dialog.Q<YLEditorMenu.SelectField<AddressRule>>("workbench-add-address-mode").value =
                    AddressRule.Filename;
                var prefix = dialog.Q<TextField>("workbench-add-prefix");
                var apply = dialog.Q<Button>("workbench-apply-edit");
                var changes = dialog.Q<ListView>("workbench-edit-changes");
                prefix.value = "Before";
                yield return WaitForDialogLayout(() => prefix.layout.height > 0 && apply.enabledInHierarchy &&
                    changes.itemsSource?.Count == 2, "initial prefix preview");
                dialog.Q<ScrollView>("workbench-edit-scroll").ScrollTo(prefix);
                prefix.Focus();
                yield return WaitForDialogLayout(() => HasFocus(prefix), "prefix keyboard focus");
                prefix.value = "UI";
                Assert.That(apply.enabledInHierarchy, Is.False);
                if (!pending)
                {
                    yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "completed prefix preview");
                }

                SendEditKey(window, key, '\n');
                AssertNotApplied("KeyDown");
                Assert.That(apply.enabledInHierarchy, Is.True);
                Assert.That(HasFocus(apply), Is.True, $"焦点应转到确认按钮。{key}, pending={pending}");
                Assert.That(changes.itemsSource.Cast<string>(), Has.Some.EndsWith("新增 → UI/Login"));
                Assert.That(changes.itemsSource.Cast<string>(), Has.Some.EndsWith("新增 → UI/Shop"));
                SendEditKey(window, key, '\n');
                AssertNotApplied("repeat");
                PressEditButton(apply);
                AssertNotApplied("NavigationSubmit");
                var other = key == KeyCode.Return ? KeyCode.KeypadEnter : KeyCode.Return;
                SendEditKey(window, other, '\n');
                SendEditKey(window, other, '\n', EventType.KeyUp);
                SendEditKey(window, key, '\n');
                AssertNotApplied("overlapping keys");
                SendEditKey(window, key, '\n', EventType.KeyUp);
                yield return null;
                AssertNotApplied("KeyUp");
                var viewport = dialog.Q<ScrollView>("workbench-edit-scroll").contentViewport;
                yield return WaitForDialogLayout(() => changes.GetRootElementForIndex(0) is { } row &&
                    viewport.worldBound.Contains(row.worldBound.center), "first reviewed address before confirmation");
                Assert.That(dialog.worldBound.Contains(apply.worldBound.center), Is.True);
                Assert.That(HasFocus(apply), Is.True);

                Undo.IncrementCurrentGroup();
                SendEditKey(window, key, '\n');
                SendEditKey(window, key, '\n', EventType.KeyUp);
                Assert.That(commits, Is.EqualTo(1));
                Assert.That(_destination.GetAssetEntry(login).address, Is.EqualTo("UI/Login"));
                Assert.That(_destination.GetAssetEntry(shop).address, Is.EqualTo("UI/Shop"));
                Undo.PerformUndo();
                Assert.That(_destination.entries, Is.Empty);
                Assert.That(expected.Select(guid => _settings.FindAssetEntry(guid)), Is.All.Null);

                void AssertNotApplied(string step)
                {
                    string state = $"{step}，{key}，等待预览 {pending}";
                    Assert.That(commits, Is.Zero, state);
                    Assert.That(_destination.entries, Is.Empty, state);
                    Assert.That(expected.Select(guid => _settings.FindAssetEntry(guid)), Is.All.Null, state);
                }
            }
        }

        [UnityTest]
        public IEnumerator PrefixReturnWaitsForShiftedKeypadEnterToBeReleased() =>
            CheckOverlappingPrefixKeys(KeyCode.Return, KeyCode.KeypadEnter);

        [UnityTest]
        public IEnumerator PrefixKeypadEnterWaitsForShiftedReturnToBeReleased() =>
            CheckOverlappingPrefixKeys(KeyCode.KeypadEnter, KeyCode.Return);

        [UnityTest]
        public IEnumerator PrefixReviewTracksASecondReturnPressedOnTheBackdrop() =>
            CheckOverlappingPrefixKeys(KeyCode.Return, KeyCode.KeypadEnter, pressBackdrop: true);

        private IEnumerator CheckOverlappingPrefixKeys(KeyCode reviewKey, KeyCode heldKey, bool pressBackdrop = false)
        {
            var first = Asset("Login");
            var second = Asset("Shop");
            int commits = 0;
            yield return ShowAddDialog(AssetDatabase.GUIDToAssetPath(first), CheckKeys, (changed, group) =>
            {
                commits++;
                Assert.That(changed, Is.EquivalentTo(new[] { first, second }));
                Assert.That(group, Is.SameAs(_destination));
            });

            IEnumerator CheckKeys(VisualElement dialog)
            {
                var window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                window.rootVisualElement.style.width = 540;
                window.rootVisualElement.style.height = 360;
                window.Focus();
                dialog.Q<ObjectField>("workbench-add-asset-picker").value =
                    AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(second));
                var prefix = dialog.Q<TextField>("workbench-add-prefix");
                var confirm = dialog.Q<Button>("workbench-apply-edit");
                yield return WaitForDialogLayout(() => prefix.layout.height > 0 && confirm.enabledInHierarchy, "batch prefix");
                dialog.Q<ScrollView>("workbench-edit-scroll").ScrollTo(prefix);
                prefix.Focus();
                yield return WaitForDialogLayout(() => HasFocus(prefix), "prefix keyboard focus");
                SendEditKey(window, reviewKey, '\n');
                Assert.That(HasFocus(confirm), Is.True);
                Assert.That(commits, Is.Zero);
                if (pressBackdrop)
                {
                    var overlay = dialog.parent;
                    ResourceWorkbenchViewTests.SendPointerClick(overlay, 0);
                    Assert.That(overlay.focusController.focusedElement, Is.SameAs(overlay));
                }

                SendEditKey(window, KeyCode.LeftShift, '\0', modifiers: EventModifiers.Shift);
                SendEditKey(window, heldKey, '\n', modifiers: EventModifiers.Shift);
                SendEditKey(window, reviewKey, '\n', EventType.KeyUp, EventModifiers.Shift);
                if (pressBackdrop)
                {
                    SendEditKey(window, KeyCode.Tab, '\t', modifiers: EventModifiers.Shift);
                    SendEditKey(window, KeyCode.Tab, '\t', EventType.KeyUp, EventModifiers.Shift);
                }
                SendEditKey(window, KeyCode.LeftShift, '\0', EventType.KeyUp);
                Assert.That(HasFocus(confirm), Is.True);
                Assert.That(commits, Is.Zero);
                SendEditKey(window, heldKey, '\n');
                Assert.That(commits, Is.Zero, $"{heldKey} 尚未松开，放开 Shift 后的重复按键不能提交。");
                Assert.That(_destination.entries, Is.Empty);
                SendEditKey(window, heldKey, '\n', EventType.KeyUp);
                yield return null;
                Assert.That(commits, Is.Zero);
                Assert.That(HasFocus(confirm), Is.True);

                Undo.IncrementCurrentGroup();
                SendEditKey(window, heldKey, '\n');
                SendEditKey(window, heldKey, '\n', EventType.KeyUp);
                Assert.That(commits, Is.EqualTo(1));
                Assert.That(_destination.entries, Has.Count.EqualTo(2));
                Undo.PerformUndo();
                Assert.That(_destination.entries, Is.Empty);
            }
        }

        [UnityTest]
        public IEnumerator PrefixReturnExplainsWhenAllSourcesAreAlreadyInTheTargetGroup() =>
            CheckPrefixWithoutChanges(expandedFolder: false);

        [UnityTest]
        public IEnumerator PrefixReturnExplainsWhenCollectionSkipsEveryRegisteredAsset() =>
            CheckPrefixWithoutChanges(expandedFolder: true);

        private IEnumerator CheckPrefixWithoutChanges(bool expandedFolder)
        {
            var first = Asset("Login");
            var second = Asset("Shop");
            var originalGroup = expandedFolder ? _source : _destination;
            Register(first, originalGroup, "original/login");
            Register(second, originalGroup, "original/shop");
            var path = expandedFolder ? _assetFolder : AssetDatabase.GUIDToAssetPath(first);
            yield return ShowAddDialog(path, CheckReview, (_, _) => Assert.Fail("没有变化时不能提交。"));

            IEnumerator CheckReview(VisualElement dialog)
            {
                var window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                window.rootVisualElement.style.width = 540;
                window.rootVisualElement.style.height = 360;
                window.Focus();
                if (expandedFolder)
                {
                    dialog.Q<YLEditorMenu.SelectField<CollectionMode>>("workbench-add-collection").value =
                        CollectionMode.RecursiveAssets;
                }
                else
                {
                    dialog.Q<ObjectField>("workbench-add-asset-picker").value =
                        AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(second));
                }
                var prefix = dialog.Q<TextField>("workbench-add-prefix");
                var changes = dialog.Q<ListView>("workbench-edit-changes");
                var scroll = dialog.Q<ScrollView>("workbench-edit-scroll");
                yield return WaitForDialogLayout(() => prefix.layout.height > 0 && changes.itemsSource?.Count == 2,
                    "two registered assets");
                scroll.ScrollTo(prefix);
                prefix.Focus();
                yield return WaitForDialogLayout(() => HasFocus(prefix), "prefix keyboard focus");
                prefix.value = "UI";
                var key = expandedFolder ? KeyCode.KeypadEnter : KeyCode.Return;
                SendEditKey(window, key, '\n');
                SendEditKey(window, key, '\n', EventType.KeyUp);

                Assert.That(dialog.Q<Button>("workbench-apply-edit").enabledInHierarchy, Is.False);
                Assert.That(originalGroup.GetAssetEntry(first).address, Is.EqualTo("original/login"));
                Assert.That(originalGroup.GetAssetEntry(second).address, Is.EqualTo("original/shop"));
                if (expandedFolder)
                {
                    Assert.That(dialog.Q<Label>("workbench-collection-summary").text, Does.Contain("跳过 2"));
                    Assert.That(_destination.entries, Is.Empty);
                }
                var messages = dialog.Q("workbench-edit-messages");
                Assert.That(messages.Q<Label>(className: "yl-error"), Is.Null);
                var reason = messages.Query<Label>().ToList().Single(label => label.text == "没有需要应用的修改。");
                Assert.That(HasFocus(reason), Is.True, "前缀核对应定位到无变化说明。");
                Assert.That(reason.name, Is.EqualTo("workbench-edit-unchanged"));
                yield return WaitForDialogLayout(() => scroll.contentViewport.worldBound.Contains(reason.worldBound.center),
                    "visible explanation for an unchanged batch");
                yield return null;
                Assert.That(HasFocus(reason), Is.True, "预览布局完成后应保留说明焦点。");
                var problem = dialog.Q<Button>("workbench-edit-problem");
                Assert.That(problem.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(problem.text, Is.EqualTo("无变化 · 查看"));
                Assert.That(problem.ClassListContains("yl-no-match"), Is.True);
                Assert.That(problem.tooltip, Is.EqualTo(reason.text));
            }
        }

        [UnityTest]
        public IEnumerator ReleasingPrefixReturnInProjectAllowsTheNextConfirmation() =>
            VerifyReturnReleasedInProject(pressBackdrop: false);

        [UnityTest]
        public IEnumerator ReleasingPrefixReturnInProjectAfterPressingTheBackdropAllowsConfirmation() =>
            VerifyReturnReleasedInProject(pressBackdrop: true);

        private IEnumerator VerifyReturnReleasedInProject(bool pressBackdrop)
        {
            var first = Asset("Login");
            var second = Asset("Shop");
            int commits = 0;
            yield return ShowAddDialog(AssetDatabase.GUIDToAssetPath(first), CheckRelease, (changed, _) =>
            {
                Assert.That(changed, Is.EquivalentTo(new[] { first, second }));
                commits++;
            });

            IEnumerator CheckRelease(VisualElement dialog)
            {
                var window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var projectType = typeof(EditorWindow).Assembly.GetType("UnityEditor.ProjectBrowser");
                var existing = Resources.FindObjectsOfTypeAll(projectType);
                var project = EditorWindow.GetWindow(projectType);
                try
                {
                    window.Focus();
                    dialog.Q<ObjectField>("workbench-add-asset-picker").value =
                        AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(second));
                    var prefix = dialog.Q<TextField>("workbench-add-prefix");
                    var confirm = dialog.Q<Button>("workbench-apply-edit");
                    yield return WaitForDialogLayout(() => prefix.layout.height > 0 && confirm.enabledInHierarchy, "batch prefix");
                    prefix.Focus();
                    yield return WaitForDialogLayout(() => HasFocus(prefix), "prefix keyboard focus");
                    SendEditKey(window, KeyCode.Return, '\n');
                    Assert.That(HasFocus(confirm), Is.True);
                    if (pressBackdrop)
                    {
                        var overlay = dialog.parent;
                        ResourceWorkbenchViewTests.SendPointerClick(overlay, 0);
                        Assert.That(overlay.focusController.focusedElement, Is.SameAs(overlay));
                    }
                    project.ShowTab();
                    project.Focus();
                    bool shown = false;
                    project.rootVisualElement.schedule.Execute(() => shown = true);
                    yield return WaitForDialogLayout(() => shown && EditorWindow.focusedWindow == project, "Project window");
                    Assert.That(project.rootVisualElement.panel, Is.Not.SameAs(dialog.panel));
                    SendEditKey(project, KeyCode.Return, '\n', EventType.KeyUp);
                    window.Focus();
                    yield return WaitForDialogLayout(() => EditorWindow.focusedWindow == window, "return from Project");
                    Assert.That(commits, Is.Zero);
                    Assert.That(_destination.entries, Is.Empty);
                    Undo.IncrementCurrentGroup();
                    if (pressBackdrop)
                    {
                        ResourceWorkbenchViewTests.SendPointerClick(confirm, 0);
                    }
                    else
                    {
                        PressEditButton(confirm);
                    }
                    Assert.That(commits, Is.EqualTo(1));
                    Undo.PerformUndo();
                    Assert.That(_destination.entries, Is.Empty);
                }
                finally
                {
                    if (project && !existing.Contains(project))
                    {
                        project.Close();
                    }
                }
            }
        }

        [UnityTest]
        public IEnumerator AddDialogSwitchesToBatchPrefixWithoutRewritingRegisteredAddresses()
        {
            var first = Asset("Login");
            var second = Asset("Shop");
            var existing = Asset("Old");
            Register(existing, _source, "keep");
            yield return ShowAddDialog(AssetDatabase.GUIDToAssetPath(first), CheckPrefix,
                (changed, _) => Assert.That(changed, Is.EquivalentTo(new[] { first, second, existing })));

            IEnumerator CheckPrefix(VisualElement dialog)
            {
                var mode = dialog.Q<YLEditorMenu.SelectField<AddressRule>>("workbench-add-address-mode");
                var apply = dialog.Q<Button>("workbench-apply-edit");
                var prefix = dialog.Q<TextField>("workbench-add-prefix");
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "single asset");
                Assert.That(prefix.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                mode.value = mode.Choices.Last();
                dialog.Q<TextField>("workbench-add-custom-address").value = "single";
                var picker = dialog.Q<ObjectField>("workbench-add-asset-picker");
                picker.value = AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(second));
                picker.value = AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(existing));
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy && prefix.layout.height > 0, "batch prefix");
                Assert.That(mode.value, Is.EqualTo(AddressRule.FullPath));
                Assert.That(mode.Choices, Is.EqualTo(new[] { AddressRule.FullPath, AddressRule.Filename }));
                mode.value = AddressRule.Filename;
                prefix.value = "UI/../";
                yield return WaitForDialogLayout(() => dialog.Q(className: "yl-error") != null, "invalid prefix");
                Assert.That(apply.enabledInHierarchy, Is.False);
                prefix.value = "UI/";
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "batch preview");
                var keep = dialog.Q<Toggle>("workbench-keep-extension").Q(className: Toggle.checkmarkUssClassName);
                var prefixInput = prefix.Q(className: "unity-base-field__input");
                Assert.That(keep.worldBound.xMin, Is.EqualTo(prefixInput.worldBound.xMin).Within(1));
                var changes = dialog.Q<ListView>("workbench-edit-changes").itemsSource.Cast<string>();
                Assert.That(changes, Has.Some.EndsWith("新增 → UI/Login"));
                Assert.That(changes, Has.Some.EndsWith("新增 → UI/Shop"));
                PressEditButton(apply);
                Assert.That(_destination.GetAssetEntry(existing).address, Is.EqualTo("keep"));
                Assert.That(_destination.GetAssetEntry(first).address, Is.EqualTo("UI/Login"));
                Assert.That(_destination.GetAssetEntry(second).address, Is.EqualTo("UI/Shop"));
            }
        }

        private IEnumerator ShowCollectionPreview(Func<VisualElement, IEnumerator> check)
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            Asset("new");
            _destination.GetSchema<BundledAssetGroupSchema>().IncludeLabelsInCatalog = false;
            yield return ShowAddDialog(_assetFolder, CheckCollection, (_, _) => Assert.Fail("Preview must not commit."));
            Assert.That(_destination.entries, Is.Empty);

            IEnumerator CheckCollection(VisualElement dialog)
            {
                dialog.Q<YLEditorMenu.SelectField<CollectionMode>>("workbench-add-collection").value =
                    CollectionMode.RecursiveAssets;
                yield return WaitForDialogLayout(() => dialog.Q<Button>("workbench-apply-edit").enabledInHierarchy,
                    "recursive collection");
                yield return check(dialog);
            }
        }

        private IEnumerator ShowAddDialog(string path, Func<VisualElement, IEnumerator> check,
            Action<IReadOnlyList<string>, AddressableAssetGroup> applied)
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var selection = Selection.objects;
            ResourceWorkbenchWindow window = null;
            try
            {
                Selection.activeObject = _source;
                ResourceWorkbenchAssetsMenu.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var root = window.rootVisualElement;
                yield return WaitForDialogLayout(() => root.Q("workbench-shell")?.panel != null, "workbench panel");
                var query = new ResourceWorkbenchQuery(_settings);
                var dialog = ResourceEntryEditView.Create(_settings, ResourceEntryEditView.Operation.Add, null,
                    query.Groups.Where(group => group.CanEdit).ToArray(), query.Labels, _destination,
                    new[] { AssetDatabase.LoadMainAssetAtPath(path) }, applied, () => { });
                root.Q("workbench-shell").Add(ResourceWorkbenchAuthoringView.CreateModal(dialog, () => { }));
                yield return check(dialog);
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

        [UnityTest]
        public IEnumerator ExpandedAddRequiresReviewWhenTheDirectoryChangesAndOnlyAddsMissingEntries()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var selection = Selection.objects;
            ResourceWorkbenchWindow window = null;
            try
            {
                var existing = Asset("existing");
                Register(existing, _source, "original");
                _settings.AddLabel("Chapter");
                AssetDatabase.CreateFolder(_assetFolder, "Nested");
                var first = Asset("one", _assetFolder + "/Nested");
                Selection.activeObject = _source;
                ResourceWorkbenchAssetsMenu.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var root = window.rootVisualElement;
                yield return WaitForDialogLayout(() => root.Q("workbench-shell")?.panel != null, "workbench panel");

                var query = new ResourceWorkbenchQuery(_settings);
                IReadOnlyList<string> applied = null;
                var dialog = ResourceEntryEditView.Create(_settings, ResourceEntryEditView.Operation.Add, null,
                    query.Groups.Where(group => group.CanEdit).ToArray(), query.Labels, _destination,
                    new[] { AssetDatabase.LoadMainAssetAtPath(_assetFolder) },
                    (changed, _) => applied = changed, () => { });
                root.Q("workbench-shell").Add(ResourceWorkbenchAuthoringView.CreateModal(dialog, () => { }));
                var apply = dialog.Q<Button>("workbench-apply-edit");
                var preview = dialog.Q<ListView>("workbench-edit-changes");
                var mode = dialog.Q<YLEditorMenu.SelectField<CollectionMode>>("workbench-add-collection");
                mode.value = CollectionMode.RecursiveAssets;
                var address = dialog.Q<YLEditorMenu.SelectField<AddressRule>>("workbench-add-address-mode");
                Assert.That(address.Choices, Has.Member(AddressRule.Relative));
                address.value = AddressRule.Relative;
                mode.value = CollectionMode.KeepFolders;
                Assert.That(address.Choices, Has.No.Member(AddressRule.Relative));
                Assert.That(address.value, Is.EqualTo(AddressRule.FullPath));
                mode.value = CollectionMode.RecursiveAssets;
                address.value = AddressRule.Relative;
                dialog.Q<TextField>("workbench-add-prefix").value = "ui/";
                var labels = dialog.Q<ListView>("workbench-edit-label-list");
                Toggle Chapter() => labels.Query<Toggle>().ToList().FirstOrDefault(toggle => toggle.text == "Chapter");
                yield return WaitForDialogLayout(() => Chapter() != null, "existing label on Add");
                Chapter().value = true;
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "relative address preview");
                Assert.That(preview.itemsSource.Cast<string>(), Has.Some.Contains("ui/Nested/one"));
                var originalRows = preview.itemsSource;
                PressEditButton(dialog.Q<Button>("workbench-preview-packing"));
                Assert.That(dialog.Q<Label>("workbench-packing-summary").tooltip, Does.Contain("正式构建"));
                Assert.That(preview.itemsSource.Cast<string>(), Has.Some.Contains("新包"));
                Assert.That(preview.itemsSource.Cast<string>(), Has.Some.Contains("跳过"));
                PressEditButton(dialog.Q<Button>("workbench-preview-entries"));
                Assert.That(preview.itemsSource, Is.SameAs(originalRows));

                var form = (ResourceEntryEditView)dialog.userData;
                form.RefreshTargetSummary();
                Assert.That(preview.itemsSource, Is.SameAs(originalRows), "Unrelated refresh must keep the current preview.");
                PressEditButton(dialog.Q<Button>("workbench-preview-packing"));
                _destination.GetSchema<BundledAssetGroupSchema>().BundleMode =
                    BundledAssetGroupSchema.BundlePackingMode.PackSeparately;
                form.RefreshTargetSummary();
                Assert.That(dialog.Q<Label>("workbench-target-policy").text, Does.Contain("按条目单独打包"));
                Assert.That(dialog.Q("workbench-packing-summary"), Is.Null);
                Assert.That(preview.itemsSource, Is.Null);
                Assert.That(apply.text, Is.EqualTo("重新预览"));
                PressEditButton(apply);
                Assert.That(applied, Is.Null, "The policy changed without changing a registration row.");
                Assert.That(_destination.entries, Is.Empty);
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "new policy confirmation");
                Assert.That(apply.text, Is.EqualTo("应用修改"));
                Assert.That(dialog.Q("workbench-packing-summary"), Is.Not.Null);
                Assert.That(preview.itemsSource.Cast<string>(), Has.Some.Contains("新包"));
                PressEditButton(dialog.Q<Button>("workbench-preview-entries"));
                Assert.That(preview.itemsSource.Cast<string>(), Has.Some.Contains("ui/Nested/one"));
                Assert.That(dialog.Q<Label>("workbench-target-policy").text, Does.Contain("按条目单独打包"));
                Assert.That(dialog.Q<TextField>("workbench-add-prefix").value, Is.EqualTo("ui/"));
                Assert.That(Chapter().value, Is.True);

                var second = Asset("one");
                PressEditButton(apply);
                Assert.That(applied, Is.Null, "A changed directory must be previewed before registration.");
                Assert.That(_destination.entries, Is.Empty);
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "refreshed directory");
                Assert.That(preview.itemsSource.Cast<string>(), Has.Some.Contains("ui/one"));
                PressEditButton(apply);
                Assert.That(applied, Is.EquivalentTo(new[] { first, second }));
                Assert.That(_destination.GetAssetEntry(first).address, Is.EqualTo("ui/Nested/one"));
                Assert.That(_destination.GetAssetEntry(second).address, Is.EqualTo("ui/one"));
                Assert.That(_destination.GetAssetEntry(first).labels, Does.Contain("Chapter"));
                Assert.That(_source.GetAssetEntry(existing).address, Is.EqualTo("original"));
                Assert.That(_source.GetAssetEntry(existing).labels, Is.Empty);
                Undo.PerformUndo();
                Assert.That(_destination.entries, Is.Empty);
                Undo.PerformRedo();
                Assert.That(_destination.GetAssetEntry(second).labels, Does.Contain("Chapter"));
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

        [UnityTest]
        public IEnumerator AddDialogCombinesProjectSelectionPickerAndDropsBeforeOneCommit()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var selection = Selection.objects;
            ResourceWorkbenchWindow window = null;
            try
            {
                var seeded = Asset("old-selection");
                var picked = Asset("picked");
                var dropped = Asset("dropped");
                var selected = Asset("project-selection");
                var expected = new[] { seeded, picked, selected, dropped };
                var originalAssets = expected.ToDictionary(AssetDatabase.GUIDToAssetPath,
                    guid => File.ReadAllBytes(AssetDatabase.GUIDToAssetPath(guid)));

                Selection.activeObject = _source;
                ResourceWorkbenchAssetsMenu.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var root = window.rootVisualElement;
                yield return WaitForDialogLayout(() => root.Q("workbench-shell")?.panel != null, "workbench panel");

                var query = new ResourceWorkbenchQuery(_settings);
                var empty = ResourceEntryEditView.Create(_settings, ResourceEntryEditView.Operation.Add, null,
                    query.Groups.Where(group => group.CanEdit).ToArray(), query.Labels, _destination,
                    new Object[] { null }, (_, _) => Assert.Fail("An empty Add dialog cannot apply."), () => { });
                root.Add(empty);
                Assert.That(empty.Q<VisualElement>(className: "yl-error"), Is.Null);
                var dropHint = empty.Q<Label>("workbench-add-drop");
                Assert.That(dropHint.text, Is.EqualTo("拖入资产或文件夹"));
                Assert.That(dropHint.tooltip, Does.Contain("主资产"));
                Assert.That(empty.Q("workbench-edit-messages").Query<Label>().ToList(), Is.Empty);
                Assert.That(empty.Q<ListView>("workbench-add-sources").itemsSource, Is.Empty);
                Assert.That(empty.Q<Button>("workbench-apply-edit").enabledInHierarchy, Is.False);
                empty.RemoveFromHierarchy();

                var dialog = ResourceEntryEditView.Create(_settings, ResourceEntryEditView.Operation.Add, null,
                    query.Groups.Where(group => group.CanEdit).ToArray(), query.Labels, null,
                    new[] { MainAsset(seeded) }, (changed, group) =>
                    {
                        Assert.That(changed, Is.EqualTo(expected));
                        Assert.That(group, Is.EqualTo(_destination));
                    }, () => { });
                var modal = ResourceWorkbenchAuthoringView.CreateModal(dialog, () => Assert.Fail("下拉菜单不应关闭编辑弹窗"));
                root.Q("workbench-shell").Add(modal);
                var settingsIdentity = dialog.Q<Label>("workbench-add-settings-path");
                Assert.That(settingsIdentity.text, Does.Contain(AssetDatabase.GetAssetPath(_settings)));
                Assert.That(settingsIdentity.enableRichText, Is.False);
                var configuration = settingsIdentity.GetFirstAncestorOfType<Foldout>();
                Assert.That(configuration.text, Does.Contain(_settings.name));
                Assert.That(configuration.value, Is.True, "Show the full path for non-default Settings.");
                var apply = dialog.Q<Button>("workbench-apply-edit");
                var sources = dialog.Q<ListView>("workbench-add-sources");
                yield return WaitForDialogLayout(() => sources.itemsSource?.Count == 1, "seeded Add sources");
                Assert.That(apply.enabledInHierarchy, Is.False);

                var picker = dialog.Q<ObjectField>("workbench-add-asset-picker");
                picker.value = MainAsset(picked);
                Selection.objects = new[] { MainAsset(selected), MainAsset(picked) };
                var useSelection = dialog.Q<Button>("workbench-use-project-selection");
                Assert.That(useSelection.text, Is.EqualTo("使用 Project 选区"));
                PressEditButton(useSelection);
                var drop = dialog.Q("workbench-add-drop");
                DragAndDrop.PrepareStartDrag();
                DragAndDrop.paths = new[] { _assetFolder + "/missing.prefab", "Packages/com.kano.ylframework" };
                SendDrag(drop, DragUpdatedEvent.GetPooled());
                Assert.That(drop.ClassListContains("yl-entry-drop-target"), Is.False);
                SendDrag(drop, DragPerformEvent.GetPooled());
                Assert.That(sources.itemsSource.Count, Is.EqualTo(3));

                DragAndDrop.PrepareStartDrag();
                DragAndDrop.objectReferences = new[] { MainAsset(dropped) };
                SendDrag(drop, DragUpdatedEvent.GetPooled());
                Assert.That(drop.ClassListContains("yl-entry-drop-target"), Is.True);
                SendDrag(drop, DragLeaveEvent.GetPooled());
                Assert.That(drop.ClassListContains("yl-entry-drop-target"), Is.False);
                SendDrag(drop, DragUpdatedEvent.GetPooled());
                Assert.That(drop.ClassListContains("yl-entry-drop-target"), Is.True);
                SendDrag(drop, DragExitedEvent.GetPooled());
                Assert.That(drop.ClassListContains("yl-entry-drop-target"), Is.False);
                SendDrag(drop, DragUpdatedEvent.GetPooled());
                SendDrag(drop, DragPerformEvent.GetPooled());
                Assert.That(drop.ClassListContains("yl-entry-drop-target"), Is.False);
                DragAndDrop.PrepareStartDrag();

                var target = dialog.Q<YLEditorMenu.SelectField<string>>("workbench-edit-target-group");
                var mode = dialog.Q("workbench-add-address-mode");
                var oldWidth = dialog.style.width;
                foreach (int width in new[] { 680, 380 })
                {
                    dialog.style.width = width;
                    yield return WaitForDialogLayout(() => Mathf.Abs(dialog.layout.width - width) <= 1 &&
                        mode.layout.height > 0, "add form width");
                    var pickerBox = picker.Q(className: "unity-base-field__input");
                    var groupBox = target.Q(className: "yl-select-box");
                    var modeBox = mode.Q(className: "yl-select-box");
                    Assert.That(groupBox.worldBound.xMin, Is.EqualTo(pickerBox.worldBound.xMin).Within(1));
                    Assert.That(modeBox.worldBound.xMin, Is.EqualTo(groupBox.worldBound.xMin).Within(1));
                    Assert.That(modeBox.worldBound.yMin - groupBox.worldBound.yMax, Is.EqualTo(8).Within(1));
                    Assert.That(modeBox.worldBound.height, Is.EqualTo(pickerBox.worldBound.height).Within(1));
                    Assert.That(useSelection.worldBound.xMax, Is.EqualTo(drop.worldBound.xMax).Within(1));
                    CheckDialogActions(dialog);
                }
                dialog.style.width = oldWidth;
                yield return WaitForDialogLayout(() => target.layout.width > 0 && dialog.layout.width > 380, "restore add form");
                target.value = _destination.Name;
                var addressMode = dialog.Q<YLEditorMenu.SelectField<AddressRule>>("workbench-add-address-mode");
                addressMode.value = AddressRule.Filename;
                var keepExtension = dialog.Q<Toggle>("workbench-keep-extension");
                Assert.That(keepExtension.text, Is.EqualTo("保留扩展名"));
                Assert.That(keepExtension.label, Is.Empty);
                Assert.That(keepExtension.value, Is.False);
                Assert.That(apply.enabledInHierarchy, Is.False);
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "combined live Add preview");
                var preview = dialog.Q<ListView>("workbench-edit-changes");
                Assert.That(preview.itemsSource.Cast<string>(), Has.Some.EndsWith("新增 → old-selection"));
                Assert.That(sources.itemsSource.Count, Is.EqualTo(expected.Length));
                Assert.That(expected.Select(guid => _destination.GetAssetEntry(guid)), Is.All.Null);

                window.Focus();
                target.Focus();
                SendDialogReturn(target);
                var selectorMenu = dialog.panel.visualTree.Q("workbench-menu");
                Assert.That(selectorMenu, Is.Not.Null, "回车应打开分组选单");
                Assert.That(dialog.panel, Is.Not.Null);
                Assert.That(expected.Select(guid => _destination.GetAssetEntry(guid)), Is.All.Null);
                yield return WaitForDialogLayout(() => selectorMenu.Q<ScrollView>().contentContainer.focusController.focusedElement ==
                    selectorMenu.Q<ScrollView>().contentContainer, "group menu focus");
                var box = target.Q(className: "yl-select-box");
                yield return WaitForDialogLayout(() => selectorMenu.layout.height > 0, "modal menu bounds");
                Assert.That(selectorMenu.worldBound.width, Is.GreaterThanOrEqualTo(box.worldBound.width - 1));
                float gap = Mathf.Min(Mathf.Abs(selectorMenu.worldBound.yMin - box.worldBound.yMax),
                    Mathf.Abs(selectorMenu.worldBound.yMax - box.worldBound.yMin));
                Assert.That(gap, Is.LessThanOrEqualTo(1f), $"下拉 {selectorMenu.worldBound} 应贴合输入框 {box.worldBound}");
                SendEditKey(window, KeyCode.Escape, '\u001b');
                yield return WaitForDialogLayout(() => selectorMenu.panel == null && HasFocus(target), "group selector focus return");
                var popup = new PopupField<DayOfWeek>(new List<DayOfWeek> { DayOfWeek.Monday }, DayOfWeek.Monday);
                dialog.Add(popup);
                foreach (var control in new VisualElement[] { target, popup, picker, keepExtension })
                {
                    var inner = new TextField();
                    control.hierarchy.Add(inner);
                    var focused = false;
                    inner.RegisterCallback<FocusInEvent>(_ => focused = true, TrickleDown.TrickleDown);
                    inner.Focus();
                    yield return WaitForDialogLayout(() => focused, "editable child of a native control");
                    var receivedReturn = false;
                    EventCallback<KeyDownEvent> receive = evt =>
                    {
                        receivedReturn = true;
                        // 收到按键即验证通过，此处阻止测试弹出 Unity 的对象或下拉窗口。
                        evt.imguiEvent?.Use();
                        evt.StopImmediatePropagation();
                    };
                    control.RegisterCallback(receive, TrickleDown.TrickleDown);
                    SendDialogReturn(inner);
                    control.UnregisterCallback(receive, TrickleDown.TrickleDown);
                    inner.RemoveFromHierarchy();
                    Assert.That(receivedReturn, Is.True);
                    Assert.That(apply.enabledInHierarchy, Is.True);
                    Assert.That(expected.Select(guid => _destination.GetAssetEntry(guid)), Is.All.Null);
                }
                popup.RemoveFromHierarchy();

                var usesOfSelection = 0;
                useSelection.clicked += () => usesOfSelection++;
                useSelection.Focus();
                yield return WaitForDialogLayout(() => HasFocus(useSelection), "Project selection button");
                SendDialogReturn(useSelection);
                Assert.That(usesOfSelection, Is.EqualTo(1));
                Assert.That(expected.Select(guid => _destination.GetAssetEntry(guid)), Is.All.Null);
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "Add preview after reusing the same selection");

                keepExtension.value = true;
                Assert.That(apply.enabledInHierarchy, Is.False);
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "Add preview with file extensions");
                Assert.That(preview.itemsSource.Cast<string>(), Has.Some.EndsWith("新增 → old-selection.txt"));
                dialog.Focus();
                yield return WaitForDialogLayout(() => dialog.focusController?.focusedElement == dialog, "dialog root focus");
                SendDialogReturn(dialog);
                Assert.That(expected.Select(guid => _destination.GetAssetEntry(guid).address),
                    Is.EqualTo(new[] { "old-selection.txt", "picked.txt", "project-selection.txt", "dropped.txt" }));

                Undo.PerformUndo();
                Assert.That(expected.Select(guid => _destination.GetAssetEntry(guid)), Is.All.Null);
                foreach (var (path, contents) in originalAssets)
                {
                    Assert.That(File.ReadAllBytes(path), Is.EqualTo(contents));
                }
            }
            finally
            {
                DragAndDrop.PrepareStartDrag();
                if (window)
                {
                    window.Close();
                }
                Selection.objects = selection;
            }

            static Object MainAsset(string guid) => AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(guid));
        }

        [UnityTest]
        public IEnumerator DeleteAfterPointerSelectionOpensAKeyboardConfirmation()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            const string Address = "keyboard/remove";
            var guid = Asset("keyboard-remove");
            Register(guid, _source, Address);
            AssetDatabase.SaveAssetIfDirty(_source);
            var groupPath = AssetDatabase.GetAssetPath(_source);
            var groupBytes = File.ReadAllBytes(groupPath);
            var sourcePath = AssetDatabase.GUIDToAssetPath(guid);
            var sourceBytes = File.ReadAllBytes(sourcePath);
            var originalSelection = Selection.objects;
            ResourceWorkbenchWindow window = null;
            try
            {
                ResourceWorkbenchWindow.OpenForSelection(_source);
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                window.position = new Rect(40, 40, 1200, 650);
                window.Focus();
                var root = window.rootVisualElement;
                yield return WaitForDialogLayout(() => root.Q<MultiColumnListView>("workbench-entries")
                    ?.GetRootElementForIndex(0)?.worldBound.height > 0, "visible entry row");
                var table = root.Q<MultiColumnListView>("workbench-entries");
                var cell = table.GetRootElementForIndex(0).Q("workbench-cell-address");
                var mousePosition = cell.worldBound.center;
                window.SendEvent(new Event { type = EventType.MouseDown, button = 0, clickCount = 1, mousePosition = mousePosition });
                window.SendEvent(new Event { type = EventType.MouseUp, button = 0, clickCount = 1, mousePosition = mousePosition });
                yield return WaitForDialogLayout(() => table.selectedIndex == 0 && HasFocus(table), "pointer selection");
                Assert.That(YLEditorInteraction.IsPointer(table), Is.True);

                SendEditKey(window, KeyCode.Delete, '\u007f');
                var dialog = root.Q("workbench-edit-preview");
                Assert.That(dialog, Is.Not.Null);
                Assert.That(root.ClassListContains("yl-focus-keyboard"), Is.True);
                Assert.That(dialog.ClassListContains("yl-modal-enter"), Is.False);
                Assert.That(dialog.parent.Q(className: "yl-modal-shade").ClassListContains("yl-overlay-enter"), Is.False);
                var cancel = dialog.Q<Button>("workbench-cancel-edit");
                yield return WaitForDialogLayout(() => HasFocus(cancel), "keyboard focus on Cancel");
                SendEditKey(window, KeyCode.Escape, '\u001b');
                yield return WaitForDialogLayout(() => root.Q("workbench-edit-preview") == null && HasFocus(table),
                    "focus returned to the unmodified selection");
                Assert.That(_source.GetAssetEntry(guid).address, Is.EqualTo(Address));
                Assert.That(File.ReadAllBytes(groupPath), Is.EqualTo(groupBytes));
                Assert.That(File.ReadAllBytes(sourcePath), Is.EqualTo(sourceBytes));

                var registrations = _source.entries.Select(entry => entry.guid).ToArray();
                Undo.IncrementCurrentGroup();
                SendEditKey(window, KeyCode.Delete, '\u007f');
                dialog = root.Q("workbench-edit-preview");
                Assert.That(dialog, Is.Not.Null);
                cancel = dialog.Q<Button>("workbench-cancel-edit");
                var confirm = dialog.Q<Button>("workbench-apply-edit");
                yield return WaitForDialogLayout(() => HasFocus(cancel) && confirm.enabledInHierarchy,
                    "remove preview and initial Cancel focus");
                SendEditKey(window, KeyCode.Tab, '\t');
                Assert.That(HasFocus(confirm), Is.True);
                SendEditKey(window, KeyCode.Return, '\r');
                SendEditKey(window, KeyCode.Return, '\r', EventType.KeyUp);
                yield return WaitForDialogLayout(() => root.Q("workbench-edit-preview") == null &&
                    _source.GetAssetEntry(guid) == null, "explicitly confirmed removal");
                Assert.That(_source.entries.Select(entry => entry.guid), Is.EquivalentTo(registrations.Where(id => id != guid)));
                Assert.That(File.ReadAllBytes(sourcePath), Is.EqualTo(sourceBytes));

                Undo.PerformUndo();
                yield return WaitForDialogLayout(() => _source.GetAssetEntry(guid)?.address == Address, "restored registration");
                Assert.That(_source.entries.Select(entry => entry.guid), Is.EquivalentTo(registrations));
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = originalSelection;
            }
        }

        [UnityTest]
        public IEnumerator EditDialogsFitShortFormsAndKeepActionsReachableForLargePreviews()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var previousSelection = Selection.objects;
            ResourceWorkbenchWindow window = null;
            try
            {
                const string FirstAddress = "dialog/00";
                var guids = Enumerable.Range(0, 12).Select(index =>
                {
                    string address = $"dialog/{index:00}";
                    var guid = Asset($"item-{index:00}");
                    Register(guid, _source, address);
                    return guid;
                }).ToArray();
                _settings.AddLabel("dialog-label-a");
                _settings.AddLabel("dialog-label-b");
                Assert.That(_source.GetAssetEntry(guids[0]).SetLabel("dialog-label-a", true, postEvent: false), Is.True);
                Assert.That(_source.GetAssetEntry(guids[1]).SetLabel("dialog-label-b", true, postEvent: false), Is.True);
                Selection.activeObject = _source;
                ResourceWorkbenchAssetsMenu.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var root = window.rootVisualElement;
                window.position = new Rect(10, 10, 1280, 730);
                root.style.width = 1280;
                root.style.height = 700;
                yield return WaitForDialogLayout(() => root.Q<MultiColumnListView>("workbench-entries")?.itemsSource?.Count == guids.Length,
                    "workbench authoring rows");
                var table = root.Q<MultiColumnListView>("workbench-entries");
                table.SetSelection(0);
                var editAddress = root.Q<Button>("workbench-edit-addresses");
                PressEditButton(editAddress);
                var singleDialog = root.Q("workbench-edit-preview");
                Assert.That(singleDialog, Is.Not.Null);
                Assert.That(singleDialog.Q<Label>(className: "yl-entry-edit-title").text, Is.EqualTo("编辑资源地址"));
                PressEditButton(singleDialog.Q<Button>("workbench-cancel-edit"));
                var inline = root.Q<TextField>("workbench-inline-address");
                var applyInline = root.Q<Button>("workbench-apply-address");
                Assert.That(inline, Is.Not.Null);
                Assert.That(inline.value, Is.EqualTo(FirstAddress));
                Assert.That(applyInline.enabledInHierarchy, Is.False);
                inline.value = "dialog/discarded";
                Assert.That(applyInline.enabledInHierarchy, Is.True);
                Assert.That(_source.GetAssetEntry(guids[0]).address, Is.EqualTo(FirstAddress));

                table.SetSelection(1);
                table.SetSelection(0);
                Assert.That(root.Q("workbench-edit-preview"), Is.Null);
                Assert.That(root.Q<TextField>("workbench-inline-address"), Is.Not.SameAs(inline));
                Assert.That(root.Q<TextField>("workbench-inline-address").value, Is.EqualTo(FirstAddress));
                Assert.That(_source.GetAssetEntry(guids[0]).address, Is.EqualTo(FirstAddress));

                var actions = new[]
                {
                    root.Q<Button>("workbench-edit-labels"),
                    root.Q<Button>("workbench-move-assets"),
                    root.Query<Button>().ToList().Single(button => button.text == "新建标签")
                };

                foreach (var action in actions)
                {
                    PressEditButton(action);
                    var dialog = root.Q("workbench-edit-preview");
                    Assert.That(dialog, Is.Not.Null, action.text);
                    var body = dialog.Q<ScrollView>("workbench-edit-scroll");
                    var apply = dialog.Q<Button>("workbench-apply-edit");
                    yield return WaitForDialogLayout(() => apply.layout.width > 0 && body.contentViewport.layout.height > 0,
                        action.text);
                    Assert.That(dialog.layout.height, Is.LessThan(270f), action.text);
                    Assert.That(body.verticalScroller.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), action.text);
                    CheckDialogActions(dialog);

                    if (action.name == "workbench-new-label")
                    {
                        var input = dialog.Q<TextField>();
                        input.value = "dialog-label-a";
                        var messages = dialog.Q("workbench-edit-messages");
                        yield return WaitForDialogLayout(() => messages.Query<Label>().ToList().Any(label =>
                            label.text.Contains("标签已存在")), "duplicate label");
                        Assert.That(apply.enabledInHierarchy, Is.False);
                        input.value = "dialog-label-c";
                        yield return WaitForDialogLayout(() => apply.enabledInHierarchy, "new label after duplicate");
                        Assert.That(messages.Query<Label>().ToList().Any(label => label.text.Contains("标签已存在")), Is.False);
                        Assert.That(_settings.GetLabels(), Does.Not.Contain(input.value));
                    }
                    PressEditButton(dialog.Q<Button>("workbench-cancel-edit"));
                    Assert.That(root.Q("workbench-edit-preview"), Is.Null);
                }
                Assert.That(_source.GetAssetEntry(guids[0]).address, Is.EqualTo(FirstAddress));

                root.style.height = 360;
                table.SetSelection(Enumerable.Range(0, guids.Length));
                PressEditButton(editAddress);
                var batchDialog = root.Q("workbench-edit-preview");
                var batchBody = batchDialog.Q<ScrollView>("workbench-edit-scroll");
                var addressList = batchDialog.Q<ListView>("workbench-edit-address-list");
                var preview = batchDialog.Q<ListView>("workbench-edit-changes");
                yield return WaitForDialogLayout(() => preview.itemsSource?.Count == guids.Length &&
                    preview.Q<ScrollView>().verticalScroller.highValue > 0 &&
                    batchBody.verticalScroller.highValue > 0 &&
                    batchDialog.layout.height < root.layout.height, "scrolling batch preview");
                Assert.That(addressList.Q<ScrollView>().verticalScroller.highValue, Is.GreaterThan(0));
                CheckDialogActions(batchDialog);
                yield return WaitForDialogLayout(() => addressList.Q<TextField>() != null, "batch address input");
                addressList.Q<TextField>().value = "dialog/changed";
                var applyBatch = batchDialog.Q<Button>("workbench-apply-edit");
                Assert.That(applyBatch.enabledInHierarchy, Is.False);
                yield return WaitForDialogLayout(() => applyBatch.enabledInHierarchy, "live batch address preview");
                var originalAddresses = Enumerable.Range(0, guids.Length).Select(index => $"dialog/{index:00}").ToArray();
                Assert.That(guids.Select(guid => _source.GetAssetEntry(guid).address), Is.EqualTo(originalAddresses));

                PressEditButton(batchDialog.Q<Button>("workbench-cancel-edit"));
                Assert.That(root.Q("workbench-edit-preview"), Is.Null);
                Assert.That(guids.Select(guid => _source.GetAssetEntry(guid).address), Is.EqualTo(originalAddresses));

                PressEditButton(root.Q<Button>("workbench-edit-labels"));
                var labelDialog = root.Q("workbench-edit-preview");
                var applyLabels = labelDialog.Q<Button>("workbench-apply-edit");
                Toggle MixedLabel() => labelDialog.Query<Toggle>().ToList().FirstOrDefault(toggle => toggle.text == "dialog-label-a");
                yield return WaitForDialogLayout(() => MixedLabel()?.showMixedValue == true, "mixed label checkbox");
                Assert.That(MixedLabel().label, Is.Empty);
                VisualElement Checkmark() => MixedLabel().Q(className: Toggle.checkmarkUssClassName);
                yield return WaitForDialogLayout(() => Checkmark().resolvedStyle.unityBackgroundImageTintColor.a > 0f,
                    "混合选择的标记可见");
                var caption = MixedLabel().Q<Label>(className: Toggle.textUssClassName);
                Assert.That(caption.text, Is.EqualTo("dialog-label-a"));
                Assert.That(caption.enableRichText, Is.False);
                Assert.That(applyLabels.enabledInHierarchy, Is.False);
                Assert.That(MixedLabel().value, Is.False);
                Assert.That(MixedLabel().tooltip, Does.Contain("/" + guids.Length));
                MixedLabel().value = true;
                Assert.That(MixedLabel().showMixedValue, Is.False);
                Assert.That(MixedLabel().tooltip, Is.Null.Or.Empty);
                Assert.That(applyLabels.enabledInHierarchy, Is.False);
                yield return WaitForDialogLayout(() => applyLabels.enabledInHierarchy, "all selected label preview");
                Assert.That(Checkmark().resolvedStyle.unityBackgroundImageTintColor.a, Is.GreaterThan(0f));
                Assert.That(_source.GetAssetEntry(guids[1]).labels, Does.Not.Contain("dialog-label-a"));
                MixedLabel().value = false;
                Assert.That(applyLabels.enabledInHierarchy, Is.False);
                yield return WaitForDialogLayout(() => applyLabels.enabledInHierarchy, "cleared mixed label preview");
                var emptyMark = Checkmark().resolvedStyle;
                Assert.That(emptyMark.unityBackgroundImageTintColor.a, Is.Zero);
                Assert.That(emptyMark.borderTopWidth, Is.GreaterThan(0f));

                PressEditButton(applyLabels);
                Assert.That(_source.GetAssetEntry(guids[0]).labels, Does.Not.Contain("dialog-label-a"));
                Assert.That(_source.GetAssetEntry(guids[1]).labels, Is.EquivalentTo(new[] { "dialog-label-b" }));
                Undo.PerformUndo();
                Assert.That(_source.GetAssetEntry(guids[0]).labels, Is.EquivalentTo(new[] { "dialog-label-a" }));
                Assert.That(_source.GetAssetEntry(guids[1]).labels, Is.EquivalentTo(new[] { "dialog-label-b" }));
            }
            finally
            {
                if (window)
                    window.Close();
                Selection.objects = previousSelection;
            }
        }

        [UnityTest]
        public IEnumerator BatchPreviewStaysInPlaceAndFastReturnChecksTheCurrentDraft()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var previousSelection = Selection.objects;
            ResourceWorkbenchWindow window = null;
            try
            {
                const string FirstAddress = "batch/first";
                const string SecondAddress = "batch/second";
                const string ExternalAddress = "batch/external";
                var first = Asset("fast-first");
                var second = Asset("fast-second");
                Register(first, _source, FirstAddress);
                Register(second, _source, SecondAddress);
                Selection.activeObject = _source;
                ResourceWorkbenchWindow.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var root = window.rootVisualElement;
                yield return WaitForDialogLayout(() => root.Q("workbench-shell")?.panel != null, "workbench panel");
                window.Focus();

                int applies = 0;
                var dialog = ResourceEntryEditView.Create(_settings, ResourceEntryEditView.Operation.Address,
                    new[] { first, second }, Array.Empty<ResourceWorkbenchQuery.Group>(), Array.Empty<string>(),
                    null, null, (changed, _) =>
                    {
                        Assert.That(changed, Is.EqualTo(new[] { first, second }));
                        applies++;
                    }, () => { });
                root.Q("workbench-shell").Add(ResourceWorkbenchAuthoringView.CreateModal(dialog, () => { }));
                var list = dialog.Q<ListView>("workbench-edit-address-list");
                var preview = dialog.Q<ListView>("workbench-edit-changes");
                var checking = dialog.Q<Label>("workbench-edit-checking");
                var apply = dialog.Q<Button>("workbench-apply-edit");
                TextField FindField(string key) =>
                    list.Query<TextField>().ToList().SingleOrDefault(field => Equals(field.userData, key));
                yield return WaitForDialogLayout(() => preview.itemsSource?.Count == 2 && preview.layout.height > 0 &&
                    FindField(first) != null && FindField(second) != null, "batch address preview");
                Assert.That(preview.ClassListContains("yl-modal-selection-list"), Is.True);
                Assert.That(preview.selectionType, Is.EqualTo(SelectionType.Single));
                Assert.That(preview.Query<TextField>().ToList(), Is.Empty, "选中预览行只用于查看全文。");
                var firstField = FindField(first);
                var modeBox = dialog.Q("workbench-edit-address-mode").Q(className: "yl-select-box");
                var firstBox = firstField.Q(className: "unity-base-field__input");
                var secondBox = FindField(second).Q(className: "unity-base-field__input");
                Assert.That(firstBox.worldBound.xMin, Is.EqualTo(secondBox.worldBound.xMin).Within(1));
                Assert.That(firstBox.worldBound.xMin, Is.EqualTo(modeBox.worldBound.xMin).Within(1));
                var change = preview.GetRootElementForIndex(0).Q(className: "yl-change-preview");
                var lines = change.Query<Label>().ToList();
                Assert.That(lines.Count, Is.EqualTo(2));
                Assert.That(lines[0].worldBound.xMin, Is.EqualTo(lines[1].worldBound.xMin).Within(1));
                Assert.That(lines[0].worldBound.yMax, Is.LessThanOrEqualTo(lines[1].worldBound.yMin));
                Assert.That(change.tooltip, Is.Null.Or.Empty);
                var pathLabel = lines[0];
                pathLabel.style.maxWidth = 24;
                yield return WaitForDialogLayout(() => pathLabel.isElided, "clipped preview path");
                using (var tooltip = TooltipEvent.GetPooled())
                {
                    tooltip.target = pathLabel;
                    pathLabel.SendEvent(tooltip);
                    Assert.That(tooltip.tooltip, Is.EqualTo(pathLabel.text));
                }
                pathLabel.style.maxWidth = StyleKeyword.Null;
                preview.SetSelection(0);
                var detail = dialog.Q<Label>("workbench-preview-detail");
                Assert.That(detail.text, Is.EqualTo(preview.itemsSource[0]));
                Assert.That(detail.enableRichText, Is.False);
                yield return WaitForDialogLayout(() => detail.layout.height > 0, "selected row detail");
                preview.Q<ScrollView>().contentContainer.Focus();
                yield return WaitForDialogLayout(() => HasFocus(preview), "keyboard preview");
                SendEditKey(window, KeyCode.Tab, '\t');
                var viewport = dialog.Q<ScrollView>("workbench-edit-scroll").contentViewport;
                yield return WaitForDialogLayout(() => HasFocus(detail) && viewport.worldBound.Contains(detail.worldBound.center),
                    "full text in viewport");
                SendEditKey(window, KeyCode.Tab, '\t', modifiers: EventModifiers.Shift);
                yield return WaitForDialogLayout(() => HasFocus(preview), "back to preview");
                bool isFirstFocused = false;
                firstField.RegisterCallback<FocusInEvent>(_ => isFirstFocused = true);
                firstField.Focus();
                yield return WaitForDialogLayout(() => isFirstFocused, "first batch address input focus");

                var settledRows = preview.itemsSource;
                firstField.value = SecondAddress;
                Assert.That(apply.enabledInHierarchy, Is.False);
                Assert.That(checking.style.visibility.value, Is.EqualTo(Visibility.Visible));
                Assert.That(preview.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(preview.itemsSource, Is.SameAs(settledRows));
                SendEditKey(window, KeyCode.Return, '\n');
                Assert.That(dialog.Q<Label>(className: "yl-error")?.text, Does.Contain(SecondAddress));
                Assert.That(_source.GetAssetEntry(first).address, Is.EqualTo(FirstAddress));

                FindField(first).value = "batch/next";
                SendEditKey(window, KeyCode.Return, '\n');
                Assert.That(checking.style.visibility.value, Is.EqualTo(Visibility.Visible),
                    "A repeat from the same key press cannot submit the corrected address.");
                Assert.That(applies, Is.Zero);
                SendEditKey(window, KeyCode.Return, '\n', EventType.KeyUp);

                // 重新核对时列表行仍挂载，文件改名只应更新标题，不应把标题当作地址草稿。
                var renamed = _assetFolder + "/renamed-first.txt";
                Assert.That(AssetDatabase.MoveAsset(AssetDatabase.GUIDToAssetPath(first), renamed), Is.Empty);
                Assert.That(AssetDatabase.AssetPathToGUID(renamed), Is.EqualTo(first));
                _source.GetAssetEntry(second).SetAddress(ExternalAddress, postEvent: false);
                SendEditKey(window, KeyCode.Return, '\n');
                var messages = dialog.Q("workbench-edit-messages").Query<Label>().ToList().Select(label => label.text)
                    .ToArray();
                Assert.That(messages, Has.Some.Contains("所选条目已变化"));
                Assert.That(FindField(first).label, Is.EqualTo("renamed-first.txt"));
                Assert.That(FindField(first).value, Is.EqualTo("batch/next"));
                Assert.That(preview.itemsSource.Cast<string>().Any(line => line.Contains("batch/next")), Is.True);
                Assert.That(apply.enabledInHierarchy, Is.True, string.Join("\n", messages));
                Assert.That(_source.GetAssetEntry(first).address, Is.EqualTo(FirstAddress));
                Assert.That(_source.GetAssetEntry(second).address, Is.EqualTo(ExternalAddress));
                Assert.That(applies, Is.Zero);
                SendEditKey(window, KeyCode.Return, '\n', EventType.KeyUp);

                FindField(second).value = "batch/revised-second";
                yield return WaitForDialogLayout(() => apply.enabledInHierarchy &&
                    preview.itemsSource.Cast<string>().Any(line => line.Contains("batch/revised-second")),
                    "改名后再次刷新两项地址");
                Assert.That(preview.itemsSource.Cast<string>().Any(line => line.Contains("batch/next")), Is.True);

                FindField(first).Focus();
                FindField(first).value = "batch/applied-first";
                FindField(second).value = "batch/applied-second";
                Assert.That(apply.enabledInHierarchy, Is.False);
                SendEditKey(window, KeyCode.Return, '\n');
                SendEditKey(window, KeyCode.Return, '\n');
                SendEditKey(window, KeyCode.Return, '\n', EventType.KeyUp);
                Assert.That(applies, Is.EqualTo(1));
                Assert.That(_source.GetAssetEntry(first).address, Is.EqualTo("batch/applied-first"));
                Assert.That(_source.GetAssetEntry(second).address, Is.EqualTo("batch/applied-second"));

                Undo.PerformUndo();
                Assert.That(_source.GetAssetEntry(first).address, Is.EqualTo(FirstAddress));
                Assert.That(_source.GetAssetEntry(second).address, Is.EqualTo(ExternalAddress));
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = previousSelection;
            }
        }

        [UnityTest]
        public IEnumerator LongBatchInputListsTabThroughLogicalRowsAndReturnToOuterControls()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var previousSelection = Selection.objects;
            ResourceWorkbenchWindow window = null;
            try
            {
                var guids = Enumerable.Range(0, 14).Select(index =>
                {
                    var guid = Asset($"tab-row-{index:00}");
                    Register(guid, _source, $"tab/row-{index:00}");
                    return guid;
                }).ToArray();
                for (int index = 0; index < 14; index++)
                {
                    _settings.AddLabel($"tab-label-{index:00}");
                }
                var labels = _settings.GetLabels().OrderBy(label => label, StringComparer.Ordinal).ToArray();
                Selection.activeObject = _source;
                ResourceWorkbenchWindow.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var root = window.rootVisualElement;
                yield return WaitForDialogLayout(() => root.Q("workbench-shell")?.panel != null, "workbench panel");
                window.Focus();
                yield return CheckListNavigation(ResourceEntryEditView.Operation.Address, guids);
                yield return CheckListNavigation(ResourceEntryEditView.Operation.Labels, labels);

                IEnumerator CheckListNavigation(ResourceEntryEditView.Operation operation, string[] keys)
                {
                    var shell = root.Q("workbench-shell");
                    VisualElement overlay = null;
                    Action close = () => overlay.RemoveFromHierarchy();
                    var dialog = ResourceEntryEditView.Create(_settings, operation, guids,
                        Array.Empty<ResourceWorkbenchQuery.Group>(), labels, null, null,
                        (_, _) => Assert.Fail("Tab navigation cannot apply an edit."), close);
                    overlay = ResourceWorkbenchAuthoringView.CreateModal(dialog, close);
                    shell.Add(overlay);

                    bool isAddress = operation == ResourceEntryEditView.Operation.Address;
                    var list = dialog.Q<ListView>(isAddress ? "workbench-edit-address-list" : "workbench-edit-label-list");
                    var scroll = list.Q<ScrollView>();
                    var cancel = dialog.Q<Button>("workbench-cancel-edit");
                    VisualElement before = isAddress ? dialog.Q<YLEditorMenu.SelectField<string>>("workbench-edit-address-mode") : cancel;
                    var preview = dialog.Q<ListView>("workbench-edit-changes");
                    VisualElement after = isAddress ? preview : dialog.Query<TextField>().ToList().Last();
                    yield return WaitForDialogLayout(() => preview.itemsSource?.Count == guids.Length &&
                        list.itemsSource?.Count == keys.Length &&
                        scroll.verticalScroller.highValue > 0 && list.GetRootElementForIndex(0) != null,
                        "virtual batch inputs");
                    Assert.That(list.GetRootElementForIndex(keys.Length - 1), Is.Null);

                    VisualElement activeInput = null;
                    foreach (var field in list.Query<VisualElement>().ToList().Where(field => field is TextField or Toggle))
                    {
                        field.RegisterCallback<FocusInEvent>(_ => activeInput = field);
                        field.RegisterCallback<FocusOutEvent>(_ =>
                        {
                            if (activeInput == field)
                            {
                                activeInput = null;
                            }
                        });
                    }

                    before.Focus();
                    yield return WaitForDialogLayout(() => HasFocus(before), "outer control before virtual list");
                    foreach (var key in keys)
                    {
                        Tab();
                        yield return WaitForDialogLayout(() => Equals(activeInput?.userData, key), key);
                    }
                    Assert.That(scroll.scrollOffset.y, Is.GreaterThan(0));
                    Tab();
                    yield return WaitForDialogLayout(() => HasFocus(after), "outer control after virtual list");
                    Assert.That(activeInput, Is.Null);
                    if (isAddress)
                    {
                        // 可浏览的只读预览占一个 Tab 位置，继续前进仍能直接到固定操作区。
                        Tab();
                        yield return WaitForDialogLayout(() => HasFocus(cancel), "cancel after preview");
                        Tab(backwards: true);
                        yield return WaitForDialogLayout(() => HasFocus(preview), "return to preview");
                    }

                    foreach (var key in keys.Reverse())
                    {
                        Tab(backwards: true);
                        yield return WaitForDialogLayout(() => Equals(activeInput?.userData, key), key);
                    }
                    Assert.That(scroll.scrollOffset.y, Is.EqualTo(0).Within(1));
                    Tab(backwards: true);
                    yield return WaitForDialogLayout(() => HasFocus(before), "return to the preceding outer control");

                    // 在列表仍停在顶部时，从后面的控件直接回到尚未绑定的逻辑末项。
                    after.Focus();
                    Tab(backwards: true);
                    yield return WaitForDialogLayout(() => Equals(activeInput?.userData, keys[^1]), "last logical input");
                    SendEditKey(window, KeyCode.Escape, '\u001b');
                    Assert.That(dialog.panel, Is.Null);

                    void Tab(bool backwards = false) => SendEditKey(window, KeyCode.Tab, '\t',
                        modifiers: backwards ? EventModifiers.Shift : EventModifiers.None);
                }
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = previousSelection;
            }
        }

        private static void SendEditKey(EditorWindow window, KeyCode key, char character,
            EventType eventType = EventType.KeyDown, EventModifiers modifiers = EventModifiers.None) =>
            window.SendEvent(new Event { type = eventType, keyCode = key, character = character, modifiers = modifiers });

        private static void CheckDialogActions(VisualElement dialog)
        {
            var footer = dialog.Q("workbench-edit-actions");
            var cancel = footer.Q<Button>("workbench-cancel-edit");
            var preview = footer.Q<Button>("workbench-preview-edit");
            var apply = footer.Q<Button>("workbench-apply-edit");
            Assert.That(footer.resolvedStyle.borderTopWidth, Is.EqualTo(1).Within(0.5));
            Assert.That(preview, Is.Null);
            Assert.That(cancel.worldBound.xMax, Is.LessThan(apply.worldBound.xMin));
            Assert.That(footer.worldBound.xMax - apply.worldBound.xMax, Is.EqualTo(16).Within(1));
            Assert.That(apply.worldBound.xMin - cancel.worldBound.xMax, Is.EqualTo(6).Within(1));
            Assert.That(apply.worldBound.center.y, Is.EqualTo(cancel.worldBound.center.y).Within(1));
            Assert.That(apply.worldBound.height, Is.EqualTo(26).Within(1));
            Assert.That(apply.worldBound.yMax, Is.LessThanOrEqualTo(dialog.worldBound.yMax));
        }

        private static void PressEditButton(Button button)
        {
            Assert.That(button, Is.Not.Null);
            using var submit = NavigationSubmitEvent.GetPooled();
            submit.target = button;
            button.SendEvent(submit);
        }

        private static void SendDrag(VisualElement target, EventBase evt)
        {
            using (evt)
            {
                evt.target = target;
                target.SendEvent(evt);
            }
        }

        private static bool HasFocus(VisualElement element) =>
            element.focusController?.focusedElement is VisualElement focused &&
            (focused == element || element.Contains(focused));

        private static void SendDialogReturn(VisualElement target)
        {
            var native = new Event { type = EventType.KeyDown, keyCode = KeyCode.Return, character = '\n' };
            using var evt = KeyDownEvent.GetPooled(native);
            target.SendEvent(evt);
        }

        private static IEnumerator WaitForDialogLayout(Func<bool> condition, string target)
        {
            var timeout = EditorApplication.timeSinceStartup + 10d;
            while (!condition() && EditorApplication.timeSinceStartup < timeout)
                yield return null;
            Assert.That(condition(), Is.True, $"Workbench did not lay out {target}.");
        }

        private ResourceEntryEdits.Draft Capture(params string[] guids) => ResourceEntryEdits.Capture(_settings, guids);

        private static string DescribeSerializationDifference(Object asset, string before, string after)
        {
            if (string.Equals(before, after, StringComparison.Ordinal))
            {
                return asset.name;
            }

            var previous = ParseSerializedObject(before);
            var current = ParseSerializedObject(after);
            var changes = previous.Properties().Select(property => property.Name)
                .Union(current.Properties().Select(property => property.Name), StringComparer.Ordinal)
                .Where(name => !JToken.DeepEquals(previous[name], current[name]))
                .Take(12)
                .Select(name => DescribeField(name, previous[name], current[name]))
                .ToArray();
            return changes.Length == 0
                ? asset.name + " serialized property order or formatting changed."
                : asset.name + " changed top-level serialized fields:\n" + string.Join("\n", changes);

            static string DescribeField(string name, JToken previousValue, JToken currentValue)
            {
                var oldText = previousValue?.ToString(Formatting.None) ?? "<missing>";
                var newText = currentValue?.ToString(Formatting.None) ?? "<missing>";
                var index = 0;
                while (index < oldText.Length && index < newText.Length && oldText[index] == newText[index])
                {
                    index++;
                }
                return $"{name} at offset {index} ({oldText.Length} to {newText.Length} chars): " +
                    $"{Window(oldText, index)} -> {Window(newText, index)}";
            }

            static string Window(string value, int offset)
            {
                const int Limit = 144;
                var start = value.Length <= Limit ? 0 : Math.Max(0, offset - 48);
                var length = Math.Min(Limit, value.Length - start);
                return (start > 0 ? "…" : "") + value.Substring(start, length) +
                    (start + length < value.Length ? "…" : "");
            }
        }

        private static JObject ParseSerializedObject(string json)
        {
            var root = JObject.Parse(json);
            return root["MonoBehaviour"] as JObject ?? root;
        }

        private static void AssertUnrelatedAssetIsUnsaved(AnimationClip asset, string path, byte[] savedBytes)
        {
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(savedBytes), "The official Groups window must not save unrelated assets.");
            Assert.That(EditorUtility.IsDirty(asset), Is.True);
            Assert.That(asset.frameRate, Is.EqualTo(41));
        }

        private static IEnumerator WaitForGroups(EditorWindow window, AddressableAssetGroup group, params string[] entries)
        {
            var deadline = EditorApplication.timeSinceStartup + 10;
            while (!GroupsTreeContains(window, group, entries) && EditorApplication.timeSinceStartup < deadline)
            {
                window.Repaint();
                yield return null;
            }
            Assert.That(GroupsTreeContains(window, group, entries), Is.True, "The actual Groups tree must reflect the batch or undo.");
        }

        private static bool GroupsTreeContains(EditorWindow window, AddressableAssetGroup group, params string[] entries)
        {
            var editor = GetGroupsEditor(window);
            var tree = editor?.GetType().GetField("m_EntryTree", GroupsTreeFields).GetValue(editor);
            if (tree == null)
            {
                return false;
            }
            var rootProperty = tree.GetType().GetProperty("Root", GroupsTreeFields) ??
                tree.GetType().GetProperty("rootItem", GroupsTreeFields);
            var root = rootProperty?.GetValue(tree);
            var groupItem = Descendants(root).SingleOrDefault(item =>
                item.GetType().GetField("group", GroupsTreeFields)?.GetValue(item) is AddressableAssetGroup candidate && candidate == group);
            if (groupItem == null)
            {
                return false;
            }
            var guids = Descendants(groupItem).Select(item => item.GetType().GetField("entry", GroupsTreeFields)?.GetValue(item))
                .OfType<AddressableAssetEntry>().Select(entry => entry.guid).ToHashSet(StringComparer.Ordinal);
            return entries.All(guids.Contains);

            static IEnumerable<object> Descendants(object item)
            {
                if (item?.GetType().GetProperty("children", GroupsTreeFields)?.GetValue(item) is IEnumerable children)
                {
                    foreach (var child in children)
                    {
                        if (child != null)
                        {
                            yield return child;
                            foreach (var descendant in Descendants(child))
                            {
                                yield return descendant;
                            }
                        }
                    }
                }
            }
        }

        private static object GetGroupsEditor(EditorWindow window) =>
            window.GetType().GetField("m_GroupEditor", GroupsTreeFields).GetValue(window);

        private string Asset(string leaf, string folder = null)
        {
            var path = (folder ?? _assetFolder) + "/" + leaf + ".txt";
            File.WriteAllText(path, leaf);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var guid = AssetDatabase.AssetPathToGUID(path);
            Assert.That(guid, Has.Length.EqualTo(32));
            return guid;
        }

        private void Register(string guid, AddressableAssetGroup group, string address)
        {
            var entry = _settings.CreateOrMoveEntry(guid, group, postEvent: false);
            Assert.That(entry, Is.Not.Null);
            entry.SetAddress(address, postEvent: false);
        }

        private static Dictionary<string, string> Addresses(params (string Guid, string Address)[] pairs) =>
            pairs.ToDictionary(pair => pair.Guid, pair => pair.Address, StringComparer.Ordinal);
    }
}
