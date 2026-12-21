using System;

namespace YLFramework.Events
{
    /// <summary>
    /// 无参实例事件。普通广播遇首个异常立即停止，注册/退订只影响下一次或嵌套发布；
    /// 每次注册返回独立句柄，首次执行前即注销一次性监听。重置或关闭会中止旧快照。
    /// </summary>
    /// <remarks>
    /// 回调同步按注册顺序执行，重复委托分别保留；持有者负责取消句柄或在所属生命周期结束时关闭通道。
    /// TriggerAll 在监听之间继续通知，但 Once 的多播委托视为一个监听，其内部异常仍会跳过后续目标。
    /// </remarks>
    public class EventChannel : EventChannelBase, IEventSource
    {
        private readonly EventRegistrations<Action> _listeners;
        /// <summary>创建独立实例事件，不加入全局上下文。</summary>
        public EventChannel() => _listeners = new EventRegistrations<Action>(this);
        /// <inheritdoc />
        public override int ListenerCount => _listeners.Count;
        /// <summary>按顺序追加同步监听，同一回调可多次注册。</summary>
        /// <inheritdoc cref="IEventSource.Register"/>
        /// <exception cref="ObjectDisposedException">通道已永久关闭。</exception>
        public IUnregister Register(Action callback) => _listeners.Register(callback);
        /// <summary>首次执行前即注销，回调重入或抛错也不重复执行。多播委托整体计为一次。</summary>
        /// <inheritdoc cref="Register"/>
        public IUnregister RegisterOnce(Action callback) => _listeners.Register(callback, once: true);
        /// <summary>先同步调用，成功后再注册；失败不会留下本次订阅。</summary>
        /// <inheritdoc cref="Register"/>
        public IUnregister RegisterWithACall(Action callback)
        {
            ThrowIfDisposed();
            callback?.Invoke();
            return Register(callback);
        }
        /// <summary>仅移除最后一组连续匹配的普通监听。一次性监听应使用返回的句柄注销。</summary>
        /// <param name="callback">比较时使用委托的调用列表，传入 null 或无匹配时不作处理。</param>
        public void Unregister(Action callback) => _listeners.Unregister(callback);
        /// <summary>按注册顺序发布，首个异常原样中断后续监听。</summary>
        /// <exception cref="ObjectDisposedException">通道已永久关闭。</exception>
        public void Trigger() => _listeners.Dispatch(new Invocation(), continueOnError: false);
        /// <summary>监听抛错时继续通知其余监听，最后抛出单个原异常或汇总异常。</summary>
        /// <inheritdoc cref="Trigger"/>
        /// <exception cref="AggregateException">多个监听抛出异常，按调用顺序汇总。</exception>
        public void TriggerAll() => _listeners.Dispatch(new Invocation(), continueOnError: true);
        /// <inheritdoc />
        protected override void ClearListenersCore() => _listeners.Clear();
        /// <summary>无参分发的调用器，不捕获额外状态。</summary>
        private readonly struct Invocation : IEventInvocation<Action>
        {
            /// <inheritdoc />
            public void Invoke(Action callback) => callback();
        }
    }

