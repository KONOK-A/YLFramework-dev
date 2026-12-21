using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.TestTools;
using YLFramework.FSM;
using YLFramework.StateMachine;

namespace YLFramework.Tests.Extensions.Behavior
{
    public class AssetFsmRuntimeTests
    {
        private readonly List<GameObject> _objects = new List<GameObject>();
        private readonly List<RuntimeFsmController> _assets = new List<RuntimeFsmController>();

        public sealed class Trace
        {
            public readonly List<string> Events = new List<string>();
            public Action<ProbeState> Enter;
            public Action<ProbeState> Exit;
            public Action<ProbeState> Update;
            public Action<ProbeState> LateUpdate;
            public RuntimeFsmControllerInstance FailedInstance;
        }

        [Preserve]
        public sealed class ProbeState : FsmState
        {
            private Trace Context => UserData as Trace;
            public override void OnCreate() => Context?.Events.Add(CurrentStateInfo.Data.name + ".create");
            public override void OnEnter()
            {
                Context?.Events.Add(CurrentStateInfo.Data.name + ".enter");
                Context?.Enter?.Invoke(this);
            }
            public override void OnExit()
            {
                Context?.Events.Add(CurrentStateInfo.Data.name + ".exit");
                Context?.Exit?.Invoke(this);
            }

            public override void OnUpdate() => Context?.Update?.Invoke(this);

            public override void OnLateUpdate() => Context?.LateUpdate?.Invoke(this);
        }

        [Preserve]
        public sealed class ReentrantFirstScript : FsmState
        {
            public override void OnCreate() => ((Trace)UserData).Events.Add("first.create");
            public override void OnEnter()
            {
                var trace = (Trace)UserData;
                trace.Events.Add("first.enter");
                if (!trace.Events.Contains("left.once"))
                {
                    trace.Events.Add("left.once");
                    Controller.SetBool("Go", false);
                }
            }
        }

        [Preserve]
        public sealed class ReentrantSecondScript : FsmState
        {
            public override void OnCreate() => ((Trace)UserData).Events.Add("second.create");
            public override void OnEnter() => ((Trace)UserData).Events.Add("second.enter");
        }

        [Preserve]
        public sealed class ThrowOnFirstCreate : FsmState
        {
            public override void OnCreate()
            {
                ((Trace)UserData).FailedInstance = CurrentStateInfo.Instance;
                throw new InvalidOperationException("Expected startup failure.");
            }
        }

        private FsmStateNodeData Node(string name, bool isDefault = false, bool sub = false, params string[] parents)
        {
            var node = new FsmStateNodeData { name = name, isDefaultState = isDefault, isSubStateMachine = sub, parents = new List<string>(parents) };
            node.stateScripts.Add(new FsmStateScriptInfo { className = typeof(ProbeState).FullName });
            return node;
        }

        private RuntimeFsmController Asset(string name)
        {
            var asset = ScriptableObject.CreateInstance<RuntimeFsmController>();
            asset.name = "YL.Behavior." + name;
            _assets.Add(asset);
            asset.states.Add(Node("Idle", true));
            asset.states.Add(Node("Run"));
            asset.parameters.Add(new FsmParameterData { name = "Go", parameterType = ParameterType.Bool });
            asset.parameters.Add(new FsmParameterData { name = "Fire", parameterType = ParameterType.Trigger });
            asset.transitions.Add(Transition("Idle", "Run", "Go", 1));
            asset.transitions.Add(Transition("Run", "Idle", "Go", 0));
            return asset;
        }

        private static FsmTransitionData Transition(string from, string to, string parameter, float value)
        {
            var transition = new FsmTransitionData { fromStateName = from, toStateName = to };
            transition.conditions.Add(new FsmConditionData { parameterName = parameter, compareType = CompareType.Equal, targetValue = value });
            return transition;
        }

        private FsmController Host(RuntimeFsmController asset, string layer, Trace trace = null)
        {
            var obj = new GameObject("YL.Behavior.FSMHost");
            _objects.Add(obj);
            obj.SetActive(false);
            var controller = obj.AddComponent<FsmController>();
            controller.UserDataValue = trace;
            controller.AddRuntimeFsmController(asset, layer);
            obj.SetActive(true);
            return controller;
        }

        [TearDown]
        public void Cleanup()
        {
            foreach (var obj in _objects)
            {
                if (obj)
                {
                    UnityEngine.Object.DestroyImmediate(obj);
                }
            }

            foreach (var asset in _assets)
            {
                if (asset)
                {
                    UnityEngine.Object.DestroyImmediate(asset);
                }
            }

            _objects.Clear();
            _assets.Clear();
        }

