using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Resource;
using YLFramework.Core;
using YLFramework.Resource;

namespace YLFramework.Tests.Resource
{
    public class ResourceStartupTests
    {
        private readonly ResourceSessionTests _scene = new();
        // Runtime ownership is established by a fresh case-body iterator after EnterPlayMode has resumed.
        private ResourceStartup _owner;
        private AssetLease<TextAsset> _held;
        private ResourceLocationMap _locator;
        private ToneProvider _provider;
        private AudioClip _clip;
        private ForeignCore _foreign;
        [SetUp] public void SetUp() => _scene.SetUp();

        private sealed class ForeignCore : ICoreResourceProvider
        {
            public CoreResourceRequest<string> ReadTextAsync(string projectId, string address) => throw new NotSupportedException();
            public CorePrefabLease AcquirePrefab(string projectId, string address) => throw new NotSupportedException();
            public CoreResourceRequest<CorePrefabLease> AcquirePrefabAsync(string projectId, string address) => throw new NotSupportedException();
            public CoreResourceRequest<CoreSceneResult> LoadSceneAsync(string projectId, string address, LoadSceneMode mode) => throw new NotSupportedException();
        }

        [UnityTest]
        public IEnumerator StartupWaitersCancelIndependentlyAndAnotherStartupCannotJoinTheOwner()
        {
            yield return new EnterPlayMode();
            yield return StartupWaitersCase();
            yield return new ExitPlayMode();
        }

