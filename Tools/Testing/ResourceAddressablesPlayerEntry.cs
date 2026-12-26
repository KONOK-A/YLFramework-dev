#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Build.DataBuilders;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.PackageManager;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.Initialization;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.AddressableAssets.ResourceProviders;
using UnityEngine.SceneManagement;
using YLFramework.Acceptance;
using YLFramework.Editor.Resource;
using YLFramework.Resource;

namespace YLFramework.Testing
{
    public static class ResourceAddressablesPlayerEntry
    {
        // Parent CLI owns the host/process lease. This method never opens the development project.
        public static void Execute()
        {
            var argv = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(argv, "-ylResourceAddressablesPlayerRequest");
            if (index < 0 || index + 1 >= argv.Length || Array.LastIndexOf(argv, "-ylResourceAddressablesPlayerRequest") != index)
                throw new InvalidOperationException("An explicit owned Resource Addressables Player request is required.");
            string requestPath = Path.GetFullPath(argv[index + 1]);
            RejectLinks(requestPath);
            var request = Read(requestPath);
            Validate(request, requestPath);
            string output = Text(request, "output");
            var report = new JObject
            {
                ["schemaVersion"] = 1, ["purpose"] = "YLResource.Addressables.PlayerBuild", ["status"] = "Failed",
                ["inputHash"] = Text(request, "inputHash"), ["hostId"] = Text(request, "hostId"),
                ["resultId"] = Text(request, "resultId"), ["workspaceId"] = Text(request, "workspaceId"),
                ["requestPath"] = requestPath, ["requestSha256"] = Hash(requestPath),
                ["unityVersion"] = Application.unityVersion, ["isEditor"] = Application.isEditor,
                ["isBatchMode"] = Application.isBatchMode, ["backend"] = "IL2CPP", ["target"] = "StandaloneWindows64",
                ["startedUtc"] = DateTime.UtcNow.ToString("o")
            };
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            report["pid"] = process.Id;
            int exitCode = 1;
            try
            {
                Build(request, report);
                report["status"] = "Built";
                exitCode = 0;
            }
            catch (Exception error)
            {
                report["error"] = error.ToString();
                Debug.LogException(error);
            }
            finally
            {
                report["finishedUtc"] = DateTime.UtcNow.ToString("o");
                WriteNew(output, report.ToString(Formatting.Indented));
                EditorApplication.Exit(exitCode);
            }
        }

