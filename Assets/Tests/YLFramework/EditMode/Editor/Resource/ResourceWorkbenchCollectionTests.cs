using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.U2D;
using UnityEngine;
using YLFramework.Audio;
using YLFramework.Editor.Resource;
using static YLFramework.Editor.Resource.ResourceEntryCollector;
using Object = UnityEngine.Object;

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
