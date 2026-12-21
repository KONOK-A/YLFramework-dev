using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.Scripting;

namespace YLFramework.Resource.Encryption
{
    internal interface IEncryptedBundleSession
    {
        void CheckUnchanged();
        EncryptedBundleRecord ResolveTransfer(IResourceLocation location);
        EncryptedBundleRecord ResolveMount(IResourceLocation location);
        Task EnsureCiphertextAsync(EncryptedBundleRecord record, Action<EncryptedBundleCache.TransferProgress> progress);
        Task<AuthenticatedBundleStream> OpenBundleAsync(EncryptedBundleRecord record, Action<EncryptedBundleCache.TransferProgress> progress);
    }

    // Catalog 只用此类型标识挂载。Addressables 的预下载会跳过非 IAssetBundleResource 类型。
    [Preserve]
    internal sealed class EncryptedBundleMount
    {
    }

    [Preserve]
    internal sealed class EncryptedMountedBundle : IAssetBundleResource
    {
        internal readonly AssetBundle Bundle;
        internal readonly AuthenticatedBundleStream Reader;
        internal readonly string Id;

        internal EncryptedMountedBundle(string id, AssetBundle bundle, AuthenticatedBundleStream reader)
        {
            Id = id;
            Bundle = bundle;
            Reader = reader;
        }

        public AssetBundle GetAssetBundle() => Bundle;
    }

    /// <summary>由 Addressables 目录注册，负责保护组的密文预下载与异步挂载。包内资产仍交给官方 BundledAssetProvider。</summary>
    /// <remarks>固定交付或签名启动会话负责绑定此提供者。业务通过资源服务或官方异步 API 使用，不支持同步等待挂载或下载。</remarks>
    [Preserve]
    public sealed class EncryptedAssetBundleProvider : ResourceProviderBase
    {
        internal const int UnityReadBufferBytes = 32 * 1024;
        private readonly Dictionary<string, Task> _unloading = new Dictionary<string, Task>(StringComparer.Ordinal);
        private readonly List<EncryptedMountedBundle> _unconfirmed = new List<EncryptedMountedBundle>();
        private IEncryptedBundleSession _session;
        private Action _onMountAttempt;
        private int _ownedMounts;
        private int _ownedTransfers;

        private sealed class CiphertextReceipt : IAssetBundleResource
        {
            internal static readonly CiphertextReceipt Instance = new CiphertextReceipt();

            public AssetBundle GetAssetBundle() => null;
        }

        internal bool HasOwners => _ownedMounts != 0 || _ownedTransfers != 0;

        internal int Pending
        {
            get; private set;
        }
        internal int Mounted
        {
            get; private set;
        }
        internal int Creates
        {
            get; private set;
        }
        internal int Unloads
        {
            get; private set;
        }
        internal int StreamsClosed
        {
            get; private set;
        }
        internal int Unloading => _unloading.Count;
        internal Exception UnloadFailure
        {
            get; private set;
        }

        internal void Attach(IEncryptedBundleSession session, Action onMountAttempt = null)
        {
            if (_session != null)
            {
                throw new InvalidOperationException("The protected Addressables provider already has an owner.");
            }
            _onMountAttempt = onMountAttempt;
            _session = session;
        }

        internal void Detach()
        {
            _session = null;
            _onMountAttempt = null;
        }

        /// <summary>选择普通依赖加载时的默认结果类型，将传输描述与实际挂载分开。</summary>
        /// <param name="location">目录中归此提供者处理的位置。</param>
        /// <returns>传输位置默认返回 object 类型，挂载位置返回 IAssetBundleResource 类型。</returns>
        public override Type GetDefaultType(IResourceLocation location) => location.ResourceType == typeof(IAssetBundleResource)
            ? typeof(object) : typeof(IAssetBundleResource);

        /// <summary>判断请求的结果类型是否可由此提供者处理，不执行路由或文件校验。</summary>
        /// <param name="type">Addressables 请求的结果类型。</param>
        /// <param name="location">传输或挂载位置。</param>
        /// <returns>显式请求 IAssetBundleResource，或以 object 查询传输位置时为 true。</returns>
        public override bool CanProvide(Type type, IResourceLocation location) => type == typeof(IAssetBundleResource) ||
            (type == typeof(object) && location.ResourceType == typeof(IAssetBundleResource));

