using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using YLFramework.Editor.Resource;
using YLFramework.Resource;
using YLFramework.Testing;
using YLFramework.Testing.EditorFixtures;
using YLFramework.Tests.Resource;

namespace YLFramework.Tests.ResourceBuild
{
    public class ResourceCurrentPublicationTests
    {
        private const string Source = "Assets/Tests/YLFramework/Fixtures/";

        [Test]
        [Category("YL.UPM")]
        [Category("YL.UPM.Generators")]
        public void ExplicitAcceptanceProbeIsAbsentFromOrdinaryPlayerCompilation()
        {
            const string probeAssembly = "YLFramework.Tests.ResourceCurrent.Player";
            var editor = UnityEditor.Compilation.CompilationPipeline.GetAssemblies(UnityEditor.Compilation.AssembliesType.Editor);
            Assert.That(editor.Count(assembly => assembly.name == probeAssembly), Is.EqualTo(1));
            var player = UnityEditor.Compilation.CompilationPipeline.GetAssemblies(UnityEditor.Compilation.AssembliesType.PlayerWithoutTestAssemblies);
            Assert.That(player.Any(assembly => assembly.name == probeAssembly), Is.False,
                "An ordinary Player must not compile an acceptance probe without its explicit build symbol.");
        }

        [Test]
        [Category("YL.UPM")]
        [Category("YL.UPM.Generators")]
        public void FrameworkPrefabsAndScenesDoNotContainResourceBootstrapComponents()
        {
            var paths = new[]
            {
                "Packages/com.kano.ylframework/Runtime/Core/Resources/YLFramework/Core/Canvas.prefab",
                "Packages/com.kano.ylframework/Runtime/Core/Resources/YLFramework/Core/EventSystem.prefab",
                Source + "Core/YLCoreSmokeModule/YLCoreSmokeScene.unity",
                Source + "Core/YLCoreResourceModule/YLCoreSmokeScene.unity"
            };
            foreach (var path in paths)
            {
                Assert.That(File.ReadAllText(PackageTestPaths.Physical(path)), Does.Not.Contain("ResourceStartup").And.Not.Contain("ResourceBootstrap"), path);
                foreach (string guid in AssetDatabase.GetDependencies(path).Select(AssetDatabase.AssetPathToGUID))
                {
                    var dependency = AssetDatabase.GUIDToAssetPath(guid);
                    if (dependency.EndsWith(".cs", StringComparison.Ordinal))
                        Assert.That(Path.GetFileNameWithoutExtension(dependency), Does.Not.Contain("ResourceStartup").And.Not.Contain("ResourceBootstrap"), path);
                }
            }
            var methods = typeof(ResourceSystem).Assembly.GetTypes().Where(type => type.Namespace?.StartsWith("YLFramework.Resource", StringComparison.Ordinal) == true)
                .SelectMany(type => type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic));
            Assert.That(methods.Where(method => method.GetCustomAttribute<RuntimeInitializeOnLoadMethodAttribute>() != null)
                .All(method => method.GetCustomAttribute<RuntimeInitializeOnLoadMethodAttribute>().loadType == RuntimeInitializeLoadType.SubsystemRegistration), Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        [Category("YL.UPM.Generators")]
        public void OfficialSettingsRoundTripPreservesEntryLabelSourceAndMetadataBytes(bool controlledStartup)
        {
            AssertOwnedHost();
            ResourceAddressablesTestContent.BuildForConsumers();
            var settings = AddressableAssetSettingsDefaultObject.GetSettings(false);
            settings.DisableCatalogUpdateOnStartup = controlledStartup;
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssetIfDirty(settings);
            var path = AssetDatabase.GetAssetPath(settings);
            var guid = AssetDatabase.AssetPathToGUID(path);
            var bytes = File.ReadAllBytes(path);
            var meta = File.ReadAllBytes(path + ".meta");
            var entries = Entries(settings);
            var labels = settings.GetLabels().OrderBy(value => value, StringComparer.Ordinal).ToArray();
            Assert.That(entries, Is.Not.Empty);
            Resources.UnloadAsset(settings);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            settings = AssetDatabase.LoadAssetAtPath<AddressableAssetSettings>(path);
            Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid));
            Assert.That(settings.DisableCatalogUpdateOnStartup, Is.EqualTo(controlledStartup));
            Assert.That(Entries(settings), Is.EqualTo(entries));
            Assert.That(settings.GetLabels().OrderBy(value => value, StringComparer.Ordinal), Is.EqualTo(labels));
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(bytes));
            Assert.That(File.ReadAllBytes(path + ".meta"), Is.EqualTo(meta));
        }

        [Test]
        [Category("YL.UPM.Generators")]
        public void ResourceAuthorWindowUsesOfficialSettings()
        {
            AssertOwnedHost();
            var fields = typeof(ResourceWorkbenchWindow).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.That(fields.Single(field => field.Name == "settings").FieldType, Is.EqualTo(typeof(AddressableAssetSettings)));
            ResourceAddressablesTestContent.BuildForConsumers();
            var window = ScriptableObject.CreateInstance<ResourceWorkbenchWindow>();
            var copy = ScriptableObject.CreateInstance<ResourceWorkbenchWindow>();
            try
            {
                using var serialized = new SerializedObject(window);
                foreach (var field in fields.Where(field => field.GetCustomAttribute<SerializeField>() != null))
                {
                    var property = serialized.FindProperty(field.Name);
                    Assert.That(property, Is.Not.Null, field.Name);
                    if (field.FieldType == typeof(AddressableAssetSettings))
                        property.objectReferenceValue = AddressableAssetSettingsDefaultObject.GetSettings(false);
                    else if (field.FieldType == typeof(string))
                        property.stringValue = "current-" + field.Name;
                }
                serialized.ApplyModifiedPropertiesWithoutUndo();
                var json = EditorJsonUtility.ToJson(window);
                EditorJsonUtility.FromJsonOverwrite(json, copy);
                Assert.That(EditorJsonUtility.ToJson(copy), Is.EqualTo(json));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(copy);
                UnityEngine.Object.DestroyImmediate(window);
            }
        }

        [Test]
        [Category("YL.UPM.Generators")]
        public void ResourceCurrentPlayerProbeHasNoTestOnlyPlayerDependencies()
        {
            var definition = JObject.Parse(File.ReadAllText(Source + "ResourceCurrent/YLFramework.Tests.ResourceCurrent.Player.asmdef"));
            Assert.That(((JArray)definition["references"]).Values<string>(), Is.EquivalentTo(new[] { "YLFramework.Runtime", "Unity.Addressables" }));
            Assert.That(((JArray)definition["defineConstraints"]).Values<string>(), Is.EqualTo(new[] { "UNITY_EDITOR || YL_RESOURCE_CURRENT_ACCEPTANCE" }));
            Assert.That((bool)definition["autoReferenced"], Is.False);
            Assert.That(((JArray)definition["precompiledReferences"]).Count, Is.Zero);
            Assert.That(((JArray)definition["versionDefines"]).Count, Is.Zero);
        }

        [UnityTest]
        [Category("YL.Special.ResourceCurrent")]
        [Category("YL.NativeGraphics")]
        public IEnumerator OfficialContentLoadsInTwoIndependentOrdinaryPlayersWithIsolatedOwnership()
        {
            AssertOwnedHost();
            ResourceAddressablesTestContent.BuildForConsumers();
            var settings = AddressableAssetSettingsDefaultObject.GetSettings(false);
            settings.BuildAddressablesWithPlayerBuild = AddressableAssetSettings.PlayerBuildOption.DoNotBuildWithPlayer;
            var name = "__YLCurrentOfficial-" + Guid.NewGuid().ToString("N");
            var root = "Assets/" + name;
            var folderGuid = AssetDatabase.CreateFolder("Assets", name);
            Assert.That(folderGuid, Is.Not.Empty);
            AddressableAssetGroup group = null;
            try
            {
                group = settings.CreateGroup(name, false, false, true, null, typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema));
                var schema = group.GetSchema<BundledAssetGroupSchema>();
                schema.BuildPath.SetVariableByName(settings, AddressableAssetSettings.kLocalBuildPath);
                schema.LoadPath.SetVariableByName(settings, AddressableAssetSettings.kLocalLoadPath);
                schema.BundleMode = BundledAssetGroupSchema.BundlePackingMode.PackTogether;
                foreach (var value in new[] { "first", "second" })
                {
                    var path = root + "/" + value + ".txt";
                    File.WriteAllText(path, "current resource " + value);
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                    settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(path), group).SetAddress("resource-current/" + value);
                }
                EditorUtility.SetDirty(settings);
                AssetDatabase.SaveAssets();
                var evidence = Environment.GetEnvironmentVariable("YL_TEST_OUTPUT_ROOT");
                Assert.That(Directory.Exists(evidence), Is.True);
                var report = ResourceEditorOperations.BuildContent(settings, Path.Combine(evidence, "current-official-" + Guid.NewGuid().ToString("N") + ".bin"));
                var hash = StandaloneFixturePlayer.ContentHash(report);
                StandaloneFixturePlayer.BuildAndRun(evidence, root, "YLFramework.Runtime", report, _ =>
                {
                    var type = Type.GetType("YLFramework.Tests.ResourceBuild.ResourceCurrentPlayerProbe, YLFramework.Tests.ResourceCurrent.Player", true);
                    var probe = new GameObject("OfficialCurrentPlayer").AddComponent(type);
                    type.GetField("firstAddress").SetValue(probe, "resource-current/first");
                    type.GetField("secondAddress").SetValue(probe, "resource-current/second");
                    type.GetField("contentHash").SetValue(probe, hash);
                }, new[] { "YL_RESOURCE_CURRENT_ACCEPTANCE" });
                for (var run = 1; run <= 2; run++)
                {
                    var result = JObject.Parse(File.ReadAllText(Path.Combine(evidence, "StandalonePlayer-" + run + ".json")));
                    Assert.That((bool)result["resourceLoaded"], Is.True);
                    Assert.That((bool)result["independentHeldAfterScopeClose"], Is.True);
                    Assert.That((string)result["probeAssembly"], Is.EqualTo("YLFramework.Tests.ResourceCurrent.Player"));
                    foreach (var field in new[] { "assemblies", "probeReferences" })
                    {
                        var names = result[field].Values<string>().ToArray();
                        Assert.That(names, Is.Not.Empty, field);
                        Assert.That(names.Any(IsEditorOrTestDependency), Is.False, field);
                    }
                }

                var player = File.ReadAllText(Path.Combine(evidence, "standalone-player-location.txt"));
                var shipped = Directory.GetFiles(Path.Combine(player, "P_Data/Managed"), "*.dll").Select(Path.GetFileNameWithoutExtension).ToArray();
                Assert.That(shipped, Does.Contain("YLFramework.Tests.ResourceCurrent.Player"));
                Assert.That(shipped.Any(IsEditorOrTestDependency), Is.False, "The executable must not ship Editor, NUnit or TestRunner assemblies.");
            }
            finally
            {
                Assert.That(AssetDatabase.AssetPathToGUID(root), Is.EqualTo(folderGuid), "Do not remove a replaced output folder.");
                if (group)
                {
                    Assert.That(group.Settings, Is.SameAs(settings));
                    settings.RemoveGroup(group);
                    AssetDatabase.SaveAssetIfDirty(settings);
                }
                Assert.That(AssetDatabase.DeleteAsset(root), Is.True);
            }
            yield break;
        }

        private static bool IsEditorOrTestDependency(string name) => name.StartsWith("UnityEditor", StringComparison.Ordinal) ||
            name.IndexOf("TestRunner", StringComparison.OrdinalIgnoreCase) >= 0 || name.StartsWith("nunit", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("YLFramework.Tests.Fixtures", StringComparison.Ordinal) || name.StartsWith("YLFramework.Core.Tests", StringComparison.Ordinal);

        private static string[] Entries(AddressableAssetSettings settings) => settings.groups.Where(group => group)
            .SelectMany(group => group.entries).Select(entry => entry.guid + ":" + entry.address + ":" + string.Join(",", entry.labels.OrderBy(value => value, StringComparer.Ordinal)))
            .OrderBy(value => value, StringComparer.Ordinal).ToArray();

        private static void AssertOwnedHost()
        {
            var owner = JObject.Parse(File.ReadAllText(".yl-owner.json"));
            Assert.That((string)owner["kind"], Is.EqualTo("Host"));
            Assert.That(Application.isBatchMode, Is.True, "Never build or change scenes in a user's Editor.");
        }
    }
    [Category("YL.Special.ResourceCurrent")]
    [Category("YL.NativeGraphics")]
    public class ResourceEventWorkbenchTests
    {
        private const string SecretKey = "test-key-sentinel";
        private const string SecretOwner = "test-owner-sentinel";
        private const string SecretUrl = "https://fixture.invalid/?token=url-sentinel";
        private const string SecretCause = "test-inner-exception-sentinel";
        private static readonly Guid DomainToken = Guid.NewGuid();
        private bool _oldEnabled;
        private bool _oldFlag;
        private EnterPlayModeOptions _oldOptions;
        private Guid _domain;
        private ResourceSystem _previousService;
        private ulong _previousFingerprint;
        private ResourceWorkbenchWindow _window;

        [SetUp]
        public void Prepare()
        {
            Assert.That((string)JObject.Parse(File.ReadAllText(".yl-owner.json"))["kind"], Is.EqualTo("Host"));
            Assert.That(Application.isBatchMode, Is.True);
            Assert.That(Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>(), Is.Empty);
            _oldEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            _oldOptions = EditorSettings.enterPlayModeOptions;
            _oldFlag = SessionState.GetBool(ResourceEventHistory.NextPlayFlag, false);
            _domain = DomainToken;
            ResourceAddressablesTestContent.BuildForConsumers();
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = _oldOptions | EnterPlayModeOptions.DisableDomainReload;
            SessionState.EraseBool(ResourceEventHistory.NextPlayFlag);
        }

        [UnityTearDown]
        public IEnumerator Restore()
        {
            if (_window)
                _window.Close();
            if (Application.isPlaying)
                yield return new ExitPlayMode();
            EditorSettings.enterPlayModeOptions = _oldOptions;
            EditorSettings.enterPlayModeOptionsEnabled = _oldEnabled;
            SessionState.SetBool(ResourceEventHistory.NextPlayFlag, _oldFlag);
        }

        [UnityTest]
        public IEnumerator ExitPlayReleasesHeldSceneOnceWithoutDomainReload()
        {
            // 显式覆盖两种场景重载设置，不依赖宿主上一次保存的选项。
            var domainOnly = EnterPlayModeOptions.DisableDomainReload;
            var both = domainOnly | EnterPlayModeOptions.DisableSceneReload;
            foreach (var (options, activateOnLoad) in new[] { (both, true), (both, false), (domainOnly, true), (domainOnly, false) })
            {
                EditorSettings.enterPlayModeOptions = options;
                yield return new EnterPlayMode(false);
                Assert.That(DomainToken, Is.EqualTo(_domain));
                var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
                using var starting = startup.StartAsync();
                yield return Wait(() => starting.IsDone);
                var system = starting.TakeResult().Resources;
                using var loading = system.LoadSceneAsync("ownership/scene", activateOnLoad: activateOnLoad);
                yield return Wait(() => loading.IsDone);
                var lease = loading.TakeResult();
                var scene = lease.Scene;
                Assert.That(scene.IsValid(), Is.True);
                Assert.That(scene.isLoaded, Is.EqualTo(activateOnLoad));
                var field = typeof(SceneLease).GetField("_loadHandle", BindingFlags.NonPublic | BindingFlags.Instance);
                var handle = (AsyncOperationHandle<SceneInstance>)field.GetValue(lease);
                int destroyed = 0;
                handle.Destroyed += _ => destroyed++;
                Assert.That(handle.IsValid(), Is.True);
                Assert.That(lease.IsSettled, Is.False);

                // 有意带着租约退出，覆盖已激活和仍在等待激活的场景。不能靠测试主动释放掩盖泄漏。
                using var locating = system.LoadSceneAsync("ownership/scene");
                Assert.That(locating.IsDone, Is.False);
                var pending = system.GetPendingSceneLease(locating);
                Assert.That(pending, Is.Not.Null);
                yield return new ExitPlayMode();
                Assert.That(DomainToken, Is.EqualTo(_domain));

                // 1.29 在返回编辑模式后的 delayCall 中安排重建会话。下一次 Play 须等这一轮完成。
                bool hasFinishedEditorTurn = false;
                void FinishEditorTurn() => hasFinishedEditorTurn = true;
                EditorApplication.delayCall += FinishEditorTurn;
                try
                {
                    yield return Wait(() => hasFinishedEditorTurn && lease.IsSettled);
                }
                finally
                {
                    EditorApplication.delayCall -= FinishEditorTurn;
                }
                Assert.That(locating.IsDone, Is.True);
                yield return Wait(() => pending.IsSettled);
                Assert.That(scene.IsValid(), Is.False);
                Assert.That(handle.IsValid(), Is.False);
                Assert.That(destroyed, Is.EqualTo(1));
                Assert.That(ResourceSystem.Current, Is.Null);
            }
        }

        [UnityTest]
        public IEnumerator FirstOpenShowsReleasedProviderFailureBeforeAndAfterStopWithoutCapture()
        {
            ResourceEventHistory.SetNextPlayRecording(true);
            yield return new EnterPlayMode(false);
            Assert.That(DomainToken, Is.EqualTo(_domain));
            yield return OpenAfterFailure(false);
            yield return OpenAfterFailure(true);
            yield return new ExitPlayMode();
            Assert.That(ResourceEventHistory.Count, Is.Zero);
            yield return new EnterPlayMode(false);
            Assert.That(DomainToken, Is.EqualTo(_domain));
            yield return VerifyDefaultOff();
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator ArmedPlayWithoutServiceConsumesFlagBeforeFollowingPlay()
        {
            ResourceEventHistory.SetNextPlayRecording(true);
            yield return new EnterPlayMode(false);
            Assert.That(ResourceSystem.Current, Is.Null);
            Assert.That(ResourceEventHistory.IsNextPlayArmed, Is.False);
            ResourceWorkbenchWindow.OpenWorkbench();
            _window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
            var root = _window.rootVisualElement;
            yield return Wait(() => root.Q("workbench-tab-diagnostics")?.panel != null);
            SelectPage(root, "diagnostics");
            yield return Wait(() => root.Q<Label>("workbench-event-record-status")?.text == "本轮等待资源会话");
            Assert.That(root.Q<Button>("workbench-event-record").enabledSelf, Is.False);
            Assert.That(root.Q<Label>("workbench-event-empty").text, Does.Contain("服务启动后自动录制"));
            Assert.That(root.Q<Label>("workbench-event-counts").text, Is.Empty);
            Submit(root.Q<Button>("workbench-diagnostics-snapshots-tab"));
            Assert.That(root.Q<Label>("workbench-snapshot-empty").text, Does.Contain("启动资源服务").And.Not.Contain("已采集"));
            Assert.That(root.Q("workbench-snapshot-privacy").style.display.value, Is.EqualTo(DisplayStyle.None));
            _window.Close();

            yield return new ExitPlayMode();
            yield return new EnterPlayMode(false);
            yield return VerifyDefaultOff();
            yield return new ExitPlayMode();
        }

        private static IEnumerator VerifyDefaultOff()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            using var starting = startup.StartAsync();
            yield return Wait(() => starting.IsDone);
            var system = starting.TakeResult().Resources;
            Assert.That(ResourceEventHistory.IsRecording, Is.False);
            using var rejected = system.CreateScope("off").LoadAssetAsync<TextAsset>("");
            Assert.That(rejected.IsDone, Is.True);
            Assert.That(ResourceEventHistory.Read(), Is.Empty);
            using var stop = startup.StopAsync();
            yield return Wait(() => stop.IsDone);
            stop.TakeResult();
        }

        private IEnumerator OpenAfterFailure(bool stopFirst)
        {
            var startup = new ResourceStartup(new ResourceConfiguration(diagnosticHistoryCapacity: 4), bindCoreResourceProvider: false);
            using var starting = startup.StartAsync();
            yield return Wait(() => starting.IsDone);
            var system = starting.TakeResult().Resources;
            Assert.That(ResourceEventHistory.IsRecording, Is.True);
            Assert.That(ResourceEventHistory.Read(), Is.Empty, "Starting another service clears the previous service's events.");
            if (_previousService != null)
            {
                using var stale = _previousService.AcquireAssetAsync<TextAsset>(SecretKey);
                Assert.That(stale.Status, Is.EqualTo(ResourceRequestStatus.Failed));
                Assert.That(ResourceEventHistory.Count, Is.Zero, "A stopped service must not insert rows into its successor.");
            }
            using var scope = system.CreateScope(SecretOwner);
            using var provider = new EventProvider();
            int snapshotId = 0;
            int expectedSnapshots = stopFirst ? 0 : 1;
            using (var request = scope.LoadAssetAsync<TextAsset>(SecretKey))
            {
                if (!stopFirst)
                {
                    var snapshot = system.GetDiagnostics();
                    snapshotId = snapshot.Requests.Single(item => item.Key == SecretKey && item.Operation == nameof(ResourceScope.LoadAssetAsync)).Id;
                    Assert.That(snapshotId, Is.Positive);
                }
                yield return Wait(() => request.IsDone);
                Assert.That(request.Status, Is.EqualTo(ResourceRequestStatus.Failed));
                Assert.That(request.Error.Kind, Is.EqualTo(ResourceError.LoadFailed));
                Assert.That(request.Error.ToString(), Does.Contain(SecretCause));
            }
            Assert.That(provider.Failures, Is.EqualTo(1));
            Assert.That(system.GetDiagnosticsHistory().Count, Is.EqualTo(expectedSnapshots));
            if (stopFirst)
            {
                using var stop = startup.StopAsync();
                yield return Wait(() => stop.IsDone);
                stop.TakeResult();
                Assert.That(ResourceSystem.Current, Is.Null);
            }
            yield return OpenAndRepaintWorkbench();
            yield return Wait(() => _window.DisplayedEvents.Any(value => value.Contains("ScopeLoad") && value.Contains("LoadFailed")));
            var row = ResourceEventHistory.Read().Single(item => item.Source == ResourceEventSource.ScopeLoad && item.Kind == ResourceEventKind.Terminal);
            Assert.That(typeof(ResourceEventRow).GetFields(BindingFlags.NonPublic | BindingFlags.Instance)
                .All(field => field.FieldType.IsPrimitive || field.FieldType.IsEnum || Nullable.GetUnderlyingType(field.FieldType)?.IsEnum == true),
                Is.True, "Rows must contain only fixed-size values.");
            if (!stopFirst)
                Assert.That(row.DiagnosticId, Is.EqualTo(snapshotId));
            Assert.That(row.KeyFingerprint, Is.Not.Zero);
            Assert.That(row.OwnerFingerprint, Is.Not.Zero);
            Assert.That(row.KeyFingerprint, Is.Not.EqualTo(_previousFingerprint));
            _previousFingerprint = row.KeyFingerprint;
            _previousService = system;
            Assert.That(row.ElapsedMilliseconds, Is.GreaterThanOrEqualTo(0));
            var line = _window.DisplayedEvents.Single(value => value.Contains("ScopeLoad") && value.Contains("Terminal"));
            if (!stopFirst)
                Assert.That(line, Does.Contain($"Snapshot DiagnosticId {snapshotId} "));
            Assert.That(line, Does.Contain(row.KeyFingerprint.ToString("X16")).And.Contain(row.OwnerFingerprint.ToString("X16")).And.Contain(" ms"));
            foreach (var secret in new[] { SecretKey, SecretOwner, SecretUrl, SecretCause })
            {
                Assert.That(string.Join(" ", _window.DisplayedEvents), Does.Not.Contain(secret));
            }

            VerifyEventFiltersAndClipboard(row);
            Assert.That(system.GetDiagnosticsHistory().Count, Is.EqualTo(expectedSnapshots));
            var root = _window.rootVisualElement;
            var help = root.Q<Button>("workbench-help-diagnostics");
            var eventList = root.Q<ListView>("workbench-event-list");
            long revision = ResourceEventHistory.Revision;
            var events = _window.DisplayedEvents;
            Submit(help);
            Assert.That(root.Q<Label>("workbench-help-diagnostics-note").style.display.value,
                Is.EqualTo(DisplayStyle.Flex));
            Assert.That(root.Q<ListView>(eventList.name), Is.SameAs(eventList));
            Assert.That(ResourceEventHistory.Revision, Is.EqualTo(revision));
            Assert.That(_window.DisplayedEvents, Is.SameAs(events));
            Assert.That(system.GetDiagnosticsHistory().Count, Is.EqualTo(expectedSnapshots));

            Submit(root.Q<Button>("workbench-diagnostics-snapshots-tab"));
            yield return Wait(() => root.Q<Button>("workbench-snapshot-capture")?.panel != null);
            var capture = root.Q<Button>("workbench-snapshot-capture");
            Assert.That(capture.enabledSelf, Is.EqualTo(!stopFirst));
            Assert.That(root.Q<Button>(help.name), Is.SameAs(help));
            revision = ResourceEventHistory.Revision;
            Submit(help);
            Assert.That(root.Q<Label>("workbench-help-diagnostics-note").style.display.value,
                Is.EqualTo(DisplayStyle.None));
            Assert.That(root.Q<Button>(capture.name), Is.SameAs(capture));
            Assert.That(ResourceEventHistory.Revision, Is.EqualTo(revision));
            Assert.That(system.GetDiagnosticsHistory().Count, Is.EqualTo(expectedSnapshots));
            if (!stopFirst)
            {
                Assert.That(root.Q("workbench-snapshot-privacy").style.display.value, Is.EqualTo(DisplayStyle.None));
                Submit(capture);
                Assert.That(root.Q("workbench-snapshot-privacy").style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(root.Q("workbench-snapshot-empty").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(system.GetDiagnosticsHistory().Count, Is.EqualTo(++expectedSnapshots),
                    "Only the explicit capture button may add exactly one snapshot.");
            }
            Submit(root.Q<Button>("workbench-diagnostics-events-tab"));
            yield return Wait(() => root.Q<ListView>("workbench-event-list")?.panel != null);
            Assert.That(system.GetDiagnosticsHistory().Count, Is.EqualTo(expectedSnapshots));

            _window.Close();
            if (!stopFirst)
            {
                Assert.That(ResourceEventHistory.IsRecording, Is.True);
                yield return OpenAndRepaintWorkbench();
                yield return Wait(() => _window.DisplayedEvents.Contains(line));
                _window.Close();
                yield return VerifyCapacityAndOwnership(system, scope, provider);
                using var stop = startup.StopAsync();
                yield return Wait(() => stop.IsDone);
                stop.TakeResult();
            }
        }

        private IEnumerator OpenAndRepaintWorkbench()
        {
            ResourceWorkbenchWindow.OpenWorkbench();
            _window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
            var root = _window.rootVisualElement;
            yield return Wait(() => root.Q<VisualElement>("workbench-diagnostics")?.panel != null);
            var diagnostics = root.Q<VisualElement>("workbench-diagnostics");
            Assert.That(diagnostics.Query<IMGUIContainer>().ToList(), Is.Empty);
            diagnostics.MarkDirtyRepaint();

            // 让真实工作台面板经历外层导航和内层切换，验证重建也不会采集快照。
            SelectPage(root, "overview");
            yield return Wait(() => root.Q("workbench-overview-settings")?.panel != null);
            SelectPage(root, "diagnostics");
            yield return Wait(() => root.Q<Button>("workbench-diagnostics-snapshots-tab")?.panel != null);
            Submit(root.Q<Button>("workbench-diagnostics-snapshots-tab"));
            yield return Wait(() => root.Q<Button>("workbench-snapshot-capture")?.panel != null);
            Submit(root.Q<Button>("workbench-diagnostics-events-tab"));
            yield return Wait(() => root.Q<ListView>("workbench-event-list")?.panel != null);
        }

        private void VerifyEventFiltersAndClipboard(ResourceEventRow failed)
        {
            var root = _window.rootVisualElement;
            var query = root.Q<UnityEditor.UIElements.ToolbarSearchField>("workbench-event-filter");
            var list = root.Q<ListView>("workbench-event-list");
            var copy = root.Q<Button>("workbench-event-copy");
            var displayed = _window.DisplayedEvents;
            var secrets = new[] { SecretKey, SecretOwner, SecretUrl, SecretCause };
            foreach (var secret in secrets)
            {
                query.value = secret;
                Assert.That(list.itemsSource, Is.Empty, "Filtering must never access original text.");
                Assert.That(copy.enabledSelf, Is.False);
            }

            query.value = "";
            Submit(root.Q<Button>("workbench-event-failures"));
            var rows = list.itemsSource.Cast<ResourceWorkbenchDiagnosticsView.EventItem>().ToArray();
            Assert.That(rows, Is.Not.Empty);
            Assert.That(rows.All(item => item.Row.Status == ResourceRequestStatus.Failed), Is.True);
            int failedIndex = Array.FindIndex(rows, item => item.Row.Sequence == failed.Sequence);
            Assert.That(failedIndex, Is.GreaterThanOrEqualTo(0));
            list.SetSelection(failedIndex);
            var detail = root.Q<Label>("workbench-event-detail");
            Assert.That(detail.text, Is.EqualTo(rows[failedIndex].Text));
            Assert.That(detail.tooltip, Is.Null.Or.Empty, "详情已显示完整事件，悬停无需重复正文。");
            // 列表仅展示部分字段，完整提示必须与详情、剪贴板使用同一份脱敏文本。
            var eventRow = list.makeItem();
            list.bindItem(eventRow, failedIndex);
            Assert.That(eventRow.tooltip, Is.EqualTo(detail.text));
            Assert.That(_window.DisplayedEvents, Is.SameAs(displayed), "Filtering must not alter the unfiltered event contract.");

            string previous = EditorGUIUtility.systemCopyBuffer;
            try
            {
                Submit(copy);
                string copied = EditorGUIUtility.systemCopyBuffer;
                Assert.That(copied, Is.EqualTo(string.Join("\n", rows.Select(item => item.Text))));
                var feedback = root.Q<Label>("workbench-copy-feedback");
                Assert.That(feedback.text, Is.EqualTo("已复制筛选结果"));
                Assert.That(feedback.pickingMode, Is.EqualTo(PickingMode.Ignore));
                Assert.That(feedback.style.position.value, Is.EqualTo(Position.Absolute));
                foreach (var secret in secrets)
                {
                    Assert.That(copied, Does.Not.Contain(secret));
                    Assert.That(detail.text, Does.Not.Contain(secret));
                    Assert.That(eventRow.tooltip, Does.Not.Contain(secret));
                    foreach (var label in list.Query<Label>().ToList())
                    {
                        Assert.That(label.text ?? "", Does.Not.Contain(secret));
                        Assert.That(label.tooltip ?? "", Does.Not.Contain(secret));
                    }
                }
            }
            finally
            {
                EditorGUIUtility.systemCopyBuffer = previous;
            }
        }

        private static void SelectPage(VisualElement root, string page)
        {
            string name = "workbench-tab-" + page;
#if UNITY_6000_0_OR_NEWER
            root.Q<TabView>("workbench-pages").activeTab = root.Q<Tab>(name);
#else
            Submit(root.Q<Button>(name));
#endif
        }

        private static void Submit(Button button)
        {
            Assert.That(button, Is.Not.Null);
            using var submit = NavigationSubmitEvent.GetPooled();
            submit.target = button;
            button.SendEvent(submit);
        }

        private IEnumerator VerifyCapacityAndOwnership(ResourceSystem system, ResourceScope scope, EventProvider provider)
        {
            using var load = system.AcquireAssetAsync<TextAsset>(provider.GoodKey);
            yield return Wait(() => load.IsDone);
            using var lease = load.TakeResult();
            Assert.That(lease.Asset, Is.SameAs(provider.Asset));
            ResourceEventHistory.Clear();
            for (int i = 0; i < 257; i++)
            {
                using var rejected = scope.LoadAssetAsync<TextAsset>("");
                Assert.That(rejected.IsDone, Is.True);
            }
            var rows = ResourceEventHistory.Read();
            Assert.That(rows.Select(row => row.Sequence), Is.EqualTo(Enumerable.Range(2, 256).Select(i => (long)i)));
            Assert.That(rows.All(row => row.KeyFingerprint == 0 && row.DiagnosticId == 0 && row.Kind == ResourceEventKind.Terminal), Is.True);
            Assert.That(ResourceEventHistory.Dropped, Is.EqualTo(1));
            using var pending = system.AcquireAssetAsync<TextAsset>(provider.PendingKey);
            yield return Wait(() => provider.Pending);
            yield return OpenAndRepaintWorkbench();
            var root = _window.rootVisualElement;
            var search = root.Q<UnityEditor.UIElements.ToolbarSearchField>("workbench-event-filter");
            search.value = "no-matching-event";
            var list = root.Q<ListView>("workbench-event-list");
            var counts = root.Q<Label>("workbench-event-counts");
            Assert.That(list.itemsSource, Is.Empty);
            Assert.That(counts.text, Does.StartWith("命中 0 条").And.Contain($"保留 {ResourceEventHistory.Count} 条"));
            Assert.That(counts.text, Does.Contain($"淘汰 {ResourceEventHistory.Dropped} 条"));

            var clear = root.Q<Button>("workbench-event-clear");
            Assert.That(clear.style.display.value, Is.EqualTo(DisplayStyle.None));
            var revision = ResourceEventHistory.Revision;
            Submit(root.Q<Button>("workbench-event-more"));
            Assert.That(ResourceEventHistory.Revision, Is.EqualTo(revision));
            Assert.That(clear.text, Is.EqualTo($"清空全部 {ResourceEventHistory.Count} 条"));
            Assert.That(clear.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Submit(clear);
            Assert.That(ResourceEventHistory.Read(), Is.Empty);
            Assert.That(ResourceEventHistory.IsRecording, Is.True);
            Assert.That(_window.DisplayedEvents, Is.Empty);
            Assert.That(counts.text, Is.EqualTo("命中 0 条 · 保留 0 条 · 淘汰 0 条"));
            _window.Close();

            provider.CompletePending();
            yield return Wait(() => pending.IsDone);
            using (var completed = pending.TakeResult())
                Assert.That(completed.Asset, Is.SameAs(provider.Asset));
            Assert.That(ResourceEventHistory.Read(), Is.Empty);
            Assert.That(ResourceEventHistory.Dropped, Is.Zero);
            using (var rejected = scope.LoadAssetAsync<TextAsset>(""))
                Assert.That(rejected.IsDone, Is.True);
            ResourceEventHistory.SetRecording(false);
            using (var rejected = scope.LoadAssetAsync<TextAsset>(""))
                Assert.That(rejected.IsDone, Is.True);
            Assert.That(ResourceEventHistory.Read().Length, Is.EqualTo(1));
            Assert.That(lease.Asset, Is.SameAs(provider.Asset));
            Assert.That(provider.GoodReleases, Is.Zero);
            lease.Dispose();
            yield return Wait(() => provider.GoodReleases == 1);
            ResourceEventHistory.SetRecording(true);
        }

        private static IEnumerator Wait(Func<bool> complete)
        {
            var limit = EditorApplication.timeSinceStartup + 30;
            while (!complete() && EditorApplication.timeSinceStartup < limit)
                yield return null;
            Assert.That(complete(), Is.True, "Timed out waiting for a resource or workbench repaint.");
        }

        private sealed class EventProvider : ResourceProviderBase, IDisposable
        {
            private readonly ResourceLocationMap _locator;
            private ProvideHandle _pending;
            internal bool Pending;
            internal int Failures, GoodReleases;
            internal readonly TextAsset Asset = new("independently owned");
            internal string GoodKey => ProviderId + "/good";
            internal string PendingKey => ProviderId + "/pending";

            internal EventProvider()
            {
                m_ProviderId = "workbench/" + Guid.NewGuid().ToString("N");
                _locator = new ResourceLocationMap(ProviderId);
                foreach (var key in new[] { SecretKey, GoodKey, PendingKey })
                    _locator.Add(key, new ResourceLocationBase(key, key == SecretKey ? SecretUrl : key, ProviderId, typeof(TextAsset)));
                Addressables.ResourceManager.ResourceProviders.Add(this);
                Addressables.AddResourceLocator(_locator);
            }

            public override void Provide(ProvideHandle handle)
            {
                if (handle.Location.InternalId == SecretUrl)
                {
                    Failures++;
                    if (ResourceManager.ExceptionHandler != null)
                        LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(SecretCause));
                    handle.Complete<TextAsset>(null, false, new Exception("fixture failure", new Exception(SecretCause)));
                }
                else if (handle.Location.InternalId == PendingKey)
                {
                    Pending = true;
                    _pending = handle;
                }
                else
                    handle.Complete(Asset, true, null);
            }

            internal void CompletePending()
            {
                Pending = false;
                _pending.Complete(Asset, true, null);
                _pending = default;
            }

            public override void Release(IResourceLocation location, object asset)
            {
                if (location.InternalId == GoodKey)
                    GoodReleases++;
            }

            public void Dispose()
            {
                if (Pending)
                    CompletePending();
                Addressables.RemoveResourceLocator(_locator);
                Addressables.ResourceManager.ResourceProviders.Remove(this);
                UnityEngine.Object.DestroyImmediate(Asset);
            }
        }
    }
}