    /// <summary>单参数实例事件；使用声明类型分发，无参观察与强类型监听共享同一顺序。</summary>
    /// <remarks>重复注册、同步快照、异常与解绑责任遵循无参 EventChannel 的规则。</remarks>
    /// <typeparam name="T1">发送方与强类型监听约定的参数类型。</typeparam>
    public class EventChannel<T1> : EventChannelBase, IEventSource
    {
        private readonly EventRegistrations<Action<T1>> _listeners;
        /// <summary>创建独立实例事件。</summary>
        public EventChannel() => _listeners = new EventRegistrations<Action<T1>>(this);
        /// <inheritdoc />
        public override int ListenerCount => _listeners.Count;
        /// <summary>注册强类型回调，null 返回空句柄。</summary>
        /// <inheritdoc cref="EventChannel.Register(Action)"/>
        public IUnregister Register(Action<T1> callback) => _listeners.Register(callback);
        /// <summary>进入回调前即注销，回调中再次发布不会重复触发。</summary>
        /// <inheritdoc cref="EventChannel.RegisterOnce(Action)"/>
        public IUnregister RegisterOnce(Action<T1> callback) => _listeners.Register(callback, once: true);
        /// <inheritdoc cref="EventChannel.Unregister(Action)"/>
        public void Unregister(Action<T1> callback) => _listeners.Unregister(callback);
        /// <summary>同步传入事件参数，首个回调异常立即中断后续监听。</summary>
        /// <param name="p1">本轮传给每个强类型监听的值。</param>
        /// <exception cref="ObjectDisposedException">通道已永久关闭。</exception>
        public void Trigger(T1 p1) => _listeners.Dispatch(new Invocation(p1), continueOnError: false);
        /// <summary>监听抛错时继续通知其余监听，最后抛出单个原异常或汇总异常。</summary>
        /// <inheritdoc cref="Trigger"/>
        /// <exception cref="AggregateException">多个监听抛出异常，按调用顺序汇总。</exception>
        public void TriggerAll(T1 p1) => _listeners.Dispatch(new Invocation(p1), continueOnError: true);
        /// <inheritdoc />
        protected override void ClearListenersCore() => _listeners.Clear();
        /// <inheritdoc />
        IUnregister IEventSource.Register(Action callback)
        {
            ThrowIfDisposed();
            return callback == null ? EmptyUnregister.Instance : Register(_ => callback());
        }
        /// <summary>保存本轮单个参数，以强类型方式调用监听。</summary>
        private readonly struct Invocation : IEventInvocation<Action<T1>>
        {
            private readonly T1 _p1;
            internal Invocation(T1 p1) => _p1 = p1;
            /// <inheritdoc />
            public void Invoke(Action<T1> callback) => callback(_p1);
        }
    }

    /// <summary>双参数实例事件，监听顺序和注销规则与无参 EventChannel 相同。</summary>
    /// <typeparam name="T1">传给监听的第一个参数类型。</typeparam>
    /// <typeparam name="T2">传给监听的第二个参数类型。</typeparam>
    public class EventChannel<T1, T2> : EventChannelBase, IEventSource
    {
        private readonly EventRegistrations<Action<T1, T2>> _listeners;
        /// <summary>创建独立实例事件。</summary>
        public EventChannel() => _listeners = new EventRegistrations<Action<T1, T2>>(this);
        /// <inheritdoc />
        public override int ListenerCount => _listeners.Count;
        /// <summary>追加双参数监听，每次注册可独立注销。</summary>
        /// <inheritdoc cref="EventChannel.Register(Action)"/>
        public IUnregister Register(Action<T1, T2> callback) => _listeners.Register(callback);
        /// <inheritdoc cref="EventChannel.RegisterOnce(Action)"/>
        public IUnregister RegisterOnce(Action<T1, T2> callback) => _listeners.Register(callback, once: true);
        /// <inheritdoc cref="EventChannel.Unregister(Action)"/>
        public void Unregister(Action<T1, T2> callback) => _listeners.Unregister(callback);
        /// <summary>同步传入两个事件参数，首个回调异常立即中断后续监听。</summary>
        /// <param name="p1">本轮发送的第一个值。</param>
        /// <param name="p2">本轮发送的第二个值。</param>
        /// <exception cref="ObjectDisposedException">通道已永久关闭。</exception>
        public void Trigger(T1 p1, T2 p2) => _listeners.Dispatch(new Invocation(p1, p2), continueOnError: false);
        /// <summary>监听抛错时继续通知其余监听，最后抛出单个原异常或汇总异常。</summary>
        /// <inheritdoc cref="Trigger"/>
        /// <exception cref="AggregateException">多个监听抛出异常，按调用顺序汇总。</exception>
        public void TriggerAll(T1 p1, T2 p2) => _listeners.Dispatch(new Invocation(p1, p2), continueOnError: true);
        /// <inheritdoc />
        protected override void ClearListenersCore() => _listeners.Clear();
        /// <inheritdoc />
        IUnregister IEventSource.Register(Action callback)
        {
            ThrowIfDisposed();
            return callback == null ? EmptyUnregister.Instance : Register((_, __) => callback());
        }
        /// <summary>保存本轮两个参数，以强类型方式调用监听。</summary>
        private readonly struct Invocation : IEventInvocation<Action<T1, T2>>
        {
            private readonly T1 _p1;
            private readonly T2 _p2;
            internal Invocation(T1 p1, T2 p2)
            {
                _p1 = p1;
                _p2 = p2;
            }
            /// <inheritdoc />
            public void Invoke(Action<T1, T2> callback) => callback(_p1, _p2);
        }
    }

