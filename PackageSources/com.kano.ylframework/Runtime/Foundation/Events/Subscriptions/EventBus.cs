using System;
using System.Collections.Generic;
using YLFramework.Singletons;

namespace YLFramework.Events
{
    /// <summary>在一个独立的总线中按键或消息类型同步分发事件。</summary>
    /// <remarks>
    /// 用 <c>new EventBus()</c> 隔离业务，退出时由创建者调用 <see cref="Dispose"/>。需要跨模块通信时可显式选择
    /// <see cref="Default"/>。总线及订阅句柄应串行使用，不支持并发访问。
    /// <para>每个键由首次非空注册绑定参数个数、顺序和声明类型。清空监听仍保留签名，删除键后才可重新绑定。
    /// 类型消息使用同一张表中的 <c>typeof(T)</c> 键，按声明类型路由。</para>
    /// <para>监听按注册顺序在当前调用栈中执行。每次发送取一份快照，期间增删订阅只影响后续或嵌套发送。
    /// 一次性监听在回调前即被消费，内外两轮最多执行一次。删除键或关闭总线会中止对应的旧快照。</para>
    /// <para>普通多播委托拆成多个监听，一次性多播委托整体算一个监听。
    /// Send 遇错即停，SendAll 在监听之间继续，不能恢复多播委托内部被异常跳过的目标。</para>
    /// </remarks>
    public sealed class EventBus : IDisposable
    {
        private static EventBus _default;
        private static bool _isSessionResetRegistered;
        private readonly Dictionary<EventKey, EventChannelBase> _channels = new();
        private bool _isDisposed;

        /// <summary>取得全局总线。首次访问及旧实例关闭后再访问时创建，会话重置时自动关闭。</summary>
        public static EventBus Default
        {
            get
            {
                if (!_isSessionResetRegistered)
                {
                    SingletonSessionState.RegisterSessionReset(ResetDefault);
                    _isSessionResetRegistered = true;
                }
                return _default ??= new EventBus();
            }
        }

        /// <summary>查询现有的全局总线，不创建实例。</summary>
        /// <param name="bus">成功时为当前全局总线，失败时为 null。</param>
        /// <returns>存在可用的全局总线时返回 true。</returns>
        public static bool TryGetDefault(out EventBus bus)
        {
            bus = _default;
            return bus != null;
        }

        /// <summary>关闭现有全局总线，保留独立实例。下一次访问 <see cref="Default"/> 才创建新总线。</summary>
        public static void ResetDefault()
        {
            var previous = _default;
            _default = null;
            previous?.Dispose();
        }

        /// <summary>实例是否已永久关闭；关闭后仍可查询此标记。</summary>
        public bool IsDisposed => _isDisposed;
        /// <summary>已绑定签名的键数，包含监听已清空的键。</summary>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public int KeyCount
        {
            get
            {
                ThrowIfDisposed();
                return _channels.Count;
            }
        }

        /// <summary>检查指定键是否已绑定参数签名。</summary>
        /// <param name="key">当前总线中的事件键。</param>
        /// <returns>键已绑定时返回 true，即使已没有监听。</returns>
        /// <exception cref="ArgumentException">键未初始化。</exception>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public bool HasKey(EventKey key)
        {
            ThrowIfDisposed();
            key.Validate();
            return _channels.ContainsKey(key);
        }

        /// <summary>检查指定键当前是否有监听。</summary>
        /// <param name="key">要查询的事件键。</param>
        /// <returns>至少有一个监听时返回 true，键不存在或监听已清空时返回 false。</returns>
        /// <exception cref="ArgumentException">键未初始化。</exception>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public bool HasListener(EventKey key) => ListenerCount(key) != 0;

        /// <summary>统计下一轮发送将使用的监听条目数。</summary>
        /// <param name="key">要查询的事件键。</param>
        /// <returns>普通多播按调用目标计数，一次性多播整体计一条。键不存在时为 0。</returns>
        /// <exception cref="ArgumentException">键未初始化。</exception>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public int ListenerCount(EventKey key)
        {
            ThrowIfDisposed();
            key.Validate();
            return _channels.TryGetValue(key, out var channel) ? channel.ListenerCount : 0;
        }

        private void ThrowIfDisposed()
        {
            if (_isDisposed)
            {
                throw new ObjectDisposedException(nameof(EventBus));
            }
        }

        /// <summary>所有按签名访问的入口先校验已有通道，再决定是否忽略空回调或创建通道。</summary>
        private TChannel GetExisting<TChannel>(EventKey key) where TChannel : EventChannelBase
        {
            ThrowIfDisposed();
            key.Validate();
            if (!_channels.TryGetValue(key, out var channel))
            {
                return null;
            }

            // 比较通道的完整泛型类型。委托即使能逆变赋值，也不能改变这个键已绑定的参数签名。
            if (channel.GetType() != typeof(TChannel))
            {
                throw new InvalidOperationException(
                    $"Event key {key} is bound to {channel.GetType()}, not {typeof(TChannel)}. RemoveKey before changing its signature.");
            }
            return (TChannel)channel;
        }

