using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace YLFramework.Resource.Encryption
{
    /// <summary>在固定版本交付中校验安装内容，初始化 Addressables 并绑定受保护的 Bundle 提供者。</summary>
    /// <remarks>应用须在 ResourceStartup 之前启动本会话，并保持目录、提供者和地址转换不变。
    /// 先归还所有租约及直接取得的官方句柄，等待资源服务停止，再在 Unity 主线程调用 CloseAsync。</remarks>
    public sealed partial class EncryptedDeliverySession : IEncryptedBundleSession
    {
        private static bool _hasAttemptedStartup;
        private readonly Dictionary<string, EncryptedBundleRecord> _transfers;
        private readonly Dictionary<string, EncryptedBundleRecord> _mounts;
        private readonly Func<IResourceLocation, string> _transform;
        private readonly IResourceLocator[] _locators;
        private readonly IResourceProvider[] _providers;
        private readonly HashSet<string> _providerIds;
        private readonly string _providerId;
        private readonly int _thread;
        private readonly EncryptedBundleDescription _description;
        private readonly string _versionContentRoot;
        private readonly string _cacheRoot;
        private readonly CancellationTokenSource _remoteLifetime;
        private Task _remotePreparation;
        private Task _closing;
        private long _embeddedCipherHashBytes;

        private EncryptedDeliverySession(EncryptedBundleDescription description, string versionContentRoot, string cacheRoot,
            EncryptedBundleCache cache, IEncryptedBundleKeySource keys, EncryptedAssetBundleProvider provider, IResourceLocator[] locators)
        {
            _description = description;
            _versionContentRoot = versionContentRoot;
            _cacheRoot = cacheRoot;
            _remoteLifetime = description.ReleasePrefix != null ? new CancellationTokenSource() : null;
            Cache = cache;
            Keys = keys;
            Provider = provider;
            _locators = locators;
            _providers = Addressables.ResourceManager.ResourceProviders.ToArray();
            _providerIds = new HashSet<string>(_providers.Select(candidate => candidate.ProviderId), StringComparer.Ordinal);
            _providerId = provider.ProviderId;
            _thread = Environment.CurrentManagedThreadId;
            _transfers = description.Bundles.ToDictionary(item => ResolveSourceId(item.Binding.SourceId), StringComparer.Ordinal);
            _mounts = description.Bundles.ToDictionary(item => FrozenAddressablesRoutes.MountId(item.Binding), StringComparer.Ordinal);
            _transform = Transform;
        }

        internal EncryptedBundleCache Cache
        {
            get; private set;
        }
        internal long EmbeddedCipherHashBytes => Interlocked.Read(ref _embeddedCipherHashBytes);

        /// <summary>远端密文缓存已就绪且会话尚未关闭时为 true，不表示已下载具体内容。纯随包布局无需等待此值。</summary>
        public bool IsRemoteReady => Cache != null && _closing == null;
        internal IEncryptedBundleKeySource Keys
        {
            get;
        }
        internal EncryptedAssetBundleProvider Provider
        {
            get;
        }

        /// <summary>在 Unity 主线程启动固定交付。须先于任何其他 Addressables 使用者调用。</summary>
        /// <param name="dedicatedCipherCache">独占的本地缓存绝对路径。仅随包安装时可为 null，混合布局在准备远端缓存时才使用。</param>
        /// <param name="keys">应用提供的本地密钥来源，须在会话使用期间保持可用。</param>
        /// <param name="token">取消本次启动。已开始的官方初始化不会因此回滚。</param>
        /// <returns>成功时交付应用负责关闭的会话。纯远端布局会先打开缓存，混合布局须另行调用 PrepareRemoteAsync。</returns>
        /// <remarks>启动检查和初始化的错误通过返回的任务报告。进入安装验证后即占用本进程的启动机会，失败后须修正输入并重启 Player。
        /// 启动本身不下载或挂载业务 Bundle。</remarks>
        /// <exception cref="PlatformNotSupportedException">需要 Windows x64 Release Player、
        /// Mono 或 IL2CPP 后端及 Unity 主线程同步上下文。</exception>
        /// <exception cref="ArgumentNullException">未提供密钥来源。</exception>
        /// <exception cref="InvalidOperationException">重复启动，或已存在冲突的 Addressables 配置或操作。</exception>
        /// <exception cref="InvalidDataException">安装内容、目录或提供者不符合固定交付描述。</exception>
        public static Task<EncryptedDeliverySession> StartAsync(string dedicatedCipherCache, IEncryptedBundleKeySource keys,
            CancellationToken token = default) =>
            StartCoreAsync(dedicatedCipherCache, keys, allowLoopback: false, token);

        internal static async Task<EncryptedDeliverySession> StartCoreAsync(string dedicatedCipherCache, IEncryptedBundleKeySource keys,
            bool allowLoopback, CancellationToken token = default)
        {
            if (Application.platform != RuntimePlatform.WindowsPlayer || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
                Debug.isDebugBuild || SynchronizationContext.Current == null)
            {
                throw new PlatformNotSupportedException("Encrypted delivery starts only in Win64 Release Player on the Unity thread.");
            }
#if !ENABLE_IL2CPP && !ENABLE_MONO
            throw new PlatformNotSupportedException("Encrypted delivery requires Mono or IL2CPP.");
#else
            if (keys == null)
            {
                throw new ArgumentNullException(nameof(keys));
            }
            if (_hasAttemptedStartup || Addressables.ResourceLocators.Any() ||
                Addressables.InternalIdTransformFunc != null || Addressables.WebRequestOverride != null)
            {
                throw new InvalidOperationException("The application must validate encrypted delivery before Addressables startup, without other Locators or transforms.");
            }
            RequireUninitializedProviders();
            _hasAttemptedStartup = true;
            string root = OwnedWindowsFiles.LocalAbsolute(Path.Combine(Application.streamingAssetsPath, "aa"));
            if (!SameLocalPath(Addressables.RuntimePath, root))
            {
                throw new InvalidDataException("Addressables runtime path differs from the shipped directory.");
            }
            EncryptedBundleCache cache = null;
            try
            {
                using var shipped = await Task.Run(() => ShippedFiles.Open(root, allowLoopback, token), token);
                var description = shipped.Description;
                if (Addressables.ResourceLocators.Any() || Addressables.InternalIdTransformFunc != null || Addressables.WebRequestOverride != null)
                {
                    throw new InvalidOperationException("Addressables was used before startup validation finished.");
                }
                RequireUninitializedProviders();
                string expectedCatalog = Path.Combine(root, description.CatalogName);
                if (!SameLocalPath(Addressables.ResolveInternalId(FrozenAddressablesRoutes.RuntimeToken + "/" + description.CatalogName), expectedCatalog))
                {
                    throw new InvalidDataException("The default catalog runtime token resolves outside the exact shipped catalog path.");
                }
                var handle = Addressables.InitializeAsync(false);
                try
                {
                    var locator = await handle.Task;
                    token.ThrowIfCancellationRequested();
                    var locators = FrozenAddressablesRoutes.CheckLocators(locator);
                    var providerId = description.ProviderId;
                    var candidates = Addressables.ResourceManager.ResourceProviders.Where(provider => provider.ProviderId == providerId).ToArray();
                    if (candidates.Length != 1 || !(candidates[0] is EncryptedAssetBundleProvider correct))
                    {
                        throw new InvalidDataException("The expected protected Bundle Provider was not registered by the shipped catalog.");
                    }
                    FrozenAddressablesRoutes.CheckResolved(locator, description);
                    var providers = Addressables.ResourceManager.ResourceProviders.ToArray();
                    if (description.Bundles.All(row => row.Binding.Mode == EncryptedBundleDeliveryMode.RemoteHttps))
                    {
                        cache = await OpenRemoteAsync(dedicatedCipherCache, root, description, token);
                    }
                    token.ThrowIfCancellationRequested();
                    if (Addressables.InternalIdTransformFunc != null || Addressables.WebRequestOverride != null ||
                        !Addressables.ResourceLocators.SequenceEqual(locators) || !Addressables.ResourceManager.ResourceProviders.SequenceEqual(providers) ||
                        !SameLocalPath(Addressables.ResolveInternalId(FrozenAddressablesRoutes.RuntimeToken + "/" + description.CatalogName), expectedCatalog))
                    {
                        throw new InvalidDataException("Addressables settings changed during startup.");
                    }
                    var session = new EncryptedDeliverySession(description, root, dedicatedCipherCache, cache, keys, correct, locators);
                    correct.Attach(session);
                    Addressables.InternalIdTransformFunc = session._transform;
                    return session;
                }
                finally
                {
                    Addressables.Release(handle);
                }
            }
            catch
            {
                if (cache != null)
                {
                    await cache.CloseAsync();
                }
                throw;
            }
#endif
        }

        /// <summary>在 Unity 主线程准备受保护远端组的缓存，不下载具体 Bundle。混合布局的随包内容无需等待此步骤。</summary>
        /// <param name="token">只取消本次等待，不取消共享的准备工作。</param>
        /// <returns>并发调用共用一次缓存准备。打开缓存失败由任务报告，失败后可以再次调用。</returns>
        /// <exception cref="InvalidOperationException">调用时线程或配置不符、会话正在关闭，或没有远端组时可立即抛出。准备期间的状态变化由任务报告。</exception>
        public Task PrepareRemoteAsync(CancellationToken token = default) => PrepareRemoteAsync(token, null);

        // 让 Player 测试在访问文件系统前暂停，以验证等待者独立取消；实际打开的仍是正式缓存。
        internal Task PrepareRemoteAsync(CancellationToken token, Task beforeCache)
        {
            CheckUnchanged();
            if (token.IsCancellationRequested)
            {
                return Task.FromCanceled(token);
            }
            if (_remoteLifetime == null)
            {
                throw new InvalidOperationException("This content version does not configure protected remote Bundles.");
            }
            if (Cache != null)
            {
                return Task.CompletedTask;
            }
            if (_remotePreparation == null || _remotePreparation.IsCompleted)
            {
                var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _remotePreparation = completion.Task;
                _ = _remotePreparation.ContinueWith(done =>
                {
                    _ = done.Exception;
                }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                _ = PrepareRemoteCoreAsync(completion, beforeCache);
            }
            return token.CanBeCanceled ? EncryptedBundleCache.ObserveAsync(_remotePreparation, token) : _remotePreparation;
        }

        private async Task PrepareRemoteCoreAsync(TaskCompletionSource<bool> completion, Task beforeCache)
        {
            EncryptedBundleCache candidate = null;
            try
            {
                var token = _remoteLifetime.Token;
                if (beforeCache != null)
                {
                    await EncryptedBundleCache.ObserveAsync(beforeCache, token);
                }
                candidate = await OpenRemoteAsync(_cacheRoot, _versionContentRoot, _description, token);
                token.ThrowIfCancellationRequested();
                CheckUnchanged();
                Cache = candidate;
                completion.TrySetResult(true);
            }
            catch (Exception error)
            {
                try
                {
                    if (candidate != null)
                    {
                        await candidate.CloseAsync();
                    }
                }
                catch (Exception cleanup)
                {
                    error = new AggregateException("Remote cache preparation and release both failed.", error, cleanup);
                }
                completion.TrySetException(error);
            }
        }

        private static Task<EncryptedBundleCache> OpenRemoteAsync(string cacheRoot, string versionRoot,
            EncryptedBundleDescription description, CancellationToken token)
        {
            if (string.IsNullOrEmpty(cacheRoot))
            {
                throw new ArgumentException("Protected remote Bundles require a dedicated cipher cache path.", nameof(cacheRoot));
            }
            return EncryptedBundleCache.OpenAsync(cacheRoot, description, token, excludedRoot: versionRoot);
        }

        internal static EncryptedBundleDescription ReadShippedDescription(string root, bool allowLoopback, CancellationToken token)
        {
            using var files = ShippedFiles.Open(root, allowLoopback, token);
            return files.Description;
        }

        private static bool SameLocalPath(string actual, string expected) => string.Equals(OwnedWindowsFiles.LocalAbsolute(actual),
            OwnedWindowsFiles.LocalAbsolute(expected), StringComparison.OrdinalIgnoreCase);

        private static void RequireUninitializedProviders()
        {
            if (Addressables.ResourceManager.ResourceProviders.Count != 0)
            {
                throw new InvalidOperationException("An Addressables provider already registered before the fixed startup gate.");
            }
        }

        private sealed class ShippedFiles : IDisposable
        {
            private IDisposable _root;
            private FileStream _description;
            private FileStream _settings;
            private FileStream _catalog;
            internal EncryptedBundleDescription Description
            {
                get; private set;
            }

            internal static ShippedFiles Open(string root, bool allowLoopback, CancellationToken token)
            {
                var files = new ShippedFiles();
                try
                {
                    files._root = OwnedWindowsFiles.PinDirectory(root, create: false);
                    files._description = OwnedWindowsFiles.ReadPinned(Path.Combine(root, EncryptedBundleDescription.FileName));
                    var description = EncryptedBundleDescription.Parse(ReadText(files._description), allowLoopback);
                    files._settings = OwnedWindowsFiles.ReadPinned(Path.Combine(root, "settings.json"));
                    files._catalog = OwnedWindowsFiles.ReadPinned(Path.Combine(root, description.CatalogName));
                    if (AuthenticatedBundleStream.Hash(files._settings, token) != description.SettingsSha256 ||
                        AuthenticatedBundleStream.Hash(files._catalog, token) != description.CatalogSha256)
                    {
                        throw new InvalidDataException("The shipped settings or Catalog differs from the frozen delivery description.");
                    }
                    files._settings.Position = 0;
                    FrozenAddressablesRoutes.CheckRuntimeSettings(ReadText(files._settings), description.CatalogName);
                    files.Description = description;
                    return files;
                }
                catch
                {
                    files.Dispose();
                    throw;
                }
            }

            public void Dispose()
            {
                try
                {
                    _catalog?.Dispose();
                }
                finally
                {
                    try
                    {
                        _settings?.Dispose();
                    }
                    finally
                    {
                        try
                        {
                            _description?.Dispose();
                        }
                        finally
                        {
                            _root?.Dispose();
                        }
                    }
                }
            }
        }

        internal static string ReadText(FileStream file)
        {
            if (file.Length > EncryptedBundleDescription.MaximumBytes)
            {
                throw new InvalidDataException("Local metadata exceeds the supported size.");
            }
            using var text = new StreamReader(file,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
                detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            return text.ReadToEnd();
        }

        void IEncryptedBundleSession.CheckUnchanged() => CheckUnchanged();

        internal void CheckUnchanged()
        {
            if (Environment.CurrentManagedThreadId != _thread || _closing != null || Addressables.InternalIdTransformFunc != _transform ||
                Addressables.WebRequestOverride != null || !Addressables.ResourceLocators.SequenceEqual(_locators) ||
                !Addressables.ResourceManager.ResourceProviders.Where(candidate => _providerIds.Contains(candidate.ProviderId)).SequenceEqual(_providers))
            {
                throw new InvalidOperationException("The selected protected content and Addressables configuration must remain fixed throughout the session.");
            }
        }

        private string ResolveSourceId(string source) => source.StartsWith(EncryptedBundleBinding.EmbeddedPrefix, StringComparison.Ordinal)
            ? _versionContentRoot.Replace('\\', '/') + source.Substring(FrozenAddressablesRoutes.RuntimeToken.Length) : source;

        EncryptedBundleRecord IEncryptedBundleSession.ResolveTransfer(IResourceLocation location) => ResolveTransfer(location);

        internal EncryptedBundleRecord ResolveTransfer(IResourceLocation location)
        {
            if (location.ProviderId != _providerId || !_transfers.TryGetValue(ResolveSourceId(location.InternalId.Replace('\\', '/')), out var record) ||
                !(location.Data is AssetBundleRequestOptions options) || options.BundleName != record.Binding.BundleName ||
                options.BundleSize != record.CipherLength || !FrozenAddressablesRoutes.NoUnityCacheVersion(options.Hash))
            {
                throw new InvalidDataException("Unverified protected transfer route.");
            }
            return record;
        }

        EncryptedBundleRecord IEncryptedBundleSession.ResolveMount(IResourceLocation location) => ResolveMount(location);

        internal EncryptedBundleRecord ResolveMount(IResourceLocation location) => location.ProviderId == _providerId &&
            _mounts.TryGetValue(location.InternalId, out var record) ? record : throw new InvalidDataException("Unverified protected mount route.");

        private string Transform(IResourceLocation location)
        {
            if (location.ProviderId != _providerId || location.ResourceType != typeof(IAssetBundleResource))
            {
                return location.InternalId;
            }
            CheckUnchanged();
            var record = ResolveTransfer(location);
            if (record.Binding.Mode == EncryptedBundleDeliveryMode.Embedded)
            {
                return EmbeddedPath(record);
            }
            return Cache != null && Cache.TryGetVerifiedPath(record, out string path) ? path : record.Binding.SourceId;
        }

        private string EmbeddedPath(EncryptedBundleRecord record) => Path.Combine(_versionContentRoot,
            EncryptedBundleBinding.EmbeddedFolder, record.Binding.GroupGuid, record.Binding.RelativePath);

        Task IEncryptedBundleSession.EnsureCiphertextAsync(EncryptedBundleRecord record, Action<EncryptedBundleCache.TransferProgress> progress)
            => EnsureCiphertextAsync(record, progress);

        internal Task EnsureCiphertextAsync(EncryptedBundleRecord record, Action<EncryptedBundleCache.TransferProgress> progress)
        {
            if (record.Binding.Mode == EncryptedBundleDeliveryMode.RemoteHttps)
            {
                return RequireRemote().EnsureAsync(record, reportProgress: progress);
            }
            progress(new EncryptedBundleCache.TransferProgress(0));
            return Task.Run(() =>
            {
                using var file = OpenEmbedded(record);
                RecordEmbeddedHash(AuthenticatedBundleStream.ValidateCipher(file, record, CancellationToken.None));
            });
        }

        Task<AuthenticatedBundleStream> IEncryptedBundleSession.OpenBundleAsync(EncryptedBundleRecord record,
            Action<EncryptedBundleCache.TransferProgress> progress) => OpenBundleAsync(record, progress);

        internal Task<AuthenticatedBundleStream> OpenBundleAsync(EncryptedBundleRecord record,
            Action<EncryptedBundleCache.TransferProgress> progress)
        {
            if (record.Binding.Mode == EncryptedBundleDeliveryMode.RemoteHttps)
            {
                return RequireRemote().OpenAuthenticatedAsync(record, Keys, reportProgress: progress);
            }
            progress(new EncryptedBundleCache.TransferProgress(0));
            return Task.Run(() => AuthenticatedBundleStream.OpenVerified(OpenEmbedded(record), record, Keys,
                CancellationToken.None, RecordEmbeddedHash));
        }

        private void RecordEmbeddedHash(long bytes) => Interlocked.Add(ref _embeddedCipherHashBytes, bytes);

        private FileStream OpenEmbedded(EncryptedBundleRecord record)
        {
            try
            {
                return OwnedWindowsFiles.OpenRead(EmbeddedPath(record));
            }
            catch (IOException error)
            {
                throw new EncryptedBundleIntegrityException("The installed protected Bundle is missing or unreadable.", error);
            }
        }

        private EncryptedBundleCache RequireRemote() => Cache ?? throw new InvalidOperationException("The protected remote cache is not ready. Call PrepareRemoteAsync first.");

        /// <summary>在 Unity 主线程发起关闭，等待原生卸载和密钥归还后再关闭密文缓存。</summary>
        /// <returns>受理后重复调用返回同一任务。若 Unity 没有发出完成信号，任务会持续等待。</returns>
        /// <remarks>原生卸载未能确认时任务失败，并保留 Unity 可能仍在读取的流和缓存。
        /// 因尚有句柄或提供者工作被拒绝时，先释放句柄并等待在途工作结束，再调用本方法。</remarks>
        /// <exception cref="InvalidOperationException">在其他线程调用，或仍有受保护句柄或提供者工作在途。调用时直接抛出。</exception>
        public Task CloseAsync()
        {
            if (Environment.CurrentManagedThreadId != _thread)
            {
                throw new InvalidOperationException("Close encrypted delivery on the Unity thread.");
            }
            if (_closing != null)
            {
                return _closing;
            }
            if (Provider.Pending != 0 || Provider.HasOwners)
            {
                throw new InvalidOperationException("Release all protected handles and let outstanding provider work settle before closing delivery.");
            }

            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _closing = completion.Task;
            _ = FinishCloseAsync(completion);
            return _closing;
        }

        private async Task FinishCloseAsync(TaskCompletionSource<bool> completion)
        {
            try
            {
                _remoteLifetime?.Cancel();
                if (_remotePreparation != null)
                {
                    try
                    {
                        await _remotePreparation;
                    }
                    catch (Exception)
                    {
                        // 准备失败由原任务报告，关闭仍要继续等待原生卸载。
                    }
                }
                await Provider.DrainUnloadsAsync();
                if (Addressables.InternalIdTransformFunc == _transform)
                {
                    Addressables.InternalIdTransformFunc = null;
                }
                Provider.Detach();
                if (Cache != null)
                {
                    await Cache.CloseAsync();
                }
                _remoteLifetime?.Dispose();
                completion.TrySetResult(true);
            }
            catch (Exception error)
            {
                completion.TrySetException(error);
            }
        }
    }
}
