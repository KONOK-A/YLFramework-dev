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
using UnityEngine;
using UnityEngine.TestTools;
using YLFramework.Editor.Resource;
using Object = UnityEngine.Object;
using PackingMode = UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema.BundlePackingMode;
using PathTemplate = YLFramework.Editor.Resource.ResourceGroupPolicyEdits.PathTemplate;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables")]
    public sealed class ResourceWorkbenchGroupLifecycleTests
    {
        private string _root;
        private AddressableAssetSettings _settings;

        [SetUp]
        public void SetUp()
        {
            string name = "YLGroupLifecycle-" + Guid.NewGuid().ToString("N");
            Assert.That(AssetDatabase.CreateFolder("Assets", name), Has.Length.EqualTo(32));
            _root = "Assets/" + name;
            _settings = AddressableAssetSettings.Create(_root + "/Config", "Settings", true, true);
            AssetDatabase.SaveAssetIfDirty(_settings);
            foreach (var group in _settings.groups.Where(item => item))
            {
                AssetDatabase.SaveAssetIfDirty(group);
                foreach (var schema in group.Schemas.Where(item => item))
                {
                    AssetDatabase.SaveAssetIfDirty(schema);
                }
            }
        }

        [TearDown]
        public void TearDown()
        {
            if (AssetDatabase.IsValidFolder(_root))
            {
                Assert.That(AssetDatabase.DeleteAsset(_root), Is.True);
            }
        }

        [TestCase(false, PackingMode.PackTogether)]
        [TestCase(true, PackingMode.PackTogetherByLabel)]
        public void CreateSelectDefaultAndDeleteUseOfficialAssetsWithoutDeletingContent(bool isRemote, PackingMode packing)
        {
            using var projectDefault = new FixtureDefaultRegistration(_settings, _root);
            var oldDefault = ResourceGroupLifecycleEdits.GetDefault(_settings).Group;
            var template = isRemote ? PathTemplate.Remote : PathTemplate.Local;
            var create = ResourceGroupLifecycleEdits.PreviewCreate(_settings, "Workbench Group", template, packing);
            AssertAllowed(create);
            Assert.That(create.Paths.Skip(1).All(path => !File.Exists(path) && !File.Exists(path + ".meta")), Is.True);
            var group = ResourceGroupLifecycleEdits.Apply(create);
            Assert.That(group.Name, Is.EqualTo("Workbench Group"));
            Assert.That(group.Schemas.Select(schema => schema.GetType()), Is.EquivalentTo(new[]
            {
                typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema)
            }));
            Assert.That(group.Schemas.All(schema => schema.Group == group), Is.True);
            Assert.That(create.Paths.Skip(1).All(path => File.Exists(path) && File.Exists(path + ".meta")), Is.True);

            var bundled = group.GetSchema<BundledAssetGroupSchema>();
            Assert.That(bundled.BuildPath.Id, Is.EqualTo(_settings.profileSettings.GetProfileDataByName(isRemote
                ? AddressableAssetSettings.kRemoteBuildPath : AddressableAssetSettings.kLocalBuildPath).Id));
            Assert.That(bundled.LoadPath.Id, Is.EqualTo(_settings.profileSettings.GetProfileDataByName(isRemote
                ? AddressableAssetSettings.kRemoteLoadPath : AddressableAssetSettings.kLocalLoadPath).Id));
            Assert.That(bundled.BundleMode, Is.EqualTo(packing));
            Assert.That(ResourceGroupLifecycleEdits.GetDefault(_settings), Is.EqualTo((oldDefault, false)));

            string entryPath = _root + "/Keep.asset";
            AssetDatabase.CreateAsset(new AnimationClip { frameRate = 30 }, entryPath);
            string guid = AssetDatabase.AssetPathToGUID(entryPath);
            byte[] data = File.ReadAllBytes(entryPath);
            byte[] meta = File.ReadAllBytes(entryPath + ".meta");
            _settings.CreateOrMoveEntry(guid, group, postEvent: false);
            AssetDatabase.SaveAssetIfDirty(group);
            AssetDatabase.SaveAssetIfDirty(_settings);

            var stale = ResourceGroupLifecycleEdits.PreviewDelete(_settings, group);
            AssertAllowed(stale);
            var setDefault = ResourceGroupLifecycleEdits.PreviewSetDefault(_settings, group);
            AssertAllowed(setDefault);
            Assert.That(setDefault.PreviousDefault, Is.SameAs(oldDefault));
            Assert.That(setDefault.Paths, Is.EqualTo(new[] { AssetDatabase.GetAssetPath(_settings) }));
            ResourceGroupLifecycleEdits.Apply(setDefault);
            Assert.That(ResourceGroupLifecycleEdits.GetDefault(_settings), Is.EqualTo((group, false)));
            Assert.Throws<ResourceGroupLifecycleEdits.BlockedException>(() => ResourceGroupLifecycleEdits.Apply(stale));

            ResourceGroupLifecycleEdits.Apply(ResourceGroupLifecycleEdits.PreviewSetDefault(_settings, oldDefault));
            var delete = ResourceGroupLifecycleEdits.PreviewDelete(_settings, group);
            AssertAllowed(delete);
            Assert.That(delete.EntryCount, Is.EqualTo(1));
            Assert.That(delete.Paths.Skip(1), Is.EquivalentTo(create.Paths.Skip(1)));
            ResourceGroupLifecycleEdits.Apply(delete);
            Assert.That(delete.Paths.Skip(1).All(path => !File.Exists(path) && !File.Exists(path + ".meta")), Is.True);
            Assert.That(_settings.FindAssetEntry(guid), Is.Null);
            Assert.That(AssetDatabase.AssetPathToGUID(entryPath), Is.EqualTo(guid));
            Assert.That(File.ReadAllBytes(entryPath), Is.EqualTo(data));
            Assert.That(File.ReadAllBytes(entryPath + ".meta"), Is.EqualTo(meta));
        }

        [Test]
        public void ReadDefaultAndNameCollisionsLeaveFilesAndDirtyStateUnchanged()
        {
            var oldDefault = _settings.DefaultGroup;
            using (var state = new SerializedObject(_settings))
            {
                state.FindProperty("m_DefaultGroup").stringValue = "stale-default-id";
                state.ApplyModifiedPropertiesWithoutUndo();
            }
            AssetDatabase.SaveAssetIfDirty(_settings);
            string settingsPath = AssetDatabase.GetAssetPath(_settings);
            byte[] original = File.ReadAllBytes(settingsPath);

            Assert.That(ResourceGroupLifecycleEdits.GetDefault(_settings), Is.EqualTo((oldDefault, true)));
            Assert.That(ResourceGroupLifecycleEdits.PreviewDelete(_settings, oldDefault).CanApply, Is.False);
            Assert.That(CreatePreview(oldDefault.Name.ToUpperInvariant()).CanApply, Is.False);
            Assert.That(CreatePreview("COM1").CanApply, Is.False);
            Assert.That(CreatePreview("invalid/name").CanApply, Is.False);

            var candidate = CreatePreview("New");
            AssertAllowed(candidate);
            string claim = candidate.Paths[2] + ".meta";
            File.WriteAllText(claim, "existing orphaned metadata");
            try
            {
                var error = Assert.Throws<ResourceGroupLifecycleEdits.BlockedException>(() => ResourceGroupLifecycleEdits.Apply(candidate));
                Assert.That(error.Preview.Problems.Any(problem => problem.Path == candidate.Paths[2]), Is.True);
                Assert.That(File.ReadAllText(claim), Is.EqualTo("existing orphaned metadata"));
                Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(original));
                Assert.That(EditorUtility.IsDirty(_settings), Is.False);
            }
            finally
            {
                File.Delete(claim);
            }
        }

        [Test]
        public void MissingGroupAndSchemaDirectoriesArePreviewedOnceAndRolledBack()
        {
            const string GroupName = "New Group";
            string config = _root + "/WithoutGroups";
            var settings = AddressableAssetSettings.Create(config, "Settings", false, true);
            string settingsPath = AssetDatabase.GetAssetPath(settings);
            string groupFolder = config + "/AssetGroups";
            string schemaFolder = groupFolder + "/Schemas";
            var expectedFolders = new[] { groupFolder, schemaFolder };
            var expectedAssets = new[]
            {
                settingsPath,
                groupFolder + "/" + GroupName + ".asset",
                schemaFolder + "/" + GroupName + "_BundledAssetGroupSchema.asset",
                schemaFolder + "/" + GroupName + "_ContentUpdateGroupSchema.asset"
            };
            byte[] settingsBytes = File.ReadAllBytes(settingsPath);
            byte[] settingsMeta = File.ReadAllBytes(settingsPath + ".meta");
            Assert.That(expectedFolders.Any(Directory.Exists), Is.False, "The fixture starts without either directory.");

            var preview = ResourceGroupLifecycleEdits.PreviewCreate(
                settings, GroupName, PathTemplate.Local, PackingMode.PackTogether);
            AssertAllowed(preview);
            Assert.That(preview.Paths, Is.EqualTo(expectedAssets));
            Assert.That(preview.NewFolders, Is.EqualTo(expectedFolders));
            Assert.That(expectedFolders.Any(Directory.Exists), Is.False, "Preview only describes the directories.");
            Assert.That(expectedFolders.Any(path => File.Exists(path + ".meta")), Is.False);

            var interrupted = new IOException("Fixture stopped after creating the first schema.");
            Assert.That(Assert.Throws<IOException>(() => ResourceGroupLifecycleEdits.Apply(preview, type =>
            {
                if (type == typeof(ContentUpdateGroupSchema))
                {
                    Assert.That(
                        expectedFolders.All(path => Directory.Exists(path) && File.Exists(path + ".meta")), Is.True);
                    Assert.That(File.Exists(expectedAssets[2]), Is.True);
                    throw interrupted;
                }
            })), Is.SameAs(interrupted));
            Assert.That(expectedFolders.Any(path => Directory.Exists(path) || File.Exists(path + ".meta")), Is.False);
            Assert.That(expectedAssets.Skip(1).Any(path => File.Exists(path) || File.Exists(path + ".meta")), Is.False);
            Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(settingsBytes));
            Assert.That(File.ReadAllBytes(settingsPath + ".meta"), Is.EqualTo(settingsMeta));
            Assert.That(settings.groups, Is.Empty);
            Assert.That(EditorUtility.IsDirty(settings), Is.False);

            string existingFolderGuid = AssetDatabase.CreateFolder(config, "AssetGroups");
            Assert.That(existingFolderGuid, Has.Length.EqualTo(32));
            var stale = Assert.Throws<ResourceGroupLifecycleEdits.BlockedException>(() =>
                ResourceGroupLifecycleEdits.Apply(preview));
            Assert.That(stale.Message, Does.Contain("操作范围已变化"));
            Assert.That(stale.Preview.Paths, Is.EqualTo(expectedAssets));
            Assert.That(stale.Preview.NewFolders, Is.EqualTo(new[] { schemaFolder }));
            Assert.That(Directory.Exists(schemaFolder) || File.Exists(schemaFolder + ".meta"), Is.False);
            Assert.That(expectedAssets.Skip(1).Any(path => File.Exists(path) || File.Exists(path + ".meta")), Is.False);

            var current = ResourceGroupLifecycleEdits.PreviewCreate(
                settings, GroupName, PathTemplate.Local, PackingMode.PackTogether);
            AssertAllowed(current);
            var group = ResourceGroupLifecycleEdits.Apply(current);
            Assert.That(AssetDatabase.GetAssetPath(group), Is.EqualTo(expectedAssets[1]));
            Assert.That(expectedAssets.Skip(1).All(path => File.Exists(path) && File.Exists(path + ".meta")), Is.True);
            Assert.That(AssetDatabase.AssetPathToGUID(groupFolder), Is.EqualTo(existingFolderGuid));
            Assert.That(Directory.Exists(schemaFolder) && File.Exists(schemaFolder + ".meta"), Is.True);
        }

        [Test]
        public void DeleteRefusesSchemaSharedByAnotherGroupAndDirtySettings()
        {
            var group = ResourceGroupLifecycleEdits.Apply(CreatePreview("First"));
            var other = ResourceGroupLifecycleEdits.Apply(CreatePreview("Second"));
            string path = AssetDatabase.GetAssetPath(group);
            other.Schemas.Add(group.GetSchema<BundledAssetGroupSchema>());
            var preview = ResourceGroupLifecycleEdits.PreviewDelete(_settings, group);
            Assert.That(preview.Problems.Any(problem => problem.Target == other), Is.True);
            other.Schemas.Remove(group.GetSchema<BundledAssetGroupSchema>());

            EditorUtility.SetDirty(_settings);
            preview = ResourceGroupLifecycleEdits.PreviewDelete(_settings, group);
            Assert.That(preview.Problems.Any(problem => problem.Target == _settings), Is.True);
            Assert.That(File.Exists(path), Is.True);
            AssetDatabase.SaveAssetIfDirty(_settings);

            var confirmed = ResourceGroupLifecycleEdits.PreviewDelete(_settings, group);
            AssertAllowed(confirmed);
            var foreign = AddressableAssetSettings.Create(_root + "/ForeignConfig", "Settings", false, true);
            AssetDatabase.SaveAssetIfDirty(foreign);
            string foreignPath = AssetDatabase.GetAssetPath(foreign);
            byte[] disk = File.ReadAllBytes(foreignPath);
            byte[] meta = File.ReadAllBytes(foreignPath + ".meta");
            foreign.groups.Add(group);
            EditorUtility.SetDirty(foreign);
            int draftCount = EditorUtility.GetDirtyCount(foreign);
            try
            {
                Assert.That(AssetDatabase.GetDependencies(foreignPath, recursive: false), Does.Not.Contain(path),
                    "The reference exists only in the live draft.");
                var blocked = Assert.Throws<ResourceGroupLifecycleEdits.BlockedException>(() =>
                    ResourceGroupLifecycleEdits.Apply(confirmed));
                Assert.That(blocked.Preview.Problems.Any(problem => problem.Target == foreign && problem.Path == foreignPath), Is.True);
                Assert.That(File.Exists(path), Is.True);
                Assert.That(foreign.groups, Does.Contain(group));
                Assert.That(EditorUtility.IsDirty(foreign), Is.True);
                Assert.That(EditorUtility.GetDirtyCount(foreign), Is.EqualTo(draftCount));
                Assert.That(File.ReadAllBytes(foreignPath), Is.EqualTo(disk));
                Assert.That(File.ReadAllBytes(foreignPath + ".meta"), Is.EqualTo(meta));
            }
            finally
            {
                foreign.groups.Remove(group);
                EditorUtility.ClearDirty(foreign);
            }
        }

        [Test]
        public void DirtyPrefabChildrenBlockOnceAndLocateTheMainAsset()
        {
            string path = _root + "/ChildDrafts.prefab";
            var transient = new GameObject("Root");
            var child = new GameObject("Child");
            child.transform.SetParent(transient.transform, worldPositionStays: false);
            try
            {
                Assert.That(PrefabUtility.SaveAsPrefabAsset(transient, path), Is.Not.Null);
            }
            finally
            {
                Object.DestroyImmediate(transient);
            }

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var persistentChild = prefab.transform.GetChild(0);
            var dirtyObjects = new Object[] { prefab, persistentChild.gameObject, persistentChild };
            Assert.That(
                dirtyObjects.All(asset => EditorUtility.IsPersistent(asset) && AssetDatabase.GetAssetPath(asset) == path),
                Is.True);
            byte[] prefabBytes = File.ReadAllBytes(path);
            byte[] prefabMeta = File.ReadAllBytes(path + ".meta");
            try
            {
                prefab.layer = 7;
                persistentChild.gameObject.layer = 9;
                persistentChild.localPosition = new Vector3(1, 2, 3);
                foreach (var asset in dirtyObjects)
                {
                    EditorUtility.SetDirty(asset);
                }
                Assert.That(dirtyObjects.All(EditorUtility.IsDirty), Is.True);
                var originalDirtyCounts = dirtyObjects.Select(EditorUtility.GetDirtyCount).ToArray();

                var preview = CreatePreview("Blocked On Prefab");
                Assert.That(preview.CanApply, Is.False);
                Assert.That(preview.Problems.Where(problem => problem.Path == path).Single().Target, Is.SameAs(prefab));
                Assert.Throws<ResourceGroupLifecycleEdits.BlockedException>(() =>
                    ResourceGroupLifecycleEdits.Apply(preview));
                Assert.That(dirtyObjects.Select(EditorUtility.GetDirtyCount), Is.EqualTo(originalDirtyCounts));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(prefabBytes));
                Assert.That(File.ReadAllBytes(path + ".meta"), Is.EqualTo(prefabMeta));
                Assert.That(prefab.layer, Is.EqualTo(7));
                Assert.That(persistentChild.gameObject.layer, Is.EqualTo(9));
                Assert.That(persistentChild.localPosition, Is.EqualTo(new Vector3(1, 2, 3)));
            }
            finally
            {
                foreach (var asset in dirtyObjects.Reverse())
                {
                    EditorUtility.ClearDirty(asset);
                }
            }
        }

        [Test]
        public void BusyImportCallbacksBlockUntilTheRegistryIsIdle()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            Assert.That(
                ResourceGroupLifecycleEdits.AssetImports.GetStatus(),
                Is.EqualTo(ResourceGroupLifecycleEdits.ImportStatus.Ready));
            var confirmed = CreatePreview("Busy Import");
            AssertAllowed(confirmed);
            var settingsPath = AssetDatabase.GetAssetPath(_settings);
            byte[] settingsBytes = File.ReadAllBytes(settingsPath);
            byte[] settingsMeta = File.ReadAllBytes(settingsPath + ".meta");
            var callbacks = ReadImportCallbacks();
            var handler = ReadImportHandler();
            var invoking = handler.GetType().GetField("m_IsInvoking", BindingFlags.Instance | BindingFlags.NonPublic);
            var initialValue = invoking.GetValue(handler);
            Assert.That(initialValue, Is.False);
            try
            {
                invoking.SetValue(handler, true);
                Assert.That(
                    ResourceGroupLifecycleEdits.AssetImports.GetStatus(),
                    Is.EqualTo(ResourceGroupLifecycleEdits.ImportStatus.Busy));
                var blocked = Assert.Throws<ResourceGroupLifecycleEdits.BlockedException>(() =>
                    ResourceGroupLifecycleEdits.Apply(confirmed));
                Assert.That(blocked.Message, Does.Contain("导入回调正在执行"));
                Assert.That(blocked.Message, Does.Not.Contain("不受支持"));
                Assert.That(confirmed.Paths.Skip(1).Any(path => File.Exists(path) || File.Exists(path + ".meta")), Is.False);
            }
            finally
            {
                invoking.SetValue(handler, initialValue);
            }
            Assert.That(
                ResourceGroupLifecycleEdits.AssetImports.GetStatus(),
                Is.EqualTo(ResourceGroupLifecycleEdits.ImportStatus.Ready));
            Assert.That(ReadImportCallbacks(), Is.EqualTo(callbacks));
            Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(settingsBytes));
            Assert.That(File.ReadAllBytes(settingsPath + ".meta"), Is.EqualTo(settingsMeta));
            AssertAllowed(CreatePreview("Busy Import"));
        }

        [UnityTest]
        public IEnumerator OpenGroupsAndDirtyPrefabDoNotGetSavedAndSecondSchemaFailureRestoresAssets()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            string path = _root + "/Keep.prefab";
            var transient = new GameObject("Keep");
            GameObject prefab;
            try
            {
                prefab = PrefabUtility.SaveAsPrefabAsset(transient, path);
            }
            finally
            {
                Object.DestroyImmediate(transient);
            }
            Assert.That(prefab, Is.Not.Null);
            byte[] prefabBytes = File.ReadAllBytes(path);

            const string RegistrationKey = AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName;
            EditorBuildSettings.TryGetConfigObject(RegistrationKey, out Object previousRegistration);
            var cache = typeof(AddressableAssetSettingsDefaultObject).GetField("s_DefaultSettingsObject", BindingFlags.Static | BindingFlags.NonPublic);
            var previousCache = cache.GetValue(null);
            var windowType = typeof(AddressableAssetSettings).Assembly.GetType("UnityEditor.AddressableAssets.GUI.AddressableAssetsWindow");
            Assert.That(Resources.FindObjectsOfTypeAll(windowType), Is.Empty);
            EditorWindow window = null;
            try
            {
                var registration = ScriptableObject.CreateInstance<AddressableAssetSettingsDefaultObject>();
                AssetDatabase.CreateAsset(registration, _root + "/Registration.asset");
                using (var data = new SerializedObject(registration))
                {
                    data.FindProperty("m_AddressableAssetSettingsGuid").stringValue =
                        AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(_settings));
                    data.ApplyModifiedPropertiesWithoutUndo();
                }
                AssetDatabase.SaveAssetIfDirty(registration);
                EditorBuildSettings.AddConfigObject(RegistrationKey, registration, true);
                cache.SetValue(null, null);
                Assert.That(EditorApplication.ExecuteMenuItem("Window/Asset Management/Addressables/Groups"), Is.True);
                window = (EditorWindow)Resources.FindObjectsOfTypeAll(windowType).Single();
                yield return null;
                Assert.That(ResourceGroupLifecycleEdits.HasOpenGroupsWindow, Is.True);

                prefab.layer = 7;
                EditorUtility.SetDirty(prefab);
                var blocked = CreatePreview("Recovered");
                Assert.That(blocked.Problems.Any(problem => problem.Target == prefab && problem.Path == path), Is.True);
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(prefabBytes));
                prefab.layer = 0;
                AssetDatabase.SaveAssetIfDirty(prefab);

                var allowed = CreatePreview("Recovered");
                AssertAllowed(allowed);
                byte[] settingsBytes = File.ReadAllBytes(allowed.Paths[0]);
                string settingsId = AssetDatabase.AssetPathToGUID(allowed.Paths[0]);
                int callbackCount = 0;
                var failure = Assert.Throws<IOException>(() => ResourceGroupLifecycleEdits.Apply(allowed, type =>
                {
                    callbackCount++;
                    if (type == typeof(ContentUpdateGroupSchema))
                    {
                        Assert.That(File.Exists(allowed.Paths[2]), Is.True, "First schema must reach the real SDK save.");
                        prefab.layer = 9;
                        EditorUtility.SetDirty(prefab);
                        AssetDatabase.SaveAssets();
                    }
                }));
                Assert.That(failure.Message, Does.Contain("待保存资产").And.Contain(path));
                Assert.That(callbackCount, Is.EqualTo(2));
                Assert.That(EditorUtility.IsDirty(prefab), Is.True);
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(prefabBytes));
                Assert.That(File.ReadAllBytes(allowed.Paths[0]), Is.EqualTo(settingsBytes));
                Assert.That(AssetDatabase.AssetPathToGUID(allowed.Paths[0]), Is.EqualTo(settingsId));
                Assert.That(allowed.Paths.Skip(1).All(output => !File.Exists(output) && !File.Exists(output + ".meta")), Is.True);
                _settings = AssetDatabase.LoadAssetAtPath<AddressableAssetSettings>(allowed.Paths[0]);
                Assert.That(_settings.groups.Any(group => group && group.Name == "Recovered"), Is.False);
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                EditorBuildSettings.RemoveConfigObject(RegistrationKey);
                if (previousRegistration)
                {
                    EditorBuildSettings.AddConfigObject(RegistrationKey, previousRegistration, true);
                }
                cache.SetValue(null, previousCache);
            }
        }


        [Test]
        public void FailedDeleteRestoresSchemaFilesAndSettingsWithOriginalGuids()
        {
            using var projectDefault = new FixtureDefaultRegistration(_settings, _root);
            var oldDefault = ResourceGroupLifecycleEdits.GetDefault(_settings);
            var group = ResourceGroupLifecycleEdits.Apply(CreatePreview("Rollback"));
            var originalGroupIds = _settings.groups.Select(candidate => candidate.Guid).ToArray();
            string contentPath = _root + "/StillRegistered.asset";
            AssetDatabase.CreateAsset(new AnimationClip(), contentPath);
            string contentGuid = AssetDatabase.AssetPathToGUID(contentPath);
            const string Address = "phase2/rollback/content";
            _settings.CreateOrMoveEntry(contentGuid, group, postEvent: false).SetAddress(Address, postEvent: false);
            AssetDatabase.SaveAssetIfDirty(group);
            AssetDatabase.SaveAssetIfDirty(_settings);
            Assert.That(_settings.FindAssetEntry(contentGuid).address, Is.EqualTo(Address));
            var preview = ResourceGroupLifecycleEdits.PreviewDelete(_settings, group);
            AssertAllowed(preview);
            var original = preview.Paths.SelectMany(path => new[] { path, path + ".meta" }).ToDictionary(path => path, File.ReadAllBytes);
            var guids = preview.Paths.ToDictionary(path => path, path => AssetDatabase.AssetPathToGUID(path));
            var error = new InvalidOperationException("Fixture rejected deletion after the SDK cleared schemas.");
            var settings = _settings;
            settings.OnModification += Reject;
            try
            {
                Assert.That(Assert.Throws<InvalidOperationException>(() => ResourceGroupLifecycleEdits.Apply(preview)), Is.SameAs(error));
            }
            finally
            {
                if (settings)
                {
                    settings.OnModification -= Reject;
                }
            }

            foreach (var file in original)
            {
                Assert.That(File.ReadAllBytes(file.Key), Is.EqualTo(file.Value), file.Key);
            }
            foreach (var guid in guids)
            {
                Assert.That(AssetDatabase.AssetPathToGUID(guid.Key), Is.EqualTo(guid.Value), guid.Key);
            }
            _settings = AssetDatabase.LoadAssetAtPath<AddressableAssetSettings>(preview.Paths[0]);
            var restored = AssetDatabase.LoadAssetAtPath<AddressableAssetGroup>(preview.Paths[1]);
            Assert.That(_settings.groups, Does.Contain(restored));
            Assert.That(_settings.groups.Select(candidate => candidate.Guid), Is.EqualTo(originalGroupIds));
            Assert.That(ResourceGroupLifecycleEdits.GetDefault(_settings), Is.EqualTo(oldDefault));
            Assert.That(ResourceGroupPolicyEdits.ReadGroupSettings(restored), Is.SameAs(_settings));
            Assert.That(restored.Schemas.Count, Is.EqualTo(2));
            Assert.That(restored.Schemas.All(schema => schema && schema.Group == restored && !EditorUtility.IsDirty(schema)), Is.True);
            var restoredEntry = restored.GetAssetEntry(contentGuid);
            Assert.That(restoredEntry, Is.Not.Null);
            Assert.That(restoredEntry.address, Is.EqualTo(Address));
            Assert.That(_settings.FindAssetEntry(contentGuid), Is.SameAs(restoredEntry));
            Assert.That(new Object[] { _settings, restored }.Any(EditorUtility.IsDirty), Is.False);
            Assert.That(Resources.FindObjectsOfTypeAll<AddressableAssetGroup>().Count(candidate =>
                candidate && candidate.name == "Rollback" && ResourceGroupPolicyEdits.ReadGroupSettings(candidate) == _settings), Is.EqualTo(1));
            AssertAllowed(ResourceGroupLifecycleEdits.PreviewDelete(_settings, restored));

            void Reject(AddressableAssetSettings source, AddressableAssetSettings.ModificationEvent operation, object target)
            {
                if (source == settings && operation == AddressableAssetSettings.ModificationEvent.GroupRemoved)
                {
                    Assert.That(target, Is.SameAs(group));
                    // Populate the official negative lookup cache while the group is unregistered.
                    ResourceGroupsWindowRefresh.ClearLookup(settings);
                    Assert.That(settings.FindAssetEntry(contentGuid), Is.Null);
                    throw error;
                }
            }
        }