        /// <summary>为指定键追加无参监听，同一委托可重复注册。</summary>
        /// <param name="key">当前总线中的事件键。首次非空注册绑定签名。</param>
        /// <param name="callback">收到事件时同步执行的回调。传入 null 仍校验键和已有签名。</param>
        /// <returns>仅注销本次注册的句柄，订阅者退出时调用 <see cref="IUnregister.Unregister"/>。空回调返回空句柄。</returns>
        /// <exception cref="ArgumentException">键未初始化。</exception>
        /// <exception cref="InvalidOperationException">该键已绑定其他参数签名。</exception>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public IUnregister Register(EventKey key, Action callback) => RegisterCore(key, callback, once: false);
        /// <summary>追加无参监听，回调前即注销本次注册，嵌套发送不会重复触发。</summary>
        /// <inheritdoc cref="Register(EventKey, Action)"/>
        public IUnregister RegisterOnce(EventKey key, Action callback) => RegisterCore(key, callback, once: true);

        private IUnregister RegisterCore(EventKey key, Action callback, bool once)
        {
            var channel = GetExisting<EventChannel>(key);
            if (callback == null)
            {
                return EmptyUnregister.Instance;
            }

            if (channel == null)
            {
                channel = new EventChannel();
                _channels.Add(key, channel);
            }

            return once ? channel.RegisterOnce(callback) : channel.Register(callback);
        }

        /// <summary>移除最后一组连续匹配的普通无参回调，保留键的签名。</summary>
        /// <param name="key">原注册使用的事件键。缺少该键或总线已关闭时不做处理。</param>
        /// <param name="callback">按委托相等性匹配。传入 null 仅校验键和签名。一次性监听请用注册句柄注销。</param>
        /// <exception cref="ArgumentException">总线仍可用，但键未初始化。</exception>
        /// <exception cref="InvalidOperationException">该键已绑定其他参数签名。</exception>
        public void Unregister(EventKey key, Action callback)
        {
            if (_isDisposed)
            {
                return;
            }

            var channel = GetExisting<EventChannel>(key);
            channel?.Unregister(callback);
        }

        /// <summary>同步发送无参事件。首个回调异常原样向外传播，后续监听不再执行。</summary>
        /// <param name="key">要通知的事件键。键不存在时不做处理。</param>
        /// <exception cref="ArgumentException">键未初始化。</exception>
        /// <exception cref="InvalidOperationException">该键已绑定其他参数签名。</exception>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public void Send(EventKey key) => GetExisting<EventChannel>(key)?.Trigger();
        /// <summary>逐个通知无参监听，某个监听失败后继续。仅一次失败时最后重抛原异常。</summary>
        /// <inheritdoc cref="Send(EventKey)"/>
        /// <exception cref="AggregateException">多个监听抛出异常，按调用顺序汇总。</exception>
        public void SendAll(EventKey key) => GetExisting<EventChannel>(key)?.TriggerAll();

        /// <summary>为指定键追加接收一个值的同步监听。</summary>
        /// <typeparam name="T1">事件参数的声明类型。发送时须使用同一类型，即使回调能接收基类。</typeparam>
        /// <param name="key">当前总线中的事件键。首次非空注册绑定签名。</param>
        /// <param name="callback">收到事件时同步执行的回调。传入 null 仍校验键和已有签名。</param>
        /// <returns>仅注销本次注册的句柄，订阅者退出时调用 <see cref="IUnregister.Unregister"/>。空回调返回空句柄。</returns>
        /// <exception cref="ArgumentException">键未初始化。</exception>
        /// <exception cref="InvalidOperationException">该键已绑定其他参数签名。</exception>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public IUnregister Register<T1>(EventKey key, Action<T1> callback) =>
            RegisterCore(key, callback, once: false);
        /// <summary>追加只接收一次消息的单参监听，回调内再次发送也不会重复触发。</summary>
        /// <inheritdoc cref="Register{T1}(EventKey, Action{T1})"/>
        public IUnregister RegisterOnce<T1>(EventKey key, Action<T1> callback) =>
            RegisterCore(key, callback, once: true);

        private IUnregister RegisterCore<T1>(EventKey key, Action<T1> callback, bool once)
        {
            var channel = GetExisting<EventChannel<T1>>(key);
            if (callback == null)
            {
                return EmptyUnregister.Instance;
            }

            if (channel == null)
            {
                channel = new EventChannel<T1>();
                _channels.Add(key, channel);
            }

            return once ? channel.RegisterOnce(callback) : channel.Register(callback);
        }

        /// <summary>移除最后一组连续匹配的普通单参回调，不撤回本轮已捕获的监听。</summary>
        /// <typeparam name="T1">首个参数的声明类型，须与注册签名一致。</typeparam>
        /// <param name="key">原注册使用的事件键。缺少该键或总线已关闭时不做处理。</param>
        /// <param name="callback">按委托相等性匹配。传入 null 仅校验键和签名。一次性监听请用注册句柄注销。</param>
        /// <exception cref="ArgumentException">总线仍可用，但键未初始化。</exception>
        /// <exception cref="InvalidOperationException">该键已绑定其他参数签名。</exception>
        public void Unregister<T1>(EventKey key, Action<T1> callback)
        {
            if (_isDisposed)
            {
                return;
            }

            var channel = GetExisting<EventChannel<T1>>(key);
            channel?.Unregister(callback);
        }

