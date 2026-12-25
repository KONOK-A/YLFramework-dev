using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor.AddressableAssets.Build.Layout;
using UnityEditor.AddressableAssets.Settings;

namespace YLFramework.Editor.Resource
{
    /// <summary>一次官方布局的查询索引。报告中的引用关系以实际包为准，简称仅用于显示。</summary>
    internal sealed partial class ResourceBuildAnalysis
    {
        internal sealed class Bundle
        {
            internal readonly BuildLayout.Bundle Data;
            internal readonly string GroupName;
            internal string Caption;
            internal readonly string SingleAssetPath;
            internal readonly ulong? Size;
            internal readonly string Location;
            internal readonly string LoadPath;
            internal readonly (string Guid, string Path, bool Implicit)[] Assets;
            internal readonly List<Bundle> Dependencies = new();
            internal readonly List<Bundle> Dependents = new();

            internal Bundle(BuildLayout.Bundle data, string verifiedFile)
            {
                Data = data;
                GroupName = data.Group?.Name ?? "内建";
                Size = data.FileSize != 0 ? data.FileSize : VerifyZero(verifiedFile);
                (Location, LoadPath) = DescribePath(data.LoadPath);
                Assets = data.Files.SelectMany(file => file.Assets.Select(asset =>
                        (asset.Guid, asset.AssetPath, false))
                    .Concat(file.OtherAssets.Select(asset => (asset.AssetGuid, asset.AssetPath, true))))
                    .Distinct().ToArray();
                var name = Path.GetFileNameWithoutExtension(data.Name ?? "") ?? "";
                var hash = data.Hash.ToString();
                if (name.EndsWith("_" + hash, StringComparison.OrdinalIgnoreCase))
                {
                    name = name.Substring(0, name.Length - hash.Length - 1);
                }
                var first = Assets.FirstOrDefault(asset => !asset.Implicit);
                if (!string.IsNullOrEmpty(first.Path) && Assets.Count(asset => !asset.Implicit) == 1)
                {
                    SingleAssetPath = first.Path;
                    name = Path.GetFileName(first.Path);
                }
                else if (name.EndsWith("_monoscripts", StringComparison.OrdinalIgnoreCase))
                {
                    name = "脚本引用";
                }
                else if (name.EndsWith("_unitybuiltinassets", StringComparison.OrdinalIgnoreCase))
                {
                    name = "Unity 内建资源";
                }
                Caption = name;
            }

            private static ulong? VerifyZero(string verifiedFile)
            {
                if (string.IsNullOrEmpty(verifiedFile))
                {
                    return null;
                }
                try
                {
                    return new FileInfo(verifiedFile).Length == 0 ? 0UL : null;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    return null;
                }
            }

