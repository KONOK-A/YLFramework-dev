using System;
using UnityEngine;

namespace YLFramework.Singletons
{
    /// <summary>可复用场景组件的单例宿主基类，释放时区分自建对象与借来的组件。</summary>
    /// <typeparam name="T">单例类型（继承时传入自身）。</typeparam>
    /// <remarks>默认可采用未激活的组件。派生类在 <see cref="OnHostRelease"/> 中清理资源。
    /// 通常释放自建宿主时销毁整个 GameObject，释放借用宿主时只销毁组件。</remarks>
    public abstract class MonoSingletonHost<T> : MonoBehaviour, ISingleton where T : MonoSingletonHost<T>
    {
        private static T _instance;
        private static bool _isQuitting;
        private bool _ownsGameObject;
        private bool _isInitialized;

        /// <summary>
        /// 当前组件是否已经释放。释放后须停止使用该组件，类型缓存中可能已有其他宿主。
        /// </summary>
        protected bool IsHostReleased
        {
            get; private set;
        }

        /// <summary>
        /// 宿主是否由创建流程提供。为 true 时正常释放会销毁整个 GameObject，收养的场景组件则只销毁组件。
        /// </summary>
        protected bool OwnsHostGameObject => _ownsGameObject;

        /// <summary>
        /// 当前实例是否就是缓存的宿主。
        /// </summary>
        protected bool IsCurrentHost => ReferenceEquals(_instance, this);

        /// <summary>
        /// 当前类型的缓存引用。释放当前宿主时，在释放钩子返回后才清除仍指向它的引用。
        /// </summary>
        protected static T CachedHost => _instance;

        /// <summary>
        /// 自建宿主的父节点；默认 null（顶级节点，按 <see cref="PersistentHost"/> 决定是否常驻）。
        /// </summary>
        protected virtual Transform HostParent => null;

        /// <summary>
        /// 自建宿主没有指定父节点时是否跨场景常驻，默认在播放中常驻。
        /// </summary>
        protected virtual bool PersistentHost => true;

        /// <summary>为当前宿主类型登记跨 Play 会话的引用和退出标记重置。</summary>
        static MonoSingletonHost()
        {
            SingletonSessionState.RegisterSessionReset(ResetHostSession);
        }

        /// <summary>
        /// 取得并初始化宿主，允许采用未激活的场景组件。非播放或退出期间没有有效缓存时返回 null。
        /// </summary>
        public static T Instance => GetInstance();

        /// <summary>
        /// 是否持有有效（未释放）的宿主；不会触发查找或创建。
        /// </summary>
        public static bool HasInstance => _instance != null && !_instance.IsHostReleased;

        /// <summary>
        /// 尝试获取有效宿主；不会触发查找或创建。
        /// </summary>
        /// <param name="instance">当前未释放的缓存宿主，失败时为 null。</param>
        /// <returns>有有效缓存时返回 true，不保证已通过 Instance 完成初始化。</returns>
        public static bool TryGetInstance(out T instance)
        {
            instance = HasInstance ? _instance : null;
            return instance != null;
        }

        /// <summary>获取并初始化宿主，依次尝试有效缓存、已有场景组件和新建对象。</summary>
        /// <param name="allowEditMode">是否允许在编辑模式下查找或创建宿主。已有缓存不受此限制。</param>
        /// <param name="createGameObject">自定义创建器必须返回已挂载 T 且可整体销毁的对象。传入 null 使用默认创建流程。</param>
        /// <param name="includeInactive">查找时是否包含未激活对象，默认 true。</param>
        /// <returns>正常获取或初始化中重入时返回当前宿主。无有效缓存且不允许创建时返回 null，包括应用退出期间。</returns>
        /// <remarks>场景扫描按 InstanceID 升序采用首个未释放组件，并释放其余可用候选。
        /// 未指定创建器时，新建以类型名命名的 GameObject 并挂载组件。初始化抛错会向上传播，后续获取可重试。</remarks>
        protected static T GetInstance(bool allowEditMode = false, Func<GameObject> createGameObject = null,
            bool includeInactive = true)
        {
            if (HasInstance)
            {
                return InitializeHost(_instance);
            }

            ReleaseDestroyedHost();
            if (!CanCreateHost(allowEditMode))
            {
                return null;
            }

            foreach (var candidate in FindObjectsByType<T>(includeInactive ? FindObjectsInactive.Include : FindObjectsInactive.Exclude,
                         FindObjectsSortMode.InstanceID))
            {
                if (candidate.IsHostReleased)
                {
                    continue;
                }

                if (_instance == null)
                {
                    _instance = candidate;
                }
                else if (candidate != _instance)
                {
                    candidate.ReleaseHost();
                }
            }
            if (!HasInstance)
            {
                var root = createGameObject == null ? new GameObject(typeof(T).Name) : createGameObject();
                var host = createGameObject == null ? root.AddComponent<T>() : root.GetComponent<T>();
                host._ownsGameObject = true;
                _instance = host;
                var parent = host.HostParent;
                if (parent != null)
                {
                    root.transform.SetParent(parent, false);
                }
                else if (Application.isPlaying && host.PersistentHost)
                {
                    DontDestroyOnLoad(root);
                }
            }
            return InitializeHost(_instance);
        }

