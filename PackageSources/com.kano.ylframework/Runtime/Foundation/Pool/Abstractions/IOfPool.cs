namespace YLFramework.Pooling
{
    /// <summary>定义对象在借出和归还时的准备与清理回调。完成清理后，池仍可选择不缓存对象。</summary>
    /// <remarks>SafeObjectPool 借出前清除 <see cref="IsRecycled"/> 标记再调用 <see cref="OnAllocate"/>，
    /// 归还时则先设置标记再调用 <see cref="OnRecycle"/>。回调失败会传播异常，该对象不再参与复用。</remarks>
    public interface IOfPool
    {
        /// <summary>
        /// 对象被分配出池时调用。默认空实现，可按需覆盖。
        /// </summary>
        public virtual void OnAllocate()
        {
        }

        /// <summary>
        /// 对象被回收时调用，用于清理状态以便复用。
        /// Safe 池满或关闭时仍调用一次；成功归还或失败隔离后，不会因重复归还再次触发。
        /// </summary>
        void OnRecycle();

        /// <summary>
        /// 池维护的回收标记。无法据此判断对象属于哪个池，也不能区分它的多次借用。
        /// </summary>
        bool IsRecycled
        {
            get; set;
        }
    }
}
