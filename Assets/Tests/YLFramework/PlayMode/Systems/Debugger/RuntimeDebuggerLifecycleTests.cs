#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using YLFramework.Diagnostics;
using YLFramework.Logging;
using YLFramework.Resource;
using Object = UnityEngine.Object;

namespace YLFramework.Tests.Diagnostics
{
    public sealed class RuntimeDebuggerLifecycleTests
    {
        private RuntimeDebugger _debugger;
        private LoggerSession _logger;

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
