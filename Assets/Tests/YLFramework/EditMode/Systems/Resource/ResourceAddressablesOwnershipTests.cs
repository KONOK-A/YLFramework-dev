#if UNITY_EDITOR
using System;
using System.Collections;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.TestTools;
using YLFramework.Core;
using YLFramework.Resource;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables")]
    public sealed partial class ResourceAddressablesOwnershipTests
    {
        [UnitySetUp]
        public IEnumerator Prepare()
        {
            if (!Application.isPlaying) ResourceAddressablesTestContent.Build();
            if (!Application.isPlaying) yield return new EnterPlayMode();
        }

        [UnityTearDown]
        public IEnumerator Close()
        {
            if (Application.isPlaying) yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator SameScopeSharesAHoldButIndependentAcquisitionsDoNot()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            var start = startup.StartAsync();
            yield return Wait(start);
            start.TakeResult();
            start.Dispose();
            var system = startup.Resources;
            using var scope = system.CreateScope("ownership-test");
            using var first = scope.LoadAssetAsync<TextAsset>("ownership/message");
            using var second = scope.LoadAssetAsync<TextAsset>("ownership/message");
            yield return Wait(first);
            yield return Wait(second);
            Assert.That(first.TakeResult(), Is.SameAs(second.TakeResult()));
            Assert.That(Count(system), Is.EqualTo(1));

            using var independent = system.AcquireAssetAsync<TextAsset>("ownership/message");
            yield return Wait(independent);
            using var lease = independent.TakeResult();
            Assert.That(Count(system), Is.EqualTo(2));
            using var retained = lease.Retain("retained");
            Assert.That(Count(system), Is.EqualTo(3));
            using var close = scope.CloseAsync();
            yield return Wait(close);
            Assert.That(close.TakeResult(), Is.True);
            Assert.That(lease.Asset.text, Is.EqualTo("official addressables content"));
            lease.Dispose();
            retained.Dispose();
            var stop = startup.StopAsync();
            yield return Wait(stop);
            Assert.That(stop.TakeResult(), Is.True);
        }

        [UnityTest]
        public IEnumerator ProjectAddressesShareKeysButKeepCancellationAndLeaseOwnershipIndependent()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            using var start = startup.StartAsync();
            yield return Wait(start);
            start.TakeResult();

            var system = startup.Resources;
            var address = new ResourceAddress("ownership", "message");
            using var scope = system.CreateScope("address-test");
            Assert.That(system.TryAcquireLoaded<TextAsset>(address, out _), Is.False);
            Assert.That(scope.TryGetLoaded<TextAsset>(address, out _), Is.False);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            using var canceled = system.AcquireAssetAsync<TextAsset>(address, cancellation.Token);
            using var canceledBorrow = scope.LoadAssetAsync<TextAsset>(address, cancellation.Token);
            var acquireError = Assert.Throws<OperationCanceledException>(() => canceled.GetAwaiter().GetResult());
            var borrowError = Assert.Throws<OperationCanceledException>(() => canceledBorrow.GetAwaiter().GetResult());
            Assert.That(acquireError.CancellationToken, Is.EqualTo(cancellation.Token));
            Assert.That(borrowError.CancellationToken, Is.EqualTo(cancellation.Token));
            Assert.That(Count(system), Is.Zero);

            using var typed = scope.LoadAssetAsync<TextAsset>(address);
            using var keyed = scope.LoadAssetAsync<TextAsset>("ownership/message");
            yield return Wait(typed);
            yield return Wait(keyed);
            var asset = typed.TakeResult();
            Assert.That(keyed.TakeResult(), Is.SameAs(asset));
            Assert.That(scope.TryGetLoaded<TextAsset>(address, out var borrowed), Is.True);
            Assert.That(borrowed, Is.SameAs(asset));
            Assert.That(Count(system), Is.EqualTo(1));

            Assert.That(system.TryAcquireLoaded<TextAsset>(address, out var retained), Is.True);
            using (retained)
            using (var independent = system.AcquireAssetAsync<TextAsset>("ownership/message"))
            {
                yield return Wait(independent);
                using var lease = independent.TakeResult();
                Assert.That(Count(system), Is.EqualTo(3));
                using var close = scope.CloseAsync();
                yield return Wait(close);
                Assert.That(close.TakeResult(), Is.True);
                Assert.That(retained.Asset, Is.SameAs(asset));
                Assert.That(lease.Asset, Is.SameAs(asset));
            }
            Assert.That(Count(system), Is.Zero);
            using var stop = startup.StopAsync();
            yield return Wait(stop);
            Assert.That(stop.TakeResult(), Is.True);
        }

        [UnityTest]
        public IEnumerator OfficialReferencesShareTheRuntimeKeyWithoutUsingTheReferenceHandle()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            using var start = startup.StartAsync();
            yield return Wait(start);
            start.TakeResult();

            var system = startup.Resources;
            using var scope = system.CreateScope("reference-owner");
            string guid = UnityEditor.AssetDatabase.AssetPathToGUID(ResourceAddressablesTestContent.Root + "/Message.txt");
            Assert.That(guid, Is.Not.Empty);
            var reference = new AssetReferenceT<TextAsset>(guid);
            Assert.Throws<ArgumentException>(() => system.AcquireAssetByReferenceAsync<TextAsset>(null));
            Assert.Throws<ArgumentException>(() => scope.LoadAssetByReferenceAsync<TextAsset>(null));
            using var byReference = scope.LoadAssetByReferenceAsync(reference);
            using var byKey = scope.LoadAssetAsync<TextAsset>(guid);
            using var acquired = system.AcquireAssetByReferenceAsync(reference);
            yield return Wait(byReference);
            yield return Wait(byKey);
            yield return Wait(acquired);
            using (var lease = acquired.TakeResult())
            {
                Assert.That(byReference.TakeResult(), Is.SameAs(lease.Asset));
                Assert.That(byKey.TakeResult(), Is.SameAs(lease.Asset));
                Assert.That(Count(system), Is.EqualTo(2));
                Assert.That(reference.OperationHandle.IsValid(), Is.False);
                using var close = scope.CloseAsync();
                yield return Wait(close);
                Assert.That(close.TakeResult(), Is.True);
                Assert.That(lease.Asset.text, Is.EqualTo("official addressables content"));
                Assert.That(Count(system), Is.EqualTo(1));
            }
            Assert.That(Count(system), Is.Zero);
            using var stop = startup.StopAsync();
            yield return Wait(stop);
            Assert.That(stop.TakeResult(), Is.True);
        }

        [UnityTest]
        public IEnumerator ScopeCloseBetweenCompletionAndClaimRejectsBorrowedDelivery()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            var start = startup.StartAsync();
            yield return Wait(start);
            start.TakeResult();
            var scope = startup.Resources.CreateScope("close-before-claim");
            var request = scope.LoadAssetAsync<TextAsset>("ownership/message");
            request.Completed += _ => scope.Dispose();
            yield return request;

            Assert.Throws<ObjectDisposedException>(() => request.TakeResult());
            request.Dispose();
            var stop = startup.StopAsync();
            yield return Wait(stop);
            Assert.That(stop.TakeResult(), Is.True);
        }

        [UnityTest]
        public IEnumerator ScopeCloseWaitsForItsAbandonedProducerButNotForOtherOwners()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            using var starting = startup.StartAsync();
            yield return Wait(starting);
            var system = starting.TakeResult().Resources;
            using var producer = new DeferredBatchProvider();
            using var unrelated = new DeferredBatchProvider();
            using var scope = system.CreateScope("closing consumer");
            using var pending = scope.LoadAssetAsync<TextAsset>(producer.Key);
            using var other = system.AcquireAssetAsync<TextAsset>(unrelated.Key);
            var external = Addressables.LoadAssetAsync<TextAsset>(producer.Key);
            try
            {
                yield return Wait(() => producer.Provides == 1 && unrelated.Provides == 1);
                using var close = scope.CloseAsync();
                yield return Wait(() => system.GetDiagnostics().DrainingHandles.Any(row => row.Key == producer.Key));
                Assert.That(pending.IsDisposed, Is.True);
                Assert.That(close.Status, Is.EqualTo(ResourceRequestStatus.Pending));
                Assert.That(system.GetDiagnostics().Scopes.Single().IsClosing, Is.True);
                producer.Complete();
                yield return Wait(close);
                Assert.That(close.TakeResult(), Is.True);
                Assert.That(other.IsDone, Is.False);
                Assert.That(external.Result, Is.SameAs(producer.Asset));
                Assert.That(producer.Releases, Is.Zero, "Closing does not consume the other official owner's pin.");
                unrelated.Complete();
                yield return Wait(other);
                using (var lease = other.TakeResult()) Assert.That(lease.Asset, Is.SameAs(unrelated.Asset));
                using var stop = startup.StopAsync();
                yield return Wait(stop);
                Assert.That(stop.TakeResult(), Is.True);
            }
            finally { Addressables.Release(external); }
            yield return Wait(() => producer.Releases == 1);
            Assert.That(unrelated.Releases, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator CancelOneConsumerDoesNotCancelAnotherAndBusyDoesNotWaitForCaller()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            var start = startup.StartAsync();
            yield return Wait(start);
            start.TakeResult();
            var canceled = startup.Resources.AcquireAssetAsync<TextAsset>("ownership/message");
            var live = startup.Resources.AcquireAssetAsync<TextAsset>("ownership/message");
            canceled.Cancel();
            yield return Wait(live);
            using var lease = live.TakeResult();
            Assert.That(canceled.Status, Is.EqualTo(ResourceRequestStatus.Canceled));
            var stop = startup.StopAsync();
            yield return Wait(stop);
            Assert.That(stop.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(stop.Error.Kind, Is.EqualTo(ResourceError.Busy));
            Assert.That(lease.Asset.text, Is.EqualTo("official addressables content"));
            lease.Dispose();
            var retried = startup.StopAsync();
            yield return Wait(retried);
            Assert.That(retried.TakeResult(), Is.True);
        }

        [UnityTest]
        public IEnumerator NeverActivatedOwnerDestroyedClosesItsScope()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            var start = startup.StartAsync(); yield return Wait(start); start.TakeResult();
            var owner = new GameObject("never active owner");
            owner.SetActive(false);
            var scope = startup.Resources.CreateScope("destroy binding").BindToDestroy(owner);
            var load = scope.LoadAssetAsync<TextAsset>("ownership/message");
            yield return Wait(load); load.TakeResult();
            UnityEngine.Object.Destroy(owner);
            float deadline = Time.realtimeSinceStartup + 30;
            while (!scope.IsDisposed && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(scope.IsDisposed, Is.True);
            var close = scope.CloseAsync(); yield return Wait(close); Assert.That(close.TakeResult(), Is.True);
            Assert.That(Count(startup.Resources), Is.Zero);
            var stop = startup.StopAsync(); yield return Wait(stop); Assert.That(stop.TakeResult(), Is.True);
        }

        [UnityTest]
        public IEnumerator CachedAssetCannotBeBorrowedAfterBoundOwnerIsDestroyedBeforeTheNextTick()
        {
            const string Key = "ownership/message";
            using var startup = new ResourceStartup(bindCoreResourceProvider: false);
            using var start = startup.StartAsync();
            yield return Wait(start);
            var resources = start.TakeResult().Resources;
            var owner = new GameObject("scope borrow owner");
            using var scope = resources.CreateScope("cached borrow before automatic close").BindToDestroy(owner);
            try
            {
                using var load = scope.LoadAssetAsync<TextAsset>(Key);
                yield return Wait(load);
                var asset = load.TakeResult();
                owner.SetActive(false);
                Assert.That(scope.TryGetLoaded<TextAsset>(Key, out var cached), Is.True);
                Assert.That(cached, Is.SameAs(asset));

                UnityEngine.Object.DestroyImmediate(owner);
                Assert.That(scope.IsDisposed, Is.False, "The test must borrow before the automatic close tick.");
                var syncError = Assert.Throws<ResourceException>(() => scope.TryGetLoaded<TextAsset>(Key, out _));
                Assert.That(syncError.Kind, Is.EqualTo(ResourceError.SessionUnavailable));
                using var asynchronous = scope.LoadAssetAsync<TextAsset>(Key);
                var asyncError = Assert.Throws<ResourceException>(() => asynchronous.TakeResult());
                Assert.That(asyncError.Kind, Is.EqualTo(syncError.Kind));
            }
            finally
            {
                if (owner)
                {
                    UnityEngine.Object.DestroyImmediate(owner);
                }
            }

            using var close = scope.CloseAsync();
            yield return Wait(close);
            Assert.That(close.TakeResult(), Is.True);
            Assert.That(Count(resources), Is.Zero);
            using var stop = startup.StopAsync();
            yield return Wait(stop);
            Assert.That(stop.TakeResult(), Is.True);
        }

        [UnityTest]
        public IEnumerator DisableDoesNotCloseScopeAndCachedPreCancellationDoesNotTakeAHold()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            var start = startup.StartAsync(); yield return Wait(start); start.TakeResult();
            var owner = new GameObject("disabled owner");
            var scope = startup.Resources.CreateScope("disable binding").BindToDestroy(owner);
            var loaded = scope.LoadAssetAsync<TextAsset>("ownership/message"); yield return Wait(loaded); loaded.TakeResult();
            owner.SetActive(false);
            yield return null;
            Assert.That(scope.IsDisposed, Is.False);
            using var cancellation = new System.Threading.CancellationTokenSource();
            cancellation.Cancel();
            var canceled = scope.LoadAssetAsync<TextAsset>("ownership/message", cancellation.Token);
            Assert.That(canceled.Status, Is.EqualTo(ResourceRequestStatus.Canceled));
            var error = Assert.Throws<OperationCanceledException>(() => canceled.GetAwaiter().GetResult());
            Assert.That(error.CancellationToken, Is.EqualTo(cancellation.Token));
            Assert.That(Count(startup.Resources), Is.EqualTo(1));
            var close = scope.CloseAsync(); yield return Wait(close); close.TakeResult();
            UnityEngine.Object.Destroy(owner);
            var stop = startup.StopAsync(); yield return Wait(stop); Assert.That(stop.TakeResult(), Is.True);
        }

        [UnityTest]
        public IEnumerator SecondStartupCannotJoinOrStopTheExistingOwner()
        {
            var first = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            var starting = first.StartAsync(); yield return Wait(starting); starting.TakeResult();
            var second = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            var rejected = second.StartAsync(); yield return Wait(rejected);
            Assert.That(rejected.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(rejected.Error.Kind, Is.EqualTo(ResourceError.ConfigurationConflict));
            var nonOwnerStop = second.StopAsync(); yield return Wait(nonOwnerStop); nonOwnerStop.TakeResult();
            Assert.That(ResourceSystem.Current, Is.SameAs(first.Resources));
            Assert.That(first.Resources.IsAvailable, Is.True);
            var stop = first.StopAsync(); yield return Wait(stop); Assert.That(stop.TakeResult(), Is.True);
        }

        [UnityTest]
        public IEnumerator TwoScopesHoldIndependentReferencesForTheSameKey()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            var start = startup.StartAsync(); yield return Wait(start); start.TakeResult();
            var first = startup.Resources.CreateScope("first business");
            var second = startup.Resources.CreateScope("second business");
            var a = first.LoadAssetAsync<TextAsset>(key: "ownership/message");
            var b = second.LoadAssetAsync<TextAsset>("ownership/message");
            yield return Wait(a); yield return Wait(b);
            Assert.That(a.TakeResult(), Is.SameAs(b.TakeResult()));
            Assert.That(Count(startup.Resources), Is.EqualTo(2));
            var closeFirst = first.CloseAsync(); yield return Wait(closeFirst); closeFirst.TakeResult();
            Assert.That(Count(startup.Resources), Is.EqualTo(1));
            Assert.That(second.TryGetLoaded<TextAsset>("ownership/message", out var stillBorrowed), Is.True);
            Assert.That(stillBorrowed.text, Is.EqualTo("official addressables content"));
            var closeSecond = second.CloseAsync(); yield return Wait(closeSecond); closeSecond.TakeResult();
            var stop = startup.StopAsync(); yield return Wait(stop); Assert.That(stop.TakeResult(), Is.True);
        }

        [UnityTest]
        public IEnumerator StopDuringStartupDoesNotResurrectTheService()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            var starting = startup.StartAsync();
            var stopping = startup.StopAsync();
            yield return Wait(stopping);
            Assert.That(stopping.TakeResult(), Is.True);
            Assert.That(starting.IsDone, Is.True);
            Assert.That(starting.Status, Is.Not.EqualTo(ResourceRequestStatus.Succeeded));
            Assert.That(ResourceSystem.Current, Is.Null);
        }

        [UnityTest]
        public IEnumerator DisposingAStopObserverDoesNotLeaveStartupOwningAClosedService()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            var start = startup.StartAsync();
            yield return Wait(start);
            start.TakeResult();
            var scope = startup.Resources.CreateScope("stop observer");
            var loaded = scope.LoadAssetAsync<TextAsset>("ownership/message");
            yield return Wait(loaded);
            loaded.TakeResult();
            var system = startup.Resources;
            var stop = startup.StopAsync();
            stop.Dispose();
            float deadline = Time.realtimeSinceStartup + 30;
            while (system.State != ResourceSystemState.Closed && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(system.State, Is.EqualTo(ResourceSystemState.Closed));
            Assert.That(startup.Resources, Is.Null);
            Assert.That(startup.OwnsResourceSystem, Is.False);
        }

        [UnityTest]
        public IEnumerator MissingAndAmbiguousKeysNeverSelectAnArbitraryAsset()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            var start = startup.StartAsync();
            yield return Wait(start);
            start.TakeResult();
            var missing = startup.Resources.AcquireAssetAsync<TextAsset>("ownership/missing");
            var ambiguous = startup.Resources.AcquireAssetAsync<TextAsset>("ownership/ambiguous");
            using var exact = startup.Resources.AcquireAssetAsync<TextAsset>("ownership/aliased");
            yield return Wait(missing);
            yield return Wait(ambiguous);
            yield return Wait(exact);
            Assert.That(missing.Error.Kind, Is.EqualTo(ResourceError.AddressNotFound));
            Assert.That(ambiguous.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            using (var lease = exact.TakeResult())
            {
                Assert.That(lease.Asset.text, Is.EqualTo("same entry uses both key roles"));
            }
            Assert.That(Count(startup.Resources), Is.Zero);
            var stop = startup.StopAsync();
            yield return Wait(stop);
            Assert.That(stop.TakeResult(), Is.True);
        }

        [UnityTest]
        public IEnumerator RequiredBatchHoldsOneGroupAndScopeCloseDoesNotConsumeAnExternalPin()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            using var starting = startup.StartAsync();
            yield return Wait(starting);
            var system = starting.TakeResult().Resources;
            var external = Addressables.LoadAssetAsync<TextAsset>("ownership/message");
            try
            {
                yield return external;
                Assert.That(external.Result.text, Is.EqualTo("official addressables content"));
                using var scope = system.CreateScope("required-texts");
                var keys = new[] { "ownership/batch-texts", "ownership/message", "ownership/message" };
                using var request = system.AcquireBatchAsync<TextAsset>(keys);
                keys[0] = "ownership/batch-missing";
                yield return Wait(request);
                using var batch = request.TakeResult();
                CollectionAssert.AreEquivalent(new[] { "official addressables content", "second required entry" }, batch.Assets.Select(value => value.text));
                Assert.That(batch.Assets.Single(value => value.text.StartsWith("official", StringComparison.Ordinal)), Is.SameAs(external.Result));
                Assert.That(system.GetDiagnostics().LeaseCount, Is.EqualTo(1));
                Assert.That(scope.Own(batch), Is.SameAs(batch));
                Assert.Throws<InvalidOperationException>(() => scope.Own(batch));
                using var close = scope.CloseAsync();
                yield return Wait(close);
                Assert.That(close.TakeResult(), Is.True);
                Assert.That(batch.IsValid, Is.False);
                Assert.Throws<ObjectDisposedException>(() => _ = batch.Assets);
                Assert.That(external.IsValid() && external.Result, Is.True);
                using var stop = startup.StopAsync();
                yield return Wait(stop);
                Assert.That(stop.TakeResult(), Is.True);
                Assert.That(external.Result.text, Is.EqualTo("official addressables content"));
            }
            finally { Addressables.Release(external); }
        }

        [UnityTest]
        public IEnumerator MissingRequiredBatchKeyCannotSucceedWithTheValidSubset()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            using var starting = startup.StartAsync();
            yield return Wait(starting);
            var system = starting.TakeResult().Resources;
            using var request = system.AcquireBatchAsync<TextAsset>(new[] { "ownership/batch-texts", "ownership/batch-missing" });
            yield return Wait(request);
            Assert.That(request.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(request.Error.Kind, Is.EqualTo(ResourceError.AddressNotFound));
            Assert.That(system.GetDiagnostics().LeaseCount, Is.Zero);
            using var stop = startup.StopAsync();
            yield return Wait(stop);
            Assert.That(stop.TakeResult(), Is.True);
        }

        [UnityTest]
        public IEnumerator CancelingOneRequiredBatchDrainsItsGroupWithoutRevokingTheOtherBatch()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            using var starting = startup.StartAsync();
            yield return Wait(starting);
            var system = starting.TakeResult().Resources;
            using var provider = new DeferredBatchProvider();
            var keys = new[] { "ownership/batch-texts", provider.Key };
            using var canceled = system.AcquireBatchAsync<TextAsset>(keys);
            using var live = system.AcquireBatchAsync<TextAsset>(keys);
            yield return Wait(() => provider.Provides == 1);
            yield return null;
            canceled.Cancel();
            yield return Wait(canceled);
            yield return null;
            Assert.That(canceled.Status, Is.EqualTo(ResourceRequestStatus.Canceled));
            Assert.That(system.GetDiagnostics().DrainingHandleCount, Is.EqualTo(1));
            var drain = system.GetDiagnostics().DrainingHandles.Single();
            Assert.That(drain.Operation, Is.EqualTo(nameof(ResourceSystem.AcquireBatchAsync)));
            Assert.That(drain.Key, Does.Contain(provider.Key));
            Assert.That(live.IsDone, Is.False);
            provider.Complete();
            yield return Wait(live);
            using var batch = live.TakeResult();
            Assert.That(batch.Assets, Does.Contain(provider.Asset));
            Assert.That(provider.Releases, Is.Zero);
            using var busy = startup.StopAsync();
            yield return Wait(busy);
            Assert.That(busy.Error.Kind, Is.EqualTo(ResourceError.Busy));
            batch.Dispose();
            using var stop = startup.StopAsync();
            yield return Wait(stop);
            Assert.That(stop.TakeResult(), Is.True);
            Assert.That(provider.Provides, Is.EqualTo(1));
            Assert.That(provider.Releases, Is.EqualTo(1));
            Assert.That(system.GetDiagnostics().DrainingHandleCount, Is.Zero);
        }

        [UnityTest]
        public IEnumerator RequiredBatchProviderFailureKeepsItsCauseAndNeverPublishesSuccessfulItems()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            using var starting = startup.StartAsync();
            yield return Wait(starting);
            var system = starting.TakeResult().Resources;
            using var good = new DeferredBatchProvider();
            using var bad = new DeferredBatchProvider();
            using var loading = system.AcquireBatchAsync<TextAsset>(new[] { good.Key, bad.Key });
            yield return Wait(() => good.Provides == 1 && bad.Provides == 1);
            good.Complete();
            Assert.That(loading.IsDone, Is.False, "No partial delivery before every required operation finishes.");
            LogAssert.Expect(LogType.Error, new Regex(@"^System\.InvalidOperationException: required-batch-fault$"));
            LogAssert.Expect(LogType.Error, new Regex(@"^OperationException : GroupOperation failed because one of its dependencies failed\r?\nSystem\.InvalidOperationException: required-batch-fault"));
            LogAssert.Expect(LogType.Error, new Regex(@"^ResourceManagerException : Partial success in ProvideResources[\s\S]*required-batch-fault"));
            LogAssert.Expect(LogType.Error, new Regex(@"^OperationException : ChainOperation failed because dependent operation failed[\s\S]*required-batch-fault"));
            bad.Complete(new InvalidOperationException("required-batch-fault"));
            yield return Wait(loading);
            Assert.That(loading.Status, Is.EqualTo(ResourceRequestStatus.Failed));
            Assert.That(loading.Error.Kind, Is.EqualTo(ResourceError.LoadFailed));
            Assert.That(loading.Error.ToString(), Does.Contain("required-batch-fault"));
            Assert.Throws<ResourceException>(() => loading.TakeResult());
            Assert.That(system.GetDiagnostics().LeaseCount, Is.Zero);
            using var stop = startup.StopAsync();
            yield return Wait(stop);
            Assert.That(stop.TakeResult(), Is.True);
            var closed = system.GetDiagnostics();
            Assert.That(closed.LeaseCount + closed.ScopeCount + closed.RequestCount + closed.PendingWorkCount + closed.DrainingHandleCount, Is.Zero);
            // Addressables 2.x defers its own failed-operation completion reference to its next update.
            yield return Wait(() => good.Releases != 0);
            yield return null;
            Assert.That(good.Releases, Is.EqualTo(1), "The official group releases the successful member exactly once.");
        }

        [UnityTest]
        public IEnumerator RequiredBatchRejectsDistinctLocationsThatCanShareAnOfficialCacheIdentity()
        {
            using var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            using var starting = startup.StartAsync();
            yield return Wait(starting);
            var system = starting.TakeResult().Resources;
            using var first = new DeferredBatchProvider();
            using var second = new DeferredBatchProvider();
            var echo = new BatchDependencyEchoProvider();
            var locator = new ResourceLocationMap(echo.ProviderId);
            var firstKey = echo.ProviderId + "/first";
            var secondKey = echo.ProviderId + "/second";
            var firstLocation = new ResourceLocationBase(echo.ProviderId, echo.ProviderId, echo.ProviderId, typeof(TextAsset),
                new CollidingDependencyLocation(first.Key));
            var secondLocation = new ResourceLocationBase(echo.ProviderId, echo.ProviderId, echo.ProviderId, typeof(TextAsset),
                new CollidingDependencyLocation(second.Key));
            Assert.That(firstLocation.DependencyHashCode, Is.EqualTo(secondLocation.DependencyHashCode));
            locator.Add(firstKey, firstLocation);
            locator.Add(secondKey, secondLocation);
            Addressables.ResourceManager.ResourceProviders.Add(echo);
            Addressables.AddResourceLocator(locator);
            try
            {
                using var request = system.AcquireBatchAsync<TextAsset>(new[] { firstKey, secondKey });
                yield return Wait(() => request.IsDone || first.Provides != 0 || second.Provides != 0);
                Assert.That(first.Provides + second.Provides, Is.Zero, "The ambiguous official batch must not submit any provider work.");
                Assert.That(request.Status, Is.EqualTo(ResourceRequestStatus.Failed));
                Assert.That(request.Error.Kind, Is.EqualTo(ResourceError.InvalidAddress));
                Assert.That(request.Error.Message, Does.Contain(secondKey));
                Assert.That(system.GetDiagnostics().LeaseCount, Is.Zero);
            }
            finally
            {
                Addressables.RemoveResourceLocator(locator);
                Addressables.ResourceManager.ResourceProviders.Remove(echo);
            }
            using var stop = startup.StopAsync();
            yield return Wait(stop);
            Assert.That(stop.TakeResult(), Is.True);
        }

        private sealed class CollidingDependencyLocation : ResourceLocationBase, IResourceLocation
        {
            internal CollidingDependencyLocation(string key) : base(key, key, key, typeof(TextAsset)) { }
            int IResourceLocation.Hash(Type type) => 42;
        }

        private sealed class BatchDependencyEchoProvider : ResourceProviderBase
        {
            internal BatchDependencyEchoProvider() => m_ProviderId = "batch-echo/" + Guid.NewGuid().ToString("N");

            public override void Provide(ProvideHandle handle) => handle.Complete(handle.GetDependency<TextAsset>(0), true, null);
        }

        private sealed class DeferredBatchProvider : ResourceProviderBase, IDisposable
        {
            private readonly ResourceLocationMap _locations;
            private ProvideHandle _handle;
            private bool _pending;
            internal string Key { get; } = "required-batch/" + Guid.NewGuid().ToString("N");
            internal TextAsset Asset { get; } = new TextAsset("deferred required entry");
            internal int Provides { get; private set; }
            internal int Releases { get; private set; }
            internal Exception ReleaseFault { get; set; }

            internal DeferredBatchProvider()
            {
                m_ProviderId = Key;
                _locations = new ResourceLocationMap(Key);
                _locations.Add(Key, new ResourceLocationBase(Key, Key, ProviderId, typeof(TextAsset)));
                Addressables.ResourceManager.ResourceProviders.Add(this);
                Addressables.AddResourceLocator(_locations);
            }

            public override void Provide(ProvideHandle handle)
            {
                Assert.That(_pending, Is.False, "The provider must not be called twice for the shared in-flight location.");
                Provides++;
                _handle = handle;
                _pending = true;
            }

            internal void Complete(Exception error = null)
            {
                Assert.That(_pending, Is.True);
                _pending = false;
                _handle.Complete(error == null ? Asset : null, error == null, error);
            }

            public override void Release(IResourceLocation location, object asset)
            {
                Assert.That(asset, Is.SameAs(Asset));
                Releases++;
                if (ReleaseFault != null)
                {
                    throw ReleaseFault;
                }
            }

            public void Dispose()
            {
                if (_pending) Complete();
                Addressables.RemoveResourceLocator(_locations);
                Addressables.ResourceManager.ResourceProviders.Remove(this);
                UnityEngine.Object.Destroy(Asset);
            }
        }

        [UnityTest]
        public IEnumerator InvalidAudioProjectCannotPoisonAnAlreadyDeliveredStartup()
        {
            using var startup = new ResourceStartup(bindCoreResourceProvider: false);
            using var first = startup.StartAsync();
            yield return Wait(first);
            var resources = first.TakeResult().Resources;
            Assert.That(resources.AudioProviderCount, Is.Zero);
            Assert.Throws<ArgumentException>(() => resources.GetAudioClipProvider("invalid/project"));
            Assert.That(resources.AudioProviderCount, Is.Zero);
            Assert.That(resources.IsAvailable && startup.OwnsResourceSystem, Is.True);
            using var retried = startup.StartAsync();
            yield return Wait(retried);
            Assert.That(retried.TakeResult().Resources, Is.SameAs(resources));
            var provider = resources.GetAudioClipProvider("ownership");
            Assert.That(resources.GetAudioClipProvider("ownership"), Is.SameAs(provider));
            using var stop = startup.StopAsync();
            yield return Wait(stop);
            Assert.That(stop.TakeResult(), Is.True);
            Assert.That(startup.OwnsResourceSystem, Is.False);
        }

        [UnityTest]
        public IEnumerator ThrowingObserverReleasesOnlyItsOwnLeaseAndDoesNotLoseAnotherConsumer()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            using var start = startup.StartAsync();
            yield return Wait(start);
            var resources = start.TakeResult().Resources;
            using var first = resources.AcquireAssetAsync<TextAsset>("ownership/message");
            using var independent = resources.AcquireAssetAsync<TextAsset>("ownership/message");
            var observed = false;
            LogAssert.Expect(LogType.Exception, "InvalidOperationException: resource-owner-observer");
            first.Completed += request =>
            {
                using var own = request.TakeResult();
                Assert.That(own.Asset.text, Is.EqualTo("official addressables content"));
                observed = true;
                throw new InvalidOperationException("resource-owner-observer");
            };
            yield return Wait(independent);
            using var retained = independent.TakeResult();
            Assert.That(observed, Is.True);
            Assert.That(retained.IsValid, Is.True);
            Assert.That(retained.Asset.text, Is.EqualTo("official addressables content"));
            Assert.That(Count(resources), Is.EqualTo(1));
            retained.Dispose();
            using var stop = startup.StopAsync();
            yield return Wait(stop);
            Assert.That(stop.TakeResult(), Is.True);
            Assert.That(resources.GetDiagnostics().Errors, Is.Empty);
        }

        [UnityTest]
        public IEnumerator FailedCoreAssemblyDoesNotPublishOrRemoveAnExternalBinding()
        {
            var foreign = new ForeignCoreBinding();
            CoreResourceAccess.Bind(foreign);
            try
            {
                using var startup = new ResourceStartup();
                using var failed = startup.StartAsync();
                yield return Wait(failed);
                Assert.That(failed.Status, Is.EqualTo(ResourceRequestStatus.Failed));
                Assert.That(failed.Error.Kind, Is.EqualTo(ResourceError.ConfigurationConflict));
                Assert.That(startup.Resources, Is.Null);
                Assert.That(startup.OwnsResourceSystem, Is.True);
                var afterFailure = CoreResourceAccess.Provider;
                using var retried = startup.StartAsync();
                yield return Wait(retried);
                Assert.That(retried.Status, Is.EqualTo(ResourceRequestStatus.Failed));
                Assert.That(retried.Error.Kind, Is.EqualTo(ResourceError.ConfigurationConflict));
                Assert.That(startup.Resources, Is.Null);
                var afterRetry = CoreResourceAccess.Provider;
                using var stop = startup.StopAsync();
                yield return Wait(stop);
                Assert.That(stop.TakeResult(), Is.True);
                Assert.That(afterFailure, Is.SameAs(foreign), "Failed consumer composition must not publish a replacement Core binding.");
                Assert.That(afterRetry, Is.SameAs(foreign));
                Assert.That(CoreResourceAccess.Provider, Is.SameAs(foreign), "Cleanup belongs only to this startup, not the previous external binding.");
            }
            finally { CoreResourceAccess.Unbind(foreign); }
        }

        private sealed class ForeignCoreBinding : ICoreResourceProvider
        {
            public CoreResourceRequest<string> ReadTextAsync(string projectId, string address) => throw new NotSupportedException();
            public CorePrefabLease AcquirePrefab(string projectId, string address) => throw new NotSupportedException();
            public CoreResourceRequest<CorePrefabLease> AcquirePrefabAsync(string projectId, string address) => throw new NotSupportedException();
            public CoreResourceRequest<CoreSceneResult> LoadSceneAsync(string projectId, string address, UnityEngine.SceneManagement.LoadSceneMode mode) => throw new NotSupportedException();
        }

        private static IEnumerator Wait<T>(ResourceRequest<T> request) => Wait(() => request.IsDone);

        private static IEnumerator Wait(Func<bool> complete)
        {
            float deadline = Time.realtimeSinceStartup + 30;
            while (!complete() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(complete(), Is.True, "The operation did not settle within 30 seconds.");
        }

        private static int Count(ResourceSystem system) => system.GetDiagnostics().LeaseCount;
    }

    [Category("YL.Resource.Addressables")]
    public sealed class ResourceAddressablesFastBatchTests
    {
        [UnityTearDown]
        public IEnumerator Close()
        {
            if (Application.isPlaying)
            {
                yield return new ExitPlayMode();
            }
        }

        [UnityTest]
        public IEnumerator RequiredBatchMergesSeparateFastModeLocationsForTheSameEntry()
        {
            if (!Application.isPlaying)
            {
                ResourceAddressablesTestContent.BuildFastMode();
                yield return new EnterPlayMode();
            }

            using var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            using var start = startup.StartAsync();
            yield return start;
            var system = start.TakeResult().Resources;
            var locator = Addressables.ResourceLocators.Single(value => value.GetType().Name == "AddressableAssetSettingsLocator");
            const string Address = "ownership/message";
            const string Label = "ownership/batch-texts";
            Assert.That(locator.Locate(Address, typeof(TextAsset), out var byAddress), Is.True);
            Assert.That(locator.Locate(Label, typeof(TextAsset), out var byLabel), Is.True);
            var original = byAddress.Single();
            var alias = byLabel.Single(value => value.PrimaryKey == Address);
            Assert.That(original.ProviderId, Is.EqualTo(typeof(AssetDatabaseProvider).FullName));
            Assert.That(alias, Is.Not.SameAs(original), "Fast Mode allocates separately for the address and label lookups.");
            Assert.That(alias.InternalId, Is.EqualTo(original.InternalId));

            using var request = system.AcquireBatchAsync<TextAsset>(new[] { Address, Label });
            yield return request;
            Assert.That(request.Status, Is.EqualTo(ResourceRequestStatus.Succeeded), request.Error?.ToString());
            using (var batch = request.TakeResult())
            {
                CollectionAssert.AreEquivalent(new[] { "official addressables content", "second required entry" },
                    batch.Assets.Select(value => value.text));
                Assert.That(system.GetDiagnostics().LeaseCount, Is.EqualTo(1));
            }
            using var stop = startup.StopAsync();
            yield return stop;
            Assert.That(stop.TakeResult(), Is.True);
        }
    }
}
#endif
