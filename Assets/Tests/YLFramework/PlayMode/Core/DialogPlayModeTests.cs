using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;
using YLFramework.Events;
using YLFramework.Pooling;
using YLFramework.UI;
using Object = UnityEngine.Object;

namespace YLFramework.Core.Tests
{
    public sealed class DialogPlayModeTests
    {
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly List<UIRootContext> _roots = new List<UIRootContext>();
        private YLCoreDirectViewModule _module;
        private CoreUpdateHostScope _hosts;
        private DialogPanel _prefab;
        private UIRootContext _root;
        private Scene _scene;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _hosts = new CoreUpdateHostScope();
            _module = new YLCoreDirectViewModule();
            var start = ModuleManager.StartUpModule(_module);
            yield return Await(() => start.IsDone);
            Assert.That(start.Error, Is.Null.Or.Empty);
            _root = CreateRoot();
            _module.PanelRoot = _root;
            _prefab = CreatePrefab();
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            try
            {
                _module.Close();
            }
            finally
            {
                if (_prefab)
                {
                    var pool = Object.FindFirstObjectByType<GameObjectPool>();
                    if (pool)
                    {
                        pool.Clear("YL.Core.Direct/" + _prefab.gameObject.GetHashCode());
                    }
                    Object.Destroy(_prefab.gameObject);
                }
                foreach (var root in _roots)
                {
                    if (root)
                    {
                        Object.Destroy(root.gameObject);
                    }
                }
                _roots.Clear();
            }
            yield return null;
            if (_scene.IsValid() && _scene.isLoaded)
            {
                yield return SceneManager.UnloadSceneAsync(_scene);
            }
            _hosts.ReleaseOwnedIdleHosts();
            // 让 Destroy 在下一用例注册 LateUpdate 之前完成。
            yield return null;
            new CoreClassPoolScope().Restore(new Module[] { _module });
        }

        [UnityTest]
        public IEnumerator TwoConfirmationsKeepIndependentAnswersAndRestoreNavigationWithinTheirRoot()
        {
            var other = CreateRoot();
            var unrelated = AddButton(other.transform, "Other");
            var first = Confirm();
            var lower = Focused();
            var system = EventSystem.current;
            Assert.That(system.currentSelectedGameObject, Is.SameAs(Cancel(lower).gameObject));
            system.SetSelectedGameObject(Ok(lower).gameObject);
            var second = Confirm();
            var upper = Focused();
            Assert.That(upper, Is.Not.SameAs(lower));
            Assert.That(upper.EffectiveSettings.instanceMode, Is.EqualTo(PanelInstanceMode.Multiple));
            Assert.That(lower.IsInputBlocked, Is.True);
            Assert.That(lower.IsVisible, Is.True);
            Assert.That(unrelated.IsInteractable(), Is.True);
            Assert.That(system.currentSelectedGameObject, Is.SameAs(Cancel(upper).gameObject));
            Ok(lower).onClick.Invoke();
            Assert.That(first.IsDone, Is.False);
            var observed = second.AsTask();
            ExecuteEvents.Execute(system.currentSelectedGameObject, new BaseEventData(system), ExecuteEvents.cancelHandler);
            Assert.That(second.Result, Is.EqualTo(DialogResult.Canceled));
            Assert.That(observed.IsCompleted, Is.True);
            Assert.That(observed.Result, Is.SameAs(second));
            Assert.That(first.IsDone, Is.False);
            Assert.That(system.currentSelectedGameObject, Is.SameAs(Ok(lower).gameObject));
            ExecuteEvents.Execute(system.currentSelectedGameObject, new BaseEventData(system), ExecuteEvents.submitHandler);
            Assert.That(first.IsDone, Is.True);
            yield return first;
            Assert.That(first.Result, Is.EqualTo(DialogResult.Confirmed));
            Assert.That(_module.GetViews<DialogPanel>(), Is.Empty);
        }

