#if YL_UI_ACCEPTANCE && UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Unity.Profiling;
using UnityEngine;
using YLFramework.Diagnostics;
using YLFramework.Logging;
using YLFramework.Resource;

namespace YLFramework.Core.Tests
{
    internal static class DebuggerBenchmark
    {
        private const int WarmupFrames = 12;
        private const int SampleFrames = 50;
        private const int MessagesPerFrame = 200;
        private const int HistoryCapacity = 512;
        private const int ExtraLeases = 512;
        private const BindingFlags InternalInstance = BindingFlags.Instance | BindingFlags.NonPublic;

        [Serializable]
        private sealed class Report
        {
            public int schemaVersion = 1;
            public string resultId;
            public int pid;
            public string unityVersion = Application.unityVersion;
            public int width = Screen.width;
            public int height = Screen.height;
            public int warmupFrames = WarmupFrames;
            public int sampleFrames = SampleFrames;
            public int initialLeaseCount;
            public int finalLeaseCount;
            public int textBudgetBytes = 2 * 1024 * 1024;
            // 额外的原 API 对照与原八组分开存放，保留相同的租约总数。
            public Scenario unclaimedSnapshot = new("snapshot-unclaimed", snapshots: true);
            public Scenario[] scenarios =
            {
                new("disabled"),
                new("hidden", enabled: true),
                new("visible", enabled: true, visible: true),
                new("log-control", logs: true),
                new("log-hidden", logs: true, enabled: true),
                new("log-visible", logs: true, enabled: true, visible: true),
                new("snapshot-control", snapshots: true),
                new("snapshot-view", snapshots: true, enabled: true)
            };
        }

        [Serializable]
        private sealed class Scenario
        {
            public string name;
            public bool enabled;
            public bool visible;
            public int firstFrame;
            public double elapsedMilliseconds;
            public int seedCount;
            public int logCount;
            public int retainedCount;
            public int textBytes;
            public long evicted;
            public int snapshotCount;
            public int leaseCount;
            public int requestCount;
            public Measurement frameNanoseconds = new();
            public Measurement gcAllocatedBytes = new();
            public Measurement workNanoseconds;

            internal readonly bool Logs;
            internal readonly bool Snapshots;

            internal Scenario(string name, bool enabled = false, bool visible = false,
                bool logs = false, bool snapshots = false)
            {
                this.name = name;
                this.enabled = enabled;
                this.visible = visible;
                Logs = logs;
                Snapshots = snapshots;
                if (logs || snapshots)
                {
                    workNanoseconds = new Measurement();
                }
            }
        }

        [Serializable]
        private sealed class Measurement
        {
            public long[] frames = new long[SampleFrames];
            public long p50;
            public long p95;

            internal void Complete()
            {
                var sorted = (long[])frames.Clone();
                Array.Sort(sorted);
                p50 = sorted[(int)Math.Ceiling(sorted.Length * 0.5) - 1];
                p95 = sorted[(int)Math.Ceiling(sorted.Length * 0.95) - 1];
            }
        }

