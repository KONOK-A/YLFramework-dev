using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Build.DataBuilders;
using UnityEditor.AddressableAssets.Build.Layout;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.Compilation;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.Initialization;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.AddressableAssets.ResourceProviders;
using UnityEngine.ResourceManagement;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;
using YLFramework.Editor.Resource;
using YLFramework.Resource;
using YLFramework.Testing;
using CompressionMode = UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema.BundleCompressionMode;
using PackingMode = UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema.BundlePackingMode;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables")]
    [Category("YL.Resource.Addressables.Build")]
    public sealed class ResourceAddressablesBuildTests
    {
        private const string PackedContract = "YL.Resource.Addressables.PackedContract";
        private const string SceneLabel = "packed-scene-shared-label";
        private const string DefaultRegistration = AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName;
        private const string LegacyRegistration = AddressableAssetSettingsDefaultObject.kDefaultConfigAssetName;
        private string _root;
        private AddressableAssetSettings _settings;
        private FieldInfo _defaultCache;
        private object _previousCache;
        private UnityEngine.Object _previousRegistration;
        private UnityEngine.Object _previousLegacyRegistration;
        private bool _restoreRegistration;

        [SetUp]
        public void SetUp()
        {
            // The official setter rewrites the registered asset and saves all dirty assets, even when restoring null.
            _defaultCache = typeof(AddressableAssetSettingsDefaultObject).GetField("s_DefaultSettingsObject", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(_defaultCache, Is.Not.Null);
            _previousCache = _defaultCache.GetValue(null);
            EditorBuildSettings.TryGetConfigObject(DefaultRegistration, out _previousRegistration);
            EditorBuildSettings.TryGetConfigObject(LegacyRegistration, out _previousLegacyRegistration);
            _restoreRegistration = true;
            try
            {
                EditorBuildSettings.RemoveConfigObject(DefaultRegistration);
                EditorBuildSettings.RemoveConfigObject(LegacyRegistration);
                _defaultCache.SetValue(null, null);

                var folder = "YLAddressablesBuild-" + Guid.NewGuid().ToString("N");
                var folderGuid = AssetDatabase.CreateFolder("Assets", folder);
                Assert.That(folderGuid, Is.Not.Empty);
                _root = AssetDatabase.GUIDToAssetPath(folderGuid);
                AssetDatabase.CreateFolder(_root, "Configuration");
                _settings = AddressableAssetSettings.Create(_root + "/Configuration", "Settings", true, true);
                _settings.DisableCatalogUpdateOnStartup = true;
                SaveSettings();

                var registration = ScriptableObject.CreateInstance<AddressableAssetSettingsDefaultObject>();
                using var serialized = new SerializedObject(registration);
                serialized.FindProperty("m_AddressableAssetSettingsGuid").stringValue = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(_settings));
                serialized.ApplyModifiedPropertiesWithoutUndo();
                AssetDatabase.CreateAsset(registration, _root + "/Configuration/DefaultObject.asset");
                EditorBuildSettings.AddConfigObject(DefaultRegistration, registration, true);
                Assert.That(AddressableAssetSettingsDefaultObject.SettingsExists, Is.True);
                Assert.That(AddressableAssetSettingsDefaultObject.Settings, Is.SameAs(_settings));
            }
            catch
            {
                TearDown();
                throw;
            }
        }

        [TearDown]
        public void TearDown()
        {
            if (!_restoreRegistration)
            {
                return;
            }
            _restoreRegistration = false;
            EditorBuildSettings.RemoveConfigObject(DefaultRegistration);
            _defaultCache.SetValue(null, null);
            try
            {
                if (!string.IsNullOrEmpty(_root))
                {
                    AssetDatabase.DeleteAsset(_root);
                    _root = null;
                }
            }
            finally
            {
                if (_previousLegacyRegistration)
                {
                    EditorBuildSettings.AddConfigObject(LegacyRegistration, _previousLegacyRegistration, true);
                }
                if (_previousRegistration)
                {
                    EditorBuildSettings.AddConfigObject(DefaultRegistration, _previousRegistration, true);
                }
                _defaultCache.SetValue(null, _previousCache);
            }
        }

        [Test]
        public void AutomaticCatalogUpdatesBlockOfficialBuildWithoutChangingTheSetting()
        {
            _settings.DisableCatalogUpdateOnStartup = false;
            SaveSettings();
            var before = EditorJsonUtility.ToJson(_settings);

            Assert.Throws<InvalidOperationException>(() => ResourceEditorOperations.ValidateBuild(_settings));

            Assert.That(_settings.DisableCatalogUpdateOnStartup, Is.False);
            Assert.That(EditorJsonUtility.ToJson(_settings), Is.EqualTo(before));
        }

        [Test]
        public void NonDefaultSettingsCannotAccidentallyBuildAnotherOfficialConfiguration()
        {
            var other = ScriptableObject.CreateInstance<AddressableAssetSettings>();
            try
            {
                var error = Assert.Throws<InvalidOperationException>(() => ResourceEditorOperations.ValidateBuild(other));
                Assert.That(error.Message, Does.Contain("Addressables 中选择并保存工程默认设置"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(other);
            }
        }

        [Test]
        public void ExistingContentStateArchiveIsNeverOverwritten()
        {
            var path = Path.Combine(Path.GetTempPath(), "kilo", "YLContentState-" + Guid.NewGuid().ToString("N") + ".bin");
            var bytes = new byte[] { 3, 1, 4, 1, 5 };
            File.WriteAllBytes(path, bytes);
            try
            {
                Assert.Throws<IOException>(() => ResourceEditorOperations.BuildContent(_settings, path));
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Test]
        public void ContentUpdateCannotUseTheLiveOverwritableBuildStateAsItsFrozenBaseline()
        {
            var liveState = ContentUpdateScript.GetContentStateDataPath(false, _settings);
            Assert.Throws<ArgumentException>(() => ResourceEditorOperations.BuildContentUpdate(_settings, liveState));
        }

        [Test]
        public void BuildPreflightReportsUnsavedInputsAndSimulationBuilderWithoutSavingThem()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var packedIndex = _settings.ActivePlayerDataBuilderIndex;
            var simulationIndex = _settings.DataBuilders.FindIndex(builder => builder is BuildScriptFastMode);
            Assert.That(simulationIndex, Is.GreaterThanOrEqualTo(0));
            var activeScene = SceneManager.GetActiveScene();
            var originalScenes = ReadSceneLayout();
            var scenePath = CopySceneFixture("preflight");
            var schema = _settings.DefaultGroup.GetSchema<BundledAssetGroupSchema>();
            Scene scene = default;
            try
            {
                // Opening a named asset additively also works when an untitled scene is already open.
                scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
                Assert.That(scene.IsValid() && scene.isLoaded, Is.True);
                var files = new[] { AssetDatabase.GetAssetPath(_settings), AssetDatabase.GetAssetPath(schema), scenePath }
                    .SelectMany(path => new[] { path, path + ".meta" }).ToDictionary(path => path, File.ReadAllBytes);
                _settings.ActivePlayerDataBuilderIndex = simulationIndex;
                EditorUtility.SetDirty(_settings);
                EditorUtility.SetDirty(schema);
                Assert.That(EditorSceneManager.MarkSceneDirty(scene), Is.True);

                var preflight = ResourceEditorOperations.InspectBuild(_settings);
                var checks = preflight.Checks.ToDictionary(check => check.Kind);
                Assert.That(preflight.CanBuild, Is.False);
                Assert.That(preflight.BuilderName, Is.EqualTo(_settings.DataBuilders[simulationIndex].name));
                Assert.That(checks[ResourceEditorOperations.BuildCheckKind.SettingsSaved].Target, Is.SameAs(_settings));
                Assert.That(checks[ResourceEditorOperations.BuildCheckKind.GroupsAndSchemasSaved].Target, Is.SameAs(schema));
                var sceneCheck = checks[ResourceEditorOperations.BuildCheckKind.ScenesSaved];
                Assert.That(sceneCheck.Target, Is.TypeOf<SceneAsset>());
                Assert.That(sceneCheck.Detail, Does.Contain(scene.name));
                Assert.That(checks[ResourceEditorOperations.BuildCheckKind.Builder].State, Is.EqualTo(ResourceEditorOperations.BuildCheckState.Blocked));
                Assert.Throws<InvalidOperationException>(() => ResourceEditorOperations.ValidateBuild(_settings));

                Assert.That(EditorUtility.IsDirty(_settings) && EditorUtility.IsDirty(schema) && scene.isDirty, Is.True);
                Assert.That(_settings.ActivePlayerDataBuilderIndex, Is.EqualTo(simulationIndex));
                foreach (var file in files)
                {
                    CollectionAssert.AreEqual(file.Value, File.ReadAllBytes(file.Key), file.Key);
                }
            }
            finally
            {
                _settings.ActivePlayerDataBuilderIndex = packedIndex;
                if (scene.IsValid() && scene.isLoaded)
                {
                    EditorSceneManager.CloseScene(scene, removeScene: true);
                }
                if (activeScene.IsValid() && activeScene.isLoaded && SceneManager.GetActiveScene() != activeScene)
                {
                    SceneManager.SetActiveScene(activeScene);
                }
            }

            CollectionAssert.AreEqual(originalScenes, ReadSceneLayout());
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(activeScene));

            static (string Path, bool IsLoaded, bool IsDirty)[] ReadSceneLayout() =>
                Enumerable.Range(0, SceneManager.sceneCount)
                    .Select(SceneManager.GetSceneAt)
                    .Select(item => (item.path, item.isLoaded, item.isDirty))
                    .ToArray();
        }

        [Test]
        public void BuildPreflightDoesNotInitializeMissingProfileOrMigrateLegacyRegistration()
        {
            SaveSettings();
            var settingsPath = AssetDatabase.GetAssetPath(_settings);
            var bytes = File.ReadAllBytes(settingsPath);
            // Importing Settings can invoke the SDK's validation and fill the missing Profile before preflight runs.
            var activeProfile = typeof(AddressableAssetSettings).GetField("m_ActiveProfileId", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(activeProfile, Is.Not.Null);
            activeProfile.SetValue(_settings, string.Empty);
            Assert.That(ResourceGroupPolicyEdits.ReadActiveProfileId(_settings), Is.Empty);
            var contents = EditorJsonUtility.ToJson(_settings);

            var pending = ResourceEditorOperations.InspectBuild(_settings, validateConfiguration: false);
            Assert.That(pending.ProfileId, Is.Empty);
            Assert.That(FindState(pending, ResourceEditorOperations.BuildCheckKind.Configuration),
                Is.EqualTo(ResourceEditorOperations.BuildCheckState.Pending));
            var checkedConfiguration = ResourceEditorOperations.InspectBuild(_settings);
            Assert.That(checkedConfiguration.ProfileId, Is.Empty);
            Assert.That(FindState(checkedConfiguration, ResourceEditorOperations.BuildCheckKind.Profile),
                Is.EqualTo(ResourceEditorOperations.BuildCheckState.Blocked));
            Assert.Throws<InvalidOperationException>(() => ResourceEditorOperations.ValidateBuild(_settings));
            Assert.That(ResourceGroupPolicyEdits.ReadActiveProfileId(_settings), Is.Empty);
            Assert.That(EditorJsonUtility.ToJson(_settings), Is.EqualTo(contents));
            Assert.That(EditorUtility.IsDirty(_settings), Is.False);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(settingsPath));

            EditorBuildSettings.RemoveConfigObject(DefaultRegistration);
            EditorBuildSettings.AddConfigObject(LegacyRegistration, _settings, true);
            _defaultCache.SetValue(null, null);
            try
            {
                Assert.That(FindState(ResourceEditorOperations.InspectBuild(_settings), ResourceEditorOperations.BuildCheckKind.ProjectSettings),
                    Is.EqualTo(ResourceEditorOperations.BuildCheckState.Blocked));
                Assert.Throws<InvalidOperationException>(() => ResourceEditorOperations.ValidateBuild(_settings));
                Assert.That(EditorBuildSettings.TryGetConfigObject(DefaultRegistration, out UnityEngine.Object _), Is.False);
                Assert.That(EditorBuildSettings.TryGetConfigObject(LegacyRegistration, out AddressableAssetSettings legacy), Is.True);
                Assert.That(legacy, Is.SameAs(_settings));
            }
            finally
            {
                EditorBuildSettings.RemoveConfigObject(LegacyRegistration);
            }

            static ResourceEditorOperations.BuildCheckState FindState(ResourceEditorOperations.BuildPreflight result,
                ResourceEditorOperations.BuildCheckKind kind) => result.Checks.Single(check => check.Kind == kind).State;
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MissingDefaultGroupBlocksPackedBuildWithoutRepairingSettings(bool hasConfigurationError)
        {
            var fallback = _settings.DefaultGroup;
            _settings.DisableCatalogUpdateOnStartup = !hasConfigurationError;
            using var serialized = new SerializedObject(_settings);
            serialized.FindProperty("m_DefaultGroup").stringValue = "";
            serialized.ApplyModifiedPropertiesWithoutUndo();
            SaveSettings();
            var paths = Directory.GetFiles(_root, "*", SearchOption.AllDirectories);
            var bytes = File.ReadAllBytes(AssetDatabase.GetAssetPath(_settings));

            var preflight = ResourceEditorOperations.InspectBuild(_settings);
            var defaultCheck = preflight.Checks.Single(check => check.Kind == ResourceEditorOperations.BuildCheckKind.DefaultGroup);
            var configurationCheck = preflight.Checks.Single(check => check.Kind == ResourceEditorOperations.BuildCheckKind.Configuration);
            Assert.That(defaultCheck.State, Is.EqualTo(ResourceEditorOperations.BuildCheckState.Blocked));
            Assert.That(defaultCheck.Target, Is.SameAs(fallback));
            Assert.That(configurationCheck.Target, Is.Null);
            Assert.That(configurationCheck.State, Is.EqualTo(hasConfigurationError
                ? ResourceEditorOperations.BuildCheckState.Blocked
                : ResourceEditorOperations.BuildCheckState.Ready));
            if (hasConfigurationError)
            {
                Assert.That(configurationCheck.Detail, Does.Contain("1 项错误"));
            }
            var shallow = ResourceEditorOperations.InspectBuild(_settings, validateConfiguration: false);
            Assert.That(shallow.Checks.Single(check => check.Kind == ResourceEditorOperations.BuildCheckKind.DefaultGroup).State,
                Is.EqualTo(ResourceEditorOperations.BuildCheckState.Blocked));
            var error = Assert.Throws<InvalidOperationException>(() => ResourceEditorOperations.ValidateBuild(_settings));
            Assert.That(error.Message, Does.Contain("确认并保存默认 Addressables 分组"));
            if (hasConfigurationError)
            {
                Assert.That(error.Message, Does.Contain(configurationCheck.BuildError));
            }
            serialized.Update();
            Assert.That(serialized.FindProperty("m_DefaultGroup").stringValue, Is.Empty);
            Assert.That(EditorUtility.IsDirty(_settings), Is.False);
            CollectionAssert.AreEquivalent(paths, Directory.GetFiles(_root, "*", SearchOption.AllDirectories));
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(AssetDatabase.GetAssetPath(_settings)));
        }

        [Test]
        public void ProfileFormatCheckAndBuildPreflightReadTheSameVersionWithoutMigration()
        {
            var defaultGroup = _settings.DefaultGroup;
            using var missingField = new SerializedObject(defaultGroup);
            Assert.That(ResourceGroupPolicyEdits.HasCurrentProfileFormat(missingField), Is.False);

            var profile = _settings.profileSettings;
            var versionField = typeof(AddressableAssetProfileSettings).GetField("m_ProfileVersion",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(versionField, Is.Not.Null);
            var originalVersion = (int)versionField.GetValue(profile);
            Assert.That(ResourceGroupPolicyEdits.HasCurrentProfileFormat(_settings), Is.True);
            try
            {
                versionField.SetValue(profile, 0);
                var dirtyBefore = EditorUtility.IsDirty(_settings);
                Assert.That(ResourceGroupPolicyEdits.HasCurrentProfileFormat(_settings), Is.False);
                var preflight = ResourceEditorOperations.InspectBuild(_settings);
                var profileCheck = preflight.Checks.Single(check => check.Kind == ResourceEditorOperations.BuildCheckKind.Profile);
                Assert.That(profileCheck.State, Is.EqualTo(ResourceEditorOperations.BuildCheckState.Blocked));
                Assert.That(profileCheck.Detail, Does.Contain("Profile 格式"));
                Assert.That(versionField.GetValue(profile), Is.Zero);
                Assert.That(EditorUtility.IsDirty(_settings), Is.EqualTo(dirtyBefore));
            }
            finally
            {
                versionField.SetValue(profile, originalVersion);
            }
        }

        [Test]
        public void ArchivePreflightRejectsActiveStateAndBuildRootWithoutCreatingFoldersOrDecodingInput()
        {
            var scratch = Path.GetFullPath("Temp/OrdinaryArchive-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            try
            {
                var liveFolder = Path.Combine(scratch, "missing");
                _settings.ContentStateBuildPath = liveFolder;
                var liveState = Path.Combine(liveFolder, "addressables_content_state.bin");
                Assert.Throws<ArgumentException>(() => ResourceEditorOperations.ValidateArchiveSelection(_settings, liveState, isUpdate: true));
                Assert.That(Directory.Exists(liveFolder), Is.False);

                _settings.ContentStateBuildPath = "";
                const string StateVariable = "OrdinaryTest.ContentStatePath";
                _settings.profileSettings.CreateValue(StateVariable, liveFolder);
                using var serialized = new SerializedObject(_settings);
                serialized.FindProperty("m_ContentStateBuildPathProfileVariableName").stringValue = StateVariable;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                Assert.Throws<ArgumentException>(() => ResourceEditorOperations.ValidateArchiveSelection(_settings, liveState, isUpdate: true));
                Assert.That(Directory.Exists(liveFolder), Is.False);

                var activePath = Path.Combine(Addressables.BuildPath, "frozen-input.bin");
                Assert.Throws<ArgumentException>(() => ResourceEditorOperations.ValidateArchiveSelection(_settings, activePath, isUpdate: true));
                var existing = Path.Combine(scratch, "frozen.bin");
                var bytes = new byte[] { 4, 5, 6 };
                File.WriteAllBytes(existing, bytes);
                Assert.That(ResourceEditorOperations.ValidateArchiveSelection(_settings, existing, isUpdate: true), Is.EqualTo(existing));
                Assert.Throws<IOException>(() => ResourceEditorOperations.ValidateArchiveSelection(_settings, existing, isUpdate: false));
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(existing));
                Assert.That(Directory.GetFileSystemEntries(scratch), Is.EqualTo(new[] { existing }));
            }
            finally
            {
                Directory.Delete(scratch, true);
            }
        }

        [Test]
        [Category(PackedContract)]
        public void FullBuildDoesNotPublishArchiveWhenRemoteCatalogChangesBeforeSdkReturn()
        {
            var scratch = Path.GetFullPath("Temp/RemoteCatalogChanged-" + Guid.NewGuid().ToString("N"));
            var archiveFolder = Directory.CreateDirectory(Path.Combine(scratch, "archive")).FullName;
            string archive = Path.Combine(archiveFolder, "content-state.bin");
            bool changed = false;
            try
            {
                ConfigureSignedCatalog(scratch);
                Add("remote-catalog-change", "ordinary/catalog-change");
                SaveSettings();
                Assert.That(_settings.BuildRemoteCatalog, Is.True);
                BuildScript.buildCompleted += ChangeCatalog;

                var error = Assert.Throws<InvalidOperationException>(() => ResourceEditorOperations.BuildContent(_settings, archive));
                Assert.That(changed, Is.True, "必须先成功完成官方构建，再由回调更改已确认的开关。");
                Assert.That(error.Message, Does.Contain("Catalog"));
                Assert.That(Directory.GetFileSystemEntries(archiveFolder), Is.Empty);
            }
            finally
            {
                BuildScript.buildCompleted -= ChangeCatalog;
                Directory.Delete(scratch, true);
            }

            void ChangeCatalog(AddressableAssetBuildResult result)
            {
                if (result is AddressablesPlayerBuildResult && string.IsNullOrEmpty(result.Error))
                {
                    _settings.BuildRemoteCatalog = false;
                    changed = true;
                }
            }
        }

        [Test]
        [Category(PackedContract)]
        public void OrdinaryFullAndContentUpdateBuildUseTheOfficialOutputsAndKeepTheSelectedArchive()
        {
            var previousLayout = ProjectConfigData.GenerateBuildLayout;
            string[] beforeFull = null;
            string[] beforeUpdate = null;
            ResourceBuildAnalysis linked = null;
            ResourceBuildAnalysis updateLayout = null;
            var scratch = Path.GetFullPath("Temp/OrdinaryContent-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            try
            {
                var nextCatalog = Directory.CreateDirectory(Path.Combine(scratch, "remote-update")).FullName;
                var archiveFolder = Directory.CreateDirectory(Path.Combine(scratch, "archive")).FullName;
                var archive = Path.Combine(archiveFolder, "shipped-content.bin");
                ConfigureSignedCatalog(scratch);
                var group = Group("Ordinary Update");
                var bundled = group.GetSchema<BundledAssetGroupSchema>();
                Assert.That(bundled.BuildPath.SetVariableByName(_settings, "BaselineTest.RemoteBuild"), Is.True);
                Assert.That(bundled.LoadPath.SetVariableByName(_settings, "BaselineTest.RemoteLoad"), Is.True);
                group.GetSchema<ContentUpdateGroupSchema>().StaticContent = false;
                var entry = Add("ordinary-update", "ordinary/update", group);
                SaveSettings();

                ProjectConfigData.GenerateBuildLayout = false;
                var disabled = ResourceBuildLayoutReader.CaptureReports();
                ProjectConfigData.GenerateBuildLayout = true;
                beforeFull = ResourceBuildLayoutReader.CaptureReports();
                var full = ResourceEditorOperations.BuildContent(_settings, archive);
                Assert.That(ResourceBuildLayoutReader.Associate(_settings, full, disabled, out _), Is.Null);
                linked = ResourceBuildLayoutReader.Associate(_settings, full, beforeFull, out var reason);
                Assert.That(linked, Is.Not.Null, reason);
                Assert.That(linked.IsLinked, Is.True);
                Assert.That(linked.Layout.BuildType, Is.EqualTo(BuildType.NewBuild));
                Assert.That(linked.IsContentUpdate, Is.False);
                full.IsContentUpdate = true;
                Assert.That(ResourceBuildLayoutReader.Associate(_settings, full, beforeFull, out _), Is.Null);
                full.IsContentUpdate = false;
                Assert.That(ProjectConfigData.BuildReportFilePaths.Count, Is.EqualTo(beforeFull.Length + 1));
                var fullPath = ProjectConfigData.BuildReportFilePaths[beforeFull.Length];
                Assert.That(linked.ReportPath, Is.EqualTo(Path.GetFullPath(fullPath)));
                Assert.That(ResourceBuildLayoutReader.IsUnchanged(linked.ReportPath, linked.Digest), Is.True);
                var afterFull = ResourceBuildLayoutReader.CaptureReports();
                Assert.That(ResourceBuildLayoutReader.Associate(_settings, full, afterFull, out _), Is.Null);
                // 同一秒重写同一路径会在历史记录追加重复项，不能猜测覆盖前后哪份报告属于这次构建。
                var duplicateIndex = ProjectConfigData.BuildReportFilePaths.Count;
                var duplicatePath = fullPath;
                ProjectConfigData.AddBuildReportFilePath(duplicatePath);
                try
                {
                    Assert.That(ResourceBuildLayoutReader.Associate(_settings, full, beforeFull, out _), Is.Null);
                    Assert.That(ResourceBuildLayoutReader.Associate(_settings, full, afterFull, out _), Is.Null);
                }
                finally
                {
                    var current = ProjectConfigData.BuildReportFilePaths;
                    if (current.Count > duplicateIndex && current[duplicateIndex] == duplicatePath)
                    {
                        ProjectConfigData.RemoveBuildReportFilePathAtIndex(duplicateIndex);
                    }
                }
                VerifyReadOnlyLayout(linked, scratch);
                Assert.That(ProjectConfigData.BuildReportFilePaths, Is.EqualTo(afterFull));
                Assert.That(ProjectConfigData.GenerateBuildLayout, Is.True);

                var actualTarget = full.Target;
                full.Target = BuildTarget.NoTarget;
                Assert.That(ResourceBuildLayoutReader.Associate(_settings, full, beforeFull, out _), Is.Null);
                full.Target = actualTarget;
                var profile = full.ProfileId;
                full.ProfileId = "different";
                Assert.That(ResourceBuildLayoutReader.Associate(_settings, full, beforeFull, out _), Is.Null);
                full.ProfileId = profile;
                var result = full.Result.AssetBundleBuildResults.First();
                var crc = result.Crc;
                result.Crc ^= 1;
                Assert.That(ResourceBuildLayoutReader.Associate(_settings, full, beforeFull, out _), Is.Null);
                result.Crc = crc;
                AssertDeliveryIdentity(full);
                Assert.That(full.IsContentUpdate, Is.False);
                Assert.That(full.Result.IsUpdateContentBuild, Is.False);
                var frozenBytes = File.ReadAllBytes(archive);
                Assert.That(frozenBytes, Is.Not.Empty);
                CollectionAssert.AreEqual(File.ReadAllBytes(full.Result.ContentStateFilePath), frozenBytes);

                File.WriteAllText(entry.AssetPath, "Changed ordinary content");
                AssetDatabase.ImportAsset(entry.AssetPath, ImportAssetOptions.ForceSynchronousImport);
                _settings.profileSettings.SetValue(_settings.activeProfileId, "BaselineTest.RemoteBuild", nextCatalog.Replace('\\', '/'));
                SaveSettings();
                // 两版 SDK 均按秒命名，不能覆盖同一秒内的全量报告。
                Thread.Sleep(1050 - DateTime.Now.Millisecond);
                beforeUpdate = ResourceBuildLayoutReader.CaptureReports();
                var update = ResourceEditorOperations.BuildContentUpdate(_settings, archive);
                updateLayout = ResourceBuildLayoutReader.Associate(_settings, update, beforeUpdate, out reason);
                Assert.That(updateLayout, Is.Not.Null, reason);
                Assert.That(updateLayout.IsLinked, Is.True);
                Assert.That(updateLayout.IsContentUpdate, Is.True);
                Assert.That(updateLayout.Layout.BuildResultHash, Is.Not.EqualTo(linked.Layout.BuildResultHash));
                Assert.That(updateLayout.Layout.BuildType, Is.EqualTo(ResourceBuildLayoutReader.Read(
                    updateLayout.ReportPath).Layout.BuildType), "The original SDK flag must be preserved.");
                update.Result.IsUpdateContentBuild = false;
                Assert.That(ResourceBuildLayoutReader.Associate(_settings, update, beforeUpdate, out _), Is.Null);
                update.Result.IsUpdateContentBuild = true;
                Assert.That(ProjectConfigData.BuildReportFilePaths.Count, Is.EqualTo(beforeUpdate.Length + 1));
                Assert.That(updateLayout.ReportPath,
                    Is.EqualTo(Path.GetFullPath(ProjectConfigData.BuildReportFilePaths[beforeUpdate.Length])));
                Assert.That(ResourceBuildLayoutReader.IsUnchanged(linked.ReportPath, linked.Digest), Is.True);
                Assert.That(ResourceBuildLayoutReader.Associate(_settings, full, beforeUpdate, out _), Is.Null);
                AssertDeliveryIdentity(update);
                Assert.That(update.IsContentUpdate, Is.True);
                Assert.That(update.Result.IsUpdateContentBuild, Is.True);
                Assert.That(Directory.EnumerateFiles(nextCatalog, "*.hash"), Is.Not.Empty);
                Assert.That(Directory.GetFiles(archiveFolder), Is.EqualTo(new[] { archive }));
                CollectionAssert.AreEqual(frozenBytes, File.ReadAllBytes(archive));

                void AssertDeliveryIdentity(ResourceEditorBuildReport report)
                {
                    Assert.That(report.SettingsGuid, Is.EqualTo(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(_settings))));
                    Assert.That(report.Target, Is.EqualTo(EditorUserBuildSettings.activeBuildTarget));
                    Assert.That(report.ProfileId, Is.EqualTo(_settings.activeProfileId));
                    Assert.That(report.ProfileName, Is.EqualTo(_settings.profileSettings.GetProfileName(_settings.activeProfileId)));
                    Assert.That(report.ContentStatePath, Is.EqualTo(archive));
                    Assert.That(File.Exists(report.Result.OutputPath), Is.True);
                }
            }
            finally
            {
                try
                {
                    RemoveLinkedReport(beforeUpdate, updateLayout);
                    RemoveLinkedReport(beforeFull, linked);
                }
                finally
                {
                    ProjectConfigData.GenerateBuildLayout = previousLayout;
                    Directory.Delete(scratch, true);
                }
            }
        }

        [Test]
        public void FailedBuildDoesNotRemoveUnlinkedReportsFromHistory()
        {
            var before = ProjectConfigData.BuildReportFilePaths.ToArray();
            var other = Path.GetFullPath($"Temp/OtherReport-{Guid.NewGuid():N}.json");
            ProjectConfigData.AddBuildReportFilePath(other);
            try
            {
                RemoveLinkedReport(before, null);
                Assert.That(ProjectConfigData.BuildReportFilePaths, Is.EqualTo(before.Append(other)));
            }
            finally
            {
                if (ProjectConfigData.BuildReportFilePaths.SequenceEqual(before.Append(other)))
                {
                    ProjectConfigData.RemoveBuildReportFilePathAtIndex(before.Length);
                }
            }
        }

        private static void RemoveLinkedReport(string[] prior, ResourceBuildAnalysis analysis)
        {
            if (prior == null || analysis?.IsLinked != true)
            {
                return;
            }
            var paths = ProjectConfigData.BuildReportFilePaths;
            if (paths.Count == prior.Length + 1 && paths.Take(prior.Length).SequenceEqual(prior) &&
                Path.GetFullPath(paths[prior.Length]) == analysis.ReportPath &&
                ResourceBuildLayoutReader.IsUnchanged(analysis.ReportPath, analysis.Digest))
            {
                ProjectConfigData.RemoveBuildReportFilePathAtIndex(prior.Length);
            }
        }

        private static void VerifyReadOnlyLayout(ResourceBuildAnalysis linked, string scratch)
        {
            string copy = Path.Combine(scratch, "manual.json");
            File.Copy(linked.ReportPath, copy);
            var attributes = File.GetAttributes(copy);
            try
            {
                File.SetAttributes(copy, attributes | FileAttributes.ReadOnly);
                var manual = ResourceBuildLayoutReader.Read(copy);
                Assert.That(manual.IsLinked, Is.False);
                Assert.That(manual.Digest, Is.EqualTo(linked.Digest));
                Assert.That(manual.Layout.BuildResultHash, Is.EqualTo(linked.Layout.BuildResultHash));
                using var exclusive = File.Open(copy, FileMode.Open, FileAccess.Read, FileShare.None);
                Assert.That(exclusive.Length, Is.Positive);
            }
            finally
            {
                File.SetAttributes(copy, attributes);
            }
            // 历史文件允许查看，不套用当前版本或获得当前项目的写入资格。
            const string PastVersion = "2019.4.0f1";
            File.WriteAllText(copy, File.ReadAllText(copy).Replace(Application.unityVersion, PastVersion));
            var history = ResourceBuildLayoutReader.Read(copy);
            Assert.That(history.Layout.UnityVersion, Is.EqualTo(PastVersion));
            Assert.That(history.IsLinked, Is.False);
            File.WriteAllText(copy, "{}");
            Assert.That(ResourceBuildLayoutReader.IsUnchanged(copy, linked.Digest), Is.False);
            Assert.Throws<InvalidDataException>(() => ResourceBuildLayoutReader.Read(copy));
            File.Delete(copy);
            Assert.That(ResourceBuildLayoutReader.IsUnchanged(copy, linked.Digest), Is.False);
            Assert.Throws<InvalidDataException>(() => ResourceBuildLayoutReader.Read(copy));
        }

        [Test]
        public void ContentUpdateRejectsAnArchiveReplacedAfterConfirmationBeforeDecodingIt()
        {
            var scratch = Directory.CreateDirectory(Path.GetFullPath("Temp/ArchiveReplaced-" + Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                var archive = Path.Combine(scratch, "previous-content.bin");
                File.WriteAllBytes(archive, new byte[] { 1, 3, 5 });
                string confirmedHash;
                using (var selected = File.OpenRead(archive))
                {
                    confirmedHash = ResourceContentFileIO.Hash(selected);
                }
                var replacement = new byte[] { 2, 4, 6 };
                File.WriteAllBytes(archive, replacement);

                var error = Assert.Throws<IOException>(() => ResourceEditorOperations.BuildContentUpdate(_settings, archive, confirmedHash, default));
                Assert.That(error.Message, Does.Contain("确认后归档内容已变化"));
                CollectionAssert.AreEqual(replacement, File.ReadAllBytes(archive));
                Assert.That(Directory.GetFileSystemEntries(scratch), Is.EqualTo(new[] { archive }));
            }
            finally
            {
                Directory.Delete(scratch, true);
            }
        }

#if UNITY_6000_3_OR_NEWER
        [Test]
        public void LegacyArchiveIsRejectedBeforeUnityCanConvertIt()
        {
            var scratch = Directory.CreateDirectory(Path.GetFullPath("Temp/ArchiveFormat-" + Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                var archive = Path.Combine(scratch, "previous-content.bin");
                var bytes = new byte[] { 0, 1, 2, 3, 4 };
                File.WriteAllBytes(archive, bytes);
                var error = Assert.Throws<InvalidDataException>(() => ResourceEditorOperations.BuildContentUpdate(_settings, archive));
                Assert.That(error.Message, Does.Contain("内容状态格式与当前 Addressables 版本不兼容"));
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(archive));
                Assert.That(Directory.GetFileSystemEntries(scratch), Is.EqualTo(new[] { archive }));
            }
            finally
            {
                Directory.Delete(scratch, true);
            }
        }
#endif


        [Test]
        [Category(PackedContract)]
        public void SignedContentRequiresAWindows64BitTarget()
        {
            Assert.DoesNotThrow(() => ResourceContentUpdateAuthoring.RequireSignedBuildTarget(BuildTarget.StandaloneWindows64));
            Assert.Throws<PlatformNotSupportedException>(() => ResourceContentUpdateAuthoring.RequireSignedBuildTarget(BuildTarget.Android));
            Assert.Throws<PlatformNotSupportedException>(() => ResourceContentUpdateAuthoring.RequireSignedBuildTarget(BuildTarget.StandaloneLinux64));
        }

        [Test]
        [Category(PackedContract)]
        public void LinkedOfficialOutputCanBeArchivedButCannotBeSealed()
        {
            var scratch = Path.GetFullPath("Temp/LinkedBaseline-" + Guid.NewGuid().ToString("N"));
            var linkedOutput = Path.Combine(scratch, "linked-output");
            string originalSettings = null;
            try
            {
                var archive = Directory.CreateDirectory(Path.Combine(scratch, "archive")).FullName;
                ConfigureSignedCatalog(scratch);
                Add("baseline", "signed/text");
                SaveSettings();

                BuildScript.buildCompleted += ObserveBuild;
                var report = ResourceEditorOperations.BuildContent(_settings, Path.Combine(archive, "addressables_content_state.bin"));
                Assert.That(Path.GetDirectoryName(report.Result.OutputPath), Is.EqualTo(linkedOutput));
                Assert.That(ContentUpdateScript.LoadContentState(report.ContentStatePath), Is.Not.Null);
                var settingsBytes = File.ReadAllBytes(originalSettings);

                var rejection = Assert.Throws<InvalidDataException>(() => ResourceContentUpdateAuthoring.PrepareBaseline(_settings, report));
                Assert.That(rejection.InnerException?.Message, Does.Contain("junction").And.Contain(linkedOutput));
                Assert.That(Directory.GetFiles(archive), Is.EqualTo(new[] { report.ContentStatePath }));
                CollectionAssert.AreEqual(settingsBytes, File.ReadAllBytes(originalSettings));
            }
            finally
            {
                BuildScript.buildCompleted -= ObserveBuild;
                if (Directory.Exists(linkedOutput))
                {
                    Directory.Delete(linkedOutput);
                }
                if (Directory.Exists(scratch))
                {
                    Directory.Delete(scratch, true);
                }
            }

            void ObserveBuild(AddressableAssetBuildResult result)
            {
                if (!string.IsNullOrEmpty(result.Error))
                {
                    return;
                }
                originalSettings = Path.GetFullPath(result.OutputPath);
                CreateOutputJunction(linkedOutput, Path.GetDirectoryName(originalSettings));
                result.OutputPath = Path.Combine(linkedOutput, Path.GetFileName(originalSettings));
            }
        }

        [Test]
        [Category(PackedContract)]
        public void PrepareBaselineRejectsNonBinStateBeforeReadingBuildOutputs()
        {
            _settings.BuildRemoteCatalog = true;
            var scratch = Path.GetFullPath("Temp/BaselineSuffix-" + Guid.NewGuid().ToString("N"));
            var error = Assert.Throws<ArgumentException>(() => ResourceContentUpdateAuthoring.PrepareBaseline(
                _settings, Path.Combine(scratch, "settings.json"), Path.Combine(scratch, "catalog.bin"),
                Path.Combine(scratch, "player.bin.bak")));
            Assert.That(error.ParamName, Is.EqualTo("contentStateArchivePath"));
            Assert.That(Directory.Exists(scratch), Is.False);
        }

        [Test]
        [Category(PackedContract)]
        public void PrepareBaselineRejectsAnOlderBuildReportAfterTheCatalogChanges()
        {
            var scratch = Path.GetFullPath("Temp/SignedBaseline-" + Guid.NewGuid().ToString("N"));
            string CreateFolder(string name) => Directory.CreateDirectory(Path.Combine(scratch, name)).FullName;
            try
            {
                var firstArchive = CreateFolder("first-archive");
                var secondArchive = CreateFolder("second-archive");
                ConfigureSignedCatalog(scratch);
                var entry = Add("baseline", "signed/text");
                SaveSettings();
                var first = ResourceEditorOperations.BuildContent(_settings, Path.Combine(firstArchive, "addressables_content_state.bin"));
                var firstState = File.ReadAllBytes(first.ContentStatePath);
                var runtime = JsonUtility.FromJson<ResourceManagerRuntimeData>(File.ReadAllText(first.Result.OutputPath));
                var catalog = runtime.CatalogLocations.Single(location => location.Keys.Contains(ResourceManagerRuntimeData.kCatalogAddress));
                var catalogPath = Path.Combine(Path.GetDirectoryName(first.Result.OutputPath), Path.GetFileName(catalog.InternalId));
                var firstCatalog = File.ReadAllBytes(catalogPath);

                File.WriteAllText(entry.AssetPath, "updated baseline");
                AssetDatabase.ImportAsset(entry.AssetPath, ImportAssetOptions.ForceSynchronousImport);
                var statePath = Path.Combine(secondArchive, "addressables_content_state.BIN");
                var second = ResourceEditorOperations.BuildContent(_settings, statePath);
                var secondSettings = File.ReadAllBytes(second.Result.OutputPath);
                Assert.That(second.Result.OutputPath, Is.EqualTo(first.Result.OutputPath));
                CollectionAssert.AreNotEqual(firstCatalog, File.ReadAllBytes(catalogPath));

                Assert.Throws<InvalidDataException>(() => ResourceContentUpdateAuthoring.PrepareBaseline(_settings, first));
                Assert.That(Directory.GetFiles(firstArchive), Is.EqualTo(new[] { first.ContentStatePath }));
                CollectionAssert.AreEqual(firstState, File.ReadAllBytes(first.ContentStatePath));
                CollectionAssert.AreEqual(secondSettings, File.ReadAllBytes(second.Result.OutputPath));

                var baseline = ResourceContentUpdateAuthoring.PrepareBaseline(_settings, second);
                var reopened = ResourceContentUpdateAuthoring.ReadBaseline(baseline.ReceiptPath);
                Assert.That(reopened.ContentStatePath, Is.EqualTo(statePath));
                Assert.That(reopened.ContentStateSha256, Is.EqualTo(baseline.ContentStateSha256));
                CollectionAssert.AreEqual(File.ReadAllBytes(catalogPath), File.ReadAllBytes(baseline.CatalogPath));
            }
            finally
            {
                if (Directory.Exists(scratch))
                {
                    Directory.Delete(scratch, true);
                }
            }
        }

        private void ConfigureSignedCatalog(string scratch)
        {
            string CreateFolder(string name) => Directory.CreateDirectory(Path.Combine(scratch, name)).FullName.Replace('\\', '/');
            _settings.BuildRemoteCatalog = true;
            _settings.BuildAddressablesWithPlayerBuild = AddressableAssetSettings.PlayerBuildOption.DoNotBuildWithPlayer;
            _settings.OverridePlayerVersion = "signed-baseline";
            _settings.ContentStateBuildPath = CreateFolder("official-state");
            const string BuildVariable = "BaselineTest.RemoteBuild";
            const string LoadVariable = "BaselineTest.RemoteLoad";
            _settings.profileSettings.CreateValue(BuildVariable, CreateFolder("remote"));
            _settings.profileSettings.CreateValue(LoadVariable, "https://example.invalid/content");
            _settings.RemoteCatalogBuildPath.SetVariableByName(_settings, BuildVariable);
            _settings.RemoteCatalogLoadPath.SetVariableByName(_settings, LoadVariable);
        }

        private static void CreateOutputJunction(string link, string target)
        {
            var start = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/d /c mklink /J \"" + link + "\" \"" + target + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var process = System.Diagnostics.Process.Start(start);
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.That(process.ExitCode, Is.EqualTo(0), output);
            Assert.That((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0, Is.True);
        }

#if UNITY_6000_3_OR_NEWER
        [Test]
        [Category(PackedContract)]
        public void OrdinaryUpdateUsesOfficialBytesForSameNameStrippedLocalBundles()
        {
            var scratch = Path.GetFullPath("Temp/OrdinaryUpdate-" + Guid.NewGuid().ToString("N"));
            string CreateFolder(string name) => Directory.CreateDirectory(Path.Combine(scratch, name)).FullName;
            try
            {
                var remoteA = CreateFolder("remote-a");
                var remoteB = CreateFolder("remote-b");
                var state = CreateFolder("official-state");
                var archive = CreateFolder("archive");
                var install = CreateFolder("install");
                var stage = CreateFolder("stage");
                var downloadRoot = new Uri("https://cdn.example.invalid/content/");
                _settings.BuildRemoteCatalog = true;
                _settings.BuildAddressablesWithPlayerBuild = AddressableAssetSettings.PlayerBuildOption.DoNotBuildWithPlayer;
                _settings.OverridePlayerVersion = "ordinary-catalog-test";
                _settings.ContentStateBuildPath = state.Replace('\\', '/');
                const string BuildVariable = "ContentTest.RemoteBuild";
                const string LoadVariable = "ContentTest.RemoteLoad";
                _settings.profileSettings.CreateValue(BuildVariable, remoteA.Replace('\\', '/'));
                _settings.profileSettings.CreateValue(LoadVariable, downloadRoot.AbsoluteUri.TrimEnd('/'));
                _settings.RemoteCatalogBuildPath.SetVariableByName(_settings, BuildVariable);
                _settings.RemoteCatalogLoadPath.SetVariableByName(_settings, LoadVariable);

                var changedGroup = StrippedGroup("Changed");
                var unchangedGroup = StrippedGroup("Unchanged");
                var changed = Add("original", "ordinary/changed", changedGroup);
                Add("same", "ordinary/unchanged", unchangedGroup);
                SaveSettings();

                var baseline = ResourceContentUpdateAuthoring.BuildBaseline(_settings, Path.Combine(archive, "addressables_content_state.bin"));
                var runtimeRoot = Addressables.RuntimePath;
                var routes = ResourceContentUpdateAuthoring.InspectCatalog(baseline.CatalogPath, runtimeRoot);
                var catalogLeaf = Path.GetFileName(baseline.CatalogPath);
                File.Copy(baseline.CatalogPath, Path.Combine(install, catalogLeaf));
                var installedPaths = new Dictionary<string, string>();
                var groups = new Dictionary<AddressableAssetGroup, string>();
                foreach (var route in routes.Keys)
                {
                    var leaf = Path.GetFileName(route);
                    var output = baseline.Build.Result.AssetBundleBuildResults.Single(result => Path.GetFileName(result.FilePath) == leaf);
                    File.Copy(output.FilePath, Path.Combine(install, leaf));
                    installedPaths.Add(route, leaf);
                    groups[output.SourceAssetGroup] = route;
                }

                var changedRoute = groups[changedGroup];
                var unchangedRoute = groups[unchangedGroup];
                var invalidRelativePaths = new Dictionary<string, string>(installedPaths)
                {
                    [changedRoute] = "Chapter One/" + installedPaths[changedRoute]
                };
                Directory.CreateDirectory(Path.Combine(install, "Chapter One"));
                File.Copy(Path.Combine(install, installedPaths[changedRoute]), Path.Combine(install, invalidRelativePaths[changedRoute]));
                var error = Assert.Throws<InvalidDataException>(() => ResourceContentUpdateAuthoring.DescribeInstalledArtifacts(
                    baseline, runtimeRoot, install, "A", catalogLeaf, invalidRelativePaths));
                StringAssert.Contains("Chapter One/", error.Message);

                var installed = ResourceContentUpdateAuthoring.DescribeInstalledArtifacts(baseline, runtimeRoot, install, "A", catalogLeaf, installedPaths);
                var payload = ResourceContentManifestWriter.Serialize("app", "stable", baseline.Target.ToString(), "test",
                    "A", 10, DateTimeOffset.UtcNow.AddDays(1), baseline.StartupSettingsSha256, baseline.CatalogRoute,
                    null, installed, routes.Keys);
                using var signer = new RSACryptoServiceProvider(3072) { PersistKeyInCsp = false };
                var trust = new ResourceContentManifestTrust("app", "stable", baseline.Target.ToString(), "test", baseline.StartupSettingsSha256,
                    new Dictionary<string, RSAParameters> { ["release"] = signer.ExportParameters(false) }, new[] { downloadRoot });
                var manifest = ResourceContentManifest.Verify(payload, ResourceContentManifestWriter.Sign(payload, "release", signer), trust);

                File.WriteAllText(changed.AssetPath, "modified");
                AssetDatabase.ImportAsset(changed.AssetPath, ImportAssetOptions.ForceSynchronousImport);
                _settings.profileSettings.SetValue(_settings.activeProfileId, BuildVariable, remoteB.Replace('\\', '/'));
                SaveSettings();
                var update = ResourceContentUpdateAuthoring.BuildContentUpdate(_settings, baseline, remoteB);
                Assert.Throws<ArgumentException>(() => ResourceContentUpdateAuthoring.StageUpdateArtifacts(
                    update, manifest, runtimeRoot, "B", stage, new Uri("https://cdn.example.invalid/Chapter%20One/")));
                Assert.That(Directory.EnumerateFileSystemEntries(stage), Is.Empty);
                var staged = ResourceContentUpdateAuthoring.StageUpdateArtifacts(update, manifest, runtimeRoot, "B", stage, downloadRoot)
                    .ToDictionary(artifact => artifact.Route);

                Assert.That(staged[unchangedRoute].OriginReleaseId, Is.EqualTo("A"));
                Assert.That(staged[unchangedRoute].Sha256, Is.EqualTo(manifest.Artifacts[unchangedRoute].Sha256));
                Assert.That(staged[changedRoute].OriginReleaseId, Is.EqualTo("B"));
                Assert.That(staged[changedRoute].Sha256, Is.Not.EqualTo(manifest.Artifacts[changedRoute].Sha256));
            }
            finally
            {
                if (Directory.Exists(scratch))
                    Directory.Delete(scratch, true);
            }

            AddressableAssetGroup StrippedGroup(string name)
            {
                var group = Group(name);
                group.GetSchema<ContentUpdateGroupSchema>().StaticContent = false;
                var schema = group.GetSchema<BundledAssetGroupSchema>();
                schema.UseDefaultSchemaSettings = false;
                schema.StripDownloadOptions = true;
                schema.UseUnityWebRequestForLocalBundles = false;
                schema.BundleNaming = BundledAssetGroupSchema.BundleNamingStyle.NoHash;
                return group;
            }
        }
#endif

        [TestCase(false)]
        [TestCase(true)]
        public void TransactionSettingsFreezeOnlyOfficialHashLocations(bool addUnexpectedLocation)
        {
            var version = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(AddressableAssetSettings).Assembly).version;
            var leaf = ResourceContentCatalog.CatalogName;
            var runtimePath = "{UnityEngine.AddressableAssets.Addressables.RuntimePath}";
            var catalogRoute = runtimePath + "/" + leaf;
            var key = ResourceManagerRuntimeData.kCatalogAddress;
            var cacheKey = key + "CacheHash";
            var remoteKey = key + "RemoteHash";
            var runtime = new ResourceManagerRuntimeData
            {
                BuildTarget = EditorUserBuildSettings.activeBuildTarget.ToString(),
                AddressablesVersion = version
            };
            runtime.CatalogLocations.Add(new ResourceLocationData(new[] { cacheKey },
                "{UnityEngine.Application.persistentDataPath}/com.unity.addressables/catalog_a.hash", typeof(TextDataProvider), typeof(string)));
            runtime.CatalogLocations.Add(new ResourceLocationData(new[] { remoteKey },
                "https://example.invalid/catalog_a.hash", typeof(TextDataProvider), typeof(string)));
            runtime.CatalogLocations.Add(new ResourceLocationData(new[] { key }, catalogRoute,
                ResourceContentCatalog.CatalogProviderType, ResourceContentCatalog.CatalogDataType, new[] { remoteKey, cacheKey })
            {
                Data = new ProviderLoadRequestOptions { IgnoreFailures = true }
            });
            if (addUnexpectedLocation)
            {
                runtime.CatalogLocations.Add(new ResourceLocationData(new[] { "OtherCatalog" },
                    runtimePath + "/other.json", ResourceContentCatalog.CatalogProviderType, ResourceContentCatalog.CatalogDataType));
            }

            var path = Path.Combine(Path.GetTempPath(), "kilo", "YLStartupSettings-" + Guid.NewGuid().ToString("N") + ".json");
            var original = JsonUtility.ToJson(runtime);
            File.WriteAllText(path, original);
            try
            {
                if (addUnexpectedLocation)
                {
                    Assert.Throws<InvalidDataException>(() => ResourceContentUpdateAuthoring.FreezeStartupSettings(path, leaf, path));
                    Assert.That(File.ReadAllText(path), Is.EqualTo(original));
                }
                else
                {
                    Assert.That(ResourceContentUpdateAuthoring.FreezeStartupSettings(path, leaf, path), Is.EqualTo(catalogRoute));
                    var frozen = JsonUtility.FromJson<ResourceManagerRuntimeData>(File.ReadAllText(path));
                    Assert.That(frozen.DisableCatalogUpdateOnStartup, Is.True);
                    Assert.That(frozen.CatalogLocations.Count, Is.EqualTo(1));
                    Assert.That(frozen.CatalogLocations[0].InternalId, Is.EqualTo(catalogRoute));
                    Assert.That(frozen.CatalogLocations[0].Dependencies, Is.Empty);
                    Assert.That(frozen.CatalogLocations[0].Data, Is.Null);
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestCase("Settings")]
        [TestCase("Group")]
        [TestCase("Schema")]
        [TestCase("Canceled")]
        public void RejectedBuildDoesNotSaveAuthoringInputsOrCreateAStateArchive(string rejection)
        {
            Add("original", "demo/text/original");
            SaveSettings();
            var files = Directory.GetFiles(_root, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes, StringComparer.Ordinal);
            string archive = Path.Combine(Path.GetTempPath(), "kilo", "YLUnwrittenState-" + Guid.NewGuid().ToString("N") + ".bin");
            UnityEngine.Object changed = rejection switch
            {
                "Settings" => _settings,
                "Group" => _settings.DefaultGroup,
                "Schema" => _settings.DefaultGroup.Schemas.First(),
                _ => null
            };
            if (changed)
            {
                Undo.RecordObject(changed, "Unsaved Addressables authoring fixture");
                changed.name += " unsaved";
                EditorUtility.SetDirty(changed);
                var failure = Assert.Throws<InvalidOperationException>(() => ResourceEditorOperations.BuildContent(_settings, archive));
                Assert.That(failure.Message, Does.Contain(rejection == "Settings" ? "请先保存 Addressables 设置" :
                    "构建前请保存分组及其 Schema"));
                Assert.That(EditorUtility.IsDirty(changed), Is.True);
                Assert.That(changed.name, Does.EndWith(" unsaved"));
                Undo.ClearUndo(changed);
            }
            else
            {
                using var cancellation = new CancellationTokenSource();
                cancellation.Cancel();
                Assert.That(Assert.Throws<OperationCanceledException>(() => ResourceEditorOperations.BuildContent(_settings, archive, cancellation.Token))
                    .CancellationToken, Is.EqualTo(cancellation.Token));
            }
            Assert.That(File.Exists(archive) || Directory.Exists(archive) || File.Exists(archive + ".meta"), Is.False);
            CollectionAssert.AreEquivalent(files.Keys, Directory.GetFiles(_root, "*", SearchOption.AllDirectories));
            foreach (var (path, bytes) in files)
            {
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path), path);
            }
        }

        [Test]
        public void EditorOnlyAssetCannotBeSilentlyOmittedFromAnExplicitOfficialBuild()
        {
            var path = _root + "/EditorOnly.asset";
            var editorAsset = ScriptableObject.CreateInstance<AddressableAssetSettingsDefaultObject>();
            AssetDatabase.CreateAsset(editorAsset, path);
            var guid = AssetDatabase.AssetPathToGUID(path);
            var group = _settings.DefaultGroup;
            var entry = _settings.CreateOrMoveEntry(guid, group);
            Assert.That(entry, Is.Not.Null, "The official settings must actually contain the selected Editor-only asset.");
            entry.SetAddress("demo/editor-only");
            Assert.That(entry.MainAssetType, Is.EqualTo(typeof(AddressableAssetSettingsDefaultObject)));
            SaveSettings();
            var bytes = File.ReadAllBytes(path);
            var meta = File.ReadAllBytes(path + ".meta");
            var archive = Path.Combine(Path.GetTempPath(), "kilo", "YLUnwrittenEditorOnlyState-" + Guid.NewGuid().ToString("N") + ".bin");
            var error = Assert.Throws<InvalidOperationException>(() => ResourceEditorOperations.BuildContent(_settings, archive));
            Assert.That(error.Message, Does.Contain("Editor-only").And.Contain(path));
            Assert.That(File.Exists(archive), Is.False);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
            CollectionAssert.AreEqual(meta, File.ReadAllBytes(path + ".meta"));
        }

        [Test]
        public void FormalBuildAndAuthoringUseOneEditorAssemblyWithoutLegacyExecutors()
        {
            const string PackageRoot = "Packages/com.kano.ylframework/Editor/Systems/Resource/";
            foreach (var file in new[] { "ResourceEditorOperations.cs", "ResourceAddressablesAuthoring.cs", "Build/ResourcePathValidation.cs",
                "Build/ResourceAtlasGenerator.cs", "CodeGeneration/ResourceCodeGenerator.cs", "CodeGeneration/ResourceReferenceOutput.cs",
                "Workbench/ResourceWorkbenchAssetsMenu.cs", "Workbench/ResourceWorkbenchWindow.cs",
                "Workbench/ResourceWorkbenchWindow.Diagnostics.cs", "Workbench/ResourceWorkbenchDiagnosticsView.cs",
                "Workbench/ResourceWorkbenchSnapshotView.cs", "Workbench/IResourceWorkbenchExtension.cs",
                "Workbench/IResourceWorkbenchReport.cs", "Workbench/ResourceWorkbenchDeliveryContext.cs",
                "Workbench/ResourceWorkbenchExtensionHost.cs" })
            {
                var asset = PackageRoot + file;
                Assert.That(File.Exists(PackageTestPaths.Physical(asset)) && File.Exists(PackageTestPaths.Physical(asset + ".meta")), Is.True, file);
                Assert.That(Path.GetFileNameWithoutExtension(CompilationPipeline.GetAssemblyNameFromScriptPath(asset)), Is.EqualTo("YLFramework.Editor"), file);
            }
            var assembly = typeof(ResourceEditorOperations).Assembly;
            foreach (string type in new[] { "BuildScript", "AssetBundleExporter", "ResourceBuildMap", "ResourceBundleBuilder",
                "ResourceCatalogBuilder", "ResourcePublisher", "ResourceEditorSimulation", "ResourceProject", "ResourceBuildRecipe", "ResourceAtlasConfiguration" })
            {
                Assert.That(assembly.GetType("YLFramework.Editor.Resource." + type), Is.Null, type);
            }
            Assert.That(typeof(ResourceEditorOperations).GetMethods().Select(method => method.Name), Does.Not.Contain("ExecuteRecipe"));
        }

        [Test]
        public void WorkbenchExtensionContractBelongsOnlyToTheMainEditorAssembly()
        {
            var editor = typeof(ResourceWorkbenchWindow).Assembly;
            var runtime = typeof(ResourceSystem).Assembly;
            var contracts = new[]
            {
                typeof(IResourceWorkbenchExtension),
                typeof(IResourceWorkbenchReport),
                typeof(ResourceWorkbenchDeliveryContext)
            };
            foreach (var contract in contracts)
            {
                Assert.That(contract.IsPublic, Is.True, contract.Name);
                Assert.That(contract.Assembly, Is.SameAs(editor), contract.Name);
                Assert.That(runtime.GetType(contract.FullName), Is.Null, contract.Name);
            }

            var player = CompilationPipeline.GetAssemblies(AssembliesType.Player);
            var editorName = editor.GetName().Name;
            Assert.That(player.Any(assembly => assembly.name == editorName), Is.False);
            Assert.That(player.Any(assembly => assembly.assemblyReferences.Any(reference => reference.name == editorName)), Is.False);
            Assert.That(editor.GetReferencedAssemblies().Select(reference => reference.Name),
                Does.Not.Contain("YLFramework.Resource.Encryption").And.Not.Contain("YLFramework.Resource.Encryption.Editor"));
        }

        [Test]
        [Category("YL.Resource.Addressables.ContentBuild")]
        [Category(PackedContract)]
        public void FullBuildArchivesTheActualOfficialContentState()
        {
            Add("content", "demo/text/content");
            SaveSettings();
            // 目标和 .meta 均可访问，但在目标名后追加完整 GUID 会超过传统 Windows 路径长度。
            var directory = Path.Combine(Path.GetTempPath(), "kilo");
            var stem = "YLContentState-" + Guid.NewGuid().ToString("N");
            var path = Path.Combine(directory, stem.PadRight(Math.Max(stem.Length, 230 - directory.Length), 'a') + ".bin");
            try
            {
                var report = ResourceEditorOperations.BuildContent(_settings, path);

                Assert.That(report.IsContentUpdate, Is.False);
                Assert.That(report.Target, Is.EqualTo(EditorUserBuildSettings.activeBuildTarget));
                Assert.That(report.ProfileId, Is.EqualTo(_settings.activeProfileId));
                Assert.That(report.Result.Error, Is.Null.Or.Empty);
                Assert.That(File.Exists(report.Result.OutputPath), Is.True);
                Assert.That(File.Exists(report.ContentStatePath), Is.True);
                Assert.That(new FileInfo(report.ContentStatePath).Length, Is.GreaterThan(0));
                CollectionAssert.AreEqual(File.ReadAllBytes(report.Result.ContentStateFilePath), File.ReadAllBytes(path));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Test]
        public void ConstantsUseExactOfficialAddressesAndLabelsAndReflectEdits()
        {
            var entry = Add("message", "demo/text/message");
            _settings.AddLabel("preload-ui");
            entry.SetLabel("preload-ui", true);

            var source = ResourceCodeGenerator.GenerateSource(_settings, "BuildTest.ResourceNames");

            StringAssert.Contains("\"demo/text/message\"", source);
            StringAssert.Contains("\"preload-ui\"", source);
            StringAssert.DoesNotContain("class Groups", source);
            entry.SetAddress("demo/text/renamed");
            var changed = ResourceCodeGenerator.GenerateSource(_settings, "BuildTest.ResourceNames");
            StringAssert.Contains("\"demo/text/renamed\"", changed);
            StringAssert.DoesNotContain("\"demo/text/message\"", changed);
        }

        [Test]
        public void ConstantsRejectIdentifierCollisionsInsteadOfDroppingAnEntry()
        {
            Add("first", "demo/a-b");
            Add("second", "demo/a_b");
            Assert.Throws<InvalidOperationException>(() => ResourceCodeGenerator.GenerateSource(_settings, "BuildTest.ResourceNames"));
        }

        [Test]
        [Category("YL.Resource.Addressables.ContentBuild")]
        [Category(PackedContract)]
        public void PublishedKeysAgreeWithTheOfficialPackedCatalog()
        {
            _settings.BuildRemoteCatalog = false;
            _settings.DefaultGroup.GetSchema<BundledAssetGroupSchema>().InternalIdNamingMode = BundledAssetGroupSchema.AssetNamingMode.FullPath;
            var main = Add("main", "packed/main");
            var peer = Add("peer", "packed/peer");
            _settings.AddLabel("shared-pack");
            _settings.AddLabel("unassigned-pack");
            main.SetLabel("shared-pack", true);
            peer.SetLabel("shared-pack", true);
            main.SetLabel(main.address, true, true); // The same asset may use a key in two roles.

            var guidOnly = Group("GuidOnly");
            guidOnly.GetSchema<BundledAssetGroupSchema>().IncludeAddressInCatalog = false;
            var hiddenAddress = Add("guid-only", "packed/hidden-address", guidOnly);
            var addressOnly = Group("NoGuid");
            addressOnly.GetSchema<BundledAssetGroupSchema>().IncludeGUIDInCatalog = false;
            var hiddenGuid = Add("no-guid", "packed/no-guid", addressOnly);
            var noLabels = Group("NoLabels");
            noLabels.GetSchema<BundledAssetGroupSchema>().IncludeLabelsInCatalog = false;
            var hiddenLabel = Add("no-label", "packed/no-label", noLabels);
            hiddenLabel.SetLabel("excluded-label", true, true);

            var excluded = Group("Excluded");
            excluded.GetSchema<BundledAssetGroupSchema>().IncludeInBuild = false;
            Add("duplicate-excluded", main.address, excluded);
            var excludedEntry = Add("excluded", "packed/excluded", excluded);
            var noSchema = _settings.CreateGroup("NoSchema", false, false, false, null);
            Add("no-schema", "packed/no-schema", noSchema);

            AssetDatabase.CreateFolder(_root, "Folder");
            var childPath = _root + "/Folder/child.txt";
            File.WriteAllText(childPath, "packed folder content");
            AssetDatabase.ImportAsset(childPath, ImportAssetOptions.ForceSynchronousImport);
            var folder = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(_root + "/Folder"), _settings.DefaultGroup);
            folder.SetAddress("packed/folder");
            folder.SetLabel("folder-pack", true, true);

            var typed = AddPrefab("packed/prefab");
            var prefabPath = typed.AssetPath;
            const string MixedLabel = "mixed-types";
            main.SetLabel(MixedLabel, true, true);
            typed.SetLabel(MixedLabel, true);
            SaveSettings();
            var before = Directory.GetFiles(_root, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
            var authoringAssets = _settings.groups.Where(group => group).SelectMany(group => group.Schemas.Cast<UnityEngine.Object>().Append(group))
                .Append(_settings).Where(asset => asset).ToArray();
            var dirtyBefore = authoringAssets.Select(EditorUtility.IsDirty).ToArray();

            Assert.That(ResourceAddressablesAuthoring.Validate(_settings), Is.Empty);
            var source = ResourceCodeGenerator.GenerateSource(_settings, "BuildTest.ResourceNames");
            foreach (var key in new[] { main.address, peer.address, hiddenGuid.address, hiddenLabel.address, typed.address,
                "packed/folder/child.txt", "shared-pack", "folder-pack", MixedLabel })
            {
                StringAssert.Contains("\"" + key + "\"", source);
            }
            foreach (var key in new[] { hiddenAddress.address, excludedEntry.address, "packed/no-schema", folder.address,
                "excluded-label", "unassigned-pack", hiddenAddress.guid })
            {
                StringAssert.DoesNotContain("\"" + key + "\"", source);
            }
            CollectionAssert.AreEqual(dirtyBefore, authoringAssets.Select(EditorUtility.IsDirty).ToArray());
            CollectionAssert.AreEquivalent(before.Keys, Directory.GetFiles(_root, "*", SearchOption.AllDirectories));
            foreach (var (path, bytes) in before)
            {
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path), path);
            }

            var report = ResourceEditorOperations.BuildContent(_settings, _root + "/packed-state.bin");
            WithPackedLocator(report.Result, locator =>
            {
                AssertLocations(locator, main.address, typeof(TextAsset), main.AssetPath);
                AssertLocations(locator, typed.address, typeof(GameObject), prefabPath);
                AssertLocations(locator, MixedLabel, typeof(UnityEngine.Object), main.AssetPath, prefabPath);
                AssertLocations(locator, MixedLabel, typeof(GameObject), prefabPath);
                AssertLocations(locator, MixedLabel, typeof(TextAsset), main.AssetPath);
                AssertLocations(locator, peer.address, typeof(TextAsset), peer.AssetPath);
                AssertLocations(locator, "shared-pack", typeof(TextAsset), main.AssetPath, peer.AssetPath);
                AssertLocations(locator, "folder-pack", typeof(TextAsset), childPath);
                AssertLocations(locator, "packed/folder/child.txt", typeof(TextAsset), childPath);
                AssertLocations(locator, new AssetReference(hiddenAddress.guid).RuntimeKey, typeof(TextAsset), hiddenAddress.AssetPath);
                AssertLocations(locator, hiddenGuid.address, typeof(TextAsset), hiddenGuid.AssetPath);
                AssertLocations(locator, hiddenLabel.address, typeof(TextAsset), hiddenLabel.AssetPath);
                foreach (var absent in new[] { hiddenAddress.address, hiddenGuid.guid, "excluded-label", "unassigned-pack",
                    excludedEntry.address, excludedEntry.guid, "packed/no-schema" })
                {
                    AssertLocations(locator, absent, typeof(TextAsset));
                }
#if YL_ADDRESSABLES_5
                AssertLocations(locator, folder.address, typeof(TextAsset), childPath);
#else
                AssertLocations(locator, folder.address, typeof(TextAsset));
#endif
            });
        }

#if YL_ADDRESSABLES_5
        [Test]
        [Category(PackedContract)]
        public void SchemaDrivenFolderPublicationUsesEnabledSchemaAndFindsSharedKeyCollisions()
        {
            const string FolderKey = "packed/shared-folder";
            AssetDatabase.CreateFolder(_root, "SharedFolder");
            var childPath = WriteText("SharedFolder/first", "first child");
            var peerPath = WriteText("SharedFolder/peer", "peer child");
            var folderGroup = Group("Shared folder keys");
            var folder = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(_root + "/SharedFolder"), folderGroup);
            folder.SetAddress(FolderKey);
            var schema = folderGroup.GetSchema<BundledAssetGroupSchema>();
            schema.IncludeFolderKeysInCatalog = true;
            schema.IncludeAddressesForFolderChildren = false;

            // 官方 Groups 可跨组搬移文件夹成员，同时保留原文件夹的键策略。
            var movedGroup = Group("Moved folder member");
            movedGroup.GetSchema<BundledAssetGroupSchema>().IncludeFolderKeysInCatalog = false;
            var moved = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(peerPath), movedGroup, postEvent: false);
            var linkFolder = typeof(AddressableAssetEntry).GetMethod("SetHomeFolder", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(linkFolder, Is.Not.Null);
            linkFolder.Invoke(moved, new object[] { folder, false });

            var disabledGroup = Group("Disabled bundled schema");
            disabledGroup.GetSchema<BundledAssetGroupSchema>().IsEnabled = false;
            var disabled = Add("disabled-schema", FolderKey, disabledGroup);
            SaveSettings();

            var published = ResourceAddressablesAuthoring.Inspect(_settings);
            Assert.That(published.Errors, Is.Empty);
            Assert.That(published.FolderKeys, Does.Contain(FolderKey));
            Assert.That(published.Addresses, Does.Not.Contain(FolderKey));
            Assert.That(published.Addresses, Does.Not.Contain(FolderKey + "/first.txt"));
            Assert.That(published.Addresses, Does.Not.Contain(moved.address));
            Assert.That(published.Labels, Does.Not.Contain(FolderKey));
            var generated = ResourceCodeGenerator.GenerateSource(_settings, "BuildTest.ResourceNames");
            StringAssert.DoesNotContain(FolderKey, generated);

            var report = ResourceEditorOperations.BuildContent(_settings, _root + "/schema-folder-state.bin");
            WithPackedLocator(report.Result, locator =>
            {
                AssertLocations(locator, FolderKey, typeof(TextAsset), childPath, peerPath);
                AssertLocations(locator, FolderKey + "/first.txt", typeof(TextAsset));
                AssertLocations(locator, AssetDatabase.AssetPathToGUID(childPath), typeof(TextAsset), childPath);
                AssertLocations(locator, moved.address, typeof(TextAsset));
                AssertLocations(locator, moved.guid, typeof(TextAsset), peerPath);
                AssertLocations(locator, disabled.guid, typeof(TextAsset));
            });

            var linkedEdit = ResourceEntryEdits.Capture(_settings, new[] { folder.guid });
            var proposed = new ResourceEntryEdits.Edit
            {
                Addresses = new Dictionary<string, string> { [folder.guid] = FolderKey + "-renamed" }
            };
            Assert.That(linkedEdit.Preview(proposed).Errors.Single(), Does.Contain("跨分组文件夹成员"));
            Assert.That(folder.address, Is.EqualTo(FolderKey));
            Assert.That(moved.address, Is.EqualTo(FolderKey + "/peer.txt"));

            var collision = Add("collision", "packed/other");
            var edit = new ResourceEntryEdits.Edit
            {
                Addresses = new Dictionary<string, string> { [collision.guid] = FolderKey }
            };
            var draft = ResourceEntryEdits.Capture(_settings, new[] { collision.guid });
            // 预览按键汇总，构建预检仍需逐一定位两个不同的文件夹成员。
            var preview = draft.Preview(edit);
            var conflict = preview.Errors.Single();
            Assert.That(conflict, Does.Contain(FolderKey).And.Contain("3 个发布条目").And.Contain(collision.AssetPath));
            Assert.That(conflict.Contains(childPath) || conflict.Contains(peerPath), Is.True);
            Assert.Throws<InvalidOperationException>(() => draft.Apply(edit, preview));
            Assert.That(collision.address, Is.EqualTo("packed/other"));

            collision.SetAddress(FolderKey);
            var errors = ResourceAddressablesAuthoring.Validate(_settings);
            Assert.That(errors, Has.Length.EqualTo(2));
            Assert.That(errors, Has.All.Contains(FolderKey));
            Assert.That(errors, Has.All.Contains(collision.AssetPath));
            Assert.That(errors, Has.Some.Contains(childPath));
            Assert.That(errors, Has.Some.Contains(peerPath));
        }

        [Test]
        public void SchemaDrivenGateRejectsPackedCompatibilityBuilderWithoutSwitching()
        {
            var packed = _settings.DataBuilders.FindIndex(builder => builder is BuildScriptPackedMode);
            Assert.That(packed, Is.GreaterThanOrEqualTo(0));
            _settings.ActivePlayerDataBuilderIndex = packed;
            SaveSettings();

            var settingsPath = AssetDatabase.GetAssetPath(_settings);
            var before = File.ReadAllBytes(settingsPath);
            var check = ResourceEditorOperations.InspectBuild(_settings).Checks.Single(item =>
                item.Kind == ResourceEditorOperations.BuildCheckKind.Builder);
            Assert.That(check.State, Is.EqualTo(ResourceEditorOperations.BuildCheckState.Blocked));
            StringAssert.Contains("Schema Driven", Assert.Throws<InvalidOperationException>(() =>
                ResourceEditorOperations.ValidateBuild(_settings)).Message);
            Assert.That(_settings.ActivePlayerDataBuilderIndex, Is.EqualTo(packed));
            Assert.That(EditorUtility.IsDirty(_settings), Is.False);
            Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(before));
        }
#endif

        [Test]
        [Category(PackedContract)]
        public void SingleSpritePngPublishesTypedLocationsForTheSameAddressAndGuid()
        {
            const string SpriteAddress = "packed/single-sprite";
            var path = _root + "/single.png";
            var pixels = new Texture2D(8, 8, TextureFormat.RGBA32, false);
            try
            {
                pixels.SetPixels32(Enumerable.Repeat(new Color32(40, 120, 200, 255), 64).ToArray());
                File.WriteAllBytes(path, pixels.EncodeToPNG());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(pixels);
            }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            var guid = AssetDatabase.AssetPathToGUID(path);
            var entry = _settings.CreateOrMoveEntry(guid, _settings.DefaultGroup);
            entry.SetAddress(SpriteAddress);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.SaveAndReimport();
            Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid).And.Not.Empty);
            Assert.That(AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>().Count(), Is.EqualTo(1));
            _settings.DefaultGroup.GetSchema<BundledAssetGroupSchema>().InternalIdNamingMode = BundledAssetGroupSchema.AssetNamingMode.FullPath;
            SaveSettings();

            WithPackedLocator(BuildOfficialOracle(), locator =>
            {
                var guidKey = new AssetReference(guid).RuntimeKey;
                var byAddress = QuerySpriteLocations(locator, SpriteAddress);
                var byGuid = QuerySpriteLocations(locator, guidKey);
                AssertSpriteLocations(SpriteAddress, byAddress);
                AssertSpriteLocations(guidKey, byGuid);
                CollectionAssert.AreEquivalent(byAddress.broad.Select(LocationDescription), byGuid.broad.Select(LocationDescription));
            });

            Assert.That(ResourceAddressablesAuthoring.Validate(_settings), Is.Empty);
            StringAssert.Contains("\"" + SpriteAddress + "\"", ResourceCodeGenerator.GenerateSource(_settings, "BuildTest.ResourceNames"));
            Assert.DoesNotThrow(() => ResourceEditorOperations.ValidateBuild(_settings));
        }

        [TestCase(true, true)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [Category(PackedContract)]
        public void OnlyEmittedBuiltInResourcesKeysCanConflictWithBundles(bool includeResources, bool overlap)
        {
            var version = PackedPackageVersion();
            var legacy = version == "1.29.0";
            var builtIn = _settings.groups.SingleOrDefault(group => group && group.GetSchema<PlayerDataGroupSchema>());
            if (legacy)
            {
                Assert.That(builtIn, Is.Not.Null);
                Assert.That(builtIn.Name, Is.EqualTo("Built In Data"));
                CollectionAssert.AreEquivalent(new[] { "Resources", "EditorSceneList" }, builtIn.entries.Select(entry => entry.guid));
                var schema = builtIn.GetSchema<PlayerDataGroupSchema>();
                schema.IncludeResourcesFolders = includeResources;
                schema.IncludeBuildSettingsScenes = false;
            }
            else
            {
                Assert.That(builtIn, Is.Null, "5.0.0 does not create the legacy pseudo-group.");
            }

            AssetDatabase.CreateFolder(_root, "Resources");
            var prefix = Path.GetFileName(_root) + "-";
            var addressKey = prefix + "x";
            var aliasKey = prefix + "alias";
            var builtinOnly = prefix + "builtin-only";
            var builtinAddressPath = WriteText("Resources/" + addressKey, "built-in address");
            var builtinAliasPath = WriteText("Resources/" + aliasKey, "built-in alias");
            WriteText("Resources/" + builtinOnly, "only built-in");
            var bundleAddress = Add("bundle-address", overlap ? addressKey : "packed/non-colliding");
            var bundleAlias = Add("bundle-alias", "packed/alias-source");
            _settings.DefaultGroup.GetSchema<BundledAssetGroupSchema>().InternalIdNamingMode = BundledAssetGroupSchema.AssetNamingMode.FullPath;
            var shared = prefix + "shared-label";
            bundleAddress.SetLabel(shared, true, true);
            bundleAlias.SetLabel(shared, true);
            if (overlap)
            {
                bundleAlias.SetLabel(aliasKey, true, true);
            }

            var noKeys = Group("No emitted keys");
            var noKeysSchema = noKeys.GetSchema<BundledAssetGroupSchema>();
            noKeysSchema.IncludeAddressInCatalog = false;
            noKeysSchema.IncludeGUIDInCatalog = false;
            noKeysSchema.IncludeLabelsInCatalog = false;
            AssetDatabase.CreateFolder(_root, "Unpublished");
            var unpublishedPath = WriteText("Unpublished/child", "expanded but unpublished");
            var unpublished = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(_root + "/Unpublished"), noKeys);
            // Without its disabled address key, this expanded child cannot shadow the Resources child.
            var folderKey = prefix + "folder";
            unpublished.SetAddress(folderKey);
            AssetDatabase.CreateFolder(_root + "/Resources", folderKey);
            WriteText("Resources/" + folderKey + "/child.txt", "built-in child with .txt in its Resources key");
            SaveSettings();

            var emitsResources = legacy && includeResources;
            WithPackedLocator(BuildOfficialOracle(), locator =>
            {
                CheckTextKey(locator, addressKey, emitsResources, overlap ? bundleAddress : null);
                CheckTextKey(locator, aliasKey, emitsResources, overlap ? bundleAlias : null);
                CheckTextKey(locator, builtinOnly, emitsResources);
                CheckTextKey(locator, folderKey + "/child.txt", emitsResources);
                AssertLocations(locator, AssetDatabase.AssetPathToGUID(unpublishedPath), typeof(TextAsset));
                AssertLocations(locator, shared, typeof(TextAsset), bundleAddress.AssetPath, bundleAlias.AssetPath);
            });

            if (emitsResources && overlap)
            {
                var diagnostics = string.Join("\n", ResourceAddressablesAuthoring.Validate(_settings));
                var generation = CaptureInvalidOperation(() => ResourceCodeGenerator.GenerateSource(_settings, "BuildTest.ResourceNames"));
                var build = CaptureInvalidOperation(() => ResourceEditorOperations.ValidateBuild(_settings));
                var details = new[] { addressKey, aliasKey, builtIn.Name, bundleAddress.parentGroup.Name,
                    builtinAddressPath, builtinAliasPath, bundleAddress.AssetPath, bundleAlias.AssetPath };
                var missing = new List<string>();
                foreach (var (operation, message) in new[] { ("Validate", diagnostics), ("GenerateSource", generation), ("ValidateBuild", build) })
                {
                    missing.AddRange(details.Where(detail => !message.Contains(detail)).Select(detail => $"{operation}: missing '{detail}'"));
                }
                Assert.That(missing, Is.Empty, $"Validate: {diagnostics}\nGenerateSource: {generation}\nValidateBuild: {build}");

                var issues = ResourceAddressablesAuthoring.Inspect(_settings, validateStartup: true).Issues
                    .Where(issue => issue.Code == ResourceAuthoringIssueCode.AmbiguousBuiltInKey).ToArray();
                Assert.That(issues, Has.Length.EqualTo(2));
                foreach (var issue in issues)
                {
                    Assert.That(issue.IsError, Is.True);
                    Assert.That(issue.Targets.Count, Is.EqualTo(2));
                    Assert.That(issue.Targets[0].GroupGuid, Is.EqualTo(builtIn.Guid));
                    Assert.That(issue.Targets[0].SourceAssetGuid, Is.EqualTo("Resources"));
                    Assert.That(issue.Targets[0].IsBuiltIn, Is.True);
                    Assert.That(issue.Targets[1].GroupGuid, Is.EqualTo(bundleAddress.parentGroup.Guid));
                    Assert.That(issue.Targets[1].IsBuiltIn, Is.False);
                }
                CollectionAssert.AreEquivalent(new[] { builtinAddressPath, builtinAliasPath },
                    issues.Select(issue => AssetDatabase.GUIDToAssetPath(issue.Targets[0].AssetGuid)));
            }
            else
            {
                Assert.That(ResourceAddressablesAuthoring.Validate(_settings), Is.Empty);
                var source = ResourceCodeGenerator.GenerateSource(_settings, "BuildTest.ResourceNames");
                StringAssert.Contains("\"" + bundleAddress.address + "\"", source);
                StringAssert.Contains("\"" + shared + "\"", source);
                StringAssert.DoesNotContain("\"" + builtinOnly + "\"", source);
                StringAssert.DoesNotContain("\"" + folderKey + "/child.txt\"", source);
                Assert.DoesNotThrow(() => ResourceEditorOperations.ValidateBuild(_settings));
            }
        }

        [Flags]
        public enum SharedSceneKeys
        {
            None = 0,
            BundledScene = 1,
            BundledText = 2,
            Both = BundledScene | BundledText
        }

        private static IEnumerable<TestCaseData> SceneKeyCases()
        {
            yield return new TestCaseData(true, SharedSceneKeys.None);
            yield return new TestCaseData(true, SharedSceneKeys.BundledScene);
            yield return new TestCaseData(true, SharedSceneKeys.BundledText);
            yield return new TestCaseData(true, SharedSceneKeys.Both);
            yield return new TestCaseData(false, SharedSceneKeys.Both);
        }

        [TestCaseSource(nameof(SceneKeyCases))]
        [Category(PackedContract)]
        public void ScenePublicationPreflightRejectsOnlyAnEmittedSameTypeCollision(bool includeScenes, SharedSceneKeys shared)
        {
            WithSceneKeys(includeScenes, shared, assets =>
            {
                var errors = ResourceAddressablesAuthoring.Validate(_settings);
                if (assets.EmitsBuiltInScenes && shared.HasFlag(SharedSceneKeys.BundledScene))
                {
                    var generation = CaptureInvalidOperation(() => ResourceCodeGenerator.GenerateSource(_settings, "BuildTest.ResourceNames"));
                    var build = CaptureInvalidOperation(() => ResourceEditorOperations.ValidateBuild(_settings));
                    Assert.That(errors, Has.Length.EqualTo(1), string.Join("\n", errors));
                    foreach (var (operation, message) in new[] { ("Validate", errors[0]), ("GenerateSource", generation), ("ValidateBuild", build) })
                    {
                        Debug.Log($"[PackedContract] {operation}: {message}");
                        foreach (var detail in new[] { assets.SceneKey, nameof(SceneInstance), "Built In Data", assets.Bundled.parentGroup.Name,
                            assets.ScenePath, AssetDatabase.AssetPathToGUID(assets.ScenePath), assets.Bundled.AssetPath, assets.Bundled.guid })
                        {
                            Assert.That(message, Does.Contain(detail), operation);
                        }
                        Assert.That(message, Does.Not.Contain(assets.CrossKey).And.Not.Contain(assets.DisabledKey).And.Not.Contain(SceneLabel), operation);
                    }
                }
                else
                {
                    Assert.That(errors, Is.Empty);
                    var source = ResourceCodeGenerator.GenerateSource(_settings, "BuildTest.ResourceNames");
                    foreach (var key in new[] { assets.Bundled.address, assets.Text.address, SceneLabel })
                    {
                        StringAssert.Contains("\"" + key + "\"", source);
                    }
                    StringAssert.DoesNotContain("\"" + assets.DisabledKey + "\"", source);
                    Assert.DoesNotThrow(() => ResourceEditorOperations.ValidateBuild(_settings));
                }
            });
        }

        [TestCaseSource(nameof(SceneKeyCases))]
        [Category(PackedContract)]
        public void OfficialPackedSceneKeysResolveSceneInstances(bool includeScenes, SharedSceneKeys shared)
        {
            WithSceneKeys(includeScenes, shared, assets => WithPackedLocator(BuildOfficialOracle(), locator =>
            {
                var sceneIds = new List<string>();
                if (shared.HasFlag(SharedSceneKeys.BundledScene))
                {
                    sceneIds.Add(assets.Bundled.AssetPath);
                }
                if (assets.EmitsBuiltInScenes)
                {
                    sceneIds.Add(BuiltInSceneId(assets.ScenePath));
                }
                AssertSceneKeyLocations(locator, assets.SceneKey, typeof(SceneInstance), sceneIds.ToArray());
                AssertSceneKeyLocations(locator, assets.CrossKey, typeof(SceneInstance), assets.EmitsBuiltInScenes ? new[] { BuiltInSceneId(assets.CrossPath) } : Array.Empty<string>());
                if (!shared.HasFlag(SharedSceneKeys.BundledScene))
                {
                    AssertSceneKeyLocations(locator, assets.Bundled.address, typeof(SceneInstance), assets.Bundled.AssetPath);
                }
                AssertSceneKeyLocations(locator, assets.DisabledKey, typeof(SceneInstance));
                AssertSceneKeyLocations(locator, SceneLabel, typeof(SceneInstance), assets.Bundled.AssetPath);
                var enabledScenePaths = EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray();
                int builtInIndex = Array.IndexOf(enabledScenePaths, assets.ScenePath);
                Assert.That(builtInIndex, Is.GreaterThanOrEqualTo(0));
                AssertSceneKeyLocations(locator, builtInIndex, typeof(SceneInstance),
                    assets.EmitsBuiltInScenes ? new[] { BuiltInSceneId(assets.ScenePath) } : Array.Empty<string>());

                var runtimeRoot = Addressables.RuntimePath;
                var catalog = ResourceContentCatalog.InspectLocator(locator, runtimeRoot);
                Assert.That(locator.Locate(SceneLabel, typeof(SceneInstance), out var packed), Is.True);
                Assert.That(catalog.GetScenePath(packed.Single(), runtimeRoot), Is.EqualTo(assets.Bundled.AssetPath));
                if (assets.EmitsBuiltInScenes)
                {
                    Assert.That(locator.Locate(assets.CrossKey, typeof(SceneInstance), out var builtIn), Is.True);
                    Assert.That(catalog.GetScenePath(builtIn.Single(), runtimeRoot), Is.EqualTo(assets.CrossPath));
                }
            }));

            // 1.29 为构建设置场景生成位置时会去掉 Assets/ 和 .unity 扩展名。
            static string BuiltInSceneId(string path) => path.Substring("Assets/".Length, path.Length - "Assets/".Length - ".unity".Length);
        }

        [TestCaseSource(nameof(SceneKeyCases))]
        [Category(PackedContract)]
        public void OfficialPackedSceneKeysResolveOrdinaryAssets(bool includeScenes, SharedSceneKeys shared)
        {
            WithSceneKeys(includeScenes, shared, assets => WithPackedLocator(BuildOfficialOracle(), locator =>
            {
                AssertSceneKeyLocations(locator, assets.Text.address, typeof(TextAsset), assets.Text.AssetPath);
                AssertSceneKeyLocations(locator, assets.CrossKey, typeof(UnityEngine.Object), shared.HasFlag(SharedSceneKeys.BundledText) ? new[] { assets.Text.AssetPath } : Array.Empty<string>());
                AssertSceneKeyLocations(locator, assets.SceneKey, typeof(UnityEngine.Object));
                AssertSceneKeyLocations(locator, SceneLabel, typeof(UnityEngine.Object), assets.Text.AssetPath, assets.Peer.AssetPath);
            }));
        }

        [Test]
        [Category(PackedContract)]
        public void InspectingAPreExpandedFolderDoesNotChangePersistentAuthoringInputs()
        {
            AssetDatabase.CreateFolder(_root, "Expanded");
            var alpha = WriteText("Expanded/alpha", "first");
            var beta = WriteText("Expanded/beta", "second");
            var group = _settings.DefaultGroup;
            var folder = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(_root + "/Expanded"), group);
            folder.SetAddress("packed/expanded");
            folder.SetLabel("folder-label", true, true);
            SaveSettings();
            var expansion = new List<AddressableAssetEntry>();
            folder.GatherAllAssets(expansion, true, true, false);
            Assert.That(folder.IsFolder, Is.True);
            CollectionAssert.AreEquivalent(new[] { alpha, beta }, expansion.Select(entry => entry.AssetPath));
            CollectionAssert.AreEqual(expansion, folder.SubAssets);
            var members = folder.SubAssets.ToArray();
            var memberData = members.Select(EntryMetadata).ToArray();
            var explicitEntries = group.entries.ToArray();
            var persistent = _settings.groups.Where(item => item).SelectMany(item => item.Schemas.Cast<UnityEngine.Object>().Append(item))
                .Append(_settings).ToArray();
            var json = persistent.Select(asset => EditorJsonUtility.ToJson(asset)).ToArray();
            var dirty = persistent.Select(EditorUtility.IsDirty).ToArray();
            var files = Directory.GetFiles(_root, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);

            Assert.That(ResourceAddressablesAuthoring.Validate(_settings), Is.Empty);
            var source = ResourceCodeGenerator.GenerateSource(_settings, "BuildTest.ResourceNames");
            StringAssert.Contains("\"packed/expanded/alpha.txt\"", source);
            StringAssert.Contains("\"packed/expanded/beta.txt\"", source);
            Assert.DoesNotThrow(() => ResourceEditorOperations.ValidateBuild(_settings));

            Assert.That(folder.IsFolder, Is.True);
            // The official cache may refresh; original members and the refreshed ordered projection must keep their metadata.
            Debug.Log($"[PackedContract] folder cache retained member references in order: " +
                $"{folder.SubAssets.Count == members.Length && folder.SubAssets.Zip(members, ReferenceEquals).All(same => same)}");
            CollectionAssert.AreEqual(memberData, members.Select(EntryMetadata));
            CollectionAssert.AreEqual(memberData, folder.SubAssets.Select(EntryMetadata));
            CollectionAssert.AreEqual(explicitEntries, group.entries);
            CollectionAssert.AreEqual(json, persistent.Select(asset => EditorJsonUtility.ToJson(asset)));
            CollectionAssert.AreEqual(dirty, persistent.Select(EditorUtility.IsDirty));
            CollectionAssert.AreEquivalent(files.Keys, Directory.GetFiles(_root, "*", SearchOption.AllDirectories));
            foreach (var (path, bytes) in files)
            {
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path), path);
            }
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void AddressOrGuidCollidingWithAnotherAssetsLabelBlocksBroadAssetQueries(bool useGuid, bool differentType)
        {
            var first = Add("first", "packed/first");
            var other = differentType ? AddPrefab("packed/second") : Add("second", "packed/second");
            var key = useGuid ? first.guid : first.address;
            other.SetLabel(key, true, true);
            SaveSettings();
            AssertPublicationRejected(key, first.guid, other.guid);
        }

        [Test]
        public void AStaleRawEntryBlocksPublicationEvenWhenOfficialExpansionOmitsIt()
        {
            var guid = Guid.NewGuid().ToString("N");
            var stale = _settings.CreateOrMoveEntry(guid, _settings.DefaultGroup, false, false);
            stale.SetAddress("packed/stale");
            SaveSettings();
            Assert.That(_settings.DefaultGroup.entries, Does.Contain(stale));
            Assert.That(AssetDatabase.GUIDToAssetPath(guid), Is.Empty);
            AssertPublicationRejected(stale.address, guid, _settings.DefaultGroup.Name);
        }

        private static string PackedPackageVersion()
        {
            var version = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(AddressableAssetSettings).Assembly)?.version;
            if (version != "1.29.0" && version != "5.0.0")
            {
                Assert.Ignore("Packed contract is characterized only for Addressables 1.29.0 and 5.0.0; installed: " + version);
            }
            return version;
        }

        [Test]
        [Category(PackedContract)]
        public void WorkbenchGroupPoliciesDeterminePackedKeysBundlePartitionsAndCompression()
        {
            const string PairedLabel = "workbench-policy-paired";
            const string SingleLabel = "workbench-policy-single";
            const string SuppressedLabel = "workbench-policy-hidden-label";
            const string ExcludedLabel = "workbench-policy-excluded";

            var byLabel = Group("Workbench grouped by labels");
            var first = Add("policy-label-first", "policy/label-first", byLabel);
            var second = Add("policy-label-second", "policy/label-second", byLabel);
            var third = Add("policy-label-third", "policy/label-third", byLabel);
            first.SetLabel(PairedLabel, true, true);
            second.SetLabel(PairedLabel, true);
            third.SetLabel(SingleLabel, true, true);
            var labelPolicy = new ResourceGroupPolicyEdits.Draft(byLabel)
            {
                Packing = PackingMode.PackTogetherByLabel,
                Compression = CompressionMode.LZMA,
                AddressKey = false
            };
            Assert.That(labelPolicy.Apply(), Is.True);

            var separate = Group("Workbench grouped by entries");
            var fourth = Add("policy-separate-fourth", "policy/separate-fourth", separate);
            var fifth = Add("policy-separate-fifth", "policy/separate-fifth", separate);
            fourth.SetLabel(SuppressedLabel, true, true);
            fifth.SetLabel(SuppressedLabel, true);
            var separatePolicy = new ResourceGroupPolicyEdits.Draft(separate)
            {
                Packing = PackingMode.PackSeparately,
                Compression = CompressionMode.Uncompressed,
                GuidKey = false,
                LabelKey = false
            };
            Assert.That(separatePolicy.Apply(), Is.True);

            var excluded = Group("Workbench excluded");
            var excludedEntry = Add("policy-excluded", "policy/excluded", excluded);
            excludedEntry.SetLabel(ExcludedLabel, true, true);
            var excludedPolicy = new ResourceGroupPolicyEdits.Draft(excluded) { InBuild = false };
            Assert.That(excludedPolicy.Apply(), Is.True);
            SaveSettings();

            var generateLayout = ProjectConfigData.GenerateBuildLayout;
            var reportIndex = ProjectConfigData.BuildReportFilePaths.Count;
            string layoutPath = null;
            BuildLayout layout = null;
            try
            {
                ProjectConfigData.GenerateBuildLayout = true;
                var build = ResourceEditorOperations.BuildContent(_settings, _root + "/workbench-policy-state.bin").Result;
                layoutPath = ProjectConfigData.BuildReportFilePaths.Skip(reportIndex).Single();
                layout = BuildLayout.Open(layoutPath, readHeader: false);
                Assert.That(layout, Is.Not.Null, layoutPath);
                Assert.That(layout.ReadFull(), Is.True, layoutPath);
                Assert.That(layout.BuildTarget, Is.EqualTo(EditorUserBuildSettings.activeBuildTarget));

                WithPackedLocator(build, locator =>
                {
                    foreach (var entry in new[] { first, second, third })
                    {
                        AssertLocations(locator, new AssetReference(entry.guid).RuntimeKey, typeof(TextAsset), entry.AssetPath);
                        AssertLocations(locator, entry.address, typeof(TextAsset));
                    }
                    AssertLocations(locator, PairedLabel, typeof(TextAsset), first.AssetPath, second.AssetPath);
                    AssertLocations(locator, SingleLabel, typeof(TextAsset), third.AssetPath);
                    foreach (var entry in new[] { fourth, fifth })
                    {
                        AssertLocations(locator, entry.address, typeof(TextAsset), entry.AssetPath);
                        AssertLocations(locator, new AssetReference(entry.guid).RuntimeKey, typeof(TextAsset));
                    }
                    AssertLocations(locator, SuppressedLabel, typeof(TextAsset));
                    AssertLocations(locator, excludedEntry.address, typeof(TextAsset));
                    AssertLocations(locator, new AssetReference(excludedEntry.guid).RuntimeKey, typeof(TextAsset));
                    AssertLocations(locator, ExcludedLabel, typeof(TextAsset));
                });

                var labelBundles = VerifyBundleLayout(byLabel, BuildCompression.LZMA);
                CollectionAssert.AreEquivalent(new[] { first.AssetPath, second.AssetPath },
                    labelBundles.Single(paths => paths.Length == 2));
                CollectionAssert.AreEqual(new[] { third.AssetPath }, labelBundles.Single(paths => paths.Length == 1));

                var separateBundles = VerifyBundleLayout(separate, BuildCompression.Uncompressed);
                CollectionAssert.AreEquivalent(new[] { fourth.AssetPath, fifth.AssetPath },
                    separateBundles.Select(paths => paths.Single()));
                Assert.That(build.AssetBundleBuildResults.Any(bundle => bundle.SourceAssetGroup == excluded), Is.False);

                string[][] VerifyBundleLayout(AddressableAssetGroup group, BuildCompression compression)
                {
                    var recorded = layout.Groups.Single(candidate => candidate.Guid == group.Guid).Bundles;
                    var emitted = build.AssetBundleBuildResults.Where(bundle => bundle.SourceAssetGroup == group)
                        .Select(bundle => Path.GetFullPath(bundle.FilePath)).ToArray();
                    // The report name can include directories derived from the entry address.
                    // Resolve it against the same profile path the Packed builder used.
                    var schema = group.GetSchema<BundledAssetGroupSchema>();
                    var buildRoot = Path.GetFullPath(schema.BuildPath.GetValue(_settings));
                    var recordedPaths = recorded.Select(bundle => Path.GetFullPath(Path.Combine(buildRoot, bundle.Name))).ToArray();
                    Assert.That(recorded.Count, Is.EqualTo(2), group.Name);
                    CollectionAssert.AreEquivalent(emitted, recordedPaths, group.Name);
                    for (int index = 0; index < recorded.Count; index++)
                    {
                        var bundle = recorded[index];
                        var file = new FileInfo(recordedPaths[index]);
                        Assert.That(file.Exists, Is.True, file.FullName);
                        Assert.That((ulong)file.Length, Is.EqualTo(bundle.FileSize), file.FullName);
                        Assert.That(bundle.Compression, Is.EqualTo(compression.compression.ToString()), file.FullName);
                    }
                    return recorded.Select(bundle => bundle.Files.SelectMany(file => file.Assets)
                        .Select(asset => asset.AssetPath).ToArray()).ToArray();
                }
            }
            finally
            {
                layout?.Close();
                if (layoutPath != null && ProjectConfigData.BuildReportFilePaths.Count > reportIndex &&
                    ProjectConfigData.BuildReportFilePaths[reportIndex] == layoutPath)
                {
                    ProjectConfigData.RemoveBuildReportFilePathAtIndex(reportIndex);
                }
                ProjectConfigData.GenerateBuildLayout = generateLayout;
            }
        }

        [Test]
        [Category(PackedContract)]
        public void WorkbenchPreflightAccountsForKeysPublishedByOfficialEntryCollections()
        {
            const string PublishedAddress = "packed/collection/member";
            const string ContainerAddress = "packed/collection/container";
            const string MemberLabel = "workbench-member";
            const string ContainerLabel = "workbench-container";
            const string OverriddenAddress = "packed/collection/explicit";
            const string SuppressedAddress = "packed/collection/suppressed";
            var group = Group("Workbench collection source");
            var excluded = Group("Workbench collection excluded");
            excluded.GetSchema<BundledAssetGroupSchema>().IncludeInBuild = false;
            const string OverlapFolder = "CollectionOverlap";
            AssetDatabase.CreateFolder(_root, OverlapFolder);
            var memberPath = WriteText(OverlapFolder + "/collection-member", "official published member");
            var memberGuid = AssetDatabase.AssetPathToGUID(memberPath);
            var candidate = Add("collection-candidate", "packed/collection/candidate", group);
            var overridden = Add("collection-overridden", OverriddenAddress, group);
            _settings.AddLabel(MemberLabel, postEvent: false);
            _settings.AddLabel(ContainerLabel, postEvent: false);

            var assembly = typeof(AddressableAssetEntry).Assembly;
            const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
            var collectionType = assembly.GetType("UnityEditor.AddressableAssets.Settings.AddressableAssetEntryCollection");
            Assert.That(collectionType != null, Is.EqualTo(PackedPackageVersion() == "1.29.0"));
            var denyMigration = typeof(AddressableAssetSettings).GetProperty("DenyEntryCollectionPermission", NonPublicInstance);
            var migrationTargets = new List<(AddressableAssetSettings Settings, bool Denied)>();
            try
            {
                AddressableAssetEntry source;
                if (collectionType != null)
                {
                    // Exercise a retained official fixture without prompting to migrate its registered container.
                    Assert.That(denyMigration, Is.Not.Null);
                    foreach (var settings in FindCollectionImportHandlers(assembly))
                    {
                        migrationTargets.Add((settings, (bool)denyMigration.GetValue(settings)));
                        denyMigration.SetValue(settings, true);
                    }
                    Assert.That(migrationTargets.Any(target => ReferenceEquals(target.Settings, _settings)), Is.True);
                    var emptyPath = _root + "/EmptyCollection.asset";
                    AssetDatabase.CreateAsset(ScriptableObject.CreateInstance(collectionType), emptyPath);
                    var emptyGuid = AssetDatabase.AssetPathToGUID(emptyPath);
                    _settings.CreateOrMoveEntry(emptyGuid, group, postEvent: false);
                    string addedGuid = AssetDatabase.AssetPathToGUID(WriteText("ordinary", "pending"));
                    var draft = ResourceEntryEdits.Capture(_settings, new[] { addedGuid });
                    var edit = new ResourceEntryEdits.Edit { TargetGroup = group, PreviewPacking = true };
                    var preview = draft.Preview(edit);
                    Assert.That(preview.Errors, Is.Empty);
                    Assert.That(preview.Packing.Summary, Does.Contain("旧版条目集合"));
                    _settings.RemoveAssetEntry(emptyGuid, postEvent: false);
                    Assert.Throws<InvalidOperationException>(() => draft.Apply(edit, preview));
                    Assert.That(_settings.FindAssetEntry(addedGuid), Is.Null);

                    var collection = ScriptableObject.CreateInstance(collectionType);
                    var entries = (IList<AddressableAssetEntry>)collectionType.GetProperty("Entries").GetValue(collection);
                    var constructor = typeof(AddressableAssetEntry).GetConstructor(NonPublicInstance, null,
                        new[] { typeof(string), typeof(string), typeof(AddressableAssetGroup), typeof(bool) }, null);
                    Assert.That(constructor, Is.Not.Null);
                    var member = (AddressableAssetEntry)constructor.Invoke(new object[] { memberGuid, PublishedAddress, null, false });
                    member.SetLabel(MemberLabel, true, postEvent: false);
                    entries.Add(member);
                    entries.Add((AddressableAssetEntry)constructor.Invoke(new object[] { overridden.guid, SuppressedAddress, null, false }));
                    var path = _root + "/EntryCollection.asset";
                    AssetDatabase.CreateAsset(collection, path);
                    source = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(path), group, postEvent: false);
                    source.SetAddress(ContainerAddress, postEvent: false);
                    Assert.That(group.GetAssetEntry(memberGuid), Is.Null, "The member must remain implicit.");

                    // 旧版集合保留了已经丢失的成员时仍可定位集合，移除成员后原检查结果应失效。
                    var missingGuid = Guid.NewGuid().ToString("N");
                    var missing = (AddressableAssetEntry)constructor.Invoke(new object[] { missingGuid, candidate.address, null, false });
                    entries.Add(missing);
                    var target = ResourceAddressablesAuthoring.Inspect(_settings).Issues.SelectMany(issue => issue.Targets)
                        .Single(item => item.AssetGuid == missingGuid && item.SourceAssetGuid == source.guid);
                    Assert.That(ResourceWorkbenchWindow.HasIssueTarget(_settings, target), Is.True);
                    entries.Remove(missing);
                    Assert.That(ResourceWorkbenchWindow.HasIssueTarget(_settings, target), Is.False);
                }
                else
                {
                    source = _settings.CreateOrMoveEntry(memberGuid, group, postEvent: false);
                    source.SetAddress(PublishedAddress, postEvent: false);
                    source.SetLabel(MemberLabel, true, postEvent: false);
                }
                source.SetLabel(ContainerLabel, true, postEvent: false);

                var candidateGuid = candidate.guid;
                var sourceGuid = source.guid;
                var beforeAddress = candidate.address;
                var rename = new ResourceEntryEdits.Edit
                {
                    Addresses = new Dictionary<string, string> { [candidateGuid] = PublishedAddress }
                };
                SaveSettings();
                var sourceBytes = File.ReadAllBytes(source.AssetPath);
                var groupPath = AssetDatabase.GetAssetPath(group);
                var groupBytes = File.ReadAllBytes(groupPath);
                var blocked = ResourceEntryEdits.Capture(_settings, new[] { candidateGuid });
                var diagnostic = blocked.Preview(rename).Errors.Single();
                Assert.That(diagnostic, Does.Contain(PublishedAddress).And.Contain(memberPath).And.Contain(candidate.AssetPath));
                Assert.Throws<InvalidOperationException>(() => blocked.Apply(rename));
                Assert.That(_settings.FindAssetEntry(candidateGuid).address, Is.EqualTo(beforeAddress));

                var published = ResourceAddressablesAuthoring.Inspect(_settings, validateStartup: true);
                Assert.That(published.Errors, Is.Empty);
                Assert.That(published.Addresses, Does.Contain(PublishedAddress));
                Assert.That(published.Addresses, Does.Not.Contain(ContainerAddress));
                Assert.That(published.Addresses, Does.Not.Contain(SuppressedAddress));
                Assert.That(published.Labels, Does.Contain(MemberLabel).And.Contain(ContainerLabel));
                foreach (var foundMember in new[]
                {
                    ResourceAddressablesAuthoring.FindUniqueEntry(_settings, PublishedAddress),
                    ResourceAddressablesAuthoring.FindEntryByGuid(_settings, memberGuid)
                })
                {
                    Assert.That(foundMember, Is.Not.Null);
                    Assert.That(foundMember.guid, Is.EqualTo(memberGuid));
                    Assert.That(foundMember.address, Is.EqualTo(PublishedAddress));
                    Assert.That(foundMember.parentGroup, Is.SameAs(group));
                    Assert.That(foundMember.labels, Does.Contain(MemberLabel).And.Contain(ContainerLabel));
                    if (collectionType != null)
                    {
                        Assert.That(foundMember.IsSubAsset, Is.True);
                        Assert.That(foundMember.ReadOnly, Is.True);
                        Assert.That(foundMember.ParentEntry, Is.SameAs(source));
                    }
                }
                CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(source.AssetPath));
                CollectionAssert.AreEqual(groupBytes, File.ReadAllBytes(groupPath));
                Assert.That(EditorUtility.IsDirty(group), Is.False, "Inspect and lookup must preserve the clean source group.");

                candidate.SetAddress(PublishedAddress, postEvent: false);
                var actualConflict = ResourceAddressablesAuthoring.Inspect(_settings, validateStartup: true).Issues.Single();
                Assert.That(actualConflict.Code, Is.EqualTo(ResourceAuthoringIssueCode.AmbiguousKey));
                CollectionAssert.AreEquivalent(new[] { memberGuid, candidateGuid },
                    actualConflict.Targets.Select(target => target.AssetGuid));
                candidate.SetAddress(beforeAddress, postEvent: false);
                SaveSettings();

                var moveOut = new ResourceEntryEdits.Edit { TargetGroup = excluded };
                var moveBack = new ResourceEntryEdits.Edit { TargetGroup = group };
                Assert.That(ResourceEntryEdits.Capture(_settings, new[] { sourceGuid }).Apply(moveOut), Is.EqualTo(1));
                Assert.That(ResourceEntryEdits.Capture(_settings, new[] { candidateGuid }).Apply(rename), Is.EqualTo(1));
                var moveBackDraft = ResourceEntryEdits.Capture(_settings, new[] { sourceGuid });
                Assert.That(moveBackDraft.Preview(moveBack).Errors.Single(), Does.Contain(PublishedAddress).And.Contain(memberPath));
                Assert.Throws<InvalidOperationException>(() => moveBackDraft.Apply(moveBack));
                Assert.That(_settings.FindAssetEntry(sourceGuid).parentGroup, Is.SameAs(excluded));
                Assert.That(ResourceAddressablesAuthoring.Validate(_settings), Is.Empty);

                rename.Addresses = new Dictionary<string, string> { [candidateGuid] = beforeAddress };
                Assert.That(ResourceEntryEdits.Capture(_settings, new[] { candidateGuid }).Apply(rename), Is.EqualTo(1));
                Assert.That(ResourceEntryEdits.Capture(_settings, new[] { sourceGuid }).Apply(moveBack), Is.EqualTo(1));
                SaveSettings();
                Assert.That(ResourceAddressablesAuthoring.Validate(_settings), Is.Empty);
                Assert.That(EditorUtility.IsDirty(group), Is.False, "Build preflight must leave the group clean.");
                var build = ResourceEditorOperations.BuildContent(_settings, _root + "/entry-collection-state.bin").Result;
                WithPackedLocator(build, locator =>
                {
                    AssertLocations(locator, PublishedAddress, typeof(TextAsset), memberPath);
                    AssertLocations(locator, memberGuid, typeof(TextAsset), memberPath);
                    AssertLocations(locator, MemberLabel, typeof(TextAsset), memberPath);
                    AssertLocations(locator, ContainerLabel, typeof(TextAsset), memberPath);
                    AssertLocations(locator, ContainerAddress, typeof(ScriptableObject));
                    AssertLocations(locator, SuppressedAddress, typeof(TextAsset));
                    AssertLocations(locator, OverriddenAddress, typeof(TextAsset), overridden.AssetPath);
                });

                // Introduce a separate explicit folder after verifying the catalog produced above.
                var folderGroup = Group("Workbench overlapping folder");
                var folder = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(_root + "/" + OverlapFolder),
                    folderGroup, postEvent: false);
                folder.SetAddress("packed/overlapping-folder", postEvent: false);
                var expectedSource = source;
                var expectedAddress = PublishedAddress;
                if (collectionType == null)
                {
                    Assert.That(_settings.RemoveAssetEntry(memberGuid, postEvent: false), Is.True);
                    expectedSource = folder;
                    expectedAddress = folder.address + "/" + Path.GetFileName(memberPath);
                }
                Assert.That(_settings.groups.Where(current => current).Any(current => current.GetAssetEntry(memberGuid) != null),
                    Is.False, "The lookup must decide between implicit sources.");
                SaveSettings();

                // Show that the other folder is a real source, then start both GUID lookups cold.
                var clearCache = typeof(AddressableAssetSettings).GetMethod("ClearFindAssetEntryCache", NonPublicInstance);
                Assert.That(clearCache, Is.Not.Null);
                clearCache.Invoke(_settings, null);
                var folderMembers = new List<AddressableAssetEntry>();
                folder.GatherAllAssets(folderMembers, includeSelf: false, recurseAll: true, includeSubObjects: false);
                Assert.That(folderMembers.Single(entry => entry.guid == memberGuid).ParentEntry, Is.SameAs(folder));

                clearCache.Invoke(_settings, null);
                var actual = ResourceAddressablesAuthoring.FindEntryByGuid(_settings, memberGuid);
                Assert.That(actual, Is.Not.Null);
                Assert.That(actual.ParentEntry, Is.SameAs(expectedSource));
                Assert.That(actual.parentGroup, Is.SameAs(expectedSource.parentGroup));
                Assert.That(actual.address, Is.EqualTo(expectedAddress));

                var query = new ResourceWorkbenchQuery(_settings);
                var collapsed = Array.Empty<(AddressableAssetGroup Group, string Guid)>();
                var partial = query.FindRows(null, memberGuid.Substring(0, 8), null, collapsed);
                Assert.That(partial.Select(row => row.AssetGuid), Is.EqualTo(new[] { folder.guid, memberGuid }));
                Assert.That(partial[1].SourceGuid, Is.EqualTo(folder.guid));
                Assert.That(partial[1].CanEdit, Is.False);
                foreach (var term in new[] { memberGuid, memberPath })
                {
                    var matches = query.FindRows(null, term, null, collapsed);
                    Assert.That(matches.Select(row => row.AssetGuid), Does.Contain(expectedSource.guid));
                    var result = matches.Single(row => row.AssetGuid == memberGuid);
                    Assert.That(result.SourceGuid, Is.EqualTo(expectedSource.guid));
                    Assert.That(result.Group.Asset, Is.SameAs(expectedSource.parentGroup));
                    Assert.That(result.Address, Is.EqualTo(expectedAddress));
                    Assert.That(result.CanEdit, Is.False);
                }
                Assert.That(EditorUtility.IsDirty(group), Is.False);
                Assert.That(EditorUtility.IsDirty(folderGroup), Is.False);

                clearCache.Invoke(_settings, null);
                var official = _settings.FindAssetEntry(memberGuid, includeImplicit: true);
                Assert.That(official, Is.Not.Null);
                Assert.That(official.ParentEntry, Is.SameAs(expectedSource));
                Assert.That(official.parentGroup, Is.SameAs(actual.parentGroup));
                Assert.That(official.address, Is.EqualTo(actual.address));
            }
            finally
            {
                foreach (var (settings, denied) in migrationTargets)
                {
                    denyMigration.SetValue(settings, denied);
                }
            }
        }

        private static IEnumerable<AddressableAssetSettings> FindCollectionImportHandlers(System.Reflection.Assembly assembly)
        {
            // 1.29 向所有已注册的 Settings 分发导入事件，包括原生资产已删除的夹具。逐个应用各实例的拒绝策略。
            const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
            var postProcessor = assembly.GetType("UnityEditor.AddressableAssets.Settings.AddressablesAssetPostProcessor", throwOnError: true);
            var handler = postProcessor.GetProperty("OnPostProcess", BindingFlags.Static | BindingFlags.Public).GetValue(null);
            var handlerType = handler.GetType();
            var registered = (IDictionary)handlerType.GetField("m_SortedInvocationList", NonPublicInstance).GetValue(handler);
            var queued = (IEnumerable)handlerType.GetField("m_RegisterQueue", NonPublicInstance).GetValue(handler);
            var callbacks = registered.Values.Cast<Delegate>().SelectMany(callback => callback.GetInvocationList())
                .Concat(queued.Cast<ITuple>().Select(value => (Delegate)value[1]));
            var settings = new List<AddressableAssetSettings>();
            foreach (var callback in callbacks)
            {
                if (callback.Target is AddressableAssetSettings target &&
                    !settings.Any(registeredSettings => ReferenceEquals(registeredSettings, target)))
                {
                    settings.Add(target);
                }
            }
            return settings;
        }

        [Test]
        [Category(PackedContract)]
        public void CollectedRelativeAddressesAndLabelResolveInTheBuiltCatalog()
        {
            const string Label = "chapter-one";
            var group = Group("Collected text");
            _settings.AddLabel(Label);
            string folder = AssetDatabase.CreateFolder(_root, "Content");
            AssetDatabase.CreateFolder(_root + "/Content", "Nested");
            var first = WriteText("Content/Intro", "first");
            var second = WriteText("Content/Nested/Intro", "second");
            var result = ResourceEntryCollector.Collect(new[] { folder },
                ResourceEntryCollector.Mode.RecursiveAssets, ResourceEntryCollector.Filter.TextAsset);
            var draft = ResourceEntryEdits.Capture(_settings, result.Items.Select(item => item.Guid));
            var edit = new ResourceEntryEdits.Edit
            {
                TargetGroup = group,
                Addresses = result.NewAddresses(draft.Selection, ResourceEntryCollector.AddressRule.Relative,
                    keepExtension: false, prefix: "story/"),
                AddLabels = new[] { Label },
                SkipRegistered = true
            };
            Assert.That(draft.Apply(edit, draft.Preview(edit)), Is.EqualTo(2));
            SaveSettings();
            WithPackedLocator(BuildOfficialOracle(), locator =>
            {
                AssertLocations(locator, "story/Intro", typeof(TextAsset), first);
                AssertLocations(locator, "story/Nested/Intro", typeof(TextAsset), second);
                AssertLocations(locator, Label, typeof(TextAsset), first, second);
                AssertLocations(locator, "story/Intro.txt", typeof(TextAsset));
            });
        }

        [Test]
        [Category(PackedContract)]
        public void LocalCatalogReaderLoadsTheOfficialEncodingAndKeepsGlobalLocatorsUnchanged()
        {
            const string Address = "packed/reader/message";
            var entry = Add("local-reader", Address, Group("Local catalog reader"));
            SaveSettings();
            var build = BuildOfficialOracle();
            var runtime = JsonUtility.FromJson<ResourceManagerRuntimeData>(File.ReadAllText(build.OutputPath));
            var catalog = Path.Combine(Path.GetDirectoryName(build.OutputPath),
                Path.GetFileName(runtime.CatalogLocations.Single().InternalId));
            Assert.That(Path.GetExtension(catalog), Is.EqualTo(Path.GetExtension(ResourceContentCatalog.CatalogName)));
            var before = Addressables.ResourceLocators.ToArray();
            var data = ResourceContentCatalog.ReadCatalogData(catalog);
            Assert.That(data.ResourceProviderData, Is.Not.Empty);
            var local = ResourceContentCatalog.ReadLocal(catalog);
            AssertLocations(local.Locator, Address, typeof(TextAsset), entry.AssetPath);
            Assert.That(Addressables.ResourceLocators, Is.EqualTo(before));
        }

        [Test]
        [Category(PackedContract)]
        public void SharedBackgroundBecomesOneRealBundleOnlyAfterReviewedExtraction()
        {
            string evidence = NewPackingEvidence();
            string assets = _root + "/GameRes";
            Assert.That(AssetDatabase.CreateFolder(_root, "GameRes"), Is.Not.Empty);
            foreach (string child in new[] { "Login", "Shop", "Textures" })
            {
                Assert.That(AssetDatabase.CreateFolder(assets, child), Is.Not.Empty);
            }

            var panels = Group("UI_Panels");
            panels.GetSchema<BundledAssetGroupSchema>().BundleMode = PackingMode.PackSeparately;
            var shared = Group("UI_Shared");
            string path = assets + "/Textures/Background.png";
            var image = new Texture2D(256, 256, TextureFormat.RGBA32, false);
            try
            {
                image.SetPixels32(Enumerable.Range(0, 256 * 256)
                    .Select(i => new Color32((byte)i, (byte)(i / 256), 210, 255)).ToArray());
                image.Apply();
                File.WriteAllBytes(path, image.EncodeToPNG());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(image);
            }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(texture, out string guid, out long id), Is.True);
            var sources = new Dictionary<string, string>();
            foreach (var name in new[] { "Login", "Shop" })
            {
                var panel = new GameObject(name + "Panel", typeof(RectTransform), typeof(UnityEngine.UI.RawImage));
                try
                {
                    panel.GetComponent<UnityEngine.UI.RawImage>().texture = texture;
                    var file = $"{assets}/{name}/{panel.name}.prefab";
                    Assert.That(PrefabUtility.SaveAsPrefabAsset(panel, file), Is.Not.Null);
                    sources.Add(AssetDatabase.AssetPathToGUID(file), file);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(panel);
                }
            }

            var draft = ResourceEntryEdits.Capture(_settings, sources.Keys);
            var edit = new ResourceEntryEdits.Edit
            {
                TargetGroup = panels,
                UseFilenameForNewEntries = true,
                PreviewPacking = true
            };
            var preview = draft.Preview(edit);
            Assert.That(preview.Errors, Is.Empty);
            Assert.That(preview.Packing.Summary, Does.Contain("新增 2 份"));
            Assert.That(draft.Apply(edit, preview), Is.EqualTo(2));
            PrepareLocalPackingSettings();
            var originals = sources.Values.Append(path).SelectMany(file => new[] { file, file + ".meta" })
                .ToDictionary(file => file, ResourceDeliveryChecks.ReadArchiveHash);
            foreach (string file in originals.Keys)
            {
                File.Copy(file, Path.Combine(evidence, Path.GetFileName(file)));
            }
            Assert.That(_settings.FindAssetEntry(guid, true), Is.Null);
            var first = BuildPackingEvidence(evidence, "A",
                new
                {
                    preview.Packing.Summary,
                    guid,
                    id,
                    sources,
                    originals
                },
                (locator, analysis) => VerifyPanels(locator, analysis, null));
            var duplicate = first.Duplicates.Single(item => item.Guid == guid);
            Assert.That(first.ExtractionIssue(duplicate), Is.Null);
            Assert.That(duplicate.Path, Is.EqualTo(path));
            Assert.That(duplicate.Bundles.Count, Is.EqualTo(2));
            var part = duplicate.Objects.Single();
            Assert.That(part.LocalId, Is.EqualTo(id));
            Assert.That(part.ExtraBytes, Is.Positive);
            foreach (var bundle in duplicate.Bundles)
            {
                var asset = bundle.Data.Files.SelectMany(file => file.OtherAssets)
                    .Single(item => item.AssetGuid == guid);
                Assert.That(asset.ObjectCount, Is.EqualTo(1));
                Assert.That(part.ExtraBytes, Is.EqualTo(asset.SerializedSize + asset.StreamedSize));
                var panel = bundle.Assets.Single(item => !item.Implicit);
                Assert.That(sources[panel.Guid], Is.EqualTo(duplicate.Sources(bundle).Single().AssetPath));
            }

            var extraction = first.PrepareExtraction(_settings, new[] { duplicate });
            var review = extraction.Review(shared);
            Assert.That(review.Errors, Is.Empty);
            Assert.That(review.Packing.Summary, Does.Contain("新增 1 份"));
            Assert.That(shared.entries, Is.Empty);
            Assert.That(extraction.Apply(), Is.EqualTo(1));
            Assert.That(shared.GetAssetEntry(guid).address, Is.EqualTo(path));
            Undo.PerformUndo();
            Assert.That(_settings.FindAssetEntry(guid, true), Is.Null);
            Undo.PerformRedo();
            Assert.That(shared.GetAssetEntry(guid).address, Is.EqualTo(path));
            SaveSettings();
            var second = BuildPackingEvidence(evidence, "B",
                new
                {
                    review.Packing.Summary,
                    guid,
                    id,
                    sources,
                    originals
                },
                (locator, analysis) =>
                {
                    var common = analysis.Bundles.Single(bundle => bundle.Data.Group.Guid == shared.Guid);
                    Assert.That(common.Assets.Single(item => item.Guid == guid).Implicit, Is.False);
                    Assert.That(analysis.Bundles.Count(bundle => bundle.Assets.Any(item => item.Guid == guid)),
                        Is.EqualTo(1));
                    Assert.That(analysis.Duplicates.Any(item => item.Guid == guid), Is.False);
                    Assert.That(common.Dependents.Count, Is.EqualTo(2));
                    VerifyPanels(locator, analysis, common);
                });
            Assert.That(second.Digest, Is.Not.EqualTo(first.Digest));
            Assert.That(ResourceBuildLayoutReader.IsUnchanged(first.ReportPath, first.Digest), Is.True);
            Assert.That(first.Duplicates.Single(item => item.Guid == guid), Is.SameAs(duplicate));
            foreach (var (file, hash) in originals)
            {
                Assert.That(ResourceDeliveryChecks.ReadArchiveHash(file), Is.EqualTo(hash), file);
            }
            Undo.ClearUndo(shared);
            Undo.ClearUndo(panels);

            void VerifyPanels(IResourceLocator locator, ResourceBuildAnalysis analysis,
                ResourceBuildAnalysis.Bundle common)
            {
                var entries = analysis.Bundles.Where(bundle => bundle.Data.Group.Guid == panels.Guid).ToArray();
                Assert.That(entries.Length, Is.EqualTo(2));
                AssertLocations(locator, path, typeof(Texture2D),
                    common == null ? Array.Empty<string>() : new[] { path });

                // 内容构建可重载导入对象。跨构建核对持久身份，同一次读取则必须共享同一个实例。
                var current = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(current, out string currentGuid, out long currentId),
                    Is.True);
                Assert.That((currentGuid, currentId), Is.EqualTo((guid, id)));
                foreach (var (sourceGuid, file) in sources)
                {
                    var panel = AssetDatabase.LoadAssetAtPath<GameObject>(file);
                    Assert.That(panel.GetComponent<UnityEngine.UI.RawImage>().texture, Is.SameAs(current));
                    Assert.That(AssetDatabase.AssetPathToGUID(file), Is.EqualTo(sourceGuid));
                    var entry = entries.Single(bundle => bundle.Assets.Any(asset => asset.Guid == sourceGuid));
                    var address = Path.GetFileNameWithoutExtension(file);
                    AssertLocations(locator, address, typeof(GameObject), file);
                    var dependencies = ReadLocations(locator, address, typeof(GameObject)).Single().Dependencies
                        .Select(location => Path.GetFileName(location.InternalId)).ToArray();
                    Assert.That(dependencies, Does.Contain(Path.GetFileName(entry.Data.Name)));
                    if (common == null)
                    {
                        Assert.That(entry.Assets.Any(asset => asset.Implicit && asset.Guid == guid), Is.True);
                    }
                    else
                    {
                        Assert.That(entry.Dependencies, Does.Contain(common));
                        Assert.That(dependencies, Does.Contain(Path.GetFileName(common.Data.Name)));
                    }
                }
            }
        }

        [Test]
        [Category(PackedContract)]
        public void PackingPreviewMatchesRealFolderAndLabelPartitionsWithoutAssumingLabelOrder()
        {
            var together = Group("Together");
            var separate = Group("Separate");
            separate.GetSchema<BundledAssetGroupSchema>().BundleMode = PackingMode.PackSeparately;
            var labels = Group("Labels");
            labels.GetSchema<BundledAssetGroupSchema>().BundleMode = PackingMode.PackTogetherByLabel;
            var ambiguous = Group("Ambiguous");
            ambiguous.GetSchema<BundledAssetGroupSchema>().BundleMode = PackingMode.PackTogetherByLabel;
            foreach (var label in new[] { "A", "C", "AB", "BC", "Tier", "Own" })
            {
                _settings.AddLabel(label);
            }

            var paths = new Dictionary<string, string>();
            var previews = new Dictionary<string, string>();
            Register(together, "one", "新增 1 份");
            Register(together, "two", "合入已有包");
            Register(separate, "left", "新增 1 份");
            Register(separate, "right", "新增 1 份");
            Register(labels, "empty1", "新增 1 份");
            Register(labels, "empty2", "合入已有包");
            Register(labels, "peer", "新增 1 份", "Tier");
            string folder = AssetDatabase.CreateFolder(_root, "Folder");
            var member = WriteText("Folder/Member", "inherited");
            var owned = Add("Folder/Explicit", "exception", labels);
            owned.SetLabel("Own", true);
            paths.Add(owned.address, owned.AssetPath);
            PreviewAndAdd(labels, folder, "chapter", "合入已有包", "Tier");
            paths.Add("chapter/Member.txt", member);

            // 首项由官方接口按 C、A 依次添加。另一项由工作台按 A、C 登记，保存后读取实际枚举顺序。
            var reverse = Add("reverse", "reverse", ambiguous);
            reverse.SetLabel("C", true);
            reverse.SetLabel("A", true);
            paths.Add(reverse.address, reverse.AssetPath);
            Register(ambiguous, "forward", "顺序与拼接", "A", "C");
            Register(ambiguous, "ab-c", "顺序与拼接", "AB", "C");
            Register(ambiguous, "a-bc", "顺序与拼接", "A", "BC");
            PrepareLocalPackingSettings();
            var orders = ambiguous.entries.ToDictionary(entry => entry.address, entry => entry.labels.ToArray());
            Assert.That(orders["reverse"], Is.EquivalentTo(orders["forward"]));
            Assert.That(orders["ab-c"], Is.EquivalentTo(new[] { "AB", "C" }));
            Assert.That(orders["a-bc"], Is.EquivalentTo(new[] { "A", "BC" }));
            Assert.That(string.Concat(orders["ab-c"]), Is.EqualTo(string.Concat(orders["a-bc"])));

            BuildPackingEvidence(NewPackingEvidence(), "Labels", new
            {
                previews,
                paths,
                orders
            }, (locator, analysis) =>
            {
                var membership = paths.ToDictionary(pair => pair.Key, pair => analysis.Bundles.Single(bundle =>
                    bundle.Assets.Any(asset => !asset.Implicit && asset.Path == pair.Value)));
                foreach (var (key, file) in paths)
                {
                    AssertLocations(locator, key, typeof(TextAsset), file);
                    var bundles = ReadLocations(locator, key, typeof(TextAsset)).Single().Dependencies
                        .Select(location => Path.GetFileName(location.InternalId));
                    Assert.That(bundles, Does.Contain(Path.GetFileName(membership[key].Data.Name)), key);
                }
                AssertLocations(locator, "Tier", typeof(TextAsset), paths["peer"], member);
                AssertLocations(locator, "Own", typeof(TextAsset), owned.AssetPath);
                AssertLocations(locator, "A", typeof(TextAsset), paths["reverse"], paths["forward"], paths["a-bc"]);
                AssertLocations(locator, "C", typeof(TextAsset), paths["reverse"], paths["forward"], paths["ab-c"]);
                Assert.That(membership["one"], Is.SameAs(membership["two"]));
                Assert.That(membership["left"], Is.Not.SameAs(membership["right"]));
                Assert.That(membership["empty1"], Is.SameAs(membership["empty2"]));
                Assert.That(membership["peer"], Is.SameAs(membership["chapter/Member.txt"]));
                var units = new[] { membership["empty1"], membership["peer"], membership["exception"] };
                Assert.That(units.Distinct().Count(), Is.EqualTo(3));
                Assert.That(membership["ab-c"], Is.SameAs(membership["a-bc"]));
                Assert.That(membership["forward"], Is.Not.SameAs(membership["ab-c"]));
                Assert.That(membership["forward"] == membership["reverse"],
                    Is.EqualTo(orders["forward"].SequenceEqual(orders["reverse"])));
            });
            foreach (var group in new[] { together, separate, labels, ambiguous })
            {
                Undo.ClearUndo(group);
            }

            void Register(AddressableAssetGroup group, string address, string expected, params string[] tags)
            {
                var file = WriteText(address, address);
                paths.Add(address, file);
                PreviewAndAdd(group, AssetDatabase.AssetPathToGUID(file), address, expected, tags);
            }

            void PreviewAndAdd(AddressableAssetGroup group, string guid, string address, string expected,
                params string[] tags)
            {
                var draft = ResourceEntryEdits.Capture(_settings, new[] { guid });
                var edit = new ResourceEntryEdits.Edit
                {
                    TargetGroup = group,
                    PreviewPacking = true,
                    AddLabels = tags,
                    Addresses = new Dictionary<string, string> { [guid] = address }
                };
                var preview = draft.Preview(edit);
                Assert.That(preview.Errors, Is.Empty);
                Assert.That(preview.Packing.Summary, Does.Contain(expected), address);
                previews.Add(address, preview.Packing.Summary);
                Assert.That(draft.Apply(edit, preview), Is.EqualTo(1));
            }
        }

        private void PrepareLocalPackingSettings()
        {
            _settings.profileSettings.SetValue(_settings.activeProfileId, AddressableAssetSettings.kRemoteLoadPath,
                AddressableAssetProfileSettings.undefinedEntryValue);
            SaveSettings();
        }

        private static string NewPackingEvidence()
        {
            var output = Environment.GetEnvironmentVariable("YL_TEST_OUTPUT_ROOT");
            Assert.That(File.Exists(".yl-owner.json") && Directory.Exists(output) &&
                File.Exists(Path.Combine(output, ".yl-owner.json")), Is.True, "Use an isolated YL test run.");
            var directory = Path.Combine(output, "Packing-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Assert.That(Directory.Exists(directory), Is.False);
            return Directory.CreateDirectory(directory).FullName;
        }

        private ResourceBuildAnalysis BuildPackingEvidence(string root, string stage, object preview,
            Action<IResourceLocator, ResourceBuildAnalysis> verify)
        {
            string folder = Path.Combine(root, stage);
            Assert.That(Directory.Exists(folder), Is.False);
            Directory.CreateDirectory(folder);
            var generate = ProjectConfigData.GenerateBuildLayout;
            string[] before = null;
            ResourceBuildAnalysis analysis = null;
            try
            {
                ProjectConfigData.GenerateBuildLayout = true;
                // 两版报告都按秒命名。上一构建即使已移除列表记录，原文件也必须保留。
                Thread.Sleep(1050 - DateTime.Now.Millisecond);
                before = ResourceBuildLayoutReader.CaptureReports();
                var report = ResourceEditorOperations.BuildContent(_settings, Path.Combine(folder, "state.bin"));
                analysis = ResourceBuildLayoutReader.Associate(_settings, report, before, out var reason);
                Assert.That(analysis, Is.Not.Null, reason);
                Assert.That(analysis.IsLinked, Is.True);
                var layout = analysis.Layout;
                var runtime = JsonUtility.FromJson<ResourceManagerRuntimeData>(
                    File.ReadAllText(report.Result.OutputPath));
                var catalog = Path.Combine(Path.GetDirectoryName(report.Result.OutputPath),
                    Path.GetFileName(runtime.CatalogLocations.Single().InternalId));
                // 只归档本夹具新建的默认本地配置。不能把外部改动注入的自定义 Profile 值写入回执。
                var defaults = new[]
                {
                    "[UnityEditor.EditorUserBuildSettings.activeBuildTarget]",
                    AddressableAssetSettings.kLocalBuildPathValue,
                    AddressableAssetSettings.kLocalLoadPathValue,
                    AddressableAssetSettings.kRemoteBuildPathValue,
                    AddressableAssetProfileSettings.undefinedEntryValue
                };
                Assert.That(!layout.AddressablesEditorSettings.BuildRemoteCatalog &&
                    layout.AddressablesEditorSettings.ActiveProfile.Values.All(pair => defaults.Contains(pair.Value)),
                    Is.True, "Only the local fixture can be archived.");
                var archivedLayout = Path.Combine(folder, "layout.json");
                File.Copy(analysis.ReportPath, archivedLayout);
                Assert.That(ResourceBuildLayoutReader.IsUnchanged(archivedLayout, analysis.Digest), Is.True);
                File.Copy(catalog, Path.Combine(folder, Path.GetFileName(catalog)));
                File.Copy(report.Result.OutputPath, Path.Combine(folder, "settings.json"));

                foreach (var output in report.Result.AssetBundleBuildResults)
                {
                    var bundle = analysis.Bundles.Single(item => item.Data.InternalName == output.InternalBundleName &&
                        item.Data.Group.Guid == output.SourceAssetGroup.Guid);
                    var destination = Path.Combine(folder, Path.GetFileName(output.FilePath));
                    File.Copy(output.FilePath, destination);
                    Assert.That(bundle.Size, Is.EqualTo((ulong)new FileInfo(destination).Length));
                    Assert.That(bundle.Size, Is.Positive);
                }
                WithPackedLocator(report.Result, locator => verify(locator, analysis));

                var receipt = new
                {
                    stage,
                    layout.UnityVersion,
                    layout.PackageVersion,
                    layout.BuildResultHash,
                    layout.BuildScript,
                    report.SettingsGuid,
                    report.ProfileId,
                    layoutSha256 = analysis.Digest,
                    stateSha256 = ResourceDeliveryChecks.ReadArchiveHash(report.ContentStatePath),
                    catalogSha256 = ResourceDeliveryChecks.ReadArchiveHash(catalog),
                    preview,
                    totalBytes = analysis.Bundles.Sum(bundle => (long)bundle.Size.Value),
                    bundles = analysis.Bundles.Select(bundle => new
                    {
                        bundle.Data.Name,
                        bundle.GroupName,
                        bundle.Data.Group.PackingMode,
                        bundle.Size,
                        bundle.Data.Compression,
                        dependencies = bundle.Dependencies.Select(item => item.Data.Name),
                        assets = bundle.Assets.Select(item => new { item.Guid, item.Path, item.Implicit })
                    }),
                    duplicates = analysis.Duplicates.Select(item => new
                    {
                        item.Guid,
                        item.Path,
                        item.ExtraBytes,
                        sources = item.Bundles.SelectMany(item.Sources).Select(asset => asset.AssetPath),
                        objects = item.Objects.Select(part =>
                            new
                            {
                                part.LocalId,
                                part.SerializedSize,
                                part.StreamedSize,
                                part.ExtraBytes
                            })
                    })
                };
                using var stream = File.Open(Path.Combine(folder, "summary.json"), FileMode.CreateNew, FileAccess.Write);
                using var writer = new StreamWriter(stream);
                writer.Write(Newtonsoft.Json.JsonConvert.SerializeObject(receipt, Newtonsoft.Json.Formatting.Indented));
                return analysis;
            }
            finally
            {
                ProjectConfigData.GenerateBuildLayout = generate;
                RemoveLinkedReport(before, analysis);
            }
        }

        private AddressablesPlayerBuildResult BuildOfficialOracle()
        {
            Assert.That(AddressableAssetSettingsDefaultObject.Settings, Is.SameAs(_settings));
#if YL_ADDRESSABLES_5
            Assert.That(_settings.ActivePlayerDataBuilder, Is.InstanceOf<BuildScriptSchemaDriven>());
#else
            Assert.That(_settings.ActivePlayerDataBuilder, Is.InstanceOf<BuildScriptPackedMode>());
#endif
            // The reference artifact must exist even when YL correctly refuses this configuration.
            AddressableAssetSettings.BuildPlayerContent(out var result);
            Assert.That(result, Is.Not.Null);
            Assert.That(result.Error, Is.Null.Or.Empty);
            Assert.That(File.Exists(result.OutputPath), Is.True, result.OutputPath);
            return result;
        }

        private static void WithPackedLocator(AddressablesPlayerBuildResult result, Action<IResourceLocator> inspect)
        {
            var version = PackedPackageVersion();
#if ENABLE_BINARY_CATALOG
            const bool IsBinaryCatalogEnabled = true;
#else
            const bool IsBinaryCatalogEnabled = false;
#endif
#if ENABLE_JSON_CATALOG
            const bool IsJsonCatalogEnabled = true;
#else
            const bool IsJsonCatalogEnabled = false;
#endif
#if YL_ADDRESSABLES_5
            const bool IsBinary = true;
#else
            const bool IsBinary = IsBinaryCatalogEnabled;
#endif
            var runtime = JsonUtility.FromJson<ResourceManagerRuntimeData>(File.ReadAllText(result.OutputPath));
            var catalog = Path.Combine(Path.GetDirectoryName(result.OutputPath), Path.GetFileName(runtime.CatalogLocations.Single().InternalId));
            Debug.Log($"[PackedContract] Addressables {version}, ENABLE_BINARY_CATALOG={IsBinaryCatalogEnabled}, " +
                $"ENABLE_JSON_CATALOG={IsJsonCatalogEnabled}, runtime catalog={catalog}");
            Assert.That(Path.GetExtension(catalog), Is.EqualTo(IsBinary ? ".bin" : ".json"));
            Assert.That(File.Exists(catalog), Is.True, catalog);
            Assert.That(File.ReadAllText(catalog).TrimStart().StartsWith("{", StringComparison.Ordinal), Is.EqualTo(!IsBinary), catalog);
            using var manager = new ResourceManager();
#if YL_ADDRESSABLES_5
            var provider = new BinaryCatalogProvider(manager) { DisableCatalogUpdateOnStart = true };
            var catalogType = typeof(BinaryContentCatalogData);
            var payloadType = typeof(BinaryDataProvider).Assembly.GetType(
                "UnityEngine.ResourceManagement.ResourceProviders.BinaryAssetProvider`1", throwOnError: true)
                .MakeGenericType(catalogType.GetNestedType("Serializer", BindingFlags.NonPublic));
            manager.ResourceProviders.Add((IResourceProvider)Activator.CreateInstance(payloadType));
            manager.ResourceProviders.Add(provider);
            var load = manager.ProvideResource<BinaryContentCatalogData>(new ResourceLocationBase(catalog, catalog, provider.ProviderId, catalogType));
#else
            var provider = new ContentCatalogProvider(manager) { DisableCatalogUpdateOnStart = true };
            manager.ResourceProviders.Add(new JsonAssetProvider());
            var catalogType = typeof(ContentCatalogData);
            manager.ResourceProviders.Add(provider);
            var load = manager.ProvideResource<ContentCatalogData>(new ResourceLocationBase(catalog, catalog, provider.ProviderId, catalogType));
#endif
            try
            {
                var data = load.WaitForCompletion();
                Assert.That(load.Status, Is.EqualTo(AsyncOperationStatus.Succeeded), load.OperationException?.ToString());
                var create = catalogType.GetMethod("CreateCustomLocator", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(create, Is.Not.Null, "The official ContentCatalogData locator factory is missing.");
                var parameters = create.GetParameters();
                var signature = parameters.Select(parameter => parameter.ParameterType).ToArray();
                Assert.That(signature.SequenceEqual(new[] { typeof(string), typeof(string) }) ||
                    signature.SequenceEqual(new[] { typeof(string), typeof(string), typeof(int) }), Is.True,
                    "Unexpected locator factory signature: " + create);
                foreach (var parameter in parameters.Skip(1))
                {
                    Assert.That(parameter.HasDefaultValue, Is.True, $"Unexpected mandatory locator factory parameter: {parameter} in {create}");
                }
                var args = parameters.Select(_ => (object)Type.Missing).ToArray();
                args[0] = "PackedContract";
                inspect((IResourceLocator)create.Invoke(data, args));
            }
            finally
            {
                load.Release();
            }
        }

        private static (IResourceLocation[] texture, IResourceLocation[] sprite, IResourceLocation[] broad) QuerySpriteLocations(IResourceLocator locator, object key)
        {
            var texture = ReadLocations(locator, key, typeof(Texture2D));
            var sprite = ReadLocations(locator, key, typeof(Sprite));
            var broad = ReadLocations(locator, key, typeof(UnityEngine.Object));
            Debug.Log($"[PackedContract] single PNG key '{key}': Texture2D=[{string.Join(", ", texture.Select(LocationDescription))}], " +
                $"Sprite=[{string.Join(", ", sprite.Select(LocationDescription))}], Object=[{string.Join(", ", broad.Select(LocationDescription))}]");
            return (texture, sprite, broad);
        }

        private static void AssertSpriteLocations(object key, (IResourceLocation[] texture, IResourceLocation[] sprite, IResourceLocation[] broad) locations)
        {
            var (texture, sprite, broad) = locations;
            CollectionAssert.AreEqual(new[] { typeof(Texture2D) }, texture.Select(location => location.ResourceType), key.ToString());
            CollectionAssert.AreEqual(new[] { typeof(Sprite) }, sprite.Select(location => location.ResourceType), key.ToString());
            CollectionAssert.AreEquivalent(new[] { typeof(Texture2D), typeof(Sprite) }, broad.Select(location => location.ResourceType), key.ToString());
            Assert.That(broad, Has.Length.EqualTo(DistinctReferences(broad).Count()), key.ToString());
            CollectionAssert.AreEquivalent(texture.Concat(sprite).Select(LocationDescription), broad.Select(LocationDescription), key.ToString());
        }

        private static void CheckTextKey(IResourceLocator locator, string key, bool builtin, AddressableAssetEntry bundle = null)
        {
            const string BuiltInProvider = "UnityEngine.ResourceManagement.ResourceProviders.LegacyResourcesProvider";
            var locations = ReadLocations(locator, key, typeof(UnityEngine.Object));
            var typed = ReadLocations(locator, key, typeof(TextAsset));
            var expected = new List<(string, string)>();
            if (builtin)
            {
                expected.Add((BuiltInProvider, key));
            }
            if (bundle != null)
            {
                expected.Add((typeof(BundledAssetProvider).FullName, bundle.AssetPath));
            }
            Debug.Log($"[PackedContract] Resources key '{key}': Object=[{string.Join(", ", locations.Select(LocationDescription))}]");
            Assert.That(locations, Has.Length.EqualTo(expected.Count), key);
            Assert.That(locations, Has.Length.EqualTo(DistinctReferences(locations).Count()), key);
            Assert.That(locations.All(location => location.ResourceType == typeof(TextAsset)), Is.True, key);
            CollectionAssert.AreEquivalent(expected, locations.Select(location => (location.ProviderId, location.InternalId)), key);
            CollectionAssert.AreEquivalent(locations.Select(LocationDescription), typed.Select(LocationDescription), key);
        }

        private static IResourceLocation[] ReadLocations(IResourceLocator locator, object key, Type type) =>
            locator.Locate(key, type, out var locations) ? locations.ToArray() : Array.Empty<IResourceLocation>();

        private static IEnumerable<IResourceLocation> DistinctReferences(IList<IResourceLocation> locations) =>
            locations.Where((location, index) => !locations.Take(index).Any(other => ReferenceEquals(other, location)));

        private static string LocationDescription(IResourceLocation location) =>
            $"{location.ResourceType.FullName} | {location.ProviderId} | {location.InternalId}";

        private static void AssertSceneKeyLocations(IResourceLocator locator, object key, Type type, params string[] expectedIds)
        {
            var query = $"{type.Name} at '{key}'";
            IList<IResourceLocation> locations = null;
            var found = false;
            Assert.DoesNotThrow(() => found = locator.Locate(key, type, out locations), query);
            Assert.That(found, Is.EqualTo(expectedIds.Length != 0), query);
            if (!found)
            {
                return;
            }
            Assert.That(locations, Is.Not.Null, query);
            Debug.Log($"[PackedContract] {query}: [{string.Join(", ", locations.Select(LocationDescription))}]");
            Assert.That(locations.All(location => type.IsAssignableFrom(location.ResourceType)), Is.True, query);
            Assert.That(DistinctReferences(locations).Count(), Is.EqualTo(locations.Count), query);
            CollectionAssert.AreEquivalent(expectedIds, locations.Select(location => location.InternalId), query);
        }

        private static (string, string, string, string) EntryMetadata(AddressableAssetEntry entry) =>
            (entry.guid, entry.address, entry.AssetPath, string.Join(",", entry.labels.OrderBy(label => label, StringComparer.Ordinal)));

        private static string CaptureInvalidOperation(Action action)
        {
            try
            {
                action();
                return "<did not refuse>";
            }
            catch (InvalidOperationException error)
            {
                return error.Message;
            }
        }

        private void AssertPublicationRejected(params string[] details)
        {
            var archive = _root + "/unwritten.bin";
            var generated = _root + "/References";
            var errors = string.Join("\n", ResourceAddressablesAuthoring.Validate(_settings));
            var generation = Assert.Throws<InvalidOperationException>(() => ResourceCodeGenerator.GenerateReferences(_settings, generated));
            var build = Assert.Throws<InvalidOperationException>(() => ResourceEditorOperations.BuildContent(_settings, archive));
            foreach (var detail in details)
            {
                Assert.That(errors, Does.Contain(detail));
                Assert.That(generation.Message, Does.Contain(detail));
                Assert.That(build.Message, Does.Contain(detail));
            }
            Assert.That(Directory.Exists(generated) || File.Exists(archive), Is.False);
        }

        private static void AssertLocations(IResourceLocator locator, object key, Type type, params string[] paths)
        {
            var found = locator.Locate(key, type, out var locations);
            Assert.That(found, Is.EqualTo(paths.Length != 0), key.ToString());
            if (found)
            {
                Assert.That(locations.All(location => type.IsAssignableFrom(location.ResourceType)), Is.True);
                var distinct = DistinctReferences(locations);
                CollectionAssert.AreEquivalent(paths, distinct.Select(location => location.InternalId), key.ToString());
                if (paths.Length == 1)
                {
                    Assert.That(YLFramework.Resource.ResourceSystem.HasOneDistinctLocation(locations), Is.True, key.ToString());
                }
            }
        }

        private AddressableAssetGroup Group(string name)
        {
            var group = _settings.CreateGroup(name, false, false, false, null, typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema));
            var schema = group.GetSchema<BundledAssetGroupSchema>();
            schema.BuildPath.SetVariableByName(_settings, AddressableAssetSettings.kLocalBuildPath);
            schema.LoadPath.SetVariableByName(_settings, AddressableAssetSettings.kLocalLoadPath);
            schema.InternalIdNamingMode = BundledAssetGroupSchema.AssetNamingMode.FullPath;
            return group;
        }

        private AddressableAssetEntry Add(string file, string address, AddressableAssetGroup group = null)
        {
            var path = WriteText(file, file);
            var entry = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(path), group ?? _settings.DefaultGroup);
            entry.SetAddress(address);
            return entry;
        }

        private string WriteText(string file, string text)
        {
            var path = _root + "/" + file + ".txt";
            File.WriteAllText(path, text);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            return path;
        }

        private sealed class SceneKeyAssets
        {
            public bool EmitsBuiltInScenes;
            public string ScenePath;
            public string CrossPath;
            public string DisabledPath;
            public AddressableAssetEntry Bundled;
            public AddressableAssetEntry Text;
            public AddressableAssetEntry Peer;
            public string SceneKey => Path.GetFileNameWithoutExtension(ScenePath);
            public string CrossKey => Path.GetFileNameWithoutExtension(CrossPath);
            public string DisabledKey => Path.GetFileNameWithoutExtension(DisabledPath);
        }

        private void WithSceneKeys(bool includeScenes, SharedSceneKeys shared, Action<SceneKeyAssets> inspect)
        {
            Assert.That(Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).Where(scene => scene.isDirty),
                Is.Empty, "The packed scene test does not save or close pre-existing scenes.");
            var legacy = PackedPackageVersion() == "1.29.0";
            var builtinGroup = _settings.groups.SingleOrDefault(group => group && group.GetSchema<PlayerDataGroupSchema>());
            Assert.That(builtinGroup != null, Is.EqualTo(legacy));
            if (builtinGroup)
            {
                var schema = builtinGroup.GetSchema<PlayerDataGroupSchema>();
                schema.IncludeBuildSettingsScenes = includeScenes;
                schema.IncludeResourcesFolders = false;
            }

            var prefix = Path.GetFileName(_root) + "-";
            var assets = new SceneKeyAssets
            {
                EmitsBuiltInScenes = legacy && includeScenes,
                ScenePath = CopySceneFixture(prefix + "scene"),
                CrossPath = CopySceneFixture(prefix + "cross-domain"),
                DisabledPath = CopySceneFixture(prefix + "disabled-scene")
            };
            var bundledPath = CopySceneFixture("bundled-scene");
            assets.Bundled = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(bundledPath), Group("Packed scenes"));
            assets.Bundled.SetAddress(shared.HasFlag(SharedSceneKeys.BundledScene) ? assets.SceneKey : "packed/distinct-scene");
            assets.Text = Add("cross-domain", shared.HasFlag(SharedSceneKeys.BundledText) ? assets.CrossKey : "packed/distinct-text");
            assets.Peer = Add("label-peer", "packed/scene-label-peer");
            _settings.DefaultGroup.GetSchema<BundledAssetGroupSchema>().InternalIdNamingMode = BundledAssetGroupSchema.AssetNamingMode.FullPath;
            assets.Bundled.SetLabel(SceneLabel, true, true);
            assets.Text.SetLabel(SceneLabel, true);
            assets.Peer.SetLabel(SceneLabel, true);

            var oldScenes = EditorBuildSettings.scenes;
            try
            {
                EditorBuildSettings.scenes = oldScenes.Append(new EditorBuildSettingsScene(assets.ScenePath, true))
                    .Append(new EditorBuildSettingsScene(assets.CrossPath, true)).Append(new EditorBuildSettingsScene(assets.DisabledPath, false)).ToArray();
                SaveSettings();
                inspect(assets);
            }
            finally
            {
                EditorBuildSettings.scenes = oldScenes;
            }
        }

        private string CopySceneFixture(string name)
        {
            const string SceneTemplate = "Assets/Tests/YLFramework/Fixtures/CommonSystem/Scenes/CommonNeutral.unity";
            var path = _root + "/" + name + ".unity";
            // A fresh batch host can have an untitled scene. Copy the asset without opening or saving any scene.
            Assert.That(AssetDatabase.CopyAsset(SceneTemplate, path), Is.True, path);
            return path;
        }

        private AddressableAssetEntry AddPrefab(string address)
        {
            var path = _root + "/OtherType.prefab";
            var prefab = new GameObject("other typed location");
            try
            {
                Assert.That(PrefabUtility.SaveAsPrefabAsset(prefab, path), Is.Not.Null);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(prefab);
            }
            var entry = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(path), _settings.DefaultGroup);
            entry.SetAddress(address);
            return entry;
        }

        private void SaveSettings()
        {
            EditorUtility.SetDirty(_settings);
            AssetDatabase.SaveAssetIfDirty(_settings);
            foreach (var group in _settings.groups)
            {
                if (group)
                {
                    AssetDatabase.SaveAssetIfDirty(group);
                    foreach (var schema in group.Schemas.Where(schema => schema))
                    {
                        AssetDatabase.SaveAssetIfDirty(schema);
                    }
                }
            }
        }
    }
}
