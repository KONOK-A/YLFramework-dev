using System;

namespace YLFramework.Pooling
{
    /// <summary>代表一次借用的值类型租约。调用 <see cref="Dispose"/> 归还，或调用 <see cref="Discard"/> 清理后丢弃。</summary>
    /// <typeparam name="T">由原池持有借还身份的引用对象。</typeparam>
    /// <remarks>复制件共享同一次借用，只能结束一次。结束后不要再访问原对象，租约无法阻止旧引用改写它。
    /// 请串行使用。转换为 IDisposable 会装箱。</remarks>
    public readonly struct PoolLease<T> : IDisposable where T : class
    {
        private readonly ObjectPool<T> _pool;
        private readonly T _item;
        private readonly ObjectPool<T>.Entry _entry;
        private readonly ulong _generation;

        internal PoolLease(ObjectPool<T> pool, T item, ObjectPool<T>.Entry entry, ulong generation)
        {
            _pool = pool;
            _item = item;
            _entry = entry;
            _generation = generation;
        }

        /// <summary>结束本次借用，清理对象并尝试缓存。默认租约、已结束的租约及其副本均不会重复归还对象。</summary>
        public void Dispose() => _pool?.EndLease(_item, _entry, _generation, allowCache: true);

        /// <summary>结束当前借用并永久丢弃；仍执行原池的清理，不能再次结束或重放失败清理。</summary>
        public void Discard() => _pool?.EndLease(_item, _entry, _generation, allowCache: false);
    }
}
