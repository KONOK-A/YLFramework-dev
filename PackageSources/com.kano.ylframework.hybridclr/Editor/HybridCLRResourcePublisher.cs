using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using YLFramework.Editor.Resource;
using YLFramework.Resource;

namespace YLFramework.Integrations.HybridCLR.Editor
{
    /// <summary>验证并登记 Addressables 载荷，将资源交付委托给正式构建入口。</summary>
    internal static class HybridCLRResourcePublisher
    {
        // 登记真实源 GUID 与规范 key，再执行正式官方完整构建或基于冻结内容状态的更新。
        internal static void PublishResources(HybridCLRBuildReport report, HybridCLRBuildProfile profile, CancellationToken cancellation,
            HybridCLRBuildBaseline baseline = null, string workspace = null)
        {
            cancellation.ThrowIfCancellationRequested();
            RegisterResourceEntries(profile, report.Manifest);
            SaveAddressables(profile);
            if (baseline == null)
            {
                if (string.IsNullOrEmpty(workspace))
                {
                    throw new ArgumentException("必须使用新的基座构建工作目录。", nameof(workspace));
                }
                report.ResourceBuild = ResourceEditorOperations.BuildContent(profile.addressableSettings,
                    Path.Combine(workspace, "addressables_content_state.bin"), cancellation);
            }
            else
            {
                report.ResourceBuild = ResourceEditorOperations.BuildContentUpdate(profile.addressableSettings,
                    HybridCLRBuildBaseline.Child(baseline.Root, HybridCLRBuildBaseline.ContentStateFile), cancellation);
            }
        }

        internal static void ValidateResourceInputs(HybridCLRBuildProfile profile)
        {
            if (!profile || profile.schemaVersion != 2)
            {
                throw new InvalidDataException("需要格式版本为 2 的 Addressables HybridCLR 配置。请创建新配置以构建原生基座。");
            }
            if (!profile.addressableSettings || !profile.codeGroup || profile.codeGroup.Settings != profile.addressableSettings ||
                !profile.addressableSettings.groups.Contains(profile.codeGroup) || profile.codeGroup.ReadOnly)
            {
                throw new InvalidDataException("请选择现有的官方 Addressables 设置及其所属的可写代码分组。");
            }
            _ = new ResourceAddress(profile.projectId, HybridCLRManifest.ManifestPath);
            _ = new ResourceAddress(profile.appContentCompatibilityId, "compatibility");
            var bundle = profile.codeGroup.GetSchema<BundledAssetGroupSchema>();
            var update = profile.codeGroup.GetSchema<ContentUpdateGroupSchema>();
            var localLoadPath = new ProfileValueReference();
            localLoadPath.SetVariableByName(profile.addressableSettings, AddressableAssetSettings.kLocalLoadPath);
#if YL_ADDRESSABLES_5
            var includesCode = profile.codeGroup.IncludeInBuild && bundle && bundle.IsEnabled && update && update.IsEnabled;
#else
            var includesCode = bundle && bundle.IncludeInBuild && update;
#endif
            if (!includesCode || !bundle.IncludeAddressInCatalog || update.StaticContent ||
                !profile.addressableSettings.BuildRemoteCatalog ||
                bundle.LoadPath.Id == localLoadPath.Id)
            {
                throw new InvalidDataException(
                    "代码分组须参与构建并启用 Content Packing & Loading 和 Content Update Restriction。" +
                    "请开启 Included in Catalog 下的 Addresses（Addressables 1.x 中为 Include Addresses in Catalog），" +
                    "关闭 Prevent Updates，在 Build & Load Paths 中使用非本地 Load Path，" +
                    "并在 Addressables Settings 中开启 Build Remote Catalog。");
            }
        }