        [TestCase("A")]
        [TestCase("")]
        [TestCase("  ")]
        [TestCase(null)]
        public void UniqueLayerRejectsInvalidNamesBeforeStartup(string name)
        {
            var host = Host(Asset("First"), "A");
            host.AddRuntimeFsmController(Asset("Other"), name);
            Assert.That(host.RuntimeFsmControllerLayers, Has.Count.EqualTo(1));
            Assert.That(host.RuntimeFsmControllerLayers[0].name, Is.EqualTo("A"));
        }

        [Test]
        public void RemovingByIndexTargetsOnlyOneSerializedLayerEvenWithDuplicateNames()
        {
            var first = Asset("First");
            var host = Host(first, "A");
            host.RuntimeFsmControllerLayers.Add(new RuntimeFsmControllerLayer { name = "A", controller = Asset("Other") });
            host.RemoveRuntimeFsmController(1);
            Assert.That(host.RuntimeFsmControllerLayers, Has.Count.EqualTo(1));
            Assert.That(host.RuntimeFsmControllerLayers[0].controller, Is.SameAs(first));
        }

        [UnityTest]
        public IEnumerator NamedRemovalPrefersTheActiveLayerOverAnUnboundEntry()
        {
            var host = Host(Asset("Active"), "A");
            var sources = host.RuntimeFsmControllerLayers;
            var unbound = new RuntimeFsmControllerLayer { name = "A" };
            sources.Insert(0, unbound);
            yield return null;

            var instance = host.GetCurrentStateInfo("A").Instance;
            var clone = instance.RuntimeFsmController;
            host.RemoveRuntimeFsmController("A");
            Assert.That(instance.IsDisposed, Is.True);
            Assert.That(host.RuntimeFsmControllerLayers, Is.Empty);
            Assert.That(sources, Is.EqualTo(new[] { unbound }));
            yield return null;
            Assert.That(clone == null, Is.True);
        }

        [UnityTest]
        public IEnumerator NamedRemovalUsesRuntimeNamesAfterSourceNamesChange()
        {
            var host = Host(Asset("First"), "A");
            host.AddRuntimeFsmController(Asset("Second"), "B");
            var sources = host.RuntimeFsmControllerLayers;
            var second = sources[1];
            yield return null;

            // 模拟播放中在 Inspector 修改源定义。已启动实例仍使用启动时的层名。
            sources[0].name = "Renamed";
            second.name = "A";
            var firstInstance = host.GetCurrentStateInfo("A").Instance;
            var secondInstance = host.GetCurrentStateInfo("B").Instance;
            host.RemoveRuntimeFsmController("A");
            Assert.That(firstInstance.IsDisposed, Is.True);
            host.RemoveRuntimeFsmController("A");
            Assert.That(host.GetCurrentStateInfo("B").Instance, Is.SameAs(secondInstance));
            Assert.That(sources, Is.EqualTo(new[] { second }));
            host.RemoveRuntimeFsmController("B");
            Assert.That(secondInstance.IsDisposed, Is.True);
            Assert.That(sources, Is.Empty);
        }

        [UnityTest]
        public IEnumerator ReplacingTheLayerReferenceCannotTransferDestructionRights()
        {
            var source = Asset("Source");
            var host = Host(source, "A");
            yield return null;
            var instance = host.GetCurrentStateInfo("A").Instance;
            var owned = instance.RuntimeFsmController;
            _assets.Add(owned);
            Assert.That(typeof(RuntimeFsmControllerInstance).GetProperty(nameof(instance.RuntimeFsmController))
                .GetSetMethod(), Is.Null);
            host.RuntimeFsmControllerLayers[0].controller = source;
            host.RemoveRuntimeFsmController("A");
            yield return null;
            Assert.That(source != null, Is.True);
            Assert.That(owned == null, Is.True);
        }

        [UnityTest]
        public IEnumerator FirstLayerExitCanRemoveSecondWithoutClosingItTwice()
        {
            var trace = new Trace();
            var host = Host(Asset("First"), "A", trace);
            host.AddRuntimeFsmController(Asset("Second"), "B");
            yield return null;
            var removed = host.GetCurrentStateInfo("B").Instance;
            var clone = removed.RuntimeFsmController;
            trace.Exit = state =>
            {
                if (state.CurrentStateInfo.Instance.LayerName == "A")
                {
                    host.RemoveRuntimeFsmController("B");
                }
            };
            host.enabled = false;
            Assert.That(removed.IsDisposed, Is.True);
            Assert.That(trace.Events.FindAll(value => value == "Idle.exit"), Has.Count.EqualTo(2));
            Assert.That(host.RuntimeFsmControllerLayers, Has.Count.EqualTo(1));
            yield return null;
            Assert.That(clone == null, Is.True);
        }

