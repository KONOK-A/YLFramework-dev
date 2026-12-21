using System;

namespace YLFramework.Events
{
    /// <summary>管理单个事件通道的监听和生命周期。普通退订保留正在分发的快照，重置与关闭会中止旧快照。</summary>
    /// <remarks>通道及其订阅句柄不支持并发访问，请由所属上下文串行使用。</remarks>
    public abstract class EventChannelBase : IDisposable
    {
        private object _incarnation = new();

        /// <summary>是否永久关闭。关闭后不能注册、发布或重置。</summary>
        public bool IsDisposed
        {
            get; private set;
        }
        /// <summary>下一轮的监听条数。直接注册的普通多播委托按目标计数，一次性多播整体计一条。</summary>
        /// <remarks>带参通道通过 <see cref="IEventSource"/> 订阅的无参回调会被包装为一条监听，多播时也只计一条。</remarks>
        public abstract int ListenerCount
        {
            get;
        }
        /// <summary>是否存在监听。</summary>
        public bool HasListener => ListenerCount != 0;

        /// <summary>清空监听，保留正在分发的快照。旧句柄不影响后续注册。</summary>
        /// <exception cref="ObjectDisposedException">通道已永久关闭。</exception>
        public void ClearListeners()
        {
            ThrowIfDisposed();
            ClearListenersCore();
            OnListenersChanged();
        }

        /// <summary>清空监听并中止旧快照，供同一通道开始下一轮使用。</summary>
        /// <exception cref="ObjectDisposedException">通道已永久关闭。</exception>
        public void ResetOwner()
        {
            ThrowIfDisposed();
            _incarnation = new object();
            ClearListenersCore();
            OnListenersChanged();
        }

        /// <summary>永久关闭事件通道，清除所有监听并中止正在进行的通知。重复调用无影响。</summary>
        public void Dispose()
        {
            if (IsDisposed)
            {
                return;
            }

            IsDisposed = true;
            _incarnation = new object();
            ClearListenersCore();
            OnListenersChanged();
        }

        /// <summary>清除当前签名的注册记录，并让旧注销句柄失效。</summary>
        /// <remarks>清空、重置与关闭时均会调用。重写已有通道实现时，应保留基类清理，返回后由通道通知变更。</remarks>
        protected abstract void ClearListenersCore();
        /// <summary>监听增删或清空后同步调用，供派生类调整上游订阅。</summary>
        /// <remarks>此时变更已生效，再次修改监听可能重入此方法。基类默认不做处理。</remarks>
        protected virtual void OnListenersChanged()
        {
        }
        /// <summary>由注册集合在变更提交后通知派生通道，供组合事件维护连接。</summary>
        internal void NotifyListenersChanged() => OnListenersChanged();
        /// <summary>当前生命周期的引用身份；重置或关闭时更换。</summary>
        internal object Incarnation => _incarnation;
        /// <summary>检查快照是否仍属于当前代次，避免旧通知进入下一生命周期。</summary>
        internal bool IsCurrent(object incarnation) => ReferenceEquals(_incarnation, incarnation);
        /// <summary>拒绝在永久关闭后开始注册、发布或重置操作。</summary>
        internal void ThrowIfDisposed()
        {
            if (IsDisposed)
            {
                throw new ObjectDisposedException(GetType().FullName);
            }
        }
    }
}