        // 整批验证文件、GUID、key 和现有登记后才开始写官方 Entries，不覆盖别人的地址或分组。
        internal static void RegisterResourceEntries(HybridCLRBuildProfile profile, HybridCLRManifest manifest)
        {
            ValidateResourceInputs(profile);
            if (manifest == null)
            {
                throw new ArgumentNullException(nameof(manifest));
            }
            manifest.Validate(profile.projectId, profile.appContentCompatibilityId, Application.unityVersion, profile.development);
            var root = profile.generatedAssetDirectory.TrimEnd('/') + "/";
            var paths = manifest.HotUpdateAssemblies.Concat(manifest.AotMetadata).Select(payload => payload.Address)
                .Append(HybridCLRManifest.ManifestPath).ToArray();
            var all = new List<AddressableAssetEntry>();
            profile.addressableSettings.GetAllAssets(all, false);
#if YL_ADDRESSABLES_5
            var bundle = profile.codeGroup.GetSchema<BundledAssetGroupSchema>();
#endif
            var inputs = new List<(string Guid, string Key)>();
            foreach (var relative in paths)
            {
                var path = root + relative;
                HybridCLRBuildBaseline.RejectLinks(path);
                var guid = AssetDatabase.AssetPathToGUID(path);
                if (string.IsNullOrEmpty(guid) || !File.Exists(path) || !AssetDatabase.LoadAssetAtPath<TextAsset>(path))
                {
                    throw new InvalidDataException("生成的代码必须能解析为实际 TextAsset 和源资产 GUID：" + path);
                }
                var key = HybridCLRManifest.ResourceKey(profile.projectId, relative);
                if (all.Any(entry => (entry.address == key || entry.guid == key) && entry.guid != guid || entry.labels.Contains(key)) ||
                    all.Any(entry => entry.guid == guid && (entry.address != key || entry.parentGroup != profile.codeGroup || entry.ReadOnly)))
                {
                    throw new InvalidDataException("Addressables 官方条目与生成资源的规范源或键冲突：" + key);
                }
#if YL_ADDRESSABLES_5
                var existing = profile.addressableSettings.FindAssetEntry(guid);
                if (existing != null)
                {
                    existing.GetCatalogFolderKey(bundle.IncludeFolderKeysInCatalog, bundle.IncludeAddressesForFolderChildren,
                        out var includesAddress);
                    if (!includesAddress)
                    {
                        throw new InvalidDataException("Addressables 文件夹策略屏蔽了规范代码地址：" + key);
                    }
                }
#endif
                inputs.Add((guid, key));
            }
            foreach (var payload in manifest.HotUpdateAssemblies.Concat(manifest.AotMetadata))
            {
                HybridCLRManifest.ValidatePayload(payload, File.ReadAllBytes(root + payload.Address));
            }
            var descriptor = HybridCLRManifest.Parse(File.ReadAllText(root + HybridCLRManifest.ManifestPath));
            if (descriptor.CodePackageId != manifest.CodePackageId)
            {
                throw new InvalidDataException("生成的清单文件与已校验的代码包不匹配。");
            }
            if (all.Any(entry => entry.AssetPath.StartsWith(root, StringComparison.Ordinal) &&
                !inputs.Any(input => input.Guid == entry.guid)) || all.Any(entry => entry.IsFolder &&
                root.StartsWith(entry.AssetPath.TrimEnd('/') + "/", StringComparison.Ordinal)))
            {
                throw new InvalidDataException("官方条目包含未声明的生成文件或隐式代码目录。请仅使用明确的生成条目。");
            }
            Undo.RecordObjects(new UnityEngine.Object[] { profile.addressableSettings, profile.codeGroup }, "登记 HybridCLR 的 Addressables 条目");
            foreach (var input in inputs)
            {
                if (profile.addressableSettings.FindAssetEntry(input.Guid) == null)
                {
                    profile.addressableSettings.CreateOrMoveEntry(input.Guid, profile.codeGroup).SetAddress(input.Key);
                }
            }
        }

        private static void SaveAddressables(HybridCLRBuildProfile profile)
        {
            AssetDatabase.SaveAssetIfDirty(profile.codeGroup);
            AssetDatabase.SaveAssetIfDirty(profile.addressableSettings);
        }
    }
}
