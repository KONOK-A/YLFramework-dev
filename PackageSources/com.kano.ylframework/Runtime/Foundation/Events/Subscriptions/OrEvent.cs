using System;
using System.Collections.Generic;

namespace YLFramework.Events
{
    /// <summary>将多个事件合并为无参通知。首个监听加入时连接各事件源，最后一个监听移除时断开。</summary>
    /// <remarks>
    /// 同一事件源可重复加入，每次分别连接。源在注册时可能同步通知，因此 Register 或 Or 返回前就可能进入业务回调。
    /// <para>初次连接失败时会撤销该轮产生的临时订阅并保留原异常，不影响重入中新建的独立轮次。</para>
    /// <para>普通退订保留正在分发的快照，也保留事件源供下次连接。Dispose 永久关闭组合并中止旧快照。
    /// 若断开事件源失败，保留对应句柄，可再次调用 Dispose 重试。</para>
    /// </remarks>
    public class OrEvent : IEventSource, IUnregisterList, IDisposable
    {
        /// <summary>组合事件持有的源连接及尚未成功取消的句柄。取消单个监听应使用注册时返回的句柄。</summary>
        public List<IUnregister> UnregisterList { get; } = new();

        private readonly List<Source> _sources = new();
        private readonly ListenerChannel _listeners;
        private ConnectionRound _round;
        private bool _isDisposed;

        /// <summary>创建尚未连接 source 的组合事件。</summary>
        public OrEvent() => _listeners = new ListenerChannel(this);

        /// <summary>当前是否有监听。</summary>
        public bool HasListener => _listeners.HasListener;

        /// <summary>当前监听数量，重复监听独立计数。</summary>
        public int ListenerCount => _listeners.ListenerCount;

        /// <summary>在监听数归零时通知组合事件断开当前连接轮次。</summary>
        private sealed class ListenerChannel : EventChannel
        {
            private readonly OrEvent _owner;

            /// <summary>将实例监听通道绑定到负责源连接生命周期的组合事件。</summary>
            public ListenerChannel(OrEvent owner) => _owner = owner;

            /// <summary>监听变更提交后检查空通道，避免在无人观察时继续持有源订阅。</summary>
            protected override void OnListenersChanged()
            {
                if (!HasListener && _owner._round != null)
                {
                    _owner.Disconnect(_owner._round);
                }
            }
        }

        /// <summary>保留一次追加的源描述，使重复追加与失败撤销各有独立身份。</summary>
        private sealed class Source
        {
            /// <summary>实际提供观察入口的源事件。</summary>
            public readonly IEventSource Event;
            /// <summary>该描述是否仍参与当前和后续连接。</summary>
            public bool IsActive = true;
            /// <summary>保存一次追加的源事件，不在此处注册监听。</summary>
            public Source(IEventSource source) => Event = source;
        }

        /// <summary>隔离一次连接过程的临时注册与源连接，防止旧轮回滚影响重入建立的新轮。</summary>
        private sealed class ConnectionRound
        {
            /// <summary>该轮是否仍允许源通知转发。</summary>
            public bool IsActive = true;
            /// <summary>初次连接是否尚未全部完成，期间新监听仍属于可回滚责任。</summary>
            public bool IsConnecting;
            /// <summary>该轮尚由连接流程持有的源连接。</summary>
            public readonly List<Connection> Connections = new();
            /// <summary>连接尚未完成期间产生的临时监听，失败时整体回滚，成功后转为正式监听。</summary>
            public readonly List<IUnregister> Provisional = new();
        }

        /// <summary>管理一个源描述在某一轮的订阅，屏蔽旧通知并保留失败的取消责任。</summary>
        private sealed class Connection : IUnregister
        {
            private readonly OrEvent _owner;
            private readonly ConnectionRound _round;
            /// <summary>本连接所属的独立源描述。</summary>
            public readonly Source Source;
            private IUnregister _token;
            private bool _isActive = true;
            private bool _isCanceling;

            /// <summary>本连接是否仍允许通知转发，不代表底层句柄一定已成功取消。</summary>
            public bool IsActive => _isActive;

            /// <summary>记录组合事件、连接轮次和源描述，等待源注册完成后接收句柄。</summary>
            public Connection(OrEvent owner, ConnectionRound round, Source source)
            {
                _owner = owner;
                _round = round;
                Source = source;
            }

            /// <summary>仅当连接、源描述和轮次均存活时同步转发到组合监听，回调异常直接向源传播。</summary>
            public void Notify()
            {
                // source 的旧快照不能转发到重连后的新轮次；普通 listener 取消不截断 channel 快照。
                if (_isActive && Source.IsActive && _round.IsActive && ReferenceEquals(_owner._round, _round) && !_owner._isDisposed)
                {
                    _owner._listeners.Trigger();
                }
            }

