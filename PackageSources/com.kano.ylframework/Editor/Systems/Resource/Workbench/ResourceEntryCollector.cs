using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.U2D;

namespace YLFramework.Editor.Resource
{
    /// <summary>从添加表单的来源中取出可登记的主资产。扫描不写入 Addressables 设置。</summary>
    internal static class ResourceEntryCollector
    {
        internal enum Mode
        {
            KeepFolders,
            DirectFolders,
            DirectAssets,
            RecursiveAssets,
            FoldersAtDepth
        }

        internal enum AddressRule
        {
            FullPath,
            Filename,
            Relative,
            Custom
        }

        internal enum Filter
        {
            All,
            Prefab,
            Texture2D,
            Sprite,
            AudioClip,
            Material,
            AnimationClip,
            ScriptableObject,
            SceneAsset,
            TextAsset,
            SpriteAtlas
        }

        internal sealed class Item
        {
            internal readonly string Guid;
            internal readonly string Path;
            internal readonly string RelativePath;
            internal readonly bool IsFolder;
            internal string ConflictingPath;

            internal Item(string guid, string path, string relativePath, bool isFolder)
            {
                Guid = guid;
                Path = path;
                RelativePath = relativePath;
                IsFolder = isFolder;
            }
        }

        internal sealed class Result
        {
            internal readonly Item[] Items;
            internal readonly int Excluded;
            internal readonly int TypeMismatches;
            internal readonly string[] BuiltInScenes;

            internal Result(Item[] items, int excluded, int typeMismatches, string[] builtInScenes)
            {
                Items = items;
                Excluded = excluded;
                TypeMismatches = typeMismatches;
                BuiltInScenes = builtInScenes;
            }

            internal bool Matches(Result current)
            {
                if (Items.Length != current.Items.Length || Excluded != current.Excluded ||
                    TypeMismatches != current.TypeMismatches ||
                    !BuiltInScenes.SequenceEqual(current.BuiltInScenes, StringComparer.Ordinal))
                {
                    return false;
                }
                for (var i = 0; i < Items.Length; i++)
                {
                    var left = Items[i];
                    var right = current.Items[i];
                    if (left.Guid != right.Guid || left.Path != right.Path || left.RelativePath != right.RelativePath ||
                        left.ConflictingPath != right.ConflictingPath || left.IsFolder != right.IsFolder)
                    {
                        return false;
                    }
                }
                return true;
            }

            internal Dictionary<string, string> NewAddresses(IReadOnlyList<ResourceEntryEdits.EntryState> selection,
                AddressRule rule, bool keepExtension, string prefix)
            {
                prefix = NormalizePrefix(prefix);
                var registered = selection.Where(entry => entry.Group || entry.ImplicitSource != null)
                    .Select(entry => entry.Guid).ToHashSet(StringComparer.Ordinal);
                var addresses = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var item in Items)
                {
                    if (registered.Contains(item.Guid))
                    {
                        continue;
                    }
                    if (rule == AddressRule.Relative && item.ConflictingPath != null)
                    {
                        throw new InvalidOperationException($"“{item.Path}”对应多个相对路径“{item.RelativePath}”和" +
                            $"“{item.ConflictingPath}”。请移除重叠来源或更换地址方式。");
                    }
                    var address = rule switch
                    {
                        AddressRule.FullPath => item.Path,
                        AddressRule.Filename => ResourceEntryEdits.FilenameAddress(item.Path, item.IsFolder, keepExtension),
                        AddressRule.Relative => item.IsFolder || keepExtension
                            ? item.RelativePath : Path.ChangeExtension(item.RelativePath, null),
                        _ => throw new ArgumentOutOfRangeException(nameof(rule))
                    };
                    addresses.Add(item.Guid, prefix + address);
                }
                return addresses;
            }
        }

        internal static string NormalizePrefix(string prefix)
        {
            prefix = (prefix ?? "").Trim().Replace('\\', '/').TrimEnd('/');
            if (prefix.Length == 0)
            {
                return "";
            }
            if (prefix.Split('/').Any(part => string.IsNullOrWhiteSpace(part) || part == "." || part == ".."))
            {
                throw new InvalidOperationException("地址前缀不能包含空段、当前目录或上级目录。");
            }
            return prefix + "/";
        }

