using System;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.UI;
using UnityEngine.U2D;

namespace YLFramework.Resource
{
    /// <summary>Unity UI 图片消费者。只拥有自己的请求、Lease 与临时 Sprite，不拥有目标上原有的 Texture/Sprite。</summary>
    [AddComponentMenu("YLFramework/Resource/Resource Image")]
    [DisallowMultipleComponent]
    public sealed class ResourceImage : MonoBehaviour
    {
        /// <summary>组件输入的解释方式，区分动态图片、官方资产与图集克隆；枚举值保留序列化身份。</summary>
        public enum ImageSource
        {
            /// <summary>完整本地路径或 HTTP(S) URL，由图片来源解码为 Texture2D。</summary>
            Location,
            /// <summary>官方 address 或 AssetReference 指向的 Texture2D 或 Sprite。</summary>
            Catalog,
            /// <summary>先取得主 SpriteAtlas 租约，再按精确名称取得组件自有的 Sprite 克隆。</summary>
            Atlas
        }

        [SerializeField, Tooltip("支持 Image 或 RawImage；留空时使用同一 GameObject 的组件。")]
        private Graphic target;
        [SerializeField] private ImageSource source;
        [SerializeField, Tooltip("完整 HTTP(S) URL 或绝对本地 PNG/JPEG 路径；保留大小写和 query。")]
        private string location;
        [SerializeField] private string projectId;
        [SerializeField] private string address;
        [SerializeField] private string subAsset;
        [SerializeField] private AssetReference assetReference;
        [SerializeField, Tooltip("显式SpriteAtlas中唯一的Sprite名称；克隆由此组件拥有，Atlas仍由原AssetLease保活。")]
        private string spriteName;
        [SerializeField] private bool loadOnEnable = true;
        [SerializeField] private bool setNativeSize;

        private IResourceRequest _pendingRequest;
        private IDisposable _lease;
        private Graphic _displayTarget;
        private UnityEngine.Object _previous;
        private UnityEngine.Object _displayed;
        private UnityEngine.Object _leasedAsset;
        private Sprite _ownedSprite;
        private int _generation;
        private bool _hasDisplay;

        /// <summary>最近一次加载或显示检查的状态；状态成功不替代后续 Unity 对象存活检查。</summary>
        public ResourceRequestStatus Status { get; private set; } = ResourceRequestStatus.Canceled;
        /// <summary>最近一次加载或显示失败原因；刷新开始或清空后清除。</summary>
        public ResourceException Error
        {
            get; private set;
        }
        /// <summary>当前是否仍持有尚未完成的图片或目录请求。</summary>
        public bool IsLoading => _pendingRequest is { IsDone: false };
        /// <summary>当前加载或显示结果的通知；Clear 与停用不主动通知，观察者异常分别记录。</summary>
        public event Action<ResourceImage> Completed;

        /// <summary>目标 Image 或 RawImage；变更会先归还原显示责任并刷新，空值时刷新尝试同物体组件。</summary>
        public Graphic Target
        {
            get => target;
            set
            {
                if (value && !(value is Image) && !(value is RawImage))
                {
                    throw new ArgumentException("ResourceImage requires an Image or RawImage.", nameof(value));
                }

                if (target == value)
                {
                    return;
                }

                target = value;
                Refresh();
            }
        }

        /// <summary>是否在下次成功应用图片时同步原始尺寸；设置属性本身不立即修改目标。</summary>
        public bool SetNativeSize
        {
            get => setNativeSize; set => setNativeSize = value;
        }
        private bool HasInput => source == ImageSource.Location ? !string.IsNullOrEmpty(location) :
            !string.IsNullOrEmpty(address) || assetReference != null && assetReference.RuntimeKeyIsValid();

        /// <summary>修改目标输入并发起新一代请求；停用时只记录输入，由 Load On Enable 或 Refresh 取得。</summary>
        public void SetImage(string imageLocation)
        {
            source = ImageSource.Location;
            location = imageLocation;
            Refresh();
        }

        /// <summary>官方 Texture2D 或 Sprite address；子对象使用官方 AssetReference，不拼接旧子资产键。</summary>
        public void SetAddress(string imageAddress)
        {
            if (string.IsNullOrWhiteSpace(imageAddress))
            {
                throw new ArgumentException("An exact Addressables address is required.", nameof(imageAddress));
            }

            source = ImageSource.Catalog;
            address = imageAddress;
            projectId = subAsset = null;
            assetReference = null;
            Refresh();
        }