        internal static IEnumerator Run(string output, string resultId, ResourceSystem system, AssetLease<TextAsset> retained)
        {
            Require(!Application.isBatchMode && !RuntimeDebugger.IsEnabled && !LoggerManager.IsEnabled,
                "Expected a graphical Player without other logging or debugger owners.");
            Require(ReferenceEquals(ResourceSystem.Current, system) && system.State == ResourceSystemState.Ready &&
                retained.IsValid, "Missing the original live resource.");
            var report = new Report { resultId = resultId, initialLeaseCount = system.GetDiagnostics().LeaseCount };
            using (var process = Process.GetCurrentProcess())
            {
                report.pid = process.Id;
            }

            // 仅关闭本夹具产生的普通日志输出，保留其他级别和原始失败路径。各组经同一个 LoggerSession 分发。
            var options = new LoggerOptions
            {
                ConsoleFilter = new Dictionary<LogType, bool>
                {
                    [LogType.Warning] = true,
                    [LogType.Error] = true,
                    [LogType.Exception] = true,
                    [LogType.Assert] = true
                }
            };
            var messages = new string[HistoryCapacity];
            for (int i = 0; i < messages.Length; i++)
            {
                messages[i] = $"界面压力测试 · 资源条目 {i:000} 已就绪";
            }
            var leases = new List<AssetLease<TextAsset>>(ExtraLeases);
            var original = UnityEngine.Debug.unityLogger.logHandler;
            Require(LoggerManager.TryEnable(out var logger, options), "Cannot own the measurement log session.");
            ResourceRequest<AssetLease<TextAsset>> unclaimed = null;
            try
            {
                foreach (var scenario in report.scenarios.Append(report.unclaimedSnapshot))
                {
                    if (scenario == report.unclaimedSnapshot)
                    {
                        leases[leases.Count - 1].Dispose();
                        leases.RemoveAt(leases.Count - 1);
                        unclaimed = system.AcquireAssetAsync<TextAsset>("ownership/message");
                        yield return unclaimed;
                        Require(unclaimed.Status == ResourceRequestStatus.Succeeded, "missing unclaimed success");
                    }
                    if (scenario.Snapshots && leases.Count == 0)
                    {
                        for (int i = 0; i < ExtraLeases; i++)
                        {
                            leases.Add(retained.Retain("window-load-" + i));
                        }
                    }

                    RuntimeDebugger debugger = null;
                    try
                    {
                        if (scenario.enabled)
                        {
                            Require(RuntimeDebugger.TryEnable(out debugger), "Cannot enable debugger during measurement.");
                            if (scenario.visible)
                            {
                                debugger.Show();
                            }
                        }

                        object history = null;
                        object resourceView = null;
                        if (scenario.enabled)
                        {
                            var window = GameObject.Find("YLFramework.Diagnostics.RuntimeDebugger").GetComponent<MonoBehaviour>();
                            history = ReadProperty(window, "History");
                            resourceView = ReadProperty(window, "ResourceView");
                        }

                        Action work = null;
                        if (scenario.Logs)
                        {
                            work = () => Send(logger, messages, MessagesPerFrame);
                        }
                        else if (scenario.Snapshots)
                        {
                            work = BuildSnapshotWork(system, resourceView);
                        }
                        else
                        {
                            // 静态窗口组保留整页已填满的滚动列表。采样期间不再追加消息。
                            scenario.seedCount = messages.Length;
                            Send(logger, messages, messages.Length);
                        }

                        for (int frame = 0; frame < WarmupFrames; frame++)
                        {
                            work?.Invoke();
                            yield return null;
                        }
                        if (scenario.Logs && history != null)
                        {
                            history.GetType().GetMethod("Clear", InternalInstance).Invoke(history, null);
                        }

                        using (var gc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 1))
                        {
                            Require(gc.Valid, "GC Allocated In Frame is unavailable.");
                            yield return null;
                            scenario.firstFrame = Time.frameCount;
                            long start = Stopwatch.GetTimestamp();
                            long previous = start;
                            for (int frame = 0; frame < SampleFrames; frame++)
                            {
                                if (work != null)
                                {
                                    long before = Stopwatch.GetTimestamp();
                                    work();
                                    scenario.workNanoseconds.frames[frame] = Nanoseconds(Stopwatch.GetTimestamp() - before);
                                    if (scenario.Logs)
                                    {
                                        scenario.logCount += MessagesPerFrame;
                                    }
                                    else
                                    {
                                        scenario.snapshotCount++;
                                    }
                                }

                                yield return null;
                                long now = Stopwatch.GetTimestamp();
                                Require(Time.frameCount == scenario.firstFrame + frame + 1 && now > previous && gc.Count == 1,
                                    "The measurement is missing a complete Player frame.");
                                var allocation = gc.GetSample(0);
                                Require(allocation.Count == 1 && allocation.Value >= 0, "Invalid frame allocation sample.");
                                scenario.frameNanoseconds.frames[frame] = Nanoseconds(now - previous);
                                scenario.gcAllocatedBytes.frames[frame] = allocation.Value;
                                previous = now;
                            }
                            scenario.elapsedMilliseconds = (previous - start) * 1000d / Stopwatch.Frequency;
                        }

                        scenario.frameNanoseconds.Complete();
                        scenario.gcAllocatedBytes.Complete();
                        scenario.workNanoseconds?.Complete();
                        Require(RuntimeDebugger.IsEnabled == scenario.enabled && RuntimeDebugger.IsVisible == scenario.visible &&
                            logger.LastError == null && logger.LogFilePath == null && Screen.width == report.width &&
                            Screen.height == report.height, "Logging, window state or screen size changed during sampling.");
                        if (history != null)
                        {
                            ReadHistory(scenario, history, report.textBudgetBytes);
                        }
                        if (scenario.Snapshots)
                        {
                            var snapshots = system.GetDiagnosticsHistory();
                            var latest = snapshots[snapshots.Count - 1];
                            scenario.leaseCount = latest.LeaseCount;
                            scenario.requestCount = latest.RequestCount;
                            Require(scenario.requestCount == (unclaimed == null ? 0 : 1),
                                "unexpected resource request count");
                            Require(snapshots.Count == 4 && latest.LeaseCount == report.initialLeaseCount + ExtraLeases &&
                                (resourceView == null || ReferenceEquals(ReadProperty(resourceView, "Selected"), latest)),
                                "The captured lease set or resource history changed.");
                        }
                    }
                    finally
                    {
                        debugger?.Disable();
                    }
                    yield return null;
                }
            }
            finally
            {
                LoggerManager.Disable(logger);
                unclaimed?.Dispose();
                foreach (var lease in leases)
                {
                    lease.Dispose();
                }
            }