        /// <summary>仅展开批量来源。保留文件夹时返回 null，由原添加流程按选区顺序登记。</summary>
        internal static Result Collect(IEnumerable<string> guids, Mode mode, Filter filter, int folderDepth = 1)
        {
            if (mode == Mode.KeepFolders)
            {
                return null;
            }

            bool foldersOnly = mode is Mode.DirectFolders or Mode.FoldersAtDepth;
            int depth = mode == Mode.FoldersAtDepth ? Math.Max(1, folderDepth) : 1;
            var items = new Dictionary<string, Item>(StringComparer.Ordinal);
            var excluded = new HashSet<string>(StringComparer.Ordinal);
            int typeMismatches = 0;
            var settingsFolder = ResourceEntryEdits.ReadDefaultSettingsFolder();
            var enabledScenes = ResourceEntryEdits.EnabledScenePaths();
            var builtInScenes = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var guid in guids)
            {
                var source = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(source))
                {
                    excluded.Add(guid);
                    continue;
                }

                bool isFolder = AssetDatabase.IsValidFolder(source);
                if (!isFolder && foldersOnly)
                {
                    excluded.Add(guid);
                    continue;
                }
                if (!isFolder)
                {
                    Add(guid, source, Path.GetFileName(source), isFolder: false);
                    continue;
                }

                if (foldersOnly)
                {
                    var level = AssetDatabase.GetSubFolders(source);
                    for (int i = 1; i < depth && level.Length != 0; i++)
                    {
                        level = level.SelectMany(AssetDatabase.GetSubFolders).ToArray();
                    }
                    foreach (var folder in level)
                    {
                        Add(AssetDatabase.AssetPathToGUID(folder), folder, folder.Substring(source.Length + 1), isFolder: true);
                    }
                    continue;
                }

                foreach (var assetGuid in AssetDatabase.FindAssets("", new[] { source }))
                {
                    var path = AssetDatabase.GUIDToAssetPath(assetGuid);
                    if (!path.StartsWith(source + "/", StringComparison.Ordinal) || AssetDatabase.IsValidFolder(path))
                    {
                        continue;
                    }
                    var relative = path.Substring(source.Length + 1);
                    if (mode == Mode.DirectAssets && relative.Contains('/'))
                    {
                        continue;
                    }
                    Add(assetGuid, path, relative, isFolder: false);
                }
            }

            return new Result(items.Values.OrderBy(item => item.Path, StringComparer.Ordinal).ToArray(),
                excluded.Count, typeMismatches, builtInScenes.ToArray());

            void Add(string guid, string path, string relative, bool isFolder)
            {
                if (items.TryGetValue(guid, out var found))
                {
                    // 同一 GUID 只登记一次。相对地址的歧义留给使用该地址模式的调用方报告。
                    if (found.RelativePath != relative)
                    {
                        found.ConflictingPath = relative;
                    }
                    return;
                }

                var type = isFolder ? null : AssetDatabase.GetMainAssetTypeAtPath(path);
                if (string.IsNullOrEmpty(guid) || !ResourceEntryEdits.CanRegister(path, type, settingsFolder))
                {
                    excluded.Add(guid);
                    return;
                }
                if (!isFolder && !Matches(filter, type, path))
                {
                    if (excluded.Add(guid))
                    {
                        typeMismatches++;
                    }
                    return;
                }
                // 两版官方 SDK 都要求场景只在启用的构建列表或 Addressables 中登记一处。
                if (type == typeof(SceneAsset) && enabledScenes.Contains(path))
                {
                    builtInScenes.Add(path);
                    return;
                }
                items.Add(guid, new Item(guid, path, relative, isFolder));
            }
        }

        private static bool Matches(Filter filter, Type type, string path) => filter switch
        {
            Filter.All => true,
            Filter.Prefab => type == typeof(GameObject) && path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase),
            Filter.Texture2D => type == typeof(Texture2D),
            Filter.Sprite => type == typeof(Texture2D) && AssetImporter.GetAtPath(path) is TextureImporter importer &&
                importer.textureType == TextureImporterType.Sprite,
            Filter.AudioClip => type == typeof(AudioClip),
            Filter.Material => type == typeof(Material),
            Filter.AnimationClip => type == typeof(AnimationClip),
            Filter.ScriptableObject => typeof(ScriptableObject).IsAssignableFrom(type),
            Filter.SceneAsset => type == typeof(SceneAsset),
            Filter.TextAsset => typeof(TextAsset).IsAssignableFrom(type),
            Filter.SpriteAtlas => type == typeof(SpriteAtlas),
            _ => throw new ArgumentOutOfRangeException(nameof(filter))
        };
    }
}
