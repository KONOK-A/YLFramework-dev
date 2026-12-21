using System;
using YLFramework.Singletons;

namespace YLFramework.Pooling
{
    // 只给提供便利归还入口的对象记录来源。未借出、借用中和已归还不能靠可写的 IsRecycled 区分。
    internal interface IPoolBorrower<T> where T : class, IOfPool, new()
    {
        PoolOrigin<T> Origin
        {
            get; set;
        }
    }

    internal readonly struct PoolOrigin<T> where T : class, IOfPool, new()
    {
        internal readonly SafeObjectPool<T> Pool;
        internal readonly bool WasPooled;

        internal PoolOrigin(SafeObjectPool<T> pool)
        {
            Pool = pool;
            WasPooled = true;
        }
    }

    /// <summary>
    /// 按对象类型共享的池，在借出和归还时分别调用 IOfPool 的准备和清理回调。
    /// 仅凭 IsRecycled 无法判断对象来自哪个池，也不能区分同一对象的多次借用。
    /// </summary>
    /// <typeparam name="T">支持借出与回收回调的引用类型，默认通过公开无参构造函数创建。</typeparam>
    /// <remarks>请串行使用。直接借出的对象须归还原池，通过租约借出的对象须用原租约归还。</remarks>
    public sealed class SafeObjectPool<T> : IPool<T>, IDisposable, ISingleton where T : class, IOfPool, new()
    {
        private readonly ObjectPool<T> _pool;
        /// <summary>缓存不足时创建新对象的工厂，替换它不会重新初始化已有对象。</summary>
        private IObjectFactory<T> _objectFactory;
        private static WeakReference<SafeObjectPool<T>> _sessionPool;

        /// <summary>为当前封闭类型登记会话清理，使禁用 Domain Reload 时也能关闭旧池。</summary>
        static SafeObjectPool()
        {
            SingletonSessionState.RegisterSessionReset(ResetSession);
        }

        /// <summary>摘除会话弱引用并关闭原池，借出对象仍须向原池归还。</summary>
        private static void ResetSession()
        {
            // HasInstance 可先触发 SingletonProperty 注册；关闭不依赖其静态引用尚未摘除。
            var original = _sessionPool;
            _sessionPool = null;
            if (original != null && original.TryGetTarget(out var pool))
            {
                pool.Dispose();
            }
        }

        /// <summary>记录本轮单例的弱引用，供会话重置关闭准确的原实例。</summary>
        void ISingleton.OnSingletonInit() => _sessionPool = new WeakReference<SafeObjectPool<T>>(this);

        /// <summary>按需取得当前类型的池单例；旧池关闭后的新入口不接纳旧池的借出对象。</summary>
        public static SafeObjectPool<T> Instance => SingletonProperty<SafeObjectPool<T>>.Instance;

        /// <summary>将 IOfPool 回调接入普通对象池，沿用其缓存和借还检查。</summary>
        private SafeObjectPool()
        {
            _objectFactory = new DefaultObjectFactory<T>();
            _pool = new ObjectPool<T>(Create, OnAllocate, Reset, OnDiscard);
        }

        /// <summary>当前空闲数量，不包含借出及转换期对象。</summary>
        public int CurStoreCount => _pool.CurStoreCount;

        /// <summary>空闲对象数量上限，默认为 20。-1 表示不限，0 表示不缓存，缩容时不重复调用 OnRecycle。</summary>
        /// <exception cref="ArgumentOutOfRangeException">容量小于 -1。</exception>
        public int MaxPoolSize
        {
            get => _pool.MaxPoolSize; set => _pool.MaxPoolSize = value;
        }

        /// <summary>替换缓存不足时创建新对象的工厂。已借出的对象仍归还到本池。</summary>
        /// <inheritdoc cref="ObjectPool{T}.SetObjectFactory"/>
        public void SetObjectFactory(IObjectFactory<T> factory)
        {
            _pool.SetFactoryMethod(Create);
            _objectFactory = factory;
        }

        /// <summary>使用委托配置后续冷创建。</summary>
        /// <inheritdoc cref="ObjectPool{T}.SetFactoryMethod"/>
        public void SetFactoryMethod(Func<T> factoryMethod) => SetObjectFactory(new CustomObjectFactory<T>(factoryMethod));

        /// <summary>通过当前领域工厂冷创建对象；未配置工厂时抛出异常，不负责执行取得回调。</summary>
        /// <returns>工厂结果，允许为 null。</returns>
        private T Create()
        {
            if (_objectFactory == null)
            {
                throw new InvalidOperationException($"[Pool] {typeof(T).FullName} 尚未设置对象工厂。");
            }

            var item = _objectFactory.Create();
            if (item is IPoolBorrower<T> borrower && borrower.Origin.WasPooled)
            {
                throw new InvalidOperationException("[Pool] 工厂必须返回未纳入其他池的独占新对象。");
            }
            return item;
        }

        /// <summary>借出新建或复用的对象，OnAllocate 成功后才交给调用方。</summary>
        /// <inheritdoc cref="ObjectPool{T}.Allocate()"/>
        public T Allocate() => _pool.Allocate();

        /// <summary>工厂返回 null 时为 false，工厂及回调异常仍传播。</summary>
        /// <inheritdoc cref="ObjectPool{T}.TryAllocate"/>
        public bool TryAllocate(out T item) => _pool.TryAllocate(out item);

        /// <summary>通过租约借出对象，本次归还时仍由原池调用 OnRecycle。</summary>
        /// <inheritdoc cref="ObjectPool{T}.Rent"/>
        public PoolLease<T> Rent(out T item) => _pool.Rent(out item);