#if UNITY_6000_3_OR_NEWER
        [Test]
        public void CustomSharedBundleGroupRemainsSelectedAfterCreateDefaultChangeAndDelete()
        {
            var shared = ResourceGroupLifecycleEdits.Apply(CreatePreview("Shared"));
            _settings.SharedBundleSettings = UnityEditor.AddressableAssets.Build.SharedBundleSettings.CustomGroup;
            _settings.SharedBundleSettingsCustomGroupIndex = _settings.groups.IndexOf(shared);
            EditorUtility.SetDirty(_settings);
            AssetDatabase.SaveAssetIfDirty(_settings);
            Assert.That(_settings.GetSharedBundleGroup(), Is.SameAs(shared));
            Assert.That(ResourceGroupLifecycleEdits.PreviewDelete(_settings, shared).CanApply, Is.False);

            var other = ResourceGroupLifecycleEdits.Apply(CreatePreview("Other"));
            Assert.That(_settings.GetSharedBundleGroup(), Is.SameAs(shared));
            var oldDefault = ResourceGroupLifecycleEdits.GetDefault(_settings).Group;
            ResourceGroupLifecycleEdits.Apply(ResourceGroupLifecycleEdits.PreviewSetDefault(_settings, other));
            ResourceGroupLifecycleEdits.Apply(ResourceGroupLifecycleEdits.PreviewSetDefault(_settings, oldDefault));
            ResourceGroupLifecycleEdits.Apply(ResourceGroupLifecycleEdits.PreviewDelete(_settings, other));
            Assert.That(_settings.GetSharedBundleGroup(), Is.SameAs(shared));
        }
