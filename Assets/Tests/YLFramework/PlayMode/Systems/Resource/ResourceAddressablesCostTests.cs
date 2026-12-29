using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.TestTools;
using YLFramework.Resource;
using Debug = UnityEngine.Debug;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables.Runtime")]
    public sealed class ResourceAddressablesCostTests
    {
        [Serializable]
        private sealed class WarmAssetEvidence
        {
            public string unity;
            public int iterations;
            public long stopwatchFrequency;
            public long bareAddressablesTicks;
            public long bareAddressablesAllocated;
            public long scopeTicks;
            public long scopeAllocated;
            public long retainedTicks;
            public long retainedAllocated;
        }

        [UnityTest]
        public IEnumerator WarmOwnershipCostsAreMeasuredWithoutClaimingIOOrNativeMemoryWins()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            using var start = startup.StartAsync();
            yield return start;
            start.TakeResult();
            var resources = startup.Resources;
            var scope = resources.CreateScope("warm-cost-evidence");
            using var loaded = scope.LoadAssetAsync<TextAsset>("ownership/message");
            yield return loaded;
            var text = loaded.TakeResult();
            var evidence = new WarmAssetEvidence { unity = Application.unityVersion, iterations = 200, stopwatchFrequency = Stopwatch.Frequency };
            const int warmup = 10;
            for (int i = 0; i < warmup; i++)
            {
                var bare = Addressables.LoadAssetAsync<TextAsset>("ownership/message");
                Assert.That(bare.IsDone, Is.True);
                Addressables.Release(bare);
                using var local = scope.LoadAssetAsync<TextAsset>("ownership/message");
                local.TakeResult();
                Assert.That(resources.TryAcquireLoaded<TextAsset>("ownership/message", out var extra), Is.True);
                extra.Dispose();
            }
            long allocation = GC.GetAllocatedBytesForCurrentThread();
            long ticks = Stopwatch.GetTimestamp();
            for (int i = 0; i < evidence.iterations; i++)
            {
                var handle = Addressables.LoadAssetAsync<TextAsset>("ownership/message");
                if (!handle.IsDone || handle.Result != text)
                    throw new InvalidOperationException("The measured bare path was not the same ready asset.");
                Addressables.Release(handle);
            }
            evidence.bareAddressablesTicks = Stopwatch.GetTimestamp() - ticks;
            evidence.bareAddressablesAllocated = GC.GetAllocatedBytesForCurrentThread() - allocation;
            allocation = GC.GetAllocatedBytesForCurrentThread();
            ticks = Stopwatch.GetTimestamp();
            for (int i = 0; i < evidence.iterations; i++)
            {
                using var request = scope.LoadAssetAsync<TextAsset>("ownership/message");
                if (request.TakeResult() != text)
                    throw new InvalidOperationException("Scope returned a different object.");
            }
            evidence.scopeTicks = Stopwatch.GetTimestamp() - ticks;
            evidence.scopeAllocated = GC.GetAllocatedBytesForCurrentThread() - allocation;
            allocation = GC.GetAllocatedBytesForCurrentThread();
            ticks = Stopwatch.GetTimestamp();
            for (int i = 0; i < evidence.iterations; i++)
            {
                if (!resources.TryAcquireLoaded<TextAsset>("ownership/message", out var lease))
                    throw new InvalidOperationException("The ready index lost its owner.");
                lease.Dispose();
            }
            evidence.retainedTicks = Stopwatch.GetTimestamp() - ticks;
            evidence.retainedAllocated = GC.GetAllocatedBytesForCurrentThread() - allocation;
            Assert.That(resources.GetDiagnostics().LeaseCount, Is.EqualTo(1));
            Debug.Log("YL.Resource.Cost.WarmAsset " + JsonUtility.ToJson(evidence));
            using var closed = scope.CloseAsync();
            yield return closed;
            closed.TakeResult();
            Assert.That(resources.TryAcquireLoaded<TextAsset>("ownership/message", out _), Is.False);
            using var stopped = startup.StopAsync();
            yield return stopped;
            stopped.TakeResult();
        }

        [UnityTest]
        public IEnumerator ConcurrentScopeClosesShareTheReleaseBudgetWithoutWaitingPerAsset()
        {
            using var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            using var start = startup.StartAsync();
            yield return start;
            var resources = start.TakeResult().Resources;
            using var loading = resources.AcquireAssetAsync<TextAsset>("ownership/message");
            yield return loading;
            using var anchor = loading.TakeResult();
            using var first = resources.CreateScope("budget-first");
            using var second = resources.CreateScope("budget-second");
            for (int index = 0; index < 40; index++)
            {
                first.Own(anchor.Retain());
                second.Own(anchor.Retain());
            }
            using var loadingBatch = resources.AcquireBatchAsync<TextAsset>(new[] { "ownership/batch-texts" });
            yield return loadingBatch;
            first.Own(loadingBatch.TakeResult());
            var before = resources.ActiveLeaseCount;
            using var firstClose = first.CloseAsync();
            using var secondClose = second.CloseAsync();
            var releases = new List<int>();
            for (int frame = 0; frame < 120 && (!firstClose.IsDone || !secondClose.IsDone); frame++)
            {
                yield return null;
                var remaining = resources.ActiveLeaseCount;
                releases.Add(before - remaining);
                before = remaining;
            }
            Assert.That(firstClose.IsDone && secondClose.IsDone, Is.True);
            Assert.That(firstClose.TakeResult() && secondClose.TakeResult(), Is.True);
            var anchorSurvived = anchor.IsValid && resources.ActiveLeaseCount == 1;
            anchor.Dispose();
            using var stop = startup.StopAsync();
            yield return stop;
            Assert.That(stop.TakeResult(), Is.True);

            Assert.That(anchorSurvived, Is.True);
            Assert.That(releases.Sum(), Is.EqualTo(81));
            Assert.That(releases.Max(), Is.GreaterThan(2), "Closing must not yield once per synchronous lease.");
            Assert.That(releases.Max(), Is.LessThanOrEqualTo(32), "Both scopes share one limit, including the batch lease.");
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator ImmediateReturnsRespectCloseBudget()
        {
            using var startup = new ResourceStartup(bindCoreResourceProvider: false);
            using var start = startup.StartAsync();
            yield return start;
            var resources = start.TakeResult().Resources;
            using var loading = resources.AcquireAssetAsync<GameObject>("ownership/prefab");
            yield return loading;
            using var prefab = loading.TakeResult();
            using var cache = resources.GetOrCreateInstanceCache(prefab);
            cache.MaxCapacity = 100;
            var observations = new List<(int Count, List<int> Slices)>();
            resources.SynchronousCloseTimestamp = () => 0L;
            try
            {
                foreach (var count in new[] { 0, 1, 8, 32, 100 })
                {
                    using var scope = resources.CreateScope("immediate-returns-" + count);
                    for (var index = 0; index < count; index++)
                    {
                        scope.Own(cache.Rent());
                    }
                    Assert.That(cache.CachedCount, Is.Zero);
                    var slices = new List<int>();
                    var returned = 0;
                    using var close = scope.CloseAsync();
                    var observedCompletion = false;
                    using var sampling = resources.AddTick(() =>
                    {
                        if (observedCompletion)
                        {
                            return;
                        }
                        var current = cache.CachedCount;
                        slices.Add(current - returned);
                        returned = current;
                        observedCompletion = close.IsDone;
                    });
                    for (var frame = 0; frame < 150 && !observedCompletion; frame++)
                    {
                        yield return null;
                    }
                    Assert.That(observedCompletion, Is.True);
                    Assert.That(close.TakeResult(), Is.True);
                    Assert.That(returned, Is.EqualTo(count));
                    observations.Add((count, slices));
                    TestContext.WriteLine($"Rent count={count}, ticks={slices.Count}, returns=[{string.Join(",", slices)}]");
                }
            }
            finally
            {
                resources.SynchronousCloseTimestamp = null;
            }

            cache.Dispose();
            prefab.Dispose();
            using var stop = startup.StopAsync();
            yield return stop;
            Assert.That(stop.TakeResult(), Is.True);
            foreach (var (count, slices) in observations)
            {
                Assert.That(slices, Is.All.InRange(0, 32), $"Rent count={count}");
                Assert.That(slices.Count, Is.LessThanOrEqualTo((count + 31) / 32 + 1), $"Rent count={count}");
            }
        }

        [UnityTest]
        public IEnumerator ConcurrentAssetAndBatchScopeClosesYieldAtTheSharedElapsedBudget()
        {
            using var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            using var start = startup.StartAsync();
            yield return start;
            var resources = start.TakeResult().Resources;
            using var loadingAsset = resources.AcquireAssetAsync<TextAsset>("ownership/message");
            yield return loadingAsset;
            using var anchor = loadingAsset.TakeResult();
            using var loadingBatch = resources.AcquireBatchAsync<TextAsset>(new[] { "ownership/batch-texts" });
            yield return loadingBatch;
            using var batch = loadingBatch.TakeResult();
            using var batchScope = resources.CreateScope("elapsed-budget-batch");
            using var assetScope = resources.CreateScope("elapsed-budget-assets");
            batchScope.Own(batch);
            for (var index = 0; index < 5; index++)
            {
                assetScope.Own(anchor.Retain());
            }

            var slices = new List<int>();
            var remaining = resources.ActiveLeaseCount;
            var firstSliceClosedBatch = false;
            var observedCompletion = false;
            // Charge just over half a millisecond per real release, without waiting on the wall clock.
            var ticksPerRelease = Stopwatch.Frequency / 2000 + 1;
            var timestamp = 0L;
            resources.SynchronousCloseTimestamp = () => timestamp += ticksPerRelease;
            bool bothClosed;
            try
            {
                using var batchClose = batchScope.CloseAsync();
                using var assetClose = assetScope.CloseAsync();
                using var sampling = resources.AddTick(() =>
                {
                    if (observedCompletion)
                    {
                        return;
                    }
                    if (slices.Count == 0)
                    {
                        firstSliceClosedBatch = batch.IsDisposed;
                    }
                    var current = resources.ActiveLeaseCount;
                    slices.Add(remaining - current);
                    remaining = current;
                    observedCompletion = batchClose.IsDone && assetClose.IsDone;
                });

                for (var frame = 0; frame < 12 && !observedCompletion; frame++)
                {
                    yield return null;
                }
                bothClosed = batchClose.Status == ResourceRequestStatus.Succeeded &&
                    assetClose.Status == ResourceRequestStatus.Succeeded && batchClose.TakeResult() && assetClose.TakeResult();
            }
            finally
            {
                resources.SynchronousCloseTimestamp = null;
            }

            var anchorSurvived = anchor.IsValid && resources.ActiveLeaseCount == 1;
            anchor.Dispose();
            using var stop = startup.StopAsync();
            yield return stop;
            Assert.That(stop.TakeResult(), Is.True);

            Assert.That(bothClosed && observedCompletion, Is.True);
            Assert.That(anchorSurvived, Is.True);
            Assert.That(firstSliceClosedBatch, Is.True);
            Assert.That(slices, Is.EqualTo(new[] { 2, 2, 2 }),
                "The batch and asset releases must spend the same ~1 ms budget across scopes, then resume next tick.");
        }
#endif

        [UnityTest]
        public IEnumerator DiagnosticsAreDetachedBoundedAndDoNotAddAssetReferences()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(diagnosticHistoryCapacity: 2), bindCoreResourceProvider: false);
            using var start = startup.StartAsync();
            yield return start;
            start.TakeResult();
            var resources = startup.Resources;
            Assert.That(resources.GetDiagnosticsHistory(), Is.Empty);
            var scope = resources.CreateScope("diagnostic-owner");
            using var loaded = scope.LoadAssetAsync<TextAsset>("ownership/message");
            yield return loaded;
            loaded.TakeResult();
            var earlier = resources.GetDiagnostics();
            Assert.That(earlier.Leases.Single().HasScope, Is.True);
            Assert.That(earlier.Leases.Single().IsRequestHeld, Is.False);
            var middle = resources.GetDiagnostics();
            var latest = resources.GetDiagnostics();
            Assert.That(latest.LeaseCount, Is.EqualTo(1));
            Assert.That(latest.Leases[0].Owner, Is.EqualTo("diagnostic-owner"));
            var history = resources.GetDiagnosticsHistory();
            Assert.That(history, Is.EqualTo(new[] { middle, latest }));
            using var close = scope.CloseAsync();
            yield return close;
            close.TakeResult();
            Assert.That(resources.GetDiagnostics().LeaseCount, Is.Zero);
            Assert.That(earlier.LeaseCount, Is.EqualTo(1));
            resources.ClearDiagnosticsHistory();
            Assert.That(resources.GetDiagnosticsHistory(), Is.Empty);
            Assert.That(history, Is.EqualTo(new[] { middle, latest }));
            Assert.That(history.All(record => record.Leases.Single().HasScope), Is.True);
            using var stop = startup.StopAsync();
            yield return stop;
            stop.TakeResult();
        }

        [UnityTest]
        public IEnumerator DiscardedInstanceDrainsWithoutBlockingStopAndPastOwnershipDoesNotChange()
        {
            using var startup = new ResourceStartup(bindCoreResourceProvider: false);
            using var start = startup.StartAsync();
            yield return start;
            var system = start.TakeResult().Resources;
            using var request = system.AcquireAssetAsync<GameObject>("ownership/prefab");
            yield return request;
            using var prefab = request.TakeResult();
            int prefabId = system.GetDiagnostics().Leases.Single().Id;
            using var cache = system.GetOrCreateInstanceCache(prefab);
            using var instance = cache.Rent();
            using var scope = system.CreateScope("same-owner");
            using var transferred = prefab.Retain(scope.OwnerLabel);
            var before = system.GetDiagnostics();
            var owned = before.Leases.Single(lease => lease.Owner == scope.OwnerLabel);
            Assert.That(owned.HasScope, Is.False);
            Assert.That(scope.Own(transferred), Is.SameAs(transferred));
            var adopted = system.GetDiagnostics();
            Assert.That(adopted.Leases.Single(lease => lease.Id == owned.Id).HasScope, Is.True);
            Assert.That(adopted.Leases.Single(lease => lease.IsInternal).Key, Is.EqualTo("ownership/prefab"));

            // Discard 已将归还责任交给服务，Unity 在帧末才销毁对象。
            instance.Discard();
            using var busy = startup.StopAsync();
            Assert.That(busy.Error?.Kind, Is.EqualTo(ResourceError.Busy));
            var blocked = system.GetDiagnostics();
            Assert.That(blocked.HasShutdownAssessment, Is.True);
            var returning = blocked.Leases.Single(lease => lease.Kind == nameof(InstanceLease));
            Assert.That(returning.IsDisposed && !returning.IsSettled && returning.IsInternal, Is.True);
            Assert.That(returning.BlocksShutdown, Is.False);
            var independent = blocked.Leases.Single(lease => lease.BlocksShutdown);
            Assert.That(independent.Id, Is.EqualTo(prefabId));
            Assert.That(busy.Error.Message, Does.Contain($"#{independent.Id} ").And.Not.Contain($"#{returning.Id} "));

            prefab.Dispose();
            using var stop = startup.StopAsync();
            Assert.That(stop.IsDone, Is.False);
            var draining = system.GetDiagnostics();
            Assert.That(draining.HasShutdownAssessment, Is.True);
            Assert.That(draining.ShutdownBlockerCount, Is.Zero);
            Assert.That(draining.Leases.Any(lease => lease.Id == returning.Id), Is.True);
            yield return stop;
            Assert.That(stop.TakeResult(), Is.True);
            Assert.That(system.GetDiagnostics().Leases, Is.Empty);
            Assert.That(blocked.ShutdownBlockerCount, Is.EqualTo(1));
            Assert.That(before.Leases.Single(lease => lease.Id == owned.Id).HasScope, Is.False);
            Assert.That(system.GetDiagnosticsHistory(), Is.Empty);
        }

        [UnityTest]
        public IEnumerator ExplicitDiagnosticsExposeRequestScopePoolSceneAndCleanupWithoutTakingOwnership()
        {
            var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            using var start = startup.StartAsync();
            yield return start;
            var system = start.TakeResult().Resources;
            using var scope = system.CreateScope("diagnostic-demo");
            using var message = scope.LoadAssetAsync<TextAsset>("ownership/message");
            var pending = system.GetDiagnostics();
            var reader = pending.Requests.Single(row => row.Owner == scope.OwnerLabel);
            Assert.That(reader.Id, Is.Positive);
            Assert.That(reader.Key, Is.EqualTo("ownership/message"));
            Assert.That(reader.Operation, Is.EqualTo(nameof(ResourceScope.LoadAssetAsync)));
            Assert.That(reader.Status, Is.EqualTo(ResourceRequestStatus.Pending));
            yield return message;
            Assert.That(message.TakeResult().text, Is.EqualTo("official addressables content"));
            using var acquiring = system.AcquireAssetAsync<GameObject>("ownership/prefab");
            yield return acquiring;
            using var prefab = acquiring.TakeResult();
            using var pool = system.GetOrCreateInstanceCache(prefab);
            Assert.That(pool.Prewarm(2), Is.EqualTo(2));
            using var instance = pool.Rent();
            using var loading = scope.LoadSceneAsync("ownership/scene");
            yield return loading;
            var scene = loading.TakeResult();
            var snapshot = system.GetDiagnostics();
            Assert.That(pool.CachedCount, Is.EqualTo(1));
            Assert.That(snapshot.Requests.Any(row => row.Id == reader.Id), Is.False);
            var poolRow = snapshot.Pools.Single(row => row.Key == "ownership/prefab");
            Assert.That(poolRow.IdleCount, Is.EqualTo(1));
            Assert.That(poolRow.ActiveCount, Is.EqualTo(1));
            Assert.That(poolRow.IsRetired, Is.False);
            Assert.That(snapshot.DrainingHandles, Is.Empty);
            Assert.That(snapshot.Scopes.Single().Owner, Is.EqualTo("diagnostic-demo"));
            Assert.That(scene.isLoaded, Is.True);
            var sceneRow = snapshot.Scenes.Single();
            Assert.That(sceneRow.Key, Is.EqualTo("ownership/scene"));
            Assert.That(sceneRow.Owner, Is.EqualTo(scope.OwnerLabel));
            Assert.That(sceneRow.IsLoaded, Is.True);
            Assert.That(sceneRow.State, Is.EqualTo("Loaded"));
            Assert.That(sceneRow.Error, Is.Null);
            using var closing = scope.CloseAsync();
            yield return closing;
            Assert.That(closing.TakeResult(), Is.True);
            Assert.That(scene.isLoaded, Is.False);
            instance.Return();
            pool.Dispose();
            prefab.Dispose();
            using var stop = startup.StopAsync();
            yield return stop;
            Assert.That(stop.TakeResult(), Is.True);
            var closed = system.GetDiagnostics();
            Assert.That(closed.LeaseCount, Is.Zero);
            Assert.That(closed.Pools, Is.Empty);
            Assert.That(closed.Scenes, Is.Empty);
            Assert.That(snapshot.Scenes.Single().IsLoaded, Is.True,
                "A past snapshot must not follow the current scene lifecycle.");
            Assert.That(system.GetDiagnosticsHistory(), Is.Empty, "Capture without history must not enable background sampling.");
        }
    }
}