    /// <summary>三参数实例事件；无参观察不另建分发通道。</summary>
    /// <remarks>重复注册、同步快照、异常与解绑责任遵循无参 EventChannel 的规则。</remarks>
    /// <typeparam name="T1">传给监听的第一个参数类型。</typeparam>
    /// <typeparam name="T2">传给监听的第二个参数类型。</typeparam>
    /// <typeparam name="T3">传给监听的第三个参数类型。</typeparam>
    public class EventChannel<T1, T2, T3> : EventChannelBase, IEventSource
    {
        private readonly EventRegistrations<Action<T1, T2, T3>> _listeners;
        /// <summary>创建独立实例事件。</summary>
        public EventChannel() => _listeners = new EventRegistrations<Action<T1, T2, T3>>(this);
        /// <inheritdoc />
        public override int ListenerCount => _listeners.Count;
        /// <summary>追加三参数监听，每次注册可独立注销。</summary>
        /// <inheritdoc cref="EventChannel.Register(Action)"/>
        public IUnregister Register(Action<T1, T2, T3> callback) => _listeners.Register(callback);
        /// <inheritdoc cref="EventChannel.RegisterOnce(Action)"/>
        public IUnregister RegisterOnce(Action<T1, T2, T3> callback) => _listeners.Register(callback, once: true);
        /// <inheritdoc cref="EventChannel.Unregister(Action)"/>
        public void Unregister(Action<T1, T2, T3> callback) => _listeners.Unregister(callback);
        /// <summary>同步传入三个事件参数，首个回调异常立即中断后续监听。</summary>
        /// <param name="p1">本轮发送的第一个值。</param>
        /// <param name="p2">本轮发送的第二个值。</param>
        /// <param name="p3">本轮发送的第三个值。</param>
        /// <exception cref="ObjectDisposedException">通道已永久关闭。</exception>
        public void Trigger(T1 p1, T2 p2, T3 p3) =>
            _listeners.Dispatch(new Invocation(p1, p2, p3), continueOnError: false);
        /// <summary>监听抛错时继续通知其余监听，最后抛出单个原异常或汇总异常。</summary>
        /// <inheritdoc cref="Trigger"/>
        /// <exception cref="AggregateException">多个监听抛出异常，按调用顺序汇总。</exception>
        public void TriggerAll(T1 p1, T2 p2, T3 p3) =>
            _listeners.Dispatch(new Invocation(p1, p2, p3), continueOnError: true);
        /// <inheritdoc />
        protected override void ClearListenersCore() => _listeners.Clear();
        /// <inheritdoc />
        IUnregister IEventSource.Register(Action callback)
        {
            ThrowIfDisposed();
            return callback == null ? EmptyUnregister.Instance : Register((_, __, ___) => callback());
        }
        /// <summary>保存本轮三个参数，以强类型方式调用监听。</summary>
        private readonly struct Invocation : IEventInvocation<Action<T1, T2, T3>>
        {
            private readonly T1 _p1;
            private readonly T2 _p2;
            private readonly T3 _p3;
            internal Invocation(T1 p1, T2 p2, T3 p3)
            {
                _p1 = p1;
                _p2 = p2;
                _p3 = p3;
            }
            /// <inheritdoc />
            public void Invoke(Action<T1, T2, T3> callback) => callback(_p1, _p2, _p3);
        }
    }

