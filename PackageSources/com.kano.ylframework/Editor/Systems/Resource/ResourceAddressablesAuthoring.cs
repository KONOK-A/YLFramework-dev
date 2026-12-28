using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
#if YL_ADDRESSABLES_5
using System.Reflection;
#endif
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.Animations;
using UnityEngine;
#if !YL_ADDRESSABLES_5
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.ResourceProviders;
#endif
using YLFramework.Editor.Common;
using YLFramework.Resource;
using BuildUtility = UnityEditor.AddressableAssets.Build.BuildUtility;

namespace YLFramework.Editor.Resource
{
    /// <summary>检查官方 Addressables 配置，不建立第二份资源目录。</summary>
    /// <remarks>检查不写入资产或 .meta，也不主动标记资产为脏；官方枚举可刷新内存中的 IsFolder 和 SubAssets 等缓存。</remarks>
    public static class ResourceAddressablesAuthoring
    {
        /// <summary>检查手动控制目录更新的启动设置，以及支持的分组实际发布的资源键是否有冲突。</summary>
        /// <param name="settings">要检查的 Addressables 设置。未提供时只报告缺少设置，不创建默认配置。</param>
        /// <returns>阻断错误的快照，不含警告。空数组仅表示本次检查未发现错误，不保证实际构建一定成功。</returns>
        public static string[] Validate(AddressableAssetSettings settings) => Inspect(settings, validateStartup: true).Errors.ToArray();

#if YL_ADDRESSABLES_5
        private static readonly FieldInfo _homeFolderGuid = typeof(AddressableAssetEntry)
            .GetField("m_FolderGuid", BindingFlags.Instance | BindingFlags.NonPublic);
#endif

        internal sealed class PublishedKeys
        {
            internal readonly List<string> Errors = new();
            internal readonly List<string> Warnings = new();
            internal readonly HashSet<string> Addresses = new(StringComparer.Ordinal);
            internal readonly HashSet<string> Labels = new(StringComparer.Ordinal);
            internal readonly HashSet<string> FolderKeys = new(StringComparer.Ordinal);
            internal readonly List<ResourceAuthoringIssue> Issues = new();

            internal void AddIssue(ResourceAuthoringIssueCode code, bool isError, string title, string detail, string displayDetail,
                params ResourceAuthoringTarget[] targets)
            {
                Issues.Add(new ResourceAuthoringIssue(code, isError, title, detail, displayDetail, targets));
                (isError ? Errors : Warnings).Add(detail);
            }
        }

        internal enum PublicationKind
        {
            Folder,
            Address,
            Guid,
            Label
        }

        // 预览与正式检查分别读取条目，发布规则只消费读取结果，不调用会清理标签的 CreateKeyList。
        internal static IEnumerable<(string Key, PublicationKind Kind)> GetPublishedKeys(
            BundledAssetGroupSchema schema, AddressableAssetGroup folderGroup, string folderAddress,
            string address, string guid, IEnumerable<string> labels, HashSet<string> registeredLabels)
        {
            var folderKey = GetFolderPublication(folderGroup, folderAddress, address, out bool includesChildAddress);
            if (folderKey != null)
            {
                yield return (folderKey, PublicationKind.Folder);
            }
            if (schema.IncludeAddressInCatalog && includesChildAddress)
            {
                yield return (address, PublicationKind.Address);
            }
            if (schema.IncludeGUIDInCatalog)
            {
                yield return (guid, PublicationKind.Guid);
            }
            if (schema.IncludeLabelsInCatalog)
            {
                foreach (var label in labels)
                {
                    if (registeredLabels.Contains(label))
                    {
                        yield return (label, PublicationKind.Label);
                    }
                }
            }
        }

        internal readonly struct KeyOwner
        {
            private readonly string _guid;
            private readonly bool _isScene;
            private readonly bool _isShared;
            private readonly bool _isBuiltIn;

            internal KeyOwner(string guid, bool isScene, bool isShared, bool isBuiltIn = false)
            {
                _guid = guid;
                _isScene = isScene;
                _isShared = isShared;
                _isBuiltIn = isBuiltIn;
            }

            internal bool ConflictsWith(KeyOwner other)
            {
                if (_isShared && other._isShared)
                {
                    return false;
                }
                if (_isBuiltIn || other._isBuiltIn)
                {
                    return _isBuiltIn != other._isBuiltIn && _isScene == other._isScene;
                }
                // 两个精确键独占同一名称。共享键只在查询类型重叠时冲突。
                return _guid != other._guid && ((!_isShared && !other._isShared) || _isScene == other._isScene);
            }
        }

