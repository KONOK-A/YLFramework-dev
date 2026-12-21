using System;
using YLFramework.Events;

namespace YLFramework.Binding
{
    /// <summary>无参数集合通知的订阅入口。只有集合负责发布，监听方通过返回的句柄取消订阅。</summary>
    public sealed class CollectionEvent : IEventSource
    {
        private readonly EventChannel _channel;

        private CollectionEvent(EventChannel channel) => _channel = channel;

        /// <summary>按注册顺序接收通知，重复注册各自独立。</summary>
        /// <inheritdoc cref="IEventSource.Register"/>
        public IUnregister Register(Action callback) => _channel.Register(callback);

        /// <summary>只接收一次通知，在进入回调前取消本次监听。</summary>
        /// <inheritdoc cref="Register"/>
        public IUnregister RegisterOnce(Action callback) => _channel.RegisterOnce(callback);

        internal sealed class Publisher : EventChannel
        {
            internal readonly CollectionEvent View;

            internal Publisher() => View = new(this);
        }
    }

    /// <summary>单参数集合通知的订阅入口。只有集合负责发布，监听方通过返回的句柄取消订阅。</summary>
    /// <typeparam name="T1">集合提供的数量或变化记录类型。</typeparam>
    public sealed class CollectionEvent<T1> : IEventSource
    {
        private readonly EventChannel<T1> _channel;

        private CollectionEvent(EventChannel<T1> channel) => _channel = channel;

        /// <inheritdoc cref="CollectionEvent.Register"/>
        public IUnregister Register(Action<T1> callback) => _channel.Register(callback);

        /// <inheritdoc cref="CollectionEvent.RegisterOnce"/>
        public IUnregister RegisterOnce(Action<T1> callback) => _channel.RegisterOnce(callback);

        /// <inheritdoc />
        IUnregister IEventSource.Register(Action callback) => ((IEventSource)_channel).Register(callback);

        internal sealed class Publisher : EventChannel<T1>
        {
            internal readonly CollectionEvent<T1> View;

            internal Publisher() => View = new(this);
        }
    }

    /// <summary>双参数集合通知的订阅入口。只有集合负责发布，监听方通过返回的句柄取消订阅。</summary>
    /// <typeparam name="T1">下标或字典键的类型。</typeparam>
    /// <typeparam name="T2">新增或移除的元素类型。</typeparam>
    public sealed class CollectionEvent<T1, T2> : IEventSource
    {
        private readonly EventChannel<T1, T2> _channel;

        private CollectionEvent(EventChannel<T1, T2> channel) => _channel = channel;

        /// <inheritdoc cref="CollectionEvent.Register"/>
        public IUnregister Register(Action<T1, T2> callback) => _channel.Register(callback);

        /// <inheritdoc cref="CollectionEvent.RegisterOnce"/>
        public IUnregister RegisterOnce(Action<T1, T2> callback) => _channel.RegisterOnce(callback);

        /// <inheritdoc />
        IUnregister IEventSource.Register(Action callback) => ((IEventSource)_channel).Register(callback);

        internal sealed class Publisher : EventChannel<T1, T2>
        {
            internal readonly CollectionEvent<T1, T2> View;

            internal Publisher() => View = new(this);
        }
    }

    /// <summary>三参数集合通知的订阅入口。只有集合负责发布，监听方通过返回的句柄取消订阅。</summary>
    /// <typeparam name="T1">移动前的下标或被替换项的下标、键类型。</typeparam>
    /// <typeparam name="T2">移动后的下标或替换前的值类型。</typeparam>
    /// <typeparam name="T3">被移动的元素或替换后的值类型。</typeparam>
    public sealed class CollectionEvent<T1, T2, T3> : IEventSource
    {
        private readonly EventChannel<T1, T2, T3> _channel;

        private CollectionEvent(EventChannel<T1, T2, T3> channel) => _channel = channel;

        /// <inheritdoc cref="CollectionEvent.Register"/>
        public IUnregister Register(Action<T1, T2, T3> callback) => _channel.Register(callback);

        /// <inheritdoc cref="CollectionEvent.RegisterOnce"/>
        public IUnregister RegisterOnce(Action<T1, T2, T3> callback) => _channel.RegisterOnce(callback);

        /// <inheritdoc />
        IUnregister IEventSource.Register(Action callback) => ((IEventSource)_channel).Register(callback);

        internal sealed class Publisher : EventChannel<T1, T2, T3>
        {
            internal readonly CollectionEvent<T1, T2, T3> View;

            internal Publisher() => View = new(this);
        }
    }
}
