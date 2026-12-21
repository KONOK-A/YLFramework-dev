using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;

namespace YLFramework.Resource
{
    /// <summary>发布协议允许的制品类别。</summary>
    public enum ResourceContentArtifactKind
    {
        /// <summary>本版本启动时使用的官方 Addressables 目录。</summary>
        Catalog,
        /// <summary>由官方提供者加载的普通 AssetBundle。</summary>
        Bundle,
        /// <summary>将加密资源与密文制品关联的交付描述文件。</summary>
        EncryptedDescription,
        /// <summary>由内容扩展处理的密文制品。</summary>
        Ciphertext
    }

    /// <summary>一个逻辑路由的制品身份。验签后的清单包含已经核对的条目。</summary>
    public sealed class ResourceContentArtifact
    {
        /// <summary>保存一条制品描述并复制依赖列表。单独构造不会校验字段或赋予可信身份。</summary>
        /// <param name="route">清单内唯一的逻辑路由。</param>
        /// <param name="originReleaseId">产生该制品的发布标识。</param>
        /// <param name="source">带 install: 前缀的安装内路径或受信网络来源。</param>
        /// <param name="kind">协议定义的制品用途。</param>
        /// <param name="length">文件长度，单位为字节，须大于零。</param>
        /// <param name="sha256">文件内容的 SHA-256 摘要，使用 64 个小写十六进制字符。</param>
        /// <param name="dependencies">直接依赖的路由，null 表示无依赖。</param>
        public ResourceContentArtifact(string route, string originReleaseId, string source,
            ResourceContentArtifactKind kind, long length, string sha256, IEnumerable<string> dependencies = null)
        {
            Route = route;
            OriginReleaseId = originReleaseId;
            Source = source;
            Kind = kind;
            Length = length;
            Sha256 = sha256;
            Dependencies = Array.AsReadOnly(dependencies?.ToArray() ?? Array.Empty<string>());
        }

        /// <summary>在清单内查找和引用该制品的逻辑路由。</summary>
        public string Route
        {
            get;
        }
        /// <summary>制品的来源发布标识。复用旧制品时可与当前发布标识不同。</summary>
        public string OriginReleaseId
        {
            get;
        }
        /// <summary>取得文件的安装内来源或受信远端地址。</summary>
        public string Source
        {
            get;
        }
        /// <summary>决定文件用途和加载方式的协议类别。</summary>
        public ResourceContentArtifactKind Kind
        {
            get;
        }
        /// <summary>预期文件长度，单位为字节。</summary>
        public long Length
        {
            get;
        }
        /// <summary>用于核对文件内容的 SHA-256 十六进制摘要。</summary>
        public string Sha256
        {
            get;
        }
        /// <summary>直接依赖的制品路由快照，没有依赖时为空列表。</summary>
        public IReadOnlyList<string> Dependencies
        {
            get;
        }
    }

    /// <summary>公告序号与本地最高成功激活记录的关系。</summary>
    public enum ResourceContentSequenceComparison
    {
        /// <summary>序号低于本地最高成功序号，不得作为新公告接纳。</summary>
        Lower,
        /// <summary>序号与最高记录相同，但清单摘要不同。</summary>
        Conflict,
        /// <summary>序号和摘要均与最高记录一致。</summary>
        Same,
        /// <summary>序号高于本地最高记录，仍须单独检查公告是否过期。</summary>
        New
    }

    /// <summary>经过签名、目标及制品表校验的只读发布清单。</summary>
    public sealed partial class ResourceContentManifest
    {
        /// <summary>签名清单正文允许的最大字节数，不包括签名封装。</summary>
        public const int MaximumPayloadBytes = 8 * 1024 * 1024;
        /// <summary>包含签名标识和签名数据的封装字节上限。</summary>
        public const int MaximumSignatureEnvelopeBytes = 4 + 1 + ResourceContentManifestTrust.MaximumIdLength + 384;
        internal const int ProtocolVersion = 1;
        internal const string UtcFormat = "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'";

        private ResourceContentManifest(ResourceContentManifestTrust trust, string releaseId, long sequence,
            DateTimeOffset expiresAtUtc, string catalogRoute, string descriptionRoute, string digest,
            Dictionary<string, ResourceContentArtifact> artifacts, List<string> startupRoutes)
        {
            Application = trust.Application;
            Channel = trust.Channel;
            Platform = trust.Platform;
            Compatibility = trust.Compatibility;
            SettingsSha256 = trust.SettingsSha256;
            ReleaseId = releaseId;
            Sequence = sequence;
            ExpiresAtUtc = expiresAtUtc;
            CatalogRoute = catalogRoute;
            DescriptionRoute = descriptionRoute;
            Digest = digest;
            Artifacts = new ReadOnlyDictionary<string, ResourceContentArtifact>(artifacts);
            StartupRoutes = startupRoutes.AsReadOnly();
        }

