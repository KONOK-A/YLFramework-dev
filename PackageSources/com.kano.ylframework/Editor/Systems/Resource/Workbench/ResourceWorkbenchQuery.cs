using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;

namespace YLFramework.Editor.Resource
{
    /// <summary>编排视图按需读取官方条目。浏览仅更新官方文件夹枚举缓存。</summary>
    internal sealed class ResourceWorkbenchQuery
    {
        // 展开到可以区分的最短父路径。同一来源即使出现多次也只计算一次。
        internal static Dictionary<string, string> QualifyAssetNames(IEnumerable<string> paths)
        {
            var qualified = new Dictionary<string, string>(StringComparer.Ordinal);
            var conflicts = paths.Where(path => !string.IsNullOrEmpty(path)).Distinct(StringComparer.Ordinal)
                .GroupBy(Path.GetFileName, StringComparer.Ordinal);
            while (true)
            {
                var matches = conflicts.Where(group => group.Count() > 1).SelectMany(group => group).ToArray();
                if (matches.Length == 0)
                {
                    return qualified;
                }
                foreach (var path in matches)
                {
                    var name = qualified.TryGetValue(path, out var shorter) ? shorter : Path.GetFileName(path);
                    int end = path.Length - name.Length - 1;
                    int start = end <= 0 ? 0 : path.LastIndexOf('/', end - 1) + 1;
                    qualified[path] = path.Substring(start);
                }
                conflicts = matches.GroupBy(path => qualified[path], StringComparer.Ordinal);
            }
        }

        internal readonly struct LabelFilter : IEquatable<LabelFilter>
        {
            internal LabelFilter(string label)
            {
                Label = label;
            }

            // 可空筛选器的 null 表示不限标签，默认结构体则只匹配没有标签的条目。
            internal static LabelFilter Unlabeled => default;
            internal string Label
            {
                get;
            }
            internal bool IsUnlabeled => Label == null;
            internal string Caption => Label ?? "无标签";

            public bool Equals(LabelFilter other) => StringComparer.Ordinal.Equals(Label, other.Label);
            public override bool Equals(object obj) => obj is LabelFilter other && Equals(other);
            public override int GetHashCode() => Label == null ? 0 : StringComparer.Ordinal.GetHashCode(Label);
        }

        internal sealed class Group
        {
            internal readonly AddressableAssetGroup Asset;
            internal readonly string Guid;
            internal readonly string Name;
            internal readonly bool CanEdit;
            internal readonly bool HasOwner;
            internal readonly bool IsExcludedFromBuild;
            internal readonly string DefaultLabel;

            internal Group(AddressableAssetGroup asset, bool hasOwner, (AddressableAssetGroup Group, bool IsFallback) defaultGroup)
            {
                Asset = asset;
                var identity = ResourceAddressablesAuthoring.ReadGroupIdentity(asset);
                Guid = identity.Guid;
                Name = string.IsNullOrEmpty(identity.Name) ? "未命名分组" : identity.Name;
                DefaultLabel = GetDefaultLabel(asset, defaultGroup);
                HasOwner = hasOwner;
                CanEdit = hasOwner && !asset.ReadOnly && !string.IsNullOrEmpty(Guid);
                var schema = asset.GetSchema<BundledAssetGroupSchema>();
#if YL_ADDRESSABLES_5
                IsExcludedFromBuild = !ResourceAddressablesAuthoring.IsGroupIncludedInBuild(asset, schema);
#else
                IsExcludedFromBuild = schema && !ResourceAddressablesAuthoring.IsGroupIncludedInBuild(asset, schema);
#endif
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
            internal readonly System.Type AssetType;
            internal readonly string[] Labels;
            internal readonly string LabelText;
            internal readonly bool IsFolder;
            internal readonly bool IsCollection;
            internal readonly bool IsMissingAsset;
            internal bool IsContainer => IsFolder || IsCollection;
            internal readonly bool CanEdit;
            internal bool IsInherited => SourceGuid != null;
            internal (AddressableAssetGroup Group, string Guid, string Source) Identity => (Group.Asset, AssetGuid, SourceGuid);

            internal Row(Group group, AddressableAssetEntry entry, string sourceGuid = null)
            {
                Group = group;
                AssetGuid = entry.guid;
                SourceGuid = sourceGuid;
                // 显式 GUID 直接读取资产数据库，避免官方条目缓存保留移动或删除前的路径。
                bool hasAssetGuid = sourceGuid == null && !entry.IsSubAsset &&
                    System.Guid.TryParseExact(AssetGuid, "N", out _);
                Path = hasAssetGuid ? AssetDatabase.GUIDToAssetPath(AssetGuid) : entry.AssetPath;
                Address = entry.address;
                IsFolder = !string.IsNullOrEmpty(Path) && AssetDatabase.IsValidFolder(Path);
                var type = IsFolder || string.IsNullOrEmpty(Path) ? null : AssetDatabase.GetMainAssetTypeAtPath(Path);
                AssetType = type;
                IsMissingAsset = hasAssetGuid && type == null && !IsFolder &&
                    (string.IsNullOrEmpty(Path) ||
                        string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(Path, AssetPathToGUIDOptions.OnlyExistingAssets)));
                if (IsFolder)
                {
                    Type = "文件夹";
                }
                else if (IsMissingAsset)
                {
                    Path = null;
                    Type = "资产丢失";
                }
                else
                {
                    Type = type?.Name ?? "未知";
                }
#if !YL_ADDRESSABLES_5
                IsCollection = ResourceEntryCollection.IsCollection(Path);
#else
                IsCollection = false;
#endif
                Labels = entry.labels.OrderBy(label => label, StringComparer.Ordinal).ToArray();
                LabelText = string.Join("、", Labels);
                CanEdit = sourceGuid == null && group.CanEdit && !entry.ReadOnly && !entry.IsSubAsset &&
                    !string.IsNullOrEmpty(AssetGuid);
#if YL_ADDRESSABLES_5
                CanEdit &= ResourceAddressablesAuthoring.ReadHomeFolderGuid(entry) == null;
#endif
            }

