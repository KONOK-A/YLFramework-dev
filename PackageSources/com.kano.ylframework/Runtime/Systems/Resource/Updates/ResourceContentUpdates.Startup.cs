using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.Initialization;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using Version = YLFramework.Resource.ResourceContentStore.Version;

namespace YLFramework.Resource
{
    /// <summary>本次签名内容启动最终选择版本的原因。</summary>
    public enum ResourceContentStartupStatus
    {
        /// <summary>首次提交随 Player 安装的基线。</summary>
        Baseline,
        /// <summary>使用已提交的活动版本，没有执行候选激活或回滚。</summary>
        Active,
        /// <summary>上次尝试未完成提交，本次沿用已提交版本，不自动重复该尝试。</summary>
        Interrupted,
        /// <summary>已验证并提交准备好的新版本。</summary>
        Activated,
        /// <summary>候选预检被拒绝，本次仍使用原活动版本。</summary>
        ActivationRejected,
        /// <summary>已切换到上一版并消耗回滚点，历史最高记录保留。</summary>
        RolledBack,
        /// <summary>回滚预检被拒绝，仍使用原活动版本。再次回滚需显式排定。</summary>
        RollbackRejected
    }

    /// <summary>本次启动开放的版本及候选被拒绝时的原因。</summary>
    public sealed class ResourceContentStartupResult
    {
        internal ResourceContentStartupResult(ResourceContentStartupStatus status, ResourceContentManifest manifest, Exception rejection)
        {
            Status = status;
            Manifest = manifest;
            Rejection = rejection;
        }

        /// <summary>此次启动采用基线、活动版本、激活或回滚的结果。</summary>
        public ResourceContentStartupStatus Status
        {
            get;
        }
        /// <summary>当前进程实际采用的清单。发生回退时指向保留的活动版本。</summary>
        public ResourceContentManifest Manifest
        {
            get;
        }
        /// <summary>激活或回滚预检被拒绝时的原因，其余情况为 null。</summary>
        public Exception Rejection
        {
            get;
        }
    }

    public sealed partial class ResourceContentUpdates
    {
        private static bool _hasClaimedOfficialStartup;

        /// <summary>启动完成后报告本次所选内容。失败回退可以与资源服务正常就绪同时发生。</summary>
        public ResourceContentStartupResult LastStartup
        {
            get; private set;
        }

        internal static bool IsOfficialStartupClaimed => _hasClaimedOfficialStartup;
        internal void RequireFrozenRouting() => RequireServing().CheckUnchanged();

