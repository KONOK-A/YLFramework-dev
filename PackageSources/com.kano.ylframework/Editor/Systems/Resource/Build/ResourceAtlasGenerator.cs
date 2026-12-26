using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.U2D;
using UnityEngine;
using UnityEngine.U2D;
using Object = UnityEngine.Object;

namespace YLFramework.Editor.Resource
{
    /// <summary>创建 Sprite Atlas V2 资产，将图集按指定地址登记到 Addressables 分组。</summary>
    public static class ResourceAtlasGenerator
    {
        private const string AtlasExtension = ".spriteatlasv2";
        private const string DefaultAtlasName = "NewSpriteAtlas";
        internal const string DefaultFileName = DefaultAtlasName + AtlasExtension;

        /// <summary>在编辑器空闲时创建并导入图集，关闭其 Include in Build 选项，再添加资源条目。</summary>
        /// <param name="assetPath">已有 Assets 目录下未被占用的 .spriteatlasv2 路径，使用正斜杠，不得继承文件夹条目。</param>
        /// <param name="sources">至少一个已保存的 Sprite、Texture2D 或项目文件夹。相同来源去重，不同 Sprite 不可同名。</param>
        /// <param name="group">当前设置中可编辑的目标分组。按地址加载还需该组参与构建并发布地址。</param>
        /// <param name="address">新图集的非空白地址，不能与已有发布键冲突。</param>
        /// <returns>新导入的图集资产。Undo 可撤销条目登记，图集文件及其 GUID 会保留。</returns>
        /// <remarks>需启用 Sprite Atlas V2。登记失败时仅尝试移除能确认仍属于本次操作的图集文件。</remarks>
        /// <exception cref="ArgumentNullException">未提供来源集合。</exception>
        /// <exception cref="ArgumentException">来源为空、包含不可打包的对象或地址格式无效。</exception>
        /// <exception cref="IOException">目录不存在、文件名或扩展名不合要求、路径已被占用，或写入失败。</exception>
        /// <exception cref="InvalidDataException">无法按要求导入 V2 图集。</exception>
        /// <exception cref="InvalidOperationException">路径越出 Assets 或经过链接、编辑器状态或分组不允许创建、资源冲突或失败后无法安全清理。</exception>
        public static SpriteAtlas Create(string assetPath, IEnumerable<Object> sources, AddressableAssetGroup group, string address)
        {
            var packables = ValidateCreate(assetPath, sources, group, address);
            var settings = ResourceGroupPolicyEdits.ReadGroupSettings(group);
            var stagingPath = Path.Combine(Path.GetDirectoryName(assetPath),
                ".yl-atlas-" + Guid.NewGuid().ToString("N") + ".spriteatlasv2");
            string importedGuid = null;
            byte[] atlasBytes = null;
            bool hasPublishedFile = false;

            // 导入资产和登记条目都可能触发官方 Groups 监听，整个过程共用同一个通知保护。
            using var protection = ResourceGroupsWindowRefresh.Protect(settings);
            var authoring = new SpriteAtlasAsset();
            try
            {
                authoring.Add(packables);
                SpriteAtlasAsset.Save(authoring, stagingPath);
                atlasBytes = File.ReadAllBytes(stagingPath);
                RequireNewPath(assetPath);
                // 序列化器会覆盖同名文件。先写入暂存路径，再以拒绝覆盖的方式移动到目标路径。
                File.Move(stagingPath, assetPath);
                hasPublishedFile = true;

                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
                importedGuid = AssetDatabase.AssetPathToGUID(assetPath, AssetPathToGUIDOptions.OnlyExistingAssets);
                if (!(AssetImporter.GetAtPath(assetPath) is SpriteAtlasImporter importer) || string.IsNullOrEmpty(importedGuid))
                {
                    throw new InvalidDataException("Unity 未使用 Sprite Atlas V2 导入新图集：" + assetPath);
                }

                // Sprite Atlas V2 的 Include in Build 选项由导入器持久化。
                if (importer.includeInBuild)
                {
                    importer.includeInBuild = false;
                    importer.SaveAndReimport();
                }
                var atlas = AssetDatabase.LoadAssetAtPath<SpriteAtlas>(assetPath);
                if (!atlas || atlas.IsIncludeInBuild())
                {
                    throw new InvalidDataException("无法导入仅供 Addressables 使用的 SpriteAtlas：" + assetPath);
                }
                if (AssetDatabase.AssetPathToGUID(assetPath, AssetPathToGUIDOptions.OnlyExistingAssets) != importedGuid)
                {
                    throw new InvalidOperationException("图集在导入期间被其他操作替换：" + assetPath);
                }

                ResourceEntryEdits.ValidateNewAtlasEntry(settings, group, assetPath, address, importedGuid);
                var draft = ResourceEntryEdits.Capture(settings, new[] { importedGuid });
                var edit = new ResourceEntryEdits.Edit
                {
                    TargetGroup = group,
                    Addresses = new Dictionary<string, string>(StringComparer.Ordinal) { [importedGuid] = address }
                };
                if (draft.Apply(edit) != 1)
                {
                    throw new InvalidOperationException("未登记新图集条目：" + assetPath);
                }
                return atlas;
            }
            catch (Exception creationError) when (hasPublishedFile)
            {
                try
                {
                    RemoveFailedAtlas(assetPath, atlasBytes, importedGuid, settings);
                }
                catch (Exception cleanupError)
                {
                    throw new InvalidOperationException("图集创建未完成，无法安全清理输出，请核对 " + assetPath +
                        "\n" + creationError.Message + "\n" + cleanupError.Message,
                        new AggregateException(creationError, cleanupError));
                }
                throw;
            }
            finally
            {
                Object.DestroyImmediate(authoring);
                File.Delete(stagingPath);
            }
        }

