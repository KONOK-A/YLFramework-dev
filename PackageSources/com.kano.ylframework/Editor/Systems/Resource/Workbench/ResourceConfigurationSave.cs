using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YLFramework.Editor.Resource
{
    internal static class ResourceConfigurationSave
    {
        internal enum Scope
        {
            Settings,
            GroupsAndSchemas
        }

        internal sealed class Result
        {
            private readonly List<PendingFile> _files = new();
            private readonly List<string> _pending = new();
            private readonly List<string> _saved = new();
            private readonly List<string> _blocked = new();

            internal Result(AddressableAssetSettings settings)
            {
                Settings = settings;
            }

            internal AddressableAssetSettings Settings
            {
                get;
            }
            internal IReadOnlyList<PendingFile> Files => _files;
            internal IReadOnlyList<string> Pending => _pending;
            internal IReadOnlyList<string> Saved => _saved;
            internal IReadOnlyList<string> Blocked => _blocked;

            internal void AddPending(PendingFile file)
            {
                _files.Add(file);
                _pending.Add(file.Path);
            }

            internal void AddSaved(string path) => _saved.Add(path);
            internal void AddBlocked(string path, string reason) => _blocked.Add(path + " · " + reason);
        }

        internal sealed class PendingFile
        {
            internal readonly string Path;
            internal readonly GUID Guid;
            internal readonly IReadOnlyList<PendingAsset> Assets;

            internal PendingFile(string path, GUID guid, IReadOnlyList<PendingAsset> assets)
            {
                Path = path;
                Guid = guid;
                Assets = assets;
            }
        }

        internal readonly struct PendingAsset
        {
            internal readonly Object Asset;
            internal readonly long LocalId;
            internal readonly AddressableAssetGroup Owner;

            internal PendingAsset(Object asset, long localId)
            {
                Asset = asset;
                LocalId = localId;
                Owner = asset is AddressableAssetGroupSchema schema ? schema.Group : null;
            }

            internal bool Matches(PendingAsset current) =>
                Asset == current.Asset && LocalId == current.LocalId && Owner == current.Owner;
        }

        internal static Result Inspect(AddressableAssetSettings settings, Scope scope) =>
            InspectAssets(settings, SelectAssets(settings, scope));

        internal static Result InspectPolicy(AddressableAssetSettings settings, BundledAssetGroupSchema schema)
        {
#if YL_ADDRESSABLES_5
            // 分组保留构建开关，保存时以所列资产文件为单位。
            return InspectAssets(settings, new Object[] { schema, schema ? schema.Group : null });
#else
            return InspectAssets(settings, new Object[] { schema });
#endif
        }

        // 预览限定允许写入的文件和对象，不冻结字段值。按文件独立复核和保存，某项失败不会回滚已写入的文件。
        internal static Result Save(Result preview)
        {
            if (preview == null)
            {
                throw new ArgumentNullException(nameof(preview));
            }

            var settings = preview.Settings;
            var result = new Result(settings);
            foreach (var file in preview.Files)
            {
                try
                {
                    EnsureSameFile(settings, file);
                    var dirty = ReadDirty(AssetDatabase.LoadAllAssetsAtPath(file.Path));
                    foreach (var asset in dirty)
                    {
                        if (!file.Assets.Any(pending => pending.Asset == asset))
                        {
                            throw new InvalidOperationException("同一文件有预览后新变更的对象，请重新检查。");
                        }

                        var current = ReadPendingAsset(settings, file.Guid, asset);
                        if (!file.Assets.Any(pending => pending.Matches(current)))
                        {
                            throw new InvalidOperationException("待保存对象的身份或归属已变化，请重新检查。");
                        }
                    }

                    if (dirty.Length == 0)
                    {
                        continue;
                    }

                    EnsureWritable(file.Path, save: true);
                    // Unity 按 GUID 保存整个物理文件，写入前再次核对磁盘标识和同文件脏对象。
                    EnsureSameFile(settings, file);
                    if (!new HashSet<Object>(dirty).SetEquals(ReadDirty(AssetDatabase.LoadAllAssetsAtPath(file.Path))))
                    {
                        throw new InvalidOperationException("文件的待保存对象已变化，请重新检查。");
                    }

                    AssetDatabase.SaveAssetIfDirty(file.Guid);
                    if (ValidateFile(settings, file.Path) != file.Guid ||
                        ReadDirty(AssetDatabase.LoadAllAssetsAtPath(file.Path)).Length != 0 ||
                        dirty.Any(asset => !asset || EditorUtility.IsDirty(asset) || !IsOwned(settings, asset)))
                    {
                        throw new IOException("无法确认此文件的改动已写入磁盘。");
                    }

                    result.AddSaved(file.Path);
                }
                catch (Exception error)
                {
                    result.AddBlocked(file.Path, error.Message);
                }
            }

            return result;
        }

        private static IEnumerable<Object> SelectAssets(AddressableAssetSettings settings, Scope scope)
        {
            if (!settings)
            {
                yield break;
            }

            if (scope == Scope.Settings)
            {
                yield return settings;
                yield break;
            }

            if (scope != Scope.GroupsAndSchemas)
            {
                throw new ArgumentOutOfRangeException(nameof(scope), scope, null);
            }

            foreach (var group in settings.groups)
            {
                if (!group)
                {
                    continue;
                }

                yield return group;
                if (group.Schemas != null)
                {
                    foreach (var schema in group.Schemas)
                    {
                        yield return schema;
                    }
                }
            }
        }

        private static Result InspectAssets(AddressableAssetSettings settings, IEnumerable<Object> assets)
        {
            var result = new Result(settings);
            var files = assets.Where(asset => asset).Distinct()
                .GroupBy(AssetDatabase.GetAssetPath, StringComparer.OrdinalIgnoreCase)
                .OrderBy(file => file.Key, StringComparer.OrdinalIgnoreCase);
            var processed = new HashSet<GUID>();
            foreach (var file in files)
            {
                var path = file.Key;
                try
                {
                    if (string.IsNullOrEmpty(path))
                    {
                        foreach (var target in file.Where(EditorUtility.IsDirty))
                        {
                            result.AddBlocked(target.name, "此对象缺少已持久化的资产文件。");
                        }

                        continue;
                    }

                    var contents = AssetDatabase.LoadAllAssetsAtPath(path);
                    var dirty = ReadDirty(contents.Concat(file));
                    if (dirty.Length == 0)
                    {
                        continue;
                    }

                    var guid = ValidateFile(settings, path);
                    EnsureWritable(path, save: false);
                    if (dirty.Any(asset => !file.Contains(asset)))
                    {
                        throw new InvalidOperationException("同一文件还有超出本次范围的待保存子资产。");
                    }

                    var pending = new List<PendingAsset>();
                    foreach (var asset in dirty)
                    {
                        if (!contents.Contains(asset))
                        {
                            throw new InvalidOperationException("无法确认待保存对象所在的文件。");
                        }

                        pending.Add(ReadPendingAsset(settings, guid, asset));
                    }

                    if (processed.Add(guid))
                    {
                        result.AddPending(new PendingFile(path, guid, pending));
                    }
                }
                catch (Exception error)
                {
                    result.AddBlocked(path, error.Message);
                }
            }

            return result;
        }

        private static Object[] ReadDirty(IEnumerable<Object> assets) =>
            assets.Where(asset => asset && EditorUtility.IsDirty(asset)).Distinct().ToArray();

        private static PendingAsset ReadPendingAsset(AddressableAssetSettings settings, GUID guid, Object asset)
        {
            if (!EditorUtility.IsPersistent(asset) || (asset.hideFlags & HideFlags.NotEditable) != 0 ||
                !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string assetGuid, out long localId) ||
                !string.Equals(assetGuid, guid.ToString(), StringComparison.OrdinalIgnoreCase) || !IsOwned(settings, asset))
            {
                throw new InvalidOperationException("无法确认文件中所有待保存对象都可写且归属明确。");
            }

            return new PendingAsset(asset, localId);
        }

        private static void EnsureSameFile(AddressableAssetSettings settings, PendingFile file)
        {
            if (ValidateFile(settings, file.Path) != file.Guid)
            {
                throw new InvalidOperationException("待保存文件的身份已变化，请重新检查。");
            }
        }

        internal static GUID ValidateFile(AddressableAssetSettings settings, string path)
        {
            if (!settings || !EditorUtility.IsPersistent(settings) ||
                !path.StartsWith("Assets/", StringComparison.Ordinal) ||
                !path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("只能保存所选 Settings 的项目资产文件。");
            }

            var guid = AssetDatabase.GUIDFromAssetPath(path);
            var fullPath = PhysicalPath(path);
            ResourcePathValidation.ValidateAssetPath(fullPath);
            ResourcePathValidation.RejectLinks(fullPath + ".meta");
            if (guid == default || !string.Equals(AssetDatabase.GUIDToAssetPath(guid), path, StringComparison.Ordinal) ||
                !File.Exists(fullPath) || !File.Exists(fullPath + ".meta"))
            {
                throw new InvalidOperationException("无法确认此资产的 GUID 与磁盘文件。");
            }

            // 外部替换可能尚未触发 Unity 重新导入，仅查询 AssetDatabase 仍会得到旧 GUID。
            var metaGuids = File.ReadLines(fullPath + ".meta")
                .Where(line => line.StartsWith("guid:", StringComparison.Ordinal)).Take(2).ToArray();
            if (metaGuids.Length != 1 ||
                !string.Equals(metaGuids[0].Substring("guid:".Length).Trim(), guid.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("磁盘 .meta 的 GUID 与 Unity 导入记录不一致，请重新检查。");
            }

            return guid;
        }

        internal static void EnsureWritable(string path, bool save)
        {
            if (save && (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling ||
                EditorApplication.isUpdating || BuildPipeline.isBuildingPlayer))
            {
                throw new InvalidOperationException("请等待编辑器空闲后保存。");
            }

            var options = save ? StatusQueryOptions.ForceUpdate : StatusQueryOptions.UseCachedIfPossible;
            var fullPath = PhysicalPath(path);
            if (new FileInfo(fullPath).IsReadOnly || new FileInfo(fullPath + ".meta").IsReadOnly ||
                !AssetDatabase.IsOpenForEdit(path, options) || !AssetDatabase.IsOpenForEdit(path + ".meta", options))
            {
                throw new InvalidOperationException("文件当前不可写，请检查文件属性或版本控制。");
            }
        }

        private static string PhysicalPath(string path) =>
            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Application.dataPath), path));

        private static bool IsOwned(AddressableAssetSettings settings, Object asset)
        {
            if (asset == settings)
            {
                return true;
            }

            if (asset is AddressableAssetGroup group)
            {
                return IsOwnedGroup(settings, group);
            }

            return asset is AddressableAssetGroupSchema schema &&
                IsOwnedGroup(settings, schema.Group) && HasUniqueSchemaOwner(schema);
        }

        private static bool IsOwnedGroup(AddressableAssetSettings settings, AddressableAssetGroup group) =>
            group && EditorUtility.IsPersistent(group) && !group.ReadOnly && (group.hideFlags & HideFlags.NotEditable) == 0 &&
            settings.groups.Contains(group) && ResourceGroupPolicyEdits.ReadGroupSettings(group) == settings;

        private static bool HasUniqueSchemaOwner(AddressableAssetGroupSchema schema)
        {
            var owner = schema.Group;
            if (owner.Schemas?.Count(candidate => candidate == schema) != 1)
            {
                return false;
            }

            // 先排除内存中未保存的共享引用，再用导入依赖缩小需要加载的项目资产范围。
            var loaded = Resources.FindObjectsOfTypeAll<AddressableAssetGroup>();
            if (loaded.Any(group => HasOtherReference(group, owner, schema)))
            {
                return false;
            }

            var schemaPath = AssetDatabase.GetAssetPath(schema);
            foreach (var guid in AssetDatabase.FindAssets("t:AddressableAssetGroup"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (!string.Equals(path, schemaPath, StringComparison.OrdinalIgnoreCase) &&
                    !AssetDatabase.GetDependencies(path, false).Contains(schemaPath, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (AssetDatabase.LoadAllAssetsAtPath(path).OfType<AddressableAssetGroup>()
                    .Any(group => HasOtherReference(group, owner, schema)))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool HasOtherReference(AddressableAssetGroup group, AddressableAssetGroup owner,
            AddressableAssetGroupSchema schema) => group && group != owner && group.Schemas?.Contains(schema) == true;
    }
}
