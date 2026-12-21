using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor.AddressableAssets.Build;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using YLFramework.Resource;

namespace YLFramework.Editor.Resource
{
    public static partial class ResourceContentUpdateAuthoring
    {
        /// <summary>读取本地 Addressables Catalog 的序列化内容，包括选装构建器所需的 Provider 注册信息。</summary>
        /// <param name="catalogPath">与当前 Addressables 目录格式匹配的未打包文件路径。</param>
        /// <returns>读取到的 Catalog 数据。此操作不会将它注册到正在运行的资源会话。</returns>
        /// <exception cref="InvalidDataException">目录格式与当前环境不匹配、官方二进制读取器失败，或未取得完整目录数据。</exception>
        /// <exception cref="InvalidOperationException">路径包含链接。</exception>
        /// <exception cref="IOException">直接读取 JSON 目录文件时发生文件访问错误。</exception>
        public static ContentCatalogData ReadCatalogData(string catalogPath)
        {
            ResourcePathValidation.RejectLinks(catalogPath);
            return ResourceContentCatalog.ReadCatalogData(catalogPath);
        }

        /// <summary>遍历本地 Catalog，按逻辑路由列出 Bundle 及其直接依赖。</summary>
        /// <param name="catalogPath">要检查的官方 Catalog 文件路径。</param>
        /// <param name="runtimeRoot">与此批数据对应的 Addressables 运行时根路径，用于将本地绝对地址还原为带占位符的逻辑路由。</param>
        /// <param name="extensionRoute">可选的位置映射。返回扩展负责的 Bundle 路由，非扩展位置须返回 null。</param>
        /// <returns>路由到直接依赖路由数组的只读映射。键为制品路由，不是业务资源地址。</returns>
        /// <exception cref="InvalidDataException">二进制目录读取失败、依赖图不合法或包含无法识别的加载方式。</exception>
        /// <exception cref="IOException">直接读取 JSON 目录文件时发生文件访问错误。</exception>
        /// <exception cref="InvalidOperationException">路径包含链接。</exception>
        public static IReadOnlyDictionary<string, string[]> InspectCatalog(string catalogPath, string runtimeRoot,
            Func<IResourceLocation, string> extensionRoute = null)
        {
            ResourcePathValidation.RejectLinks(catalogPath);
            return ResourceContentCatalog.ReadLocal(catalogPath).Inspect(runtimeRoot, extensionRoute);
        }

        /// <summary>核对候选 Catalog 是否仅使用基线允许的资产类型、内建路由和 Provider 能力。</summary>
        /// <param name="catalogPath">候选更新的 Catalog 文件路径。</param>
        /// <param name="baselineCatalogPath">原 Player 随附的基线 Catalog 文件路径。</param>
        /// <param name="runtimeRoot">与此批数据对应的 Addressables 运行时根路径，用于将本地绝对地址还原为带占位符的逻辑路由。</param>
        /// <param name="additionalAssetTypes">原 Player 另行支持的资产类型。默认仅接受基线已用的类型，此参数不会为 Player 安装新类型。</param>
        /// <param name="extensionRoute">候选目录的扩展路由映射。未接管的位置返回 null，普通交付可省略。</param>
        /// <param name="baselineExtensionRoute">基线目录自己的扩展路由映射。默认不使用扩展，不会自动沿用候选映射。</param>
        /// <remarks>检查成功只说明目录具备所需的声明和依赖关系，不执行 Player 加载。</remarks>
        /// <exception cref="InvalidDataException">二进制目录读取失败、目录或依赖图无效，或候选超出基线能力。</exception>
        /// <exception cref="IOException">直接读取基线或候选 JSON 目录文件时发生文件访问错误。</exception>
        /// <exception cref="InvalidOperationException">目录路径包含链接。</exception>
        public static void RequireCompatibleCatalog(string catalogPath, string baselineCatalogPath, string runtimeRoot,
            IEnumerable<Type> additionalAssetTypes = null, Func<IResourceLocation, string> extensionRoute = null,
            Func<IResourceLocation, string> baselineExtensionRoute = null)
        {
            ResourcePathValidation.RejectLinks(catalogPath);
            ResourcePathValidation.RejectLinks(baselineCatalogPath);
            var baseline = ResourceContentCatalog.ReadLocal(baselineCatalogPath);
            baseline.Inspect(runtimeRoot, baselineExtensionRoute);
            var candidate = ResourceContentCatalog.ReadLocal(catalogPath);
            candidate.Inspect(runtimeRoot, extensionRoute);
            candidate.RequireCompatibleWith(baseline, additionalAssetTypes);
        }