        internal static Object[] ValidateCreate(string assetPath, IEnumerable<Object> sources,
            AddressableAssetGroup group, string address)
        {
            var settings = ResourceGroupPolicyEdits.ReadGroupSettings(group);
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating ||
                BuildPipeline.isBuildingPlayer || !ResourceEntryEdits.IsAtlasTarget(settings, group))
            {
                throw new InvalidOperationException("请在编辑器空闲时选择可写的官方分组。");
            }
            ResourcePathValidation.ValidateAssetPath(assetPath);
            RequireNewPath(assetPath);
            ResourceEntryEdits.ValidateNewAtlasEntry(settings, group, assetPath, address);

            var packables = sources?.Distinct().ToArray() ?? throw new ArgumentNullException(nameof(sources));
            if (packables.Length == 0 || packables.Any(value => !IsPackable(value)))
            {
                throw new ArgumentException("请选择已保存的 Sprite、Texture2D 或 Project 文件夹。", nameof(sources));
            }
            if (!IsSpriteAtlasV2Enabled)
            {
                throw new InvalidOperationException("请在 Project Settings 中显式启用 Sprite Atlas V2。");
            }
            ValidateSpriteNames(packables);
            return packables;
        }

        internal static bool IsSpriteAtlasV2Enabled =>
            EditorSettings.spritePackerMode is SpritePackerMode.SpriteAtlasV2 or SpritePackerMode.SpriteAtlasV2Build;

        internal static bool IsPackable(Object value) =>
            value && EditorUtility.IsPersistent(value) &&
            (value is Sprite || value is Texture2D || AssetDatabase.IsValidFolder(AssetDatabase.GetAssetPath(value)));

        internal static string SuggestNewPath(IEnumerable<Object> sources)
        {
            var folders = sources.Where(source => source).Select(AssetDatabase.GetAssetPath)
                .Select(path => AssetDatabase.IsValidFolder(path) ? path : Path.GetDirectoryName(path)?.Replace('\\', '/'))
                .Where(path => path == "Assets" || path?.StartsWith("Assets/", StringComparison.Ordinal) == true)
                .Distinct(StringComparer.Ordinal).ToArray();
            var folder = folders.FirstOrDefault() ?? "Assets";
            while (folders.Any(path => path != folder && !path.StartsWith(folder + "/", StringComparison.Ordinal)))
            {
                folder = Path.GetDirectoryName(folder).Replace('\\', '/');
            }

            var assetPath = folder + "/" + DefaultFileName;
            for (int index = 1; IsPathOccupied(assetPath); index++)
            {
                assetPath = folder + "/" + DefaultAtlasName + " " + index + AtlasExtension;
            }

            return assetPath;
        }

