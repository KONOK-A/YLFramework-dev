using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AddressableAssets.Initialization;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.ResourceManagement.Util;
using UnityEngine.U2D;
using YLFramework.Resource;

namespace YLFramework.Tests.EditMode
{
    [Category("YL.Special.ResourceUpdates")]
    public sealed class ResourceContentCatalogTests
    {
        private const string RuntimeRoot = "G:/Project/StreamingAssets/aa";
        private const string Parent = ResourceContentCatalog.RuntimeToken + "/root.bundle";
        private const string Child = ResourceContentCatalog.RuntimeToken + "/child.bundle";

        [Test]
        public void OfficialCatalogRoundTripReadsLocatorAndProviderRegistration()
        {
            const string Key = "catalog-test/root";
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") +
                Path.GetExtension(ResourceContentCatalog.CatalogName));
            var providerId = typeof(AssetBundleProvider).FullName;
            var data = ResourceContentCatalog.CreateCatalogData(new[]
            {
                new ContentCatalogDataEntry(typeof(IAssetBundleResource), Parent, providerId, new object[] { Key })
            }, ResourceContentCatalog.CatalogId);
            data.BuildResultHash = "catalog-test";
            data.ResourceProviderData.Add(ObjectInitializationData.CreateSerializedInitializationData<AssetBundleProvider>(providerId));

            try
            {
                File.WriteAllBytes(path, ResourceContentCatalog.SerializeCatalogData(data));
                var restored = ResourceContentCatalog.ReadCatalogData(path);
                Assert.That(restored.GetType(), Is.EqualTo(ResourceContentCatalog.CatalogDataType));
                Assert.That(restored.BuildResultHash, Is.EqualTo(data.BuildResultHash));
                Assert.That(restored.ResourceProviderData.Count, Is.EqualTo(1));
                Assert.That(restored.ResourceProviderData[0].Id, Is.EqualTo(providerId));
                Assert.That(restored.ResourceProviderData[0].ObjectType.Value, Is.EqualTo(typeof(AssetBundleProvider)));
                var locator = ResourceContentCatalog.CreateLocator(restored);
                Assert.That(locator.LocatorId, Is.EqualTo(ResourceContentCatalog.CatalogId));
                Assert.That(locator.Locate(Key, typeof(IAssetBundleResource), out var locations), Is.True);
                Assert.That(locations.Count, Is.EqualTo(1));
                Assert.That(locations[0].ProviderId, Is.EqualTo(providerId));

                var otherExtension = Path.GetExtension(path) == ".bin" ? ".json" : ".bin";
                Assert.Throws<InvalidDataException>(() => ResourceContentCatalog.ReadCatalogData(Path.ChangeExtension(path, otherExtension)));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Test]
        public void SignedStartupSettingsRequireTheExactOfficialCatalogProviderAndDataType()
        {
            const string Platform = "StandaloneWindows64";
            const string Route = ResourceContentCatalog.RuntimeToken + "/" + ResourceContentCatalog.CatalogName;
            var settings = new ResourceManagerRuntimeData
            {
                AddressablesVersion = ResourceContentCatalog.AddressablesVersion,
                BuildTarget = Platform,
                DisableCatalogUpdateOnStartup = true
            };

            void RequireSettings(Type provider, Type dataType)
            {
                settings.CatalogLocations.Clear();
                settings.CatalogLocations.Add(new ResourceLocationData(new[] { ResourceContentCatalog.CatalogId }, Route,
                    provider, dataType, Array.Empty<string>()));
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(JsonUtility.ToJson(settings)));
                ResourceContentCatalog.RequireStartupSettings(stream, Route, Platform);
            }

            Assert.DoesNotThrow(() => RequireSettings(ResourceContentCatalog.CatalogProviderType, ResourceContentCatalog.CatalogDataType));
            Assert.Throws<InvalidDataException>(() =>
                RequireSettings(typeof(JsonAssetProvider), ResourceContentCatalog.CatalogDataType));
            Assert.Throws<InvalidDataException>(() =>
                RequireSettings(ResourceContentCatalog.CatalogProviderType, typeof(TextAsset)));
        }

        [Test]
        public void CanonicalizesLocalRoutesAndKeepsBundleDependencyEdges()
        {
            var child = Bundle(RuntimeRoot + "/child.bundle");
            var parent = Bundle(Parent, child);
            var locator = new ResourceLocationMap("test-catalog");
            locator.Add("material", new ResourceLocationBase("material", "Assets/Material.txt",
                typeof(BundledAssetProvider).FullName, typeof(TextAsset), parent));

            var catalog = ResourceContentCatalog.InspectLocator(locator, RuntimeRoot);

            Assert.That(catalog.BundleRoutes.Keys, Is.EquivalentTo(new[] { Parent, Child }));
            Assert.That(catalog.BundleRoutes[Parent], Is.EqualTo(new[] { Child }));
            Assert.That(catalog.BundleRoutes[Child], Is.Empty);
        }