        /// <summary>与本地信任配置一致的目标应用标识。</summary>
        public string Application
        {
            get;
        }
        /// <summary>清单所属的发布渠道，用于隔离版本记录。</summary>
        public string Channel
        {
            get;
        }
        /// <summary>本发布适用的 Player 平台标识。</summary>
        public string Platform
        {
            get;
        }
        /// <summary>与安装基线匹配的兼容性标识。</summary>
        public string Compatibility
        {
            get;
        }
        /// <summary>此次发布的标识，不用于比较版本先后。</summary>
        public string ReleaseId
        {
            get;
        }
        /// <summary>用于比较新旧的正整数发布序号。</summary>
        public long Sequence
        {
            get;
        }
        /// <summary>接纳新公告的 UTC 截止时间，已接纳的本地版本不据此失效。</summary>
        public DateTimeOffset ExpiresAtUtc
        {
            get;
        }
        /// <summary>清单绑定的 Addressables 启动设置文件摘要。</summary>
        public string SettingsSha256
        {
            get;
        }
        /// <summary>指向本版本唯一 Catalog 制品的路由。</summary>
        public string CatalogRoute
        {
            get;
        }
        /// <summary>可选的加密交付描述文件路由，无此文件时为 null。</summary>
        public string DescriptionRoute
        {
            get;
        }
        /// <summary>已验签清单原始正文的 SHA-256 小写十六进制摘要。</summary>
        public string Digest
        {
            get;
        }
        /// <summary>按精确逻辑路由索引的全部制品，含尚未准备的可选内容。</summary>
        public IReadOnlyDictionary<string, ResourceContentArtifact> Artifacts
        {
            get;
        }

        /// <summary>启动必需路由的传递闭包，包含 Catalog 和可选描述文件。</summary>
        public IReadOnlyList<string> StartupRoutes
        {
            get;
        }

        /// <summary>校验签名和目标。提供时间时，还要求新公告尚未过期。</summary>
        /// <param name="payload">原始 UTF-8 清单字节，长度须在 1 到 MaximumPayloadBytes 之间。</param>
        /// <param name="signatureEnvelope">对应正文的独立签名封装，含受信公钥标识。</param>
        /// <param name="trust">应用随 Player 预置的目标与信任配置。</param>
        /// <param name="announcementTimeUtc">接纳公告的时间，null 跳过过期检查，适用于读取已接受的版本。</param>
        /// <returns>已核对签名、目标、制品身份和依赖关系的清单。不会下载或核对制品文件。</returns>
        /// <exception cref="ArgumentNullException">未提供信任配置。</exception>
        /// <exception cref="InvalidDataException">正文、签名、目标或依赖无效，或指定时间已达截止时间。</exception>
        public static ResourceContentManifest Verify(byte[] payload, byte[] signatureEnvelope,
            ResourceContentManifestTrust trust, DateTimeOffset? announcementTimeUtc = null)
        {
            if (trust == null)
            {
                throw new ArgumentNullException(nameof(trust));
            }

            if (payload == null || payload.Length == 0 || payload.Length > MaximumPayloadBytes)
            {
                throw new InvalidDataException("Resource content manifest payload is outside its size bound.");
            }

            // 输入归调用者所有。用同一份快照验签、取摘要和解析。
            byte[] snapshot = (byte[])payload.Clone();
            byte[] digest = ResourceContentManifestSignature.Verify(snapshot, signatureEnvelope, trust);
            var manifest = Parse(snapshot, BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant(), trust);
            if (announcementTimeUtc.HasValue)
            {
                manifest.RequireUnexpiredAnnouncement(announcementTimeUtc.Value);
            }
            return manifest;
        }

        /// <summary>仅在接纳新公告时检查截止时间。</summary>
        /// <param name="nowUtc">用于接纳新公告的当前时间。</param>
        /// <exception cref="InvalidDataException">时间已达到或晚于公告截止时间。</exception>
        public void RequireUnexpiredAnnouncement(DateTimeOffset nowUtc)
        {
            if (nowUtc >= ExpiresAtUtc)
            {
                throw new InvalidDataException("Resource content announcement has expired.");
            }
        }

        /// <summary>将本清单与历史最高成功记录比较，回滚后仍按最高记录判断。</summary>
        /// <param name="highestSequence">最高成功激活序号，从未提交时传 0。</param>
        /// <param name="highestDigest">该序号对应的小写 SHA-256 摘要，序号为 0 时传 null。</param>
        /// <returns>序号较低、同序号冲突、完全相同或序号更高。</returns>
        /// <exception cref="ArgumentException">序号为负，或摘要格式与序号不匹配。</exception>
        public ResourceContentSequenceComparison CompareSequence(long highestSequence, string highestDigest)
        {
            if (highestSequence < 0 || (highestSequence == 0 ? highestDigest != null :
                !ResourceContentManifestTrust.IsSha256(highestDigest)))
            {
                throw new ArgumentException("Invalid highest resource content sequence and digest.");
            }

            if (Sequence < highestSequence)
            {
                return ResourceContentSequenceComparison.Lower;
            }
            if (Sequence > highestSequence)
            {
                return ResourceContentSequenceComparison.New;
            }
            return Digest == highestDigest ? ResourceContentSequenceComparison.Same : ResourceContentSequenceComparison.Conflict;
        }
    }
}