        internal static PublishedKeys Inspect(AddressableAssetSettings settings, bool validateStartup = false,
            Action<AddressableAssetGroup, AddressableAssetEntry> onPublishedAddress = null)
        {
            var result = new PublishedKeys();
            if (!settings)
            {
                result.AddIssue(ResourceAuthoringIssueCode.MissingSettings, true,
                    "尚未创建官方资源设置", "Addressables settings have not been created.",
                    "请在 Addressables 工具中创建并保存资源设置。");
                return result;
            }

            if (validateStartup && !settings.DisableCatalogUpdateOnStartup)
            {
                result.AddIssue(ResourceAuthoringIssueCode.AutomaticCatalogUpdates, true,
                    "启动时仍会自动检查 Catalog 更新",
                    "Controlled startup updates require automatic Catalog update checks to be disabled before initialization.",
                    "若由应用控制 Catalog 更新，请在 Addressables Settings 中开启 Only update catalogs manually，再初始化 Addressables。",
                    new ResourceAuthoringTarget("在项目中选中 Settings", field: nameof(settings.DisableCatalogUpdateOnStartup)));
            }

#if !YL_ADDRESSABLES_5
            // 旧配置仍需先在官方 Profiles 中确认，避免键检查与作者使用的构建配置脱节。
            if (!ResourceGroupPolicyEdits.HasCurrentProfileFormat(settings))
            {
                result.AddIssue(ResourceAuthoringIssueCode.UnsupportedProfileFormat, true,
                    "请先在官方 Profiles 中确认并保存当前 Profile 格式，再检查 Catalog 键",
                    "Addressables 1.29 Catalog key validation requires a confirmed current Profile format.",
                    "Addressables 1.29 需要确认使用当前 Profile 格式后才能校验 Catalog 键。");
                return result;
            }
#endif
            var groups = new Dictionary<AddressableAssetGroup, (string Guid, string Name)>();
            var singleKeys = new Dictionary<string, AddressableAssetEntry>(StringComparer.Ordinal);
            var sharedKeys = new Dictionary<string, List<AddressableAssetEntry>>(StringComparer.Ordinal);
            var registeredLabels = new HashSet<string>(settings.GetLabels(), StringComparer.Ordinal);
            var entryReader = new EntryReader(settings);
#if !YL_ADDRESSABLES_5
            var playerKeys = GatherPlayerDataKeys(settings, registeredLabels, entryReader);
            var locationChecks = new Dictionary<(AddressableAssetEntry Entry, bool Bundled), bool>();
            var locations = new List<ContentCatalogDataEntry>();
            var providerTypes = new HashSet<Type>();
            var playerConflicts = new HashSet<string>(StringComparer.Ordinal);
#endif
            var entries = new List<AddressableAssetEntry>();
            foreach (var group in settings.groups)
            {
                if (!group)
                {
                    continue;
                }
                if (ResourceGroupPolicyEdits.ReadGroupSettings(group) != settings)
                {
                    var (guid, name) = GetGroup(group);
                    result.AddIssue(ResourceAuthoringIssueCode.InvalidGroupOwner, true,
                        $"分组「{name}」缺少有效的 Addressables 设置归属",
                        $"Group '{name}' does not reference the Addressables settings that owns it.",
                        $"分组「{name}」没有引用登记它的 Addressables 设置。",
                        new ResourceAuthoringTarget("定位分组", guid));
                    continue;
                }
                if (group.entries.Count == 0)
                {
                    continue;
                }
                var schema = group.GetSchema<BundledAssetGroupSchema>();
                if (!schema || !IsGroupIncludedInBuild(group, schema) || !IsBundleSchemaEnabled(schema))
                {
#if !YL_ADDRESSABLES_5
                    if (!schema && group.GetSchema<PlayerDataGroupSchema>())
                    {
                        continue;
                    }
#endif
                    var (guid, name) = GetGroup(group);
                    if (schema && !IsGroupIncludedInBuild(group, schema))
                    {
                        result.AddIssue(ResourceAuthoringIssueCode.GroupExcludedFromBuild, false,
                            $"分组「{name}」已排除，不生成该组的资源键常量",
                            $"Group '{name}' is excluded by IncludeInBuild; it contributes no generated keys.",
                            $"分组「{name}」的 IncludeInBuild 已关闭。",
                            new ResourceAuthoringTarget("定位分组", guid, field: "IncludeInBuild"));
                    }
                    else
                    {
                        result.AddIssue(ResourceAuthoringIssueCode.UnsupportedGroupSchema, false,
                            $"分组「{name}」没有启用受支持的打包规则",
                            $"Group '{name}' has no enabled supported Bundle schema; this group contributes no generated keys.",
                            $"请为分组「{name}」启用受支持的 Bundle Schema，再生成资源键。",
                            new ResourceAuthoringTarget("定位分组", guid));
                    }
                    continue;
                }

                var disabled = new List<string>(3);
                var disabledLabels = new List<string>(3);
                if (!schema.IncludeAddressInCatalog)
                {
                    disabled.Add(nameof(schema.IncludeAddressInCatalog));
                    disabledLabels.Add("地址");
                }
                if (!schema.IncludeGUIDInCatalog)
                {
                    disabled.Add(nameof(schema.IncludeGUIDInCatalog));
                    disabledLabels.Add("GUID");
                }
                if (!schema.IncludeLabelsInCatalog)
                {
                    disabled.Add(nameof(schema.IncludeLabelsInCatalog));
                    disabledLabels.Add("标签");
                }
                if (disabled.Count != 0)
                {
                    var (guid, name) = GetGroup(group);
                    result.AddIssue(ResourceAuthoringIssueCode.CatalogKeysDisabled, false,
                        $"分组「{name}」不会发布这些键：{string.Join("、", disabledLabels)}",
                        $"Group '{name}' omits keys disabled by {string.Join(", ", disabled)}.",
                        $"分组「{name}」关闭的 Catalog 发布项：{string.Join("、", disabled)}。",
                        new ResourceAuthoringTarget("定位分组发布键", guid, field: disabled.Count == 1 ? disabled[0] : null));
                }

                entries.Clear();
                foreach (var raw in group.entries)
                {
                    if (string.IsNullOrEmpty(AssetDatabase.GUIDToAssetPath(raw.guid)))
                    {
                        result.AddIssue(ResourceAuthoringIssueCode.MissingAsset, true,
                            $"条目「{raw.address}」的资产已丢失",
                            "Missing asset for Addressables entry: " + Describe(raw), DescribeForEditor(raw), Locate(raw));
                        continue;
                    }
                    entryReader.Append(raw, entries);
                }

                foreach (var entry in entries)
                {
                    RegisterEntryKeys(group, schema, entry);
                }
            }

            // 地址和 GUID 独占，标签和文件夹键可共享。收齐所有分组后再检查这两类键之间的冲突。
            CheckSharedKeyConflicts();
            return result;

            void RegisterEntryKeys(AddressableAssetGroup group, BundledAssetGroupSchema schema,
                AddressableAssetEntry entry)
            {
                if (!IsRuntimeAsset(entry.MainAssetType))
                {
                    result.AddIssue(ResourceAuthoringIssueCode.UnsupportedAssetType, true,
                        $"条目「{entry.address}」的资产类型不会进入构建",
                        "Editor-only or unsupported Addressables asset would be stripped from the build: " + Describe(entry),
                        DescribeForEditor(entry),
                        Locate(entry));
                    return;
                }

                var folder = entryReader.GetPublishingFolder(entry);
                foreach (var (key, kind) in GetPublishedKeys(schema, folder?.parentGroup, folder?.address,
                    entry.address, entry.guid, entry.labels, registeredLabels))
                {
                    switch (kind)
                    {
                        case PublicationKind.Folder:
                            result.FolderKeys.Add(key);
                            RegisterSharedKey(key, entry);
                            break;
                        case PublicationKind.Address:
                            if (string.IsNullOrWhiteSpace(key))
                            {
                                result.AddIssue(ResourceAuthoringIssueCode.EmptyAddress, true,
                                    $"条目「{entry.AssetPath}」需要非空地址",
                                    "An exact nonempty address is required: " + Describe(entry), DescribeForEditor(entry),
                                    Locate(entry, field: nameof(entry.address)));
                            }
                            else
                            {
                                RegisterSingleKey(key, entry);
                                result.Addresses.Add(key);
                                // 常量查找表按条目建立索引，同名地址也要逐项通知。
                                onPublishedAddress?.Invoke(group, entry);
                            }
                            break;
                        case PublicationKind.Guid:
                            RegisterSingleKey(key, entry);
                            break;
                        case PublicationKind.Label:
                            RegisterSharedKey(key, entry);
                            result.Labels.Add(key);
                            break;
                    }
                }
            }

            void CheckSharedKeyConflicts()
            {
                foreach (var (key, members) in sharedKeys)
                {
                    if (!singleKeys.TryGetValue(key, out var single))
                    {
                        continue;
                    }
                    var owner = new KeyOwner(single.guid, single.IsScene, isShared: false);
                    foreach (var member in members.Distinct())
                    {
                        if (!owner.ConflictsWith(new KeyOwner(member.guid, member.IsScene, isShared: true)))
                        {
                            continue;
                        }

                        var queryType = single.IsScene ? "SceneInstance" : "UnityEngine.Object";
                        var folder = entryReader.GetPublishingFolder(member);
                        bool isFolderKey = folder?.address == key && result.FolderKeys.Contains(key);
                        var kind = isFolderKey ? "folder key" : "label";
                        result.AddIssue(ResourceAuthoringIssueCode.AmbiguousKey, true,
                            $"资源键「{key}」同时指向单条目和批量查询中的另一条目",
                            $"Ambiguous Addressables key '{key}' for {queryType}: {Describe(single)} / {kind} on {Describe(member)}",
                            $"查询类型 {queryType}\n单条目：{DescribeForEditor(single)}\n" +
                            $"{(isFolderKey ? "文件夹键" : "标签")}：{DescribeForEditor(member)}",
                            Locate(single), Locate(member, "定位批量查询中的条目"));
                    }
                }
            }

            void RegisterSharedKey(string key, AddressableAssetEntry entry)
            {
#if !YL_ADDRESSABLES_5
                CheckPlayerDataCollision(key, entry, isLabel: true);
#endif
                if (!sharedKeys.TryGetValue(key, out var members))
                {
                    members = new List<AddressableAssetEntry>();
                    sharedKeys.Add(key, members);
                }
                members.Add(entry);
            }

            void RegisterSingleKey(string key, AddressableAssetEntry entry)
            {
#if !YL_ADDRESSABLES_5
                CheckPlayerDataCollision(key, entry, isLabel: false);
#endif
                if (singleKeys.TryGetValue(key, out var previous) &&
                    new KeyOwner(previous.guid, previous.IsScene, isShared: false)
                        .ConflictsWith(new KeyOwner(entry.guid, entry.IsScene, isShared: false)))
                {
                    result.AddIssue(ResourceAuthoringIssueCode.AmbiguousKey, true,
                        $"资源键「{key}」指向多个条目",
                        $"Ambiguous Addressables key '{key}': {Describe(previous)} / {Describe(entry)}",
                        $"第一项：{DescribeForEditor(previous)}\n第二项：{DescribeForEditor(entry)}",
                        Locate(previous, "定位第一项"), Locate(entry, "定位第二项"));
                }
                else
                {
                    singleKeys[key] = entry;
                }
            }

#if !YL_ADDRESSABLES_5
            void CheckPlayerDataCollision(string key, AddressableAssetEntry bundle, bool isLabel)
            {
                if (!playerKeys.TryGetValue((key, bundle.IsScene), out var matches))
                {
                    return;
                }
                var queryType = bundle.IsScene ? typeof(SceneInstance) : typeof(UnityEngine.Object);
                foreach (var (player, playerIsLabel) in matches)
                {
                    var owner = new KeyOwner(bundle.guid, bundle.IsScene, isLabel);
                    if (!owner.ConflictsWith(new KeyOwner(player.guid, player.IsScene, playerIsLabel, isBuiltIn: true)) ||
                        !HasLocation(player, bundled: false, queryType) ||
                        !HasLocation(bundle, bundled: true, queryType))
                    {
                        continue;
                    }
                    var error = $"Ambiguous Addressables key '{key}' for {queryType}: built-in {Describe(player)} / bundle {Describe(bundle)}";
                    if (playerConflicts.Add(error))
                    {
                        result.AddIssue(ResourceAuthoringIssueCode.AmbiguousBuiltInKey, true,
                            $"资源键「{key}」同时由内建数据和已打包条目发布", error,
                            $"查询类型 {queryType}\n内建数据：{DescribeForEditor(player)}\n打包条目：{DescribeForEditor(bundle)}",
                            Locate(player, "定位内建数据来源", isBuiltIn: true), Locate(bundle, "定位打包条目"));
                    }
                }
            }

            bool HasLocation(AddressableAssetEntry entry, bool bundled, Type queryType)
            {
                if (!locationChecks.TryGetValue((entry, bundled), out var hasLocation))
                {
                    hasLocation = HasPlayerDataLocation(entry, bundled, queryType, locations, providerTypes);
                    locationChecks.Add((entry, bundled), hasLocation);
                }
                return hasLocation;
            }
#endif
            (string Guid, string Name) GetGroup(AddressableAssetGroup group)
            {
                if (!group)
                {
                    return (null, "");
                }

                if (!groups.TryGetValue(group, out var identity))
                {
                    identity = ReadGroupIdentity(group);
                    groups.Add(group, identity);
                }
                return identity;
            }

            string Describe(AddressableAssetEntry entry) =>
                $"group '{GetGroup(entry.parentGroup).Name}', address '{entry.address}', GUID '{entry.guid}', path '{entry.AssetPath}'";

            string DescribeForEditor(AddressableAssetEntry entry) =>
                $"分组「{GetGroup(entry.parentGroup).Name}」，地址「{entry.address}」，GUID {entry.guid}，路径 {entry.AssetPath}";

            ResourceAuthoringTarget Locate(AddressableAssetEntry entry, string label = "定位条目", string field = null,
                bool isBuiltIn = false)
            {
                // 问题出在具体资产上，可编辑的登记却可能在上层文件夹或集合。工作台定位时需要同时保留两者的身份。
                var source = entry.ParentEntry;
                while (source?.ParentEntry != null)
                {
                    source = source.ParentEntry;
                }
                return new ResourceAuthoringTarget(label, GetGroup(entry.parentGroup).Guid, entry.guid, source?.guid, field, isBuiltIn);
            }
        }

#if !YL_ADDRESSABLES_5
        internal static bool HasPlayerDataLocation(AddressableAssetEntry entry, bool bundled, Type queryType,
            List<ContentCatalogDataEntry> locations, HashSet<Type> providerTypes)
        {
            locations.Clear();
            var provider = bundled ? typeof(BundledAssetProvider).FullName :
                entry.IsScene ? string.Empty : typeof(LegacyResourcesProvider).FullName;
            // 只探测运行时类型，禁用标签输出。否则 CreateKeyList 可能清理与源条目共享的失效标签。
            entry.CreateCatalogEntries(locations, bundled, provider, null, null, null, providerTypes,
                includeAddress: true, includeGUID: false, includeLabels: false, assetsInBundle: null);
            return locations.Any(location => queryType.IsAssignableFrom(location.ResourceType));
        }

