using System;
using UnityEngine;

namespace YLFramework.Core
{
    /// <summary>一次异步面板打开的独立状态。</summary>
    public enum PanelOpenStatus
    {
        /// <summary>正在等待资源、决定采用哪个请求或提交展示。</summary>
        Pending,
        /// <summary>本次输入已提交展示并交付。</summary>
        Succeeded,
        /// <summary>同一范围内较新的请求已展示，本次请求被取代。</summary>
        Superseded,
        /// <summary>调用方在业务打开前取消了本次请求。</summary>
        Canceled,
        /// <summary>执行宿主、会话、根或资源已失效。</summary>
        Invalidated,
        /// <summary>打开处理或清理失败。</summary>
        Failed
    }

    /// <summary>跟踪本次异步开窗。进度达到 1 时也可能失败或取消，应通过 <see cref="Status"/> 判断结果。</summary>
    /// <typeparam name="T">本次请求期望交付的根窗口类型。</typeparam>
    /// <remarks>由 Module.OpenPanelAsync 返回。等待时可独立取消，较早的 Single 请求也可能被取代。</remarks>
    public sealed class OpenPanelRequest<T> : YLFramework.Async.CustomAsyncOperation<OpenPanelRequest<T>> where T : PanelBase
    {
        /// <summary>成功打开的窗口引用。持有它不会延长展示时间，窗口关闭或复用后请用 Handle 判断原展示是否有效。</summary>
        public T Panel
        {
            get; private set;
        }
        /// <summary>本次开窗的状态，可区分等待、成功、被取代、取消、失效和失败。</summary>
        public PanelOpenStatus Status
        {
            get; private set;
        }
        /// <summary>本次成功展示的句柄。后续重开或关闭会使它失效。</summary>
        public PanelHandle Handle
        {
            get; private set;
        }
        /// <summary>失败、取消或失效的原因。被取代时可以为 null，须结合 Status 判断。</summary>
        public Exception Exception
        {
            get; private set;
        }
        private PanelManager.PanelOperation _operation;
        /// <summary>转发已有开窗操作的资源进度和结果，避免再次发起加载。</summary>
        internal OpenPanelRequest(PanelManager.PanelOperation operation)
        {
            this._operation = operation;
            operation.ProgressChanged = value => Progress = value;
            operation.Completed = Complete;
        }
        /// <summary>在受理请求的线程取消本次等待。已经开始提交展示、处理失败或已结束时无法取消。</summary>
        /// <exception cref="InvalidOperationException">请求仍关联打开操作，且未在接受请求的线程上调用。</exception>
        public void Abort() => _operation?.Abort();
        /// <summary>先固定独立终态并断开操作引用，再通知异步观察者；观察者异常只记录到日志。</summary>
        private void Complete(PanelBase result, PanelHandle handle, Exception error, PanelOpenStatus status)
        {
            Panel = (T)result;
            Handle = handle;
            Status = status;
            Exception = error;
            _operation = null;
            string message = FormatFailure(error, out var formattingError);
            RequestErrors.AttachCleanupError(error, formattingError);
            try
            {
                base.Complete(message);
            }
            catch (Exception notificationError)
            {
                Debug.LogException(notificationError);
            }
        }
    }
}