        /// <summary>同步向指定键的监听传递一个值，首个回调异常立即中断分发并原样抛出。</summary>
        /// <typeparam name="T1">注册时的参数类型。传入派生类实例时仍按此类型匹配。</typeparam>
        /// <param name="key">要通知的事件键。键不存在时不做处理。</param>
        /// <param name="p1">直接传给各监听的值，不按其运行时类型选择通道。</param>
        /// <exception cref="ArgumentException">键未初始化。</exception>
        /// <exception cref="InvalidOperationException">该键已绑定其他参数签名。</exception>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public void Send<T1>(EventKey key, T1 p1) => GetExisting<EventChannel<T1>>(key)?.Trigger(p1);
        /// <summary>向单参监听逐个传值，出错后继续分发。仅一次失败时最后重抛原异常。</summary>
        /// <inheritdoc cref="Send{T1}(EventKey, T1)"/>
        /// <exception cref="AggregateException">多个监听抛出异常，按调用顺序汇总。</exception>
        public void SendAll<T1>(EventKey key, T1 p1) => GetExisting<EventChannel<T1>>(key)?.TriggerAll(p1);

        /// <summary>追加双参监听，两个类型的先后顺序也是签名的一部分。</summary>
        /// <typeparam name="T1">第一个参数的声明类型。</typeparam>
        /// <typeparam name="T2">第二个参数的声明类型。</typeparam>
        /// <inheritdoc cref="Register(EventKey, Action)"/>
        public IUnregister Register<T1, T2>(EventKey key, Action<T1, T2> callback) =>
            RegisterCore(key, callback, once: false);
        /// <summary>追加一次性双参监听，在进入回调前注销，回调抛错也不重试。</summary>
        /// <inheritdoc cref="Register{T1,T2}(EventKey, Action{T1,T2})"/>
        public IUnregister RegisterOnce<T1, T2>(EventKey key, Action<T1, T2> callback) =>
            RegisterCore(key, callback, once: true);

        private IUnregister RegisterCore<T1, T2>(EventKey key, Action<T1, T2> callback, bool once)
        {
            var channel = GetExisting<EventChannel<T1, T2>>(key);
            if (callback == null)
            {
                return EmptyUnregister.Instance;
            }

            if (channel == null)
            {
                channel = new EventChannel<T1, T2>();
                _channels.Add(key, channel);
            }

            return once ? channel.RegisterOnce(callback) : channel.Register(callback);
        }

        /// <summary>移除最后一组连续匹配的普通双参回调，保留键的签名。</summary>
        /// <typeparam name="T1">第一个参数的声明类型。</typeparam>
        /// <typeparam name="T2">第二个参数的声明类型。</typeparam>
        /// <inheritdoc cref="Unregister(EventKey, Action)"/>
        public void Unregister<T1, T2>(EventKey key, Action<T1, T2> callback)
        {
            if (_isDisposed)
            {
                return;
            }

            var channel = GetExisting<EventChannel<T1, T2>>(key);
            channel?.Unregister(callback);
        }

        /// <summary>按注册顺序同步传递两个值，首个回调异常立即中断分发并原样抛出。</summary>
        /// <typeparam name="T1">第一个参数的声明类型。</typeparam>
        /// <typeparam name="T2">第二个参数的声明类型。</typeparam>
        /// <param name="key">要通知的事件键。缺少该键时不创建通道。</param>
        /// <param name="p1">传给监听的第一个值。</param>
        /// <param name="p2">传给监听的第二个值。</param>
        /// <exception cref="ArgumentException">键未初始化。</exception>
        /// <exception cref="InvalidOperationException">该键已绑定其他参数签名。</exception>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public void Send<T1, T2>(EventKey key, T1 p1, T2 p2) =>
            GetExisting<EventChannel<T1, T2>>(key)?.Trigger(p1, p2);
        /// <summary>向双参监听逐个传值，出错后继续分发。仅一次失败时最后重抛原异常。</summary>
        /// <inheritdoc cref="Send{T1,T2}(EventKey, T1, T2)"/>
        /// <exception cref="AggregateException">多个监听抛出异常，按调用顺序汇总。</exception>
        public void SendAll<T1, T2>(EventKey key, T1 p1, T2 p2) =>
            GetExisting<EventChannel<T1, T2>>(key)?.TriggerAll(p1, p2);

        /// <summary>按三个参数的声明类型和顺序追加同步监听。</summary>
        /// <typeparam name="T1">第一个参数的声明类型。</typeparam>
        /// <typeparam name="T2">第二个参数的声明类型。</typeparam>
        /// <typeparam name="T3">第三个参数的声明类型。</typeparam>
        /// <inheritdoc cref="Register(EventKey, Action)"/>
        public IUnregister Register<T1, T2, T3>(EventKey key, Action<T1, T2, T3> callback) =>
            RegisterCore(key, callback, once: false);
        /// <summary>追加一次性三参监听，回调前即注销本次注册。</summary>
        /// <inheritdoc cref="Register{T1,T2,T3}(EventKey, Action{T1,T2,T3})"/>
        public IUnregister RegisterOnce<T1, T2, T3>(EventKey key, Action<T1, T2, T3> callback) =>
            RegisterCore(key, callback, once: true);

        private IUnregister RegisterCore<T1, T2, T3>(EventKey key, Action<T1, T2, T3> callback, bool once)
        {
            var channel = GetExisting<EventChannel<T1, T2, T3>>(key);
            if (callback == null)
            {
                return EmptyUnregister.Instance;
            }

            if (channel == null)
            {
                channel = new EventChannel<T1, T2, T3>();
                _channels.Add(key, channel);
            }

            return once ? channel.RegisterOnce(callback) : channel.Register(callback);
        }