        internal static Dictionary<(string Key, bool IsScene), List<(AddressableAssetEntry Entry, bool IsLabel)>> GatherPlayerDataKeys(
            AddressableAssetSettings settings, HashSet<string> registeredLabels, EntryReader reader = null)
        {
            var keys = new Dictionary<(string, bool), List<(AddressableAssetEntry, bool)>>();
            var entries = new List<AddressableAssetEntry>();
            foreach (var group in settings.groups)
            {
                var schema = group ? group.GetSchema<PlayerDataGroupSchema>() : null;
                if (!schema || (!schema.IncludeBuildSettingsScenes && !schema.IncludeResourcesFolders) ||
                    ResourceGroupPolicyEdits.ReadGroupSettings(group) != settings)
                {
                    continue;
                }

                reader ??= new EntryReader(settings);
                entries.Clear();
                foreach (var source in group.entries)
                {
                    reader.Append(source, entries);
                }
                foreach (var entry in entries)
                {
                    if ((!entry.IsInSceneList && !entry.IsInResources) ||
                        (entry.IsInSceneList && !schema.IncludeBuildSettingsScenes) ||
                        (entry.IsInResources && !schema.IncludeResourcesFolders))
                    {
                        continue;
                    }
                    Add(entry.address, entry, isLabel: false);
                    Add(entry.guid, entry, isLabel: false);
                    foreach (var label in entry.labels.Where(registeredLabels.Contains))
                    {
                        Add(label, entry, isLabel: true);
                    }
                }
            }
            return keys;

            void Add(string key, AddressableAssetEntry entry, bool isLabel)
            {
                if (string.IsNullOrEmpty(key))
                {
                    return;
                }
                var lookupKey = (key, entry.IsScene);
                if (!keys.TryGetValue(lookupKey, out var matches))
                {
                    keys.Add(lookupKey, matches = new List<(AddressableAssetEntry, bool)>());
                }
                matches.Add((entry, isLabel));
            }
        }

#endif

