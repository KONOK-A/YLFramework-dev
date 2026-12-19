using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using YLFramework.Binding;
using YLFramework.Events;
using YLFramework.FSM;
using YLFramework.Pooling;
using YLFramework.Singletons;

namespace YLFramework.Tests
{
    public class PoolContractTests
    {
        public sealed class SessionItem : IOfPool
        {
            public bool IsRecycled
            {
                get; set;
            }
            public int Recycles;
            public void OnAllocate()
            {
            }
            public void OnRecycle() => Recycles++;
        }

        private sealed class PrivateItem
        {
            internal int Value = 7;
            private PrivateItem()
            {
            }
        }

        private sealed class ThrowingPrivateItem
        {
            internal static readonly Exception Error = new InvalidOperationException("private constructor");
            private ThrowingPrivateItem() => throw Error;
        }

        [Test]
        public void LegacyCacheTypesExitAndSafeDirectlyAdaptsTheFoundationKernel()
        {
            var runtime = typeof(SafeObjectPool<>).Assembly;
            foreach (var name in new[] { "ClassObjectPool", "IndependentObjectPool`1", "Pool`1", "SimpleObjectPool`1" })
            {
                Assert.That(runtime.GetType("YLFramework.Pooling." + name), Is.Null, name);
            }

            Assert.That(typeof(SafeObjectPool<SessionItem>).BaseType, Is.EqualTo(typeof(object)));
            Assert.That(typeof(SafeObjectPool<SessionItem>).GetField("_pool", BindingFlags.Instance | BindingFlags.NonPublic)
                .FieldType, Is.EqualTo(typeof(ObjectPool<SessionItem>)));
            Assert.That(typeof(IPool<SessionItem>).IsAssignableFrom(typeof(SafeObjectPool<SessionItem>)), Is.True);
        }