    /// <summary>四参数实例事件，直接调用强类型 Action，不使用反射或 object[]。</summary>
    /// <remarks>重复注册、同步快照、异常与解绑责任遵循无参 EventChannel 的规则。</remarks>
    /// <typeparam name="T1">传给监听的第一个参数类型。</typeparam>
    /// <typeparam name="T2">传给监听的第二个参数类型。</typeparam>
    /// <typeparam name="T3">传给监听的第三个参数类型。</typeparam>
    /// <typeparam name="T4">传给监听的第四个参数类型。</typeparam>
    public class EventChannel<T1, T2, T3, T4> : EventChannelBase, IEventSource
    {
        private readonly EventRegistrations<Action<T1, T2, T3, T4>> _listeners;
        /// <summary>创建独立实例事件。</summary>
        public EventChannel() => _listeners = new EventRegistrations<Action<T1, T2, T3, T4>>(this);
        /// <inheritdoc />
        public override int ListenerCount => _listeners.Count;
        /// <summary>追加四参数监听，每次注册可独立注销。</summary>
        /// <inheritdoc cref="EventChannel.Register(Action)"/>
        public IUnregister Register(Action<T1, T2, T3, T4> callback) => _listeners.Register(callback);
        /// <inheritdoc cref="EventChannel.RegisterOnce(Action)"/>
        public IUnregister RegisterOnce(Action<T1, T2, T3, T4> callback) => _listeners.Register(callback, once: true);
        /// <inheritdoc cref="EventChannel.Unregister(Action)"/>
        public void Unregister(Action<T1, T2, T3, T4> callback) => _listeners.Unregister(callback);
        /// <summary>同步传入四个事件参数，首个回调异常立即中断后续监听。</summary>
        /// <param name="p1">本轮发送的第一个值。</param>
        /// <param name="p2">本轮发送的第二个值。</param>
        /// <param name="p3">本轮发送的第三个值。</param>
        /// <param name="p4">本轮发送的第四个值。</param>
        /// <exception cref="ObjectDisposedException">通道已永久关闭。</exception>
        public void Trigger(T1 p1, T2 p2, T3 p3, T4 p4) =>
            _listeners.Dispatch(new Invocation(p1, p2, p3, p4), continueOnError: false);
        /// <summary>监听抛错时继续通知其余监听，最后抛出单个原异常或汇总异常。</summary>
        /// <inheritdoc cref="Trigger"/>
        /// <exception cref="AggregateException">多个监听抛出异常，按调用顺序汇总。</exception>
        public void TriggerAll(T1 p1, T2 p2, T3 p3, T4 p4) =>
            _listeners.Dispatch(new Invocation(p1, p2, p3, p4), continueOnError: true);
        /// <inheritdoc />
        protected override void ClearListenersCore() => _listeners.Clear();
        /// <inheritdoc />
        IUnregister IEventSource.Register(Action callback)
        {
            ThrowIfDisposed();
            return callback == null ? EmptyUnregister.Instance : Register((_, __, ___, ____) => callback());
        }
        /// <summary>保存本轮四个参数，以强类型方式调用监听。</summary>
        private readonly struct Invocation : IEventInvocation<Action<T1, T2, T3, T4>>
        {
            private readonly T1 _p1;
            private readonly T2 _p2;
            private readonly T3 _p3;
            private readonly T4 _p4;
            internal Invocation(T1 p1, T2 p2, T3 p3, T4 p4)
            {
                _p1 = p1;
                _p2 = p2;
                _p3 = p3;
                _p4 = p4;
            }
            /// <inheritdoc />
            public void Invoke(Action<T1, T2, T3, T4> callback) => callback(_p1, _p2, _p3, _p4);
        }
    }