            private static (string Location, string Display) DescribePath(string path)
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    return ("未知", "未记录");
                }
                var value = path.Replace('\\', '/').Split('?', '#')[0];
                if (value.StartsWith("{UnityEngine.AddressableAssets.Addressables.RuntimePath}/", StringComparison.Ordinal) ||
                    value.StartsWith("{UnityEngine.Application.streamingAssetsPath}/", StringComparison.Ordinal))
                {
                    return ("本地", value);
                }
                if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
                {
                    if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                    {
                        return ("远端", uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path,
                            UriFormat.UriEscaped));
                    }
                    if (uri.IsFile && !uri.IsUnc)
                    {
                        return ("本地", value);
                    }
                }
                return ("未知", "自定义或无法识别的加载路径");
            }
        }

        internal readonly BuildLayout Layout;
        internal readonly string ReportPath;
        internal readonly string Digest;
        internal readonly bool IsLinked;
        internal readonly bool IsContentUpdate;
        internal readonly IReadOnlyList<Bundle> Bundles;
        private readonly Dictionary<BuildLayout.Bundle, Bundle> _byBundle = new();
        private readonly Dictionary<string, string> _qualifiedNames = new(StringComparer.Ordinal);

        internal ResourceBuildAnalysis(BuildLayout layout, string reportPath, string digest,
            AddressableAssetSettings settings = null, IReadOnlyDictionary<BuildLayout.Bundle, string> files = null,
            bool isContentUpdate = false)
        {
            Layout = layout;
            ReportPath = reportPath;
            Digest = digest;
            IsLinked = settings && files != null;
            IsContentUpdate = IsLinked ? isContentUpdate : layout.BuildType == BuildType.UpdateBuild;
            foreach (var data in EnumerateBundles(layout))
            {
                string file = null;
                if (IsLinked)
                {
                    files.TryGetValue(data, out file);
                }
                _byBundle.Add(data, new Bundle(data, file));
            }
            Bundles = _byBundle.Values.ToArray();
            QualifyNames();
            foreach (var bundle in Bundles)
            {
                // Addressables 1.29 的无依赖包可能没有初始化该集合。
                if (bundle.Data.Dependencies == null)
                {
                    continue;
                }
                foreach (var reference in bundle.Data.Dependencies.Distinct())
                {
                    if (reference != null && _byBundle.TryGetValue(reference, out var dependency) && dependency != bundle)
                    {
                        bundle.Dependencies.Add(dependency);
                        dependency.Dependents.Add(bundle);
                    }
                }
            }
            if (IsLinked && layout.DuplicatedAssets.Count > 0)
            {
                RememberSources(settings);
            }
        }

        internal string AssetName(string path) =>
            _qualifiedNames.TryGetValue(path, out var name) ? name : Path.GetFileName(path);

        private void QualifyNames()
        {
            // 以整份报告为准，筛选和跳转时同一行的简称不变。只为重名项保留可区分的路径后缀。
            var paths = Bundles.SelectMany(bundle => bundle.Assets).Select(asset => asset.Path)
                .Where(path => !string.IsNullOrEmpty(path)).Distinct(StringComparer.Ordinal);
            var conflicts = paths.GroupBy(Path.GetFileName, StringComparer.Ordinal);
            while (true)
            {
                var matches = conflicts.Where(group => group.Count() > 1).SelectMany(group => group).ToArray();
                if (matches.Length == 0)
                {
                    break;
                }
                foreach (var path in matches)
                {
                    var end = path.Length - AssetName(path).Length - 1;
                    int start = end <= 0 ? 0 : path.LastIndexOf('/', end - 1) + 1;
                    _qualifiedNames[path] = path.Substring(start);
                }
                conflicts = matches.GroupBy(AssetName, StringComparer.Ordinal);
            }

            foreach (var bundle in Bundles)
            {
                if (bundle.SingleAssetPath != null)
                {
                    bundle.Caption = AssetName(bundle.SingleAssetPath);
                }
            }
            foreach (var group in Bundles.GroupBy(bundle => bundle.Caption, StringComparer.Ordinal))
            {
                if (group.Count() > 1)
                {
                    foreach (var bundle in group)
                    {
                        bundle.Caption = bundle.GroupName + " · " + group.Key;
                    }
                }
            }
        }

        internal static IEnumerable<BuildLayout.Bundle> EnumerateBundles(BuildLayout layout) =>
            layout.Groups.SelectMany(group => group.Bundles).Concat(layout.BuiltInBundles).Distinct();

        private static readonly string[] _sizeUnits = { "KiB", "MiB", "GiB", "TiB" };

        internal static string SizeText(ulong? size) => size.HasValue ? SizeText((decimal)size.Value) : "未知";

        private static string SizeText(decimal bytes)
        {
            string unit = "B";
            foreach (var next in _sizeUnits)
            {
                if (bytes < 1024)
                {
                    break;
                }
                bytes /= 1024;
                unit = next;
            }
            return bytes.ToString("0.##", CultureInfo.InvariantCulture) + " " + unit;
        }

        internal static string Total(IEnumerable<ulong?> sizes, string item = "个包大小")
        {
            decimal known = 0;
            int count = 0;
            int unknown = 0;
            foreach (var size in sizes)
            {
                if (size.HasValue)
                {
                    known += size.Value;
                    count++;
                }
                else
                {
                    unknown++;
                }
            }
            if (unknown == 0)
            {
                return SizeText(known);
            }
            var prefix = count == 0 ? "" : $"已知 {SizeText(known)} · ";
            return $"{prefix}{unknown} {item}未知";
        }
    }
}
