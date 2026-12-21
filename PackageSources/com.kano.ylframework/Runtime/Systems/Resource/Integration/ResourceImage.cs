using System;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.UI;
using UnityEngine.U2D;

namespace YLFramework.Resource
{
    /// <summary>将加载的图片显示在 Unity UI 上。组件只释放自身的请求、租约与临时 Sprite，不接管目标原有的纹理或 Sprite。</summary>
    [AddComponentMenu("YLFramework/资源/Resource Image")]
    [DisallowMultipleComponent]
    public sealed class ResourceImage : MonoBehaviour
    {
        /// <summary>指定组件按动态图片地址、目录资产或图集子图解释输入。</summary>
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
        [SerializeField] private string address;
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

        /// <summary>最近一次加载或显示检查的状态。成功后若对象被外部销毁，状态仍可能变为失败。</summary>
        public ResourceRequestStatus Status { get; private set; } = ResourceRequestStatus.Canceled;
        /// <summary>最近一次加载或显示失败原因；刷新开始或清空后清除。</summary>
        public ResourceException Error
        {
            get; private set;
        }
        /// <summary>当前是否仍持有尚未完成的图片或目录请求。</summary>
        public bool IsLoading => _pendingRequest is { IsDone: false };
        /// <summary>当前一轮加载或显示检查有结果时，按订阅顺序通知观察者。清空或停用不会主动通知。</summary>
        /// <remarks>回调接收当前组件，可读取 Status 和 Error。观察者抛错会单独记录。
        /// 刷新可能同步完成，请在设置输入前订阅，用原委托退订。回调中重新设置输入可能使后续观察者读到新一轮状态。</remarks>
        public event Action<ResourceImage> Completed;

        /// <summary>显示目标，支持 Image 或 RawImage。更换时先清理原显示再刷新。未指定时尝试同物体上的组件。</summary>
        /// <exception cref="ArgumentException">指定了 Image 和 RawImage 以外的有效组件。</exception>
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

        /// <summary>设置本地或网络图片并刷新。停用时只记录输入，启用后按 Load On Enable 配置或手动刷新。</summary>
        /// <param name="imageLocation">PNG 或 JPEG 的完整本地路径或 HTTP(S) URL。null 或空串不启动请求。</param>
        public void SetImage(string imageLocation)
        {
            source = ImageSource.Location;
            location = imageLocation;
            Refresh();
        }

        /// <summary>按官方地址显示图片。指定子对象时改用接受 AssetReference 的 SetImage 重载。</summary>
        /// <param name="imageAddress">官方精确地址。Image 优先查询 Sprite，RawImage 查询 Texture。</param>
        /// <exception cref="ArgumentException">地址为 null、空串或纯空白。</exception>
        public void SetAddress(string imageAddress)
        {
            if (string.IsNullOrWhiteSpace(imageAddress))
            {
                throw new ArgumentException("An exact Addressables address is required.", nameof(imageAddress));
            }

            source = ImageSource.Catalog;
            address = imageAddress;
            assetReference = null;
            Refresh();
        }

        /// <summary>读取官方 RuntimeKey，不使用 AssetReference 实例上的共享操作槽。</summary>
        /// <param name="reference">带有效运行时键的图片引用。图集子图引用按 Sprite 查询。</param>
        /// <exception cref="ArgumentException">引用为空或运行时键无效。</exception>
        public void SetImage(AssetReference reference)
        {
            if (reference == null || !reference.RuntimeKeyIsValid())
            {
                throw new ArgumentException("A valid Addressables asset reference is required.", nameof(reference));
            }
            source = ImageSource.Catalog;
            assetReference = reference;
            address = null;
            Refresh();
        }

        /// <summary>按官方 Atlas address 取得本组件自有 Sprite 克隆，不订阅全局 atlasRequested。</summary>
        /// <param name="atlasAddress">主 SpriteAtlas 的精确地址，显示目标须为 Image。</param>
        /// <param name="name">图集中要显示的精确 Sprite 名称，不能为空白。</param>
        /// <exception cref="ArgumentException">图集地址或名称为空白。</exception>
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
            assetReference = null;
            spriteName = name;
            Refresh();
        }