        /// <summary>读取官方 RuntimeKey，不使用 AssetReference 实例上的共享操作槽。</summary>
        public void SetImage(AssetReference reference)
        {
            if (reference == null || !reference.RuntimeKeyIsValid())
            {
                throw new ArgumentException("A valid Addressables asset reference is required.", nameof(reference));
            }
            source = ImageSource.Catalog;
            assetReference = reference;
            address = projectId = subAsset = null;
            Refresh();
        }

        /// <summary>按官方 Atlas address 取得本组件自有 Sprite 克隆，不订阅全局 atlasRequested。</summary>
        public void SetAtlasSprite(string atlasAddress, string name)
        {
            if (string.IsNullOrWhiteSpace(atlasAddress))
            {
                throw new ArgumentException("An exact main SpriteAtlas address is required.", nameof(atlasAddress));
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("A unique Sprite name is required.", nameof(name));
            }

            source = ImageSource.Atlas;
            address = atlasAddress;
            projectId = subAsset = null;
            assetReference = null;
            spriteName = name;
            Refresh();
        }

        /// <summary>显式引用主 SpriteAtlas；只拥有 GetSprite 返回的克隆，不销毁借用的 Atlas。</summary>
        public void SetAtlasSprite(AssetReference reference, string name)
        {
            if (reference == null || !reference.RuntimeKeyIsValid() || !string.IsNullOrEmpty(reference.SubObjectName))
            {
                throw new ArgumentException("A valid main SpriteAtlas reference is required.", nameof(reference));
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("A unique Sprite name is required.", nameof(name));
            }
            source = ImageSource.Atlas;
            assetReference = reference;
            address = projectId = subAsset = null;
            spriteName = name;
            Refresh();
        }

        /// <summary>重新取得当前输入。远端内容换代使用不同版本 URL，不在组件内建立下载缓存或第二资源权威。</summary>
        public void Refresh()
        {
            var accepted = _generation + 1;
            try
            {
                ReleaseDisplay();
            }
            catch (Exception error)
            {
                if (_generation == accepted)
                {
                    Fail(new ResourceException(ResourceError.LoadFailed, "The previous image display could not be restored.", error));
                }

                return;
            }
            if (_generation != accepted)
            {
                return;
            }

            if (!isActiveAndEnabled || !HasInput)
            {
                Status = ResourceRequestStatus.Canceled;
                Error = null;
                return;
            }
            if (!target)
            {
                target = GetComponent<Graphic>();
            }

            if (!(target is Image) && !(target is RawImage))
            {
                Fail(new ResourceException(ResourceError.InvalidConfiguration, "ResourceImage requires an Image or RawImage target."));
                return;
            }
            if (source == ImageSource.Atlas && (!(target is Image) || string.IsNullOrWhiteSpace(spriteName)))
            {
                Fail(new ResourceException(ResourceError.InvalidConfiguration, "Atlas sprites require an Image target and a unique Sprite name."));
                return;
            }
            if (source != ImageSource.Location && (!string.IsNullOrEmpty(projectId) || !string.IsNullOrEmpty(subAsset)))
            {
                Fail(new ResourceException(ResourceError.InvalidConfiguration, "Migrate this legacy image input to an exact Addressables address or AssetReference before loading."));
                return;
            }
            var system = ResourceSystem.Current;
            if (system == null || !system.IsAvailable)
            {
                Fail(new ResourceException(ResourceError.SessionUnavailable, "Initialize ResourceSystem before loading a ResourceImage."));
                return;
            }
            Status = ResourceRequestStatus.Pending;
            Error = null;
            var acceptedTarget = target;
            var acceptedSource = source;
            var acceptedSpriteName = spriteName;
            try
            {
                if (source == ImageSource.Location)
                {
                    Observe(system.AcquireImageAsync(location));
                }
                else
                {
                    var key = assetReference != null && assetReference.RuntimeKeyIsValid()
                        ? assetReference.RuntimeKey.ToString() : address;
                    if (source == ImageSource.Atlas)
                        Observe(system.AcquireAsync<SpriteAtlas>(key));
                    else if (assetReference is AssetReferenceAtlasedSprite)
                    {
                        // Only a Sprite query selects AtlasSpriteProvider, which owns the returned Sprite clone.
                        Observe(system.AcquireAsync<Sprite>(key));
                    }
                    else if (acceptedTarget is RawImage)
                    {
                        Observe(system.AcquireAsync<Texture>(key), LoadUnfiltered);
                    }
                    else
                    {
                        Observe(system.AcquireAsync<Sprite>(key), LoadTexture2D);
                    }

                    void LoadTexture2D() => Observe(system.AcquireAsync<Texture2D>(key), LoadUnfiltered);

                    // 已无匹配的图片类型时检查普通位置，保持旧目录的宽类型和错误行为。
                    void LoadUnfiltered() => Observe(system.AcquireAsync<UnityEngine.Object>(key));
                }
            }
            catch (ArgumentException error)
            {
                Fail(new ResourceException(ResourceError.InvalidAddress, "Invalid image resource address.", error));
            }

            void Observe<T>(ResourceRequest<AssetLease<T>> request, Action onMissingLocation = null) where T : UnityEngine.Object
            {
                _pendingRequest = request;
                request.Completed += value => Apply(value, accepted, acceptedTarget, acceptedSource, acceptedSpriteName, onMissingLocation);
            }
        }

