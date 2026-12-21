using UnityEngine;

namespace YLFramework.Singletons
{
    /// <summary>保留已登记实例的常驻单例，后来的重复组件在 Awake 中销毁自身所在的 GameObject。</summary>
    /// <typeparam name="T">单例类型（继承时传入自身）。</typeparam>
    /// <remarks>首次访问优先查找场景，找不到才创建。播放中保留的实例会在 Awake 调用 DontDestroyOnLoad。
    /// 应将组件放在根对象上。应用退出期间仅返回已有缓存。</remarks>
    public class PersistentMonoSingleton<T> : MonoBehaviour where T : PersistentMonoSingleton<T>
    {
        private static T _instance;

        /// <summary>登记新 Play 会话的实例缓存重置。</summary>
        static PersistentMonoSingleton()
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
                if (_instance != null)
                {
                    return _instance;
                }
                if (SingletonSessionState.IsApplicationQuitting)
                {
                    return null;
                }
                _instance = FindFirstObjectByType<T>();
                if (_instance != null)
                {
                    return _instance;
                }
                var obj = new GameObject();
                _instance = obj.AddComponent<T>();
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
        /// 登记实例：已有实例时销毁自身；成为当前实例后常驻（同时覆盖在 Awake 之前被 Instance 创建的对象）。
        /// </summary>
        /// <remarks>重写时先调用基类实现。若自己未成为当前实例，应跳过业务初始化，避免为待销毁对象分配资源。</remarks>
        protected virtual void Awake()
        {
            if (!Application.isPlaying)
            {
                return;
            }

            if (_instance == null)
            {
                _instance = this as T;
            }
            else
            {
                if (this != _instance)
                {
                    if (this && gameObject)
                    {
                        Object.Destroy(gameObject);
                    }
                    return;
                }
            }

            //在 Awake 前被 Instance 获取的实例同样需要持久化（上游 v1.0.197 修复）。
            DontDestroyOnLoad(gameObject);
        }

        /// <summary>进入新 Play 会话时清空缓存，不主动销毁旧 GameObject。</summary>
        private static void ResetSessionState()
        {
            _instance = null;
        }
    }
}