        /// <summary>显式引用主 SpriteAtlas；只拥有 GetSprite 返回的克隆，不销毁借用的 Atlas。</summary>
        /// <param name="reference">主图集引用，不指定子对象。显示目标须为 Image。</param>
        /// <param name="name">图集中要显示的精确 Sprite 名称，不能为空白。</param>
        /// <exception cref="ArgumentException">引用为空、无效、指定了子对象或名称为空白。</exception>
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
            address = null;
            spriteName = name;
            Refresh();
        }

        /// <summary>释放上一轮显示后，按当前输入重新加载。停用或无输入时只结束上一轮。</summary>
        /// <remarks>不会启动资源服务。远端图片更新后请使用不同的版本 URL，避免复用旧图。</remarks>
        public void Refresh()
        {
            var expectedGeneration = _generation + 1;
            try
            {
                ReleaseDisplay();
            }
            catch (Exception error)
            {
                if (_generation == expectedGeneration)
                {
                    Fail(new ResourceException(ResourceError.LoadFailed, "The previous image display could not be restored.", error));
                }

                return;
            }
            if (_generation != expectedGeneration)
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
                    {
                        Observe(system.AcquireAssetAsync<SpriteAtlas>(key));
                    }
                    else if (assetReference is AssetReferenceAtlasedSprite)
                    {
                        // 只有按 Sprite 查询才会选择 AtlasSpriteProvider，返回的克隆也由该 Provider 管理。
                        Observe(system.AcquireAssetAsync<Sprite>(key));
                    }
                    else if (acceptedTarget is RawImage)
                    {
                        Observe(system.AcquireAssetAsync<Texture>(key), LoadUnfiltered);
                    }
                    else
                    {
                        Observe(system.AcquireAssetAsync<Sprite>(key), LoadTexture2D);
                    }

                    void LoadTexture2D() => Observe(system.AcquireAssetAsync<Texture2D>(key), LoadUnfiltered);

                    // 已无匹配的图片类型时检查普通位置，保持旧目录的宽类型和错误行为。
                    void LoadUnfiltered() => Observe(system.AcquireAssetAsync<UnityEngine.Object>(key));
                }
            }
            catch (ArgumentException error)
            {
                Fail(new ResourceException(ResourceError.InvalidAddress, "Invalid image resource address.", error));
            }

            void Observe<T>(ResourceRequest<AssetLease<T>> request, Action onMissingLocation = null) where T : UnityEngine.Object
            {
                _pendingRequest = request;
                request.Completed += value => Apply(value, expectedGeneration, acceptedTarget,
                    acceptedSource, acceptedSpriteName, onMissingLocation);
            }
        }

        /// <summary>清空输入，释放当前请求和租约并销毁自有 Sprite。仅在目标仍显示本组件内容时恢复旧值。</summary>
        public void Clear()
        {
            location = null;
            address = null;
            assetReference = null;
            var expectedGeneration = _generation + 1;
            try
            {
                ReleaseDisplay();
            }
            finally
            {
                if (_generation == expectedGeneration)
                {
                    Error = null;
                    Status = ResourceRequestStatus.Canceled;
                }
            }
        }

        /// <summary>旧请求完成时目标可能已经更换。只领取当前轮且目标未变的结果，其余请求自行释放未领取的租约。</summary>
        private void Apply<T>(ResourceRequest<AssetLease<T>> request, int expectedGeneration, Graphic acceptedTarget,
            ImageSource acceptedSource, string acceptedSpriteName, Action onMissingLocation) where T : UnityEngine.Object
        {
            if (expectedGeneration != _generation || !isActiveAndEnabled)
            {
                request.Dispose();
                return;
            }
            if (!acceptedTarget || target != acceptedTarget)
            {
                try
                {
                    FailDisplay(expectedGeneration, new ResourceException(ResourceError.LoadFailed,
                        "The image target changed or was destroyed before completion."));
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
                if (expectedGeneration != _generation || !isActiveAndEnabled || !acceptedTarget)
                {
                    return;
                }

                Status = ResourceRequestStatus.Succeeded;
                Error = null;
                Notify();
            }
            catch (Exception error)
            {
                FailDisplay(expectedGeneration, error as ResourceException ??
                    new ResourceException(ResourceError.LoadFailed,
                        "The image could not be applied to its UI target.", error));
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
        private void FailDisplay(int expectedGeneration, ResourceException failure)
        {
            if (expectedGeneration != _generation)
            {
                return;
            }

            var releasedGeneration = _generation + 1;
            try
            {
                ReleaseDisplay();
            }
            catch (Exception error)
            {
                failure = new ResourceException(ResourceError.LoadFailed, "The failed image display also failed to restore.", new AggregateException(failure, error));
            }
            if (_generation == releasedGeneration)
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
        /// <summary>停用时释放当前显示所需的资源，仍在加载时将状态改为取消。</summary>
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
        /// <summary>销毁时再次清理组件持有的显示资源，保留原始或外部替换的资产。</summary>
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