    /// <summary>五参数实例事件，直接调用强类型 Action。</summary>
    /// <remarks>重复注册、同步快照、异常与解绑责任遵循无参 EventChannel 的规则。</remarks>
    /// <typeparam name="T1">传给监听的第一个参数类型。</typeparam>
    /// <typeparam name="T2">传给监听的第二个参数类型。</typeparam>
    /// <typeparam name="T3">传给监听的第三个参数类型。</typeparam>
    /// <typeparam name="T4">传给监听的第四个参数类型。</typeparam>
    /// <typeparam name="T5">传给监听的第五个参数类型。</typeparam>
    public class EventChannel<T1, T2, T3, T4, T5> : EventChannelBase, IEventSource
    {
        private readonly EventRegistrations<Action<T1, T2, T3, T4, T5>> _listeners;
        /// <summary>创建独立实例事件。</summary>
        public EventChannel() => _listeners = new EventRegistrations<Action<T1, T2, T3, T4, T5>>(this);
        /// <inheritdoc />
        public override int ListenerCount => _listeners.Count;
        /// <summary>追加五参数监听，每次注册可独立注销。</summary>
        /// <inheritdoc cref="EventChannel.Register(Action)"/>
        public IUnregister Register(Action<T1, T2, T3, T4, T5> callback) => _listeners.Register(callback);
        /// <inheritdoc cref="EventChannel.RegisterOnce(Action)"/>
        public IUnregister RegisterOnce(Action<T1, T2, T3, T4, T5> callback) =>
            _listeners.Register(callback, once: true);
        /// <inheritdoc cref="EventChannel.Unregister(Action)"/>
        public void Unregister(Action<T1, T2, T3, T4, T5> callback) => _listeners.Unregister(callback);
        /// <summary>同步传入五个事件参数，首个回调异常立即中断后续监听。</summary>
        /// <param name="p1">本轮发送的第一个值。</param>
        /// <param name="p2">本轮发送的第二个值。</param>
        /// <param name="p3">本轮发送的第三个值。</param>
        /// <param name="p4">本轮发送的第四个值。</param>
        /// <param name="p5">本轮发送的第五个值。</param>
        /// <exception cref="ObjectDisposedException">通道已永久关闭。</exception>
        public void Trigger(T1 p1, T2 p2, T3 p3, T4 p4, T5 p5) =>
            _listeners.Dispatch(new Invocation(p1, p2, p3, p4, p5), continueOnError: false);
        /// <summary>监听抛错时继续通知其余监听，最后抛出单个原异常或汇总异常。</summary>
        /// <inheritdoc cref="Trigger"/>
        /// <exception cref="AggregateException">多个监听抛出异常，按调用顺序汇总。</exception>
        public void TriggerAll(T1 p1, T2 p2, T3 p3, T4 p4, T5 p5) =>
            _listeners.Dispatch(new Invocation(p1, p2, p3, p4, p5), continueOnError: true);
        /// <inheritdoc />
        protected override void ClearListenersCore() => _listeners.Clear();
        /// <inheritdoc />
        IUnregister IEventSource.Register(Action callback)
        {
            ThrowIfDisposed();
            return callback == null ? EmptyUnregister.Instance : Register((_, __, ___, ____, _____) => callback());
        }
        /// <summary>保存本轮五个参数，以强类型方式调用监听。</summary>
        private readonly struct Invocation : IEventInvocation<Action<T1, T2, T3, T4, T5>>
        {
            private readonly T1 _p1;
            private readonly T2 _p2;
            private readonly T3 _p3;
            private readonly T4 _p4;
            private readonly T5 _p5;
            internal Invocation(T1 p1, T2 p2, T3 p3, T4 p4, T5 p5)
            {
                _p1 = p1;
                _p2 = p2;
                _p3 = p3;
                _p4 = p4;
                _p5 = p5;
            }
            /// <inheritdoc />
            public void Invoke(Action<T1, T2, T3, T4, T5> callback) => callback(_p1, _p2, _p3, _p4, _p5);
        }
    }