        /// <summary>清空输入并归还当前请求、租约和自有 Sprite；仅在目标仍显示本组件内容时恢复旧值。</summary>
        public void Clear()
        {
            location = null;
            address = null;
            assetReference = null;
            projectId = subAsset = null;
            var accepted = _generation + 1;
            try
            {
                ReleaseDisplay();
            }
            finally
            {
                if (_generation == accepted)
                {
                    Error = null;
                    Status = ResourceRequestStatus.Canceled;
                }
            }
        }

        /// <summary>只接受当前代且目标未变的完成结果，交割租约并应用图片；失配或失败时归还本次责任。</summary>
        private void Apply<T>(ResourceRequest<AssetLease<T>> request, int accepted, Graphic acceptedTarget,
            ImageSource acceptedSource, string acceptedSpriteName, Action onMissingLocation) where T : UnityEngine.Object
        {
            if (accepted != _generation || !isActiveAndEnabled)
            {
                request.Dispose();
                return;
            }
            if (!acceptedTarget || target != acceptedTarget)
            {
                try
                {
                    FailDisplay(accepted, new ResourceException(ResourceError.LoadFailed, "The image target changed or was destroyed before completion."));
                }
                finally
                {
                    request.Dispose();
                }
                return;
            }
            if (ReferenceEquals(_pendingRequest, request))
            {
                _pendingRequest = null;
            }

            AssetLease<T> acquired = null;
            try
            {
                if (request.Status != ResourceRequestStatus.Succeeded)
                {
                    if (onMissingLocation != null && request.IsAssetLocationMissing)
                    {
                        onMissingLocation();
                        return;
                    }
                    Status = request.Status;
                    Error = request.Error;
                    Notify();
                    return;
                }
                acquired = request.TakeResult();
                var asset = acquired.Asset;
                _previous = ReadTarget(acceptedTarget);
                _displayTarget = acceptedTarget;
                if (acceptedSource == ImageSource.Atlas)
                {
                    if (!(asset is SpriteAtlas atlas))
                    {
                        throw new ResourceException(ResourceError.TypeMismatch, "The explicit Atlas address must declare a SpriteAtlas.");
                    }

                    _ownedSprite = atlas.GetSprite(acceptedSpriteName);
                    if (!_ownedSprite)
                    {
                        throw new ResourceException(ResourceError.AddressNotFound, "SpriteAtlas does not contain Sprite: " + acceptedSpriteName);
                    }

                    if (!_ownedSprite.texture)
                    {
                        throw new ResourceException(ResourceError.LoadFailed, "The explicit SpriteAtlas has no packed Sprite texture.");
                    }

                    _displayed = _ownedSprite;
                }
                else if (acceptedTarget is RawImage)
                {
                    if (!(asset is Texture texture))
                    {
                        throw new ResourceException(ResourceError.TypeMismatch, "RawImage requires a Texture address, not a Sprite.");
                    }

                    _displayed = texture;
                }
                else
                {
                    if (asset is Sprite sprite)
                    {
                        _displayed = sprite;
                    }
                    else if (asset is Texture2D texture)
                    {
                        _ownedSprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), Vector2.one * .5f, 100, 0, SpriteMeshType.FullRect);
                        _displayed = _ownedSprite;
                    }
                    else
                    {
                        throw new ResourceException(ResourceError.TypeMismatch, "Image requires a Texture2D or Sprite address.");
                    }
                }
                // UI setter/尺寸回调可能停用、换代或销毁组件，必须先登记其可归还的真实责任。
                _hasDisplay = true;
                _leasedAsset = asset;
                _lease = acquired;
                acquired = null;
                if (acceptedTarget is RawImage rawTarget)
                {
                    rawTarget.texture = _displayed as Texture;
                    if (setNativeSize)
                    {
                        rawTarget.SetNativeSize();
                    }
                }
                else
                {
                    var image = (Image)acceptedTarget;
                    image.sprite = _displayed as Sprite;
                    if (setNativeSize)
                    {
                        image.SetNativeSize();
                    }
                }
                if (accepted != _generation || !isActiveAndEnabled || !acceptedTarget)
                {
                    return;
                }