        /// <summary>移除最后一组连续匹配的普通三参回调，保留键的签名。</summary>
        /// <typeparam name="T1">第一个参数的声明类型。</typeparam>
        /// <typeparam name="T2">第二个参数的声明类型。</typeparam>
        /// <typeparam name="T3">第三个参数的声明类型。</typeparam>
        /// <inheritdoc cref="Unregister(EventKey, Action)"/>
        public void Unregister<T1, T2, T3>(EventKey key, Action<T1, T2, T3> callback)
        {
            if (_isDisposed)
            {
                return;
            }

            var channel = GetExisting<EventChannel<T1, T2, T3>>(key);
            channel?.Unregister(callback);
        }

        /// <summary>同步传递三个值，首个回调异常立即中断分发并原样抛出。</summary>
        /// <typeparam name="T1">第一个参数的声明类型。</typeparam>
        /// <typeparam name="T2">第二个参数的声明类型。</typeparam>
        /// <typeparam name="T3">第三个参数的声明类型。</typeparam>
        /// <param name="key">要通知的事件键。缺少该键时不创建通道。</param>
        /// <param name="p1">传给监听的第一个值。</param>
        /// <param name="p2">传给监听的第二个值。</param>
        /// <param name="p3">传给监听的第三个值。</param>
        /// <exception cref="ArgumentException">键未初始化。</exception>
        /// <exception cref="InvalidOperationException">该键已绑定其他参数签名。</exception>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public void Send<T1, T2, T3>(EventKey key, T1 p1, T2 p2, T3 p3) =>
            GetExisting<EventChannel<T1, T2, T3>>(key)?.Trigger(p1, p2, p3);
        /// <summary>逐个通知三参监听，出错后继续。仅一次失败时最后重抛原异常。</summary>
        /// <inheritdoc cref="Send{T1,T2,T3}(EventKey, T1, T2, T3)"/>
        /// <exception cref="AggregateException">多个监听抛出异常，按调用顺序汇总。</exception>
        public void SendAll<T1, T2, T3>(EventKey key, T1 p1, T2 p2, T3 p3) =>
            GetExisting<EventChannel<T1, T2, T3>>(key)?.TriggerAll(p1, p2, p3);

        /// <summary>按四个参数的声明类型和顺序追加同步监听。</summary>
        /// <typeparam name="T1">第一个参数的声明类型。</typeparam>
        /// <typeparam name="T2">第二个参数的声明类型。</typeparam>
        /// <typeparam name="T3">第三个参数的声明类型。</typeparam>
        /// <typeparam name="T4">第四个参数的声明类型。</typeparam>
        /// <inheritdoc cref="Register(EventKey, Action)"/>
        public IUnregister Register<T1, T2, T3, T4>(EventKey key, Action<T1, T2, T3, T4> callback) =>
            RegisterCore(key, callback, once: false);
        /// <summary>追加一次性四参监听，回调前即注销本次注册。</summary>
        /// <inheritdoc cref="Register{T1,T2,T3,T4}(EventKey, Action{T1,T2,T3,T4})"/>
        public IUnregister RegisterOnce<T1, T2, T3, T4>(EventKey key, Action<T1, T2, T3, T4> callback) =>
            RegisterCore(key, callback, once: true);

        private IUnregister RegisterCore<T1, T2, T3, T4>(EventKey key, Action<T1, T2, T3, T4> callback, bool once)
        {
            var channel = GetExisting<EventChannel<T1, T2, T3, T4>>(key);
            if (callback == null)
            {
                return EmptyUnregister.Instance;
            }

            if (channel == null)
            {
                channel = new EventChannel<T1, T2, T3, T4>();
                _channels.Add(key, channel);
            }

            return once ? channel.RegisterOnce(callback) : channel.Register(callback);
        }

        /// <summary>移除最后一组连续匹配的普通四参回调，保留键的签名。</summary>
        /// <typeparam name="T1">第一个参数的声明类型。</typeparam>
        /// <typeparam name="T2">第二个参数的声明类型。</typeparam>
        /// <typeparam name="T3">第三个参数的声明类型。</typeparam>
        /// <typeparam name="T4">第四个参数的声明类型。</typeparam>
        /// <inheritdoc cref="Unregister(EventKey, Action)"/>
        public void Unregister<T1, T2, T3, T4>(EventKey key, Action<T1, T2, T3, T4> callback)
        {
            if (_isDisposed)
            {
                return;
            }

            var channel = GetExisting<EventChannel<T1, T2, T3, T4>>(key);
            channel?.Unregister(callback);
        }