        private static void Build(JObject request, JObject report)
        {
            Require(!EditorUtility.scriptCompilationFailed && !EditorApplication.isCompiling && !EditorApplication.isUpdating,
                "The owned host must have a successful settled compile.");
            Require(EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64 &&
                BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64),
                "PrerequisiteNotMet: launch the supported Windows x64 build target; do not fall back to Mono.");
            Require(!AddressableAssetSettingsDefaultObject.SettingsExists &&
                !EditorBuildSettings.TryGetConfigObject<AddressableAssetSettingsDefaultObject>(AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName, out _) &&
                !AssetDatabase.IsValidFolder(AddressableAssetSettingsDefaultObject.kDefaultConfigFolder) &&
                !Directory.Exists(Path.Combine(Project(), AddressableAssetSettingsDefaultObject.kDefaultConfigFolder)),
                "Use a fresh owned Player host; existing Addressables settings/configuration are not adopted or overwritten.");
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                Require(!scene.isDirty && scene.rootCount == 0, "Refusing to replace a dirty or nonempty host scene.");
            }
            string project = Project();
            string token = Guid.NewGuid().ToString("N");
            string shortToken = token.Substring(0, 8);
            string assets = "Assets/__YLResourceAA_" + shortToken;
            string playerRoot = Path.Combine(project, "P", shortToken);
            string remoteRoot = Path.Combine(project, "RA", shortToken, "Remote");
            string localRoot = Path.GetFullPath(Addressables.BuildPath);
            foreach (var path in new[] { Path.Combine(project, assets), playerRoot, remoteRoot })
                Require(!File.Exists(path) && !Directory.Exists(path), "Unknown build output exists: " + path);
            Require(!Directory.Exists(localRoot) || !Directory.EnumerateFileSystemEntries(localRoot).Any(),
                "Existing Addressables BuildPath bytes are not silently replaced.");
            RejectLinks(Path.GetDirectoryName(playerRoot));
            RejectLinks(Path.GetDirectoryName(remoteRoot));
            Directory.CreateDirectory(playerRoot);
            Directory.CreateDirectory(remoteRoot);
            Require(!string.IsNullOrEmpty(AssetDatabase.CreateFolder("Assets", assets.Substring("Assets/".Length))), "Fixture folder creation failed.");
            AssetDatabase.CreateFolder(assets, "AA");
            AssetDatabase.CreateFolder("Assets", "AddressableAssetsData");
            var beforeBackend = PlayerSettings.GetScriptingBackend(NamedBuildTarget.Standalone);
            var beforeStripping = PlayerSettings.GetManagedStrippingLevel(NamedBuildTarget.Standalone);
            var beforeScenes = EditorBuildSettings.scenes;
            string defaultObjectGuid = null;
            try
            {
                var settings = AddressableAssetSettings.Create(assets + "/AA", "Addressables", true, true);
                AddressableAssetSettingsDefaultObject.Settings = settings;
                defaultObjectGuid = AssetDatabase.AssetPathToGUID(AddressableAssetSettingsDefaultObject.kDefaultConfigFolder + "/DefaultObject.asset");
                settings.BuildAddressablesWithPlayerBuild = AddressableAssetSettings.PlayerBuildOption.DoNotBuildWithPlayer;
                settings.BuildRemoteCatalog = false;
                var encryptedRemoteGroup = (bool?)request["encryptedRemoteGroup"] == true;
                var verifiedSizeSnapshot = (bool?)request["verifiedSizeSnapshot"] == true;
                var heldDownload = (string)request["heldDownload"] ?? "";
                if (encryptedRemoteGroup) settings.DisableCatalogUpdateOnStartup = true;
                string catalogEncoding = Text(request, "catalogEncoding");
                string catalogName = catalogEncoding == "json" ? "catalog.json" : "catalog.bin";
#if UNITY_6000_3_OR_NEWER
                Require(catalogEncoding == "binary-v3", "The Unity 6 fixture requires Binary V3.");
                settings.CatalogProviderType = typeof(BinaryCatalogProvider);
                var builderType = typeof(BuildScriptSchemaDriven);
#else
#if ENABLE_BINARY_CATALOG
                Require(catalogEncoding == "binary-v1", "The requested catalog differs from the actual binary compile symbol.");
#else
                Require(catalogEncoding == "json", "Unity 2022 defaults to JSON without ENABLE_BINARY_CATALOG.");
#endif
                var builderType = typeof(BuildScriptPackedMode);
#endif
                int builder = settings.DataBuilders.FindIndex(value => value && value.GetType() == builderType);
                Require(builder >= 0, "The official Player content builder is unavailable: " + builderType.Name);
                settings.ActivePlayerDataBuilderIndex = builder;
                var local = settings.DefaultGroup;
                ConfigureGroup(settings, local, AddressableAssetSettings.kLocalBuildPath, AddressableAssetSettings.kLocalLoadPath);
                settings.profileSettings.CreateValue("AcceptanceRemoteBuild", remoteRoot.Replace('\\', '/'));
                settings.profileSettings.CreateValue("AcceptanceRemoteLoad", ResourceAddressablesPlayerProbe.RemotePrefix.TrimEnd('/'));
                var remote = settings.CreateGroup("AcceptanceRemote", false, false, false, null,
                    typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema));
                ConfigureGroup(settings, remote, "AcceptanceRemoteBuild", "AcceptanceRemoteLoad");
                File.WriteAllText(Path.Combine(project, assets, "Local.txt"), "local:" + token, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(project, assets, "Cached.txt"), "cached:" + token, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(project, assets, "Parallel.txt"), "parallel:" + token, new UTF8Encoding(false));
                AssetDatabase.ImportAsset(assets + "/Local.txt", ImportAssetOptions.ForceSynchronousImport);
                AssetDatabase.ImportAsset(assets + "/Cached.txt", ImportAssetOptions.ForceSynchronousImport);
                AssetDatabase.ImportAsset(assets + "/Parallel.txt", ImportAssetOptions.ForceSynchronousImport);
                settings.AddLabel(ResourceAddressablesPlayerProbe.BatchLabel);
                var text = Add(settings, local, assets + "/Local.txt", ResourceAddressablesPlayerProbe.TextKey);
                text.SetLabel(ResourceAddressablesPlayerProbe.BatchLabel, true);
                text.SetLabel(text.address, true, true);
                Add(settings, local, assets + "/Parallel.txt", ResourceAddressablesPlayerProbe.ParallelKey).SetLabel(ResourceAddressablesPlayerProbe.BatchLabel, true);
                var cached = Add(settings, remote, assets + "/Cached.txt", ResourceAddressablesPlayerProbe.CachedKey);
                AddressableAssetGroup protectedGroup = null;
                P0SizePackedBuilder sizeBuilder = null;
                if (encryptedRemoteGroup)
                {
                    settings.AddLabel(ResourceAddressablesPlayerProbe.SizeMixedLabel);
                    cached.SetLabel(ResourceAddressablesPlayerProbe.SizeMixedLabel, true);
                    text.SetLabel(ResourceAddressablesPlayerProbe.SizeMixedLabel, true);
                    protectedGroup = settings.CreateGroup("P0Protected", false, false, false, null, typeof(BundledAssetGroupSchema));
                    ConfigureGroup(settings, protectedGroup, "AcceptanceRemoteBuild", "AcceptanceRemoteLoad");
                    var schema = protectedGroup.GetSchema<BundledAssetGroupSchema>();
                    schema.BundleMode = BundledAssetGroupSchema.BundlePackingMode.PackTogether;
                    schema.UseAssetBundleCache = false;
                    foreach (var pair in new[] { ("SizeA", ResourceAddressablesPlayerProbe.SizeProtectedA), ("SizeB", ResourceAddressablesPlayerProbe.SizeProtectedB) })
                    {
                        string path = assets + "/" + pair.Item1 + ".txt";
                        WriteNew(Path.GetFullPath(path), pair.Item1 + ":" + token);
                        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                        Add(settings, protectedGroup, path, pair.Item2).SetLabel(ResourceAddressablesPlayerProbe.SizeMixedLabel, true);
                    }
                    if (heldDownload == "Separated")
                    {
                        var authored = new SerializedObject(schema);
                        var selection = authored.FindProperty("m_AssetBundleProviderType");
                        Require(selection != null, "Owned schema lacks its serialized provider choice.");
                        selection.FindPropertyRelative("m_AssemblyName").stringValue = typeof(P0HeldBundleProvider).Assembly.FullName;
                        selection.FindPropertyRelative("m_ClassName").stringValue = typeof(P0HeldBundleProvider).FullName;
                        authored.ApplyModifiedPropertiesWithoutUndo();
                        Require(schema.AssetBundleProviderType.Value == typeof(P0HeldBundleProvider), "The author choice is not the isolated Bundle Provider.");
                    }
                    if (verifiedSizeSnapshot || heldDownload == "Separated")
                    {
                        sizeBuilder = ScriptableObject.CreateInstance<P0SizePackedBuilder>();
                        sizeBuilder.ProtectedGroup = protectedGroup;
                        sizeBuilder.SeparateMount = heldDownload == "Separated";
                        AssetDatabase.CreateAsset(sizeBuilder, assets + "/P0SizePackedBuilder.asset");
                        Require(settings.AddDataBuilder(sizeBuilder), "Could not register the isolated Packed Builder hook.");
                        settings.ActivePlayerDataBuilderIndex = settings.DataBuilders.IndexOf(sizeBuilder);
                    }
                }
                AddressableAssetGroup unionGroup = null;
                var benchmarkClose = (bool?)request["scopeCloseBenchmark"] == true;
                string unionMeshPath = null;
                bool verifyExtraction = !benchmarkClose && !encryptedRemoteGroup;
                if (benchmarkClose)
                {
                    AddScopeCloseContent(settings, assets);
                }
                else if (!encryptedRemoteGroup)
                {
                    // 独立远端组使预下载无法提前填充直接加载所用的缓存。
                    var prepared = settings.CreateGroup("AcceptancePrepared", false, false, false, null,
                        typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema));
                    ConfigureGroup(settings, prepared, "AcceptanceRemoteBuild", "AcceptanceRemoteLoad");
                    var path = assets + "/Prepared.txt";
                    WriteNew(Path.GetFullPath(path), "prepared:" + token);
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                    Add(settings, prepared, path, ResourceAddressablesPlayerProbe.PreparedKey);
                    (unionGroup, unionMeshPath) = AddUnionContent(settings, assets, token, remoteRoot);
                }
                var clean = new GameObject("Acceptance clean Prefab");
                try
                {
                    new GameObject("Child").transform.SetParent(clean.transform, false);
                    Require(PrefabUtility.SaveAsPrefabAsset(clean, assets + "/Clean.prefab"), "Clean Prefab save failed.");
                }
                finally { UnityEngine.Object.DestroyImmediate(clean); }
                Add(settings, local, assets + "/Clean.prefab", ResourceAddressablesPlayerProbe.PrefabKey);
                var additive = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                new GameObject("Official AA additive marker");
                Require(EditorSceneManager.SaveScene(additive, assets + "/Additive.unity"), "Additive scene save failed.");
                Add(settings, local, assets + "/Additive.unity", ResourceAddressablesPlayerProbe.SceneKey);
                string bootPath = assets + "/" + ResourceAddressablesPlayerProbe.BootSceneName + ".unity";
                string builtInScenePath = string.Empty;
                if (catalogEncoding == "binary-v1")
                {
                    builtInScenePath = bootPath;
                    var builtInScene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                    Require(EditorSceneManager.SaveScene(builtInScene, builtInScenePath), "Built-in scene save failed.");
                    EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(builtInScenePath, true) };
                    Require(settings.groups.Any(group => group && group.GetSchema<PlayerDataGroupSchema>()?.IncludeBuildSettingsScenes == true),
                        "The default Player Data group must publish Build Settings scene aliases.");
                }
                var (guidOnly, addressOnly) = AddPublishedKeyContent(settings, assets, token);
                var packedSprite = AddPackedSprite(settings, assets, report);
                settings.AddLabel("unassigned-publication-label");
                AssetDatabase.SaveAssets();
                string catalogPath = Path.Combine(localRoot, catalogName);
                AddressablesPlayerBuildResult content;
                JArray files;
                const string PublishedNamespace = "YLFramework.Acceptance.Published";
                string names;
                if (verifyExtraction)
                {
                    (content, files) = BuildSharedContent(settings, unionGroup, unionMeshPath, localRoot,
                        remoteRoot, catalogPath, Text(request, "resultRoot"));
                    names = ResourceCodeGenerator.GenerateSource(settings, PublishedNamespace);
                }
                else
                {
                    names = ResourceCodeGenerator.GenerateSource(settings, PublishedNamespace);
                    AddressableAssetSettings.BuildPlayerContent(out content);
                    Require(content != null && string.IsNullOrEmpty(content.Error),
                        "Official BuildPlayerContent failed: " + content?.Error);
                    files = Inventory(localRoot, remoteRoot);
                }
                Require(File.Exists(catalogPath), "The requested catalog file was not written: " + catalogName);
                if (catalogEncoding != "json")
                {
                    using var catalog = new BinaryReader(File.OpenRead(catalogPath));
                    int magic = catalog.ReadInt32();
                    int formatVersion = catalog.ReadInt32();
                    Require(catalogEncoding == "binary-v3" ? magic == 0x0de38942 && formatVersion == 3 : formatVersion == 1,
                        "The binary catalog header does not match the requested format.");
                }
                if (encryptedRemoteGroup)
                {
                    string RelativeBundle(AddressableAssetGroup group)
                    {
                        string path = Path.GetFullPath(content.AssetBundleBuildResults.Single(bundle => bundle.SourceAssetGroup == group).FilePath);
                        Require(Inside(path, remoteRoot) && File.Exists(path), "Expected a real remote output owned by " + group.Name);
                        return path.Substring(remoteRoot.Length + 1).Replace('\\', '/');
                    }
                    report["p0ProtectedGroupGuid"] = protectedGroup.Guid;
                    report["p0ProtectedBundle"] = RelativeBundle(protectedGroup);
                    report["p0OrdinaryBundle"] = RelativeBundle(remote);
                    report["p0Catalog"] = catalogName;
                    report["p0PackedPlainBytes"] = sizeBuilder == null ? new FileInfo(Path.Combine(remoteRoot, (string)report["p0ProtectedBundle"])).Length : sizeBuilder.PackedPlainBytes;
                }
                Require(files.Any(file => (string)file["area"] == "aa" && ((string)file["path"]).EndsWith("settings.json", StringComparison.Ordinal)) &&
                    files.Any(file => (string)file["area"] == "aa" && ((string)file["path"]).Contains("catalog")) &&
                    files.Any(file => (string)file["area"] == "remote" && ((string)file["path"]).EndsWith(".bundle", StringComparison.Ordinal)),
                    "Official settings/catalog/remote bundle bytes are missing.");
                string fingerprint = ContentHash(files);
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(Addressables).Assembly);
                Require(package != null && package.version == Text(request, "addressablesVersion") && package.source == PackageSource.Registry,
                    "The loaded official registry Addressables package does not match the requested profile.");
                var sbp = UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages()
                    .Single(candidate => candidate.name == "com.unity.scriptablebuildpipeline");
                Require(sbp.version == Text(request, "scriptableBuildPipelineVersion") && sbp.source == PackageSource.Registry,
                    "The loaded Scriptable Build Pipeline package does not match the requested profile.");
                report["builderName"] = settings.ActivePlayerDataBuilder.GetType().Name;
                report["scriptableBuildPipelineSource"] = sbp.source.ToString();
                // Only the isolated test assembly consumes this generated source. Editor compilation does not reference it.
                const string GeneratedNames = "Assets/Acceptance/Runtime/PublishedResourceNames.cs";
                var generatedPath = Path.Combine(project, GeneratedNames);
                Require(!File.Exists(generatedPath + ".meta"), "Refusing an unknown generated source meta.");
                WriteNew(generatedPath, names);
                AssetDatabase.ImportAsset(GeneratedNames, ImportAssetOptions.ForceSynchronousImport);
                var identity = new ResourceAddressablesPlayerProbe.BuildIdentity
                {
                    buildToken = token, inputHash = Text(request, "inputHash"), contentHash = fingerprint,
                    unityVersion = Application.unityVersion, addressablesVersion = package.version, stripping = Text(request, "stripping"),
                    playerRoot = playerRoot, graphics = (bool)request["graphics"], hostId = Text(request, "hostId"),
                    resultId = Text(request, "resultId"), workspaceId = Text(request, "workspaceId"), buildFlavor = BuildFlavor(request),
                    scopeCloseBenchmark = benchmarkClose, encryptedRemoteGroup = encryptedRemoteGroup,
                    verifiedSizeSnapshot = verifiedSizeSnapshot, heldDownload = heldDownload, publishedSourceSha256 = Hash(generatedPath),
                    guidOnlyKey = guidOnly.guid, suppressedGuidKey = addressOnly.guid, packedSpriteGuid = packedSprite.guid,
                    packedResourceImageTypedTargets = true, catalogEncoding = catalogEncoding, catalogName = catalogName,
                    builtInScenePath = builtInScenePath, scriptableBuildPipelineVersion = sbp.version
                };
                var boot = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                new GameObject("Resource Addressables IL2CPP acceptance").AddComponent<ResourceAddressablesPlayerProbe>().Configure(identity);
                Require(EditorSceneManager.SaveScene(boot, bootPath), "Player boot scene save failed.");
                PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.IL2CPP);
                PlayerSettings.SetManagedStrippingLevel(NamedBuildTarget.Standalone, (ManagedStrippingLevel)Enum.Parse(typeof(ManagedStrippingLevel), identity.stripping));
                string executable = Path.Combine(playerRoot, "P.exe");
                report.Merge(JObject.FromObject(identity));
                report["purpose"] = "YLResource.Addressables.PlayerBuild";
                report["player"] = executable;
                report["remoteRoot"] = remoteRoot;
                report["localContentRoot"] = localRoot;
                report["files"] = files;
                report["addressablesOutputPath"] = content.OutputPath;
                report["addressablesAssemblyVersion"] = typeof(Addressables).Assembly.GetName().Version.ToString();
                report["addressablesSource"] = package.source.ToString();
                report["configuredGraphicsApis"] = JArray.FromObject(PlayerSettings.GetGraphicsAPIs(BuildTarget.StandaloneWindows64).Select(value => value.ToString()));
                report["nativeModule"] = Path.Combine(EditorApplication.applicationContentsPath, "PlaybackEngines", "windowsstandalonesupport");
                report["nativeModulePresent"] = Directory.Exists((string)report["nativeModule"]);
                string variations = Path.Combine((string)report["nativeModule"], "Variations");
                report["nativeVariations"] = JArray.FromObject(Directory.Exists(variations)
                    ? Directory.GetDirectories(variations).Select(Path.GetFileName).OrderBy(value => value, StringComparer.Ordinal).ToArray()
                    : Array.Empty<string>());
                string il2cpp = Path.Combine(EditorApplication.applicationContentsPath, "il2cpp", "build", "deploy", "il2cpp.exe");
                report["il2cppExecutable"] = il2cpp;
                report["il2cppExecutablePresent"] = File.Exists(il2cpp);
                report["backend"] = PlayerSettings.GetScriptingBackend(NamedBuildTarget.Standalone).ToString();
                report["stripping"] = PlayerSettings.GetManagedStrippingLevel(NamedBuildTarget.Standalone).ToString();
                report["manifestSha256"] = Hash(Path.Combine(project, "Packages", "manifest.json"));
                report["packageLockSha256"] = Hash(Path.Combine(project, "Packages", "packages-lock.json"));
                Require((string)report["backend"] == "IL2CPP" && (string)report["stripping"] == identity.stripping,
                    "The actual Player backend/stripping settings differ from the acceptance request.");
                var build = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { bootPath },
                    locationPathName = executable,
                    target = BuildTarget.StandaloneWindows64,
                    options = BuildOptions.StrictMode | (identity.buildFlavor == "Development" ? BuildOptions.Development : BuildOptions.None),
                    extraScriptingDefines = new[] { ResourceAddressablesPlayerProbe.Define }
                });
                report["buildResult"] = build.summary.result.ToString();
                report["buildErrors"] = build.summary.totalErrors;
                report["buildWarnings"] = build.summary.totalWarnings;
                report["buildDurationSeconds"] = build.summary.totalTime.TotalSeconds;
                report["buildMessages"] = JArray.FromObject(build.steps.SelectMany(step => step.messages)
                    .Where(message => message.type == LogType.Error || message.type == LogType.Exception).Select(message => message.content));
                Require(build.summary.result == BuildResult.Succeeded && build.summary.totalErrors == 0,
                    "Actual IL2CPP BuildPlayer failed; native SDK/compiler/license prerequisites must be resolved, never bypassed.");
                Require(Hash(generatedPath) == identity.publishedSourceSha256, "The generated consumer source changed during the build.");
                string streaming = Path.Combine(playerRoot, "P_Data", "StreamingAssets", "aa");
                foreach (var file in files.Where(file => (string)file["area"] == "aa"))
                {
                    string deployed = Path.Combine(streaming, (string)file["path"]);
                    Require(File.Exists(deployed) && Hash(deployed) == (string)file["sha256"],
                        "The official AA build processor did not deploy matching StreamingAssets/aa bytes: " + deployed);
                }
                if (verifyExtraction)
                {
                    Require(ContentHash(Inventory(streaming, remoteRoot)) == fingerprint,
                        "The deployed Player and remote files must exactly match build B.");
                }
                string native = Path.Combine(playerRoot, "GameAssembly.dll");
                string metadata = Path.Combine(playerRoot, "P_Data", "il2cpp_data", "Metadata", "global-metadata.dat");
                Require(File.Exists(executable) && File.Exists(native) && File.Exists(metadata), "Actual IL2CPP binary/metadata artifacts are missing.");
                report["streamingAssetsAa"] = streaming;
                report["playerSha256"] = Hash(executable);
                report["gameAssemblySha256"] = Hash(native);
                report["metadataSha256"] = Hash(metadata);
                report["runtimeAssembly"] = typeof(ResourceSystem).Assembly.GetName().Name;
                report["probeAssembly"] = typeof(ResourceAddressablesPlayerProbe).Assembly.GetName().Name;
                report["fixtureAssets"] = assets;
                WriteNew(Path.Combine(playerRoot, ResourceAddressablesPlayerProbe.ManifestName), JsonUtility.ToJson(identity, true));
            }
            finally
            {
                PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, beforeBackend);
                PlayerSettings.SetManagedStrippingLevel(NamedBuildTarget.Standalone, beforeStripping);
                if ((string)request["catalogEncoding"] == "binary-v1")
                {
                    EditorBuildSettings.scenes = beforeScenes;
                }
                if (defaultObjectGuid != null)
                {
                    string path = AddressableAssetSettingsDefaultObject.kDefaultConfigFolder + "/DefaultObject.asset";
                    Require(AssetDatabase.AssetPathToGUID(path) == defaultObjectGuid, "The generated Addressables default object changed identity.");
                    AddressableAssetSettingsDefaultObject.Settings = null;
                    EditorBuildSettings.RemoveConfigObject(AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName);
                    Require(AssetDatabase.DeleteAsset(path), "The owned default-object output did not retire.");
                }
                AssetDatabase.SaveAssets();
            }
            VerifyHostInputs(request);
        }

        private static void AddScopeCloseContent(AddressableAssetSettings settings, string assets)
        {
            var folder = assets + "/ScopeClose";
            AssetDatabase.CreateFolder(assets, "ScopeClose");
            var group = settings.CreateGroup("AcceptanceScopeClose", false, false, false, null, typeof(BundledAssetGroupSchema));
            ConfigureGroup(settings, group, AddressableAssetSettings.kLocalBuildPath, AddressableAssetSettings.kLocalLoadPath);
            group.GetSchema<BundledAssetGroupSchema>().BundleMode = BundledAssetGroupSchema.BundlePackingMode.PackTogether;
            for (int index = 0; index < ResourceAddressablesPlayerProbe.ScopeCloseAssetCount; index++)
            {
                string path = folder + "/" + ResourceAddressablesPlayerProbe.ScopeCloseAssetName(index) + ".txt";
                WriteNew(Path.GetFullPath(path), ResourceAddressablesPlayerProbe.ScopeCloseKey(index));
            }
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            for (int index = 0; index < ResourceAddressablesPlayerProbe.ScopeCloseAssetCount; index++)
            {
                string path = folder + "/" + ResourceAddressablesPlayerProbe.ScopeCloseAssetName(index) + ".txt";
                Add(settings, group, path, ResourceAddressablesPlayerProbe.ScopeCloseKey(index));
            }
        }

        private const string SharedAddress = "acceptance/union/shared";

        private static (AddressablesPlayerBuildResult Content, JArray Files) BuildSharedContent(
            AddressableAssetSettings settings, AddressableAssetGroup group, string meshPath, string localRoot,
            string remoteRoot, string catalogPath, string resultRoot)
        {
            string root = Path.Combine(resultRoot, "SharedExtraction");
            RejectLinks(root);
            Require(!Directory.Exists(root) && !File.Exists(root), "Shared extraction evidence already exists.");
            string guid = AssetDatabase.AssetPathToGUID(meshPath);
            Require(!string.IsNullOrEmpty(guid) && settings.FindAssetEntry(guid, true) == null,
                "The shared Mesh must start outside Addressables.");

            var first = BuildStage("A", false);
            var duplicate = first.Analysis.Duplicates.Single(item => item.Guid == guid);
            var extraction = first.Analysis.PrepareExtraction(settings, new[] { duplicate });
            var preview = extraction.Review(group, new Dictionary<string, string> { [guid] = SharedAddress });
            Require(preview.Errors.Count == 0 && preview.HasChanges && preview.Rows.Count == 1 &&
                preview.Packing != null && extraction.RemoteWarning == null,
                "Expected one eligible remote Mesh extraction.");
            var row = preview.Rows.Single();
            Require(row.Guid == guid && !row.OldGroup && row.NewGroup == group && row.NewAddress == SharedAddress &&
                row.NewLabels.Count == 0, "The preview must register only the shared Mesh.");
            int added = extraction.Apply();
            var entry = settings.FindAssetEntry(guid);
            Require(added == 1 && entry?.parentGroup == group && entry.address == SharedAddress &&
                entry.labels.Count == 0,
                "Workbench extraction did not register the expected Mesh.");
            AssetDatabase.SaveAssetIfDirty(group);
            AssetDatabase.SaveAssetIfDirty(settings);
            WriteNew(Path.Combine(root, "extraction.json"), JsonConvert.SerializeObject(new
            {
                meshGuid = guid,
                fromLayoutSha256 = first.Analysis.Digest,
                previewAddress = row.NewAddress,
                packing = preview.Packing.Summary,
                targetGroup = row.NewGroup.Guid,
                added,
                entry.address
            }, Formatting.Indented));

            var second = BuildStage("B", true);
            Require(first.Analysis.Digest != second.Analysis.Digest &&
                ResourceBuildLayoutReader.IsUnchanged(first.Analysis.ReportPath, first.Analysis.Digest) &&
                ContentHash(first.Files) != ContentHash(second.Files), "Missing distinct A/B build evidence.");
            return (second.Content, second.Files);

            (ResourceBuildAnalysis Analysis, AddressablesPlayerBuildResult Content, JArray Files)
                BuildStage(string stage, bool extracted)
            {
                string folder = Path.Combine(root, stage);
                RejectLinks(folder);
                Require(!Directory.Exists(folder), "Stage archive already exists.");
                Directory.CreateDirectory(folder);
                Require(!Directory.EnumerateFiles(remoteRoot, "*", SearchOption.AllDirectories).Any() &&
                    (!Directory.Exists(localRoot) ||
                        !Directory.EnumerateFiles(localRoot, "*", SearchOption.AllDirectories).Any()),
                    "Only empty content roots may receive the next build.");
                var (report, analysis) = BuildWithLayout(settings, folder);
                var content = report.Result;
                var files = Inventory(localRoot, remoteRoot);
                var runtime = JsonUtility.FromJson<ResourceManagerRuntimeData>(File.ReadAllText(content.OutputPath));
                Require(Path.GetFullPath(content.OutputPath) == Path.Combine(localRoot, "settings.json") &&
                    Path.GetFileName(runtime.CatalogLocations.Single().InternalId) == Path.GetFileName(catalogPath),
                    "The built runtime settings must select this stage's Catalog.");
                var routes = VerifyUnionCatalog(analysis, group, guid, catalogPath, extracted);
                ArchiveStage(content, files, localRoot, remoteRoot, folder, move: !extracted);

                // 保留可核对的构建身份与依赖，不将含 Profile 和加载地址的原始报告写入摘要。
                var layout = analysis.Layout;
                var evidence = new
                {
                    stage,
                    layout.UnityVersion,
                    layout.PackageVersion,
                    layout.BuildResultHash,
                    report.SettingsGuid,
                    layoutFile = Path.GetFileName(analysis.ReportPath),
                    layoutSha256 = analysis.Digest,
                    stateSha256 = Hash(report.ContentStatePath),
                    catalogSha256 = Hash(Path.Combine(folder, "aa", Path.GetFileName(catalogPath))),
                    contentHash = ContentHash(files),
                    files,
                    meshGuid = guid,
                    meshAddress = settings.FindAssetEntry(guid)?.address,
                    duplicates = analysis.Duplicates.Where(item => item.Guid == guid).SelectMany(item => item.Objects)
                        .Select(item => new { item.LocalId, item.ExtraBytes, copies = item.Bundles.Count }),
                    catalogDependencies = routes,
                    bundles = analysis.Bundles.Select(bundle => new
                    {
                        bundle.Data.Name,
                        bundle.GroupName,
                        bundle.Size,
                        dependencies = bundle.Dependencies.Select(other => other.Data.Name),
                        assets = bundle.Assets.Select(asset => new { asset.Guid, asset.Path, asset.Implicit })
                    })
                };
                WriteNew(Path.Combine(folder, "summary.json"),
                    JsonConvert.SerializeObject(evidence, Formatting.Indented));
                return (analysis, content, files);
            }
        }

        private static (ResourceEditorBuildReport Report, ResourceBuildAnalysis Analysis) BuildWithLayout(
            AddressableAssetSettings settings, string folder)
        {
            bool generate = ProjectConfigData.GenerateBuildLayout;
            string[] before = null;
            ResourceBuildAnalysis analysis = null;
            try
            {
                ProjectConfigData.GenerateBuildLayout = true;
                // 两版 SDK 的报告文件名只精确到秒，构建 B 必须避开 A 的时间戳。
                System.Threading.Thread.Sleep(1050 - DateTime.Now.Millisecond);
                string reports = Path.GetFullPath(Addressables.BuildReportPath);
                RejectLinks(reports);
                string stamp = "buildlayout_" + DateTime.Now.ToString("yyyy.MM.dd.HH.mm.ss",
                    System.Globalization.CultureInfo.InvariantCulture);
                Require(Inside(reports, Project()) && (!Directory.Exists(reports) ||
                    !Directory.EnumerateFiles(reports, "buildlayout_*")
                        .Any(path => string.CompareOrdinal(Path.GetFileNameWithoutExtension(path), stamp) >= 0)),
                    "The current report timestamp may overwrite an existing file.");
                before = ResourceBuildLayoutReader.CaptureReports();
                Require(before != null, "The official build report history is unavailable.");
                var report = ResourceEditorOperations.BuildContent(settings, Path.Combine(folder, "state.bin"));
                analysis = ResourceBuildLayoutReader.Associate(settings, report, before, out var reason);
                Require(analysis != null && analysis.IsLinked, reason ?? "The build report was not linked.");
                return (report, analysis);
            }
            finally
            {
                ProjectConfigData.GenerateBuildLayout = generate;
                var paths = ProjectConfigData.BuildReportFilePaths;
                if (analysis != null && paths.Count == before.Length + 1 &&
                    paths.Take(before.Length).SequenceEqual(before) &&
                    Path.GetFullPath(paths[before.Length]) == analysis.ReportPath)
                {
                    ProjectConfigData.RemoveBuildReportFilePathAtIndex(before.Length);
                }
            }
        }

        private static Dictionary<string, string[]> VerifyUnionCatalog(ResourceBuildAnalysis analysis,
            AddressableAssetGroup group, string guid, string catalogPath, bool extracted)
        {
            var union = analysis.Bundles.Where(bundle => bundle.Data.Group?.Guid == group.Guid).ToArray();
            Require(union.Length == (extracted ? 3 : 2), "Unexpected number of separately packed union assets.");
            var copies = analysis.Bundles.Where(bundle => bundle.Assets.Any(asset => asset.Guid == guid)).ToArray();
            var duplicate = analysis.Duplicates.SingleOrDefault(item => item.Guid == guid);
            ResourceBuildAnalysis.Bundle shared = null;
            if (extracted)
            {
                shared = copies.Single();
                Require(duplicate == null && union.Contains(shared) && shared.Dependents.Count == 2 &&
                    shared.Assets.Any(asset => asset.Guid == guid && !asset.Implicit),
                    "B must have one explicitly registered Mesh Bundle shared by both Prefabs.");
            }
            else
            {
                Require(duplicate != null && duplicate.Objects.Single().Bundles.Count == 2 &&
                    duplicate.Bundles.Count == 2 && copies.Length == 2 && copies.All(union.Contains),
                    "A must prove duplication of the same Mesh object in two different Prefab Bundles.");
            }

            // 读取本次落盘的 Catalog，使用官方定位器复核实际资源键，避免注册到全局 Addressables。
            var data = ResourceContentUpdateAuthoring.ReadCatalogData(catalogPath);
            var factory = data.GetType().GetMethod("CreateCustomLocator",
                BindingFlags.Instance | BindingFlags.NonPublic,
                null, new[] { typeof(string), typeof(string) }, null);
            Require(factory != null, "Missing official Catalog locator factory.");
            var locator = (IResourceLocator)factory.Invoke(data, new object[] { "AcceptanceUnion", null });
            var routes = new Dictionary<string, string[]>();
            if (extracted)
            {
                CheckKey(SharedAddress, typeof(Mesh), shared);
            }
            else
            {
                Require(!locator.Locate(SharedAddress, typeof(Mesh), out _), "A already publishes a shared Mesh.");
            }
            var keys = new[] { ResourceAddressablesPlayerProbe.LoginKey, ResourceAddressablesPlayerProbe.ShopKey };
            foreach (string key in keys)
            {
                var entry = group.entries.Single(item => item.address == key);
                var panel = union.Single(bundle =>
                    bundle.Assets.Any(asset => !asset.Implicit && asset.Guid == entry.guid));
                if (extracted)
                {
                    Require(panel != shared && panel.Dependencies.Contains(shared),
                        "Missing shared Mesh dependency in B.");
                }
                else
                {
                    Require(panel.Assets.Any(asset => asset.Implicit && asset.Guid == guid) &&
                        duplicate.Sources(panel).Single().Guid == entry.guid, "Missing Mesh source in A.");
                }
                CheckKey(key, typeof(GameObject), panel);
                if (key == ResourceAddressablesPlayerProbe.ShopKey)
                {
                    CheckKey(ResourceAddressablesPlayerProbe.ShopLabel, typeof(GameObject), panel);
                }
            }
            return routes;

            void CheckKey(string key, Type type, ResourceBuildAnalysis.Bundle owner)
            {
                Require(locator.Locate(key, type, out var locations) && locations.Count == 1,
                    "Missing or ambiguous union Catalog key.");
                const string Prefix = ResourceAddressablesPlayerProbe.RemotePrefix;
                var paths = locations.Single().Dependencies.Select(location => location.InternalId)
                    .Where(path => path.StartsWith(Prefix, StringComparison.Ordinal))
                    .Select(path => path.Substring(Prefix.Length))
                    .OrderBy(path => path, StringComparer.Ordinal).ToArray();
                var expected = new HashSet<string> { owner.Data.Name.Replace('\\', '/') };
                if (shared != null)
                {
                    expected.Add(shared.Data.Name.Replace('\\', '/'));
                }
                Require(expected.SetEquals(paths), "Union Catalog routes differ from the verified layout.");
                routes.Add(key, paths);
            }
        }

        private static void ArchiveStage(AddressablesPlayerBuildResult content, JArray files, string localRoot,
            string remoteRoot, string folder, bool move)
        {
            // 只迁出本次构建可核对的文件。两个 SDK 的 link.xml 都由官方 LinkXmlGenerator 直接写入。
            var registered = content.FileRegistry.GetFilePaths().Select(Path.GetFullPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            registered.Add(Path.Combine(localRoot, "AddressablesLink", "link.xml"));
            var bundles = content.AssetBundleBuildResults.Select(item => Path.GetFullPath(item.FilePath))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var paths = new List<(string Source, string Destination, string Hash)>();
            foreach (var file in files)
            {
                string area = (string)file["area"];
                string path = (string)file["path"];
                string root = area == "remote" ? remoteRoot : localRoot;
                string source = Path.GetFullPath(Path.Combine(root, path));
                string destination = Path.GetFullPath(Path.Combine(folder, area, path));
                Require(Inside(source, root) && Inside(destination, folder), "Escaping stage output path.");
                bool bundle = path.EndsWith(".bundle", StringComparison.Ordinal);
                Require(bundle ? bundles.Remove(source) : registered.Contains(source),
                    "Unowned content in stage output.");
                paths.Add((source, destination, (string)file["sha256"]));
            }
            Require(bundles.Count == 0, "Official Bundle output differs from the stage inventory.");
            foreach (var (source, destination, digest) in paths)
            {
                RejectLinks(destination);
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                Require(Hash(source) == digest, "Stage output changed before archiving.");
                if (move)
                {
                    File.Move(source, destination);
                }
                else
                {
                    File.Copy(source, destination);
                }
                Require(Hash(destination) == digest, "Archived bytes differ from the official stage output.");
            }
        }

        private static (AddressableAssetGroup Group, string MeshPath) AddUnionContent(
            AddressableAssetSettings settings, string assets, string token, string remoteRoot)
        {
            // A 只登记两个入口，B 通过工作台提取共用网格。仅第二个入口带标签。
            var group = settings.CreateGroup("AcceptanceUnion", false, false, false, null,
                typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema));
            settings.DisableCatalogUpdateOnStartup = true;
            settings.profileSettings.SetValue(settings.activeProfileId, AddressableAssetSettings.kRemoteBuildPath,
                remoteRoot.Replace('\\', '/'));
            settings.profileSettings.SetValue(settings.activeProfileId, AddressableAssetSettings.kRemoteLoadPath,
                ResourceAddressablesPlayerProbe.RemotePrefix.TrimEnd('/'));
            ConfigureGroup(settings, group, AddressableAssetSettings.kRemoteBuildPath,
                AddressableAssetSettings.kRemoteLoadPath);
            var schema = group.GetSchema<BundledAssetGroupSchema>();
            schema.BundleMode = BundledAssetGroupSchema.BundlePackingMode.PackSeparately;
            var mesh = new Mesh
            {
                name = "shared-" + token,
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up },
                triangles = new[] { 0, 1, 2 }
            };
            var meshPath = assets + "/Shared.asset";
            AssetDatabase.CreateAsset(mesh, meshPath);
            AddPrefab("Login", ResourceAddressablesPlayerProbe.LoginKey);
            var shop = AddPrefab("Shop", ResourceAddressablesPlayerProbe.ShopKey);
            const string Label = ResourceAddressablesPlayerProbe.ShopLabel;
            settings.AddLabel(Label);
            Require(shop.SetLabel(Label, true), "The second preparation key must be a published label.");
            return (group, meshPath);

            AddressableAssetEntry AddPrefab(string name, string key)
            {
                var root = new GameObject(name);
                try
                {
                    root.AddComponent<MeshFilter>().sharedMesh = mesh;
                    string path = assets + "/" + name + ".prefab";
                    Require(PrefabUtility.SaveAsPrefabAsset(root, path), "Failed to create " + name);
                    return Add(settings, group, path, key);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(root);
                }
            }
        }

        private static AddressableAssetEntry AddPackedSprite(AddressableAssetSettings settings, string assets, JObject report)
        {
            const string Name = ResourceAddressablesPlayerProbe.PackedSpriteName;
            string path = assets + "/" + Name + ".png";
            string fullPath = Path.GetFullPath(path);
            // Deterministic RGBA gradient PNG; no dependence on the batch Editor's graphics device.
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAA0AAAAHCAYAAADTcMcaAAAAjUlEQVR42hXLMQ0DIQAAQCzUApWABVIHWCCpAlIHDDWABZYKwALTG/oew40XQvjcDyKJTKHS6Awmi00IT4lIIlOoNDqDyWI/T3pJRBKZQqXRGUwW+3XSWyKSyBQqjc5gstjvk74SkUSmUGl0BpPF/p70k4gkMoVKozOYLPbvpEsiksgUKo3OYLLY1+f+Az/Uzz7AaIJtAAAAAElFTkSuQmCC");
            RejectLinks(fullPath);
            using (var stream = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(png, 0, png.Length);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            Require(importer != null, "Packed Sprite fixture must have a real PNG TextureImporter.");
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.spritePixelsPerUnit = ResourceAddressablesPlayerProbe.PackedSpritePixelsPerUnit;
            importer.npotScale = TextureImporterNPOTScale.None;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.mipmapEnabled = false;
            importer.SaveAndReimport();

            var imported = AssetDatabase.LoadAllAssetsAtPath(path);
            var texture = imported.OfType<Texture2D>().Single();
            var sprite = imported.OfType<Sprite>().Single();
            Require(texture && sprite && texture.name == Name && sprite.name == Name && sprite.texture == texture &&
                texture.width == ResourceAddressablesPlayerProbe.PackedSpriteWidth && texture.height == ResourceAddressablesPlayerProbe.PackedSpriteHeight &&
                sprite.pixelsPerUnit == ResourceAddressablesPlayerProbe.PackedSpritePixelsPerUnit,
                "Packed PNG did not import as the intended single Sprite with its Texture2D.");

            // Keep the fixture out of the text label and the existing benchmark bundles.
            var group = settings.CreateGroup("AcceptancePackedSprite", false, false, false, null, typeof(BundledAssetGroupSchema));
            ConfigureGroup(settings, group, AddressableAssetSettings.kLocalBuildPath, AddressableAssetSettings.kLocalLoadPath);
            var schema = group.GetSchema<BundledAssetGroupSchema>();
            schema.IncludeAddressInCatalog = true;
            schema.IncludeGUIDInCatalog = true;
            var entry = Add(settings, group, path, ResourceAddressablesPlayerProbe.PackedSpriteAddress);
            report["packedSpriteFixture"] = new JObject
            {
                ["assetPath"] = path, ["assetName"] = Name, ["address"] = entry.address, ["guid"] = entry.guid,
                ["pngSha256"] = Hash(fullPath), ["mainAssetType"] = AssetDatabase.GetMainAssetTypeAtPath(path).FullName,
                ["importedTypes"] = JArray.FromObject(imported.Select(asset => asset.GetType().FullName)),
                ["width"] = texture.width, ["height"] = texture.height, ["pixelsPerUnit"] = sprite.pixelsPerUnit
            };
            return entry;
        }

        private static (AddressableAssetEntry GuidOnly, AddressableAssetEntry AddressOnly) AddPublishedKeyContent(
            AddressableAssetSettings settings, string assets, string token)
        {
            BundledAssetGroupSchema Schema(AddressableAssetEntry entry) => entry.parentGroup.GetSchema<BundledAssetGroupSchema>();

            var guidOnly = AddText("GuidOnly", ResourceAddressablesPlayerProbe.SuppressedAddress, "guid-only:");
            Schema(guidOnly).IncludeAddressInCatalog = false;
            var addressOnly = AddText("AddressOnly", "acceptance/published/address-only", "address-only:");
            Schema(addressOnly).IncludeGUIDInCatalog = false;
            var noLabels = AddText("NoLabels", "acceptance/published/no-labels", "no-labels:");
            Schema(noLabels).IncludeLabelsInCatalog = false;
            noLabels.SetLabel(ResourceAddressablesPlayerProbe.BatchLabel, true);
            noLabels.SetLabel(ResourceAddressablesPlayerProbe.SuppressedLabel, true, true);
            var excluded = AddText("Excluded", ResourceAddressablesPlayerProbe.ExcludedAddress, "excluded:");
#if UNITY_6000_3_OR_NEWER
            excluded.parentGroup.IncludeInBuild = false;
#else
            Schema(excluded).IncludeInBuild = false;
#endif
            return (guidOnly, addressOnly);

            AddressableAssetEntry AddText(string name, string key, string payload)
            {
                var group = settings.CreateGroup("Acceptance" + name, false, false, false, null, typeof(BundledAssetGroupSchema));
                ConfigureGroup(settings, group, AddressableAssetSettings.kLocalBuildPath, AddressableAssetSettings.kLocalLoadPath);
                var path = assets + "/" + name + ".txt";
                WriteNew(Path.GetFullPath(path), payload + token);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                return Add(settings, group, path, key);
            }
        }

        private static void ConfigureGroup(AddressableAssetSettings settings, AddressableAssetGroup group, string build, string load)
        {
            var schema = group.GetSchema<BundledAssetGroupSchema>();
            Require(schema != null, "Official packed bundle schema is missing.");
#if UNITY_6000_3_OR_NEWER
            group.IncludeInBuild = true;
            schema.IsEnabled = true;
            schema.UseDefaultSchemaSettings = false;
#else
            schema.IncludeInBuild = true;
#endif
            schema.Compression = BundledAssetGroupSchema.BundleCompressionMode.LZ4;
            schema.UseAssetBundleCache = true;
            schema.UseAssetBundleCrc = true;
            schema.UseAssetBundleCrcForCachedBundles = true;
            schema.BuildPath.SetVariableByName(settings, build);
            schema.LoadPath.SetVariableByName(settings, load);
        }

        private static AddressableAssetEntry Add(AddressableAssetSettings settings, AddressableAssetGroup group, string path, string key)
        {
            string guid = AssetDatabase.AssetPathToGUID(path);
            Require(!string.IsNullOrEmpty(guid), "Fixture asset GUID is missing: " + path);
            var entry = settings.CreateOrMoveEntry(guid, group);
            entry.address = key;
            return entry;
        }

        private static JArray Inventory(string aa, string remote)
        {
            var result = new JArray();
            foreach (var pair in new[] { (Area: "aa", Root: aa), (Area: "remote", Root: remote) })
                foreach (string path in Directory.GetFiles(pair.Root, "*", SearchOption.AllDirectories).OrderBy(value => value, StringComparer.Ordinal))
                {
                    RejectLinks(path);
                    result.Add(new JObject { ["area"] = pair.Area, ["path"] = path.Substring(pair.Root.TrimEnd('\\', '/').Length + 1).Replace('\\', '/'),
                        ["sha256"] = Hash(path), ["bytes"] = new FileInfo(path).Length });
                }
            return result;
        }

        private static string ContentHash(JArray files)
        {
            string text = string.Concat(files.OrderBy(file => (string)file["area"] + "/" + (string)file["path"], StringComparer.Ordinal)
                .Select(file => (string)file["area"] + "/" + (string)file["path"] + "\0" + (string)file["sha256"] + "\n"));
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "").ToLowerInvariant();
        }

        private static void Validate(JObject request, string requestPath)
        {
            Require(Application.isBatchMode && !EditorApplication.isPlaying && !EditorApplication.isPlayingOrWillChangePlaymode,
                "Only a dedicated batch Editor host may perform this acceptance build.");
            Require(request["schemaVersion"]?.Type == JTokenType.Integer && (int)request["schemaVersion"] == 1 &&
                Text(request, "purpose") == "YLResource.Addressables.PlayerBuildRequest" && Text(request, "backend") == "IL2CPP" &&
                Text(request, "unityVersion") == Application.unityVersion && request["graphics"]?.Type == JTokenType.Boolean &&
                Regex.IsMatch(Text(request, "inputHash"), "^[0-9a-f]{64}$") &&
                new[] { "Minimal", "Low", "Medium", "High" }.Contains(Text(request, "stripping")) &&
                (BuildFlavor(request) == "Release" || BuildFlavor(request) == "Development"), "Invalid explicit IL2CPP Player request.");
            Require(request["scopeCloseBenchmark"] == null || request["scopeCloseBenchmark"].Type == JTokenType.Boolean,
                "Scope close measurement requires an explicit Boolean option.");
            Require((bool?)request["scopeCloseBenchmark"] != true || (BuildFlavor(request) == "Release" && (bool)request["graphics"]),
                "Scope close measurement uses the Release Player with an actual graphics device.");
            Require(request["encryptedRemoteGroup"] == null || request["encryptedRemoteGroup"].Type == JTokenType.Boolean,
                "Encryption experiment requires an explicit Boolean option.");
            Require((bool?)request["encryptedRemoteGroup"] != true || (BuildFlavor(request) == "Release" && (bool)request["graphics"] && (bool?)request["scopeCloseBenchmark"] != true),
                "Encryption experiment uses a dedicated graphics Release workload.");
            Require((request["verifiedSizeSnapshot"] == null || request["verifiedSizeSnapshot"].Type == JTokenType.Boolean) &&
                ((bool?)request["verifiedSizeSnapshot"] != true || (bool?)request["encryptedRemoteGroup"] == true),
                "Verified size snapshot requires the isolated experiment.");
            var held = (string)request["heldDownload"] ?? "";
            Require(held == "" || ((held == "Stock" || held == "Separated") && (bool?)request["encryptedRemoteGroup"] == true && (bool?)request["verifiedSizeSnapshot"] != true),
                "Only one isolated P0 workload may be selected.");
            string project = Project();
            string result = Path.GetFullPath(Text(request, "resultRoot"));
            string output = Path.GetFullPath(Text(request, "output"));
            Require(Inside(requestPath, result) && Inside(output, result) && Directory.Exists(Path.GetDirectoryName(output)) && !File.Exists(output),
                "Build request/report must be new owned result files.");
            RejectLinks(project); RejectLinks(result); RejectLinks(output);
            var host = Read(Path.Combine(project, ".yl-owner.json"));
            var owner = Read(Path.Combine(result, ".yl-owner.json"));
            var workspace = Read(Path.Combine(Directory.GetParent(project).Parent.FullName, ".yl-workspace.json"));
            foreach (var row in new[] { host, owner })
                Require((int)row["schemaVersion"] == 1 && Text(row, "purpose") == "YLTesting.Directory" &&
                    Text(row, "workspaceId") == Text(request, "workspaceId"), "Owned directory identity differs.");
            Require(Text(host, "kind") == "Host" && Text(host, "path") == project && Text(host, "id") == Text(request, "hostId") &&
                Text(owner, "kind") == "Result" && Text(owner, "path") == result && Text(owner, "id") == Text(request, "resultId") &&
                Text(workspace, "purpose") == "YLTesting.Workspace" && Text(workspace, "id") == Text(request, "workspaceId"),
                "Only matching existing Host/Result workspace ownership can authorize a build.");
            Require(!PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.Standalone).Split(';').Contains(ResourceAddressablesPlayerProbe.Define),
                "Acceptance must use BuildPlayerOptions.extraScriptingDefines, not a persistent production define.");
            VerifyHostInputs(request);
        }

        private static void VerifyHostInputs(JObject request)
        {
            var receipt = Read(Path.Combine(Project(), ".yl-inputs.json"));
            Require((int)receipt["schemaVersion"] == 1 && Text(receipt, "purpose") == "YLTesting.HostInputs" &&
                Text(receipt, "hostId") == Text(request, "hostId") && Text(receipt, "inputHash") == Text(request, "inputHash"),
                "The current input fingerprint does not match the prepared host.");
            foreach (var file in (JArray)receipt["files"])
            {
                string path = Path.GetFullPath(Path.Combine(Project(), (string)file["path"]));
                Require(Inside(path, Project()), "A frozen input escapes the host.");
                RejectLinks(path);
                Require(string.Equals(Hash(path), (string)file["sha256"], StringComparison.OrdinalIgnoreCase), "Prepared source input changed: " + path);
            }
        }

        private static JObject Read(string path)
        {
            RejectLinks(path);
            using var reader = new JsonTextReader(new StringReader(File.ReadAllText(path))) { DateParseHandling = DateParseHandling.None };
            var value = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            Require(!reader.Read(), "Trailing build request JSON is refused.");
            return value;
        }
        private static string Project() => Path.GetFullPath(Directory.GetParent(Application.dataPath).FullName);
        private static string BuildFlavor(JObject request) => request["buildFlavor"] == null ? "Release" : Text(request, "buildFlavor");
        private static bool Inside(string path, string root) => path.StartsWith(root.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        private static string Text(JObject row, string key) => row[key]?.Type == JTokenType.String && !string.IsNullOrWhiteSpace((string)row[key])
            ? (string)row[key] : throw new InvalidOperationException("Missing build identity: " + key);
        private static string Hash(string path)
        {
            RejectLinks(path);
            using var stream = File.OpenRead(path);
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
        private static void WriteNew(string path, string text)
        {
            RejectLinks(path);
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var bytes = new UTF8Encoding(false).GetBytes(text);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(true);
        }
        private static void RejectLinks(string path)
        {
            for (string cursor = Path.GetFullPath(path); cursor != null; cursor = Path.GetDirectoryName(cursor))
                if ((File.Exists(cursor) || Directory.Exists(cursor)) && (File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Linked Player build inputs/outputs are refused.");
        }
        private static void Require(bool condition, string error)
        {
            if (!condition) throw new InvalidOperationException(error);
        }
    }
}
#endif
