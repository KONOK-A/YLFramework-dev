using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.AddressableAssets.Build.Layout;
using LayoutFile = UnityEditor.AddressableAssets.Build.Layout.BuildLayout.File;
using ImplicitAsset = UnityEditor.AddressableAssets.Build.Layout.BuildLayout.DataFromOtherAsset;
using Source = UnityEditor.AddressableAssets.Build.Layout.BuildLayout.ExplicitAsset;

namespace YLFramework.Editor.Resource
{
    internal sealed partial class ResourceBuildAnalysis
    {
        private IReadOnlyList<Duplicate> _duplicates;

        internal IReadOnlyList<Duplicate> Duplicates => _duplicates ??= BuildDuplicates();

        internal bool HasUnresolvedCopies
        {
            get; private set;
        }

        internal sealed class DuplicateObject
        {
            internal readonly long LocalId;
            internal readonly IReadOnlyList<Bundle> Bundles;
            internal readonly ulong? SerializedSize;
            internal readonly ulong? StreamedSize;
            internal readonly ulong? ExtraBytes;

            internal DuplicateObject(long id, Bundle[] bundles, (ulong Serialized, ulong Streamed)? size)
            {
                LocalId = id;
                Bundles = bundles;
                if (size.HasValue)
                {
                    var (serialized, streamed) = size.Value;
                    var copies = (ulong)(bundles.Length - 1);
                    if (serialized <= ulong.MaxValue - streamed && serialized + streamed <= ulong.MaxValue / copies)
                    {
                        SerializedSize = serialized;
                        StreamedSize = streamed;
                        ExtraBytes = (serialized + streamed) * copies;
                    }
                }
            }
        }

        internal sealed class Duplicate
        {
            private readonly Dictionary<Bundle, List<Source>> _sources = new();
            internal readonly string Guid;
            internal readonly string Path;
            internal readonly string TypeName;
            internal readonly string SourceIssue;
            internal readonly IReadOnlyList<Bundle> Bundles;
            internal readonly IReadOnlyList<DuplicateObject> Objects;
            internal readonly ulong KnownBytes;
            internal readonly int UnknownObjects;
            internal ulong? ExtraBytes => UnknownObjects == 0 ? KnownBytes : null;
            internal bool HasReliableSource => string.IsNullOrEmpty(SourceIssue);

            // ReferencingAssets 表明谁引用了该资产，并不能确定引用到了哪个子对象。
            internal IReadOnlyList<Source> Sources(Bundle bundle) =>
                _sources.TryGetValue(bundle, out var sources) ? sources : Array.Empty<Source>();

            internal Duplicate(string guid, List<DuplicateObject> objects,
                IEnumerable<(Bundle Bundle, ImplicitAsset Asset)> copies, bool hasIncompleteData)
            {
                Guid = guid;
                Objects = objects;
                Bundles = objects.SelectMany(part => part.Bundles).Distinct().ToArray();
                foreach (var part in objects)
                {
                    if (part.ExtraBytes is ulong bytes && bytes <= ulong.MaxValue - KnownBytes)
                    {
                        KnownBytes += bytes;
                    }
                    else
                    {
                        UnknownObjects++;
                    }
                }

                var seenSources = new HashSet<(Bundle Bundle, string Guid, string Path)>();
                foreach (var (bundle, asset) in copies)
                {
                    if (asset == null)
                    {
                        hasIncompleteData = true;
                        continue;
                    }
                    Path ??= asset.AssetPath;
                    TypeName ??= asset.MainAssetType.ToString();
                    if (Path != asset.AssetPath || TypeName != asset.MainAssetType.ToString())
                    {
                        Path = "";
                        TypeName = "未知";
                        SourceIssue = "报告中的源路径或资产类型不一致，请重新构建。";
                    }
                    if (!_sources.TryGetValue(bundle, out var sources))
                    {
                        sources = new List<Source>();
                        _sources.Add(bundle, sources);
                    }
                    if (asset.ReferencingAssets.Count == 0)
                    {
                        hasIncompleteData = true;
                    }
                    foreach (var source in asset.ReferencingAssets)
                    {
                        if (source == null || source.Bundle != bundle.Data || !IsSource(source.Guid, source.AssetPath))
                        {
                            hasIncompleteData = true;
                        }
                        else if (seenSources.Add((bundle, source.Guid, source.AssetPath)))
                        {
                            // 包内资产也可能是官方布局列出的显式引用方，保留定位，但不替它决定交付归属。
                            if (source.AssetPath.StartsWith("Packages/", StringComparison.Ordinal))
                            {
                                SourceIssue ??= "引用方来自 Packages，请在原资源包中核对交付方式，仅可分析。";
                            }
                            sources.Add(source);
                        }
                    }
                }

                TypeName ??= "未知";
                Path ??= "";
                if (!IsSource(Guid, Path) || !Path.StartsWith("Assets/", StringComparison.Ordinal))
                {
                    SourceIssue ??= "内建、生成或无法确认来源的资产，仅可分析。";
                }
                else if (hasIncompleteData)
                {
                    SourceIssue ??= "报告缺少完整的对象或引用来源，暂时无法提取。";
                }
            }