        internal async Task<Boot> BeginStartupAsync(CancellationToken cancellation)
        {
            ResourceSystem.CheckStartupThread();
            RequireUnstartedOfficial();
            var boot = new Boot(this);
            try
            {
                boot.InstallDir = ResourceContentFileIO.PinDirectory(_installRoot, create: false);
                boot.StoreDir = ResourceContentFileIO.PinDirectory(_store.Root, create: true);
                boot.Writer = AcquireWriter();
                boot.Original = boot.Writer.ReadState();
                var journal = boot.Writer.ReadJournal();

                boot.SettingsPin = ResourceContentFileIO.OpenRead(boot.SettingsPath);
                _installed = await Task.Run(() => ReadInstalled(boot.SettingsPin, cancellation), cancellation);
                cancellation.ThrowIfCancellationRequested();
                ResourceContentCatalog.RequireStartupSettings(boot.SettingsPin, _installed.CatalogRoute, _trust.Platform);

                var state = boot.Original;
                var installedVersion = VersionOf(_installed);
                if (state != null && _installed.Sequence > state.HighestSequence ||
                    state != null && installedVersion.Sequence == state.HighestSequence && !installedVersion.Equals(state.Highest))
                {
                    throw new InvalidDataException("The installed baseline differs from the recorded application content history. " +
                        "A Player shipping a new signed baseline must select its own content storage directory at startup.");
                }

                // 先核对尝试记录对应的提交代次。若上次只写了尝试就退出，保留候选但先回到活动版，避免每次启动都重复失败。
                if (journal.Attempt != null)
                {
                    bool interrupted = journal.Attempt.Intent.Matches(state);
                    if (interrupted)
                    {
                        boot.Status = ResourceContentStartupStatus.Interrupted;
                    }
                    Version ready = journal.Ready;
                    if (ready != null && state != null && ready.Sequence <= state.HighestSequence)
                    {
                        ready = null;
                    }
                    journal = new ResourceContentStore.Journal(ready, activation: null, rollback: null, attempt: null);
                    boot.Writer.WriteJournal(journal, cancellation);
                }

                var isRollback = state != null && journal.Rollback?.Matches(state) == true &&
                    journal.Rollback.Target.Equals(state.Previous);
                var intent = isRollback ? journal.Rollback : journal.Activation;
                if (intent != null && intent.Matches(state))
                {
                    // 先落盘本次意图，再进入可能中断的预检。只有官方初始化和路由复核都成功，Commit 才推进活动版。
                    var attempt = new ResourceContentStore.Attempt(intent, isRollback);
                    boot.Writer.WriteJournal(new ResourceContentStore.Journal(journal.Ready,
                        journal.Activation, journal.Rollback, attempt), cancellation);
                    try
                    {
                        var candidate = ReadVersion(intent.Target);
                        if (!isRollback && candidate.CompareSequence(state.HighestSequence, state.HighestDigest) !=
                            ResourceContentSequenceComparison.New)
                        {
                            throw new ResourceException(ResourceError.StaleBase, "The pending release can no longer advance this installation.");
                        }
                        await boot.PreflightAsync(candidate, cancellation);
                        boot.Status = isRollback
                            ? ResourceContentStartupStatus.RolledBack
                            : ResourceContentStartupStatus.Activated;
                        boot.Next = isRollback
                            ? new ResourceContentStore.State(checked(state.Generation + 1), intent.Target,
                                previous: null, highest: state.Highest)
                            : new ResourceContentStore.State(checked(state.Generation + 1), intent.Target,
                                previous: state.Active, highest: intent.Target);
                        return boot;
                    }
                    catch (Exception error) when (IsCandidateRejection(error))
                    {
                        cancellation.ThrowIfCancellationRequested();
                        boot.ReleaseSelection();
                        // 内容密钥或认证问题可能在下次启动前得到修正。只为这两类激活失败保留自动重试意图。
                        bool shouldRetryActivation = !isRollback && error is ResourceException resourceError &&
                            (resourceError.Kind == ResourceError.ContentKeyUnavailable ||
                                resourceError.Kind == ResourceError.ContentAuthenticationFailed);
                        var activation = shouldRetryActivation ? intent : null;
                        boot.Writer.WriteJournal(new ResourceContentStore.Journal(journal.Ready, activation,
                            rollback: null, attempt: null), cancellation);
                        boot.Status = isRollback
                            ? ResourceContentStartupStatus.RollbackRejected
                            : ResourceContentStartupStatus.ActivationRejected;
                        boot.Rejection = error;
                    }
                }

                var current = state == null ? _installed : ReadVersion(state.Active);
                await boot.PreflightAsync(current, cancellation);
                if (state == null)
                {
                    boot.Status = ResourceContentStartupStatus.Baseline;
                    boot.Next = new ResourceContentStore.State(1, installedVersion,
                        previous: null, highest: installedVersion);
                }
                return boot;
            }
            catch
            {
                boot.Dispose();
                throw;
            }
        }

        private ResourceContentManifest ReadInstalled(FileStream settings, CancellationToken cancellation)
        {
            if (settings.Length > 1024 * 1024 ||
                ResourceContentFileIO.Hash(settings, cancellation) != _trust.SettingsSha256)
            {
                throw new InvalidDataException("The installed Addressables settings differ from the Player trust configuration.");
            }
            settings.Position = 0;
            using var payload = ResourceContentFileIO.OpenRead(Path.Combine(_installRoot, BaselineManifest));
            using var signature = ResourceContentFileIO.OpenRead(Path.Combine(_installRoot, BaselineSignature));
            var manifest = ResourceContentManifest.Verify(ReadBounded(payload, ResourceContentManifest.MaximumPayloadBytes),
                ReadBounded(signature, ResourceContentManifest.MaximumSignatureEnvelopeBytes), _trust);
            var catalog = manifest.Artifacts[manifest.CatalogRoute];
            if (catalog.Source != InstalledPrefix + ResourceContentCatalog.CatalogName || catalog.OriginReleaseId != manifest.ReleaseId)
            {
                throw new InvalidDataException("The sealed Player baseline must contain its original Catalog.");
            }
            return manifest;
        }

