using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;

namespace YLFramework.Resource
{
    public sealed partial class ResourceSystem
    {
        private sealed class ImageHold
        {
            // 活跃时仅借读同一官方 operation；只有 IdleNode 非空时才拥有一份额外 Acquire pin。
            internal AsyncOperationHandle Handle;
            internal string Key;
            internal int Leases;
            internal long Bytes;
            internal double IdleSinceSeconds;
            internal LinkedListNode<ImageHold> IdleNode;
        }

        private readonly Dictionary<string, ImageHold> _imageHolds = new(StringComparer.Ordinal);
        private readonly LinkedList<ImageHold> _idleImages = new();
        private AddressablesImageProvider _imageProvider;
        private AddressablesImageProvider.Context _imageContext;
        private IDisposable _imageCacheTick;
        private long _idleImageBytes;
        private bool _isImageCacheRetired;

        /// <summary>当前由缓存保活的闲置图片数，不含仍有业务租约的图片。</summary>
        public int CachedImageCount
        {
            get
            {
                CheckThread();
                return _idleImages.Count;
            }
        }

        /// <summary>按无 mip 的 RGBA 像素估算的闲置图片字节数，不代表原生内存实测值。</summary>
        public long CachedImageEstimatedBytes
        {
            get
            {
                CheckThread();
                return _idleImageBytes;
            }
        }

        /// <summary>只注册本方唯一 Provider；重复调用不新增，不替换其他消费者的 Provider。</summary>
        private void InitializeImageProvider()
        {
            CheckThread();
            if (_imageContext != null)
            {
                return;
            }
            var providers = Addressables.ResourceManager.ResourceProviders;
            foreach (var provider in providers)
            {
                if (!string.Equals(provider.ProviderId, AddressablesImageProvider.Id, StringComparison.Ordinal))
                {
                    continue;
                }
                if (provider is not AddressablesImageProvider imageProvider)
                {
                    throw new ResourceException(ResourceError.ConfigurationConflict, "The dynamic image Provider ID is already owned by another Provider.");
                }
                _imageProvider = imageProvider;
                break;
            }
            if (_imageProvider == null)
            {
                _imageProvider = new AddressablesImageProvider();
                providers.Add(_imageProvider);
            }
            _imageContext = new AddressablesImageProvider.Context(Configuration.Images, routine => Run(routine));
        }

        /// <summary>按完整 URL 或本地 PNG、JPEG 文件的绝对路径取得图片租约。取消仅结束本次等待。</summary>
        /// <param name="location">PNG 或 JPEG 的绝对路径或 HTTP(S) URL。URL 不得含用户信息或片段，WebGL Player 不支持本地路径。</param>
        /// <param name="cancellation">取消本次等待，默认不主动取消。</param>
        /// <returns>成功时交付须独立归还的纹理租约。输入不受支持、超出预算或解码失败时请求失败。</returns>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
        /// <remarks>冷加载始终异步。等待 IO 槽时取消不启动加载；已交给 Addressables 的操作继续排空。</remarks>
        public ResourceRequest<AssetLease<Texture2D>> AcquireImageAsync(string location, CancellationToken cancellation = default)
        {
            CheckThread();
            var request = new ResourceRequest<AssetLease<Texture2D>>(lease => lease.Dispose())
            {
                EventTrace = BeginEvent(ResourceEventSource.Image, location)
            };
            try
            {
                RequireAvailable();
                InitializeImageProvider();
                var resourceLocation = AddressablesImageProvider.CreateLocation(location, _imageContext);
                TrimImageCache();
                _hasStartedBusiness = true;
                Track(request, resourceLocation.PrimaryKey);
                BindCancellation(request, cancellation);
                if (!request.IsDone)
                {
                    Run(AcquireImageRoutine(resourceLocation, request), error => Fail(request, error));
                }
                return request;
            }
            catch (ResourceException error)
            {
                return Fail(request, error);
            }
            catch (NotSupportedException error)
            {
                return Fail(request, new ResourceException(ResourceError.Unsupported,
                    "This platform does not support the requested dynamic image input.", error));
            }
            catch (ArgumentException error)
            {
                return Fail(request, new ResourceException(ResourceError.InvalidAddress,
                    "Invalid dynamic image location.", error));
            }
        }

