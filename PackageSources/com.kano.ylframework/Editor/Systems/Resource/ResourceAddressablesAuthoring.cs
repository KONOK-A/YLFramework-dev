using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.Animations;
using UnityEngine;
#if YL_ADDRESSABLES_LEGACY_PLAYER_DATA
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.ResourceProviders;
#endif
using BuildUtility = UnityEditor.AddressableAssets.Build.BuildUtility;

namespace YLFramework.Editor.Resource
{
    /// <summary>检查官方 Addressables 配置，不建立第二份资源目录。</summary>
    /// <remarks>检查不写入资产或 .meta，也不主动标记资产为脏；官方枚举可刷新内存中的 IsFolder 和 SubAssets 等缓存。</remarks>
    public static class ResourceAddressablesAuthoring
    {
        /// <summary>检查受控启动更新及单资产键的必要前置；返回可定位的错误，不自动修复配置。</summary>
        /// <param name="settings">应用明确提供的官方配置；为空时仅报告缺失。</param>
        /// <returns>当前配置的错误快照；没有错误时为空数组。</returns>
        public static string[] Validate(AddressableAssetSettings settings) => Inspect(settings, validateStartup: true).Errors.ToArray();

        internal sealed class PublishedKeys
        {
            internal readonly List<string> Errors = new();
            internal readonly List<string> Warnings = new();
            internal readonly HashSet<string> Addresses = new(StringComparer.Ordinal);
            internal readonly HashSet<string> Labels = new(StringComparer.Ordinal);
            internal readonly List<ResourceAuthoringIssue> Issues = new();

            internal void AddIssue(ResourceAuthoringIssueCode code, bool isError, string title, string detail,
                params ResourceAuthoringTarget[] targets)
            {
                Issues.Add(new ResourceAuthoringIssue(code, isError, title, detail, targets));
                (isError ? Errors : Warnings).Add(detail);
            }
        }