        private ResourceContentManifest ReadVersion(Version target)
        {
            if (VersionOf(_installed).Equals(target))
            {
                return _installed;
            }

            return ReadDownloadedVersion(target);
        }

        private ResourceContentManifest ReadDownloadedVersion(Version target)
        {
            using var directory = ResourceContentFileIO.PinDirectory(VersionsRoot, create: false);
            using var file = ResourceContentFileIO.OpenRead(AnnouncementPath(target.Digest));
            var manifest = ReadAnnouncement(ReadBounded(file, MaximumAnnouncementBytes));
            if (!VersionOf(manifest).Equals(target))
            {
                throw new InvalidDataException("The signed local manifest differs from its committed identity.");
            }
            return manifest;
        }

        private static bool IsCandidateRejection(Exception error) =>
            error is IOException || error is InvalidDataException || error is JsonException || error is FormatException ||
            error is InvalidOperationException || error is ArgumentException || error is ResourceException;

        private static void RequireUnstartedOfficial()
        {
            if (_hasClaimedOfficialStartup || Addressables.InternalIdTransformFunc != null ||
                Addressables.WebRequestOverride != null || Addressables.ResourceLocators.Any() ||
                Addressables.ResourceManager.ResourceProviders.Count != 0)
            {
                throw new ResourceException(ResourceError.ConfigurationConflict,
                    "A signed content session must own the first Addressables initialization in this process.");
            }
        }

