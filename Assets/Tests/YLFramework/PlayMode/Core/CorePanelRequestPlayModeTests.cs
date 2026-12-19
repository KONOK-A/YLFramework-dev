using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using YLFramework.Async;
using Object = UnityEngine.Object;

namespace YLFramework.Core.Tests
{
    public sealed class YLPanelRequestProbe : Panel<int>
    {
        internal int Token;
        internal int Opens;
        internal int OpenedFrame;

        protected override void OnOpen(int data)
        {
            Token = data;
            Opens++;
            OpenedFrame = Time.frameCount;
        }
    }

    public class CorePanelRequestPlayModeTests
    {
        private const string Address = "tests/panel-request";
        private readonly YLCoreDirectViewModule _module = new YLCoreDirectViewModule();
        private UIRootContext _root;
        private YLPanelRequestProbe _prefab;
        private Provider _provider;
        private ICoreResourceProvider _previous;
        private CoroutineStarter _host;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            var start = ModuleManager.StartUpModule(_module);
            yield return Await(() => start.IsDone);
            Assert.That(start.Error, Is.Null.Or.Empty);
            var root = new GameObject("Panel Request Root", typeof(RectTransform), typeof(Canvas), typeof(UnityEngine.UI.GraphicRaycaster));
            root.SetActive(false);
            _root = CorePanelTestRoots.Create(root);
            var prefab = new GameObject("Panel Request Prefab", typeof(RectTransform));
            prefab.SetActive(false);
            _prefab = prefab.AddComponent<YLPanelRequestProbe>();
            _provider = new Provider(_prefab.gameObject);
            _previous = CoreResourceAccess.Provider;
            CoreResourceAccess.Bind(_provider);
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            try
            {
                if (_host)
                {
                    _host.gameObject.SetActive(true);
                    _host.enabled = true;
                }
                _module.Close();
            }
            finally
            {
                if (CoreResourceAccess.Unbind(_provider) && _previous != null)
                {
                    CoreResourceAccess.Bind(_previous);
                }
                if (_prefab)
                {
                    Object.Destroy(_prefab.gameObject);
                }
                if (_root)
                {
                    Object.Destroy(_root.gameObject);
                }
            }
            yield return null;
        }

        [UnityTest]
        public IEnumerator NamedPanelWithoutFallbackNeverBorrowsAnUnrelatedBaseProject()
        {
            var other = new YLCoreShutdownProbeModule<int> { IsBase = true, ProjectName = "unrelated" };
            Assert.That(ModuleManager.StartUpModule(other).Error, Is.Null.Or.Empty);
            var attempted = new System.Collections.Generic.List<string>();
            _provider.OnProject = project =>
            {
                attempted.Add(project);
                if (project == _module.ProjectName)
                {
                    throw new CoreResourceException(CoreResourceError.Missing, "Not in the business project.");
                }
            };

            try
            {
                var request = Open(1);
                yield return Await(() => request.IsDone);
                Assert.That(request.Status, Is.EqualTo(PanelOpenStatus.Failed));
                CollectionAssert.AreEqual(new[] { _module.ProjectName }, attempted);
                Assert.That(other.ProjectReadCount, Is.Zero);
            }
            finally
            {
                CoreClassPoolScope.ShutdownOwned(_module, other);
            }
        }

        [UnityTest]
        public IEnumerator ExplicitFallbackDoesNotDependOnBaseOrderAndIsCapturedAtAcceptance()
        {
            var first = new YLCoreShutdownProbeModule<int> { IsBase = true, ProjectName = "first" };
            var second = new YLCoreShutdownProbeModule<bool> { IsBase = true, ProjectName = "second" };
            var projects = new[] { "second", _module.ProjectName, "second", "first" };
            var attempted = new System.Collections.Generic.List<string>();
            _provider.OnProject = project =>
            {
                attempted.Add(project);
                if (project != "first")
                {
                    throw new CoreResourceException(CoreResourceError.Missing, "try next project");
                }
            };

            for (int pass = 0; pass < 2; pass++)
            {
                if (pass != 0)
                {
                    Assert.That(ModuleManager.StartUpModule(_module).Error, Is.Null.Or.Empty);
                }
                try
                {
                    Assert.That(ModuleManager.StartUpModule(pass == 0 ? (Module)first : second).Error, Is.Null.Or.Empty);
                    Assert.That(ModuleManager.StartUpModule(pass == 0 ? (Module)second : first).Error, Is.Null.Or.Empty);
                    var configured = (string[])projects.Clone();
                    _module.BindViewFallbackProjects(configured);
                    configured[0] = "mutated";
                    Assert.Throws<ArgumentException>(() => _module.BindViewFallbackProjects(new[] { "first", " " }));
                    attempted.Clear();
                    var result = Open(7);
                    _module.BindViewFallbackProjects(null);
                    yield return Await(() => result.IsDone);

                    Assert.That(result.Status, Is.EqualTo(PanelOpenStatus.Succeeded), result.Error);
                    Assert.That(result.Panel.Module, Is.SameAs(_module));
                    CollectionAssert.AreEqual(new[] { _module.ProjectName, "second", "first" }, attempted);
                    Assert.That(first.ProjectReadCount + second.ProjectReadCount, Is.Zero);
                }
                finally
                {
                    CoreClassPoolScope.ShutdownOwned(_module, first, second);
                }
            }
        }