        [UnityTest]
        public IEnumerator UniqueLayerAndZeroValue()
        {
            var first = Asset("Zero");
            var second = Asset("Nonzero");
            foreach (var asset in new[] { first, second })
            {
                asset.parameters.Add(new FsmParameterData { name = "Level", parameterType = ParameterType.Int });
                asset.parameters.Add(new FsmParameterData { name = "Rate", parameterType = ParameterType.Float });
            }
            second.parameters[2].Value = 7;
            second.parameters[3].Value = 1.25f;
            var host = Host(first, "A");
            host.AddRuntimeFsmController(second, "B");
            yield return null;
            Assert.That(host.TryGetInt("A", "Level", out var zero), Is.True);
            Assert.That(zero, Is.Zero);
            Assert.That(host.TryGetInt("B", "Level", out var seven), Is.True);
            Assert.That(seven, Is.EqualTo(7));
            Assert.That(host.TryGetFloat("B", "Rate", out var rate), Is.True);
            Assert.That(rate, Is.EqualTo(1.25f));
            Assert.That(host.TryGetBool("A", "Go", out var go), Is.True);
            Assert.That(go, Is.False);
            Assert.That(host.TryGetTrigger("A", "Fire", out var fire), Is.True);
            Assert.That(fire, Is.False);
            Assert.That(host.TryGetInt("A", "Rate", out _), Is.False);
            Assert.That(host.TryGetInt("Missing", "Level", out _), Is.False);
            Assert.That(host.GetInt("Level"), Is.EqualTo(7));
            Assert.That(host.GetFloat("Rate"), Is.EqualTo(1.25f));
            var firstLevel = host.RuntimeFsmController[0].parameters[2];
            firstLevel.value = 0.75f;
            Assert.That(host.GetInt("Level"), Is.EqualTo(7), "跨层读取先转换为整数，再跳过零值。");
            firstLevel.value = -2.5f;
            Assert.That(host.GetInt("Level"), Is.EqualTo(-2));

            host.SetInt("Level", 3);
            Assert.That(host.TryGetInt("A", "Level", out var a) && a == 3, Is.True);
            Assert.That(host.TryGetInt("B", "Level", out var b) && b == 3, Is.True);
            host.RemoveRuntimeFsmController(0);
            Assert.That(host.TryGetInt("A", "Level", out _), Is.False);
            Assert.That(host.TryGetInt("B", "Level", out _), Is.True);
        }

        [UnityTest]
        public IEnumerator ObserversCoexistWithDeferredParametersAndConditionSubscriptions()
        {
            var source = Asset("Notifications");
            var controller = Host(source, "A");
            var calls = new List<string>();
            void ObserveState(string asset, string state) => calls.Add(asset + "." + state);
            void Unsubscribed() => Assert.Fail("Removed listener was called.");

            controller.StateChanged += ObserveState;
            controller.SetBool("Go", true);
            controller.Initialized += Unsubscribed;
            controller.Initialized += () => calls.Add("initialized");
            controller.Initialized -= Unsubscribed;
            Assert.That(calls, Is.Empty);
            yield return null;

            Assert.That(calls, Is.EqualTo(new[] { source.name + ".Idle", source.name + ".Run", "initialized" }));
            var parameter = controller.RuntimeFsmController[0].parameters[0];
            parameter.ValueChanged += () => calls.Add("changed");
            controller.StateChanged -= ObserveState;
            controller.SetBool("Go", false);
            Assert.That(controller.GetCurrentStateInfo(0).Data.name, Is.EqualTo("Idle"));
            Assert.That(calls, Is.EqualTo(new[] { source.name + ".Idle", source.name + ".Run", "initialized", "changed" }));
            controller.RemoveRuntimeFsmController("A");
            parameter.Value = 1f;
            Assert.That(calls, Has.Count.EqualTo(4), "Disposed layers must release parameter observers.");
        }