        private static void RequireNewPath(string assetPath)
        {
            var name = Path.GetFileNameWithoutExtension(assetPath);
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith(".", StringComparison.Ordinal) ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !assetPath.StartsWith("Assets/", StringComparison.Ordinal) ||
                !assetPath.EndsWith(AtlasExtension, StringComparison.Ordinal) || assetPath.Contains('\\') ||
                assetPath.Split('/').Any(segment => segment == "." || segment == ".." || segment.Length == 0) ||
                !AssetDatabase.IsValidFolder(Path.GetDirectoryName(assetPath)?.Replace('\\', '/')) ||
                IsPathOccupied(assetPath))
            {
                throw new IOException("请在已有 Assets 目录下选择新的 .spriteatlasv2 路径：" + assetPath);
            }
        }

        private static bool IsPathOccupied(string assetPath) =>
            File.Exists(assetPath) || File.Exists(assetPath + ".meta") ||
            Directory.Exists(assetPath) || Directory.Exists(assetPath + ".meta") ||
            !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(assetPath, AssetPathToGUIDOptions.OnlyExistingAssets));

        private static void RemoveFailedAtlas(string path, byte[] expectedBytes, string importedGuid, AddressableAssetSettings settings)
        {
            ResourcePathValidation.RejectLinks(path);
            ResourcePathValidation.RejectLinks(path + ".meta");
            if (!File.Exists(path) && !File.Exists(path + ".meta"))
            {
                return;
            }
            // 导入回调也能写这个路径。先检查原始字节，再检查已导入资产的 GUID 和登记，不能只凭同名就删。
            if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(expectedBytes))
            {
                throw new IOException("图集文件在创建期间发生了变化。");
            }

            var currentGuid = AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);
            if (string.IsNullOrEmpty(currentGuid))
            {
                if (File.Exists(path + ".meta") || !string.IsNullOrEmpty(importedGuid))
                {
                    throw new IOException("无法确认图集的导入身份。");
                }
                File.Delete(path);
                return;
            }
            if ((!string.IsNullOrEmpty(importedGuid) && importedGuid != currentGuid) ||
                !File.Exists(path + ".meta") || !File.ReadLines(path + ".meta").Contains("guid: " + currentGuid) ||
                settings.groups.Any(group => group && group.entries.Any(entry => entry?.guid == currentGuid)))
            {
                throw new IOException("图集的 GUID 或条目归属已变化。");
            }
            if (!AssetDatabase.DeleteAsset(path) || File.Exists(path) || File.Exists(path + ".meta"))
            {
                throw new IOException("无法移除本次创建的文件。");
            }
        }

        private static void ValidateSpriteNames(IEnumerable<Object> packables)
        {
            var names = new Dictionary<string, Sprite>(StringComparer.Ordinal);
            var visitedPaths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var packable in packables)
            {
                var path = AssetDatabase.GetAssetPath(packable);
                if (packable is Sprite sprite)
                {
                    CheckName(sprite);
                }
                else if (AssetDatabase.IsValidFolder(path))
                {
                    foreach (var guid in AssetDatabase.FindAssets("t:Texture2D t:Sprite", new[] { path }))
                    {
                        CheckPath(AssetDatabase.GUIDToAssetPath(guid));
                    }
                }
                else
                {
                    CheckPath(path);
                }
            }

            void CheckPath(string path)
            {
                if (!visitedPaths.Add(path))
                {
                    return;
                }
                foreach (var sprite in AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>())
                {
                    CheckName(sprite);
                }
            }

            void CheckName(Sprite sprite)
            {
                if (names.TryGetValue(sprite.name, out var existing) && existing != sprite)
                {
                    throw new InvalidOperationException($"图集中存在同名 Sprite「{sprite.name}」" +
                        $"({AssetDatabase.GetAssetPath(existing)} / {AssetDatabase.GetAssetPath(sprite)}).");
                }
                names[sprite.name] = sprite;
            }
        }
    }
}
