using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YLFramework.Editor.Resource
{
    internal static partial class ResourceGroupLifecycleEdits
    {
        private const string RenamedGroupPathKey = "YLFramework.Resource.GroupRename.Path.";

        internal readonly struct RenameMove
        {
            internal readonly string Source;
            internal readonly string Destination;
            internal readonly string Guid;
            internal readonly long LocalId;

            internal RenameMove(string source, string destination, string guid, long localId)
            {
                Source = source;
                Destination = destination;
                Guid = guid;
                LocalId = localId;
            }

            internal bool Matches(Object asset, string path) => IsMainAssetAt(path, asset) &&
                AssetDatabase.GetAssetPath(asset) == path && AssetDatabase.GUIDToAssetPath(Guid) == path &&
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long localId) &&
                guid == Guid && localId == LocalId;
        }

        internal static bool CanRename(AddressableAssetSettings settings, AddressableAssetGroup group)
        {
            string settingsPath = settings ? AssetDatabase.GetAssetPath(settings) : null;
            if (!IsMainAssetAt(settingsPath, settings))
            {
                return false;
            }

            var result = new Preview(Operation.Rename, settings, group, null);
            result.IncludePath(settingsPath);
            (result.PreviousDefault, result.IsOriginalDefaultFallback) = GetDefault(settings);
            return InspectRenameSources(result, requiresSaved: false) != null && result.CanApply;
        }

        internal static Preview PreviewRename(AddressableAssetSettings settings, AddressableAssetGroup group, string name)
        {
            var result = new Preview(Operation.Rename, settings, group, name);
            if (!InspectSettings(result, requiresSaved: true))
            {
                return result;
            }

            var sources = InspectRenameSources(result, requiresSaved: true);
            if (sources == null)
            {
                return result;
            }

            InspectRenameFile(result, settings, result.Paths[0]);
            foreach (var source in sources)
            {
                InspectRenameFile(result, source, AssetDatabase.GetAssetPath(source));
            }

            InspectGroupReferences(result, result.Paths.Skip(2).ToHashSet(StringComparer.OrdinalIgnoreCase));
            foreach (var entry in group.entries.Where(entry => entry != null).OrderBy(entry => entry.guid, StringComparer.Ordinal))
            {
                result.EntryGuids.Add(entry.guid);
            }

            if (!IsValidRenameName(name))
            {
                result.Block("请输入有效的分组名称。名称不能包含路径字符、首尾空白、首尾点或系统保留名称。");
            }
            else if (string.Equals(name, result.OriginalName, StringComparison.OrdinalIgnoreCase))
            {
                result.Block(name == result.OriginalName ? "分组已使用此名称。" :
                    "请使用有其他字符差异的名称。仅改变大小写时，文件路径可能指向同一资产。", group);
            }
            else if (settings.groups.Any(other => other && other != group && string.Equals(
                         ResourceAddressablesAuthoring.ReadGroupIdentity(other).Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                result.Block("已存在同名分组：" + name);
            }
            else
            {
                foreach (var asset in sources)
                {
                    string source = AssetDatabase.GetAssetPath(asset);
                    string file = asset == group ? name + ".asset" : SchemaFilename(name, asset.GetType());
                    string destination = Path.GetDirectoryName(source)?.Replace('\\', '/') + "/" + file;
                    if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long localId) ||
                        string.IsNullOrEmpty(guid) || AssetDatabase.GUIDToAssetPath(guid) != source)
                    {
                        result.Block("无法确认要移动的资产身份。", asset, source);
                        continue;
                    }

                    result.RenameMoves.Add(new RenameMove(source, destination, guid, localId));
                    InspectRenameDestination(result, destination);
                }
            }

            if (HasOpenGroupsWindow)
            {
                foreach (var (path, target) in FindDirtyAssets())
                {
                    if (!result.Paths.Contains(path, StringComparer.OrdinalIgnoreCase))
                    {
                        result.Block("请先自行保存此资产。官方 Groups 窗口收到重命名通知时可能保存待保存资产。", target, path);
                    }
                }
            }
            return result;
        }

        private static List<Object> InspectRenameSources(Preview result, bool requiresSaved)
        {
            var settings = result.Settings;
            var group = result.Group;
            string groupPath = group ? AssetDatabase.GetAssetPath(group) : null;
            if (!group || group.GetType() != typeof(AddressableAssetGroup) || !IsMainAssetAt(groupPath, group) ||
                group.Schemas == null || group.Schemas.Any(schema => !schema) || !CanManage(settings, group))
            {
                result.Block("只能重命名所选 Settings 中可写且身份明确的普通分组。", group, groupPath);
                return null;
            }

            using var data = new SerializedObject(group);
            string name = data.FindProperty("m_GroupName")?.stringValue;
            string groupGuid = data.FindProperty("m_GUID")?.stringValue;
            var settingsFolder = Path.GetDirectoryName(result.Paths[0])?.Replace('\\', '/');
            string groupFolder = settings.GroupFolder.Replace('\\', '/');
            string schemaFolder = settings.GroupSchemaFolder.Replace('\\', '/');
            if (string.IsNullOrEmpty(groupGuid) || !IsValidRenameName(name) || group.name != name ||
                groupFolder != settingsFolder + "/AssetGroups" || schemaFolder != groupFolder + "/Schemas" ||
                groupPath != groupFolder + "/" + name + ".asset" || settings.groups.Count(candidate => candidate == group) != 1 ||
                settings.groups.Any(candidate => candidate && candidate != group &&
                    ResourceAddressablesAuthoring.ReadGroupIdentity(candidate).Guid == groupGuid))
            {
                result.Block("分组名称、GUID、登记或磁盘位置不一致，请先在官方工具中核对。", group, groupPath);
                return null;
            }

            result.OriginalName = name;
            result.OriginalGroupGuid = groupGuid;
            result.IncludePath(groupPath);
            InspectWritable(result, group, groupPath, requiresSaved);
            InspectSharedBundle(result);
            if (result.SharedBundleGroup == group)
            {
                result.Block("此分组负责共享 Bundle，请在官方工具中管理。", group);
            }
            if (result.IsOriginalDefaultFallback && result.PreviousDefault == group)
            {
                result.Block("此分组是默认组失效后的后备组，请先在官方工具中确认默认分组。", group);
            }

            var sources = new List<Object> { group };
            var types = new HashSet<Type>();
            foreach (var schema in group.Schemas.OrderBy(item => item.GetType().Name, StringComparer.Ordinal))
            {
                var type = schema.GetType();
                string path = AssetDatabase.GetAssetPath(schema);
                if (!_standardSchemas.Contains(type) || !types.Add(type) || schema.Group != group ||
                    !IsMainAssetAt(path, schema) || path != schemaFolder + "/" + SchemaFilename(name, type))
                {
                    result.Block("此 Schema 类型、归属或磁盘位置不明确，请在官方工具中核对。", schema, path);
                    continue;
                }

                result.IncludePath(path);
                InspectWritable(result, schema, path, requiresSaved);
                sources.Add(schema);
            }
            return sources;
        }

        private static string SchemaFilename(string name, Type type) => name + "_" + type.Name + ".asset";

        private static bool IsValidRenameName(string name)
        {
            if (!IsValidName(name) || name[0] == '.')
            {
                return false;
            }

            string stem = name.Split('.')[0].TrimEnd();
            return IsValidName(stem) && stem.ToUpperInvariant() is not ("CONIN$" or "CONOUT$");
        }

        private static void InspectRenameDestination(Preview result, string path)
        {
            try
            {
                ResourcePathValidation.ValidateAssetPath(path);
                if (Encoding.UTF8.GetByteCount(Path.GetFileName(path) + ".meta") > 255)
                {
                    result.Block("目标文件名过长。", path: path);
                }
                else if (IsOccupied(path))
                {
                    result.Block("目标文件或 .meta 已占用。", path: path);
                }
            }
            catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                result.Block(error.Message, path: path);
            }
        }

        private static void InspectRenameFile(Preview result, Object asset, string path)
        {
            try
            {
                ResourceConfigurationSave.ValidateFile(result.Settings, path);
            }
            catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                result.Block(error.Message, asset, path);
            }
        }

        private static AddressableAssetGroup ApplyRename(Preview preview)
        {
            var settings = preview.Settings;
            var group = preview.Group;
            foreach (var path in preview.Paths)
            {
                ResourceConfigurationSave.ValidateFile(settings, path);
            }
            // 备份首项是只读核对的 Settings，后续按移动顺序保存原件。savedData 则记录每次移动或保存后的实际字节。
            var backups = preview.Paths.Select(path => new Backup(path)).ToArray();
            var savedData = new byte[preview.RenameMoves.Count][];
            var liveState = new LiveState(preview);
            using var save = new SaveScope(Array.Empty<string>());
            // Settings 的导入处理会按旧文件名查找并尝试再次重命名。只过滤本次确认的路径。
            using var imports = new AssetImports(settings, preview.AffectedPaths, includeOwner: true);
            try
            {
                using (ResourceGroupsWindowRefresh.Protect(settings))
                {
                    for (int index = 0; index < preview.RenameMoves.Count; ++index)
                    {
                        var move = preview.RenameMoves[index];
                        savedData[index] = MoveRenameFile(move, move.Source, move.Destination, backups[index + 1], expectedData: null);
                        save.ThrowIfRejected();
                    }

                    var movedGroup = preview.RenameMoves[0];
                    RequireOwnedRenameFile(movedGroup, movedGroup.Destination, backups[1]);
                    RequireRenameContent(movedGroup.Destination, backups[1], savedData[0]);
                    WriteGroupName(group, preview.Name);
                    const AddressableAssetSettings.ModificationEvent Renamed = AddressableAssetSettings.ModificationEvent.GroupRenamed;
                    group.SetDirty(Renamed, group, postEvent: false, groupModified: true);
                    for (int index = 0; index < preview.RenameMoves.Count; ++index)
                    {
                        var move = preview.RenameMoves[index];
                        var target = RequireOwnedRenameFile(move, move.Destination, backups[index + 1]);
                        RequireRenameContent(move.Destination, backups[index + 1], savedData[index]);
                        SaveRenamedFile(move, target, save, ref savedData[index]);
                    }
                    save.ThrowIfRejected();
                    VerifyRename(preview, backups, savedData);
                    ResourceGroupsWindowRefresh.ClearLookup(settings);

                    // 官方 Name setter 会在调用方核对前发通知。等所有移动及定向保存通过验证后再通知。
                    group.SetDirty(Renamed, group, postEvent: true, groupModified: false);
                    ResourceGroupsWindowRefresh.Refresh(settings);
                }
                // 通知会同步调用外部代码。即使 GUID 没变，也要确认文件内容和分组关系仍与刚才验证的结果一致。
                save.ThrowIfRejected();
                VerifyRename(preview, backups, savedData);
                var groupMove = preview.RenameMoves[0];
                SessionState.SetString(RenamedGroupPathKey + groupMove.Guid, groupMove.Destination);
                return group;
            }
            catch (Exception error)
            {
                using var protection = ResourceGroupsWindowRefresh.Protect(settings);
                RecoverRename(preview, backups, savedData, liveState, error);
                throw;
            }
        }

        private static void SaveRenamedFile(RenameMove move, Object target, SaveScope save, ref byte[] savedData)
        {
            if (!EditorUtility.IsDirty(target))
            {
                return;
            }

            string path = move.Destination;
            save.AllowOnlyFile(path);
            try
            {
                byte[] movedData = savedData;
                // Unity 6 的定向保存也可能经过保存过滤器。此处只允许当前文件写入。
                AssetDatabase.SaveAssetIfDirty(new GUID(move.Guid));
                savedData = File.ReadAllBytes(Physical(path));
                save.ThrowIfRejected();
                if (EditorUtility.IsDirty(target) || target is AddressableAssetGroup && savedData.SequenceEqual(movedData))
                {
                    throw new IOException("无法确认资产已写入磁盘：" + path);
                }
            }
            finally
            {
                save.BlockAll();
            }
        }

        internal static void KeepRenamedGroupNameAfterEntryUndo(AddressableAssetSettings settings, AddressableAssetGroup group)
        {
            if (!group || ResourceGroupPolicyEdits.ReadGroupSettings(group) != settings || !settings.groups.Contains(group) ||
                !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(group, out string guid, out long _))
            {
                return;
            }

            string path = AssetDatabase.GetAssetPath(group);
            if (string.IsNullOrEmpty(path) || path != SessionState.GetString(RenamedGroupPathKey + guid, ""))
            {
                return;
            }

            // 条目 Undo 会恢复整组序列化数据。文件移动已完成，只校正被旧快照带回的名称。
            string name = Path.GetFileNameWithoutExtension(path);
            if (ResourceAddressablesAuthoring.ReadGroupIdentity(group).Name == name && group.name == name)
            {
                return;
            }

            if (ResourceConfigurationSave.ValidateFile(settings, path).ToString() != guid)
            {
                throw new IOException("无法确认已改名分组的磁盘身份：" + path);
            }
            WriteGroupName(group, name);
            EditorUtility.SetDirty(group);
        }

        private static void WriteGroupName(AddressableAssetGroup group, string name)
        {
            using var data = new SerializedObject(group);
            var field = data.FindProperty("m_GroupName") ?? throw new NotSupportedException("当前 Addressables 版本缺少分组名称字段。");
            field.stringValue = name;
            data.ApplyModifiedPropertiesWithoutUndo();
            group.name = name;
        }

        private static void VerifyRename(Preview preview, Backup[] backups, byte[][] savedData)
        {
            var settings = preview.Settings;
            var group = preview.Group;
            var identity = ResourceAddressablesAuthoring.ReadGroupIdentity(group);
            if (!group || !settings.groups.Contains(group) || identity.Guid != preview.OriginalGroupGuid ||
                identity.Name != preview.Name || group.name != preview.Name ||
                GetDefault(settings) != (preview.PreviousDefault, preview.IsOriginalDefaultFallback) ||
                ResourceGroupPolicyEdits.ReadGroupSettings(group) != settings || EditorUtility.IsDirty(settings) ||
                !group.entries.Select(entry => entry.guid).OrderBy(guid => guid, StringComparer.Ordinal).SequenceEqual(preview.EntryGuids) ||
                group.Schemas.Count != preview.RenameMoves.Count - 1)
            {
                throw new IOException("Addressables 分组重命名结果与确认内容不一致。");
            }

            ResourceConfigurationSave.ValidateFile(settings, preview.Paths[0]);
            backups[0].Verify();
            for (int index = 0; index < preview.RenameMoves.Count; ++index)
            {
                var move = preview.RenameMoves[index];
                var target = RequireOwnedRenameFile(move, move.Destination, backups[index + 1]);
                RequireRenameContent(move.Destination, backups[index + 1], savedData[index]);
                if (IsOccupied(move.Source) || EditorUtility.IsDirty(target) ||
                    (target != group && (target is not AddressableAssetGroupSchema schema ||
                        schema.Group != group || !group.Schemas.Contains(schema))))
                {
                    throw new IOException("未能确认原文件已移动并保留资产身份：" + move.Source + " → " + move.Destination);
                }
            }
        }

        private static void RecoverRename(Preview preview, Backup[] backups, byte[][] savedData, LiveState liveState, Exception failure)
        {
            var errors = new List<string>();
            bool allRestored = true;
            // 逆序恢复 Schema 和分组。移回原路径前先核对目标仍由本次移动产生，失败时保留冲突文件并继续检查其余项。
            for (int index = preview.RenameMoves.Count - 1; index >= 0; --index)
            {
                var move = preview.RenameMoves[index];
                var backup = backups[index + 1];
                try
                {
                    byte[] restoredData = MoveBack(move, backup, savedData[index]);
                    VerifyRestoreSource(move, backup, restoredData);
                    backup.Restore();
                }
                catch (Exception error)
                {
                    allRestored = false;
                    errors.Add(move.Source + "（" + error.Message + "）");
                }
            }

            // 重命名不会保存 Settings。发生外部改动时保留磁盘和内存中的真实状态。
            bool settingsUnchanged = true;
            try
            {
                ResourceConfigurationSave.ValidateFile(preview.Settings, preview.Paths[0]);
                backups[0].Verify();
                if (EditorUtility.IsDirty(preview.Settings))
                {
                    throw new IOException("资源设置含待保存变更。");
                }
            }
            catch (Exception)
            {
                settingsUnchanged = false;
                errors.Add(preview.Paths[0] + "（资源设置已在重命名期间变化，已保留现有内容）");
            }

            if (allRestored)
            {
                try
                {
                    liveState.Restore(preserveSettings: true);
                    foreach (var backup in backups.Skip(1))
                    {
                        backup.Verify();
                    }
                    var restored = AssetDatabase.LoadAssetAtPath<AddressableAssetGroup>(preview.Paths[1]);
                    var settings = AssetDatabase.LoadAssetAtPath<AddressableAssetSettings>(preview.Paths[0]);
                    if (!restored || restored.name != preview.OriginalName || ResourceAddressablesAuthoring.ReadGroupIdentity(restored) !=
                        (preview.OriginalGroupGuid, preview.OriginalName) ||
                        settingsUnchanged && (!settings || !settings.groups.Contains(restored) ||
                            ResourceGroupPolicyEdits.ReadGroupSettings(restored) != settings ||
                            GetDefault(settings) != (preview.PreviousDefault, preview.IsOriginalDefaultFallback)) ||
                        !preview.RenameMoves.All(move => move.Matches(AssetDatabase.LoadMainAssetAtPath(move.Source), move.Source)))
                    {
                        throw new IOException("无法确认原分组名称与身份已恢复。");
                    }
                }
                catch (Exception error)
                {
                    errors.Add(preview.Paths[0] + "（" + error.Message + "）");
                }
            }

            foreach (var move in preview.RenameMoves)
            {
                if (IsOccupied(move.Destination))
                {
                    errors.Add(move.Destination + "（目标路径仍有文件或 .meta，已保留供核对）");
                }
            }
            if (errors.Count != 0)
            {
                throw new IOException("重命名失败，以下路径需要核对。\n" + string.Join("\n", errors), failure);
            }
        }

        private static byte[] MoveBack(RenameMove move, Backup backup, byte[] savedData)
        {
            string currentPath = AssetDatabase.GUIDToAssetPath(move.Guid);
            string source = Physical(move.Source);
            string destination = Physical(move.Destination);
            ResourcePathValidation.ValidateAssetPath(move.Source);
            ResourcePathValidation.ValidateAssetPath(move.Destination);
            ResourcePathValidation.RejectLinks(source + ".meta");
            ResourcePathValidation.RejectLinks(destination + ".meta");
            if (!string.IsNullOrEmpty(currentPath) && currentPath != move.Source && currentPath != move.Destination)
            {
                throw new IOException("原 GUID 当前指向确认范围外的路径：" + currentPath);
            }
            bool hasDestinationAsset = File.Exists(destination);
            bool hasOriginalMeta = backup.MatchesMetaAt(move.Destination);
            if (hasOriginalMeta && !hasDestinationAsset && !Directory.Exists(destination))
            {
                File.Delete(destination + ".meta");
            }
            if (!hasDestinationAsset || !hasOriginalMeta)
            {
                if (currentPath == move.Destination && File.Exists(destination + ".meta") &&
                    AssetDatabase.AssetPathToGUID(move.Destination, AssetPathToGUIDOptions.OnlyExistingAssets) == move.Guid)
                {
                    throw new IOException("无法确认目标 .meta 属于此分组。");
                }
                if (currentPath == move.Destination && hasDestinationAsset && !File.Exists(destination + ".meta") &&
                    MatchesRenameContent(move.Destination, backup, savedData))
                {
                    // .meta 遗失时，仅删除内容仍与本次已核实版本逐字节相同的副本。
                    File.Delete(destination);
                }
                return null;
            }
            if (currentPath != move.Destination || IsOccupied(move.Source))
            {
                throw new IOException("原路径已占用，或无法确认目标文件属于此分组。");
            }
            return MoveRenameFile(move, move.Destination, move.Source, backup, savedData);
        }

        private static byte[] MoveRenameFile(RenameMove move, string source, string destination, Backup backup, byte[] expectedData)
        {
            RequireOwnedRenameFile(move, source, backup);
            RequireRenameContent(source, backup, expectedData);
            ResourcePathValidation.ValidateAssetPath(destination);
            if (IsOccupied(destination))
            {
                throw new IOException("目标路径已被占用：" + destination);
            }
            string error = AssetDatabase.MoveAsset(source, destination);
            if (!string.IsNullOrEmpty(error))
            {
                throw new IOException(error);
            }
            // Unity 移动时可重新序列化 m_Name。仅记录本次刚移动且已核实身份的文件内容。
            RequireOwnedRenameFile(move, destination, backup);
            return File.ReadAllBytes(Physical(destination));
        }

        private static void VerifyRestoreSource(RenameMove move, Backup backup, byte[] savedData)
        {
            string source = Physical(move.Source);
            ResourcePathValidation.ValidateAssetPath(source);
            ResourcePathValidation.RejectLinks(source + ".meta");
            if (File.Exists(source))
            {
                if (File.Exists(source + ".meta"))
                {
                    RequireOwnedRenameFile(move, move.Source, backup);
                }
                else if (AssetDatabase.GUIDToAssetPath(move.Guid) != move.Source)
                {
                    throw new IOException("原路径缺少 .meta，无法确认占用此路径的文件归属。");
                }
                RequireRenameContent(move.Source, backup, savedData);
            }
            else if (File.Exists(source + ".meta") && !backup.MatchesMetaAt(move.Source))
            {
                throw new IOException("原路径 .meta 已变化，已保留磁盘内容。");
            }
        }

        private static void RequireRenameContent(string path, Backup backup, byte[] expectedData)
        {
            if (!MatchesRenameContent(path, backup, expectedData))
            {
                throw new IOException("文件内容已变化，已保留磁盘内容：" + path);
            }
        }

        private static bool MatchesRenameContent(string path, Backup backup, byte[] expectedData) => expectedData == null
            ? backup.MatchesDataAt(path)
            : File.Exists(Physical(path)) && File.ReadAllBytes(Physical(path)).SequenceEqual(expectedData);

        private static Object RequireOwnedRenameFile(RenameMove move, string path, Backup backup)
        {
            ResourcePathValidation.ValidateAssetPath(path);
            ResourcePathValidation.RejectLinks(Physical(path) + ".meta");
            var asset = AssetDatabase.LoadMainAssetAtPath(path);
            if (!backup.MatchesMetaAt(path) || !move.Matches(asset, path))
            {
                throw new IOException("文件身份已变化：" + path);
            }
            ResourceConfigurationSave.EnsureWritable(path, save: true);
            return asset;
        }
    }
}