        private IEnumerator AcquireImageRoutine(IResourceLocation location, ResourceRequest<AssetLease<Texture2D>> request)
        {
            var key = location.InternalId;
            // 未调用 ProvideResource 就没有官方 operation；预期取消无需发送 IO 或制造 SDK 失败。
            while (!request.IsDone)
            {
                bool hasLiveHandle = _imageHolds.TryGetValue(key, out var hold) && hold.Handle.IsValid();
                if (hasLiveHandle || _imageProvider.CanStart(key, _imageContext))
                {
                    RequireAvailable();
                    yield return AcquireLocationRoutine(location, key, request);
                    yield break;
                }
                yield return null;
            }
        }

        // 由统一 AssetLease 构造/Retain/Dispose 调用，不观察或反射官方全局引用计数。
        internal void OnImageLeaseAdded(IResourceLocation location, AsyncOperationHandle handle)
        {
            if (!(location?.Data is AddressablesImageProvider.Input input) || !ReferenceEquals(input.Owner, _imageContext))
            {
                return;
            }
            if (!_imageHolds.TryGetValue(location.InternalId, out var hold))
            {
                hold = new ImageHold { Key = location.InternalId, Handle = handle };
                _imageHolds.Add(hold.Key, hold);
            }
            hold.Leases++;
            if (hold.IdleNode != null)
            {
                var cached = hold.Handle;
                RemoveIdleImage(hold);
                hold.Handle = handle;
                Addressables.ResourceManager.Release(cached);
            }
        }

        internal void OnImageLeaseReleased(IResourceLocation location)
        {
            if (!(location?.Data is AddressablesImageProvider.Input input) || !ReferenceEquals(input.Owner, _imageContext))
            {
                return;
            }
            var hold = _imageHolds[location.InternalId];
            hold.Leases--;
            if (hold.Leases != 0)
            {
                return;
            }
            var options = Configuration.Images;
            var texture = hold.Handle.IsValid() ? hold.Handle.Result as Texture2D : null;
            var bytes = texture ? (long)texture.width * texture.height * 4 : 0;
            if (_isImageCacheRetired || !IsAvailable || !texture || options.IdleCapacity == 0 ||
                options.IdleCapacityBytes < bytes || options.IdleTimeToLive == TimeSpan.Zero)
            {
                _imageHolds.Remove(hold.Key);
                return;
            }
            // 此钩子先于最后一份业务 Handle 的 Release，先明确 Acquire 才能延续官方 operation。
            Addressables.ResourceManager.Acquire(hold.Handle);
            hold.Bytes = bytes;
            hold.IdleSinceSeconds = Time.realtimeSinceStartupAsDouble;
            hold.IdleNode = _idleImages.AddLast(hold);
            _idleImageBytes += bytes;
            _imageCacheTick ??= AddTick(TrimImageCache);
            TrimImageCache();
        }

        /// <summary>释放本服务为闲置图片保留的引用。活跃租约和外部纹理不受影响。</summary>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
        public void ClearIdleImageCache()
        {
            CheckThread();
            while (_idleImages.First != null)
            {
                ReleaseIdleImage(_idleImages.First.Value);
            }
            RemoveImageCacheTickIfIdle();
        }

        private void TrimImageCache()
        {
            var options = Configuration.Images;
            var nowSeconds = Time.realtimeSinceStartupAsDouble;
            while (_idleImages.First != null)
            {
                var hold = _idleImages.First.Value;
                if (!_isImageCacheRetired && hold.Handle.IsValid() &&
                    hold.Handle.Result is Texture2D texture && texture &&
                    _idleImages.Count <= options.IdleCapacity && _idleImageBytes <= options.IdleCapacityBytes &&
                    nowSeconds - hold.IdleSinceSeconds < options.IdleTimeToLive.TotalSeconds)
                {
                    break;
                }
                ReleaseIdleImage(hold);
            }
            RemoveImageCacheTickIfIdle();
        }

        private void RemoveIdleImage(ImageHold hold)
        {
            _idleImages.Remove(hold.IdleNode);
            hold.IdleNode = null;
            _idleImageBytes -= hold.Bytes;
        }

        private void ReleaseIdleImage(ImageHold hold)
        {
            RemoveIdleImage(hold);
            _imageHolds.Remove(hold.Key);
            var handle = hold.Handle;
            hold.Handle = default;
            Addressables.ResourceManager.Release(handle);
        }

        private void RemoveImageCacheTickIfIdle()
        {
            if (_idleImages.Count != 0)
            {
                return;
            }
            var tick = _imageCacheTick;
            _imageCacheTick = null;
            tick?.Dispose();
        }

        private void RetireImages()
        {
            _isImageCacheRetired = true;
            ClearIdleImageCache();
        }

        private bool HasImageWork => _imageContext != null && _imageContext.WorkCount != 0;
    }
}