        [UnityTest]
        public IEnumerator TwoClonesAreIsolatedAndLayerRemovalDisposesOnlyOwnedClone()
        {
            var source = Asset("Shared");
            var first = Host(source, "A");
            var second = Host(source, "B");
            yield return null;
            var instance = first.GetCurrentStateInfo(0).Instance;
            var clone = instance.RuntimeFsmController;
            Assert.That(clone, Is.Not.SameAs(source));
            Assert.That(clone, Is.Not.SameAs(second.RuntimeFsmController[0]));
            first.SetBool("Go", true);
            Assert.That(first.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Run"));
            Assert.That(second.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Idle"));
            Assert.That(source.parameters[0].Value, Is.Zero);
            var handlers = typeof(FsmParameterData).GetField(nameof(FsmParameterData.ValueChanged),
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(handlers.GetValue(source.parameters[0]), Is.Null);
            first.RemoveRuntimeFsmController("A");
            Assert.That(instance.IsDisposed, Is.True);
            instance.Dispose();
            yield return null;
            Assert.That(!clone, Is.True);
            Assert.That(source && second.RuntimeFsmController[0], Is.True);
        }

        [UnityTest]
        public IEnumerator ExplicitSelfTransitionReportsItsTargetOnlyOnExit()
        {
            var source = Asset("SelfTransition");
            source.transitions.Add(Transition("Idle", "Idle", "Fire", 1));
            var trace = new Trace();
            var entries = new List<string>();
            var exits = new List<string>();
            trace.Enter = state => entries.Add(state.NextState);
            trace.Exit = state => exits.Add(state.NextState);
            var controller = Host(source, "A", trace);
            yield return null;

            controller.SetTrigger("Fire");
            Assert.That(exits, Is.EqualTo(new[] { "Idle" }));
            Assert.That(entries, Is.EqualTo(new[] { string.Empty, string.Empty }));
            Assert.That(controller.GetTrigger("Fire"), Is.False);
            Assert.That(trace.Events, Is.EqualTo(new[] { "Idle.create", "Idle.enter", "Idle.exit", "Idle.enter" }));

            controller.SetBool("Go", true);
            Assert.That(controller.GetCurrentStateInfo(0).Data.name, Is.EqualTo("Run"));
            controller.enabled = false;
            controller.enabled = true;
            yield return null;

            Assert.That(controller.GetCurrentStateInfo(0).Data.name, Is.EqualTo("Idle"));
            controller.enabled = false;
            Assert.That(exits, Is.EqualTo(new[] { "Idle", "Run", string.Empty, string.Empty }));
            Assert.That(entries, Has.Count.EqualTo(4));
            Assert.That(entries, Is.All.EqualTo(string.Empty));
        }

        [UnityTest]
        public IEnumerator NestedEntryKeepsTheTransitionThatReachedTheCurrentState()
        {
            var trace = new Trace();
            var controller = Host(Asset("NestedTransition"), "A", trace);
            yield return null;
            trace.Enter = state =>
            {
                if (state.CurrentStateInfo.Data.name == "Run")
                {
                    state.Controller.SetBool("Go", false);
                }
            };
            controller.SetBool("Go", true);
            var current = controller.GetCurrentStateInfo(0);
            Assert.That(current.Data.name, Is.EqualTo("Idle"));
            Assert.That(controller.GetCurrentTransition(0).ToState, Is.SameAs(current));
            Assert.That(controller.GetCurrentTransition(0).Data.fromStateName, Is.EqualTo("Run"));
        }

        [UnityTest]
        public IEnumerator LeavingParentDuringChildExitCannotEnterAnOrphanedChild()
        {
            var source = Asset("ParentExit");
            source.states.Clear();
            source.transitions.Clear();
            source.states.Add(Node("Parent", true, true));
            source.states.Add(Node("Outside"));
            source.states.Add(Node("First", true, false, "Parent"));
            source.states.Add(Node("Next", false, false, "Parent"));
            source.transitions.Add(Transition("First", "Next", "Go", 1));
            source.transitions.Add(Transition("Parent", "Outside", "Fire", 1));
            var trace = new Trace();
            var controller = Host(source, "A", trace);
            yield return null;
            trace.Exit = state =>
            {
                if (state.CurrentStateInfo.Data.name == "First")
                {
                    state.Controller.SetTrigger("Fire");
                }
            };
            controller.SetBool("Go", true);
            var current = controller.GetCurrentStateInfo(0);
            Assert.That(current.Data.name, Is.EqualTo("Outside"));
            Assert.That(current.Instance.GetCurrentState("Parent"), Is.Null);
            Assert.That(trace.Events, Does.Not.Contain("Next.enter"));
            Assert.That(controller.GetCurrentTransition(0).ToState, Is.SameAs(current));
        }

        [UnityTest]
        public IEnumerator ExitingAncestorRejectsGrandchildTransitionWithoutConsumingItsTrigger()
        {
            var source = Asset("AncestorExit");
            source.states.Clear();
            source.transitions.Clear();
            source.states.Add(Node("Parent", true, true));
            source.states.Add(Node("Outside"));
            source.states.Add(Node("Child", true, true, "Parent"));
            source.states.Add(Node("First", true, false, "Parent", "Child"));
            source.states.Add(Node("Next", false, false, "Parent", "Child"));
            source.transitions.Add(Transition("Parent", "Outside", "Go", 1));
            source.transitions.Add(Transition("First", "Next", "Fire", 1));
            var trace = new Trace();
            var controller = Host(source, "A", trace);
            yield return null;

            var instance = controller.GetCurrentStateInfo(0).Instance;
            Assert.That(instance.GetCurrentState("Child").Data.name, Is.EqualTo("First"));
            trace.Exit = state =>
            {
                if (state.CurrentStateInfo.Data.name == "Parent")
                {
                    state.Controller.SetTrigger("Fire");
                }
            };
            controller.SetBool("Go", true);

            var outside = controller.GetCurrentStateInfo(0);
            Assert.That(outside, Is.Not.Null);
            Assert.That(outside.Data.name, Is.EqualTo("Outside"));
            Assert.That(controller.GetCurrentTransition(0).ToState, Is.SameAs(outside));
            Assert.That(instance.GetCurrentState("Parent"), Is.Null);
            Assert.That(instance.GetCurrentState("Child"), Is.Null);
            Assert.That(trace.Events, Does.Not.Contain("Next.enter"));
            Assert.That(controller.GetTrigger("Fire"), Is.True);
        }

        [UnityTest]
        public IEnumerator DisablingDuringParentExitStillExitsTheWholeSubtree() => CloseDuringParentExit(false);

        [UnityTest]
        public IEnumerator RemovingLayerDuringParentExitStillExitsTheWholeSubtree() => CloseDuringParentExit(true);

        private IEnumerator CloseDuringParentExit(bool removeLayer)
        {
            var source = Asset("ClosingParent");
            source.states.Clear();
            source.transitions.Clear();
            source.states.Add(Node("Parent", true, true));
            source.states.Add(Node("Outside"));
            source.states.Add(Node("Child", true, true, "Parent"));
            source.states.Add(Node("First", true, false, "Parent", "Child"));
            source.transitions.Add(Transition("Parent", "Outside", "Go", 1));
            var trace = new Trace();
            var controller = Host(source, "A", trace);
            yield return null;

            var instance = controller.GetCurrentStateInfo(0).Instance;
            Assert.That(instance.GetCurrentState("Child").Data.name, Is.EqualTo("First"));
            trace.Events.Clear();
            trace.Exit = state =>
            {
                if (!removeLayer && state.CurrentStateInfo.Data.name == "Child")
                {
                    state.Controller.SetBool("Go", true);
                    state.Controller.SetTrigger("Fire");
                    state.Controller.SetTrigger("Fire");
                }
                if (state.CurrentStateInfo.Data.name != "Parent")
                {
                    return;
                }
                if (removeLayer)
                {
                    state.Controller.RemoveRuntimeFsmController("A");
                }
                else
                {
                    state.Controller.enabled = false;
                }
            };

            controller.SetBool("Go", true);
            CollectionAssert.AreEqual(new[] { "Parent.exit", "Child.exit", "First.exit" }, trace.Events);
            Assert.That(instance.HasStarted, Is.False);
            Assert.That(instance.IsDisposed, Is.EqualTo(removeLayer));
            Assert.That(instance.GetCurrentState(""), Is.Null);
            Assert.That(instance.GetCurrentState("Parent"), Is.Null);
            Assert.That(instance.GetCurrentState("Child"), Is.Null);
            if (!removeLayer)
            {
                Assert.That(controller.GetBool("Go"), Is.False);
                Assert.That(controller.GetTrigger("Fire"), Is.False);
                trace.Exit = null;
                controller.enabled = true;
                yield return null;
                Assert.That(instance.GetCurrentState("").Data.name, Is.EqualTo("Parent"));
                Assert.That(controller.GetTrigger("Fire"), Is.False);
            }
        }

        [UnityTest]
        public IEnumerator NestedPhaseUsesItsOwnStateSnapshot()
        {
            var trace = new Trace();
            var controller = Host(Asset("NestedPhase"), "A", trace);
            yield return null;
            trace.Events.Clear();
            trace.Update = state =>
            {
                trace.Events.Add("update");
                state.CurrentStateInfo.Instance.LateUpdate();
            };
            trace.LateUpdate = _ => trace.Events.Add("late");
            controller.GetCurrentStateInfo(0).Instance.Update();
            CollectionAssert.AreEqual(new[] { "update", "late" }, trace.Events);
        }

        [UnityTest]
        public IEnumerator InterruptedFirstEntryCreatesEveryScriptOnceBeforeItsOwnEnter()
        {
            var source = Asset("PerScriptCreate");
            source.states[1].stateScripts.Clear();
            source.states[1].stateScripts.Add(new FsmStateScriptInfo { className = typeof(ReentrantFirstScript).FullName });
            source.states[1].stateScripts.Add(new FsmStateScriptInfo { className = typeof(ReentrantSecondScript).FullName });
            var trace = new Trace();
            var controller = Host(source, "A", trace);
            yield return null;
            controller.SetBool("Go", true);
            Assert.That(controller.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Idle"));
            Assert.That(trace.Events.Contains("second.create"), Is.False);
            controller.SetBool("Go", true);
            Assert.That(controller.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Run"));
            Assert.That(trace.Events.FindAll(item => item == "first.create").Count, Is.EqualTo(1));
            Assert.That(trace.Events.FindAll(item => item == "second.create").Count, Is.EqualTo(1));
            Assert.That(trace.Events.IndexOf("second.create"), Is.LessThan(trace.Events.IndexOf("second.enter")));
        }

        [UnityTest]
        public IEnumerator FailedInitialCallbackDisposesItsLayerAndCompletesOtherInitialization()
        {
            var bad = Asset("BadStartup");
            bad.states[0].stateScripts[0].className = typeof(ThrowOnFirstCreate).FullName;
            var trace = new Trace();
            var controller = Host(bad, "Bad", trace);
            controller.AddRuntimeFsmController(Asset("GoodStartup"), "Good");
            controller.SetBool("Go", true);
            var init = typeof(FsmController).GetMethod("Init", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var exception = Assert.Throws<System.Reflection.TargetInvocationException>(() => init.Invoke(controller, null));
            Assert.That(exception.InnerException, Is.TypeOf<InvalidOperationException>());
            Assert.That(controller.IsInitialized, Is.True);
            Assert.That(typeof(FsmController).GetField("_isInitializing", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(controller), Is.EqualTo(false));
            Assert.That(trace.FailedInstance.IsDisposed, Is.True);
            Assert.That(controller.GetCurrentStateInfo("Bad"), Is.Null);
            Assert.That(controller.GetCurrentStateInfo("Good")?.Data.name, Is.EqualTo("Run"));
            yield return null;
            controller.SetBool("Go", false);
            Assert.That(controller.GetCurrentStateInfo("Good")?.Data.name, Is.EqualTo("Idle"));
        }

        [UnityTest]
        public IEnumerator PendingLayerCanBeCancelledDuringEarlierEnterAndBeforeStart()
        {
            var pending = Asset("Pending");
            pending.states.Clear();
            pending.transitions.Clear();
            pending.states.Add(Node("Never", true));
            var trace = new Trace
            {
                Enter = state =>
                {
                    if (state.CurrentStateInfo.Instance.LayerName == "A")
                    {
                        state.Controller.RemoveRuntimeFsmController("B");
                    }
                }
            };
            var first = Host(Asset("Earlier"), "A", trace);
            first.AddRuntimeFsmController(pending, "B");
            var second = Host(Asset("BeforeStart"), "A");
            second.AddRuntimeFsmController(pending, "B");
            second.RemoveRuntimeFsmController("B");
            yield return null;
            Assert.That(first.RuntimeFsmControllerLayers.Count, Is.EqualTo(1));
            Assert.That(second.RuntimeFsmControllerLayers.Count, Is.EqualTo(1));
            Assert.That(trace.Events.Exists(item => item.StartsWith("Never.")), Is.False);
        }

        [UnityTest]
        public IEnumerator QueuedTriggerRemainsVisibleWithoutConsumingItOnRead()
        {
            var host = Host(Asset("Queue"), "A");
            yield return null;
            var instance = host.GetCurrentStateInfo(0).Instance;
            var hash = FsmController.StringToHash("Fire");
            instance.SetTrigger(hash);
            instance.SetTrigger(hash);
            instance.ClearTrigger(hash);

            Assert.That(host.TryGetTrigger("A", "Fire", out var pending), Is.True);
            Assert.That(pending, Is.True);
            Assert.That(host.GetTrigger("Fire"), Is.True);
            Assert.That(instance.GetTriggerCount(hash), Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator DisableCloseClearsActiveAndQueuedTriggersAndCanRestartSameClone()
        {
            var controller = Host(Asset("Trigger"), "A");
            yield return null;
            var instance = controller.GetCurrentStateInfo(0).Instance;
            var clone = instance.RuntimeFsmController;
            controller.SetTrigger("Fire");
            controller.SetTrigger("Fire");
            Assert.That(instance.GetTriggerCount(FsmController.StringToHash("Fire")), Is.EqualTo(1));
            controller.enabled = false;
            Assert.That(instance.HasStarted, Is.False);
            Assert.That(controller.GetTrigger("Fire"), Is.False);
            controller.enabled = true;
            yield return null;
            Assert.That(instance.HasStarted, Is.True);
            Assert.That(instance.RuntimeFsmController, Is.SameAs(clone));
            Assert.That(controller.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Idle"));
            Assert.That(controller.GetTrigger("Fire"), Is.False);
        }

        [UnityTest]
        public IEnumerator ConditionGroupsRetainAndWithinOrAcrossGroupsAndConsumeTrigger()
        {
            var source = Asset("ConditionGroups");
            source.transitions.Clear();
            source.parameters.Add(new FsmParameterData { name = "Count", parameterType = ParameterType.Int });
            source.parameters.Add(new FsmParameterData { name = "Speed", parameterType = ParameterType.Float });
            var transition = Transition("Idle", "Run", "Go", 1);
            transition.conditions.Add(new FsmConditionData { parameterName = "Speed", compareType = CompareType.Greater, targetValue = 3 });
            transition.groupConditions.Add(new GroupCondition
            {
                conditions = new List<FsmConditionData>
                {
                    new FsmConditionData { parameterName = "Count", compareType = CompareType.Greater, targetValue = 1 },
                    new FsmConditionData { parameterName = "Fire", compareType = CompareType.Equal, targetValue = 1 }
                }
            });
            source.transitions.Add(transition);
            var baseGroup = Host(source, "BaseGroup");
            var triggerGroup = Host(source, "TriggerGroup");
            yield return null;

            baseGroup.SetFloat("Speed", 4f);
            Assert.That(baseGroup.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Idle"), "Speed > 3 alone must not switch.");
            baseGroup.SetFloat("Speed", 0f);
            baseGroup.SetBool("Go", true);
            Assert.That(baseGroup.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Idle"), "Go alone must not switch.");
            baseGroup.SetFloat("Speed", 3f);
            Assert.That(baseGroup.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Idle"), "Go with Speed == 3 must not switch.");
            baseGroup.SetFloat("Speed", 4f);
            Assert.That(baseGroup.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Run"), "Go and Speed > 3 must be sufficient.");

            triggerGroup.SetInt("Count", 2);
            Assert.That(triggerGroup.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Idle"), "Count > 1 alone must not switch.");
            triggerGroup.SetInt("Count", 0);
            triggerGroup.SetTrigger("Fire");
            Assert.That(triggerGroup.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Idle"), "Fire alone must not switch.");
            triggerGroup.SetBool("Go", true);
            Assert.That(triggerGroup.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Idle"), "Go and Fire must not combine across groups.");
            triggerGroup.SetBool("Go", false);
            triggerGroup.SetInt("Count", 1);
            yield return null;
            Assert.That(triggerGroup.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Idle"), "Fire with Count == 1 must not switch.");
            Assert.That(triggerGroup.GetTrigger("Fire"), Is.True, "Fire must stay set when no transition matches.");
            triggerGroup.SetInt("Count", 2);
            Assert.That(triggerGroup.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Run"), "Count > 1 and the retained Fire must be sufficient.");
            Assert.That(triggerGroup.GetTrigger("Fire"), Is.False, "The matching transition must consume Fire.");
        }

        [UnityTest]
        public IEnumerator BuiltInEntryDisplaysDefaultAndAnyStateTransitionsRemainAvailable()
        {
            var source = Asset("EntryAny");
            source.transitions.Clear();
            source.states[0].isDefaultState = false;
            source.states[1].isDefaultState = true;
            source.states.Add(new FsmStateNodeData { name = FsmConst.EntryState, isBuiltInState = true, builtInStateName = FsmConst.EntryState });
            source.states.Add(new FsmStateNodeData { name = FsmConst.AnyState, isBuiltInState = true, builtInStateName = FsmConst.AnyState });
            source.transitions.Add(Transition(FsmConst.AnyState, "Idle", "Fire", 1));
            var controller = Host(source, "EntryAny");
            yield return null;
            Assert.That(controller.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Run"));
            controller.SetTrigger("Fire");
            Assert.That(controller.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Idle"));
            Assert.That(controller.GetTrigger("Fire"), Is.False);
        }

        [UnityTest]
        public IEnumerator NestedDefaultTransitionsAndExitCallbacksRemainAvailable()
        {
            var source = Asset("Hierarchy");
            source.states.Clear();
            source.transitions.Clear();
            source.states.Add(Node("Root", true, true));
            source.states.Add(Node("ChildIdle", true, false, "Root"));
            source.states.Add(Node("ChildRun", false, false, "Root"));
            source.transitions.Add(Transition("ChildIdle", "ChildRun", "Go", 1));
            var trace = new Trace();
            var controller = Host(source, "Hierarchy", trace);
            yield return null;
            Assert.That(controller.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Root"));
            Assert.That(controller.GetCurrentStateInfo(0, "Root")?.Data.name, Is.EqualTo("ChildIdle"));
            controller.SetBool("Go", true);
            Assert.That(controller.GetCurrentStateInfo(0, "Root")?.Data.name, Is.EqualTo("ChildRun"));
            trace.Events.Clear();
            controller.enabled = false;
            CollectionAssert.AreEqual(new[] { "Root.exit", "ChildRun.exit" }, trace.Events);
        }

        [UnityTest]
        public IEnumerator EnterCallbackCanAddLayerAndRemoveItselfWithoutInvalidatingIteration()
        {
            var source = Asset("Mutating");
            var added = Asset("Added");
            var trace = new Trace();
            RuntimeFsmControllerInstance removed = null;
            trace.Enter = state =>
            {
                if (state.CurrentStateInfo.Instance.LayerName != "A")
                {
                    return;
                }

                removed = state.CurrentStateInfo.Instance;
                state.Controller.AddRuntimeFsmController(added, "B");
                state.Controller.RemoveRuntimeFsmController("A");
            };
            var controller = Host(source, "A", trace);
            yield return null;
            Assert.That(removed, Is.Not.Null);
            Assert.That(removed.IsDisposed, Is.True);
            Assert.That(controller.RuntimeFsmControllerLayers.Count, Is.EqualTo(1));
            Assert.That(controller.RuntimeFsmControllerLayers[0].name, Is.EqualTo("B"));
            Assert.That(controller.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Idle"));
        }

        [UnityTest]
        public IEnumerator ExitExceptionStillDisposesRemovedCloneAndPreservesOtherLayer()
        {
            var source = Asset("ThrowingExit");
            var other = Asset("OtherLayer");
            var trace = new Trace
            {
                Exit = state =>
                {
                    if (state.CurrentStateInfo.Instance.LayerName == "A")
                    {
                        throw new InvalidOperationException("Expected exit failure.");
                    }
                }
            };
            var controller = Host(source, "A", trace);
            controller.AddRuntimeFsmController(other, "B");
            yield return null;
            var instance = controller.GetCurrentStateInfo("A").Instance;
            var clone = instance.RuntimeFsmController;
            Assert.Throws<InvalidOperationException>(() => controller.RemoveRuntimeFsmController("A"));
            Assert.That(instance.IsDisposed, Is.True);
            Assert.That(controller.GetCurrentStateInfo("B")?.Data.name, Is.EqualTo("Idle"));
            yield return null;
            Assert.That(!clone, Is.True);
        }

        [UnityTest]
        public IEnumerator InvalidTypeReportsAssetLayerStateAndDoesNotPreventValidController()
        {
            var invalid = Asset("Invalid");
            invalid.states[0].stateScripts[0].className = "Missing.State.Type";
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(
                @"Asset 'YL\.Behavior\.Invalid', layer 'Bad'.*状态「Idle」.*Missing\.State\.Type"));
            var badHost = Host(invalid, "Bad");
            var good = Host(Asset("Valid"), "Good");
            yield return null;
            Assert.That(badHost.RuntimeFsmController, Is.Empty);
            Assert.That(good.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Idle"));
        }

        [UnityTest]
        public IEnumerator ImmediateTransitionCycleLogsOnceWithoutThrowingOrHangingAtZeroTimeScale()
        {
            var source = Asset("Cycle");
            source.transitions.Clear();
            source.transitions.Add(new FsmTransitionData { fromStateName = "Idle", toStateName = "Run", autoSwitch = true });
            source.transitions.Add(new FsmTransitionData { fromStateName = "Run", toStateName = "Idle", autoSwitch = true });
            float oldScale = Time.timeScale;
            try
            {
                Time.timeScale = 0;
                LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("transition cycle budget exceeded"));
                var controller = Host(source, "Cycle");
                yield return null;
                Assert.That(controller.IsInitialized, Is.True);
                Assert.That(controller.GetCurrentStateInfo(0)?.Data.name, Is.Not.Empty);
            }
            finally
            {
                Time.timeScale = oldScale;
            }
        }

        [UnityTest]
        public IEnumerator BothFsmImplementationsRunAndExitWithoutSharingExecutionState()
        {
            var asset = Host(Asset("Coexist"), "Asset");
            var lightweight = Fsm<int>.Allocate().Init(null);
            try
            {
                lightweight.State(1).OnUpdate(() => lightweight.ChangeState(2));
                lightweight.State(2);
                lightweight.SetUp(1);
                yield return null;
                // Kept in the Unity gate: JIT of the real method resolves Time.deltaTime even on its switch path.
                lightweight.Update();
                Assert.That(lightweight.CurrentStateId, Is.EqualTo(2));
                Assert.That(lightweight.SecondsOfCurrentState, Is.Zero);
                Assert.That(lightweight.FrameCountOfCurrentState, Is.EqualTo(1));
                Assert.That(asset.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Idle"));
                asset.SetBool("Go", true);
                Assert.That(asset.GetCurrentStateInfo(0)?.Data.name, Is.EqualTo("Run"));
                Assert.That(lightweight.CurrentStateId, Is.EqualTo(2));
                asset.enabled = false;
                Assert.That(lightweight.IsRunning, Is.True);
            }
            finally
            {
                lightweight.RecycleToCache();
            }
        }
    }
}
