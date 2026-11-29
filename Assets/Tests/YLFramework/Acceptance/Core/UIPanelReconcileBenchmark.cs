using System;
using System.Collections;
using System.IO;
using System.Reflection;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace YLFramework.Core.Tests
{
    /// <summary>记录 Windows Development Player 中稳定面板帧和无活动手势的捕获组件帧。</summary>
    public sealed class UIPanelReconcileBenchmark : MonoBehaviour
    {
        private const string CommandLineOption = "-ylUiBenchmark";
        private const int WarmupFrames = 30;
        private const int SampleFrames = 61;
        private const ProfilerRecorderOptions Recording = ProfilerRecorderOptions.SumAllSamplesInFrame |
            ProfilerRecorderOptions.CollectOnlyOnCurrentThread | ProfilerRecorderOptions.WrapAroundWhenCapacityReached;

        [Serializable]
        private sealed class Report
        {
            public string unityVersion = Application.unityVersion;
            public int warmupFrames = WarmupFrames;
            public int sampleFrames = SampleFrames;
            public Scenario[] scenarios = new Scenario[6];
        }

        [Serializable]
        private sealed class Scenario
        {
            public string name;
            public int panels;
            public int controls;
            public Measurement displayNanoseconds = new Measurement();
            public Measurement reconcileNanoseconds = new Measurement();
            public Measurement gcAllocatedBytes = new Measurement();
            public int displaySampleCount;
            public int reconcileSampleCount;
            public int gcAllocationSampleCount;
        }

        [Serializable]
        private sealed class Measurement
        {
            public long p50;
            public long p95;
            public long[] frames = new long[SampleFrames];

            internal void Complete()
            {
                var sorted = (long[])frames.Clone();
                Array.Sort(sorted);
                p50 = sorted[(int)Math.Ceiling(sorted.Length * 0.5) - 1];
                p95 = sorted[(int)Math.Ceiling(sorted.Length * 0.95) - 1];
            }
        }

        private sealed class BenchmarkModule : Module
        {
            public override void OnStart()
            {
            }
        }

        private string _outputPath;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void StartWhenRequested()
        {
            if (Application.isEditor)
            {
                return;
            }

            var args = Environment.GetCommandLineArgs();
            int option = Array.IndexOf(args, CommandLineOption);
            if (option < 0)
            {
                return;
            }

            if (option == args.Length - 1 || !Path.IsPathRooted(args[option + 1]) || !Debug.isDebugBuild)
            {
                Debug.LogError("UI benchmark requires a Development Player and -ylUiBenchmark <absolute-json-path>.");
                Application.Quit(1);
                return;
            }

            foreach (var acceptance in FindObjectsByType<UIAcceptanceEntry>(FindObjectsSortMode.None))
            {
                acceptance.enabled = false;
            }

            var host = new GameObject(nameof(UIPanelReconcileBenchmark));
            host.AddComponent<UIPanelReconcileBenchmark>()._outputPath = args[option + 1];
        }

        private IEnumerator Start()
        {
            var run = Run();
            while (true)
            {
                bool more;
                try
                {
                    more = run.MoveNext();
                }
                catch (Exception error)
                {
                    run.Dispose();
                    Debug.LogException(error);
                    Application.Quit(1);
                    yield break;
                }

                if (!more)
                {
                    run.Dispose();
                    Application.Quit(0);
                    yield break;
                }

                yield return run.Current;
            }
        }

        private System.Collections.Generic.IEnumerator<object> Run()
        {
            Application.runInBackground = true;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 120;
            var owner = new BenchmarkModule();
            var startup = ModuleManager.StartUpModule(owner);
            yield return startup;
            Require(startup.Exception == null && owner.State == ModuleState.Running, "Benchmark Module startup failed.");

            var layerField = typeof(UIRootContext).GetField("uiLayers", BindingFlags.Instance | BindingFlags.NonPublic);
            var report = new Report();
            int caseIndex = 0;
            foreach (int count in new[] { 8, 32, 128 })
            {
                foreach (bool withControl in new[] { false, true })
                {
                    var scenario = new Scenario
                    {
                        name = withControl ? "empty-capture" : "stable",
                        panels = count,
                        controls = withControl ? count : 0
                    };
                    report.scenarios[caseIndex++] = scenario;
                    var rootObject = new GameObject("Benchmark root", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
                    rootObject.SetActive(false);
                    rootObject.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
                    var root = rootObject.AddComponent<UIRootContext>();
                    var layer = new GameObject("Layer 0", typeof(RectTransform)).transform;
                    layer.SetParent(rootObject.transform, false);
                    layerField.SetValue(root, new[] { new UIRootContext.Layer { root = layer } });
                    rootObject.SetActive(true);

                    var panels = new UIPanelBenchmarkWindow[count];
                    for (int i = 0; i < count; i++)
                    {
                        var window = new GameObject("Benchmark panel", typeof(RectTransform), typeof(UIPanelBenchmarkWindow));
                        window.transform.SetParent(layer, false);
                        if (withControl)
                        {
                            var control = new GameObject("Capture component without a pointer", typeof(RectTransform), typeof(Image), typeof(Button));
                            control.transform.SetParent(window.transform, false);
                        }

                        panels[i] = owner.AttachPanel(window.GetComponent<UIPanelBenchmarkWindow>());
                    }

                    for (int frame = 0; frame < WarmupFrames; frame++)
                    {
                        yield return null;
                    }

                    foreach (var panel in panels)
                    {
                        Require(panel && panel.IsVisible && !panel.IsInputBlocked, "Panel state changed before sampling.");
                    }
                    if (withControl)
                    {
                        int captures = 0;
                        foreach (var behaviour in rootObject.GetComponentsInChildren<MonoBehaviour>())
                        {
                            if (behaviour.GetType().Name == "PanelInputCapture")
                            {
                                captures++;
                            }
                        }
                        Require(captures == count, "Each Button must have its real capture component.");
                    }

                    using (var display = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "YL.UI.Display", 1, Recording))
                    using (var reconcile = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "YL.UI.Reconcile", 1, Recording))
                    using (var alloc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 1))
                    {
                        Require(display.Valid && reconcile.Valid && alloc.Valid, "A benchmark profiler recorder is unavailable.");
                        // A capacity-one recorder exposes the most recently completed frame.
                        // Discard the partial frame in which collection began.
                        yield return null;
                        for (int frame = 0; frame < SampleFrames; frame++)
                        {
                            int frameNumber = Time.frameCount;
                            yield return null;

                            if (Time.frameCount != frameNumber + 1 || display.Count != 1 || reconcile.Count != 1 || alloc.Count != 1)
                            {
                                throw new InvalidOperationException($"Expected one completed Player frame ({frameNumber} to {Time.frameCount}) and one sample per recorder; got display {display.Count}, reconcile {reconcile.Count}, GC {alloc.Count}.");
                            }

                            scenario.displayNanoseconds.frames[frame] = ReadTiming(display.GetSample(0));
                            scenario.reconcileNanoseconds.frames[frame] = ReadTiming(reconcile.GetSample(0));
                            Require(scenario.displayNanoseconds.frames[frame] <= scenario.reconcileNanoseconds.frames[frame],
                                "The display marker must fit in the same frame's reconcile marker.");
                            var allocation = alloc.GetSample(0);
                            Require(allocation.Count == 1 && allocation.Value >= 0, "Expected one GC byte total per Player frame.");
                            scenario.gcAllocatedBytes.frames[frame] = allocation.Value;
                            scenario.displaySampleCount++;
                            scenario.reconcileSampleCount++;
                            scenario.gcAllocationSampleCount++;
                        }
                    }

                    Require(HasTimingVariation(scenario.displayNanoseconds.frames) && HasTimingVariation(scenario.reconcileNanoseconds.frames),
                        "A constant timing stream did not verify fresh frame samples.");

                    scenario.displayNanoseconds.Complete();
                    scenario.reconcileNanoseconds.Complete();
                    scenario.gcAllocatedBytes.Complete();
                    foreach (var panel in panels)
                    {
                        Require(panel && panel.IsVisible && !panel.IsInputBlocked, "Panel state changed during sampling.");
                        panel.Close();
                    }
                    Object.Destroy(rootObject);
                    yield return null;
                    yield return null;
                }
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_outputPath));
            File.WriteAllText(_outputPath, JsonUtility.ToJson(report, true));
            Debug.Log("YL.UI.Benchmark PASS " + _outputPath);
        }

        private static bool HasTimingVariation(long[] samples)
        {
            for (int frame = 1; frame < samples.Length; frame++)
            {
                if (samples[frame] != samples[0])
                {
                    return true;
                }
            }

            return false;
        }

        private static long ReadTiming(ProfilerRecorderSample sample)
        {
            Require(sample.Count == 1 && sample.Value > 0, "Expected one timed invocation per sampled frame.");
            return sample.Value;
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }
    }

    public sealed class UIPanelBenchmarkWindow : Panel
    {
    }
}