        /// <summary>核对普通交付的安装文件与本次官方构建输出，生成供基线清单使用的完整制品表。</summary>
        /// <param name="baseline">带全量构建报告的基线，须在产生该报告的编辑器进程内调用。</param>
        /// <param name="runtimeRoot">与此批数据对应的 Addressables 运行时根路径，用于将本地绝对地址还原为带占位符的逻辑路由。</param>
        /// <param name="installRoot">用于定位已安装 Catalog 和全部 Bundle 的共同根目录。</param>
        /// <param name="releaseId">本次安装基线的发布标识，不能以点号结尾。</param>
        /// <param name="catalogRelativePath">相对安装根目录的 Catalog 文件路径。</param>
        /// <param name="bundleRelativePaths">以 Catalog 中的每个 Bundle 逻辑路由为键，以其安装相对路径为值。</param>
        /// <returns>以 Catalog 开头、随后按路由排序的 Bundle 制品表。只清点文件，不复制或上传。</returns>
        /// <exception cref="ArgumentNullException">未提供基线或 Bundle 路径表。</exception>
        /// <exception cref="ArgumentException">发布标识无效。</exception>
        /// <exception cref="InvalidOperationException">基线没有原构建报告，或路径包含链接。</exception>
        /// <exception cref="InvalidDataException">归档、路由、已安装的文件或实际构建输出不匹配。</exception>
        /// <exception cref="IOException">所需的文件不存在或无法读取。</exception>
        public static IReadOnlyList<ResourceContentArtifact> DescribeInstalledArtifacts(ResourceContentBaseline baseline,
            string runtimeRoot, string installRoot, string releaseId, string catalogRelativePath,
            IReadOnlyDictionary<string, string> bundleRelativePaths)
        {
            if (baseline == null)
            {
                throw new ArgumentNullException(nameof(baseline));
            }
            if (bundleRelativePaths == null)
            {
                throw new ArgumentNullException(nameof(bundleRelativePaths));
            }
            if (baseline.Build == null)
            {
                throw new InvalidOperationException("Describe installed baseline artifacts in the Editor process that produced A.");
            }

            RequireReleaseId(releaseId);
            VerifyArchive(baseline);
            var catalogPath = InstalledPath(installRoot, catalogRelativePath);
            using var catalogRead = File.OpenRead(catalogPath);
            var catalog = ResourceContentCatalog.ReadLocal(catalogPath);
            var routes = catalog.Inspect(runtimeRoot);
            var outputs = OfficialBundleOutputs(baseline.Build.Result);
            if (routes.Count != bundleRelativePaths.Count)
            {
                throw new InvalidDataException("The installed bundle inventory differs from the baseline Catalog.");
            }

            var installedCatalog = InstalledArtifact(baseline.CatalogRoute, catalogRelativePath, catalogPath,
                releaseId, ResourceContentArtifactKind.Catalog, null);
            if (installedCatalog.Sha256 != baseline.CatalogSha256)
            {
                throw new InvalidDataException("The installed baseline Catalog differs from the sealed official Catalog.");
            }
            var artifacts = new List<ResourceContentArtifact> { installedCatalog };
            foreach (var pair in routes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (!bundleRelativePaths.TryGetValue(pair.Key, out var relative))
                {
                    throw new InvalidDataException("An installed baseline Bundle is missing: " + pair.Key);
                }
                var path = InstalledPath(installRoot, relative);
                var official = FindOfficialBundle(outputs, pair.Key, catalog.GetOrdinaryBundleRequest(pair.Key));
                var artifact = InstalledArtifact(pair.Key, relative, path, releaseId, ResourceContentArtifactKind.Bundle, pair.Value);
                if (!SamePath(path, official) && artifact.Sha256 != Sha256File(official))
                {
                    throw new InvalidDataException("An installed baseline Bundle differs from the official build output: " + pair.Key);
                }
                artifacts.Add(artifact);
            }
            return artifacts.AsReadOnly();
        }

