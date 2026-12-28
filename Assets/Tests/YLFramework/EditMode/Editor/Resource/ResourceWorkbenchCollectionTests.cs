using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.U2D;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Audio;
using YLFramework.Editor.Resource;
using static YLFramework.Editor.Resource.ResourceEntryCollector;
using Object = UnityEngine.Object;
using PackingMode = UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema.BundlePackingMode;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables")]
    public sealed class ResourceWorkbenchCollectionTests
    {
        private string _root;
        private string _content;
        private string _folderGuid;
        private AddressableAssetSettings _settings;

        [SetUp]
        public void SetUp()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var name = "YLCollect-" + Guid.NewGuid().ToString("N");
            Assert.That(AssetDatabase.CreateFolder("Assets", name), Is.Not.Empty);
            _root = "Assets/" + name;
            _folderGuid = AssetDatabase.CreateFolder(_root, "Content");
            Assert.That(_folderGuid, Is.Not.Empty);
            _content = _root + "/Content";
        }

        [TearDown]
        public void TearDown()
        {
            if (_settings)
            {
                Undo.ClearUndo(_settings.DefaultGroup);
                Undo.ClearUndo(_settings);
            }
            if (AssetDatabase.IsValidFolder(_root))
            {
                Assert.That(AssetDatabase.DeleteAsset(_root), Is.True);
            }
        }

        [Test]
        public void RecursiveFiltersUseImportedMainAssetsAndExcludeRestrictedDirectories()
        {
            Assert.That(AssetDatabase.CreateFolder(_content, "Nested"), Is.Not.Empty);
            var nested = _content + "/Nested/";
            // 只复制宿主现有素材，不打开场景或改动共用的登记条目。
            foreach (var file in new[] { "Ownership.prefab", "OwnedScene.unity", "Sample.wav" })
            {
                Assert.That(AssetDatabase.CopyAsset(ResourceAddressablesTestContent.Root + "/" + file, nested + file),
                    Is.True, file);
            }
            AssetDatabase.CreateAsset(new AnimationClip(), nested + "walk.anim");
            AssetDatabase.CreateAsset(new Material(Shader.Find("Sprites/Default")), nested + "sprite.mat");
            AssetDatabase.CreateAsset(new Texture2D(4, 4), nested + "image.asset");
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<AudioMixerConfig>(), nested + "audio.asset");
            var atlas = new SpriteAtlasAsset();
            try
            {
                SpriteAtlasAsset.Save(atlas, nested + "atlas.spriteatlasv2");
            }
            finally
            {
                Object.DestroyImmediate(atlas);
            }
            AssetDatabase.ImportAsset(nested + "atlas.spriteatlasv2", ImportAssetOptions.ForceSynchronousImport);
            foreach (var excluded in new[] { "Editor", "Resources", "StreamingAssets" })
            {
                Assert.That(AssetDatabase.CreateFolder(_content, excluded), Is.Not.Empty);
                AssetDatabase.CreateAsset(new AnimationClip(), _content + "/" + excluded + "/ignored.anim");
            }

            Assert.That(Scan(Filter.All).Items, Has.Length.EqualTo(8));
            Check(Filter.Prefab, "Ownership.prefab");
            Check(Filter.SceneAsset, "OwnedScene.unity");
            Check(Filter.AudioClip, "Sample.wav");
            Check(Filter.AnimationClip, "walk.anim");
            Check(Filter.Material, "sprite.mat");
            Check(Filter.Texture2D, "image.asset");
            Check(Filter.ScriptableObject, "audio.asset");
            Check(Filter.SpriteAtlas, "atlas.spriteatlasv2");
            Assert.That(Scan(Filter.Sprite).Items, Is.Empty);

            void Check(Filter filter, string file) =>
                Assert.That(Scan(filter).Items.Select(item => item.Path), Is.EqualTo(new[] { nested + file }), file);
        }

        [Test]
        public void CollectionExcludesEnabledBuildScenesWithoutChangingTheBuildList()
        {
            var enabled = _content + "/Installed.unity";
            var disabled = _content + "/Optional.unity";
            var scene = ResourceAddressablesTestContent.Root + "/OwnedScene.unity";
            Assert.That(AssetDatabase.CopyAsset(scene, enabled), Is.True);
            Assert.That(AssetDatabase.CopyAsset(scene, disabled), Is.True);
            var original = EditorBuildSettings.scenes;
            try
            {
                var before = Scan(Filter.SceneAsset);
                Assert.That(before.Items.Length, Is.EqualTo(2));
                var expected = original.Append(new EditorBuildSettingsScene(enabled, true))
                    .Append(new EditorBuildSettingsScene(disabled, false)).ToArray();
                EditorBuildSettings.scenes = expected;
                var after = Scan(Filter.SceneAsset);
                Assert.That(after.Items.Select(item => item.Path), Is.EqualTo(new[] { disabled }));
                Assert.That(after.Matches(before), Is.False);
                Assert.That(Scan(Filter.All).Items.Select(item => item.Path), Is.EqualTo(new[] { disabled }));
                Assert.That(EditorBuildSettings.scenes.Select(row => (row.path, row.enabled)),
                    Is.EqualTo(expected.Select(row => (row.path, row.enabled))));
            }
            finally
            {
                EditorBuildSettings.scenes = original;
            }
        }

        [Test]
        public void DirectFoldersDoNotIncludeLooseFilesFromAMixedSelection()
        {
            var folder = AssetDatabase.CreateFolder(_content, "Child");
            var file = CreateText("Loose");
            var result = Collect(new[] { _folderGuid, file }, Mode.DirectFolders, Filter.All);
            Assert.That(result.Items.Select(item => item.Guid), Is.EqualTo(new[] { folder }));
            Assert.That(result.Excluded, Is.EqualTo(1));
        }

        [Test]
        public void FolderDepthCountsFromEachRootAndPreservesNestedAddresses()
        {
            var ui = AssetDatabase.CreateFolder(_content, "UI");
            var actors = AssetDatabase.CreateFolder(_content, "Characters");
            var hero = AssetDatabase.CreateFolder(_content + "/Characters", "Hero01");
            var other = AssetDatabase.CreateFolder(_content + "/Characters", "Hero02");
            var login = AssetDatabase.CreateFolder(_content + "/UI", "Login");
            var shop = AssetDatabase.CreateFolder(_content + "/UI", "Shop");
            var loose = CreateText("Loose");
            CreateText("UI/Shop/Panel");

            var sources = new[] { _folderGuid, loose };
            var direct = Collect(sources, Mode.DirectFolders, Filter.All);
            Assert.That(direct.Items.Select(item => item.Guid), Is.EqualTo(new[] { actors, ui }));
            Assert.That(At(1).Matches(direct), Is.True);
            Assert.That(At(0).Matches(direct), Is.True);
            Assert.That(At(-1).Matches(direct), Is.True);
            Assert.That(At(3).Items, Is.Empty);
            Assert.That(At(int.MaxValue).Items, Is.Empty);
            var second = At(2);
            Assert.That(second.Excluded, Is.EqualTo(1));
            Assert.That(second.Items.Select(item => item.Guid), Is.EqualTo(new[] { hero, other, login, shop }));
            Assert.That(second.Items.All(item => item.IsFolder), Is.True);
            var roots = Collect(new[] { actors, ui, actors }, Mode.FoldersAtDepth, Filter.All);
            Assert.That(roots.Items.Select(item => item.RelativePath),
                Is.EqualTo(new[] { "Hero01", "Hero02", "Login", "Shop" }));

            _settings = AddressableAssetSettings.Create(_root + "/Config", "Settings", true, true);
            var group = _settings.DefaultGroup;
            var draft = ResourceEntryEdits.Capture(_settings, second.Items.Select(item => item.Guid));
            var edit = new ResourceEntryEdits.Edit
            {
                TargetGroup = group,
                SkipRegistered = true,
                Addresses = second.NewAddresses(draft.Selection, AddressRule.Relative, false, "game/")
            };
            Assert.That(edit.Addresses[login], Is.EqualTo("game/UI/Login"));
            Assert.That(edit.Addresses[hero], Is.EqualTo("game/Characters/Hero01"));
            Assert.That(draft.Apply(edit, draft.Preview(edit)), Is.EqualTo(4));
            Assert.That(group.GetAssetEntry(shop).address, Is.EqualTo("game/UI/Shop"));
            Undo.PerformUndo();
            Assert.That(group.entries, Is.Empty);
            Undo.PerformRedo();
            Assert.That(group.entries, Has.Count.EqualTo(4));
            AssetDatabase.SaveAssetIfDirty(group);
            AssetDatabase.SaveAssetIfDirty(_settings);
            var again = ResourceEntryEdits.Capture(_settings, second.Items.Select(item => item.Guid));
            edit.Addresses = second.NewAddresses(again.Selection, AddressRule.Relative, false, "game/");
            Assert.That(again.Apply(edit, again.Preview(edit)), Is.Zero);
            Assert.That(EditorUtility.IsDirty(group) || EditorUtility.IsDirty(_settings), Is.False);
            AssetDatabase.CreateFolder(_content + "/UI", "Bag");
            Assert.That(second.Matches(At(2)), Is.False);

            Result At(int depth) => Collect(sources, Mode.FoldersAtDepth, Filter.All, depth);
        }

        [Test]
        public void OverlappingRootsRequireAnUnambiguousRelativeAddress()
        {
            var nested = AssetDatabase.CreateFolder(_content, "Nested");
            var guid = CreateText("Nested/Entry");
            _settings = AddressableAssetSettings.Create(_root + "/Config", "Settings", true, true);
            var result = Collect(new[] { _folderGuid, nested }, Mode.RecursiveAssets, Filter.TextAsset);
            Assert.That(result.Items.Single().Guid, Is.EqualTo(guid));
            var draft = ResourceEntryEdits.Capture(_settings, new[] { guid });
            var error = Assert.Throws<InvalidOperationException>(() =>
                result.NewAddresses(draft.Selection, AddressRule.Relative, keepExtension: false, prefix: "ui/"));
            Assert.That(error.Message, Does.Contain("Nested/Entry.txt").And.Contain("Entry.txt"));
            var names = result.NewAddresses(draft.Selection, AddressRule.Filename, keepExtension: true, prefix: "ui");
            Assert.That(names[guid], Is.EqualTo("ui/Entry.txt"));
            Assert.That(_settings.DefaultGroup.entries, Is.Empty);
        }

        [Test]
        public void HundredsOfIdenticalFilenamesProduceOneBoundedConflictAndStillBlockRegistration()
        {
            const int Count = 200;
            for (var i = 0; i < Count; i++)
            {
                var folder = $"{_content}/Chapter{i:D3}";
                Directory.CreateDirectory(folder);
                File.WriteAllText(folder + "/Panel.txt", "Panel");
            }
            AssetDatabase.ImportAsset(_content,
                ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ImportRecursive);
            _settings = AddressableAssetSettings.Create(_root + "/Config", "Settings", true, true);
            var result = Scan(Filter.TextAsset);
            Assert.That(result.Items, Has.Length.EqualTo(Count));
            var draft = ResourceEntryEdits.Capture(_settings, result.Items.Select(item => item.Guid));
            var edit = new ResourceEntryEdits.Edit
            {
                TargetGroup = _settings.DefaultGroup,
                Addresses = result.NewAddresses(draft.Selection, AddressRule.Filename, keepExtension: false, prefix: "ui")
            };
            var preview = draft.Preview(edit);
            Assert.That(preview.Errors.Count, Is.EqualTo(1));
            var message = preview.Errors.Single();
            Assert.That(message, Does.Contain("ui/Panel").And.Contain($"{Count} 个发布条目"));
            var conflict = preview.Conflicts[message];
            Assert.That(conflict.Key, Is.EqualTo("ui/Panel"));
            Assert.That(conflict.Count, Is.EqualTo(Count));
            Assert.That(conflict.Existing, Is.False);
            Assert.That(result.Items.All(item => preview.IsInConflict(item.Guid)), Is.True);
            var examples = result.Items.Count(item => message.Contains(item.Path));
            Assert.That(examples, Is.EqualTo(2));
            Assert.Throws<InvalidOperationException>(() => draft.Apply(edit, preview));
            Assert.That(_settings.DefaultGroup.entries, Is.Empty);

            edit.Addresses = result.NewAddresses(draft.Selection, AddressRule.Relative, keepExtension: false, prefix: "ui");
            Assert.That(draft.Preview(edit).Errors, Is.Empty);
        }

        [Test]
        public void AddressMatchingAnExistingSharedLabelCountsEachPublishingEntryOnce()
        {
            const string Label = "Chapter";
            var guids = new[] { CreateText("First"), CreateText("Second"), CreateText("Third") };
            _settings = AddressableAssetSettings.Create(_root + "/Config", "Settings", true, true);
            _settings.AddLabel(Label);
            foreach (var guid in guids)
            {
                var entry = _settings.CreateOrMoveEntry(guid, _settings.DefaultGroup);
                Assert.That(entry.SetLabel(Label, true), Is.True);
            }
            var draft = ResourceEntryEdits.Capture(_settings, new[] { guids[0] });
            var edit = new ResourceEntryEdits.Edit
            {
                Addresses = new Dictionary<string, string> { [guids[0]] = Label }
            };
            var issue = draft.Preview(edit).Errors.Single();
            Assert.That(issue, Does.Contain(Label).And.Contain("3 个发布条目").And.Contain("First.txt"));
            Assert.That(issue.Contains("Second.txt") || issue.Contains("Third.txt"), Is.True);
            Assert.Throws<InvalidOperationException>(() => draft.Apply(edit));
        }

        [Test]
        public void AnExistingCollisionDoesNotExcuseAReplacementOwnerOrBlockUnrelatedChanges()
        {
            var first = CreateText("First");
            var second = CreateText("Second");
            var third = CreateText("Third");
            _settings = AddressableAssetSettings.Create(_root + "/Config", "Settings", true, true);
            var group = _settings.DefaultGroup;
            _settings.CreateOrMoveEntry(first, group).SetAddress("existing");
            _settings.CreateOrMoveEntry(second, group).SetAddress("existing");
            var draft = ResourceEntryEdits.Capture(_settings, new[] { second, third });
            var addresses = new Dictionary<string, string> { [third] = "unrelated" };
            var edit = new ResourceEntryEdits.Edit { TargetGroup = group, Addresses = addresses };
            Assert.That(draft.Preview(edit).Errors, Is.Empty);

            addresses[second] = "unique";
            addresses[third] = "existing";
            var issue = draft.Preview(edit).Errors.Single();
            Assert.That(issue, Does.Contain("existing").And.Contain("First.txt").And.Contain("Third.txt"));
            Assert.That(issue, Does.Not.Contain("Second.txt"));
            Assert.Throws<InvalidOperationException>(() => draft.Apply(edit));
            Assert.That(group.GetAssetEntry(second).address, Is.EqualTo("existing"));
            Assert.That(group.GetAssetEntry(third), Is.Null);
        }

        [Test]
        public void LockedGroupDisablesEntryCommandsUntilItIsWritableAgain()
        {
            _settings = AddressableAssetSettings.Create(_root + "/Config", "Settings", true, true);
            var group = _settings.DefaultGroup;
            string guid = CreateText("Panel");
            var entry = _settings.CreateOrMoveEntry(guid, group);
            var flags = group.hideFlags;
            using var view = new ResourceWorkbenchAuthoringView(_settings, _ => Assert.Fail("选择不应修改登记。"),
                message => Assert.Fail(message));
            try
            {
                group.hideFlags |= HideFlags.NotEditable;
                view.FocusEntry(group.Guid, guid);
                AssertCommands(false);
            }
            finally
            {
                group.hideFlags = flags;
            }
            view.Refresh();
            AssertCommands(true);
            Assert.That(group.GetAssetEntry(guid), Is.SameAs(entry));

            void AssertCommands(bool enabled)
            {
                foreach (string name in new[] { "edit-addresses", "edit-labels", "move-assets", "detail-move", "detail-remove" })
                {
                    Assert.That(view.Root.Q<Button>("workbench-" + name).enabledSelf, Is.EqualTo(enabled), name);
                }
            }
        }

        [Test]
        public void RecycledAddressesOnlyOfferExpansionForBrowsableContainers()
        {
            string folder = AssetDatabase.CreateFolder(_content, "Icons");
            string child = CreateText("Icons/Potion");
            string plain = CreateText("Panel");
            _settings = AddressableAssetSettings.Create(_root + "/Config", "Settings", true, true);
            var group = _settings.DefaultGroup;
            _settings.CreateOrMoveEntry(folder, group).SetAddress("UI/Icons");
            _settings.CreateOrMoveEntry(plain, group).SetAddress("UI/Panel");

            using var view = new ResourceWorkbenchAuthoringView(_settings, _ => Assert.Fail("浏览不应改变登记。"),
                message => Assert.Fail(message));
            view.FocusGroup(group);
            var table = view.Root.Q<MultiColumnListView>("workbench-entries");
            var column = table.columns["address"];
            var cell = column.makeCell();
            var toggle = cell.Q<Button>("workbench-folder-toggle");
            // 按钮里的装饰元素不能成为资产图或地址的绑定目标。
            var decoration = new Image();
            var hint = new Label("展开");
            toggle.Add(decoration);
            toggle.Add(hint);
            column.bindCell(cell, 0);
            var thumbnail = cell.Q<Image>(className: "yl-entry-icon");
            Assert.That(thumbnail.image, Is.Not.Null);
            Assert.That(decoration.image, Is.Null);
            Assert.That(hint.text, Is.EqualTo("展开"));
            Assert.That(toggle.Q(className: "yl-icon-chevron-right"), Is.Not.Null);
            Assert.That(toggle.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(toggle.tooltip, Is.EqualTo("展开继承条目"));
            column.unbindCell(cell, 0);
            Assert.That(cell.userData, Is.Null);
            Assert.That(toggle.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(toggle.text, Is.Empty);
            Assert.That(thumbnail.image, Is.Null);
            Assert.That(toggle.tooltip, Is.Null.Or.Empty);

            view.SetFilter("Potion");
            Assert.That(table.itemsSource.Cast<ResourceWorkbenchQuery.Row>().Select(row => row.AssetGuid),
                Is.EqualTo(new[] { folder, child }));
            Assert.That(view.Root.Q<Label>("workbench-entry-count").text, Is.EqualTo("筛选命中 1 项"));
            column.bindCell(cell, 0);
            Assert.That(cell.Q<Label>(className: "yl-entry-cell-text").text, Is.EqualTo("来源 · UI/Icons"));
            Assert.That(cell.ClassListContains("yl-entry-cell--source"), Is.True);
            Assert.That(toggle.style.display.value, Is.EqualTo(DisplayStyle.None));
            column.unbindCell(cell, 0);
            column.bindCell(cell, 1);
            Assert.That(cell.ClassListContains("yl-entry-cell--inherited"), Is.True);
            Assert.That(cell.ClassListContains("yl-entry-cell--source"), Is.False);
            Assert.That(toggle.style.display.value, Is.EqualTo(DisplayStyle.None));
            column.unbindCell(cell, 1);

            view.SetFilter("");
            column.bindCell(cell, 1);
            Assert.That(cell.ClassListContains("yl-entry-cell--inherited"), Is.False);
            Assert.That(cell.Q<Label>(className: "yl-entry-cell-text").text, Is.EqualTo("UI/Panel"));
            Assert.That(toggle.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(group.GetAssetEntry(child), Is.Null);
            Assert.That(thumbnail.image, Is.Not.Null);
            Assert.That(decoration.image, Is.Null);
            Assert.That(hint.text, Is.EqualTo("展开"));
        }

        [Test]
        public void IncrementalCollectionSkipsInheritedAndExplicitEntriesAndLeavesRepeatClean()
        {
            var nested = AssetDatabase.CreateFolder(_content, "Folder");
            var inherited = CreateText("Folder/Item");
            var first = CreateText("First");
            _settings = AddressableAssetSettings.Create(_root + "/Config", "Settings", true, true);
            var group = _settings.DefaultGroup;
            _settings.CreateOrMoveEntry(nested, group).SetAddress("fixed");

            Assert.That(AddMissing(), Is.EqualTo(1));
            Assert.That(group.GetAssetEntry(first).address, Is.EqualTo("ui/First"));
            AssetDatabase.SaveAssetIfDirty(group);
            AssetDatabase.SaveAssetIfDirty(_settings);
            Assert.That(AddMissing(), Is.Zero);
            Assert.That(EditorUtility.IsDirty(group), Is.False);
            Assert.That(EditorUtility.IsDirty(_settings), Is.False);

            var next = CreateText("Next");
            Assert.That(AddMissing(), Is.EqualTo(1));
            Assert.That(group.GetAssetEntry(next).address, Is.EqualTo("ui/Next"));
            Assert.That(group.GetAssetEntry(nested).address, Is.EqualTo("fixed"));
            Assert.That(group.GetAssetEntry(inherited), Is.Null);
            Assert.That(group.entries.Select(entry => entry.guid), Is.EquivalentTo(new[] { nested, first, next }));

            int AddMissing()
            {
                var result = Scan(Filter.TextAsset);
                Assert.That(result.Items.Select(item => item.Guid), Does.Contain(inherited));
                var draft = ResourceEntryEdits.Capture(_settings, result.Items.Select(item => item.Guid));
                var edit = new ResourceEntryEdits.Edit
                {
                    TargetGroup = group,
                    SkipRegistered = true,
                    Addresses = result.NewAddresses(draft.Selection, AddressRule.Relative,
                        keepExtension: false, prefix: "ui")
                };
                var preview = draft.Preview(edit);
                Assert.That(preview.Errors, Is.Empty);
                return draft.Apply(edit, preview);
            }
        }

        [Test]
        public void PackingPreviewCountsEffectiveEntriesAndSplitsScenesFromOtherAssets()
        {
            var ui = AssetDatabase.CreateFolder(_content, "UI");
            var bag = AssetDatabase.CreateFolder(_content, "Bag");
            var empty = AssetDatabase.CreateFolder(_content, "Empty");
            var image = CreateText("UI/Skin");
            CreateText("Bag/Skin");
            _settings = AddressableAssetSettings.Create(_root + "/Config", "Settings", true, true);
            var group = _settings.DefaultGroup;
            var schema = group.GetSchema<BundledAssetGroupSchema>();
            schema.BundleMode = PackingMode.PackSeparately;
            var draft = ResourceEntryEdits.Capture(_settings, new[] { ui, bag, empty });
            var edit = new ResourceEntryEdits.Edit { TargetGroup = group, PreviewPacking = true };
            var preview = draft.Preview(edit);
            Assert.That(preview.Errors, Is.Empty);
            Assert.That(preview.Packing.Summary, Does.Contain("新增 2 份"));
            Assert.That(preview.Packing.Lines, Has.Some.Contains("空文件夹"));
            Assert.That(preview.Packing.CreatesBundle(ui), Is.True);
            Assert.That(preview.Packing.CreatesBundle(bag), Is.True);
            Assert.That(preview.Packing.CreatesBundle(empty), Is.False);
            var scenePath = _content + "/UI/Intro.unity";
            Assert.That(AssetDatabase.CopyAsset(ResourceAddressablesTestContent.Root + "/OwnedScene.unity", scenePath),
                Is.True);
            Assert.That(draft.Preview(edit).Packing.Summary, Does.Contain("新增 3 份"));
            Assert.Throws<InvalidOperationException>(() => draft.Apply(edit, preview));
            Assert.That(group.entries, Is.Empty);
            Assert.That(AssetDatabase.DeleteAsset(scenePath), Is.True);
            var other = CreateText("UI/Background");
            Assert.Throws<InvalidOperationException>(() => draft.Apply(edit, preview), "Same count, new member");
            Assert.That(group.entries, Is.Empty);
            _settings.CreateOrMoveEntry(image, group);
            _settings.CreateOrMoveEntry(other, group);
            Assert.That(draft.Preview(edit).Packing.Summary, Does.Contain("新增 1 份"));
            Assert.That(group.GetAssetEntry(ui), Is.Null);
        }

        [Test]
        public void LockingTheTargetAfterPreviewCannotRegisterAnEntry()
        {
            _settings = AddressableAssetSettings.Create(_root + "/Config", "Settings", true, true);
            var target = _settings.DefaultGroup;
            var guid = CreateText("Shop");
            var draft = ResourceEntryEdits.Capture(_settings, new[] { guid });
            var edit = new ResourceEntryEdits.Edit { TargetGroup = target, PreviewPacking = true };
            var preview = draft.Preview(edit);
            Assert.That(preview.Errors, Is.Empty);
            var flags = target.hideFlags;
            try
            {
                target.hideFlags |= HideFlags.NotEditable;
                Assert.Throws<InvalidOperationException>(() => draft.Apply(edit, preview));
                Assert.That(target.GetAssetEntry(guid), Is.Null);
            }
            finally
            {
                target.hideFlags = flags;
            }
            Assert.That(draft.Apply(edit, draft.Preview(edit)), Is.EqualTo(1));
        }

        [Test]
        public void PackingPreviewRequiresAnotherConfirmationForChangedPathsModesProfilesAndOtherLabels()
        {
            _settings = AddressableAssetSettings.Create(_root + "/Config", "Settings", true, true);
            var group = _settings.DefaultGroup;
            var schema = group.GetSchema<BundledAssetGroupSchema>();
            var guid = CreateText("Login");
            var existing = _settings.CreateOrMoveEntry(CreateText("Shop"), group);
            var draft = ResourceEntryEdits.Capture(_settings, new[] { guid });
            var edit = new ResourceEntryEdits.Edit { TargetGroup = group, PreviewPacking = true };
            Assert.That(draft.Preview(edit).Packing.Summary, Does.Contain("合入已有包"));
            RejectAfter(() => schema.BundleMode = PackingMode.PackSeparately);
            var alternate = _settings.profileSettings.AddProfile("Preview", _settings.activeProfileId);
            RejectAfter(() => _settings.activeProfileId = alternate);
            RejectAfter(() => _settings.profileSettings.SetValue(alternate,
                AddressableAssetSettings.kLocalLoadPath, "Other/[BuildTarget]"));
            schema.BundleMode = PackingMode.PackTogetherByLabel;
            _settings.AddLabel("Menu");
            _settings.AddLabel("Shop");
            Assert.That(draft.Preview(edit).Packing.Lines, Has.Some.Contains("无标签"));
            RejectAfter(() => existing.SetLabel("Menu", true));
            Assert.That(draft.Preview(edit).Packing.Summary, Does.Contain("新增 1 份"));
            edit.AddLabels = new[] { "Menu" };
            Assert.That(draft.Preview(edit).Packing.Summary, Does.Contain("合入已有包"));
            existing.SetLabel("Shop", true);
            Assert.That(draft.Preview(edit).Packing.Summary, Does.Contain("标签").And.Contain("顺序"));
            Assert.That(draft.Apply(edit, draft.Preview(edit)), Is.EqualTo(1));
            Assert.That(group.GetAssetEntry(guid).labels, Is.EquivalentTo(new[] { "Menu" }));

            void RejectAfter(Action change)
            {
                var before = draft.Preview(edit);
                Assert.That(before.Errors, Is.Empty);
                change();
                Assert.Throws<InvalidOperationException>(() => draft.Apply(edit, before));
                Assert.That(group.GetAssetEntry(guid), Is.Null);
            }
        }

        [TestCase("Profile")]
        [TestCase("BuildPath")]
        [TestCase("LoadPath")]
        [TestCase("BundleMode")]
        [TestCase("Labels")]
        public void SpecialGroupRequiresReviewBeforeRegistrationWhenPackingChanges(string change)
        {
            _settings = AddressableAssetSettings.Create(_root + "/Config", "Settings", true, true);
            var group = _settings.DefaultGroup;
            group.AddSchema<PlayerDataGroupSchema>();
            var schema = group.GetSchema<BundledAssetGroupSchema>();
            schema.BundleMode = PackingMode.PackTogetherByLabel;
            _settings.AddLabel("Menu");
            var existing = _settings.CreateOrMoveEntry(CreateText("Shop"), group);
            var guid = CreateText("Login");
            var profile = _settings.activeProfileId;
            var profiles = _settings.profileSettings;
            var alternate = profiles.AddProfile("Preview", profile);
            var draft = ResourceEntryEdits.Capture(_settings, new[] { guid });
            var edit = new ResourceEntryEdits.Edit { TargetGroup = group, PreviewPacking = true };
            var preview = draft.Preview(edit);
            Assert.That(preview.Errors, Is.Empty);
            Assert.That(preview.Packing.Summary, Does.Contain("无法准确预计分包"));

            switch (change)
            {
                case "Profile":
                    _settings.activeProfileId = alternate;
                    break;
                case "BuildPath":
                    profiles.SetValue(profile, AddressableAssetSettings.kLocalBuildPath, "Other/[BuildTarget]");
                    break;
                case "LoadPath":
                    profiles.SetValue(profile, AddressableAssetSettings.kLocalLoadPath, "Other/[BuildTarget]");
                    break;
                case "BundleMode":
                    schema.BundleMode = PackingMode.PackSeparately;
                    break;
                case "Labels":
                    Assert.That(existing.SetLabel("Menu", true), Is.True);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(change));
            }

            var error = Assert.Throws<InvalidOperationException>(() => draft.Apply(edit, preview));
            Assert.That(error.Message, Does.Contain("核对更新后的预览"));
            Assert.That(group.GetAssetEntry(guid), Is.Null);
            Assert.That(draft.Apply(edit, draft.Preview(edit)), Is.EqualTo(1));
            Assert.That(group.GetAssetEntry(guid), Is.Not.Null);
        }

        [Test]
        public void PackingPreviewMergesThirtyEntriesAndShowsMovesAndSkips()
        {
            _settings = AddressableAssetSettings.Create(_root + "/Config", "Settings", true, true);
            var group = _settings.DefaultGroup;
            var source = _settings.CreateGroup("Source", false, false, false, null, typeof(BundledAssetGroupSchema));
            var existing = CreateText("Existing");
            _settings.CreateOrMoveEntry(existing, group);
            var guids = Enumerable.Range(0, 30).Select(i => CreateText("Page-" + i)).ToArray();
            var edit = new ResourceEntryEdits.Edit { TargetGroup = group, PreviewPacking = true };
            var batch = ResourceEntryEdits.Capture(_settings, guids);
            var preview = batch.Preview(edit);
            Assert.That(preview.Packing.Summary, Does.Contain("合入已有包").And.Not.Contain("新增 30 份"));
            Assert.That(preview.Packing.Lines, Has.Count.EqualTo(30));
            Assert.That(guids.Any(preview.Packing.CreatesBundle), Is.False);
            _settings.CreateOrMoveEntry(guids[0], source);
            var move = ResourceEntryEdits.Capture(_settings, guids);
            var before = move.Preview(edit);
            Assert.That(before.Packing.Lines, Has.Some.Contains("移出"));
            source.GetSchema<BundledAssetGroupSchema>().BundleMode = PackingMode.PackSeparately;
            Assert.Throws<InvalidOperationException>(() => move.Apply(edit, before));
            edit.SkipRegistered = true;
            Assert.That(move.Preview(edit).Packing.Summary, Does.Contain("跳过 1"));
            Assert.That(source.GetAssetEntry(guids[0]), Is.Not.Null);
            Assert.That(group.entries, Has.Count.EqualTo(1));
        }

        private Result Scan(Filter filter) => Collect(new[] { _folderGuid }, Mode.RecursiveAssets, filter);

        private string CreateText(string name)
        {
            var path = _content + "/" + name + ".txt";
            File.WriteAllText(path, name);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            return AssetDatabase.AssetPathToGUID(path);
        }
    }
}
