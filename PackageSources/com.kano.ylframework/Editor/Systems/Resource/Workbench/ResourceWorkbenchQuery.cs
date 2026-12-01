using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;

namespace YLFramework.Editor.Resource
{
    /// <summary>编排视图按需读取官方条目。浏览仅更新官方文件夹枚举缓存。</summary>
    internal sealed class ResourceWorkbenchQuery
    {
        internal sealed class Group
        {
            internal readonly AddressableAssetGroup Asset;
            internal readonly string Guid;
            internal readonly string Name;
            internal readonly bool CanEdit;
            internal readonly bool Excluded;
            internal readonly string DefaultLabel;

            internal Group(AddressableAssetGroup asset, bool hasOwner, (AddressableAssetGroup Group, bool IsFallback) defaultGroup)
            {
                Asset = asset;
                var identity = ResourceAddressablesAuthoring.ReadGroupIdentity(asset);
                Guid = identity.Guid;
                Name = string.IsNullOrEmpty(identity.Name) ? "未命名分组" : identity.Name;
                DefaultLabel = GetDefaultLabel(asset, defaultGroup);
                CanEdit = hasOwner && !asset.ReadOnly && !string.IsNullOrEmpty(Guid);
                var schema = asset.GetSchema<BundledAssetGroupSchema>();
                Excluded = schema && !schema.IncludeInBuild;
            }
        }

        internal sealed class Row
        {
            internal readonly Group Group;
            internal readonly string AssetGuid;
            internal readonly string SourceGuid;
            internal readonly string Path;
            internal readonly string Address;
            internal readonly string Type;
            internal readonly string[] Labels;
            internal readonly string LabelText;
            internal readonly bool Folder;
            internal readonly bool CanEdit;
            internal bool IsInherited => SourceGuid != null;
            internal (AddressableAssetGroup Group, string Guid, string Source) Identity => (Group.Asset, AssetGuid, SourceGuid);

            internal Row(Group group, AddressableAssetEntry entry, string sourceGuid = null)
            {
                Group = group;
                AssetGuid = entry.guid;
                SourceGuid = sourceGuid;
                Path = entry.AssetPath;
                Address = entry.address;
                Folder = !string.IsNullOrEmpty(Path) && AssetDatabase.IsValidFolder(Path);
                Type = Folder ? "文件夹" : string.IsNullOrEmpty(Path) ? "资产丢失" :
                    AssetDatabase.GetMainAssetTypeAtPath(Path)?.Name ?? "未知";
                Labels = entry.labels.OrderBy(label => label, StringComparer.Ordinal).ToArray();
                LabelText = string.Join("、", Labels);
                CanEdit = sourceGuid == null && group.CanEdit && !entry.ReadOnly && !entry.IsSubAsset &&
                    !string.IsNullOrEmpty(AssetGuid);
            }

            internal bool Matches(string query, string label)
            {
                if (label != null && Array.IndexOf(Labels, label) < 0)
                {
                    return false;
                }

                return string.IsNullOrEmpty(query) || Contains(Address, query) || Contains(Path, query) ||
                    Contains(AssetGuid, query) || Contains(LabelText, query);
            }

            private static bool Contains(string value, string query) =>
                value?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private readonly AddressableAssetSettings _settings;
        private readonly List<Row> _explicit = new();
        private readonly Dictionary<string, int> _labelCounts = new(StringComparer.Ordinal);
        private readonly Dictionary<(AddressableAssetGroup Group, string Guid), Row[]> _expanded = new();

        internal Group[] Groups
        {
            get;
        }
        internal string[] Labels
        {
            get;
        }

        internal static string GetDefaultLabel(AddressableAssetGroup group,
            (AddressableAssetGroup Group, bool IsFallback) defaultGroup)
        {
            if (!group || defaultGroup.Group != group)
            {
                return null;
            }
            return defaultGroup.IsFallback ? "当前后备组" : "默认分组";
        }

        internal ResourceWorkbenchQuery(AddressableAssetSettings settings)
        {
            _settings = settings;
            var defaultGroup = ResourceGroupLifecycleEdits.GetDefault(settings);
            Groups = settings
                ? settings.groups.Where(group => group).Distinct().Select(group => new Group(group, CanExpand(group), defaultGroup))
                    .OrderBy(group => group.Name, StringComparer.OrdinalIgnoreCase).ToArray()
                : Array.Empty<Group>();
            Labels = settings ? settings.GetLabels().Where(label => label != null)
                .OrderBy(label => label, StringComparer.Ordinal).ToArray() : Array.Empty<string>();
            foreach (var group in Groups)
            {
                foreach (var entry in group.Asset.entries)
                {
                    if (entry == null)
                    {
                        continue;
                    }

                    var row = new Row(group, entry);
                    _explicit.Add(row);
                    foreach (var label in row.Labels)
                    {
                        if (label != null)
                        {
                            _labelCounts[label] = CountEntriesWithLabel(label) + 1;
                        }
                    }
                }
            }

            _explicit.Sort((left, right) =>
                StringComparer.OrdinalIgnoreCase.Compare(left.Address, right.Address));
        }

        internal int CountEntriesWithLabel(string label) => _labelCounts.TryGetValue(label, out var count) ? count : 0;

        internal List<Row> FindRows(AddressableAssetGroup group, string query, string label,
            IReadOnlyCollection<(AddressableAssetGroup Group, string Guid)> expandedFolders)
        {
            var rows = new List<Row>();
            foreach (var row in _explicit)
            {
                if (group && row.Group.Asset != group)
                {
                    continue;
                }

                if (row.Matches(query, label))
                {
                    rows.Add(row);
                }

                if (row.Folder && expandedFolders.Contains((row.Group.Asset, row.AssetGuid)))
                {
                    foreach (var child in Expand(row))
                    {
                        if (child.Matches(query, label))
                        {
                            rows.Add(child);
                        }
                    }
                }
            }
            return rows;
        }

        internal Row FindSourceFolder(AddressableAssetGroup group, string assetGuid)
        {
            var path = AssetDatabase.GUIDToAssetPath(assetGuid);
            if (string.IsNullOrEmpty(path))
            {
                return null;
            }

            return _explicit.Where(row => row.Group.Asset == group && row.Folder &&
                    path.StartsWith(row.Path + "/", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(row => row.Path.Length)
                .FirstOrDefault(row => Expand(row).Any(child => child.AssetGuid == assetGuid));
        }

        private Row[] Expand(Row folder)
        {
            if (!CanExpand(folder.Group.Asset))
            {
                return Array.Empty<Row>();
            }

            var key = (folder.Group.Asset, folder.AssetGuid);
            if (_expanded.TryGetValue(key, out var expanded))
            {
                return expanded;
            }

            var entry = folder.Group.Asset.entries.FirstOrDefault(item => item != null && item.guid == folder.AssetGuid);
            var children = new List<AddressableAssetEntry>();
            entry?.GatherAllAssets(children, includeSelf: false, recurseAll: true, includeSubObjects: false);
            expanded = children.Where(child => !string.IsNullOrEmpty(child.guid))
                .Select(child => new Row(folder.Group, child, folder.AssetGuid))
                .OrderBy(child => child.Address, StringComparer.OrdinalIgnoreCase).ToArray();
            _expanded.Add(key, expanded);
            return expanded;
        }

        // SDK folder enumeration reads Group.Settings, which can migrate the legacy project registration.
        internal bool CanExpand(AddressableAssetGroup group) =>
            _settings && ResourceGroupPolicyEdits.ReadGroupSettings(group) == _settings;
    }
}