        /// <summary>核对普通内容更新，暂存新的 Catalog 和需要发布的 Bundle，返回包含复用项的完整制品表。</summary>
        /// <param name="update">基于原 Player 构建的更新，须能访问本次官方输出。</param>
        /// <param name="installedBaseline">与更新基线匹配、已经验证的普通安装清单。</param>
        /// <param name="runtimeRoot">与此批数据对应的 Addressables 运行时根路径，用于将本地绝对地址还原为带占位符的逻辑路由。</param>
        /// <param name="releaseId">新发布标识，须与安装基线不同，且不能以点号结尾。</param>
        /// <param name="stagingRoot">已有的私有暂存目录，须与 Assets、构建输出、更新目录和基线归档分开。</param>
        /// <param name="immutableDownloadRoot">对应暂存根的 HTTPS 目录，须以斜杠结尾。HTTP 仅接受 127.0.0.1。</param>
        /// <param name="additionalAssetTypes">原 Player 另行支持的资产类型。默认仅接受基线已用的类型，此参数不会为 Player 安装新类型。</param>
        /// <returns>新清单所需的全部制品。复用项保留原发布标识和来源，依赖列表按更新后的 Catalog 填写。</returns>
        /// <remarks>文件按内容摘要命名。已存在的同名文件须与本次内容一致。操作不上传文件，失败时可能已有部分制品落盘。</remarks>
        /// <exception cref="ArgumentNullException">更新构建或已安装清单为 null。</exception>
        /// <exception cref="ArgumentException">发布标识或下载根地址格式不符合要求。</exception>
        /// <exception cref="InvalidDataException">基线与清单不一致、目录不兼容、发布标识重复或无法匹配官方构建产物。</exception>
        /// <exception cref="InvalidOperationException">路径包含链接。</exception>
        /// <exception cref="IOException">暂存位置不符合要求、同名文件内容不同或文件读写失败。</exception>
        public static IReadOnlyList<ResourceContentArtifact> StageUpdateArtifacts(ResourceContentUpdateBuild update,
            ResourceContentManifest installedBaseline, string runtimeRoot, string releaseId, string stagingRoot,
            Uri immutableDownloadRoot, IEnumerable<Type> additionalAssetTypes = null)
        {
            if (update == null)
            {
                throw new ArgumentNullException(nameof(update));
            }
            if (installedBaseline == null)
            {
                throw new ArgumentNullException(nameof(installedBaseline));
            }

            RequireReleaseId(releaseId);
            if (!ResourceContentManifestTrust.IsNetworkUri(immutableDownloadRoot, allowLoopbackHttp: true, directory: true))
            {
                throw new ArgumentException("Provide the canonical immutable HTTPS object root.", nameof(immutableDownloadRoot));
            }
            var objectDirectory = "objects/" + releaseId + "/";
            // 先用最长的预期后缀验证下载地址，避免复制到一半才发现路径无效。
            if (!ResourceContentManifestTrust.IsNetworkUri(new Uri(immutableDownloadRoot,
                    objectDirectory + new string('0', 64) + ".bundle"), allowLoopbackHttp: true, directory: false))
            {
                throw new ArgumentException("The download root or release ID produces an invalid resource content source path.",
                    nameof(immutableDownloadRoot));
            }
            var stage = Path.GetFullPath(stagingRoot);
            ResourcePathValidation.RejectLinks(stage);
            if (!Directory.Exists(stage) || WithinOrEqual(stage, Application.dataPath) ||
                WithinOrEqual(stage, Addressables.BuildPath) || WithinOrEqual(stage, Path.GetDirectoryName(update.CatalogPath)) ||
                WithinOrEqual(stage, Path.GetDirectoryName(update.Baseline.ReceiptPath)))
            {
                throw new IOException("Choose an existing private staging directory separated from the build and Player baseline outputs.");
            }

            var baseline = update.Baseline;
            VerifyArchive(baseline);
            if (installedBaseline.DescriptionRoute != null || installedBaseline.SettingsSha256 != baseline.StartupSettingsSha256 ||
                installedBaseline.CatalogRoute != baseline.CatalogRoute ||
                installedBaseline.Artifacts[installedBaseline.CatalogRoute].Sha256 != baseline.CatalogSha256 ||
                installedBaseline.ReleaseId == releaseId)
            {
                throw new InvalidDataException("Use the signed ordinary Player baseline and a distinct release identity.");
            }
            ResourcePathValidation.RejectLinks(update.CatalogPath);
            using var catalogRead = File.OpenRead(update.CatalogPath);
            var previous = ResourceContentCatalog.ReadLocal(baseline.CatalogPath);
            previous.Inspect(runtimeRoot);
            previous.RequireManifest(installedBaseline);
            var candidate = ResourceContentCatalog.ReadLocal(update.CatalogPath);
            var routes = candidate.Inspect(runtimeRoot);
            candidate.RequireCompatibleWith(previous, additionalAssetTypes);
            foreach (var route in routes.Keys)
            {
                ResourceContentManifestTrust.GetRoutePath(route, allowLoopbackHttp: true);
            }
            var outputs = OfficialBundleOutputs(update.Build.Result);

            var artifacts = new List<ResourceContentArtifact>
            {
                StageFile(update.CatalogPath, baseline.CatalogRoute, ResourceContentArtifactKind.Catalog, null)
            };
            foreach (var pair in routes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                var request = candidate.GetOrdinaryBundleRequest(pair.Key);
                installedBaseline.Artifacts.TryGetValue(pair.Key, out var prior);
                if (prior != null && MatchesRequest(request, previous.GetOrdinaryBundleRequest(pair.Key)))
                {
                    artifacts.Add(ReuseArtifact(prior, pair.Value));
                    continue;
                }

                var path = FindOfficialBundle(outputs, pair.Key, request);
                // 裁掉下载参数后，只凭文件名无法判定是否可复用。把原制品交给暂存步骤，按实际构建文件的长度和摘要复核。
                artifacts.Add(StageFile(path, pair.Key, ResourceContentArtifactKind.Bundle, pair.Value,
                    request == null ? prior : null));
            }
            return artifacts.AsReadOnly();

            ResourceContentArtifact StageFile(string source, string route, ResourceContentArtifactKind kind,
                IEnumerable<string> dependencies, ResourceContentArtifact prior = null)
            {
                using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (input.Length == 0)
                {
                    throw new InvalidDataException("An empty file cannot be staged for content delivery: " + source);
                }
                var sha256 = ResourceContentFileIO.Hash(input);
                if (prior != null && prior.Length == input.Length && prior.Sha256 == sha256)
                {
                    return ReuseArtifact(prior, dependencies);
                }
                var relative = objectDirectory + sha256 + Path.GetExtension(route);
                var destination = Path.Combine(stage, relative);
                ResourcePathValidation.RejectLinks(destination);
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    if (!File.Exists(destination))
                    {
                        input.Position = 0;
                        using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            input.CopyTo(output);
                            output.Flush(flushToDisk: true);
                        }
                        if (new FileInfo(temporary).Length != input.Length || Sha256File(temporary) != sha256)
                        {
                            throw new IOException("The copied content object differs from the build output.");
                        }
                        File.Move(temporary, destination);
                    }
                    else if (new FileInfo(destination).Length != input.Length || Sha256File(destination) != sha256)
                    {
                        throw new IOException("An existing immutable content object differs from the staged bytes.");
                    }
                }
                finally
                {
                    File.Delete(temporary);
                }