        /// <summary>同步传递四个值，首个回调异常立即中断分发并原样抛出。</summary>
        /// <typeparam name="T1">第一个参数的声明类型。</typeparam>
        /// <typeparam name="T2">第二个参数的声明类型。</typeparam>
        /// <typeparam name="T3">第三个参数的声明类型。</typeparam>
        /// <typeparam name="T4">第四个参数的声明类型。</typeparam>
        /// <param name="key">要通知的事件键。缺少该键时不创建通道。</param>
        /// <param name="p1">传给监听的第一个值。</param>
        /// <param name="p2">传给监听的第二个值。</param>
        /// <param name="p3">传给监听的第三个值。</param>
        /// <param name="p4">传给监听的第四个值。</param>
        /// <exception cref="ArgumentException">键未初始化。</exception>
        /// <exception cref="InvalidOperationException">该键已绑定其他参数签名。</exception>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public void Send<T1, T2, T3, T4>(EventKey key, T1 p1, T2 p2, T3 p3, T4 p4) =>
            GetExisting<EventChannel<T1, T2, T3, T4>>(key)?.Trigger(p1, p2, p3, p4);
        /// <summary>逐个通知四参监听，出错后继续。仅一次失败时最后重抛原异常。</summary>
        /// <inheritdoc cref="Send{T1,T2,T3,T4}(EventKey, T1, T2, T3, T4)"/>
        /// <exception cref="AggregateException">多个监听抛出异常，按调用顺序汇总。</exception>
        public void SendAll<T1, T2, T3, T4>(EventKey key, T1 p1, T2 p2, T3 p3, T4 p4) =>
            GetExisting<EventChannel<T1, T2, T3, T4>>(key)?.TriggerAll(p1, p2, p3, p4);

        /// <summary>按五个参数的声明类型和顺序追加同步监听。</summary>
        /// <typeparam name="T1">第一个参数的声明类型。</typeparam>
        /// <typeparam name="T2">第二个参数的声明类型。</typeparam>
        /// <typeparam name="T3">第三个参数的声明类型。</typeparam>
        /// <typeparam name="T4">第四个参数的声明类型。</typeparam>
        /// <typeparam name="T5">第五个参数的声明类型。</typeparam>
        /// <inheritdoc cref="Register(EventKey, Action)"/>
        public IUnregister Register<T1, T2, T3, T4, T5>(EventKey key, Action<T1, T2, T3, T4, T5> callback) =>
            RegisterCore(key, callback, once: false);
        /// <summary>追加一次性五参监听，回调前即注销本次注册。</summary>
        /// <inheritdoc cref="Register{T1,T2,T3,T4,T5}(EventKey, Action{T1,T2,T3,T4,T5})"/>
        public IUnregister RegisterOnce<T1, T2, T3, T4, T5>(EventKey key, Action<T1, T2, T3, T4, T5> callback) =>
            RegisterCore(key, callback, once: true);

        private IUnregister RegisterCore<T1, T2, T3, T4, T5>(EventKey key,
            Action<T1, T2, T3, T4, T5> callback, bool once)
        {
            var channel = GetExisting<EventChannel<T1, T2, T3, T4, T5>>(key);
            if (callback == null)
            {
                return EmptyUnregister.Instance;
            }

            if (channel == null)
            {
                channel = new EventChannel<T1, T2, T3, T4, T5>();
                _channels.Add(key, channel);
            }

            return once ? channel.RegisterOnce(callback) : channel.Register(callback);
        }

        /// <summary>移除最后一组连续匹配的普通五参回调，保留键的签名。</summary>
        /// <typeparam name="T1">第一个参数的声明类型。</typeparam>
        /// <typeparam name="T2">第二个参数的声明类型。</typeparam>
        /// <typeparam name="T3">第三个参数的声明类型。</typeparam>
        /// <typeparam name="T4">第四个参数的声明类型。</typeparam>
        /// <typeparam name="T5">第五个参数的声明类型。</typeparam>
        /// <inheritdoc cref="Unregister(EventKey, Action)"/>
        public void Unregister<T1, T2, T3, T4, T5>(EventKey key, Action<T1, T2, T3, T4, T5> callback)
        {
            if (_isDisposed)
            {
                return;
            }

            var channel = GetExisting<EventChannel<T1, T2, T3, T4, T5>>(key);
            channel?.Unregister(callback);
        }

        /// <summary>同步传递五个值，首个回调异常立即中断分发并原样抛出。</summary>
        /// <typeparam name="T1">第一个参数的声明类型。</typeparam>
        /// <typeparam name="T2">第二个参数的声明类型。</typeparam>
        /// <typeparam name="T3">第三个参数的声明类型。</typeparam>
        /// <typeparam name="T4">第四个参数的声明类型。</typeparam>
        /// <typeparam name="T5">第五个参数的声明类型。</typeparam>
        /// <param name="key">要通知的事件键。缺少该键时不创建通道。</param>
        /// <param name="p1">传给监听的第一个值。</param>
        /// <param name="p2">传给监听的第二个值。</param>
        /// <param name="p3">传给监听的第三个值。</param>
        /// <param name="p4">传给监听的第四个值。</param>
        /// <param name="p5">传给监听的第五个值。</param>
        /// <exception cref="ArgumentException">键未初始化。</exception>
        /// <exception cref="InvalidOperationException">该键已绑定其他参数签名。</exception>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public void Send<T1, T2, T3, T4, T5>(EventKey key, T1 p1, T2 p2, T3 p3, T4 p4, T5 p5) =>
            GetExisting<EventChannel<T1, T2, T3, T4, T5>>(key)?.Trigger(p1, p2, p3, p4, p5);
        /// <summary>逐个通知五参监听，出错后继续。仅一次失败时最后重抛原异常。</summary>
        /// <inheritdoc cref="Send{T1,T2,T3,T4,T5}(EventKey, T1, T2, T3, T4, T5)"/>
        /// <exception cref="AggregateException">多个监听抛出异常，按调用顺序汇总。</exception>
        public void SendAll<T1, T2, T3, T4, T5>(EventKey key, T1 p1, T2 p2, T3 p3, T4 p4, T5 p5) =>
            GetExisting<EventChannel<T1, T2, T3, T4, T5>>(key)?.TriggerAll(p1, p2, p3, p4, p5);

