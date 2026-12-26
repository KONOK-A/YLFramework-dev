using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
#if YL_ADDRESSABLES_5
using UnityEditor.AddressableAssets.Build;
#endif
using Object = UnityEngine.Object;
using PackingMode = UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema.BundlePackingMode;
using PathTemplate = YLFramework.Editor.Resource.ResourceGroupPolicyEdits.PathTemplate;

namespace YLFramework.Editor.Resource
{
    /// <summary>预览并执行官方分组资产的生命周期操作。</summary>
    internal static partial class ResourceGroupLifecycleEdits
    {
        private static readonly Type[] _standardSchemas = { typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema) };
        private static bool _isApplying;

        internal enum Operation
        {
            Create,
            Delete,
            SetDefault,
            Rename
        }

        internal enum ImportStatus
        {
            Ready,
            Busy,
            Unsupported
        }

        internal sealed class Problem
        {
            internal string Message
            {
                get;
            }
            internal Object Target
            {
                get;
            }
            internal string Path
            {
                get;
            }

            internal Problem(string message, Object target, string path)
            {
                Message = message;
                Target = target;
                Path = path ?? (target ? AssetDatabase.GetAssetPath(target) : null);
            }
        }

        internal sealed class Preview
        {
            internal Operation Kind
            {
                get;
            }
            internal AddressableAssetSettings Settings
            {
                get;
            }
            internal AddressableAssetGroup Group
            {
                get;
            }
            internal string Name
            {
                get;
            }
            internal PathTemplate Template
            {
                get;
            }
            internal PackingMode Packing
            {
                get;
            }
            internal AddressableAssetGroup PreviousDefault
            {
                get; set;
            }
            internal bool IsOriginalDefaultFallback
            {
                get; set;
            }
            internal int EntryCount => EntryGuids.Count;
            internal bool HasFolderEntries
            {
                get; set;
            }
            internal bool CanApply => Problems.Count == 0;
            internal IReadOnlyList<Problem> Problems => _problems;
            internal IReadOnlyList<string> Paths => _paths;
            internal IEnumerable<string> AffectedPaths => Paths.Concat(NewFolders).Concat(RenameMoves.Select(move => move.Destination));
            internal AddressableAssetGroup SharedBundleGroup
            {
                get; set;
            }
            internal ResourceGroupPolicyEdits.PathPair PathPair
            {
                get; set;
            }
            internal (AddressableAssetGroup Asset, Hash128 Hash) CreatedGroup
            {
                get; set;
            }
            internal List<string> NewFolders { get; } = new();
            internal List<string> EntryGuids { get; } = new();
            internal List<RenameMove> RenameMoves { get; } = new();
            internal string OriginalName
            {
                get; set;
            }
            internal string OriginalGroupGuid
            {
                get; set;
            }

            private readonly List<Problem> _problems = new();
            private readonly List<string> _paths = new();
            private readonly List<string> _assetGuids = new();

            internal Preview(Operation kind, AddressableAssetSettings settings, AddressableAssetGroup group,
                string name, PathTemplate template = default, PackingMode packing = default)
            {
                Kind = kind;
                Settings = settings;
                Group = group;
                Name = name;
                Template = template;
                Packing = packing;
            }

            internal void Block(string message, Object target = null, string path = null) =>
                _problems.Add(new Problem(message, target, path));

            internal void IncludePath(string path)
            {
                _paths.Add(path);
                _assetGuids.Add(AssetDatabase.AssetPathToGUID(path));
            }

            internal bool HasSameImpact(Preview other) =>
                PreviousDefault == other.PreviousDefault && IsOriginalDefaultFallback == other.IsOriginalDefaultFallback &&
                SharedBundleGroup == other.SharedBundleGroup && Name == other.Name &&
                EntryGuids.SequenceEqual(other.EntryGuids) && HasFolderEntries == other.HasFolderEntries &&
                PathPair.Matches(other.PathPair) && Paths.SequenceEqual(other.Paths) && _assetGuids.SequenceEqual(other._assetGuids) &&
                NewFolders.SequenceEqual(other.NewFolders) && RenameMoves.SequenceEqual(other.RenameMoves) &&
                OriginalName == other.OriginalName && OriginalGroupGuid == other.OriginalGroupGuid;
        }

        internal sealed class BlockedException : InvalidOperationException
        {
            internal Preview Preview
            {
                get;
            }

            internal BlockedException(Preview preview)
                : base(string.Join("\n", preview.Problems.Select(problem => problem.Message)))
            {
                Preview = preview;
            }
        }

        internal static bool HasOpenGroupsWindow => Resources.FindObjectsOfTypeAll<EditorWindow>().Any(window =>
            window.GetType().FullName == "UnityEditor.AddressableAssets.GUI.AddressableAssetsWindow");

        internal static (AddressableAssetGroup Group, bool IsFallback) GetDefault(AddressableAssetSettings settings)
        {
            if (!settings)
            {
                return (null, false);
            }

            // 读取序列化字段，避免官方属性修复默认分组标识或新建资产。
            using var data = new SerializedObject(settings);
            var storedId = data.FindProperty("m_DefaultGroup")?.stringValue;
            var eligible = settings.groups.Where(group => group && group.CanBeSetAsDefault());
            var saved = string.IsNullOrEmpty(storedId) ? null :
                eligible.FirstOrDefault(group => ResourceAddressablesAuthoring.ReadGroupIdentity(group).Guid == storedId);
            return saved ? (saved, false) : (eligible.FirstOrDefault(), true);
        }

        internal static bool CanManage(AddressableAssetSettings settings, AddressableAssetGroup group) =>
            settings && group && settings.groups.Contains(group) && ResourceGroupPolicyEdits.ReadGroupSettings(group) == settings &&
            group.GetType() == typeof(AddressableAssetGroup) && !group.ReadOnly && (group.hideFlags & HideFlags.NotEditable) == 0 &&
            EditorUtility.IsPersistent(group) && IsOrdinaryGroup(group);