    /// <summary>六参数实例事件，直接调用强类型 Action。</summary>
    /// <remarks>重复注册、同步快照、异常与解绑责任遵循无参 EventChannel 的规则。</remarks>
    /// <typeparam name="T1">传给监听的第一个参数类型。</typeparam>
    /// <typeparam name="T2">传给监听的第二个参数类型。</typeparam>
    /// <typeparam name="T3">传给监听的第三个参数类型。</typeparam>
    /// <typeparam name="T4">传给监听的第四个参数类型。</typeparam>
    /// <typeparam name="T5">传给监听的第五个参数类型。</typeparam>
    /// <typeparam name="T6">传给监听的第六个参数类型。</typeparam>
    public class EventChannel<T1, T2, T3, T4, T5, T6> : EventChannelBase, IEventSource
    {
        private readonly EventRegistrations<Action<T1, T2, T3, T4, T5, T6>> _listeners;
        /// <summary>创建独立实例事件。</summary>
        public EventChannel() => _listeners = new EventRegistrations<Action<T1, T2, T3, T4, T5, T6>>(this);
        /// <inheritdoc />
        public override int ListenerCount => _listeners.Count;
        /// <summary>追加六参数监听，每次注册可独立注销。</summary>
        /// <inheritdoc cref="EventChannel.Register(Action)"/>
        public IUnregister Register(Action<T1, T2, T3, T4, T5, T6> callback) => _listeners.Register(callback);
        /// <inheritdoc cref="EventChannel.RegisterOnce(Action)"/>
        public IUnregister RegisterOnce(Action<T1, T2, T3, T4, T5, T6> callback) =>
            _listeners.Register(callback, once: true);
        /// <inheritdoc cref="EventChannel.Unregister(Action)"/>
        public void Unregister(Action<T1, T2, T3, T4, T5, T6> callback) => _listeners.Unregister(callback);
        /// <summary>同步传入六个事件参数，首个回调异常立即中断后续监听。</summary>
        /// <param name="p1">本轮发送的第一个值。</param>
        /// <param name="p2">本轮发送的第二个值。</param>
        /// <param name="p3">本轮发送的第三个值。</param>
        /// <param name="p4">本轮发送的第四个值。</param>
        /// <param name="p5">本轮发送的第五个值。</param>
        /// <param name="p6">本轮发送的第六个值。</param>
        /// <exception cref="ObjectDisposedException">通道已永久关闭。</exception>
        public void Trigger(T1 p1, T2 p2, T3 p3, T4 p4, T5 p5, T6 p6) =>
            _listeners.Dispatch(new Invocation(p1, p2, p3, p4, p5, p6), continueOnError: false);
        /// <summary>监听抛错时继续通知其余监听，最后抛出单个原异常或汇总异常。</summary>
        /// <inheritdoc cref="Trigger"/>
        /// <exception cref="AggregateException">多个监听抛出异常，按调用顺序汇总。</exception>
        public void TriggerAll(T1 p1, T2 p2, T3 p3, T4 p4, T5 p5, T6 p6) =>
            _listeners.Dispatch(new Invocation(p1, p2, p3, p4, p5, p6), continueOnError: true);
        /// <inheritdoc />
        protected override void ClearListenersCore() => _listeners.Clear();
        /// <inheritdoc />
        IUnregister IEventSource.Register(Action callback)
        {
            ThrowIfDisposed();
            return callback == null ? EmptyUnregister.Instance : Register((_, __, ___, ____, _____, ______) => callback());
        }
        /// <summary>保存本轮六个参数，以强类型方式调用监听。</summary>
        private readonly struct Invocation : IEventInvocation<Action<T1, T2, T3, T4, T5, T6>>
        {
            private readonly T1 _p1;
            private readonly T2 _p2;
            private readonly T3 _p3;
            private readonly T4 _p4;
            private readonly T5 _p5;
            private readonly T6 _p6;
            internal Invocation(T1 p1, T2 p2, T3 p3, T4 p4, T5 p5, T6 p6)
            {
                _p1 = p1;
                _p2 = p2;
                _p3 = p3;
                _p4 = p4;
                _p5 = p5;
                _p6 = p6;
            }
            /// <inheritdoc />
            public void Invoke(Action<T1, T2, T3, T4, T5, T6> callback) => callback(_p1, _p2, _p3, _p4, _p5, _p6);
        }
    }