        [UnityTest]
        public IEnumerator DirectPanelDoesNotReadTheOwnersResourceProject()
        {
            var owner = new YLCoreShutdownProbeModule<int>();
            Assert.That(ModuleManager.StartUpModule(owner).Error, Is.Null.Or.Empty);
            owner.ProjectGetterError = new InvalidOperationException("Unexpected named lookup.");
            try
            {
                var request = owner.OpenPanelAsync(_prefab, 3, _root);
                yield return Await(() => request.IsDone);
                Assert.That(request.Exception, Is.Null);
                Assert.That(request.Panel.Token, Is.EqualTo(3));
                Assert.That(owner.ProjectReadCount, Is.Zero);
                Assert.That(_provider.Acquisitions, Is.Zero);
            }
            finally
            {
                owner.Close();
            }
        }

        [UnityTest]
        public IEnumerator ViewReleasesItsRequestWhenTheWaitingHostIsDeactivated() => LoseViewHost(false);

        [UnityTest]
        public IEnumerator ViewReleasesItsRequestWhenTheWaitingHostIsDestroyed() => LoseViewHost(true);

        private IEnumerator LoseViewHost(bool destroy)
        {
            _provider.Hold = true;
            var args = LoadViewArgs.New();
            var request = _module.LoadViewAsync<YLCoreSmokeView>(Address, loadViewArgs: args);
            var task = request.AsTask();
            int notifications = 0;
            int releasedAtNotification = 0;
            request.AddCompleteEvent(_ =>
            {
                notifications++;
                releasedAtNotification = _provider.RequestDisposals;
            });
            _host = Object.FindFirstObjectByType<CoroutineStarter>();
            yield return Await(() => _provider.Acquisitions == 1);
            _host.enabled = false;
            yield return null;
            Assert.That(request.IsDone, Is.False);
            if (destroy)
            {
                Object.Destroy(_host.gameObject);
            }
            else
            {
                _host.gameObject.SetActive(false);
            }
            yield return null;
            yield return null;
            Assert.That(request.Status, Is.EqualTo(LoadViewStatus.Invalidated));
            Assert.That(task.IsCompleted, Is.True);
            Assert.That(request.View, Is.Null);
            Assert.That(notifications, Is.EqualTo(1));
            Assert.That(releasedAtNotification, Is.EqualTo(1));
            Assert.That(_provider.PrefabDisposals, Is.EqualTo(1));
            Assert.Throws<ObjectDisposedException>(() => args.GetObject("input"));
            Assert.That(_module.State, Is.EqualTo(ModuleState.Running));
            if (_host)
            {
                _host.gameObject.SetActive(true);
                _host.enabled = true;
            }
            _provider.Hold = false;
            var next = Open(2);
            yield return Await(() => next.IsDone);
            Assert.That(next.Status, Is.EqualTo(PanelOpenStatus.Succeeded));
            Assert.That(notifications, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator LosingViewHostDuringAcquireWaitsForTheReturnedRequest()
        {
            _provider.Hold = true;
            var request = _module.LoadViewAsync<YLCoreSmokeView>(Address);
            _host = Object.FindFirstObjectByType<CoroutineStarter>();
            bool completedInsideAcquire = false;
            _provider.OnRequestAcquire = () =>
            {
                _host.gameObject.SetActive(false);
                completedInsideAcquire = request.IsDone;
            };
            yield return Await(() => _provider.Acquisitions == 1);
            Assert.That(completedInsideAcquire, Is.False);
            Assert.That(request.Status, Is.EqualTo(LoadViewStatus.Invalidated));
            Assert.That(_provider.RequestDisposals, Is.EqualTo(1));
            Assert.That(_provider.PrefabDisposals, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator RunningOwnerWithInactiveCoroutineHostSettlesPendingOpen() => LoseWaitingHost(false);

        [UnityTest]
        public IEnumerator RunningOwnerWithDestroyedCoroutineHostSettlesPendingOpen() => LoseWaitingHost(true);

        private IEnumerator LoseWaitingHost(bool destroy)
        {
            _provider.Hold = true;
            var request = Open(1);
            int disposedAtNotification = -1;
            request.AddCompleteEvent(_ => disposedAtNotification = _provider.RequestDisposals);
            yield return Await(() => _provider.Acquisitions > 0);
            Assert.That(request.IsDone, Is.False);
            var task = request.AsTask();
            if (destroy)
            {
                Object.Destroy(_host.gameObject);
            }
            else
            {
                _host.gameObject.SetActive(false);
            }

            yield return Await(() => request.IsDone);
            Assert.That(request.Status, Is.EqualTo(PanelOpenStatus.Invalidated));
            Assert.That(request.Panel, Is.Null);
            Assert.That(task.IsCompleted, Is.True);
            Assert.That(disposedAtNotification, Is.EqualTo(1));
            Assert.That(ModuleManager.GetModule<YLCoreDirectViewModule>(), Is.SameAs(_module));
            Assert.That(_module.GetViews<YLPanelRequestProbe>(), Is.Empty);
        }

        [UnityTest]
        public IEnumerator DisablingCoroutineStarterComponentKeepsItsPanelRequestAlive()
        {
            _provider.Hold = true;
            var request = Open(1);
            yield return Await(() => _provider.Acquisitions > 0);
            _host.enabled = false;
            yield return null;
            Assert.That(request.IsDone, Is.False);
            _provider.Hold = false;
            yield return Await(() => request.IsDone);
            Assert.That(request.Status, Is.EqualTo(PanelOpenStatus.Succeeded));
        }

        [UnityTest]
        public IEnumerator RentCallbackCanAbortOlderSingleConsumerWithoutRollingBackWinner() => AbortInRent(false);

        [UnityTest]
        public IEnumerator RentCallbackCanAbortLatestSingleConsumerAndKeepOlderCandidate() => AbortInRent(true);

        private IEnumerator AbortInRent(bool cancelLatest)
        {
            var earlier = Open(1);
            var later = Open(2);
            var canceled = cancelLatest ? later : earlier;
            var winner = cancelLatest ? earlier : later;
            int disposalsAtNotification = -1;
            canceled.AddCompleteEvent(_ => disposalsAtNotification = _provider.PrefabDisposals);
            _provider.OnRent = canceled.Abort;

            yield return Await(() => earlier.IsDone && later.IsDone);
            Assert.That(canceled.Status, Is.EqualTo(PanelOpenStatus.Canceled));
            Assert.That(canceled.Panel, Is.Null);
            Assert.That(winner.Status, Is.EqualTo(PanelOpenStatus.Succeeded));
            Assert.That(winner.Panel.Token, Is.EqualTo(cancelLatest ? 1 : 2));
            Assert.That(winner.Panel.Opens, Is.EqualTo(1));
            Assert.That(_module.GetViews<YLPanelRequestProbe>(), Has.Count.EqualTo(1));
            Assert.That(disposalsAtNotification, Is.EqualTo(_provider.Acquisitions));
            Assert.That(_provider.Discards, Is.EqualTo(cancelLatest ? 1 : 0));
        }

        [UnityTest]
        public IEnumerator LatestNamedSingleUsesEarlierLeaseWhileItsOwnRequestIsPending() =>
            OpenWithEarlierLease(false);

        [UnityTest]
        public IEnumerator LatestNamedSingleKeepsEarlierLeasePinnedWhenReopeningDirectPanel() =>
            OpenWithEarlierLease(true);

        private IEnumerator OpenWithEarlierLease(bool reopenDirect)
        {
            var direct = reopenDirect ? _module.OpenPanel(_prefab, 0, root: _root) : null;
            // 先后固定两笔请求的身份，再只放行第一笔，不依赖同帧协程的恢复顺序。
            _provider.Hold = true;
            var earlier = Open(1);
            yield return Await(() => _provider.Acquisitions == 1);
            var later = Open(2);
            yield return Await(() => _provider.Acquisitions == 2);
            _provider.HeldAcquisition = 2;
            _provider.Hold = false;

            yield return Await(() => earlier.IsDone && later.IsDone);
            Assert.That(later.Status, Is.EqualTo(PanelOpenStatus.Succeeded));
            Assert.That(later.Panel.Token, Is.EqualTo(2));
            Assert.That(later.Handle.IsValid, Is.True);
            Assert.That(earlier.Status, Is.EqualTo(PanelOpenStatus.Superseded));
            Assert.That(earlier.Panel, Is.Null);
            Assert.That(earlier.Exception, Is.Null);
            Assert.That(_provider.TakeCalls, Is.EqualTo(1));
            Assert.That(_provider.Rents, Is.EqualTo(reopenDirect ? 0 : 1));
            Assert.That(_provider.RequestDisposals, Is.EqualTo(2));
            Assert.That(_provider.PrefabDisposals, Is.EqualTo(reopenDirect ? 1 : 2));

            _provider.HeldAcquisition = 0;
            yield return null;
            Assert.That(later.Panel.Opens, Is.EqualTo(reopenDirect ? 2 : 1));
            Assert.That(_provider.TakeCalls, Is.EqualTo(1));
            Assert.That(_module.GetViews<YLPanelRequestProbe>(), Has.Count.EqualTo(1));
            if (reopenDirect)
            {
                Assert.That(later.Panel, Is.SameAs(direct));
                direct.Close();
                Assert.That(_provider.PrefabDisposals, Is.EqualTo(2));
                yield return null;
                Assert.That(direct == null, Is.True, "A pinned direct instance cannot return to the cache.");
            }
        }

        [UnityTest]
        public IEnumerator SingleDeliversOnlyTheDisplayedInputAndPreservesHistoricalSuccess()
        {
            var earlier = Open(1);
            var later = Open(2);
            Assert.That(earlier.Status, Is.EqualTo(PanelOpenStatus.Pending));
            Assert.That(later.Status, Is.EqualTo(PanelOpenStatus.Pending));
            int disposedAtNotification = -1;
            earlier.AddCompleteEvent(_ => disposedAtNotification = _provider.PrefabDisposals);

            yield return Await(() => earlier.IsDone && later.IsDone);
            Assert.That(earlier.Status, Is.EqualTo(PanelOpenStatus.Superseded));
            Assert.That(earlier.Panel, Is.Null);
            Assert.That(earlier.Handle.IsValid, Is.False);
            Assert.That(earlier.Exception, Is.Null);
            Assert.That(disposedAtNotification, Is.EqualTo(_provider.Acquisitions));
            Assert.That(later.Status, Is.EqualTo(PanelOpenStatus.Succeeded));
            Assert.That(later.Panel.Token, Is.EqualTo(2));
            Assert.That(later.Panel.Opens, Is.EqualTo(1));
            Assert.That(later.Handle.IsValid, Is.True);

            var reopen = Open(3);
            yield return Await(() => reopen.IsDone);
            Assert.That(reopen.Status, Is.EqualTo(PanelOpenStatus.Succeeded));
            Assert.That(reopen.Panel, Is.SameAs(later.Panel));
            Assert.That(reopen.Panel.Token, Is.EqualTo(3));
            Assert.That(reopen.Handle.IsValid, Is.True);
            Assert.That(later.Status, Is.EqualTo(PanelOpenStatus.Succeeded));
            Assert.That(later.Handle.TryClose(), Is.False);
        }

        [UnityTest]
        public IEnumerator HostLossInsideRentWaitsForDiscardAndCleansTheBatchBeforeNotifying()
        {
            var earlier = Open(1);
            var later = Open(2);
            bool pendingAfterHostLoss = false;
            int requestsAtNotification = -1;
            int prefabsAtNotification = -1;
            int discardsAtNotification = -1;
            earlier.AddCompleteEvent(_ =>
            {
                requestsAtNotification = _provider.RequestDisposals;
                prefabsAtNotification = _provider.PrefabDisposals;
                discardsAtNotification = _provider.Discards;
            });
            _provider.OnRent = () =>
            {
                _host.gameObject.SetActive(false);
                pendingAfterHostLoss = !earlier.IsDone && !later.IsDone;
            };

            yield return Await(() => earlier.IsDone && later.IsDone);
            Assert.That(pendingAfterHostLoss, Is.True);
            Assert.That(earlier.Status, Is.EqualTo(PanelOpenStatus.Invalidated));
            Assert.That(later.Status, Is.EqualTo(PanelOpenStatus.Invalidated));
            Assert.That(requestsAtNotification, Is.EqualTo(_provider.Acquisitions));
            Assert.That(prefabsAtNotification, Is.EqualTo(_provider.Acquisitions));
            Assert.That(discardsAtNotification, Is.EqualTo(1));
            Assert.That(_module.GetViews<YLPanelRequestProbe>(), Is.Empty);
        }

        [UnityTest]
        public IEnumerator HostLossInsideRentDefersAConsumerAcceptedByThatCallback()
        {
            var earlier = Open(1);
            OpenPanelRequest<YLPanelRequestProbe> later = null;
            bool laterPendingAfterHostLoss = false;
            int discardsAtNotification = -1;
            int prefabsAtNotification = -1;
            _provider.OnRent = () =>
            {
                later = Open(2);
                later.AddCompleteEvent(_ =>
                {
                    discardsAtNotification = _provider.Discards;
                    prefabsAtNotification = _provider.PrefabDisposals;
                });
                _host.gameObject.SetActive(false);
                laterPendingAfterHostLoss = !later.IsDone;
            };

            yield return Await(() => earlier.IsDone && later != null && later.IsDone);
            Assert.That(laterPendingAfterHostLoss, Is.True);
            Assert.That(earlier.Status, Is.EqualTo(PanelOpenStatus.Invalidated));
            Assert.That(later.Status, Is.EqualTo(PanelOpenStatus.Invalidated));
            Assert.That(discardsAtNotification, Is.EqualTo(1));
            Assert.That(prefabsAtNotification, Is.EqualTo(1));
            Assert.That(_module.GetViews<YLPanelRequestProbe>(), Is.Empty);
        }

        [UnityTest]
        public IEnumerator InvalidReopenInputPreservesTheAlreadyDisplayedPanelAndHandle()
        {
            var original = Open(1);
            yield return Await(() => original.IsDone);
            Assert.That(original.Status, Is.EqualTo(PanelOpenStatus.Succeeded));
            bool invalidatedReopenInput = false;
            _provider.AfterSyncAcquire = () => _provider.BeforeInspectInstance = () =>
            {
                _provider.RevokeCurrentPrefabLease();
                invalidatedReopenInput = true;
            };

            Assert.Throws<InvalidOperationException>(() => _module.OpenPanel<YLPanelRequestProbe, int>(Address, 2, _root));
            Assert.That(invalidatedReopenInput, Is.True);
            Assert.That(original.Panel.IsLoaded, Is.True);
            Assert.That(original.Handle.IsValid, Is.True);
            Assert.That(original.Panel.Token, Is.EqualTo(1));
            Assert.That(original.Panel.Opens, Is.EqualTo(1));
            Assert.That(_provider.Discards, Is.Zero);
        }

        [UnityTest]
        public IEnumerator ConflictingRulesSeeBothProvenAliasesBeforeEitherRequestFails()
        {
            const string alias = "tests/panel-request-alias";
            _module.BindPanelRules(new[]
            {
                new PanelRule(Address, new PanelOverrides { Priority = 1 }),
                new PanelRule(alias, new PanelOverrides { Priority = 2 })
            });
            var earlier = Open(1);
            var later = _module.OpenPanelAsync<YLPanelRequestProbe, int>(alias, 2, _root);

            yield return Await(() => earlier.IsDone && later.IsDone);
            Assert.That(earlier.Status, Is.EqualTo(PanelOpenStatus.Failed));
            Assert.That(later.Status, Is.EqualTo(PanelOpenStatus.Failed));
            Assert.That(earlier.Exception, Is.TypeOf<ArgumentException>());
            Assert.That(later.Exception, Is.TypeOf<ArgumentException>());
            Assert.That(_provider.Acquisitions, Is.EqualTo(2));
            Assert.That(_provider.Rents, Is.Zero);
            Assert.That(_module.GetViews<YLPanelRequestProbe>(), Is.Empty);
        }

        [UnityTest]
        public IEnumerator NewSameSourceConsumerAcceptedInsideRentWaitsUntilItsNextFrame()
        {
            var earlier = Open(1);
            OpenPanelRequest<YLPanelRequestProbe> later = null;
            int acceptedFrame = -1;
            bool bothPendingInRent = false;
            _provider.OnRent = () =>
            {
                acceptedFrame = Time.frameCount;
                later = Open(2);
                bothPendingInRent = earlier.Status == PanelOpenStatus.Pending && later.Status == PanelOpenStatus.Pending;
            };

            yield return Await(() => earlier.IsDone && later != null && later.IsDone);
            Assert.That(bothPendingInRent, Is.True);
            Assert.That(earlier.Status, Is.EqualTo(PanelOpenStatus.Superseded));
            Assert.That(later.Status, Is.EqualTo(PanelOpenStatus.Succeeded));
            Assert.That(later.Panel.Token, Is.EqualTo(2));
            Assert.That(later.Panel.Opens, Is.EqualTo(1));
            Assert.That(later.Panel.OpenedFrame, Is.GreaterThan(acceptedFrame));
            Assert.That(_provider.Discards, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator ViewDoesNotPublishAnInstanceIfReturningTheSourceLeaseFails()
        {
            var template = new GameObject("Owned View Source");
            template.SetActive(false);
            template.AddComponent<YLCoreUnobservedView>();
            var error = new InvalidOperationException("view source release");
            _provider = new Provider(template) { PrefabReleaseError = error };
            CoreResourceAccess.Bind(_provider);
            try
            {
                Assert.That(Assert.Throws<InvalidOperationException>(
                    () => _module.LoadView<YLCoreUnobservedView>(Address)), Is.SameAs(error));
                Assert.That(_module.GetViews<View>(), Is.Empty);
                Assert.That(_provider.Discards, Is.EqualTo(1));

                var request = _module.LoadViewAsync<YLCoreUnobservedView>(Address);
                yield return Await(() => request.IsDone);
                Assert.That(request.Status, Is.EqualTo(LoadViewStatus.Failed));
                Assert.That(request.Exception, Is.SameAs(error));
                Assert.That(request.View, Is.Null);
                Assert.That(_module.GetViews<View>(), Is.Empty);
                Assert.That(_provider.RequestDisposals, Is.EqualTo(1));
                Assert.That(_provider.PrefabDisposals, Is.EqualTo(2));
                Assert.That(_provider.Discards, Is.EqualTo(2));
            }
            finally
            {
                Object.Destroy(template);
            }
        }

        [Test]
        public void ViewPreservesTheOriginalPrefabTypeFailureDuringCleanup()
        {
            _provider.PrefabReleaseError = new InvalidOperationException("view source cleanup");
            var error = Assert.Throws<InvalidCastException>(() => _module.LoadView<YLCoreSmokeView>(Address));
            Assert.That(error.Data["YLFramework.Core.CleanupException"], Is.SameAs(_provider.PrefabReleaseError));
            Assert.That(_provider.PrefabDisposals, Is.EqualTo(1));
            Assert.That(_module.GetViews<View>(), Is.Empty);
        }

        [UnityTest]
        public IEnumerator ViewFormattingFailureStillCompletesAndRetainsTheReleaseError()
        {
            var primary = new UnformattableException();
            var cleanup = new InvalidOperationException("view input cleanup");
            _provider.TakeError = primary;
            _provider.ReleaseError = cleanup;
            var request = _module.LoadViewAsync<YLCoreSmokeView>(Address);
            int notifications = 0;
            request.AddCompleteEvent(_ => notifications++);
            var task = request.AsTask();
            yield return Await(() => request.IsDone);

            Assert.That(request.Status, Is.EqualTo(LoadViewStatus.Failed));
            Assert.That(ReferenceEquals(request.Exception, primary), Is.True);
            Assert.That(request.Error, Is.EqualTo(typeof(UnformattableException).FullName));
            Assert.That(task.IsCompleted, Is.True);
            Assert.That(task.Result, Is.SameAs(request));
            Assert.That(notifications, Is.EqualTo(1));
            Assert.That(_provider.RequestDisposals, Is.EqualTo(1));
            Assert.That(_provider.PrefabDisposals, Is.EqualTo(1));
            var errors = (AggregateException)primary.Data["YLFramework.Core.CleanupException"];
            Assert.That(errors.InnerExceptions[0], Is.SameAs(cleanup));
            Assert.That(errors.InnerExceptions[1].Message, Is.EqualTo("failed to format the first error"));
        }

        [UnityTest]
        public IEnumerator FailureWithThrowingToStringStillSettlesTaskAndPreservesCleanupError()
        {
            var primary = new UnformattableException();
            var cleanup = new InvalidOperationException("failed to release the provider request");
            _provider.TakeError = primary;
            _provider.ReleaseError = cleanup;
            var request = Open(1);
            var task = request.AsTask();
            int notifications = 0;
            request.AddCompleteEvent(_ => notifications++);

            yield return Await(() => request.IsDone);
            Assert.That(request.Status, Is.EqualTo(PanelOpenStatus.Failed));
            Assert.That(request.Exception, Is.SameAs(primary));
            Assert.That(request.Error, Is.EqualTo(typeof(UnformattableException).FullName));
            Assert.That(task.IsCompleted, Is.True);
            Assert.That(task.Result, Is.SameAs(request));
            Assert.That(notifications, Is.EqualTo(1));
            Assert.That(_provider.RequestDisposals, Is.EqualTo(1));
            Assert.That(_provider.PrefabDisposals, Is.EqualTo(1));
            var errors = (AggregateException)primary.Data["YLFramework.Core.CleanupException"];
            Assert.That(errors.InnerExceptions, Does.Contain(cleanup));
        }

        [UnityTest]
        public IEnumerator OwnerCloseMarksBothPanelsBeforeDisposalCanAbortTheOther() => CloseWithReentrantDisposal(false, false);

        [UnityTest]
        public IEnumerator OwnerCloseMarksBothPanelsWithReversedAcceptanceAndThrowingDisposal() => CloseWithReentrantDisposal(true, false);

        [UnityTest]
        public IEnumerator OwnerCloseMarksPanelAndViewBeforeDisposalCanAbortTheOther() => CloseWithReentrantDisposal(false, true);

        [UnityTest]
        public IEnumerator OwnerCloseMarksViewAndPanelWithReversedAcceptanceAndThrowingDisposal() => CloseWithReentrantDisposal(true, true);

        [UnityTest]
        public IEnumerator OwnerCloseWaitsForThePanelProviderToReturnItsSuccessfulInput() => CloseDuringSuccessfulAcquisition(false);

        [UnityTest]
        public IEnumerator OwnerCloseWaitsForTheViewProviderToReturnItsSuccessfulInput() => CloseDuringSuccessfulAcquisition(true);

        private IEnumerator CloseDuringSuccessfulAcquisition(bool ordinaryView)
        {
            int notifications = 0;
            int disposalsAtNotification = -1;
            bool pendingAfterCloseInsideAcquire = false;
            _provider.OnRequestAcquire = () =>
            {
                _module.Close();
                pendingAfterCloseInsideAcquire = notifications == 0 && _module.State == ModuleState.Closed;
            };
            void ObserveCompletion()
            {
                notifications++;
                disposalsAtNotification = _provider.PrefabDisposals;
            }

            System.Threading.Tasks.Task task;
            if (ordinaryView)
            {
                var request = _module.LoadViewAsync<YLCoreSmokeView>(Address);
                task = request.AsTask();
                request.AddCompleteEvent(_ => ObserveCompletion());
                yield return Await(() => request.IsDone);
                Assert.That(request.Status, Is.EqualTo(LoadViewStatus.Invalidated));
                Assert.That(request.View, Is.Null);
            }
            else
            {
                var request = Open(1);
                task = request.AsTask();
                request.AddCompleteEvent(_ => ObserveCompletion());
                yield return Await(() => request.IsDone);
                Assert.That(request.Status, Is.EqualTo(PanelOpenStatus.Invalidated));
                Assert.That(request.Panel, Is.Null);
            }

            Assert.That(pendingAfterCloseInsideAcquire, Is.True);
            Assert.That(notifications, Is.EqualTo(1));
            Assert.That(disposalsAtNotification, Is.EqualTo(1));
            Assert.That(task.IsCompleted, Is.True);
            Assert.That(_provider.RequestDisposals, Is.EqualTo(1));
            Assert.That(_provider.TakeCalls, Is.Zero);
            Assert.That(_provider.Rents, Is.Zero);
        }

        private IEnumerator CloseWithReentrantDisposal(bool reverse, bool ordinaryView)
        {
            const string otherAddress = "tests/other-owner-request";
            _provider.Hold = true;
            OpenPanelRequest<YLPanelRequestProbe> first = null;
            OpenPanelRequest<YLPanelRequestProbe> other = null;
            LoadViewRequest<YLCoreSmokeView> view = null;
            void OpenOther()
            {
                if (ordinaryView)
                {
                    view = _module.LoadViewAsync<YLCoreSmokeView>(otherAddress);
                }
                else
                {
                    other = _module.OpenPanelAsync<YLPanelRequestProbe, int>(otherAddress, 2, _root);
                }
            }

            if (reverse)
            {
                OpenOther();
            }
            first = Open(1);
            if (!reverse)
            {
                OpenOther();
            }

            int notifications = 0;
            bool allPublishedAfterCleanup = true;
            void ObserveCompletion()
            {
                notifications++;
                allPublishedAfterCleanup &= _module.State == ModuleState.Closed &&
                    ModuleManager.GetModule<YLCoreDirectViewModule>() == null && _provider.PrefabDisposals == 2;
            }
            var firstTask = first.AsTask();
            first.AddCompleteEvent(_ => ObserveCompletion());
            var otherTask = ordinaryView ? (System.Threading.Tasks.Task)view.AsTask() : other.AsTask();
            if (ordinaryView)
            {
                view.AddCompleteEvent(_ => ObserveCompletion());
            }
            else
            {
                other.AddCompleteEvent(_ => ObserveCompletion());
            }

            yield return Await(() => _provider.Acquisitions == 2);
            string firstDisposal = null;
            var cleanup = new InvalidOperationException("provider disposal failed after reentrant Abort");
            _provider.OnRequestDispose = address =>
            {
                if (firstDisposal != null)
                {
                    return;
                }

                firstDisposal = address;
                if (address == Address)
                {
                    if (ordinaryView)
                    {
                        view.Abort();
                    }
                    else
                    {
                        other.Abort();
                    }
                }
                else
                {
                    first.Abort();
                }

                if (reverse)
                {
                    throw cleanup;
                }
            };

            // View forwards provider disposal errors to Module.Close after it completes; Panel retains them on its request.
            Exception closeError = null;
            try
            {
                _module.Close();
            }
            catch (Exception error)
            {
                closeError = error;
            }
            Assert.That(firstDisposal, Is.EqualTo(Address).Or.EqualTo(otherAddress));
            bool viewDisposedFirst = ordinaryView && firstDisposal == otherAddress;
            if (reverse && viewDisposedFirst)
            {
                Assert.That(closeError, Is.Not.Null);
            }
            else
            {
                Assert.That(closeError, Is.Null);
            }

            // A shared producer may still succeed after both consumers have been invalidated.
            _provider.Hold = false;
            yield return null;
            Assert.That(first.Status, Is.EqualTo(PanelOpenStatus.Invalidated));
            Assert.That(first.Panel, Is.Null);
            Assert.That(first.Handle.IsValid, Is.False);
            if (ordinaryView)
            {
                Assert.That(view.Status, Is.EqualTo(LoadViewStatus.Invalidated));
                Assert.That(view.View, Is.Null);
            }
            else
            {
                Assert.That(other.Status, Is.EqualTo(PanelOpenStatus.Invalidated));
                Assert.That(other.Panel, Is.Null);
                Assert.That(other.Handle.IsValid, Is.False);
            }
            if (reverse)
            {
                var failure = firstDisposal == Address ? first.Exception : ordinaryView ? view.Exception : other.Exception;
                Assert.That(failure.Data["YLFramework.Core.CleanupException"], Is.SameAs(cleanup));
            }
            Assert.That(notifications, Is.EqualTo(2));
            Assert.That(allPublishedAfterCleanup, Is.True);
            Assert.That(firstTask.IsCompleted && otherTask.IsCompleted, Is.True);
            Assert.That(_provider.RequestDisposals, Is.EqualTo(2));
            Assert.That(_provider.PrefabDisposals, Is.EqualTo(2));
            Assert.That(_provider.TakeCalls, Is.Zero);
            Assert.That(_provider.Rents, Is.Zero);
            Assert.That(_module.GetViews<View>(), Is.Empty);
        }

        private sealed class UnformattableException : Exception
        {
            public override string ToString() => throw new InvalidOperationException("failed to format the first error");
        }

        private OpenPanelRequest<YLPanelRequestProbe> Open(int token)
        {
            var request = _module.OpenPanelAsync<YLPanelRequestProbe, int>(Address, token, _root);
            if (!_host)
            {
                _host = Object.FindFirstObjectByType<CoroutineStarter>();
            }
            return request;
        }

        private static IEnumerator Await(Func<bool> completed)
        {
            float deadline = Time.realtimeSinceStartup + 2;
            while (!completed() && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }
            Assert.That(completed(), Is.True, "Panel operation did not reach the expected boundary.");
        }

        private sealed class Provider : ICoreResourceProvider
        {
            private readonly GameObject _prefab;
            internal bool Hold;
            internal int HeldAcquisition;
            internal Action OnRent;
            internal Action<string> OnProject;
            internal Action OnRequestAcquire;
            internal Action<string> OnRequestDispose;
            internal Action AfterSyncAcquire;
            internal Action BeforeInspectInstance;
            internal Exception TakeError;
            internal Exception ReleaseError;
            internal Exception PrefabReleaseError;
            internal int Acquisitions;
            internal int RequestDisposals;
            internal int PrefabDisposals;
            internal int Discards;
            internal int Rents;
            internal int TakeCalls;
            private PrefabLease _latestPrefabLease;

            internal Provider(GameObject prefab) => this._prefab = prefab;

            public CoreResourceRequest<CorePrefabLease> AcquirePrefabAsync(string projectId, string address)
            {
                Acquisitions++;
                OnProject?.Invoke(projectId);
                var request = new Request(this, address);
                OnRequestAcquire?.Invoke();
                return request;
            }

            public CorePrefabLease AcquirePrefab(string projectId, string address)
            {
                Acquisitions++;
                _latestPrefabLease = new PrefabLease(this);
                AfterSyncAcquire?.Invoke();
                return _latestPrefabLease;
            }

            internal void RevokeCurrentPrefabLease() => _latestPrefabLease.Revoked = true;
            public CoreResourceRequest<string> ReadTextAsync(string projectId, string address) => throw new NotSupportedException();
            public CoreResourceRequest<CoreSceneResult> LoadSceneAsync(string projectId, string address, LoadSceneMode mode) => throw new NotSupportedException();

            private sealed class Request : CoreResourceRequest<CorePrefabLease>
            {
                private readonly Provider _provider;
                private readonly string _address;
                private readonly int _acquisition;
                private CorePrefabLease _lease;
                private bool _disposed;
                internal Request(Provider provider, string address)
                {
                    this._provider = provider;
                    this._address = address;
                    _acquisition = provider.Acquisitions;
                    _lease = new PrefabLease(provider);
                }
                private bool IsPending => _provider.Hold || _provider.HeldAcquisition == _acquisition;
                public override CoreResourceStatus Status => IsPending ? CoreResourceStatus.Pending : CoreResourceStatus.Succeeded;
                public override float Progress => IsPending ? .25f : 1;
                public override CoreResourceException Error => null;
                public override bool IsDisposed => _disposed;
                public override event Action<CoreResourceRequest<CorePrefabLease>> Completed
                {
                    add
                    {
                    }
                    remove
                    {
                    }
                }
                public override CorePrefabLease TakeResult()
                {
                    _provider.TakeCalls++;
                    if (_provider.TakeError != null)
                    {
                        throw _provider.TakeError;
                    }
                    var lease = _lease;
                    _lease = null;
                    return lease;
                }
                public override void Cancel() => Dispose();
                public override void Dispose()
                {
                    if (_disposed)
                    {
                        return;
                    }
                    _disposed = true;
                    _provider.RequestDisposals++;
                    try
                    {
                        _provider.OnRequestDispose?.Invoke(_address);
                    }
                    finally
                    {
                        _lease?.Dispose();
                        _lease = null;
                    }
                    if (_provider.ReleaseError != null)
                    {
                        throw _provider.ReleaseError;
                    }
                }
            }

            private sealed class PrefabLease : CorePrefabLease
            {
                private readonly Provider _provider;
                private bool _disposed;
                internal bool Revoked;
                internal PrefabLease(Provider provider) => this._provider = provider;
                public override GameObject Prefab => _provider._prefab;
                public override bool IsValid => !_disposed && !Revoked;
                public override CoreInstanceLease Rent(Transform parent, Scene scene)
                {
                    _provider.Rents++;
                    var callback = _provider.OnRent;
                    _provider.OnRent = null;
                    callback?.Invoke();
                    return new InstanceLease(_provider, Object.Instantiate(Prefab, parent));
                }
                public override void Dispose()
                {
                    if (!_disposed)
                    {
                        _disposed = true;
                        _provider.PrefabDisposals++;
                        if (_provider.PrefabReleaseError != null)
                        {
                            throw _provider.PrefabReleaseError;
                        }
                    }
                }
            }

            private sealed class InstanceLease : CoreInstanceLease
            {
                private readonly Provider _provider;
                private GameObject _instance;
                internal InstanceLease(Provider provider, GameObject instance)
                {
                    this._provider = provider;
                    this._instance = instance;
                }
                public override GameObject Instance => _instance;
                public override bool IsValid
                {
                    get
                    {
                        var callback = _provider.BeforeInspectInstance;
                        _provider.BeforeInspectInstance = null;
                        callback?.Invoke();
                        return _instance;
                    }
                }
                public override void Return()
                {
                    if (_instance)
                    {
                        Object.Destroy(_instance);
                        _instance = null;
                    }
                }
                public override void Discard()
                {
                    if (_instance)
                    {
                        _provider.Discards++;
                        Return();
                    }
                }
            }
        }
    }
}