        /// <summary>由 Addressables 提交依赖，按位置和请求类型处理描述、预下载或挂载。</summary>
        /// <param name="handle">本次提供操作的句柄。完成结果或错误通过该句柄交还给 ResourceManager。</param>
        public override void Provide(ProvideHandle handle)
        {
            // 普通加载使用默认类型，预下载显式请求 IAssetBundleResource。两种类型让官方缓存区分描述依赖和实际传输。
            if (handle.Location.ResourceType == typeof(IAssetBundleResource) && handle.Type == typeof(object))
            {
                // 资产加载只由相邻的挂载节点执行实际读取，描述节点若也下载会与挂载争用同一制品。
                handle.Complete<object>(null, true, null);
                return;
            }

            handle.SetWaitForCompletionCallback(RejectSynchronousWait);
            var owner = _session;
            if (owner == null)
            {
                handle.Complete<IAssetBundleResource>(null, false, new InvalidOperationException("Protected assets require the application's verified encryption startup."));
                return;
            }
            _ = ProvideAsync(owner, handle);
        }

        private static bool RejectSynchronousWait() => throw new NotSupportedException("Protected Bundle transfers and mounts are asynchronous; do not call WaitForCompletion.");

        private async Task ProvideAsync(IEncryptedBundleSession owner, ProvideHandle handle)
        {
            Pending++;
            IAssetBundleResource result = null;
            Exception failure = null;
            EncryptedBundleCache.TransferProgress progress = null;

            DownloadStatus ReadProgress() => new DownloadStatus
            {
                DownloadedBytes = progress.DownloadedBytes,
                TotalBytes = progress.TotalBytes
            };

            void ReportProgress(EncryptedBundleCache.TransferProgress attempt)
            {
                progress = attempt;
                handle.SetDownloadProgressCallbacks(ReadProgress);
            }

            try
            {
                owner.CheckUnchanged();
                CheckUnloadSucceeded();
                var location = handle.Location;
                if (handle.Type != typeof(IAssetBundleResource))
                {
                    throw new InvalidDataException("Unsupported protected Bundle result type.");
                }
                if (location.ResourceType == typeof(IAssetBundleResource))
                {
                    var record = owner.ResolveTransfer(location);
                    await owner.EnsureCiphertextAsync(record, ReportProgress);
                    owner.CheckUnchanged();
                    CheckUnloadSucceeded();
                    result = CiphertextReceipt.Instance;
                    _ownedTransfers++;
                }
                else if (location.ResourceType == typeof(EncryptedBundleMount))
                {
                    var record = owner.ResolveMount(location);
                    string id = location.InternalId;
                    if (_unloading.TryGetValue(id, out var unloading))
                    {
                        await unloading;
                        owner.CheckUnchanged();
                        CheckUnloadSucceeded();
                    }
                    var reader = await owner.OpenBundleAsync(record, ReportProgress);
                    EncryptedMountedBundle mounted = null;
                    bool createUnconfirmed = false;
                    try
                    {
                        owner.CheckUnchanged();
                        CheckUnloadSucceeded();
                        Creates++;
                        _onMountAttempt?.Invoke();
                        var request = AssetBundle.LoadFromStreamAsync(reader, 0, UnityReadBufferBytes);
                        createUnconfirmed = request != null;
                        await WaitForNativeCompletionAsync(request);
                        var bundle = request.assetBundle;
                        createUnconfirmed = false;
                        if (!bundle)
                        {
                            throw new IOException("Unity rejected the authenticated Bundle stream.");
                        }
                        mounted = new EncryptedMountedBundle(id, bundle, reader);
                        Mounted++;
                        owner.CheckUnchanged();
                        CheckUnloadSucceeded();
                        result = mounted;
                        _ownedMounts++;
                    }
                    catch (Exception error) when (createUnconfirmed)
                    {
                        RetainUnconfirmed(new EncryptedMountedBundle(id, null, reader), error);
                        throw;
                    }
                    finally
                    {
                        if (result == null && !createUnconfirmed)
                        {
                            if (mounted != null)
                            {
                                await BeginUnloadAsync(mounted);
                            }
                            else
                            {
                                DisposeReader(reader);
                            }
                        }
                    }
                }
                else
                {
                    throw new InvalidDataException("Unsupported protected Bundle operation.");
                }
            }
            catch (Exception error)
            {
                failure = error;
            }
            finally
            {
                Pending--;
            }
            // Complete 会移除回调。最后再提交一次进度，让从未被轮询的操作也能留下终态样本。
            if (progress != null)
            {
                handle.SetDownloadProgressCallbacks(ReadProgress);
            }
            handle.Complete<IAssetBundleResource>(result, failure == null, failure);
        }

