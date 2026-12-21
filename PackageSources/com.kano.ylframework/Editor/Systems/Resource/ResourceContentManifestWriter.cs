using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using YLFramework.Resource;

namespace YLFramework.Editor.Resource
{
    /// <summary>在发布端生成内容清单的原始字节和独立的签名文件内容，由调用方负责保存及分发。</summary>
    public static class ResourceContentManifestWriter
    {
        /// <summary>将一份发布清单写成无 BOM 的 UTF-8 JSON，在内存中按路由排序制品、依赖和启动项。</summary>
        /// <param name="application">与 Player 信任配置一致的应用标识。</param>
        /// <param name="channel">本次内容所属的发布渠道。</param>
        /// <param name="platform">目标 Player 的平台标识，须与启动设置一致。</param>
        /// <param name="compatibility">用于匹配安装基线的兼容标识。</param>
        /// <param name="releaseId">本次发布的唯一标识。复用的制品可保留原发布标识。</param>
        /// <param name="sequence">供运行时判断版本先后的正整数。发布新内容时递增。</param>
        /// <param name="expiresAtUtc">公告失效时刻，写入前转换为 UTC。</param>
        /// <param name="settingsSha256">已封存的启动设置文件摘要，使用小写十六进制。</param>
        /// <param name="catalogRoute">指向本版本唯一 Catalog 制品的逻辑路由。</param>
        /// <param name="descriptionRoute">加密交付描述文件的路由。普通交付传 null。</param>
        /// <param name="artifacts">完整制品表，包含复用的旧制品和各项直接依赖。</param>
        /// <param name="startupRoutes">启动时额外需要的制品路由。无需额外制品时传空集合。</param>
        /// <returns>要提交给 <see cref="Sign"/> 并原样分发的字节。重新格式化 JSON 会改变签名所对应的内容。</returns>
        /// <remarks>这里只检查路由和来源格式。交付前还需按 Player 的信任配置核对完整清单。</remarks>
        /// <exception cref="ArgumentNullException">制品集合或启动路由集合为 null。</exception>
        /// <exception cref="InvalidDataException">路由或制品来源路径不符合清单协议。</exception>
        public static byte[] Serialize(string application, string channel, string platform, string compatibility,
            string releaseId, long sequence, DateTimeOffset expiresAtUtc, string settingsSha256, string catalogRoute,
            string descriptionRoute, IEnumerable<ResourceContentArtifact> artifacts, IEnumerable<string> startupRoutes)
        {
            if (artifacts == null)
            {
                throw new ArgumentNullException(nameof(artifacts));
            }
            if (startupRoutes == null)
            {
                throw new ArgumentNullException(nameof(startupRoutes));
            }

            ResourceContentManifestTrust.GetRoutePath(catalogRoute, allowLoopbackHttp: true);
            if (descriptionRoute != null)
            {
                ResourceContentManifestTrust.GetRoutePath(descriptionRoute, allowLoopbackHttp: true);
            }

            var rows = new JArray();
            foreach (var artifact in artifacts.OrderBy(value => value.Route, StringComparer.Ordinal))
            {
                ResourceContentManifestTrust.GetRoutePath(artifact.Route, allowLoopbackHttp: true);
                if (artifact.Source?.StartsWith(ResourceContentManifestTrust.InstallPrefix, StringComparison.Ordinal) == true)
                {
                    ResourceContentManifestTrust.RequireInstallationPath(artifact.Source.Substring(ResourceContentManifestTrust.InstallPrefix.Length));
                }
                else if (!Uri.TryCreate(artifact.Source, UriKind.Absolute, out var uri) ||
                    !ResourceContentManifestTrust.IsNetworkUri(uri, allowLoopbackHttp: true, directory: false))
                {
                    throw new InvalidDataException("Invalid resource content source URI: " + artifact.Source);
                }
                foreach (var dependency in artifact.Dependencies)
                {
                    ResourceContentManifestTrust.GetRoutePath(dependency, allowLoopbackHttp: true);
                }
                rows.Add(new JObject
                {
                    ["route"] = artifact.Route,
                    ["originReleaseId"] = artifact.OriginReleaseId,
                    ["source"] = artifact.Source,
                    ["kind"] = artifact.Kind.ToString(),
                    ["length"] = artifact.Length,
                    ["sha256"] = artifact.Sha256,
                    ["dependencies"] = new JArray(artifact.Dependencies.OrderBy(route => route, StringComparer.Ordinal))
                });
            }

            var roots = startupRoutes.OrderBy(route => route, StringComparer.Ordinal).ToArray();
            foreach (var route in roots)
            {
                ResourceContentManifestTrust.GetRoutePath(route, allowLoopbackHttp: true);
            }

            var manifest = new JObject
            {
                ["protocolVersion"] = ResourceContentManifest.ProtocolVersion,
                ["application"] = application,
                ["channel"] = channel,
                ["platform"] = platform,
                ["compatibility"] = compatibility,
                ["releaseId"] = releaseId,
                ["sequence"] = sequence,
                ["expiresAtUtc"] = expiresAtUtc.ToUniversalTime().ToString(ResourceContentManifest.UtcFormat,
                    CultureInfo.InvariantCulture),
                ["settingsSha256"] = settingsSha256,
                ["catalogRoute"] = catalogRoute,
                ["descriptionRoute"] = descriptionRoute,
                ["artifacts"] = rows,
                ["startupRoutes"] = new JArray(roots)
            };
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return utf8.GetBytes(manifest.ToString(Formatting.None));
        }

        /// <summary>对原始清单字节签名，返回包含签名标识的独立二进制封装。</summary>
        /// <param name="payload">原始清单，长度为 1 至 <see cref="ResourceContentManifest.MaximumPayloadBytes"/> 字节。</param>
        /// <param name="keyId">对应 Player 预置信任项的标识，命名规则见 <see cref="ResourceContentManifestTrust"/>。</param>
        /// <param name="signingKey">发布端用于签名的 RSA-3072 实例。方法只借用，仍由调用方释放。</param>
        /// <returns>与该份清单配套的签名文件内容，不包含清单本身。</returns>
        /// <exception cref="ArgumentException">清单字节数、标识格式或签名实例不符合要求。</exception>
        /// <exception cref="CryptographicException">提供的实例无法完成签名。</exception>
        public static byte[] Sign(byte[] payload, string keyId, RSA signingKey)
        {
            if (payload == null || payload.Length == 0 || payload.Length > ResourceContentManifest.MaximumPayloadBytes)
            {
                throw new ArgumentException("Resource content manifest payload is outside its size bound.", nameof(payload));
            }
            if (signingKey == null || signingKey.KeySize != 3072)
            {
                throw new ArgumentException("Expected an RSA-3072 private signing key.", nameof(signingKey));
            }

            byte[] signature = signingKey.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return ResourceContentManifestSignature.Envelope(keyId, signature);
        }
    }
}
