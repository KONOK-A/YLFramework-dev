using System;
using System.Collections.Generic;
using NUnit.Framework;
using YLFramework.DependencyInjection;

namespace YLFramework.Foundation.Tests
{
    public class IOCRegistrationTests
    {
        private interface IService
        {
        }

        private sealed class Service : IService
        {
        }

        private sealed class OtherService : IService
        {
        }

        private sealed class Cycle
        {
            public Cycle(Cycle self)
            {
            }
        }

        private sealed class ThrowingConstructor
        {
            public ThrowingConstructor() => throw new InvalidOperationException("construction");
        }

        private sealed class Consumer
        {
            [Inject]
            public IService Dependency
            {
                get; set;
            }
        }

        [Test]
        public void SnapshotKeepsNamesInstancesAndRelationsAcrossReplacementAndClear()
        {
            IIOCContainer container = new IOCContainer();
            var original = new Service();
            container.Register<IService, Service>();
            container.RegisterInstance<IService>(original, "first");
            container.RegisterRelation<Consumer, IService, Service>();
            var snapshot = container.GetRegistrationSnapshot();
            container.Register<IService, OtherService>("");
            container.RegisterInstance<IService>(new OtherService(), "first");
            container.RegisterRelation<Consumer, IService, OtherService>();

            Assert.That(container.Resolve<IService>(), Is.TypeOf<OtherService>());
            Assert.That(container.Resolve<IService>("first"), Is.TypeOf<OtherService>());
            Assert.That(container.ResolveRelation<Consumer, IService>(), Is.TypeOf<OtherService>());
            container.Clear();
            Assert.That(container.GetRegistrationSnapshot().Instances, Is.Empty);
            Assert.That(container.IsRegistered<IService>(), Is.False);
            Assert.That(snapshot.Mappings[Tuple.Create(typeof(IService), (string)null)], Is.EqualTo(typeof(Service)));
            Assert.That(snapshot.Instances[Tuple.Create(typeof(IService), "first")], Is.SameAs(original));
            Assert.That(snapshot.RelationshipMappings[Tuple.Create(typeof(Consumer), typeof(IService))],
                Is.EqualTo(typeof(Service)));
            Assert.Throws<NotSupportedException>(() =>
                ((IDictionary<Tuple<Type, string>, object>)snapshot.Instances).Clear());
            Assert.That(snapshot.Instances.Count, Is.EqualTo(1));
        }

        [Test]
        public void ExplicitNullIsRegisteredAndOverridesMappingWithoutConstructing()
        {
            var container = new IOCContainer();
            container.Register<IService, Service>();
            container.RegisterInstance<IService>(null, "");
            Assert.That(container.IsRegistered<IService>(), Is.True);
            Assert.That(container.TryResolve<IService>(out var value), Is.False);
            Assert.That(value, Is.Null);
            var key = Tuple.Create(typeof(IService), (string)null);
            var snapshot = container.GetRegistrationSnapshot();
            Assert.That(snapshot.Instances.ContainsKey(key), Is.True);
            Assert.That(snapshot.Instances[key], Is.Null);
            Assert.That(snapshot.Instances.ContainsKey(Tuple.Create(typeof(IService), "missing")), Is.False);
            Assert.That(container.Resolve<Consumer>().Dependency, Is.Null);
        }

        [Test]
        public void SnapshotDoesNotConstructOrInjectAndResolutionKeepsItsFailureModes()
        {
            var container = new IOCContainer();
            container.Register<ThrowingConstructor>();
            Assert.That(container.GetRegistrationSnapshot().Mappings.Count, Is.EqualTo(1));
            Assert.Throws<IOCCircularDependencyException>(() => container.Resolve<Cycle>());
            var failure = Assert.Throws<IOCResolutionException>(() => container.Resolve<ThrowingConstructor>());
            Assert.That(failure.InnerException, Is.TypeOf<InvalidOperationException>());
            var consumer = new Consumer();
            Assert.Throws<IOCInjectionException>(() => container.RegisterInstance(consumer));
            Assert.That(container.Resolve<Consumer>(), Is.SameAs(consumer));
            container.Register<IService, Service>();
            container.Inject(consumer);
            Assert.That(consumer.Dependency, Is.TypeOf<Service>());
        }

        [Test]
        public void MutableRegistrationTablesAreNotPublic()
        {
            foreach (var type in new[] { typeof(IIOCContainer), typeof(IOCContainer) })
            {
                foreach (var name in new[] { "Mappings", "Instances", "RelationshipMappings" })
                {
                    Assert.That(type.GetProperty(name), Is.Null, name);
                }
            }
        }
    }
}
