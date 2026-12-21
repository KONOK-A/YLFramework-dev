namespace YLFramework.Singletons
{
    /// <summary>
    /// 纯 C# 单例基类：继承后通过静态 <see cref="Instance"/> 访问，首次访问时经 <see cref="SingletonCreator"/> 创建并调用
    /// <see cref="OnSingletonInit"/>。
    /// <see cref="Dispose"/> 只释放实例引用，不会调用任何清理/销毁回调，下次访问 Instance 会重新创建。
    /// </summary>
    /// <typeparam name="T">单例类型（继承时传入自身）。</typeparam>
    public abstract class Singleton<T> : ISingleton where T : Singleton<T>
    {
        /// <summary>
        /// 首次访问时经无参构造创建并同步初始化。初始化抛错后下次访问可重试。
        /// </summary>
        /// <exception cref="System.MissingMethodException">未提供公开或非公开的无参构造函数。</exception>
        /// <exception cref="System.InvalidOperationException">类型不可实例化、构造抛错、构造时递归取自身或初始化期间已释放。</exception>
        public static T Instance => SingletonProperty<T>.Instance;

        /// <summary>
        /// 当前是否已有完成初始化的实例，不触发创建。
        /// </summary>
        public static bool HasInstance => SingletonProperty<T>.HasInstance;

        /// <summary>
        /// 尝试获取已创建的单例实例（不会触发创建）
        /// </summary>
        /// <param name="instance">已发布的实例，未完成初始化或缓存已清除时为 null。</param>
        /// <returns>当前有已发布实例时返回 true。</returns>
        public static bool TryGetInstance(out T instance) => SingletonProperty<T>.TryGetInstance(out instance);

        /// <summary>
        /// 构造成功后、发布到缓存前调用。此时同一线程访问 Instance 可取得自身，基类默认不执行操作。
        /// </summary>
        public virtual void OnSingletonInit()
        {
        }

        /// <summary>
        /// 仅当本实例仍为当前单例时清缓存，重复释放旧实例不影响后继。
        /// </summary>
        /// <remarks>重写时自行释放业务资源并调用基类实现清除缓存。会话重置只清缓存，不代为调用此方法。</remarks>
        public virtual void Dispose()
        {
            SingletonProperty<T>.Release(this);
        }
    }
}
