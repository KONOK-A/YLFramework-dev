using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using YLFramework.Pooling;
using YLFramework.Events;
using ModelSnapshot = System.ValueTuple<YLFramework.Core.Model, object>;

namespace YLFramework.Core.Tests
{
    public class CoreTemporaryCollectionTests
    {
        private sealed class ProbeModule : Module
        {
        }

        private ProbeModule _module;

        private ProbeModule StartModule()
        {
            Assert.That(ModuleManager.GetModule<ProbeModule>(), Is.Null);
            return _module = ModuleManager.Start<ProbeModule>();
        }

        [TearDown]
        public void CloseModule()
        {
            _module?.Close();
            _module = null;
        }

        private sealed class ProbeModel : Model
        {
            public Exception ExitError;
            public Action ExitAction;
            public int ExitCount;

            protected override void OnExit()
            {
                ExitCount++;
                ExitAction?.Invoke();
                if (ExitError != null)
                {
                    throw ExitError;
                }
            }
        }

        private class ProbeController : Controller
        {
            public Action ExitAction;
            public int ExitCount;

            protected override void OnExit()
            {
                ExitCount++;
                ExitAction?.Invoke();
            }
        }

        private sealed class OtherController : ProbeController
        {
        }

        private static ObjectPool<List<T>> Pool<T>() => (ObjectPool<List<T>>)typeof(ListPool<T>)
            .GetField("_pool", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);

