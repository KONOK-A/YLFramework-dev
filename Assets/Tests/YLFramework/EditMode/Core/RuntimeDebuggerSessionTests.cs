using System.Collections;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using YLFramework.Diagnostics;
using YLFramework.Logging;

namespace YLFramework.Core.Tests
{
    [Category("YL.Special.CoreSession")]
    public sealed class RuntimeDebuggerSessionTests
    {
        [UnityTearDown]
        public IEnumerator ExitOwnedPlay()
        {
            if (EditorApplication.isPlaying)
            {
                yield return new ExitPlayMode();
            }
        }

        [UnityTest]
        public IEnumerator TwoPlaysWithoutDomainReloadDoNotShareSubscriptionsOrVisibility()
        {
            Assert.That(EditorSettings.enterPlayModeOptionsEnabled &&
                (EditorSettings.enterPlayModeOptions & EnterPlayModeOptions.DisableDomainReload) != 0, Is.True);
            Assert.That(RuntimeDebugger.TryEnable(out var outsidePlay), Is.False);
            Assert.That(outsidePlay, Is.Null);
            RuntimeDebugger previous = null;
            LogHistory previousHistory = null;
            for (int i = 0; i < 2; i++)
            {
                yield return new EnterPlayMode(false);
                Assert.That(RuntimeDebugger.IsEnabled || RuntimeDebugger.IsVisible, Is.False);
                Assert.That(LoggerManager.TryEnable(out var session), Is.True);
                Assert.That(RuntimeDebugger.TryEnable(out var debugger), Is.True);
                previous?.Disable();
                Assert.That(RuntimeDebugger.IsEnabled, Is.True);
                var history = debugger.Window.History;
                Assert.That(history, Is.Not.SameAs(previousHistory));
                Assert.That(history.Read().Entries, Is.Empty);
                session.LogFormat(LogType.Log, null, "session-{0}", i);
                Assert.That(history.Read().Entries.Count, Is.EqualTo(1));
                debugger.Show();
                Assert.That(debugger.Window.UIView, Is.Null);
                debugger.Window.CaptureUI();
                Assert.That(debugger.Window.UIView, Is.Not.Null);
                previous = debugger;
                previousHistory = history;
                yield return new ExitPlayMode();
                Assert.That(RuntimeDebugger.IsEnabled || RuntimeDebugger.IsVisible, Is.False);
                Assert.That(history.Read().Entries, Is.Empty);
                Assert.That(session.IsDisposed, Is.True);
            }
        }
    }
}
