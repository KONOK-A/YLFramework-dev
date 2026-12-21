using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Build.DataBuilders;
#if YL_ADDRESSABLES_5
using UnityEditor.AddressableAssets.Build.DataBuilders.SchemaBuilders;
#endif
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.Build.Pipeline;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using YLFramework.Editor.Resource;

namespace YLFramework.Resource.Encryption.Editor
{
#if YL_ADDRESSABLES_5
    internal sealed class EncryptedContentBuilder : BuildScriptSchemaDriven
#else
    internal sealed class EncryptedContentBuilder : BuildScriptPackedMode
#endif
    {
        internal IReadOnlyList<AddressableAssetGroup> ProtectedGroups;
        internal string[] PlayerScenes;
        internal string ApplicationNamespace;
        internal string ReleaseId;
        internal string ReleasePrefix;
        internal bool Loopback;
        internal bool Versioned;
        internal EncryptedBundleDescription PreviousDelivery;
        internal string PreviousCatalogPath;
        internal string DeliveryCatalogPath;

        internal string RoutesSha256
        {
            get; private set;
        }
        internal string CatalogName
        {
            get; private set;
        }
        internal IReadOnlyDictionary<string, PackedBundle> Bundles => _bundles;
        internal IReadOnlyDictionary<string, AssetRoute[]> Assets => _assets;

        private readonly Dictionary<string, PackedBundle> _bundles = new Dictionary<string, PackedBundle>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _filenames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private AddressableAssetsBuildContext _context;
        private Dictionary<string, (AddressableAssetGroup Group, ContentCatalogDataEntry Entry)> _originalEntries;
        private Dictionary<string, string> _originalKeys;
        private Dictionary<string, AssetRoute[]> _assets;
        private Dictionary<ContentCatalogDataEntry, ContentCatalogDataEntry[]> _dependencies;
        private Dictionary<ContentCatalogDataEntry, object[]> _keys;
        private IResourceLocator _previousCatalog;

#if YL_ADDRESSABLES_5
        public override ISchemaBuilder[] CreateSchemaBuilders() =>
            new ISchemaBuilder[] { new EncryptedBundleSchemaBuilder(this) };

        private sealed class EncryptedBundleSchemaBuilder : BundledAssetSchemaBuilder, ISchemaBuilder
        {
            private readonly EncryptedContentBuilder _owner;

            internal EncryptedBundleSchemaBuilder(EncryptedContentBuilder owner)
            {
                _owner = owner;
            }

            Dictionary<string, List<ContentCatalogDataEntry>> ISchemaBuilder.GenerateCatalogLocations(
                AddressableAssetsBuildContext context, AddressablesPlayerBuildResult result)
            {
                var catalogs = base.GenerateCatalogLocations(context, result);
                // Addressables 5 在命名时缓存依赖下标，等官方改完所有依赖键后再插入挂载项。
                if (_owner.PreviousDelivery == null)
                {
                    foreach (var bundle in _owner._bundles.Values.Where(bundle => bundle.Binding != null))
                    {
                        _owner.SplitTransferAndMount(_owner._originalEntries[bundle.OriginalKey].Entry, bundle.Binding);
                    }
                }
                return catalogs;
            }
        }
#endif

        protected override string ProcessAllGroups(AddressableAssetsBuildContext context)
        {
            ValidateBuildSettings(context.Settings);
            var embedded = ProtectedGroups.Where(group => group.GetSchema<EncryptedBundleGroupSchema>().DeliveryMode == EncryptedBundleDeliveryMode.Embedded)
                .Select(group => group.GetSchema<BundledAssetGroupSchema>()).ToArray();
            if (embedded.Length == 0)
            {
                return base.ProcessAllGroups(context);
            }

            // 官方路径配对检查假设 RuntimePath 会将明文复制到 StreamingAssets。
            // 仅在处理分组时临时引用私有构建路径，在 SBP 读取前还原真实路由。这里使用只改内存引用的内部 setter，避免标脏配置。
            var setId = typeof(ProfileValueReference).GetProperty(nameof(ProfileValueReference.Id))?.GetSetMethod(true)
                ?? throw new InvalidDataException("Embedded delivery requires the pinned Addressables profile reference API.");
            var original = new List<(ProfileValueReference Reference, string Id)>(embedded.Length);
            try
            {
                foreach (var schema in embedded)
                {
                    if (NormalizeLoadPrefix(schema.LoadPath.GetValue(context.Settings)) != FrozenAddressablesRoutes.EmbeddedPrefix ||
                        !Path.IsPathRooted(schema.BuildPath.GetValue(context.Settings)) ||
                        string.IsNullOrEmpty(context.Settings.profileSettings.GetValueById(context.Settings.activeProfileId, schema.BuildPath.Id)))
                    {
                        throw new InvalidDataException("Embedded packing requires the canonical authored LoadPath and a private BuildPath profile reference.");
                    }
                    original.Add((schema.LoadPath, schema.LoadPath.Id));
                    setId.Invoke(schema.LoadPath, new object[] { schema.BuildPath.Id });
                }
                return base.ProcessAllGroups(context);
            }
            finally
            {
                foreach (var entry in original)
                {
                    setId.Invoke(entry.Reference, new object[] { entry.Id });
                }
            }
        }

        protected override TResult DoBuild<TResult>(AddressablesDataBuilderInput input, AddressableAssetsBuildContext context)
        {
            if ((input.PreviousContentState != null) != (PreviousDelivery != null) ||
                (PreviousDelivery != null && (string.IsNullOrEmpty(PreviousCatalogPath) || string.IsNullOrEmpty(DeliveryCatalogPath))) ||
                ProtectedGroups == null || ProtectedGroups.Count == 0 || _originalEntries != null)
            {
                throw new InvalidDataException("Expected one Addressables builder invocation for the selected delivery mode.");
            }
            CatalogName = FrozenAddressablesRoutes.CatalogName;
#if YL_ADDRESSABLES_5
            string expectedInputName = Path.GetFileNameWithoutExtension(CatalogName);
#else
            string expectedInputName = CatalogName;
#endif
            if (input.RuntimeCatalogFilename != expectedInputName)
            {
                throw new InvalidDataException("Encrypted delivery requires the default official Catalog filename.");
            }
            _context = context;
            try
            {
                if (PreviousDelivery != null)
                {
                    _previousCatalog = FrozenAddressablesRoutes.CreateLocator(ReadCatalog(PreviousCatalogPath));
                }
                TResult result = base.DoBuild<TResult>(input, context);
                if (result is AddressablesPlayerBuildResult built && string.IsNullOrEmpty(built.Error))
                {
                    if (_originalEntries == null || _bundles.Count != _originalEntries.Count ||
                        ProtectedGroups.Any(group => !_bundles.Values.Any(bundle => bundle.Binding?.GroupGuid == group.Guid)))
                    {
                        throw new InvalidDataException("Official Addressables builder did not produce the attributed protected and ordinary Bundle inventory.");
                    }
                    if (PreviousDelivery != null)
                    {
                        FinalizeUpdateCatalog();
                    }
                    RoutesSha256 = FreezeRoutes();
                }
                return result;
            }
            finally
            {
                _context = null;
            }
        }

        protected override string ConstructAssetBundleName(AddressableAssetGroup group, BundledAssetGroupSchema schema,
            BundleDetails info, string name)
        {
            if (_originalEntries == null)
            {
                CaptureSbpRoutes();
            }

            string filename = base.ConstructAssetBundleName(group, schema, info, name);
            if (Versioned && (filename.Length > 64 || filename.Any(character =>
                character is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' or '-'))))
            {
                // PackSeparately 可能把地址拼入文件名，在 Addressables 1.x 中还可能含路径分隔符。
                // 对不适合发布目录的名称生成稳定的短文件名。
                string suffix = schema.BundleNaming == BundledAssetGroupSchema.BundleNamingStyle.NoHash ? "_" + info.Hash : "";
                string logicalName = filename.Substring(0, filename.Length - ".bundle".Length - suffix.Length);
                filename = "yl-" + Hash128.Compute(logicalName) + suffix + ".bundle";
            }
            string internalName = Path.GetFileNameWithoutExtension(info.FileName);
            if (!_originalKeys.TryGetValue(internalName, out string originalKey) ||
                !_originalEntries.TryGetValue(originalKey, out var source) ||
                (group != null && source.Group != group) || source.Group.GetSchema<BundledAssetGroupSchema>() != schema ||
                !_filenames.Add(filename))
            {
                throw new InvalidDataException("Cannot uniquely attribute official Bundle " + filename + " to its SBP group and internal name.");
            }
            CheckBundleLeaf(filename);
            var location = source.Entry;
            string normalizedId = location.InternalId.Replace('\\', '/');
            string loadPrefix = NormalizeLoadPrefix(schema.LoadPath.GetValue(source.Group.Settings));
            if (normalizedId != loadPrefix + originalKey || location.Provider != schema.GetBundleCachedProviderId())
            {
                throw new InvalidDataException("Bundle options or source route differ from the original SBP location: " + internalName);
            }

            EncryptedBundleBinding binding = null;
            string hash = info.Hash.ToString();
            string installedName = filename;
            if (schema.BundleNaming == BundledAssetGroupSchema.BundleNamingStyle.NoHash)
            {
                // NoHash 保留临时目录键，但官方会从文件名和加载路由中去掉构建摘要。
                string suffix = "_" + hash + ".bundle";
                if (!filename.EndsWith(suffix, StringComparison.Ordinal) || ProtectedGroups.Contains(source.Group) ||
                    !FrozenAddressablesRoutes.IsStockLocalBundle(loadPrefix + filename, location.Provider))
                {
                    throw new InvalidDataException("The ordinary local NoHash Bundle has an unexpected Addressables builder name: " + filename);
                }
                installedName = filename.Substring(0, filename.Length - suffix.Length) + ".bundle";
                CheckBundleLeaf(installedName);
                if (!_filenames.Add(installedName))
                {
                    throw new InvalidDataException("The final ordinary local Bundle filename collides: " + installedName);
                }
            }
            string expectedId = loadPrefix + installedName;
            if (ProtectedGroups.Contains(source.Group))
            {
                if (group == null || !(location.Data is AssetBundleRequestOptions options) || options.BundleName != internalName ||
                    options.BundleSize <= 0 || !FrozenAddressablesRoutes.NoUnityCacheVersion(options.Hash) ||
                    options.UseUnityWebRequestForLocalBundles)
                {
                    throw new InvalidDataException("A protected Bundle needs official requested-asset options and a non-shared authoring group.");
                }
                var auth = group.GetSchema<EncryptedBundleGroupSchema>();
                string expectedPrefix = auth.DeliveryMode == EncryptedBundleDeliveryMode.Embedded
                    ? FrozenAddressablesRoutes.EmbeddedPrefix : ReleasePrefix;
                if (loadPrefix != expectedPrefix)
                {
                    throw new InvalidDataException("Protected Bundle LoadPath changed before official packing: " + group.Name);
                }
                binding = new EncryptedBundleBinding(ApplicationNamespace, ReleaseId, ReleasePrefix, auth.DeliveryMode, group.Guid,
                    internalName, hash, location.Provider, filename, auth.KeyId, options.BundleSize, new string('0', 64), Loopback);
                expectedId = binding.SourceId;
                // 官方下一步只替换路由末尾的旧 SBP 键。把组 GUID 加在逻辑路径中，保持源文件和后缀不变。
                location.InternalId = loadPrefix + group.Guid + "/" + originalKey;
                options.BundleSize = checked((uint)EncryptedBundleBinding.GetCipherLength(binding.PlainLength));
#if !YL_ADDRESSABLES_5
                if (PreviousDelivery == null)
                {
                    SplitTransferAndMount(location, binding);
                }
#endif
            }
            else
            {
#if YL_ADDRESSABLES_5
                // 混合下载时官方在跳过本地项前也会先检查请求选项。
                if (location.Data == null && FrozenAddressablesRoutes.IsStockLocalBundle(expectedId, location.Provider))
                {
                    location.Data = new AssetBundleRequestOptions { BundleName = internalName };
                }
#endif
                if (!(location.Data is AssetBundleRequestOptions ordinary) || ordinary.BundleName != internalName)
                {
                    throw new InvalidDataException("A stock Bundle has no attributable official options: " + filename);
                }
            }

            var packed = new PackedBundle(source.Group.Guid, group == null, originalKey, installedName, filename, hash,
                expectedId, location.Provider, binding, ReadGraph(_context.bundleToImmediateBundleDependencies, originalKey),
                ReadGraph(_context.bundleToExpandedBundleDependencies, originalKey));
            if (binding == null && !FrozenAddressablesRoutes.IsStockLocalBundle(expectedId, location.Provider) &&
                _previousCatalog != null && _previousCatalog.Locate(filename, typeof(IAssetBundleResource), out var locations) &&
                locations.Count == 1 && locations[0].PrimaryKey == filename &&
                FrozenAddressablesRoutes.IsStockBundleProvider(locations[0].ProviderId) &&
                !FrozenAddressablesRoutes.IsStockLocalBundle(
                    FrozenAddressablesRoutes.CanonicalId(locations[0].InternalId, Addressables.RuntimePath), locations[0].ProviderId))
            {
                // 官方更新沿用旧路由时可能删掉新生成的文件，须提前从 SBP 输出保留比较依据。
                string sbpPath = Path.GetFullPath(Path.Combine(source.Group.Settings.buildSettings.bundleBuildPath, originalKey));
                using var bytes = OwnedWindowsFiles.OpenRead(sbpPath);
                packed.PreviousOrdinary = locations[0];
                packed.SbpSha256 = AuthenticatedBundleStream.Hash(bytes, default);
            }
            if (!_bundles.TryAdd(internalName, packed))
            {
                throw new InvalidDataException("Duplicate official internal Bundle name: " + internalName);
            }
            return filename;
        }

        private void FinalizeUpdateCatalog()
        {
            // PostProcessBundles 之后，官方更新仍可能保留旧版路由和请求选项。
            // 先以最终官方目录为准，再推导新版的传输和挂载位置。
            // 官方 BuildPath 可以相对工程根目录。文件保护要求先明确本机绝对路径。
            string officialPath = Path.GetFullPath(Path.Combine(Addressables.BuildPath, CatalogName));
            ContentCatalogData official = ReadCatalog(officialPath);
            CheckOfficialUpdateGraph(FrozenAddressablesRoutes.CreateLocator(official));
            var prior = PreviousDelivery.Bundles.ToDictionary(row => row.Binding.SourceId, StringComparer.Ordinal);
            var priorByGroupPath = PreviousDelivery.Bundles.ToDictionary(row => row.Binding.GroupPath, StringComparer.Ordinal);
            foreach (var asset in _keys.Keys)
            {
                // 旧序列化器会把多包依赖合并成一个临时键，插入保护组挂载节点前须还原已核对的依赖图。
                asset.Dependencies.Clear();
                asset.Dependencies.AddRange(_dependencies[asset].Select(dependency => dependency.Keys[0]));
            }
            foreach (var packed in _bundles.Values)
            {
                var location = _originalEntries[packed.OriginalKey].Entry;
                string id = FrozenAddressablesRoutes.CanonicalId(location.InternalId, Addressables.RuntimePath);
                if (!(location.Data is AssetBundleRequestOptions options) || options.BundleName != packed.InternalName ||
                    location.Provider != packed.ProviderId || !Equals(location.Keys[0], packed.CatalogKey))
                {
                    throw new InvalidDataException("Official update retained Bundle metadata that differs from the audited SBP inventory: " + id);
                }
                location.Keys.RemoveRange(1, location.Keys.Count - 1);
                if (packed.Binding == null)
                {
                    var previous = packed.PreviousOrdinary;
                    bool retained = previous != null &&
                        FrozenAddressablesRoutes.CanonicalId(previous.InternalId, Addressables.RuntimePath) == id;
                    if (retained)
                    {
                        string previousNode = FrozenAddressablesRoutes.Node(previous.InternalId, previous.ProviderId,
                            previous.ResourceType, previous.Data, Addressables.RuntimePath);
                        if (previousNode != Node(location))
                        {
                            throw new InvalidDataException("Official update changed ordinary Bundle metadata at an immutable A route: " + id);
                        }
                        packed.RetainedOrdinaryRoute = id;
                        packed.ReportSourceId = id;
                    }
                    else if (id != packed.SourceId)
                    {
                        throw new InvalidDataException("Official update retained a different ordinary Bundle than the audited SBP result: " + id);
                    }
                    continue;
                }
                var binding = packed.Binding;
                if (options.BundleSize != EncryptedBundleBinding.GetCipherLength(binding.PlainLength))
                {
                    throw new InvalidDataException("Official update changed the protected Bundle length: " + id);
                }
                if (priorByGroupPath.TryGetValue(binding.GroupPath, out var original) && original.Binding.BundleHash == binding.BundleHash)
                {
                    packed.Retained = original;
                }
                if (id != packed.SourceId)
                {
                    if (!prior.TryGetValue(id, out var retained) || retained.Binding.GroupGuid != binding.GroupGuid ||
                        retained.Binding.BundleName != binding.BundleName || retained.Binding.BundleHash != binding.BundleHash ||
                        retained.Binding.RelativePath != binding.RelativePath || retained.Binding.Mode != binding.Mode ||
                        retained.Binding.PlainLength != binding.PlainLength)
                    {
                        throw new InvalidDataException("Official update retained protected content that differs from the audited SBP result: " + id);
                    }
                    packed.Retained = retained;
                }
                packed.ReportSourceId = id;
                location.InternalId = binding.SourceId;
                SplitTransferAndMount(location, binding);
            }
            byte[] bytes = FrozenAddressablesRoutes.SerializeCatalog(SortedCatalogEntries(), official);
            using var output = OwnedWindowsFiles.CreateTemporaryPinned(DeliveryCatalogPath);
            output.Write(bytes, 0, bytes.Length);
            output.Flush(true);
        }

        private void CheckOfficialUpdateGraph(IResourceLocator locator)
        {
            var rows = new List<string>();
            foreach (object key in locator.Keys)
            {
                if (!locator.Locate(key, typeof(object), out var locations) || locations.Count == 0)
                {
                    throw new InvalidDataException("An official update Catalog alias has no location.");
                }
                if (locations.All(location => FrozenAddressablesRoutes.IsBundle(location.ResourceType)))
                {
                    continue;
                }
                for (int index = 0; index < locations.Count; index++)
                {
                    var asset = locations[index];
                    var dependencies = asset.Dependencies ?? Array.Empty<IResourceLocation>();
                    rows.Add(FrozenAddressablesRoutes.Row(key, index, LocationNode(asset), dependencies.Select(LocationNode)));
                }
            }
            if (FrozenAddressablesRoutes.Digest(rows) != FreezeRoutes())
            {
                throw new InvalidDataException("Official update changed the audited SBP asset routes or dependency graph.");
            }

            string LocationNode(IResourceLocation location) => FrozenAddressablesRoutes.Node(location.InternalId, location.ProviderId,
                location.ResourceType, location.Data, Addressables.RuntimePath);
        }

        private void CaptureSbpRoutes()
        {
            _originalEntries =
                new Dictionary<string, (AddressableAssetGroup, ContentCatalogDataEntry)>(StringComparer.Ordinal);
            _originalKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var owners = new Dictionary<string, AddressableAssetGroup>(StringComparer.Ordinal);
            foreach (var pair in _context.assetGroupToBundles)
            {
                foreach (string key in pair.Value)
                {
                    if (!owners.TryAdd(key, pair.Key) || (_context.bundleToAssetGroup.TryGetValue(key, out string guid) && guid != pair.Key.Guid))
                    {
                        throw new InvalidDataException("Conflicting official SBP Bundle group ownership: " + key);
                    }
                }
            }
            foreach (var entry in _context.locations.Where(entry => entry.ResourceType == typeof(IAssetBundleResource)))
            {
                if (entry.Keys.Count != 1 || !(entry.Keys[0] is string key) || entry.Dependencies.Count != 0 ||
                    !owners.TryGetValue(key, out var owner) || !_originalEntries.TryAdd(key, (owner, entry)) ||
                    !_originalKeys.TryAdd(Path.GetFileNameWithoutExtension(key), key))
                {
                    throw new InvalidDataException("Ambiguous or unattributed official SBP Bundle location.");
                }
            }
            if (_originalEntries.Count != owners.Count)
            {
                throw new InvalidDataException("SBP Bundle owners and Bundle locations do not agree.");
            }

            _dependencies = new Dictionary<ContentCatalogDataEntry, ContentCatalogDataEntry[]>();
            _keys = new Dictionary<ContentCatalogDataEntry, object[]>();
            foreach (var entry in _context.locations.Where(entry => entry.ResourceType != typeof(IAssetBundleResource)))
            {
                int sceneIndex = -1;
                if (FrozenAddressablesRoutes.IsBuiltInScene(entry.Provider, entry.ResourceType, entry.Data, entry.Dependencies.Count))
                {
                    var stock = EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray();
                    if (PlayerScenes == null || !stock.SequenceEqual(PlayerScenes, StringComparer.Ordinal) ||
                        (sceneIndex = Array.FindIndex(stock, path => FrozenAddressablesRoutes.BuiltInSceneId(path) == entry.InternalId)) < 0)
                    {
                        throw new InvalidDataException("Built-in scene aliases require the selected Player scenes in enabled Build Settings order.");
                    }
                }
                else if (!FrozenAddressablesRoutes.IsSupportedAssetProvider(entry.Provider, entry.Dependencies.Count))
                {
                    throw new InvalidDataException("An asset route uses an unsupported provider: " + entry.InternalId + " [" + entry.Provider + "].");
                }

                foreach (object key in entry.Keys)
                {
                    FrozenAddressablesRoutes.CheckAlias(key, sceneIndex);
                }
                if (entry.Keys.Count != entry.Keys.Distinct().Count())
                {
                    throw new InvalidDataException("Duplicate alias on official asset route: " + entry.InternalId);
                }
                _keys.Add(entry, entry.Keys.ToArray());
                var dependencies = entry.Dependencies.Select(key =>
                {
                    if (key is string bundle && _originalEntries.TryGetValue(bundle, out var dependency))
                    {
                        return dependency.Entry;
                    }
                    throw new InvalidDataException("Only official flat Bundle dependencies are supported.");
                }).ToArray();
                _dependencies.Add(entry, dependencies);
            }
            _assets = _context.GuidToCatalogLocation.ToDictionary(
                pair => pair.Key.ToString(),
                pair => pair.Value.Select(entry => new AssetRoute(entry.InternalId, _keys[entry],
                    entry.Dependencies.Cast<string>().ToArray())).ToArray(),
                StringComparer.Ordinal);
        }

        private static string[] ReadGraph(Dictionary<string, List<string>> graph, string key) => graph.TryGetValue(key, out var names)
            ? names.Where(name => name != key).ToArray() : throw new InvalidDataException("SBP omitted Bundle dependencies for " + key);

        private void SplitTransferAndMount(ContentCatalogDataEntry transfer, EncryptedBundleBinding binding)
        {
            string id = FrozenAddressablesRoutes.MountId(binding);
            var mount = new ContentCatalogDataEntry(typeof(EncryptedBundleMount), id, transfer.Provider, new[] { id });
            bool hasOwner = false;
            foreach (var asset in _keys.Keys)
            {
                var dependencies = _dependencies[asset];
                int index = Array.IndexOf(dependencies, transfer);
                if (index < 0)
                {
                    continue;
                }
                int catalogIndex = asset.Dependencies.IndexOf(transfer.Keys[0]);
                if (catalogIndex != index || Array.LastIndexOf(dependencies, transfer) != index)
                {
                    throw new InvalidDataException("Cannot split the official protected Bundle dependency: " + binding.GroupPath);
                }
                asset.Dependencies.Insert(index + 1, id);
                _dependencies[asset] = dependencies.Take(index + 1).Append(mount).Concat(dependencies.Skip(index + 1)).ToArray();
                hasOwner = true;
            }
            if (!hasOwner)
            {
                throw new InvalidDataException("A protected Bundle has no supported asset route: " + binding.GroupPath);
            }
            _context.locations.Add(mount);
        }

        private string FreezeRoutes()
        {
            var rows = new List<string>();
            var counts = new Dictionary<object, int>();
            var bundleKeys = new HashSet<string>(_filenames, StringComparer.OrdinalIgnoreCase);
            var uniqueAssets = new HashSet<string>(StringComparer.Ordinal);
            foreach (var asset in SortedCatalogEntries().Where(_keys.ContainsKey))
            {
                string identity = Node(asset);
                if (!uniqueAssets.Add(identity))
                {
                    throw new InvalidDataException("Ambiguous official asset location identity: " + asset.InternalId);
                }
                string[] depends = _dependencies[asset].Select(Node).ToArray();
                foreach (object key in _keys[asset])
                {
                    if (key is string alias && bundleKeys.Contains(alias))
                    {
                        throw new InvalidDataException("An asset key collides with an official Bundle key: " + alias);
                    }
                    counts.TryGetValue(key, out int index);
                    rows.Add(FrozenAddressablesRoutes.Row(key, index, identity, depends));
                    counts[key] = index + 1;
                }
            }
            return FrozenAddressablesRoutes.Digest(rows);
        }

        private List<ContentCatalogDataEntry> SortedCatalogEntries()
        {
#if YL_ADDRESSABLES_5
            // 保持与官方 Schema Driven Catalog 相同的别名候选顺序。
            var entries = _context.locations.ToList();
            entries.Sort((left, right) => string.Compare(left.InternalId, right.InternalId, StringComparison.Ordinal));
            return entries;
#else
            return _context.locations.OrderBy(entry => entry.InternalId).ToList();
#endif
        }

        private static ContentCatalogData ReadCatalog(string path)
        {
            using var input = OwnedWindowsFiles.OpenRead(path);
            return ResourceContentUpdateAuthoring.ReadCatalogData(path);
        }

        internal Dictionary<string, IResourceLocation> VerifySerializedCatalog(string path, string[] scenes)
        {
            var locator = FrozenAddressablesRoutes.CreateLocator(ReadCatalog(path));
            var actual = FrozenAddressablesRoutes.CheckCatalog(locator, _bundles.Values.Where(bundle => bundle.Binding != null)
                .Select(bundle => bundle.Binding), RoutesSha256, scenes.Select(FrozenAddressablesRoutes.BuiltInSceneId).ToArray(), Addressables.RuntimePath);
            if (actual.Count != _bundles.Count + _bundles.Values.Count(bundle => bundle.Binding != null))
            {
                throw new InvalidDataException("The serialized Catalog and official Bundle inventory do not agree.");
            }
            foreach (var bundle in _bundles.Values)
            {
                if (!actual.TryGetValue(bundle.DeliverySourceId, out var location) || location.PrimaryKey != bundle.CatalogKey ||
                    location.ProviderId != bundle.ProviderId || !(location.Data is AssetBundleRequestOptions options) ||
                    options.BundleName != bundle.InternalName)
                {
                    throw new InvalidDataException("A serialized Bundle route differs from its official result: " + bundle.DeliverySourceId);
                }
            }
            return actual;
        }

        internal static void ValidateBuildSettings(AddressableAssetSettings settings)
        {
#if YL_ADDRESSABLES_5
            if (settings.CatalogProviderType != FrozenAddressablesRoutes.CatalogProviderType ||
                settings.groups.Any(group => group && group.IncludeInBuild &&
                    group.Schemas.OfType<ContentDirectoryGroupSchema>().Any(schema => schema && schema.IsEnabled)))
            {
                throw new InvalidDataException("Encrypted delivery requires the official binary Catalog and AssetBundle groups.");
            }
#endif
        }

        internal static bool IsIncludedInBuild(AddressableAssetGroup group, BundledAssetGroupSchema schema)
        {
#if YL_ADDRESSABLES_5
            return schema && group.IncludeInBuild && schema.IsEnabled;
#else
            return schema && schema.IncludeInBuild;
#endif
        }

        internal static string NormalizeLoadPrefix(string value) => (value ?? "").Replace('\\', '/').TrimEnd('/') + "/";

        internal static void CheckBundleLeaf(string filename)
        {
            if (!filename.EndsWith(".bundle", StringComparison.Ordinal) || filename != Path.GetFileName(filename))
            {
                throw new InvalidDataException("Nested or invalid official Bundle filename: " + filename);
            }
            EncryptedBundleBinding.Token(filename, "official Bundle filename");
            ProtectedAssetAudit.CheckWindowsLeaf(filename);
        }

        private static string Node(ContentCatalogDataEntry entry) => FrozenAddressablesRoutes.Node(entry.InternalId, entry.Provider,
            entry.ResourceType, entry.Data, Addressables.RuntimePath);

        internal sealed class PackedBundle
        {
            internal readonly string GroupGuid;
            internal readonly bool IsShared;
            internal readonly string OriginalKey;
            internal readonly string FileName;
            internal readonly string CatalogKey;
            internal readonly string Hash;
            internal readonly string SourceId;
            internal readonly string ProviderId;
            internal readonly EncryptedBundleBinding Binding;
            internal readonly string[] DirectDependencyKeys;
            internal readonly string[] ExpandedDependencyKeys;
            internal string ReportSourceId;
            internal EncryptedBundleRecord Retained;
            internal IResourceLocation PreviousOrdinary;
            internal string SbpSha256;
            internal string RetainedOrdinaryRoute;

            internal string InternalName => Path.GetFileNameWithoutExtension(OriginalKey);
            internal string DeliverySourceId => RetainedOrdinaryRoute ?? SourceId;

            internal PackedBundle(string groupGuid, bool isShared, string originalKey, string fileName, string catalogKey, string hash,
                string sourceId, string providerId, EncryptedBundleBinding binding, string[] directDependencyKeys, string[] expandedDependencyKeys)
            {
                GroupGuid = groupGuid;
                IsShared = isShared;
                OriginalKey = originalKey;
                FileName = fileName;
                CatalogKey = catalogKey;
                Hash = hash;
                SourceId = sourceId;
                ReportSourceId = sourceId;
                ProviderId = providerId;
                Binding = binding;
                DirectDependencyKeys = directDependencyKeys;
                ExpandedDependencyKeys = expandedDependencyKeys;
            }
        }

        internal sealed class AssetRoute
        {
            internal readonly string InternalId;
            internal readonly object[] Keys;
            internal readonly string[] Dependencies;

            internal AssetRoute(string internalId, object[] keys, string[] dependencies)
            {
                InternalId = internalId;
                Keys = keys;
                Dependencies = dependencies;
            }
        }
    }
}