                return new ResourceContentArtifact(route, releaseId, new Uri(immutableDownloadRoot, relative).AbsoluteUri,
                    kind, input.Length, sha256, dependencies);
            }
        }

        private static ResourceContentArtifact ReuseArtifact(ResourceContentArtifact prior, IEnumerable<string> dependencies) =>
            new ResourceContentArtifact(prior.Route, prior.OriginReleaseId, prior.Source, prior.Kind, prior.Length, prior.Sha256, dependencies);

        private static bool MatchesRequest(AssetBundleRequestOptions next, AssetBundleRequestOptions previous)
        {
            return next != null && previous != null && !string.IsNullOrEmpty(next.Hash) && next.Hash == previous.Hash && next.Crc == previous.Crc &&
                next.BundleSize == previous.BundleSize && next.BundleName == previous.BundleName;
        }

        private static ILookup<string, AddressablesPlayerBuildResult.BundleBuildResult> OfficialBundleOutputs(
            AddressablesPlayerBuildResult build)
        {
            return build.AssetBundleBuildResults.Where(output => File.Exists(output.FilePath))
                .ToLookup(output => Path.GetFileName(output.FilePath), StringComparer.OrdinalIgnoreCase);
        }

        private static string FindOfficialBundle(ILookup<string, AddressablesPlayerBuildResult.BundleBuildResult> outputs,
            string route, AssetBundleRequestOptions request)
        {
            // Packed/SBP 在 BuildResult 记录 CRC，Unity 原生 CRC 查询并不读取所有 SBP 归档。
            var matching = outputs[Path.GetFileName(route)].Where(output =>
                request == null || (string.IsNullOrEmpty(request.Hash) || string.Equals(output.Hash, request.Hash, StringComparison.OrdinalIgnoreCase)) &&
                (request.Crc == 0 || request.Crc == output.Crc)).ToArray();
            if (matching.Length != 1)
            {
                throw new InvalidDataException("Expected one official output matching the Catalog Bundle identity: " + route);
            }
            var path = matching[0].FilePath;
            ResourcePathValidation.RejectLinks(path);
            var size = new FileInfo(path).Length;
            if (size == 0 || (request != null && request.BundleSize > 0 && request.BundleSize != size))
            {
                throw new InvalidDataException("The official Bundle size differs from the Catalog: " + route);
            }
            return path;
        }

        private static void RequireReleaseId(string releaseId)
        {
            if (!ResourceContentManifestTrust.IsId(releaseId) || releaseId.EndsWith(".", StringComparison.Ordinal))
            {
                throw new ArgumentException("Provide a valid immutable release identifier.", nameof(releaseId));
            }
        }

        private static string InstalledPath(string installRoot, string relative)
        {
            ResourceContentManifestTrust.RequireInstallationPath(relative);
            string full = Path.GetFullPath(Path.Combine(installRoot, relative));
            if (!WithinOrEqual(full, installRoot) || SamePath(full, installRoot))
            {
                throw new InvalidDataException("The installation artifact is outside the selected installation root.");
            }
            ResourcePathValidation.RejectLinks(full);
            if (!File.Exists(full))
            {
                throw new FileNotFoundException("Missing installation artifact.", full);
            }
            return full;
        }

        private static ResourceContentArtifact InstalledArtifact(string route, string relative, string path, string releaseId,
            ResourceContentArtifactKind kind, IEnumerable<string> dependencies)
        {
            var routePath = ResourceContentManifestTrust.GetRoutePath(route, allowLoopbackHttp: true);
            if (Path.GetExtension(routePath) != Path.GetExtension(relative))
            {
                throw new InvalidDataException("The installation artifact extension does not match its Catalog route.");
            }
            return new ResourceContentArtifact(route, releaseId, ResourceContentManifestTrust.InstallPrefix + relative, kind,
                new FileInfo(path).Length, Sha256File(path), dependencies);
        }
    }
}
