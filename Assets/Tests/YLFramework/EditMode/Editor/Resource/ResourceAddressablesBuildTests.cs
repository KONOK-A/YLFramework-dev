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
using UnityEditor.AddressableAssets.Build.Layout;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.Compilation;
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
                Assert.That(error.Message, Does.Contain("official default Addressables settings"));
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
                var second = ResourceEditorOperations.BuildContent(_settings, Path.Combine(secondArchive, "addressables_content_state.bin"));
                var secondSettings = File.ReadAllBytes(second.Result.OutputPath);
                Assert.That(second.Result.OutputPath, Is.EqualTo(first.Result.OutputPath));
                CollectionAssert.AreNotEqual(firstCatalog, File.ReadAllBytes(catalogPath));

                Assert.Throws<InvalidDataException>(() => ResourceContentUpdateAuthoring.PrepareBaseline(_settings, first));
                Assert.That(Directory.GetFiles(firstArchive), Is.EqualTo(new[] { first.ContentStatePath }));
                CollectionAssert.AreEqual(firstState, File.ReadAllBytes(first.ContentStatePath));
                CollectionAssert.AreEqual(secondSettings, File.ReadAllBytes(second.Result.OutputPath));

                var baseline = ResourceContentUpdateAuthoring.PrepareBaseline(_settings, second);
                Assert.That(ResourceContentUpdateAuthoring.ReadBaseline(baseline.ReceiptPath).ContentStateSha256,
                    Is.EqualTo(baseline.ContentStateSha256));
                CollectionAssert.AreEqual(File.ReadAllBytes(catalogPath), File.ReadAllBytes(baseline.CatalogPath));
            }
            finally
            {
                if (Directory.Exists(scratch))
                    Directory.Delete(scratch, true);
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
                const string buildVariable = "ContentTest.RemoteBuild";
                const string loadVariable = "ContentTest.RemoteLoad";
                _settings.profileSettings.CreateValue(buildVariable, remoteA.Replace('\\', '/'));
                _settings.profileSettings.CreateValue(loadVariable, downloadRoot.AbsoluteUri.TrimEnd('/'));
                _settings.RemoteCatalogBuildPath.SetVariableByName(_settings, buildVariable);
                _settings.RemoteCatalogLoadPath.SetVariableByName(_settings, loadVariable);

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
                _settings.profileSettings.SetValue(_settings.activeProfileId, buildVariable, remoteB.Replace('\\', '/'));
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
            var leaf = version == "1.25.0" ? "catalog.json" : "catalog.bin";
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
                typeof(ContentCatalogProvider), typeof(ContentCatalogData), new[] { remoteKey, cacheKey })
            {
                Data = new ProviderLoadRequestOptions { IgnoreFailures = true }
            });
            if (addUnexpectedLocation)
            {
                runtime.CatalogLocations.Add(new ResourceLocationData(new[] { "OtherCatalog" },
                    runtimePath + "/other.json", typeof(ContentCatalogProvider), typeof(ContentCatalogData)));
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
                Assert.That(failure.Message, Does.Contain("Explicitly save"));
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
            const string package = "Packages/com.kano.ylframework/Editor/Systems/Resource/";
            foreach (var file in new[] { "ResourceEditorOperations.cs", "ResourceAddressablesAuthoring.cs", "Build/ResourcePathValidation.cs",
                "Build/ResourceAtlasGenerator.cs", "CodeGeneration/ResourceCodeGenerator.cs", "CodeGeneration/ResourceReferenceOutput.cs",
                "Workbench/ResourceWorkbenchAssetsMenu.cs", "Workbench/ResourceWorkbenchWindow.cs" })
            {
                var asset = package + file;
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
        [Category("YL.Resource.Addressables.ContentBuild")]
        [Category(PackedContract)]
        public void FullBuildArchivesTheActualOfficialContentState()
        {
            Add("content", "demo/text/content");
            SaveSettings();
            var path = Path.Combine(Path.GetTempPath(), "kilo", "YLContentState-" + Guid.NewGuid().ToString("N") + ".bin");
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
            const string mixedLabel = "mixed-types";
            main.SetLabel(mixedLabel, true, true);
            typed.SetLabel(mixedLabel, true);
            SaveSettings();
            var before = Directory.GetFiles(_root, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
            var authoringAssets = _settings.groups.Where(group => group).SelectMany(group => group.Schemas.Cast<UnityEngine.Object>().Append(group))
                .Append(_settings).Where(asset => asset).ToArray();
            var dirtyBefore = authoringAssets.Select(EditorUtility.IsDirty).ToArray();

            Assert.That(ResourceAddressablesAuthoring.Validate(_settings), Is.Empty);
            var source = ResourceCodeGenerator.GenerateSource(_settings, "BuildTest.ResourceNames");
            foreach (var key in new[] { main.address, peer.address, hiddenGuid.address, hiddenLabel.address, typed.address,
                "packed/folder/child.txt", "shared-pack", "folder-pack", mixedLabel })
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
                AssertLocations(locator, mixedLabel, typeof(UnityEngine.Object), main.AssetPath, prefabPath);
                AssertLocations(locator, mixedLabel, typeof(GameObject), prefabPath);
                AssertLocations(locator, mixedLabel, typeof(TextAsset), main.AssetPath);
                AssertLocations(locator, peer.address, typeof(TextAsset), peer.AssetPath);
                AssertLocations(locator, "shared-pack", typeof(TextAsset), main.AssetPath, peer.AssetPath);
                AssertLocations(locator, "folder-pack", typeof(TextAsset), childPath);
                AssertLocations(locator, "packed/folder/child.txt", typeof(TextAsset), childPath);
                AssertLocations(locator, new AssetReference(hiddenAddress.guid).RuntimeKey, typeof(TextAsset), hiddenAddress.AssetPath);
                AssertLocations(locator, hiddenGuid.address, typeof(TextAsset), hiddenGuid.AssetPath);
                AssertLocations(locator, hiddenLabel.address, typeof(TextAsset), hiddenLabel.AssetPath);
                foreach (var absent in new[] { hiddenAddress.address, hiddenGuid.guid, "excluded-label", "unassigned-pack",
                    excludedEntry.address, excludedEntry.guid, "packed/no-schema", folder.address })
                {
                    AssertLocations(locator, absent, typeof(TextAsset));
                }
            });
        }

        [Test]
        [Category(PackedContract)]
        public void SingleSpritePngPublishesTypedLocationsForTheSameAddressAndGuid()
        {
            const string address = "packed/single-sprite";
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
            entry.SetAddress(address);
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
                var byAddress = QuerySpriteLocations(locator, address);
                var byGuid = QuerySpriteLocations(locator, guidKey);
                AssertSpriteLocations(address, byAddress);
                AssertSpriteLocations(guidKey, byGuid);
                CollectionAssert.AreEquivalent(byAddress.broad.Select(LocationDescription), byGuid.broad.Select(LocationDescription));
            });

            Assert.That(ResourceAddressablesAuthoring.Validate(_settings), Is.Empty);
            StringAssert.Contains("\"" + address + "\"", ResourceCodeGenerator.GenerateSource(_settings, "BuildTest.ResourceNames"));
            Assert.DoesNotThrow(() => ResourceEditorOperations.ValidateBuild(_settings));
        }

        [TestCase(true, true)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [Category(PackedContract)]
        public void OnlyEmittedBuiltInResourcesKeysCanConflictWithBundles(bool includeResources, bool overlap)
        {
            var version = PackedPackageVersion();
            var legacy = version == "1.25.0";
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
                Assert.That(builtIn, Is.Null, "2.10.3 does not create the legacy pseudo-group.");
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

            // Addressables 1.25 strips Assets/ and the .unity extension for Build Settings scene locations.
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
            if (version != "1.25.0" && version != "2.10.3")
            {
                Assert.Ignore("Packed contract is characterized only for Addressables 1.25.0 and 2.10.3; installed: " + version);
            }
            return version;
        }

        [Test]
        [Category(PackedContract)]
        public void WorkbenchGroupPoliciesDeterminePackedKeysBundlePartitionsAndCompression()
        {
            const string paired = "workbench-policy-paired";
            const string single = "workbench-policy-single";
            const string suppressed = "workbench-policy-hidden-label";
            const string excludedLabel = "workbench-policy-excluded";

            var byLabel = Group("Workbench grouped by labels");
            var first = Add("policy-label-first", "policy/label-first", byLabel);
            var second = Add("policy-label-second", "policy/label-second", byLabel);
            var third = Add("policy-label-third", "policy/label-third", byLabel);
            first.SetLabel(paired, true, true);
            second.SetLabel(paired, true);
            third.SetLabel(single, true, true);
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
            fourth.SetLabel(suppressed, true, true);
            fifth.SetLabel(suppressed, true);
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
            excludedEntry.SetLabel(excludedLabel, true, true);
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
                    AssertLocations(locator, paired, typeof(TextAsset), first.AssetPath, second.AssetPath);
                    AssertLocations(locator, single, typeof(TextAsset), third.AssetPath);
                    foreach (var entry in new[] { fourth, fifth })
                    {
                        AssertLocations(locator, entry.address, typeof(TextAsset), entry.AssetPath);
                        AssertLocations(locator, new AssetReference(entry.guid).RuntimeKey, typeof(TextAsset));
                    }
                    AssertLocations(locator, suppressed, typeof(TextAsset));
                    AssertLocations(locator, excludedEntry.address, typeof(TextAsset));
                    AssertLocations(locator, new AssetReference(excludedEntry.guid).RuntimeKey, typeof(TextAsset));
                    AssertLocations(locator, excludedLabel, typeof(TextAsset));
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
            const string publishedAddress = "packed/collection/member";
            const string containerAddress = "packed/collection/container";
            const string memberLabel = "workbench-member";
            const string containerLabel = "workbench-container";
            const string overriddenAddress = "packed/collection/explicit";
            const string suppressedAddress = "packed/collection/suppressed";
            var group = Group("Workbench collection source");
            var excluded = Group("Workbench collection excluded");
            excluded.GetSchema<BundledAssetGroupSchema>().IncludeInBuild = false;
            const string overlapFolder = "CollectionOverlap";
            AssetDatabase.CreateFolder(_root, overlapFolder);
            var memberPath = WriteText(overlapFolder + "/collection-member", "official published member");
            var memberGuid = AssetDatabase.AssetPathToGUID(memberPath);
            var candidate = Add("collection-candidate", "packed/collection/candidate", group);
            var overridden = Add("collection-overridden", overriddenAddress, group);
            _settings.AddLabel(memberLabel, postEvent: false);
            _settings.AddLabel(containerLabel, postEvent: false);

            var assembly = typeof(AddressableAssetEntry).Assembly;
            const BindingFlags nonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
            var collectionType = assembly.GetType("UnityEditor.AddressableAssets.Settings.AddressableAssetEntryCollection");
            Assert.That(collectionType != null, Is.EqualTo(PackedPackageVersion() == "1.25.0"));
            var denyMigration = typeof(AddressableAssetSettings).GetProperty("DenyEntryCollectionPermission", nonPublicInstance);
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
                    var collection = ScriptableObject.CreateInstance(collectionType);
                    var entries = (IList<AddressableAssetEntry>)collectionType.GetProperty("Entries").GetValue(collection);
                    var constructor = typeof(AddressableAssetEntry).GetConstructor(nonPublicInstance, null,
                        new[] { typeof(string), typeof(string), typeof(AddressableAssetGroup), typeof(bool) }, null);
                    Assert.That(constructor, Is.Not.Null);
                    var member = (AddressableAssetEntry)constructor.Invoke(new object[] { memberGuid, publishedAddress, null, false });
                    member.SetLabel(memberLabel, true, postEvent: false);
                    entries.Add(member);
                    entries.Add((AddressableAssetEntry)constructor.Invoke(new object[] { overridden.guid, suppressedAddress, null, false }));
                    var path = _root + "/EntryCollection.asset";
                    AssetDatabase.CreateAsset(collection, path);
                    source = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(path), group, postEvent: false);
                    source.SetAddress(containerAddress, postEvent: false);
                    Assert.That(group.GetAssetEntry(memberGuid), Is.Null, "The member must remain implicit.");
                }
                else
                {
                    source = _settings.CreateOrMoveEntry(memberGuid, group, postEvent: false);
                    source.SetAddress(publishedAddress, postEvent: false);
                    source.SetLabel(memberLabel, true, postEvent: false);
                }
                source.SetLabel(containerLabel, true, postEvent: false);

                var candidateGuid = candidate.guid;
                var sourceGuid = source.guid;
                var beforeAddress = candidate.address;
                var rename = new ResourceEntryEdits.Edit
                {
                    Addresses = new Dictionary<string, string> { [candidateGuid] = publishedAddress }
                };
                SaveSettings();
                var sourceBytes = File.ReadAllBytes(source.AssetPath);
                var groupPath = AssetDatabase.GetAssetPath(group);
                var groupBytes = File.ReadAllBytes(groupPath);
                var blocked = ResourceEntryEdits.Capture(_settings, new[] { candidateGuid });
                var diagnostic = blocked.Preview(rename).Errors.Single();
                Assert.That(diagnostic, Does.Contain(publishedAddress).And.Contain(memberPath).And.Contain(candidate.AssetPath));
                Assert.Throws<InvalidOperationException>(() => blocked.Apply(rename));
                Assert.That(_settings.FindAssetEntry(candidateGuid).address, Is.EqualTo(beforeAddress));

                var published = ResourceAddressablesAuthoring.Inspect(_settings, validateStartup: true);
                Assert.That(published.Errors, Is.Empty);
                Assert.That(published.Addresses, Does.Contain(publishedAddress));
                Assert.That(published.Addresses, Does.Not.Contain(containerAddress));
                Assert.That(published.Addresses, Does.Not.Contain(suppressedAddress));
                Assert.That(published.Labels, Does.Contain(memberLabel).And.Contain(containerLabel));
                foreach (var foundMember in new[]
                {
                    ResourceAddressablesAuthoring.FindUniqueEntry(_settings, publishedAddress),
                    ResourceAddressablesAuthoring.FindEntryByGuid(_settings, memberGuid)
                })
                {
                    Assert.That(foundMember, Is.Not.Null);
                    Assert.That(foundMember.guid, Is.EqualTo(memberGuid));
                    Assert.That(foundMember.address, Is.EqualTo(publishedAddress));
                    Assert.That(foundMember.parentGroup, Is.SameAs(group));
                    Assert.That(foundMember.labels, Does.Contain(memberLabel).And.Contain(containerLabel));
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

                candidate.SetAddress(publishedAddress, postEvent: false);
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
                Assert.That(moveBackDraft.Preview(moveBack).Errors.Single(), Does.Contain(publishedAddress).And.Contain(memberPath));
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
                    AssertLocations(locator, publishedAddress, typeof(TextAsset), memberPath);
                    AssertLocations(locator, memberGuid, typeof(TextAsset), memberPath);
                    AssertLocations(locator, memberLabel, typeof(TextAsset), memberPath);
                    AssertLocations(locator, containerLabel, typeof(TextAsset), memberPath);
                    AssertLocations(locator, containerAddress, typeof(ScriptableObject));
                    AssertLocations(locator, suppressedAddress, typeof(TextAsset));
                    AssertLocations(locator, overriddenAddress, typeof(TextAsset), overridden.AssetPath);
                });

                // Introduce a separate explicit folder after verifying the catalog produced above.
                var folderGroup = Group("Workbench overlapping folder");
                var folder = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(_root + "/" + overlapFolder),
                    folderGroup, postEvent: false);
                folder.SetAddress("packed/overlapping-folder", postEvent: false);
                var expectedSource = source;
                var expectedAddress = publishedAddress;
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
                var clearCache = typeof(AddressableAssetSettings).GetMethod("ClearFindAssetEntryCache", nonPublicInstance);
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
            // In 1.25 every registered Settings instance gets the same import, even fixtures whose native asset was deleted.
            // Apply each instance's own refusal policy while exercising the real import path.
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
            var postProcessor = assembly.GetType("UnityEditor.AddressableAssets.Settings.AddressablesAssetPostProcessor", throwOnError: true);
            var handler = postProcessor.GetProperty("OnPostProcess", BindingFlags.Static | BindingFlags.Public).GetValue(null);
            var handlerType = handler.GetType();
            var registered = (IDictionary)handlerType.GetField("m_SortedInvocationList", instance).GetValue(handler);
            var queued = (IEnumerable)handlerType.GetField("m_RegisterQueue", instance).GetValue(handler);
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

        private AddressablesPlayerBuildResult BuildOfficialOracle()
        {
            Assert.That(AddressableAssetSettingsDefaultObject.Settings, Is.SameAs(_settings));
            Assert.That(_settings.ActivePlayerDataBuilder, Is.InstanceOf<UnityEditor.AddressableAssets.Build.DataBuilders.BuildScriptPackedMode>());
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
            const bool enableBinaryCatalog = true;
#else
            const bool enableBinaryCatalog = false;
#endif
#if ENABLE_JSON_CATALOG
            const bool enableJsonCatalog = true;
#else
            const bool enableJsonCatalog = false;
#endif
            var binary = version == "1.25.0" ? enableBinaryCatalog : !enableJsonCatalog;
            var runtime = JsonUtility.FromJson<ResourceManagerRuntimeData>(File.ReadAllText(result.OutputPath));
            var catalog = Path.Combine(Path.GetDirectoryName(result.OutputPath), Path.GetFileName(runtime.CatalogLocations.Single().InternalId));
            Debug.Log($"[PackedContract] Addressables {version}, ENABLE_BINARY_CATALOG={enableBinaryCatalog}, " +
                $"ENABLE_JSON_CATALOG={enableJsonCatalog}, runtime catalog={catalog}");
            Assert.That(Path.GetExtension(catalog), Is.EqualTo(binary ? ".bin" : ".json"));
            Assert.That(File.Exists(catalog), Is.True, catalog);
            Assert.That(File.ReadAllText(catalog).TrimStart().StartsWith("{", StringComparison.Ordinal), Is.EqualTo(!binary), catalog);
            using var manager = new ResourceManager();
            var provider = new ContentCatalogProvider(manager) { DisableCatalogUpdateOnStart = true };
            manager.ResourceProviders.Add(provider);
            manager.ResourceProviders.Add(new JsonAssetProvider());
            var load = manager.ProvideResource<ContentCatalogData>(new ResourceLocationBase(catalog, catalog, provider.ProviderId, typeof(ContentCatalogData)));
            try
            {
                var data = load.WaitForCompletion();
                Assert.That(load.Status, Is.EqualTo(AsyncOperationStatus.Succeeded), load.OperationException?.ToString());
                var create = typeof(ContentCatalogData).GetMethod("CreateCustomLocator", BindingFlags.Instance | BindingFlags.NonPublic);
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
            const string builtinProvider = "UnityEngine.ResourceManagement.ResourceProviders.LegacyResourcesProvider";
            var locations = ReadLocations(locator, key, typeof(UnityEngine.Object));
            var typed = ReadLocations(locator, key, typeof(TextAsset));
            var expected = new List<(string, string)>();
            if (builtin)
            {
                expected.Add((builtinProvider, key));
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

        private static void AssertSceneKeyLocations(IResourceLocator locator, string key, Type type, params string[] expectedIds)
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
            var legacy = PackedPackageVersion() == "1.25.0";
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
            const string template = "Assets/Tests/YLFramework/Fixtures/CommonSystem/Scenes/CommonNeutral.unity";
            var path = _root + "/" + name + ".unity";
            // A fresh batch host can have an untitled scene. Copy the asset without opening or saving any scene.
            Assert.That(AssetDatabase.CopyAsset(template, path), Is.True, path);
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