        /// <summary>
        /// 只归还本池直接借出的对象。即使返回 false，也不能据此继续使用对象或重试。
        /// 外来对象会引发异常。重复归还或在借还回调内再次归还同一对象会被拒绝，清理失败的对象不再复用。
        /// </summary>
        /// <inheritdoc cref="ObjectPool{T}.Recycle"/>
        public bool Recycle(T item) => _pool.Recycle(item);

        /// <summary>结束借用并执行 OnRecycle，但不缓存；不重复清理已归还对象。</summary>
        /// <inheritdoc cref="ObjectPool{T}.Discard"/>
        public void Discard(T item) => _pool.Discard(item);

        /// <summary>按目标空闲数量预热，默认执行 OnRecycle，返回实际新增缓存数。</summary>
        /// <param name="count">期望的空闲总数，不是本次创建数量；受非负上限裁剪，0容量不创建。</param>
        /// <returns>本次实际新增的缓存数。</returns>
        /// <exception cref="InvalidOperationException">需要新建对象时没有工厂，或工厂重复提供已登记的引用。</exception>
        /// <exception cref="ObjectDisposedException">池已关闭。</exception>
        public int Prewarm(int count) => _pool.Prewarm(count);

        /// <summary>Raw 只登记及标记空闲，不执行 OnAllocate/OnRecycle。</summary>
        /// <param name="count">期望的空闲总数，不是本次创建数量；受非负上限裁剪，0容量不创建。</param>
        /// <param name="mode">新对象入缓存前是否执行领域回收清理。</param>
        /// <returns>本次实际新增的缓存数。</returns>
        /// <exception cref="ArgumentOutOfRangeException">预热模式未定义。</exception>
        /// <exception cref="InvalidOperationException">需要新建对象时没有工厂，或工厂重复提供已登记的引用。</exception>
        /// <exception cref="ObjectDisposedException">池已关闭。</exception>
        public int Prewarm(int count, PoolPrewarmMode mode) => _pool.Prewarm(count, mode, PrepareRaw);

        /// <summary>摘除空闲快照后逐项清理；附加回调错误聚合报告，不触碰借出对象。</summary>
        /// <param name="itemClearCallback">每个空闲对象永久退出缓存时的附加清理。为 null 时只执行池自身的清理。</param>
        /// <exception cref="AggregateException">永久清理发生错误，全部尝试后汇总抛出。</exception>
        public void Clear(Action<T> itemClearCallback = null) => _pool.Clear(itemClearCallback);

        /// <summary>初始化空闲容量及目标数预热，不限制借出数量。</summary>
        /// <param name="maxSize">空闲缓存上限，-1不限、0禁缓存，其他负值非法。</param>
        /// <param name="initialCount">期望的空闲总数；已有缓存计入目标，非正数不补齐。</param>
        /// <exception cref="ArgumentOutOfRangeException">容量小于 -1。</exception>
        /// <exception cref="InvalidOperationException">需要新建对象时没有工厂，或工厂重复提供已登记的引用。</exception>
        /// <exception cref="ObjectDisposedException">池已关闭。</exception>
        public void Init(int maxSize, int initialCount)
        {
            MaxPoolSize = maxSize;
            Prewarm(initialCount);
        }

        /// <summary>为 Raw 预热的新对象设置空闲标记，不调用领域生命周期回调。</summary>
        private void PrepareRaw(T item) => MarkReturned(item);

        internal static void RecycleOriginal(T item)
        {
            if (item == null)
            {
                return;
            }
            if (item is not IPoolBorrower<T> borrower || !borrower.Origin.WasPooled)
            {
                throw new InvalidOperationException("[Pool] 不能归还未经本类型池借出的对象。");
            }
            // 已归还的对象不再持有池。仍在借用中的对象由原池核对裸引用和租约。
            borrower.Origin.Pool?.Recycle(item);
        }

        private static void MarkReturned(T item)
        {
            if (item is IPoolBorrower<T> borrower)
            {
                borrower.Origin = new PoolOrigin<T>(null);
            }
            item.IsRecycled = true;
        }

        /// <summary>先清除回收标记，再通知领域对象准备本次借用。</summary>
        private void OnAllocate(T item)
        {
            if (item is IPoolBorrower<T> borrower)
            {
                borrower.Origin = new PoolOrigin<T>(this);
            }
            item.IsRecycled = false;
            item.OnAllocate();
        }

        /// <summary>在回收标记为 true 时执行领域清理，并在回调结束或失败后恢复该标记。</summary>
        private void Reset(T item)
        {
            MarkReturned(item);
            try
            {
                item.OnRecycle();
            }
            finally
            {
                item.IsRecycled = true;
            }
        }

        /// <summary>永久退出缓存时只设置回收标记，不补调 OnRecycle 或 Dispose。</summary>
        private void OnDiscard(T item) => MarkReturned(item);

        /// <summary>
        /// 关闭原实例后，仅摘除仍指向自己的静态入口。旧引用不能关闭新单例；
        /// 旧借用须归还原池，只清理不缓存，新静态池不会接纳旧借用。
        /// </summary>
        public void Dispose()
        {
            try
            {
                _pool.Dispose();
            }
            finally
            {
                _objectFactory = null;
                if (_sessionPool != null && _sessionPool.TryGetTarget(out var original) && ReferenceEquals(original, this))
                {
                    _sessionPool = null;
                }

                SingletonProperty<SafeObjectPool<T>>.Release(this);
            }
        }
    }
}