        [Test]
        public void SingleConflictCannotReplaceMultipleOrStealItsAnswer()
        {
            var original = Confirm();
            var panel = Focused();
            var single = new PanelOverrides { InstanceMode = PanelInstanceMode.Single };
            var failure = Assert.Throws<InvalidOperationException>(() =>
                _module.OpenPanel(_prefab, default(DialogPanel.Content), _root, single));
            StringAssert.Contains("Single/Multiple", failure.Message);
            Assert.That(original.IsDone, Is.False);
            Assert.That(Focused(), Is.SameAs(panel));
            Cancel(panel).onClick.Invoke();
            Assert.That(original.Result, Is.EqualTo(DialogResult.Canceled));
        }

        [UnityTest]
        public IEnumerator FirstSelectionSurvivesReentryAndDeferredCallbackOpensAnotherDialog()
        {
            var first = Confirm();
            var panel = Focused();
            var ok = Ok(panel);
            var cancel = Cancel(panel);
            int notifications = 0;
            DialogRequest next = null;
            first.AddCompleteEvent(done =>
            {
                notifications++;
                next = DialogPanel.Message(_module, _prefab, "Notice", done.Result.ToString());
            });
            panel.ViewRemoved += () => cancel.onClick.Invoke();
            ok.onClick.Invoke();
            cancel.onClick.Invoke();
            ok.onClick.Invoke();
            Assert.That(first.Result, Is.EqualTo(DialogResult.Confirmed));
            Assert.That(notifications, Is.Zero);
            yield return Await(() => next != null);
            Assert.That(next.IsDone, Is.False);
            Assert.That(Label(Focused(), "messageText").text, Is.EqualTo("Confirmed"));
            next.Handle.TryClose();
            yield return null;
            Assert.That(next.Result, Is.EqualTo(DialogResult.Dismissed));
            Assert.That(notifications, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator ExternalCloseMayReusePhysicalPanelInBroadcastBeforeOldCallbackResumes()
        {
            var sprite = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 1, 1), Vector2.zero);
            var first = DialogPanel.Confirm(_module, _prefab, "Delete", "Old", "Yes", "No", sprite);
            var panel = Focused();
            Assert.That(Label(panel, "titleText").text, Is.EqualTo("Delete"));
            Assert.That(Label(panel, "confirmText").text, Is.EqualTo("Yes"));
            Assert.That(panel.transform.Find("Icon").GetComponent<Image>().sprite, Is.SameAs(sprite));
            var oldHandle = first.Handle;
            DialogRequest next = null;
            int notifications = 0;
            first.AddCompleteEvent(_ => notifications++);
            var subscription = EventBus.Default.Register<View>(CoreEvents.ViewRemoved, removed =>
            {
                if (ReferenceEquals(removed, panel))
                {
                    next = DialogPanel.Message(_module, _prefab, "New", "Second");
                }
            });
            try
            {
                panel.Close();
            }
            finally
            {
                subscription.Unregister();
                Object.Destroy(sprite);
            }

            Assert.That(first.Result, Is.EqualTo(DialogResult.Dismissed));
            Assert.That(notifications, Is.Zero);
            Assert.That(Focused(), Is.SameAs(panel));
            Assert.That(oldHandle.TryClose(), Is.False);
            Assert.That(next.Handle.IsValid, Is.True);
            Assert.That(Label(panel, "titleText").text, Is.EqualTo("New"));
            Assert.That(Label(panel, "confirmText").text, Is.EqualTo("OK"));
            Assert.That(Cancel(panel).gameObject.activeSelf, Is.False);
            Assert.That(panel.transform.Find("Icon").gameObject.activeSelf, Is.False);
            var system = EventSystem.current;
            Assert.That(system.currentSelectedGameObject, Is.SameAs(Ok(panel).gameObject));
            ExecuteEvents.Execute(system.currentSelectedGameObject, new BaseEventData(system), ExecuteEvents.cancelHandler);
            Assert.That(next.Result, Is.EqualTo(DialogResult.Dismissed));
            yield return Await(() => notifications > 0);
            Assert.That(notifications, Is.EqualTo(1));
        }

