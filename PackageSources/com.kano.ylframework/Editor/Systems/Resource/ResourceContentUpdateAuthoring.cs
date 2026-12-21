using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Settings;
#if YL_ADDRESSABLES_5 || ENABLE_BINARY_CATALOG
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.UnityLinker;
#endif
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.Initialization;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.ResourceProviders;
using YLFramework.Resource;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace YLFramework.Editor.Resource
{
    /// <summary>一次完整内容构建封存的 Player 基线，记录可用于后续内容更新的配置、目录和状态文件。</summary>
    /// <remarks>从 <see cref="ResourceContentUpdateAuthoring.BuildBaseline"/> 或 PrepareBaseline 取得。
    /// 可通过 <see cref="ResourceContentUpdateAuthoring.ReadBaseline"/> 重新打开回执。请一起保留回执和同目录的归档文件。</remarks>
    public sealed class ResourceContentBaseline
    {
        internal ResourceContentBaseline(ResourceEditorBuildReport build, string receiptPath, string contentStatePath,
            string contentStateSha256, string startupSettingsSha256, string catalogRoute, string catalogSha256,
            string editorVersion, string addressablesVersion, string playerVersion, string remoteCatalogLoadPath,
            string settingsGuid, string profileId, BuildTarget target)
        {
            Build = build;
            ReceiptPath = receiptPath;
            ContentStatePath = contentStatePath;
            ContentStateSha256 = contentStateSha256;
            StartupSettingsSha256 = startupSettingsSha256;
            CatalogRoute = catalogRoute;
            CatalogSha256 = catalogSha256;
            EditorVersion = editorVersion;
            AddressablesVersion = addressablesVersion;
            PlayerVersion = playerVersion;
            RemoteCatalogLoadPath = remoteCatalogLoadPath;
            SettingsGuid = settingsGuid;
            ProfileId = profileId;
            Target = target;
        }

        /// <summary>封存时传入的全量构建报告。按文件路径封存或从磁盘重读基线时为 null。</summary>
        public ResourceEditorBuildReport Build
        {
            get;
        }
        /// <summary>记录各项文件摘要和构建身份的 resource-content-baseline.json 的绝对路径。</summary>
        public string ReceiptPath
        {
            get;
        }
        /// <summary>目标 Player 的原始 Addressables 内容状态归档路径，后续构建更新时使用该文件。</summary>
        public string ContentStatePath
        {
            get;
        }
        /// <summary>封存时内容状态归档的 SHA-256 摘要，用于识别归档变化。</summary>
        public string ContentStateSha256
        {
            get;
        }
        /// <summary>与回执一起保存的固定启动设置副本路径，独立于构建器的临时输出。</summary>
        public string StartupSettingsPath => Path.Combine(Path.GetDirectoryName(ReceiptPath), "settings.json");
        /// <summary>固定后的 settings.json 的 SHA-256 摘要，供清单和 Player 信任配置共同使用。</summary>
        public string StartupSettingsSha256
        {
            get;
        }
        /// <summary>启动设置引用的逻辑 Catalog 路由，保留运行时路径占位符。</summary>
        public string CatalogRoute
        {
            get;
        }
        /// <summary>归档中与启动设置配套的本地 Catalog 文件路径。</summary>
        public string CatalogPath => Path.Combine(Path.GetDirectoryName(ReceiptPath), Path.GetFileName(CatalogRoute));
        /// <summary>归档 Catalog 原始文件的 SHA-256 摘要。</summary>
        public string CatalogSha256
        {
            get;
        }
        /// <summary>内容状态中记录的 Unity 编辑器版本，后续更新构建须与之匹配。</summary>
        public string EditorVersion
        {
            get;
        }
        /// <summary>封存时使用的 Addressables 包版本，须与启动设置和后续构建环境一致。</summary>
        public string AddressablesVersion
        {
            get;
        }
        /// <summary>官方内容状态的 Player 版本标识，用于确定更新 Catalog 的文件名。</summary>
        public string PlayerVersion
        {
            get;
        }
        /// <summary>原构建使用的远端 Catalog 加载路径，更新时须保持一致。构建输出目录可以不同。</summary>
        public string RemoteCatalogLoadPath
        {
            get;
        }
        /// <summary>用于确认更新构建沿用同一份 Addressables 设置资产的 GUID。</summary>
        public string SettingsGuid
        {
            get;
        }
        /// <summary>封存时活动 Profile 的标识。后续构建校验该标识和远端加载路径。</summary>
        public string ProfileId
        {
            get;
        }
        /// <summary>内容所针对的 Player 平台。签名更新构建仅支持 Windows 64 位目标。</summary>
        public BuildTarget Target
        {
            get;
        }
    }

    /// <summary>基于已封存的 Player 生成的内容更新，包含官方构建报告和待发布的 Catalog 文件位置。</summary>
    /// <remarks>由 <see cref="ResourceContentUpdateAuthoring.BuildContentUpdate"/> 返回。产物仍在本地，尚未暂存或上传。</remarks>
    public sealed class ResourceContentUpdateBuild
    {
        internal ResourceContentUpdateBuild(ResourceEditorBuildReport build, ResourceContentBaseline baseline, string catalogPath)
        {
            Build = build;
            Baseline = baseline;
            CatalogPath = catalogPath;
        }

        /// <summary>本次更新的官方构建结果，其内容状态路径仍指向原 Player 归档。</summary>
        public ResourceEditorBuildReport Build
        {
            get;
        }
        /// <summary>本次构建所依据的 Player 基线，暂存制品时会再次核验。</summary>
        public ResourceContentBaseline Baseline
        {
            get;
        }
        /// <summary>远端构建输出目录中按 Player 版本命名的本地 Catalog 路径。</summary>
        public string CatalogPath
        {
            get;
        }
    }

    /// <summary>为签名内容更新封存 Player 启动所需的文件，并基于这份归档构建和暂存后续内容。</summary>
    /// <remarks>基线构建和更新构建要求活动目标为 Windows 64 位。先封存，再用固定的启动设置构建 Player。
    /// 构建、清点、暂存均为本地操作，签名和上传由发布方另行执行。</remarks>
    public static partial class ResourceContentUpdateAuthoring
    {
        private const string StartupSettingsName = "settings.json";
        private const string BaselineReceiptName = "resource-content-baseline.json";
        private static readonly UTF8Encoding _strictUtf8 =
            new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        internal static void RecordBaselineInputs(AddressableAssetSettings settings, ResourceEditorBuildReport build, byte[] originalState)
        {
            if (!settings.BuildRemoteCatalog || build.Target != BuildTarget.StandaloneWindows64)
            {
                return;
            }

            try
            {
                var settingsPath = Path.GetFullPath(build.Result.OutputPath);
                var (data, settingsSha256) = ReadSettings(settingsPath, includeHash: true);
                var catalog = FindStartupCatalog(data, null);
                var catalogPath = Path.Combine(Path.GetDirectoryName(settingsPath), Path.GetFileName(catalog.InternalId));
                build.BaselineInputs = (settingsPath, settingsSha256, Sha256File(catalogPath), Sha256(originalState));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
                InvalidOperationException or ArgumentException or NotSupportedException)
            {
                // 普通内容归档仍可使用官方允许的输出。仅签名封存需要核对本次构建的可信身份。
                build.BaselineInputsError = error;
            }
        }

        /// <summary>执行全量内容构建并封存为新基线，随后由调用方用固定后的启动设置构建 Player。</summary>
        /// <param name="settings">已保存的默认设置。需启用远端 Catalog，并禁用随 Player 重建内容。</param>
        /// <param name="archivePath">本地新路径，.bin 后缀不区分大小写。父目录须已存在，与 Assets 和构建输出分开，且无文件冲突。</param>
        /// <param name="cancellation">默认不取消。构建前及全量构建的检查点响应取消，进入封存后不再检查。</param>
        /// <returns>带本次构建报告的基线，回执和配套文件保存在归档所在目录。</returns>
        /// <remarks>会原位替换构建输出中的 settings.json。封存失败时可能已有构建产物或部分归档文件。</remarks>
        /// <exception cref="PlatformNotSupportedException">当前构建目标不是 Windows 64 位。</exception>
        /// <exception cref="InvalidOperationException">设置、构建器或编辑器状态不允许执行此构建。</exception>
        /// <exception cref="ArgumentException">归档路径不符合全量构建要求。</exception>
        /// <exception cref="IOException">归档位置不可用或文件读写失败。</exception>
        /// <exception cref="InvalidDataException">实际构建产物不满足封存要求。</exception>
        /// <exception cref="OperationCanceledException">在检查点检测到取消请求。</exception>
        public static ResourceContentBaseline BuildBaseline(AddressableAssetSettings settings, string archivePath,
            CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            RequireSignedBuildTarget(EditorUserBuildSettings.activeBuildTarget);
            ResourceEditorOperations.ValidateBuild(settings);
            RequirePlayerBuildSettings(settings);
            RequireArchivePaths(archivePath);
            ResourcePathValidation.RejectLinks(Path.Combine(Addressables.BuildPath, StartupSettingsName));
            var build = ResourceEditorOperations.BuildContent(settings, archivePath, cancellation);
            return PrepareBaseline(settings, build);
        }

        /// <summary>封存当前全量构建的内容状态、启动设置和 Catalog，并原位替换构建输出中的 settings.json。</summary>
        /// <param name="settings">生成报告时使用的设置和 Profile。须启用远端 Catalog，并禁用随 Player 重建内容。</param>
        /// <param name="build">ResourceEditorOperations.BuildContent 返回的全量构建报告，须在临时输出被覆盖前使用。</param>
        /// <returns>与本次报告关联的新基线。回执最后写入，失败时可能已留下部分文件。</returns>
        /// <exception cref="PlatformNotSupportedException">当前构建目标不是 Windows 64 位。</exception>
        /// <exception cref="ArgumentException">报告缺失、来自更新构建或与当前设置、Profile、平台不符。</exception>
        /// <exception cref="InvalidOperationException">当前设置不支持封存，或路径经过链接。</exception>
        /// <exception cref="InvalidDataException">原始输出已变化或与目标环境不匹配。</exception>
        /// <exception cref="IOException">归档位置冲突或无法读写文件。</exception>
        public static ResourceContentBaseline PrepareBaseline(AddressableAssetSettings settings, ResourceEditorBuildReport build)
        {
            if (!settings || build == null || build.IsContentUpdate || build.Result == null ||
                build.Target != EditorUserBuildSettings.activeBuildTarget || build.ProfileId != settings.activeProfileId ||
                build.SettingsGuid != AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(settings)))
            {
                throw new ArgumentException("Select the official full content build for the current settings, Profile and target.", nameof(build));
            }

            RequirePlayerBuildSettings(settings);
            if (build.BaselineInputsError != null)
            {
                throw new InvalidDataException("The official build outputs cannot be used for signed baseline sealing.", build.BaselineInputsError);
            }
            return PrepareBaseline(settings, Path.GetFullPath(build.Result.OutputPath), null, build.ContentStatePath, build);
        }

        /// <summary>按选装构建器提供的实际路径封存基线，适用于没有主包全量构建报告的场合。</summary>
        /// <param name="settings">本次内容构建使用的 Addressables 设置，须启用远端 Catalog。</param>
        /// <param name="builtSettingsPath">本次构建生成的运行时设置文件，封存时会在原路径替换为固定启动设置。</param>
        /// <param name="builtCatalogPath">与启动设置对应的未打包 Catalog 文件，文件名和格式须与当前 Addressables 配置匹配。</param>
        /// <param name="contentStateArchivePath">同次构建归档的内容状态文件，.bin 后缀不区分大小写。配套文件写入同一目录。</param>
        /// <returns>封存的基线。此入口没有原始构建报告，<see cref="ResourceContentBaseline.Build"/> 为 null。</returns>
        /// <remarks>由调用方保证各路径来自同一次构建。封存会逐个写入文件，失败时可能已有部分输出。</remarks>
        /// <exception cref="ArgumentException">内容状态归档路径未以 .bin 结尾。</exception>
        /// <exception cref="PlatformNotSupportedException">当前构建目标不是 Windows 64 位。</exception>
        /// <exception cref="InvalidOperationException">设置不支持封存或路径包含链接。</exception>
        /// <exception cref="InvalidDataException">内容状态、启动设置或 Catalog 不符合封存要求。</exception>
        /// <exception cref="IOException">配套文件已占用或归档文件读写失败。</exception>
        public static ResourceContentBaseline PrepareBaseline(AddressableAssetSettings settings, string builtSettingsPath,
            string builtCatalogPath, string contentStateArchivePath)
        {
            if (!ResourcePathValidation.HasContentStateExtension(contentStateArchivePath))
            {
                throw new ArgumentException("请指定 .bin 内容状态归档文件。", nameof(contentStateArchivePath));
            }

            return PrepareBaseline(settings, builtSettingsPath, builtCatalogPath, contentStateArchivePath, null);
        }

        private static ResourceContentBaseline PrepareBaseline(AddressableAssetSettings settings, string builtSettingsPath,
            string builtCatalogPath, string contentStateArchivePath, ResourceEditorBuildReport build)
        {
            var target = EditorUserBuildSettings.activeBuildTarget;
            RequireSignedBuildTarget(target);
            if (!settings || !settings.BuildRemoteCatalog)
            {
                throw new InvalidOperationException("The sealed baseline must come from an official Build Remote Catalog content build.");
            }

            RequireCatalogFormat(settings);
            var statePath = Path.GetFullPath(contentStateArchivePath);
            var receiptPath = RequireArchivePaths(statePath);
            var contentStateSha256 = Sha256File(statePath);
            var (originalSettings, originalSettingsSha256) = ReadSettings(builtSettingsPath, includeHash: build != null);
            if (build != null)
            {
                var inputs = build.BaselineInputs;
                if (inputs.SettingsPath == null || !SamePath(inputs.SettingsPath, builtSettingsPath) ||
                    inputs.SettingsSha256 != originalSettingsSha256 || inputs.StateSha256 != contentStateSha256)
                {
                    throw new InvalidDataException("The startup settings or archived state no longer match this content build. Build and seal a fresh baseline.");
                }

                var catalog = FindStartupCatalog(originalSettings, null);
                builtCatalogPath = Path.Combine(Path.GetDirectoryName(builtSettingsPath), Path.GetFileName(catalog.InternalId));
            }

            var state = ReadOfficialState(statePath);
            var packageVersion = GetAddressablesVersion();
            if (state.editorVersion != Application.unityVersion ||
                state.remoteCatalogLoadPath != settings.RemoteCatalogLoadPath.GetValue(settings))
            {
                throw new InvalidDataException("The official state does not match the current Editor or logical remote Catalog path.");
            }

            if (originalSettings.BuildTarget != target.ToString() || originalSettings.AddressablesVersion != packageVersion)
            {
                throw new InvalidDataException("The official startup settings have a different build target or Addressables version.");
            }

            var catalogName = Path.GetFileName(builtCatalogPath);
            var catalogRoute = StartupCatalogRoute(catalogName);
            var settingsBytes = CreateFrozenSettings(originalSettings, catalogName);
            ResourcePathValidation.RejectLinks(builtCatalogPath);
            var catalogBytes = File.ReadAllBytes(builtCatalogPath);
            if (catalogBytes.Length == 0)
            {
                throw new InvalidDataException("The official packed Catalog is empty.");
            }
            var catalogSha256 = Sha256(catalogBytes);
            if (build != null && build.BaselineInputs.CatalogSha256 != catalogSha256)
            {
                throw new InvalidDataException("The startup Catalog no longer matches this content build. Build and seal a fresh baseline.");
            }

            var baseline = new ResourceContentBaseline(build, receiptPath, statePath, contentStateSha256,
                Sha256(settingsBytes), catalogRoute, catalogSha256, state.editorVersion, packageVersion,
                state.playerVersion, state.remoteCatalogLoadPath,
                AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(settings)), settings.activeProfileId, target);

            // 先保留可供后续核对的设置和目录，再改写 Player 会复制的启动输入。回执最后落盘，不能只凭部分文件判定封存成功。
            WriteFile(baseline.StartupSettingsPath, settingsBytes);
            WriteFile(baseline.CatalogPath, catalogBytes);
            WriteFile(builtSettingsPath, settingsBytes, replace: true);
            WriteFile(receiptPath, _strictUtf8.GetBytes(new JObject
            {
                ["schemaVersion"] = 1,
                ["contentStateName"] = Path.GetFileName(statePath),
                ["contentStateSha256"] = baseline.ContentStateSha256,
                ["settingsSha256"] = baseline.StartupSettingsSha256,
                ["catalogRoute"] = baseline.CatalogRoute,
                ["catalogSha256"] = baseline.CatalogSha256,
                ["editorVersion"] = baseline.EditorVersion,
                ["addressablesVersion"] = baseline.AddressablesVersion,
                ["playerVersion"] = baseline.PlayerVersion,
                ["remoteCatalogLoadPath"] = baseline.RemoteCatalogLoadPath,
                ["settingsGuid"] = baseline.SettingsGuid,
                ["profileId"] = baseline.ProfileId,
                ["target"] = baseline.Target.ToString()
            }.ToString(Formatting.Indented)));
            return baseline;
        }

        /// <summary>将启动设置固定为只加载本地 Catalog，移除自动更新依赖并写出设置文件。</summary>
        /// <param name="settingsPath">官方构建生成的运行时设置文件。</param>
        /// <param name="catalogName">启动 Catalog 的文件名，须与当前格式及原始设置中的本地入口一致。</param>
        /// <param name="outputPath">目标文件路径。与输入同路径时替换源文件，其他路径须尚未占用。</param>
        /// <returns>固定后用于启动的逻辑 Catalog 路由，包含运行时路径占位符。</returns>
        /// <exception cref="InvalidDataException">目录入口、依赖关系或设置内容不受支持。</exception>
        /// <exception cref="InvalidOperationException">路径包含链接或存在多个启动目录入口。</exception>
        /// <exception cref="IOException">无法读写文件或新目标已存在。</exception>
        public static string FreezeStartupSettings(string settingsPath, string catalogName, string outputPath)
        {
            var data = ReadSettings(settingsPath);
            var bytes = CreateFrozenSettings(data, catalogName);
            WriteFile(outputPath, bytes, replace: SamePath(settingsPath, outputPath));
            return StartupCatalogRoute(catalogName);
        }

        /// <summary>从回执重新打开已封存的基线，复核内容状态、固定启动设置和 Catalog。</summary>
        /// <param name="receiptPath">私有归档目录中 resource-content-baseline.json 的路径。</param>
        /// <returns>通过文件核对的基线。磁盘回执不还原进程内的 <see cref="ResourceContentBaseline.Build"/>。</returns>
        /// <exception cref="JsonException">回执不是可解析的 JSON 对象或存在重复字段。</exception>
        /// <exception cref="InvalidDataException">回执不完整、版本不支持或归档文件与记录不一致。</exception>
        /// <exception cref="IOException">找不到或无法读取所需文件。</exception>
        /// <exception cref="InvalidOperationException">读取路径包含链接。</exception>
        public static ResourceContentBaseline ReadBaseline(string receiptPath)
        {
            ResourcePathValidation.RejectLinks(receiptPath);
            var full = Path.GetFullPath(receiptPath);
            var receipt = JObject.Parse(File.ReadAllText(full, _strictUtf8),
                new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if ((int?)receipt["schemaVersion"] != 1 ||
                !Enum.TryParse<BuildTarget>(Field("target"), out var target) ||
                Field("target") != target.ToString())
            {
                throw new InvalidDataException("Unsupported content baseline receipt.");
            }

            var stateName = Field("contentStateName");
            if (stateName != Path.GetFileName(stateName) || !ResourcePathValidation.HasContentStateExtension(stateName))
            {
                throw new InvalidDataException("Invalid archived official content state filename.");
            }

            var catalogRoute = Field("catalogRoute");
            if (catalogRoute != StartupCatalogRoute(Path.GetFileName(catalogRoute)))
            {
                throw new InvalidDataException("Invalid archived startup Catalog route.");
            }

            var baseline = new ResourceContentBaseline(null, full, Path.Combine(Path.GetDirectoryName(full), stateName),
                Field("contentStateSha256"), Field("settingsSha256"), catalogRoute, Field("catalogSha256"),
                Field("editorVersion"), Field("addressablesVersion"), Field("playerVersion"), Field("remoteCatalogLoadPath"),
                Field("settingsGuid"), Field("profileId"), target);
            VerifyArchive(baseline);
            return baseline;

            string Field(string name)
            {
                if (receipt[name]?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)receipt[name]))
                {
                    throw new InvalidDataException("Missing content baseline receipt field: " + name);
                }
                return (string)receipt[name];
            }
        }

        /// <summary>沿用已封存 Player 的内容状态构建更新，验证新的版本化 Catalog，保留原归档。</summary>
        /// <param name="settings">须沿用基线的设置资产、Profile、远端加载路径以及匹配的官方版本和平台。</param>
        /// <param name="baseline">原 Player 的已封存基线，可通过 <see cref="ReadBaseline"/> 重新打开。</param>
        /// <param name="remoteBuildRoot">与远端 Catalog 构建路径一致的已有空目录，须与 Assets、本地构建输出和基线归档分开。</param>
        /// <param name="cancellation">默认不取消。构建前和官方更新构建的检查点响应取消，不撤销已生成的文件。</param>
        /// <returns>本次更新的报告、原基线和待暂存的 Catalog 路径。</returns>
        /// <exception cref="PlatformNotSupportedException">当前构建目标不是 Windows 64 位。</exception>
        /// <exception cref="ArgumentNullException">未提供基线。</exception>
        /// <exception cref="InvalidDataException">基线与环境不符、归档变化或没有得到预期的更新产物。</exception>
        /// <exception cref="InvalidOperationException">构建预检、路径检查、更新限制检查或官方构建失败。</exception>
        /// <exception cref="IOException">读取归档或写入构建产物失败。</exception>
        /// <exception cref="OperationCanceledException">在检查点检测到取消请求。</exception>
        public static ResourceContentUpdateBuild BuildContentUpdate(AddressableAssetSettings settings, ResourceContentBaseline baseline,
            string remoteBuildRoot, CancellationToken cancellation = default)
        {
            if (baseline == null)
            {
                throw new ArgumentNullException(nameof(baseline));
            }

            cancellation.ThrowIfCancellationRequested();
            RequireSignedBuildTarget(EditorUserBuildSettings.activeBuildTarget);
            ResourceEditorOperations.ValidateBuild(settings);
            RequireCatalogFormat(settings);
            VerifyArchive(baseline);
            if (baseline.EditorVersion != Application.unityVersion || baseline.AddressablesVersion != GetAddressablesVersion() ||
                baseline.Target != EditorUserBuildSettings.activeBuildTarget || baseline.ProfileId != settings.activeProfileId ||
                baseline.SettingsGuid != AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(settings)) ||
                !settings.BuildRemoteCatalog || baseline.RemoteCatalogLoadPath != settings.RemoteCatalogLoadPath.GetValue(settings))
            {
                throw new InvalidDataException("The selected Editor, Addressables, target, Profile or remote Catalog path differs from the Player baseline.");
            }
            var root = Path.GetFullPath(remoteBuildRoot);
            ResourcePathValidation.RejectLinks(root);
            if (!Directory.Exists(root) || Directory.EnumerateFileSystemEntries(root).Any() ||
                !SamePath(root, settings.RemoteCatalogBuildPath.GetValue(settings)) ||
                WithinOrEqual(root, Application.dataPath) || WithinOrEqual(root, Addressables.BuildPath) ||
                WithinOrEqual(root, Path.GetDirectoryName(baseline.ReceiptPath)))
            {
                throw new InvalidOperationException("Set Remote Catalog Build Path to the selected empty private update output directory.");
            }

            foreach (var group in settings.groups.Where(group => group))
            {
                var schema = ResourceAddressablesAuthoring.GetIncludedBundleSchema(group);
                if (!schema)
                {
                    continue;
                }
                var path = schema.BuildPath.GetValue(settings);
                if (string.IsNullOrEmpty(path) ||
                    (!WithinOrEqual(path, root) && !WithinOrEqual(path, Addressables.BuildPath)))
                {
                    throw new InvalidOperationException("Bundle build path must use the private update output or official local build scratch: " + group.Name);
                }
                ResourcePathValidation.RejectLinks(path);
            }

            var versionedName = settings.profileSettings.EvaluateString(settings.activeProfileId, "catalog_" + baseline.PlayerVersion);
            if (versionedName != Path.GetFileName(versionedName) || versionedName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new InvalidDataException("The official versioned Catalog filename must be a single file inside the update directory.");
            }
            var catalogPath = Path.Combine(root, versionedName + Path.GetExtension(baseline.CatalogPath));
            var build = ResourceEditorOperations.BuildContentUpdate(settings, baseline.ContentStatePath, cancellation);
            VerifyArchive(baseline);
            ResourcePathValidation.RejectLinks(catalogPath);
            if (!build.Result.IsUpdateContentBuild || !File.Exists(catalogPath) || new FileInfo(catalogPath).Length == 0)
            {
                throw new InvalidDataException("Official content update did not produce the expected versioned Catalog: " + catalogPath);
            }
            var generated = ReadSettings(build.Result.OutputPath);
            if (generated.BuildTarget != baseline.Target.ToString())
            {
                throw new InvalidDataException("The official content update generated settings for a different build target.");
            }
            // 只审计更新构建的临时输出。Player 的启动配置仍来自已封存的 A。
            CreateFrozenSettings(generated, Path.GetFileName(baseline.CatalogRoute));
            return new ResourceContentUpdateBuild(build, baseline, catalogPath);
        }

        internal static void RequireSignedBuildTarget(BuildTarget target)
        {
            if (target != BuildTarget.StandaloneWindows64)
            {
                throw new PlatformNotSupportedException("Signed content builds require the Windows 64-bit Player target (StandaloneWindows64).");
            }
        }

        private static void RequirePlayerBuildSettings(AddressableAssetSettings settings)
        {
            RequireCatalogFormat(settings);
            if (!settings.BuildRemoteCatalog ||
                settings.BuildAddressablesWithPlayerBuild != AddressableAssetSettings.PlayerBuildOption.DoNotBuildWithPlayer)
            {
                throw new InvalidOperationException(
                    "Enable Build Remote Catalog for content builds and explicitly disable rebuilding Addressables with the Player.");
            }
        }

        private static void RequireCatalogFormat(AddressableAssetSettings settings)
        {
#if YL_ADDRESSABLES_5
            if (settings.CatalogProviderType != ResourceContentCatalog.CatalogProviderType)
            {
                throw new InvalidOperationException("Signed content requires the official Addressables 5 binary Catalog provider.");
            }
#endif
        }

        private static string StartupCatalogRoute(string name)
        {
            if (name != ResourceContentCatalog.CatalogName)
            {
                throw new InvalidDataException("Transactional startup requires an unpacked official " +
                    ResourceContentCatalog.CatalogName + ".");
            }
            return ResourceContentCatalog.RuntimeToken + "/" + name;
        }

        private static ResourceManagerRuntimeData ReadSettings(string path) => ReadSettings(path, includeHash: false).Data;

        private static (ResourceManagerRuntimeData Data, string Sha256) ReadSettings(string path, bool includeHash)
        {
            ResourcePathValidation.RejectLinks(path);
            using var stream = File.OpenRead(path);
            var sha256 = includeHash ? ResourceContentFileIO.Hash(stream) : null;
            stream.Position = 0;
            using var reader = new StreamReader(stream, _strictUtf8);
            var data = JsonUtility.FromJson<ResourceManagerRuntimeData>(reader.ReadToEnd()) ??
                throw new InvalidDataException("Missing official Addressables runtime settings.");
            return (data, sha256);
        }

        private static ResourceLocationData FindStartupCatalog(ResourceManagerRuntimeData data, string catalogName)
        {
            var catalog = data.CatalogLocations?.SingleOrDefault(location => location?.Keys != null &&
                location.Keys.Contains(ResourceManagerRuntimeData.kCatalogAddress));
            if (data.IsLocalCatalogInBundle || data.InitializationObjects == null || data.InitializationObjects.Count != 0 ||
                data.CertificateHandlerType != null || catalog == null || catalog.Keys.Length != 1 ||
                catalog.Provider != ResourceContentCatalog.CatalogProviderType.FullName ||
                catalog.ResourceType != ResourceContentCatalog.CatalogDataType ||
                catalog.InternalId != StartupCatalogRoute(catalogName ?? Path.GetFileName(catalog.InternalId)) ||
                (catalog.Data != null && !(catalog.Data is ProviderLoadRequestOptions)))
            {
                throw new InvalidDataException("Expected a single official unpacked startup Catalog and no custom startup objects.");
            }
            return catalog;
        }

        private static byte[] CreateFrozenSettings(ResourceManagerRuntimeData data, string catalogName)
        {
            var catalog = FindStartupCatalog(data, catalogName);
            var dependencies = catalog.Dependencies ?? Array.Empty<string>();
            var catalogKey = ResourceManagerRuntimeData.kCatalogAddress;
            // 只允许移除与主 Catalog 一一对应的官方哈希定位记录。其他入口若被直接清空，可能改变初始化行为。
            foreach (var location in data.CatalogLocations.Where(location => location != catalog))
            {
                if (location?.Keys == null || location.Keys.Length != 1 || location.Provider != typeof(TextDataProvider).FullName ||
                    location.ResourceType != typeof(string) || !dependencies.Contains(location.Keys[0]) ||
                    (location.Keys[0] != catalogKey + "RemoteHash" && location.Keys[0] != catalogKey + "CacheHash" &&
                     location.Keys[0] != catalogKey + "LocalHash"))
                {
                    throw new InvalidDataException("The official startup settings contain an unsupported location.");
                }
            }
            if (dependencies.Length != data.CatalogLocations.Count - 1 ||
                dependencies.Distinct(StringComparer.Ordinal).Count() != dependencies.Length ||
                data.CatalogLocations.Where(location => location != catalog).Select(location => location.Keys[0])
                    .Distinct(StringComparer.Ordinal).Count() != dependencies.Length)
            {
                throw new InvalidDataException("Official startup Catalog hash dependencies are inconsistent.");
            }

            data.DisableCatalogUpdateOnStartup = true;
            data.CatalogLocations.Clear();
            data.CatalogLocations.Add(new ResourceLocationData(catalog.Keys, catalog.InternalId,
                ResourceContentCatalog.CatalogProviderType, ResourceContentCatalog.CatalogDataType, Array.Empty<string>()));
            var bytes = _strictUtf8.GetBytes(JsonUtility.ToJson(data, true));
            using var stream = new MemoryStream(bytes, writable: false);
            ResourceContentCatalog.RequireStartupSettings(stream, catalog.InternalId, data.BuildTarget);
            return bytes;
        }

        private static AddressablesContentState ReadOfficialState(string path)
        {
            ResourcePathValidation.RejectLinks(path);
            var state = ContentUpdateScript.LoadContentState(path);
            if (state == null || string.IsNullOrWhiteSpace(state.playerVersion) || string.IsNullOrWhiteSpace(state.remoteCatalogLoadPath))
            {
                throw new InvalidDataException("Could not read an official remote Catalog content state archive.");
            }
            return state;
        }

        private static void VerifyArchive(ResourceContentBaseline baseline)
        {
            if (Sha256File(baseline.ContentStatePath) != baseline.ContentStateSha256 ||
                Sha256File(baseline.StartupSettingsPath) != baseline.StartupSettingsSha256 ||
                Sha256File(baseline.CatalogPath) != baseline.CatalogSha256)
            {
                throw new InvalidDataException("The archived Player content state, startup settings or Catalog changed after sealing.");
            }

            using (var stream = File.OpenRead(baseline.StartupSettingsPath))
            {
                ResourceContentCatalog.RequireStartupSettings(stream, baseline.CatalogRoute, baseline.Target.ToString());
            }
            var state = ReadOfficialState(baseline.ContentStatePath);
            if (state.editorVersion != baseline.EditorVersion || state.playerVersion != baseline.PlayerVersion ||
                state.remoteCatalogLoadPath != baseline.RemoteCatalogLoadPath ||
                ReadSettings(baseline.StartupSettingsPath).AddressablesVersion != baseline.AddressablesVersion)
            {
                throw new InvalidDataException("The sealed baseline receipt does not describe the archived official files.");
            }
        }

        private static string RequireArchivePaths(string archivePath)
        {
            var archive = Path.GetFullPath(archivePath);
            var root = Path.GetDirectoryName(archive);
            var receipt = Path.Combine(root, BaselineReceiptName);
            ResourcePathValidation.RejectLinks(archive);
            if (!Directory.Exists(root) || WithinOrEqual(archive, Application.dataPath) ||
                WithinOrEqual(archive, Addressables.BuildPath) ||
                new[] { receipt, Path.Combine(root, StartupSettingsName), Path.Combine(root, "catalog.json"),
                    Path.Combine(root, "catalog.bin") }.Any(path => File.Exists(path) || Directory.Exists(path) || SamePath(path, archive)))
            {
                throw new IOException("Choose a private baseline archive directory with no existing sealed settings, Catalog or receipt.");
            }
            return receipt;
        }

        private static string GetAddressablesVersion()
        {
            return PackageInfo.FindForAssembly(typeof(AddressableAssetSettings).Assembly)?.version ??
                throw new InvalidOperationException("Cannot identify the loaded Addressables package.");
        }

        private static string Sha256File(string path)
        {
            ResourcePathValidation.RejectLinks(path);
            using var stream = File.OpenRead(path);
            return ResourceContentFileIO.Hash(stream);
        }

        private static string Sha256(byte[] bytes)
        {
            using var hash = SHA256.Create();
            return ResourceContentFileIO.Hex(hash.ComputeHash(bytes));
        }

        private static bool SamePath(string first, string second)
        {
            return Path.GetFullPath(first).TrimEnd('/', '\\').Equals(
                Path.GetFullPath(second).TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase);
        }

        private static bool WithinOrEqual(string path, string root)
        {
            return SamePath(path, root) || Path.GetFullPath(path).StartsWith(
                Path.GetFullPath(root).TrimEnd('/', '\\') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static void WriteFile(string path, byte[] bytes, bool replace = false)
        {
            var full = Path.GetFullPath(path);
            ResourcePathValidation.RejectLinks(full);
            var temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(flushToDisk: true);
                }

                if (replace)
                {
                    File.Replace(temporary, full, null);
                }
                else
                {
                    File.Move(temporary, full);
                }
            }
            finally
            {
                File.Delete(temporary);
            }
        }
    }

#if YL_ADDRESSABLES_5 || ENABLE_BINARY_CATALOG
    internal sealed class ResourceContentCatalogLinker : IUnityLinkerProcessor
    {
        public int callbackOrder => 0;

        public string GenerateAdditionalLinkXmlFile(BuildReport report, UnityLinkerBuildPipelineData data)
        {
            // Unity 不会直接消费 UPM 包目录里的 link.xml。通过正式构建回调交给 UnityLinker。
            var package = PackageInfo.FindForAssembly(typeof(ResourceContentCatalogLinker).Assembly);
#if YL_ADDRESSABLES_5
            const string FileName = "link.xml";
#else
            const string FileName = "link-addressables-1.xml";
#endif
            return package == null ? null : Path.Combine(package.resolvedPath, "Runtime/Systems/Resource/Updates", FileName);
        }
    }
#endif
}