            private static bool IsSource(string guid, string path) =>
                System.Guid.TryParseExact(guid, "N", out var id) && id != System.Guid.Empty &&
                path != null && (path.StartsWith("Assets/", StringComparison.Ordinal) ||
                    path.StartsWith("Packages/", StringComparison.Ordinal));
        }

        private IReadOnlyList<Duplicate> BuildDuplicates()
        {
            if (Layout.DuplicatedAssets.Count == 0)
            {
                return Array.Empty<Duplicate>();
            }

            // 仅为报告明确列出的重复源临时索引隐式记录。包名、文件名、路径都不能代替物理身份。
            var groups = Layout.DuplicatedAssets.ToLookup(asset => asset.AssetGuid, StringComparer.Ordinal);
            var assets = new Dictionary<(LayoutFile File, string Guid), ImplicitAsset>();
            foreach (var bundle in Bundles)
            {
                foreach (var file in bundle.Data.Files)
                {
                    foreach (var asset in file.OtherAssets)
                    {
                        if (groups.Contains(asset.AssetGuid) && !assets.TryAdd((file, asset.AssetGuid), asset))
                        {
                            assets[(file, asset.AssetGuid)] = null;
                        }
                    }
                }
            }

            var result = new List<Duplicate>();
            foreach (var group in groups)
            {
                var claims = group.SelectMany(row => row.DuplicatedObjects)
                    .SelectMany(obj => obj.IncludedInBundleFiles.Select(file =>
                        (File: file, Id: obj.LocalIdentifierInFile)))
                    .Distinct().ToArray();
                var resolved = claims.Where(pair => IsKnown(pair.File)).ToArray();
                var missing = claims.Where(pair => !IsKnown(pair.File)).Select(pair => pair.Id).ToHashSet();
                var sizes = new Dictionary<(LayoutFile File, long Id), (ulong Serialized, ulong Streamed)?>();
                // 文件引用断开时，剩余记录可能不足两个包，仍须区分“无法判断”和“确认没有重复”。
                bool incomplete = missing.Count != 0 || group.Any(row => row.DuplicatedObjects.Count == 0 ||
                    row.DuplicatedObjects.Any(part => part.IncludedInBundleFiles.Count < 2));
                HasUnresolvedCopies |= incomplete;
                foreach (var file in resolved.GroupBy(pair => pair.File))
                {
                    if (!assets.TryGetValue((file.Key, group.Key), out var asset) || asset == null)
                    {
                        incomplete = true;
                        continue;
                    }

                    // AA 5.0 的 JSON 可能不含对象明细。仅当文件中的唯一对象能唯一对应时才沿用合计。
                    if (asset.Objects.Count == 0 && asset.ObjectCount == 1 && file.Count() == 1)
                    {
                        sizes[file.Single()] = (asset.SerializedSize, asset.StreamedSize);
                        continue;
                    }
                    foreach (var obj in asset.Objects)
                    {
                        var key = (file.Key, obj.LocalIdentifierInFile);
                        if (!sizes.TryAdd(key, (obj.SerializedSize, obj.StreamedSize)))
                        {
                            sizes[key] = null;
                        }
                    }
                }

                var parts = new List<DuplicateObject>();
                var locations = new HashSet<LayoutFile>();
                foreach (var part in resolved.GroupBy(pair => pair.Id))
                {
                    var bundles = part.Select(pair => _byBundle[pair.File.Bundle]).Distinct().ToArray();
                    if (bundles.Length < 2)
                    {
                        continue;
                    }

                    var values = part.Select(pair => sizes.GetValueOrDefault(pair)).Distinct().ToArray();
                    incomplete |= values.Contains(null);
                    var size = values.Length == 1 && !missing.Contains(part.Key) ? values[0] : null;
                    parts.Add(new DuplicateObject(part.Key, bundles, size));
                    locations.UnionWith(part.Select(pair => pair.File));
                }
                if (parts.Count > 0)
                {
                    var copies = locations.Select(file =>
                        (_byBundle[file.Bundle], assets.GetValueOrDefault((file, group.Key))));
                    result.Add(new Duplicate(group.Key, parts, copies, incomplete));
                }
            }
            return result;

            bool IsKnown(LayoutFile file) => file?.Bundle != null && _byBundle.ContainsKey(file.Bundle);
        }
    }
}