        internal static PublishedKeys Inspect(AddressableAssetSettings settings, bool validateStartup = false)
        {
            var result = new PublishedKeys();
            if (!settings)
            {
                result.AddIssue(ResourceAuthoringIssueCode.MissingSettings, true,
                    "尚未创建官方资源设置", "Addressables settings have not been created.");
                return result;
            }

            if (validateStartup && !settings.DisableCatalogUpdateOnStartup)
            {
                result.AddIssue(ResourceAuthoringIssueCode.AutomaticCatalogUpdates, true,
                    "启动时仍会自动检查资源目录更新",
                    "Controlled startup updates require automatic Catalog update checks to be disabled before initialization.",
                    new ResourceAuthoringTarget("定位启动更新设置", field: nameof(settings.DisableCatalogUpdateOnStartup)));
            }

#if YL_ADDRESSABLES_LEGACY_PLAYER_DATA
            // 1.25 展开 Resources 时会取得全局 Settings，可能同步处理导入并迁移旧 Profile。
            // 保留现场，由作者确认格式后才能给出完整的 Catalog 键检查结果。
            if (!ResourceGroupPolicyEdits.HasCurrentProfileFormat(settings))
            {
                result.AddIssue(ResourceAuthoringIssueCode.UnsupportedProfileFormat, true,
                    "请先在官方 Profiles 中确认并保存当前 Profile 格式，再检查 Catalog 键",
                    "Addressables 1.25 Catalog key validation requires a confirmed current Profile format.");
                return result;
            }
#endif
            var groups = new Dictionary<AddressableAssetGroup, (string Guid, string Name)>();
            var singleKeys = new Dictionary<string, AddressableAssetEntry>(StringComparer.Ordinal);
            var labelEntries = new Dictionary<string, List<AddressableAssetEntry>>(StringComparer.Ordinal);
            var registeredLabels = new HashSet<string>(settings.GetLabels(), StringComparer.Ordinal);
#if YL_ADDRESSABLES_LEGACY_PLAYER_DATA
            var playerKeys = GatherPlayerDataKeys(settings, registeredLabels);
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
                        new ResourceAuthoringTarget("定位分组", guid));
                    continue;
                }
                if (group.entries.Count == 0)
                {
                    continue;
                }
                var schema = group.GetSchema<BundledAssetGroupSchema>();
                if (!schema || !schema.IncludeInBuild)
                {
#if YL_ADDRESSABLES_LEGACY_PLAYER_DATA
                    if (!schema && group.GetSchema<PlayerDataGroupSchema>())
                    {
                        continue;
                    }
#endif
                    var (guid, name) = GetGroup(group);
                    if (schema)
                    {
                        result.AddIssue(ResourceAuthoringIssueCode.GroupExcludedFromBuild, false,
                            $"分组「{name}」已排除，不生成该组的资源键常量",
                            $"Group '{name}' is excluded by IncludeInBuild; it contributes no generated keys.",
                            new ResourceAuthoringTarget("定位分组", guid, field: nameof(schema.IncludeInBuild)));
                    }
                    else
                    {
                        result.AddIssue(ResourceAuthoringIssueCode.UnsupportedGroupSchema, false,
                            $"分组「{name}」没有受支持的打包规则",
                            $"Group '{name}' has no packed Bundle schema or supported Player Data schema; custom key publication is unsupported.",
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
                        new ResourceAuthoringTarget("定位分组发布键", guid, field: disabled.Count == 1 ? disabled[0] : null));
                }

                entries.Clear();
                foreach (var raw in group.entries)
                {
                    if (string.IsNullOrEmpty(AssetDatabase.GUIDToAssetPath(raw.guid)))
                    {
                        result.AddIssue(ResourceAuthoringIssueCode.MissingAsset, true,
                            $"条目「{raw.address}」的资产已丢失",
                            "Missing asset for Addressables entry: " + Describe(raw), Locate(raw));
                        continue;
                    }
#if YL_ADDRESSABLES_LEGACY_PLAYER_DATA
                    if (AppendCollectionMembers(settings, raw, entries))
                    {
                        continue;
                    }
#endif
                    raw.GatherAllAssets(entries, true, true, false);
                }

                foreach (var entry in entries)
                {
                    if (!IsRuntimeAsset(entry.MainAssetType))
                    {
                        result.AddIssue(ResourceAuthoringIssueCode.UnsupportedAssetType, true,
                            $"条目「{entry.address}」的资产类型不会进入构建",
                            "Editor-only or unsupported Addressables asset would be stripped from the build: " + Describe(entry),
                            Locate(entry));
                        continue;
                    }
                    if (schema.IncludeAddressInCatalog)
                    {
                        if (string.IsNullOrWhiteSpace(entry.address))
                        {
                            result.AddIssue(ResourceAuthoringIssueCode.EmptyAddress, true,
                                $"条目「{entry.AssetPath}」需要非空地址",
                                "An exact nonempty address is required: " + Describe(entry), Locate(entry, field: nameof(entry.address)));
                        }
                        else
                        {
                            RegisterSingleKey(entry.address, entry);
                            result.Addresses.Add(entry.address);
                        }
                    }
                    if (schema.IncludeGUIDInCatalog)
                    {
                        RegisterSingleKey(entry.guid, entry);
                    }
                    if (!schema.IncludeLabelsInCatalog)
                    {
                        continue;
                    }
                    // CreateKeyList removes unregistered labels; validation must not modify authoring data.
                    foreach (var label in entry.labels.Where(registeredLabels.Contains))
                    {
#if YL_ADDRESSABLES_LEGACY_PLAYER_DATA
                        CheckPlayerDataCollision(label, entry, isLabel: true);
#endif
                        if (!labelEntries.TryGetValue(label, out var members))
                        {
                            labelEntries.Add(label, members = new List<AddressableAssetEntry>());
                        }
                        members.Add(entry);
                        result.Labels.Add(label);
                    }
                }
            }