        private static bool IsOrdinaryGroup(AddressableAssetGroup group)
        {
#if !YL_ADDRESSABLES_5
            if (group.GetSchema<PlayerDataGroupSchema>())
            {
                return false;
            }
#endif
            return group.GetSchema<BundledAssetGroupSchema>();
        }

        internal static Preview PreviewCreate(AddressableAssetSettings settings, string name, PathTemplate path, PackingMode packing)
        {
            var result = new Preview(Operation.Create, settings, null, name, path, packing);
            if (!InspectSettings(result, requiresSaved: false))
            {
                return result;
            }

            InspectSharedBundle(result);
            var groups = settings.groups.Where(group => group).Select(ResourceAddressablesAuthoring.ReadGroupIdentity).ToArray();
            if (groups.Any(group => string.IsNullOrEmpty(group.Name) || string.IsNullOrEmpty(group.Guid)))
            {
                result.Block("已有分组身份不完整，请先在官方工具中核对。", settings);
            }
            bool isValidName = IsValidName(name);
            if (!isValidName)
            {
                result.Block("请输入有效的分组名称。名称不能包含路径字符、首尾空白、尾点或系统保留名称。");
            }
            else if (groups.Any(group => string.Equals(group.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                result.Block("已存在同名分组：" + name);
            }

            if (path is not (PathTemplate.Local or PathTemplate.Remote) || !Enum.IsDefined(typeof(PackingMode), packing))
            {
                result.Block("请选择本地或远端路径模板及有效的打包方式。");
            }
            else if (!ResourceGroupPolicyEdits.HasCurrentProfileFormat(settings) ||
                     !ResourceGroupPolicyEdits.ReadPathPair(settings, PathTemplate.Local).Available)
            {
                // 官方 Schema 会先校验并填入本地变量，再应用所选路径。
                result.Block("请在官方 Profile 中处理旧变量表或补全本地路径模板，再重新检查。", settings);
            }
            else
            {
                result.PathPair = ResourceGroupPolicyEdits.ReadPathPair(settings, path);
                if (!result.PathPair.Available)
                {
                    result.Block("所选路径模板缺少构建或加载变量，请到官方 Profile 中补全。", settings);
                }
            }

            if (isValidName)
            {
                string groupFolder = settings.GroupFolder.Replace('\\', '/');
                string schemaFolder = settings.GroupSchemaFolder.Replace('\\', '/');
                var settingsFolder = Path.GetDirectoryName(result.Paths[0])?.Replace('\\', '/');
                if (groupFolder != settingsFolder + "/AssetGroups" || schemaFolder != groupFolder + "/Schemas")
                {
                    result.Block("官方分组目录与当前 Settings 的磁盘位置不匹配，请在官方工具中核对。", settings);
                }
                else
                {
                    AddOutput(result, groupFolder + "/" + name + ".asset");
                    foreach (var schema in _standardSchemas)
                    {
                        AddOutput(result, schemaFolder + "/" + name + "_" + schema.Name + ".asset");
                    }
                    InspectFolder(result, groupFolder);
                    InspectFolder(result, schemaFolder);
                }
            }

            foreach (var (dirtyPath, target) in FindDirtyAssets())
            {
                result.Block("请先自行保存此资产。创建分组时官方 Schema 会保存所有待保存资产。", target, dirtyPath);
            }

            return result;
        }

        internal static Preview PreviewDelete(AddressableAssetSettings settings, AddressableAssetGroup group)
        {
            var result = InspectGroup(Operation.Delete, settings, group);
            if (result.Paths.Count < 2)
            {
                return result;
            }

            if (group == result.PreviousDefault)
            {
                result.Block("请先将其他分组设为默认分组，再删除此分组。", group);
            }

            InspectSharedBundle(result);
            if (result.SharedBundleGroup == group)
            {
                result.Block("此分组负责共享 Bundle，请先在官方 Settings 中调整共享 Bundle 分组。", group);
            }

            foreach (var entry in group.entries.Where(entry => entry != null).OrderBy(entry => entry.guid, StringComparer.Ordinal))
            {
                result.EntryGuids.Add(entry.guid);
                result.HasFolderEntries |= AssetDatabase.IsValidFolder(AssetDatabase.GUIDToAssetPath(entry.guid));
            }

#if YL_ADDRESSABLES_5
            if (result.HasFolderEntries)
            {
                var entryGuids = result.EntryGuids.ToHashSet(StringComparer.Ordinal);
                if (settings.groups.Where(other => other && other != group).Any(other =>
                    other.entries.Any(entry => entry != null &&
                        ResourceAddressablesAuthoring.ReadHomeFolderGuid(entry) is { } homeGuid && entryGuids.Contains(homeGuid))))
                {
                    result.Block("此组的文件夹仍与其他分组中的条目关联，请先在官方 Groups 中管理该关系。", group);
                }
            }
#endif

            var schemas = group.Schemas;
            if (schemas == null || schemas.Any(schema => !schema || !_standardSchemas.Contains(schema.GetType()) || schema.Group != group))
            {
                result.Block("此分组含自定义、缺失或归属不明确的 Schema，请在官方工具中核对。", group);
                return result;
            }

            var schemaPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var schema in schemas)
            {
                string path = AssetDatabase.GetAssetPath(schema);
                if (!IsMainAssetAt(path, schema) || !schemaPaths.Add(path))
                {
                    result.Block("Schema 不是独立的分组文件，请在官方工具中核对。", schema, path);
                    continue;
                }

                result.IncludePath(path);
                InspectWritable(result, schema, path);
            }

            InspectGroupReferences(result, schemaPaths);
            return result;
        }

        private static void InspectGroupReferences(Preview result, HashSet<string> schemaPaths)
        {
            var group = result.Group;
            var settings = result.Settings;
            // 对已加载的分组检查内存引用，其余通过导入依赖读取，避免触发 OnEnable 修改配置。
            var loadedGroups = Resources.FindObjectsOfTypeAll<AddressableAssetGroup>();
            foreach (var other in loadedGroups)
            {
                if (other && other != group && other.Schemas != null && other.Schemas.Any(schema =>
                    schema && schemaPaths.Contains(AssetDatabase.GetAssetPath(schema))))
                {
                    result.Block("此组的 Schema 仍由其他分组引用，请在官方工具中核对。", other);
                }
            }
            if (schemaPaths.Count != 0)
            {
                foreach (var guid in AssetDatabase.FindAssets("t:AddressableAssetGroup"))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (path != result.Paths[1] && AssetDatabase.GetDependencies(path, recursive: false).Any(schemaPaths.Contains))
                    {
                        result.Block("此组的 Schema 仍由其他分组文件引用，请在官方工具中核对。", path: path);
                    }
                }
            }
            var liveSettingsPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var other in Resources.FindObjectsOfTypeAll<AddressableAssetSettings>())
            {
                if (other && other != settings && other.groups.Contains(group))
                {
                    result.Block("此组仍由其他已加载的 Settings 引用，请先处理该设置中的登记。", other);
                    liveSettingsPaths.Add(AssetDatabase.GetAssetPath(other));
                }
            }

