using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Version = YLFramework.Resource.ResourceContentStore.Version;

namespace YLFramework.Resource
{
    /// <summary>对受信入口公告的检查结果，不代表任何版本已经切换。</summary>
    public enum ResourceContentCheckStatus
    {
        /// <summary>公告通过检查且序号更高，可交给同一服务准备。</summary>
        Available,
        /// <summary>公告与最高成功记录相同，回滚后也不会自动重新激活该版本。</summary>
        NoUpdate,
        /// <summary>公告或传输未通过检查，详见结果中的拒绝类别。</summary>
        Rejected
    }

    /// <summary>区分公告不被接纳的原因。</summary>
    public enum ResourceContentRejection
    {
        /// <summary>公告序号低于本地最高成功激活序号。</summary>
        Replay,
        /// <summary>公告沿用最高成功序号但清单摘要不同。</summary>
        SequenceConflict,
        /// <summary>公告格式、签名、目标、扩展条件或新版本有效期不符合要求。</summary>
        InvalidAnnouncement,
        /// <summary>公告传输超时或发生网络、读取错误。</summary>
        Transport
    }

    /// <summary>一次受信发布检查的结果。可准备的候选固定了验签时的载荷。</summary>
    public sealed class ResourceContentCheckResult
    {
        internal ResourceContentCheckResult(ResourceContentCheckStatus status, ResourceContentManifest manifest = null,
            ResourceContentRejection? rejection = null, string detail = null, ResourceContentUpdates owner = null,
            byte[] announcement = null)
        {
            Status = status;
            Manifest = manifest;
            Rejection = rejection;
            Detail = detail;
            Owner = owner;
            Announcement = announcement;
        }

        /// <summary>是否存在可准备的新公告，或本轮检查被拒绝。</summary>
        public ResourceContentCheckStatus Status
        {
            get;
        }
        /// <summary>通过解析的清单。重放或序号冲突时仍可查看，其他拒绝情况可为 null。</summary>
        public ResourceContentManifest Manifest
        {
            get;
        }
        /// <summary>被拒绝时的分类，未被拒绝时为 null。</summary>
        public ResourceContentRejection? Rejection
        {
            get;
        }
        /// <summary>拒绝原因的诊断文本，未被拒绝时为 null。</summary>
        public string Detail
        {
            get;
        }
        internal ResourceContentUpdates Owner
        {
            get;
        }
        internal byte[] Announcement
        {
            get;
        }
    }

    /// <summary>按应用和渠道持久提交的版本记录。</summary>
    public sealed class ResourceContentStateSnapshot
    {
        internal ResourceContentStateSnapshot(ResourceContentStore.State state)
        {
            Generation = state.Generation;
            ActiveSequence = state.Active.Sequence;
            ActiveDigest = state.Active.Digest;
            PreviousSequence = state.Previous?.Sequence;
            PreviousDigest = state.Previous?.Digest;
            HighestSequence = state.HighestSequence;
            HighestDigest = state.HighestDigest;
        }

        /// <summary>持久记录的提交代次。回滚也会产生新代次。</summary>
        public long Generation
        {
            get;
        }
        /// <summary>已提交的活动版本序号，可能与其他进程启动时选定的版本不同。</summary>
        public long ActiveSequence
        {
            get;
        }
        /// <summary>已提交的活动版本清单摘要。</summary>
        public string ActiveDigest
        {
            get;
        }
        /// <summary>可供回滚的上一版本序号，无回滚点时为 null。</summary>
        public long? PreviousSequence
        {
            get;
        }
        /// <summary>上一版本的清单摘要，无回滚点时为 null。</summary>
        public string PreviousDigest
        {
            get;
        }
        /// <summary>历史最高成功激活序号，准备候选不会推进，回滚不会降低。</summary>
        public long HighestSequence
        {
            get;
        }
        /// <summary>历史最高成功激活序号对应的清单摘要。</summary>
        public string HighestDigest
        {
            get;
        }
    }

