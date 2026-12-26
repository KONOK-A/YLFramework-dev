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
        internal static HashSet<string> EnabledScenePaths() =>
            new(EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path),
                StringComparer.OrdinalIgnoreCase);

        internal sealed class ConflictIndex
        {
            internal readonly Dictionary<string, KeyConflict> ByError = new(StringComparer.Ordinal);
            internal readonly HashSet<string> Guids = new(StringComparer.Ordinal);
        }

        internal readonly struct KeyConflict
        {
            internal readonly string Key;
            internal readonly int Count;
            internal readonly EntryState First;
            internal readonly EntryState Second;
            internal readonly bool Existing;

            internal KeyConflict(string key, int count, EntryState first, EntryState second, bool existing)
            {
                Key = key;
                Count = count;
                First = first;
                Second = second;
                Existing = existing;
            }
        }

        private static ConflictIndex CheckNewConflicts(AddressableAssetSettings settings,
            Dictionary<string, EntryState> before, Dictionary<string, EntryState> after,
            HashSet<string> beforeLabels, HashSet<string> afterLabels, List<string> errors, string requestedAddress = null,
            PackingPreview packing = null)
        {
            // 记录文件和 GUID，避免为预览创建官方隐式条目或临时 Settings。
            var folderAssets = new Dictionary<string, EntryState>(StringComparer.Ordinal);
            var builtInScenes = EnabledScenePaths();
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
                return null;
            }

            var afterKeys = ProjectKeys(after, afterLabels);
#if !YL_ADDRESSABLES_5
            AddBuiltInKeys(settings, beforeLabels, beforeKeys);
            AddBuiltInKeys(settings, afterLabels, afterKeys);