        /// <summary>按官方条目的显式归属只读展开继承条目。</summary>
        internal sealed class EntryReader
        {
#if !YL_ADDRESSABLES_5
            private const string SceneListId = "EditorSceneList";
            private const string ResourcesId = "Resources";
            private const string ResourcesSegment = "/Resources/";
            private readonly EditorBuildSettingsScene[] _scenes;
            private string[] _resourceFolders;
#endif
#if YL_ADDRESSABLES_5
            private readonly Dictionary<string, AddressableAssetEntry> _explicitFolders = new(StringComparer.Ordinal);
#endif
            private readonly HashSet<string> _explicitGuids;
            private readonly HashSet<string> _explicitPaths;
            private readonly HashSet<string> _scenePaths;
            private readonly string _defaultSettingsFolder;

            internal EntryReader(AddressableAssetSettings settings)
            {
                var entries = settings.groups.Where(group => group).SelectMany(group => group.entries)
                    .Where(entry => entry != null).ToArray();
                _explicitGuids = entries.Select(entry => entry.guid).ToHashSet(StringComparer.Ordinal);
#if YL_ADDRESSABLES_5
                foreach (var entry in entries)
                {
                    if (AssetDatabase.IsValidFolder(AssetDatabase.GUIDToAssetPath(entry.guid)))
                    {
                        _explicitFolders.TryAdd(entry.guid, entry);
                    }
                }
#endif
                _explicitPaths = _explicitGuids.Select(AssetDatabase.GUIDToAssetPath).ToHashSet(StringComparer.Ordinal);
                var scenes = EditorBuildSettings.scenes.Where(scene => scene.enabled).ToArray();
#if !YL_ADDRESSABLES_5
                _scenes = scenes;
#endif
                _scenePaths = scenes.Select(scene => scene.path).ToHashSet(StringComparer.Ordinal);
                _defaultSettingsFolder = ResourceEntryEdits.ReadDefaultSettingsFolder();
            }