    /// <summary>检查签名公告、准备制品并安排下次启动使用的版本。</summary>
    /// <remarks>在 Unity 主线程创建并交给 ResourceStartup，在任何其他 Addressables 使用者之前启动。
    /// 当前进程只选择一次目录。除 ReadState 和 InspectCacheAsync 外，版本操作都需要签名会话已启动。
    /// 写入操作争用同一应用和渠道的记录时报告 Busy，取消只中断仍可取消的步骤，不撤销已完成的文件发布。</remarks>
    public sealed partial class ResourceContentUpdates
    {
        internal const string BaselineManifest = "yl-content-manifest.json";
        internal const string BaselineSignature = "yl-content-manifest.sig";
        internal const string SettingsName = "settings.json";
        private const int MaximumAnnouncementBytes = 12 * 1024 * 1024;
        private const string InstalledPrefix = "install:";
        private const int CopyBufferBytes = 128 * 1024;
        private static readonly HttpClient _http = new(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
#if YL_RESOURCE_PUBLIC_DELIVERY_PROBE
            Proxy = ResourceContentAcceptanceAccess.Proxy,
#endif
        });
        private static readonly UTF8Encoding _utf8 =
            new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        private readonly ResourceContentStore _store;
        private readonly ResourceContentManifestTrust _trust;
        private readonly Uri _announcementUri;
        private readonly IResourceContentExtension _extension;
        private readonly Type[] _additionalAssetTypes;
        private readonly string _installRoot;

        private Boot _serving;
        private ResourceContentManifest _installed;

        /// <summary>按当前 Player 的信任配置、公告入口和应用自有存储目录创建版本服务。</summary>
        /// <remarks>当前版本使用本地 Win64 文件系统。可选 assetTypes 应为本应用已保留在 Player 中的资源类型。</remarks>
        /// <param name="trust">与安装基线匹配的目标及受信来源配置。</param>
        /// <param name="announcementUri">位于受信目录内的完整公告地址。</param>
        /// <param name="storageDirectory">应用自有的本地存储根，与安装内容目录互不包含。重新封存的 Player 基线应选新目录。</param>
        /// <param name="extension">随 Player 安装的内容扩展，普通内容可省略。</param>
        /// <param name="assetTypes">补丁允许新增且 Player 已保留的 Unity 对象类型，null 不增加类型。</param>
        /// <exception cref="ArgumentNullException">未提供信任配置。</exception>
        /// <exception cref="InvalidDataException">公告地址不在受信来源内。</exception>
        /// <exception cref="ArgumentException">存储目录不合要求或附加类型无效。</exception>
        /// <exception cref="InvalidOperationException">未在 Unity 主线程创建。</exception>
        public ResourceContentUpdates(ResourceContentManifestTrust trust, Uri announcementUri, string storageDirectory,
            IResourceContentExtension extension = null, IEnumerable<Type> assetTypes = null)
        {
            ResourceSystem.CheckStartupThread();
            _trust = trust ?? throw new ArgumentNullException(nameof(trust));
            _trust.RequireTrustedSource(announcementUri);
            _announcementUri = announcementUri;
            _installRoot = Path.GetFullPath(Path.Combine(Application.streamingAssetsPath, "aa"));
            _store = new ResourceContentStore(storageDirectory, trust.Application, trust.Channel);
            if (IsWithin(_store.Root, _installRoot) || IsWithin(_installRoot, _store.Root))
            {
                throw new ArgumentException("The update storage and installed content directories must be independent.", nameof(storageDirectory));
            }

            _extension = extension;
            _additionalAssetTypes = (assetTypes ?? Array.Empty<Type>()).Distinct().ToArray();
            if (_additionalAssetTypes.Any(type => type == null || !typeof(UnityEngine.Object).IsAssignableFrom(type)))
            {
                throw new ArgumentException("Additional asset types must be supported Unity object types.", nameof(assetTypes));
            }
        }

        /// <summary>读取当前持久记录。记录损坏时报告错误。</summary>
        /// <returns>本应用和渠道已提交的持久记录。尚无记录时为 null，不包含未激活的候选。</returns>
        public ResourceContentStateSnapshot ReadState()
        {
            if (!Directory.Exists(_store.Root))
            {
                return null;
            }
            using var directory = ResourceContentFileIO.PinDirectory(_store.Root, create: false);
            var state = _store.ReadState();
            return state == null ? null : new ResourceContentStateSnapshot(state);
        }

