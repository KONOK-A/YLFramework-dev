using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Resource;
using Object = UnityEngine.Object;
using Operation = YLFramework.Editor.Resource.ResourceGroupLifecycleEdits.Operation;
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

        [Test]
        public void GroupDialogsKeepConsequencesVisibleAndCollapseFileDetails()
        {
            var create = ResourceGroupLifecycleView.Create(_settings, null, Operation.Create, _ => { }, () => { });
            Assert.That(create.Q("workbench-group-lifecycle-result").childCount, Is.Zero);
            Assert.That(create.Q<Button>("workbench-group-lifecycle-apply").enabledSelf, Is.False);
            Assert.That(create.Q<Label>(className: "yl-lifecycle-warning").text, Does.Contain("磁盘").And.Contain("撤销"));
            Assert.That(create.Q<Label>(className: "yl-lifecycle-warning").parent, Is.SameAs(create));

            var group = ResourceGroupLifecycleEdits.Apply(CreatePreview("TestGroup"));
            var previous = ResourceGroupLifecycleEdits.GetDefault(_settings).Group;
            var setDefault = ResourceGroupLifecycleView.Create(_settings, group, Operation.SetDefault, _ => { }, () => { });
            Assert.That(setDefault.Q<Label>(className: "yl-lifecycle-summary").text,
                Does.Contain(previous.Name + " → TestGroup"));
            Assert.That(setDefault.Q<Label>(className: "yl-lifecycle-warning").text, Does.Contain("已有条目不移动"));

            var delete = ResourceGroupLifecycleView.Create(_settings, group, Operation.Delete, _ => { }, () => { });
            var details = delete.Q<Foldout>("workbench-group-lifecycle-paths");
            Assert.That(details, Is.Not.Null);
            Assert.That(details.value, Is.False);
            Assert.That(details.text, Does.Contain("删除 3 个文件").And.Contain("更新资源设置"));
            var visible = delete.Query<Label>().ToList().Where(label => !details.Contains(label)).Select(label => label.text);
            Assert.That(string.Join(" ", visible), Does.Contain("取消登记").And.Contain("保留").And.Contain("TestGroup"));
            details.value = true;
            var warning = delete.Q<Label>(className: "yl-lifecycle-warning");
            Assert.That(warning.parent, Is.SameAs(delete), "展开文件路径后，风险提示应留在滚动区外。");
            Assert.That(warning.text, Does.Contain("取消登记").And.Contain("保留原始资源文件")
                .And.Contain("立即写入磁盘").And.Contain("无法一步撤销"));
            var files = details.Query<Label>(className: "yl-policy-path-value").ToList().Select(label => label.text);
            Assert.That(files, Is.EquivalentTo(ResourceGroupLifecycleEdits.PreviewDelete(_settings, group).Paths));
        }

        [Test]
        public void DeletePreviewDistinguishesFolderEntriesFromAnUncheckedCount()
        {
            var group = ResourceGroupLifecycleEdits.Apply(CreatePreview("FolderGroup"));
            var folderGuid = AssetDatabase.CreateFolder(_root, "Items");
            _settings.CreateOrMoveEntry(folderGuid, group, postEvent: false);
            AssetDatabase.SaveAssetIfDirty(group);
            AssetDatabase.SaveAssetIfDirty(_settings);

            var delete = ResourceGroupLifecycleView.Create(_settings, group, Operation.Delete, _ => { }, () => { });
            var summary = delete.Q<Label>(className: "yl-lifecycle-summary");
            Assert.That(summary.text, Does.Contain("FolderGroup").And.Contain("1 个显式登记条目"));
            Assert.That(summary.enableRichText, Is.False);
            var paths = delete.Q<Foldout>("workbench-group-lifecycle-paths");
            Assert.That(paths, Is.Not.Null);
            Assert.That(delete.Query<Label>().ToList().Where(label => !paths.Contains(label)).Select(label => label.text),
                Has.Some.Contains("隐式子项"));

            var originalFlags = group.hideFlags;
            try
            {
                group.hideFlags |= HideFlags.NotEditable;
                var blocked = ResourceGroupLifecycleView.Create(_settings, group, Operation.Delete, _ => { }, () => { });
                Assert.That(blocked.Q<Button>("workbench-group-lifecycle-apply").enabledSelf, Is.False);
                Assert.That(blocked.Q<Label>(className: "yl-lifecycle-summary").text,
                    Does.Contain("FolderGroup").And.Not.Contain("0 个显式登记条目"));
            }
            finally
            {
                group.hideFlags = originalFlags;
            }
        }

        [Test]
        public void ExtractionRechecksItsNewGroupAndRegistersOnlyAfterFreshConfirmation()
        {
            using var registration = new FixtureDefaultRegistration(_settings, _root);
            var analysis = ResourceWorkbenchDeliveryTests.CreateExtractionFixture(_settings, _root);
            var draft = analysis.PrepareExtraction(_settings, analysis.Duplicates);
            Assert.That(draft.Review(_settings.DefaultGroup).Errors, Is.Empty);
            var preview = CreatePreview("Shared");
            AssertAllowed(preview);
            draft.BeforeCreate(preview);
            var group = ResourceGroupLifecycleEdits.Apply(preview);
            draft.AfterCreate(group);
            Assert.Throws<InvalidOperationException>(() => draft.Apply());
            Assert.That(group.entries, Is.Empty);
            Assert.That(File.Exists(AssetDatabase.GetAssetPath(group)), Is.True);

            var addresses = analysis.Duplicates.ToDictionary(item => item.Guid,
                item => "ui/" + Path.GetFileName(item.Path));
            var paths = analysis.Duplicates.Select(item => item.Path)
                .Concat(new[] { _root + "/LoginPanel.prefab", _root + "/ShopPanel.prefab" });
            var bytes = paths.SelectMany(path => new[] { path, path + ".meta" })
                .ToDictionary(path => path, File.ReadAllBytes);
            Assert.That(draft.Review(group, addresses).Errors, Is.Empty);
            Assert.That(draft.Apply(), Is.EqualTo(2));
            Assert.That(group.entries.Select(entry => entry.address), Is.EquivalentTo(addresses.Values));
            Assert.That(_settings.DefaultGroup.entries, Is.Empty);
            Undo.PerformUndo();
            Assert.That(group.entries, Is.Empty);
            Assert.That(_settings.groups.Contains(group), Is.True);
            Assert.That(analysis.Duplicates.All(item => _settings.FindAssetEntry(item.Guid) == null), Is.True);
            Undo.PerformRedo();
            foreach (var item in analysis.Duplicates)
            {
                Assert.That(group.GetAssetEntry(item.Guid).address, Is.EqualTo(addresses[item.Guid]));
            }
            foreach (var (path, content) in bytes)
            {
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(content), path);
            }
            Undo.ClearUndo(group);
        }

        [TestCase(PackingMode.PackSeparately)]
        [TestCase(PackingMode.PackTogetherByLabel)]
        public void NewExtractionGroupDoesNotPublishIntermediatePolicy(PackingMode packing)
        {
            using var registration = new FixtureDefaultRegistration(_settings, _root);
            var analysis = ResourceWorkbenchDeliveryTests.CreateExtractionFixture(_settings, _root);
            var draft = analysis.PrepareExtraction(_settings, analysis.Duplicates);
            var preview = ResourceGroupLifecycleEdits.PreviewCreate(_settings, "Shared", PathTemplate.Local, packing);
            AssertAllowed(preview);
            draft.BeforeCreate(preview);
            bool notified = false;
            AddressableAssetGroup group;
            AddressableAssetSettings.OnModificationGlobal += OnChange;
            try
            {
                group = ResourceGroupLifecycleEdits.Apply(preview);
            }
            finally
            {
                AddressableAssetSettings.OnModificationGlobal -= OnChange;
            }
            Assert.That(notified, Is.False);
            Assert.That(group.GetSchema<BundledAssetGroupSchema>().BundleMode, Is.EqualTo(packing));
            draft.AfterCreate(group);
            Assert.That(draft.Review(group).Errors, Is.Empty);
            Assert.That(group.entries, Is.Empty);

            void OnChange(AddressableAssetSettings sender, AddressableAssetSettings.ModificationEvent kind, object data)
            {
                if (sender == _settings && kind == AddressableAssetSettings.ModificationEvent.GroupSchemaModified &&
                    data is BundledAssetGroupSchema schema && schema.BundleMode == packing && schema.Group.Name == "Shared")
                {
                    notified = true;
                }
            }
        }

        [Test]
        public void NewGroupCannotMaskAnUpdatePolicyChangeInTheSavedNotification()
        {
            using var registration = new FixtureDefaultRegistration(_settings, _root);
            var analysis = ResourceWorkbenchDeliveryTests.CreateExtractionFixture(_settings, _root);
            var draft = analysis.PrepareExtraction(_settings, analysis.Duplicates);
            var preview = CreatePreview("Shared");
            AssertAllowed(preview);
            draft.BeforeCreate(preview);
            bool changed = false;
            AddressableAssetGroup group;
            AddressableAssetSettings.OnModificationGlobal += ChangeRule;
            try
            {
                group = ResourceGroupLifecycleEdits.Apply(preview);
            }
            finally
            {
                AddressableAssetSettings.OnModificationGlobal -= ChangeRule;
            }
            Assert.That(changed, Is.True);
            Assert.Throws<InvalidOperationException>(() => draft.AfterCreate(group));
            Assert.Throws<InvalidOperationException>(() => draft.Review(group));
            Assert.Throws<InvalidOperationException>(() => draft.Apply());
            Assert.That(group.entries, Is.Empty);
            Assert.That(_settings.FindGroup("Shared"), Is.SameAs(group));
            Assert.That(analysis.Duplicates.All(item => _settings.FindAssetEntry(item.Guid) == null), Is.True);

            void ChangeRule(AddressableAssetSettings sender, AddressableAssetSettings.ModificationEvent kind, object data)
            {
                // 只在工作台保存后发出的通知中修改。SDK 导入中也会发送同类型事件，彼时新组可能尚未就绪。
                if (sender != _settings || kind != AddressableAssetSettings.ModificationEvent.BatchModification ||
                    data is not string[] { Length: 0 } || changed)
                {
                    return;
                }
                var rule = _settings.FindGroup("Shared").GetSchema<ContentUpdateGroupSchema>();
                rule.StaticContent = !rule.StaticContent;
                changed = true;
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void NewGroupCannotMaskOtherChangesDuringExtraction(bool populateGroup)
        {
            using var registration = new FixtureDefaultRegistration(_settings, _root);
            var analysis = ResourceWorkbenchDeliveryTests.CreateExtractionFixture(_settings, _root);
            var draft = analysis.PrepareExtraction(_settings, analysis.Duplicates);
            var preview = CreatePreview("Shared");
            AssertAllowed(preview);
            draft.BeforeCreate(preview);
            var group = ResourceGroupLifecycleEdits.Apply(preview);
            if (populateGroup)
            {
                var path = _root + "/Other.asset";
                AssetDatabase.CreateAsset(new AnimationClip(), path);
                _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(path), group).SetAddress("other");
            }
            else
            {
                var source = _settings.FindGroup("UI_Panels");
                source.GetSchema<BundledAssetGroupSchema>().BundleMode = PackingMode.PackTogether;
            }
            Assert.Throws<InvalidOperationException>(() => draft.AfterCreate(group));
            Assert.Throws<InvalidOperationException>(() => draft.Apply());
            Assert.That(group.entries.Count, Is.EqualTo(populateGroup ? 1 : 0));
            Assert.That(_settings.groups.Contains(group), Is.True);
            Assert.That(analysis.Duplicates.All(item => _settings.FindAssetEntry(item.Guid) == null), Is.True);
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
        public void RenameRetainsDefaultEntriesAndAssetIdentitiesAcrossRefreshAndAnotherRename()
        {
            using var projectDefault = new FixtureDefaultRegistration(_settings, _root);
            var group = ResourceGroupLifecycleEdits.Apply(CreatePreview("Original Group"));
            ResourceGroupLifecycleEdits.Apply(ResourceGroupLifecycleEdits.PreviewSetDefault(_settings, group));
            string contentPath = _root + "/Unrelated.asset";
            AssetDatabase.CreateAsset(new AnimationClip { frameRate = 30 }, contentPath);
            string contentGuid = AssetDatabase.AssetPathToGUID(contentPath);
            const string Address = "group-rename/content";
            const string Label = "group-rename-label";
            _settings.AddLabel(Label, postEvent: false);
            var entry = _settings.CreateOrMoveEntry(contentGuid, group, postEvent: false);
            entry.SetAddress(Address, postEvent: false);
            entry.SetLabel(Label, true, postEvent: false);
            AssetDatabase.SaveAssetIfDirty(group);
            AssetDatabase.SaveAssetIfDirty(_settings);

            var preview = ResourceGroupLifecycleEdits.PreviewRename(_settings, group, "Renamed Group");
            Assert.That(ResourceGroupLifecycleEdits.CanRename(_settings, group), Is.True);
            AssertAllowed(preview);
            var settingsAndContent = new[] { preview.Paths[0], contentPath }.SelectMany(path => new[] { path, path + ".meta" })
                .ToDictionary(path => path, File.ReadAllBytes);
            var schemaTypes = group.Schemas.Select(schema => schema.GetType()).ToArray();
            string groupGuid = group.Guid;
            Assert.That(preview.RenameMoves.Select(move => move.Source), Is.EqualTo(preview.Paths.Skip(1)));
            Assert.That(preview.RenameMoves.Select(move => move.Destination), Is.EqualTo(new[]
            {
                _settings.GroupFolder.Replace('\\', '/') + "/Renamed Group.asset",
                _settings.GroupSchemaFolder.Replace('\\', '/') + "/Renamed Group_BundledAssetGroupSchema.asset",
                _settings.GroupSchemaFolder.Replace('\\', '/') + "/Renamed Group_ContentUpdateGroupSchema.asset"
            }));

            var renamed = ResourceGroupLifecycleEdits.Apply(preview);
            Assert.That(renamed, Is.SameAs(group));
            AssertRenameMoves(preview);
            Assert.That(File.ReadAllText(preview.RenameMoves[0].Destination), Does.Contain("m_GroupName: Renamed Group"));
            Assert.Throws<ResourceGroupLifecycleEdits.BlockedException>(() => ResourceGroupLifecycleEdits.Apply(preview));
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            Assert.That(ResourceGroupLifecycleEdits.GetDefault(_settings), Is.EqualTo((renamed, false)));
            Assert.That(renamed.Name, Is.EqualTo("Renamed Group"));
            Assert.That(renamed.name, Is.EqualTo(renamed.Name));
            Assert.That(renamed.Guid, Is.EqualTo(groupGuid));
            Assert.That(renamed.Schemas.Select(schema => schema.GetType()), Is.EquivalentTo(schemaTypes));
            Assert.That(renamed.Schemas.All(schema => schema.Group == renamed && !EditorUtility.IsDirty(schema)), Is.True);
            Assert.That(_settings.FindAssetEntry(contentGuid).parentGroup, Is.SameAs(renamed));
            Assert.That(renamed.GetAssetEntry(contentGuid).address, Is.EqualTo(Address));
            Assert.That(renamed.GetAssetEntry(contentGuid).labels, Does.Contain(Label));

            var repeat = ResourceGroupLifecycleEdits.PreviewRename(_settings, renamed, "Original Group");
            AssertAllowed(repeat);
            Assert.That(repeat.RenameMoves.Select(move => (move.Guid, move.LocalId)),
                Is.EqualTo(preview.RenameMoves.Select(move => (move.Guid, move.LocalId))));
            ResourceGroupLifecycleEdits.Apply(repeat);
            AssertRenameMoves(repeat);
            Assert.That(ResourceGroupLifecycleEdits.GetDefault(_settings), Is.EqualTo((renamed, false)));
            Assert.That(AssetDatabase.AssetPathToGUID(contentPath), Is.EqualTo(contentGuid));
            Assert.That(EditorUtility.IsDirty(_settings), Is.False);
            AssertOriginalFiles(settingsAndContent);
        }

        [Test]
        public void RenamePreservesGroupNameWhenEarlierEntryEditIsUndoneAndRedone()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            using var projectDefault = new FixtureDefaultRegistration(_settings, _root);
            var group = ResourceGroupLifecycleEdits.Apply(CreatePreview("Original Group"));
            string originalGroupGuid = group.Guid;
            string contentPath = _root + "/Entry.asset";
            AssetDatabase.CreateAsset(new AnimationClip(), contentPath);
            string guid = AssetDatabase.AssetPathToGUID(contentPath);
            const string Before = "rename-undo/before";
            const string After = "rename-undo/after";
            _settings.CreateOrMoveEntry(guid, group, postEvent: false).SetAddress(Before, postEvent: false);
            AssetDatabase.SaveAssetIfDirty(group);
            AssetDatabase.SaveAssetIfDirty(_settings);
            var edit = new ResourceEntryEdits.Edit { Addresses = new Dictionary<string, string> { [guid] = After } };
            Assert.That(ResourceEntryEdits.Capture(_settings, new[] { guid }).Apply(edit), Is.EqualTo(1));
            string originalPath = AssetDatabase.GetAssetPath(group);
            var configuration = ResourceConfigurationSave.Inspect(_settings, ResourceConfigurationSave.Scope.GroupsAndSchemas);
            Assert.That(ResourceConfigurationSave.Save(configuration).Saved, Does.Contain(originalPath));
            string sentinelPath = _root + "/Pending.asset";
            var sentinel = new AnimationClip { frameRate = 30 };
            AssetDatabase.CreateAsset(sentinel, sentinelPath);
            byte[] sentinelData = File.ReadAllBytes(sentinelPath);
            byte[] sentinelMeta = File.ReadAllBytes(sentinelPath + ".meta");
            sentinel.frameRate = 42;
            EditorUtility.SetDirty(sentinel);
            int dirtyCount = EditorUtility.GetDirtyCount(sentinel);
            try
            {
                Assert.That(ResourceGroupLifecycleEdits.HasOpenGroupsWindow, Is.False);
                var preview = ResourceGroupLifecycleEdits.PreviewRename(_settings, group, "Renamed Group");
                AssertAllowed(preview);
                var otherSettings = Resources.FindObjectsOfTypeAll<AddressableAssetSettings>()
                    .Where(settings => settings && settings != _settings)
                    .Select(settings => (Asset: settings, Path: AssetDatabase.GetAssetPath(settings)))
                    .Where(item => File.Exists(item.Path) && File.Exists(item.Path + ".meta"))
                    .Select(item => (item.Asset, item.Path, Guid: AssetDatabase.AssetPathToGUID(item.Path),
                        Data: File.ReadAllBytes(item.Path), Meta: File.ReadAllBytes(item.Path + ".meta"),
                        Json: EditorJsonUtility.ToJson(item.Asset, prettyPrint: true), DirtyCount: EditorUtility.GetDirtyCount(item.Asset)))
                    .ToArray();
                ResourceGroupLifecycleEdits.Apply(preview);
                foreach (var original in otherSettings)
                {
                    Assert.That(AssetDatabase.GetAssetPath(original.Asset), Is.EqualTo(original.Path));
                    Assert.That(AssetDatabase.AssetPathToGUID(original.Path), Is.EqualTo(original.Guid), original.Path);
                    Assert.That(File.ReadAllBytes(original.Path), Is.EqualTo(original.Data), original.Path);
                    Assert.That(File.ReadAllBytes(original.Path + ".meta"), Is.EqualTo(original.Meta), original.Path);
                    Assert.That(EditorUtility.GetDirtyCount(original.Asset), Is.EqualTo(original.DirtyCount), original.Path);
                    AssertUnchangedSettingsJson(original.Path, original.Json, EditorJsonUtility.ToJson(original.Asset, prettyPrint: true));
                }
                Assert.That(EditorUtility.GetDirtyCount(sentinel), Is.EqualTo(dirtyCount));
                Assert.That(sentinel.frameRate, Is.EqualTo(42));
                Assert.That(File.ReadAllBytes(sentinelPath), Is.EqualTo(sentinelData));
                Assert.That(File.ReadAllBytes(sentinelPath + ".meta"), Is.EqualTo(sentinelMeta));

                Undo.PerformUndo();
                AssertEntry(Before);

                Undo.PerformRedo();
                AssertEntry(After);

                void AssertEntry(string expectedAddress)
                {
                    var entry = _settings.FindAssetEntry(guid);
                    Assert.That(entry, Is.SameAs(group.GetAssetEntry(guid)));
                    Assert.That(entry.parentGroup, Is.SameAs(group));
                    Assert.That(entry.address, Is.EqualTo(expectedAddress));
                    Assert.That(_settings.groups, Does.Contain(group));
                    Assert.That(group.Guid, Is.EqualTo(originalGroupGuid));
                    Assert.That(group.Name, Is.EqualTo(preview.Name));
                    Assert.That(group.name, Is.EqualTo(preview.Name));
                    AssertRenameMoves(preview);
                }
            }
            finally
            {
                EditorUtility.ClearDirty(sentinel);
            }
        }

        private static void AssertUnchangedSettingsJson(string path, string before, string after)
        {
            if (before == after)
            {
                return;
            }

            var originalLines = before.Split('\n');
            var observedLines = after.Split('\n');
            int index = 0;
            while (index < originalLines.Length && index < observedLines.Length && originalLines[index] == observedLines[index])
            {
                ++index;
            }
            string expected = index < originalLines.Length ? originalLines[index] : "<end of Settings>";
            string observed = index < observedLines.Length ? observedLines[index] : "<end of Settings>";
            Assert.That(observed, Is.EqualTo(expected), $"Rename changed unrelated Settings {path} at serialized line {index + 1}.");
        }

        [Test]
        public void RenameRejectsUnsafeNamesSharedSchemasAndDestinationsClaimedAfterPreview()
        {
            var group = ResourceGroupLifecycleEdits.Apply(CreatePreview("Original"));
            var other = ResourceGroupLifecycleEdits.Apply(CreatePreview("Other"));
            Assert.That(ResourceGroupLifecycleEdits.PreviewRename(_settings, group, "other").CanApply, Is.False);
            foreach (var name in new[] { "Original", "original", "in/valid", " Name ", "Name.", ".hidden", "COM1 .asset", "CONOUT$" })
            {
                Assert.That(ResourceGroupLifecycleEdits.PreviewRename(_settings, group, name).CanApply, Is.False, name);
            }

            var schema = group.GetSchema<BundledAssetGroupSchema>();
            other.Schemas.Add(schema);
            try
            {
                var shared = ResourceGroupLifecycleEdits.PreviewRename(_settings, group, "Safe Name");
                Assert.That(shared.Problems.Any(problem => problem.Target == other), Is.True);
            }
            finally
            {
                other.Schemas.Remove(schema);
            }

            var confirmation = ResourceGroupLifecycleEdits.PreviewRename(_settings, group, "Safe Name");
            AssertAllowed(confirmation);
            var original = confirmation.Paths.SelectMany(path => new[] { path, path + ".meta" }).ToDictionary(path => path, File.ReadAllBytes);
            var schemaMove = confirmation.RenameMoves[1];
            string sourceMeta = schemaMove.Source + ".meta";
            string changedMeta = File.ReadAllText(sourceMeta).Replace("guid: " + schemaMove.Guid, "guid: " + Guid.NewGuid().ToString("N"));
            File.WriteAllText(sourceMeta, changedMeta);
            try
            {
                var blocked = Assert.Throws<ResourceGroupLifecycleEdits.BlockedException>(() => ResourceGroupLifecycleEdits.Apply(confirmation));
                Assert.That(blocked.Preview.Problems.Any(problem => problem.Path == schemaMove.Source && problem.Message.Contains("GUID")), Is.True);
                Assert.That(File.ReadAllText(sourceMeta), Is.EqualTo(changedMeta));
            }
            finally
            {
                File.WriteAllBytes(sourceMeta, original[sourceMeta]);
            }
            string destination = confirmation.RenameMoves[1].Destination;
            string claim = destination + ".meta";
            File.WriteAllText(claim, "fixture owns this orphaned .meta");
            try
            {
                var blocked = Assert.Throws<ResourceGroupLifecycleEdits.BlockedException>(() => ResourceGroupLifecycleEdits.Apply(confirmation));
                Assert.That(blocked.Preview.Problems.Any(problem => problem.Path == destination), Is.True);
                Assert.That(File.ReadAllText(claim), Is.EqualTo("fixture owns this orphaned .meta"));
                Assert.That(confirmation.RenameMoves.All(move => !File.Exists(move.Destination)), Is.True);
                AssertOriginalFiles(original);
            }
            finally
            {
                File.Delete(claim);
            }
        }

        [Test]
        public void RenameRollbackPreservesSettingsWrittenExternallyDuringTheNotification()
        {
            using var projectDefault = new FixtureDefaultRegistration(_settings, _root);
            var group = ResourceGroupLifecycleEdits.Apply(CreatePreview("Original"));
            var preview = ResourceGroupLifecycleEdits.PreviewRename(_settings, group, "Rejected");
            AssertAllowed(preview);
            string settingsPath = preview.Paths[0];
            string settingsGuid = AssetDatabase.AssetPathToGUID(settingsPath);
            byte[] originalSettings = File.ReadAllBytes(settingsPath);
            byte[] originalSettingsMeta = File.ReadAllBytes(settingsPath + ".meta");
            var originalGroupFiles = preview.Paths.Skip(1).SelectMany(path => new[] { path, path + ".meta" })
                .ToDictionary(path => path, File.ReadAllBytes);
            const string NewLabel = "externally-saved-label";
            byte[] writtenSettings = null;
            var settings = _settings;
            settings.OnModification += WriteSettings;
            try
            {
                var failure = Assert.Throws<IOException>(() => ResourceGroupLifecycleEdits.Apply(preview));
                Assert.That(failure.Message, Does.Contain(settingsPath).And.Contain("已保留现有内容"));
            }
            finally
            {
                settings.OnModification -= WriteSettings;
            }

            Assert.That(writtenSettings, Is.Not.Null);
            Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(writtenSettings));
            Assert.That(File.ReadAllBytes(settingsPath + ".meta"), Is.EqualTo(originalSettingsMeta));
            Assert.That(AssetDatabase.AssetPathToGUID(settingsPath), Is.EqualTo(settingsGuid));
            Assert.That(settings.GetLabels(), Does.Contain(NewLabel));
            Assert.That(settings.groups, Does.Contain(group));
            Assert.That(group.Name, Is.EqualTo("Original"));
            AssertOriginalFiles(originalGroupFiles);
            Assert.That(preview.RenameMoves.Any(move => File.Exists(move.Destination) || File.Exists(move.Destination + ".meta")), Is.False);

            void WriteSettings(AddressableAssetSettings source, AddressableAssetSettings.ModificationEvent kind, object _)
            {
                if (source == settings && kind == AddressableAssetSettings.ModificationEvent.GroupRenamed)
                {
                    AssertRenameMoves(preview);
                    settings.AddLabel(NewLabel, postEvent: false);
                    AssetDatabase.SaveAssetIfDirty(settings);
                    writtenSettings = File.ReadAllBytes(settingsPath);
                    Assert.That(writtenSettings, Is.Not.EqualTo(originalSettings));
                }
            }
        }

        [Test]
        public void RenamePreservesNewSchemaContentWrittenUnderTheSameGuidDuringNotification()
        {
            using var projectDefault = new FixtureDefaultRegistration(_settings, _root);
            var group = ResourceGroupLifecycleEdits.Apply(CreatePreview("Original"));
            var schema = group.GetSchema<ContentUpdateGroupSchema>();
            var preview = ResourceGroupLifecycleEdits.PreviewRename(_settings, group, "Rejected");
            AssertAllowed(preview);
            var changedMove = preview.RenameMoves.Single(move => move.Source == AssetDatabase.GetAssetPath(schema));
            var otherMoves = preview.RenameMoves.Where(move => move.Source != changedMove.Source).ToArray();
            var originals = otherMoves.SelectMany(move => new[] { move.Source, move.Source + ".meta" })
                .ToDictionary(path => path, File.ReadAllBytes);
            byte[] externalData = null;
            var settings = _settings;
            settings.OnModification += SaveSchema;
            try
            {
                var failure = Assert.Throws<IOException>(() => ResourceGroupLifecycleEdits.Apply(preview));
                Assert.That(failure.Message, Does.Contain(changedMove.Destination).And.Contain("已保留磁盘内容"));
            }
            finally
            {
                settings.OnModification -= SaveSchema;
            }

            Assert.That(externalData, Is.Not.Null);
            Assert.That(File.ReadAllBytes(changedMove.Destination), Is.EqualTo(externalData));
            Assert.That(AssetDatabase.AssetPathToGUID(changedMove.Destination), Is.EqualTo(changedMove.Guid));
            Assert.That(File.Exists(changedMove.Source) || File.Exists(changedMove.Source + ".meta"), Is.False);
            Assert.That(otherMoves.All(move => !File.Exists(move.Destination) && !File.Exists(move.Destination + ".meta")), Is.True);
            AssertOriginalFiles(originals);

            void SaveSchema(AddressableAssetSettings source, AddressableAssetSettings.ModificationEvent kind, object _)
            {
                if (source == settings && kind == AddressableAssetSettings.ModificationEvent.GroupRenamed)
                {
                    AssertRenameMoves(preview);
                    Assert.That(EditorUtility.IsDirty(group), Is.False, "Rename assets must already be persisted before the notification.");
                    byte[] before = File.ReadAllBytes(changedMove.Destination);
                    string yaml = Encoding.UTF8.GetString(before);
                    const string Field = "  m_StaticContent: ";
                    string oldValue = schema.StaticContent ? "1" : "0";
                    string newValue = schema.StaticContent ? "0" : "1";
                    Assert.That(yaml, Does.Contain("\n" + Field + oldValue + "\n"));
                    File.WriteAllText(changedMove.Destination, yaml.Replace("\n" + Field + oldValue + "\n", "\n" + Field + newValue + "\n"));
                    externalData = File.ReadAllBytes(changedMove.Destination);
                    Assert.That(externalData, Is.Not.EqualTo(before));
                }
            }
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void RejectedGroupRenameRestoresGroupSchemaAndSettingsFilesAfterSdkMoves(bool removeSchema, bool replaceSchema)
        {
            using var projectDefault = new FixtureDefaultRegistration(_settings, _root);
            var group = ResourceGroupLifecycleEdits.Apply(CreatePreview("Original"));
            var preview = ResourceGroupLifecycleEdits.PreviewRename(_settings, group, "Rejected");
            AssertAllowed(preview);
            var original = preview.Paths.SelectMany(path => new[] { path, path + ".meta" }).ToDictionary(path => path, File.ReadAllBytes);
            var groupGuids = _settings.groups.Select(candidate => candidate.Guid).ToArray();
            string groupGuid = group.Guid;
            var schemaNames = group.Schemas.ToDictionary(schema => schema.GetType(), schema => schema.name);
            string schemaDestination = preview.RenameMoves[^1].Destination;
            string replacementPath = _root + "/Replacement.asset";
            string replacementGuid = null;
            byte[] replacementMeta = null;
            Dictionary<string, byte[]> replacementFiles = null;
            if (replaceSchema)
            {
                AssetDatabase.CreateAsset(new AnimationClip { frameRate = 28 }, replacementPath);
                replacementGuid = AssetDatabase.AssetPathToGUID(replacementPath);
                Assert.That(replacementGuid, Is.Not.Empty.And.Not.EqualTo(preview.RenameMoves[^1].Guid));
                replacementMeta = File.ReadAllBytes(replacementPath + ".meta");
            }
            var rejection = new InvalidOperationException("Fixture rejected GroupRenamed after the SDK moved the assets.");
            var settings = _settings;
            settings.OnModification += Reject;
            try
            {
                if (replaceSchema)
                {
                    var error = Assert.Throws<IOException>(() => ResourceGroupLifecycleEdits.Apply(preview));
                    Assert.That(error.InnerException, Is.SameAs(rejection));
                    Assert.That(error.Message, Does.Contain(schemaDestination));
                }
                else
                {
                    Assert.That(Assert.Throws<InvalidOperationException>(() => ResourceGroupLifecycleEdits.Apply(preview)), Is.SameAs(rejection));
                }
            }
            finally
            {
                settings.OnModification -= Reject;
            }

            AssertOriginalFiles(original);
            Assert.That(preview.RenameMoves.All(move => AssetDatabase.GUIDToAssetPath(move.Guid) == move.Source), Is.True);
            Assert.That(preview.RenameMoves.Where(move => move.Destination != schemaDestination || !replaceSchema)
                .All(move => !File.Exists(move.Destination) && !File.Exists(move.Destination + ".meta")), Is.True);
            var restored = AssetDatabase.LoadAssetAtPath<AddressableAssetGroup>(preview.Paths[1]);
            Assert.That(restored.Name, Is.EqualTo(preview.OriginalName));
            Assert.That(restored.name, Is.EqualTo(preview.OriginalName));
            Assert.That(restored.Guid, Is.EqualTo(groupGuid));
            Assert.That(restored.Schemas.Count, Is.EqualTo(schemaNames.Count));
            Assert.That(restored.Schemas.All(schema => schema && schema.Group == restored && !EditorUtility.IsDirty(schema) &&
                schema.name == schemaNames[schema.GetType()]), Is.True);
            Assert.That(_settings.groups.Select(candidate => candidate.Guid), Is.EqualTo(groupGuids));
            Assert.That(EditorUtility.IsDirty(_settings) || EditorUtility.IsDirty(restored), Is.False);
            if (replaceSchema)
            {
                Assert.That(AssetDatabase.AssetPathToGUID(schemaDestination), Is.EqualTo(replacementGuid));
                Assert.That(AssetDatabase.GUIDToAssetPath(replacementGuid), Is.EqualTo(schemaDestination));
                Assert.That(AssetDatabase.LoadAssetAtPath<AnimationClip>(schemaDestination).frameRate, Is.EqualTo(28));
                Assert.That(File.Exists(replacementPath) || File.Exists(replacementPath + ".meta"), Is.False);
                AssertOriginalFiles(replacementFiles);
                Assert.That(ResourceGroupLifecycleEdits.PreviewRename(_settings, restored, preview.Name).CanApply, Is.False);
            }
            else
            {
                AssertAllowed(ResourceGroupLifecycleEdits.PreviewRename(_settings, restored, preview.Name));
            }

            void Reject(AddressableAssetSettings source, AddressableAssetSettings.ModificationEvent change, object value)
            {
                if (source == settings && change == AddressableAssetSettings.ModificationEvent.GroupRenamed)
                {
                    Assert.That(value, Is.SameAs(group));
                    AssertRenameMoves(preview);
                    if (removeSchema)
                    {
                        Assert.That(AssetDatabase.DeleteAsset(schemaDestination), Is.True);
                        Assert.That(File.Exists(schemaDestination) || File.Exists(schemaDestination + ".meta"), Is.False);
                    }
                    if (replaceSchema)
                    {
                        Assert.That(AssetDatabase.MoveAsset(replacementPath, schemaDestination), Is.Empty);
                        Assert.That(AssetDatabase.AssetPathToGUID(schemaDestination), Is.EqualTo(replacementGuid));
                        Assert.That(File.ReadAllBytes(schemaDestination + ".meta"), Is.EqualTo(replacementMeta));
                        replacementFiles = new[] { schemaDestination, schemaDestination + ".meta" }
                            .ToDictionary(path => path, File.ReadAllBytes);
                    }
                    throw rejection;
                }
            }
        }

        [UnityTest]
        public IEnumerator OpenGroupsPreflightAndSaveGuardPreserveAnUnrelatedDirtyPrefabDuringRename()
        {
            using var projectDefault = new FixtureDefaultRegistration(_settings, _root);
            var group = ResourceGroupLifecycleEdits.Apply(CreatePreview("Original"));
#if YL_ADDRESSABLES_5
            using var sort = new FixtureGroupsWindowSort(_settings, _root);
#endif
            string path = _root + "/Unrelated.prefab";
            var transient = new GameObject("Unrelated");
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
            string prefabGuid = AssetDatabase.AssetPathToGUID(path);
            byte[] prefabBytes = File.ReadAllBytes(path);
            byte[] prefabMeta = File.ReadAllBytes(path + ".meta");

            var windowType = typeof(AddressableAssetSettings).Assembly.GetType("UnityEditor.AddressableAssets.GUI.AddressableAssetsWindow");
            Assert.That(Resources.FindObjectsOfTypeAll(windowType), Is.Empty);
            EditorWindow window = null;
            var settings = _settings;
            try
            {
                Assert.That(EditorApplication.ExecuteMenuItem("Window/Asset Management/Addressables/Groups"), Is.True);
                window = (EditorWindow)Resources.FindObjectsOfTypeAll(windowType).Single();
                const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.NonPublic;
                var editorField = windowType.GetField("m_GroupEditor", InstanceFields);
                object groupsEditor = null;
                object entryTree = null;
                for (int frame = 0; frame < 30 && entryTree == null; ++frame)
                {
                    yield return null;
                    groupsEditor = editorField.GetValue(window);
                    entryTree = groupsEditor?.GetType().GetField("m_EntryTree", InstanceFields).GetValue(groupsEditor);
                }
                Assert.That(ResourceGroupLifecycleEdits.HasOpenGroupsWindow, Is.True);
                Assert.That(entryTree, Is.Not.Null, "The official Groups window must have an active tree.");
                var originalCallbacks = settings.OnModification;
                Assert.That(originalCallbacks.GetInvocationList().Any(callback => ReferenceEquals(callback.Target, groupsEditor)), Is.True);

                const string NewName = "With Groups Open";
                var stale = ResourceGroupLifecycleEdits.PreviewRename(settings, group, NewName);
                AssertAllowed(stale);
                prefab.layer = 7;
                EditorUtility.SetDirty(prefab);
                int dirtyCount = EditorUtility.GetDirtyCount(prefab);
                var blocked = Assert.Throws<ResourceGroupLifecycleEdits.BlockedException>(() => ResourceGroupLifecycleEdits.Apply(stale));
                Assert.That(blocked.Preview.Problems.Single(problem => problem.Path == path).Target, Is.SameAs(prefab));
                Assert.That(EditorUtility.GetDirtyCount(prefab), Is.EqualTo(dirtyCount));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(prefabBytes));
                prefab.layer = 0;
                EditorUtility.ClearDirty(prefab);

                var confirmed = ResourceGroupLifecycleEdits.PreviewRename(settings, group, NewName);
                AssertAllowed(confirmed);
                var original = confirmed.Paths.SelectMany(assetPath => new[] { assetPath, assetPath + ".meta" })
                    .ToDictionary(assetPath => assetPath, File.ReadAllBytes);
                settings.OnModification += SaveDuringRename;
                try
                {
                    var rejected = Assert.Throws<IOException>(() => ResourceGroupLifecycleEdits.Apply(confirmed));
                    Assert.That(rejected.Message, Does.Contain("已阻止同时保存其他资产").And.Contain(path));
                }
                finally
                {
                    settings.OnModification -= SaveDuringRename;
                }

                Assert.That(settings.OnModification, Is.EqualTo(originalCallbacks));
                Assert.That(EditorUtility.IsDirty(prefab), Is.True);
                Assert.That(prefab.layer, Is.EqualTo(9));
                Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(prefabGuid));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(prefabBytes));
                Assert.That(File.ReadAllBytes(path + ".meta"), Is.EqualTo(prefabMeta));
                AssertOriginalFiles(original);
                Assert.That(confirmed.RenameMoves.Any(move => File.Exists(move.Destination) || File.Exists(move.Destination + ".meta")), Is.False);

                prefab.layer = 0;
                EditorUtility.ClearDirty(prefab);
                var current = ResourceGroupLifecycleEdits.PreviewRename(settings, group, NewName);
                AssertAllowed(current);
                Assert.That(ResourceGroupLifecycleEdits.Apply(current).Name, Is.EqualTo(NewName));
                AssertRenameMoves(current);
                Assert.That(settings.OnModification, Is.EqualTo(originalCallbacks));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(prefabBytes));
            }
            finally
            {
                EditorUtility.ClearDirty(prefab);
                if (window)
                {
                    window.Close();
                }
            }

            void SaveDuringRename(AddressableAssetSettings source, AddressableAssetSettings.ModificationEvent change, object _)
            {
                if (source == settings && change == AddressableAssetSettings.ModificationEvent.GroupRenamed)
                {
                    prefab.layer = 9;
                    EditorUtility.SetDirty(prefab);
                    AssetDatabase.SaveAssets();
                }
            }
        }

        private static void AssertRenameMoves(ResourceGroupLifecycleEdits.Preview preview)
        {
            foreach (var move in preview.RenameMoves)
            {
                Assert.That(File.Exists(move.Source) || File.Exists(move.Source + ".meta"), Is.False, move.Source);
                var target = AssetDatabase.LoadMainAssetAtPath(move.Destination);
                Assert.That(target, Is.Not.Null, move.Destination);
                Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(target, out string guid, out long localId), Is.True);
                Assert.That(guid, Is.EqualTo(move.Guid));
                Assert.That(localId, Is.EqualTo(move.LocalId));
                Assert.That(AssetDatabase.GUIDToAssetPath(guid), Is.EqualTo(move.Destination));
            }
        }

        private static void AssertOriginalFiles(IReadOnlyDictionary<string, byte[]> original)
        {
            foreach (var file in original)
            {
                Assert.That(File.ReadAllBytes(file.Key), Is.EqualTo(file.Value), file.Key);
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

            using var projectDefault = new FixtureDefaultRegistration(_settings, _root);
#if YL_ADDRESSABLES_5
            using var sort = new FixtureGroupsWindowSort(_settings, _root);
#endif
            var windowType = typeof(AddressableAssetSettings).Assembly.GetType("UnityEditor.AddressableAssets.GUI.AddressableAssetsWindow");
            Assert.That(Resources.FindObjectsOfTypeAll(windowType), Is.Empty);
            EditorWindow window = null;
            try
            {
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
            Assert.That(ResourceGroupLifecycleEdits.CanRename(_settings, shared), Is.False);
            Assert.That(ResourceGroupLifecycleEdits.PreviewRename(_settings, shared, "Different").CanApply, Is.False);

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

#if YL_ADDRESSABLES_5
        private sealed class FixtureGroupsWindowSort : IDisposable
        {
            private readonly FieldInfo _sortPath;
            private readonly object _previousPath;

            internal FixtureGroupsWindowSort(AddressableAssetSettings settings, string root)
            {
                _sortPath = typeof(AddressableAssetGroupSortSettings)
                    .GetField("DEFAULT_SETTING_PATH", BindingFlags.Static | BindingFlags.NonPublic);
                Assert.That(_sortPath, Is.Not.Null);
                _previousPath = _sortPath.GetValue(null);
                try
                {
                    // 官方 Groups 初始化时会创建并标脏排序资产。仅准备本夹具的排序记录。
                    _sortPath.SetValue(null, root + "/GroupsSort.asset");
                    var sort = AddressableAssetGroupSortSettings.GetSettings();
                    sort.sortOrder = settings.groups.Where(group => group).Select(group => group.Guid).ToArray();
                    EditorUtility.SetDirty(sort);
                    AssetDatabase.SaveAssetIfDirty(sort);
                    Assert.That(EditorUtility.IsDirty(sort), Is.False);
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            public void Dispose() => _sortPath.SetValue(null, _previousPath);
        }
#endif

        private sealed class FixtureDefaultRegistration : IDisposable
        {
            private const string Key = AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName;
            private const string BuildSettingsPath = "ProjectSettings/EditorBuildSettings.asset";
            private readonly Object _buildSettings;
            private readonly string _fixtureAssetPrefix;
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
                _fixtureAssetPrefix = root + "/";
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
                var protectedDrafts = Resources.FindObjectsOfTypeAll<Object>()
                    .Where(asset => asset && asset != _buildSettings && EditorUtility.IsPersistent(asset) && EditorUtility.IsDirty(asset))
                    .GroupBy(asset => AssetDatabase.GetAssetPath(asset), StringComparer.OrdinalIgnoreCase)
                    .Where(group => ResourceGroupLifecycleEdits.IsProjectSavePath(group.Key) && File.Exists(group.Key))
                    .Select(group => new
                    {
                        Path = group.Key,
                        Guid = AssetDatabase.AssetPathToGUID(group.Key),
                        Data = File.ReadAllBytes(group.Key),
                        Meta = File.Exists(group.Key + ".meta") ? File.ReadAllBytes(group.Key + ".meta") : null,
                        Objects = group.Select(asset => (Asset: asset, DirtyCount: EditorUtility.GetDirtyCount(asset))).ToArray()
                    }).ToArray();
                using var save = new ResourceGroupLifecycleEdits.SaveScope(new[] { BuildSettingsPath });
                AssetDatabase.SaveAssetIfDirty(_buildSettings);
                if (EditorUtility.IsDirty(_buildSettings))
                {
                    AssetDatabase.SaveAssets();
                }
                Assert.That(EditorUtility.IsDirty(_buildSettings), Is.False, "The host registration must be persisted.");
                var knownPaths = protectedDrafts.SelectMany(draft => draft.Meta == null ? new[] { draft.Path } :
                    new[] { draft.Path, draft.Path + ".meta" }).ToHashSet(StringComparer.OrdinalIgnoreCase);
                Assert.That(save.RejectedPaths.Where(path => !knownPaths.Contains(path)), Is.Empty,
                    "The save filter blocked a path that was not a known draft.");
                foreach (var draft in protectedDrafts)
                {
                    Assert.That(AssetDatabase.AssetPathToGUID(draft.Path), Is.EqualTo(draft.Guid), draft.Path);
                    Assert.That(File.ReadAllBytes(draft.Path), Is.EqualTo(draft.Data), draft.Path);
                    var meta = File.Exists(draft.Path + ".meta") ? File.ReadAllBytes(draft.Path + ".meta") : null;
                    Assert.That(meta, Is.EqualTo(draft.Meta), draft.Path + ".meta");
                    foreach (var (asset, dirtyCount) in draft.Objects)
                    {
                        Assert.That(EditorUtility.IsDirty(asset), Is.True, draft.Path);
                        Assert.That(EditorUtility.GetDirtyCount(asset), Is.EqualTo(dirtyCount), draft.Path);
                    }
                }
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
                        // The fixture root will be deleted by TearDown. Discard its remaining drafts
                        // so the scoped ProjectSettings save cannot mask the original test result.
                        foreach (var asset in Resources.FindObjectsOfTypeAll<Object>().Where(asset =>
                                     asset && EditorUtility.IsPersistent(asset) && EditorUtility.IsDirty(asset) &&
                                     AssetDatabase.GetAssetPath(asset).StartsWith(_fixtureAssetPrefix, StringComparison.Ordinal)))
                        {
                            EditorUtility.ClearDirty(asset);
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