        [Test]
        public void CancelDispatchCannotAnswerADifferentRequestOnTheSamePhysicalButton()
        {
            // 先于 Dialog 自有处理器接收导航取消，在同一次 ExecuteEvents 派发中复用按钮。
            Cancel(_prefab).gameObject.AddComponent<EventTrigger>();
            var first = Confirm();
            var original = Focused();
            var button = Cancel(original);
            var trigger = button.GetComponent<EventTrigger>();
            var entry = new EventTrigger.Entry { eventID = EventTriggerType.Cancel };
            DialogRequest next = null;
            DialogPanel reopened = null;
            entry.callback.AddListener(_ =>
            {
                if (next == null && first.Handle.TryClose())
                {
                    next = Confirm();
                    reopened = Focused();
                }
            });
            trigger.triggers.Add(entry);

            var system = EventSystem.current;
            ExecuteEvents.Execute(button.gameObject, new BaseEventData(system), ExecuteEvents.cancelHandler);
            Assert.That(first.Result, Is.EqualTo(DialogResult.Dismissed));
            Assert.That(reopened, Is.SameAs(original));
            Assert.That(Cancel(reopened), Is.SameAs(button));
            Assert.That(next.Result, Is.EqualTo(DialogResult.Pending));
            Assert.That(next.Handle.IsValid, Is.True);
            Assert.That(Focused(), Is.SameAs(reopened));

            trigger.triggers.Remove(entry);
            _root.gameObject.SetActive(false);
            _root.gameObject.SetActive(true);
            ExecuteEvents.Execute(button.gameObject, new BaseEventData(system), ExecuteEvents.cancelHandler);
            Assert.That(next.Result, Is.EqualTo(DialogResult.Canceled));
        }