            report.finalLeaseCount = system.GetDiagnostics().LeaseCount;
            Require(!LoggerManager.IsEnabled && !RuntimeDebugger.IsEnabled && retained.IsValid &&
                ReferenceEquals(UnityEngine.Debug.unityLogger.logHandler, original) &&
                report.initialLeaseCount == report.finalLeaseCount, "Measurement leaked a lease or a session.");
            using var file = new FileStream(Path.Combine(output, "benchmark.json"), FileMode.CreateNew, FileAccess.Write);
            using var writer = new StreamWriter(file, new UTF8Encoding(false));
            writer.Write(JsonUtility.ToJson(report, true));
        }

        private static Action BuildSnapshotWork(ResourceSystem system, object view)
        {
            if (view == null)
            {
                return () =>
                {
                    system.GetDiagnostics();
                    system.GetDiagnosticsHistory();
                };
            }

            // 在预热前绑定一次，避免把逐帧的反射分配计入面板采集。
            var method = view.GetType().GetMethod("Capture", InternalInstance);
            var capture = (Func<bool>)method.CreateDelegate(typeof(Func<bool>), view);
            return () => Require(capture(), "Manual snapshot capture failed.");
        }

        private static void Send(LoggerSession logger, string[] messages, int count)
        {
            for (int i = 0; i < count; i++)
            {
                logger.LogFormat(LogType.Log, null, messages[i]);
            }
        }

        private static void ReadHistory(Scenario scenario, object history, int budget)
        {
            object snapshot = history.GetType().GetMethod("Read", InternalInstance).Invoke(history, null);
            var type = snapshot.GetType();
            scenario.evicted = (long)type.GetField("Evicted", InternalInstance).GetValue(snapshot);
            scenario.textBytes = (int)type.GetField("TextBytes", InternalInstance).GetValue(snapshot);
            scenario.retainedCount = ((ICollection)type.GetField("Entries", InternalInstance).GetValue(snapshot)).Count;
            int expected = scenario.seedCount + scenario.logCount;
            Require(scenario.retainedCount == Math.Min(expected, HistoryCapacity) &&
                scenario.evicted == expected - scenario.retainedCount && scenario.textBytes <= budget &&
                (expected == 0 ? scenario.textBytes == 0 : scenario.textBytes > 0),
                "Unexpected history size, eviction count or UTF-16 text budget.");
        }

        private static object ReadProperty(object instance, string name) =>
            instance.GetType().GetProperty(name, InternalInstance).GetValue(instance);

        private static long Nanoseconds(long ticks) => (long)Math.Round(ticks * (1e9 / Stopwatch.Frequency));

        private static void Require(bool condition, string reason)
        {
            if (!condition)
            {
                throw new InvalidOperationException(reason);
            }
        }
    }
}
#endif
