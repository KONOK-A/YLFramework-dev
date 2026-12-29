#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;
using YLFramework.Core;
using YLFramework.Core.Tests;
using YLFramework.Diagnostics;
using YLFramework.Events;
using YLFramework.Logging;
using YLFramework.Resource;
using Object = UnityEngine.Object;

namespace YLFramework.Tests.Diagnostics
{
    public sealed class RuntimeDebuggerLifecycleTests
    {
        private RuntimeDebugger _debugger;
        private LoggerSession _logger;

        private sealed class DiagnosticModule : Module
        {
        }

        private static class OtherScreen
        {
            internal sealed class DiagnosticModule : Module
            {
            }
        }

        [UnityTearDown]
        public IEnumerator Release()
        {
            _debugger?.Disable();
            LoggerManager.Disable(_logger);
            yield return null;
        }

        [UnityTest]
        public IEnumerator QueriesArePassiveAndTheHostSurvivesSceneChangesWithoutStartingOtherSystems()
        {
            Assert.That(RuntimeDebugger.IsEnabled || RuntimeDebugger.IsVisible, Is.False);
            Assert.That(Object.FindFirstObjectByType<DebuggerWindow>(FindObjectsInactive.Include), Is.Null);
            var previous = SceneManager.GetActiveScene();
            var scene = SceneManager.CreateScene("DebuggerOwnedScene");
            SceneManager.SetActiveScene(scene);
            try
            {
                Assert.That(RuntimeDebugger.TryEnable(out _debugger), Is.True);
                Assert.That(RuntimeDebugger.IsVisible, Is.False);
                Assert.That(RuntimeDebugger.TryEnable(out var duplicate), Is.False);
                Assert.That(duplicate, Is.Null);
                _debugger.Show();
                Assert.That(RuntimeDebugger.IsVisible, Is.True);
                Assert.That(_debugger.Window.History, Is.Null);
                var window = _debugger.Window;
                Assert.That(window.UIView, Is.Null);
                var hosts = Object.FindObjectsByType<YLFrameworkRoot>(FindObjectsInactive.Include, FindObjectsSortMode.None);
                var system = EventSystem.current;
                Assert.That(Object.FindFirstObjectByType<UIRootContext>(FindObjectsInactive.Include), Is.Null);
                window.CaptureUI();
                Assert.That(window.UIView.RootCount, Is.Zero);
                Assert.That(window.UIView.PanelCount, Is.Zero);
                Assert.That(Object.FindFirstObjectByType<UIRootContext>(FindObjectsInactive.Include), Is.Null);
                Assert.That(Object.FindObjectsByType<YLFrameworkRoot>(FindObjectsInactive.Include,
                    FindObjectsSortMode.None), Is.EquivalentTo(hosts));
                Assert.That(EventSystem.current, Is.SameAs(system));
                Assert.That(LoggerManager.Current, Is.Null);
                Assert.That(ResourceSystem.Current, Is.Null);
            }
            finally
            {
                SceneManager.SetActiveScene(previous);
            }

            yield return SceneManager.UnloadSceneAsync(scene);
            Assert.That(RuntimeDebugger.IsVisible, Is.True);
            var old = _debugger;
            old.Hide();
            Assert.That(RuntimeDebugger.IsVisible, Is.False);
            old.Toggle();
            Assert.That(RuntimeDebugger.IsVisible, Is.True);
            old.Disable();
            Assert.That(RuntimeDebugger.TryEnable(out _debugger), Is.True);
            old.Show();
            old.Toggle();
            old.Disable();
            Assert.That(RuntimeDebugger.IsVisible, Is.False);
            Assert.That(RuntimeDebugger.IsEnabled, Is.True);
            _debugger.Window.gameObject.SetActive(false);
            Assert.That(RuntimeDebugger.IsEnabled, Is.False);
            yield return null;
            Assert.That(Object.FindFirstObjectByType<DebuggerWindow>(FindObjectsInactive.Include), Is.Null);
        }

