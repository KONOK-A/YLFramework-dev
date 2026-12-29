using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using YLFramework.Logging;

namespace YLFramework.Tests.Extensions.Domain
{
    public class LoggerLifecycleTests
    {
        private sealed class LaterHandler : ILogHandler
        {
            public void LogException(Exception error, UnityEngine.Object context)
            {
            }
            public void LogFormat(LogType type, UnityEngine.Object context, string format, params object[] args)
            {
            }
        }

        private sealed class ForwardingHandler : ILogHandler
        {
            private readonly ILogHandler _destination;
            internal readonly List<LogType> Kinds = new List<LogType>();
            internal Exception Exception;

            internal ForwardingHandler(ILogHandler destination) => _destination = destination;

            public void LogException(Exception error, UnityEngine.Object context)
            {
                Kinds.Add(LogType.Exception);
                Exception = error;
                _destination.LogException(error, context);
            }

            public void LogFormat(LogType type, UnityEngine.Object context, string format, params object[] args)
            {
                Kinds.Add(type);
                _destination.LogFormat(type, context, format, args);
            }
        }

        [UnityTearDown]
        public IEnumerator WaitForHostDestruction()
        {
            // Disable 同步释放会话，但 Unity 到帧末才销毁宿主。
            yield return null;
        }

        [Test]
        public void HiddenHistoryRetainsTheLast512EventsAndLeavesTheSessionRunning()
        {
            using var session = new LoggerSession(new LaterHandler(), new LoggerOptions());
            using (var history = new LogHistory(session))
            {
                for (int i = 1; i <= 513; i++)
                {
                    session.LogFormat(LogType.Log, null, "entry {0}", i);
                }

                var snapshot = history.Read();
                Assert.That(snapshot.Entries.Count, Is.EqualTo(512));
                Assert.That(snapshot.Entries[0].Message, Is.EqualTo("entry 2"));
                Assert.That(snapshot.Entries[511].Sequence, Is.EqualTo(513));
                Assert.That(snapshot.Evicted, Is.EqualTo(1));
                Assert.That(history.Read(), Is.SameAs(snapshot));
            }
            Assert.That(session.IsDisposed, Is.False);
            Assert.That(session.LastError, Is.Null);
        }

        [Test]
        public void DefaultIsPassiveAndLaterHandlerKeepsOwnershipOnClose()
        {
            var original = Debug.unityLogger.logHandler;
            LoggerSession owned = null;
            Assert.That(LoggerManager.IsEnabled, Is.False);
            Assert.That(Debug.unityLogger.logHandler, Is.SameAs(original));
            Assert.That(GameObject.Find("YLFramework.Logging.LoggerManager"), Is.Null);
            try
            {
                Assert.That(LoggerManager.TryEnable(out owned), Is.True);
                var session = owned;
                Assert.That(Debug.unityLogger.logHandler, Is.SameAs(session));
                Assert.That(LoggerManager.TryEnable(out var duplicate), Is.False);
                Assert.That(duplicate, Is.Null);
                Assert.That(LoggerManager.Disable(duplicate), Is.False);
                Assert.Throws<InvalidOperationException>(() => LoggerManager.Current.Dispose());
                Assert.That(session.IsDisposed, Is.False);
                Assert.That(session.LogFilePath, Is.Null);
                var later = new LaterHandler();
                Debug.unityLogger.logHandler = later;
                Assert.That(LoggerManager.Disable(owned), Is.True);
                Assert.That(Debug.unityLogger.logHandler, Is.SameAs(later));
                Assert.That(session.IsDisposed, Is.True);
                Assert.That(LoggerManager.IsEnabled, Is.False);
            }
            finally
            {
                LoggerManager.Disable(owned);
                Debug.unityLogger.logHandler = original;
            }
        }

