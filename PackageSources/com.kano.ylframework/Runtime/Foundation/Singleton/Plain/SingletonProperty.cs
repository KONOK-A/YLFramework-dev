using System;
using UnityEngine;

namespace YLFramework.Singletons
{
    /// <summary>
    /// 普通类单例入口。每个封闭类型独立缓存，首次访问时创建并初始化。
    /// 释放和会话重置只清除引用，不调用业务清理。实例的使用由调用方同步。
    /// </summary>
    /// <typeparam name="T">通过无参构造创建的单例类型。Unity 组件应优先使用 MonoSingletonProperty。</typeparam>
    public class SingletonProperty<T> where T : class, ISingleton
    {
        private static readonly object _lock = new();
        private static volatile T _instance;
        private static bool _isCreating;
        private static T _initializing;

        static SingletonProperty()
        {
            SingletonSessionState.RegisterSessionReset(Dispose);
        }

        /// <summary>
        /// 构造期间禁止递归创建。初始化期间同一线程可以取得本次实例，成功返回后才对外发布。
        /// </summary>
        /// <exception cref="System.MissingMethodException">未提供公开或非公开的无参构造函数。</exception>
        /// <exception cref="System.InvalidOperationException">类型不可实例化、构造抛错、构造时递归取自身或初始化期间已释放。</exception>
        /// <remarks>普通类初始化失败时缓存保持为空。传入 MonoBehaviour 类型会走场景查找或创建流程，须在主线程使用且不可在初始化时重入。</remarks>
        public static T Instance
        {
            get
            {
                lock (_lock)
                {
                    if (_instance != null)
                    {
                        return _instance;
                    }
                    if (_isCreating)
                    {
                        return _initializing ?? throw new InvalidOperationException(
                            $"[Singleton] 构造 {typeof(T).FullName} 时不能递归获取同一单例。");
                    }

                    _isCreating = true;
                    try
                    {
                        if (typeof(MonoBehaviour).IsAssignableFrom(typeof(T)))
                        {
                            return _instance = SingletonCreator.CreateMonoSingleton<T>();
                        }

                        var instance = SingletonCreator.CreateNonPublicConstructorObject<T>();
                        // 将同线程递归访问限定在初始化阶段，构造未完成前不能把半成品交给调用方。
                        _initializing = instance;
                        instance.OnSingletonInit();
                        if (_initializing == null)
                        {
                            throw new InvalidOperationException($"[Singleton] {typeof(T).FullName} 在初始化期间已释放。");
                        }
                        _instance = instance;
                        return instance;
                    }
                    finally
                    {
                        _initializing = null;
                        _isCreating = false;
                    }
                }
            }
        }

        /// <summary>当前是否已完成初始化，不触发创建。</summary>
        public static bool HasInstance => _instance != null;

        /// <summary>尝试获取已完成初始化的单例，不触发创建。</summary>
        /// <param name="instance">已发布的实例，未完成初始化或缓存已清除时为 null。</param>
        /// <returns>当前有已发布实例时返回 true。</returns>
        public static bool TryGetInstance(out T instance)
        {
            instance = _instance;
            return instance != null;
        }

        /// <summary>清空当前类型的缓存，下次访问 Instance 时重新创建。</summary>
        public static void Dispose() => Release(null);

        internal static void Release(ISingleton expected)
        {
            lock (_lock)
            {
                if (expected == null || ReferenceEquals(expected, _instance ?? _initializing))
                {
                    _instance = null;
                    _initializing = null;
                }
            }
        }
    }
}