        /// <summary>由 Addressables 归还传输回执或发起原生卸载。方法返回时流可能仍在使用。</summary>
        /// <param name="location">产生该结果的目录位置。是否卸载由实际返回对象决定。</param>
        /// <param name="asset">本次提供的回执或挂载对象。只在确认原生卸载结束后释放挂载持有的流。</param>
        public override void Release(IResourceLocation location, object asset)
        {
            if (asset is EncryptedMountedBundle mounted)
            {
                _ownedMounts--;
                _ = BeginUnloadAsync(mounted);
            }
            else if (asset is CiphertextReceipt)
            {
                _ownedTransfers--;
            }
        }

        internal async Task DrainUnloadsAsync()
        {
            await Task.WhenAll(_unloading.Values);
            CheckUnloadSucceeded();
        }

        private void CheckUnloadSucceeded()
        {
            if (UnloadFailure != null)
            {
                throw new InvalidOperationException("A protected Bundle could not confirm native completion and release its stream.", UnloadFailure);
            }
        }

        private Task BeginUnloadAsync(EncryptedMountedBundle mounted)
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _unloading.Add(mounted.Id, completion.Task);
            _ = UnloadAsync(mounted, completion);
            return completion.Task;
        }

        private async Task UnloadAsync(EncryptedMountedBundle mounted, TaskCompletionSource<bool> completion)
        {
            try
            {
                if (!mounted.Bundle)
                {
                    throw new InvalidOperationException("Unity no longer exposes the protected Bundle for native unload.");
                }
                await WaitForNativeCompletionAsync(mounted.Bundle.UnloadAsync(true));
                Mounted--;
                Unloads++;
                DisposeReader(mounted.Reader);
                StreamsClosed++;
            }
            catch (Exception error)
            {
                RetainUnconfirmed(mounted, error);
                Debug.LogException(error);
            }
            finally
            {
                _unloading.Remove(mounted.Id);
                // 先唤醒等待此卸载的调用方，它们还须通过 CheckUnloadSucceeded 才能继续使用提供者。
                completion.TrySetResult(true);
            }
        }

        private void RetainUnconfirmed(EncryptedMountedBundle mounted, Exception error)
        {
            // 未确认原生操作结束，Unity 可能仍在读取流。保留强引用并阻止新挂载。
            _unconfirmed.Add(mounted);
            UnloadFailure ??= error;
        }

        private static void DisposeReader(AuthenticatedBundleStream reader)
        {
            try
            {
                reader.Dispose();
            }
            catch (IOException error) when (error is EncryptedBundleKeySourceException)
            {
                // 原生读取器和文件已经关闭，租约也在调用应用回调前清除了副本。只报告回调错误，不重复归还。
                Debug.LogWarning(error.Message);
            }
        }

        private static Task WaitForNativeCompletionAsync(AsyncOperation operation)
        {
            if (operation == null)
            {
                throw new InvalidOperationException("Unity did not start the protected native Bundle operation.");
            }
            if (operation.isDone)
            {
                return Task.CompletedTask;
            }
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            operation.completed += _ => completion.TrySetResult(true);
            return completion.Task;
        }
    }
}
