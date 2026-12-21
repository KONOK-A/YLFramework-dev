using System;
using System.Collections.Generic;
using UnityEngine;
using YLFramework.Singletons;

namespace YLFramework.Events
{
    /// <summary>按类型各保存一个事件实例。用实例方法隔离各子系统，用静态方法访问全局集合。</summary>
    /// <remarks>
    /// 集合通过无参构造函数创建事件。仍在集合中时只借用实例，不应将它归池或永久关闭。
    /// 切换 Play 会话时，全局集合会结束标准通道的旧分发并清除监听和映射。独立集合由创建方清理。
    /// </remarks>
    public class EasyEvents
    {
        private static readonly EasyEvents _globalEasyEvents = new();

        /// <summary>为全局事件集合登记 Play 会话重置入口。</summary>
        static EasyEvents()
        {
            // 禁用域重载时全局容器仍在。只清理上轮事件，不能把用 new 创建的事件归入对象池。
            SingletonSessionState.RegisterSessionReset(ClearGlobalEvents);
        }

        /// <summary>
        /// 获取全局集合中已注册的事件；类型未注册时返回 default。
        /// </summary>
        /// <typeparam name="T">注册时使用的事件类型，按类型精确查找。</typeparam>
        /// <returns>已注册的全局事件，尚未注册时为该类型的默认值。</returns>
        public static T Get<T>() where T : IEasyEvent, new()
        {
            return _globalEasyEvents.GetEvent<T>();
        }

        /// <summary>
        /// 向全局集合注册一个事件类型；同一类型重复注册会被忽略。
        /// </summary>
        /// <typeparam name="T">缺少登记时由全局集合调用无参构造函数创建的事件类型。</typeparam>
        public static void Register<T>() where T : IEasyEvent, new()
        {
            _globalEasyEvents.AddEvent<T>();
        }

        /// <summary>结束全局标准事件的旧代次并清理映射，将清理异常记录到日志而不阻断其他会话重置。</summary>
        private static void ClearGlobalEvents()
        {
            try
            {
                _globalEasyEvents.ClearListeners(resetOwners: true);
            }
            catch (Exception error)
            {
                // 自定义事件清理失败不能阻断其他 Singleton/Pool 的会话重置。
                Debug.LogException(error);
            }
        }

        private readonly Dictionary<Type, IEasyEvent> _eventsByType = new();

        /// <summary>
        /// 添加一个事件实例；同一类型已存在时忽略本次添加（不抛异常）。
        /// </summary>
        /// <typeparam name="T">由当前集合按需构造并登记的事件类型。</typeparam>
        public void AddEvent<T>() where T : IEasyEvent, new()
        {
            var eventType = typeof(T);
            if (!_eventsByType.ContainsKey(eventType))
            {
                _eventsByType.Add(eventType, new T());
            }
        }

        /// <summary>
        /// 获取已注册的事件实例；类型不存在时返回 default。
        /// </summary>
        /// <typeparam name="T">在当前集合中按原注册类型查找的事件。</typeparam>
        /// <returns>本集合保存的事件，缺少映射时为该类型的默认值。</returns>
        public T GetEvent<T>() where T : IEasyEvent, new()
        {
            return _eventsByType.TryGetValue(typeof(T), out var e) ? (T)e : default;
        }

        /// <summary>
        /// 获取已注册的事件实例，不存在时创建并保存。
        /// </summary>
        /// <typeparam name="T">要借用的事件类型，缺失时调用无参构造函数。</typeparam>
        /// <returns>已有事件或本次新建并登记的事件。</returns>
        public T GetOrAddEvent<T>() where T : IEasyEvent, new()
        {
            var eventType = typeof(T);
            if (_eventsByType.TryGetValue(eventType, out var e))
            {
                return (T)e;
            }

            var instance = new T();
            _eventsByType.Add(eventType, instance);
            return instance;
        }

        /// <summary>
        /// 移除指定类型的事件映射，不注销其监听或回收实例；持有该事件的调用方仍可继续使用它。
        /// </summary>
        /// <typeparam name="T">要从当前集合中移除的注册类型。</typeparam>
        /// <returns>存在并被移除时返回 true。</returns>
        public bool Remove<T>() where T : IEasyEvent, new()
        {
            return _eventsByType.Remove(typeof(T));
        }

        /// <summary>
        /// 清空所有类型映射。只解除引用，不回收事件实例（事件生命周期由创建方管理）。
        /// </summary>
        public void Clear()
        {
            _eventsByType.Clear();
        }

        /// <summary>
        /// 清除现有映射并逐项注销监听。实例不会回池，已开始的普通通知仍可继续。
        /// 全部尝试后报告清理异常，重入新增的映射保留。
        /// </summary>
        /// <exception cref="AggregateException">多项清理失败。仅一项失败时直接抛出原异常。</exception>
        public void ClearListeners()
        {
            ClearListeners(resetOwners: false);
        }

        /// <summary>先摘除本轮映射再逐事件清理，按需结束标准通道代次，并在全部尝试后统一报告异常。</summary>
        private void ClearListeners(bool resetOwners)
        {
            var events = new List<IEasyEvent>(_eventsByType.Values);
            _eventsByType.Clear();
            List<Exception> errors = null;
            foreach (var e in events)
            {
                if (resetOwners && e is EventChannelBase channel)
                {
                    try
                    {
                        channel.ResetOwner();
                    }
                    catch (Exception error)
                    {
                        (errors ??= new List<Exception>()).Add(error);
                    }
                }
                try
                {
                    // 自定义事件可能重实现接口并持有额外责任，不能被标准 channel 的重置替代。
                    e.UnregisterAll();
                }
                catch (Exception error)
                {
                    (errors ??= new List<Exception>()).Add(error);
                }
            }
            SubscriptionCleanup.ThrowErrors(errors);
        }
    }
}