#endif

        [Test]
        public void NonDefaultGroupCreationPreservesDefaultSettingsAndUnrelatedImportObserver()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var projectDefault = AddressableAssetSettingsDefaultObject.GetSettings(false);
            Assert.That(projectDefault, Is.Not.Null, "The Addressables test host supplies persisted default Settings.");
            Assert.That(projectDefault, Is.Not.SameAs(_settings));
            Assert.That(EditorUtility.IsDirty(projectDefault), Is.False);
            var defaultGroups = projectDefault.groups.ToArray();
            string defaultPath = AssetDatabase.GetAssetPath(projectDefault);
            byte[] defaultBytes = File.ReadAllBytes(defaultPath);
            byte[] defaultMeta = File.ReadAllBytes(defaultPath + ".meta");

            EditorUtility.SetDirty(projectDefault);
            try
            {
                var blocked = CreatePreview("Foreign Group");
                Assert.That(blocked.Problems.Any(problem => problem.Target == projectDefault && problem.Path == defaultPath), Is.True);
                Assert.Throws<ResourceGroupLifecycleEdits.BlockedException>(() => ResourceGroupLifecycleEdits.Apply(blocked));
                Assert.That(EditorUtility.IsDirty(projectDefault), Is.True);
                Assert.That(File.ReadAllBytes(defaultPath), Is.EqualTo(defaultBytes));
            }
            finally
            {
                EditorUtility.ClearDirty(projectDefault);
            }

            Assert.That(AssetDatabase.CreateFolder(_root, "Resources"), Has.Length.EqualTo(32));
            string resourcePath = _root + "/Resources/Unrelated.asset";
            AssetDatabase.CreateAsset(new AnimationClip(), resourcePath);
            var callbacks = ReadImportCallbacks();
            Assert.That(callbacks.Any(callback => ReferenceEquals(callback.Target, projectDefault)), Is.True);
            int foreignNotifications = 0;
            AddressableAssetSettings.OnModificationGlobal += Observe;
            try
            {
                var allowed = CreatePreview("Foreign Group");
                AssertAllowed(allowed);
                var group = ResourceGroupLifecycleEdits.Apply(allowed, type =>
                {
                    if (type == typeof(BundledAssetGroupSchema))
                    {
                        int before = foreignNotifications;
                        AssetDatabase.ImportAsset(resourcePath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                        Assert.That(foreignNotifications, Is.GreaterThan(before), "The unrelated import must reach the default Settings observer.");
                    }
                });
                Assert.That(_settings.groups, Does.Contain(group));
                Assert.That(projectDefault.groups.Any(candidate => candidate && candidate.Guid == group.Guid), Is.False);
                Assert.That(projectDefault.groups, Is.EqualTo(defaultGroups));
                Assert.That(EditorUtility.IsDirty(projectDefault), Is.False);
                Assert.That(File.ReadAllBytes(defaultPath), Is.EqualTo(defaultBytes));
                Assert.That(File.ReadAllBytes(defaultPath + ".meta"), Is.EqualTo(defaultMeta));
                Assert.That(ReadImportCallbacks(), Is.EqualTo(callbacks));
            }
            finally
            {
                AddressableAssetSettings.OnModificationGlobal -= Observe;
            }

            void Observe(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object _)
            {
                if (settings == projectDefault && change == AddressableAssetSettings.ModificationEvent.BatchModification)
                {
                    ++foreignNotifications;
                }
            }
        }

        private static Delegate[] ReadImportCallbacks() =>
            ReadImportRegistry(out _).Values.Cast<Delegate>().SelectMany(callback => callback.GetInvocationList()).ToArray();

        private static object ReadImportHandler()
        {
            var type = typeof(AddressableAssetSettings).Assembly
                .GetType("UnityEditor.AddressableAssets.Settings.AddressablesAssetPostProcessor");
            return type.GetProperty("OnPostProcess", BindingFlags.Static | BindingFlags.Public).GetValue(null);
        }

        private static IDictionary ReadImportRegistry(out IList pending)
        {
            var handler = ReadImportHandler();
            const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
            pending = (IList)handler.GetType().GetField("m_RegisterQueue", Fields).GetValue(handler);
            return (IDictionary)handler.GetType().GetField("m_SortedInvocationList", Fields).GetValue(handler);
        }

        private sealed class FixtureDefaultRegistration : IDisposable
        {
            private const string Key = AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName;
            private const string BuildSettingsPath = "ProjectSettings/EditorBuildSettings.asset";
            private readonly Object _buildSettings;
            private readonly byte[] _previousBuildSettingsBytes;
            private bool _hasRegistrationChanged;
            private readonly Object _previousRegistration;
            private readonly FieldInfo _cache;
            private readonly object _previousCachedSettings;
            private readonly IDictionary _registered;
            private readonly IList _pending;
            private readonly DictionaryEntry[] _previousRegistered;
            private readonly object[] _previousPending;

            internal FixtureDefaultRegistration(AddressableAssetSettings settings, string root)
            {
                Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
                _buildSettings = Resources.FindObjectsOfTypeAll<Object>().Single(asset =>
                    asset && AssetDatabase.GetAssetPath(asset) == BuildSettingsPath);
                Assert.That(EditorUtility.IsDirty(_buildSettings), Is.False, "The test may only modify clean project registration.");
                _previousBuildSettingsBytes = File.ReadAllBytes(BuildSettingsPath);
                EditorBuildSettings.TryGetConfigObject(Key, out _previousRegistration);
                _cache = typeof(AddressableAssetSettingsDefaultObject).GetField("s_DefaultSettingsObject", BindingFlags.Static | BindingFlags.NonPublic);
                _previousCachedSettings = _cache.GetValue(null);
                _registered = ReadImportRegistry(out _pending);
                _previousRegistered = _registered.Keys.Cast<object>().Select(key => new DictionaryEntry(key, _registered[key])).ToArray();
                _previousPending = _pending.Cast<object>().ToArray();
                try
                {
                    // These tests also use raw SaveAssetIfDirty on their own Groups. Give that save a
                    // single project Settings owner. The separate foreign tests retain the host observers.
                    foreach (var bucket in _previousRegistered)
                    {
                        var keep = ((Delegate)bucket.Value).GetInvocationList().Where(IsRetained).ToArray();
                        if (keep.Length == 0)
                        {
                            _registered.Remove(bucket.Key);
                        }
                        else
                        {
                            _registered[bucket.Key] = Delegate.Combine(keep);
                        }
                    }

                    for (int index = _pending.Count - 1; index >= 0; --index)
                    {
                        var item = _pending[index];
                        if (!IsRetained((Delegate)item.GetType().GetField("Item2").GetValue(item)))
                        {
                            _pending.RemoveAt(index);
                        }
                    }

                    var registration = ScriptableObject.CreateInstance<AddressableAssetSettingsDefaultObject>();
                    AssetDatabase.CreateAsset(registration, root + "/ActualDefault.asset");
                    using (var data = new SerializedObject(registration))
                    {
                        data.FindProperty("m_AddressableAssetSettingsGuid").stringValue =
                            AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(settings));
                        data.ApplyModifiedPropertiesWithoutUndo();
                    }
                    AssetDatabase.SaveAssetIfDirty(registration);
                    _hasRegistrationChanged = true;
                    EditorBuildSettings.AddConfigObject(Key, registration, true);
                    SaveBuildSettings();
                    Assert.That(File.ReadAllText(BuildSettingsPath),
                        Does.Contain(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(registration))));
                    _cache.SetValue(null, null);
                    Assert.That(AddressableAssetSettingsDefaultObject.GetSettings(false), Is.SameAs(settings));
                    Assert.That(ReadImportCallbacks().Where(callback => callback.Target is AddressableAssetSettings &&
                        callback.Method.Name == "OnPostprocessAllAssets")
                        .Select(callback => callback.Target), Is.EquivalentTo(new[] { settings }));
                }
                catch
                {
                    Dispose();
                    throw;
                }

                bool IsRetained(Delegate callback) =>
                    callback.Target is not AddressableAssetSettings owner || owner == settings ||
                    callback.Method.DeclaringType != typeof(AddressableAssetSettings) || callback.Method.Name != "OnPostprocessAllAssets";
            }

            private void SaveBuildSettings()
            {
                AssetDatabase.SaveAssetIfDirty(_buildSettings);
                if (EditorUtility.IsDirty(_buildSettings))
                {
                    using var save = new ResourceGroupLifecycleEdits.SaveScope(new[] { BuildSettingsPath });
                    AssetDatabase.SaveAssets();
                    save.ThrowIfRejected();
                }
                Assert.That(EditorUtility.IsDirty(_buildSettings), Is.False, "The host registration must be persisted.");
            }

            public void Dispose()
            {
                try
                {
                    if (_hasRegistrationChanged)
                    {
                        EditorBuildSettings.RemoveConfigObject(Key);
                        if (_previousRegistration)
                        {
                            EditorBuildSettings.AddConfigObject(Key, _previousRegistration, true);
                        }
                        SaveBuildSettings();
                        Assert.That(File.ReadAllBytes(BuildSettingsPath), Is.EqualTo(_previousBuildSettingsBytes));
                    }
                }
                finally
                {
                    _cache.SetValue(null, _previousCachedSettings);

                    _registered.Clear();
                    foreach (var bucket in _previousRegistered)
                    {
                        _registered.Add(bucket.Key, bucket.Value);
                    }

                    _pending.Clear();
                    foreach (var item in _previousPending)
                    {
                        _pending.Add(item);
                    }
                }
            }
        }


        private ResourceGroupLifecycleEdits.Preview CreatePreview(string name) =>
            ResourceGroupLifecycleEdits.PreviewCreate(_settings, name, PathTemplate.Local, PackingMode.PackTogether);

        private static void AssertAllowed(ResourceGroupLifecycleEdits.Preview preview) =>
            Assert.That(preview.CanApply, Is.True, string.Join("\n", preview.Problems.Select(problem => problem.Path + " " + problem.Message)));
    }
}
