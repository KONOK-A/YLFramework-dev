using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using Group = UnityEditor.AddressableAssets.Settings.AddressableAssetGroup;
using Policy = YLFramework.Editor.Resource.ResourceGroupPolicyEdits.Draft;

namespace YLFramework.Editor.Resource
{
    internal sealed partial class ResourceBuildAnalysis
    {
        private const string Rebuild = "报告已过期，请重新构建后再提取。";
        private readonly Dictionary<Duplicate, string> _issues = new();
        private readonly Dictionary<string, Hash128> _sourceHashes = new(StringComparer.Ordinal);
        private AddressableAssetSettings _owner;
        private string _readOnlyReason;

        internal string ExtractionIssue(Duplicate item)
        {
            if (!IsLinked)
            {
                return "手动打开的报告仅供查看。请从本次构建回执进入。";
            }
            if (!_owner || _readOnlyReason != null)
            {
                return _readOnlyReason ?? Rebuild;
            }
            return _issues.TryGetValue(item, out var reason) ? reason : "所选资源不属于当前报告。";
        }

        // 关联时保存证据，不能等到第一次查看或提取时才记录已经变化的 Prefab。
        private void RememberSources(AddressableAssetSettings settings)
        {
            _owner = settings;
            var candidates = Duplicates.Where(item => item.HasReliableSource).ToArray();
            if (candidates.Length == 0)
            {
                foreach (var item in Duplicates)
                {
                    _issues[item] = item.SourceIssue;
                }
                return;
            }

            _baseline = new BuildContext(settings);
            var entries = ResourceEntryEdits.Capture(settings, candidates.Select(item => item.Guid))
                .Selection.ToDictionary(entry => entry.Guid, StringComparer.Ordinal);
            var groups = settings.groups.Where(group => group)
                .ToLookup(group => ResourceAddressablesAuthoring.ReadGroupIdentity(group).Guid, StringComparer.Ordinal);
            var policies = new Dictionary<Group, string>();
            var settingsFolder = ResourceEntryEdits.ReadDefaultSettingsFolder();
            foreach (var item in Duplicates)
            {
                _issues[item] = item.SourceIssue ?? CheckSource(item);
            }

            string CheckSource(Duplicate item)
            {
                var entry = entries[item.Guid];
                if (entry.Group || entry.ImplicitSource != null)
                {
                    return "已有显式登记或继承自文件夹，请在资源编排中核对原归属。";
                }
                if (entry.Path != item.Path || !ResourceEntryEdits.CanRegister(item.Path, null, settingsFolder) ||
                    !Remember(item.Guid, item.Path))
                {
                    return "源文件已变化或无法登记，请核对并重新构建。";
                }
                var importer = AssetImporter.GetAtPath(item.Path);
                if (item.Objects.Count != 1 || importer is ModelImporter ||
                    importer is TextureImporter texture &&
                    texture.textureType == TextureImporterType.Sprite ||
                    item.Path.EndsWith(".spriteatlas", StringComparison.OrdinalIgnoreCase) ||
                    item.Path.EndsWith(".spriteatlasv2", StringComparison.OrdinalIgnoreCase))
                {
                    return "涉及子对象、模型、Sprite 或图集。请在资源编排中核对整个主资产的影响。";
                }
                if (!IsStandalone(item))
                {
                    return "重复对象是子资产或与其他对象共用文件，请核对整个主资产的影响。";
                }
                foreach (var bundle in item.Bundles)
                {
                    var owners = groups[bundle.Data.Group?.Guid];
                    if (owners.Count() != 1 || bundle.Location == "未知")
                    {
                        return "无法确认来源分组或交付位置，仅可分析。";
                    }

                    var source = owners.First();
                    if (!policies.TryGetValue(source, out var reason))
                    {
                        reason = GroupIssue(source, out _);
                        policies.Add(source, reason);
                    }
                    if (reason != null)
                    {
                        return $"来源组 {bundle.GroupName} · {reason}";
                    }
                    foreach (var reference in item.Sources(bundle))
                    {
                        if (!Remember(reference.Guid, reference.AssetPath))
                        {
                            return "无法核对关联资产，请重新构建。";
                        }
                    }
                }
                return null;
            }

            bool Remember(string guid, string path)
            {
                if (AssetDatabase.GUIDToAssetPath(guid) != path)
                {
                    return false;
                }
                if (!_sourceHashes.ContainsKey(path))
                {
                    _sourceHashes.Add(path, AssetDatabase.GetAssetDependencyHash(path));
                }
                return _sourceHashes[path].isValid;
            }
        }