            internal AddressableAssetEntry GetPublishingFolder(AddressableAssetEntry entry)
            {
#if YL_ADDRESSABLES_5
                if (entry.ParentEntry is { } parent && _explicitFolders.ContainsKey(parent.guid))
                {
                    return parent;
                }

                var homeGuid = ReadHomeFolderGuid(entry);
                if (homeGuid != null && _explicitFolders.TryGetValue(homeGuid, out var home) &&
                    !home.IsSubAsset && ReadHomeFolderGuid(home) == null &&
                    entry.AssetPath.StartsWith(home.AssetPath + "/", StringComparison.Ordinal))
                {
                    return home;
                }
#endif
                return null;
            }

            internal void Append(AddressableAssetEntry source, List<AddressableAssetEntry> entries,
                List<AddressableAssetEntry> collectionEntries = null)
            {
                if (source == null)
                {
                    return;
                }
#if !YL_ADDRESSABLES_5
                if (AppendCollection(source, collectionEntries ?? entries))
                {
                    return;
                }
                if (source.guid == SceneListId || source.guid == ResourcesId)
                {
                    AppendBuiltIn(source, entries);
                    return;
                }
#endif
                if (string.IsNullOrEmpty(source.AssetPath))
                {
                    return;
                }
                if (AssetDatabase.IsValidFolder(source.AssetPath))
                {
                    AppendFolder(source, entries);
                }
                else
                {
                    entries.Add(source);
                }
            }

#if !YL_ADDRESSABLES_5
            private bool AppendCollection(AddressableAssetEntry source, List<AddressableAssetEntry> entries)
            {
                var members = ResourceEntryCollection.ReadMembers(source.AssetPath);
                if (members == null)
                {
                    return false;
                }

                foreach (var member in members)
                {
                    if (!_explicitGuids.Contains(member.guid))
                    {
                        entries.Add(ResourceEntryCollection.ProjectMember(member, source));
                    }
                }
                return true;
            }
#endif

            private void AppendFolder(AddressableAssetEntry source, List<AddressableAssetEntry> entries)
            {
                var root = source.AssetPath;
                if (!Directory.Exists(root))
                {
                    return;
                }

                foreach (var path in ReadFiles(root))
                {
                    // 显式条目、已单独登记的子目录和构建场景各有自己的归属，不能再随上级文件夹发布一次。
                    if (!_scenePaths.Contains(path) && !HasExplicitAncestor(path, root))
                    {
                        var guid = AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);
                        if (!string.IsNullOrEmpty(guid) && !_explicitGuids.Contains(guid))
                        {
                            entries.Add(ProjectFolderMember(guid, path, source));
                        }
                    }
                }
            }

            internal AddressableAssetEntry FindFolderMember(string guid, string path, AddressableAssetEntry source)
            {
                var root = source.AssetPath;
                return path.StartsWith(root + "/", StringComparison.Ordinal) && !_explicitGuids.Contains(guid) &&
                    !_scenePaths.Contains(path) && File.Exists(path) && IsReadableFile(path) && !HasExplicitAncestor(path, root)
                    ? ProjectFolderMember(guid, path, source) : null;
            }

            private static AddressableAssetEntry ProjectFolderMember(string guid, string path, AddressableAssetEntry source)
            {
                var address = source.address + path.Substring(source.AssetPath.Length);
#if !YL_ADDRESSABLES_5
                return ResourceEntryCollection.ProjectEntry(guid, address, source, source.labels, source.IsInResources);
#else
                return ResourceEntryCollection.ProjectEntry(guid, address, source, source.labels);
#endif
            }

#if !YL_ADDRESSABLES_5
            internal AddressableAssetEntry FindBuiltInMember(string guid, string path, AddressableAssetGroup[] groups)
            {
                if (_explicitGuids.Contains(guid))
                {
                    return null;
                }
                var scene = _scenes.FirstOrDefault(item => item.guid.ToString() == guid);
                var resourcesIndex = path.LastIndexOf(ResourcesSegment, StringComparison.OrdinalIgnoreCase);
                var isResource = resourcesIndex >= 0 && File.Exists(path) && IsReadableFile(path);
                if (scene == null && !isResource)
                {
                    return null;
                }

                foreach (var group in groups)
                {
                    var schema = group.GetSchema<PlayerDataGroupSchema>();
                    if (!schema)
                    {
                        continue;
                    }
                    if (scene != null && schema.IncludeBuildSettingsScenes && group.GetAssetEntry(SceneListId) is { } scenes)
                    {
                        return ResourceEntryCollection.ProjectEntry(guid, Path.GetFileNameWithoutExtension(scene.path),
                            scenes, scenes.labels, isInResources: false, isInSceneList: true);
                    }
                    if (isResource && schema.IncludeResourcesFolders && group.GetAssetEntry(ResourcesId) is { } resources)
                    {
                        return ResourceEntryCollection.ProjectEntry(guid, GetResourceAddress(path),
                            resources, resources.labels, isInResources: true);
                    }
                }
                return null;
            }

