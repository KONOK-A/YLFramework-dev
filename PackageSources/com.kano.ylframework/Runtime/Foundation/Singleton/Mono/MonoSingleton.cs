using UnityEngine;
using MonoBehaviour = UnityEngine.MonoBehaviour;

namespace YLFramework.Singletons
{
    /// <summary>优先采用场景中已有组件的单例基类。若有多个候选，只警告，不销毁其余实例。</summary>
    /// <typeparam name="T">单例类型（继承时传入自身）。</typeparam>
    /// <remarks>通过 <see cref="MonoSingletonProperty{T}"/> 获取。默认仅在播放中查找或按路径特性、类型名创建，已有缓存仍可访问。
    /// <see cref="Dispose"/> 销毁本组件所在的整个 GameObject。仅当自己是当前实例时清除缓存。</remarks>
    [DisallowMultipleComponent]
    public abstract class MonoSingleton<T> : MonoBehaviour, ISingleton where T : MonoSingleton<T>
    {
        /// <summary>
        /// 取得缓存，或在播放期间查找并初始化组件。编辑模式或退出时若无缓存则返回 null。
        /// </summary>
        public static T Instance => MonoSingletonProperty<T>.Instance;

        /// <summary>
        /// 当前是否已经持有单例实例（不会触发查找或创建）
        /// </summary>
        public static bool HasInstance => MonoSingletonProperty<T>.HasInstance;

        /// <summary>
        /// 尝试获取已经持有的单例实例（不会触发查找或创建）
        /// </summary>
        /// <param name="instance">当前缓存引用。返回 false 时可能为空或指向 Unity 已销毁的对象。</param>
        /// <returns>缓存引用按 Unity 对象规则仍有效时返回 true。</returns>
        public static bool TryGetInstance(out T instance) => MonoSingletonProperty<T>.TryGetInstance(out instance);

        /// <summary>
        /// 采用或创建组件后、缓存写入前调用。重写时不要递归访问 Instance，基类默认不执行操作。
        /// </summary>
        public virtual void OnSingletonInit()
        {
        }

        /// <summary>
        /// 释放单例：若自身是当前缓存实例则走缓存释放（销毁 GameObject），否则只销毁自身的 GameObject。
        /// </summary>
        /// <remarks>重写时应调用基类实现。若宿主还承载其他组件，请注意它们也会一同销毁。</remarks>
        public virtual void Dispose()
        {
            if (MonoSingletonProperty<T>.IsCurrent(this as T))
            {
                MonoSingletonProperty<T>.Dispose();
            }
            else if (this && gameObject)
            {
                Object.Destroy(gameObject);
            }
        }

        /// <summary>
        /// 标记退出，避免重新创建。有有效缓存时销毁本组件所在的 GameObject。重写时应保留基类调用。
        /// </summary>
        protected virtual void OnApplicationQuit()
        {
            SingletonSessionState.MarkApplicationQuitting();
            if (!MonoSingletonProperty<T>.HasInstance)
            {
                return;
            }

            if (this && gameObject)
            {
                Object.Destroy(gameObject);
            }
            MonoSingletonProperty<T>.ResetIfCurrent(this as T);
        }

        /// <summary>
        /// 被销毁时若自身是当前缓存实例则清空缓存，保证外部销毁后 Instance 能重新查找/创建。
        /// </summary>
        /// <remarks>重写时调用基类实现，即使其他清理抛错也应让缓存有机会解除引用。</remarks>
        protected virtual void OnDestroy()
        {
            MonoSingletonProperty<T>.ResetIfCurrent(this as T);
        }
    }
}
