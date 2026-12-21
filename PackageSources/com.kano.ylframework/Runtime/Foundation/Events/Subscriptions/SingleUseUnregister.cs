using System;

namespace YLFramework.Events
{
    /// <summary>
    /// 只执行一次的注销句柄。先清空回调引用再执行，因此重入或抛错后都不会重复执行。
    /// <see cref="Dispose"/> 与 <see cref="Unregister"/> 使用同一回调。
    /// </summary>
    public class SingleUseUnregister : IUnregister, IDisposable
    {
        private CallbackState _state;

        /// <summary>
        /// 创建一次性注销句柄。
        /// </summary>
        /// <param name="callback">注销时执行的回调，可为 null。</param>
        public SingleUseUnregister(Action callback)
        {
            _state = new CallbackState(callback, CallbackReleaseMode.BeforeInvoke);
        }

        /// <summary>先清空回调再执行。即使调用失败，后续注销也不会重试。</summary>
        public void Unregister() => _state.Unregister();

        /// <summary>执行一次性注销，与 <see cref="Unregister"/> 共用同一回调。</summary>
        public void Dispose() => Unregister();
    }
}