        /// <summary>按六个参数的声明类型和顺序追加同步监听。</summary>
        /// <typeparam name="T1">第一个参数的声明类型。</typeparam>
        /// <typeparam name="T2">第二个参数的声明类型。</typeparam>
        /// <typeparam name="T3">第三个参数的声明类型。</typeparam>
        /// <typeparam name="T4">第四个参数的声明类型。</typeparam>
        /// <typeparam name="T5">第五个参数的声明类型。</typeparam>
        /// <typeparam name="T6">第六个参数的声明类型。</typeparam>
        /// <inheritdoc cref="Register(EventKey, Action)"/>
        public IUnregister Register<T1, T2, T3, T4, T5, T6>(EventKey key,
            Action<T1, T2, T3, T4, T5, T6> callback) =>
            RegisterCore(key, callback, once: false);
        /// <summary>追加一次性六参监听，回调前即注销本次注册。</summary>
        /// <inheritdoc cref="Register{T1,T2,T3,T4,T5,T6}(EventKey, Action{T1,T2,T3,T4,T5,T6})"/>
        public IUnregister RegisterOnce<T1, T2, T3, T4, T5, T6>(EventKey key,
            Action<T1, T2, T3, T4, T5, T6> callback) =>
            RegisterCore(key, callback, once: true);

        private IUnregister RegisterCore<T1, T2, T3, T4, T5, T6>(EventKey key,
            Action<T1, T2, T3, T4, T5, T6> callback, bool once)
        {
            var channel = GetExisting<EventChannel<T1, T2, T3, T4, T5, T6>>(key);
            if (callback == null)
            {
                return EmptyUnregister.Instance;
            }

            if (channel == null)
            {
                channel = new EventChannel<T1, T2, T3, T4, T5, T6>();
                _channels.Add(key, channel);
            }

            return once ? channel.RegisterOnce(callback) : channel.Register(callback);
        }

        /// <summary>移除最后一组连续匹配的普通六参回调，保留键的签名。</summary>
        /// <typeparam name="T1">第一个参数的声明类型。</typeparam>
        /// <typeparam name="T2">第二个参数的声明类型。</typeparam>
        /// <typeparam name="T3">第三个参数的声明类型。</typeparam>
        /// <typeparam name="T4">第四个参数的声明类型。</typeparam>
        /// <typeparam name="T5">第五个参数的声明类型。</typeparam>
        /// <typeparam name="T6">第六个参数的声明类型。</typeparam>
        /// <inheritdoc cref="Unregister(EventKey, Action)"/>
        public void Unregister<T1, T2, T3, T4, T5, T6>(EventKey key, Action<T1, T2, T3, T4, T5, T6> callback)
        {
            if (_isDisposed)
            {
                return;
            }

            var channel = GetExisting<EventChannel<T1, T2, T3, T4, T5, T6>>(key);
            channel?.Unregister(callback);
        }

        /// <summary>同步传递六个值，首个回调异常立即中断分发并原样抛出。</summary>
        /// <typeparam name="T1">第一个参数的声明类型。</typeparam>
        /// <typeparam name="T2">第二个参数的声明类型。</typeparam>
        /// <typeparam name="T3">第三个参数的声明类型。</typeparam>
        /// <typeparam name="T4">第四个参数的声明类型。</typeparam>
        /// <typeparam name="T5">第五个参数的声明类型。</typeparam>
        /// <typeparam name="T6">第六个参数的声明类型。</typeparam>
        /// <param name="key">要通知的事件键。缺少该键时不创建通道。</param>
        /// <param name="p1">传给监听的第一个值。</param>
        /// <param name="p2">传给监听的第二个值。</param>
        /// <param name="p3">传给监听的第三个值。</param>
        /// <param name="p4">传给监听的第四个值。</param>
        /// <param name="p5">传给监听的第五个值。</param>
        /// <param name="p6">传给监听的第六个值。</param>
        /// <exception cref="ArgumentException">键未初始化。</exception>
        /// <exception cref="InvalidOperationException">该键已绑定其他参数签名。</exception>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public void Send<T1, T2, T3, T4, T5, T6>(EventKey key, T1 p1, T2 p2, T3 p3, T4 p4, T5 p5, T6 p6) =>
            GetExisting<EventChannel<T1, T2, T3, T4, T5, T6>>(key)?.Trigger(p1, p2, p3, p4, p5, p6);
        /// <summary>逐个通知六参监听，出错后继续。仅一次失败时最后重抛原异常。</summary>
        /// <inheritdoc cref="Send{T1,T2,T3,T4,T5,T6}(EventKey, T1, T2, T3, T4, T5, T6)"/>
        /// <exception cref="AggregateException">多个监听抛出异常，按调用顺序汇总。</exception>
        public void SendAll<T1, T2, T3, T4, T5, T6>(EventKey key, T1 p1, T2 p2, T3 p3, T4 p4, T5 p5, T6 p6) =>
            GetExisting<EventChannel<T1, T2, T3, T4, T5, T6>>(key)?.TriggerAll(p1, p2, p3, p4, p5, p6);

