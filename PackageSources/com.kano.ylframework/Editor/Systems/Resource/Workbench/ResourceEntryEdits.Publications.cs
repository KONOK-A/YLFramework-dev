using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
#if !YL_ADDRESSABLES_5
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.ResourceProviders;
#endif

namespace YLFramework.Editor.Resource
{
    internal static partial class ResourceEntryEdits
    {
        private static void CheckNewConflicts(AddressableAssetSettings settings,
            Dictionary<string, EntryState> before, Dictionary<string, EntryState> after,
            HashSet<string> beforeLabels, HashSet<string> afterLabels, List<string> errors, string requestedAddress = null)
        {
            // 记录文件和 GUID，避免为预览创建官方隐式条目或临时 Settings。
            var folderAssets = new Dictionary<string, EntryState>(StringComparer.Ordinal);
            var builtInScenes = new HashSet<string>(EditorBuildSettings.scenes.Where(scene => scene.enabled)
                .Select(scene => scene.path), StringComparer.OrdinalIgnoreCase);
            var allFolders = before.Values.Concat(after.Values).Where(row => row.IsFolder)
                .Select(row => row.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var rootFolders = allFolders.Where(path => !allFolders.Any(parent =>
                !string.Equals(parent, path, StringComparison.OrdinalIgnoreCase) && IsInFolder(path, parent))).ToArray();
            if (rootFolders.Length != 0)
            {
                foreach (var guid in AssetDatabase.FindAssets("", rootFolders))
                {
                    var path = AssetDatabase.GUIDToAssetPath(guid);
                    if (builtInScenes.Contains(path) || IsEditorPath(path) || AssetDatabase.IsValidFolder(path))
                    {
                        continue;
                    }
                    folderAssets.TryAdd(guid, new EntryState(guid, path));
                }
            }

            var runtimePaths = new Dictionary<string, bool>(StringComparer.Ordinal);
#if !YL_ADDRESSABLES_5
            var collectionMembers = new Dictionary<string, IReadOnlyList<EntryState>>(StringComparer.Ordinal);
#endif
            var beforeKeys = ProjectKeys(before, beforeLabels);
            if (requestedAddress != null)
            {
#if !YL_ADDRESSABLES_5
                // 旧版内建位置只为待比较的键计算，包含尚未被任何 Bundle 发布的键。
                beforeKeys.TryAdd(requestedAddress, new List<PublishedKey>());
                AddBuiltInKeys(settings, beforeLabels, beforeKeys);
#endif
                if (beforeKeys.TryGetValue(requestedAddress, out var publications) && publications.Count > 0)
                {
                    errors.Add($"资源地址“{requestedAddress}”已由{Describe(publications[0])}发布为资源目录键。");
                }
                return;
            }

            var afterKeys = ProjectKeys(after, afterLabels);
#if !YL_ADDRESSABLES_5
            AddBuiltInKeys(settings, beforeLabels, beforeKeys);
            AddBuiltInKeys(settings, afterLabels, afterKeys);
#endif
            var existing = new HashSet<(string Key, string First, string Second, bool BuiltIn)>();
            foreach (var conflict in FindConflicts(beforeKeys))
            {
                existing.Add(conflict.Identity);
            }
            foreach (var conflict in FindConflicts(afterKeys))
            {
                if (existing.Add(conflict.Identity))
                {
                    errors.Add($"资源目录键“{conflict.Key}”同时由{Describe(conflict.First)}与{Describe(conflict.Second)}发布。");
                }
            }

            Dictionary<string, List<PublishedKey>> ProjectKeys(Dictionary<string, EntryState> explicitEntries, HashSet<string> labels)
            {
                var keys = new Dictionary<string, List<PublishedKey>>(StringComparer.Ordinal);
                var schemas = new Dictionary<AddressableAssetGroup, BundledAssetGroupSchema>();
                var folders = explicitEntries.Values.Where(entry => entry.IsFolder)
                    .ToDictionary(entry => entry.Path, StringComparer.OrdinalIgnoreCase);
                foreach (var entry in explicitEntries.Values)
                {
                    if (!entry.IsFolder)
                    {
#if !YL_ADDRESSABLES_5
                        if (!collectionMembers.TryGetValue(entry.Path, out var members))
                        {
                            members = ReadCollectionMembers(entry.Path);
                            collectionMembers.Add(entry.Path, members);
                        }
                        if (members != null)
                        {
                            foreach (var member in members)
                            {
                                if (!explicitEntries.ContainsKey(member.Guid))
                                {
                                    Publish(member.With(entry.Group, member.Address, member.Labels.Union(entry.Labels, StringComparer.Ordinal)));
                                }
                            }
                            continue;
                        }
#endif
                        EntryState home = null;
#if YL_ADDRESSABLES_5
                        if (entry.HomeFolderGuid != null &&
                            explicitEntries.TryGetValue(entry.HomeFolderGuid, out var candidate) &&
                            candidate.IsFolder && candidate.HomeFolderGuid == null &&
                            entry.Path.StartsWith(candidate.Path + "/", StringComparison.Ordinal))
                        {
                            home = candidate;
                        }
#endif
                        Publish(entry, home);
                    }
                }
                foreach (var asset in folderAssets.Values)
                {
                    if (!explicitEntries.ContainsKey(asset.Guid) && FindFolder(asset.Path, folders) is EntryState folder)
                    {
                        Publish(asset.With(folder.Group, folder.Address + asset.Path.Substring(folder.Path.Length),
                            folder.Labels), folder);
                    }
                }
                return keys;

                void Publish(EntryState entry, EntryState folder = null)
                {
                    if (entry.Group == null || string.IsNullOrEmpty(entry.Path))
                    {
                        return;
                    }
                    if (!schemas.TryGetValue(entry.Group, out var schema))
                    {
                        schema = ResourceAddressablesAuthoring.GetIncludedBundleSchema(entry.Group);
                        schemas.Add(entry.Group, schema);
                    }
                    if (!schema)
                    {
                        return;
                    }
                    if (!runtimePaths.TryGetValue(entry.Path, out var supported))
                    {
                        supported = ResourceAddressablesAuthoring.IsRuntimeAsset(AssetDatabase.GetMainAssetTypeAtPath(entry.Path));
                        runtimePaths.Add(entry.Path, supported);
                    }
                    if (!supported)
                    {
                        return;
                    }

                    var folderKey = ResourceAddressablesAuthoring.GetFolderPublication(folder?.Group, folder?.Address,
                        entry.Address, out bool includesChildAddress);
                    if (folderKey != null)
                    {
                        AddKey(keys, folderKey, new PublishedKey(entry, isLabel: true));
                    }
                    if (schema.IncludeAddressInCatalog && includesChildAddress && !string.IsNullOrWhiteSpace(entry.Address))
                    {
                        AddKey(keys, entry.Address, new PublishedKey(entry, isLabel: false));
                    }
                    if (schema.IncludeGUIDInCatalog)
                    {
                        AddKey(keys, entry.Guid, new PublishedKey(entry, isLabel: false));
                    }
                    if (schema.IncludeLabelsInCatalog)
                    {
                        foreach (var label in entry.Labels.Where(labels.Contains))
                        {
                            AddKey(keys, label, new PublishedKey(entry, isLabel: true));
                        }
                    }
                }
            }
        }

#if !YL_ADDRESSABLES_5
        private static IReadOnlyList<EntryState> ReadCollectionMembers(string path)
        {
            return ResourceEntryCollection.ReadMembers(path)?
                .Select(member => new EntryState(member.guid, AssetDatabase.GUIDToAssetPath(member.guid),
                    address: member.address, labels: member.labels)).ToArray();
        }

        private static void AddBuiltInKeys(AddressableAssetSettings settings, HashSet<string> labels,
            Dictionary<string, List<PublishedKey>> keys)
        {
            if (keys.Count == 0)
            {
                return;
            }
            var locations = new List<ContentCatalogDataEntry>();
            var providerTypes = new HashSet<Type>();
            var locationChecks = new Dictionary<AddressableAssetEntry, bool>();
            foreach (var (identity, sources) in ResourceAddressablesAuthoring.GatherPlayerDataKeys(settings, labels))
            {
                if (!keys.ContainsKey(identity.Key))
                {
                    continue;
                }

                var queryType = identity.IsScene ? typeof(SceneInstance) : typeof(UnityEngine.Object);
                foreach (var (entry, isLabel) in sources)
                {
                    if (!locationChecks.TryGetValue(entry, out var publishes))
                    {
                        publishes = ResourceAddressablesAuthoring.HasPlayerDataLocation(entry,
                            false, queryType, locations, providerTypes);
                        locationChecks.Add(entry, publishes);
                    }
                    if (publishes)
                    {
                        var state = new EntryState(entry.guid, entry.AssetPath, entry.parentGroup);
                        AddKey(keys, identity.Key, new PublishedKey(state, isLabel, builtIn: true));
                    }
                }
            }
        }
#endif

        private static void AddKey(Dictionary<string, List<PublishedKey>> keys, string key, PublishedKey publication)
        {
            if (!keys.TryGetValue(key, out var matches))
            {
                matches = new List<PublishedKey>();
                keys.Add(key, matches);
            }
            matches.Add(publication);
        }

        private static IEnumerable<KeyConflict> FindConflicts(Dictionary<string, List<PublishedKey>> keys)
        {
            foreach (var (key, matches) in keys)
            {
                if (matches.Count < 2)
                {
                    continue;
                }
                for (var i = 0; i < matches.Count; i++)
                {
                    var single = matches[i];
                    if (single.IsLabel)
                    {
                        continue;
                    }
                    for (var j = 0; j < matches.Count; j++)
                    {
                        var other = matches[j];
                        if ((!other.IsLabel && j <= i) || !CanConflict(single, other))
                        {
                            continue;
                        }
                        yield return new KeyConflict(key, single, other);
                    }
                }
            }
        }

        private static bool CanConflict(PublishedKey first, PublishedKey second)
        {
            if (first.BuiltIn || second.BuiltIn)
            {
                return first.BuiltIn != second.BuiltIn && first.Entry.IsScene == second.Entry.IsScene;
            }
            return first.Entry.Guid != second.Entry.Guid &&
                (!second.IsLabel || first.Entry.IsScene == second.Entry.IsScene);
        }

        private static string Describe(PublishedKey key)
        {
            var entry = key.Entry;
            var name = ResourceAddressablesAuthoring.ReadGroupIdentity(entry.Group).Name;
            return $"分组“{name}”中的“{entry.DisplayPath}”";
        }

        private readonly struct PublishedKey
        {
            internal PublishedKey(EntryState entry, bool isLabel, bool builtIn = false)
            {
                Entry = entry;
                IsLabel = isLabel;
                BuiltIn = builtIn;
            }

            internal EntryState Entry
            {
                get;
            }
            internal bool IsLabel
            {
                get;
            }
            internal bool BuiltIn
            {
                get;
            }
        }

        private readonly struct KeyConflict
        {
            internal KeyConflict(string key, PublishedKey first, PublishedKey second)
            {
                Key = key;
                First = first;
                Second = second;
            }

            internal string Key
            {
                get;
            }
            internal PublishedKey First
            {
                get;
            }
            internal PublishedKey Second
            {
                get;
            }

            internal (string Key, string First, string Second, bool BuiltIn) Identity =>
                string.CompareOrdinal(First.Entry.Guid, Second.Entry.Guid) <= 0
                    ? (Key, First.Entry.Guid, Second.Entry.Guid, First.BuiltIn || Second.BuiltIn)
                    : (Key, Second.Entry.Guid, First.Entry.Guid, First.BuiltIn || Second.BuiltIn);
        }
    }

}