            foreach (var guid in AssetDatabase.FindAssets("t:AddressableAssetSettings"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (path != result.Paths[0] && !liveSettingsPaths.Contains(path) &&
                    AssetDatabase.GetDependencies(path, recursive: false).Contains(result.Paths[1]))
                {
                    result.Block("此组仍由其他 Settings 文件引用，请在官方工具中核对。", path: path);
                }
            }

        }

        internal static Preview PreviewSetDefault(AddressableAssetSettings settings, AddressableAssetGroup group)
        {
            var result = InspectGroup(Operation.SetDefault, settings, group);
            if (result.Paths.Count != 0)
            {
                InspectSharedBundle(result);
            }
            if (group && group == result.PreviousDefault && !result.IsOriginalDefaultFallback)
            {
                result.Block("该分组已是当前默认分组。", group);
            }
            return result;
        }

        private static bool InspectSettings(Preview result, bool requiresSaved)
        {
            var settings = result.Settings;
            string path = settings ? AssetDatabase.GetAssetPath(settings) : null;
            if (!IsMainAssetAt(path, settings))
            {
                result.Block("请选择 Assets 中已有的官方资源设置。", settings, path);
                return false;
            }

            result.IncludePath(path);
            (result.PreviousDefault, result.IsOriginalDefaultFallback) = GetDefault(settings);
            if (_isApplying || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling ||
                EditorApplication.isUpdating || BuildPipeline.isBuildingPlayer)
            {
                result.Block("请在编辑器空闲时管理分组。");
            }

            if (result.Kind != Operation.SetDefault)
            {
                string importProblem = AssetImports.DescribeProblem(AssetImports.GetStatus());
                if (importProblem != null)
                {
                    result.Block(importProblem);
                }
            }
            InspectWritable(result, settings, path, requiresSaved);
            return true;
        }

        private static Preview InspectGroup(Operation kind, AddressableAssetSettings settings, AddressableAssetGroup group)
        {
            string name = group ? ResourceAddressablesAuthoring.ReadGroupIdentity(group).Name : null;
            var result = new Preview(kind, settings, group, name);
            if (!InspectSettings(result, requiresSaved: true))
            {
                return result;
            }

            string path = group ? AssetDatabase.GetAssetPath(group) : null;
            if (!CanManage(settings, group) || !IsMainAssetAt(path, group) ||
                string.IsNullOrEmpty(ResourceAddressablesAuthoring.ReadGroupIdentity(group).Guid))
            {
                result.Block("只能管理所选 Settings 中可写且身份明确的普通分组。", group, path);
                return result;
            }

            if (kind == Operation.Delete)
            {
                result.IncludePath(path);
            }
            InspectWritable(result, group, path, requiresSaved: kind == Operation.Delete);
            return result;
        }

        private static bool IsMainAssetAt(string path, Object asset) => asset && !string.IsNullOrEmpty(path) &&
            path.StartsWith("Assets/", StringComparison.Ordinal) && AssetDatabase.IsMainAsset(asset) &&
            path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(Physical(path)) && File.Exists(Physical(path) + ".meta");