                Status = ResourceRequestStatus.Succeeded;
                Error = null;
                Notify();
            }
            catch (Exception error)
            {
                FailDisplay(accepted, error as ResourceException ?? new ResourceException(ResourceError.LoadFailed, "The image could not be applied to its UI target.", error));
            }
            finally
            {
                acquired?.Dispose();
                request.Dispose();
            }
        }

        /// <summary>读取支持的 UI 目标当前显示对象，供恢复时按引用身份核对。</summary>
        private static UnityEngine.Object ReadTarget(Graphic graphic) => graphic is Image image ? image.sprite : ((RawImage)graphic).texture;

        /// <summary>使旧代请求失效并移出自有责任，再恢复未被外部替换的显示、销毁自有 Sprite 和归还租约。</summary>
        private void ReleaseDisplay()
        {
            _generation++;
            var pending = _pendingRequest;
            _pendingRequest = null;
            var oldTarget = _displayTarget;
            var oldDisplayed = _displayed;
            var oldPrevious = _previous;
            var hadDisplay = _hasDisplay;
            var sprite = _ownedSprite;
            var held = _lease;
            _hasDisplay = false;
            _displayed = _previous = _leasedAsset = null;
            _displayTarget = null;
            _ownedSprite = null;
            _lease = null;
            // 先移交局部清理责任，再调用可重入 UI setter；不覆盖外部代码替换的内容。
            try
            {
                pending?.Dispose();
                if (hadDisplay && oldTarget && ReferenceEquals(ReadTarget(oldTarget), oldDisplayed))
                {
                    if (oldTarget is Image image)
                    {
                        image.sprite = oldPrevious as Sprite;
                    }
                    else
                    {
                        ((RawImage)oldTarget).texture = oldPrevious as Texture;
                    }
                }
            }
            finally
            {
                try
                {
                    if (sprite)
                    {
                        if (Application.isPlaying)
                        {
                            Destroy(sprite);
                        }
                        else
                        {
                            DestroyImmediate(sprite);
                        }
                    }
                }
                finally
                {
                    held?.Dispose();
                }
            }
        }

        /// <summary>只为仍被接受的代次清理失败显示，合并恢复异常而不覆盖重入产生的新代状态。</summary>
        private void FailDisplay(int accepted, ResourceException failure)
        {
            if (accepted != _generation)
            {
                return;
            }

            var released = _generation + 1;
            try
            {
                ReleaseDisplay();
            }
            catch (Exception error)
            {
                failure = new ResourceException(ResourceError.LoadFailed, "The failed image display also failed to restore.", new AggregateException(failure, error));
            }
            if (_generation == released)
            {
                Fail(failure);
            }
        }

        /// <summary>保存失败状态与原因后通知观察者，不在此重复执行资源清理。</summary>
        private void Fail(ResourceException error)
        {
            Status = ResourceRequestStatus.Failed;
            Error = error;
            Notify();
        }

        /// <summary>逐个通知完成观察者，将各自异常记录到日志而不阻断后续通知。</summary>
        private void Notify()
        {
            if (Completed == null)
            {
                return;
            }

            foreach (Action<ResourceImage> observer in Completed.GetInvocationList())
            {
                try
                {
                    observer(this);
                }
                catch (Exception error)
                {
                    Debug.LogException(error, this);
                }
            }
        }

        /// <summary>在配置允许且已有输入时显式刷新，不隐式初始化 ResourceSystem。</summary>
        private void OnEnable()
        {
            if (loadOnEnable && HasInput)
            {
                Refresh();
            }
        }
        /// <summary>停用时归还组件当前责任，并把仍在等待的显示状态记为取消。</summary>
        private void OnDisable()
        {
            try
            {
                ReleaseDisplay();
            }
            finally
            {
                if (Status == ResourceRequestStatus.Pending)
                {
                    Status = ResourceRequestStatus.Canceled;
                }
            }
        }
        /// <summary>销毁时再次结算自身显示责任，不销毁目标原有或外部替换的资产。</summary>
        private void OnDestroy() => ReleaseDisplay();
        /// <summary>检查已显示目标、借读资产与 Sprite 纹理的 Unity 存活状态，外部销毁时结束本代显示。</summary>
        private void LateUpdate()
        {
            if (!_hasDisplay || _displayTarget && _displayed && _leasedAsset && (!(_displayed is Sprite sprite) || sprite.texture))
            {
                return;
            }

            FailDisplay(_generation, new ResourceException(ResourceError.LoadFailed, "The image target or leased Unity object was destroyed externally."));
        }
    }
}