        [Test]
        public void SafeIsASealedCompositionEntryWithoutProtectedOrOverridableHooks()
        {
            var type = typeof(SafeObjectPool<SafeItem>);
            Assert.That(type.IsSealed, Is.True);
            var constructors = type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.That(constructors, Has.Length.EqualTo(1));
            Assert.That(constructors[0].IsPrivate, Is.True);
            Assert.That(constructors[0].GetParameters(), Is.Empty);
            var factory = type.GetField("_objectFactory", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(factory.IsPrivate, Is.True);
            foreach (var name in new[] { "Create", "PrepareRaw", "OnAllocate", "Reset", "OnDiscard" })
            {
                var method = type.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(method.IsPrivate, Is.True, name);
                Assert.That(method.IsVirtual, Is.False, name);
            }
            foreach (var name in new[] { "Allocate", "Recycle", "Clear", "Dispose" })
            {
                var method = type.GetMethod(name, BindingFlags.Instance | BindingFlags.Public);
                Assert.That(!method.IsVirtual || method.IsFinal, Is.True, name);
            }
        }

        [Test]
        public void ExplicitFactoriesPreservePrivateConstructionAndDefaultsWithoutReflectiveReset()
        {
            var factory = new NonPublicObjectFactory<PrivateItem>();
            using var pool = new ObjectPool<PrivateItem>(factory.Create, reset: item => item.Value = 7);
            pool.SetObjectFactory(factory);
            var item = pool.Allocate();
            Assert.That(item.Value, Is.EqualTo(7));
            item.Value = 99;
            pool.Recycle(item);
            Assert.That(pool.Allocate(), Is.SameAs(item));
            Assert.That(item.Value, Is.EqualTo(7));
            pool.Discard(item);
            Assert.That(MultiObjectFactory.CreateNonPublicCtorObject(typeof(PrivateItem)), Is.TypeOf<PrivateItem>());
            Assert.That(Assert.Throws<InvalidOperationException>(() => new NonPublicObjectFactory<ThrowingPrivateItem>().Create()),
                Is.SameAs(ThrowingPrivateItem.Error));
            Assert.That(Assert.Throws<InvalidOperationException>(() => MultiObjectFactory.CreateNonPublicCtorObject<ThrowingPrivateItem>()),
                Is.SameAs(ThrowingPrivateItem.Error));
        }

        [Test]
        public void SafeSessionClosesOriginalPoolEvenWhenSingletonPropertyRegistersFirst()
        {
            Assert.That(SingletonProperty<SafeObjectPool<SessionItem>>.HasInstance, Is.False);
            var original = SafeObjectPool<SessionItem>.Instance;
            var item = original.Allocate();
            try
            {
                var stateType = typeof(ObjectPool<>).Assembly.GetType("YLFramework.Singletons.SingletonSessionState");
                var resets = (List<Action>)stateType.GetField("_sessionResets", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                // 按真实注册顺序只执行本测试类型的两项会话回调，不重置其他模块。
                foreach (var reset in new List<Action>(resets))
                {
                    var type = reset.Method.DeclaringType;
                    if (type == typeof(SingletonProperty<SafeObjectPool<SessionItem>>) || type == typeof(SafeObjectPool<SessionItem>))
                    {
                        reset();
                    }
                }
                Assert.Throws<ObjectDisposedException>(() => original.Allocate());
                Assert.That(original.Recycle(item), Is.False);
                Assert.That(item.Recycles, Is.EqualTo(1));
                Assert.That(SafeObjectPool<SessionItem>.Instance, Is.Not.SameAs(original));
            }
            finally
            {
                original.Dispose();
                SafeObjectPool<SessionItem>.Instance.Dispose();
            }
        }

        private enum FsmStateId
        {
            Active,
            Pending
        }

        private enum OtherStateId
        {
            Active
        }

        private sealed class OtherState : AbstractState<OtherStateId>
        {
        }

        private sealed class StateProbe : AbstractState<FsmStateId>
        {
            internal Action<Fsm<FsmStateId>> Initialized;

            public override void Init(Fsm<FsmStateId> machine, FsmStateId id, IFsmOwner owner)
            {
                base.Init(machine, id, owner);
                Initialized?.Invoke(StateMachine);
            }
        }

        [TestCase(MachineState.NotStart)]
        [TestCase(MachineState.Running)]
        [TestCase(MachineState.Stop)]
        public void FailedStateInitializationCannotPublishAnActiveState(MachineState initial)
        {
            using var machine = new Fsm<FsmStateId>();
            if (initial != MachineState.NotStart)
            {
                machine.State(FsmStateId.Active);
                Assert.That(machine.SetUp(FsmStateId.Active), Is.True);
                if (initial == MachineState.Stop)
                {
                    Assert.That(machine.Pause(), Is.True);
                }
            }
            var before = machine.CurrentState;
            var error = new InvalidOperationException("failed registration");
            bool isAccepted = false;
            var pending = new StateProbe
            {
                Initialized = current =>
                {
                    isAccepted = initial switch
                    {
                        MachineState.NotStart => current.SetUp(FsmStateId.Pending),
                        MachineState.Stop => current.Continue(FsmStateId.Pending),
                        _ => current.ChangeState(FsmStateId.Pending)
                    };
                    throw error;
                }
            };
            Assert.That(Assert.Throws<InvalidOperationException>(() => machine.AddState(FsmStateId.Pending, pending)),
                Is.SameAs(error));
            Assert.That(isAccepted, Is.False);
            Assert.That(machine.MachineState, Is.EqualTo(initial));
            Assert.That(machine.CurrentState, Is.SameAs(before));
            Assert.That(machine.HasState(FsmStateId.Pending), Is.False);
            pending.Initialized = null;
            Assert.That(machine.AddState(FsmStateId.Pending, pending), Is.True);
            Assert.That(initial switch
            {
                MachineState.NotStart => machine.SetUp(FsmStateId.Pending),
                MachineState.Stop => machine.Continue(FsmStateId.Pending),
                _ => machine.ChangeState(FsmStateId.Pending)
            }, Is.True);
            Assert.That(machine.CurrentState, Is.SameAs(pending));
        }

        [Test]
        public void PausedStateCannotResumeWhileEvaluatingAnotherState()
        {
            using var machine = new Fsm<FsmStateId>();
            var active = machine.State(FsmStateId.Active);
            bool hasResumed = false;
            bool hasSwitched = false;
            machine.State(FsmStateId.Pending).OnCondition(() =>
            {
                hasSwitched = machine.Continue(FsmStateId.Active);
                hasResumed = machine.Continue();
                return false;
            });
            Assert.That(machine.SetUp(FsmStateId.Active), Is.True);
            Assert.That(machine.Pause(), Is.True);
            Assert.That(machine.Continue(FsmStateId.Pending), Is.False);
            Assert.That(hasSwitched || hasResumed, Is.False);
            Assert.That(machine.IsPaused, Is.True);
            Assert.That(machine.CurrentState, Is.SameAs(active));
            Assert.That(machine.Continue(), Is.True);
        }

        [Test]
        public void RegisterRejectsWrongStateId()
        {
            foreach (var method in typeof(Fsm<FsmStateId>).GetMethods())
            {
                if (method.Name == nameof(Fsm<FsmStateId>.AddState))
                {
                    Assert.That(method.GetParameters()[1].ParameterType.IsAssignableFrom(typeof(OtherState)), Is.False);
                }
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FsmRejectsRecycleDuringStateInitialization(bool rebind)
        {
            using var pool = SafeObjectPool<Fsm<FsmStateId>>.Instance;
            var machine = Fsm<FsmStateId>.Allocate();
            var state = new StateProbe();
            if (rebind)
            {
                Assert.That(machine.AddState(FsmStateId.Active, state), Is.True);
            }

            state.Initialized = current => current.RecycleToCache();
            if (rebind)
            {
                Assert.Throws<InvalidOperationException>(() => machine.Init(null));
                Assert.That(machine.StateCount, Is.EqualTo(1));
            }
            else
            {
                Assert.Throws<InvalidOperationException>(() => machine.AddState(FsmStateId.Active, state));
                Assert.That(machine.StateCount, Is.Zero);
                state.Initialized = null;
                Assert.That(machine.AddState(FsmStateId.Active, state), Is.True);
            }
            Assert.That(machine.IsRecycled, Is.False);
            Assert.That(machine.SetUp(FsmStateId.Active), Is.True);
            machine.RecycleToCache();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RejectedDirectReturnDuringInitPreservesBorrow(bool leased)
        {
            using var pool = SafeObjectPool<Fsm<FsmStateId>>.Instance;
            Fsm<FsmStateId> machine;
            PoolLease<Fsm<FsmStateId>> lease = default;
            if (leased)
            {
                lease = pool.Rent(out machine);
            }
            else
            {
                machine = pool.Allocate();
            }

            void Return(Fsm<FsmStateId> current)
            {
                if (leased)
                {
                    lease.Dispose();
                }
                else
                {
                    pool.Recycle(current);
                }
            }

            var state = new StateProbe { Initialized = Return };
            Assert.Throws<InvalidOperationException>(() => machine.AddState(FsmStateId.Active, state));
            Assert.That(machine.IsRecycled, Is.False);
            Assert.That(machine.StateCount, Is.Zero);
            Assert.That(pool.CurStoreCount, Is.Zero);
            Return(machine);
            Assert.That(machine.IsRecycled, Is.True);
            Assert.That(pool.CurStoreCount, Is.EqualTo(1));
        }

        [Test]
        public void LateReturnUsesOriginalPoolForEvent()
        {
            var item = EasyEvent<FsmStateId>.Allocate();
            item.Register(_ => Assert.Fail("Expired listener"));
            SafeObjectPool<EasyEvent<FsmStateId>>.Instance.Dispose();
            using var next = SafeObjectPool<EasyEvent<FsmStateId>>.Instance;
            item.RecycleToCache();
            item.RecycleToCache();
            Assert.That(item.IsRecycled, Is.True);
            Assert.That(item.HasListener, Is.False);
            Assert.That(next.CurStoreCount, Is.Zero);
        }

        [Test]
        public void LateReturnUsesOriginalPoolForProperty()
        {
            var property = BindableProperty<SessionItem>.Allocate();
            property.Value = new SessionItem();
            SafeObjectPool<BindableProperty<SessionItem>>.Instance.Dispose();
            using var next = SafeObjectPool<BindableProperty<SessionItem>>.Instance;
            BindableProperty<SessionItem>.Recycle(property);
            property.RecycleToCache();
            Assert.That(property.IsRecycled, Is.True);
            Assert.That(property.Value, Is.Null);
            Assert.That(next.CurStoreCount, Is.Zero);
        }

        [Test]
        public void LateReturnUsesOriginalPoolForFsm()
        {
            var machine = Fsm<FsmStateId>.Allocate();
            var exits = 0;
            machine.State(FsmStateId.Active).OnExit(() => exits++);
            Assert.That(machine.SetUp(FsmStateId.Active), Is.True);
            SafeObjectPool<Fsm<FsmStateId>>.Instance.Dispose();
            using var next = SafeObjectPool<Fsm<FsmStateId>>.Instance;
            machine.RecycleToCache();
            machine.RecycleToCache();
            Assert.That(exits, Is.EqualTo(1));
            Assert.That(machine.StateCount, Is.Zero);
            Assert.That(machine.IsRecycled, Is.True);
            Assert.That(next.CurStoreCount, Is.Zero);
        }

        [Test]
        public void LateReturnDoesNotCreateReplacementOrBypassLease()
        {
            var pool = SafeObjectPool<EasyEvent<OtherStateId>>.Instance;
            var raw = pool.Allocate();
            using var lease = pool.Rent(out var leased);
            pool.Dispose();
            Assert.Throws<InvalidOperationException>(leased.RecycleToCache);
            Assert.That(leased.IsRecycled, Is.False);
            lease.Dispose();
            raw.RecycleToCache();
            raw.RecycleToCache();
            Assert.That(leased.IsRecycled, Is.True);
            Assert.That(raw.IsRecycled, Is.True);
            var foreign = new EasyEvent<OtherStateId> { IsRecycled = true };
            Assert.Throws<InvalidOperationException>(foreign.RecycleToCache);
            Assert.That(SingletonProperty<SafeObjectPool<EasyEvent<OtherStateId>>>.HasInstance, Is.False);
        }

        [Test]
        public void ReplacementFactoryCannotStealOutstandingBorrow()
        {
            var original = SafeObjectPool<EasyEvent<OtherStateId>>.Instance;
            var borrowed = original.Allocate();
            original.Dispose();
            using var next = SafeObjectPool<EasyEvent<OtherStateId>>.Instance;
            next.SetFactoryMethod(() => borrowed);
            Assert.Throws<InvalidOperationException>(() => next.Allocate());
            Assert.That(original.Recycle(borrowed), Is.False);
            borrowed.RecycleToCache();
            Assert.That(borrowed.IsRecycled, Is.True);
            Assert.That(next.CurStoreCount, Is.Zero);
        }

        [Test]
        public void OrdinaryFsmEndsOnceWithoutCreatingAPool()
        {
            using var machine = new Fsm<OtherStateId>();
            var exits = 0;
            var enters = 0;
            machine.State(OtherStateId.Active)
                .OnEnter(() => enters++)
                .OnExit(() =>
                {
                    Assert.Throws<InvalidOperationException>(machine.Dispose);
                    exits++;
                });
            Assert.That(machine.AddState(OtherStateId.Active, new OtherState()), Is.False);
            Assert.That(machine.SetUp(OtherStateId.Active), Is.True);
            Assert.Throws<InvalidOperationException>(machine.RecycleToCache);
            Assert.That(machine.Pause(), Is.True);
            Assert.That(machine.Continue(), Is.True);
            machine.Dispose();
            machine.Dispose();
            Assert.That(enters, Is.EqualTo(2));
            Assert.That(exits, Is.EqualTo(2));
            Assert.That(machine.CurrentState, Is.Null);
            Assert.That(machine.StateCount, Is.Zero);
            Assert.Throws<ObjectDisposedException>(() => machine.State(OtherStateId.Active));
            Assert.That(SingletonProperty<SafeObjectPool<Fsm<OtherStateId>>>.HasInstance, Is.False);
        }

        [Test]
        public void PoolBorrowCannotBeDisposedAsAnOrdinaryFsm()
        {
            using var pool = SafeObjectPool<Fsm<FsmStateId>>.Instance;
            var machine = Fsm<FsmStateId>.Allocate();
            Assert.Throws<InvalidOperationException>(machine.Dispose);
            Assert.That(machine.IsRecycled, Is.False);
            Assert.That(pool.Recycle(machine), Is.True);
            machine.RecycleToCache();
            Assert.That(pool.CurStoreCount, Is.EqualTo(1));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FsmRetainsCallbackReturnGateAndFailedExitIsIsolatedRatherThanRetried(bool failExit)
        {
            var fsm = Fsm<FsmStateId>.Allocate();
            var pool = SafeObjectPool<Fsm<FsmStateId>>.Instance;
            var exits = 0;
            var state = new CustomState<FsmStateId>()
                .OnUpdate(() => Assert.Throws<InvalidOperationException>(fsm.RecycleToCache))
                .OnExit(() =>
                {
                    exits++;
                    if (failExit)
                    {
                        throw new InvalidOperationException("exit");
                    }
                });
            try
            {
                fsm.AddState(FsmStateId.Active, state);
                Assert.That(fsm.SetUp(FsmStateId.Active), Is.True);
                fsm.Update();
                Assert.That(fsm.IsRecycled, Is.False);
                if (failExit)
                {
                    Assert.Throws<InvalidOperationException>(fsm.RecycleToCache);
                    Assert.That(fsm.StateCount, Is.EqualTo(1), "隔离不等于已完成领域 Exit/DeInit。");
                }
                else
                {
                    fsm.RecycleToCache();
                    Assert.That(fsm.CurrentState, Is.Null);
                    Assert.That(fsm.StateCount, Is.Zero);
                }
                Assert.That(fsm.IsRecycled, Is.True);
                fsm.RecycleToCache();
                Assert.That(exits, Is.EqualTo(1));
                var next = Fsm<FsmStateId>.Allocate();
                Assert.That(ReferenceEquals(next, fsm), Is.EqualTo(!failExit));
                next.RecycleToCache();
            }
            finally
            {
                state.DeInit();
                pool.Dispose();
            }
        }

        public sealed class SafeItem : IOfPool
        {
            public bool IsRecycled
            {
                get; set;
            }
            internal Action Recycled;
            internal Action Allocated;
            internal int Hooks;
            public void OnRecycle()
            {
                Hooks++;
                Recycled?.Invoke();
            }
            public void OnAllocate() => Allocated?.Invoke();
        }

        private SafeObjectPool<SafeItem> _safe;

        [SetUp]
        public void SetUp()
        {
            _safe = SafeObjectPool<SafeItem>.Instance;
            _safe.Clear();
            _safe.MaxPoolSize = 20;
            _safe.SetFactoryMethod(() => new SafeItem());
        }

        [TearDown]
        public void TearDown() => _safe.Dispose();

        [Test]
        public void ExplicitUnboundedFifoResetsDuringPrewarmOnlyOnce()
        {
            var resets = 0;
            using var pool = new ObjectPool<object>(() => new object(), reset: item => resets++, maxPoolSize: -1);
            pool.Prewarm(25);
            Assert.That(pool.CurStoreCount, Is.EqualTo(25));
            Assert.That(resets, Is.EqualTo(25));
            pool.Clear();
            var first = pool.Allocate();
            var second = pool.Allocate();
            pool.Recycle(first);
            pool.Recycle(second);
            Assert.That(pool.Allocate(), Is.SameAs(first));
            Assert.That(pool.Allocate(), Is.SameAs(second));
            Assert.That(resets, Is.EqualTo(27));
            Assert.That(pool.Recycle(null), Is.False);
            Assert.That(resets, Is.EqualTo(27));
        }

        [Test]
        public void SafeZeroInitDisablesIdleCacheButKeepsDomainBorrowHooks()
        {
            int created = 0;
            _safe.SetFactoryMethod(() => { created++; return new SafeItem(); });
            _safe.Init(0, 25);
            Assert.That(created, Is.Zero);
            Assert.That(_safe.CurStoreCount, Is.Zero);
            var rental = _safe.Rent(out var item);
            Assert.That(item.IsRecycled, Is.False);
            rental.Dispose();
            Assert.That(item.IsRecycled, Is.True);
            Assert.That(item.Hooks, Is.EqualTo(1));
            Assert.That(_safe.CurStoreCount, Is.Zero);
            _safe.Init(-1, 25);
            Assert.That(_safe.CurStoreCount, Is.EqualTo(25));
            Assert.Throws<ArgumentOutOfRangeException>(() => _safe.Init(-2, 0));
            Assert.That(_safe.MaxPoolSize, Is.EqualTo(-1));
            Assert.That(_safe.CurStoreCount, Is.EqualTo(25));
        }

        [Test]
        public void ObjectPoolRejectsDuplicatesAndIsolatesFailedReset()
        {
            var fail = false;
            using var pool = new ObjectPool<object>(() => new object(), reset: item =>
            {
                if (fail)
                {
                    throw new InvalidOperationException();
                }
            });
            var value = pool.Allocate();
            Assert.That(pool.Recycle(value), Is.True);
            Assert.That(pool.Recycle(value), Is.False);
            Assert.That(pool.Allocate(), Is.SameAs(value));
            fail = true;
            Assert.Throws<InvalidOperationException>(() => pool.Recycle(value));
            Assert.That(pool.Recycle(value), Is.False);
            Assert.That(pool.CurStoreCount, Is.Zero);
            Assert.That(pool.Allocate(), Is.Not.SameAs(value));
            Assert.Throws<InvalidOperationException>(() => pool.Recycle(new object()));
        }

        [Test]
        public void ObjectPoolSupportsBoundedLifoAndResetsDiscardedItems()
        {
            var resets = 0;
            using var pool = new ObjectPool<object>(() => new object(), reset: _ => resets++,
                maxPoolSize: 2, cacheOrder: PoolCacheOrder.Lifo);
            var first = pool.Allocate();
            var second = pool.Allocate();
            var discarded = pool.Allocate();
            Assert.That(pool.Recycle(first), Is.True);
            Assert.That(pool.Recycle(second), Is.True);
            Assert.That(pool.Recycle(discarded), Is.False);
            Assert.That(resets, Is.EqualTo(3));
            Assert.That(pool.CurStoreCount, Is.EqualTo(2));
            Assert.That(pool.Allocate(), Is.SameAs(second));
            Assert.That(pool.Allocate(), Is.SameAs(first));
            Assert.That(pool.Allocate(), Is.Not.SameAs(discarded));
        }

        [TestCase(PoolCacheOrder.Fifo)]
        [TestCase(PoolCacheOrder.Lifo)]
        public void AllocationAndShrinkUseTheSelectedOrderWithoutCleaning(PoolCacheOrder order)
        {
            var hooks = 0;
            using var pool = new ObjectPool<object>(() => new object(), reset: item => hooks++, cacheOrder: order);
            var first = pool.Allocate();
            var second = pool.Allocate();
            pool.Recycle(first);
            pool.Recycle(second);
            pool.MaxPoolSize = 1;
            Assert.That(pool.Allocate(), Is.SameAs(order == PoolCacheOrder.Fifo ? second : first));
            Assert.That(hooks, Is.EqualTo(2));
        }

        [Test]
        public void RawPrewarmSkipsNullWithoutResetAndRespectsTargetAndCapacity()
        {
            var calls = 0;
            using var pool = new ObjectPool<object>(() =>
            {
                calls++;
                return null;
            },
                reset: item => throw new InvalidOperationException(), maxPoolSize: 2, cacheOrder: PoolCacheOrder.Lifo);
            Assert.That(pool.Prewarm(-1, PoolPrewarmMode.Raw), Is.Zero);
            Assert.That(pool.Prewarm(int.MinValue, PoolPrewarmMode.Raw), Is.Zero);
            Assert.That(pool.Prewarm(5, PoolPrewarmMode.Raw), Is.Zero);
            Assert.That(calls, Is.EqualTo(2));
            Assert.That(pool.Allocate(), Is.Null);
            Assert.That(calls, Is.EqualTo(3));
            pool.SetFactoryMethod(() => new object());
            Assert.That(pool.Prewarm(5, PoolPrewarmMode.Raw), Is.EqualTo(2));
            Assert.That(pool.Prewarm(2, PoolPrewarmMode.Raw), Is.Zero);
        }

        [Test]
        public void PrewarmUsesFiniteNullFactoryCallsAndFailuresPropagate()
        {
            var calls = 0;
            using var pool = new ObjectPool<object>(() =>
            {
                calls++;
                return null;
            });
            Assert.That(pool.Prewarm(3), Is.Zero);
            Assert.That(calls, Is.EqualTo(3));
            pool.SetFactoryMethod(() => throw new InvalidOperationException());
            Assert.Throws<InvalidOperationException>(() => pool.Allocate());
            Assert.Throws<InvalidOperationException>(() => pool.Prewarm(1));
            pool.SetObjectFactory(null);
            Assert.That(pool.Prewarm(0), Is.Zero);
            Assert.Throws<InvalidOperationException>(() => pool.Allocate());
        }

        [TestCase(PoolCacheOrder.Fifo)]
        [TestCase(PoolCacheOrder.Lifo)]
        public void ClearSnapshotsBeforeCallbacksAndLeavesReentrantCacheIntact(PoolCacheOrder order)
        {
            using var pool = new ObjectPool<object>(() => new object(), cacheOrder: order);
            var first = pool.Allocate();
            var second = pool.Allocate();
            var replacement = pool.Allocate();
            pool.Recycle(first);
            pool.Recycle(second);
            var callbacks = 0;
            pool.Clear(item =>
            {
                if (callbacks++ == 0)
                {
                    Assert.That(pool.CurStoreCount, Is.Zero);
                    pool.Recycle(replacement);
                }
            });
            Assert.That(callbacks, Is.EqualTo(2));
            Assert.That(pool.Allocate(), Is.SameAs(replacement));
        }

        [Test]
        public void CapacityDecisionPrecedesCleanupEvenWhenCleanupReenters()
        {
            Action<object> prepare = null;
            using var pool = new ObjectPool<object>(() => new object(), reset: item => prepare?.Invoke(item), maxPoolSize: 1);
            var first = pool.Allocate();
            var second = pool.Allocate();
            pool.Recycle(first);
            prepare = item =>
            {
                pool.Allocate();
            };
            Assert.That(pool.Recycle(second), Is.False);
            Assert.That(pool.CurStoreCount, Is.Zero);
        }

        [Test]
        public void SafeMarksBeforeHooksRejectsReentrancyAndCleansFullCacheOnlyOnce()
        {
            _safe.MaxPoolSize = 1;
            var cached = _safe.Allocate();
            var discarded = _safe.Allocate();
            cached.Recycled = () =>
            {
                Assert.That(cached.IsRecycled, Is.True);
                Assert.That(_safe.Recycle(cached), Is.False);
            };
            Assert.That(_safe.Recycle(cached), Is.True);
            Assert.That(_safe.Recycle(discarded), Is.False);
            Assert.That(discarded.IsRecycled, Is.True);
            Assert.That(_safe.Recycle(discarded), Is.False);
            Assert.That(discarded.Hooks, Is.EqualTo(1));
            cached.Allocated = () => Assert.That(cached.IsRecycled, Is.False);
            Assert.That(_safe.Allocate(), Is.SameAs(cached));
            Assert.That(_safe.Recycle(null), Is.False);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SafeIsolatesFailedHooksWithOrWithoutCapacity(bool full)
        {
            _safe.MaxPoolSize = 1;
            var item = _safe.Allocate();
            if (full)
            {
                _safe.Recycle(_safe.Allocate());
            }

            item.Recycled = () => throw new InvalidOperationException();
            Assert.Throws<InvalidOperationException>(() => _safe.Recycle(item));
            Assert.That(item.IsRecycled, Is.True);
            item.IsRecycled = false;
            Assert.That(_safe.Recycle(item), Is.False);
            Assert.That(_safe.CurStoreCount, Is.EqualTo(full ? 1 : 0));
        }

        [Test]
        public void SafePrewarmUnmarksFactoryObjectsAndIgnoresNullWithFiniteAttempts()
        {
            var calls = 0;
            _safe.SetFactoryMethod(() => ++calls == 1 ? null : new SafeItem { IsRecycled = true });
            Assert.That(_safe.Prewarm(3), Is.EqualTo(2));
            Assert.That(calls, Is.EqualTo(3));
            var item = _safe.Allocate();
            Assert.That(item.Hooks, Is.EqualTo(1));
            Assert.That(item.IsRecycled, Is.False);
            _safe.Clear();
            _safe.SetFactoryMethod(() => null);
            Assert.That(_safe.TryAllocate(out item), Is.False);
        }

        [Test]
        public void SafeClearAndDisposeDoNotTouchBorrowedObjectsOrRepeatHooks()
        {
            var borrowed = _safe.Allocate();
            var cached = _safe.Allocate();
            _safe.Recycle(cached);
            _safe.Clear();
            Assert.That(cached.IsRecycled, Is.True);
            Assert.That(cached.Hooks, Is.EqualTo(1));
            Assert.That(borrowed.IsRecycled, Is.False);
            _safe.Dispose();
            Assert.That(SafeObjectPool<SafeItem>.Instance, Is.Not.SameAs(_safe));
            Assert.That(SafeObjectPool<SafeItem>.Instance.CurStoreCount, Is.Zero);
            var current = SafeObjectPool<SafeItem>.Instance;
            _safe.Dispose();
            Assert.That(SafeObjectPool<SafeItem>.Instance, Is.SameAs(current));
            Assert.Throws<InvalidOperationException>(() => current.Recycle(borrowed));
            Assert.That(borrowed.IsRecycled, Is.False);
            Assert.That(_safe.Recycle(borrowed), Is.False);
            Assert.That(borrowed.IsRecycled, Is.True);
            Assert.That(borrowed.Hooks, Is.EqualTo(1));
            Assert.Throws<ObjectDisposedException>(() => _safe.Allocate());
            current.Dispose();
        }

        [Test]
        public void SafeRawPrewarmMarksIdleWithoutLifecycleAndColdHotHooksRejectReturnDuringAllocation()
        {
            var allocations = new List<SafeItem>();
            var created = new List<SafeItem>();
            _safe.SetFactoryMethod(() =>
            {
                var item = new SafeItem();
                created.Add(item);
                item.Allocated = () =>
                {
                    allocations.Add(item);
                    Assert.That(item.IsRecycled, Is.False);
                    Assert.That(_safe.Recycle(item), Is.False);
                };
                return item;
            });
            Assert.That(_safe.Prewarm(1, PoolPrewarmMode.Raw), Is.EqualTo(1));
            Assert.That(created, Has.Count.EqualTo(1));
            var hot = created[0];
            Assert.That(allocations, Is.Empty);
            Assert.That(hot.IsRecycled, Is.True);
            Assert.That(hot.Hooks, Is.Zero);
            Assert.That(_safe.Allocate(), Is.SameAs(hot));
            var cold = _safe.Allocate();
            Assert.That(cold, Is.Not.SameAs(hot));
            Assert.That(_safe.Recycle(hot), Is.True);
            Assert.That(_safe.Allocate(), Is.SameAs(hot));
            CollectionAssert.AreEqual(new[] { hot, cold, hot }, allocations);
            Assert.That(hot.Hooks, Is.EqualTo(1));
        }

        [Test]
        public void SafeFailedAllocationAndDisposeInsideHookNeverDeliverOrCacheTheObject()
        {
            var item = new SafeItem { Allocated = () => throw new InvalidOperationException("allocate") };
            _safe.SetFactoryMethod(() => item);
            Assert.Throws<InvalidOperationException>(() => _safe.Allocate());
            Assert.That(item.IsRecycled, Is.True);
            Assert.That(_safe.Recycle(item), Is.False);
            Assert.That(_safe.CurStoreCount, Is.Zero);
            item = new SafeItem { Allocated = () => _safe.Dispose() };
            _safe.SetFactoryMethod(() => item);
            Assert.Throws<ObjectDisposedException>(() => _safe.Allocate());
            Assert.That(item.IsRecycled, Is.True);
            Assert.That(_safe.Recycle(item), Is.False);
        }

        [Test]
        public void ClearAttemptsEveryCallbackAndLeavesAllSnapshotObjectsRetired()
        {
            var expected = new Dictionary<object, Exception>();
            using var pool = new ObjectPool<object>(() =>
            {
                var item = new object();
                expected.Add(item, new InvalidOperationException("clear callback"));
                return item;
            });
            pool.Prewarm(3);
            var recycleResults = new List<bool>();
            var failure = Assert.Throws<AggregateException>(() => pool.Clear(item =>
            {
                recycleResults.Add(pool.Recycle(item));
                throw expected[item];
            }));
            CollectionAssert.AreEqual(new[] { false, false, false }, recycleResults);
            CollectionAssert.AreEquivalent(expected.Values, failure.InnerExceptions);
            Assert.That(pool.CurStoreCount, Is.Zero);
        }
    }
}
