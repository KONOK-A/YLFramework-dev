#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Unity.Profiling;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.Initialization;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.AddressableAssets.ResourceProviders;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.TestTools;
using YLFramework.Resource;
using CoreResourceAccess = YLFramework.Core.CoreResourceAccess;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables")]
    [Category("YL.Special.ResourceUpdates")]
    public sealed class ResourceAddressablesUpdateTests
    {
        private const string StateKey = "YL.ResourceAddressablesUpdateTests.";
        private const string DisableStartupChecks = "DisableCatalogUpdateOnStartup";
        private const string PackedCatalogId = "updates/packed";
        private const string PackedCatalogHash = "11111111111111111111111111111111";
        private const string PublishedCatalogHash = "22222222222222222222222222222222";
        private readonly List<IDisposable> _owned = new();
        private readonly List<IResourceLocator> _locators = new();
        private ResourceStartup _startup;
        private HashProvider _provider;
        private string _temporaryRuntimeData;
        private string _packedCatalogDirectory;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            RequireOwnedHost();
            if (!Application.isPlaying)
            {
                Assert.That(Application.isPlaying, Is.False);
                Assert.That(SessionState.GetBool(StateKey + "saved", false), Is.False, "Do not overwrite an unfinished fixture's original runtime path.");
                var previous = ReadRuntimePath();
                SessionState.SetBool(StateKey + "hadPath", previous != null);
                SessionState.SetString(StateKey + "oldPath", previous ?? "");
                SessionState.SetBool(StateKey + "saved", true);
                ResourceAddressablesTestContent.Build();
                if (Equals(TestContext.CurrentContext.Test.Properties.Get(DisableStartupChecks), 0))
                {
                    var settings = AddressableAssetSettingsDefaultObject.Settings;
                    settings.DisableCatalogUpdateOnStartup = false;
                    var build = settings.ActivePlayerDataBuilder
                        .BuildData<AddressablesPlayerBuildResult>(new AddressablesDataBuilderInput(settings));
                    Assert.That(build.Error, Is.Null.Or.Empty);
                }
                yield return new EnterPlayMode();
            }
            Assert.That(Application.isPlaying, Is.True);
            Assert.That(SessionState.GetBool(StateKey + "saved", false), Is.True, "Only this fixture's owned Play session may be used.");
            Assert.That(ResourceSystem.Current, Is.Null);
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            RequireOwnedHost();
            if (Application.isPlaying && SessionState.GetBool(StateKey + "saved", false))
            {
                ResourceEventHistory.SetRecording(false);
                ResourceEventHistory.Clear();
                _provider?.CompleteDownload();
                _provider?.CompleteSecond();
                _provider?.CompleteHashes();
                for (var i = _owned.Count - 1; i >= 0; i--) _owned[i].Dispose();
                _owned.Clear();
                if (_startup != null)
                {
                    using var stop = _startup.StopAsync();
                    yield return Wait(stop);
                    Assert.That(stop.Status, Is.EqualTo(ResourceRequestStatus.Succeeded), stop.Error?.ToString());
                }
                foreach (var locator in _locators)
                {
                    foreach (var current in Addressables.ResourceLocators.Where(value => value.LocatorId == locator.LocatorId).ToArray())
                        Addressables.RemoveResourceLocator(current);
                }
                if (_provider != null) Addressables.ResourceManager.ResourceProviders.Remove(_provider);
                if (_temporaryRuntimeData != null) File.Delete(_temporaryRuntimeData);
                if (_packedCatalogDirectory != null) Directory.Delete(_packedCatalogDirectory, true);
                yield return new ExitPlayMode();
            }
            if (SessionState.GetBool(StateKey + "saved", false))
            {
                var hadPath = SessionState.GetBool(StateKey + "hadPath", false);
                var oldPath = SessionState.GetString(StateKey + "oldPath", "");
                SetRuntimePath(hadPath ? oldPath : null);
                Assert.That(ReadRuntimePath(), Is.EqualTo(hadPath ? oldPath : null));
                SessionState.EraseBool(StateKey + "saved");
                SessionState.EraseBool(StateKey + "hadPath");
                SessionState.EraseString(StateKey + "oldPath");
            }
        }

        private static string ReadRuntimePath()
        {
            const string Key = Addressables.kAddressablesRuntimeDataPath;
#if YL_ADDRESSABLES_5
            var value = SessionState.GetString(Key, "");
            return value == SessionState.GetString(Key, "?") ? value : null;
#else
            return PlayerPrefs.HasKey(Key) ? PlayerPrefs.GetString(Key) : null;
#endif
        }

        private static void SetRuntimePath(string path)
        {
            const string Key = Addressables.kAddressablesRuntimeDataPath;
#if YL_ADDRESSABLES_5
            if (path == null)
            {
                SessionState.EraseString(Key);
            }
            else
            {
                SessionState.SetString(Key, path);
            }
#else
            if (path == null)
            {
                PlayerPrefs.DeleteKey(Key);
            }
            else
            {
                PlayerPrefs.SetString(Key, path);
            }
#endif
        }

        private static void RequireOwnedHost()
        {
            var project = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            var marker = Path.Combine(project, ".yl-owner.json");
            Assert.That(File.Exists(marker), Is.True, "This fixture may enter/exit Play only in a tool-owned test host.");
            var owner = JObject.Parse(File.ReadAllText(marker));
            Assert.That((string)owner["kind"], Is.EqualTo("Host"));
            Assert.That(Path.GetFullPath((string)owner["path"]), Is.EqualTo(project).IgnoreCase);
        }

        private T Own<T>(T value) where T : IDisposable
        {
            _owned.Add(value);
            return value;
        }

        private IEnumerator Start(bool enableUpdates = false)
        {
            _startup = new ResourceStartup(new ResourceConfiguration(enableStartupCatalogUpdates: enableUpdates), bindCoreResourceProvider: false);
            using var start = _startup.StartAsync();
            yield return Wait(start);
            Assert.That(start.Status, Is.EqualTo(ResourceRequestStatus.Succeeded), start.Error?.ToString());
            start.TakeResult();
        }

        private IDisposable RegisterCatalogsAfterOfficialInitialization(params string[] ids)
        {
            // 受控启动拒绝已存在的外部目录。待正式目录装入后再注入可控制远端 Hash 的测试目录。
            return ResourceSystem.GetOwnedSystem(_startup).AddTick(() =>
            {
                if (_provider != null || !Addressables.ResourceLocators.Any())
                {
                    return;
                }
                foreach (var id in ids)
                {
                    AddControlledCatalog(id);
                }
            });
        }

        [UnityTest]
        public IEnumerator StartupPublishesAfterSelectedCatalog()
        {
            const string Selected = "updates/selected";
            const string Other = "updates/other";
            _startup = new ResourceStartup(startupCatalogId: Selected);
            using var first = _startup.StartAsync();
            using var follower = _startup.StartAsync();
            using var registration = RegisterCatalogsAfterOfficialInitialization(Selected, Other);
            yield return Until(() => _provider?.Pending == 2 || first.IsDone);
            Assert.That(first.IsDone || follower.IsDone, Is.False, first.Error?.ToString());
            Assert.That(_startup.Resources, Is.Null);
            Assert.That(_startup.StartupCatalogUpdated, Is.Null);
            Assert.That(CoreResourceAccess.Provider, Is.Null);
            Assert.That(ResourceSystem.Current, Is.Null);
            var system = ResourceSystem.GetOwnedSystem(_startup);
            Assert.That(system.State, Is.EqualTo(ResourceSystemState.Initializing));
            using var premature = system.AcquireAssetAsync<TextAsset>("ownership/message");
            Assert.That(premature.Error.Kind, Is.EqualTo(ResourceError.SessionUnavailable));
            var untouched = Addressables.GetLocatorInfo(Other).Locator;
            _provider.AutomaticHashes = true;
            _provider.CompleteHashes();
            yield return Wait(first);
            Assert.That(first.TakeResult(), Is.SameAs(_startup));
            Assert.That(follower.TakeResult(), Is.SameAs(_startup));
            Assert.That(_startup.StartupCatalogUpdated, Is.True);
            Assert.That(_provider.CatalogsProvided, Is.EqualTo(new[] { Selected }));
            Assert.That(Addressables.GetLocatorInfo(Other).Locator, Is.SameAs(untouched));
            Assert.That(ResourceSystem.Current, Is.SameAs(system));
            Assert.That(CoreResourceAccess.Provider, Is.Not.Null.And.SameAs(_startup.CoreProvider));
            using var load = _startup.Resources.AcquireAssetAsync<TextAsset>("ownership/message");
            yield return Wait(load);
            using var lease = load.TakeResult();
            Assert.That(lease.Asset.text, Is.EqualTo("official addressables content"));
            using var repeated = _startup.StartAsync();
            Assert.That(repeated.TakeResult().Resources, Is.SameAs(system));
            Assert.That(_provider.CatalogsProvided, Is.EqualTo(new[] { Selected }));
        }

        [UnityTest]
        public IEnumerator SelectedCatalogAlreadyCurrentSkipsApply()
        {
            const string Id = "updates/current";
            _startup = new ResourceStartup(startupCatalogId: Id);
            using var start = _startup.StartAsync();
            using var registration = RegisterCatalogsAfterOfficialInitialization(Id);
            yield return Until(() => _provider?.Pending == 1 || start.IsDone);
            Assert.That(start.IsDone, Is.False, start.Error?.ToString());
            _provider.CompleteHashes("old");
            yield return Wait(start);
            Assert.That(start.TakeResult().StartupCatalogUpdated, Is.False);
            Assert.That(_provider.CatalogsProvided, Is.Empty);
        }

        [UnityTest]
        public IEnumerator SelectedCatalogCannotBeReplacedWhileItsHashIsPending()
        {
            const string Id = "updates/replaced";
            _startup = new ResourceStartup(startupCatalogId: Id);
            using var start = _startup.StartAsync();
            using var registration = RegisterCatalogsAfterOfficialInitialization(Id);
            yield return Until(() => _provider?.Pending == 1 || start.IsDone);
            Assert.That(start.IsDone, Is.False, start.Error?.ToString());
            var checkedInfo = Addressables.GetLocatorInfo(Id);
            var replacement = new ResourceLocationMap(Id);
            _locators.Add(replacement);
            Addressables.RemoveResourceLocator(checkedInfo.Locator);
            Addressables.AddResourceLocator(replacement, "different", checkedInfo.CatalogLocation);
            Assert.That(Addressables.GetLocatorInfo(Id).Locator, Is.SameAs(replacement));

            // 旧目录的 Hash 未变化，但新目录根本没参加这轮检查。
            _provider.CompleteHashes("old");
            yield return Wait(start);
            Assert.That(start.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(start.Error.Kind, Is.EqualTo(ResourceError.ConfigurationConflict));
            Assert.That(_provider.CatalogsProvided, Is.Empty);
            Assert.That(_startup.StartupCatalogUpdated, Is.Null);
            Assert.That(_startup.Resources, Is.Null);
            Assert.That(_startup.OwnsResourceSystem, Is.True);
            Assert.That(CoreResourceAccess.Provider, Is.Null);
            Assert.That(Addressables.GetLocatorInfo(Id).Locator, Is.SameAs(replacement));
        }

        [UnityTest]
        public IEnumerator SelectedCatalogCannotBeReplacedWhileApplyIsPending()
        {
            const string Id = "updates/replaced-during-apply";
            _startup = new ResourceStartup(startupCatalogId: Id);
            using var start = _startup.StartAsync();
            using var registration = RegisterCatalogsAfterOfficialInitialization(Id);
            yield return Until(() => _provider?.Pending == 1 || start.IsDone);
            Assert.That(start.IsDone, Is.False, start.Error?.ToString());
            _provider.CompleteHashes();

            // Check 已确认可更新，等待 Apply 请求其余依赖后再替换登记。
            yield return Until(() => _provider.Pending != 0 || start.IsDone);
            Assert.That(start.IsDone, Is.False, start.Error?.ToString());
            var original = Addressables.GetLocatorInfo(Id);
            var previous = original.Locator;
            Addressables.RemoveResourceLocator(previous);
            AddControlledCatalog(Id, "different");
            var replacement = Addressables.GetLocatorInfo(Id);
            _provider.CompleteHashes();
            yield return Wait(start);

            Assert.That(_provider.CatalogsProvided, Is.EqualTo(new[] { Id }));
            Assert.That(original.Locator, Is.Not.SameAs(previous), "The SDK updated the detached registration.");
            Assert.That(Addressables.GetLocatorInfo(Id), Is.SameAs(replacement));
            Assert.That(replacement.LocalHash, Is.EqualTo("different"));
            Assert.That(start.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(start.Error.Kind, Is.EqualTo(ResourceError.ConfigurationConflict));
            Assert.That(_startup.StartupCatalogUpdated, Is.Null);
            Assert.That(_startup.Resources, Is.Null);
            Assert.That(_startup.OwnsResourceSystem, Is.True);
            Assert.That(CoreResourceAccess.Provider, Is.Null);
        }

        [UnityTest]
        public IEnumerator SelectedCatalogWithoutLocalHashCannotBeReportedAsCurrent()
        {
            const string Id = "updates/no-local-hash";
            _startup = new ResourceStartup(startupCatalogId: Id);
            using var start = _startup.StartAsync();
            using var registration = ResourceSystem.GetOwnedSystem(_startup).AddTick(() =>
            {
                if (_provider != null || !Addressables.ResourceLocators.Any())
                {
                    return;
                }

                AddControlledCatalog(Id, null);
                AddControlledCatalog("updates/checkable");
            });
            yield return Until(() => _provider?.Pending == 1 || start.IsDone);
            var selected = Addressables.GetLocatorInfo(Id);
            Assert.That(selected.CatalogLocation, Is.Not.Null);
            Assert.That(selected.CanUpdateContent, Is.False);
            _provider.CompleteHashes("old");
            yield return Wait(start);
            Assert.That(start.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(start.Error.Kind, Is.EqualTo(ResourceError.InvalidConfiguration));
            Assert.That(_provider.CatalogsProvided, Is.Empty);
            Assert.That(_startup.StartupCatalogUpdated, Is.Null);
            Assert.That(_startup.Resources, Is.Null);
            Assert.That(_startup.OwnsResourceSystem, Is.True);
            Assert.That(CoreResourceAccess.Provider, Is.Null);
        }

        [UnityTest]
        public IEnumerator AbsentSelectedCatalogIsNotReportedAsCurrent()
        {
            _startup = new ResourceStartup(startupCatalogId: "updates/absent");
            using var start = _startup.StartAsync();
            yield return Wait(start);
            Assert.That(start.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(start.Error.Kind, Is.EqualTo(ResourceError.AddressNotFound));
            Assert.That(_startup.StartupCatalogUpdated, Is.Null);
            Assert.That(_startup.Resources, Is.Null);
            Assert.That(_startup.OwnsResourceSystem, Is.True);
            Assert.That(CoreResourceAccess.Provider, Is.Null);
        }

        [UnityTest]
        public IEnumerator FailedSelectedCatalogCheckKeepsOwnerWithoutPublication()
        {
            const string Id = "updates/unreadable";
            _startup = new ResourceStartup(startupCatalogId: Id);
            using var start = _startup.StartAsync();
            using var registration = RegisterCatalogsAfterOfficialInitialization(Id);
            yield return Until(() => _provider?.Pending == 1 || start.IsDone);
            Assert.That(start.IsDone, Is.False, start.Error?.ToString());
            _provider.CompleteHashes(" ");
            yield return Wait(start);
            Assert.That(start.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(start.Error.Kind, Is.EqualTo(ResourceError.LoadFailed));
            Assert.That(_provider.CatalogsProvided, Is.Empty);
            Assert.That(_startup.StartupCatalogUpdated, Is.Null);
            Assert.That(_startup.Resources, Is.Null);
            Assert.That(_startup.OwnsResourceSystem, Is.True);
            Assert.That(CoreResourceAccess.Provider, Is.Null);
        }

        [UnityTest]
        public IEnumerator DefaultPolicy_AllowsCheckAndDownload_ButRejectsApply()
        {
            yield return Start();
            var system = _startup.Resources;
            using var size = system.GetDownloadSizeAsync(new[] { "ownership/message" });
            using var download = system.DownloadDependenciesAsync(new[] { "ownership/message" });
            using var check = system.CheckForCatalogUpdatesAsync();
            using var apply = system.ApplyCatalogUpdatesAsync(new[] { "not-authorized" });
            yield return Wait(size);
            yield return Wait(download);
            yield return Wait(check);
            Assert.That(size.TakeResult(), Is.GreaterThanOrEqualTo(0));
            Assert.That(download.TakeResult(), Is.True);
            Assert.That(check.TakeResult(), Is.Empty);
            Assert.That(apply.Error.Kind, Is.EqualTo(ResourceError.InvalidConfiguration));
        }

        [UnityTest]
        [NUnit.Framework.Property(DisableStartupChecks, 0)]
        public IEnumerator EnabledPolicy_RequiresTrueFlagInRealBuiltRuntimeData()
        {
            var providers = Addressables.ResourceManager.ResourceProviders.ToArray();
            Assert.That(Addressables.ResourceLocators, Is.Empty);
            _startup = new ResourceStartup(new ResourceConfiguration(enableStartupCatalogUpdates: true), bindCoreResourceProvider: false);
            using var start = _startup.StartAsync();
            yield return Wait(start);
            Assert.That(start.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(start.Error.Kind, Is.EqualTo(ResourceError.InvalidConfiguration));
            Assert.That(start.Error.ToString(), Does.Contain("DisableCatalogUpdateOnStartup"));
            Assert.That(Addressables.ResourceLocators, Is.Empty, "Reject before official initialization, not after its automatic update check.");
            CollectionAssert.AreEqual(providers, Addressables.ResourceManager.ResourceProviders.ToArray());
        }

        [UnityTest]
        public IEnumerator PlayerPrefsRuntimeDataOverride_IsTheValidatedInput()
        {
            _temporaryRuntimeData = Path.Combine(Application.temporaryCachePath, "yl-runtime-policy-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(_temporaryRuntimeData, JsonUtility.ToJson(new ResourceManagerRuntimeData { DisableCatalogUpdateOnStartup = false }));
            SetRuntimePath(_temporaryRuntimeData);
            _startup = new ResourceStartup(new ResourceConfiguration(enableStartupCatalogUpdates: true), bindCoreResourceProvider: false);
            using var start = _startup.StartAsync();
            yield return Wait(start);
            Assert.That(start.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(start.Error.ToString(), Does.Contain("DisableCatalogUpdateOnStartup"));
            Assert.That(Addressables.ResourceLocators, Is.Empty);
        }

        [UnityTest]
        [NUnit.Framework.Property(DisableStartupChecks, 0)]
        public IEnumerator LocationSensitiveRuntimeDataTransformCannotAuthorizeControlledStartup()
        {
            _temporaryRuntimeData = Path.Combine(Application.temporaryCachePath, "yl-runtime-policy-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(_temporaryRuntimeData, JsonUtility.ToJson(new ResourceManagerRuntimeData { DisableCatalogUpdateOnStartup = true }));
            var previous = Addressables.InternalIdTransformFunc;
            Func<IResourceLocation, string> transform = location => location.ResourceType == typeof(ResourceManagerRuntimeData) &&
                location.PrimaryKey != "RuntimeData" ? _temporaryRuntimeData : location.InternalId;
            Addressables.InternalIdTransformFunc = transform;
            try
            {
                _startup = new ResourceStartup(new ResourceConfiguration(enableStartupCatalogUpdates: true), bindCoreResourceProvider: false);
                using var start = _startup.StartAsync();
                yield return Wait(start);
                Assert.That(start.Status, Is.EqualTo(ResourceRequestStatus.Failed));
                Assert.That(start.Error.Kind, Is.EqualTo(ResourceError.ConfigurationConflict));
                Assert.That(Addressables.ResourceLocators, Is.Empty, "Do not launch official initialization on an unverified runtime data source.");
                Assert.That(Addressables.InternalIdTransformFunc, Is.SameAs(transform));
            }
            finally
            {
                Addressables.InternalIdTransformFunc = previous;
            }
        }

        [UnityTest]
        public IEnumerator MissingRuntimeData_FailsClosed_NotAnImplicitDisabledPolicy()
        {
            _temporaryRuntimeData = Path.Combine(Application.temporaryCachePath, "yl-runtime-missing-" + Guid.NewGuid().ToString("N") + ".json");
            SetRuntimePath(_temporaryRuntimeData);
            _startup = new ResourceStartup(new ResourceConfiguration(enableStartupCatalogUpdates: true), bindCoreResourceProvider: false);
            using var start = _startup.StartAsync();
            yield return Wait(start);
            Assert.That(start.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(start.Error.Kind, Is.EqualTo(ResourceError.InvalidConfiguration));
            Assert.That(start.Error.ToString(), Does.Contain("runtime data could not be verified"));
            Assert.That(Addressables.ResourceLocators, Is.Empty);
        }

        [UnityTest]
        public IEnumerator ExistingExternalLocators_RejectEnabledTakeover_ButLoadOnlyCoexists()
        {
            var native = Addressables.InitializeAsync(false);
            yield return native;
            Assert.That(native.Status, Is.EqualTo(AsyncOperationStatus.Succeeded), native.OperationException?.ToString());
            Addressables.Release(native);
            var before = Addressables.ResourceLocators.ToArray();
            _startup = new ResourceStartup(new ResourceConfiguration(enableStartupCatalogUpdates: true), bindCoreResourceProvider: false);
            using var rejected = _startup.StartAsync();
            yield return Wait(rejected);
            Assert.That(rejected.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(rejected.Error.Kind, Is.EqualTo(ResourceError.ConfigurationConflict));
            CollectionAssert.AreEqual(before, Addressables.ResourceLocators.ToArray());
            using var closed = _startup.StopAsync();
            yield return Wait(closed);
            Assert.That(closed.TakeResult(), Is.True);
            yield return Start();
            using var loaded = _startup.Resources.AcquireAssetAsync<TextAsset>("ownership/message");
            yield return Wait(loaded);
            var lease = Own(loaded.TakeResult());
            Assert.That(lease.Asset.text, Is.EqualTo("official addressables content"));
            CollectionAssert.AreEqual(before, Addressables.ResourceLocators.ToArray());
        }

        [UnityTest]
        public IEnumerator SizeAndUnionDownload_FreezeKeysWithoutChangingBusinessWindow()
        {
            yield return Start(true);
            var keys = new List<string> { "ownership/message", "ownership/prefab", "ownership/message" };
            var native = Addressables.GetDownloadSizeAsync(keys.ToArray());
            while (!native.IsDone) yield return null;
            Assert.That(native.Status, Is.EqualTo(AsyncOperationStatus.Succeeded), native.OperationException?.ToString());
            var expected = native.Result;
            Addressables.Release(native);
            using var size = _startup.Resources.GetDownloadSizeAsync(keys);
            using var download = _startup.Resources.DownloadDependenciesAsync(keys);
            keys.Clear();
            yield return Wait(size);
            yield return Wait(download);
            Assert.That(size.TakeResult(), Is.EqualTo(expected));
            Assert.That(download.TakeResult(), Is.True);
            Assert.That(_startup.Resources.GetDiagnostics().LeaseCount, Is.Zero);
            using var invalid = _startup.Resources.ApplyCatalogUpdatesAsync(new[] { "unknown-explicit-id" });
            yield return Wait(invalid);
            Assert.That(invalid.Error.Kind, Is.EqualTo(ResourceError.AddressNotFound), "Downloads must not close the startup business window.");
        }

        [UnityTest]
        public IEnumerator PrepareFreezesKeysAndPreparesAUnionWithoutTakingALease()
        {
            yield return Start(true);
            var system = _startup.Resources;
            var keys = new List<string> { "ownership/message", "ownership/batch-texts", "ownership/message" };
            using var preparing = system.PrepareDependenciesAsync(keys);
            keys.Clear();
            yield return Wait(preparing);
            Assert.That(preparing.TakeResult(), Is.True);
            Assert.That(system.GetDiagnostics().LeaseCount, Is.Zero);

            var mixed = new[] { "ownership/message", "missing/" + Guid.NewGuid().ToString("N") };
            using var missing = system.PrepareDependenciesAsync(mixed);
            yield return Wait(missing);
            Assert.That(missing.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(missing.Error.Kind, Is.EqualTo(ResourceError.AddressNotFound));
            using var invalid = system.PrepareDependenciesAsync(new[] { " " });
            Assert.That(invalid.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(invalid.Error.Kind, Is.EqualTo(ResourceError.InvalidAddress));
            using var empty = system.PrepareDependenciesAsync(Array.Empty<string>());
            Assert.That(empty.Error.Kind, Is.EqualTo(ResourceError.InvalidAddress));

            using var canceled = system.PrepareDependenciesAsync(new[] { "ownership/message" }, new CancellationToken(true));
            Assert.That(canceled.Status, Is.EqualTo(ResourceRequestStatus.Canceled));
            var canceledError = Assert.Throws<ResourceException>(() => canceled.TakeResult());
            Assert.That(canceledError.Kind, Is.EqualTo(ResourceError.Canceled));
            using var apply = system.ApplyCatalogUpdatesAsync(new[] { "unknown-explicit-id" });
            yield return Wait(apply);
            Assert.That(apply.Error.Kind, Is.EqualTo(ResourceError.AddressNotFound));
        }

        [UnityTest]
        public IEnumerator CancelingPreparationLetsAnExistingOfficialConsumerFinish()
        {
            yield return Start();
            const string Key = "updates/prepare-shared";
            AddGatedDownload(Key);
            var system = _startup.Resources;
            var preparing = Own(system.PrepareDependenciesAsync(new[] { Key, Key }));
            var other = Own(system.DownloadDependenciesAsync(new[] { Key }));
            yield return Until(() => _provider.DownloadPending);
            preparing.Cancel();
            Assert.That(preparing.Status, Is.EqualTo(ResourceRequestStatus.Canceled));
            Assert.That(_provider.DownloadReleases, Is.Zero);
            _provider.CompleteDownload();
            yield return Wait(other);
            Assert.That(other.TakeResult(), Is.True);
            yield return Until(() => _provider.DownloadReleases == 1);
            Assert.That(preparing.Status, Is.EqualTo(ResourceRequestStatus.Canceled));
        }

        [UnityTest]
        public IEnumerator StopInvalidatesPreparationAndWaitsForTheOfficialHandle()
        {
            yield return Start();
            const string Key = "updates/prepare-stop";
            AddGatedDownload(Key);
            _provider.ReportBytes = true;
            var request = Own(_startup.Resources.PrepareDependenciesAsync(new[] { Key }));
            yield return Until(() => _provider.DownloadPending && request.DownloadProgress.TotalBytes == 1);
            var beforeStop = request.DownloadProgress;
            using var stop = _startup.StopAsync();
            Assert.That(request.Status, Is.EqualTo(ResourceRequestStatus.Invalidated));
            Assert.That(stop.IsDone, Is.False);
            Assert.That(_provider.DownloadReleases, Is.Zero);
            _provider.CompleteDownload();
            yield return Wait(stop);
            Assert.That(stop.TakeResult(), Is.True);
            Assert.That(_provider.DownloadReleases, Is.EqualTo(1));
            Assert.That(request.Status, Is.EqualTo(ResourceRequestStatus.Invalidated));
            Assert.That(request.DownloadProgress, Is.EqualTo(beforeStop));

            yield return Start();
            using var next = _startup.Resources.PrepareDependenciesAsync(new[] { "ownership/message" });
            yield return Wait(next);
            Assert.That(next.TakeResult(), Is.True);
            Assert.That(next.DownloadProgress.Stage, Is.EqualTo(ResourcePreparationStage.Completed));
            Assert.That(request.DownloadProgress, Is.EqualTo(beforeStop));
        }

        [UnityTest]
        public IEnumerator PreparingKeysCannotSubmitAfterAnEnumeratorStopsTheSession()
        {
            yield return Start();
            var system = _startup.Resources;
            ResourceRequest<bool> stopping = null;
            IEnumerable<string> Keys()
            {
                yield return "ownership/message";
                stopping = Own(_startup.StopAsync());
                throw new InvalidOperationException("stop during key enumeration");
            }

            using var request = system.PrepareDependenciesAsync(Keys());
            Assert.That(request.Status, Is.EqualTo(ResourceRequestStatus.Invalidated));
            Assert.That(request.Error.Kind, Is.EqualTo(ResourceError.SessionUnavailable));
            Assert.That(stopping, Is.Not.Null);
            yield return Wait(stopping);
            Assert.That(stopping.TakeResult(), Is.True);
        }

        [UnityTest]
        public IEnumerator PreparationSamplesByteWeightsAndFreezesTheLastReportOnCancel()
        {
            yield return Start();
            const string Key = "updates/unequal-sizes";
            AddGatedDownload(Key, twoBundles: true);
            var request = Own(_startup.Resources.PrepareDependenciesAsync(new[] { Key, Key }));
            Assert.That(request.DownloadProgress.TotalBytes, Is.Null);
            Assert.That(request.DownloadProgress.Percent, Is.Null);
            yield return Until(() => _provider.DownloadPending && _provider.SecondPending);
            Assert.That(request.DownloadProgress.Percent, Is.Null);
            _provider.ReportBytes = true;
            yield return Until(() => request.DownloadProgress.TotalBytes == 100);
            _provider.CompleteDownload();
            yield return Until(() => request.DownloadProgress.DownloadedBytes == 1);
            var sample = request.DownloadProgress;
            Assert.That(sample.Stage, Is.EqualTo(ResourcePreparationStage.Downloading));
            Assert.That(sample.TotalBytes, Is.EqualTo(100));
            Assert.That(sample.Percent, Is.EqualTo(0.01f).Within(0.0001f));
            var queries = _provider.DownloadSamples;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            const int Iterations = 10000;
            long sum = 0;
            for (var i = 0; i < Iterations; i++)
            {
                sum += request.DownloadProgress.DownloadedBytes.Value;
            }
            watch.Stop();
            Assert.That(sum, Is.EqualTo(Iterations));
            long allocations = CountAllocations(() =>
            {
                for (var i = 0; i < Iterations; i++)
                {
                    sum += request.DownloadProgress.DownloadedBytes.Value;
                }
            });
            Assert.That(sum, Is.EqualTo(Iterations * 2));
            Assert.That(allocations, Is.Zero);
            Assert.That(_provider.DownloadSamples, Is.EqualTo(queries), "Reading a snapshot must not resample the Provider.");
            Debug.Log($"{Iterations} preparation snapshots in {watch.Elapsed.TotalMilliseconds:F3} ms, {allocations} allocations.");

            request.Cancel();
            _provider.CompleteSecond();
            yield return Until(() => _provider.DownloadReleases == 2);
            Assert.That(request.Status, Is.EqualTo(ResourceRequestStatus.Canceled));
            Assert.That(request.DownloadProgress, Is.EqualTo(sample));
        }

        [UnityTest]
        public IEnumerator MixedProvidersCannotReportMoreThanTheirCombinedKnownSizeAsFullProgress()
        {
            yield return Start();
            const string Key = "updates/unknown-total";
            AddGatedDownload(Key, twoBundles: true);
            _provider.ReportBytes = true;
            _provider.LargeDownload = new DownloadStatus { TotalBytes = 0, DownloadedBytes = 10 };
            var request = Own(_startup.Resources.PrepareDependenciesAsync(new[] { Key }));
            yield return Until(() => _provider.DownloadPending && _provider.SecondPending &&
                request.DownloadProgress.DownloadedBytes == 10);
            Assert.That(request.DownloadProgress.TotalBytes, Is.Null);
            Assert.That(request.DownloadProgress.Percent, Is.Null);

            _provider.LargeDownload = new DownloadStatus { TotalBytes = 99, DownloadedBytes = -1 };
            yield return Until(() => request.DownloadProgress.TotalBytes == 100);
            Assert.That(request.DownloadProgress.DownloadedBytes, Is.Null);
            Assert.That(request.DownloadProgress.Percent, Is.Null);

            _provider.LargeDownload = new DownloadStatus { TotalBytes = 99, DownloadedBytes = 32 };
            yield return Until(() => request.DownloadProgress.DownloadedBytes == 32);
            Assert.That(request.DownloadProgress.Percent, Is.EqualTo(0.32f).Within(0.0001f));
            _provider.CompleteDownload();
            _provider.CompleteSecond();
            yield return Wait(request);
            Assert.That(request.TakeResult(), Is.True);
        }

        [UnityTest]
        public IEnumerator PreparationCompletionReportsTheFinalBytesBeforeTheHandleIsReturned()
        {
            yield return Start();
            const string Key = "updates/final-bytes";
            AddGatedDownload(Key);
            _provider.ReportBytes = true;
            var request = Own(_startup.Resources.PrepareDependenciesAsync(new[] { Key }));
            yield return Until(() => _provider.DownloadPending && request.DownloadProgress.TotalBytes == 1);
            _provider.CompleteDownload();
            yield return Wait(request);
            Assert.That(request.TakeResult(), Is.True);
            var progress = request.DownloadProgress;
            Assert.That(progress.DownloadedBytes, Is.EqualTo(1));
            Assert.That(progress.TotalBytes, Is.EqualTo(1));
            Assert.That(progress.Percent, Is.EqualTo(1f));
            Assert.That(progress.Stage, Is.EqualTo(ResourcePreparationStage.Completed));
            Assert.That(_provider.DownloadReleases, Is.EqualTo(1));
        }

        private static long CountAllocations(Action action)
        {
            // 先用已知分配校准。部分 Unity 运行时的线程字节计数器会始终返回零。
            const ProfilerRecorderOptions Options = ProfilerRecorderOptions.SumAllSamplesInFrame |
                ProfilerRecorderOptions.CollectOnlyOnCurrentThread;
            using (var control = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "GC.Alloc", 1, Options))
            {
                GC.KeepAlive(new byte[4096]);
                control.Stop();
                Assert.That(control.Valid && control.Count > 0 && control.GetSample(0).Count > 0, Is.True);
            }
            using var recorder = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "GC.Alloc", 1, Options);
            action();
            recorder.Stop();
            return recorder.Count == 0 ? 0 : recorder.GetSample(0).Count;
        }

        [UnityTest]
        public IEnumerator MeasureOfficialPreparationSamplingAcrossSharedDownloads()
        {
            yield return Start();
            const int BundleCount = 64;
            const int Frames = 30;
            const int Samples = 500;
            const string Label = "updates/measure-sampling";
            _provider = new HashProvider { ReportBytes = true };
            Addressables.ResourceManager.ResourceProviders.Add(_provider);
            var locator = new ResourceLocationMap(Label);
            _locators.Add(locator);
            for (var i = 0; i < BundleCount; i++)
            {
                var path = Label + "/" + i;
                var bundle = new ResourceLocationBase(path, path, _provider.ProviderId, typeof(IAssetBundleResource));
                locator.Add(Label, new ResourceLocationBase(path, path + ".asset", _provider.ProviderId,
                    typeof(TextAsset), bundle));
            }
            Addressables.AddResourceLocator(locator);

            // 共用真实 Addressables 下载操作。仅用受控 Provider 延迟完成，避免将网络波动计入采样耗时。
            var handle = Addressables.DownloadDependenciesAsync(Label, false);
            try
            {
                yield return Until(() => _provider.PendingDownloads == BundleCount);
                using var probe = new ResourcePreparationRequest();
                probe.SampleOfficial(handle);
                Assert.That(probe.DownloadProgress.TotalBytes, Is.EqualTo(BundleCount));
                var initial = _provider.DownloadSamples;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                SampleBatch();
                watch.Stop();
                Assert.That(_provider.DownloadSamples - initial, Is.EqualTo(Samples * BundleCount));
                long allocations = CountAllocations(SampleBatch);

                void SampleBatch()
                {
                    for (var i = 0; i < Samples; i++)
                    {
                        probe.SampleOfficial(handle);
                    }
                }

                var keys = new[] { Label };
                var first = Own(_startup.Resources.PrepareDependenciesAsync(keys));
                var second = Own(_startup.Resources.PrepareDependenciesAsync(keys));
                yield return null;
                yield return null;
                int start = _provider.DownloadSamples;
                double startedAt = Time.realtimeSinceStartupAsDouble;
                for (var frame = 0; frame < Frames; frame++)
                {
                    yield return null;
                }
                double elapsedSeconds = Time.realtimeSinceStartupAsDouble - startedAt;
                int callbacks = _provider.DownloadSamples - start;
                Debug.Log($"Official sampling: {Samples} samples of {BundleCount} bundles, " +
                    $"{watch.Elapsed.TotalMilliseconds:F3} ms, {allocations} allocations. " +
                    $"Two unobserved requests over {Frames} frames ({elapsedSeconds:F3} s): {callbacks} provider callbacks.");
                // 采样窗口可能恰好从一次采样前开始。按实际耗时计上界，以兼容低帧率宿主。
                int maxSamplesPerRequest = 1 + (int)(elapsedSeconds * 10);
                Assert.That(callbacks, Is.LessThanOrEqualTo(2 * BundleCount * maxSamplesPerRequest));
                // 批处理宿主可能在一次采样间隔内跑完 30 帧。额外跨过多个实际间隔确认仍有更新。
                start = _provider.DownloadSamples;
                startedAt = Time.realtimeSinceStartupAsDouble;
                int startFrame = Time.frameCount;
                yield return new WaitForSecondsRealtime(0.5f);
                elapsedSeconds = Time.realtimeSinceStartupAsDouble - startedAt;
                callbacks = _provider.DownloadSamples - start;
                Debug.Log($"In-flight automatic sampling: {Time.frameCount - startFrame} frames " +
                    $"({elapsedSeconds:F3} s), {callbacks} provider callbacks for two requests.");
                Assert.That(callbacks, Is.GreaterThanOrEqualTo(2 * BundleCount));
                Assert.That(callbacks, Is.LessThanOrEqualTo(2 * BundleCount * (1 + (int)(elapsedSeconds * 10))));
                Assert.That(first.IsDone || second.IsDone, Is.False);
                _provider.CompleteDownload();
                yield return Wait(first);
                yield return Wait(second);
                Assert.That(first.TakeResult(), Is.True);
                Assert.That(second.TakeResult(), Is.True);
                Assert.That(first.DownloadProgress.DownloadedBytes, Is.EqualTo(BundleCount));
                Assert.That(second.DownloadProgress.DownloadedBytes, Is.EqualTo(BundleCount));
            }
            finally
            {
                Addressables.Release(handle);
            }
            yield return Until(() => _provider.DownloadReleases == BundleCount);
        }

        private enum DownloadOutcome
        {
            Success,
            DownloadFailure,
            ReleaseFailure
        }

        [UnityTest]
        public IEnumerator BrokenDownloadStatisticsDoNotFailSuccessfulPreparation() =>
            CheckBrokenStatistics(DownloadOutcome.Success);

        [UnityTest]
        public IEnumerator BrokenDownloadStatisticsDoNotHideDownloadFailure() =>
            CheckBrokenStatistics(DownloadOutcome.DownloadFailure);

        [UnityTest]
        public IEnumerator BrokenDownloadStatisticsDoNotHideReleaseFailure() =>
            CheckBrokenStatistics(DownloadOutcome.ReleaseFailure);

        private IEnumerator CheckBrokenStatistics(DownloadOutcome outcome)
        {
            yield return Start();
            const string Key = "updates/broken-statistics";
            AddGatedDownload(Key);
            _provider.ReportBytes = true;
            var request = Own(_startup.Resources.PrepareDependenciesAsync(new[] { Key }));
            yield return Until(() => request.DownloadProgress.TotalBytes == 1);
            var samples = _provider.DownloadSamples;
            int warnings = 0;
            void ObserveWarning(string message, string stack, LogType type)
            {
                if (type == LogType.Warning && message == "Resource download progress unavailable (InvalidOperationException).")
                {
                    warnings++;
                }
            }
            Application.logMessageReceived += ObserveWarning;
            try
            {
                _provider.BeforeSample = () => throw new InvalidOperationException("ignored-provider-detail");
                yield return Until(() => _provider.DownloadSamples > samples);
                yield return new WaitForSecondsRealtime(0.2f);
            }
            finally
            {
                Application.logMessageReceived -= ObserveWarning;
            }
            Assert.That(request.IsDone, Is.False, "A statistics failure must not complete the download.");
            Assert.That(request.DownloadProgress.TotalBytes, Is.Null);
            Assert.That(request.DownloadProgress.DownloadedBytes, Is.Null);
            Assert.That(request.DownloadProgress.Percent, Is.Null);
            Assert.That(request.DownloadProgress.Stage, Is.EqualTo(ResourcePreparationStage.Downloading));
            Assert.That(_provider.DownloadReleases, Is.Zero);
            Assert.That(warnings, Is.EqualTo(1));
            float frozenProgress = request.Progress;
            Assert.That(request.Progress, Is.EqualTo(frozenProgress));
            Assert.That(_provider.DownloadSamples, Is.EqualTo(samples + 1),
                "Reading Progress must not re-enter a broken Provider after sampling is disabled.");

            if (outcome == DownloadOutcome.DownloadFailure)
            {
                LogAssert.Expect(LogType.Error, new Regex(@"^System\.InvalidOperationException: actual-download-fault$"));
                LogAssert.Expect(LogType.Error, new Regex(@"^OperationException : GroupOperation failed[\s\S]*actual-download-fault"));
                LogAssert.Expect(LogType.Error, new Regex(@"^ResourceManagerException : ProvideResources failed[\s\S]*actual-download-fault"));
                LogAssert.Expect(LogType.Error, new Regex(@"^OperationException : ChainOperation failed[\s\S]*actual-download-fault"));
                _provider.FailDownload();
                yield return Wait(request);
                Assert.That(request.Status, Is.EqualTo(ResourceRequestStatus.Failed));
                Assert.That(request.Error.Kind, Is.EqualTo(ResourceError.LoadFailed));
                Assert.That(request.Error.ToString(), Does.Contain("actual-download-fault"));
                Assert.That(request.DownloadProgress.Stage, Is.Not.EqualTo(ResourcePreparationStage.Completed));
                yield break;
            }

            if (outcome == DownloadOutcome.ReleaseFailure)
            {
                _provider.DownloadReleaseFault = new InvalidOperationException("release-after-statistics-failure");
            }
            _provider.CompleteDownload();
            yield return Wait(request);
            Assert.That(_provider.DownloadReleases, Is.EqualTo(1));
            Assert.That(request.DownloadProgress.TotalBytes, Is.Null);
            if (outcome == DownloadOutcome.ReleaseFailure)
            {
                Assert.That(request.Status, Is.EqualTo(ResourceRequestStatus.Failed));
                Assert.That(request.Error.ToString(), Does.Contain("release-after-statistics-failure"));
                Assert.That(request.DownloadProgress.Stage, Is.Not.EqualTo(ResourcePreparationStage.Completed));
            }
            else
            {
                Assert.That(request.TakeResult(), Is.True);
                Assert.That(request.DownloadProgress.Stage, Is.EqualTo(ResourcePreparationStage.Completed));
            }
        }

        [UnityTest]
        public IEnumerator ReentrantDownloadStatusCannotPublishBytesAfterCancel()
        {
            yield return Start();
            const string Key = "updates/cancel-from-progress";
            AddGatedDownload(Key);
            var request = Own(_startup.Resources.PrepareDependenciesAsync(new[] { Key }));
            yield return Until(() => _provider.DownloadPending);
            var before = request.DownloadProgress;
            _provider.ReportBytes = true;
            _provider.BeforeSample = request.Cancel;
            yield return Wait(request);
            Assert.That(request.Status, Is.EqualTo(ResourceRequestStatus.Canceled));
            Assert.That(request.DownloadProgress, Is.EqualTo(before));
            _provider.CompleteDownload();
            yield return Until(() => _provider.DownloadReleases == 1);
        }

        [Test]
        public void SignedResumeAddsOnlyTheDiscardedPrefixOnFallback()
        {
            var tracker = new ResourceDownloadTracker();
            Assert.That(tracker.Read().Percent, Is.Null);
            // 第一个文件已有 40 字节，剩余 60。第二个文件 100 字节，均只计实际将接收的部分。
            tracker.Begin(160);
            tracker.Receive(10);
            Assert.That(tracker.Read().DownloadedBytes, Is.EqualTo(10));
            tracker.RestartFile(50);
            Assert.That(tracker.Read().TotalBytes, Is.EqualTo(210));
            Assert.That(tracker.Read().DownloadedBytes, Is.EqualTo(10));
            tracker.Receive(100);
            Assert.That(tracker.Read().Stage, Is.EqualTo(ResourcePreparationStage.Downloading));
            tracker.Receive(100);
            var last = tracker.Read();
            Assert.That(last.Percent, Is.EqualTo(1f));
            Assert.That(last.Stage, Is.EqualTo(ResourcePreparationStage.Verifying));
        }

        [UnityTest]
        public IEnumerator CanceledDownload_ObservesOfficialResultAndReturnsPinAfterProviderCompletes()
        {
            yield return Start();
            ResourceEventHistory.SetRecording(true);
            const string key = "updates/download";
            AddGatedDownload(key);

            var download = Own(_startup.Resources.DownloadDependenciesAsync(new[] { key }));
            yield return Until(() => _provider.DownloadPending);
            download.Cancel();
            Assert.That(download.Status, Is.EqualTo(ResourceRequestStatus.Canceled));
            Assert.That(_provider.DownloadReleases, Is.Zero);
            Assert.That(ResourceEventHistory.Read().Count(row => row.RequestId == download.EventTrace.Id), Is.EqualTo(1));
            _provider.CompleteDownload();
            yield return Until(() => _provider.DownloadReleases == 1);
            AssertLateDelivery(download.EventTrace.Id, ResourceEventSource.Download);
        }

        private void AddGatedDownload(string key, Action onLocate = null, bool twoBundles = false)
        {
            _provider = new HashProvider();
            Addressables.ResourceManager.ResourceProviders.Add(_provider);
            var locator = new DownloadLocationMap(key, onLocate);
            _locators.Add(locator);
            var bundle = new ResourceLocationBase(key + "/bundle", key + "/bundle", _provider.ProviderId, typeof(IAssetBundleResource));
            var dependencies = twoBundles
                ? new[] { bundle, new ResourceLocationBase(key + "/large", key + "/large", _provider.ProviderId, typeof(IAssetBundleResource)) }
                : new[] { bundle };
            locator.Add(key, new ResourceLocationBase(key, key, _provider.ProviderId, typeof(TextAsset), dependencies));
            Addressables.AddResourceLocator(locator);
        }

        // DownloadDependenciesAsync resolves through this real locator before returning its official handle.
        private sealed class DownloadLocationMap : ResourceLocationMap, IResourceLocator
        {
            private Action _onLocate;
            internal DownloadLocationMap(string id, Action onLocate) : base(id) => _onLocate = onLocate;
            bool IResourceLocator.Locate(object key, Type type, out IList<IResourceLocation> locations)
            {
                var found = Locate(key, type, out locations);
                if (found && _onLocate != null)
                {
                    var action = _onLocate;
                    _onLocate = null;
                    action();
                }
                return found;
            }
        }

        [UnityTest]
        public IEnumerator DeliveryWorkIncludesSynchronousOfficialStart()
        {
            yield return Start();
            ResourceEventHistory.SetRecording(true);
            const string key = "updates/synchronous-start";
            long nestedRequest = 0;
            var interval = new System.Diagnostics.Stopwatch();
            using var scope = _startup.Resources.CreateScope("timing");
            AddGatedDownload(key, () =>
            {
                interval.Start();
                using var marker = scope.LoadAssetAsync<TextAsset>(string.Empty);
                nestedRequest = marker.EventTrace.Id;
                Thread.Sleep(20);
                interval.Stop();
            });
            var request = Own(_startup.Resources.DownloadDependenciesAsync(new[] { key }));
            yield return Until(() => _provider.DownloadPending);
            _provider.CompleteDownload();
            yield return Wait(request);
            Assert.That(request.TakeResult(), Is.True);
            var work = ResourceEventHistory.Read().Single(row => row.RequestId == request.EventTrace.Id && row.Kind == ResourceEventKind.Work);
            Assert.That(nestedRequest, Is.GreaterThan(0));
            Assert.That(work.WorkId, Is.LessThan(nestedRequest), "The work clock must start before the synchronous locator call.");
            Assert.That(work.ElapsedMilliseconds, Is.GreaterThanOrEqualTo(interval.Elapsed.TotalMilliseconds));
        }

        [UnityTest]
        public IEnumerator CanceledDownloadReleaseFailureReachesStopWithoutHistory() => CanceledDownloadReleaseFailure(false);

        [UnityTest]
        public IEnumerator CanceledDownloadReleaseFailureReachesStopWithHistory() => CanceledDownloadReleaseFailure(true);

        private IEnumerator CanceledDownloadReleaseFailure(bool recording)
        {
            yield return Start();
            ResourceEventHistory.SetRecording(recording);
            const string key = "updates/download-fault";
            AddGatedDownload(key);
            var download = Own(_startup.Resources.DownloadDependenciesAsync(new[] { key }));
            yield return Until(() => _provider.DownloadPending);
            download.Cancel();
            const string expectedStopFailure = "download-final-pin-release";
            _provider.DownloadReleaseFault = new InvalidOperationException(expectedStopFailure);
            LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex(expectedStopFailure));
            _provider.CompleteDownload();
            using var stop = _startup.StopAsync();
            yield return Wait(stop);
            // This test observes the final shutdown itself, including its expected permanent cleanup error.
            _startup = null;
            Assert.That(download.Status, Is.EqualTo(ResourceRequestStatus.Canceled));
            Assert.That(stop.Error?.ToString(), Does.Contain(expectedStopFailure));
            Assert.That(_provider.DownloadReleases, Is.EqualTo(1));
            if (recording)
            {
                var release = ResourceEventHistory.Read().Single(row => row.RequestId == download.EventTrace.Id && row.Kind == ResourceEventKind.Release);
                Assert.That(release.Status, Is.EqualTo(ResourceRequestStatus.Failed));
                Assert.That(release.Late, Is.True);
            }
            else
                Assert.That(ResourceEventHistory.Read(), Is.Empty);
        }

        [UnityTest]
        public IEnumerator CatalogSnapshotAndReleaseFailuresSurviveWithoutHistory() => CatalogSnapshotAndReleaseFailures(false);

        [UnityTest]
        public IEnumerator CatalogSnapshotAndReleaseFailuresSurviveWithHistory() => CatalogSnapshotAndReleaseFailures(true);

        [UnityTest]
        public IEnumerator CatalogReleaseCancelsFailedSnapshotAndStopReceivesBothCauses()
        {
            yield return Start(true);
            ResourceEventHistory.SetRecording(false);
            AddControlledCatalog("updates/cancel-in-release");
            var system = _startup.Resources;
            var check = Own(system.CheckForCatalogUpdatesAsync());
            yield return Until(() => _provider.Pending != 0);
            const string releaseMessage = "reentrant-final-pin-release";
            _provider.BeforeHashRelease = check.Cancel;
            _provider.HashReleaseFault = new InvalidOperationException(releaseMessage);
            LogAssert.Expect(LogType.Exception, "ResourceException: Addressables could not read the remote catalog hash.");
            _provider.CompleteHashes(" ");
            yield return Wait(check);
            using var stop = _startup.StopAsync();
            yield return Wait(stop);
            _startup = null;
            Assert.That(check.Status, Is.EqualTo(ResourceRequestStatus.Canceled));
            Assert.That(_provider.Releases, Is.EqualTo(1));
            Assert.That(stop.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(stop.Error.ToString(), Does.Contain("could not read the remote catalog hash"));
            Assert.That(stop.Error.ToString(), Does.Contain(releaseMessage));
        }

        private IEnumerator CatalogSnapshotAndReleaseFailures(bool recording)
        {
            yield return Start(true);
            ResourceEventHistory.SetRecording(recording);
            AddControlledCatalog("updates/double-fault");
            var system = _startup.Resources;
            var check = Own(system.CheckForCatalogUpdatesAsync());
            yield return Until(() => _provider.Pending != 0);
            const string unknown = "updates/unknown";
            Assert.That(Addressables.GetLocatorInfo(unknown), Is.Null);
            var next = Own(system.ApplyCatalogUpdatesAsync(new[] { unknown }));
            Assert.That(next.Status, Is.EqualTo(ResourceRequestStatus.Pending));
            _provider.HashReleaseFault = new InvalidOperationException("catalog-final-pin-release");
            _provider.CompleteHashes(" ");
            yield return Wait(check);
            Assert.That(check.Error?.ToString(), Does.Contain("could not read the remote catalog hash"));
            Assert.That(check.Error?.ToString(), Does.Contain("catalog-final-pin-release"));
            yield return Wait(next);
            Assert.That(next.Status, Is.EqualTo(ResourceRequestStatus.Failed),
                $"Queued Apply target={unknown}, progress={next.Progress}, work={system.GetDiagnostics().PendingWorkCount}, " +
                $"provides={_provider.Provides}, releases={_provider.Releases}, catalogs={string.Join(", ", _provider.CatalogsProvided)}");
            Assert.That(next.Error?.Kind, Is.EqualTo(ResourceError.AddressNotFound));
            Assert.That(system.IsAvailable, Is.True);
            Assert.That(_provider.Releases, Is.EqualTo(1));
            if (recording)
            {
                var rows = ResourceEventHistory.Read().Where(row => row.RequestId == check.EventTrace.Id).ToArray();
                Assert.That(rows.Single(row => row.Kind == ResourceEventKind.Work).Status, Is.EqualTo(ResourceRequestStatus.Succeeded));
                Assert.That(rows.Single(row => row.Kind == ResourceEventKind.Release).Status, Is.EqualTo(ResourceRequestStatus.Failed));
            }
            else
                Assert.That(ResourceEventHistory.Read(), Is.Empty);
        }

        private static void AssertLateDelivery(long requestId, ResourceEventSource source)
        {
            var rows = ResourceEventHistory.Read().Where(row => row.RequestId == requestId).ToArray();
            Assert.That(rows.Select(row => row.Kind), Is.EqualTo(new[] {
                ResourceEventKind.Terminal, ResourceEventKind.Work, ResourceEventKind.Release }));
            Assert.That(rows.All(row => row.Source == source), Is.True);
            Assert.That(rows[0].Status, Is.EqualTo(ResourceRequestStatus.Canceled));
            Assert.That(rows[1].WorkId, Is.GreaterThan(0));
            Assert.That(rows[2].WorkId, Is.EqualTo(rows[1].WorkId));
            Assert.That(rows.Skip(1).All(row => row.Phase == ResourceEventPhase.Delivery && row.Late &&
                row.Status == ResourceRequestStatus.Succeeded), Is.True);
        }

        [UnityTest]
        public IEnumerator CheckResult_IsAReadOnlySnapshot_AndReentrantCheckWaitsForRelease()
        {
            yield return Start();
            AddControlledCatalog("updates/one");
            var first = Own(_startup.Resources.CheckForCatalogUpdatesAsync());
            ResourceRequest<IReadOnlyList<string>> second = null;
            first.Completed += _ => second = Own(_startup.Resources.CheckForCatalogUpdatesAsync());
            yield return Until(() => _provider.Pending != 0);
            _provider.CompleteHashes();
            yield return Wait(first);
            var snapshot = first.TakeResult();
            Assert.That(snapshot, Is.EqualTo(new[] { "updates/one" }));
            Assert.Throws<NotSupportedException>(() => ((IList<string>)snapshot).Add("cannot-mutate"));
            Assert.That(second, Is.Not.Null);
            yield return Until(() => _provider.Provides == 2);
            Assert.That(_provider.Releases, Is.EqualTo(1), "The next check must not reuse the completed first operation or its hash dependency.");
            _provider.CompleteHashes();
            yield return Wait(second);
            Assert.That(second.TakeResult(), Is.EqualTo(snapshot));
            Assert.That(snapshot, Is.EqualTo(new[] { "updates/one" }));
        }

        [UnityTest]
        public IEnumerator CancelRunningCheck_OnlyExitsWaiting_QueuedCheckCannotOverlap()
        {
            yield return Start();
            ResourceEventHistory.SetRecording(true);
            AddControlledCatalog("updates/cancel");
            using var token = new CancellationTokenSource();
            var first = Own(_startup.Resources.CheckForCatalogUpdatesAsync(token.Token));
            yield return Until(() => _provider.Pending == 1);
            var second = Own(_startup.Resources.CheckForCatalogUpdatesAsync());
            token.Cancel();
            yield return Until(() => first.IsDone);
            Assert.That(first.Status, Is.EqualTo(ResourceRequestStatus.Canceled));
            for (var i = 0; i < 3; i++) yield return null;
            Assert.That(_provider.Provides, Is.EqualTo(1));
            Assert.That(second.IsDone, Is.False);
            _provider.CompleteHashes();
            yield return Until(() => _provider.Provides == 2);
            Assert.That(_provider.Releases, Is.EqualTo(1));
            AssertLateDelivery(first.EventTrace.Id, ResourceEventSource.CatalogCheck);
            _provider.CompleteHashes();
            yield return Wait(second);
            Assert.That(second.TakeResult(), Is.EqualTo(new[] { "updates/cancel" }));
        }

        [UnityTest]
        public IEnumerator StopDuringCanceledCheck_WaitsForOfficialDrainAndDeferredGate()
        {
            yield return Start();
            AddControlledCatalog("updates/stop");
            var check = Own(_startup.Resources.CheckForCatalogUpdatesAsync());
            yield return Until(() => _provider.Pending == 1);
            check.Cancel();
            using var stop = _startup.StopAsync();
            yield return null;
            Assert.That(stop.IsDone, Is.False, "Cancel is not an abort of the official operation.");
            _provider.CompleteHashes();
            yield return Wait(stop);
            Assert.That(stop.TakeResult(), Is.True);
            Assert.That(_provider.Releases, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator ApplyUsesOnlyExplicitIds_AndDoesNotClearOtherLocators()
        {
            yield return Start(true);
            AddControlledCatalog("updates/chosen");
            AddControlledCatalog("updates/untouched");
            var untouched = Addressables.ResourceLocators.Single(locator => locator.LocatorId == "updates/untouched");
            _provider.AutomaticHashes = true;
            using var apply = _startup.Resources.ApplyCatalogUpdatesAsync(new[] { "updates/chosen" });
            yield return Wait(apply);
            Assert.That(apply.TakeResult(), Is.True);
            Assert.That(_provider.CatalogsProvided, Is.EqualTo(new[] { "updates/chosen" }));
            Assert.That(Addressables.ResourceLocators.Any(locator => ReferenceEquals(locator, untouched)), Is.True);
        }

        [UnityTest]
        public IEnumerator ApplyCanChangeTheLocatorIdWithoutReplacingTheRegistration()
        {
            const string Id = "updates/old-name";
            const string UpdatedId = "updates/new-name";
            yield return Start(true);
            AddControlledCatalog(Id, updatedId: UpdatedId);
            var original = Addressables.GetLocatorInfo(Id);
            _provider.AutomaticHashes = true;
            using var apply = _startup.Resources.ApplyCatalogUpdatesAsync(new[] { Id });
            yield return Wait(apply);
            var updated = original.Locator;
            _locators.Add(updated);
            Assert.That(updated.LocatorId, Is.EqualTo(UpdatedId));
            Assert.That(Addressables.GetLocatorInfo(UpdatedId), Is.SameAs(original));
            Assert.That(apply.Status, Is.EqualTo(ResourceRequestStatus.Succeeded), apply.Error?.ToString());
            Assert.That(apply.TakeResult(), Is.True);
        }

        [UnityTest]
        public IEnumerator CheckWithMissingPackedCatalogHash_FailsInsteadOfReportingNoUpdate()
        {
            yield return Start();
            var catalog = AddPackedCatalog();
            using var unchanged = _startup.Resources.CheckForCatalogUpdatesAsync();
            yield return Wait(unchanged);
            Assert.That(unchanged.TakeResult(), Is.Empty, "A readable equal hash is a valid no-update check.");

            File.Delete(catalog.HashLocation.InternalId);
            using var missing = _startup.Resources.CheckForCatalogUpdatesAsync();
            yield return Wait(missing);
            Assert.That(missing.Status, Is.EqualTo(ResourceRequestStatus.Failed),
                "The missing .hash must not look like a successful same-version check.");
            Assert.That(missing.Error.Kind, Is.EqualTo(ResourceError.LoadFailed));
        }

        [UnityTest]
        public IEnumerator ApplyAfterPublishedHashDisappears_RejectsPackedFallbackForExplicitId()
        {
            yield return Start(true);
            var catalog = AddPackedCatalog();
            var before = catalog.Locator;
            var remoteHashPath = catalog.HashLocation.InternalId;
            File.WriteAllText(remoteHashPath, PublishedCatalogHash);
            using var check = _startup.Resources.CheckForCatalogUpdatesAsync();
            yield return Wait(check);
            Assert.That(check.TakeResult(), Is.EqualTo(new[] { PackedCatalogId }));

            File.Delete(remoteHashPath);
            using var apply = _startup.Resources.ApplyCatalogUpdatesAsync(new[] { PackedCatalogId });
            yield return Wait(apply);
            Assert.That(catalog.Locator, Is.Not.SameAs(before), "Unity installed its fallback locator; YL does not roll it back.");
            Assert.That(catalog.Locator.Locate("ownership/message", typeof(TextAsset), out _), Is.True);
            Assert.That(catalog.LocalHash, Is.EqualTo(PackedCatalogHash));
            Assert.That(apply.Status, Is.EqualTo(ResourceRequestStatus.Failed),
                "Unity completed with the old packed catalog, not the advertised patch.");
            Assert.That(apply.Error.Kind, Is.EqualTo(ResourceError.LoadFailed));
        }

        [UnityTest]
        public IEnumerator ApplyWithReadableEqualHash_ReturnsNoUpdate()
        {
            yield return Start(true);
            var catalog = AddPackedCatalog();
            using var apply = _startup.Resources.ApplyCatalogUpdatesAsync(new[] { PackedCatalogId });
            yield return Wait(apply);
            Assert.That(apply.TakeResult(), Is.False, "Reopening the same cached version is not a catalog update.");
            Assert.That(catalog.LocalHash, Is.EqualTo(PackedCatalogHash));
        }

        [UnityTest]
        public IEnumerator ApplyWithChangedHash_InstallsPublishedCatalogForExplicitId()
        {
            yield return Start(true);
            var catalog = AddPackedCatalog();
            const string PublishedKey = "updates/published-entry";
            Assert.That(catalog.Locator.Locate(PublishedKey, typeof(string), out _), Is.False);
            var remoteHashPath = catalog.HashLocation.InternalId;
            var remoteCatalogPath = Path.ChangeExtension(remoteHashPath, Path.GetExtension(catalog.CatalogLocation.InternalId));
            var data = ResourceContentCatalog.CreateCatalogData(new[]
            {
                new ContentCatalogDataEntry(typeof(string), remoteHashPath, typeof(TextDataProvider).FullName,
                    new object[] { PublishedKey })
            }, PackedCatalogId);
            data.BuildResultHash = PublishedCatalogHash;
            File.WriteAllBytes(remoteCatalogPath, ResourceContentCatalog.SerializeCatalogData(data));
            File.WriteAllText(remoteHashPath, PublishedCatalogHash);

            using var apply = _startup.Resources.ApplyCatalogUpdatesAsync(new[] { PackedCatalogId });
            yield return Wait(apply);
            Assert.That(apply.TakeResult(), Is.True);
            Assert.That(catalog.LocalHash, Is.EqualTo(PublishedCatalogHash));
            Assert.That(catalog.Locator.Locate(PublishedKey, typeof(string), out _), Is.True);
        }

        [UnityTest]
        public IEnumerator CanceledApplyStillRefusesBusinessUntilItsOfficialOperationSettles()
        {
            yield return Start(true);
            ResourceEventHistory.SetRecording(true);
            AddControlledCatalog("updates/delayed-apply");
            var system = _startup.Resources;
            var apply = Own(system.ApplyCatalogUpdatesAsync(new[] { "updates/delayed-apply" }));
            yield return Until(() => _provider.Pending != 0);
            Assert.That(apply.IsDone, Is.False);
            var active = system.GetDiagnostics();
            using var before = system.AcquireAssetAsync<TextAsset>("ownership/message");
            Assert.That(before.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(before.Error.Kind, Is.EqualTo(ResourceError.Busy));
            before.Dispose();
            var rejected = ResourceEventHistory.Read().Single(row => row.RequestId == before.EventTrace.Id);
            Assert.That(rejected.Source, Is.EqualTo(ResourceEventSource.Acquire));
            Assert.That(rejected.Kind, Is.EqualTo(ResourceEventKind.Terminal));
            Assert.That(rejected.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(rejected.Error, Is.EqualTo(ResourceError.Busy));
            Assert.That(rejected.WorkId, Is.Zero);
            using var rejectedCheck = system.CheckForCatalogUpdatesAsync();
            Assert.That(rejectedCheck.Error.Kind, Is.EqualTo(ResourceError.Busy));
            Assert.That(ResourceEventHistory.Read().Single(row => row.RequestId == rejectedCheck.EventTrace.Id).Kind,
                Is.EqualTo(ResourceEventKind.Terminal));
            var stillActive = system.GetDiagnostics();
            Assert.That(stillActive.RequestCount, Is.EqualTo(active.RequestCount));
            Assert.That(stillActive.PendingWorkCount, Is.EqualTo(active.PendingWorkCount));
            apply.Cancel();
            Assert.That(apply.Status, Is.EqualTo(ResourceRequestStatus.Canceled));
            using var afterCancel = system.AcquireAssetAsync<TextAsset>("ownership/message");
            Assert.That(afterCancel.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(afterCancel.Error.Kind, Is.EqualTo(ResourceError.Busy));
            using var preparation = system.PrepareDependenciesAsync(new[] { "ownership/message" });
            Assert.That(preparation.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(preparation.Error.Kind, Is.EqualTo(ResourceError.Busy));
            Assert.That(preparation.DownloadProgress.DownloadedBytes, Is.Null);
            Assert.That(system.IsAvailable, Is.False);
            _provider.CompleteHashes();
            yield return Until(() => system.IsAvailable && system.GetDiagnostics().PendingWorkCount == 0);
            Assert.That(_provider.CatalogsProvided, Is.EqualTo(new[] { "updates/delayed-apply" }));
            AssertLateDelivery(apply.EventTrace.Id, ResourceEventSource.CatalogApply);
            using var accepted = system.AcquireAssetAsync<TextAsset>("ownership/message");
            yield return Wait(accepted);
            using var lease = accepted.TakeResult();
            Assert.That(lease.Asset.text, Is.EqualTo("official addressables content"));
            using var tooLate = system.ApplyCatalogUpdatesAsync(new[] { "updates/delayed-apply" });
            Assert.That(tooLate.Error.Kind, Is.EqualTo(ResourceError.Busy));
        }

        [UnityTest]
        public IEnumerator CancelAfterOfficialCompletionKeepsObservedCatalogWorkOnTime()
        {
            yield return Start(true);
            const string id = "updates/completed-before-cancel";
            ResourceEventHistory.SetRecording(true);
            AddControlledCatalog(id);
            var system = _startup.Resources;
            var apply = Own(system.ApplyCatalogUpdatesAsync(new[] { id }));
            yield return Until(() => _provider.Pending != 0);
            // The official active UpdateCatalogs alias reports completion after YL's already registered callback.
            var active = Addressables.UpdateCatalogs(new[] { id }, false);
            bool canceledOnCompletion = false;
            active.Completed += _ =>
            {
                canceledOnCompletion = !apply.IsDone;
                apply.Cancel();
            };
            _provider.CompleteHashes();
            yield return Until(() => system.IsAvailable && system.GetDiagnostics().PendingWorkCount == 0);
            Assert.That(canceledOnCompletion, Is.True);
            Assert.That(apply.Status, Is.EqualTo(ResourceRequestStatus.Canceled));
            Assert.That(_provider.CatalogsProvided, Is.EqualTo(new[] { id }));
            var rows = ResourceEventHistory.Read().Where(row => row.RequestId == apply.EventTrace.Id).ToArray();
            Assert.That(rows.Select(row => row.Kind), Is.EqualTo(new[] {
                ResourceEventKind.Work, ResourceEventKind.Terminal, ResourceEventKind.Release }));
            Assert.That(rows[0].Status, Is.EqualTo(ResourceRequestStatus.Succeeded));
            Assert.That(rows[0].Late, Is.False);
            Assert.That(rows[2].Status, Is.EqualTo(ResourceRequestStatus.Succeeded));
            Assert.That(rows[2].WorkId, Is.EqualTo(rows[0].WorkId));
        }

        [UnityTest]
        public IEnumerator QueuedApply_RechecksBusinessWindowAtExecution()
        {
            yield return Start(true);
            AddControlledCatalog("updates/queued");
            var check = Own(_startup.Resources.CheckForCatalogUpdatesAsync());
            yield return Until(() => _provider.Pending == 1);
            using var apply = _startup.Resources.ApplyCatalogUpdatesAsync(new[] { "updates/queued" });
            using var load = _startup.Resources.AcquireAssetAsync<TextAsset>("ownership/message");
            yield return Wait(load);
            Own(load.TakeResult());
            _provider.CompleteHashes();
            yield return Wait(check);
            yield return Wait(apply);
            Assert.That(apply.Error.Kind, Is.EqualTo(ResourceError.Busy));
            Assert.That(_provider.CatalogsProvided, Is.Empty);
        }

        [UnityTest]
        public IEnumerator StopStart_DoesNotReopenBusinessWindow()
        {
            yield return Start(true);
            using var load = _startup.Resources.AcquireAssetAsync<TextAsset>("ownership/message");
            yield return Wait(load);
            Assert.That(load.Status, Is.EqualTo(ResourceRequestStatus.Succeeded), load.Error?.ToString());
            using var lease = load.TakeResult();
            Assert.That(lease, Is.Not.Null);
            lease.Dispose();
            using var stop = _startup.StopAsync();
            yield return Wait(stop);
            Assert.That(stop.TakeResult(), Is.True);
            yield return Start();
            using var rejected = _startup.Resources.ApplyCatalogUpdatesAsync(new[] { "not-a-new-startup-window" });
            yield return Wait(rejected);
            Assert.That(rejected.Error.Kind, Is.EqualTo(ResourceError.Busy));
        }

        [UnityTest]
        public IEnumerator EmptyAndNullKeysOrCatalogIds_NeverMeanAllCatalogs()
        {
            yield return Start(true);
            var locators = Addressables.ResourceLocators.ToArray();
            var initial = _startup.Resources.GetDiagnostics();
            ResourceEventHistory.SetRecording(true);
            foreach (var input in new IEnumerable<string>[] { null, Array.Empty<string>(), new[] { "" }, new[] { " " } })
            {
                using var size = _startup.Resources.GetDownloadSizeAsync(input);
                using var download = _startup.Resources.DownloadDependenciesAsync(input);
                using var apply = _startup.Resources.ApplyCatalogUpdatesAsync(input);
                var snapshot = _startup.Resources.GetDiagnostics();
                Assert.That(new[] { size.DiagnosticId, download.DiagnosticId, apply.DiagnosticId }, Is.All.EqualTo(0));
                Assert.That(snapshot.RequestCount, Is.EqualTo(initial.RequestCount));
                Assert.That(snapshot.PendingWorkCount, Is.EqualTo(initial.PendingWorkCount));
                yield return Wait(size);
                yield return Wait(download);
                yield return Wait(apply);
                Assert.That(size.Status, Is.EqualTo(ResourceRequestStatus.Failed));
                Assert.That(download.Status, Is.EqualTo(ResourceRequestStatus.Failed));
                Assert.That(apply.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            }
            var rows = ResourceEventHistory.Read();
            Assert.That(rows.Length, Is.EqualTo(12));
            Assert.That(rows.All(row => row.Kind == ResourceEventKind.Terminal && row.Error == ResourceError.InvalidAddress), Is.True);
            CollectionAssert.AreEqual(locators, Addressables.ResourceLocators.ToArray());
        }

        [UnityTest]
        public IEnumerator StoppingInsideKeyEnumerationInvalidatesTheUnregisteredRequestEvenIfEnumerationThrows()
        {
            yield return Start(true);
            ResourceEventHistory.SetRecording(true);
            var system = _startup.Resources;
            int baseline = system.GetDiagnostics().RequestCount;
            int observed = -1;
            ResourceRequest<bool> stop = null;

            IEnumerable<string> Keys()
            {
                yield return "updates/first";
                observed = system.GetDiagnostics().RequestCount;
                stop = Own(_startup.StopAsync());
                throw new InvalidOperationException("Iterator failed after stopping its service.");
            }

            using var size = system.GetDownloadSizeAsync(Keys());
            Assert.That(observed, Is.EqualTo(baseline));
            Assert.That(size.DiagnosticId, Is.Zero);
            Assert.That(size.Status, Is.EqualTo(ResourceRequestStatus.Invalidated));
            Assert.That(size.Error.Kind, Is.EqualTo(ResourceError.SessionUnavailable));
            Assert.That(size.IsDisposed, Is.True);
            var row = ResourceEventHistory.Read().Single();
            Assert.That(row.Source, Is.EqualTo(ResourceEventSource.DownloadSize));
            Assert.That(row.Kind, Is.EqualTo(ResourceEventKind.Terminal));
            Assert.That(row.Status, Is.EqualTo(size.Status));
            Assert.That(row.Error, Is.EqualTo(size.Error.Kind));
            yield return Wait(stop);
            Assert.That(stop.TakeResult(), Is.True);
        }

        private ResourceLocatorInfo AddPackedCatalog()
        {
            _packedCatalogDirectory = Path.GetFullPath(Path.Combine(Application.dataPath, "../Temp",
                "yl-packed-catalog-" + Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(_packedCatalogDirectory);
            var packedPath = Path.Combine(Addressables.RuntimePath, ResourceContentCatalog.CatalogName);
            var extension = Path.GetExtension(packedPath);
            var hashes = Enum.GetNames(typeof(ContentCatalogProvider.DependencyHashIndex))
                .Take((int)ContentCatalogProvider.DependencyHashIndex.Count).Select(name =>
                {
                    var hashPath = Path.Combine(_packedCatalogDirectory, name + ".hash");
                    File.WriteAllText(hashPath, PackedCatalogHash);
                    if (name != nameof(ContentCatalogProvider.DependencyHashIndex.Remote))
                        File.Copy(packedPath, Path.ChangeExtension(hashPath, extension));
                    return (IResourceLocation)new ResourceLocationBase(hashPath, hashPath,
                        typeof(TextDataProvider).FullName, typeof(string))
                    {
                        Data = new ProviderLoadRequestOptions { IgnoreFailures = true }
                    };
                }).ToArray();
            var localPath = Path.Combine(_packedCatalogDirectory, "packed" + extension);
            File.Copy(packedPath, localPath);
            var location = new ResourceLocationBase(PackedCatalogId, localPath,
                ResourceContentCatalog.CatalogProviderType.FullName, ResourceContentCatalog.CatalogDataType, hashes);
            var locator = new ResourceLocationMap(PackedCatalogId);
            _locators.Add(locator);
            Addressables.AddResourceLocator(locator, PackedCatalogHash, location);
            var catalog = Addressables.GetLocatorInfo(PackedCatalogId);
            Assert.That(catalog.CanUpdateContent, Is.True);
            return catalog;
        }

        private void AddControlledCatalog(string id, string localHash = "old", string updatedId = null)
        {
            if (_provider == null)
            {
                _provider = new HashProvider();
                Addressables.ResourceManager.ResourceProviders.Add(_provider);
            }
            var hashes = Enumerable.Range(0, (int)ContentCatalogProvider.DependencyHashIndex.Count)
                .Select(index => (IResourceLocation)new ResourceLocationBase(id + "/hash/" + index,
                    id + "/hash/" + index, _provider.ProviderId, typeof(string))).ToArray();
            var location = new ResourceLocationBase(updatedId ?? id, id, _provider.ProviderId, typeof(IResourceLocator), hashes);
            var locator = new ResourceLocationMap(id);
            _locators.Add(locator);
            Addressables.AddResourceLocator(locator, localHash, location);
            Assert.That(Addressables.GetLocatorInfo(id).CanUpdateContent, Is.EqualTo(!string.IsNullOrEmpty(localHash)),
                "The test catalog must satisfy this Addressables version's official dependency contract.");
        }

        private sealed class HashProvider : ResourceProviderBase, IAssetBundleResource
        {
            private readonly Queue<ProvideHandle> _downloads = new();
            private ProvideHandle? _second;
            internal bool DownloadPending => _downloads.Count != 0;
            internal int PendingDownloads => _downloads.Count;
            internal bool SecondPending => _second.HasValue;
            internal bool ReportBytes;
            internal DownloadStatus? LargeDownload;
            internal int DownloadSamples;
            internal Action BeforeSample;

            internal void CompleteSecond()
            {
                if (_second.HasValue)
                {
                    var handle = _second.Value;
                    _second = null;
                    handle.Complete<IAssetBundleResource>(this, true, null);
                }
            }
            internal int DownloadReleases;
            internal Exception DownloadReleaseFault;
            internal Exception HashReleaseFault;
            internal Action BeforeHashRelease;
            public AssetBundle GetAssetBundle() => null;

            internal void FailDownload()
            {
                var handle = _downloads.Dequeue();
                handle.Complete<IAssetBundleResource>(null, false, new InvalidOperationException("actual-download-fault"));
            }

            internal void CompleteDownload()
            {
                while (_downloads.Count != 0)
                {
                    var handle = _downloads.Dequeue();
                    handle.Complete<IAssetBundleResource>(this, true, null);
                }
            }

            private readonly Queue<ProvideHandle> _pending = new();
            internal int Provides;
            internal int Releases;
            internal bool AutomaticHashes;
            internal readonly List<string> CatalogsProvided = new();
            internal int Pending => _pending.Count;

            internal HashProvider() => m_ProviderId = "YL.UpdateTests.Hash." + Guid.NewGuid().ToString("N");
            public override bool CanProvide(Type type, IResourceLocation location) => true;
            public override Type GetDefaultType(IResourceLocation location) => location.ResourceType;
            public override void Provide(ProvideHandle handle)
            {
                if (handle.Type == typeof(IAssetBundleResource))
                {
                    bool large = handle.Location.InternalId.EndsWith("/large", StringComparison.Ordinal);
                    if (large)
                    {
                        _second = handle;
                    }
                    else
                    {
                        _downloads.Enqueue(handle);
                    }
                    handle.SetDownloadProgressCallbacks(() =>
                    {
                        DownloadSamples++;
                        BeforeSample?.Invoke();
                        if (large && LargeDownload.HasValue)
                        {
                            return LargeDownload.Value;
                        }
                        return ReportBytes ? new DownloadStatus { TotalBytes = large ? 99 : 1 } : default;
                    });
                }
                else if (handle.Type == typeof(string))
                {
                    Provides++;
                    if (AutomaticHashes) handle.Complete("new", true, null);
                    else _pending.Enqueue(handle);
                }
                else
                {
                    CatalogsProvided.Add(handle.Location.PrimaryKey);
                    handle.Complete<object>(new ResourceLocationMap(handle.Location.PrimaryKey), true, null);
                }
            }
            internal void CompleteHashes(string hash = "new")
            {
                while (_pending.Count != 0) _pending.Dequeue().Complete(hash, true, null);
            }
            public override void Release(IResourceLocation location, object asset)
            {
                if (asset is string)
                {
                    Releases++;
                    BeforeHashRelease?.Invoke();
                    if (HashReleaseFault != null)
                        throw HashReleaseFault;
                }
                if (ReferenceEquals(asset, this))
                {
                    DownloadReleases++;
                    if (DownloadReleaseFault != null)
                        throw DownloadReleaseFault;
                }
            }
        }

        private static IEnumerator Wait<T>(ResourceRequest<T> request) => Until(() => request.IsDone);
        private static IEnumerator Until(Func<bool> condition)
        {
            var end = Time.realtimeSinceStartupAsDouble + 30;
            while (!condition() && Time.realtimeSinceStartupAsDouble < end) yield return null;
            Assert.That(condition(), Is.True, "The official operation did not settle within 30 seconds.");
        }
    }
}
#endif
