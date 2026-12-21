using System;
using System.Collections.Generic;

namespace YLFramework.Events
{
    /// <summary>
    /// 事件注销句柄：调用 <see cref="Unregister"/> 注销对应的注册。
    /// 约定实现应尽量幂等，重复调用不产生副作用。
    /// </summary>
    public interface IUnregister
    {
        /// <summary>
        /// 解除对应的订阅。通常可重复调用，采用严格模式的 <see cref="CallbackUnregister"/> 在成功后不可再次调用。
        /// </summary>
        void Unregister();
    }

    /// <summary>
    /// 持有多个注销句柄的集合，可通过 RegisterListExtension 统一注销。
    /// </summary>
    public interface IUnregisterList
    {
        /// <summary>
        /// 当前持有的注销句柄列表。
        /// </summary>
        List<IUnregister> UnregisterList
        {
            get;
        }
    }

    /// <summary>
    /// 基于委托的自定义注销句柄；成功后清空回调，同实例重入为空操作，失败后可重试。
    /// </summary>
    public class CustomUnregister : IUnregister
    {
        private CallbackState _state;

        /// <summary>
        /// 使用自定义注销回调创建句柄。
        /// </summary>
        /// <param name="onUnregister">注销时执行的回调。传入 null 时注销为空操作。</param>
        public CustomUnregister(Action onUnregister)
        {
            _state = new CallbackState(onUnregister, CallbackReleaseMode.AfterSuccess);
        }

        /// <summary>
        /// 执行自定义注销回调；成功后重复调用为空操作，失败保留回调供重试。
        /// </summary>
        public void Unregister() => _state.Unregister();
    }
}