        [UnityTest]
        public IEnumerator ManualUISnapshotSeparatesRootsAndSurvivesTheirDestruction()
        {
            Assert.That(RuntimeDebugger.TryEnable(out _debugger), Is.True);
            _debugger.Show();
            var window = _debugger.Window;
            var owner = new DiagnosticModule();
            var otherOwner = new OtherScreen.DiagnosticModule();
            var first = CreateRoot();
            var second = CreateRoot();
            var template = new GameObject("Private template", typeof(RectTransform));
            template.SetActive(false);
            try
            {
                var start = ModuleManager.StartUpModule(owner);
                yield return start;
                Assert.That(start.Exception, Is.Null);
                var prefab = template.AddComponent<YLCoreSmokePanel>();
                var multiple = new PanelOverrides { InstanceMode = PanelInstanceMode.Multiple, CacheOnClose = false };
                var top = owner.OpenPanel(prefab, 1, first, multiple);
                var hidden = owner.OpenPanel(prefab, 2, first, multiple);
                hidden.Hide();
                var otherStart = ModuleManager.StartUpModule(otherOwner);
                yield return otherStart;
                Assert.That(otherStart.Exception, Is.Null);
                var suspended = otherOwner.OpenPanel(prefab, 3, second, multiple);
                second.gameObject.SetActive(false);
                multiple.Modal = true;
                multiple.ParticipatesInTop = false;
                multiple.Layer = 1;
                multiple.Priority = 27;
                var modal = owner.OpenPanel(prefab, 4, first, multiple);
                var handle = modal.CaptureHandle();
                var selection = new GameObject("Private selection", typeof(RectTransform), typeof(Button));
                selection.transform.SetParent(modal.transform, false);
                var system = EventSystem.current;
                system.SetSelectedGameObject(selection);
                var before = new List<PanelBase>();
                PanelManager.GetAllPanels(first, before);
                EventBus.Default.Send(YLCoreSmokePanel.ProbeEvent);
                Assert.That(modal.EventCount, Is.EqualTo(1));
                Assert.That(window.UIView, Is.Null);
                window.CaptureUI();
                var snapshot = window.UIView;
                Assert.That(snapshot.RootCount, Is.EqualTo(2));
                Assert.That(snapshot.PanelCount, Is.EqualTo(4));
                Assert.That(snapshot.Selection, Does.Contain($"#{selection.GetInstanceID()}").And.Contain($"#{modal.Id}"));
                var active = snapshot.Rows.Single(row => row.Title.StartsWith($"根 #{first.GetInstanceID()} "));
                Assert.That(active.Details, Does.Contain($"Top #{top.Id}").And.Contain($"最高模态 #{modal.Id}")
                    .And.Contain($"焦点候选 #{modal.Id}"));
                var inactive = snapshot.Rows.Single(row => row.Title.StartsWith($"根 #{second.GetInstanceID()} "));
                Assert.That(inactive.Title, Does.Contain("停用").And.Contain("1 个窗口"));
                Assert.That(inactive.Details, Does.Contain("Canvas 停用").And.Contain("Top 无"));
                string Title(PanelBase panel) =>
                    snapshot.Rows.Single(row => row.Title.StartsWith($"窗口 #{panel.Id} ")).Title;
                Assert.That(Title(top), Does.Contain("输入受阻").And.Contain("未知"));
                Assert.That(Title(hidden), Does.Contain("不可见"));
                var suspendedTitle = Title(suspended);
                Assert.That(suspendedTitle, Does.Contain("不可见"));
                var suspendedDetails = snapshot.Rows.Single(row => row.Title == suspendedTitle).Details;
                Assert.That(suspendedDetails, Does.Contain($"Module {otherOwner.ModuleName}").And.Not.Contain(owner.ModuleName));
                var modalTitle = Title(modal);
                Assert.That(modalTitle, Does.Contain("输入未受阻"));
                var details = snapshot.Rows.Single(row => row.Title == modalTitle).Details;
                Assert.That(details, Does.Contain(nameof(YLCoreSmokePanel)).And.Contain($"Module {owner.ModuleName}")
                    .And.Contain("层 1").And.Contain("优先级 27").And.Contain($"排序 {modal.SortingOrder}"));
                Assert.That(snapshot.Selection, Does.Not.Contain("Private"));
                Assert.That(snapshot.Rows.Any(row => row.Title.Contains("Private") || row.Details.Contains("Private")), Is.False);
                var after = new List<PanelBase>();
                PanelManager.GetAllPanels(first, after);
                Assert.That(after, Is.EquivalentTo(before));
                Assert.That(handle.IsValid && top.IsInputBlocked && !modal.IsInputBlocked, Is.True);
                Assert.That(EventSystem.current, Is.SameAs(system));
                Assert.That(system.currentSelectedGameObject, Is.SameAs(selection));
                EventBus.Default.Send(YLCoreSmokePanel.ProbeEvent);
                Assert.That(modal.EventCount, Is.EqualTo(2));
                _debugger.Hide();
            }
            finally
            {
                otherOwner.Close();
                owner.Close();
                Object.Destroy(template);
                Object.Destroy(first.gameObject);
                Object.Destroy(second.gameObject);
            }

            yield return null;
            var prior = window.UIView;
            window.CaptureUI();
            Assert.That(window.UIView, Is.SameAs(prior));
            _debugger.Show();
            Assert.That(window.UIView.PanelCount, Is.EqualTo(4));
            window.CaptureUI();
            Assert.That(window.UIView.Rows, Is.Empty);
            _debugger.Disable();
            Assert.That(window.UIView, Is.Null);
        }

