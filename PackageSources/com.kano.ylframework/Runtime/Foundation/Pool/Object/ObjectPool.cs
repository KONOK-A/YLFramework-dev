using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace YLFramework.Pooling
{
    // 生命周期回调中的归还必须在转入 Returning 前拒绝，保留借用和租约供回调退出后正常结束。
    internal interface IPoolReturnGuard
    {
        void ValidateReturn();
    }

    /// <summary>按引用身份管理普通对象的借还，支持自定义工厂、缓存顺序、空闲容量和预热数量。</summary>
    /// <typeparam name="T">需要复用的引用类型，无需实现池接口。</typeparam>
    /// <remarks>请串行使用。本池只检查托管引用，不识别 Unity 对象的销毁状态。
    /// 需要区分同一对象的多次借用时使用 <see cref="Rent"/>。</remarks>
    public sealed class ObjectPool<T> : IPool<T>, IDisposable where T : class
    {
        /// <summary>记录借用与转换阶段，用于拒绝重复归还和同一对象的回调重入。</summary>
        internal enum State
        {
            Allocating,
            Leased,
            Returning,
            Idle,
            Retired
        }
        /// <summary>附着于弱键的状态记录，不反向持有被跟踪对象。</summary>
        internal sealed class Entry
        {
            internal State State;
            internal ulong Generation;
            internal ulong Session;
            internal bool HasLease;
        }

        // Entry 不持有键：调用方失联的借出对象不会被身份跟踪强制保活。
        private readonly ConditionalWeakTable<T, Entry> _entries = new();
        private readonly Queue<T> _queue;
        private readonly Stack<T> _stack;
        private readonly Action<T> _onAllocate;
        private readonly Action<T> _reset;
        private readonly Action<T> _onDiscard;
        private readonly Func<T, bool> _canRetain;
        private IObjectFactory<T> _factory;
        private int _maxPoolSize;
        private bool _isDisposed;
        private ulong _session;

        /// <summary>
        /// 创建实例池。工厂必须提供独占的新引用；回收 Reset 清租用数据，
        /// onDiscard 释放永久附属资源，两者均不由池猜测或自动反射执行。
        /// </summary>
        /// <param name="factory">缓存为空时调用的创建委托，不能为 null；允许返回 null。</param>
        /// <param name="onAllocate">冷、热取得时的准备回调，可为 null。</param>
        /// <param name="reset">结束借用时的状态清理回调，可为 null；满池或关闭后归还仍会执行。</param>
        /// <param name="onDiscard">对象永久退出本池时的清理回调，可为 null；池不自动调用对象的 Dispose。</param>
        /// <param name="maxPoolSize">空闲缓存上限，默认20；-1不限，0禁缓存，其他负值非法。</param>
        /// <param name="cacheOrder">空闲对象的分配顺序，只支持 FIFO 或 LIFO。</param>
        /// <exception cref="ArgumentNullException">创建委托为 null。</exception>
        /// <exception cref="ArgumentOutOfRangeException">容量小于 -1，或缓存顺序不属于 FIFO、LIFO。</exception>
        public ObjectPool(Func<T> factory, Action<T> onAllocate = null, Action<T> reset = null,
            Action<T> onDiscard = null, int maxPoolSize = 20, PoolCacheOrder cacheOrder = PoolCacheOrder.Fifo)
            : this(factory, onAllocate, reset, onDiscard, maxPoolSize, cacheOrder, null)
        {
        }

        internal ObjectPool(Func<T> factory, Action<T> onAllocate, Action<T> reset,
            Action<T> onDiscard, int maxPoolSize, PoolCacheOrder cacheOrder, Func<T, bool> canRetain)
        {
            if (cacheOrder != PoolCacheOrder.Fifo && cacheOrder != PoolCacheOrder.Lifo)
            {
                throw new ArgumentOutOfRangeException(nameof(cacheOrder));
            }
            if (maxPoolSize < -1)
            {
                throw new ArgumentOutOfRangeException(nameof(maxPoolSize));
            }

            _factory = new CustomObjectFactory<T>(factory);
            _onAllocate = onAllocate;
            _reset = reset;
            _onDiscard = onDiscard;
            _canRetain = canRetain;
            _maxPoolSize = maxPoolSize;
            if (cacheOrder == PoolCacheOrder.Fifo)
            {
                _queue = new Queue<T>();
            }
            else
            {
                _stack = new Stack<T>();
            }
        }

        /// <summary>当前空闲对象数量，不包含借出及转换期对象。</summary>
        public int CurStoreCount => _stack == null ? _queue.Count : _stack.Count;

        /// <summary>
        /// 空闲容量上限，-1不限、0禁缓存，其他负值非法；缩容按分配顺序摘除对象，不重复Reset，
        /// 逐项尝试永久清理后汇总异常。不是活动对象配额。
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">容量小于 -1。</exception>
        /// <exception cref="AggregateException">永久清理发生错误，全部尝试后汇总抛出。</exception>
        public int MaxPoolSize
        {
            get => _maxPoolSize;
            set
            {
                if (value < -1)
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }
                _maxPoolSize = value;
                if (value >= 0 && CurStoreCount > value)
                {
                    RetireCached(CurStoreCount - value);
                }
            }
        }

        /// <summary>替换缓存不足时创建新对象的工厂，已有对象仍按原方式清理。</summary>
        /// <param name="factory">用于补充新对象的工厂。传入 null 清除配置，缓存用尽后无法创建。</param>
        /// <exception cref="ObjectDisposedException">池已关闭。</exception>
        public void SetObjectFactory(IObjectFactory<T> factory)
        {
            ThrowIfDisposed();
            _factory = factory;
        }

        /// <summary>使用委托创建缓存不足时需要的新对象。</summary>
        /// <param name="factoryMethod">返回独占新引用或 null 的创建委托，不影响现有缓存。</param>
        /// <exception cref="ArgumentNullException">创建委托为 null。</exception>
        /// <exception cref="ObjectDisposedException">池已关闭。</exception>
        public void SetFactoryMethod(Func<T> factoryMethod) => SetObjectFactory(new CustomObjectFactory<T>(factoryMethod));

        /// <summary>阻止关闭后的创建或取得流程继续运行，包括回调中关闭池的情况。</summary>
        private void ThrowIfDisposed()
        {
            if (_isDisposed)
            {
                throw new ObjectDisposedException(GetType().FullName);
            }
        }

        /// <summary>按配置的分配顺序摘取一个空闲对象，由调用方推进其状态。</summary>
        private T TakeCached() => _stack == null ? _queue.Dequeue() : _stack.Pop();

        /// <summary>将已准备好的对象放入空闲容器，并将身份记录转为空闲态。</summary>
        private void Cache(T item, Entry entry)
        {
            if (_stack == null)
            {
                _queue.Enqueue(item);
            }
            else
            {
                _stack.Push(item);
            }

            entry.State = State.Idle;
        }

        /// <summary>调用工厂并登记非空新引用；已在本池登记的引用不能再次作为新对象接纳。</summary>
        private T Create()
        {
            if (_factory == null)
            {
                throw new InvalidOperationException($"[Pool] {typeof(T).FullName} 尚未设置对象工厂。");
            }

            var session = _session;
            var item = _factory.Create();
            if (ReferenceEquals(item, null))
            {
                ThrowIfDisposed();
                return null;
            }
            if (_entries.TryGetValue(item, out _))
            {
                throw new InvalidOperationException("[Pool] 工厂必须返回本池尚未登记的独占新对象。");
            }

            _entries.Add(item, new Entry { State = State.Allocating, Session = session });
            return item;
        }

        /// <summary>
        /// 取得新建或复用的对象，先执行借出回调，成功后再交付。
        /// 借出回调失败的对象不再复用，清理异常会与原异常一并报告。
        /// </summary>
        /// <returns>调用方须归还原池的对象。工厂返回 null 时结果也为 null，无需归还。</returns>
        /// <exception cref="InvalidOperationException">需要新建对象时没有工厂，或工厂重复提供已登记的引用。</exception>
        /// <exception cref="ObjectDisposedException">池已关闭。</exception>
        public T Allocate() => Allocate(lease: false, out _);

        /// <summary>
        /// 借出对象并返回只对本次借用有效的租约。用 Dispose 归还或用 Discard 丢弃。
        /// 请使用租约结束本次借用，不能直接归还原始引用。
        /// </summary>
        /// <param name="item">仅在本次租约有效期间可用的对象，工厂未提供对象时为 null。</param>
        /// <returns>由调用方负责结束的租约。未取得对象时返回可安全释放的默认租约。</returns>
        /// <exception cref="InvalidOperationException">需要新建对象时没有工厂，或工厂重复提供已登记的引用。</exception>
        /// <exception cref="ObjectDisposedException">池已关闭。</exception>
        /// <exception cref="OverflowException">该对象的租用代次耗尽，已永久隔离。</exception>
        public PoolLease<T> Rent(out T item)
        {
            item = Allocate(lease: true, out var entry);
            return ReferenceEquals(item, null) ? default : new PoolLease<T>(this, item, entry, entry.Generation);
        }

        private T Allocate(bool lease, out Entry entry)
        {
            ThrowIfDisposed();
            var session = _session;
            var item = CurStoreCount > 0 ? TakeCached() : Create();
            entry = null;
            if (ReferenceEquals(item, null))
            {
                return null;
            }

            _entries.TryGetValue(item, out entry);
            entry.State = State.Allocating;
            entry.HasLease = false;
            entry.Session = session;
            try
            {
                ThrowIfDisposed();
                _onAllocate?.Invoke(item);
                ThrowIfDisposed();
                if (lease)
                {
                    entry.Generation = checked(entry.Generation + 1);
                }
            }
            catch (Exception error)
            {
                RetireFailed(item, entry, error);
                throw;
            }
            entry.HasLease = lease;
            entry.State = State.Leased;
            return item;
        }

        /// <summary>工厂返回 null 时为 false；回调/工厂错误仍传播，不静默回退。</summary>
        /// <param name="item">成功时为已完成取得回调的借出对象，否则为 null。</param>
        /// <returns>是否取得非 null 对象。</returns>
        /// <exception cref="InvalidOperationException">需要新建对象时没有工厂，或工厂重复提供已登记的引用。</exception>
        /// <exception cref="ObjectDisposedException">池已关闭。</exception>
        public bool TryAllocate(out T item)
        {
            item = Allocate();
            return !ReferenceEquals(item, null);
        }

        /// <summary>归还本池直接借出的对象，执行重置并按容量决定是否缓存。</summary>
        /// <param name="item">通过 Allocate 或 TryAllocate 取得的对象。传入 null 时忽略。</param>
        /// <returns>进入空闲缓存时为 true。传入 null、重复归还、借还过程中重入或无法缓存时为 false。</returns>
        /// <remarks>满池或池已关闭时，即使返回 false，借用也已结束。不要保留并再次归还旧引用，它可能已被其他调用方借走。
        /// 外来对象在重置前就会被拒绝。</remarks>
        /// <exception cref="InvalidOperationException">对象来自其他来源、仍由租约持有，或对象当前禁止归还。</exception>
        public bool Recycle(T item) => Return(item, allowCache: true);

        /// <summary>结束本池借用，执行一次 Reset 及永久清理，绝不缓存；重复调用不重复清理。</summary>
        /// <param name="item">本池普通借用的对象，传入 null 时忽略。</param>
        /// <exception cref="InvalidOperationException">对象来自其他来源、仍由租约持有，或对象当前禁止归还。</exception>
        public void Discard(T item) => Return(item, allowCache: false);

        /// <summary>消费一次有效借用，执行 Reset 后按容量和目标数缓存或永久清理；失败后不允许重试清理。</summary>
        private bool Return(T item, bool allowCache, int cacheTarget = int.MaxValue)
        {
            if (ReferenceEquals(item, null))
            {
                return false;
            }

            if (!_entries.TryGetValue(item, out var entry))
            {
                throw new InvalidOperationException("[Pool] 不能归还不属于本池的对象。");
            }

            if (entry.State != State.Leased)
            {
                return false;
            }
            if (entry.HasLease)
            {
                throw new InvalidOperationException("[Pool] 必须通过本次租约结束借用，不能使用原始引用归还。");
            }

            return Return(item, entry, allowCache, cacheTarget);
        }

        internal void EndLease(T item, Entry entry, ulong generation, bool allowCache)
        {
            if (entry == null || entry.State != State.Leased || !entry.HasLease || entry.Generation != generation)
            {
                return;
            }
            Return(item, entry, allowCache, int.MaxValue);
        }

        private bool Return(T item, Entry entry, bool allowCache, int cacheTarget)
        {
            // 先检查对象是否允许归还。检查失败时保留原借用及租约，真正开始清理后才不可重试。
            if (item is IPoolReturnGuard guard)
            {
                guard.ValidateReturn();
            }

            var willCache = allowCache && CanCache(entry, cacheTarget);
            entry.State = State.Returning;
            entry.HasLease = false;
            try
            {
                _reset?.Invoke(item);
                willCache = willCache && CanCache(entry, cacheTarget) && (_canRetain?.Invoke(item) ?? true);
            }
            catch (Exception error)
            {
                RetireFailed(item, entry, error);
                throw;
            }
            // 保留初判满池的保守丢弃语义，同时复核嵌套归还/缩容/关闭后的真实上限。
            if (willCache && CanCache(entry, cacheTarget))
            {
                Cache(item, entry);
                return true;
            }
            entry.State = State.Retired;
            _onDiscard?.Invoke(item);
            return false;
        }

        private bool CanCache(Entry entry, int target) => !_isDisposed && entry.Session == _session &&
            CurStoreCount < target && (_maxPoolSize == -1 || CurStoreCount < _maxPoolSize);

        /// <summary>先永久隔离失败对象再尝试附属资源清理；清理也失败时合并原始异常。</summary>
        private void RetireFailed(T item, Entry entry, Exception error)
        {
            entry.State = State.Retired;
            try
            {
                _onDiscard?.Invoke(item);
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException(error, cleanupError);
            }
        }

        /// <summary>按目标空闲数量补齐并执行 Reset，返回本次新增缓存数。</summary>
        /// <param name="count">期望的空闲总数，不是本次创建数量；非正数不补齐。</param>
        /// <returns>本次实际新增的缓存数。</returns>
        /// <exception cref="InvalidOperationException">需要新建对象时没有工厂，或工厂重复提供已登记的引用。</exception>
        /// <exception cref="ObjectDisposedException">池已关闭。</exception>
        public int Prewarm(int count) => Prewarm(count, PoolPrewarmMode.Recycle);

        /// <summary>
        /// 按目标空闲数量补齐缓存。每缺一个对象最多尝试一次，容量为零时不创建。
        /// Raw 模式只登记对象，不调用借出或重置回调。出错前已缓存的对象会保留。
        /// </summary>
        /// <param name="count">期望的空闲总数，不是本次创建数量；非正数不补齐。</param>
        /// <param name="mode">新对象入缓存前是否执行回收清理。</param>
        /// <returns>本次实际新增的缓存数。</returns>
        /// <exception cref="ArgumentOutOfRangeException">预热模式未定义。</exception>
        /// <exception cref="InvalidOperationException">需要新建对象时没有工厂，或工厂重复提供已登记的引用。</exception>
        /// <exception cref="ObjectDisposedException">池已关闭。</exception>
        public int Prewarm(int count, PoolPrewarmMode mode) => Prewarm(count, mode, null);

        // 领域适配只标记 Raw 空闲状态，不暴露额外公共预热模式或重复缓存机制。
        internal int Prewarm(int count, PoolPrewarmMode mode, Action<T> prepareRaw)
        {
            ThrowIfDisposed();
            if (mode != PoolPrewarmMode.Recycle && mode != PoolPrewarmMode.Raw)
            {
                throw new ArgumentOutOfRangeException(nameof(mode));
            }

            if (_maxPoolSize >= 0)
            {
                count = Math.Min(count, _maxPoolSize);
            }

            var missing = Math.Max(0, count > CurStoreCount ? count - CurStoreCount : 0);
            var cached = 0;
            for (var i = 0; i < missing; i++)
            {
                ThrowIfDisposed();
                if (CurStoreCount >= count)
                {
                    break;
                }

                var item = Create();
                if (ReferenceEquals(item, null))
                {
                    continue;
                }

                _entries.TryGetValue(item, out var entry);
                if (_isDisposed)
                {
                    var error = new ObjectDisposedException(GetType().FullName);
                    RetireFailed(item, entry, error);
                    throw error;
                }
                if (mode == PoolPrewarmMode.Recycle)
                {
                    entry.State = State.Leased;
                    if (Return(item, allowCache: true, cacheTarget: count))
                    {
                        cached++;
                    }
                }
                else
                {
                    bool retain;
                    try
                    {
                        prepareRaw?.Invoke(item);
                        ThrowIfDisposed();
                        retain = CanCache(entry, count) && (_canRetain?.Invoke(item) ?? true);
                        ThrowIfDisposed();
                    }
                    catch (Exception error)
                    {
                        RetireFailed(item, entry, error);
                        throw;
                    }
                    if (retain && CanCache(entry, count))
                    {
                        Cache(item, entry);
                        cached++;
                    }
                    else
                    {
                        entry.State = State.Retired;
                        _onDiscard?.Invoke(item);
                    }
                }
                ThrowIfDisposed();
            }
            return cached;
        }

        /// <summary>先摘除并退休空闲快照，再逐项尝试两类清理回调，全部处理后汇总异常。</summary>
        private void RetireCached(int count, Action<T> itemClearCallback = null)
        {
            if (count == 0)
            {
                return;
            }

            var snapshot = new T[count];
            for (var i = 0; i < count; i++)
            {
                var item = TakeCached();
                _entries.TryGetValue(item, out var entry);
                entry.State = State.Retired;
                snapshot[i] = item;
            }
            List<Exception> errors = null;
            foreach (var item in snapshot)
            {
                try
                {
                    _onDiscard?.Invoke(item);
                }
                catch (Exception error)
                {
                    (errors ??= new List<Exception>()).Add(error);
                }
                try
                {
                    itemClearCallback?.Invoke(item);
                }
                catch (Exception error)
                {
                    (errors ??= new List<Exception>()).Add(error);
                }
            }
            if (errors != null)
            {
                throw new AggregateException(errors);
            }
        }

        /// <summary>摘除当前空闲快照再逐项永久清理，不再次 Reset；回调中新归还的缓存保留。</summary>
        /// <exception cref="AggregateException">永久清理发生错误，全部尝试后汇总抛出。</exception>
        public void Clear() => RetireCached(CurStoreCount);

        /// <summary>清理空闲快照，并逐项执行附加回调；永久清理与附加回调均尽力完成后汇总异常。</summary>
        /// <param name="itemClearCallback">在每个对象的永久清理之后调用，即使清理抛错也尝试。传入 null 时不附加操作。</param>
        /// <exception cref="AggregateException">永久清理发生错误，全部尝试后汇总抛出。</exception>
        public void Clear(Action<T> itemClearCallback) => RetireCached(CurStoreCount, itemClearCallback);

        /// <summary>切换共享缓存会话而不关闭实例；旧借用归还仍清理，但不进入新缓存。</summary>
        internal void ResetSession()
        {
            ThrowIfDisposed();
            _session = checked(_session + 1);
            Clear();
        }

        /// <summary>
        /// 关闭池并清理空闲对象。重复关闭无影响，借出的对象仍由借用者归还。
        /// 关闭后归还的对象仍会执行重置和最终清理，不再进入缓存。
        /// </summary>
        /// <exception cref="AggregateException">永久清理发生错误，全部尝试后汇总抛出。</exception>
        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            _factory = null;
            Clear();
        }
    }
}
