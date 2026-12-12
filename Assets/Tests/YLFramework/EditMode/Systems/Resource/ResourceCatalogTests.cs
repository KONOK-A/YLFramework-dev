using System;
using NUnit.Framework;
using UnityEngine;
using YLFramework.Resource;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Module.Resource")]
    public class ResourceCatalogTests
    {
        [Test]
        public void ResourceSourceIdentityIsSeparateFromExceptionDiagnosticSource()
        {
            var address = new ResourceAddress("fixture", "Text/Message");
            var cause = new InvalidOperationException("Original failure");
            var error = new ResourceException(ResourceError.LoadFailed, "Resource failure", cause, address,
                sourceId: ResourceSourceId.Resources);
            ((Exception)error).Source = "Caller.Component";
            Assert.That(error.SourceId, Is.EqualTo(ResourceSourceId.Resources));
            Assert.That(error.Source, Is.EqualTo("Caller.Component"));
            Assert.That(((Exception)error).Source, Is.EqualTo("Caller.Component"));
            Assert.That(error.Address, Is.EqualTo(address));
            Assert.That(error.InnerException, Is.SameAs(cause));
        }

        [Test]
        public void AssetLeaseTypesMustBeCompiledUnityObjects()
        {
            var argument = typeof(AssetLease<>).GetGenericArguments()[0];
            Assert.That(argument.GetGenericParameterConstraints(), Does.Contain(typeof(UnityEngine.Object)));
            Assert.DoesNotThrow(() => typeof(AssetLease<>).MakeGenericType(typeof(TextAsset)));
            Assert.Throws<ArgumentException>(() => typeof(AssetLease<>).MakeGenericType(typeof(string)));
        }

        [Test]
        public void AddressesPreserveOrdinalProjectAndPathIdentity()
        {
            var type = typeof(ResourceAddress);
            var first = new ResourceAddress("fixture", "Text/Message");
            var same = new ResourceAddress("fixture", "Text/Message");
            var differentCase = new ResourceAddress("fixture", "text/Message");
            var differentProjectCase = new ResourceAddress("Fixture", "Text/Message");
            Assert.That(first, Is.EqualTo(same));
            Assert.That(first, Is.Not.EqualTo(differentCase));
            Assert.That(first, Is.Not.EqualTo(differentProjectCase));
            Assert.That(first.GetHashCode(), Is.EqualTo(same.GetHashCode()));
            Assert.That(first.ToKey(), Is.EqualTo("fixture/Text/Message"));
            Assert.That(first.ToString(), Is.EqualTo("fixture:Text/Message"));
            Assert.That(type.IsValueType, Is.True);
            Assert.That(default(ResourceAddress).IsValid, Is.False);
            var invalid = Assert.Throws<ResourceException>(() => default(ResourceAddress).ToKey());
            Assert.That(invalid.Kind, Is.EqualTo(ResourceError.InvalidAddress));
            foreach (var property in type.GetProperties())
            {
                Assert.That(property.SetMethod, Is.Null);
            }
        }

        [TestCase("", "text")]
        [TestCase("../fixture", "text")]
        [TestCase("fixture", "")]
        [TestCase("fixture", "../text")]
        [TestCase("fixture", "folder\\text")]
        public void InvalidAddressesAreRejectedRatherThanNormalized(string project, string path)
        {
            Assert.Throws<ArgumentException>(() => new ResourceAddress(project, path));
        }
    }
}