        [Test]
        public void PointerUpReopenCannotConfirmTheNextDialog()
        {
            var first = Confirm();
            var target = Ok(Focused()).gameObject;
            DialogRequest next = null;
            var entry = new EventTrigger.Entry { eventID = EventTriggerType.PointerUp };
            entry.callback.AddListener(_ =>
            {
                if (first.Handle.TryClose())
                {
                    next = Confirm();
                }
            });
            target.AddComponent<EventTrigger>().triggers.Add(entry);

            // Input System 在派发 PointerUp 前已判定此次点击，随后仍会向原目标派发 PointerClick。
            var pointer = new PointerEventData(EventSystem.current)
            {
                button = PointerEventData.InputButton.Left,
                pointerPress = target,
                pointerClick = target,
                eligibleForClick = true
            };
            ExecuteEvents.Execute(pointer.pointerPress, pointer, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(pointer.pointerClick, pointer, ExecuteEvents.pointerClickHandler);
            AssertFreshConfirmation(first, next);
        }

        [Test]
        public void SubmitReopenCannotConfirmTheNextDialog()
        {
            // 在模板上让 EventTrigger 先于 Button 接收同一次 Submit。
            var host = Ok(_prefab).gameObject;
            Object.DestroyImmediate(Ok(_prefab));
            host.AddComponent<EventTrigger>();
            var button = host.AddComponent<Button>();
            button.targetGraphic = host.GetComponent<Image>();
            Bind(_prefab, "confirmButton", button);
            var first = Confirm();
            var target = Ok(Focused()).gameObject;
            DialogRequest next = null;
            var entry = new EventTrigger.Entry { eventID = EventTriggerType.Submit };
            entry.callback.AddListener(_ =>
            {
                if (first.Handle.TryClose())
                {
                    next = Confirm();
                }
            });
            target.GetComponent<EventTrigger>().triggers.Add(entry);
            var system = EventSystem.current;
            system.SetSelectedGameObject(target);
            ExecuteEvents.Execute(target, new BaseEventData(system), ExecuteEvents.submitHandler);
            AssertFreshConfirmation(first, next);
        }

        private void AssertFreshConfirmation(DialogRequest first, DialogRequest next)
        {
            Assert.That(first.Result, Is.EqualTo(DialogResult.Dismissed));
            Assert.That(next, Is.Not.Null);
            Assert.That(next.Result, Is.EqualTo(DialogResult.Pending));
            Assert.That(next.Handle.IsValid, Is.True);
            ExecuteEvents.Execute(Ok(Focused()).gameObject, new BaseEventData(EventSystem.current),
                ExecuteEvents.submitHandler);
            Assert.That(next.Result, Is.EqualTo(DialogResult.Confirmed));
        }

        [Test]
        public void HidingCoverAndTemporaryRootDeactivationKeepOriginalHandle()
        {
            var first = Confirm();
            var lower = Focused();
            var handle = first.Handle;
            lower.Hide();
            Ok(lower).onClick.Invoke();
            lower.Show();
            var second = Confirm();
            Focused().UpdateDisplay(new PanelOverrides { CoversRoot = true });
            Assert.That(lower.IsVisible, Is.False);
            Assert.That(second.Handle.TryClose(), Is.True);
            _root.gameObject.SetActive(false);
            Ok(lower).onClick.Invoke();
            _root.gameObject.SetActive(true);
            Assert.That(handle.IsValid, Is.True);
            Assert.That(first.IsDone, Is.False);
            Ok(lower).onClick.Invoke();
            Assert.That(first.Result, Is.EqualTo(DialogResult.Confirmed));
        }

        [Test]
        public void CleanupFailureBelongsOnlyToTheInitiatingClose()
        {
            var failure = new InvalidOperationException("Removal observer failed");
            var active = Confirm();
            var panel = Focused();
            panel.ViewRemoved += () => throw failure;
            Ok(panel).onClick.Invoke();
            Assert.That(active.Result, Is.EqualTo(DialogResult.Failed));
            Assert.That(active.Exception, Is.SameAs(failure));

            var external = Confirm();
            Focused().ViewRemoved += () => throw failure;
            Assert.That(Assert.Throws<InvalidOperationException>(() => external.Handle.TryClose()), Is.SameAs(failure));
            Assert.That(external.Result, Is.EqualTo(DialogResult.Dismissed));
            Assert.That(external.Exception, Is.Null);

            var exiting = Confirm();
            Focused().ViewRemoved += () => throw failure;
            var thrown = Assert.Throws<AggregateException>(() => _module.Close());
            CollectionAssert.Contains(thrown.Flatten().InnerExceptions, failure);
            Assert.That(exiting.Result, Is.EqualTo(DialogResult.Invalidated));
            Assert.That(exiting.Exception, Is.Null);
        }

        [UnityTest]
        public IEnumerator BrokenCanvasDestroyedRootAndSceneUnloadDismissWithoutInventingAnExitReason()
        {
            var damaged = Confirm();
            var panel = Focused();
            Object.DestroyImmediate(panel.GetComponent<GraphicRaycaster>());
            Object.DestroyImmediate(panel.Canvas);
            yield return Await(() => damaged.IsDone, "Canvas 损坏");
            Assert.That(damaged.Result, Is.EqualTo(DialogResult.Dismissed));

            var destroyed = Confirm();
            Object.Destroy(_root.gameObject);
            yield return Await(() => destroyed.IsDone, "根销毁");
            Assert.That(destroyed.Result, Is.EqualTo(DialogResult.Dismissed));
            Assert.Throws<InvalidOperationException>(() => Confirm());

            _scene = SceneManager.CreateScene("DialogExit");
            var transient = CreateRoot();
            SceneManager.MoveGameObjectToScene(transient.gameObject, _scene);
            var unloaded = DialogPanel.Message(_module, _prefab, "Temporary", "Scene", root: transient);
            yield return SceneManager.UnloadSceneAsync(_scene);
            yield return Await(() => unloaded.IsDone, "场景退出");
            Assert.That(unloaded.Result, Is.EqualTo(DialogResult.Dismissed));
            Assert.That(_module.GetViews<DialogPanel>(), Is.Empty);
        }

        [Test]
        public void MissingReferencesOrUnreachableFocusRejectOpeningAndLeaveNoSession()
        {
            // 每次打开都重新读取 Prefab，不能用上一轮的健康缓存掩盖配置错误。
            _module.BindPanelRules(new[] { new PanelRule(_prefab.gameObject, new PanelOverrides { CacheOnClose = false }) });
            Assert.That(Confirm().Handle.TryClose(), Is.True);
            var button = Ok(_prefab);
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            StringAssert.Contains("confirmButton", Assert.Throws<InvalidOperationException>(() => Confirm()).Message);
            button.navigation = Navigation.defaultNavigation;
            button.gameObject.SetActive(false);
            StringAssert.Contains("confirmButton", Assert.Throws<InvalidOperationException>(() => Confirm()).Message);
            button.gameObject.SetActive(true);
            Bind(_prefab, "messageText", null);
            var failure = Assert.Throws<InvalidOperationException>(() => Confirm());
            StringAssert.Contains("messageText", failure.Message);
            Assert.That(_module.GetViews<DialogPanel>(), Is.Empty);
        }

        [TestCase("titleText")]
        [TestCase("messageText")]
        public void MessageRejectsTextHiddenWithTheCancelButton(string field)
        {
            Label(_prefab, field).transform.SetParent(Cancel(_prefab).transform, false);
            var error = Assert.Throws<InvalidOperationException>(() =>
                DialogPanel.Message(_module, _prefab, "Title", "Body"));
            StringAssert.Contains(field, error.Message);
            Assert.That(_module.GetViews<DialogPanel>(), Is.Empty);
        }

        [Test]
        public void NavigationRespectsTheTemplateCanvasGroupChain()
        {
            _module.BindPanelRules(new[] { new PanelRule(_prefab.gameObject, new PanelOverrides { CacheOnClose = false }) });
            var actions = AddChild(_prefab.transform, "Actions");
            var group = actions.AddComponent<CanvasGroup>();
            group.interactable = false;
            Cancel(_prefab).transform.SetParent(actions.transform, false);
            Ok(_prefab).transform.SetParent(actions.transform, false);

            StringAssert.Contains("confirmButton", Assert.Throws<InvalidOperationException>(() => Confirm()).Message);
            Assert.That(_module.GetViews<DialogPanel>(), Is.Empty);
            group.enabled = false;
            Assert.That(Confirm().Handle.TryClose(), Is.True);
            group.enabled = true;
            var inner = AddChild(actions.transform, "Active controls");
            inner.AddComponent<CanvasGroup>().ignoreParentGroups = true;
            Cancel(_prefab).transform.SetParent(inner.transform, false);
            Ok(_prefab).transform.SetParent(inner.transform, false);
            var request = Confirm();
            Assert.That(Cancel(Focused()).IsInteractable(), Is.True);
            Assert.That(EventSystem.current.currentSelectedGameObject, Is.SameAs(Cancel(Focused()).gameObject));
            Assert.That(request.Handle.TryClose(), Is.True);
        }

        [UnityTest]
        public IEnumerator SourceDisposalFailureRetiresOnlyItsOwnCommittedDialog()
        {
            var previous = CoreResourceAccess.Provider;
            var provider = new DialogProvider(_prefab.gameObject);
            CoreResourceAccess.Bind(provider);
            try
            {
                var original = Confirm();
                var lower = Focused();
                var cleanupError = new InvalidOperationException("Dialog instance cleanup");
                for (int attempt = 1; attempt <= 2; attempt++)
                {
                    provider.SourceError = new InvalidOperationException("Dialog source release");
                    provider.ReturnError = attempt == 2 ? cleanupError : null;
                    var failed = DialogPanel.ConfirmAsync(_module, "Dialog", "Delete", "Pending");
                    int callbacks = 0;
                    failed.AddCompleteEvent(_ => callbacks++);
                    yield return Await(() => callbacks > 0);
                    Assert.That(failed.Result, Is.EqualTo(DialogResult.Failed));
                    Assert.That(failed.Exception, Is.SameAs(provider.SourceError));
                    Assert.That(failed.Handle.IsValid, Is.False);
                    Assert.That(_module.GetViews<DialogPanel>(), Is.EqualTo(new[] { lower }));
                    Assert.That(original.Handle.IsValid, Is.True);
                    Assert.That(Focused(), Is.SameAs(lower));
                    Assert.That(lower.IsInputBlocked, Is.False);
                    Assert.That(provider.ReturnedInstances, Is.EqualTo(attempt));
                    Assert.That(provider.PendingDisposals, Is.EqualTo(attempt));
                    Assert.That(failed.Exception.Data["YLFramework.Core.CleanupException"], Is.SameAs(provider.ReturnError));
                    Assert.That(callbacks, Is.EqualTo(1));
                }
                Assert.That(original.Handle.TryClose(), Is.True);
                Assert.That(_module.GetViews<DialogPanel>(), Is.Empty);
            }
            finally
            {
                provider.ReturnError = null;
                if (CoreResourceAccess.Unbind(provider) && previous != null)
                {
                    CoreResourceAccess.Bind(previous);
                }
            }
        }

        [UnityTest]
        public IEnumerator NamedOpenTransfersOnlyAfterCommitAndRollsBackFailedInitialization()
        {
            var previous = CoreResourceAccess.Provider;
            var provider = new DialogProvider(_prefab.gameObject);
            CoreResourceAccess.Bind(provider);
            var previousProbe = YLCoreSmokeView.LoadingProbe;
            try
            {
                var opened = DialogPanel.MessageAsync(_module, "Dialog", "Notice", "Loaded");
                Assert.That(opened.Handle.IsValid, Is.False);
                yield return Await(() => opened.Handle.IsValid);
                opened.Abort();
                Assert.That(opened.IsDone, Is.False);
                Ok(Focused()).onClick.Invoke();
                Assert.That(opened.Result, Is.EqualTo(DialogResult.Confirmed));

                // 根已执行 OnOpen，子 View 初始化抛错。根收到 OnRemove 时仍不能发布 Dismissed。
                AddChild(_prefab.transform, "Failure").AddComponent<YLCoreSmokeView>();
                var failure = new InvalidOperationException("Dialog child initialization");
                YLCoreSmokeView.LoadingProbe = _ => throw failure;
                var rollback = DialogPanel.ConfirmAsync(_module, "Dialog", "Delete", "Pending");
                int callbacks = 0;
                rollback.AddCompleteEvent(_ => callbacks++);
                yield return Await(() => callbacks > 0);
                Assert.That(rollback.Result, Is.EqualTo(DialogResult.Failed));
                Assert.That(rollback.Exception, Is.SameAs(failure));
                Assert.That(callbacks, Is.EqualTo(1));
                Assert.That(_module.GetViews<DialogPanel>(), Is.Empty);
                Assert.That(provider.PendingDisposals, Is.EqualTo(2));
            }
            finally
            {
                YLCoreSmokeView.LoadingProbe = previousProbe;
                if (CoreResourceAccess.Unbind(provider) && previous != null)
                {
                    CoreResourceAccess.Bind(previous);
                }
            }
        }

        [UnityTest]
        public IEnumerator AbortAndModuleExitEndPendingLoadsWithoutUserAnswers()
        {
            var previous = CoreResourceAccess.Provider;
            var provider = new DialogProvider(_prefab.gameObject) { Hold = true };
            CoreResourceAccess.Bind(provider);
            try
            {
                var canceled = DialogPanel.ConfirmAsync(_module, "Dialog", "Cancel", "Loading");
                yield return Await(() => provider.Loads == 1);
                canceled.Abort();
                yield return Await(() => canceled.IsDone);
                Assert.That(canceled.Result, Is.EqualTo(DialogResult.OpenCanceled));
                Assert.That(canceled.Exception, Is.TypeOf<OperationCanceledException>());
                Assert.That(provider.PendingDisposals, Is.EqualTo(1));
                var exiting = DialogPanel.ConfirmAsync(_module, "Dialog", "Exit", "Loading");
                yield return Await(() => provider.Loads == 2);
                _module.Close();
                yield return Await(() => exiting.IsDone);
                Assert.That(exiting.Result, Is.EqualTo(DialogResult.Invalidated));
                Assert.That(provider.PendingDisposals, Is.EqualTo(2));
                Assert.That((IEnumerable)typeof(Module).GetField("PendingViews", Fields).GetValue(_module), Is.Empty);
            }
            finally
            {
                if (CoreResourceAccess.Unbind(provider) && previous != null)
                {
                    CoreResourceAccess.Bind(previous);
                }
            }
        }

        private DialogRequest Confirm() => DialogPanel.Confirm(_module, _prefab, "Delete", "Item");

        private DialogPanel Focused() => (DialogPanel)PanelManager.GetFocusedPanel(_root);

        private static Button Ok(DialogPanel panel) => Read<Button>(panel, "confirmButton");
        private static Button Cancel(DialogPanel panel) => Read<Button>(panel, "cancelButton");
        private static Text Label(DialogPanel panel, string field) => Read<Text>(panel, field);

        private static T Read<T>(DialogPanel panel, string field) =>
            (T)typeof(DialogPanel).GetField(field, Fields).GetValue(panel);

        private static void Bind(DialogPanel panel, string field, Component value) =>
            typeof(DialogPanel).GetField(field, Fields).SetValue(panel, value);

        private UIRootContext CreateRoot()
        {
            var host = new GameObject("Dialog Root", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
            host.SetActive(false);
            host.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            var root = CorePanelTestRoots.Create(host);
            _roots.Add(root);
            return root;
        }

        private static DialogPanel CreatePrefab()
        {
            var host = new GameObject("Dialog", typeof(RectTransform));
            host.SetActive(false);
            var panel = host.AddComponent<DialogPanel>();
            var settings = PanelConfig.Default;
            settings.modal = true;
            typeof(PanelBase).GetField("settings", Fields).SetValue(panel, settings);
            Bind(panel, "titleText", AddChild(host.transform, "Title").AddComponent<Text>());
            Bind(panel, "messageText", AddChild(host.transform, "Message").AddComponent<Text>());
            Bind(panel, "icon", AddChild(host.transform, "Icon").AddComponent<Image>());
            var cancel = AddButton(host.transform, "Cancel");
            var ok = AddButton(host.transform, "Confirm");
            Bind(panel, "confirmButton", ok);
            Bind(panel, "cancelButton", cancel);
            Bind(panel, "confirmText", ok.GetComponentInChildren<Text>(true));
            Bind(panel, "cancelText", cancel.GetComponentInChildren<Text>(true));
            Label(panel, "confirmText").text = "OK";
            Label(panel, "cancelText").text = "Cancel";
            return panel;
        }

        private static Button AddButton(Transform parent, string name)
        {
            var child = AddChild(parent, name);
            var image = child.AddComponent<Image>();
            var button = child.AddComponent<Button>();
            button.targetGraphic = image;
            AddChild(child.transform, "Label").AddComponent<Text>();
            return button;
        }

        private static GameObject AddChild(Transform parent, string name)
        {
            var child = new GameObject(name, typeof(RectTransform));
            child.transform.SetParent(parent, false);
            return child;
        }

        private static IEnumerator Await(Func<bool> completed, string stage = "等待请求")
        {
            float deadline = Time.realtimeSinceStartup + 10;
            while (!completed() && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }
            Assert.That(completed(), Is.True, $"Dialog 在{stage}时超时。");
        }

        private sealed class DialogProvider : ICoreResourceProvider
        {
            private readonly GameObject _prefab;
            internal bool Hold;
            internal int Loads;
            internal int PendingDisposals;
            internal int ReturnedInstances;
            internal Exception SourceError;
            internal Exception ReturnError;

            internal DialogProvider(GameObject prefab) => _prefab = prefab;

            public CoreResourceRequest<CorePrefabLease> AcquirePrefabAsync(string projectId, string address)
            {
                Loads++;
                return new Load(this);
            }

            public CorePrefabLease AcquirePrefab(string projectId, string address) => throw new NotSupportedException();

            public CoreResourceRequest<string> ReadTextAsync(string projectId, string address) =>
                throw new NotSupportedException();

            public CoreResourceRequest<CoreSceneResult> LoadSceneAsync(string projectId, string address, LoadSceneMode mode) =>
                throw new NotSupportedException();

            private sealed class Load : CoreResourceRequest<CorePrefabLease>
            {
                private readonly DialogProvider _owner;
                private bool _isDisposed;
                private bool _hasTaken;
                private Action<CoreResourceRequest<CorePrefabLease>> _completed;
                private CoreResourceStatus _status;

                internal Load(DialogProvider owner)
                {
                    _owner = owner;
                    _status = owner.Hold ? CoreResourceStatus.Pending : CoreResourceStatus.Succeeded;
                }

                public override CoreResourceStatus Status => _status;

                public override float Progress => _owner.Hold ? 0 : 1;
                public override CoreResourceException Error => null;
                public override bool IsDisposed => _isDisposed;

                public override event Action<CoreResourceRequest<CorePrefabLease>> Completed
                {
                    add
                    {
                        if (_isDisposed)
                        {
                            throw new ObjectDisposedException(nameof(Load));
                        }
                        if (_status == CoreResourceStatus.Pending)
                        {
                            _completed += value;
                        }
                        else
                        {
                            value?.Invoke(this);
                        }
                    }
                    remove => _completed -= value;
                }

                public override CorePrefabLease TakeResult()
                {
                    if (_isDisposed || _hasTaken || _status != CoreResourceStatus.Succeeded)
                    {
                        throw new InvalidOperationException("Dialog 测试资源尚未就绪或已释放。");
                    }
                    _hasTaken = true;
                    return new Template(_owner);
                }

                public override void Cancel()
                {
                    if (!_isDisposed && _status == CoreResourceStatus.Pending)
                    {
                        _status = CoreResourceStatus.Canceled;
                        _completed?.Invoke(this);
                    }
                }

                public override void Dispose()
                {
                    if (!_isDisposed)
                    {
                        _isDisposed = true;
                        _completed = null;
                        _owner.PendingDisposals++;
                    }
                }
            }

            private sealed class Template : CorePrefabLease
            {
                private readonly DialogProvider _owner;
                private GameObject _prefab;

                internal Template(DialogProvider owner)
                {
                    _owner = owner;
                    _prefab = owner._prefab;
                }

                public override GameObject Prefab => _prefab;
                public override bool IsValid => _prefab;

                public override void Dispose()
                {
                    _prefab = null;
                    if (_owner.SourceError != null)
                    {
                        throw _owner.SourceError;
                    }
                }

                public override CoreInstanceLease Rent(Transform parent, Scene scene)
                {
                    var instance = Object.Instantiate(_prefab, parent);
                    RecordTemplate(instance);
                    instance.SetActive(true);
                    return new Rental(_owner, instance);
                }
            }

            private sealed class Rental : CoreInstanceLease
            {
                private readonly DialogProvider _owner;
                private GameObject _instance;

                internal Rental(DialogProvider owner, GameObject instance)
                {
                    _owner = owner;
                    _instance = instance;
                }

                public override GameObject Instance => _instance;
                public override bool IsValid => _instance;
                public override void Discard() => Return();

                public override void Return()
                {
                    if (_instance)
                    {
                        _instance.SetActive(false);
                        Object.Destroy(_instance);
                        _instance = null;
                        _owner.ReturnedInstances++;
                        if (_owner.ReturnError != null)
                        {
                            throw _owner.ReturnError;
                        }
                    }
                }
            }
        }
    }
}