        [Test]
        public void ClearKeysTerminatesOldSnapshotAndAllowsNewSignaturesWithoutDisposingDefault()
        {
            var instance = typeof(EventBus).GetField("_default", BindingFlags.Static | BindingFlags.NonPublic);
            var previous = instance.GetValue(null);
            var bus = new EventBus();
            instance.SetValue(null, bus);
            try
            {
                var calls = new List<string>();
                bus.Register(101, () =>
                {
                    calls.Add("clear");
                    bus.ClearKeys();
                });
                var oldToken = bus.Register(101, () => calls.Add("old snapshot"));
                bus.Register(102, () => calls.Add("old other key"));
                bus.Register("101", () => calls.Add("old string key"));
                bus.Send(101);
                bus.Send(102);
                bus.Send("101");

                Assert.That(calls, Is.EqualTo(new[] { "clear" }));
                Assert.That(bus.KeyCount, Is.Zero);
                Assert.That(bus.IsDisposed, Is.False);
                Assert.That(EventBus.Default, Is.SameAs(bus));
                bus.Register<int>(101, value => calls.Add("new " + value));
                oldToken.Unregister();
                oldToken.Unregister();
                bus.Send(101, 7);
                Assert.That(calls, Is.EqualTo(new[] { "clear", "new 7" }));
                bus.ClearKeys();
                bus.ClearKeys();
                Assert.That(bus.KeyCount, Is.Zero);
                Assert.That(EventBus.Default, Is.SameAs(bus));
            }
            finally
            {
                bus.Dispose();
                instance.SetValue(null, previous);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ClearModelKeepsSameInstanceRegisteredAgainDuringExit(bool typed)
        {
            var module = StartModule();
            var first = new ProbeModel();
            var second = new ProbeModel();
            module.AddModel(first);
            module.AddModel(second);
            ProbeModel retained = null;
            first.ExitAction = () => RegisterAgain(second);
            second.ExitAction = () => RegisterAgain(first);
            if (typed)
            {
                module.ClearModel<ProbeModel>();
            }
            else
            {
                module.ClearModel();
            }

            Assert.That(first.ExitCount, Is.EqualTo(1));
            Assert.That(second.ExitCount, Is.EqualTo(1));
            Assert.That(retained, Is.Not.Null);
            Assert.That(module.GetModel<ProbeModel>(), Is.SameAs(retained));
            module.ClearModel();
            Assert.That(retained.ExitCount, Is.EqualTo(2));

            void RegisterAgain(ProbeModel other)
            {
                first.ExitAction = second.ExitAction = null;
                module.RemoveModel(other);
                module.AddModel(other);
                retained = other;
            }
        }

        [Test]
        public void ClearControllerKeepsSameInstanceRegisteredAgainDuringExit()
        {
            var module = StartModule();
            var first = new ProbeController();
            var second = new OtherController();
            module.AddController(first);
            module.AddController(second);
            ProbeController retained = null;
            first.ExitAction = () => RegisterAgain(second);
            second.ExitAction = () => RegisterAgain(first);
            module.ClearController();

            Assert.That(first.ExitCount, Is.EqualTo(1));
            Assert.That(second.ExitCount, Is.EqualTo(1));
            Assert.That(retained, Is.Not.Null);
            Assert.That(module.GetController(retained.GetType()), Is.SameAs(retained));
            module.ClearController();
            Assert.That(retained.ExitCount, Is.EqualTo(2));

            void RegisterAgain(ProbeController other)
            {
                first.ExitAction = second.ExitAction = null;
                module.RemoveController(other);
                module.AddController(other);
                retained = other;
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ModelExitFailureReturnsEmptySnapshotsWithoutChangingCleanup(bool typed)
        {
            var module = StartModule();
            var failure = new InvalidOperationException("model exit failure");
            var model = new ProbeModel { ExitError = failure };
            module.AddModel(model);
            var models = ListPool<ModelSnapshot>.Allocate();
            ListPool<ModelSnapshot>.Recycle(models);
            var keys = ListPool<Type>.Allocate();
            ListPool<Type>.Recycle(keys);
            try
            {
                var error = Assert.Throws<InvalidOperationException>(() =>
                {
                    if (typed)
                    {
                        module.ClearModel(typeof(ProbeModel));
                    }
                    else
                    {
                        module.ClearModel();
                    }
                });
                Assert.That(error, Is.SameAs(failure));
                Assert.That(model.ExitCount, Is.EqualTo(1));
                Assert.That(model.Module, Is.Null);
                Assert.That(module.GetModels<ProbeModel>(), Is.Empty);
                Assert.That(models, Is.Empty);
                Assert.That(keys, Is.Empty);
                var returnedModels = ListPool<ModelSnapshot>.Allocate();
                try
                {
                    Assert.That(returnedModels, Is.SameAs(models));
                }
                finally
                {
                    ListPool<ModelSnapshot>.Recycle(returnedModels);
                }
                if (typed)
                {
                    var returnedKeys = ListPool<Type>.Allocate();
                    try
                    {
                        Assert.That(returnedKeys, Is.SameAs(keys));
                    }
                    finally
                    {
                        ListPool<Type>.Recycle(returnedKeys);
                    }
                }
            }
            finally
            {
                model.ExitError = null;
                module.RemoveModel(model);
            }
        }

        [Test]
        public void NestedModelClearUsesIndependentSnapshotsAndExitsEachModelOnce()
        {
            var module = StartModule();
            var first = new ProbeModel();
            var second = new ProbeModel();
            module.AddModel(first);
            module.AddModel(second);
            var inner = ListPool<ModelSnapshot>.Allocate();
            var outer = ListPool<ModelSnapshot>.Allocate();
            ListPool<ModelSnapshot>.Recycle(inner);
            ListPool<ModelSnapshot>.Recycle(outer);
            var reentered = false;
            first.ExitAction = second.ExitAction = () =>
            {
                if (!reentered)
                {
                    reentered = true;
                    module.ClearModel();
                }
                else
                {
                    Assert.That(outer, Has.Count.EqualTo(2));
                    Assert.That(inner, Has.Count.EqualTo(2), "Nested cleanup must not overwrite the outer borrowed snapshot.");
                }
            };
            try
            {
                module.ClearModel();
                Assert.That(reentered, Is.True);
                Assert.That(first.ExitCount, Is.EqualTo(1));
                Assert.That(second.ExitCount, Is.EqualTo(1));
                Assert.That(module.GetModels<ProbeModel>(), Is.Empty);
                Assert.That(first.Module, Is.Null);
                Assert.That(second.Module, Is.Null);
                Assert.That(outer, Is.Empty);
                Assert.That(inner, Is.Empty);
            }
            finally
            {
                first.ExitAction = second.ExitAction = null;
                module.RemoveModel(first);
                module.RemoveModel(second);
            }
        }

        [Test]
        public void SecondModelSnapshotAllocationFailureReturnsFirstSnapshot()
        {
            var module = StartModule();
            var model = new ProbeModel();
            module.AddModel(model);
            var keys = ListPool<Type>.Allocate();
            ListPool<Type>.Recycle(keys);
            var pool = Pool<ModelSnapshot>();
            var factoryField = pool.GetType().GetField("_factory", BindingFlags.Instance | BindingFlags.NonPublic);
            var previousFactory = (IObjectFactory<List<ModelSnapshot>>)factoryField.GetValue(pool);
            var held = new List<List<ModelSnapshot>>();
            var failure = new InvalidOperationException("second snapshot allocation failure");
            try
            {
                // 暂借已有空闲项以走冷创建，结束后原样归还，不清空其他消费者的缓存。
                while (pool.CurStoreCount > 0)
                {
                    held.Add(ListPool<ModelSnapshot>.Allocate());
                }

                pool.SetFactoryMethod(() => throw failure);
                var error = Assert.Throws<InvalidOperationException>(() => module.ClearModel(typeof(ProbeModel)));
                Assert.That(error, Is.SameAs(failure));
                Assert.That(keys, Is.Empty);
                var returnedKeys = ListPool<Type>.Allocate();
                try
                {
                    Assert.That(returnedKeys, Is.SameAs(keys));
                }
                finally
                {
                    ListPool<Type>.Recycle(returnedKeys);
                }
                Assert.That(model.ExitCount, Is.Zero);
                Assert.That(model.Module, Is.SameAs(module));
                Assert.That(module.GetModel<ProbeModel>(), Is.SameAs(model));
            }
            finally
            {
                pool.SetObjectFactory(previousFactory);
                for (int i = held.Count - 1; i >= 0; i--)
                {
                    ListPool<ModelSnapshot>.Recycle(held[i]);
                }

                module.RemoveModel(model);
            }
        }
    }
}