        [Test]
        public void ProjectsOfficialFlattenedAssetDependenciesOntoTheOwningBundle()
        {
            var child = Bundle(Child);
            var owner = Bundle(Parent);
            var locator = new ResourceLocationMap("packed-asset");
            locator.Add("chapter", new ResourceLocationBase("chapter", "Assets/Chapter.txt",
                typeof(BundledAssetProvider).FullName, typeof(TextAsset), owner, child));

            var catalog = ResourceContentCatalog.InspectLocator(locator, RuntimeRoot);

            Assert.That(catalog.BundleRoutes[Parent], Is.EqualTo(new[] { Child }));
            Assert.That(catalog.BundleRoutes[Child], Is.Empty);
        }

        [Test]
        public void StockPackedSceneRetainsItsOwningBundleAndDependencies()
        {
            var locator = new ResourceLocationMap("packed-scene");
            locator.Add("chapter", new ResourceLocationBase("chapter", "Assets/Chapter.unity",
                typeof(BundledAssetProvider).FullName, typeof(SceneInstance), Bundle(Parent), Bundle(Child)));

            var catalog = ResourceContentCatalog.InspectLocator(locator, RuntimeRoot);

            Assert.That(catalog.BundleRoutes[Parent], Is.EqualTo(new[] { Child }));
        }

        [Test]
        public void StockInstalledBundleCanOmitDownloadOptions()
        {
            var stripped = Bundle(Parent);
            stripped.Data = null;
            var locator = new ResourceLocationMap("stripped-local");
            locator.Add("root", stripped);

            var catalog = ResourceContentCatalog.InspectLocator(locator, RuntimeRoot);

            Assert.That(catalog.BundleRoutes.Keys, Is.EqualTo(new[] { Parent }));
        }

        [Test]
        public void StockRemoteBundleStillRequiresDownloadOptions()
        {
            var stripped = Bundle("https://example.invalid/remote.bundle");
            stripped.Data = null;
            var locator = new ResourceLocationMap("stripped-remote");
            locator.Add("remote", stripped);

            Assert.Throws<InvalidDataException>(() => ResourceContentCatalog.InspectLocator(locator, RuntimeRoot));
        }

        [Test]
        public void DynamicSpriteUsesItsSignedAtlasAliasAndTheOfficialProvider()
        {
            var atlas = new ResourceLocationBase("main-atlas", "Assets/Icons.spriteatlas",
                typeof(BundledAssetProvider).FullName, typeof(SpriteAtlas), Bundle(Parent));
            var locator = new ResourceLocationMap("packed-atlas");
            locator.Add("icons", atlas);
            var catalog = ResourceContentCatalog.InspectLocator(locator, RuntimeRoot);
            var sprite = new ResourceLocationBase("icons[star]", "Assets/Icons.spriteatlas[star]",
                typeof(AtlasSpriteProvider).FullName, typeof(Sprite), atlas);
            var unlisted = new ResourceLocationBase("unlisted[star]", sprite.InternalId,
                sprite.ProviderId, typeof(Sprite), atlas);

            using var manager = new ResourceManager();
            manager.ResourceProviders.Add(new AtlasSpriteProvider());
            Assert.That(catalog.GetAtlasSpriteId(sprite, RuntimeRoot, manager), Is.EqualTo(sprite.InternalId));
            Assert.Throws<InvalidDataException>(() => catalog.GetAtlasSpriteId(unlisted, RuntimeRoot, manager));
        }

        [Test]
        public void RefusesTwoEquivalentBundleLocationsWithDifferentRequestOptions()
        {
            var locator = new ResourceLocationMap("test-catalog");
            var alternate = Bundle(RuntimeRoot + "/root.bundle");
            ((AssetBundleRequestOptions)alternate.Data).Crc = 42;
            locator.Add("root", Bundle(Parent));
            locator.Add("alias", alternate);

            Assert.Throws<InvalidDataException>(() => ResourceContentCatalog.InspectLocator(locator, RuntimeRoot));
        }

        [Test]
        public void RefusesCustomProviderByDefault()
        {
            var locator = new ResourceLocationMap("test-catalog");
            locator.Add("root", new ResourceLocationBase("root", Parent, "custom-provider", typeof(TextAsset)));

            Assert.Throws<InvalidDataException>(() => ResourceContentCatalog.InspectLocator(locator, RuntimeRoot));
        }

        private static ResourceLocationBase Bundle(string id, params IResourceLocation[] dependencies) =>
            new ResourceLocationBase(id, id, typeof(AssetBundleProvider).FullName, typeof(IAssetBundleResource), dependencies)
            {
                Data = new AssetBundleRequestOptions { BundleName = Path.GetFileNameWithoutExtension(id), BundleSize = 128 }
            };
    }
}