        /// <summary>按七个参数的声明类型和顺序追加同步监听。</summary>
        /// <typeparam name="T1">第一个参数的声明类型。</typeparam>
        /// <typeparam name="T2">第二个参数的声明类型。</typeparam>
        /// <typeparam name="T3">第三个参数的声明类型。</typeparam>
        /// <typeparam name="T4">第四个参数的声明类型。</typeparam>
        /// <typeparam name="T5">第五个参数的声明类型。</typeparam>
        /// <typeparam name="T6">第六个参数的声明类型。</typeparam>
        /// <typeparam name="T7">第七个参数的声明类型。</typeparam>
        /// <inheritdoc cref="Register(EventKey, Action)"/>
        public IUnregister Register<T1, T2, T3, T4, T5, T6, T7>(EventKey key,
            Action<T1, T2, T3, T4, T5, T6, T7> callback) =>
            RegisterCore(key, callback, once: false);
        /// <summary>追加一次性七参监听，回调前即注销本次注册。</summary>
        /// <inheritdoc cref="Register{T1,T2,T3,T4,T5,T6,T7}(EventKey, Action{T1,T2,T3,T4,T5,T6,T7})"/>
        public IUnregister RegisterOnce<T1, T2, T3, T4, T5, T6, T7>(EventKey key,
            Action<T1, T2, T3, T4, T5, T6, T7> callback) =>
            RegisterCore(key, callback, once: true);

        private IUnregister RegisterCore<T1, T2, T3, T4, T5, T6, T7>(EventKey key,
            Action<T1, T2, T3, T4, T5, T6, T7> callback, bool once)
        {
            var channel = GetExisting<EventChannel<T1, T2, T3, T4, T5, T6, T7>>(key);
            if (callback == null)
            {
                return EmptyUnregister.Instance;
            }

            if (channel == null)
            {
                channel = new EventChannel<T1, T2, T3, T4, T5, T6, T7>();
                _channels.Add(key, channel);
            }

            return once ? channel.RegisterOnce(callback) : channel.Register(callback);
        }

        /// <summary>移除最后一组连续匹配的普通七参回调，保留键的签名。</summary>
        /// <typeparam name="T1">第一个参数的声明类型。</typeparam>
        /// <typeparam name="T2">第二个参数的声明类型。</typeparam>
        /// <typeparam name="T3">第三个参数的声明类型。</typeparam>
        /// <typeparam name="T4">第四个参数的声明类型。</typeparam>
        /// <typeparam name="T5">第五个参数的声明类型。</typeparam>
        /// <typeparam name="T6">第六个参数的声明类型。</typeparam>
        /// <typeparam name="T7">第七个参数的声明类型。</typeparam>
        /// <inheritdoc cref="Unregister(EventKey, Action)"/>
        public void Unregister<T1, T2, T3, T4, T5, T6, T7>(EventKey key, Action<T1, T2, T3, T4, T5, T6, T7> callback)
        {
            if (_isDisposed)
            {
                return;
            }

            var channel = GetExisting<EventChannel<T1, T2, T3, T4, T5, T6, T7>>(key);
            channel?.Unregister(callback);
        }

        /// <summary>同步传递七个值，首个回调异常立即中断分发并原样抛出。</summary>
        /// <typeparam name="T1">第一个参数的声明类型。</typeparam>
        /// <typeparam name="T2">第二个参数的声明类型。</typeparam>
        /// <typeparam name="T3">第三个参数的声明类型。</typeparam>
        /// <typeparam name="T4">第四个参数的声明类型。</typeparam>
        /// <typeparam name="T5">第五个参数的声明类型。</typeparam>
        /// <typeparam name="T6">第六个参数的声明类型。</typeparam>
        /// <typeparam name="T7">第七个参数的声明类型。</typeparam>
        /// <param name="key">要通知的事件键。缺少该键时不创建通道。</param>
        /// <param name="p1">传给监听的第一个值。</param>
        /// <param name="p2">传给监听的第二个值。</param>
        /// <param name="p3">传给监听的第三个值。</param>
        /// <param name="p4">传给监听的第四个值。</param>
        /// <param name="p5">传给监听的第五个值。</param>
        /// <param name="p6">传给监听的第六个值。</param>
        /// <param name="p7">传给监听的第七个值。</param>
        /// <exception cref="ArgumentException">键未初始化。</exception>
        /// <exception cref="InvalidOperationException">该键已绑定其他参数签名。</exception>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public void Send<T1, T2, T3, T4, T5, T6, T7>(EventKey key, T1 p1, T2 p2, T3 p3, T4 p4, T5 p5, T6 p6, T7 p7) =>
            GetExisting<EventChannel<T1, T2, T3, T4, T5, T6, T7>>(key)?.Trigger(p1, p2, p3, p4, p5, p6, p7);
        /// <summary>逐个通知七参监听，出错后继续。仅一次失败时最后重抛原异常。</summary>
        /// <inheritdoc cref="Send{T1,T2,T3,T4,T5,T6,T7}(EventKey, T1, T2, T3, T4, T5, T6, T7)"/>
        /// <exception cref="AggregateException">多个监听抛出异常，按调用顺序汇总。</exception>
        public void SendAll<T1, T2, T3, T4, T5, T6, T7>(EventKey key, T1 p1, T2 p2, T3 p3, T4 p4, T5 p5, T6 p6, T7 p7) =>
            GetExisting<EventChannel<T1, T2, T3, T4, T5, T6, T7>>(key)?.TriggerAll(p1, p2, p3, p4, p5, p6, p7);