            internal bool Matches(string query, LabelFilter? label, bool showMissingOnly = false)
            {
                if (showMissingOnly && !IsMissingAsset)
                {
                    return false;
                }

                if (label is LabelFilter filter && (filter.IsUnlabeled
                    ? Labels.Length != 0 : Array.IndexOf(Labels, filter.Label) < 0))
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
        private ResourceAddressablesAuthoring.EntryReader _entryReader;
        private readonly List<Row> _explicit = new();
        private readonly Dictionary<(AddressableAssetGroup Group, string Guid), Row> _explicitByKey = new();
        private readonly Dictionary<string, int> _labelCounts = new(StringComparer.Ordinal);
        private readonly Dictionary<(AddressableAssetGroup Group, string Guid), ExpandedRows> _expanded = new();

        // 列表保留地址排序。恢复多选时按来源和 GUID 查找，避免为每个选中项重扫整个文件夹。
        private sealed class ExpandedRows
        {
            internal readonly Row[] Rows;
            internal readonly Dictionary<string, Row> ByGuid = new(StringComparer.Ordinal);

            internal ExpandedRows(Row[] rows)
            {
                Rows = rows;
                foreach (var row in rows)
                {
                    ByGuid.TryAdd(row.AssetGuid, row);
                }
            }
        }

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
                    _explicitByKey.TryAdd((group.Asset, row.AssetGuid), row);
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

        internal int CountUnlabeledEntries() => _explicit.Count(row => row.Labels.Length == 0);

        internal int CountMissingAssets(AddressableAssetGroup group) =>
            _explicit.Count(row => row.IsMissingAsset && (!group || row.Group.Asset == group));

        /// <summary>搜索时来源行紧邻成员并始终在前，同一来源内仍按当前列排序。</summary>
        internal void Sort(List<Row> rows, string column, bool descending, bool keepSources)
        {
            rows.Sort((left, right) =>
            {
                if (keepSources && (left.IsInherited || right.IsInherited))
                {
                    var leftRoot = left.IsInherited ? ReadSource(left) : left;
                    var rightRoot = right.IsInherited ? ReadSource(right) : right;
                    if (leftRoot != rightRoot)
                    {
                        return Ordered(leftRoot, rightRoot);
                    }
                    if (left.IsInherited != right.IsInherited)
                    {
                        return left.IsInherited ? 1 : -1;
                    }
                }
                return Ordered(left, right);
            });

            int Ordered(Row left, Row right) => descending ? Compare(right, left, column) : Compare(left, right, column);
        }

        private static int Compare(Row left, Row right, string column)
        {
            string Field(Row row) => column switch
            {
                "type" => row.Type,
                "group" => row.Group.Name,
                "labels" => row.LabelText,
                _ => row.Address
            };
            var byColumn = StringComparer.OrdinalIgnoreCase.Compare(Field(left), Field(right));
            return byColumn != 0 ? byColumn : StringComparer.Ordinal.Compare(left.AssetGuid, right.AssetGuid);
        }

        internal List<Row> FindRows(AddressableAssetGroup group, string query, LabelFilter? label,
            IReadOnlyCollection<(AddressableAssetGroup Group, string Guid)> expandedFolders, bool showMissingOnly = false)
        {
            var rows = new List<Row>();
            var exactGuid = showMissingOnly ? null : GetExactAssetGuid(query);
            bool searchMembers = !string.IsNullOrEmpty(query) && string.IsNullOrEmpty(exactGuid);
            foreach (var row in _explicit)
            {
                if (group && row.Group.Asset != group)
                {
                    continue;
                }

                bool included = row.Matches(query, label, showMissingOnly);
                if (included)
                {
                    rows.Add(row);
                }

                // 复用展开缓存，仅在有关键词时读取范围内的折叠文件夹，不改写用户的展开状态。
                bool searchFolder = searchMembers && row.IsFolder;
                if (showMissingOnly || !row.IsContainer ||
                    (!searchFolder && !expandedFolders.Contains((row.Group.Asset, row.AssetGuid))))
                {
                    continue;
                }
                foreach (var child in Expand(row)?.Rows ?? Array.Empty<Row>())
                {
                    if (!child.Matches(query, label))
                    {
                        continue;
                    }
                    if (searchMembers && !included)
                    {
                        rows.Add(row);
                        included = true;
                    }
                    rows.Add(child);
                }
            }

            // 精确 GUID 或路径按官方来源优先级定位，避免集合和文件夹重叠时显示两次。
            if (!string.IsNullOrEmpty(exactGuid))
            {
                rows.RemoveAll(row => row.IsInherited && row.AssetGuid == exactGuid);
                if (!_explicit.Any(row => row.AssetGuid == exactGuid && CanExpand(row.Group.Asset)))
                {
                    var source = FindInheritedSource(null, exactGuid);
                    if (source != null && (!group || source.Group.Asset == group))
                    {
                        var match = FindChild(source, exactGuid);
                        if (match != null && match.Matches(null, label))
                        {
                            int sourceIndex = rows.IndexOf(source);
                            if (sourceIndex < 0)
                            {
                                sourceIndex = rows.Count;
                                rows.Add(source);
                            }
                            rows.Insert(sourceIndex + 1, match);
                        }
                    }
                }
            }

            return rows;
        }

        private static string GetExactAssetGuid(string query)
        {
            if (string.IsNullOrEmpty(query))
            {
                return null;
            }

            if (System.Guid.TryParseExact(query, "N", out var guid))
            {
                return guid.ToString("N");
            }

            if (!query.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) &&
                !query.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            // 子目录没有单独的继承行，完整目录路径仍按路径片段查找其下的文件。
            return AssetDatabase.IsValidFolder(query) ? null :
                AssetDatabase.AssetPathToGUID(query, AssetPathToGUIDOptions.OnlyExistingAssets);
        }

        internal bool ContainsIdentity(AddressableAssetGroup group, string guid, string sourceGuid) =>
            sourceGuid == null ? _explicitByKey.ContainsKey((group, guid)) :
                !string.IsNullOrEmpty(AssetDatabase.GUIDToAssetPath(guid)) &&
                FindInheritedSource(group, guid, sourceGuid) != null;

        internal Row ReadSource(Row child) =>
            _explicitByKey.GetValueOrDefault((child.Group.Asset, child.SourceGuid));

        internal Row FindSourceFolder(AddressableAssetGroup group, string assetGuid) =>
            FindInheritedSource(group, assetGuid);

        internal Row FindInheritedSource(AddressableAssetGroup group, string assetGuid, string sourceGuid = null)
        {
            if (!string.IsNullOrEmpty(sourceGuid))
            {
                var source = _explicitByKey.GetValueOrDefault((group, sourceGuid));
                return source?.IsContainer == true && FindChild(source, assetGuid) != null
                    ? source : null;
            }

            var path = AssetDatabase.GUIDToAssetPath(assetGuid);
            if (string.IsNullOrEmpty(path))
            {
                return null;
            }

            // 1.29 优先从官方集合解析；随后才按路径前缀枚举候选文件夹。
            var collection = _explicit.FirstOrDefault(row => row.IsCollection && (!group || row.Group.Asset == group) &&
                FindChild(row, assetGuid) != null);
            return collection ?? _explicit.Where(row => row.IsFolder && (!group || row.Group.Asset == group) &&
                    path.StartsWith(row.Path + "/", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(row => row.Path.Length)
                .FirstOrDefault(row => FindChild(row, assetGuid) != null);
        }

        private Row FindChild(Row folder, string guid) => Expand(folder)?.ByGuid.GetValueOrDefault(guid);

        private ExpandedRows Expand(Row folder)
        {
            if (!CanExpand(folder.Group.Asset))
            {
                return null;
            }

            var key = (folder.Group.Asset, folder.AssetGuid);
            if (_expanded.TryGetValue(key, out var expanded))
            {
                return expanded;
            }

            var entry = folder.Group.Asset.entries.FirstOrDefault(item => item != null && item.guid == folder.AssetGuid);
            var children = new List<AddressableAssetEntry>();
            _entryReader ??= new ResourceAddressablesAuthoring.EntryReader(_settings);
            _entryReader.Append(entry, children);
            var rows = children.Where(child => !string.IsNullOrEmpty(child.guid))
                .Select(child => new Row(folder.Group, child, folder.AssetGuid))
                .OrderBy(child => child.Address, StringComparer.OrdinalIgnoreCase).ToArray();
            expanded = new ExpandedRows(rows);
            _expanded.Add(key, expanded);
            return expanded;
        }

        // 只有当前 Settings 拥有的分组才提供可定位的继承条目。
        internal bool CanExpand(AddressableAssetGroup group) =>
            _settings && ResourceGroupPolicyEdits.ReadGroupSettings(group) == _settings;
    }
}
