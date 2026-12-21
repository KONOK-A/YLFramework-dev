using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.ResourceManagement.Util;
using UnityEngine.UIElements;
using YLFramework.Editor.Resource;

namespace YLFramework.Resource.Encryption.Editor
{
    /// <summary>向资源工作台报告当前 Addressables 设置中的加密交付配置。</summary>
    public sealed class EncryptedDeliveryWorkbenchExtension : IResourceWorkbenchExtension
    {
        /// <summary>在交付页标识加密配置概览的标题。</summary>
        public string Title => "加密交付概览";

        /// <summary>只读检查保护组配置与提供者配对，向工作台报告状态及普通构建提醒，不执行制品审计。</summary>
        /// <param name="context">所选官方设置及已确认的默认分组路径，无有效设置时不报告。</param>
        /// <param name="report">工作台提供的报告接收方。没有保护组或加密提供者时不追加条目。</param>
        public void InspectDelivery(ResourceWorkbenchDeliveryContext context, IResourceWorkbenchReport report)
        {
            if (string.IsNullOrEmpty(context.SettingsAssetPath))
            {
                return;
            }

            var settings = AssetDatabase.LoadAssetAtPath<AddressableAssetSettings>(context.SettingsAssetPath);
            if (!settings)
            {
                return;
            }

            var groups = settings.groups.Where(group => group)
                .Select(group => new GroupConfiguration(group))
                .Where(group => group.Protection || group.HasEncryptedProvider)
                .OrderBy(group => group.Name, StringComparer.Ordinal)
                .ThenBy(group => group.AssetPath, StringComparer.Ordinal)
                .ToArray();
            if (groups.Length == 0)
            {
                return;
            }

            var protectedCount = groups.Count(group => group.Protection);
            var includedCount = groups.Count(group => group.Protection && group.IsIncluded);
            report.AddRow("保护组", $"共 {protectedCount} 个 · 参与构建 {includedCount} 个",
                HelpBoxMessageType.Info);

            var profileValues = ReadActiveProfileValues(settings);
            string remotePrefix = null;
            foreach (var group in groups)
            {
                AddGroupRow(report, group, context.ConfirmedDefaultGroupAssetPath, profileValues, ref remotePrefix);
            }

            report.AddRow("正式交付", "固定加密交付使用 EncryptedBundleExporter.Build。签名交付使用 " +
                "BuildVersionedBaseline / BuildVersionedUpdate。依赖放置、明文泄漏与发布成品由正式流程审计。",
                HelpBoxMessageType.Info);
            report.AddBuildNotice("检测到加密保护组或 Provider 错配。普通内容构建只生成 Addressables 输出。" +
                "正式加密或签名交付请由项目发布流程调用 EncryptedBundleExporter。",
                HelpBoxMessageType.Warning);
        }

        private static void AddGroupRow(IResourceWorkbenchReport report, GroupConfiguration group,
            string defaultGroupPath, IReadOnlyDictionary<string, string> profileValues, ref string remotePrefix)
        {
            if (!group.Protection)
            {
                report.AddRow(group.Name, "使用加密 Bundle Provider，缺少 EncryptedBundleGroupSchema。",
                    HelpBoxMessageType.Warning, group.AssetPath);
                return;
            }

            var issues = new List<string>();
            if (!string.IsNullOrEmpty(defaultGroupPath) && group.AssetPath == defaultGroupPath)
            {
                issues.Add("请保留普通默认分组。");
            }

#if YL_ADDRESSABLES_5
            if (!group.IsGroupIncludedInBuild)
            {
                issues.Add("请在分组上启用参与构建（Include in Build）。");
            }
#endif

            if (!group.Packed)
            {
                issues.Add("缺少 BundledAssetGroupSchema。");
            }
            else
            {
                if (!group.HasEncryptedProvider)
                {
                    issues.Add("加密 Schema 需要配套的加密 Bundle Provider。");
                }

#if YL_ADDRESSABLES_5
                if (!group.Packed.IsEnabled)
                {
                    issues.Add("请启用 BundledAssetGroupSchema。");
                }
#else
                if (!group.Packed.IncludeInBuild)
                {
                    issues.Add("请在 BundledAssetGroupSchema 中启用参与构建（Include in Build）。");
                }
#endif

                CheckPackedOptions(group.Packed, issues);
            }

#if YL_ADDRESSABLES_5
            if (!group.Protection.IsEnabled)
            {
                issues.Add("请启用 EncryptedBundleGroupSchema。");
            }
#endif
            var keyIdStatus = GetKeyIdStatus(group.Protection.KeyId, issues);
            var exemptions = group.Protection.PublicDependencyGuids ?? Array.Empty<string>();
            if (HasInvalidExemptions(exemptions))
            {
                issues.Add("公有依赖豁免存在格式无效或重复的 GUID。");
            }

            var mode = group.Protection.DeliveryMode;
            string modeLabel;
            switch (mode)
            {
                case EncryptedBundleDeliveryMode.Embedded:
                    modeLabel = "随包（Embedded）";
                    break;
                case EncryptedBundleDeliveryMode.RemoteHttps:
                    modeLabel = "远端（RemoteHttps）";
                    break;
                default:
                    modeLabel = "交付模式无效";
                    issues.Add("请选择随包或远端 HTTPS 交付。");
                    break;
            }

            if (group.Packed && (mode == EncryptedBundleDeliveryMode.Embedded ||
                mode == EncryptedBundleDeliveryMode.RemoteHttps))
            {
                CheckLoadPath(group.Packed.LoadPath?.Id, mode, profileValues, issues, ref remotePrefix);
            }

            var included = group.IsIncluded ? "参与构建" : "未参与构建";
            var detail = $"{modeLabel} · {included} · keyId {keyIdStatus} · 公有依赖豁免 {exemptions.Length} 项";
            if (issues.Count > 0)
            {
                detail += "。 " + string.Join(" ", issues);
            }
            report.AddRow(group.Name, detail, issues.Count > 0 ? HelpBoxMessageType.Warning : HelpBoxMessageType.None,
                group.AssetPath);
        }