        [Test]
        public void ClosingAStaleSessionCannotDisableItsReplacement()
        {
            Assert.That(LoggerManager.IsEnabled, Is.False);
            var original = Debug.unityLogger.logHandler;
            LoggerSession owned = null;
            try
            {
                Assert.That(LoggerManager.TryEnable(out var previous), Is.True);
                Assert.That(LoggerManager.Disable(previous), Is.True);
                Assert.That(LoggerManager.TryEnable(out owned), Is.True);
                var current = owned;
                Assert.That(LoggerManager.Disable(previous), Is.False);
                using (var independent = new LoggerSession(original, new LoggerOptions()))
                {
                    Assert.That(LoggerManager.Disable(independent), Is.False);
                    Assert.That(independent.IsDisposed, Is.False);
                }
                previous.Dispose();
                Assert.That(previous.IsDisposed, Is.True);
                Assert.That(current.IsDisposed, Is.False);
                Assert.That(LoggerManager.Current, Is.SameAs(current));
                Assert.That(Debug.unityLogger.logHandler, Is.SameAs(current));
            }
            finally
            {
                LoggerManager.Disable(owned);
                Debug.unityLogger.logHandler = original;
            }
        }

        [Test]
        public void FiveRealDebugKindsReachEventsFileAndPreviousHandler()
        {
            Assert.That(LoggerManager.IsEnabled, Is.False);
            var original = Debug.unityLogger.logHandler;
            LoggerSession owned = null;
            var previous = new ForwardingHandler(original);
            var directory = Path.Combine(Path.GetTempPath(), "YLDomainC-RealDebug-" + Guid.NewGuid().ToString("N"));
            try
            {
                Debug.unityLogger.logHandler = previous;
                Assert.That(LoggerManager.TryEnable(out owned,
                    new LoggerOptions { WriteToFile = true, Directory = directory }), Is.True);
                var session = owned;
                var kinds = new List<LogType>();
                session.OnLogEvent += (type, message) => kinds.Add(type);
                LogAssert.Expect(LogType.Log, new Regex("YL_DOMAIN_REAL_LOG"));
                Debug.Log("YL_DOMAIN_REAL_LOG");
                LogAssert.Expect(LogType.Warning, new Regex("YL_DOMAIN_REAL_WARNING"));
                Debug.LogWarning("YL_DOMAIN_REAL_WARNING");
                LogAssert.Expect(LogType.Error, new Regex("YL_DOMAIN_REAL_ERROR"));
                Debug.LogError("YL_DOMAIN_REAL_ERROR");
                LogAssert.Expect(LogType.Assert, new Regex("YL_DOMAIN_REAL_ASSERT"));
                Debug.Assert(false, "YL_DOMAIN_REAL_ASSERT");
                LogAssert.Expect(LogType.Exception, new Regex("YL_DOMAIN_REAL_EXCEPTION"));
                var error = new InvalidOperationException("YL_DOMAIN_REAL_EXCEPTION");
                Debug.LogException(error);
                Assert.That(kinds, Is.EqualTo(new[] { LogType.Log, LogType.Warning, LogType.Error, LogType.Assert, LogType.Exception }));
                Assert.That(previous.Kinds, Is.EqualTo(kinds), "Each real Debug call must reach the actual predecessor exactly once.");
                Assert.That(previous.Exception, Is.SameAs(error));
                var file = session.LogFilePath;
                Assert.That(LoggerManager.Disable(owned), Is.True);
                Assert.That(Debug.unityLogger.logHandler, Is.SameAs(previous));
                using (var stream = new FileStream(global::YLFramework.Testing.PackageTestPaths.Physical(file), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Assert.That(stream.Length, Is.GreaterThan(0));
                }

                var text = File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(file));
                foreach (var marker in new[] { "LOG", "WARNING", "ERROR", "ASSERT", "EXCEPTION" })
                {
                    Assert.That(text, Does.Contain("YL_DOMAIN_REAL_" + marker));
                }
            }
            finally
            {
                LoggerManager.Disable(owned);
                Debug.unityLogger.logHandler = original;
                if (Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(directory)))
                {
                    Directory.Delete(global::YLFramework.Testing.PackageTestPaths.Physical(directory), true);
                }
            }
        }
    }
}
