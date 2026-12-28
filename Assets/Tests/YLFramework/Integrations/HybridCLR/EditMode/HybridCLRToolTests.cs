using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Resource;
using YLFramework.Integrations.HybridCLR;
using YLFramework.Integrations.HybridCLR.Editor;
using YLFramework.Samples.HybridCLR.Editor;

namespace YLFramework.Tests.Integrations.HybridCLR
{
    public class HybridCLRToolTests
    {
        [Test]
        public void CreatingAProfileCreatesSavedResourceBindingsWithoutChangingGlobalSettings()
        {
            var root = NewToolRoot();
            var rootGuid = AssetDatabase.AssetPathToGUID(root);
            var settings = File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical("ProjectSettings/HybridCLRSettings.asset")) ? File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical("ProjectSettings/HybridCLRSettings.asset")) : null;
            var backend = PlayerSettings.GetScriptingBackend(BuildTargetGroup.Standalone);
            var previousDefaultSettings = AddressableAssetSettingsDefaultObject.GetSettings(false);
            try
            {
                var profile = (HybridCLRBuildProfile)ProfileTool("Create", root + "/Game.asset");
                Assert.That(profile.schemaVersion, Is.EqualTo(2));
                Assert.That(profile.addressableSettings, Is.SameAs(AddressableAssetSettingsDefaultObject.GetSettings(false)));
                Assert.That(profile.codeGroup, Is.Null, "The tool must not silently choose an official code group.");
                Assert.That(profile.target, Is.EqualTo(BuildTarget.StandaloneWindows64));
                Assert.That(EditorUtility.IsDirty(profile), Is.False);
                Assert.Throws<InvalidDataException>(() => HybridCLRPayloadStore.ValidateInputPaths(profile));
                BindOfficialSettings(root, profile);
                Assert.DoesNotThrow(() => HybridCLRPayloadStore.ValidateInputPaths(profile));
                var paths = new[] { AssetDatabase.GetAssetPath(profile), AssetDatabase.GetAssetPath(profile.addressableSettings), AssetDatabase.GetAssetPath(profile.codeGroup) };
                var guids = paths.Select(AssetDatabase.AssetPathToGUID).ToArray();
                var bytes = paths.Select(File.ReadAllBytes).ToArray();
                var metas = paths.Select(path => File.ReadAllBytes(path + ".meta")).ToArray();
                var projectId = profile.projectId;
                var generated = profile.generatedAssetDirectory;
                var baseline = profile.baselineDirectory;
                var development = profile.development;
                var official = profile.addressableSettings;
                var code = profile.codeGroup;
                Resources.UnloadAsset(profile);
                Resources.UnloadAsset(code);
                Resources.UnloadAsset(official);
                Assert.That((bool)profile || (bool)official || (bool)code, Is.False);
                var restored = AssetDatabase.LoadAssetAtPath<HybridCLRBuildProfile>(paths[0]);
                Assert.That(restored.schemaVersion, Is.EqualTo(2));
                Assert.That(restored.projectId, Is.EqualTo(projectId));
                Assert.That(restored.development, Is.EqualTo(development));
                Assert.That(restored.baseProfile, Is.Null);
                Assert.That(restored.hotUpdateAssemblies, Is.Empty);
                Assert.That(restored.generatedAssetDirectory, Is.EqualTo(generated));
                Assert.That(restored.baselineDirectory, Is.EqualTo(baseline));
                Assert.That(restored.appContentCompatibilityId, Is.EqualTo("aa-base-v2"));
                Assert.That(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(restored.addressableSettings)), Is.EqualTo(guids[1]));
                Assert.That(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(restored.codeGroup)), Is.EqualTo(guids[2]));
                Assert.That(restored.codeGroup.Settings, Is.SameAs(restored.addressableSettings));
                var output = Environment.GetEnvironmentVariable("YL_TEST_OUTPUT_ROOT");
                Assert.That(Directory.Exists(output), Is.True);
                var evidence = Path.Combine(output, "HybridCLRFormalProfileProducer");
                Assert.That(Directory.Exists(evidence), Is.False);
                Directory.CreateDirectory(evidence);
                for (var i = 0; i < paths.Length; i++)
                {
                    Assert.That(AssetDatabase.AssetPathToGUID(paths[i]), Is.EqualTo(guids[i]));
                    CollectionAssert.AreEqual(bytes[i], File.ReadAllBytes(paths[i]));
                    CollectionAssert.AreEqual(metas[i], File.ReadAllBytes(paths[i] + ".meta"));
                    File.WriteAllBytes(Path.Combine(evidence, Path.GetFileName(paths[i])), bytes[i]);
                    File.WriteAllBytes(Path.Combine(evidence, Path.GetFileName(paths[i]) + ".meta"), metas[i]);
                    TestContext.WriteLine("Formal profile input: {0}; GUID={1}", paths[i], guids[i]);
                }
                Assert.That(PlayerSettings.GetScriptingBackend(BuildTargetGroup.Standalone), Is.EqualTo(backend));
                Assert.That(AddressableAssetSettingsDefaultObject.GetSettings(false), Is.SameAs(previousDefaultSettings));
                Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical("ProjectSettings/HybridCLRSettings.asset")), Is.EqualTo(settings != null));
                if (settings != null)
                {
                    CollectionAssert.AreEqual(settings, File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical("ProjectSettings/HybridCLRSettings.asset")));
                }
            }
            finally
            {
                Assert.That(AssetDatabase.AssetPathToGUID(root), Is.EqualTo(rootGuid));
                AssetDatabase.DeleteAsset(root);
            }
        }

        [Test]
        public void CreatingAProfileCannotOverwriteAnExistingAsset()
        {
            var root = NewToolRoot();
            try
            {
                var profile = (HybridCLRBuildProfile)ProfileTool("Create", root + "/Game.asset");
                var path = AssetDatabase.GetAssetPath(profile);
                var guid = AssetDatabase.AssetPathToGUID(path);
                var bytes = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path));
                Assert.Throws<IOException>(() => ProfileTool("Create", path));
                Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid));
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path)));
            }
            finally
            {
                AssetDatabase.DeleteAsset(root);
            }
        }

        [Test]
        public void GeneratedResourceMappingIsIdempotentPreservesOtherGroupsAndSupportsUndo()
        {
            var root = NewToolRoot();
            AddressableAssetSettings official = null;
            AddressableAssetGroup code = null;
            try
            {
                var profile = (HybridCLRBuildProfile)ProfileTool("Create", root + "/Game.asset");
                official = BindOfficialSettings(root, profile);
                code = profile.codeGroup;
                var manifest = CommitToolPayload(profile);
                var foreignPath = root + "/user.txt";
                File.WriteAllText(foreignPath, "unrelated user content");
                AssetDatabase.ImportAsset(foreignPath, ImportAssetOptions.ForceSynchronousImport);
                var foreignGroup = NewOfficialGroup(official, "user-content");
                var foreign = official.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(foreignPath), foreignGroup);
                foreign.SetAddress("user/content");
                SaveOfficialSettings(official);
                var foreignBytes = File.ReadAllBytes(AssetDatabase.GetAssetPath(foreignGroup));
                Undo.IncrementCurrentGroup();
                var undo = Undo.GetCurrentGroup();
                Undo.SetCurrentGroupName("Register exact code entries");
                ProfileTool("MapGeneratedResources", profile);
                Assert.That(code.entries.Count, Is.EqualTo(2));
                Assert.That(ResourceAddressablesAuthoring.FindUniqueEntry(official, HybridCLRManifest.ResourceKey(profile.projectId, HybridCLRManifest.ManifestPath)).parentGroup, Is.SameAs(code));
                Assert.That(ResourceAddressablesAuthoring.FindUniqueEntry(official, HybridCLRManifest.ResourceKey(profile.projectId, manifest.HotUpdateAssemblies.Single().Address)).parentGroup, Is.SameAs(code));
                ProfileTool("MapGeneratedResources", profile);
                Assert.That(code.entries.Count, Is.EqualTo(2));
                Undo.FlushUndoRecordObjects();
                Undo.CollapseUndoOperations(undo);
                Undo.PerformUndo();
                Assert.That(code.entries, Is.Empty);
                Assert.That(foreignGroup.entries.Single().address, Is.EqualTo("user/content"));
                CollectionAssert.AreEqual(foreignBytes, File.ReadAllBytes(AssetDatabase.GetAssetPath(foreignGroup)));
            }
            finally
            {
                if (official)
                    Undo.ClearUndo(official);
                if (code)
                    Undo.ClearUndo(code);
                AssetDatabase.DeleteAsset(root);
            }
        }

        private static string NewToolRoot()
        {
            var name = "HybridCLRUI-" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets/Tests/YLFramework/Fixtures", name);
            return "Assets/Tests/YLFramework/Fixtures/" + name;
        }

        private static AddressableAssetSettings CreateOfficialSettings(string root, out AddressableAssetGroup code, out AddressableAssetGroup sample)
        {
            var settings = AddressableAssetSettings.Create(root, "OfficialSettings", true, true);
            settings.DisableCatalogUpdateOnStartup = true;
            settings.BuildRemoteCatalog = true;
            code = settings.DefaultGroup;
            sample = NewOfficialGroup(settings, "Sample");
            foreach (var group in new[] { code, sample })
            {
                var schema = group.GetSchema<BundledAssetGroupSchema>();
                schema.BuildPath.SetVariableByName(settings, AddressableAssetSettings.kRemoteBuildPath);
                schema.LoadPath.SetVariableByName(settings, AddressableAssetSettings.kRemoteLoadPath);
                group.GetSchema<ContentUpdateGroupSchema>().StaticContent = false;
            }
            SaveOfficialSettings(settings);
            return settings;
        }

        private static AddressableAssetGroup NewOfficialGroup(AddressableAssetSettings settings, string name) =>
            settings.CreateGroup(name, false, false, true, null, typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema));

        private static AddressableAssetSettings BindOfficialSettings(string root, HybridCLRBuildProfile profile)
        {
            var settings = CreateOfficialSettings(root, out var code, out _);
            profile.addressableSettings = settings;
            profile.codeGroup = code;
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssetIfDirty(profile);
            return settings;
        }

        private static void SaveOfficialSettings(AddressableAssetSettings settings)
        {
            foreach (var group in settings.groups)
            {
                if (!group)
                    continue;
                foreach (var schema in group.Schemas)
                    AssetDatabase.SaveAssetIfDirty(schema);
                AssetDatabase.SaveAssetIfDirty(group);
            }
            AssetDatabase.SaveAssetIfDirty(settings);
        }

        private static HybridCLRManifest CommitToolPayload(HybridCLRBuildProfile profile)
        {
            var assembly = HybridCLRAssemblyAnalysis.Read(typeof(HybridCLRManifest).Assembly.Location);
            var manifest = new HybridCLRManifest
            {
                ProjectId = profile.projectId,
                AppContentCompatibilityId = profile.appContentCompatibilityId,
                UnityVersion = Application.unityVersion,
                Development = profile.development,
                HotUpdateAssemblies = new[] { new HybridCLRPayload
                {
                    Name = assembly.Name, Identity = assembly.Identity, Mvid = assembly.Mvid,
                    Length = assembly.Length, Sha256 = assembly.Sha256,
                    Address = HybridCLRManifest.PayloadAddress(assembly.Name, false), References = assembly.References
                } }
            };
            manifest.Seal();
            HybridCLRPayloadStore.CommitPayloads(profile, manifest, new HybridCLRAssemblySet
            {
                HotUpdate = new[] { assembly },
                Aot = Array.Empty<HybridCLRAssemblyRecord>()
            });
            return manifest;
        }

        [Test]
        public void MappingANewGenerationDirectoryRejectsOldCodeMappingsWithoutChangingTheProject()
        {
            var root = NewToolRoot();
            try
            {
                var profile = (HybridCLRBuildProfile)ProfileTool("Create", root + "/Game.asset");
                var official = BindOfficialSettings(root, profile);
                CommitToolPayload(profile);
                ProfileTool("MapGeneratedResources", profile);
                SaveOfficialSettings(official);
                var before = EditorJsonUtility.ToJson(official);
                var code = EditorJsonUtility.ToJson(profile.codeGroup);
                profile.generatedAssetDirectory = root + "/OtherGenerated";
                CommitToolPayload(profile);
                Assert.Throws<InvalidDataException>(() => ProfileTool("MapGeneratedResources", profile));
                Assert.That(EditorJsonUtility.ToJson(official), Is.EqualTo(before));
                Assert.That(EditorJsonUtility.ToJson(profile.codeGroup), Is.EqualTo(code));
            }
            finally
            {
                AssetDatabase.DeleteAsset(root);
            }
        }

        [Test]
        public void ConfigurationInspectionReportsAnInvalidOfficialGroupWithoutRewritingUserInputs()
        {
            var root = NewToolRoot();
            try
            {
                var profile = (HybridCLRBuildProfile)ProfileTool("Create", root + "/Game.asset");
                var official = BindOfficialSettings(root, profile);
                profile.codeGroup = null;
                var before = EditorJsonUtility.ToJson(profile);
                var settingsBefore = File.ReadAllBytes(AssetDatabase.GetAssetPath(official));
                var result = (HybridCLRProfileInspection)ProfileTool("Inspect", profile);
                Assert.That(result.Errors.Any(e => e.Contains("Addressables 设置") && e.Contains("代码分组")), Is.True);
                Assert.That(EditorJsonUtility.ToJson(profile), Is.EqualTo(before));
                CollectionAssert.AreEqual(settingsBefore, File.ReadAllBytes(AssetDatabase.GetAssetPath(official)));
            }
            finally
            {
                AssetDatabase.DeleteAsset(root);
            }
        }

        [Test]
        public void MappingUsesTheExplicitOfficialGroupWithoutClaimingSimilarlyNamedUserGroups()
        {
            var root = NewToolRoot();
            try
            {
                var profile = (HybridCLRBuildProfile)ProfileTool("Create", root + "/Game.asset");
                var official = BindOfficialSettings(root, profile);
                var first = NewOfficialGroup(official, "HybridCLR-Code");
                var second = NewOfficialGroup(official, "HYBRIDCLR-CODE-2");
                SaveOfficialSettings(official);
                var firstBytes = File.ReadAllBytes(AssetDatabase.GetAssetPath(first));
                var secondBytes = File.ReadAllBytes(AssetDatabase.GetAssetPath(second));
                var groups = official.groups.Select(AssetDatabase.GetAssetPath).ToArray();
                CommitToolPayload(profile);
                ProfileTool("MapGeneratedResources", profile);
                Assert.That(official.groups.Select(AssetDatabase.GetAssetPath), Is.EqualTo(groups));
                Assert.That(profile.codeGroup.entries.Count, Is.EqualTo(2));
                Assert.That(first.entries, Is.Empty);
                Assert.That(second.entries, Is.Empty);
                CollectionAssert.AreEqual(firstBytes, File.ReadAllBytes(AssetDatabase.GetAssetPath(first)));
                CollectionAssert.AreEqual(secondBytes, File.ReadAllBytes(AssetDatabase.GetAssetPath(second)));
            }
            finally
            {
                AssetDatabase.DeleteAsset(root);
            }
        }

        [TestCase("label-collision")]
        [TestCase("address-collision")]
        public void InvalidCanonicalCodeSelectionsAreDiagnosedWithoutRewritingUserConfiguration(string invalid)
        {
            var root = NewToolRoot();
            try
            {
                var profile = (HybridCLRBuildProfile)ProfileTool("Create", root + "/Game.asset");
                var official = BindOfficialSettings(root, profile);
                var manifest = CommitToolPayload(profile);
                var path = root + "/foreign.txt";
                File.WriteAllText(path, "must remain unchanged");
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var foreignGroup = NewOfficialGroup(official, "foreign");
                var foreign = official.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(path), foreignGroup);
                var key = HybridCLRManifest.ResourceKey(profile.projectId, HybridCLRManifest.ManifestPath);
                if (invalid == "label-collision")
                {
                    official.AddLabel(key);
                    foreign.SetAddress("foreign/content");
                    foreign.SetLabel(key, true);
                }
                else
                {
                    foreign.SetAddress(key);
                }

                SaveOfficialSettings(official);
                var before = EditorJsonUtility.ToJson(official);
                var groupBefore = EditorJsonUtility.ToJson(foreignGroup);
                Assert.Throws<InvalidDataException>(() => ProfileTool("MapGeneratedResources", profile));
                Assert.That(EditorJsonUtility.ToJson(official), Is.EqualTo(before));
                Assert.That(EditorJsonUtility.ToJson(foreignGroup), Is.EqualTo(groupBefore));
                Assert.That(official.FindAssetEntry(AssetDatabase.AssetPathToGUID(profile.generatedAssetDirectory + "/" + manifest.HotUpdateAssemblies.Single().Address)), Is.Null);
            }
            finally
            {
                AssetDatabase.DeleteAsset(root);
            }
        }

        [Test]
        public void DeletedCodeFolderIsNotAcceptedThroughItsRecentlyDeletedGuid()
        {
            var root = NewToolRoot();
            try
            {
                var profile = (HybridCLRBuildProfile)ProfileTool("Create", root + "/Game.asset");
                BindOfficialSettings(root, profile);
                CommitToolPayload(profile);
                var code = profile.generatedAssetDirectory + "/hybridclr";
                Assert.That(AssetDatabase.DeleteAsset(code), Is.True);
                Assert.That(AssetDatabase.IsValidFolder(code), Is.False);
                var result = (HybridCLRProfileInspection)ProfileTool("Inspect", profile);
                Assert.That(result.Errors.Any(e => e.Contains("所属的已生成载荷文件缺失")), Is.True,
                    "A historical GUID is not evidence that the selected folder still exists.");
            }
            finally
            {
                AssetDatabase.DeleteAsset(root);
            }
        }

        private static object ProfileTool(string method, params object[] arguments)
        {
            var type = typeof(HybridCLRBuildProfile).Assembly.GetType("YLFramework.Integrations.HybridCLR.Editor.HybridCLRProfileTools");
            Assert.That(type, Is.Not.Null, "The window needs an explicit, testable profile-creation and resource-binding action.");
            var action = type.GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(action, Is.Not.Null);
            try
            {
                return action.Invoke(null, arguments);
            }
            catch (TargetInvocationException error) when (error.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(error.InnerException).Throw();
                throw;
            }
        }

        [Test]
        public void IsolatedSampleAssetsAreExplicitAndDoNotConfigureTheOfficialSettingsOrPlayer()
        {
            var root = "Assets/Tests/YLFramework/Fixtures/HybridCLRTool-" + Guid.NewGuid().ToString("N");
            var settings = File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical("ProjectSettings/HybridCLRSettings.asset")) ? File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical("ProjectSettings/HybridCLRSettings.asset")) : null;
            var backend = PlayerSettings.GetScriptingBackend(BuildTargetGroup.Standalone);
            var development = EditorUserBuildSettings.development;
            var officialRoot = NewToolRoot();
            try
            {
                var official = CreateOfficialSettings(officialRoot, out var code, out var sample);
                var profile = HybridCLRExampleAssets.Create(root, Path.GetFullPath(global::YLFramework.Testing.PackageTestPaths.Physical("Build/HybridCLR/ToolTest-" + Guid.NewGuid().ToString("N"))), official, code, sample);
                Assert.That(profile.schemaVersion, Is.EqualTo(2));
                Assert.That(profile.addressableSettings, Is.SameAs(official));
                Assert.That(profile.codeGroup, Is.SameAs(code));
                Assert.That(profile.appContentCompatibilityId, Is.EqualTo("hybridclr-aa-base-v2"));
                Assert.That(ResourceAddressablesAuthoring.FindUniqueEntry(official, profile.projectId + "/sample/message.json").parentGroup, Is.SameAs(sample));
                Assert.That(ResourceAddressablesAuthoring.FindUniqueEntry(official, profile.projectId + "/sample/hot-view").parentGroup, Is.SameAs(sample));
                Assert.That(code.entries, Is.Empty);
                Assert.Throws<FileNotFoundException>(() => ProfileTool("MapGeneratedResources", profile), "The sample does not fabricate a generated code manifest.");
                Assert.That(EditorUtility.IsDirty(profile) || EditorUtility.IsDirty(official) || EditorUtility.IsDirty(sample), Is.False);
                Assert.Throws<ArgumentException>(() => HybridCLRExampleAssets.Create(root, profile.baselineDirectory, official, code, sample));
                Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical("ProjectSettings/HybridCLRSettings.asset")), Is.EqualTo(settings != null));
                if (settings != null)
                {
                    CollectionAssert.AreEqual(settings, File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical("ProjectSettings/HybridCLRSettings.asset")));
                }

                Assert.That(PlayerSettings.GetScriptingBackend(BuildTargetGroup.Standalone), Is.EqualTo(backend));
                Assert.That(EditorUserBuildSettings.development, Is.EqualTo(development));
            }
            finally
            {
                AssetDatabase.DeleteAsset(officialRoot);
                if (AssetDatabase.IsValidFolder(root))
                {
                    AssetDatabase.DeleteAsset(root);
                }
            }
        }

        [UnityTest]
        public IEnumerator AnExplicitPlayerLoopUpdatePumpsTheEditorContextWithinTheOriginalBudget()
        {
            var context = System.Threading.SynchronizationContext.Current;
            Assert.That(context, Is.Not.Null);
            var pumped = 0;
            context.Post(_ => pumped++, null);
            var startedFrame = Time.frameCount;
            for (var i = 0; i < 240 && pumped == 0; i++)
            {
                EditorApplication.QueuePlayerLoopUpdate();
                yield return null;
            }

            Assert.That(pumped, Is.EqualTo(1), $"context={context.GetType().FullName}; frameDelta={Time.frameCount - startedFrame}.");
        }

        [UnityTest]
        public IEnumerator TheSampleSupportExercisesAnActualAsyncContinuation()
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "YLFramework.HybridCLR.Sample.Support");
            var method = assembly.GetType("YLFramework.Samples.HybridCLR.HotUpdate.VersionInfo", true).GetMethod("DescribeAsync");
            Assert.That(method, Is.Not.Null);
            var context = System.Threading.SynchronizationContext.Current?.GetType().FullName ?? "none";
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var startedFrame = Time.frameCount;
            var startedEditorTime = EditorApplication.timeSinceStartup;
            var task = (System.Threading.Tasks.Task<string>)method.Invoke(null, null);
            for (var i = 0; i < 240 && !task.IsCompleted; i++)
            {
                EditorApplication.QueuePlayerLoopUpdate();
                yield return null;
            }

            Assert.That(task.IsCompleted, Is.True,
                $"Async status={task.Status}; context={context}; elapsedMs={elapsed.Elapsed.TotalMilliseconds:F3}; editorSeconds={EditorApplication.timeSinceStartup - startedEditorTime:F6}; frameDelta={Time.frameCount - startedFrame}.");
            Assert.That(task.IsFaulted, Is.False);
            Assert.That(task.Result, Is.EqualTo("v1-async"));
        }

        [Test]
        public void SamplePrefabHasARealHotScriptWithoutDirtyingTheOpenScene()
        {
            var root = "Assets/Tests/YLFramework/Fixtures/HybridCLRPrefab-" + Guid.NewGuid().ToString("N");
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var wasDirty = scene.isDirty;
            var officialRoot = NewToolRoot();
            try
            {
                var official = CreateOfficialSettings(officialRoot, out var code, out var sample);
                var profile = HybridCLRExampleAssets.Create(root, Path.GetFullPath(global::YLFramework.Testing.PackageTestPaths.Physical("Build/HybridCLR/PrefabTest-" + Guid.NewGuid().ToString("N"))), official, code, sample);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(root + "/Data/HotView.prefab");
                Assert.That(prefab, Is.Not.Null);
                Assert.That(GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(prefab), Is.Zero);
                Assert.That(prefab.GetComponents<Component>().Any(c => c && c.GetType().FullName == "YLFramework.Samples.HybridCLR.HotUpdate.ExampleBehaviour"), Is.True);
                Assert.That(ResourceAddressablesAuthoring.FindUniqueEntry(official, profile.projectId + "/sample/hot-view").guid, Is.EqualTo(AssetDatabase.AssetPathToGUID(root + "/Data/HotView.prefab")));
                Assert.That(ResourceAddressablesAuthoring.FindUniqueEntry(official, profile.projectId + "/sample/hot-view").parentGroup, Is.SameAs(sample));
                Assert.That(scene.isDirty, Is.EqualTo(wasDirty));
            }
            finally
            {
                AssetDatabase.DeleteAsset(officialRoot);
                if (AssetDatabase.IsValidFolder(root))
                {
                    AssetDatabase.DeleteAsset(root);
                }
            }
        }

        [UnityTest]
        public IEnumerator ReadOnlyInspectionCanBeClickedAndShowsErrorsWithoutRewritingInputs()
        {
            RequireOwnedGuiHost();
            var root = NewToolRoot();
            var profile = (HybridCLRBuildProfile)ProfileTool("Create", root + "/Profile.asset");
            var settings = BindOfficialSettings(root, profile);
            profile.codeGroup = null;
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssetIfDirty(profile);
            var profileBytes = File.ReadAllBytes(AssetDatabase.GetAssetPath(profile));
            var settingsBytes = File.ReadAllBytes(AssetDatabase.GetAssetPath(settings));
            var backend = PlayerSettings.GetScriptingBackend(BuildTargetGroup.Standalone);
            var window = ScriptableObject.CreateInstance<HybridCLRWindow>();
            try
            {
                SelectWindowProfile(window, profile);
                window.ShowUtility();
                window.position = new Rect(80, 40, 950, 800);
                window.Focus();
                yield return ClickCurrentButton(window, "hybrid-inspect");
                yield return WaitFor(() => HasMissingGroupError(window), "代码分组错误");
                Assert.That(HasMissingGroupError(window), Is.True,
                    "The real inspection error must be drawn by the current workbench, not hidden in a private legacy tab.");
                CollectionAssert.AreEqual(profileBytes, File.ReadAllBytes(AssetDatabase.GetAssetPath(profile)));
                CollectionAssert.AreEqual(settingsBytes, File.ReadAllBytes(AssetDatabase.GetAssetPath(settings)));
                Assert.That(EditorUtility.IsDirty(profile) || EditorUtility.IsDirty(settings), Is.False);
                Assert.That(PlayerSettings.GetScriptingBackend(BuildTargetGroup.Standalone), Is.EqualTo(backend));
                Assert.That(Directory.Exists(profile.generatedAssetDirectory), Is.False);
            }
            finally
            {
                window.Close();
                AssetDatabase.DeleteAsset(root);
            }
        }

        [UnityTest]
        public IEnumerator SwitchingProfilesClearsThePreviousInspection()
        {
            RequireOwnedGuiHost();
            var root = NewToolRoot();
            var first = HybridCLRProfileTools.Create(root + "/First.asset");
            var second = HybridCLRProfileTools.Create(root + "/Second.asset");
            var window = ScriptableObject.CreateInstance<HybridCLRWindow>();
            try
            {
                SelectWindowProfile(window, first);
                window.ShowUtility();
                window.position = new Rect(80, 40, 950, 800);
                window.Focus();
                yield return ClickCurrentButton(window, "hybrid-inspect");
                yield return WaitFor(() => HasMissingGroupError(window), "代码分组错误");
                Assert.That(HasMissingGroupError(window), Is.True);

                window.rootVisualElement.Q<ObjectField>("hybrid-profile").value = second;
                yield return ClickCurrentButton(window, "hybrid-tab-result");
                yield return WaitFor(() => VisibleText(window).Any(text => text.Contains("执行检查、登记或构建后")), "空结果页");
                Assert.That(VisibleText(window), Has.Some.Contains("执行检查、登记或构建后"));
                Assert.That(HasMissingGroupError(window), Is.False,
                    "An inspection result belongs to the input profile selected when it ran.");
            }
            finally
            {
                window.Close();
                AssetDatabase.DeleteAsset(root);
            }
        }

        [UnityTest]
        public IEnumerator SavingAnInspectedProfileInvalidatesTheWarningUntilRechecked()
        {
            RequireOwnedGuiHost();
            var folder = NewToolRoot();
            var profile = HybridCLRProfileTools.Create(folder + "/Game.asset");
            var window = ScriptableObject.CreateInstance<HybridCLRWindow>();
            try
            {
                profile.projectId = "changed";
                EditorUtility.SetDirty(profile);
                SelectWindowProfile(window, profile);
                window.ShowUtility();
                window.position = new Rect(80, 40, 950, 720);
                window.Focus();
                var root = window.rootVisualElement;
                yield return ClickCurrentButton(window, "hybrid-inspect");
                yield return WaitFor(() => IsVisible(root.Q("hybrid-copy")), "检查结果");
                var report = CurrentReport(window);
                Assert.That(report, Does.Contain("请手动保存所选配置"));
                Assert.That(IsVisible(root.Q("hybrid-stale")), Is.False);
                var header = root.Q("hybrid-result-header").Q<Label>(className: "yl-card-title");
                Assert.That(header.ClassListContains("yl-error"), Is.True);
                const string MissingGroup = "请选择现有的官方 Addressables 设置及其所属的可写代码分组。";
                int occurrences = report.Split(new[] { MissingGroup }, StringSplitOptions.None).Length - 1;
                Assert.That(occurrences, Is.GreaterThan(1), "多项检查返回同一资源阻断原因。");
                Assert.That(VisibleText(window).Count(text => text == MissingGroup), Is.EqualTo(1));
                Assert.That(VisibleText(window), Has.Some.Contains("请手动保存所选配置"));

                yield return ClickCurrentButton(window, "hybrid-save");
                Assert.That(EditorUtility.IsDirty(profile), Is.False);
                yield return WaitFor(() => IsVisible(root.Q("hybrid-stale")), "保存改变了检查前提");
                Assert.That(header.text, Does.StartWith("上次构建输入检查"));
                Assert.That(header.ClassListContains("yl-error"), Is.False);
                Assert.That(root.Q<Button>("hybrid-copy").text, Is.EqualTo("复制上次报告"));
                var history = root.Q<ScrollView>("hybrid-result");
                Assert.That(history.ClassListContains("hybrid-history"), Is.True);
                Assert.That(history.Contains(root.Q("hybrid-recheck")), Is.False, "重查操作不随历史报告滚走");
                Assert.That(root.Q<Label>("hybrid-status").text, Does.Contain("修改前"));
                Assert.That(CurrentReport(window), Does.Contain(root.Q<Label>("hybrid-stale").text));
                Assert.That(VisibleText(window), Has.None.Contains("请手动保存所选配置"));
                Assert.That(VisibleText(window).Count(text => text == MissingGroup), Is.EqualTo(1));
                Assert.That(CurrentReport(window), Does.Contain("请手动保存所选配置"));
                Assert.That(CurrentReport(window).Split(new[] { MissingGroup }, StringSplitOptions.None).Length - 1,
                    Is.EqualTo(occurrences), "完整报告保留各项检查的原始诊断。");
                var saved = File.ReadAllBytes(AssetDatabase.GetAssetPath(profile));
                yield return ClickCurrentButton(window, "hybrid-recheck");
                Assert.That(CurrentReport(window), Does.Not.Contain("请手动保存所选配置"));
                Assert.That(history.ClassListContains("hybrid-history"), Is.False);
                Assert.That(root.Q<Button>("hybrid-copy").text, Is.EqualTo("复制报告"));
                Assert.That(root.Q("hybrid-result-header").Q<Label>(className: "yl-card-title").text,
                    Does.StartWith("构建输入检查"));
                Assert.That(IsVisible(root.Q("hybrid-stale")), Is.False);
                Assert.That(IsVisible(root.Q("hybrid-recheck")), Is.False);
                CollectionAssert.AreEqual(saved, File.ReadAllBytes(AssetDatabase.GetAssetPath(profile)));
            }
            finally
            {
                window.Close();
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [UnityTest]
        public IEnumerator SavingAChangedBaseInvalidatesTheDependentReportWithoutEditingTheProfile()
        {
            RequireOwnedGuiHost();
            var folder = NewToolRoot();
            var profile = HybridCLRProfileTools.Create(folder + "/Game.asset");
            var owner = HybridCLRProfileTools.Create(folder + "/Base.asset");
            var window = ScriptableObject.CreateInstance<HybridCLRWindow>();
            try
            {
                profile.baseProfile = owner;
                EditorUtility.SetDirty(profile);
                AssetDatabase.SaveAssetIfDirty(profile);
                var before = EditorJsonUtility.ToJson(profile);
                SelectWindowProfile(window, profile);
                window.ShowUtility();
                window.position = new Rect(80, 40, 950, 720);
                window.Focus();
                var root = window.rootVisualElement;
                yield return ClickCurrentButton(window, "hybrid-preflight");
                yield return WaitFor(() => IsVisible(root.Q("hybrid-copy")), "环境检查结果");
                Assert.That(IsVisible(root.Q("hybrid-stale")), Is.False);

                owner.appContentCompatibilityId = "changed-base";
                EditorUtility.SetDirty(owner);
                AssetDatabase.SaveAssetIfDirty(owner);
                Assert.That(EditorJsonUtility.ToJson(profile), Is.EqualTo(before));
                yield return WaitFor(() => IsVisible(root.Q("hybrid-stale")), "另一个窗口已修改并保存引用的基座");
                Assert.That(CurrentReport(window), Does.Contain(root.Q<Label>("hybrid-stale").text));
                yield return ClickCurrentButton(window, "hybrid-recheck");
                Assert.That(CurrentReport(window), Does.Contain("原生构建环境检查"));
                Assert.That(IsVisible(root.Q("hybrid-stale")), Is.False);
                Assert.That(EditorJsonUtility.ToJson(profile), Is.EqualTo(before));
                Assert.That(EditorUtility.IsDirty(profile) || EditorUtility.IsDirty(owner), Is.False);
            }
            finally
            {
                window.Close();
                AssetDatabase.DeleteAsset(folder);
            }
        }

        // 核对复制命令使用的报告正文，不在窗口回归中占用系统剪贴板。
        private static string CurrentReport(HybridCLRWindow window)
        {
            var type = typeof(HybridCLRWindow);
            var result = type.GetField("_result", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
            var format = type.GetMethod("FormatResult", BindingFlags.Static | BindingFlags.NonPublic);
            return (string)format.Invoke(null, new[] { result });
        }

        [UnityTest]
        public IEnumerator EditingAndUndoingTheProfileUpdatesTheInspectionFreshness()
        {
            RequireOwnedGuiHost();
            var root = NewToolRoot();
            var profile = HybridCLRProfileTools.Create(root + "/Game.asset");
            var window = ScriptableObject.CreateInstance<HybridCLRWindow>();
            try
            {
                SelectWindowProfile(window, profile);
                window.ShowUtility();
                window.position = new Rect(80, 40, 950, 800);
                window.Focus();
                yield return ClickCurrentButton(window, "hybrid-inspect");
                yield return WaitFor(() => HasMissingGroupError(window), "代码分组错误");
                Assert.That(HasMissingGroupError(window), Is.True);

                Undo.IncrementCurrentGroup();
                using (var data = new SerializedObject(profile))
                {
                    using var projectId = data.FindProperty(nameof(HybridCLRBuildProfile.projectId));
                    projectId.stringValue = "edited-profile";
                    Assert.That(data.ApplyModifiedProperties(), Is.True);
                }

                Undo.FlushUndoRecordObjects();
                AssetDatabase.SaveAssetIfDirty(profile);
                yield return WaitFor(() => VisibleText(window).Any(value => value.Contains("此结果来自修改前的配置")), "历史标记");
                Assert.That(VisibleText(window), Has.Some.Contains("此结果来自修改前的配置"));

                Undo.PerformUndo();
                yield return WaitFor(() => VisibleText(window).All(value => !value.Contains("此结果来自修改前的配置")), "恢复当前结果");
                Assert.That(profile.projectId, Is.Not.EqualTo("edited-profile"));
                Assert.That(HasMissingGroupError(window), Is.True);
                Assert.That(VisibleText(window), Has.None.Contains("此结果来自修改前的配置"));
            }
            finally
            {
                Undo.ClearUndo(profile);
                window.Close();
                AssetDatabase.DeleteAsset(root);
            }
        }

        private static bool HasMissingGroupError(HybridCLRWindow window) => VisibleText(window)
            .Any(text => text.Contains("Addressables 设置") && text.Contains("代码分组"));

        private static void RequireOwnedGuiHost()
        {
            Assert.That(File.Exists(Path.Combine(Path.GetFullPath(Application.dataPath + "/.."), ".yl-owner.json")), Is.True,
                "Interactive workbench tests run only in an owned test host.");
        }

        private static void SelectWindowProfile(HybridCLRWindow window, HybridCLRBuildProfile profile)
        {
            using var state = new SerializedObject(window);
            var field = state.FindProperty("profile");
            Assert.That(field, Is.Not.Null);
            field.objectReferenceValue = profile;
            state.ApplyModifiedPropertiesWithoutUndo();
        }

        private static IEnumerator WaitFor(Func<bool> ready, string expected)
        {
            double deadline = EditorApplication.timeSinceStartup + 4;
            while (!ready() && EditorApplication.timeSinceStartup < deadline)
            {
                yield return null;
            }
            Assert.That(ready(), Is.True, $"等待 {expected} 超时。");
        }

        private static bool IsVisible(VisualElement element)
        {
            if (element?.panel == null || !(element.worldBound.height > 0) || !(element.worldBound.width > 0))
            {
                return false;
            }
            for (var parent = element; parent != null; parent = parent.hierarchy.parent)
            {
                if (parent.resolvedStyle.display == DisplayStyle.None || !parent.visible ||
                    parent.resolvedStyle.opacity == 0 || !element.worldBound.Overlaps(parent.worldBound))
                {
                    return false;
                }
            }
            return true;
        }

        private static string[] VisibleText(HybridCLRWindow window) => window.rootVisualElement.Query<Label>().ToList()
            .Where(IsVisible).Select(label => label.text ?? "").ToArray();

        private static IEnumerator ClickCurrentButton(HybridCLRWindow window, string name)
        {
            var root = window.rootVisualElement;
            yield return WaitFor(() => IsVisible(root.Q<Button>(name)), name);
            var button = root.Query<Button>(name).ToList().Single();
            Assert.That(button.enabledInHierarchy, Is.True);
            var point = button.worldBound.center;
            Assert.That(root.worldBound.Contains(point), Is.True);
            window.SendEvent(new Event { type = EventType.MouseDown, button = 0, clickCount = 1, mousePosition = point });
            window.SendEvent(new Event { type = EventType.MouseUp, button = 0, clickCount = 1, mousePosition = point });
            yield return null;
        }

        [UnityTest]
        public IEnumerator TransientProfileExplainsWhyOnlyInspectionIsAvailable()
        {
            RequireOwnedGuiHost();
            var profile = ScriptableObject.CreateInstance<HybridCLRBuildProfile>();
            var window = ScriptableObject.CreateInstance<HybridCLRWindow>();
            try
            {
                profile.name = "内存配置";
                SelectWindowProfile(window, profile);
                window.ShowUtility();
                window.position = new Rect(80, 40, 960, 560);
                window.Focus();
                var root = window.rootVisualElement;
                yield return WaitFor(() => IsVisible(root.Q("hybrid-save-row")), "临时配置说明");
                var hint = root.Q("hybrid-save-row").Q<Label>();
                Assert.That(hint.text, Does.Contain("不能保存").And.Contain("新建不会保留"));
                Assert.That(root.Q<Button>("hybrid-save").enabledInHierarchy, Is.False);
                Assert.That(root.Q<Button>("hybrid-base").enabledInHierarchy, Is.False);
                Assert.That(root.Q<Button>("hybrid-update").enabledInHierarchy, Is.False);
                Assert.That(root.Q<Button>("hybrid-inspect").enabledInHierarchy, Is.True);
                Assert.That(EditorUtility.IsPersistent(profile), Is.False);
            }
            finally
            {
                window.Close();
                UnityEngine.Object.DestroyImmediate(profile);
            }
        }

        [UnityTest]
        public IEnumerator NarrowWindowEditsOnlyTheSelectedProfileAndSavesExplicitly()
        {
            RequireOwnedGuiHost();
            var folder = NewToolRoot();
            var profile = HybridCLRProfileTools.Create(folder + "/Game.asset");
            var path = AssetDatabase.GetAssetPath(profile);
            var before = File.ReadAllBytes(path);
            var window = ScriptableObject.CreateInstance<HybridCLRWindow>();
            try
            {
                SelectWindowProfile(window, profile);
                window.ShowUtility();
                window.position = new Rect(80, 40, 360, 240);
                window.Focus();
                var root = window.rootVisualElement;
                TextField Input() => root.Q("hybrid-field-projectId")?.Q<TextField>();
                yield return WaitFor(() => IsVisible(Input()), "配置编辑控件");
                Assert.That(root.ClassListContains("yl-shell"), Is.True);
                Assert.That(Input().value, Is.EqualTo(profile.projectId));
                var settings = root.Q("hybrid-field-addressableSettings").Q<ObjectField>();
                yield return WaitFor(() => settings.labelElement.worldBound.height > 0, "依赖对象字段布局");
                var input = settings.Q(className: "unity-base-field__input");
                Assert.That(settings.labelElement.worldBound.xMin, Is.EqualTo(input.worldBound.xMin).Within(1f));
                var directory = root.Q("hybrid-field-generatedAssetDirectory");
                var folderField = directory.Q<TextField>();
                string originalFolder = folderField.value;
                const string DeepFolder = "Assets/Application/Data/Streaming/Preview/Generated/HotUpdate/Starport";
                folderField.value = DeepFolder;
                yield return WaitFor(() => folderField.labelElement.text.Contains("Starport"), "长路径目录名");
                Assert.That(directory.tooltip, Does.Contain(DeepFolder));
                Assert.That(profile.generatedAssetDirectory, Is.EqualTo(DeepFolder));
                folderField.value = originalFolder;
                yield return WaitFor(() => profile.generatedAssetDirectory == originalFolder &&
                    !folderField.labelElement.text.Contains("Starport"), "目录已恢复");
                Assert.That(IsVisible(root.Q("hybrid-inspect")), Is.False);
                Input().value = "game-revised";
                yield return WaitFor(() => profile.projectId == "game-revised", "应用编辑");
                CollectionAssert.AreEqual(before, File.ReadAllBytes(path));

                yield return ClickCurrentButton(window, "hybrid-tab-build");
                Assert.That(IsVisible(Input()), Is.False);
                Assert.That(root.Q("hybrid-base").enabledInHierarchy, Is.False);
                Assert.That(root.Q("hybrid-update").enabledInHierarchy, Is.False);
                Assert.That(root.Q("hybrid-inspect").enabledInHierarchy, Is.True);
                Assert.That(root.Q("hybrid-create").tooltip, Is.EqualTo("新建 HybridCLR 构建配置"));
                var localSave = root.Q<Button>("hybrid-save-before-build");
                Assert.That(localSave.enabledInHierarchy, Is.True);
                yield return WaitFor(() => IsVisible(localSave), "窄窗口构建页显示保存入口");
                Assert.That(root.panel.Pick(localSave.worldBound.center), Is.SameAs(localSave));
                yield return ClickCurrentButton(window, "hybrid-inspect");
                yield return WaitFor(() => IsVisible(root.Q("hybrid-copy")), "完整报告");
                yield return ClickCurrentButton(window, "hybrid-tab-profile");
                Assert.That(Input().value, Is.EqualTo("game-revised"));
                yield return ClickCurrentButton(window, "hybrid-save");
                Assert.That(EditorUtility.IsDirty(profile), Is.False);
                CollectionAssert.AreNotEqual(before, File.ReadAllBytes(path));

                Assert.That(root.Q("hybrid-base").enabledInHierarchy, Is.True);
                Assert.That(root.Q("hybrid-update").enabledInHierarchy, Is.True);

                var owner = HybridCLRProfileTools.Create(folder + "/Base.asset");
                root.Q("hybrid-field-baseProfile").Q<ObjectField>().value = owner;
                yield return WaitFor(() => profile.baseProfile == owner && EditorUtility.IsDirty(profile), "应用基座引用");
                AssetDatabase.SaveAssetIfDirty(profile);
                yield return WaitFor(() => root.Q("hybrid-update").enabledInHierarchy, "当前配置与基座都已保存");
                var bytes = File.ReadAllBytes(AssetDatabase.GetAssetPath(owner));
                owner.projectId = "base-revised";
                EditorUtility.SetDirty(owner);
                yield return WaitFor(() => !root.Q("hybrid-update").enabledInHierarchy, "引用的基座尚未保存");
                Assert.That(root.Q("hybrid-save-row").Q<Label>().text, Does.Contain("单独保存").And.Contain("基座"));
                Assert.That(root.Q<Button>("hybrid-save").enabledInHierarchy, Is.False);
                Assert.That(root.Q("hybrid-inspect").enabledInHierarchy, Is.True);
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(AssetDatabase.GetAssetPath(owner)));
                AssetDatabase.SaveAssetIfDirty(owner);
                yield return WaitFor(() => root.Q("hybrid-update").enabledInHierarchy, "显式保存基座后可核对内容更新");
                Assert.That(root.Q("hybrid-base").enabledInHierarchy, Is.False);

                var oldInput = Input();
                root.Q<ObjectField>("hybrid-profile").value = null;
                yield return WaitFor(() => IsVisible(root.Q("hybrid-empty")), "取消选择");
                Assert.That(root.Q<Button>("hybrid-save").enabledInHierarchy, Is.False);
                Assert.That(oldInput.panel, Is.Null);
                oldInput.value = "stale";
                Assert.That(profile.projectId, Is.EqualTo("game-revised"));
            }
            finally
            {
                Undo.ClearUndo(profile);
                window.Close();
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [UnityTest]
        public IEnumerator FormalPreflightButtonShowsTheRealFailedReportWithoutBuildingOrChangingSettings()
        {
            RequireOwnedGuiHost();
            var root = NewToolRoot();
            var profile = (HybridCLRBuildProfile)ProfileTool("Create", root + "/Profile.asset");
            BindOfficialSettings(root, profile);
            profile.schemaVersion = 1;
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssetIfDirty(profile);
            var bytes = File.ReadAllBytes(AssetDatabase.GetAssetPath(profile));
            var backend = PlayerSettings.GetScriptingBackend(BuildTargetGroup.Standalone);
            var window = ScriptableObject.CreateInstance<HybridCLRWindow>();
            try
            {
                SelectWindowProfile(window, profile);
                window.ShowUtility();
                window.position = new Rect(80, 40, 950, 800);
                window.Focus();
                yield return ClickCurrentButton(window, "hybrid-preflight");
                yield return null;
                var field = typeof(HybridCLRWindow).GetField("_result", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(field, Is.Not.Null);
                var result = field.GetValue(window);
                Assert.That(result, Is.Not.Null);
                var report = (HybridCLRBuildReport)result.GetType().GetProperty("Report").GetValue(result);
                Assert.That(report, Is.Not.Null);
                Assert.That(report.HasSucceeded, Is.False);
                Assert.That(report.Stages.Count, Is.EqualTo(1));
                Assert.That(report.Stages[0].Name, Is.EqualTo("Preflight"));
                Assert.That(report.Stages[0].HasSucceeded, Is.False);
                Assert.That(report.Stages[0].Error, Is.TypeOf<InvalidDataException>());
                Assert.That(report.ResourceBuild, Is.Null);
                yield return WaitFor(() => VisibleText(window).Contains("原生构建环境检查失败"), "预检结果");
                var texts = VisibleText(window);
                Assert.That(texts, Has.Some.EqualTo("原生构建环境检查失败"));
                Assert.That(texts, Has.Some.Contains(report.Stages[0].Error.Message));
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(AssetDatabase.GetAssetPath(profile)));
                Assert.That(PlayerSettings.GetScriptingBackend(BuildTargetGroup.Standalone), Is.EqualTo(backend));
                Assert.That(Directory.Exists(profile.generatedAssetDirectory), Is.False);
                Assert.That(Directory.Exists(profile.baselineDirectory), Is.False);
            }
            finally
            {
                window.Close();
                AssetDatabase.DeleteAsset(root);
            }
        }

        [UnityTest]
        public IEnumerator OpeningTheWindowDoesNotGenerateInstallOrSaveAnyAssets()
        {
            var settings = File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical("ProjectSettings/HybridCLRSettings.asset")) ? File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical("ProjectSettings/HybridCLRSettings.asset")) : null;
            var backend = PlayerSettings.GetScriptingBackend(BuildTargetGroup.Standalone);
            var window = ScriptableObject.CreateInstance<HybridCLRWindow>();
            try
            {
                window.Show();
                yield return null;
                Assert.That(EditorUtility.scriptCompilationFailed, Is.False);
                Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical("ProjectSettings/HybridCLRSettings.asset")), Is.EqualTo(settings != null));
                if (settings != null)
                {
                    CollectionAssert.AreEqual(settings, File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical("ProjectSettings/HybridCLRSettings.asset")));
                }

                Assert.That(PlayerSettings.GetScriptingBackend(BuildTargetGroup.Standalone), Is.EqualTo(backend));
            }
            finally
            {
                window.Close();
            }
        }
    }
}