        private static UIRootContext CreateRoot()
        {
            var host = new GameObject("Private root", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
            host.SetActive(false);
            host.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            return CorePanelTestRoots.Create(host);
        }

        [UnityTest]
        public IEnumerator LateLoggerReplacementAndHostDestructionReleaseOnlyOwnedState()
        {
            Assert.That(RuntimeDebugger.TryEnable(out _debugger), Is.True);
            EnableLogger();
            yield return null;
            _logger.LogFormat(LogType.Log, null, "first");
            var oldHistory = _debugger.Window.History;
            Assert.That(oldHistory.Read().Entries.Count, Is.EqualTo(1));
            Assert.That(LoggerManager.Disable(_logger), Is.True);
            EnableLogger();
            yield return null;
            _logger.LogFormat(LogType.Log, null, "second");
            Assert.That(oldHistory.Read().Entries, Is.Empty);
            var replacement = _debugger.Window.History;
            Assert.That(replacement.Read().Entries.Count, Is.EqualTo(1));
            Assert.That(replacement.Read().Entries[0].Message, Is.EqualTo("second"));
            Object.Destroy(_debugger.Window.gameObject);
            yield return null;
            Assert.That(RuntimeDebugger.IsEnabled, Is.False);
            Assert.That(replacement.Read().Entries, Is.Empty);
            Assert.That(Debug.unityLogger.logHandler, Is.SameAs(_logger));
            Assert.That(_logger.IsDisposed, Is.False);
        }

        [Test]
        public void ReentrantEnableDoesNotReceiveTheOldDelegateSnapshot()
        {
            EnableLogger();
            bool restarted = false;
            _logger.OnLogEvent += (_, text) =>
            {
                if (text == "old")
                {
                    _debugger.Disable();
                    restarted = RuntimeDebugger.TryEnable(out _debugger);
                }
            };
            Assert.That(RuntimeDebugger.TryEnable(out _debugger), Is.True);
            var old = _debugger.Window.History;
            _logger.LogFormat(LogType.Log, null, "old");
            Assert.That(restarted, Is.True);
            Assert.That(old.Read().Entries, Is.Empty);
            Assert.That(_debugger.Window.History.Read().Entries, Is.Empty);
            _logger.LogFormat(LogType.Warning, null, "new");
            Assert.That(_debugger.Window.History.Read().Entries.Count, Is.EqualTo(1));
            Assert.That(_logger.LastError, Is.Null);
            _debugger.Disable();
            Assert.That(LoggerManager.Current, Is.SameAs(_logger));
        }

        private void EnableLogger()
        {
            Assert.That(LoggerManager.TryEnable(out _logger, new LoggerOptions
            {
                ConsoleFilter = new Dictionary<LogType, bool>()
            }), Is.True);
        }
    }
}
#endif