        private static void InspectWritable(Preview result, Object asset, string path, bool requiresSaved = true)
        {
            try
            {
                ResourcePathValidation.ValidateAssetPath(path);
                ResourcePathValidation.RejectLinks(Physical(path) + ".meta");
                if (!AssetDatabase.IsOpenForEdit(asset) || (asset.hideFlags & HideFlags.NotEditable) != 0 ||
                    new FileInfo(Physical(path)).IsReadOnly || new FileInfo(Physical(path) + ".meta").IsReadOnly)
                {
                    result.Block("文件当前不可写，请检查文件属性或版本控制。", asset, path);
                }
                if ((result.Kind is Operation.Delete or Operation.Rename) && path != result.Paths[0] &&
                    AssetDatabase.LoadAllAssetsAtPath(path).Any(item => item && item != asset))
                {
                    result.Block("此文件还包含其他子资产，请在官方工具中核对。", asset, path);
                }
                if (requiresSaved)
                {
                    foreach (var (dirtyPath, target) in FindDirtyAssets(path))
                    {
                        result.Block("请先自行保存此文件，然后重新检查。", target, dirtyPath);
                    }
                }
            }
            catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                result.Block(error.Message, asset, path);
            }
        }

        private static void InspectSharedBundle(Preview result)
        {
#if YL_ADDRESSABLES_5
            var settings = result.Settings;
            if (settings.SharedBundleSettings != SharedBundleSettings.CustomGroup)
            {
                return;
            }

            int index = settings.SharedBundleSettingsCustomGroupIndex;
            var group = index >= 0 && index < settings.groups.Count ? settings.groups[index] : null;
            if (!group)
            {
                result.Block("共享 Bundle 指向失效的分组，请先在官方 Settings 中核对。", settings);
                return;
            }
            if (settings.groups.Any(candidate => !candidate ||
                string.IsNullOrEmpty(ResourceAddressablesAuthoring.ReadGroupIdentity(candidate).Guid)))
            {
                result.Block("分组身份不完整，无法安全保留共享 Bundle 分组。", settings);
                return;
            }

            result.SharedBundleGroup = group;
#endif
        }

        private static void PreserveSharedBundle(Preview preview)
        {
#if YL_ADDRESSABLES_5
            if (!preview.SharedBundleGroup)
            {
                return;
            }

            var settings = preview.Settings;
            // Addressables 按 GUID 序列化分组，重排后重新定位共享 Bundle 所属分组。
            settings.groups.Sort((left, right) => string.CompareOrdinal(ResourceAddressablesAuthoring.ReadGroupIdentity(left).Guid,
                ResourceAddressablesAuthoring.ReadGroupIdentity(right).Guid));
            int index = settings.groups.IndexOf(preview.SharedBundleGroup);
            if (index < 0)
            {
                throw new InvalidOperationException("共享 Bundle 分组在操作期间发生变化。");
            }
            if (settings.SharedBundleSettingsCustomGroupIndex != index)
            {
                settings.SharedBundleSettingsCustomGroupIndex = index;
                EditorUtility.SetDirty(settings);
            }
#endif
        }

        private static void AddOutput(Preview result, string path)
        {
            result.IncludePath(path);
            try
            {
                ResourcePathValidation.ValidateAssetPath(path);
                if (IsOccupied(path))
                {
                    result.Block("目标文件或 .meta 已占用：" + path, path: path);
                }
            }
            catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                result.Block(error.Message, path: path);
            }
        }

        private static void InspectFolder(Preview result, string path)
        {
            try
            {
                ResourcePathValidation.ValidateAssetPath(path + "/.yl-folder-check");
                if (AssetDatabase.IsValidFolder(path) && Directory.Exists(Physical(path)))
                {
                    return;
                }
                if (IsOccupied(path))
                {
                    result.Block("分组目录被占用或尚未导入：" + path, path: path);
                    return;
                }
                result.NewFolders.Add(path);
            }
            catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                result.Block(error.Message, path: path);
            }
        }

        private static bool IsOccupied(string path)
        {
            string file = Physical(path);
            string parent = Path.GetDirectoryName(file);
            string name = Path.GetFileName(file);
            if (Directory.Exists(parent) && Directory.EnumerateFileSystemEntries(parent).Any(entry =>
                string.Equals(Path.GetFileName(entry), name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileName(entry), name + ".meta", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
            return !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets));
        }

        private static bool IsValidName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name[^1] == '.' ||
                name.IndexOfAny("<>:\"/\\|?*".ToCharArray()) >= 0 || name.Any(char.IsControl))
            {
                return false;
            }

            string stem = name.Split('.')[0].ToUpperInvariant();
            return stem is not ("CON" or "PRN" or "AUX" or "NUL") &&
                !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                  stem.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".Contains(stem[3]));
        }

        internal static bool IsProjectSavePath(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            if (path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("ProjectSettings/", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!path.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
            {
                // 排除 Library 和 Resources 下的 Unity 内建虚拟路径。
                return false;
            }

            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path);
            return package != null && package.source is UnityEditor.PackageManager.PackageSource.Local or
                UnityEditor.PackageManager.PackageSource.Embedded;
        }

        private static IEnumerable<(string Path, Object Target)> FindDirtyAssets(string path = null)
        {
            var candidates = path == null ? Resources.FindObjectsOfTypeAll<Object>() : AssetDatabase.LoadAllAssetsAtPath(path);
            var dirtyPaths = candidates.Where(asset => asset && EditorUtility.IsPersistent(asset) && EditorUtility.IsDirty(asset))
                .GroupBy(AssetDatabase.GetAssetPath, StringComparer.OrdinalIgnoreCase)
                .OrderBy(assets => assets.Key, StringComparer.OrdinalIgnoreCase);
            foreach (var assets in dirtyPaths)
            {
                if (!IsProjectSavePath(assets.Key))
                {
                    continue;
                }

                // 同一路径只列一次，优先定位已加载的主资产，避免扫描时导入其他配置。
                var main = AssetDatabase.IsMainAssetAtPathLoaded(assets.Key)
                    ? AssetDatabase.LoadMainAssetAtPath(assets.Key) : null;
                yield return (assets.Key, main ? main : assets.OrderBy(asset => asset.name, StringComparer.Ordinal).First());
            }
        }

        internal static AddressableAssetGroup Apply(Preview confirmed, Action<Type> beforeSchema = null)
        {
            if (confirmed == null)
            {
                throw new ArgumentNullException(nameof(confirmed));
            }
            if (!confirmed.CanApply)
            {
                throw new BlockedException(confirmed);
            }

            var settings = confirmed.Settings;
            // 用户确认前资产仍可能变化。按当前状态重新预览，核对本次操作涉及的路径、身份和默认组等信息。
            var latest = confirmed.Kind switch
            {
                Operation.Create => PreviewCreate(settings, confirmed.Name, confirmed.Template, confirmed.Packing),
                Operation.Delete => PreviewDelete(settings, confirmed.Group),
                Operation.SetDefault => PreviewSetDefault(settings, confirmed.Group),
                Operation.Rename => PreviewRename(settings, confirmed.Group, confirmed.Name),
                _ => throw new ArgumentException("无法识别分组操作。", nameof(confirmed))
            };
            if (latest.CanApply && !confirmed.HasSameImpact(latest))
            {
                latest.Block("操作范围已变化，请重新检查并确认。");
            }
            if (!latest.CanApply)
            {
                throw new BlockedException(latest);
            }

            _isApplying = true;
            try
            {
                if (latest.Kind == Operation.Rename)
                {
                    return ApplyRename(latest);
                }

                using var groups = ResourceGroupsWindowRefresh.Protect(settings);
                using var imports = latest.Kind == Operation.SetDefault ? null : new AssetImports(settings, latest.AffectedPaths);
                // Paths 首项是 Settings。删除前连同现有分组和 Schema 一起备份，创建则另记每个新资产的 GUID 供回滚。
                var backups = (latest.Kind == Operation.Delete ? latest.Paths : latest.Paths.Take(1)).Select(path => new Backup(path)).ToArray();
                var liveState = new LiveState(latest);
                var created = new List<CreatedAsset>();
                AddressableAssetGroup result;
                try
                {
                    switch (latest.Kind)
                    {
                        case Operation.Create:
                            result = Create(latest, created, beforeSchema);
                            break;
                        case Operation.Delete:
                            Delete(latest);
                            result = null;
                            break;
                        default:
                            settings.DefaultGroup = latest.Group;
                            PreserveSharedBundle(latest);
                            var actual = GetDefault(settings);
                            if (actual.IsFallback || actual.Group != latest.Group)
                            {
                                throw new InvalidOperationException("Addressables 未设置确认的默认分组。");
                            }
                            result = latest.Group;
                            break;
                    }
                    Save(settings, latest.Paths[0]);
                    if (latest.Kind == Operation.Create)
                    {
                        // 同步通知可能修改新组或任一 Schema。后续提取仅接受通知前实际保存的配置。
                        confirmed.CreatedGroup = (result, ResourceGroupPolicyEdits.GroupHash(result));
                    }
                }
                catch (Exception error)
                {
                    Recover(latest, backups, liveState, created, error);
                    throw;
                }

                // Settings 已经保存。与改名流程不同，这里的通知失败只影响工具同步，无需撤回已落盘的分组操作。
                ResourceGroupsWindowRefresh.ClearLookup(settings);
                try
                {
                    ResourceGroupsWindowRefresh.Notify(settings, Array.Empty<string>());
                }
                catch (Exception error)
                {
                    Debug.LogWarning("分组操作已保存，部分编辑器通知未送达。请重新打开官方 Groups 窗口。\n" + error.Message);
                }
                return result;
            }
            finally
            {
                _isApplying = false;
            }
        }

        private static AddressableAssetGroup Create(Preview preview, List<CreatedAsset> created, Action<Type> beforeSchema)
        {
            var settings = preview.Settings;
            using var save = new SaveScope(preview.AffectedPaths);
            foreach (var path in preview.NewFolders)
            {
                if (IsOccupied(path))
                {
                    throw new IOException("分组目录在创建前已被占用：" + path);
                }
                string guid = AssetDatabase.CreateFolder(Path.GetDirectoryName(path)?.Replace('\\', '/'), Path.GetFileName(path));
                if (string.IsNullOrEmpty(guid) || AssetDatabase.GUIDToAssetPath(guid) != path)
                {
                    throw new IOException("无法创建分组目录：" + path);
                }
                created.Add(new CreatedAsset(path, guid, isFolder: true));
            }

            string groupPath = preview.Paths[1];
            if (IsOccupied(groupPath))
            {
                throw new IOException("分组文件在创建前已被占用：" + groupPath);
            }
            var group = settings.CreateGroup(preview.Name, setAsDefaultGroup: false, readOnly: false,
                postEvent: false, schemasToCopy: null);
            AddCreated(group, groupPath, created);
            if (!settings.groups.Contains(group) || ResourceAddressablesAuthoring.ReadGroupIdentity(group).Name != preview.Name)
            {
                throw new IOException("Addressables 创建的分组与确认内容不一致。");
            }
            PreserveSharedBundle(preview);

            for (int index = 0; index < _standardSchemas.Length; ++index)
            {
                var type = _standardSchemas[index];
                string path = preview.Paths[index + 2];
                beforeSchema?.Invoke(type);
                // AddSchema 可能触发全局保存。上一次导入回调也可能刚改脏其他资产，因此每次添加前都要复查。
                VerifySaveScope();
                if (IsOccupied(path))
                {
                    throw new IOException("Schema 文件在创建前已被占用：" + path);
                }

                var schema = group.AddSchema(type, postEvent: false);
                AddCreated(schema, path, created);
                if (schema.Group != group || schema.GetType() != type)
                {
                    throw new IOException("新建 Schema 与确认内容不一致：" + path);
                }
                save.ThrowIfRejected();
            }

            var bundled = group.GetSchema<BundledAssetGroupSchema>();
            using (var serialized = new SerializedObject(bundled))
            {
                ResourceGroupPolicyEdits.SetPathsAndPacking(serialized, preview.PathPair, preview.Packing);
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            if (bundled.BuildPath.Id != preview.PathPair.BuildId || bundled.LoadPath.Id != preview.PathPair.LoadId ||
                bundled.BundleMode != preview.Packing)
            {
                throw new IOException("Addressables 未应用所选的分组策略。");
            }
            EditorUtility.SetDirty(bundled);
            Save(bundled, preview.Paths[2]);
            Save(group, groupPath);
            save.ThrowIfRejected();
            return group;

            void VerifySaveScope()
            {
                var touched = created.Select(asset => asset.Path).Append(preview.Paths[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var other = FindDirtyAssets().Select(asset => asset.Path)
                    .Where(path => !touched.Contains(path)).ToArray();
                if (other.Length != 0)
                {
                    throw new IOException("创建期间出现其他待保存资产，已停止创建。请自行保存后重新检查。\n" + string.Join("\n", other));
                }
                save.ThrowIfRejected();
            }
        }

        private static void AddCreated(Object asset, string path, List<CreatedAsset> created)
        {
            if (!IsMainAssetAt(path, asset) || AssetDatabase.GetAssetPath(asset) != path)
            {
                throw new IOException("无法确认新增资产的创建结果与磁盘位置：" + path);
            }
            string guid = AssetDatabase.AssetPathToGUID(path);
            if (string.IsNullOrEmpty(guid))
            {
                throw new IOException("无法确认新增资产的 GUID：" + path);
            }
            created.Add(new CreatedAsset(path, guid, isFolder: false));
        }

        private static void Save(Object asset, string path)
        {
            AssetDatabase.SaveAssetIfDirty(asset);
            if (EditorUtility.IsDirty(asset))
            {
                throw new IOException("无法确认资产已写入磁盘：" + path);
            }
        }

        private static void Delete(Preview preview)
        {
            var settings = preview.Settings;
            var group = preview.Group;
            settings.RemoveGroup(group);
            if (settings.groups.Contains(group) || preview.Paths.Skip(1).Any(path =>
                    File.Exists(Physical(path)) || File.Exists(Physical(path) + ".meta")))
            {
                throw new IOException("官方 Addressables 未完整删除确认列表中的 Group 或 Schema 文件。");
            }
            PreserveSharedBundle(preview);
        }

        private static void Recover(Preview preview, Backup[] backups, LiveState liveState, List<CreatedAsset> created, Exception failure)
        {
            var errors = new List<string>();
            // 先移除本次创建的文件再移除父目录。路径被复用或目录新增内容时保留现场，不能按名称强行删除。
            foreach (var item in created.AsEnumerable().Reverse())
            {
                try
                {
                    string path = item.Path;
                    if (AssetDatabase.AssetPathToGUID(path) != item.Guid ||
                        item.IsFolder && Directory.EnumerateFileSystemEntries(Physical(path)).Any() ||
                        !AssetDatabase.DeleteAsset(path))
                    {
                        errors.Add(path);
                    }
                }
                catch (Exception)
                {
                    errors.Add(item.Path);
                }
            }

            foreach (var item in backups.Reverse())
            {
                try
                {
                    item.Restore();
                }
                catch (Exception)
                {
                    errors.Add(item.Path);
                }
            }

            // 所有磁盘文件恢复后才能重建对象引用，否则内存登记可能指向已经缺失的资产。
            if (errors.Count == 0)
            {
                try
                {
                    liveState.Restore();
                }
                catch (Exception error)
                {
                    errors.Add(preview.Paths[0] + "（内存状态：" + error.Message + "）");
                }
            }

            if (preview.Kind == Operation.Create)
            {
                foreach (var path in preview.AffectedPaths.Skip(1))
                {
                    if (IsOccupied(path) && !errors.Contains(path))
                    {
                        errors.Add(path);
                    }
                }
            }

            if (errors.Count != 0)
            {
                throw new IOException("操作失败且以下文件无法完整恢复，请核对磁盘与版本控制。\n" + string.Join("\n", errors), failure);
            }
        }

        private static string Physical(string path) => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Application.dataPath), path));

        private sealed class CreatedAsset
        {
            internal readonly string Path;
            internal readonly string Guid;
            internal readonly bool IsFolder;

            internal CreatedAsset(string path, string guid, bool isFolder)
            {
                Path = path;
                Guid = guid;
                IsFolder = isFolder;
            }
        }

        private sealed class LiveState
        {
            private readonly string _settingsPath;
            private readonly (AddressableAssetGroup Value, string Path)[] _groups;
            private readonly string _changedGroupPath;
            private readonly string[] _schemas;
            private readonly string[] _schemaNames;
            private readonly string _groupName;
            private readonly string _defaultGroupId;
#if YL_ADDRESSABLES_5
            private readonly int _sharedBundleGroupIndex;
#endif

            internal LiveState(Preview preview)
            {
                var settings = preview.Settings;
                _settingsPath = preview.Paths[0];
                _groups = settings.groups.Select(group => (group, group ? AssetDatabase.GetAssetPath(group) : null)).ToArray();
                using var data = new SerializedObject(settings);
                _defaultGroupId = data.FindProperty("m_DefaultGroup")?.stringValue ??
                    throw new NotSupportedException("当前 Addressables 版本缺少默认分组字段。");
#if YL_ADDRESSABLES_5
                _sharedBundleGroupIndex = settings.SharedBundleSettingsCustomGroupIndex;
#endif
                if (preview.Kind is Operation.Delete or Operation.Rename)
                {
                    _changedGroupPath = preview.Paths[1];
                    _schemas = preview.Group.Schemas.Select(AssetDatabase.GetAssetPath).ToArray();
                }
                if (preview.Kind == Operation.Rename)
                {
                    _groupName = preview.OriginalName;
                    _schemaNames = preview.Group.Schemas.Select(schema => schema.name).ToArray();
                }
            }

            internal void Restore(bool preserveSettings = false)
            {
                // 强制导入可能保留已被修改的 ScriptableObject，需重新绑定引用并清理查询缓存。
                var settings = AssetDatabase.LoadAssetAtPath<AddressableAssetSettings>(_settingsPath);
                if (!preserveSettings)
                {
                    if (!settings)
                    {
                        throw new IOException("无法重新加载已恢复的资产：" + _settingsPath);
                    }
                    var groups = _groups.Select(group => string.IsNullOrEmpty(group.Path) ? group.Value :
                        LoadRestored<AddressableAssetGroup>(group.Path)).ToArray();
                    settings.groups.Clear();
                    settings.groups.AddRange(groups);
                    RestoreReference(settings, "m_DefaultGroup", _defaultGroupId);
#if YL_ADDRESSABLES_5
                    settings.SharedBundleSettingsCustomGroupIndex = _sharedBundleGroupIndex;
#endif
                }
                if (_changedGroupPath != null)
                {
                    var group = LoadRestored<AddressableAssetGroup>(_changedGroupPath);
                    var schemas = _schemas.Select(LoadRestored<AddressableAssetGroupSchema>).ToArray();
                    if (!preserveSettings)
                    {
                        RestoreReference(group, "m_Settings", settings);
                    }
                    if (_groupName != null)
                    {
                        RestoreReference(group, "m_GroupName", _groupName);
                        group.name = _groupName;
                    }
                    group.Schemas.Clear();
                    group.Schemas.AddRange(schemas);
                    for (int index = 0; index < schemas.Length; ++index)
                    {
                        var schema = schemas[index];
                        RestoreReference(schema, "m_Group", group);
                        if (_schemaNames != null)
                        {
                            schema.name = _schemaNames[index];
                        }
                        EditorUtility.ClearDirty(schema);
                    }
                    if (!preserveSettings || ResourceGroupPolicyEdits.ReadGroupSettings(group))
                    {
                        group.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, null, postEvent: false);
                    }
                    EditorUtility.ClearDirty(group);
                }
                if (settings)
                {
                    settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, null,
                        postEvent: false, settingsModified: !preserveSettings);
                    ResourceGroupsWindowRefresh.ClearLookup(settings);
                    if (!preserveSettings)
                    {
                        EditorUtility.ClearDirty(settings);
                    }
                    ResourceGroupsWindowRefresh.Refresh(settings);
                }
            }

            private static T LoadRestored<T>(string path) where T : Object
            {
                var asset = AssetDatabase.LoadAssetAtPath<T>(path);
                return asset ? asset : throw new IOException("无法重新加载已恢复的资产：" + path);
            }

            private static void RestoreReference(Object owner, string property, object value)
            {
                using var data = new SerializedObject(owner);
                var field = data.FindProperty(property) ?? throw new IOException("无法恢复字段：" + property);
                if (value is string text)
                {
                    field.stringValue = text;
                }
                else
                {
                    field.objectReferenceValue = (Object)value;
                }
                data.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        private sealed class Backup
        {
            internal string Path
            {
                get;
            }
            private readonly string _guid;
            private readonly byte[] _data;
            private readonly byte[] _meta;

            internal Backup(string path)
            {
                Path = path;
                var fullPath = Physical(path);
                _guid = AssetDatabase.AssetPathToGUID(path);
                _data = File.ReadAllBytes(fullPath);
                _meta = File.ReadAllBytes(fullPath + ".meta");
            }

            internal void Restore()
            {
                var fullPath = Physical(Path);
                var currentGuid = AssetDatabase.AssetPathToGUID(Path);
                if (File.Exists(fullPath) && currentGuid != _guid ||
                    File.Exists(fullPath + ".meta") && !File.ReadAllBytes(fullPath + ".meta").SequenceEqual(_meta))
                {
                    throw new IOException("文件身份已变化：" + Path);
                }

                if (!File.Exists(fullPath) || !File.ReadAllBytes(fullPath).SequenceEqual(_data))
                {
                    File.WriteAllBytes(fullPath, _data);
                }
                if (!File.Exists(fullPath + ".meta"))
                {
                    File.WriteAllBytes(fullPath + ".meta", _meta);
                }
                // 磁盘内容相同时仍需重新导入，以恢复可能已被 SDK 修改的内存对象。
                AssetDatabase.ImportAsset(Path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                Verify();
            }

            internal bool MatchesMetaAt(string path) => File.Exists(Physical(path) + ".meta") &&
                File.ReadAllBytes(Physical(path) + ".meta").SequenceEqual(_meta);

            internal bool MatchesDataAt(string path) => File.Exists(Physical(path)) &&
                File.ReadAllBytes(Physical(path)).SequenceEqual(_data);

            internal void Verify()
            {
                if (AssetDatabase.GUIDToAssetPath(_guid) != Path ||
                    !MatchesDataAt(Path) || !MatchesMetaAt(Path))
                {
                    throw new IOException("无法确认资产的原始身份与内容：" + Path);
                }
            }
        }

        // 官方导入回调会把同名检查未命中的 Group 加入订阅的 Settings，原默认 Settings 也可能仍订阅。
        // 只过滤本次操作的路径，保留其他资产和第三方回调的原有顺序。
        internal sealed class AssetImports : IDisposable
        {
            private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            private static readonly Type[] _callbackParameters =
                { typeof(string[]), typeof(string[]), typeof(string[]), typeof(string[]) };
            private static readonly Type _processor = typeof(AddressableAssetSettings).Assembly
                .GetType("UnityEditor.AddressableAssets.Settings.AddressablesAssetPostProcessor");
            private static readonly PropertyInfo _handler = _processor?.GetProperty("OnPostProcess", BindingFlags.Public | BindingFlags.Static);
            private static readonly FieldInfo _callbacks = _handler?.PropertyType.GetField("m_SortedInvocationList", InstanceMembers);
            private static readonly FieldInfo _invoking = _handler?.PropertyType.GetField("m_IsInvoking", InstanceMembers);
            private static readonly FieldInfo _queue = _handler?.PropertyType.GetField("m_RegisterQueue", InstanceMembers);
            private static readonly MethodInfo _processSettings = typeof(AddressableAssetSettings).GetMethod(
                "OnPostprocessAllAssets", InstanceMembers, null, _callbackParameters, null);
            private static readonly Type _callbackType = FindCallbackType();
            private static readonly Type _queueEntryType = _callbackType == null ? null
                : typeof(ValueTuple<,>).MakeGenericType(typeof(int), _callbackType);
            private static readonly FieldInfo _queueOrder = _queueEntryType?.GetField("Item1");
            private static readonly FieldInfo _queueCallback = _queueEntryType?.GetField("Item2");
            private static readonly bool _hasSupportedLayout = HasSupportedLayout();

            private readonly AddressableAssetSettings _owner;
            private readonly bool _includeOwner;
            private readonly IDictionary _registered;
            private readonly IList _queued;
            private readonly HashSet<string> _paths;
            private readonly Dictionary<Delegate, Delegate> _wrappers = new();

            internal static ImportStatus GetStatus() => ReadState(out _, out _);

            internal static string DescribeProblem(ImportStatus status) => status switch
            {
                ImportStatus.Ready => null,
                ImportStatus.Busy => "Addressables 的导入回调正在执行，请稍后重新检查。",
                _ => "当前 Addressables 的内部导入回调结构不受支持，请改用官方工具。"
            };

            internal AssetImports(AddressableAssetSettings owner, IEnumerable<string> paths, bool includeOwner = false)
            {
                var status = ReadState(out _registered, out _queued);
                if (status != ImportStatus.Ready)
                {
                    throw new InvalidOperationException(DescribeProblem(status));
                }
                _owner = owner;
                _includeOwner = includeOwner;
                _paths = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
                try
                {
                    Rewrite(Wrap);
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            private static Type FindCallbackType()
            {
                if (_callbacks == null)
                {
                    return null;
                }

                return _callbacks.FieldType.GetInterfaces().Append(_callbacks.FieldType)
                    .Where(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IDictionary<,>))
                    .Select(type => type.GetGenericArguments())
                    .Where(args => args[0] == typeof(int) && args[1].IsSubclassOf(typeof(MulticastDelegate)))
                    .Select(args => args[1]).FirstOrDefault();
            }

            private static bool HasSupportedLayout()
            {
                // 核对可改写的有序回调列表、注册队列和官方委托签名。
                return _handler?.GetMethod is { IsStatic: true } && _handler.GetIndexParameters().Length == 0 &&
                    _invoking?.FieldType == typeof(bool) && _processSettings?.ReturnType == typeof(void) &&
                    _callbackType?.GetMethod("Invoke", _callbackParameters)?.ReturnType == typeof(void) &&
                    _queue != null && _queueEntryType != null &&
                    typeof(IList<>).MakeGenericType(_queueEntryType).IsAssignableFrom(_queue.FieldType);
            }

            private static ImportStatus ReadState(out IDictionary registered, out IList queued)
            {
                registered = null;
                queued = null;
                if (!_hasSupportedLayout || _handler.GetValue(null) is not object handler)
                {
                    return ImportStatus.Unsupported;
                }

                registered = _callbacks.GetValue(handler) as IDictionary;
                queued = _queue.GetValue(handler) as IList;
                if (registered is not { IsReadOnly: false } || queued is not { IsReadOnly: false })
                {
                    return ImportStatus.Unsupported;
                }
                if ((bool)_invoking.GetValue(handler))
                {
                    return ImportStatus.Busy;
                }

                return registered.Values.Cast<object>().All(IsExpectedCallback) &&
                    queued.Cast<object>().All(entry => entry?.GetType() == _queueEntryType &&
                        IsExpectedCallback(_queueCallback.GetValue(entry)))
                    ? ImportStatus.Ready : ImportStatus.Unsupported;
            }

            private static bool IsExpectedCallback(object callback) => callback?.GetType() == _callbackType;

            private Delegate Wrap(Delegate original)
            {
                if (original.Target is not AddressableAssetSettings settings || !_includeOwner && settings == _owner ||
                    !original.Method.Equals(_processSettings))
                {
                    return original;
                }
                foreach (var existing in _wrappers)
                {
                    if (existing.Value == original)
                    {
                        return existing.Key;
                    }
                }

                var invoke = (Action<string[], string[], string[], string[]>)original.Method.CreateDelegate(
                    typeof(Action<string[], string[], string[], string[]>), original.Target);
                Action<string[], string[], string[], string[]> filter = Filter;
                var wrapper = filter.Method.CreateDelegate(original.GetType(), filter.Target);
                _wrappers.Add(wrapper, original);
                return wrapper;

                void Filter(string[] imports, string[] deletes, string[] moves, string[] previous)
                {
                    var imported = imports.Where(path => !_paths.Contains(path)).ToArray();
                    var deleted = deletes.Where(path => !_paths.Contains(path)).ToArray();
                    // 新旧路径按下标配对，任一端属于本次操作都要整对过滤，避免向 SDK 传递错配的移动记录。
                    var keptMoves = Enumerable.Range(0, moves.Length)
                        .Where(index => !_paths.Contains(moves[index]) && !_paths.Contains(previous[index])).ToArray();
                    if (imported.Length != 0 || deleted.Length != 0 || keptMoves.Length != 0)
                    {
                        invoke(imported, deleted, keptMoves.Select(index => moves[index]).ToArray(),
                            keptMoves.Select(index => previous[index]).ToArray());
                    }
                }
            }

            private void Rewrite(Func<Delegate, Delegate> transform)
            {
                foreach (object key in _registered.Keys.Cast<object>().ToArray())
                {
                    var callbacks = (Delegate)_registered[key];
                    var original = callbacks.GetInvocationList();
                    var changed = original.Select(transform).ToArray();
                    if (!original.SequenceEqual(changed))
                    {
                        _registered[key] = Delegate.Combine(changed);
                    }
                }

                // 尚未生效的注册可能在操作期间进入正式列表。安装和解除包装时都要检查两处，保留原调用顺序。
                for (int index = 0; index < _queued.Count; ++index)
                {
                    object entry = _queued[index];
                    var order = _queueOrder.GetValue(entry);
                    var original = (Delegate)_queueCallback.GetValue(entry);
                    var changed = transform(original);
                    if (changed != original)
                    {
                        _queued[index] = Activator.CreateInstance(_queueEntryType, order, changed);
                    }
                }
            }

            public void Dispose() => Rewrite(callback => _wrappers.TryGetValue(callback, out var original) ? original : callback);
        }

        // 导入回调可能在 AddSchema 全局保存前修改无关资产，确认操作期间只放行已列出的路径。
        internal sealed class SaveScope : AssetModificationProcessor, IDisposable
        {
            private static SaveScope _active;
            private readonly HashSet<string> _paths;
            private readonly HashSet<string> _rejected = new(StringComparer.OrdinalIgnoreCase);
            internal IReadOnlyCollection<string> RejectedPaths => _rejected;

            internal SaveScope(IEnumerable<string> paths)
            {
                _paths = new HashSet<string>(paths.SelectMany(path => new[] { path, path + ".meta" }), StringComparer.OrdinalIgnoreCase);
                _active = this;
            }

            internal void AllowOnlyFile(string path)
            {
                _paths.Clear();
                _paths.Add(path);
                _paths.Add(path + ".meta");
            }

            internal void BlockAll() => _paths.Clear();

            private static string[] OnWillSaveAssets(string[] paths)
            {
                var scope = _active;
                if (scope == null)
                {
                    return paths;
                }
                foreach (var path in paths)
                {
                    if (!scope._paths.Contains(path) && ResourceGroupLifecycleEdits.IsProjectSavePath(path))
                    {
                        scope._rejected.Add(path);
                    }
                }
                return paths.Where(scope._paths.Contains).ToArray();
            }

            internal void ThrowIfRejected()
            {
                if (_rejected.Count != 0)
                {
                    throw new IOException("已阻止同时保存其他资产，请自行处理后重新检查。\n" + string.Join("\n", _rejected));
                }
            }

            public void Dispose() => _active = null;
        }
    }
}
