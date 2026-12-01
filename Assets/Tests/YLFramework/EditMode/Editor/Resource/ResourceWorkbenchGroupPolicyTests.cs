using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Resource;
using CompressionMode = UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema.BundleCompressionMode;
using PackingMode = UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema.BundlePackingMode;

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
            if (_schema)
            {
                Undo.ClearUndo(_schema);
            }

            if (!string.IsNullOrEmpty(_root))
            {
                Assert.That(AssetDatabase.DeleteAsset(_root), Is.True, _root);
            }
        }

        [UnityTest]
        public IEnumerator ApplyPublishesAnEntirePolicyAndRestoresItWithOneUndo()
        {
            var before = Values();
            string schemaPath = AssetDatabase.GetAssetPath(_schema);
            var fileBytes = File.ReadAllBytes(schemaPath);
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
            Assert.That(EditorUtility.IsDirty(_group), Is.False);
            Assert.That(File.ReadAllBytes(schemaPath), Is.EqualTo(fileBytes));
            Assert.That(File.ReadAllBytes(schemaPath + ".meta"), Is.EqualTo(metaBytes));

            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            yield return null;
            Assert.That(Values(), Is.EqualTo(before));
            Undo.PerformRedo();
            yield return null;
            Assert.That(Values(), Is.EqualTo(after));

            AssetDatabase.SaveAssetIfDirty(_schema);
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
            _settings.profileSettings.CreateValue(AddressableAssetProfileSettings.customEntryString, oldValue);
            AssetDatabase.SaveAssetIfDirty(_settings);
            var settingsPath = AssetDatabase.GetAssetPath(_settings);
            byte[] bytes = File.ReadAllBytes(settingsPath);
            byte[] metadata = File.ReadAllBytes(settingsPath + ".meta");

            // Set up a loaded legacy table after Unity's import and save callbacks have completed.
            var profileVersion = typeof(AddressableAssetProfileSettings).GetField("m_ProfileVersion",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Assert.That(profileVersion, Is.Not.Null);
            profileVersion.SetValue(_settings.profileSettings, 0);
            var previous = EditorJsonUtility.ToJson(_settings);
            Assert.That(previous, Does.Contain(oldValue));
            AssertLegacyFormat();
            int modifications = 0;
            AddressableAssetSettings.OnModificationGlobal += Observe;
            try
            {
                VisualElement policy = ResourceGroupPolicyEdits.CreateView(_group, null);
                var draft = new ResourceGroupPolicyEdits.Draft(_group);
                Assert.That(policy.Q<PopupField<ResourceGroupPolicyEdits.PathTemplate>>("group-policy-path"), Is.Not.Null);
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
        public void CustomProfileReferenceSurvivesAnUnrelatedEditAndReadOnlyGroupsCannotApply()
        {
            const string variableName = "Custom.WorkbenchBuildPath";
            const string template = "Example/[BuildTarget]\n<color=red>literal</color>";
            var customId = _settings.profileSettings.CreateValue(variableName, template);
            Assert.That(_schema.BuildPath.SetVariableById(_settings, customId), Is.True);
            var draft = new ResourceGroupPolicyEdits.Draft(_group) { LabelKey = false };
            Assert.That(draft.Path, Is.EqualTo(ResourceGroupPolicyEdits.PathTemplate.Existing));
            Assert.That(draft.DescribePaths(false).Build.Value, Is.EqualTo(template));
            VisualElement pathBlock = ResourceGroupPolicyEdits.CreateView(_group, null).Q("group-policy-paths");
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