        /// <summary>用消息的声明类型作为键，注册接收该类型消息的监听。</summary>
        /// <typeparam name="T">匹配 <c>SendMessage&lt;T&gt;</c> 的类型，也可用同一类型键和单参签名发送。</typeparam>
        /// <param name="callback">收到消息时同步调用。传入 null 仍检查已有签名，不创建通道。</param>
        /// <returns>用于注销本次订阅的句柄。空回调返回可安全注销的空句柄。</returns>
        /// <exception cref="InvalidOperationException">该类型键已被按键接口绑定为其他签名。</exception>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public IUnregister RegisterMessage<T>(Action<T> callback) => Register(EventKey.ForType<T>(), callback);
        /// <summary>按类型监听一次消息，先注销再进入回调，嵌套发送不会重复触发。</summary>
        /// <inheritdoc cref="RegisterMessage{T}(Action{T})"/>
        public IUnregister RegisterMessageOnce<T>(Action<T> callback) => RegisterOnce(EventKey.ForType<T>(), callback);
        /// <summary>移除类型通道中最后一组连续匹配的普通回调。没有该键或总线已关闭时不做处理。</summary>
        /// <typeparam name="T">注册时使用的消息类型。</typeparam>
        /// <param name="callback">按委托相等性匹配。传入 null 仅检查已有签名。一次性监听用注册句柄注销。</param>
        /// <exception cref="InvalidOperationException">该类型键已被按键接口绑定为其他签名。</exception>
        public void UnregisterMessage<T>(Action<T> callback) => Unregister(EventKey.ForType<T>(), callback);
        /// <summary>按声明类型同步发送消息，首个监听异常立即中断分发并原样抛出。</summary>
        /// <typeparam name="T">选择通道的消息类型，不按消息实例的运行时类型转发。</typeparam>
        /// <param name="payload">原样交给监听的消息。即使是字符串、整数或枚举，也作为消息值传递。</param>
        /// <exception cref="InvalidOperationException">该类型键已被按键接口绑定为其他签名。</exception>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public void SendMessage<T>(T payload) => Send(EventKey.ForType<T>(), payload);
        /// <summary>仅当类型通道已存在时，构造一条新消息并同步发送。首个监听异常中断分发。</summary>
        /// <typeparam name="T">用无参构造创建的消息类型，同时决定发送通道。</typeparam>
        /// <remarks>清空监听后仍保留通道，此时仍会构造消息。</remarks>
        /// <exception cref="InvalidOperationException">该类型键已被按键接口绑定为其他签名。</exception>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public void SendMessage<T>() where T : new() =>
            GetExisting<EventChannel<T>>(EventKey.ForType<T>())?.Trigger(new T());
        /// <summary>按声明类型逐个通知监听，出错后继续。仅一次失败时最后重抛原异常。</summary>
        /// <inheritdoc cref="SendMessage{T}(T)"/>
        /// <exception cref="AggregateException">多个监听抛出异常，按调用顺序汇总。</exception>
        public void SendMessageAll<T>(T payload) => SendAll(EventKey.ForType<T>(), payload);

        /// <summary>清空指定键的监听，保留签名和本轮已捕获的快照。</summary>
        /// <param name="key">要清空的事件键。键不存在时不做处理。</param>
        /// <exception cref="ArgumentException">键未初始化。</exception>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public void ClearListeners(EventKey key)
        {
            ThrowIfDisposed();
            key.Validate();
            if (_channels.TryGetValue(key, out var channel))
            {
                channel.ClearListeners();
            }
        }

        /// <summary>清空所有键的监听，保留各键的签名和正在分发的快照。</summary>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public void ClearListeners()
        {
            ThrowIfDisposed();
            foreach (var channel in _channels.Values)
            {
                channel.ClearListeners();
            }
        }

        /// <summary>移除键及其监听，停止旧通道的后续分发。下次注册可以改用新签名。</summary>
        /// <param name="key">要移除的事件键。</param>
        /// <returns>移除成功时返回 true。键不存在或总线已关闭时返回 false。</returns>
        /// <exception cref="ArgumentException">总线仍可用，但键未初始化。</exception>
        public bool RemoveKey(EventKey key)
        {
            if (_isDisposed)
            {
                return false;
            }

            key.Validate();
            if (!_channels.TryGetValue(key, out var channel))
            {
                return false;
            }

            _channels.Remove(key);
            channel.Dispose();
            return true;
        }

        /// <summary>移除全部键和监听，中止正在分发的旧快照。当前总线仍可重新注册。</summary>
        /// <exception cref="ObjectDisposedException">总线已关闭。</exception>
        public void ClearKeys()
        {
            ThrowIfDisposed();
            foreach (var channel in _channels.Values)
            {
                channel.Dispose();
            }

            _channels.Clear();
        }

        /// <summary>永久关闭当前总线，移除全部键并中止正在分发的快照。可重复调用。</summary>
        /// <remarks>关闭后仍可用旧句柄退订。若关闭的是全局总线，下次访问 <see cref="Default"/> 会创建新实例。</remarks>
        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            if (ReferenceEquals(_default, this))
            {
                _default = null;
            }

            foreach (var channel in _channels.Values)
            {
                channel.Dispose();
            }

            _channels.Clear();
        }
    }
}