            foreach (var (key, members) in labelEntries)
            {
                if (!singleKeys.TryGetValue(key, out var single))
                {
                    continue;
                }
                foreach (var member in members.Where(entry => entry.guid != single.guid))
                {
                    // All ordinary assets can match an Object query; scenes use the separate SceneInstance query.
                    if (member.IsScene == single.IsScene)
                    {
                        var queryType = single.IsScene ? "SceneInstance" : "UnityEngine.Object";
                        result.AddIssue(ResourceAuthoringIssueCode.AmbiguousKey, true,
                            $"资源键「{key}」同时指向单条目和标签中的另一条目",
                            $"Ambiguous Addressables key '{key}' for {queryType}: {Describe(single)} / label on {Describe(member)}",
                            Locate(single), Locate(member, "定位标签引用的条目"));
                    }
                }
            }
            return result;

            void RegisterSingleKey(string key, AddressableAssetEntry entry)
            {
#if YL_ADDRESSABLES_LEGACY_PLAYER_DATA
                CheckPlayerDataCollision(key, entry, isLabel: false);
#endif
                if (singleKeys.TryGetValue(key, out var previous) && previous.guid != entry.guid)
                {
                    result.AddIssue(ResourceAuthoringIssueCode.AmbiguousKey, true,
                        $"资源键「{key}」指向多个条目",
                        $"Ambiguous Addressables key '{key}': {Describe(previous)} / {Describe(entry)}",
                        Locate(previous, "定位第一项"), Locate(entry, "定位第二项"));
                }
                else
                {
                    singleKeys[key] = entry;
                }
            }

#if YL_ADDRESSABLES_LEGACY_PLAYER_DATA
            void CheckPlayerDataCollision(string key, AddressableAssetEntry bundle, bool isLabel)
            {
                if (!playerKeys.TryGetValue((key, bundle.IsScene), out var matches))
                {
                    return;
                }
                var queryType = bundle.IsScene ? typeof(SceneInstance) : typeof(UnityEngine.Object);
                foreach (var (player, playerIsLabel) in matches)
                {
                    if ((isLabel && playerIsLabel) || !HasLocation(player, false, queryType) || !HasLocation(bundle, true, queryType))
                    {
                        continue;
                    }
                    var error = $"Ambiguous Addressables key '{key}' for {queryType}: built-in {Describe(player)} / bundle {Describe(bundle)}";
                    if (playerConflicts.Add(error))
                    {
                        result.AddIssue(ResourceAuthoringIssueCode.AmbiguousBuiltInKey, true,
                            $"资源键「{key}」同时由内建数据和已打包条目发布", error,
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

            ResourceAuthoringTarget Locate(AddressableAssetEntry entry, string label = "定位条目", string field = null,
                bool isBuiltIn = false)
            {
                var source = entry.ParentEntry;
                while (source?.ParentEntry != null)
                {
                    source = source.ParentEntry;
                }
                return new ResourceAuthoringTarget(label, GetGroup(entry.parentGroup).Guid, entry.guid, source?.guid, field, isBuiltIn);
            }
        }

#if YL_ADDRESSABLES_LEGACY_PLAYER_DATA
        internal static bool HasPlayerDataLocation(AddressableAssetEntry entry, bool bundled, Type queryType,
            List<ContentCatalogDataEntry> locations, HashSet<Type> providerTypes)
        {
            locations.Clear();
            var provider = bundled ? typeof(BundledAssetProvider).FullName :
                entry.IsScene ? string.Empty : typeof(LegacyResourcesProvider).FullName;
            // Probe runtime types without building. CreateKeyList can prune invalid labels shared with the source entry.
            entry.CreateCatalogEntries(locations, bundled, provider, null, null, null, providerTypes,
                includeAddress: true, includeGUID: false, includeLabels: false, assetsInBundle: null);
            return locations.Any(location => queryType.IsAssignableFrom(location.ResourceType));
        }

        internal static Dictionary<(string Key, bool IsScene), List<(AddressableAssetEntry Entry, bool IsLabel)>> GatherPlayerDataKeys(
            AddressableAssetSettings settings, HashSet<string> registeredLabels)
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

                // Match BuildScriptBase.CreateLocationsForPlayerData, including the official pseudo-entry expansion.
                entries.Clear();
                group.GatherAllAssets(entries, true, true, false, CanGatherWithSdk);
                foreach (var source in group.entries)
                {
                    AppendCollectionMembers(settings, source, entries);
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

        private static bool CanGatherWithSdk(AddressableAssetEntry entry) =>
            !ResourceEntryCollection.IsCollection(entry.AssetPath);

        private static bool AppendCollectionMembers(AddressableAssetSettings settings, AddressableAssetEntry source,
            List<AddressableAssetEntry> entries)
        {
            var members = ResourceEntryCollection.ReadMembers(source.AssetPath);
            if (members == null)
            {
                return false;
            }

            foreach (var member in members)
            {
                if (!settings.groups.Any(group => group && group.GetAssetEntry(member.guid) != null))
                {
                    entries.Add(ResourceEntryCollection.ProjectMember(member, source));
                }
            }
            return true;
        }
#endif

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
            // These Editor types have official runtime projections in both supported Addressables versions.
            return type == typeof(AnimatorController) || type == typeof(SceneAsset) ||
                type.FullName == "UnityEditor.Audio.AudioMixerController" || type.FullName == "UnityEditor.Audio.AudioMixerGroupController" ||
                (!type.Assembly.IsDefined(typeof(AssemblyIsEditorAssembly), true) && !BuildUtility.IsEditorAssembly(type.Assembly));
        }

        /// <summary>从官方配置查找唯一主资产；缺失或歧义时拒绝，不以第一项作为静默回退。</summary>
        /// <param name="settings">应用明确提供的官方配置。</param>
        /// <param name="key">区分大小写的官方 address 或资产 GUID。</param>
        /// <returns>对应官方条目，只借读，不更改配置。</returns>
        public static AddressableAssetEntry FindUniqueEntry(AddressableAssetSettings settings, string key)
        {
            if (!settings || string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("An existing settings asset and an exact key are required.");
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
                    throw new InvalidOperationException("Ambiguous Addressables key: " + key);
                }
                result = entry;
            }
            return result ?? throw new InvalidOperationException("No Addressables entry matches: " + key);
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
#if YL_ADDRESSABLES_LEGACY_PLAYER_DATA
            // Addressables 1.25 resolves an official collection member before an inherited folder member.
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
            return ReadOwnedEntries(settings, includeCollectionMembers: false)
                .FirstOrDefault(entry => entry.guid == guid);
        }

        private static bool IsOwnedBy(AddressableAssetGroup group, AddressableAssetSettings settings) =>
            group && ResourceGroupPolicyEdits.ReadGroupSettings(group) == settings;

        private static List<AddressableAssetEntry> ReadOwnedEntries(AddressableAssetSettings settings,
            bool includeCollectionMembers = true)
        {
            var entries = new List<AddressableAssetEntry>();
            bool IsOwned(AddressableAssetGroup group) => IsOwnedBy(group, settings);
#if YL_ADDRESSABLES_LEGACY_PLAYER_DATA
            settings.GetAllAssets(entries, false, IsOwned, CanGatherWithSdk);
            if (includeCollectionMembers)
            {
                foreach (var group in settings.groups.Where(IsOwned))
                {
                    foreach (var source in group.entries)
                    {
                        AppendCollectionMembers(settings, source, entries);
                    }
                }
            }
#else
            settings.GetAllAssets(entries, false, IsOwned);
#endif
            return entries;
        }
    }
}