            /// <summary>接收源注册返回的句柄；若同步回调已经终结连接，则立即取消这个迟到句柄。</summary>
            public void Attach(IUnregister token)
            {
                _token = token ?? EmptyUnregister.Instance;
                _owner.UnregisterList.Add(this);
                // Register 可同步通知并重入关闭；迟到句柄只取消原来的连接。
                if (!_isActive || !Source.IsActive || !_round.IsActive || !ReferenceEquals(_owner._round, _round) || _owner._isDisposed)
                {
                    Unregister();
                }
            }

            /// <summary>先停止转发再尝试取消底层句柄，成功后解除持有，失败时保留责任供后续清理。</summary>
            public void Unregister()
            {
                _isActive = false;
                if (_isCanceling || _token == null)
                {
                    return;
                }

                if (_owner.UnregisterList.Contains(this))
                {
                    _owner.ReleaseConnections(new List<IUnregister> { this });
                    return;
                }
                _isCanceling = true;
                try
                {
                    _token.Unregister();
                    _token = null;
                    _owner.UnregisterList.Remove(this);
                    _round.Connections.Remove(this);
                }
                finally
                {
                    _isCanceling = false;
                }
            }
        }

        /// <summary>
        /// 追加一个 source 事件，任一 source 触发都会调用本事件的监听回调。
        /// </summary>
        /// <param name="source">参与组合的事件。</param>
        /// <returns>自身，便于链式组合。</returns>
        /// <exception cref="ArgumentNullException">源事件为 null。</exception>
        /// <exception cref="ObjectDisposedException">组合事件已关闭。</exception>
        /// <exception cref="AggregateException">连接源失败且回滚也失败。</exception>
        public OrEvent Or(IEventSource source)
        {
            ThrowIfDisposed();
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            var descriptor = new Source(source);
            _sources.Add(descriptor);
            if (_round != null)
            {
                try
                {
                    ConnectSource(descriptor, _round);
                }
                catch (Exception error)
                {
                    descriptor.IsActive = false;
                    _sources.Remove(descriptor);
                    // 同步通知可能已经重连；失败追加的描述在所有轮次中都需撤销，不能误撤其他描述。
                    var connections = new List<IUnregister>();
                    foreach (var token in UnregisterList)
                    {
                        if (token is Connection connection && connection.IsActive && ReferenceEquals(connection.Source, descriptor))
                        {
                            connections.Add(connection);
                        }
                    }

                    try
                    {
                        ReleaseConnections(connections);
                    }
                    catch (Exception cleanupError)
                    {
                        throw new AggregateException(error, cleanupError);
                    }
                    throw;
                }
            }
            return this;
        }

        /// <summary>
        /// 注册事件监听，返回用于注销本次注册的句柄。
        /// </summary>
        /// <param name="eventAction">事件监听回调，为 null 时忽略。</param>
        /// <returns>只注销本次监听的句柄。空回调返回空句柄，不连接源。</returns>
        /// <exception cref="ObjectDisposedException">组合事件已关闭。</exception>
        /// <exception cref="AggregateException">建立首轮连接失败且回滚也失败。</exception>
        public IUnregister Register(Action eventAction)
        {
            return Register(eventAction, false);
        }

        /// <summary>在进入回调前注销的一次性监听。源同步通知时，返回前可能已经执行完毕。</summary>
        /// <inheritdoc cref="Register(Action)"/>
        public IUnregister RegisterOnce(Action eventAction) => Register(eventAction, true);

        /// <summary>加入监听并在需要时建立首轮源连接，首次连接失败时回滚同轮的全部临时注册。</summary>
        private IUnregister Register(Action callback, bool once)
        {
            ThrowIfDisposed();
            var token = once ? _listeners.RegisterOnce(callback) : _listeners.Register(callback);
            if (callback == null)
            {
                return token;
            }

            var pending = _round;
            if (pending != null)
            {
                // 连接尚未完成期间的注册是同一轮的临时责任；失败时必须一并回滚。
                if (pending.IsConnecting)
                {
                    pending.Provisional.Add(token);
                }

                return token;
            }
            if (!HasListener)
            {
                return token;
            }

            var round = new ConnectionRound { IsConnecting = true };
            round.Provisional.Add(token);
            _round = round;
            try
            {
                foreach (var source in _sources.ToArray())
                {
                    if (!round.IsActive || !ReferenceEquals(_round, round))
                    {
                        break;
                    }

                    ConnectSource(source, round);
                }
                // 连接成功：临时责任转为正式监听，本轮后续注册不再属于回滚范围。
                round.IsConnecting = false;
                round.Provisional.Clear();
                return token;
            }
            catch (Exception error)
            {
                var errors = new List<Exception> { error };
                round.IsActive = false;
                round.IsConnecting = false;
                if (ReferenceEquals(_round, round))
                {
                    _round = null;
                }
                // 同一未完成连接轮的临时注册整体回滚；明确断连后新建的轮次不在其中。
                foreach (var provisional in round.Provisional)
                {
                    try
                    {
                        provisional.Unregister();
                    }
                    catch (Exception cleanupError)
                    {
                        errors.Add(cleanupError);
                    }
                }
                round.Provisional.Clear();
                try
                {
                    Disconnect(round);
                }
                catch (Exception cleanupError)
                {
                    errors.Add(cleanupError);
                }
                SubscriptionCleanup.ThrowErrors(errors);
                throw;
            }
        }

