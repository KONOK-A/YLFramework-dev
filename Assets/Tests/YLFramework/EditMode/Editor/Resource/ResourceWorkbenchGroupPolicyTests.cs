using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Resource;
using CompressionMode = UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema.BundleCompressionMode;
using PackingMode = UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema.BundlePackingMode;
using Object = UnityEngine.Object;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables.Authoring")]
    [Category("YL.Resource.Addressables")]
    public sealed class ResourceWorkbenchGroupPolicyTests
    {
        private string _root;
        private AddressableAssetSettings _settings;
        private AddressableAssetGroup _group;
        private BundledAssetGroupSchema _schema;

        [SetUp]
        public void SetUp()
        {
            var folder = "YLWorkbenchGroupPolicy-" + Guid.NewGuid().ToString("N");
            var guid = AssetDatabase.CreateFolder("Assets", folder);
            _root = AssetDatabase.GUIDToAssetPath(guid);
            Assert.That(_root, Is.EqualTo("Assets/" + folder));
            _settings = AddressableAssetSettings.Create(_root, "Settings", true, true);
            _group = _settings.DefaultGroup;
            _schema = _group.GetSchema<BundledAssetGroupSchema>();
            Assert.That(_schema, Is.Not.Null);
            // Ensure the test fixture has an initialized Profile before taking its baseline.
            Assert.That(Variable(AddressableAssetSettings.kLocalBuildPath), Is.Not.Empty);
            AssetDatabase.SaveAssetIfDirty(_settings);
            AssetDatabase.SaveAssetIfDirty(_schema);
            AssetDatabase.SaveAssetIfDirty(_group);
        }

        [TearDown]
        public void TearDown()
        {
            if (_settings)
            {
                Undo.ClearUndo(_settings);
            }

            if (_schema)
            {
                Undo.ClearUndo(_schema);
            }
            if (_group)
            {
                Undo.ClearUndo(_group);
            }

            if (!string.IsNullOrEmpty(_root))
            {
                Assert.That(AssetDatabase.DeleteAsset(_root), Is.True, _root);
            }
        }

        [Test]
        public void TargetSummaryFollowsSavedStrategyWithoutApplyingOtherDrafts()
        {
            var original = Values();
            var pending = new ResourceGroupPolicyEdits.Draft(_group) { Path = ResourceGroupPolicyEdits.PathTemplate.Remote };
            var query = new ResourceWorkbenchQuery(_settings);
            var dialog = ResourceEntryEditView.Create(_settings, ResourceEntryEditView.Operation.Add, null,
                query.Groups.Where(group => group.CanEdit).ToArray(), query.Labels, _group, null, (_, _) => { }, () => { });
            var summary = dialog.Q<Label>("workbench-target-policy");
            Assert.That(summary, Is.Not.Null, "The selected destination should explain where and how it packs assets.");
            Assert.That(summary.text, Does.Contain("本地").And.Contain("合包").And.Contain("LZ4"));
            Assert.That(Values(), Is.EqualTo(original));
            Assert.That(EditorUtility.IsDirty(_settings) || EditorUtility.IsDirty(_group) || EditorUtility.IsDirty(_schema),
                Is.False);
            Assert.That(pending.HasChanges, Is.True);
        }

        [Test]
        public void TargetSummaryDistinguishesExcludedCustomAndUnavailableGroups()
        {
            string Summary() => ResourceGroupPolicyEdits.DescribeTarget(_group, hasLabels: false);

            var policy = new ResourceGroupPolicyEdits.Draft(_group)
            {
                Path = ResourceGroupPolicyEdits.PathTemplate.Remote,
                Packing = PackingMode.PackTogetherByLabel,
                Compression = CompressionMode.LZMA,
                AddressKey = false,
                LabelKey = false
            };
            if (policy.InheritsDefaults)
            {
                policy.UseGroupCompression();
                policy.Compression = CompressionMode.LZMA;
            }
            Assert.That(policy.Apply(), Is.True);
            Assert.That(Summary(), Does.Contain("远端 · 按标签组合打包 · LZMA").And.Contain("不发布地址"));
            Assert.That(Summary(), Does.Not.Contain("不发布标签"));
            Assert.That(ResourceGroupPolicyEdits.DescribeTarget(_group, hasLabels: true), Does.Contain("不发布标签"));

            var id = _settings.profileSettings.CreateValue("UI.Load", "Custom");
            _schema.LoadPath.SetVariableById(_settings, id);
            Assert.That(Summary(), Does.StartWith("自定义路径"));
            var active = _settings.activeProfileId;
            using (var data = new SerializedObject(_settings))
            {
                data.FindProperty(ResourceActiveProfiles.ActiveIdProperty).stringValue = "";
                data.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(Summary(), Does.Contain("缺少活动 Profile"));
                Assert.That(ResourceGroupPolicyEdits.ReadActiveProfileId(_settings), Is.Empty);
                data.FindProperty(ResourceActiveProfiles.ActiveIdProperty).stringValue = active;
                data.ApplyModifiedPropertiesWithoutUndo();
            }
#if YL_ADDRESSABLES_5
            _schema.IsEnabled = false;
            Assert.That(Summary(), Does.Contain("打包规则已禁用"));
            _schema.IsEnabled = true;
#endif
            var exclude = new ResourceGroupPolicyEdits.Draft(_group) { InBuild = false };
            Assert.That(exclude.Apply(), Is.True);
            Assert.That(Summary(), Does.Contain("已排除出构建"));
            var other = _settings.CreateGroup("Special", false, false, false, null);
            Assert.That(ResourceGroupPolicyEdits.DescribeTarget(other, false), Does.Contain("策略未知"));
            _settings.RemoveGroup(other);
            Assert.That(ResourceGroupPolicyEdits.DescribeTarget(other, false), Does.Contain("失效"));
        }

        [UnityTest]
        public IEnumerator ApplyPublishesAnEntirePolicyAndRestoresItWithOneUndo()
        {
            var before = Values();
            string schemaPath = AssetDatabase.GetAssetPath(_schema);
            var fileBytes = File.ReadAllBytes(schemaPath);
            string groupPath = AssetDatabase.GetAssetPath(_group);
            var groupBytes = File.ReadAllBytes(groupPath);
            var metaBytes = File.ReadAllBytes(schemaPath + ".meta");
            var remoteBuild = Variable(AddressableAssetSettings.kRemoteBuildPath);
            var remoteLoad = Variable(AddressableAssetSettings.kRemoteLoadPath);

            var draft = new ResourceGroupPolicyEdits.Draft(_group)
            {
                Path = ResourceGroupPolicyEdits.PathTemplate.Remote,
                Packing = PackingMode.PackTogetherByLabel,
                Compression = CompressionMode.LZMA,
                InBuild = false,
                AddressKey = false,
                GuidKey = false,
                LabelKey = false
            };
            var after = (remoteBuild, remoteLoad, PackingMode.PackTogetherByLabel, CompressionMode.LZMA,
                false, false, false, false);

            var observed = new List<(string, string)>();
            AddressableAssetSettings.OnModificationGlobal += Observe;
            try
            {
                Assert.That(draft.Apply(), Is.True);
            }
            finally
            {
                AddressableAssetSettings.OnModificationGlobal -= Observe;
            }

            Assert.That(observed, Is.EqualTo(new[] { (remoteBuild, remoteLoad) }));
            Assert.That(Values(), Is.EqualTo(after));
            Assert.That(EditorUtility.IsDirty(_schema), Is.True);
            Assert.That(EditorUtility.IsDirty(_settings), Is.False);
#if YL_ADDRESSABLES_5
            Assert.That(EditorUtility.IsDirty(_group), Is.True);
#else
            Assert.That(EditorUtility.IsDirty(_group), Is.False);
#endif
            Assert.That(File.ReadAllBytes(groupPath), Is.EqualTo(groupBytes));
            Assert.That(File.ReadAllBytes(schemaPath), Is.EqualTo(fileBytes));
            Assert.That(File.ReadAllBytes(schemaPath + ".meta"), Is.EqualTo(metaBytes));

            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            yield return null;
            Assert.That(Values(), Is.EqualTo(before));
            Undo.PerformRedo();
            yield return null;
            Assert.That(Values(), Is.EqualTo(after));

            var saved = ResourceConfigurationSave.Save(InspectPolicy());
#if YL_ADDRESSABLES_5
            Assert.That(saved.Saved, Is.EquivalentTo(new[] { groupPath, schemaPath }));
            Assert.That(File.ReadAllBytes(groupPath), Is.Not.EqualTo(groupBytes));
#else
            Assert.That(saved.Saved, Is.EqualTo(new[] { schemaPath }));
            Assert.That(File.ReadAllBytes(groupPath), Is.EqualTo(groupBytes));
#endif
            Assert.That(saved.Blocked, Is.Empty);
            Assert.That(File.ReadAllBytes(schemaPath), Is.Not.EqualTo(fileBytes));
            Assert.That(File.ReadAllBytes(schemaPath + ".meta"), Is.EqualTo(metaBytes));

            void Observe(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object data)
            {
                if (settings == _settings && change == AddressableAssetSettings.ModificationEvent.GroupSchemaModified && ReferenceEquals(data, _schema))
                {
                    observed.Add((_schema.BuildPath.Id, _schema.LoadPath.Id));
                }
            }
        }

#if YL_ADDRESSABLES_5
        [Test]
        public void GroupToggleRejectsADraftAfterOfficialGroupPolicyChanges()
        {
            var draft = new ResourceGroupPolicyEdits.Draft(_group)
            {
                InBuild = false,
                FolderKey = false
            };
            var originalSchema = EditorJsonUtility.ToJson(_schema);
            _group.IncludeInBuild = false;
            Assert.That(draft.IsCurrent(), Is.False);
            Assert.Throws<InvalidOperationException>(() => draft.Apply());
            Assert.That(EditorJsonUtility.ToJson(_schema), Is.EqualTo(originalSchema));
            Assert.That(_group.IncludeInBuild, Is.False);
        }
#endif

        [Test]
        public void MissingHalfOfTheSelectedPathLeavesTheWholeDraftUnapplied()
        {
            var draft = new ResourceGroupPolicyEdits.Draft(_group)
            {
                Path = ResourceGroupPolicyEdits.PathTemplate.Remote,
                GuidKey = false
            };
            var before = Values();
            _settings.profileSettings.RemoveValue(Variable(AddressableAssetSettings.kRemoteLoadPath));
            Assert.Throws<InvalidOperationException>(() => draft.Apply());
            Assert.That(Values(), Is.EqualTo(before));
            Assert.That(EditorUtility.IsDirty(_schema), Is.False);
        }

        [Test]
        public void ExternalChangeRejectsStaleDraftAndFreshDraftCanApply()
        {
            var draft = new ResourceGroupPolicyEdits.Draft(_group) { GuidKey = false };
            _schema.BundleMode = PackingMode.PackSeparately;

            Assert.Throws<InvalidOperationException>(() => draft.Apply());
            Assert.That(_schema.IncludeGUIDInCatalog, Is.True);
            Assert.That(_schema.BundleMode, Is.EqualTo(PackingMode.PackSeparately));

            var fresh = new ResourceGroupPolicyEdits.Draft(_group) { GuidKey = false };
            Assert.That(fresh.Apply(), Is.True);
            Assert.That(_schema.IncludeGUIDInCatalog, Is.False);
            Assert.That(_schema.BundleMode, Is.EqualTo(PackingMode.PackSeparately));
        }

        [Test]
        public void BrowsingAnOldProfileTableAndApplyingAnUnchangedPolicyDoNotWrite()
        {
            const string oldValue = "Keep this old Profile entry.";
            string activeId = _settings.activeProfileId;
            string alternateId = _settings.profileSettings.AddProfile("Old Format", activeId);
            _settings.profileSettings.CreateValue(AddressableAssetProfileSettings.customEntryString, oldValue);
            AssetDatabase.SaveAssetIfDirty(_settings);
            var settingsPath = AssetDatabase.GetAssetPath(_settings);
            byte[] bytes = File.ReadAllBytes(settingsPath);
            byte[] metadata = File.ReadAllBytes(settingsPath + ".meta");

            // Set up a loaded legacy table after Unity's import and save callbacks have completed.
            var profileVersion = typeof(AddressableAssetProfileSettings).GetField("m_ProfileVersion",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(profileVersion, Is.Not.Null);
            profileVersion.SetValue(_settings.profileSettings, 0);
            var previous = EditorJsonUtility.ToJson(_settings);
            Assert.That(previous, Does.Contain(oldValue));
            AssertLegacyFormat();
            int modifications = 0;
            AddressableAssetSettings.OnModificationGlobal += Observe;
            try
            {
                var profiles = ResourceActiveProfiles.Read(_settings, checkFile: true);
                Assert.That(profiles.ActiveId, Is.EqualTo(activeId));
                Assert.That(profiles.Profiles.Select(profile => profile.Id), Does.Contain(alternateId));
                Assert.That(profiles.ReadOnlyReason, Does.Contain("旧格式"));
                Assert.That(ResourceActiveProfiles.TrySwitch(_settings, activeId, alternateId, out _), Is.False);
                VisualElement policy = ResourceGroupPolicyEdits.CreateView(_group, null);
                var draft = new ResourceGroupPolicyEdits.Draft(_group);
                Assert.That(policy.Q<YLEditorMenu.SelectField<ResourceGroupPolicyEdits.PathTemplate>>("group-policy-path"), Is.Not.Null);
                Assert.That(draft.DescribePaths(false).Build.Variable, Is.EqualTo(AddressableAssetSettings.kLocalBuildPath));
                AssertLegacyFormat();
                Assert.Throws<InvalidOperationException>(() => draft.DescribePaths(true));
                Assert.That(draft.Apply(), Is.False);
            }
            finally
            {
                AddressableAssetSettings.OnModificationGlobal -= Observe;
            }

            Assert.That(modifications, Is.Zero);
            Assert.That(EditorJsonUtility.ToJson(_settings), Is.EqualTo(previous));
            Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(bytes));
            Assert.That(File.ReadAllBytes(settingsPath + ".meta"), Is.EqualTo(metadata));
            Assert.That(EditorUtility.IsDirty(_settings), Is.False);
            Assert.That(EditorUtility.IsDirty(_schema), Is.False);
            AssertLegacyFormat();

            void AssertLegacyFormat()
            {
                using var settings = new SerializedObject(_settings);
                Assert.That(profileVersion.GetValue(_settings.profileSettings), Is.Zero, "The fixture still has the legacy Profile.");
                Assert.That(settings.FindProperty("m_ProfileSettings.m_ProfileVersion").intValue, Is.Zero);
            }

            void Observe(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object data)
            {
                if (settings == _settings)
                {
                    modifications++;
                }
            }
        }

        [Test]
        public void SwitchingProfileRejectsMissingInvalidStaleAndReadOnlyInputs()
        {
            string activeId = _settings.activeProfileId;
            string alternateId = _settings.profileSettings.AddProfile("Alternate", activeId);
            AssetDatabase.SaveAssetIfDirty(_settings);
            var path = AssetDatabase.GetAssetPath(_settings);
            byte[] bytes = File.ReadAllBytes(path);

            var snapshot = ResourceActiveProfiles.Read(_settings, checkFile: true);
            Assert.That(snapshot.ReadOnlyReason, Is.Null);
            Assert.That(snapshot.ActiveId, Is.EqualTo(activeId));
            Assert.That(snapshot.Profiles.Select(profile => profile.Id), Is.EquivalentTo(new[] { activeId, alternateId }));
            Assert.That(ResourceActiveProfiles.TrySwitch(_settings, activeId, activeId, out _), Is.False);
            Assert.That(ResourceActiveProfiles.TrySwitch(_settings, alternateId, activeId, out var stale), Is.False);
            Assert.That(stale, Does.Contain("已变化"));
            Assert.That(ResourceActiveProfiles.TrySwitch(_settings, activeId, "removed-id", out var missing), Is.False);
            Assert.That(missing, Does.Contain("不存在"));
            Assert.That(EditorUtility.IsDirty(_settings), Is.False);

            var attributes = File.GetAttributes(path);
            try
            {
                File.SetAttributes(path, attributes | FileAttributes.ReadOnly);
                Assert.That(ResourceActiveProfiles.Read(_settings, checkFile: true).ReadOnlyReason, Does.Contain("不可写"));
                Assert.That(ResourceActiveProfiles.TrySwitch(_settings, activeId, alternateId, out _), Is.False);
                Assert.That(EditorUtility.IsDirty(_settings), Is.False);
            }
            finally
            {
                File.SetAttributes(path, attributes);
            }

            foreach (var invalidId in new[] { string.Empty, "unknown-profile" })
            {
                using var selected = new SerializedObject(_settings);
                selected.FindProperty(ResourceActiveProfiles.ActiveIdProperty).stringValue = invalidId;
                selected.ApplyModifiedPropertiesWithoutUndo();
                var before = EditorJsonUtility.ToJson(_settings);
                snapshot = ResourceActiveProfiles.Read(_settings, checkFile: true);
                Assert.That(snapshot.ActiveId, Is.EqualTo(invalidId));
                Assert.That(snapshot.ReadOnlyReason, Does.Contain("活动 Profile 缺失"));
                Assert.That(ResourceActiveProfiles.TrySwitch(_settings, invalidId, alternateId, out _), Is.False);
                Assert.That(EditorJsonUtility.ToJson(_settings), Is.EqualTo(before));
            }
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(bytes));
        }

        [UnityTest]
        public IEnumerator ProfileMenuDisablesAllChoicesWhenSettingsAreReadOnlyOrHaveNoActiveProfile()
        {
            Assert.That(Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>(), Is.Empty);
            _settings.profileSettings.AddProfile("Alternate", _settings.activeProfileId);
            AssetDatabase.SaveAssetIfDirty(_settings);
            var path = AssetDatabase.GetAssetPath(_settings);
            var bytes = File.ReadAllBytes(path);
            var attributes = File.GetAttributes(path);
            foreach (bool missingActiveId in new[] { false, true })
            {
                string expectedReason = missingActiveId ? "活动 Profile 缺失" : "不可写";
                ResourceWorkbenchWindow workbench = null;
                try
                {
                    if (missingActiveId)
                    {
                        using var data = new SerializedObject(_settings);
                        data.FindProperty(ResourceActiveProfiles.ActiveIdProperty).stringValue = string.Empty;
                        data.ApplyModifiedPropertiesWithoutUndo();
                    }
                    else
                    {
                        File.SetAttributes(path, attributes | FileAttributes.ReadOnly);
                    }

                    var before = EditorJsonUtility.ToJson(_settings);
                    bool wasDirty = EditorUtility.IsDirty(_settings);
                    ResourceWorkbenchWindow.OpenForSelection(_settings);
                    workbench = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                    yield return null;
                    var anchor = workbench.rootVisualElement.Q<Button>("workbench-active-profile");
                    Assert.That(anchor, Is.Not.Null);
                    Assert.That(anchor.tooltip, Does.Contain(expectedReason));
                    Submit(anchor);
                    var menu = anchor.panel.visualTree.Q("workbench-menu");
                    Assert.That(menu, Is.Not.Null);
                    var choices = menu.Query<VisualElement>(className: "yl-workbench-menu-row").ToList();
                    Assert.That(choices, Has.Count.EqualTo(3));
                    Assert.That(choices.All(choice => !choice.enabledSelf), Is.True);
                    var reason = choices[0];
                    Assert.That(reason.Q<Label>(className: "yl-workbench-menu-caption").text, Does.Contain(expectedReason));
                    Assert.That(reason.tooltip, Is.Null.Or.Empty);
                    foreach (var choice in choices.Skip(1))
                    {
                        Assert.That(choice.tooltip, Does.Contain(expectedReason));
                    }
                    Assert.That(EditorJsonUtility.ToJson(_settings), Is.EqualTo(before));
                    Assert.That(EditorUtility.IsDirty(_settings), Is.EqualTo(wasDirty));
                    Assert.That(File.ReadAllBytes(path), Is.EqualTo(bytes));
                }
                finally
                {
                    if (workbench)
                    {
                        workbench.Close();
                    }
                    File.SetAttributes(path, attributes);
                }
            }
        }

        [UnityTest]
        public IEnumerator ProfileSwitchAndUndoKeepOtherSettingsDirtyAssetsAndSceneOnDiskWithGroupsOpen()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var otherFolder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(_root, "Other"));
            var other = AddressableAssetSettings.Create(otherFolder, "Settings", true, true);
            string activeId = _settings.activeProfileId;
            string otherActiveId = other.activeProfileId;
            string alternateId = _settings.profileSettings.AddProfile("Staging", activeId);
            string otherAlternateId = other.profileSettings.AddProfile("Staging", otherActiveId);
            AssetDatabase.SaveAssetIfDirty(_settings);
            AssetDatabase.SaveAssetIfDirty(other);
            var settingsPath = AssetDatabase.GetAssetPath(_settings);
            var otherPath = AssetDatabase.GetAssetPath(other);
            var unrelatedPath = _root + "/Unrelated.asset";
            var unrelated = new AnimationClip { frameRate = 30 };
            AssetDatabase.CreateAsset(unrelated, unrelatedPath);
            AssetDatabase.SaveAssetIfDirty(unrelated);
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            string scenePath = _root + "/Unsaved.unity";

            const string RegistrationKey = AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName;
            EditorBuildSettings.TryGetConfigObject(RegistrationKey, out Object previousRegistration);
            var cache = typeof(AddressableAssetSettingsDefaultObject)
                .GetField("s_DefaultSettingsObject", BindingFlags.Static | BindingFlags.NonPublic);
            var previousCache = cache.GetValue(null);
            var windowType = typeof(AddressableAssetSettings).Assembly.GetType("UnityEditor.AddressableAssets.GUI.AddressableAssetsWindow");
            Assert.That(Resources.FindObjectsOfTypeAll(windowType), Is.Empty);
            EditorWindow groupsWindow = null;
            var published = new List<(AddressableAssetSettings Settings, string ProfileId)>();
            var nestedChanges = new[] { AssetDatabase.AssetPathToGUID(unrelatedPath) };
            int nestedNotifications = 0;
            try
            {
                Assert.That(EditorSceneManager.SaveScene(scene, scenePath), Is.True);
                var registration = ScriptableObject.CreateInstance<AddressableAssetSettingsDefaultObject>();
                AssetDatabase.CreateAsset(registration, _root + "/Registration.asset");
                using (var serialized = new SerializedObject(registration))
                {
                    serialized.FindProperty("m_AddressableAssetSettingsGuid").stringValue = AssetDatabase.AssetPathToGUID(settingsPath);
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }
                AssetDatabase.SaveAssetIfDirty(registration);
                EditorBuildSettings.AddConfigObject(RegistrationKey, registration, true);
                cache.SetValue(null, null);
                Assert.That(AddressableAssetSettingsDefaultObject.GetSettings(false), Is.SameAs(_settings));
                Assert.That(EditorApplication.ExecuteMenuItem("Window/Asset Management/Addressables/Groups"), Is.True);
                groupsWindow = (EditorWindow)Resources.FindObjectsOfTypeAll(windowType).Single();
                yield return null;
                var groupEditor = windowType.GetField("m_GroupEditor", BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(groupsWindow);
                var entryTree = groupEditor.GetType().GetField("m_EntryTree", BindingFlags.Instance | BindingFlags.NonPublic);
                var deadline = EditorApplication.timeSinceStartup + 10;
                while (entryTree.GetValue(groupEditor) == null && EditorApplication.timeSinceStartup < deadline)
                {
                    groupsWindow.Repaint();
                    yield return null;
                }
                Assert.That(entryTree.GetValue(groupEditor), Is.Not.Null, "The official Groups save callback needs a live tree.");
                Assert.That(_settings.OnModification.GetInvocationList().Any(callback => ReferenceEquals(callback.Target, groupEditor)), Is.True);

                var bytes = new[] { settingsPath, otherPath, unrelatedPath, scenePath }.ToDictionary(path => path, File.ReadAllBytes);
                _settings.OverridePlayerVersion = "keep-dirty-default";
                other.OverridePlayerVersion = "keep-dirty-alternate";
                unrelated.frameRate = 41;
                EditorUtility.SetDirty(_settings);
                EditorUtility.SetDirty(other);
                EditorUtility.SetDirty(unrelated);
                Assert.That(EditorSceneManager.MarkSceneDirty(scene), Is.True);

                var draft = new ResourceGroupPolicyEdits.Draft(_group) { LabelKey = !_schema.IncludeLabelsInCatalog };
                var before = _settings.currentHash;
                AddressableAssetSettings.OnModificationGlobal += Observe;
                _settings.OnModification += ObserveNested;
                var groupSubscriptions = _settings.OnModification;
                Assert.That(ResourceActiveProfiles.TrySwitch(other, otherActiveId, alternateId, out _), Is.False);
                Assert.That(ResourceActiveProfiles.TrySwitch(other, otherActiveId, otherAlternateId, out _), Is.True);
                Assert.That(ResourceActiveProfiles.Read(other).ActiveName, Is.EqualTo("Staging"));
                Assert.That(_settings.activeProfileId, Is.EqualTo(activeId));
                Assert.That(ResourceActiveProfiles.TrySwitch(_settings, activeId, alternateId, out var message), Is.True, message);
                Assert.That(_settings.activeProfileId, Is.EqualTo(alternateId));
                Assert.That(_settings.currentHash, Is.Not.EqualTo(before));
                var preflight = ResourceEditorOperations.InspectBuild(_settings, validateConfiguration: false);
                Assert.That(preflight.ProfileId, Is.EqualTo(alternateId));
                Assert.That(preflight.ProfileName, Is.EqualTo("Staging"));
                Assert.That(draft.IsCurrent(), Is.False);
                Assert.That(published, Is.EqualTo(new[] { (other, otherAlternateId), (_settings, alternateId) }));
                Assert.That(nestedNotifications, Is.EqualTo(2));
                AssertUnwritten();

                Undo.PerformUndo();
                yield return null;
                Assert.That(_settings.activeProfileId, Is.EqualTo(activeId));
                Assert.That(_settings.currentHash, Is.EqualTo(before));
                Assert.That(draft.IsCurrent(), Is.True);
                Assert.That(other.activeProfileId, Is.EqualTo(otherAlternateId));
                Assert.That(_settings.OverridePlayerVersion, Is.EqualTo("keep-dirty-default"));
                Assert.That(nestedNotifications, Is.EqualTo(3));
                AssertUnwritten();

                Undo.PerformUndo();
                yield return null;
                Assert.That(other.activeProfileId, Is.EqualTo(otherActiveId));
                Undo.PerformRedo();
                Undo.PerformRedo();
                yield return null;
                Assert.That(other.activeProfileId, Is.EqualTo(otherAlternateId));
                Assert.That(_settings.activeProfileId, Is.EqualTo(alternateId));
                Assert.That(draft.IsCurrent(), Is.False);
                Assert.That(other.OverridePlayerVersion, Is.EqualTo("keep-dirty-alternate"));
                Assert.That(nestedNotifications, Is.EqualTo(6));
                AssertUnwritten();

                void AssertUnwritten()
                {
                    foreach (var (path, original) in bytes)
                    {
                        Assert.That(File.ReadAllBytes(path), Is.EqualTo(original), path);
                    }
                    Assert.That(EditorUtility.IsDirty(unrelated), Is.True);
                    Assert.That(scene.isDirty, Is.True);
                    Assert.That(_settings.OnModification, Is.EqualTo(groupSubscriptions));
                }
            }
            finally
            {
                AddressableAssetSettings.OnModificationGlobal -= Observe;
                _settings.OnModification -= ObserveNested;
                if (groupsWindow)
                {
                    groupsWindow.Close();
                }
                if (previousRegistration)
                {
                    EditorBuildSettings.AddConfigObject(RegistrationKey, previousRegistration, true);
                }
                else
                {
                    EditorBuildSettings.RemoveConfigObject(RegistrationKey);
                }
                cache.SetValue(null, previousCache);
                Undo.ClearUndo(other);
                EditorSceneManager.CloseScene(scene, true);
            }

            void Observe(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object data)
            {
                if ((settings == _settings || settings == other) && change == AddressableAssetSettings.ModificationEvent.ActiveProfileSet)
                {
                    published.Add((settings, (string)data));
                    _settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, nestedChanges,
                        postEvent: true, settingsModified: false);
                }
            }

            void ObserveNested(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object data)
            {
                if (settings == _settings && change == AddressableAssetSettings.ModificationEvent.BatchModification &&
                    ReferenceEquals(data, nestedChanges))
                {
                    nestedNotifications++;
                }
            }
        }

        [Test]
        public void IncompletePathTemplateRevealsTheProblemWithoutApplyingTheDraft()
        {
            _settings.profileSettings.RemoveValue(Variable(AddressableAssetSettings.kRemoteLoadPath));
            var window = EditorWindow.CreateWindow<PolicyTestWindow>();
            try
            {
                var view = ResourceGroupPolicyEdits.CreateView(_group, null, settings: _settings);
                window.rootVisualElement.Add(view);
                var details = view.Q<Foldout>("group-policy-path-details");
                Assert.That(details, Is.Not.Null);
                Assert.That(details.value, Is.False);
                var path = view.Q<YLEditorMenu.SelectField<ResourceGroupPolicyEdits.PathTemplate>>(
                    "group-policy-path");
                path.value = ResourceGroupPolicyEdits.PathTemplate.Remote;
                Assert.That(details.value, Is.True);
                Assert.That(view.Query<Label>().ToList().Any(label =>
                    label.text?.Contains("缺少完整的构建与加载路径变量") == true &&
                    label.style.display.value != DisplayStyle.None), Is.True);
                Assert.That(_schema.LoadPath.Id, Is.EqualTo(Variable(AddressableAssetSettings.kLocalLoadPath)));
                Assert.That(EditorUtility.IsDirty(_schema), Is.False);
            }
            finally
            {
                window.Close();
            }
        }

        [Test]
        public void MissingProfileValueRevealsDetailsOnceAndKeepsTheOtherPath()
        {
            _settings.profileSettings.SetValue(_settings.activeProfileId, AddressableAssetSettings.kLocalLoadPath,
                AddressableAssetProfileSettings.undefinedEntryValue);
            var view = ResourceGroupPolicyEdits.CreateView(_group, null);
            var details = view.Q<Foldout>("group-policy-path-details");
            Assert.That(details, Is.Not.Null);
            Assert.That(details.value, Is.True);
            Assert.That(details.Q<Label>("group-policy-load-path-value").text, Is.EqualTo("未配置"));
            Assert.That(details.Q<Label>("group-policy-build-path-value").text,
                Is.EqualTo(_settings.profileSettings.GetValueById(_settings.activeProfileId, _schema.BuildPath.Id)));
            details.value = false;
            ResourceGroupPolicyEdits.RefreshView(view);
            Assert.That(details.value, Is.False);
            Assert.That(view.Q<Label>("group-policy-path-note").text, Does.Contain("未配置"));
        }

        [Test]
        public void CustomProfileReferenceSurvivesAnUnrelatedEditAndReadOnlyGroupsCannotApply()
        {
            const string variableName = "Custom.WorkbenchBuildPath";
            const string template = "Example/[BuildTarget]\n<color=red>literal</color>";
            var customId = _settings.profileSettings.CreateValue(variableName, template);
            Assert.That(_schema.BuildPath.SetVariableById(_settings, customId), Is.True);
            var draft = new ResourceGroupPolicyEdits.Draft(_group) { LabelKey = false };
            Assert.That(draft.Path, Is.EqualTo(ResourceGroupPolicyEdits.PathTemplate.Existing));
            Assert.That(draft.DescribePaths(false).Build.Value, Is.EqualTo(template));
            var details = ResourceGroupPolicyEdits.CreateView(_group, null).Q<Foldout>("group-policy-path-details");
            Assert.That(details, Is.Not.Null);
            Assert.That(details.value, Is.True);
            VisualElement pathBlock = details.Q("group-policy-paths");
            Assert.That(pathBlock.Q<Label>("group-policy-build-path-title").text, Is.EqualTo("构建路径 · " + variableName));
            var pathValue = pathBlock.Q<Label>("group-policy-build-path-value");
            Assert.That(pathValue.text, Is.EqualTo(template));
            Assert.That(pathValue.enableRichText, Is.False);
            var resolved = _settings.profileSettings.EvaluateString(_settings.activeProfileId, template);
            Assert.That(draft.DescribePaths(true).Build.Value, Is.EqualTo(resolved));
            Assert.That(draft.Apply(), Is.True);
            Assert.That(_schema.BuildPath.Id, Is.EqualTo(customId));

            using (var group = new SerializedObject(_group))
            {
                group.FindProperty("m_ReadOnly").boolValue = true;
                group.ApplyModifiedPropertiesWithoutUndo();
            }

            var readOnly = new ResourceGroupPolicyEdits.Draft(_group) { LabelKey = true };
            Assert.That(readOnly.IsReadOnly, Is.True);
            Assert.Throws<InvalidOperationException>(() => readOnly.Apply());
            Assert.That(_schema.IncludeLabelsInCatalog, Is.False);
        }

        [Test]
        public void ReleasingCompressionInheritanceKeepsTheOtherEffectiveSettings()
        {
            var inherit = typeof(BundledAssetGroupSchema).GetProperty("UseDefaultSchemaSettings");
            if (inherit == null)
            {
                var oldDraft = new ResourceGroupPolicyEdits.Draft(_group) { Compression = CompressionMode.Uncompressed };
                Assert.That(oldDraft.InheritsDefaults, Is.False);
                Assert.That(oldDraft.Apply(), Is.True);
                Assert.That(_schema.Compression, Is.EqualTo(CompressionMode.Uncompressed));
                return;
            }

            inherit.SetValue(_schema, true);
            var before = EffectiveSettings();
            var draft = new ResourceGroupPolicyEdits.Draft(_group) { Compression = CompressionMode.Uncompressed };
            Assert.That(draft.InheritsDefaults, Is.True);
            Assert.Throws<InvalidOperationException>(() => draft.Apply());
            draft.UseGroupCompression();
            Assert.That(draft.Apply(), Is.True);
            Assert.That(inherit.GetValue(_schema), Is.False);
            Assert.That(_schema.Compression, Is.EqualTo(CompressionMode.Uncompressed));
            Assert.That(EffectiveSettings(), Is.EqualTo(before));
        }

        [Test]
        public void ObserverFailureCannotLeaveHalfOfAPathPair()
        {
            var remoteBuild = Variable(AddressableAssetSettings.kRemoteBuildPath);
            var remoteLoad = Variable(AddressableAssetSettings.kRemoteLoadPath);
            var draft = new ResourceGroupPolicyEdits.Draft(_group) { Path = ResourceGroupPolicyEdits.PathTemplate.Remote };

            AddressableAssetSettings.OnModificationGlobal += FailingObserver;
            try
            {
                Assert.That(draft.Apply(), Is.True);
                Assert.That(draft.NotificationWarning, Does.Contain("notification fixture"));
                Assert.That((_schema.BuildPath.Id, _schema.LoadPath.Id), Is.EqualTo((remoteBuild, remoteLoad)));
            }
            finally
            {
                AddressableAssetSettings.OnModificationGlobal -= FailingObserver;
            }

            void FailingObserver(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object data)
            {
                if (settings == _settings && change == AddressableAssetSettings.ModificationEvent.GroupSchemaModified && ReferenceEquals(data, _schema))
                {
                    throw new InvalidOperationException("notification fixture");
                }
            }
        }

        [UnityTest]
        public IEnumerator PolicyControlsKeepDraftAndAppliedStatusSeparateAcrossViews()
        {
            var settingsFolder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(_root, "Other"));
            var otherSettings = AddressableAssetSettings.Create(settingsFolder, "Settings", true, true);
            var otherGroup = otherSettings.DefaultGroup;
            var peer = _settings.CreateGroup("Peer", false, false, false, null, typeof(BundledAssetGroupSchema));
            var session = new ResourceGroupPolicyEdits.ViewState();
            var window = EditorWindow.CreateWindow<PolicyTestWindow>();
            var schemaPath = AssetDatabase.GetAssetPath(_schema);
            var bytes = File.ReadAllBytes(schemaPath);
            try
            {
                // 使用真实分栏和滚动约束，避免保存后在无样式窗口中反复重算布局。
                var root = window.rootVisualElement;
                var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(FrameworkPackagePaths.AssetPath(
                    typeof(ResourceWorkbenchWindow).Assembly, "Editor/Systems/Resource/Workbench/ResourceWorkbench.uss"));
                Assert.That(sheet, Is.Not.Null);
                root.styleSheets.Add(sheet);
                root.AddToClassList("yl-shell");
                root.AddToClassList(EditorGUIUtility.isProSkin ? "yl-dark" : "yl-light");

                var view = Mount(_settings, _group);
                yield return null;
                var toolbar = view.Q("group-policy-toolbar");
                var scroll = view.Q<ScrollView>("group-policy-scroll");
                Assert.That(toolbar.parent, Is.SameAs(scroll.parent));
                var pending = toolbar.Q<Label>("group-policy-pending");
                Assert.That(toolbar.Q<Label>("group-policy-title").text, Is.EqualTo(_group.Name));
                Assert.That(pending.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(toolbar.Q("group-policy-actions").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(toolbar.Q("group-policy-storage").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(toolbar.Q("group-policy-result").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(toolbar.Q<Button>("group-policy-apply").enabledSelf, Is.False);
                var discard = toolbar.Q<Button>("group-policy-discard");
                Assert.That(discard.text, Is.EqualTo("放弃更改"));
                Assert.That(discard.enabledSelf, Is.False);
                var save = toolbar.Q<Button>("group-policy-save");
                Assert.That(save.text, Is.EqualTo("保存资源配置"));
                Assert.That(save.tooltip, Does.Contain("当前分组 Schema 中已应用的策略"));
                bool inBuild = _schema.IncludeInBuild;
                view.Q<Toggle>("group-policy-in-build").value = !inBuild;

                Assert.That(pending.text, Is.EqualTo("有待应用更改"));
                Assert.That(pending.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(toolbar.Q("group-policy-actions").style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(toolbar.Q<Button>("group-policy-apply").enabledSelf, Is.True);
                Assert.That(toolbar.Q<Button>("group-policy-discard").enabledSelf, Is.True);
                Assert.That(toolbar.Q<Button>("group-policy-save").enabledSelf, Is.False);
                Assert.That(toolbar.Q<Label>("group-policy-build-status").text, Is.EqualTo(inBuild ? "参与构建" : "已排除"));
                Assert.That(_schema.IncludeInBuild, Is.EqualTo(inBuild));
                Assert.That(EditorUtility.IsDirty(_schema), Is.False);

                Assert.That(Mount(_settings, peer).Q<Button>("group-policy-discard").enabledSelf, Is.False);
                Assert.That(Mount(otherSettings, otherGroup).Q<Button>("group-policy-discard").enabledSelf, Is.False);
                view = Mount(_settings, _group);
                Assert.That(view.Q<Toggle>("group-policy-in-build").value, Is.EqualTo(!inBuild));
                var path = view.Q<YLEditorMenu.SelectField<ResourceGroupPolicyEdits.PathTemplate>>(
                    "group-policy-path");
                var appliedLoadPath = _schema.LoadPath.Id;
                path.value = ResourceGroupPolicyEdits.PathTemplate.Remote;
                Assert.That(view.Q<Label>("group-policy-build-path-title").text,
                    Does.Contain(AddressableAssetSettings.kRemoteBuildPath));
                Assert.That(view.Q<Label>("group-policy-load-path-title").text,
                    Does.Contain(AddressableAssetSettings.kRemoteLoadPath));
                Assert.That(_schema.BuildPath.Id, Is.EqualTo(Variable(AddressableAssetSettings.kLocalBuildPath)));

                _schema.BundleMode = PackingMode.PackSeparately;
                ResourceGroupPolicyEdits.RefreshView(view);
                Assert.That(view.Q<Label>("group-policy-pending").text, Does.Contain("环境已变化"));
                var refreshedPath = view.Q<YLEditorMenu.SelectField<ResourceGroupPolicyEdits.PathTemplate>>(
                    "group-policy-path");
                Assert.That(refreshedPath.value, Is.EqualTo(ResourceGroupPolicyEdits.PathTemplate.Remote));
                Assert.That(_schema.LoadPath.Id, Is.EqualTo(appliedLoadPath));
                Assert.That(view.Q<Button>("group-policy-apply").enabledSelf, Is.False);
                Assert.That(view.Q<Button>("group-policy-discard").text, Does.Contain("重新读取"));
                Assert.That(view.Q<Toggle>("group-policy-in-build").value, Is.EqualTo(!inBuild));

                view = Mount(_settings, _group);
                Assert.That(view.Q<Toggle>("group-policy-in-build").value, Is.EqualTo(!inBuild));
                Submit(view.Q<Button>("group-policy-discard"));
                Assert.That(view.Q<Label>("group-policy-pending").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(view.Q<Toggle>("group-policy-in-build").value, Is.EqualTo(inBuild));
                Assert.That(view.Q<YLEditorMenu.SelectField<PackingMode>>("group-policy-packing").value, Is.EqualTo(PackingMode.PackSeparately));

                view.Q<Toggle>("group-policy-in-build").value = !inBuild;
                var applyAction = view.Q<Button>("group-policy-apply");
                window.Focus();
                yield return null;
                applyAction.Focus();
                yield return null;
                Assert.That(view.focusController.focusedElement, Is.SameAs(applyAction));
                Submit(applyAction);
                Assert.That(view.Q<Label>("group-policy-build-status").text, Is.EqualTo(!inBuild ? "参与构建" : "已排除"));
                Assert.That(_schema.IncludeInBuild, Is.EqualTo(!inBuild));
                Assert.That(File.ReadAllBytes(schemaPath), Is.EqualTo(bytes));
                Assert.That(view.Q<Button>("group-policy-save").enabledSelf, Is.True);
                Assert.That(view.Q<Button>("group-policy-save").style.display.value, Is.EqualTo(DisplayStyle.Flex));
                var files = view.Q<Foldout>("group-policy-storage-files");
                Assert.That(files, Is.Not.Null);
                Assert.That(files.value, Is.False);
                var pendingFiles = ResourceConfigurationSave.InspectPolicy(_settings, _schema).Pending;
                var saveCount = view.Q<Label>("group-policy-save-count");
                Assert.That(saveCount.text, Is.EqualTo($"待保存 {pendingFiles.Count} 个文件"));
                Assert.That(saveCount.parent, Is.SameAs(view.Q<Button>("group-policy-save").parent));
                Assert.That(saveCount.parent.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(files.text, Does.Contain(pendingFiles.Count.ToString()));
                files.value = true;
                Assert.That(files.Q<Label>("group-policy-storage-paths").text, Is.EqualTo(string.Join("\n", pendingFiles)));
                ResourceGroupPolicyEdits.RefreshView(view);
                Assert.That(files.value, Is.True);
                yield return null;
                Assert.That(view.focusController.focusedElement, Is.SameAs(view.Q<Button>("group-policy-save")));

                view.Q<Toggle>("group-policy-in-build").value = inBuild;
                Submit(view.Q<Button>("group-policy-save"));
                Assert.That(view.Q<Button>("group-policy-save").enabledSelf, Is.False);
                Assert.That(files.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(saveCount.parent.style.display.value, Is.EqualTo(DisplayStyle.None));
                yield return null;
                Assert.That(view.Q<ScrollView>("group-policy-scroll").contentViewport.layout.height, Is.GreaterThan(0));
                Assert.That(view.focusController.focusedElement, Is.SameAs(view.Q<Label>("group-policy-title")));
                Assert.That(view.Q<Label>("group-policy-pending").text, Is.EqualTo("有待应用更改"));
                Assert.That(_schema.IncludeInBuild, Is.EqualTo(!inBuild));
                Assert.That(File.ReadAllBytes(schemaPath), Is.Not.EqualTo(bytes));
            }
            finally
            {
                window.Close();
            }

            VisualElement Mount(AddressableAssetSettings settings, AddressableAssetGroup group)
            {
                var view = ResourceGroupPolicyEdits.CreateView(group, null, state: session, settings: settings);
                window.rootVisualElement.Clear();
                window.rootVisualElement.Add(view);
                return view;
            }
        }

        [UnityTest]
        public IEnumerator SectionHelpExplainsGroupPolicyWithoutChangingTheDraftOrSchema()
        {
            var readOnly = _settings.CreateGroup("Read Only", false, true, false, null, typeof(BundledAssetGroupSchema));
            var original = Values();
            string schemaPath = AssetDatabase.GetAssetPath(_schema);
            var bytes = File.ReadAllBytes(schemaPath);
            var window = EditorWindow.CreateWindow<PolicyTestWindow>();
            try
            {
                var view = ResourceGroupPolicyEdits.CreateView(_group, null, settings: _settings);
                window.rootVisualElement.Add(view);
                yield return null;

                var path = view.Q<YLEditorMenu.SelectField<ResourceGroupPolicyEdits.PathTemplate>>("group-policy-path");
                var details = view.Q<Foldout>("group-policy-path-details");
                Assert.That(details, Is.Not.Null);
                Assert.That(details.value, Is.False);
                Assert.That(details.text, Does.Contain("路径"));
                details.value = true;
                var resolve = details.Q<Button>("group-policy-resolve-paths");
                Assert.That(resolve.text, Does.Contain("解析"));
                Submit(resolve);
                var expected = new ResourceGroupPolicyEdits.Draft(_group).DescribePaths(evaluate: true);
                Assert.That(details.Q<Label>("group-policy-build-path-value").text, Is.EqualTo(expected.Build.Value));
                Assert.That(details.Q<Label>("group-policy-load-path-value").text, Is.EqualTo(expected.Load.Value));
                details.value = false;
                var packing = view.Q<YLEditorMenu.SelectField<PackingMode>>("group-policy-packing");
                var compression = view.Q<YLEditorMenu.SelectField<CompressionMode>>("group-policy-compression");
                var inBuild = view.Q<Toggle>("group-policy-in-build");
                var address = view.Q<Toggle>("group-policy-address-key");
                Assert.That(path.tooltip, Does.Contain("当前 Profile").And.Contain("加载路径"));
                Assert.That(packing.tooltip, Does.Contain("场景与其他资源各自成包").And.Contain("标签集合"));
                Assert.That(compression.tooltip, Does.Contain("LZ4").And.Contain("LZMA").And.Contain("构建报告"));
                Assert.That(inBuild.tooltip, Does.Contain("跳过此组").And.Contain("生成常量"));
                Assert.That(address.tooltip, Does.Contain("字符串地址"));
                Assert.That(view.Q<Toggle>("group-policy-guid-key").tooltip, Does.Contain("AssetReference"));
                Assert.That(view.Q<Toggle>("group-policy-label-key").tooltip, Does.Contain("按标签查询或批量加载"));

                var packingHelp = view.Q<Button>("workbench-help-packing");
                var packingNote = view.Q<Label>("workbench-help-packing-note");
                var keysHelp = view.Q<Button>("workbench-help-keys");
                var keysNote = view.Q<Label>("workbench-help-keys-note");
                ResourceWorkbenchDeliveryTests.AssertHelpIcon(packingHelp);
                ResourceWorkbenchDeliveryTests.AssertHelpIcon(keysHelp);
                Assert.That(packingNote.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(keysNote.style.display.value, Is.EqualTo(DisplayStyle.None));

                Submit(packingHelp);
                Assert.That(packingNote.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(packingNote.text, Does.Contain("选择分包方式"));
                Assert.That(keysNote.style.display.value, Is.EqualTo(DisplayStyle.None));
                Submit(keysHelp);
                Assert.That(keysNote.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(keysNote.text, Does.Contain("GUID 键"));
                Submit(packingHelp);
                Submit(keysHelp);
                Assert.That(packingNote.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(keysNote.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(view.Q<YLEditorMenu.SelectField<PackingMode>>(packing.name), Is.SameAs(packing));
                Assert.That(view.Q<Toggle>(address.name), Is.SameAs(address));
                Assert.That(view.Q<Button>("group-policy-apply").enabledSelf, Is.False);
                Assert.That(Values(), Is.EqualTo(original));
                Assert.That(EditorUtility.IsDirty(_schema), Is.False);
                Assert.That(File.ReadAllBytes(schemaPath), Is.EqualTo(bytes));

                var readOnlyView = ResourceGroupPolicyEdits.CreateView(readOnly, null, settings: _settings);
                window.rootVisualElement.Add(readOnlyView);
                Assert.That(readOnlyView.Q<Button>("workbench-help-packing").enabledInHierarchy, Is.True);
                Assert.That(readOnlyView.Q<Button>("workbench-help-keys").enabledInHierarchy, Is.True);
                Assert.That(readOnlyView.Q<Foldout>("group-policy-path-details").enabledInHierarchy, Is.True);
                Assert.That(readOnlyView.Q<Toggle>(address.name).enabledInHierarchy, Is.False);
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator OnlyManageableStandardGroupsShowTheRenameActionInTheHeader()
        {
            var manageable = _settings.CreateGroup("Manageable", false, false, false, null, typeof(BundledAssetGroupSchema));
            var readOnly = _settings.CreateGroup("Read Only", false, true, false, null, typeof(BundledAssetGroupSchema));
            var unsupported = _settings.CreateGroup("Unsupported", false, false, false, null, typeof(ContentUpdateGroupSchema));
            var window = EditorWindow.CreateWindow<PolicyTestWindow>();
            int requested = 0;
            try
            {
                var view = ResourceGroupPolicyEdits.CreateView(manageable, null, settings: _settings,
                    renameGroup: () => requested++);
                window.rootVisualElement.Add(view);
                yield return null;
                var rename = view.Q("group-policy-toolbar").Q<Button>("group-policy-rename");
                Assert.That(rename.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Submit(rename);
                Assert.That(requested, Is.EqualTo(1));

                foreach (var group in new[] { readOnly, unsupported })
                {
                    var other = ResourceGroupPolicyEdits.CreateView(group, null, settings: _settings,
                        renameGroup: () => requested++);
                    Assert.That(other.Q<Button>("group-policy-rename").style.display.value, Is.EqualTo(DisplayStyle.None));
                }
                var withoutAction = ResourceGroupPolicyEdits.CreateView(manageable, null, settings: _settings);
                Assert.That(withoutAction.Q<Button>("group-policy-rename").style.display.value, Is.EqualTo(DisplayStyle.None));
            }
            finally
            {
                window.Close();
            }
        }

        [Test]
        public void ScopedSavesLeaveOtherSettingsPeerSchemaPrefabAndSceneUntouched()
        {
            var otherFolder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(_root, "Other"));
            var otherSettings = AddressableAssetSettings.Create(otherFolder, "Settings", true, true);
            var peer = _settings.CreateGroup("Peer", false, false, false, null, typeof(BundledAssetGroupSchema));
            var peerSchema = peer.GetSchema<BundledAssetGroupSchema>();
            AssetDatabase.SaveAssetIfDirty(_settings);
            AssetDatabase.SaveAssetIfDirty(peer);
            AssetDatabase.SaveAssetIfDirty(peerSchema);
            var prefabPath = _root + "/sentinel.prefab";
            var source = new GameObject("Sentinel");
            GameObject prefab;
            try
            {
                prefab = PrefabUtility.SaveAsPrefabAsset(source, prefabPath);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(source);
            }

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            try
            {
                Assert.That(EditorSceneManager.MarkSceneDirty(scene), Is.True);
                var schemaPath = AssetDatabase.GetAssetPath(_schema);
                var settingsPath = AssetDatabase.GetAssetPath(_settings);
                var peerPath = AssetDatabase.GetAssetPath(peerSchema);
                var foreignPath = AssetDatabase.GetAssetPath(otherSettings);
                var beforeSchema = File.ReadAllBytes(schemaPath);
                var beforeSettings = File.ReadAllBytes(settingsPath);
                var beforePeer = File.ReadAllBytes(peerPath);
                var beforeForeign = File.ReadAllBytes(foreignPath);
                var beforePrefab = File.ReadAllBytes(prefabPath);

                var draft = new ResourceGroupPolicyEdits.Draft(_group) { AddressKey = !_schema.IncludeAddressInCatalog };
                Assert.That(draft.Apply(), Is.True);
                _settings.OverridePlayerVersion = "selected";
                otherSettings.OverridePlayerVersion = "other";
                peerSchema.IncludeAddressInCatalog = !peerSchema.IncludeAddressInCatalog;
                prefab.tag = "Respawn";
                EditorUtility.SetDirty(_settings);
                EditorUtility.SetDirty(otherSettings);
                EditorUtility.SetDirty(peerSchema);
                EditorUtility.SetDirty(prefab);

                var policy = ResourceConfigurationSave.Save(InspectPolicy());
                Assert.That(policy.Saved, Is.EqualTo(new[] { schemaPath }));
                Assert.That(policy.Blocked, Is.Empty);
                Assert.That(File.ReadAllBytes(schemaPath), Is.Not.EqualTo(beforeSchema));
                Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(beforeSettings));
                Assert.That(File.ReadAllBytes(peerPath), Is.EqualTo(beforePeer));

                var settings = ResourceConfigurationSave.Save(ResourceConfigurationSave.Inspect(_settings, ResourceConfigurationSave.Scope.Settings));
                Assert.That(settings.Saved, Is.EqualTo(new[] { settingsPath }));
                Assert.That(settings.Blocked, Is.Empty);
                Assert.That(File.ReadAllBytes(settingsPath), Is.Not.EqualTo(beforeSettings));
                Assert.That(File.ReadAllBytes(peerPath), Is.EqualTo(beforePeer));

                var groups = ResourceConfigurationSave.Save(InspectGroups());
                Assert.That(groups.Saved, Is.EqualTo(new[] { peerPath }));
                Assert.That(groups.Blocked, Is.Empty);
                Assert.That(File.ReadAllBytes(peerPath), Is.Not.EqualTo(beforePeer));

                Assert.That(scene.isDirty, Is.True);
                Assert.That(EditorUtility.IsDirty(prefab), Is.True);
                Assert.That(EditorUtility.IsDirty(otherSettings), Is.True);
                Assert.That(File.ReadAllBytes(prefabPath), Is.EqualTo(beforePrefab));
                Assert.That(File.ReadAllBytes(foreignPath), Is.EqualTo(beforeForeign));
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }

        [Test]
        public void AssetSaveAccountsForAllDirtySubassetsAndWritesEachAllowedFileOnce()
        {
            var schemaPath = AssetDatabase.GetAssetPath(_schema);
            var sibling = ScriptableObject.CreateInstance<ContentUpdateGroupSchema>();
            sibling.name = "Owned subasset";
            using (var serialized = new SerializedObject(sibling))
            {
                serialized.FindProperty("m_Group").objectReferenceValue = _group;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            AssetDatabase.AddObjectToAsset(sibling, schemaPath);
            var unrelated = new AnimationClip { name = "Unrelated subasset" };
            AssetDatabase.AddObjectToAsset(unrelated, schemaPath);
            _group.Schemas.Add(sibling);
            EditorUtility.SetDirty(_group);
            AssetDatabase.SaveAssetIfDirty(_group);
            AssetDatabase.SaveAssetIfDirty(_schema);
            Assert.That(EditorUtility.IsDirty(_group), Is.False);
            Assert.That(AssetDatabase.LoadAllAssetsAtPath(schemaPath), Does.Contain(sibling));
            Assert.That(AssetDatabase.LoadAllAssetsAtPath(schemaPath), Does.Contain(unrelated));
            var before = File.ReadAllBytes(schemaPath);

            _schema.IncludeAddressInCatalog = !_schema.IncludeAddressInCatalog;
            EditorUtility.SetDirty(_schema);
            var preview = InspectGroups();
            Assert.That(preview.Pending, Is.EqualTo(new[] { schemaPath }));
            sibling.StaticContent = !sibling.StaticContent;
            EditorUtility.SetDirty(sibling);
            var skipped = ResourceConfigurationSave.Save(preview);
            Assert.That(skipped.Saved, Is.Empty);
            Assert.That(skipped.Blocked, Has.Count.EqualTo(1));
            Assert.That(skipped.Blocked[0], Does.Contain("新变更的对象"));
            Assert.That(File.ReadAllBytes(schemaPath), Is.EqualTo(before));

            var policy = InspectPolicy();
            Assert.That(policy.Pending, Is.Empty);
            Assert.That(policy.Blocked, Has.Count.EqualTo(1));
            Assert.That(policy.Blocked[0], Does.Contain(schemaPath));
            Assert.That(File.ReadAllBytes(schemaPath), Is.EqualTo(before));

            unrelated.name = "Unrelated unsaved changes";
            EditorUtility.SetDirty(unrelated);
            var blocked = InspectGroups();
            Assert.That(blocked.Pending, Is.Empty);
            Assert.That(blocked.Blocked, Has.Count.EqualTo(1));
            Assert.That(File.ReadAllBytes(schemaPath), Is.EqualTo(before));
            EditorUtility.ClearDirty(unrelated);
            unrelated.name = "Unrelated subasset";
            EditorUtility.ClearDirty(unrelated);

            var saved = ResourceConfigurationSave.Save(InspectGroups());
            Assert.That(saved.Saved, Is.EqualTo(new[] { schemaPath }));
            Assert.That(saved.Blocked, Is.Empty);
            Assert.That(File.ReadAllBytes(schemaPath), Is.Not.EqualTo(before));
            Assert.That(EditorUtility.IsDirty(_schema), Is.False);
            Assert.That(EditorUtility.IsDirty(sibling), Is.False);
        }

        [Test]
        public void SaveRechecksWriteabilityAndRejectsSharedSchemaReferences()
        {
            var peer = _settings.CreateGroup("Peer", false, false, false, null, typeof(ContentUpdateGroupSchema));
            var peerSchema = peer.GetSchema<ContentUpdateGroupSchema>();
            var peerPath = AssetDatabase.GetAssetPath(peerSchema);
            var path = AssetDatabase.GetAssetPath(_schema);
            var previous = File.ReadAllBytes(path);
            _schema.IncludeAddressInCatalog = !_schema.IncludeAddressInCatalog;
            EditorUtility.SetDirty(_schema);
            var policyPreview = InspectPolicy();
            Assert.That(policyPreview.Pending, Is.EqualTo(new[] { path }));
            peerSchema.StaticContent = !peerSchema.StaticContent;
            EditorUtility.SetDirty(peerSchema);
            var groupsPreview = InspectGroups();

            var attributes = File.GetAttributes(path);
            try
            {
                File.SetAttributes(path, attributes | FileAttributes.ReadOnly);
                var blocked = ResourceConfigurationSave.Save(policyPreview);
                Assert.That(blocked.Saved, Is.Empty);
                Assert.That(blocked.Blocked, Has.Count.EqualTo(1));
                Assert.That(blocked.Blocked[0], Does.Contain("不可写"));

                var partial = ResourceConfigurationSave.Save(groupsPreview);
                Assert.That(partial.Saved, Is.EqualTo(new[] { peerPath }));
                Assert.That(partial.Blocked, Has.Count.EqualTo(1));
                Assert.That(partial.Blocked[0], Does.Contain(path));
            }
            finally
            {
                File.SetAttributes(path, attributes);
            }

            var ownershipPreview = InspectPolicy();
            peer.Schemas.Add(_schema);
            var ambiguous = ResourceConfigurationSave.Save(ownershipPreview);
            Assert.That(ambiguous.Saved, Is.Empty);
            Assert.That(ambiguous.Blocked, Has.Count.EqualTo(1));
            Assert.That(ambiguous.Blocked[0], Does.Contain("归属"));
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(previous));
            Assert.That(EditorUtility.IsDirty(_schema), Is.True);
        }

        [Test]
        public void SaveWritesOnlyPreviouslyListedFilesEvenWhenOtherFilesBecomeEligible()
        {
            var late = _settings.CreateGroup("Late", false, false, false, null, typeof(BundledAssetGroupSchema))
                .GetSchema<BundledAssetGroupSchema>();
            var locked = _settings.CreateGroup("Locked", false, false, false, null, typeof(BundledAssetGroupSchema))
                .GetSchema<BundledAssetGroupSchema>();
            var path = AssetDatabase.GetAssetPath(_schema);
            var latePath = AssetDatabase.GetAssetPath(late);
            var lockedPath = AssetDatabase.GetAssetPath(locked);
            var lateBefore = File.ReadAllBytes(latePath);
            var lockedBefore = File.ReadAllBytes(lockedPath);
            _schema.IncludeAddressInCatalog = !_schema.IncludeAddressInCatalog;
            locked.IncludeAddressInCatalog = !locked.IncludeAddressInCatalog;

            ResourceConfigurationSave.Result preview;
            var attributes = File.GetAttributes(lockedPath);
            try
            {
                File.SetAttributes(lockedPath, attributes | FileAttributes.ReadOnly);
                preview = InspectGroups();
                Assert.That(preview.Pending, Is.EqualTo(new[] { path }));
                Assert.That(preview.Blocked, Has.Count.EqualTo(1));
                Assert.That(preview.Blocked[0], Does.Contain(lockedPath));
            }
            finally
            {
                File.SetAttributes(lockedPath, attributes);
            }

            late.IncludeAddressInCatalog = !late.IncludeAddressInCatalog;
            var result = ResourceConfigurationSave.Save(preview);
            Assert.That(result.Saved, Is.EqualTo(new[] { path }));
            Assert.That(result.Blocked, Is.Empty);
            Assert.That(File.ReadAllBytes(latePath), Is.EqualTo(lateBefore));
            Assert.That(File.ReadAllBytes(lockedPath), Is.EqualTo(lockedBefore));
            Assert.That(EditorUtility.IsDirty(late), Is.True);
            Assert.That(EditorUtility.IsDirty(locked), Is.True);
            Assert.That(InspectGroups().Pending, Is.EquivalentTo(new[] { latePath, lockedPath }));
        }

        [Test]
        public void SaveRejectsAFileThatMovedSinceItWasListed()
        {
            var path = AssetDatabase.GetAssetPath(_schema);
            var movedPath = Path.GetDirectoryName(path)?.Replace('\\', '/') + "/MovedPolicy.asset";
            _schema.IncludeAddressInCatalog = !_schema.IncludeAddressInCatalog;
            var preview = InspectPolicy();
            Assert.That(preview.Pending, Is.EqualTo(new[] { path }));
            Assert.That(AssetDatabase.MoveAsset(path, movedPath), Is.Empty);
            var before = File.ReadAllBytes(movedPath);

            var result = ResourceConfigurationSave.Save(preview);
            Assert.That(result.Saved, Is.Empty);
            Assert.That(result.Blocked, Has.Count.EqualTo(1));
            Assert.That(result.Blocked[0], Does.Contain(path));
            Assert.That(File.Exists(path), Is.False);
            Assert.That(File.ReadAllBytes(movedPath), Is.EqualTo(before));
        }

        [Test]
        public void SaveRejectsAReplacementNotYetRefreshedByUnity()
        {
            var path = AssetDatabase.GetAssetPath(_schema);
            var metaPath = path + ".meta";
            var originalBytes = File.ReadAllBytes(path);
            var originalMetaBytes = File.ReadAllBytes(metaPath);
            string originalGuid = AssetDatabase.AssetPathToGUID(path);
            var foreign = _group.GetSchema<ContentUpdateGroupSchema>();
            var foreignPath = AssetDatabase.GetAssetPath(foreign);
            var replacementBytes = File.ReadAllBytes(foreignPath);
            var replacementMetaBytes = File.ReadAllBytes(foreignPath + ".meta");
            _schema.IncludeAddressInCatalog = !_schema.IncludeAddressInCatalog;
            var preview = InspectPolicy();
            Assert.That(preview.Pending, Is.EqualTo(new[] { path }));

            AssetDatabase.DisallowAutoRefresh();
            try
            {
                File.WriteAllBytes(path, replacementBytes);
                File.WriteAllBytes(metaPath, replacementMetaBytes);
                Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(originalGuid));
                var result = ResourceConfigurationSave.Save(preview);
                Assert.That(result.Saved, Is.Empty);
                Assert.That(result.Blocked, Has.Count.EqualTo(1));
                Assert.That(result.Blocked[0], Does.Contain(".meta"));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(replacementBytes));
                Assert.That(File.ReadAllBytes(metaPath), Is.EqualTo(replacementMetaBytes));
                Assert.That(EditorUtility.IsDirty(_schema), Is.True);
            }
            finally
            {
                File.WriteAllBytes(path, originalBytes);
                File.WriteAllBytes(metaPath, originalMetaBytes);
                AssetDatabase.AllowAutoRefresh();
            }
        }

        private ResourceConfigurationSave.Result InspectPolicy() =>
            ResourceConfigurationSave.InspectPolicy(_settings, _schema);

        private ResourceConfigurationSave.Result InspectGroups() =>
            ResourceConfigurationSave.Inspect(_settings, ResourceConfigurationSave.Scope.GroupsAndSchemas);

        private sealed class PolicyTestWindow : EditorWindow
        {
        }

        private static void Submit(Button button)
        {
            using var submit = NavigationSubmitEvent.GetPooled();
            submit.target = button;
            button.SendEvent(submit);
        }

        private string Variable(string name) => _settings.profileSettings.GetProfileDataByName(name).Id;

        private (string, string, PackingMode, CompressionMode, bool, bool, bool, bool) Values() =>
            (_schema.BuildPath.Id, _schema.LoadPath.Id, _schema.BundleMode, _schema.Compression,
                _schema.IncludeInBuild, _schema.IncludeAddressInCatalog, _schema.IncludeGUIDInCatalog, _schema.IncludeLabelsInCatalog);

        private object[] EffectiveSettings()
        {
            var fields = new List<object>
            {
                _schema.UseAssetBundleCache, _schema.AssetBundledCacheClearBehavior, _schema.UseAssetBundleCrc,
                _schema.UseAssetBundleCrcForCachedBundles, _schema.BundleNaming
            };
            var strip = typeof(BundledAssetGroupSchema).GetProperty("StripDownloadOptions");
            if (strip != null)
            {
                fields.Add(strip.GetValue(_schema));
            }

            return fields.ToArray();
        }
    }
}