        // UTF restores the outer iterator PC, not its display-class locals. Do not capture across EnterPlayMode.
        private IEnumerator StartupWaitersCase()
        {
            Assert.That(Application.isPlaying, Is.True);
            Assert.That(ResourceSystem.Current, Is.Null);
            _owner = new ResourceStartup(new ResourceConfiguration());
            using var first = _owner.StartAsync();
            using var canceled = _owner.StartAsync();
            using var follower = _owner.StartAsync();
            Assert.That(first.Status, Is.EqualTo(ResourceRequestStatus.Pending));
            int cancellations = 0;
            canceled.Completed += _ => cancellations++;
            canceled.Cancel();
            Assert.That(canceled.Status, Is.EqualTo(ResourceRequestStatus.Canceled));
            Assert.That(canceled.Error.Kind, Is.EqualTo(ResourceError.Canceled));
            yield return ResourceSessionTests.Wait(() => first.IsDone && follower.IsDone, "independent startup observers");
            Assert.That(first.Status, Is.EqualTo(ResourceRequestStatus.Succeeded), first.Error?.ToString());
            Assert.That(follower.Status, Is.EqualTo(ResourceRequestStatus.Succeeded), follower.Error?.ToString());
            Assert.That(first.TakeResult(), Is.SameAs(_owner));
            Assert.That(follower.TakeResult(), Is.SameAs(_owner));
            Assert.That(cancellations, Is.EqualTo(1));
            Assert.That(Assert.Throws<ResourceException>(() => canceled.TakeResult()).Kind, Is.EqualTo(ResourceError.Canceled));
            var resources = _owner.Resources;
            using var repeated = _owner.StartAsync();
            Assert.That(repeated.TakeResult().Resources, Is.SameAs(resources));
            using var other = new ResourceStartup(new ResourceConfiguration());
            using var conflict = other.StartAsync();
            Assert.That(conflict.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(conflict.Error.Kind, Is.EqualTo(ResourceError.ConfigurationConflict));
            Assert.That(other.Resources, Is.Null);
            Assert.That(other.OwnsResourceSystem, Is.False);
            yield return ResourceSessionTests.Stop(other);
            Assert.That(resources.IsAvailable, Is.True);
            Assert.That(CoreResourceAccess.Provider, Is.SameAs(_owner.CoreProvider));
            yield return ResourceSessionTests.Stop(_owner);
        }

        [UnityTest]
        public IEnumerator FailedInitializationKeepsStopOwner()
        {
            yield return new EnterPlayMode();
            yield return FailedInitializationCase();
            yield return new ExitPlayMode();
        }

        private IEnumerator FailedInitializationCase()
        {
            var external = new ResourceLocationMap("external-before-startup");
            Addressables.AddResourceLocator(external);
            try
            {
                _owner = new ResourceStartup(new ResourceConfiguration(enableStartupCatalogUpdates: true));
                using var failed = _owner.StartAsync();
                yield return ResourceSessionTests.Wait(() => failed.IsDone, "controlled startup with an external locator");
                Assert.That(failed.Status, Is.EqualTo(ResourceRequestStatus.Failed));
                Assert.That(failed.Error.Kind, Is.EqualTo(ResourceError.ConfigurationConflict));
                var service = ResourceSystem.GetOwnedSystem(_owner);
                Assert.That(service.State, Is.EqualTo(ResourceSystemState.Failed));
                Assert.That(_owner.OwnsResourceSystem, Is.True);
                Assert.That(_owner.Resources, Is.Null);
                Assert.That(_owner.CoreProvider, Is.Null);
                Assert.That(ResourceSystem.Current, Is.Null);

                using var other = new ResourceStartup();
                using var rejected = other.StartAsync();
                Assert.That(rejected.Error.Kind, Is.EqualTo(ResourceError.ConfigurationConflict));
                Assert.That(other.OwnsResourceSystem, Is.False);
                yield return ResourceSessionTests.Stop(other);
                Assert.That(ResourceSystem.GetOwnedSystem(_owner), Is.SameAs(service));
                yield return ResourceSessionTests.Stop(_owner);
                Assert.That(service.State, Is.EqualTo(ResourceSystemState.Closed));
                Assert.That(_owner.OwnsResourceSystem, Is.False);
                Assert.That(Addressables.ResourceLocators, Does.Contain(external));
            }
            finally
            {
                Addressables.RemoveResourceLocator(external);
            }

            yield return ResourceSessionTests.Start(_owner);
            yield return ResourceSessionTests.Stop(_owner);
        }

        [UnityTest]
        public IEnumerator CancelingOnlyWaiterKeepsStopOwnerUntilShutdown()
        {
            yield return new EnterPlayMode();
            yield return CancelOnlyWaiterCase();
            yield return new ExitPlayMode();
        }

        private IEnumerator CancelOnlyWaiterCase()
        {
            _owner = new ResourceStartup();
            using var start = _owner.StartAsync();
            Assert.That(start.Status, Is.EqualTo(ResourceRequestStatus.Pending));
            Assert.That(_owner.OwnsResourceSystem, Is.True);
            Assert.That(_owner.Resources, Is.Null);
            start.Cancel();
            Assert.That(start.Status, Is.EqualTo(ResourceRequestStatus.Canceled));
            Assert.That(_owner.OwnsResourceSystem, Is.True);
            Assert.That(_owner.Resources, Is.Null);
            using var stop = _owner.StopAsync();
            Assert.That(_owner.Resources, Is.Null);
            yield return ResourceSessionTests.Wait(() => stop.IsDone, "stop after canceling the only waiter");
            Assert.That(stop.TakeResult(), Is.True);
            Assert.That(_owner.OwnsResourceSystem, Is.False);
            Assert.That(CoreResourceAccess.Provider, Is.Null);
            yield return ResourceSessionTests.Start(_owner);
            yield return ResourceSessionTests.Stop(_owner);
        }

        [UnityTest]
        public IEnumerator BusyStopFreezesAdmissionButKeepsIndependentOwnershipUntilReleaseAndRetry()
        {
            yield return new EnterPlayMode();
            yield return BusyStopCase();
            yield return new ExitPlayMode();
        }

        private IEnumerator BusyStopCase()
        {
            Assert.That(Application.isPlaying, Is.True);
            _owner = new ResourceStartup(new ResourceConfiguration());
            yield return ResourceSessionTests.Start(_owner);
            var resources = _owner.Resources;
            using var acquired = resources.AcquireAssetAsync<TextAsset>(ResourceSessionTests.MessageKey);
            yield return ResourceSessionTests.Wait(() => acquired.IsDone, "independent asset before Busy");
            Assert.That(acquired.Status, Is.EqualTo(ResourceRequestStatus.Succeeded), acquired.Error?.ToString());
            var unclaimedSnapshot = resources.GetDiagnostics();
            int originalId = unclaimedSnapshot.Leases.Single(lease => lease.Key == ResourceSessionTests.MessageKey).Id;
            Assert.That(unclaimedSnapshot.Leases.Single(lease => lease.Id == originalId).IsRequestHeld, Is.True);
            _held = acquired.TakeResult();
            var claimed = resources.GetDiagnostics().Leases.Single(lease => lease.Id == originalId);
            Assert.That(claimed.IsRequestHeld || claimed.HasScope || claimed.IsInternal, Is.False);
            Assert.That(unclaimedSnapshot.Leases.Single(lease => lease.Id == originalId).IsRequestHeld, Is.True);
            const string retainedOwner = "Busy snapshot retained consumer";
            using var retained = _held.Retain(retainedOwner);
            int retainedId = resources.GetDiagnostics().Leases.Single(lease => lease.Owner == retainedOwner).Id;
            // 相同的键和持有者标签不能替代真实租约身份。
            using var scope = resources.CreateScope(retainedOwner);
            scope.Own(_held.Retain(retainedOwner));
            using var prefabRequest = resources.AcquireAssetAsync<GameObject>("ownership/prefab");
            yield return prefabRequest;
            using var prefab = prefabRequest.TakeResult();
            using var cache = resources.GetOrCreateInstanceCache(prefab);
            prefab.Dispose();

            using var unclaimed = resources.AcquireAssetAsync<TextAsset>(ResourceSessionTests.MessageKey);
            var reservation = unclaimed.GetAwaiter();
            yield return ResourceSessionTests.Wait(() => reservation.IsCompleted, "reserved success before delivery");
            Assert.That(unclaimed.Status, Is.EqualTo(ResourceRequestStatus.Succeeded));
            var ready = resources.GetDiagnostics();
            Assert.That(ready.State, Is.EqualTo(ResourceSystemState.Ready));
            Assert.That(ready.HasShutdownAssessment, Is.False);
            Assert.That(ready.LeaseCount, Is.EqualTo(5));
            Assert.That(ready.Leases.Any(lease => lease.BlocksShutdown), Is.False);
            Assert.That(ready.Leases.Single(lease => lease.HasScope).Owner, Is.EqualTo(retainedOwner));
            Assert.That(ready.Leases.Single(lease => lease.IsInternal).Key, Is.EqualTo("ownership/prefab"));
            var staged = ready.Leases.Single(lease => lease.IsRequestHeld);
            Assert.That(staged.Key, Is.EqualTo(ResourceSessionTests.MessageKey));
            Assert.That(staged.Id, Is.Not.EqualTo(originalId).And.Not.EqualTo(retainedId));

            using var pending = resources.AcquireAssetAsync<TextAsset>(ResourceSessionTests.MessageKey);
            Assert.That(pending.Status, Is.EqualTo(ResourceRequestStatus.Pending));
            ResourceDiagnosticsReport freezing = null;
            pending.Completed += _ => freezing = resources.GetDiagnostics();
            ResourceException originalBusy;
            using (var busy = _owner.StopAsync())
            {
                Assert.That(busy.Status, Is.EqualTo(ResourceRequestStatus.Failed));
                originalBusy = busy.Error;
                Assert.That(originalBusy.Kind, Is.EqualTo(ResourceError.Busy));
                Assert.That(originalBusy.Message, Does.Contain($"#{originalId} ").And.Contain($"#{retainedId} ")
                    .And.Contain(ResourceSessionTests.MessageKey).And.Contain(retainedOwner));
            }
            Assert.That(freezing, Is.Not.Null);
            Assert.That(freezing.State, Is.EqualTo(ResourceSystemState.ShuttingDown));
            Assert.That(freezing.HasShutdownAssessment, Is.False, "冻结通知内不应发布最终判定。");
            Assert.That(freezing.Leases.Any(lease => lease.BlocksShutdown), Is.False);
            Assert.That(freezing.Leases.Any(lease => lease.Id == staged.Id), Is.False);
            Assert.That(Assert.Throws<ResourceException>(() => reservation.GetResult()).Kind,
                Is.EqualTo(ResourceError.SessionUnavailable));
            var blocked = resources.GetDiagnostics();
            AssertBlockers(blocked, originalId, retainedId);
            Assert.That(blocked.Leases.Any(lease => lease.IsRequestHeld), Is.False);
            Assert.That(blocked.Leases.Count(lease => lease.HasScope), Is.EqualTo(1));
            Assert.That(blocked.Leases.Count(lease => lease.IsInternal), Is.EqualTo(1));
            Assert.That(resources.IsAvailable, Is.False, "Busy does not reopen admission.");
            Assert.That(_owner.OwnsResourceSystem, Is.True);
            Assert.That(resources.IsSessionActive, Is.True);
            Assert.That(resources.State, Is.EqualTo(ResourceSystemState.ShuttingDown));
            Assert.That(ResourceSystem.Current, Is.SameAs(resources));
            Assert.That(CoreResourceAccess.Provider, Is.SameAs(_owner.CoreProvider));
            Assert.That(_held.IsValid, Is.True);
            Assert.That(_held.Asset.text, Is.EqualTo(ResourceSessionTests.MessageText));
            Assert.That(pending.Status, Is.EqualTo(ResourceRequestStatus.Invalidated));
            Assert.That(pending.IsDisposed, Is.True);
            Assert.Throws<ObjectDisposedException>(() => pending.TakeResult());
            retained.Dispose();
            using (var retry = _owner.StopAsync())
            {
                Assert.That(retry.Status, Is.EqualTo(ResourceRequestStatus.Failed));
                Assert.That(retry.Error.Kind, Is.EqualTo(ResourceError.Busy));
                Assert.That(retry.Error.Message, Does.Contain($"#{originalId} ").And.Not.Contain($"#{retainedId} ").And.Not.Contain(retainedOwner));
                Assert.That(originalBusy.Message, Does.Contain($"#{retainedId} ").And.Contain(retainedOwner));
            }
            AssertBlockers(resources.GetDiagnostics(), originalId);
            using var rejected = resources.AcquireAssetAsync<TextAsset>(ResourceSessionTests.MessageKey);
            Assert.That(rejected.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(rejected.Error.Kind, Is.EqualTo(ResourceError.SessionUnavailable));
            Assert.That(Assert.Throws<ResourceException>(() => resources.TryAcquireLoaded<TextAsset>(ResourceSessionTests.MessageKey, out _)).Kind,
                Is.EqualTo(ResourceError.SessionUnavailable));
            _held.Dispose();
            _held = null;
            AssertBlockers(resources.GetDiagnostics());
            yield return ResourceSessionTests.Stop(_owner);
            Assert.That(CoreResourceAccess.Provider, Is.Null);
            Assert.That(ready.Leases.Single(lease => lease.IsRequestHeld).Id, Is.EqualTo(staged.Id));
            AssertBlockers(blocked, originalId, retainedId);
            Assert.That(resources.GetDiagnosticsHistory(), Is.Empty);
        }

        private static void AssertBlockers(ResourceDiagnosticsReport snapshot, params int[] expected)
        {
            Assert.That(snapshot.State, Is.EqualTo(ResourceSystemState.ShuttingDown));
            Assert.That(snapshot.HasShutdownAssessment, Is.True);
            Assert.That(snapshot.ShutdownBlockerCount, Is.EqualTo(expected.Length));
            Assert.That(snapshot.Leases.Where(lease => lease.BlocksShutdown).Select(lease => lease.Id),
                Is.EquivalentTo(expected));
        }

        [UnityTest]
        public IEnumerator UnclaimedSuccessfulAssetIsReturnedByStopWithoutBusyOrLogger()
        {
            yield return new EnterPlayMode();
            yield return StopUnclaimedCase();
            yield return new ExitPlayMode();
        }

        private IEnumerator StopUnclaimedCase()
        {
            Assert.That(global::YLFramework.Logging.LoggerManager.Current, Is.Null);
            _owner = new ResourceStartup(bindCoreResourceProvider: false);
            yield return ResourceSessionTests.Start(_owner);
            var system = _owner.Resources;
            using var request = system.AcquireAssetAsync<TextAsset>(ResourceSessionTests.MessageKey);
            yield return ResourceSessionTests.Wait(() => request.IsDone, "unclaimed asset");
            Assert.That(request.Status, Is.EqualTo(ResourceRequestStatus.Succeeded));
            var before = system.GetDiagnostics();
            Assert.That(before.Leases.Single().IsRequestHeld, Is.True);
            Assert.That(before.Leases.Single().BlocksShutdown, Is.False);
            Assert.That(request.IsDisposed, Is.False);
            yield return ResourceSessionTests.Stop(_owner);
            Assert.That(request.IsDisposed, Is.True);
            Assert.Throws<ObjectDisposedException>(() => request.TakeResult());
            Assert.That(before.Leases.Single().IsRequestHeld, Is.True);
            Assert.That(system.GetDiagnostics().HasShutdownAssessment, Is.False);
            Assert.That(global::YLFramework.Logging.LoggerManager.Current, Is.Null);
        }

        [UnityTest]
        public IEnumerator FailedResultReturnDoesNotInterruptStopOrHideTheErrorAfterBusy()
        {
            yield return new EnterPlayMode();
            yield return StopWithReleaseFaultCase();
            yield return new ExitPlayMode();
        }

        private IEnumerator StopWithReleaseFaultCase()
        {
            _owner = new ResourceStartup();
            yield return ResourceSessionTests.Start(_owner);
            var system = _owner.Resources;
            using var acquired = system.AcquireAssetAsync<TextAsset>(ResourceSessionTests.MessageKey);
            yield return acquired;
            _held = acquired.TakeResult();
            var scope = system.CreateScope("healthy stop scope");
            using var loading = scope.LoadAssetAsync<TextAsset>(ResourceSessionTests.MessageKey);
            yield return loading;
            Assert.That(loading.TakeResult().text, Is.EqualTo(ResourceSessionTests.MessageText));

            var probe = new ResourceSessionTests.ShutdownReleaseProbe(system);
            probe.ExpectFaultLog();
            using var busy = _owner.StopAsync();
            Assert.That(busy.Error?.Kind, Is.EqualTo(ResourceError.Busy));
            Assert.That(_held.IsValid && !scope.IsDisposed, Is.True);
            probe.AssertSettled(system);

            _held.Dispose();
            _held = null;
            using var stop = _owner.StopAsync();
            yield return ResourceSessionTests.Wait(() => stop.IsDone, "stop reports failed cleanup");
            Assert.That(stop.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(stop.Error.Kind, Is.EqualTo(ResourceError.LoadFailed));
            Assert.That(((AggregateException)stop.Error.InnerException).Flatten().InnerExceptions, Does.Contain(probe.Fault));
            probe.AssertSettled(system);
            var report = system.GetDiagnostics();
            AssertBlockers(report);
            Assert.That(report.Errors.Any(error => error.Contains(probe.Fault.Message)), Is.True);
            Assert.That(report.LeaseCount + report.ScopeCount + report.RequestCount +
                report.PendingWorkCount + report.DrainingHandleCount, Is.Zero);
        }

        [UnityTest]
        public IEnumerator WorkbenchDoesNotAttributeThePreviousSnapshotToAReplacementService()
        {
            yield return new EnterPlayMode();
            yield return ReplaceSnapshotService();
            yield return new ExitPlayMode();
        }

        private IEnumerator ReplaceSnapshotService()
        {
            _owner = new ResourceStartup(bindCoreResourceProvider: false);
            yield return ResourceSessionTests.Start(_owner);
            var state = new ResourceWorkbenchSnapshotView.State();
            var report = _owner.Resources.GetDiagnostics();
            state.Record(report, _owner.Resources.GetDiagnosticsHistory());
            using var view = new ResourceWorkbenchSnapshotView(state);
            var note = view.Root.Q<Label>("workbench-snapshot-availability");
            Assert.That(note.style.display.value, Is.EqualTo(DisplayStyle.None));
            yield return ResourceSessionTests.Stop(_owner);
            _owner = new ResourceStartup(bindCoreResourceProvider: false);
            yield return ResourceSessionTests.Start(_owner);
            view.RefreshAvailability();
            Assert.That(note.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(note.text, Does.Contain("上一服务"));
            Assert.That(state.Selected, Is.SameAs(report));
            Assert.That(_owner.Resources.GetDiagnosticsHistory(), Is.Empty);
            yield return ResourceSessionTests.Stop(_owner);
        }

        [UnityTest]
        public IEnumerator LateProviderDrainKeepsStopPendingWithoutAnIndependentBlocker()
        {
            yield return new EnterPlayMode();
            yield return LateProviderDrainCase();
            yield return new ExitPlayMode();
        }

        private IEnumerator LateProviderDrainCase()
        {
            _owner = new ResourceStartup(bindCoreResourceProvider: false);
            yield return ResourceSessionTests.Start(_owner);
            RegisterTone();
            var system = _owner.Resources;
            _provider.DeferCompletion = true;
            using var request = system.AcquireAssetAsync<AudioClip>("startup-c05/tone");
            yield return ResourceSessionTests.Wait(() => _provider.Provides == 1, "deferred tone delivery");
            using var stop = _owner.StopAsync();
            yield return ResourceSessionTests.Wait(() => system.GetDiagnostics().DrainingHandleCount == 1,
                "late provider handle entered drain");
            var draining = system.GetDiagnostics();
            Assert.That(stop.IsDone, Is.False);
            Assert.That(request.Status, Is.EqualTo(ResourceRequestStatus.Invalidated));
            Assert.That(draining.DrainingHandles.Single().Key, Is.EqualTo("startup-c05/tone"));
            AssertBlockers(draining);
            _provider.CompletePending();
            yield return ResourceSessionTests.Wait(() => stop.IsDone, "stop after late handle release");
            Assert.That(stop.TakeResult(), Is.True);
            Assert.That(_provider.Releases, Is.EqualTo(1));
            Assert.That(system.GetDiagnostics().DrainingHandleCount, Is.Zero);
            Assert.That(draining.DrainingHandleCount, Is.EqualTo(1));
            RemoveTone();
        }

        [UnityTest]
        public IEnumerator AwaitInFlightAtStopReceivesItsOriginalSessionError()
        {
            yield return new EnterPlayMode();
            yield return AwaitAtStopCase();
            yield return new ExitPlayMode();
        }

        private IEnumerator AwaitAtStopCase()
        {
            _owner = new ResourceStartup();
            yield return ResourceSessionTests.Start(_owner);
            using var load = _owner.Resources.AcquireAssetAsync<TextAsset>(ResourceSessionTests.MessageKey);
            int resumed = 0;
            var awaiting = ResourceSessionTests.ObserveAwaitError(load, () => resumed++);
            Assert.That(awaiting.IsCompleted, Is.False);
            yield return ResourceSessionTests.Stop(_owner);
            Assert.That(awaiting.IsCompletedSuccessfully, Is.True);
            Assert.That(awaiting.Result, Is.SameAs(load.Error));
            Assert.That(load.Error.Kind, Is.EqualTo(ResourceError.SessionUnavailable));
            Assert.That(resumed, Is.EqualTo(1));
            Assert.Throws<ObjectDisposedException>(() => load.GetAwaiter());
        }

        [UnityTest]
        public IEnumerator AStartupCallbackCanStopBeforeAnotherObserverClaimsTheService()
        {
            yield return new EnterPlayMode();
            yield return ReentrantStopCase();
            yield return new ExitPlayMode();
        }

        private IEnumerator ReentrantStopCase()
        {
            _owner = new ResourceStartup();
            using var first = _owner.StartAsync();
            using var second = _owner.StartAsync();
            ResourceRequest<ResourceStartup> readyButUnclaimed = null;
            ResourceRequest<bool> stop = null;
            int notifications = 0;
            first.Completed += done =>
            {
                done.TakeResult();
                readyButUnclaimed = _owner.StartAsync();
                stop = _owner.StopAsync();
            };
            second.Completed += _ => notifications++;

            yield return ResourceSessionTests.Wait(() => second.IsDone && stop?.IsDone == true, "reentrant startup stop");
            using (stop)
            using (readyButUnclaimed)
            {
                Assert.That(stop.TakeResult(), Is.True);
                Assert.That(notifications, Is.EqualTo(1));
                Assert.That(second.Status, Is.EqualTo(ResourceRequestStatus.Invalidated));
                Assert.That(Assert.Throws<ResourceException>(() => second.TakeResult()).Kind,
                    Is.EqualTo(ResourceError.SessionUnavailable));
                Assert.That(Assert.Throws<ResourceException>(() => readyButUnclaimed.TakeResult()).Kind,
                    Is.EqualTo(ResourceError.SessionUnavailable));
            }
        }

        [UnityTest]
        public IEnumerator DefaultStartupRejectsAnExistingCoreBindingAndCanRetry()
        {
            yield return new EnterPlayMode();
            yield return ExistingCoreBindingCase();
            yield return new ExitPlayMode();
        }

        private IEnumerator ExistingCoreBindingCase()
        {
            _foreign = new ForeignCore();
            CoreResourceAccess.Bind(_foreign);
            _owner = new ResourceStartup();

            using var first = _owner.StartAsync();
            yield return ResourceSessionTests.Wait(() => first.IsDone, "startup with an existing Core binding");
            Assert.That(first.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(first.Error.Kind, Is.EqualTo(ResourceError.ConfigurationConflict));
            Assert.That(_owner.OwnsResourceSystem, Is.True);
            Assert.That(_owner.Resources, Is.Null);
            Assert.That(_owner.CoreProvider, Is.Null);
            Assert.That(CoreResourceAccess.Provider, Is.SameAs(_foreign));

            using var retry = _owner.StartAsync();
            yield return ResourceSessionTests.Wait(() => retry.IsDone, "startup retry with an existing Core binding");
            Assert.That(retry.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(retry.Error.Kind, Is.EqualTo(ResourceError.ConfigurationConflict));
            Assert.That(CoreResourceAccess.Provider, Is.SameAs(_foreign));
            yield return ResourceSessionTests.Stop(_owner);
            Assert.That(CoreResourceAccess.Provider, Is.SameAs(_foreign));

            Assert.That(CoreResourceAccess.Unbind(_foreign), Is.True);
            _foreign = null;
            yield return ResourceSessionTests.Start(_owner);
            Assert.That(_owner.CoreProvider, Is.Not.Null);
            Assert.That(CoreResourceAccess.Provider, Is.SameAs(_owner.CoreProvider));
            yield return ResourceSessionTests.Stop(_owner);
        }

        [UnityTest]
        public IEnumerator FailedOptionalAssemblyCannotPretendSuccessOnRetryOrLoseItsCleanupResponsibility()
        {
            yield return new EnterPlayMode();
            yield return FailedOptionalAssemblyCase();
            yield return new ExitPlayMode();
        }

        private IEnumerator FailedOptionalAssemblyCase()
        {
            Assert.That(Application.isPlaying, Is.True);
            _owner = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            yield return ResourceSessionTests.Start(_owner);
            yield return ResourceSessionTests.Stop(_owner); // Prove official runtime data exists before testing invalid input.
            _foreign = new ForeignCore();
            CoreResourceAccess.Bind(_foreign);
            _owner = new ResourceStartup();
            using var failed = _owner.StartAsync();
            yield return ResourceSessionTests.Wait(() => failed.IsDone, "optional Core binding conflict");
            Assert.That(failed.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(failed.Error.Kind, Is.EqualTo(ResourceError.ConfigurationConflict));
            Assert.That(CoreResourceAccess.Provider, Is.SameAs(_foreign), "Failed optional assembly cannot publish a replacement binding.");
            var created = ResourceSystem.GetOwnedSystem(_owner);
            Assert.That(created.State, Is.EqualTo(ResourceSystemState.Ready));
            Assert.That(_owner.OwnsResourceSystem, Is.True);
            Assert.That(_owner.Resources, Is.Null);
            Assert.That(ResourceSystem.Current, Is.SameAs(created));
            using var retried = _owner.StartAsync();
            yield return ResourceSessionTests.Wait(() => retried.IsDone, "optional Core binding retry");
            Assert.That(retried.Status, Is.EqualTo(ResourceRequestStatus.Failed), "A ready service is not proof that consumer assembly succeeded.");
            Assert.That(retried.Error.Kind, Is.EqualTo(failed.Error.Kind));
            Assert.That(created.AudioProviderCount, Is.Zero);
            Assert.That(CoreResourceAccess.Provider, Is.SameAs(_foreign));
            Assert.That(ResourceSystem.GetOwnedSystem(_owner), Is.SameAs(created));
            Assert.That(_owner.Resources, Is.Null);
            Assert.That(_owner.OwnsResourceSystem, Is.True);
            Assert.That(CoreResourceAccess.Unbind(_foreign), Is.True);
            _foreign = null;
            yield return ResourceSessionTests.Start(_owner);
            Assert.That(_owner.Resources, Is.SameAs(created));
            Assert.That(CoreResourceAccess.Provider, Is.SameAs(_owner.CoreProvider));
            yield return ResourceSessionTests.Stop(_owner);
            Assert.That(ResourceSystem.Current, Is.Null);
        }

        [UnityTest]
        public IEnumerator StaleStartupAndProviderCannotUnbindOrTakeOwnershipOfAnExplicitReplacement()
        {
            yield return new EnterPlayMode();
            yield return StaleStartupCase();
            yield return new ExitPlayMode();
        }

        private IEnumerator StaleStartupCase()
        {
            Assert.That(Application.isPlaying, Is.True);
            _owner = new ResourceStartup(new ResourceConfiguration());
            yield return ResourceSessionTests.Start(_owner);
            var oldStartup = _owner;
            var oldProvider = _owner.CoreProvider;
            using var unclaimed = _owner.StartAsync();
            Assert.That(unclaimed.Status, Is.EqualTo(ResourceRequestStatus.Succeeded));
            _foreign = new ForeignCore();
            CoreResourceAccess.Bind(_foreign);
            using var retry = _owner.StartAsync();
            Assert.That(retry.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(retry.Error.Kind, Is.EqualTo(ResourceError.ConfigurationConflict));
            Assert.That(Assert.Throws<ResourceException>(() => unclaimed.TakeResult()).Kind,
                Is.EqualTo(ResourceError.ConfigurationConflict));
            Assert.That(_owner.OwnsResourceSystem, Is.True);
            Assert.That(CoreResourceAccess.Provider, Is.SameAs(_foreign));
            yield return ResourceSessionTests.Stop(oldStartup);
            Assert.That(CoreResourceAccess.Provider, Is.SameAs(_foreign));
            _owner = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            yield return ResourceSessionTests.Start(_owner);
            var replacement = _owner.Resources;
            using var rejected = oldStartup.StartAsync();
            Assert.That(rejected.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(rejected.Error.Kind, Is.EqualTo(ResourceError.ConfigurationConflict));
            Assert.That(oldStartup.Resources, Is.Null);
            Assert.That(oldStartup.OwnsResourceSystem, Is.False);
            using var staleRead = oldProvider.ReadTextAsync("ownership", "message");
            Assert.That(staleRead.Status, Is.EqualTo(CoreResourceStatus.Failed));
            Assert.That(staleRead.Error.Kind, Is.EqualTo(CoreResourceError.Unavailable));
            yield return ResourceSessionTests.Stop(oldStartup);
            oldStartup.Dispose();
            Assert.That(replacement.IsAvailable, Is.True);
            Assert.That(ResourceSystem.Current, Is.SameAs(replacement));
            Assert.That(CoreResourceAccess.Provider, Is.SameAs(_foreign));
            Assert.That(CoreResourceAccess.Unbind(oldProvider), Is.False);
            yield return ResourceSessionTests.Stop(_owner);
            Assert.That(CoreResourceAccess.Provider, Is.SameAs(_foreign));
            CoreResourceAccess.Unbind(_foreign);
            _foreign = null;
        }

        [UnityTest]
        public IEnumerator StopBeforeTheFirstStartupTickRejectsLateCompositionAndTheSameOwnerCanRetry()
        {
            yield return new EnterPlayMode();
            yield return StopBeforeFirstTickCase();
            yield return new ExitPlayMode();
        }

        private IEnumerator StopBeforeFirstTickCase()
        {
            Assert.That(Application.isPlaying, Is.True);
            _owner = new ResourceStartup();
            using var starting = _owner.StartAsync();
            Assert.That(starting.Status, Is.EqualTo(ResourceRequestStatus.Pending));
            using var stopping = _owner.StopAsync();
            yield return ResourceSessionTests.Wait(() => starting.IsDone && stopping.IsDone, "stop during initialization");
            Assert.That(starting.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(starting.Error.Kind, Is.EqualTo(ResourceError.Canceled));
            Assert.That(stopping.Status, Is.EqualTo(ResourceRequestStatus.Succeeded), stopping.Error?.ToString());
            Assert.That(stopping.TakeResult(), Is.True);
            Assert.That(_owner.Resources, Is.Null);
            Assert.That(_owner.CoreProvider, Is.Null);
            Assert.That(_owner.OwnsResourceSystem, Is.False);
            Assert.That(ResourceSystem.Current, Is.Null);
            Assert.That(CoreResourceAccess.Provider, Is.Null);
            yield return ResourceSessionTests.Start(_owner);
            Assert.That(CoreResourceAccess.Provider, Is.SameAs(_owner.CoreProvider));
            yield return ResourceSessionTests.Stop(_owner);
        }

        [UnityTest]
        public IEnumerator DefaultStartupSupportsOnDemandAudioWithinOneSession()
        {
            yield return new EnterPlayMode();
            yield return OnDemandAudioCase();
            yield return new ExitPlayMode();
        }

        private IEnumerator OnDemandAudioCase()
        {
            _owner = new ResourceStartup();
            yield return ResourceSessionTests.Start(_owner);
            var resources = _owner.Resources;
            Assert.That(resources.AudioProviderCount, Is.Zero);
            Assert.Throws<ArgumentException>(() => resources.GetAudioClipProvider("invalid/project"));
            Assert.That(resources.AudioProviderCount, Is.Zero);
            var audio = resources.GetAudioClipProvider("startup-c05");
            Assert.That(resources.AudioProviderCount, Is.EqualTo(1));
            Assert.That(resources.GetAudioClipProvider("startup-c05"), Is.SameAs(audio));
            Assert.That(resources.GetDiagnostics().LeaseCount, Is.Zero);
            yield return ResourceSessionTests.Stop(_owner);
            Assert.That(Assert.Throws<ResourceException>(() => resources.GetAudioClipProvider("startup-c05")).Kind,
                Is.EqualTo(ResourceError.SessionUnavailable));
            yield return ResourceSessionTests.Start(_owner);
            Assert.That(_owner.Resources.GetAudioClipProvider("startup-c05"), Is.Not.SameAs(audio));
            yield return ResourceSessionTests.Stop(_owner);
        }

        [UnityTest]
        public IEnumerator AudioNamespacesNeedNoCatalogAndOwnIndependentClipLeases()
        {
            yield return new EnterPlayMode();
            yield return AudioNamespacesCase();
            yield return new ExitPlayMode();
        }

        private IEnumerator AudioNamespacesCase()
        {
            Assert.That(Application.isPlaying, Is.True);
            _owner = new ResourceStartup();
            yield return ResourceSessionTests.Start(_owner);
            var resources = _owner.Resources;
            var audio = resources.GetAudioClipProvider("startup-c05");
            Assert.That(resources.GetAudioClipProvider("startup-c05"), Is.SameAs(audio));
            RegisterTone();
            Assert.That(Assert.Throws<ResourceException>(() => audio.Load("tone")).Kind, Is.EqualTo(ResourceError.InProgress));
            Assert.That(_provider.Provides, Is.Zero, "A cold synchronous miss does not start a producer.");
            using (var loading = resources.AcquireAssetAsync<AudioClip>("startup-c05/tone"))
            {
                yield return ResourceSessionTests.Wait(() => loading.IsDone, "official tone operation");
                Assert.That(loading.Status, Is.EqualTo(ResourceRequestStatus.Succeeded), loading.Error?.ToString());
                using var independent = loading.TakeResult();
                using (var clip = audio.Load("tone"))
                {
                    Assert.That(clip.Clip, Is.SameAs(_clip));
                    Assert.That(resources.GetDiagnostics().LeaseCount, Is.EqualTo(2));
                }
                Assert.That(independent.IsValid, Is.True);
                using var text = _owner.CoreProvider.ReadTextAsync("ownership", "message");
                yield return ResourceSessionTests.Wait(() => text.Status != CoreResourceStatus.Pending, "composed Core text");
                Assert.That(text.Status, Is.EqualTo(CoreResourceStatus.Succeeded), text.Error?.ToString());
                Assert.That(text.TakeResult(), Is.EqualTo(ResourceSessionTests.MessageText));
                Assert.That(resources.GetDiagnostics().LeaseCount, Is.EqualTo(1), "Core's temporary text lease was returned before delivery.");
            }
            yield return ResourceSessionTests.Wait(() => _provider.Releases == 1, "last independent tone owner");
            yield return ResourceSessionTests.Stop(_owner);
            RemoveTone();
        }

        private void RegisterTone()
        {
            _clip = AudioClip.Create("StartupOwnTone", 256, 1, 8000, false);
            _provider = new ToneProvider("Startup.Tone." + Guid.NewGuid().ToString("N"));
            _locator = new ResourceLocationMap(_provider.ProviderId);
            _locator.Add("startup-c05/tone", new ResourceLocationBase("startup-c05/tone", "startup-c05/tone", _provider.ProviderId, typeof(AudioClip))
            {
                Data = _clip
            });
            Addressables.ResourceManager.ResourceProviders.Add(_provider);
            Addressables.AddResourceLocator(_locator);
        }

        private void RemoveTone()
        {
            int provides = _provider?.Provides ?? 0;
            int releases = _provider?.Releases ?? 0;
            if (_locator != null)
                Addressables.RemoveResourceLocator(_locator);
            if (_provider != null)
                Addressables.ResourceManager.ResourceProviders.Remove(_provider);
            if (_clip)
                UnityEngine.Object.DestroyImmediate(_clip);
            _locator = null;
            _provider = null;
            _clip = null;
            Assert.That(provides, Is.EqualTo(releases), "Only count this provider's real completed/released operation.");
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            var errors = new List<Exception>();
            // Yield each leaf directly from this root iterator: UTF rejects nested ExitPlayMode instructions.
            foreach (var cleanup in new[] { CleanupRuntime(), _scene.TearDown() })
            {
                var stack = new Stack<IEnumerator>();
                stack.Push(cleanup);
                try
                {
                    while (stack.Count != 0)
                    {
                        var current = stack.Peek();
                        bool advanced;
                        try
                        {
                            advanced = current.MoveNext();
                        }
                        catch (Exception error) { errors.Add(error); break; }
                        if (!advanced)
                        {
                            stack.Pop();
                            try
                            {
                                (current as IDisposable)?.Dispose();
                            }
                            catch (Exception error) { errors.Add(error); }
                            continue;
                        }
                        if (current.Current is IEnumerator nested)
                            stack.Push(nested);
                        else
                            yield return current.Current;
                    }
                }
                finally
                {
                    while (stack.Count != 0)
                    {
                        try
                        {
                            (stack.Pop() as IDisposable)?.Dispose();
                        }
                        catch (Exception error) { errors.Add(error); }
                    }
                }
            }
            if (errors.Count == 1)
                ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors.Count > 1)
                throw new AggregateException(errors);
        }

        private IEnumerator CleanupRuntime()
        {
            try
            {
                _provider?.CompletePending();
                _held?.Dispose();
                _held = null;
                if (_owner != null && Application.isPlaying)
                    yield return ResourceSessionTests.Stop(_owner);
            }
            finally
            {
                try
                {
                    if (_foreign != null)
                        CoreResourceAccess.Unbind(_foreign);
                    _foreign = null;
                }
                finally { RemoveTone(); }
            }
        }

        private sealed class ToneProvider : ResourceProviderBase
        {
            private ProvideHandle? _pending;
            internal bool DeferCompletion;
            internal int Provides;
            internal int Releases;
            internal ToneProvider(string id) => m_ProviderId = id;

            public override void Provide(ProvideHandle handle)
            {
                Provides++;
                if (DeferCompletion)
                {
                    _pending = handle;
                    return;
                }
                handle.Complete((AudioClip)handle.Location.Data, true, null);
            }

            internal void CompletePending()
            {
                DeferCompletion = false;
                if (_pending is ProvideHandle handle)
                {
                    _pending = null;
                    handle.Complete((AudioClip)handle.Location.Data, true, null);
                }
            }

            public override void Release(IResourceLocation location, object asset) => Releases++;
        }
    }
}