        /// <summary>
        /// 当前是否允许创建宿主：播放中受退出状态限制，非播放中由 allowEditMode 决定。
        /// </summary>
        /// <param name="allowEditMode">非播放时是否允许创建，默认不允许。</param>
        /// <returns>播放中未进入退出流程，或在编辑模式显式允许创建时返回 true。</returns>
        protected static bool CanCreateHost(bool allowEditMode = false) =>
            Application.isPlaying ? !_isQuitting && !SingletonSessionState.IsApplicationQuitting : allowEditMode;

        /// <summary>
        /// 首次取得宿主时执行 OnSingletonInit；先置初始化标记再回调，允许回调中重入 Instance；
        /// 回调失败时回滚标记并向上抛出，允许之后重试。
        /// </summary>
        private static T InitializeHost(T host)
        {
            if (!host._isInitialized)
            {
                // 先置位再回调，保证初始化过程中重入 Instance 不会递归初始化
                host._isInitialized = true;
                try
                {
                    host.OnSingletonInit();
                }
                catch
                {
                    host._isInitialized = false;
                    throw;
                }
            }
            return host;
        }

        /// <summary>
        /// 首次取得宿主时同步执行，基类默认不执行操作。回调中可重入 Instance，抛错后下次获取会重试。
        /// </summary>
        public virtual void OnSingletonInit()
        {
        }

        /// <summary>
        /// 激活时登记：若已有其他缓存实例，则释放自己（后激活的让位于先登记者）。
        /// </summary>
        /// <remarks>重写时先调用基类，再确认自身未被释放。登记只设置缓存，初始化由首次获取触发。</remarks>
        protected virtual void Awake()
        {
            if (!Application.isPlaying || IsHostReleased)
            {
                return;
            }

            ReleaseDestroyedHost();
            if (HasInstance && _instance != this)
            {
                ReleaseHost();
            }
            else
            {
                _instance = this as T;
            }
        }

        /// <summary>
        /// 释放当前宿主：标记已释放、禁用组件、调用 <see cref="OnHostRelease"/>，然后按所有权销毁
        /// （自建宿主销毁整个 GameObject；借用组件只销毁组件）。
        /// 重复调用安全；不会影响替换实例。
        /// </summary>
        /// <param name="keepBorrowedComponent">为 true 且宿主为借用组件时，只解除缓存，不禁用组件或调用释放钩子，后续可再次采用。</param>
        protected void ReleaseHost(bool keepBorrowedComponent = false)
        {
            if (IsHostReleased)
            {
                return;
            }

            if (keepBorrowedComponent && !_ownsGameObject)
            {
                ClearIfCurrent();
                return;
            }
            IsHostReleased = true;
            if (this != null)
            {
                enabled = false;
            }

            try
            {
                OnHostRelease();
            }
            finally
            {
                // 先清缓存引用再销毁：Destroy 可能同步触发外部回调，此时 HasInstance 应已为 false
                ClearIfCurrent();
                if (this != null)
                {
                    var target = _ownsGameObject ? (UnityEngine.Object)gameObject : this;
                    if (Application.isPlaying)
                    {
                        Destroy(target);
                    }
                    else
                    {
                        DestroyImmediate(target);
                    }
                }
            }
        }

        /// <summary>宿主释放时同步清理派生类持有的资源。基类默认不执行操作。</summary>
        /// <remarks>主动释放时先调用此钩子，即使抛错也会继续清除自身缓存和销毁对象。
        /// 外部销毁后补做释放时 Unity 对象可能已失效，避免无条件访问其原生成员。</remarks>
        protected virtual void OnHostRelease()
        {
        }

        /// <summary>
        /// 外部销毁宿主时调用：若尚未释放则先执行 <see cref="OnHostRelease"/>，最后清空缓存引用。
        /// </summary>
        /// <remarks>重写时保留基类调用，模块资源清理应集中在 OnHostRelease。</remarks>
        protected virtual void OnDestroy()
        {
            try
            {
                if (!IsHostReleased)
                {
                    IsHostReleased = true;
                    OnHostRelease();
                }
            }
            finally
            {
                ClearIfCurrent();
            }
        }

        /// <summary>应用退出时禁止本类型在运行模式下再创建宿主。重写时先调用基类，避免退出逻辑触发新建。</summary>
        protected virtual void OnApplicationQuit() => _isQuitting = true;

        /// <summary>访问缓存时补做宿主清理，覆盖从未激活因而收不到 OnDestroy 的对象。</summary>
        private static void ReleaseDestroyedHost()
        {
            // 托管引用仍存在但 Unity 对象已销毁时，仍可通过原引用执行托管资源清理。
            if (!ReferenceEquals(_instance, null) && _instance == null)
            {
                _instance.ReleaseHost();
            }
        }

        /// <summary>为新 Play 会话兜底释放已销毁宿主，并确保缓存和退出标记最终被重置。</summary>
        private static void ResetHostSession()
        {
            try
            {
                ReleaseDestroyedHost();
            }
            finally
            {
                ResetHostReference();
            }
        }

        /// <summary>仅当自身仍为当前宿主时清空缓存，避免旧对象的迟到清理移除替换实例。</summary>
        private void ClearIfCurrent()
        {
            if (ReferenceEquals(_instance, this))
            {
                _instance = null;
            }
        }

        /// <summary>
        /// 清空宿主缓存引用与退出标记，不清理模块资源；模块资源由各模块自己的会话清理逻辑负责。
        /// </summary>
        protected static void ResetHostReference()
        {
            _instance = null;
            _isQuitting = false;
        }
    }
}
