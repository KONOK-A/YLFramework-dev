using YLFramework.Events.Internal;
using YLFramework.Pooling;

namespace YLFramework.Events
{
    /// <summary>
    /// 可从池中租用的无参事件。普通退订保留正在发送的快照，归还后旧快照停止，旧句柄失效。
    /// </summary>
    public class EasyEvent : EventChannel, IEasyEvent, IPoolBorrower<EasyEvent>
    {
        PoolOrigin<EasyEvent> IPoolBorrower<EasyEvent>.Origin
        {
            get; set;
        }

        /// <summary>从无参事件池租用实例，首次建池时预热十个。</summary>
        /// <returns>仅本次租用期间可用的事件。用完调用 <see cref="RecycleToCache"/>，不要调用 Dispose。</returns>
        public static EasyEvent Allocate() => EasyEventPool<EasyEvent>.Allocate(10);

        /// <summary>归还池租用的实例，并终结本次事件生命周期。</summary>
        /// <param name="easyEvent">由 Allocate 取得的事件。传入 null 时忽略，归还后不得再使用原引用。</param>
        /// <exception cref="System.InvalidOperationException">传入自行构造的事件，或尝试绕过租约归还。</exception>
        public static void Recycle(EasyEvent easyEvent) => SafeObjectPool<EasyEvent>.RecycleOriginal(easyEvent);

        /// <summary>注销全部监听，保留正在分发的快照。</summary>
        public void UnregisterAll() => ClearListeners();

        /// <summary>将租用的事件交还原池。原池已关闭时仍清理监听。</summary>
        /// <exception cref="System.InvalidOperationException">当前事件由调用方自行构造，或仍须通过租约归还。</exception>
        public void RecycleToCache() => Recycle(this);

        /// <summary>池在借出前重置通道，旧快照不能继续分发。</summary>
        public void OnAllocate() => ResetOwner();

        /// <summary>池在接收归还时清空监听并中止旧快照。</summary>
        public void OnRecycle() => ResetOwner();

        /// <inheritdoc />
        public bool IsRecycled
        {
            get; set;
        }
    }

    /// <summary>可租用的单参数事件。强类型监听和无参观察者按同一注册顺序收到通知。</summary>
    /// <typeparam name="T">事件参数类型。</typeparam>
    public class EasyEvent<T> : EventChannel<T>, IEasyEvent, IPoolBorrower<EasyEvent<T>>
    {
        PoolOrigin<EasyEvent<T>> IPoolBorrower<EasyEvent<T>>.Origin
        {
            get; set;
        }

        /// <summary>从单参数事件池租用实例，首次建池时预热一个。</summary>
        /// <inheritdoc cref="EasyEvent.Allocate"/>
        public static EasyEvent<T> Allocate() => EasyEventPool<EasyEvent<T>>.Allocate(1);

        /// <inheritdoc cref="EasyEvent.Recycle"/>
        public static void Recycle(EasyEvent<T> easyEvent) => SafeObjectPool<EasyEvent<T>>.RecycleOriginal(easyEvent);

        /// <inheritdoc cref="EasyEvent.UnregisterAll"/>
        public void UnregisterAll() => ClearListeners();

        /// <inheritdoc cref="EasyEvent.RecycleToCache"/>
        public void RecycleToCache() => Recycle(this);

        /// <inheritdoc cref="EasyEvent.OnAllocate"/>
        public void OnAllocate() => ResetOwner();

        /// <inheritdoc cref="EasyEvent.OnRecycle"/>
        public void OnRecycle() => ResetOwner();

        /// <inheritdoc />
        public bool IsRecycled
        {
            get; set;
        }
    }

    /// <summary>可租用的双参数事件，沿用双参数通道的同步分发规则。</summary>
    /// <typeparam name="T1">第一个参数类型。</typeparam>
    /// <typeparam name="T2">第二个参数类型。</typeparam>
    public class EasyEvent<T1, T2> : EventChannel<T1, T2>, IEasyEvent, IPoolBorrower<EasyEvent<T1, T2>>
    {
        PoolOrigin<EasyEvent<T1, T2>> IPoolBorrower<EasyEvent<T1, T2>>.Origin
        {
            get; set;
        }

        /// <summary>从双参数事件池租用实例，首次建池时预热一个。</summary>
        /// <inheritdoc cref="EasyEvent.Allocate"/>
        public static EasyEvent<T1, T2> Allocate() => EasyEventPool<EasyEvent<T1, T2>>.Allocate(1);

        /// <inheritdoc cref="EasyEvent.Recycle"/>
        public static void Recycle(EasyEvent<T1, T2> easyEvent) => SafeObjectPool<EasyEvent<T1, T2>>.RecycleOriginal(easyEvent);

        /// <inheritdoc cref="EasyEvent.UnregisterAll"/>
        public void UnregisterAll() => ClearListeners();

        /// <inheritdoc cref="EasyEvent.RecycleToCache"/>
        public void RecycleToCache() => Recycle(this);

        /// <inheritdoc cref="EasyEvent.OnAllocate"/>
        public void OnAllocate() => ResetOwner();

        /// <inheritdoc cref="EasyEvent.OnRecycle"/>
        public void OnRecycle() => ResetOwner();

        /// <inheritdoc />
        public bool IsRecycled
        {
            get; set;
        }
    }

    /// <summary>可租用的三参数事件，沿用三参数通道的同步分发规则。</summary>
    /// <typeparam name="T1">第一个参数类型。</typeparam>
    /// <typeparam name="T2">第二个参数类型。</typeparam>
    /// <typeparam name="T3">第三个参数类型。</typeparam>
    public class EasyEvent<T1, T2, T3> : EventChannel<T1, T2, T3>, IEasyEvent, IPoolBorrower<EasyEvent<T1, T2, T3>>
    {
        PoolOrigin<EasyEvent<T1, T2, T3>> IPoolBorrower<EasyEvent<T1, T2, T3>>.Origin
        {
            get; set;
        }

        /// <summary>从三参数事件池租用实例，首次建池时预热一个。</summary>
        /// <inheritdoc cref="EasyEvent.Allocate"/>
        public static EasyEvent<T1, T2, T3> Allocate() => EasyEventPool<EasyEvent<T1, T2, T3>>.Allocate(1);

        /// <inheritdoc cref="EasyEvent.Recycle"/>
        public static void Recycle(EasyEvent<T1, T2, T3> easyEvent) => SafeObjectPool<EasyEvent<T1, T2, T3>>.RecycleOriginal(easyEvent);

        /// <inheritdoc cref="EasyEvent.UnregisterAll"/>
        public void UnregisterAll() => ClearListeners();

        /// <inheritdoc cref="EasyEvent.RecycleToCache"/>
        public void RecycleToCache() => Recycle(this);

        /// <inheritdoc cref="EasyEvent.OnAllocate"/>
        public void OnAllocate() => ResetOwner();

        /// <inheritdoc cref="EasyEvent.OnRecycle"/>
        public void OnRecycle() => ResetOwner();

        /// <inheritdoc />
        public bool IsRecycled
        {
            get; set;
        }
    }
}