            private void AppendBuiltIn(AddressableAssetEntry source, List<AddressableAssetEntry> entries)
            {
                var schema = source.parentGroup.GetSchema<PlayerDataGroupSchema>();
                if (!schema)
                {
                    return;
                }
                if (source.guid == SceneListId)
                {
                    if (schema.IncludeBuildSettingsScenes)
                    {
                        foreach (var scene in _scenes)
                        {
                            AddProjected(scene.guid.ToString(), Path.GetFileNameWithoutExtension(scene.path),
                                source, entries, isInResources: false, isInSceneList: true);
                        }
                    }
                    return;
                }
                if (!schema.IncludeResourcesFolders)
                {
                    return;
                }

                _resourceFolders ??= AssetDatabase.FindAssets("Resources", new[] { "Assets", "Packages" })
                    .Select(AssetDatabase.GUIDToAssetPath)
                    .Where(path => path.EndsWith("/Resources", StringComparison.OrdinalIgnoreCase) &&
                        AssetDatabase.IsValidFolder(path) && Directory.Exists(path)).ToArray();
                foreach (var folder in _resourceFolders)
                {
                    foreach (var path in ReadFiles(folder))
                    {
                        AddProjected(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets),
                            GetResourceAddress(path), source, entries, isInResources: true);
                    }
                }
            }

            private static string GetResourceAddress(string path)
            {
                var relative = path.Substring(path.LastIndexOf(ResourcesSegment, StringComparison.OrdinalIgnoreCase) + ResourcesSegment.Length);
                var extension = relative.LastIndexOf('.');
                return extension > 0 ? relative.Substring(0, extension) : relative;
            }

            private void AddProjected(string guid, string address, AddressableAssetEntry source,
                List<AddressableAssetEntry> entries, bool isInResources, bool isInSceneList = false)
            {
                if (!string.IsNullOrEmpty(guid) && !_explicitGuids.Contains(guid))
                {
                    entries.Add(ResourceEntryCollection.ProjectEntry(guid, address, source, source.labels,
                        isInResources, isInSceneList));
                }
            }
#endif

            private bool IsReadableFile(string path) =>
                !ResourceEntryEdits.IsEditorPath(path) && !ResourceEntryEdits.IsInFolder(path, _defaultSettingsFolder);

            private IEnumerable<string> ReadFiles(string folder)
            {
                // SDK 文件枚举会经路径校验加载全局 Settings 并注册导入回调。
                foreach (var file in Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories))
                {
                    var path = file.Replace('\\', '/');
                    if (IsReadableFile(path))
                    {
                        yield return path;
                    }
                }
            }

            private bool HasExplicitAncestor(string path, string sourceFolder)
            {
                for (var slash = path.LastIndexOf('/'); slash > sourceFolder.Length; slash = path.LastIndexOf('/', slash - 1))
                {
                    if (_explicitPaths.Contains(path.Substring(0, slash)))
                    {
                        return true;
                    }
                }
                return false;
            }

        }

#if YL_ADDRESSABLES_5
        internal static string ReadHomeFolderGuid(AddressableAssetEntry entry)
        {
            // 直接读序列化归属，避免通过 SDK 默认 Settings 或隐式条目查询填充缓存。
            if (_homeFolderGuid == null)
            {
                throw new NotSupportedException("当前 Addressables 版本缺少文件夹成员归属字段。");
            }
            var value = (string)_homeFolderGuid.GetValue(entry);
            return string.IsNullOrEmpty(value) ? null : value;
        }
