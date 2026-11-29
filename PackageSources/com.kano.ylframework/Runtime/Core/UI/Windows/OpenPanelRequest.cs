using System;
using UnityEngine;

namespace YLFramework.Core
{
    /// <summary>一次异步面板打开的独立状态。</summary>
    public enum PanelOpenStatus
    {
        /// <summary>等待资源、仲裁或提交。</summary>
        Pending,
        /// <summary>本次输入已提交展示并交付。</summary>
        Succeeded,
        /// <summary>同范围更新的请求已经展示，本次输入未展示。</summary>
        Superseded,
        /// <summary>调用方在业务打开前取消了本次请求。</summary>
        Canceled,
        /// <summary>执行宿主、会话、根或资源已失效。</summary>
        Invalidated,
        /// <summary>打开处理或清理失败。</summary>
        Failed
    }

    /// <summary>独立 Panel 消费者的结果。进度转发真实资源解析，终态进度为 1 不等于成功，必须检查 Status。</summary>
    public sealed class OpenPanelRequest<T> : YLFramework.Async.CustomAsyncOperation<OpenPanelRequest<T>> where T : PanelBase
    {
        /// <summary>本次成功交付的引用；不延长 Session 寿命，关闭或复用后不会撤回已完成的终态。</summary>
        public T Panel
        {
            get; private set;
        }
        /// <summary>独立消费者终态，不能由进度或面板引用推断。</summary>
        public PanelOpenStatus Status
        {
            get; private set;
        }
        /// <summary>本次成功展示的句柄。后续重开或关闭会使它失效。</summary>
        public PanelHandle Handle
        {
            get; private set;
        }
        /// <summary>原始失败原因；清理错误附在既有 Core CleanupException Data 中。</summary>
        public Exception Exception
        {
            get; private set;
        }
        private PanelManager.PanelOperation _operation;
        /// <summary>连接本消费者的进度与终态，不另行启动资源生产。</summary>
        internal OpenPanelRequest(PanelManager.PanelOperation operation)
        {
            this._operation = operation;
            operation.ProgressChanged = value => Progress = value;
            operation.Completed = Complete;
        }
        /// <summary>在接受请求的线程取消本消费者；提交、失败收尾或终态后不再接受主动取消。</summary>
        public override void Abort() => _operation?.Abort();
        /// <summary>先固定独立终态并断开操作引用，再通知异步观察者；观察者异常只记录到日志。</summary>
        private void Complete(PanelBase result, PanelHandle handle, Exception error, PanelOpenStatus status)
        {
            Panel = (T)result;
            Handle = handle;
            Status = status;
            Exception = error;
            _operation = null;
            string message;
            try
            {
                message = error?.ToString();
            }
            catch (Exception formattingError)
            {
                StartUpModuleRequest.AttachCleanupError(error, formattingError);
                message = error.GetType().FullName;
            }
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
