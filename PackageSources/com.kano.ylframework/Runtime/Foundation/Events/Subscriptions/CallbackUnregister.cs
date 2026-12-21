using System;

namespace YLFramework.Events
{
    /// <summary>
    /// 回调句柄释放回调的时机，决定注销时回调的调用与清空顺序。
    /// </summary>
    public enum CallbackReleaseMode
    {
        /// <summary>
        /// 严格在回调成功返回后清空：回调为 null 时调用会抛出 NullReferenceException，
        /// 回调抛异常时句柄不清空、可重试。
        /// </summary>
        StrictAfterSuccess,

        /// <summary>
        /// 回调成功调用后清空：回调为 null 时为空操作；回调抛异常时句柄不清空、可重试。
        /// </summary>
        AfterSuccess,

        /// <summary>
        /// 调用回调前先清空句柄：回调抛异常或重入调用都不会再次执行回调（SingleUseUnregister 使用的模式）。
        /// </summary>
        BeforeInvoke
    }

    /// <summary>
    /// 用回调执行注销操作。每次构造互相独立，复制引用或转为接口后仍共享原句柄的释放状态。
    /// </summary>
    public sealed class CallbackUnregister : IUnregister
    {
        private CallbackState _state;

        /// <summary>保留无参构造的严格空回调语义。default(CallbackUnregister) 为 null。</summary>
        public CallbackUnregister() : this(null, CallbackReleaseMode.StrictAfterSuccess)
        {
        }

        /// <summary>
        /// 将注销动作和释放策略绑定到一个独立句柄。
        /// </summary>
        /// <param name="callback">注销时执行的回调，可为 null（是否允许取决于 <paramref name="mode"/>）。</param>
        /// <param name="mode">回调释放时机，默认 AfterSuccess。</param>
        public CallbackUnregister(Action callback, CallbackReleaseMode mode = CallbackReleaseMode.AfterSuccess)
        {
            _state = new CallbackState(callback, mode);
        }

        /// <summary>
        /// 按释放时机调用并清空回调。执行中重入为空操作。
        /// StrictAfterSuccess 对已清空的句柄会抛出 NullReferenceException，其余模式为空操作。
        /// </summary>
        /// <exception cref="NullReferenceException">严格模式下回调为 null，或已成功注销后再次调用。</exception>
        public void Unregister() => _state.Unregister();
    }

    /// <summary>各引用句柄内嵌的可变释放状态，仅通过所属句柄操作，避免额外分配或复制。</summary>
    internal struct CallbackState
    {
        private Action _callback;
        private readonly CallbackReleaseMode _mode;
        private bool _isExecuting;

        internal CallbackState(Action callback, CallbackReleaseMode mode)
        {
            _callback = callback;
            _mode = mode;
            _isExecuting = false;
        }

        internal void Unregister()
        {
            if (_isExecuting)
            {
                return;
            }

            _isExecuting = true;
            try
            {
                var callback = _callback;
                if (_mode == CallbackReleaseMode.BeforeInvoke)
                {
                    _callback = null;
                }

                if (_mode == CallbackReleaseMode.StrictAfterSuccess)
                {
                    callback.Invoke();
                }
                else
                {
                    callback?.Invoke();
                }

                _callback = null;
            }
            finally
            {
                _isExecuting = false;
            }
        }
    }
}