#endif

        internal static string GetFolderPublication(AddressableAssetGroup folderGroup, string folderAddress,
            string address, out bool includesChildAddress)
        {
            includesChildAddress = true;
#if YL_ADDRESSABLES_5
            if (folderGroup && !string.IsNullOrEmpty(folderAddress) && folderAddress != address)
            {
                // 同官方生效规则：搬至其他组的成员使用原始文件夹所属组的共享键策略。
                foreach (var schema in folderGroup.Schemas)
                {
                    if (!schema || !schema.IsEnabled)
                    {
                        continue;
                    }
                    switch (schema)
                    {
                        case BundledAssetGroupSchema bundle when bundle.IncludeFolderKeysInCatalog:
                            includesChildAddress = bundle.IncludeAddressesForFolderChildren;
                            return folderAddress;
                        case ContentDirectoryGroupSchema directory when directory.IncludeFolderKeysInCatalog:
                            includesChildAddress = directory.IncludeAddressesForFolderChildren;
                            return folderAddress;
                    }
                }
            }
#endif
            return null;
        }

        internal const string IncludeInBuildProperty = "m_IncludeInBuild";

        internal static bool IsGroupIncludedInBuild(AddressableAssetGroup group, BundledAssetGroupSchema schema)
        {
#if YL_ADDRESSABLES_5
            return group && group.IncludeInBuild;
#else
            return schema && schema.IncludeInBuild;
#endif
        }

        internal static bool IsBundleSchemaEnabled(BundledAssetGroupSchema schema)
        {
#if YL_ADDRESSABLES_5
            return schema && schema.IsEnabled;
#else
            return schema;
#endif
        }

        internal static BundledAssetGroupSchema GetIncludedBundleSchema(AddressableAssetGroup group)
        {
            var schema = group ? group.GetSchema<BundledAssetGroupSchema>() : null;
            return IsBundleSchemaEnabled(schema) && IsGroupIncludedInBuild(group, schema) ? schema : null;
        }

        internal static string GetAddressPublicationBlock(AddressableAssetGroup group)
        {
            var schema = group.GetSchema<BundledAssetGroupSchema>();
            if (!IsBundleSchemaEnabled(schema))
            {
                return "此分组没有启用受支持的打包规则";
            }
            if (!IsGroupIncludedInBuild(group, schema))
            {
                return "此分组已排除出构建";
            }

            return schema.IncludeAddressInCatalog ? null : "此分组已关闭地址键发布";
        }

        // Addressables 的 Name 和 Guid getter 在字段缺失时会补写数据。
        internal static (string Guid, string Name) ReadGroupIdentity(AddressableAssetGroup group)
        {
            if (!group)
            {
                return (null, "");
            }

            using var serialized = new SerializedObject(group);
            var generatedGuid = serialized.FindProperty("m_GUID")?.stringValue;
            var name = serialized.FindProperty("m_GroupName")?.stringValue;
            var guid = generatedGuid;
            if (string.IsNullOrEmpty(guid))
            {
                guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(group));
            }
            if (string.IsNullOrEmpty(name))
            {
                name = string.IsNullOrEmpty(generatedGuid) ? group.name : generatedGuid;
            }
            return (guid, name);
        }

        internal static bool IsRuntimeAsset(Type type)
        {
            if (type == null || type == typeof(DefaultAsset))
            {
                return false;
            }
            // 这些类型虽然定义在 Editor 程序集中，Addressables 构建时能将它们映射到运行时类型。
            return type == typeof(AnimatorController) || type == typeof(SceneAsset) ||
                type.FullName == "UnityEditor.Audio.AudioMixerController" || type.FullName == "UnityEditor.Audio.AudioMixerGroupController" ||
                (!type.Assembly.IsDefined(typeof(AssemblyIsEditorAssembly), true) && !BuildUtility.IsEditorAssembly(type.Assembly));
        }

        private static (string SettingsGuid, Hash128 Revision, Dictionary<string, string> Guids) _previewIndex;

        [InitializeOnLoadMethod]
        private static void InstallIconPreview()
        {
            EditorAssetTool.PreviewResolver ??= ResolveIcon;
            // 文件夹成员可能随导入、移动或删除而变化，即使 Addressables 设置本身没有编辑过。
            EditorApplication.projectChanged += ClearPreviewIndex;
            Undo.undoRedoPerformed += ClearPreviewIndex;
        }

        private static void ClearPreviewIndex() => _previewIndex = default;

        private static AddressableAssetSettings ReadDefaultSettings(out string settingsGuid)
        {
            settingsGuid = ResourcePlayModeScripts.ReadProjectDefaultGuid();
            var path = string.IsNullOrEmpty(settingsGuid) ? null : AssetDatabase.GUIDToAssetPath(settingsGuid);
            var settings = string.IsNullOrEmpty(path)
                ? null
                : AssetDatabase.LoadAssetAtPath<AddressableAssetSettings>(path);
            if (!settings)
            {
                throw new InvalidOperationException("请先指定工程默认的 Addressables 设置。");
            }

            return settings;
        }

        // 项目列表不限定主资产类型。只在打开菜单时读取，保留自定义地址的手动输入能力。
        internal static string[] GetAddressChoices(string projectId, Type assetType, AddressableAssetSettings settings = null)
        {
            if (assetType != null)
            {
                try
                {
                    ResourceAddress.ValidateId(projectId, nameof(projectId));
                }
                catch (ArgumentException error)
                {
                    throw new InvalidOperationException("请先选择或输入有效的 Project ID。", error);
                }
            }

            List<AddressableAssetEntry> entries;
            try
            {
                entries = ReadOwnedEntries(settings ? settings : ReadDefaultSettings(out _));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"无法读取资源目录。{error.Message}", error);
            }
            var choices = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var group in entries.GroupBy(entry => entry.address, StringComparer.Ordinal))
            {
                var key = group.Key;
                int split = key?.IndexOf('/') ?? -1;
                if (split <= 0)
                {
                    continue;
                }
                var project = key.Substring(0, split);
                if (assetType != null && project != projectId)
                {
                    continue;
                }

                var path = key.Substring(split + 1);
                try
                {
                    _ = new ResourceAddress(project, path);
                }
                catch (ArgumentException)
                {
                    // Addressables 也允许非 YL 地址，不把这些条目作为候选。
                    continue;
                }

                if (assetType == null)
                {
                    choices.Add(project);
                    continue;
                }
                var match = group.FirstOrDefault(entry =>
                    assetType.IsAssignableFrom(AssetDatabase.GetMainAssetTypeAtPath(entry.AssetPath)));
                if (match == null)
                {
                    continue;
                }
                if (group.Any(entry => entry.guid != match.guid))
                {
                    throw new InvalidOperationException($"资源键「{key}」对应多个 Addressables 条目。");
                }
                choices.Add(path);
            }
            return choices.ToArray();
        }

        private static UnityEngine.Object ResolveIcon(string projectId, string address)
        {
            var key = new ResourceAddress(projectId, address).ToKey();
            var settings = ReadDefaultSettings(out var settingsGuid);
            // 列表每次重绘都逐行取图。仅在索引失效时展开文件夹，缓存 GUID，不持有资产或缩略图。
            var revision = settings.currentHash;
            if (_previewIndex.SettingsGuid != settingsGuid || _previewIndex.Revision != revision)
            {
                var guids = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var entry in ReadOwnedEntries(settings))
                {
                    if (string.IsNullOrEmpty(entry.address))
                    {
                        continue;
                    }
                    if (!guids.TryAdd(entry.address, entry.guid) && guids[entry.address] != entry.guid)
                    {
                        guids[entry.address] = null;
                    }
                }
                _previewIndex = (settingsGuid, revision, guids);
            }

            if (!_previewIndex.Guids.TryGetValue(key, out var guid))
            {
                throw new InvalidOperationException($"未找到与资源地址「{key}」匹配的 Addressables 条目。");
            }
            if (guid == null)
            {
                throw new InvalidOperationException($"资源地址「{key}」对应多个 Addressables 条目。");
            }
            return AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(guid));
        }

        /// <summary>按地址或 GUID 在所选设置中查找唯一资产条目，包括从文件夹等来源继承的条目。</summary>
        /// <param name="settings">仅在归属于该设置的分组中查找。</param>
        /// <param name="key">区分大小写的完整地址或 GUID，不按标签查找。</param>
        /// <returns>匹配的条目，继承项可能为临时对象。仅供读取，找到登记不代表其地址已发布到 Catalog。</returns>
        /// <exception cref="ArgumentException">设置不可用，或键为 null、空串或纯空白。</exception>
        /// <exception cref="InvalidOperationException">没有匹配项，或同一个键匹配到多个不同 GUID。</exception>
        public static AddressableAssetEntry FindUniqueEntry(AddressableAssetSettings settings, string key)
        {
            if (!settings || string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("请选择已有的 Addressables 设置并提供完整的资源键。");
            }

            AddressableAssetEntry result = null;
            foreach (var entry in ReadOwnedEntries(settings))
            {
                if (entry.address != key && entry.guid != key)
                {
                    continue;
                }
                if (result != null && result.guid != entry.guid)
                {
                    throw new InvalidOperationException($"资源键「{key}」对应多个 Addressables 条目。");
                }
                result = entry;
            }
            return result ?? throw new InvalidOperationException($"未找到与资源键「{key}」匹配的 Addressables 条目。");
        }

        internal static AddressableAssetEntry FindEntryByGuid(AddressableAssetSettings settings, string guid)
        {
            var ownedGroups = settings.groups.Where(group => IsOwnedBy(group, settings)).ToArray();
            foreach (var group in ownedGroups)
            {
                var entry = group.GetAssetEntry(guid);
                if (entry != null && entry.parentGroup == group)
                {
                    return entry;
                }
            }
#if !YL_ADDRESSABLES_5
            // Addressables 1.29 优先解析官方集合成员，再解析文件夹继承成员。
            foreach (var group in ownedGroups)
            {
                foreach (var source in group.entries)
                {
                    if (source == null || source.parentGroup != group)
                    {
                        continue;
                    }
                    var member = ResourceEntryCollection.ReadMembers(source.AssetPath)?.FirstOrDefault(item => item.guid == guid);
                    if (member != null)
                    {
                        return ResourceEntryCollection.ProjectMember(member, source);
                    }
                }
            }
#endif
            // Project 菜单和精确搜索只需要查询目标的祖先。普通未登记资产不应触发全 Catalog 展开。
            var assetPath = AssetDatabase.GUIDToAssetPath(guid);
            var path = assetPath;
            EntryReader reader = null;
            while (!string.IsNullOrEmpty(path))
            {
                int separator = path.LastIndexOf('/');
                if (separator < 0)
                {
                    break;
                }

                path = path.Substring(0, separator);
                var folderGuid = AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);
                foreach (var group in ownedGroups)
                {
                    var folder = group.GetAssetEntry(folderGuid);
                    if (folder == null || folder.parentGroup != group)
                    {
                        continue;
                    }

                    reader ??= new EntryReader(settings);
                    var inherited = reader.FindFolderMember(guid, assetPath, folder);
                    if (inherited != null)
                    {
                        return inherited;
                    }
                    break;
                }
            }

#if !YL_ADDRESSABLES_5
            // 普通未登记资产不展开 Player Data。只有实际 Resources 路径或场景可能命中内置条目。
            if (!string.IsNullOrEmpty(assetPath) &&
                (assetPath.IndexOf("/Resources/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 assetPath.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)))
            {
                reader ??= new EntryReader(settings);
                return reader.FindBuiltInMember(guid, assetPath, ownedGroups);
            }
#endif
            return null;
        }

        private static bool IsOwnedBy(AddressableAssetGroup group, AddressableAssetSettings settings) =>
            group && ResourceGroupPolicyEdits.ReadGroupSettings(group) == settings;

        private static List<AddressableAssetEntry> ReadOwnedEntries(AddressableAssetSettings settings)
        {
            var entries = new List<AddressableAssetEntry>();
            bool IsOwned(AddressableAssetGroup group) => IsOwnedBy(group, settings);
            var reader = new EntryReader(settings);
            var collectionEntries = new List<AddressableAssetEntry>();
            foreach (var group in settings.groups.Where(IsOwned))
            {
                foreach (var source in group.entries)
                {
                    reader.Append(source, entries, collectionEntries);
                }
            }
            entries.AddRange(collectionEntries);
            return entries;
        }
    }
}
