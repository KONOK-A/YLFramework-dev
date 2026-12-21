namespace YLFramework.Pooling
{
    /// <summary>
    /// 提供由对象自身定位原池的归还入口。仅用于支持此方式的普通借用，租约借用必须由租约结束。
    /// </summary>
    public interface IPoolType
    {
        /// <summary>
        /// 结束本次借用。归还后停止使用原引用，不能据此推断对象一定进入空闲缓存。
        /// </summary>
        void RecycleToCache();
    }
}