        /// <summary>清理可确认归属的暂存文件及无引用缓存，返回实际移除的文件数。</summary>
        /// <param name="cancellation">取消后续清理，不恢复已删除的文件。</param>
        /// <returns>实际移除的文件数。保留当前会话、已提交版本、上一版及仍可激活的候选所需文件。</returns>
        /// <remarks>持有写入权后按最新记录重新核对文件，不按之前盘点的候选列表直接删除。</remarks>
        /// <exception cref="ResourceException">签名会话尚未就绪、其他写入者占用记录或本地状态不可用。</exception>
        public Task<int> CleanupAsync(CancellationToken cancellation = default) => Task.Run(() =>
        {
            var serving = RequireServing();
            using var directory = ResourceContentFileIO.PinDirectory(_store.Root, create: false);
            using var writer = AcquireWriter();
            var state = RequireState(writer);
            var journal = writer.ReadJournal();
            var retain = new HashSet<Version> { state.Active, VersionOf(serving.Manifest) };
            if (state.Previous != null)
            {
                retain.Add(state.Previous);
            }
            if (journal.Ready != null && journal.Ready.Sequence > state.HighestSequence)
            {
                retain.Add(journal.Ready);
            }

            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var version in retain)
            {
                var manifest = VersionOf(serving.Manifest).Equals(version) ? serving.Manifest : ReadVersion(version);
                referenced.Add(AnnouncementPath(version.Digest));
                foreach (var artifact in manifest.Artifacts.Values.Where(artifact =>
                             !artifact.Source.StartsWith(InstalledPrefix, StringComparison.Ordinal)))
                {
                    referenced.Add(ObjectPath(artifact));
                }
            }

            return Clean(ObjectsRoot, versions: false) + Clean(VersionsRoot, versions: true) +
                writer.CleanupTemporaryRecords(cancellation);

            int Clean(string root, bool versions)
            {
                if (!Directory.Exists(root))
                {
                    return 0;
                }
                using var pinned = ResourceContentFileIO.PinDirectory(root, create: false);
                int removed = 0;
                foreach (string path in Directory.EnumerateFiles(root))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (referenced.Contains(path))
                    {
                        continue;
                    }
                    string name = Path.GetFileName(path);
                    if (!TryClassifyPatchFile(name, versions, out var kind))
                    {
                        continue;
                    }
                    if (kind == ResourceCacheFileKind.Temporary)
                    {
                        // 只回收有记录绑定文件身份的断点。普通 .stage-* 名称无法证明归属。
                        if (!versions && IsResumeFileName(name) && Path.GetExtension(path) == MarkSuffix)
                        {
                            removed += CleanupAbandonedCheckpoint(ResumeObjectPath(path), cancellation);
                        }
                        continue;
                    }
                    string digest = Path.GetFileNameWithoutExtension(path);
                    if (ResourceContentFileIO.TryRemoveOwnedFile(path,
                            input => IsOwned(input, digest, versions, cancellation), cancellation))
                    {
                        removed++;
                    }
                }
                return removed;
            }
        }, cancellation);

        private bool IsOwned(FileStream input, string digest, bool version, CancellationToken cancellation)
        {
            if (!version)
            {
                return ResourceContentFileIO.Hash(input, cancellation) == digest;
            }
            try
            {
                return ReadAnnouncement(ReadBounded(input, MaximumAnnouncementBytes)).Digest == digest;
            }
            catch (Exception error) when (IsCandidateRejection(error))
            {
                return false;
            }
        }

        internal sealed class Boot : IDisposable
        {
            private readonly ResourceContentUpdates _owner;
            private ResourceContentCatalog _catalog;
            private IResourceContentExtensionSession _extensionSession;
            private Func<IResourceLocation, string> _transform;
            private bool _isCommitted;
            private bool _hasReadSelectedCatalog;
            private IResourceLocator[] _registeredLocators;
            private IResourceProvider[] _registeredProviders;

            internal Boot(ResourceContentUpdates owner)
            {
                _owner = owner;
            }

            internal IDisposable InstallDir
            {
                get; set;
            }
            internal IDisposable StoreDir
            {
                get; set;
            }
            internal FileStream SettingsPin
            {
                get; set;
            }
            internal ResourceContentStore.Writer Writer
            {
                get; set;
            }
            internal ResourceContentStore.State Original
            {
                get; set;
            }
            internal ResourceContentStore.State Next
            {
                get; set;
            }
            internal ResourceContentStartupStatus Status { get; set; } = ResourceContentStartupStatus.Active;
            internal Exception Rejection
            {
                get; set;
            }
            internal ResourceContentFiles Files
            {
                get; private set;
            }
            internal ResourceContentManifest Manifest
            {
                get; private set;
            }
            internal string SettingsPath => Path.Combine(_owner._installRoot, SettingsName);
            internal bool IsCommitted => _isCommitted;

            internal async Task PreflightAsync(ResourceContentManifest manifest, CancellationToken cancellation)
            {
                _owner.RequireExtension(manifest);
                Manifest = manifest;
                Files = new ResourceContentFiles(SettingsPath);
                var installed = _owner._installed;
                bool isBaseline = installed.Digest == manifest.Digest;
                string installedCatalogPath = _owner.ResolveFile(installed.Artifacts[installed.CatalogRoute], installed);
                using var baselinePin = ResourceContentFileIO.OpenRead(installedCatalogPath);
                await Task.Run(() =>
                {
                    var required = new HashSet<string>(manifest.StartupRoutes, StringComparer.Ordinal);
                    foreach (var artifact in manifest.Artifacts.Values)
                    {
                        var path = _owner.ResolveFile(artifact, installed);
                        if (required.Contains(artifact.Route))
                        {
                            Files.Pin(artifact, path, cancellation);
                        }
                        else if (File.Exists(path))
                        {
                            try
                            {
                                Files.Pin(artifact, path, cancellation);
                            }
                            catch (Exception error) when (error is InvalidDataException || error is IOException)
                            {
                                // 可选章节可稍后重新准备，启动仍有完整的必需闭包。
                            }
                        }
                    }
                    if (!isBaseline)
                    {
                        ResourceContentFileIO.RequireIdentity(baselinePin, installed.Artifacts[installed.CatalogRoute].Length,
                            installed.Artifacts[installed.CatalogRoute].Sha256, cancellation);
                    }
                }, cancellation);
                cancellation.ThrowIfCancellationRequested();

                _catalog = ResourceContentCatalog.ReadLocal(Files.GetPath(manifest.CatalogRoute));
                if (manifest.DescriptionRoute != null)
                {
                    _extensionSession = await _owner._extension.VerifyStartupAsync(manifest, Files, _catalog.Locator, cancellation);
                    if (_extensionSession == null)
                    {
                        throw new InvalidDataException("The content extension did not verify the selected release.");
                    }
                }

                _catalog.Inspect(_owner._installRoot, ExtensionRoute);
                _catalog.RequireManifest(manifest);
                if (!isBaseline)
                {
                    var baseline = ResourceContentCatalog.ReadLocal(installedCatalogPath);
                    _catalog.RequireCompatibleWith(baseline, _owner._additionalAssetTypes);
                }
            }

            private string ExtensionRoute(IResourceLocation location) => _extensionSession?.GetCiphertextRoute(location);

            internal void InstallRouting()
            {
                ResourceSystem.CheckStartupThread();
                RequireUnstartedOfficial();
                if (!SamePath(Addressables.RuntimePath, _owner._installRoot))
                {
                    throw new ResourceException(ResourceError.ConfigurationConflict, "Addressables does not point at the installed startup configuration.");
                }
                // 一旦向官方安装路由，即使后续初始化失败，本进程也不能再尝试第二份目录。
                _transform = Transform;
                Addressables.InternalIdTransformFunc = _transform;
                _hasClaimedOfficialStartup = true;
            }

            internal void ValidateOfficial(IResourceLocator locator)
            {
                CheckUnchanged();
                if (!_hasReadSelectedCatalog)
                {
                    throw new InvalidDataException("Official initialization did not read the verified Catalog entry.");
                }
                _catalog.RequireOfficialLocator(locator, _owner._installRoot, ExtensionRoute);
                _registeredLocators = Addressables.ResourceLocators.ToArray();
                _extensionSession?.Attach(locator, CheckUnchanged);
            }

            internal void Commit(CancellationToken cancellation)
            {
                cancellation.ThrowIfCancellationRequested();
                CheckUnchanged();
                _registeredProviders = Addressables.ResourceManager.ResourceProviders.ToArray();
                if (Next != null && !Writer.TryCommit(Original?.Generation ?? 0, Next, cancellation))
                {
                    throw new ResourceException(ResourceError.StaleBase, "The committed content state changed during startup.");
                }

                _isCommitted = true;
                _owner.LastStartup = new ResourceContentStartupResult(Status, Manifest, Rejection);
                Volatile.Write(ref _owner._serving, this);
                Writer.Dispose();
                Writer = null;
            }

            internal long GetDownloadSize(IEnumerable<string> keys)
            {
                var counted = Files.SnapshotVerifiedPaths();
                long bytes = 0;
                foreach (var route in GetArtifactRoutes(keys))
                {
                    var artifact = Manifest.Artifacts[route];
                    if (!artifact.Source.StartsWith(InstalledPrefix, StringComparison.Ordinal) && counted.Add(_owner.ObjectPath(artifact)))
                    {
                        bytes = checked(bytes + artifact.Length);
                    }
                }
                return bytes;
            }

            internal void RequirePreparedDependencies(IEnumerable<string> keys)
            {
                foreach (var route in GetArtifactRoutes(keys))
                {
                    Files.GetPath(route);
                }
            }

            internal HashSet<string> GetArtifactRoutes(IEnumerable<string> keys)
            {
                var pending = new Stack<IResourceLocation>();
                foreach (var key in keys)
                {
                    var found = false;
                    foreach (var locator in _registeredLocators)
                    {
                        if (!locator.Locate(key, typeof(object), out var locations) || locations.Count == 0)
                        {
                            continue;
                        }
                        found = true;
                        foreach (var location in locations)
                        {
                            pending.Push(location);
                        }
                    }
                    if (!found)
                    {
                        throw new ResourceException(ResourceError.AddressNotFound, "No signed resource location exists for: " + key);
                    }
                }

                var visited = new HashSet<IResourceLocation>();
                var roots = new HashSet<string>(StringComparer.Ordinal);
                while (pending.Count != 0)
                {
                    var location = pending.Pop();
                    if (!visited.Add(location))
                    {
                        continue;
                    }
                    var route = ExtensionRoute(location);
                    if (route == null && location.ResourceType == typeof(IAssetBundleResource) &&
                        ResourceContentCatalog.IsStockId(location.ProviderId, typeof(AssetBundleProvider)))
                    {
                        route = ResourceContentCatalog.CanonicalId(location.InternalId, _owner._installRoot);
                    }
                    if (route != null)
                    {
                        roots.Add(route);
                    }
                    if (location.HasDependencies)
                    {
                        foreach (var dependency in location.Dependencies)
                        {
                            pending.Push(dependency);
                        }
                    }
                }
                return ExpandArtifactRoutes(Manifest, roots);
            }

            private string Transform(IResourceLocation location)
            {
                if (_isCommitted)
                {
                    CheckUnchanged();
                }
                if (location.ResourceType == typeof(ResourceManagerRuntimeData) &&
                    location.ProviderId == typeof(JsonAssetProvider).FullName && SamePath(location.InternalId, SettingsPath))
                {
                    return SettingsPath;
                }

                if (typeof(ContentCatalogData).IsAssignableFrom(location.ResourceType))
                {
                    var catalogPath = Files.GetPath(Manifest.CatalogRoute);
                    if (location.ResourceType == ResourceContentCatalog.CatalogDataType &&
                        location.ProviderId == ResourceContentCatalog.CatalogProviderType.FullName &&
                        location.PrimaryKey == ResourceContentCatalog.CatalogId &&
                        ResourceContentCatalog.CanonicalId(location.InternalId, _owner._installRoot) == Manifest.CatalogRoute)
                    {
                        _hasReadSelectedCatalog = true;
                        return catalogPath;
                    }
                    if (_hasReadSelectedCatalog && location.ResourceType == ResourceContentCatalog.CatalogDataType &&
                        location.ProviderId == ResourceContentCatalog.CatalogPayloadProviderId &&
                        SamePath(location.InternalId, catalogPath))
                    {
                        return catalogPath;
                    }
                    throw new InvalidDataException("A Catalog read attempted to leave the frozen signed route.");
                }

                if (_extensionSession != null && _extensionSession.TryTransform(location, out var extended))
                {
                    return extended;
                }

                if (location.ResourceType == typeof(IAssetBundleResource) &&
                    ResourceContentCatalog.IsStockId(location.ProviderId, typeof(AssetBundleProvider)))
                {
                    var route = ResourceContentCatalog.CanonicalId(location.InternalId, _owner._installRoot);
                    if (!Manifest.Artifacts.TryGetValue(route, out var artifact) || artifact.Kind != ResourceContentArtifactKind.Bundle)
                    {
                        throw new InvalidDataException("An ordinary Bundle route is absent from the signed content manifest.");
                    }
                    // 官方在启动依赖之前已登记父操作。空路径让缺少本地文件的操作正常失败并释放缓存键。
                    return Files.TryGetPath(route, out var verified) ? verified : string.Empty;
                }

                if (location.ResourceType == typeof(SceneInstance))
                {
                    return _catalog.GetScenePath(location, _owner._installRoot);
                }

                if (location.ProviderId == typeof(AtlasSpriteProvider).FullName)
                {
                    return _catalog.GetAtlasSpriteId(location, _owner._installRoot, Addressables.ResourceManager);
                }

                if (ResourceContentCatalog.IsStockId(location.ProviderId, typeof(BundledAssetProvider)) ||
                    location.ProviderId == "UnityEngine.ResourceManagement.ResourceProviders.LegacyResourcesProvider")
                {
                    return location.InternalId;
                }

                throw new InvalidDataException("A provider attempted to resolve a route outside the frozen content session.");
            }

            private static bool SamePath(string candidate, string path)
            {
                if (string.IsNullOrEmpty(candidate) || !Path.IsPathRooted(candidate))
                {
                    return false;
                }
                return string.Equals(Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
            }

            internal void CheckUnchanged()
            {
                if (!ReferenceEquals(Addressables.InternalIdTransformFunc, _transform) || Addressables.WebRequestOverride != null ||
                    (_registeredLocators != null && !Addressables.ResourceLocators.SequenceEqual(_registeredLocators)) ||
                    (_registeredProviders != null && !Addressables.ResourceManager.ResourceProviders.SequenceEqual(_registeredProviders)))
                {
                    throw new ResourceException(ResourceError.ConfigurationConflict, "Another Addressables owner changed the frozen content session.");
                }
            }

            internal void ReleaseSelection()
            {
                try
                {
                    _extensionSession?.Dispose();
                }
                finally
                {
                    _extensionSession = null;
                    Files?.Close();
                    Files = null;
                    _catalog = null;
                    Manifest = null;
                }
            }

            public void Dispose()
            {
                if (_isCommitted)
                {
                    return;
                }
                if (_transform != null && ReferenceEquals(Addressables.InternalIdTransformFunc, _transform))
                {
                    Addressables.InternalIdTransformFunc = _ => throw new ResourceException(ResourceError.SessionUnavailable,
                        "Signed content initialization failed. Relaunch before opening a resource session.");
                }
                try
                {
                    ReleaseSelection();
                }
                finally
                {
                    Writer?.Dispose();
                    SettingsPin?.Dispose();
                    StoreDir?.Dispose();
                    InstallDir?.Dispose();
                }
            }
        }
    }
}