        private static void CheckPackedOptions(BundledAssetGroupSchema schema, ICollection<string> issues)
        {
            if (!UsesProvider(schema.BundledAssetProviderType, typeof(BundledAssetProvider)))
            {
                issues.Add("Bundle 中的资源须使用官方资产 Provider。");
            }

            if (schema.ForceUniqueProvider || schema.UseUnityWebRequestForLocalBundles ||
                schema.AssetLoadMode != AssetLoadMode.RequestedAssetAndDependencies)
            {
                issues.Add("请关闭独立 Provider 与本地 UnityWebRequest，并按需加载资源及依赖。");
            }

            // Unity 6 官方默认设置可能经过 Group.Settings、Profile 迁移与平台求值。
            using var serialized = new SerializedObject(schema);
            if (serialized.FindProperty("m_UseDefaultSchemaSettings")?.boolValue == true)
            {
                issues.Add("当前继承了默认 Schema 设置，压缩、缓存、下载选项及 Bundle 命名需正式预检。");
                return;
            }

            if (schema.Compression != BundledAssetGroupSchema.BundleCompressionMode.LZ4 || schema.UseAssetBundleCache ||
                serialized.FindProperty("m_StripDownloadOptions")?.boolValue == true)
            {
                issues.Add("请使用 LZ4，关闭 Bundle 缓存并保留下载选项。");
            }
            if (schema.BundleNaming == BundledAssetGroupSchema.BundleNamingStyle.NoHash)
            {
                issues.Add("保护包文件名须带哈希。");
            }
        }

        private static void CheckLoadPath(string loadId, EncryptedBundleDeliveryMode mode,
            IReadOnlyDictionary<string, string> profileValues, ICollection<string> issues, ref string remotePrefix)
        {
            if (string.IsNullOrEmpty(loadId) || !profileValues.TryGetValue(loadId, out var raw) ||
                string.IsNullOrEmpty(raw) || raw.IndexOf('[') >= 0 || raw.IndexOf(']') >= 0)
            {
                issues.Add("LoadPath 含表达式或缺少可确认的 Profile 值，需正式预检。");
                return;
            }

            var loadPrefix = EncryptedContentBuilder.NormalizeLoadPrefix(raw);
            if (mode == EncryptedBundleDeliveryMode.Embedded)
            {
                if (loadPrefix != FrozenAddressablesRoutes.EmbeddedPrefix)
                {
                    issues.Add("随包交付须使用官方 RuntimePath 下的 yl-encrypted 路径。");
                }
                return;
            }

            try
            {
                EncryptedBundleBinding.ValidatePrefix(loadPrefix, allowLoopback: false);
            }
            catch (InvalidDataException)
            {
                issues.Add("远端交付须使用可校验的不可变 HTTPS 发布子目录。");
                return;
            }

            if (remotePrefix != null && remotePrefix != loadPrefix)
            {
                issues.Add("所有远端保护组须使用同一不可变 HTTPS 发布目录。");
            }
            remotePrefix ??= loadPrefix;
        }

