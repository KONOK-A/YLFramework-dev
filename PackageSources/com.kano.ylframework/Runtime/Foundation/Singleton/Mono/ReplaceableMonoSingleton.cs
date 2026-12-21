using UnityEngine;

namespace YLFramework.Singletons
{
    /// <summary>按 Awake 登记次序替换当前单例，即使在同一帧中也以最后登记者为准。</summary>
    /// <typeparam name="T">单例类型（继承时传入自身）。</typeparam>
    /// <remarks>播放中登记时调用 DontDestroyOnLoad，并销毁查找到的序号更小的实例所在对象。
    /// 首次访问先查找场景，找不到时创建带 HideAndDontSave 的宿主。应用退出期间仅返回已有缓存。</remarks>
    public class ReplaceableMonoSingleton<T> : MonoBehaviour where T : ReplaceableMonoSingleton<T>
    {
        private static T _instance;
        private static long _creationCounter;

        /// <summary>
        /// 登记时读取的 Time.time（秒）。判定替换顺序使用独立序号，不依赖此值。
        /// </summary>
        protected float InitializationTime;

        /// <summary>
        /// 当前实例的 Awake 登记顺序，同一帧内也能区分先后
        /// </summary>
        private long _creationOrder;

        /// <summary>登记新 Play 会话的实例缓存和登记计数重置。</summary>
        static ReplaceableMonoSingleton()
        {
            SingletonSessionState.RegisterSessionReset(ResetSessionState);
        }

        /// <summary>
        /// 单例实例；首次访问时从场景查找或创建，退出流程中无缓存时返回 null。
        /// </summary>
        public static T Instance
        {
            get
            {
                if (_instance == null)
                {
                    if (SingletonSessionState.IsApplicationQuitting)
                    {
                        return null;
                    }

                    _instance = FindFirstObjectByType<T>();
                    if (_instance == null)
                    {
                        var obj = new GameObject
                        {
                            hideFlags = HideFlags.HideAndDontSave
                        };
                        _instance = obj.AddComponent<T>();
                    }
                }

                return _instance;
            }
        }

        /// <summary>
        /// 当前是否已经持有单例实例（不会触发查找或创建）
        /// </summary>
        public static bool HasInstance => _instance != null;

        /// <summary>
        /// 尝试获取已经持有的单例实例（不会触发查找或创建）
        /// </summary>
        /// <param name="instance">当前缓存引用。返回 false 时可能为空或指向 Unity 已销毁的对象。</param>
        /// <returns>缓存引用按 Unity 对象规则仍有效时返回 true。</returns>
        public static bool TryGetInstance(out T instance)
        {
            instance = _instance;
            return instance != null;
        }

        /// <summary>
        /// 播放中按 Awake 次序登记，销毁本次查找到且序号较小的其他实例所在对象，随后更新缓存。
        /// </summary>
        /// <remarks>重写时调用基类实现完成登记。替换后旧对象仍要等 Unity 实际销毁，不要继续使用旧引用。</remarks>
        protected virtual void Awake()
        {
            if (!Application.isPlaying)
            {
                return;
            }

            InitializationTime = Time.time;
            _creationOrder = ++_creationCounter;

            DontDestroyOnLoad(this.gameObject);

            var candidates = FindObjectsByType<T>(FindObjectsSortMode.InstanceID);
            foreach (var candidate in candidates)
            {
                if (candidate == this)
                {
                    continue;
                }
                if (candidate._creationOrder < _creationOrder)
                {
                    Destroy(candidate.gameObject);
                }
            }

            _instance = this as T;
        }

        /// <summary>进入新 Play 会话时清空实例引用并重置 Awake 登记序号，不主动销毁旧对象。</summary>
        private static void ResetSessionState()
        {
            _instance = null;
            _creationCounter = 0;
        }
    }
}