        private static bool IsStandalone(Duplicate item)
        {
            var asset = AssetDatabase.LoadMainAssetAtPath(item.Path);
            return asset && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long localId) &&
                guid == item.Guid && localId == item.Objects[0].LocalId &&
                !AssetDatabase.LoadAllAssetsAtPath(item.Path).Any(other => other && AssetDatabase.IsSubAsset(other));
        }

        internal string ReadOnlyReason => _readOnlyReason;

        internal void Invalidate()
        {
            _readOnlyReason ??= Rebuild;
        }

        internal void CheckContext(AddressableAssetSettings settings)
        {
            if (IsLinked && _readOnlyReason == null && (!ResourceBuildLayoutReader.IsUnchanged(ReportPath, Digest) ||
                (_baseline != null && (settings != _owner || !_baseline.Matches()))))
            {
                Invalidate();
            }
        }

        internal static string GroupIssue(Group group, out Policy policy)
        {
            policy = null;
            if (!group || !ResourceAddressablesAuthoring.GetIncludedBundleSchema(group))
            {
                return "分组未参与构建或未启用打包规则。";
            }
            try
            {
                policy = new Policy(group);
                if (policy.ContainsCustomPath)
                {
                    return "使用自定义路径，请在原交付流程中核对。";
                }
                var paths = policy.PackingPaths();
                bool remote = policy.Path == ResourceGroupPolicyEdits.PathTemplate.Remote;
                if (remote && (!Uri.TryCreate(paths.Load, UriKind.Absolute, out var uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
                {
                    return "请先在 Profile 设置可用的远端加载路径。";
                }
                if (!remote && !paths.Load.StartsWith("{UnityEngine.AddressableAssets.Addressables.RuntimePath}",
                    StringComparison.Ordinal))
                {
                    return "本地加载路径不是标准的内置路径，请核对交付位置。";
                }
                return null;
            }
            catch (InvalidOperationException)
            {
                return "包含特殊规则或自定义 Provider，无法确认交付保护，请在原工具中管理。";
            }
        }

        internal Extraction PrepareExtraction(AddressableAssetSettings settings, IEnumerable<Duplicate> selected)
        {
            if (!settings || settings != _owner || _baseline == null || _readOnlyReason != null)
            {
                throw new InvalidOperationException(_readOnlyReason ?? "该报告仅可查看，请重新构建。");
            }
            var items = selected.Distinct().OrderBy(item => item.Path, StringComparer.Ordinal).ToArray();
            if (items.Length == 0)
            {
                throw new InvalidOperationException("请先勾选要提取的普通主资产。");
            }
            foreach (var item in items)
            {
                var issue = ExtractionIssue(item);
                if (issue != null)
                {
                    throw new InvalidOperationException(issue);
                }
            }
            return new Extraction(this, items);
        }

        internal sealed class Extraction
        {
            private readonly ResourceBuildAnalysis _report;
            private readonly AddressableAssetSettings _settings;
            private readonly ResourceEntryEdits.Draft _draft;
            private BuildContext _context;
            private ResourceEntryEdits.Edit _edit;
            private ResourceEntryEdits.Preview _confirmed;
            private ResourceGroupLifecycleEdits.Preview _creating;
            private bool _isClosed;

            internal IReadOnlyList<Duplicate> Items
            {
                get;
            }

            internal string RemoteWarning
            {
                get; private set;
            }

            internal Extraction(ResourceBuildAnalysis report, Duplicate[] items)
            {
                _report = report;
                _settings = report._owner;
                _context = report._baseline;
                Items = items;
                _draft = ResourceEntryEdits.Capture(_settings, items.Select(item => item.Guid));
                if (_draft.Selection.Any(item => item.Group || item.ImplicitSource != null))
                {
                    throw new InvalidOperationException("有资产已登记或继承自文件夹，请重新构建后再提取。");
                }
                Verify();
            }

            internal ResourceEntryEdits.Preview Review(Group target,
                IReadOnlyDictionary<string, string> addresses = null)
            {
                _confirmed = null;
                RemoteWarning = null;
                var policy = ValidateTarget(target);
                if (policy.Path == ResourceGroupPolicyEdits.PathTemplate.Remote)
                {
                    var local = Items.SelectMany(item => item.Bundles).Where(bundle => bundle.Location == "本地")
                        .Select(bundle => bundle.GroupName).Distinct().ToArray();
                    if (local.Length > 0)
                    {
                        RemoteWarning = $"本地组 {string.Join("、", local)} 可能需要联网才能加载。需要离线使用时请选择本地组。";
                    }
                }

                _edit = new ResourceEntryEdits.Edit
                {
                    TargetGroup = target,
                    Addresses = addresses == null ? null : new Dictionary<string, string>(addresses, StringComparer.Ordinal),
                    SkipRegistered = true,
                    PreviewPacking = true
                };
                var preview = _draft.Preview(_edit);
                if (preview.Errors.Count == 0 && preview.Rows.Count == Items.Count && preview.HasChanges)
                {
                    _confirmed = preview;
                }
                return preview;
            }

            internal int Apply(bool allowRemote = false)
            {
                var preview = _confirmed;
                if (preview == null || _isClosed)
                {
                    throw new InvalidOperationException("请先核对本次登记预览。");
                }
                if (RemoteWarning != null && !allowRemote)
                {
                    throw new InvalidOperationException(RemoteWarning);
                }
                _confirmed = null;
                ValidateTarget(_edit.TargetGroup);
                Verify();
                int added = _draft.Apply(_edit, preview);
                _isClosed = true;
                _report._readOnlyReason = "已登记，请保存资源配置并重新构建。当前显示提取前的报告。";
                return added;
            }

            internal Policy ValidateTarget(Group target)
            {
                if (_isClosed || _report.ReadOnlyReason != null)
                {
                    throw new InvalidOperationException(_report.ReadOnlyReason ?? Rebuild);
                }
                if (!ResourceGroupLifecycleEdits.CanManage(_settings, target))
                {
                    throw new InvalidOperationException("请选择当前设置中的可写普通分组。");
                }
                var reason = GroupIssue(target, out var policy);
                if (reason != null || policy.IsReadOnly)
                {
                    throw new InvalidOperationException(reason ?? "目标分组或打包规则为只读。");
                }
                var path = AssetDatabase.GetAssetPath(target);
                ResourceConfigurationSave.ValidateFile(_settings, path);
                ResourceConfigurationSave.EnsureWritable(path, save: false);
                return policy;
            }

            internal void BeforeCreate(ResourceGroupLifecycleEdits.Preview preview)
            {
                _confirmed = null;
                Verify();
                _creating = preview;
            }

            internal void AfterCreate(Group group)
            {
                var expected = _creating;
                _creating = null;
                // 新组是否符合确认与该组路径是否可用是两件事。交付条件交给返回后的登记预览。
                if (expected == null || !_settings || !group || !_settings.groups.Contains(group) ||
                    group != expected.CreatedGroup.Asset || ResourceGroupPolicyEdits.GroupHash(group) != expected.CreatedGroup.Hash ||
                    ResourceAddressablesAuthoring.ReadGroupIdentity(group).Name != expected.Name ||
                    AssetDatabase.GetAssetPath(group) != expected.Paths[1] || group.entries.Count != 0)
                {
                    Expire();
                }
                Policy policy;
                try
                {
                    policy = new Policy(group);
                }
                catch (InvalidOperationException)
                {
                    _isClosed = true;
                    _report.Invalidate();
                    throw;
                }
                if (policy.Packing != expected.Packing || policy.Path != expected.Template ||
                    policy.IsReadOnly || !ResourceAddressablesAuthoring.GetIncludedBundleSchema(group))
                {
                    Expire();
                }
                Verify(group);
                _context = new BuildContext(_settings);
            }

            internal void VerifyContext() => VerifyContext(null);

            private void VerifyContext(Group added)
            {
                if (_isClosed || _report._readOnlyReason != null || !_context.Matches(added) ||
                    !ResourceBuildLayoutReader.IsUnchanged(_report.ReportPath, _report.Digest))
                {
                    Expire();
                }
            }

            private void Verify(Group added = null)
            {
                VerifyContext(added);
                var dependencies = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                foreach (var item in Items)
                {
                    if (!Current(item.Guid, item.Path))
                    {
                        Expire();
                    }
                    if (!IsStandalone(item))
                    {
                        Expire();
                    }
                    foreach (var source in item.Bundles.SelectMany(item.Sources))
                    {
                        if (!dependencies.TryGetValue(source.AssetPath, out var paths))
                        {
                            if (!Current(source.Guid, source.AssetPath))
                            {
                                Expire();
                            }
                            paths = AssetDatabase.GetDependencies(source.AssetPath, recursive: true)
                                .ToHashSet(StringComparer.Ordinal);
                            dependencies.Add(source.AssetPath, paths);
                        }
                        if (!paths.Contains(item.Path))
                        {
                            Expire();
                        }
                    }
                }

                bool Current(string guid, string path)
                {
                    if (AssetDatabase.GUIDToAssetPath(guid) != path ||
                        AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets) != guid ||
                        !_report._sourceHashes.TryGetValue(path, out var hash) ||
                        AssetDatabase.GetAssetDependencyHash(path) != hash)
                    {
                        return false;
                    }
                    // 导入哈希不反映未保存的组件编辑。只核对正在提取的对象及报告列出的引用方。
                    if (HasPendingEdits(path))
                    {
                        Expire("关联资产有未保存的修改，请先处理这些修改并重新构建。");
                    }
                    return true;
                }
            }

            private static bool HasPendingEdits(string path)
            {
                if (path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                {
                    var scene = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(path);
                    return scene.IsValid() && scene.isDirty;
                }
                var stage = UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage();
                if (stage != null && stage.assetPath == path && stage.scene.isDirty)
                {
                    return true;
                }
                return AssetDatabase.IsMainAssetAtPathLoaded(path) &&
                    AssetDatabase.LoadAllAssetsAtPath(path).Any(asset => asset && EditorUtility.IsDirty(asset));
            }

            private void Expire(string reason = Rebuild)
            {
                _isClosed = true;
                _report._readOnlyReason ??= reason;
                throw new InvalidOperationException(_report._readOnlyReason);
            }
        }

        private BuildContext _baseline;

        // 只在确有可提取来源时记录构建上下文。建组会重排官方组列表，按实际资产身份比较。
        private sealed class BuildContext
        {
            private readonly AddressableAssetSettings _settings;
            private readonly BuildTarget _target;
            private readonly string _settingsGuid;
            private readonly string _profile;
            private readonly Hash128 _hash;
            private readonly Hash128 _configuration;
            private readonly Dictionary<Group, Hash128> _groups;

            internal BuildContext(AddressableAssetSettings settings)
            {
                _settings = settings;
                _target = EditorUserBuildSettings.activeBuildTarget;
                _settingsGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(settings));
                _profile = ResourceGroupPolicyEdits.ReadActiveProfileId(settings);
                _hash = settings.currentHash;
                _configuration = ResourceGroupPolicyEdits.ConfigurationHash(settings);
                _groups = settings.groups.Where(group => group).ToDictionary(group => group, ResourceGroupPolicyEdits.GroupHash);
            }

            internal bool Matches(Group added = null)
            {
                if (!_settings || ResourcePlayModeScripts.ReadProjectDefaultGuid() != _settingsGuid || _target != EditorUserBuildSettings.activeBuildTarget ||
                    _profile != ResourceGroupPolicyEdits.ReadActiveProfileId(_settings) ||
                    AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(_settings)) != _settingsGuid ||
                    (!added && _settings.currentHash != _hash) || ResourceGroupPolicyEdits.ConfigurationHash(_settings) != _configuration ||
                    _settings.groups.Count != _groups.Count + (added ? 1 : 0))
                {
                    return false;
                }

                var present = new HashSet<Group>();
                foreach (var group in _settings.groups)
                {
                    if (!present.Add(group))
                    {
                        return false;
                    }
                    if (added && group == added)
                    {
                        if (_groups.ContainsKey(group) || group.entries.Count != 0)
                        {
                            return false;
                        }
                        continue;
                    }
                    if (!group || !_groups.TryGetValue(group, out var hash) || hash != ResourceGroupPolicyEdits.GroupHash(group))
                    {
                        return false;
                    }
                }
                return true;
            }
        }
    }
}