        /// <summary>检查唯一受信入口，读取一份新的完整签名候选。</summary>
        /// <param name="cancellation">取消公告读取。调用方主动取消不会被当成传输拒绝。</param>
        /// <returns>可准备、无更新或被拒绝的结果。被拒绝时检查 Rejection，不能只凭 Manifest 判断可用性。</returns>
        /// <exception cref="ResourceException">签名会话未启动或已提交的版本记录丢失。</exception>
        /// <exception cref="OperationCanceledException">调用方取消了检查。</exception>
        public async Task<ResourceContentCheckResult> CheckAsync(CancellationToken cancellation = default)
        {
            RequireServing();
            byte[] announcement;
            try
            {
                using var timeout = CreateTransferDeadline(cancellation);
                using var response = await GetAsync(_announcementUri, timeout.Token).ConfigureAwait(false);
                using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                announcement = await ReadBoundedAsync(stream, MaximumAnnouncementBytes, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                return new ResourceContentCheckResult(ResourceContentCheckStatus.Rejected,
                    rejection: ResourceContentRejection.Transport, detail: "The update announcement request timed out.");
            }
            catch (Exception error) when (error is HttpRequestException || error is IOException && !(error is InvalidDataException))
            {
                return new ResourceContentCheckResult(ResourceContentCheckStatus.Rejected,
                    rejection: ResourceContentRejection.Transport, detail: error.Message);
            }
            catch (InvalidDataException error)
            {
                return RejectAnnouncement(error);
            }

            ResourceContentManifest manifest;
            try
            {
                manifest = ReadAnnouncement(announcement);
                RequireExtension(manifest);
            }
            catch (Exception error) when (error is InvalidDataException || error is JsonException || error is FormatException ||
                error is DecoderFallbackException)
            {
                return RejectAnnouncement(error);
            }

            var state = _store.ReadState();
            if (state == null)
            {
                throw new ResourceException(ResourceError.UpdateFailed, "The committed content record disappeared.");
            }
            switch (manifest.CompareSequence(state.HighestSequence, state.HighestDigest))
            {
                case ResourceContentSequenceComparison.Lower:
                    return new ResourceContentCheckResult(ResourceContentCheckStatus.Rejected, manifest,
                        ResourceContentRejection.Replay, "The sequence precedes the highest successfully activated release.");
                case ResourceContentSequenceComparison.Conflict:
                    return new ResourceContentCheckResult(ResourceContentCheckStatus.Rejected, manifest,
                        ResourceContentRejection.SequenceConflict, "The release sequence was already committed with a different manifest.");
                case ResourceContentSequenceComparison.Same:
                    return new ResourceContentCheckResult(ResourceContentCheckStatus.NoUpdate, manifest);
                default:
                    try
                    {
                        manifest.RequireUnexpiredAnnouncement(DateTimeOffset.UtcNow);
                    }
                    catch (InvalidDataException error)
                    {
                        return RejectAnnouncement(error);
                    }
                    return new ResourceContentCheckResult(ResourceContentCheckStatus.Available, manifest, owner: this,
                        announcement: announcement);
            }
        }

        private static ResourceContentCheckResult RejectAnnouncement(Exception error) =>
            new(ResourceContentCheckStatus.Rejected, rejection: ResourceContentRejection.InvalidAnnouncement, detail: error.Message);

        /// <summary>准备候选版本启动所需的制品及其依赖，供下次启动尝试。当前进程继续使用已选版本。</summary>
        /// <param name="candidate">本服务 CheckAsync 返回的 Available 结果。准备时重新核对序号和有效期。</param>
        /// <param name="cancellation">取消本次准备，不切换当前会话。</param>
        /// <returns>写入激活计划后完成的任务。若候选已成为最高成功版本则直接完成。</returns>
        /// <remarks>参数和准备错误由任务报告。已登记且仍匹配当前版本的回滚计划优先，不会被本次准备覆盖。</remarks>
        /// <exception cref="ArgumentException">候选为空、不可准备或来自另一个服务。</exception>
        /// <exception cref="InvalidDataException">新公告已过期或内容校验未通过。</exception>
        /// <exception cref="ResourceException">会话未启动、写入冲突、版本基线过期或存储不足等准备错误。</exception>
        public Task PrepareAsync(ResourceContentCheckResult candidate, CancellationToken cancellation = default) =>
            Task.Run(() => PrepareCandidateAsync(candidate, cancellation), cancellation);

        private async Task PrepareCandidateAsync(ResourceContentCheckResult candidate, CancellationToken cancellation)
        {
            RequireServing();
            if (candidate == null || candidate.Status != ResourceContentCheckStatus.Available || !ReferenceEquals(candidate.Owner, this))
            {
                throw new ArgumentException("Prepare requires an available candidate returned by this service.", nameof(candidate));
            }

            using var directory = ResourceContentFileIO.PinDirectory(_store.Root, create: false);
            using var writer = AcquireWriter();
            var state = RequireState(writer);
            var journal = writer.ReadJournal();
            var manifest = candidate.Manifest;
            var comparison = manifest.CompareSequence(state.HighestSequence, state.HighestDigest);
            if (comparison == ResourceContentSequenceComparison.Same)
            {
                return;
            }
            if (comparison != ResourceContentSequenceComparison.New)
            {
                throw new ResourceException(ResourceError.StaleBase, "The candidate no longer advances the committed sequence.");
            }
            manifest.RequireUnexpiredAnnouncement(DateTimeOffset.UtcNow);
            using var preparation = TrackCachePreparation(manifest, manifest.StartupRoutes, publishesManifest: true);
            try
            {
                using var objects = ResourceContentFileIO.PinDirectory(ObjectsRoot, create: true);
                await PrepareFileSetAsync(manifest, manifest.StartupRoutes,
                    candidate.Announcement.LongLength + 2L * ResourceContentStore.MaxRecordBytes, cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                SaveAnnouncement(manifest.Digest, candidate.Announcement);

                var version = VersionOf(manifest);
                writer.WriteJournal(new ResourceContentStore.Journal(version,
                    new ResourceContentStore.Intent(version, state.Generation, state.Active),
                    journal.Rollback, attempt: null), cancellation);
            }
            catch (IOException error) when (IsDiskFull(error))
            {
                throw DiskFull(error);
            }
        }

        /// <summary>为当前冻结版本补齐可选制品及其签名依赖。无需处理其它可选章节。</summary>
        /// <param name="artifactRoutes">当前进程所选清单内的制品路由，调用时复制。不能传入业务地址或标签代替路由。</param>
        /// <param name="cancellation">取消本轮准备，已就绪的内容仍可使用。</param>
        /// <returns>所列制品及依赖均已验证并由当前会话持有时完成的任务。</returns>
        /// <exception cref="ArgumentNullException">路由集合为 null，调用时立即抛出。</exception>
        /// <exception cref="ArgumentException">任务处理到不属于所选清单的路由。</exception>
        /// <exception cref="ResourceException">会话未启动、写入冲突、记录不可用或存储不足等准备错误。</exception>
        public Task PrepareActiveAsync(IEnumerable<string> artifactRoutes, CancellationToken cancellation = default)
        {
            if (artifactRoutes == null)
            {
                throw new ArgumentNullException(nameof(artifactRoutes));
            }
            string[] routes = artifactRoutes.ToArray();
            return Task.Run(() =>
            {
                var serving = RequireServing();
                var expanded = ExpandArtifactRoutes(serving.Manifest, routes, cancellation);
                return PrepareActiveCoreAsync(serving, expanded, null, cancellation);
            }, cancellation);
        }

        internal Task PrepareActiveKeysAsync(string[] keys, ResourceDownloadTracker tracker, CancellationToken cancellation)
        {
            // 定位和扩展路由必须在主线程完成，只将已展开的签名依赖交给文件工作线程。
            var serving = RequireServing();
            var routes = serving.GetArtifactRoutes(keys);
            serving.CheckUnchanged();
            return Task.Run(() => PrepareActiveCoreAsync(serving, routes, tracker, cancellation), cancellation);
        }

        private async Task PrepareActiveCoreAsync(Boot serving, HashSet<string> routes,
            ResourceDownloadTracker tracker, CancellationToken cancellation)
        {

            using var directory = ResourceContentFileIO.PinDirectory(_store.Root, create: false);
            using var writer = AcquireWriter();
            // 另一进程可以提交新版本，当前进程仍从自己的已签清单准备并锁定制品。
            RequireState(writer);
            using var preparation = TrackCachePreparation(serving.Manifest, routes);
            try
            {
                using var objects = ResourceContentFileIO.PinDirectory(ObjectsRoot, create: true);
                await PrepareFileSetAsync(serving.Manifest, routes, recordReserve: 0, cancellation, tracker)
                    .ConfigureAwait(false);
            }
            catch (IOException error) when (IsDiskFull(error))
            {
                throw DiskFull(error);
            }
            foreach (var route in routes)
            {
                var artifact = serving.Manifest.Artifacts[route];
                serving.Files.Pin(artifact, ResolveFile(artifact, _installed), cancellation);
            }
        }

        private static HashSet<string> ExpandArtifactRoutes(ResourceContentManifest manifest, IEnumerable<string> roots,
            CancellationToken cancellation = default)
        {
            var routes = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Queue<string>(roots);
            while (pending.Count != 0)
            {
                cancellation.ThrowIfCancellationRequested();
                var route = pending.Dequeue();
                if (route == null || !manifest.Artifacts.TryGetValue(route, out var artifact))
                {
                    throw new ArgumentException("A requested artifact route is outside the frozen manifest.");
                }
                if (routes.Add(route))
                {
                    foreach (var dependency in artifact.Dependencies)
                    {
                        pending.Enqueue(dependency);
                    }
                }
            }
            return routes;
        }

        /// <summary>请求下次启动时回滚到上一版，不改变当前进程的资源。</summary>
        /// <param name="cancellation">在写入回滚计划前取消本次请求。</param>
        /// <returns>已排定时为 true，没有上一版时为 false。回滚成功会消耗回滚点，保留最高成功序号。</returns>
        /// <remarks>排定回滚会撤销待执行的激活计划，保留已准备的候选。下次启动时仍有效的回滚优先于候选激活。</remarks>
        /// <exception cref="ResourceException">签名会话尚未就绪、其他写入者占用记录或本地状态不可用。</exception>
        public Task<bool> RequestRollbackAsync(CancellationToken cancellation = default) => Task.Run(() =>
        {
            RequireServing();
            using var directory = ResourceContentFileIO.PinDirectory(_store.Root, create: false);
            using var writer = AcquireWriter();
            var state = RequireState(writer);
            if (state.Previous == null)
            {
                return false;
            }
            var journal = writer.ReadJournal();
            var rollback = new ResourceContentStore.Intent(state.Previous, state.Generation, state.Active);
            cancellation.ThrowIfCancellationRequested();
            writer.WriteJournal(new ResourceContentStore.Journal(journal.Ready, activation: null,
                rollback, attempt: null), cancellation);
            return true;
        }, cancellation);

        /// <summary>为上次中断或验证失败后保留的候选重新安排激活，不会覆盖已有回滚计划。</summary>
        /// <param name="cancellation">在重新写入激活计划前取消本次请求。</param>
        /// <returns>已重新登记激活意图时为 true，不代表一定选用该版本。无候选或序号不高于最高成功记录时为 false。</returns>
        /// <exception cref="ResourceException">签名会话尚未就绪、其他写入者占用记录或本地状态不可用。</exception>
        public Task<bool> RetryPreparedAsync(CancellationToken cancellation = default) => Task.Run(() =>
        {
            RequireServing();
            using var directory = ResourceContentFileIO.PinDirectory(_store.Root, create: false);
            using var writer = AcquireWriter();
            var state = RequireState(writer);
            var journal = writer.ReadJournal();
            if (journal.Ready == null || journal.Ready.Sequence <= state.HighestSequence)
            {
                return false;
            }
            var activation = new ResourceContentStore.Intent(journal.Ready, state.Generation, state.Active);
            cancellation.ThrowIfCancellationRequested();
            writer.WriteJournal(new ResourceContentStore.Journal(journal.Ready, activation,
                journal.Rollback, attempt: null), cancellation);
            return true;
        }, cancellation);

        private Boot RequireServing() => Volatile.Read(ref _serving) ??
            throw new ResourceException(ResourceError.SessionUnavailable, "Start the signed resource content session first.");

        internal long GetDownloadSize(IEnumerable<string> keys) => RequireServing().GetDownloadSize(keys);

        internal void RequirePreparedDependencies(IEnumerable<string> keys) => RequireServing().RequirePreparedDependencies(keys);

        private void RequireExtension(ResourceContentManifest manifest)
        {
            if (manifest.DescriptionRoute != null && _extension == null)
            {
                throw new InvalidDataException("The candidate requires an encrypted content extension installed with the Player.");
            }
        }

        private ResourceContentStore.Writer AcquireWriter()
        {
            if (!_store.TryAcquireWriter(out var writer))
            {
                throw new ResourceException(ResourceError.Busy, "Another process is changing resource content for this application and channel.");
            }
            return writer;
        }

        private static ResourceContentStore.State RequireState(ResourceContentStore.Writer writer) =>
            writer.ReadState() ?? throw new ResourceException(ResourceError.UpdateFailed, "The committed content record disappeared.");

        private string ObjectsRoot => Path.Combine(_store.Root, "objects");
        private string VersionsRoot => _store.VersionsRoot;
        private string AnnouncementPath(string digest) => Path.Combine(VersionsRoot, digest + ".json");
        private string ObjectPath(ResourceContentArtifact artifact)
        {
            string suffix = artifact.Kind switch
            {
                ResourceContentArtifactKind.Catalog => Path.GetExtension(ResourceContentCatalog.CatalogName),
                ResourceContentArtifactKind.Bundle => ".bundle",
                ResourceContentArtifactKind.Ciphertext => ".cipher",
                ResourceContentArtifactKind.EncryptedDescription => ".json",
                _ => throw new InvalidDataException("The signed artifact has an unsupported file kind.")
            };
            return Path.Combine(ObjectsRoot, artifact.Sha256 + suffix);
        }

        private string ResolveFile(ResourceContentArtifact artifact, ResourceContentManifest baseline)
        {
            if (!artifact.Source.StartsWith(InstalledPrefix, StringComparison.Ordinal))
            {
                return ObjectPath(artifact);
            }
            if (!baseline.Artifacts.TryGetValue(artifact.Route, out var installed) ||
                installed.Source != artifact.Source || installed.OriginReleaseId != artifact.OriginReleaseId ||
                installed.Kind != artifact.Kind || installed.Length != artifact.Length || installed.Sha256 != artifact.Sha256)
            {
                throw new InvalidDataException("A reused installed object does not match the signed baseline identity.");
            }
            string file = Path.GetFullPath(Path.Combine(_installRoot, artifact.Source.Substring(InstalledPrefix.Length)));
            if (!IsWithin(file, _installRoot))
            {
                throw new InvalidDataException("An installed artifact route escapes the sealed Player content root.");
            }
            return file;
        }

        private static bool IsWithin(string path, string directory) =>
            path.Equals(directory, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(directory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        private async Task DownloadWholeCiphertextAsync(ResourceContentArtifact artifact, string path,
            CancellationToken cancellation, ResourceDownloadTracker tracker)
        {
            if (_extension is IResourceContentCiphertextTransfer transport)
            {
                await DownloadExtensionCiphertextAsync(transport, artifact, path, cancellation, tracker).ConfigureAwait(false);
                return;
            }
            var uri = new Uri(artifact.Source, UriKind.Absolute);
            using var timeout = CreateTransferDeadline(cancellation);
            using var response = await GetAsync(uri, timeout.Token).ConfigureAwait(false);
            if (response.Content.Headers.ContentLength is long length && length != artifact.Length)
            {
                throw new InvalidDataException("The remote artifact length differs from its signed identity.");
            }
            using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var stage = CreateStage(TemporaryPath(ObjectsRoot));
            using (var output = stage.Stream)
            {
                var remaining = artifact.Length;
                var buffer = new byte[CopyBufferBytes];
                while (remaining != 0)
                {
                    int bytes = await input.ReadAsync(buffer, 0, (int)Math.Min(buffer.Length, remaining), timeout.Token).ConfigureAwait(false);
                    if (bytes == 0)
                    {
                        throw new InvalidDataException("The remote artifact ended before its signed length.");
                    }
                    tracker?.Receive(bytes);
                    ArtifactReceived?.Invoke(uri, bytes);
                    BeforeArtifactWrite?.Invoke(uri, output, bytes);
                    await output.WriteAsync(buffer, 0, bytes, timeout.Token).ConfigureAwait(false);
                    remaining -= bytes;
                }
                if (await input.ReadAsync(buffer, 0, 1, timeout.Token).ConfigureAwait(false) != 0)
                {
                    throw new InvalidDataException("The remote artifact exceeds its signed length.");
                }
                output.Flush(true);
            }
            stage.Publish(path, artifact.Length, artifact.Sha256, timeout.Token);
            ArtifactPublishedBoundary?.Invoke(path);
        }

        private static CancellationTokenSource CreateTransferDeadline(CancellationToken cancellation)
        {
            var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(TimeSpan.FromMinutes(5));
            return deadline;
        }

        private async Task<HttpResponseMessage> GetAsync(Uri uri, CancellationToken cancellation)
        {
            _trust.RequireTrustedSource(uri);
            var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            try
            {
                response.EnsureSuccessStatusCode();
                return response;
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }

        private ResourceContentManifest ReadAnnouncement(byte[] bytes)
        {
            var envelope = JObject.Parse(_utf8.GetString(bytes), new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (envelope.Count != 2 || envelope["payload"]?.Type != JTokenType.String || envelope["signature"]?.Type != JTokenType.String)
            {
                throw new InvalidDataException("The content announcement is missing its signed payload or detached signature.");
            }
            return ResourceContentManifest.Verify(Convert.FromBase64String(envelope["payload"].Value<string>()),
                Convert.FromBase64String(envelope["signature"].Value<string>()), _trust);
        }

        private void SaveAnnouncement(string digest, byte[] bytes)
        {
            using var versions = ResourceContentFileIO.PinDirectory(VersionsRoot, create: true);
            using var stage = CreateStage(TemporaryPath(VersionsRoot), isAsync: false);
            using (var file = stage.Stream)
            {
                file.Write(bytes, 0, bytes.Length);
                file.Flush(true);
            }
            Publish(stage.Path, AnnouncementPath(digest));
            stage.Preserve();
        }

        private static string TemporaryPath(string directory) => Path.Combine(directory, ".stage-" + Guid.NewGuid().ToString("N"));
        private static void Publish(string temporary, string path)
        {
            if (File.Exists(path))
            {
                File.Replace(temporary, path, null);
            }
            else
            {
                File.Move(temporary, path);
            }
        }

        private static async Task<byte[]> ReadBoundedAsync(Stream input, int maximumBytes, CancellationToken cancellation)
        {
            using var result = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int count;
            while ((count = await input.ReadAsync(buffer, 0, buffer.Length, cancellation).ConfigureAwait(false)) != 0)
            {
                if (result.Length + count > maximumBytes)
                {
                    throw new InvalidDataException("The update announcement exceeds its size limit.");
                }
                result.Write(buffer, 0, count);
            }
            return result.ToArray();
        }

        private static byte[] ReadBounded(FileStream input, int maximumBytes)
        {
            if (input.Length > maximumBytes)
            {
                throw new InvalidDataException("A signed release record exceeds its size limit.");
            }
            var bytes = new byte[checked((int)input.Length)];
            for (var offset = 0; offset < bytes.Length;)
            {
                int read = input.Read(bytes, offset, bytes.Length - offset);
                if (read == 0)
                {
                    throw new EndOfStreamException("A signed release record is truncated.");
                }
                offset += read;
            }
            return bytes;
        }

        private static Version VersionOf(ResourceContentManifest manifest) => new(manifest.Sequence, manifest.Digest);

        internal Action<bool> StateCommitBoundary
        {
            get => _store.StateCommitBoundary;
            set => _store.StateCommitBoundary = value;
        }

        internal Action<string> ArtifactPublishedBoundary
        {
            get; set;
        }
        internal Action<Uri, int> ArtifactReceived
        {
            get; set;
        }
        internal Action<Uri, FileStream, int> BeforeArtifactWrite
        {
            get; set;
        }
    }
}