    /// <summary>按注册顺序同步传递七个参数的实例事件。</summary>
    /// <remarks>重复注册、同步快照、异常与解绑责任遵循无参 EventChannel 的规则。</remarks>
    /// <typeparam name="T1">传给监听的第一个参数类型。</typeparam>
    /// <typeparam name="T2">传给监听的第二个参数类型。</typeparam>
    /// <typeparam name="T3">传给监听的第三个参数类型。</typeparam>
    /// <typeparam name="T4">传给监听的第四个参数类型。</typeparam>
    /// <typeparam name="T5">传给监听的第五个参数类型。</typeparam>
    /// <typeparam name="T6">传给监听的第六个参数类型。</typeparam>
    /// <typeparam name="T7">传给监听的第七个参数类型。</typeparam>
    public class EventChannel<T1, T2, T3, T4, T5, T6, T7> : EventChannelBase, IEventSource
    {
        private readonly EventRegistrations<Action<T1, T2, T3, T4, T5, T6, T7>> _listeners;
        /// <summary>创建独立实例事件。</summary>
        public EventChannel() => _listeners = new EventRegistrations<Action<T1, T2, T3, T4, T5, T6, T7>>(this);
        /// <inheritdoc />
        public override int ListenerCount => _listeners.Count;
        /// <summary>追加七参数监听，每次注册可独立注销。</summary>
        /// <inheritdoc cref="EventChannel.Register(Action)"/>
        public IUnregister Register(Action<T1, T2, T3, T4, T5, T6, T7> callback) => _listeners.Register(callback);
        /// <inheritdoc cref="EventChannel.RegisterOnce(Action)"/>
        public IUnregister RegisterOnce(Action<T1, T2, T3, T4, T5, T6, T7> callback) =>
            _listeners.Register(callback, once: true);
        /// <inheritdoc cref="EventChannel.Unregister(Action)"/>
        public void Unregister(Action<T1, T2, T3, T4, T5, T6, T7> callback) => _listeners.Unregister(callback);
        /// <summary>同步传入七个事件参数，首个回调异常立即中断后续监听。</summary>
        /// <param name="p1">本轮发送的第一个值。</param>
        /// <param name="p2">本轮发送的第二个值。</param>
        /// <param name="p3">本轮发送的第三个值。</param>
        /// <param name="p4">本轮发送的第四个值。</param>
        /// <param name="p5">本轮发送的第五个值。</param>
        /// <param name="p6">本轮发送的第六个值。</param>
        /// <param name="p7">本轮发送的第七个值。</param>
        /// <exception cref="ObjectDisposedException">通道已永久关闭。</exception>
        public void Trigger(T1 p1, T2 p2, T3 p3, T4 p4, T5 p5, T6 p6, T7 p7) =>
            _listeners.Dispatch(new Invocation(p1, p2, p3, p4, p5, p6, p7), continueOnError: false);
        /// <summary>监听抛错时继续通知其余监听，最后抛出单个原异常或汇总异常。</summary>
        /// <inheritdoc cref="Trigger"/>
        /// <exception cref="AggregateException">多个监听抛出异常，按调用顺序汇总。</exception>
        public void TriggerAll(T1 p1, T2 p2, T3 p3, T4 p4, T5 p5, T6 p6, T7 p7) =>
            _listeners.Dispatch(new Invocation(p1, p2, p3, p4, p5, p6, p7), continueOnError: true);
        /// <inheritdoc />
        protected override void ClearListenersCore() => _listeners.Clear();
        /// <inheritdoc />
        IUnregister IEventSource.Register(Action callback)
        {
            ThrowIfDisposed();
            return callback == null ? EmptyUnregister.Instance : Register((_, __, ___, ____, _____, ______, _______) => callback());
        }
        /// <summary>保存本轮七个参数，以强类型方式调用监听。</summary>
        private readonly struct Invocation : IEventInvocation<Action<T1, T2, T3, T4, T5, T6, T7>>
        {
            private readonly T1 _p1;
            private readonly T2 _p2;
            private readonly T3 _p3;
            private readonly T4 _p4;
            private readonly T5 _p5;
            private readonly T6 _p6;
            private readonly T7 _p7;
            internal Invocation(T1 p1, T2 p2, T3 p3, T4 p4, T5 p5, T6 p6, T7 p7)
            {
                _p1 = p1;
                _p2 = p2;
                _p3 = p3;
                _p4 = p4;
                _p5 = p5;
                _p6 = p6;
                _p7 = p7;
            }
            /// <inheritdoc />
            public void Invoke(Action<T1, T2, T3, T4, T5, T6, T7> callback) => callback(_p1, _p2, _p3, _p4, _p5, _p6, _p7);
        }
    }
}