        /// <summary>为指定轮次连接一个源，兼顾 Register 同步通知、注册失败和迟到句柄的收尾。</summary>
        private void ConnectSource(Source source, ConnectionRound round)
        {
            if (!source.IsActive)
            {
                return;
            }

            var connection = new Connection(this, round, source);
            round.Connections.Add(connection);
            IUnregister token;
            try
            {
                token = source.Event.Register(connection.Notify);
            }
            catch
            {
                connection.Unregister();
                round.Connections.Remove(connection);
                throw;
            }
            try
            {
                connection.Attach(token);
            }
            catch
            {
                // 迟到 token 的取消已经尝试过；责任留在公共清理列表，不在回滚中隐式重试。
                round.Connections.Remove(connection);
                throw;
            }
        }

        /// <summary>先终结指定轮次的转发身份，再分离并释放该轮源连接，不触碰重入建立的新轮。</summary>
        private void Disconnect(ConnectionRound round)
        {
            round.IsActive = false;
            if (ReferenceEquals(_round, round))
            {
                _round = null;
            }

            var connections = new List<IUnregister>(round.Connections);
            round.Connections.Clear();
            ReleaseConnections(connections);
        }

        /// <summary>分离本轮取消责任并逐项尝试，将失败连接归还公共清理列表以便显式重试。</summary>
        private void ReleaseConnections(List<IUnregister> connections)
        {
            // 同一责任只归还一次；整轮尝试期间不暴露给重入 Dispose，避免隐式重试或丢失。
            foreach (var connection in connections)
            {
                UnregisterList.Remove(connection);
            }

            try
            {
                SubscriptionCleanup.ReleaseAll(connections, connection => connection.Unregister());
            }
            finally
            {
                foreach (var failed in connections)
                {
                    if (!UnregisterList.Contains(failed))
                    {
                        UnregisterList.Add(failed);
                    }
                }
            }
        }

        /// <summary>拒绝在永久关闭后追加源或建立新监听。</summary>
        private void ThrowIfDisposed()
        {
            if (_isDisposed)
            {
                throw new ObjectDisposedException(nameof(OrEvent));
            }
        }

        /// <summary>
        /// 先同步调用一次回调，成功后才注册监听；首次调用抛异常时不留下本次订阅。
        /// </summary>
        /// <inheritdoc cref="Register(Action)"/>
        public IUnregister RegisterWithACall(Action eventAction)
        {
            ThrowIfDisposed();
            eventAction?.Invoke();
            return Register(eventAction);
        }

        /// <summary>
        /// 移除最后一个匹配的普通委托子序列；只有监听数归零才断开当前 source 连接，Once 须用句柄取消。
        /// </summary>
        /// <param name="eventAction">要注销的监听回调。</param>
        public void Unregister(Action eventAction)
        {
            _listeners.Unregister(eventAction);
        }

        /// <summary>清空监听并断开 source；已开始的普通监听快照保持。</summary>
        /// <exception cref="ObjectDisposedException">组合事件已关闭。</exception>
        public void ClearListeners() => _listeners.ClearListeners();

        /// <summary>
        /// 永久关闭组合事件，停止当前分发并尝试断开全部事件源。可再次调用以重试断开失败的订阅。
        /// </summary>
        /// <exception cref="AggregateException">多个源取消失败。仅一项失败时抛出原异常。</exception>
        public void Dispose()
        {
            if (!_isDisposed)
            {
                _isDisposed = true;
                if (_round != null)
                {
                    _round.IsActive = false;
                }

                _round = null;
                _sources.Clear();
                _listeners.Dispose();
            }
            SubscriptionCleanup.ReleaseAll(UnregisterList, token => token?.Unregister());
        }
    }

    /// <summary>
    /// OrEvent 的扩展入口。
    /// </summary>
    public static class OrEventExtensions
    {
        /// <summary>
        /// 组合两个事件，任一触发都会调用返回的 OrEvent 的监听回调。
        /// </summary>
        /// <param name="self">第一个事件。</param>
        /// <param name="e">第二个事件。</param>
        /// <returns>由调用方管理的新组合事件。首次添加监听时才连接两个源，用完后调用 Dispose。</returns>
        /// <exception cref="ArgumentNullException">任一源事件为 null。</exception>
        public static OrEvent Or(this IEventSource self, IEventSource e)
        {
            return new OrEvent().Or(self).Or(e);
        }
    }
}
