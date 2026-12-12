using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.AddressableAssets;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;
using Settings = HybridCLR.Settings.HybridCLRSettings;
using SettingsUtil = HybridCLR.SettingsUtil;

namespace YLFramework.Integrations.HybridCLR.Editor
{
    /// <summary>计算构建输入和产物指纹，并验证配置与冻结基座的绑定关系。</summary>
    internal static class HybridCLRBuildFingerprint
    {
        internal static string AddressablesLinkFingerprint()
        {
            var path = Path.Combine(Addressables.BuildPath, "AddressablesLink", "link.xml");
            HybridCLRBuildBaseline.RejectLinks(path);
            if (Directory.Exists(path))
            {
                throw new InvalidDataException("Addressables 官方链接器路径指向目录。");
            }
            return File.Exists(path) ? HybridCLRManifest.Hash(File.ReadAllBytes(path)) : null;
        }

        internal static void RequireAddressablesLink(string expected)
        {
            if (expected == null || AddressablesLinkFingerprint() != expected)
            {
                throw new InvalidDataException("最终 Player 必须使用与准备 AOT 程序集时完全相同的 Addressables 官方链接器输入。");
            }
        }

        // 解析唯一直接基座拥有者，拒绝自引用、链式绑定及目录或构建身份不匹配。
        internal static HybridCLRBuildProfile ResolveBaseProfile(HybridCLRBuildProfile profile)
        {
            HybridCLRResourcePublisher.ValidateResourceInputs(profile);

            if (!profile.baseProfile)
            {
                return profile;
            }

            var owner = profile.baseProfile;
            if (owner == profile || owner.baseProfile)
            {
                throw new InvalidDataException("原生基座须直接绑定到另一份未绑定基座的所属配置。");
            }

            HybridCLRResourcePublisher.ValidateResourceInputs(owner);
            if (owner.development != profile.development || owner.target != profile.target ||
                owner.appContentCompatibilityId != profile.appContentCompatibilityId || owner.addressableSettings != profile.addressableSettings ||
                string.IsNullOrWhiteSpace(owner.baselineDirectory) || string.IsNullOrWhiteSpace(profile.baselineDirectory) ||
                !Path.GetFullPath(owner.baselineDirectory).TrimEnd('\\', '/').Equals(Path.GetFullPath(profile.baselineDirectory).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "当前配置的构建目标、Development Build、内容兼容性 ID、Addressables 设置和冻结基线目录必须与基座所属配置一致。");
            }

            HybridCLRPayloadStore.ProfileGuid(owner);
            return owner;
        }

        // 按直接拥有者验证冻结基线，同时保留当前项目自己的发布身份。
        internal static void ValidateBaselineBinding(HybridCLRBuildProfile profile, HybridCLRBuildBaseline baseline, string fingerprint)
        {
            var owner = ResolveBaseProfile(profile);
            baseline.InitialManifest.Validate(owner.projectId, profile.appContentCompatibilityId, Application.unityVersion, profile.development);
            if (baseline.ProfileGuid != HybridCLRPayloadStore.ProfileGuid(owner) || baseline.SettingsFingerprint != fingerprint)
            {
                throw new InvalidDataException("基座所属配置、工具或设置标识已变化。请使用新的兼容性 ID 构建新基座。");
            }
        }

        // 固定影响全局原生能力的工具、构建和官方登记设置，不纳入项目入口子集。
        internal static string SettingsFingerprint(HybridCLRBuildProfile profile)
        {
            var settings = Settings.instance;
            var description = new
            {
                Unity = Application.unityVersion,
                Version = "9.0.3",
                ResourceBackend = "addressables-v2",
                AddressablesVersion = PackageInfo.FindForAssembly(typeof(AddressableAssetSettings).Assembly)?.version,
                AddressablesSettingsGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(profile.addressableSettings)),
                AddressablesProfileId = profile.addressableSettings.activeProfileId,
                Target = profile.target.ToString(),
                Development = profile.development,
                Api = PlayerSettings.GetApiCompatibilityLevel(BuildTargetGroup.Standalone).ToString(),
                Backend = PlayerSettings.GetScriptingBackend(BuildTargetGroup.Standalone).ToString(),
                Stripping = PlayerSettings.GetManagedStrippingLevel(BuildTargetGroup.Standalone).ToString(),
                Defines = PlayerSettings.GetScriptingDefineSymbolsForGroup(BuildTargetGroup.Standalone).Split(';').OrderBy(s => s, StringComparer.Ordinal).ToArray(),
                Hot = HybridCLRAssemblyCompiler.ConfiguredNames(),
                Preserved = SettingsUtil.HotUpdateAssemblyNamesIncludePreserved.OrderBy(n => n, StringComparer.Ordinal).ToArray(),
                settings.enable,
                settings.useGlobalIl2cpp,
                settings.linkPreserveLevel,
                settings.maxGenericReferenceIteration,
                settings.maxMethodBridgeGenericIteration,
                settings.outputLinkFile,
                settings.externalHotUpdateAssembliyDirs
            };
            return HybridCLRManifest.Hash(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(description)));
        }

        // 对实际 Player 输出的相对路径、长度和字节摘要整体计算基座指纹。
        internal static string PlayerFingerprint(string executable)
        {
            if (!File.Exists(executable))
            {
                throw new FileNotFoundException("基座 Player 可执行文件缺失。", executable);
            }

            var root = Path.GetDirectoryName(Path.GetFullPath(executable));
            var files = HybridCLRBuildBaseline.SafeFiles(root).OrderBy(p => p, StringComparer.Ordinal).Select(p => new
            {
                Path = p.Substring(root.Length + 1).Replace('\\', '/'),
                Length = new FileInfo(p).Length,
                Sha256 = HybridCLRManifest.Hash(File.ReadAllBytes(p))
            }).ToArray();
            if (!files.Any(f => f.Path == "GameAssembly.dll"))
            {
                throw new InvalidDataException("未生成原生 IL2CPP GameAssembly.dll。");
            }

            return HybridCLRManifest.Hash(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(files)));
        }
    }
}