        private static Dictionary<string, string> ReadActiveProfileValues(AddressableAssetSettings settings)
        {
            using var serialized = new SerializedObject(settings);
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var profileId = serialized.FindProperty("m_ActiveProfileId")?.stringValue;
            var profiles = serialized.FindProperty("m_ProfileSettings.m_Profiles");
            if (string.IsNullOrEmpty(profileId) || profiles == null ||
                (serialized.FindProperty("m_ProfileSettings.m_ProfileVersion")?.intValue ?? 0) < 1)
            {
                return values;
            }

            // 只读当前 Profile 的原始配置。继承、损坏数据和自定义求值由发布流程处理。
            for (var i = 0; i < profiles.arraySize; i++)
            {
                var profile = profiles.GetArrayElementAtIndex(i);
                if (profile.FindPropertyRelative("m_Id")?.stringValue != profileId)
                {
                    continue;
                }

                var entries = profile.FindPropertyRelative("m_Values");
                if (entries == null)
                {
                    break;
                }

                for (var j = 0; j < entries.arraySize; j++)
                {
                    var entry = entries.GetArrayElementAtIndex(j);
                    var id = entry.FindPropertyRelative("m_Id")?.stringValue;
                    if (!string.IsNullOrEmpty(id))
                    {
                        values.TryAdd(id, entry.FindPropertyRelative("m_Value")?.stringValue);
                    }
                }
                break;
            }
            return values;
        }

        private static string GetKeyIdStatus(string keyId, ICollection<string> issues)
        {
            if (string.IsNullOrWhiteSpace(keyId))
            {
                issues.Add("请填写 keyId。");
                return "缺失";
            }

            try
            {
                EncryptedBundleBinding.Token(keyId, "keyId");
                return "格式有效";
            }
            catch (InvalidDataException)
            {
                issues.Add("请修正 keyId 格式。");
                return "格式无效";
            }
        }

        private static bool HasInvalidExemptions(IEnumerable<string> exemptions)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var guid in exemptions)
            {
                try
                {
                    if (!seen.Add(EncryptedBundleBinding.Hex(guid, 32, "public asset GUID")))
                    {
                        return true;
                    }
                }
                catch (InvalidDataException)
                {
                    return true;
                }
            }
            return false;
        }

        internal static bool UsesProvider(SerializedType serialized, Type expected)
        {
            if (serialized.ClassName != expected.FullName || string.IsNullOrWhiteSpace(serialized.AssemblyName))
            {
                return false;
            }

            // 解析存储的身份，不沿用官方 Value 的程序集装载路径。
            var displayName = serialized.AssemblyName.Trim();
            var expectedIdentity = expected.Assembly.GetName();
            if (string.Equals(displayName, expectedIdentity.Name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            try
            {
                var identity = new AssemblyName(displayName);
                // 解析器可能忽略某些限定项，核对规范化结果避免把这类数据当作确定匹配。
                return string.Equals(displayName, identity.FullName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(identity.Name, expectedIdentity.Name, StringComparison.OrdinalIgnoreCase) &&
                    (identity.Version == null || identity.Version == expectedIdentity.Version) &&
                    (identity.CultureName == null || string.Equals(identity.CultureName,
                        expectedIdentity.CultureName ?? string.Empty, StringComparison.OrdinalIgnoreCase)) &&
                    (identity.GetPublicKeyToken() is not byte[] token ||
                        token.SequenceEqual(expectedIdentity.GetPublicKeyToken() ?? Array.Empty<byte>()));
            }
            catch (Exception error) when (error is ArgumentException || error is FileLoadException)
            {
                return false;
            }
        }

        private sealed class GroupConfiguration
        {
            internal GroupConfiguration(AddressableAssetGroup group)
            {
                Name = group.name;
                AssetPath = AssetDatabase.GetAssetPath(group);
                // 官方 GetSchema 不跳过缺失的脚本资产。浏览时保留其他分组的状态。
                Protection = group.Schemas.OfType<EncryptedBundleGroupSchema>().FirstOrDefault(schema => schema);
                Packed = group.Schemas.OfType<BundledAssetGroupSchema>()
                    .FirstOrDefault(schema => schema && schema.GetType() == typeof(BundledAssetGroupSchema));
                IsIncluded = EncryptedContentBuilder.IsIncludedInBuild(group, Packed);
#if YL_ADDRESSABLES_5
                IsGroupIncludedInBuild = group.IncludeInBuild;
                IsIncluded &= !Protection || Protection.IsEnabled;
#endif
            }

            internal string Name
            {
                get;
            }
            internal string AssetPath
            {
                get;
            }
            internal EncryptedBundleGroupSchema Protection
            {
                get;
            }
            internal BundledAssetGroupSchema Packed
            {
                get;
            }
            internal bool IsIncluded
            {
                get;
            }
#if YL_ADDRESSABLES_5
            internal bool IsGroupIncludedInBuild
            {
                get;
            }
#endif
            internal bool HasEncryptedProvider => Packed &&
                UsesProvider(Packed.AssetBundleProviderType, typeof(EncryptedAssetBundleProvider));
        }
    }
}
