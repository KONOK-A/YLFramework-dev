using System;

namespace YLFramework.Events
{
    /// <summary>只关心事件发生时使用的无参订阅入口。观察带参数事件时忽略全部参数。</summary>
    /// <remarks>通过本接口观察带参 EventChannel 时，整个无参委托只算一个监听者。
    /// 若多播委托中某个目标抛错，即使通道继续通知其他监听者，也会跳过该委托内余下的目标。</remarks>
    public interface IEventSource
    {
        /// <summary>添加一个观察者，退出时请用返回的句柄注销本次订阅。</summary>
        /// <param name="callback">每次收到通知时调用。传入 null 不添加监听。</param>
        /// <returns>只取消本次注册的句柄。空回调也返回可安全注销的句柄。</returns>
        IUnregister Register(Action callback);
    }

    /// <summary>空注册共用的无状态句柄，允许调用方统一执行取消。</summary>
    internal sealed class EmptyUnregister : IUnregister
    {
        /// <summary>供空回调注册复用的唯一实例。</summary>
        internal static readonly EmptyUnregister Instance = new();
        /// <summary>限制外部构造，所有空注册共享同一无状态实例。</summary>
        private EmptyUnregister()
        {
        }
        /// <inheritdoc />
        public void Unregister()
        {
        }
    }
}