#endif
            ConflictIndex conflicts = null;
            foreach (var (key, matches) in afterKeys)
            {
                if (matches.Count < 2 || matches.All(match => match.IsShared))
                {
                    continue;
                }
                beforeKeys.TryGetValue(key, out var previous);
                if (FindNewConflict(previous, matches) is { } conflict)
                {
                    // 同一条目的地址和标签可能同名。按发布条目计数，只列出一对实际新增冲突的双方。
                    int count = matches.Select(match => (match.Entry.Guid, match.BuiltIn)).Distinct().Count();
                    var first = Describe(conflict.First);
                    var second = Describe(conflict.Second);
                    var error = count == 2
                        ? $"资源目录键“{key}”同时由{first}与{second}发布。"
                        : $"资源目录键“{key}”共有 {count} 个发布条目。其中{first}与{second}发生新冲突。";
                    errors.Add(error);
                    conflicts ??= new ConflictIndex();
                    conflicts.ByError[error] = new KeyConflict(key, count, conflict.First.Entry, conflict.Second.Entry,
                        conflict.Existing);
                    MarkConflictRows(matches, conflicts.Guids);
                }
            }
            return conflicts;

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
                            packing?.MarkCollection(entry.Group);
                            foreach (var member in members)
                            {
                                if (!explicitEntries.ContainsKey(member.Guid))
                                {
                                    Publish(member.With(entry.Group, member.Address,
                                        member.Labels.Union(entry.Labels, StringComparer.Ordinal)), sourceGuid: entry.Guid);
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
                // 显式条目优先。其余文件按最近的已登记父文件夹推导地址，删除显式登记也可能重新暴露继承来的键。
                foreach (var asset in folderAssets.Values)
                {
                    if (!explicitEntries.ContainsKey(asset.Guid) && FindFolder(asset.Path, folders) is EntryState folder)
                    {
                        Publish(asset.With(folder.Group, folder.Address + asset.Path.Substring(folder.Path.Length),
                            folder.Labels), folder);
                    }
                }
                return keys;

                void Publish(EntryState entry, EntryState folder = null, string sourceGuid = null)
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

                    packing?.Include(entry, folder, ReferenceEquals(explicitEntries, after));
                    foreach (var (key, kind) in ResourceAddressablesAuthoring.GetPublishedKeys(schema,
                        folder?.Group, folder?.Address, entry.Address, entry.Guid, entry.Labels, labels))
                    {
                        if (kind == ResourceAddressablesAuthoring.PublicationKind.Address && string.IsNullOrWhiteSpace(key))
                        {
                            continue;
                        }
                        bool isShared = kind is ResourceAddressablesAuthoring.PublicationKind.Label or
                            ResourceAddressablesAuthoring.PublicationKind.Folder;
                        AddKey(keys, key, new PublishedKey(entry, isShared, sourceGuid: folder?.Guid ?? sourceGuid));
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
                            bundled: false, queryType, locations, providerTypes);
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

        private static void MarkConflictRows(List<PublishedKey> matches, HashSet<string> guids)
        {
            // 同键不一定冲突。每类发布者最多取两个不同 GUID，足以排除自身且避免逐对比较。
            var owners = new List<ResourceAddressablesAuthoring.KeyOwner>();
            foreach (var group in matches.GroupBy(match => (match.Entry.IsScene, match.IsShared, match.BuiltIn)))
            {
                var first = group.First();
                owners.Add(first.Owner);
                foreach (var other in group)
                {
                    if (other.Entry.Guid != first.Entry.Guid)
                    {
                        owners.Add(other.Owner);
                        break;
                    }
                }
            }
            foreach (var match in matches)
            {
                if (match.BuiltIn)
                {
                    continue;
                }
                var current = match.Owner;
                foreach (var owner in owners)
                {
                    if (current.ConflictsWith(owner))
                    {
                        // 移除显式条目可能重新暴露隐式成员，编辑文件夹或集合也可能改变成员的发布键。
                        guids.Add(match.Entry.Guid);
                        if (match.SourceGuid != null)
                        {
                            guids.Add(match.SourceGuid);
                        }
                        break;
                    }
                }
            }
        }

        private static (PublishedKey First, PublishedKey Second, bool Existing)? FindNewConflict(
            List<PublishedKey> previous, List<PublishedKey> matches)
        {
            var before = previous?.ToLookup(match => match.Entry.Guid, StringComparer.Ordinal);
            var exclusive = matches.Where(match => !match.IsShared).ToList();
            foreach (var first in matches)
            {
                // 路径在同一轮预览中固定。新增冲突至少有一方是新发布者，或从共享键转成了独占键。
                if (before != null && before[first.Entry.Guid].Any(old =>
                    old.BuiltIn == first.BuiltIn && (first.IsShared || !old.IsShared)))
                {
                    continue;
                }
                // 同名标签可由大量资产共享，共享键只需和独占键比较。
                foreach (var second in first.IsShared ? exclusive : matches)
                {
                    if (!first.Owner.ConflictsWith(second.Owner))
                    {
                        continue;
                    }
                    // 旧冲突按双方 GUID 和是否涉及内置内容识别，不能只看键名或冲突数量。
                    if (before != null && before[first.Entry.Guid].Any(left => before[second.Entry.Guid].Any(right =>
                        (left.BuiltIn || right.BuiltIn) == (first.BuiltIn || second.BuiltIn) &&
                        left.Owner.ConflictsWith(right.Owner))))
                    {
                        continue;
                    }
                    // 旧版内建内容只按待比较的键收集。首次发布该键时，原有 Resources 位置也可能不在 before 中。
                    bool existing = second.BuiltIn ||
                        (before != null && before[second.Entry.Guid].Any(old => !old.BuiltIn));
                    return (first, second, existing);
                }
            }
            return null;
        }

        private static string Describe(PublishedKey key)
        {
            var entry = key.Entry;
            var name = ResourceAddressablesAuthoring.ReadGroupIdentity(entry.Group).Name;
            return $"分组“{name}”中的“{entry.DisplayPath}”";
        }

        private readonly struct PublishedKey
        {
            internal PublishedKey(EntryState entry, bool isShared, bool builtIn = false, string sourceGuid = null)
            {
                Entry = entry;
                IsShared = isShared;
                BuiltIn = builtIn;
                SourceGuid = sourceGuid;
            }

            internal ResourceAddressablesAuthoring.KeyOwner Owner =>
                new(Entry.Guid, Entry.IsScene, IsShared, BuiltIn);

            internal EntryState Entry
            {
                get;
            }
            internal string SourceGuid
            {
                get;
            }
            internal bool IsShared
            {
                get;
            }
            internal bool BuiltIn
            {
                get;
            }
        }
    }
}
