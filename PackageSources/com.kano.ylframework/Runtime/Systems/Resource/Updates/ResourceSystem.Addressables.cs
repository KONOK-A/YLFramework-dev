using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.Initialization;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.AddressableAssets.ResourceProviders;
using UnityEngine.ResourceManagement;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace YLFramework.Resource
{
    public sealed partial class ResourceSystem
    {
        private readonly Queue<Func<bool>> _catalogControls = new();
        private bool _isCatalogControlRunning;
        private bool _isCatalogApplyInFlight;
        private bool _hasPreparedStartupCatalogUpdates;

        /// <summary>在官方 InitializeAsync 之前验证正式 runtime data；默认不取得受控更新权限。</summary>
        /// <remarks>
        /// 显式启用代表应用组合根承诺本方最先组织初始化，并协调外部 Init/Check/Update；
        /// 公开 API 无法证明外部尚未完成的初始化不存在，本方法不反射或猜测全局引用计数。
        /// </remarks>
        private IEnumerator PrepareCatalogUpdatePolicy(ResourceManager manager)
        {
            CheckThread();
            _hasPreparedStartupCatalogUpdates = false;
            if (!Configuration.EnableStartupCatalogUpdates)
            {
                yield break;
            }
            if (_hasStartedBusiness)
            {
                throw new ResourceException(ResourceError.Busy, "The startup catalog update window cannot reopen after a business asset load.");
            }
            if (Addressables.ResourceLocators.Any())
            {
                throw new ResourceException(ResourceError.ConfigurationConflict, "Existing Addressables locators permit load-only coexistence, not controlled catalog initialization.");
            }

            RequireVerifiableRuntimeDataSource();
            var path = CatalogRuntimeDataPath();
            var provider = new JsonAssetProvider();
            provider.Initialize("YLFramework.Resource.RuntimeDataPolicy." + Guid.NewGuid().ToString("N"), null);
            var location = new ResourceLocationBase("YL runtime catalog policy", path, provider.ProviderId, typeof(ResourceManagerRuntimeData));
            location.Data = new ProviderLoadRequestOptions { IgnoreFailures = false };
            AddressablesHandleOwner<ResourceManagerRuntimeData> pin = null;
            manager.ResourceProviders.Add(provider);
            try
            {
                var handle = manager.ProvideResource<ResourceManagerRuntimeData>(location);
                try
                {
                    pin = AddressablesHandleOwner<ResourceManagerRuntimeData>.AcquireReference(manager, handle);
                }
                finally
                {
                    manager.Release(handle);
                }
                var completionObserved = false;
                handle.Completed += _ => completionObserved = true;
                while (!completionObserved)
                {
                    yield return null;
                }
                if (State != ResourceSystemState.Initializing || !IsSessionActive)
                {
                    yield break;
                }

                var completed = pin.BorrowedHandle;
                if (completed.Status != AsyncOperationStatus.Succeeded || completed.Result == null)
                {
                    throw new ResourceException(ResourceError.InvalidConfiguration, "The official Addressables runtime data could not be verified for controlled startup updates.", completed.OperationException);
                }
                if (!completed.Result.DisableCatalogUpdateOnStartup)
                {
                    throw new ResourceException(ResourceError.InvalidConfiguration, "Controlled startup updates require ResourceManagerRuntimeData.DisableCatalogUpdateOnStartup=true in the actual settings.json.");
                }
                if (Addressables.ResourceLocators.Any())
                {
                    throw new ResourceException(ResourceError.ConfigurationConflict, "Addressables locators appeared during policy verification; controlled initialization requires external coordination.");
                }
                RequireVerifiableRuntimeDataSource();
                if (!string.Equals(path, CatalogRuntimeDataPath(), StringComparison.Ordinal))
                {
                    throw new ResourceException(ResourceError.ConfigurationConflict, "The official runtime data path changed during policy verification.");
                }
                _hasPreparedStartupCatalogUpdates = true;
            }
            finally
            {
                try
                {
                    pin?.Dispose();
                }
                finally
                {
                    // 只移除本次唯一 ID 的官方 Provider，绝不替换或清理外部 Provider。
                    manager.ResourceProviders.Remove(provider);
                }
            }
        }

        private static void RequireVerifiableRuntimeDataSource()
        {
            // 官方会把完整的 IResourceLocation 传给全局回调，不能用未转换的路径证明两次读取相同。
            if (Addressables.InternalIdTransformFunc != null || Addressables.WebRequestOverride != null ||
                Addressables.ResourceManager.ResourceProviders.Any(value => value.ProviderId == typeof(JsonAssetProvider).FullName))
            {
                throw new ResourceException(ResourceError.ConfigurationConflict,
                    "Controlled startup cannot verify the official runtime data with an external ID transform, web request override or runtime JSON provider.");
            }
        }

        private static string CatalogRuntimeDataPath()
        {
            // 与两个受支持版本的 Addressables.InitializeAsync(bool) 使用完全相同的路径规则。
            var path = Addressables.RuntimePath + "/settings.json";
#if UNITY_EDITOR && YL_ADDRESSABLES_5
            path = UnityEditor.SessionState.GetString(Addressables.kAddressablesRuntimeDataPath, path);
#elif UNITY_EDITOR
            path = PlayerPrefs.GetString(Addressables.kAddressablesRuntimeDataPath, path);
#endif
            return Addressables.ResolveInternalId(path);
        }

        /// <summary>查询指定键的下载大小。签名会话按冻结清单估算缺少的远端制品。</summary>
        /// <param name="keys">至少一个非空白的业务键或标签，调用时按精确字符串去重。</param>
        /// <param name="cancellation">只取消本次等待，已提交的操作仍需收尾。</param>
        /// <returns>交付预计下载的字节数。签名会话按尚未验证的远端文件去重计数，不扣除断点进度。</returns>
        public ResourceRequest<long> GetDownloadSizeAsync(IEnumerable<string> keys, CancellationToken cancellation = default)
        {
            CheckThread();
            var request = new ResourceRequest<long> { EventTrace = BeginEvent(ResourceEventSource.DownloadSize) };
            try
            {
                RequireAvailable();
                if (!TryTrackFrozenKeys(request, keys, out var frozen))
                {
                    return request;
                }
                BindCancellation(request, cancellation);
                if (!request.IsDone)
                {
                    var content = _startup.ContentUpdates;
                    var size = content == null
                        ? ObserveDelivery(request, () => Addressables.GetDownloadSizeAsync(frozen),
                            handle => handle.Result, ownsReturnedHandle: true)
                        : ObserveSignedDownloadSize(request, content, frozen);
                    Run(size, error => Fail(request, error));
                }
            }
            catch (Exception error)
            {
                Fail(request, error);
            }
            return request;
        }

        private IEnumerator ObserveSignedDownloadSize(ResourceRequest<long> request, ResourceContentUpdates content,
            string[] keys)
        {
            if (request.IsDone)
            {
                yield break;
            }
            RequireAvailable();
            request.SetSuccess(content.GetDownloadSize(keys));
            request.NotifyCompletion();
        }

        /// <summary>按官方 Union 下载依赖，显式归还本方 Handle，不取得业务资产 Lease。</summary>
        /// <param name="keys">至少一个非空白的业务键或标签，调用时固定并去重。</param>
        /// <param name="cancellation">取消当前等待，默认不主动取消。</param>
        /// <returns>所有依赖下载成功时交付 true，未能完成时通过请求报告错误。</returns>
        /// <remarks>
        /// 签名会话要求依赖已验证落盘，缺失时请求以 ResourceError.SourceUnavailable 失败。
        /// 使用 ResourceContentUpdates.PrepareActiveAsync 按制品路由准备文件。
        /// 取消仅退出本消费者等待，已经启动的官方操作仍排空，不能承诺网络请求中止。
        /// </remarks>
        public ResourceRequest<bool> DownloadDependenciesAsync(IEnumerable<string> keys, CancellationToken cancellation = default)
        {
            CheckThread();
            var request = new ResourceRequest<bool> { EventTrace = BeginEvent(ResourceEventSource.Download) };
            try
            {
                RequireAvailable();
                if (!TryTrackFrozenKeys(request, keys, out var frozen))
                {
                    return request;
                }
                BindCancellation(request, cancellation);
                if (!request.IsDone)
                {
                    Run(ObserveDelivery(request, () =>
                    {
                        _startup.ContentUpdates?.RequirePreparedDependencies(frozen);
                        return Addressables.DownloadDependenciesAsync(frozen, Addressables.MergeMode.Union, false)
                            .Convert<IList<IAssetBundleResource>>();
                    }, _ => true, ownsReturnedHandle: true), error => Fail(request, error));
                }
            }
            catch (Exception error)
            {
                Fail(request, error);
            }
            return request;
        }

        /// <summary>串行执行本方官方 Catalog 检查，交付只读 ID 快照，不要求启用 Apply。</summary>
        /// <param name="cancellation">取消本次等待，不会中止已提交的官方检查。</param>
        /// <returns>可更新的目录 ID 列表，没有更新时为空。不能据此推断已应用更新。</returns>
        /// <remarks>
        /// 签名会话中此请求以 ResourceError.Unsupported 失败，请使用 ResourceContentUpdates.CheckAsync。
        /// 官方检查尝试读取的远端 Hash 缺失时报错，不当作无更新。外部 Addressables 控制操作仍须由应用协调。
        /// </remarks>
        public ResourceRequest<IReadOnlyList<string>> CheckForCatalogUpdatesAsync(CancellationToken cancellation = default)
        {
            CheckThread();
            var request = new ResourceRequest<IReadOnlyList<string>> { EventTrace = BeginEvent(ResourceEventSource.CatalogCheck) };
            try
            {
                RequireAvailable();
                if (_startup.ContentUpdates != null)
                {
                    throw new ResourceException(ResourceError.Unsupported, "Use the signed session's CheckAsync to check for releases.");
                }
                Track(request);
                BindCancellation(request, cancellation);
                QueueCatalogControl(request, () => Addressables.CheckForCatalogUpdates(true), SnapshotCatalogCheck);
            }
            catch (Exception error)
            {
                Fail(request, error);
            }
            return request;
        }

        /// <summary>仅更新调用方明确列出的官方 Catalog ID；不默认更新全部，不清理 Bundle cache。</summary>
        /// <param name="catalogIds">至少一个非空白的目录 ID，调用时按精确字符串去重。</param>
        /// <param name="cancellation">取消本次等待。已提交的更新仍会阻止业务加载，直到官方操作结束。</param>
        /// <returns>至少一个官方 Catalog 的登记 Hash 改变或自定义 Locator 被替换时为 true；无变化时为 false。</returns>
        /// <remarks>
        /// 须显式启用并在官方 Init 前验证自动检查已禁用；仅业务首载前可执行。
        /// 签名会话通过 ResourceContentUpdates.PrepareAsync 准备新版本，留到下次冷启动选用。
        /// 远端 Hash 缺失或与官方登记版本不符时报错；不验证下载字节，也不撤销 Addressables 已完成的变更。
        /// </remarks>
        public ResourceRequest<bool> ApplyCatalogUpdatesAsync(IEnumerable<string> catalogIds, CancellationToken cancellation = default)
        {
            CheckThread();
            var request = new ResourceRequest<bool> { EventTrace = BeginEvent(ResourceEventSource.CatalogApply) };
            try
            {
                RequireAvailable();
                RequireStartupCatalogUpdateWindow();
                if (!TryTrackFrozenKeys(request, catalogIds, out var frozen))
                {
                    return request;
                }
                BindCancellation(request, cancellation);
                var targets = new (ResourceLocatorInfo Info, IResourceLocator Before, string LocalHash, bool HasRemoteHash)[frozen.Length];
                QueueCatalogControl(request, () =>
                {
                    // 入队之后仍可能发生业务首载或 Stop，不能只在公开入口检查一次。
                    RequireStartupCatalogUpdateWindow();
                    return StartCatalogApply(frozen, targets);
                }, handle => SnapshotCatalogApply(handle, frozen, targets), () => VerifyAppliedCatalogs(frozen, targets));
            }
            catch (Exception error)
            {
                Fail(request, error);
            }
            return request;
        }

        internal bool? StartupCatalogUpdated
        {
            get; private set;
        }

        private IEnumerator PrepareSelectedCatalog(string id)
        {
            var selected = Addressables.GetLocatorInfo(id);
            if (selected?.CatalogLocation == null)
            {
                throw new ResourceException(ResourceError.AddressNotFound,
                    "An explicit catalog ID has no official catalog location: " + id);
            }
            if (!selected.CanUpdateContent)
            {
                // 官方检查会跳过无法更新的目录，不能将跳过解释为已是最新。
                throw new ResourceException(ResourceError.InvalidConfiguration,
                    "The selected catalog has no checkable local hash or remote location: " + id);
            }

            var locator = selected.Locator;
            var catalogLocation = selected.CatalogLocation;
            const int RemoteHashIndex = (int)ContentCatalogProvider.DependencyHashIndex.Remote;
            var hashLocation = catalogLocation.Dependencies[RemoteHashIndex];
            string localHash = selected.LocalHash;
            void RequireCheckedCatalog()
            {
                var current = Addressables.GetLocatorInfo(id);
                if (!ReferenceEquals(current, selected) || !current.CanUpdateContent ||
                    !ReferenceEquals(current.Locator, locator) || current.LocalHash != localHash ||
                    !ReferenceEquals(current.CatalogLocation, catalogLocation) ||
                    !ReferenceEquals(current.CatalogLocation.Dependencies[RemoteHashIndex], hashLocation))
                {
                    throw new ResourceException(ResourceError.ConfigurationConflict,
                        "The selected catalog changed while its update was being checked: " + id);
                }
            }

            using var check = new ResourceRequest<IReadOnlyList<string>>
            {
                EventTrace = BeginEvent(ResourceEventSource.CatalogCheck)
            };
            yield return ObserveDelivery(check, () => Addressables.CheckForCatalogUpdates(true), SnapshotCatalogCheck,
                ownsReturnedHandle: false, requiredState: ResourceSystemState.Initializing);
            var available = check.TakeResult();
            RequireCheckedCatalog();
            if (!available.Contains(id, StringComparer.Ordinal))
            {
                StartupCatalogUpdated = false;
                yield break;
            }

            var ids = new[] { id };
            var targets = new (ResourceLocatorInfo Info, IResourceLocator Before, string LocalHash, bool HasRemoteHash)[1];
            using var apply = new ResourceRequest<bool>
            {
                EventTrace = BeginEvent(ResourceEventSource.CatalogApply).WithKeys(ids)
            };
            yield return ObserveDelivery(apply, () =>
            {
                RequireCheckedCatalog();
                return StartCatalogApply(ids, targets);
            }, handle => SnapshotCatalogApply(handle, ids, targets), ownsReturnedHandle: false,
                verifyAppliedCatalogs: () => VerifyAppliedCatalogs(ids, targets), requiredState: ResourceSystemState.Initializing);
            StartupCatalogUpdated = apply.TakeResult();
        }

        private AsyncOperationHandle<List<IResourceLocator>> StartCatalogApply(string[] ids,
            (ResourceLocatorInfo Info, IResourceLocator Before, string LocalHash, bool HasRemoteHash)[] targets)
        {
            for (var i = 0; i < ids.Length; i++)
            {
                var info = Addressables.GetLocatorInfo(ids[i]);
                if (info?.CatalogLocation == null)
                {
                    throw new ResourceException(ResourceError.AddressNotFound,
                        "An explicit catalog ID has no official catalog location: " + ids[i]);
                }
                targets[i] = (info, info.Locator, info.LocalHash,
                    info.CatalogLocation.Dependencies?.Count == (int)ContentCatalogProvider.DependencyHashIndex.Count);
            }
            _isCatalogApplyInFlight = true;
            return Addressables.UpdateCatalogs(ids, true);
        }

        private static IReadOnlyList<string> SnapshotCatalogCheck(AsyncOperationHandle<List<string>> handle)
        {
            // 官方 Check 会忽略无异常的空 Hash；必须在归还 pin 前验证它实际读取的依赖。
            foreach (var hash in ReadCatalogOperationGroup(handle))
            {
                RequireRemoteCatalogHash(hash);
            }
            return Array.AsReadOnly(handle.Result.ToArray());
        }

        private static bool SnapshotCatalogApply(AsyncOperationHandle<List<IResourceLocator>> handle, string[] ids,
            (ResourceLocatorInfo Info, IResourceLocator Before, string LocalHash, bool HasRemoteHash)[] targets)
        {
            var catalogs = ReadCatalogOperationGroup(handle);
            var locators = handle.Result;
            if (locators?.Count != ids.Length || catalogs.Count != ids.Length)
            {
                throw new ResourceException(ResourceError.LoadFailed, "Addressables did not return the requested catalog update results.");
            }

            var changed = false;
            for (var i = 0; i < ids.Length; i++)
            {
                var target = targets[i];
                if (!catalogs[i].IsValid() || locators[i] == null || !ReferenceEquals(locators[i], target.Info.Locator))
                {
                    throw new ResourceException(ResourceError.LoadFailed, "Addressables did not install the result for catalog ID: " + ids[i]);
                }

                // 官方也接受 Provider 直接返回 Locator；该分支没有登记 Hash，只能判断替换。
                if (catalogs[i].Result is IResourceLocator)
                {
                    changed |= !ReferenceEquals(target.Before, locators[i]);
                    continue;
                }
                if (!target.HasRemoteHash)
                {
                    continue;
                }

                // 成功加载旧的缓存或内置目录并不表示远端版本已生效。
                var hashes = ReadCatalogOperationGroup(catalogs[i]);
                var remoteHash = RequireRemoteCatalogHash(hashes[(int)ContentCatalogProvider.DependencyHashIndex.Remote], ids[i]);
                if (!string.Equals(target.Info.LocalHash, remoteHash, StringComparison.Ordinal))
                {
                    throw new ResourceException(ResourceError.LoadFailed, "Addressables did not install the remote hash for catalog ID: " + ids[i]);
                }
                changed |= !string.Equals(target.LocalHash, remoteHash, StringComparison.Ordinal);
            }
            return changed;
        }

        private static void VerifyAppliedCatalogs(string[] ids,
            (ResourceLocatorInfo Info, IResourceLocator Before, string LocalHash, bool HasRemoteHash)[] targets)
        {
            // SDK 会更新操作开始时捕获的登记，即使它已被替换。归还句柄后再核对业务实际可见的登记。
            for (int i = 0; i < ids.Length; i++)
            {
                // Provider 可为更新后的 Locator 指定新 ID，原登记对象应仍是对外可见的那一个。
                var installed = targets[i].Info;
                if (!ReferenceEquals(Addressables.GetLocatorInfo(installed.Locator), installed))
                {
                    throw new ResourceException(ResourceError.ConfigurationConflict,
                        "The selected catalog was removed or replaced during its update: " + ids[i]);
                }
            }
        }

        private static IList<AsyncOperationHandle> ReadCatalogOperationGroup(AsyncOperationHandle operation)
        {
            var dependencies = new List<AsyncOperationHandle>(1);
            operation.GetDependencies(dependencies);
            if (dependencies.Count == 1 && dependencies[0].IsValid() &&
                dependencies[0].Result is IList<AsyncOperationHandle> group)
            {
                return group;
            }
            throw new ResourceException(ResourceError.LoadFailed, "Addressables did not expose the catalog operation dependency group.");
        }

        private static string RequireRemoteCatalogHash(AsyncOperationHandle handle, string catalogId = null)
        {
            if (handle.IsValid() && handle.Status == AsyncOperationStatus.Succeeded && handle.OperationException == null &&
                handle.Result is string hash && !string.IsNullOrWhiteSpace(hash))
            {
                return hash;
            }
            throw new ResourceException(ResourceError.LoadFailed, "Addressables could not read the remote catalog hash" +
                (catalogId == null ? "." : " for catalog ID: " + catalogId), handle.IsValid() ? handle.OperationException : null);
        }

        private void RequireStartupCatalogUpdateWindow()
        {
            RequireAvailable();
            if (!StartupUpdateWindowOpen)
            {
                throw new ResourceException(ResourceError.Busy, "Catalog updates are restricted to the startup window before the first business asset load.");
            }
            if (!Configuration.EnableStartupCatalogUpdates || !_hasPreparedStartupCatalogUpdates)
            {
                throw new ResourceException(ResourceError.InvalidConfiguration, "Controlled startup catalog updates were not explicitly enabled and verified before official initialization.");
            }
        }

        private bool TryTrackFrozenKeys<T>(ResourceRequest<T> request, IEnumerable<string> keys, out string[] frozen,
            [CallerMemberName] string operation = null)
        {
            try
            {
                frozen = FreezeDeliveryKeys(keys);
                request.EventTrace = request.EventTrace.WithKeys(frozen);
            }
            finally
            {
                // 输入迭代器的 MoveNext 或 Dispose 可能在抛错前重入停止，即使枚举失败也须核对会话。
                if (State != ResourceSystemState.Ready || !IsSessionActive)
                {
                    IResourceRequest invalidated = request;
                    invalidated.PrepareInvalidation();
                    invalidated.ReleaseInvalidatedResult();
                    invalidated.NotifyInvalidation();
                }
            }
            if (request.IsDone)
            {
                return false;
            }
            RequireAvailable();
            Track(request, string.Join(", ", frozen), operation: operation);
            return true;
        }

        private static string[] FreezeDeliveryKeys(IEnumerable<string> keys)
        {
            if (keys == null)
            {
                throw new ResourceException(ResourceError.InvalidAddress, "An explicit non-empty key or catalog ID collection is required.");
            }
            var frozen = keys.Distinct(StringComparer.Ordinal).ToArray();
            if (frozen.Length == 0 || frozen.Any(string.IsNullOrWhiteSpace))
            {
                throw new ResourceException(ResourceError.InvalidAddress, "Keys and catalog IDs cannot be null, empty, or whitespace.");
            }
            return frozen;
        }

        private void QueueCatalogControl<TValue, TResult>(ResourceRequest<TResult> request,
            Func<AsyncOperationHandle<TValue>> start, Func<AsyncOperationHandle<TValue>, TResult> snapshot,
            Action verifyAppliedCatalogs = null)
        {
            _catalogControls.Enqueue(() =>
            {
                if (request.IsDone)
                {
                    return false;
                }
                Run(ObserveDelivery(request, start, snapshot, ownsReturnedHandle: false,
                    settled: ReleaseCatalogControlAfterTurn, verifyAppliedCatalogs),
                    error => Fail(request, error));
                return true;
            });
            StartNextCatalogControl();
        }

        private void StartNextCatalogControl()
        {
            while (!_isCatalogControlRunning && _catalogControls.Count != 0)
            {
                _isCatalogControlRunning = true;
                var tryStart = _catalogControls.Dequeue();
                if (tryStart())
                {
                    return;
                }
                _isCatalogControlRunning = false;
            }
        }

        private const double DownloadSampleIntervalSeconds = 0.1;

        private IEnumerator ObserveDelivery<TValue, TResult>(ResourceRequest<TResult> request,
            Func<AsyncOperationHandle<TValue>> start, Func<AsyncOperationHandle<TValue>, TResult> snapshot, bool ownsReturnedHandle,
            Action settled = null, Action verifyAppliedCatalogs = null,
            ResourceSystemState requiredState = ResourceSystemState.Ready, Action<AsyncOperationHandle> sampleDownload = null)
        {
            AddressablesHandleOwner<TValue> pin = null;
            try
            {
                if (request.IsDone)
                {
                    yield break;
                }
                if (requiredState == ResourceSystemState.Ready)
                {
                    RequireAvailable();
                }
                else if (State != requiredState || !IsSessionActive)
                {
                    throw AdmissionError();
                }
                var manager = Addressables.ResourceManager;
                var work = request.EventTrace.StartWork(ResourceEventPhase.Delivery);
                var handle = start();
                try
                {
                    // Check/Update 可能返回官方共享别名，必须立即独立 Acquire，不能 Take 掉别人的原引用。
                    pin = AddressablesHandleOwner<TValue>.AcquireReference(manager, handle);
                    pin.WorkTrace = work;
                }
                finally
                {
                    if (ownsReturnedHandle)
                    {
                        manager.Release(handle);
                    }
                }
                request.SetProgressReader(() => handle.IsValid() ? handle.PercentComplete : 1);
                // IsDone 可能先于 deferred Completed/官方 auto-release；必须先观察真实完成回调。
                var completionObserved = false;
                handle.Completed += _ =>
                {
                    completionObserved = true;
#if UNITY_EDITOR
                    pin.ObserveWork(request.IsDone);
#endif
                };
                double nextSampleAt = 0;
                while (!completionObserved)
                {
                    // 官方统计会分配访问集合并遍历依赖，按实时时钟限频。首次和交付前仍立即取样。
                    if (sampleDownload != null && !request.IsDone && Time.realtimeSinceStartupAsDouble >= nextSampleAt)
                    {
                        sampleDownload(handle);
                        nextSampleAt = Time.realtimeSinceStartupAsDouble + DownloadSampleIntervalSeconds;
                    }
                    yield return null;
                }
                if (request.IsDone)
                {
                    yield break;
                }
                TResult result;
                try
                {
                    if (!IsSessionActive || State != requiredState)
                    {
                        throw AdmissionError();
                    }
                    if (handle.Status != AsyncOperationStatus.Succeeded)
                    {
                        throw new ResourceException(ResourceError.LoadFailed, "The official Addressables delivery operation failed.", handle.OperationException);
                    }
                    sampleDownload?.Invoke(handle);
                    result = snapshot(handle);
                }
                catch (Exception deliveryError)
                {
                    ReleaseDeliveryPin(ref pin, request, deliveryError);
                    throw;
                }
                ReleaseDeliveryPin(ref pin, request);
                if (verifyAppliedCatalogs != null)
                {
                    if (!request.IsDone)
                    {
                        verifyAppliedCatalogs();
                    }
                    _isCatalogApplyInFlight = false;
                }
                request.SetSuccess(result);
                request.NotifyCompletion();
            }
            finally
            {
                try
                {
                    ReleaseDeliveryPin(ref pin, request);
                }
                finally
                {
                    if (verifyAppliedCatalogs != null)
                    {
                        _isCatalogApplyInFlight = false;
                    }
                    settled?.Invoke();
                }
            }
        }

        private void ReleaseDeliveryPin<T, TResult>(ref AddressablesHandleOwner<T> pin, ResourceRequest<TResult> request, Exception deliveryError = null)
        {
            var owned = pin;
            pin = null;
            if (owned == null)
            {
                return;
            }
            owned.SetLate(request.IsDone);
            try
            {
                owned.Dispose();
            }
            catch (Exception releaseError)
            {
                var combined = deliveryError == null ? null :
                    new AggregateException("Delivery and final pin release failed.", deliveryError, releaseError);
                // Provider.Release 可能重入取消等待。此时调用方已退出，归还错误改由停止流程报告。
                if (request.IsDone)
                {
                    RecordCleanupError(combined ?? releaseError);
                }
                else if (combined != null)
                {
                    throw combined;
                }
                else
                {
                    throw;
                }
            }
        }

        private void ReleaseCatalogControlAfterTurn()
        {
            var released = false;
            Post(() =>
            {
                _isCatalogControlRunning = false;
                released = true;
                StartNextCatalogControl();
            });
            // Post 本身不计入在途工作。额外保留一轮工作，避免停止流程提前撤掉推进下一项的更新订阅。
            Run(WaitForCatalogControlTurn(() => released));
        }

        private static IEnumerator WaitForCatalogControlTurn(Func<bool> released)
        {
            while (!released())
            {
                yield return null;
            }
        }
    }
}
