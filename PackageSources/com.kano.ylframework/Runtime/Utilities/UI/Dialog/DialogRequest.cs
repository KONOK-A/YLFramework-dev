using System;
using System.Threading.Tasks;
using UnityEngine;
using YLFramework.Core;

namespace YLFramework.UI
{
    /// <summary>本次对话框的等待状态或最终结果。只有 Confirmed 表示用户确认。</summary>
    public enum DialogResult
    {
        /// <summary>正在开窗、等待选择或执行主动关闭。</summary>
        Pending,
        /// <summary>用户确认且关闭成功。</summary>
        Confirmed,
        /// <summary>用户在确认框中选择取消且关闭成功。</summary>
        Canceled,
        /// <summary>展示后未作答便关闭，包括消息框收到导航取消事件。</summary>
        Dismissed,
        /// <summary>开窗请求报告失效，或移除时所属模块正在退出。</summary>
        Invalidated,
        /// <summary>提交展示前取消了异步打开。用户没有作答。</summary>
        OpenCanceled,
        /// <summary>打开失败或主动关闭抛错。原始原因见 <see cref="DialogRequest.Exception"/>。</summary>
        Failed
    }

    /// <summary>由 <see cref="DialogPanel"/> 返回的单次请求。在 Unity 主线程等待和操作。</summary>
    /// <remarks>
    /// 协程、Task 和回调共享一个结果。等待结束后检查 <see cref="Result"/>。
    /// 请求不拥有模块或图标，业务退出前由模块关闭窗口。外部关闭的异常由发起关闭的一方处理。
    /// </remarks>
    public sealed class DialogRequest : CustomYieldInstruction
    {
        // 移除时立即固定结果，但不能在 View 解绑和归还期间同步恢复业务代码。
        private readonly TaskCompletionSource<DialogRequest> _completion =
            new TaskCompletionSource<DialogRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        private OpenPanelRequest<DialogPanel> _opening;
        private bool _isAnswering;
        private bool _hasOpened;

        internal DialogRequest()
        {
        }

        /// <summary>本次展示的句柄。打开前及结束后无效，外部可调用 <see cref="PanelHandle.TryClose"/> 结束展示。</summary>
        public PanelHandle Handle
        {
            get; private set;
        }

        /// <summary>初始值为 <see cref="DialogResult.Pending"/>。一旦结束，复用窗口不影响这个结果。</summary>
        public DialogResult Result
        {
            get; private set;
        }

        /// <summary>打开失败、开窗取消、开窗失效或主动关闭失败的原因。正常结果和模块移除已展示窗口时为 null。</summary>
        public Exception Exception
        {
            get; private set;
        }

        /// <summary>是否已经结束。失败、取消和失效也会结束等待。</summary>
        public bool IsDone => Result != DialogResult.Pending;

        /// <summary>供 Unity 协程等待本次结果。结束时不自动抛出请求异常。</summary>
        public override bool keepWaiting => !IsDone;

        /// <summary>取得可重复等待的任务。失败和取消也通过请求结果交付，不使任务抛错。</summary>
        /// <returns>完成后返回本请求的同一个 Task。</returns>
        public Task<DialogRequest> AsTask() => _completion.Task;

        /// <summary>在 Unity 主线程登记一次完成通知。即便请求已结束也异步通知，可在回调里打开下一项。</summary>
        /// <param name="callback">接收本请求的非空回调。异常记入 Unity 日志，不影响其他等待者。</param>
        /// <remarks>每次登记各通知一次，无需注销。继续业务前检查所属窗口和数据是否仍有效。</remarks>
        /// <exception cref="ArgumentNullException">回调为空。</exception>
        public void AddCompleteEvent(Action<DialogRequest> callback)
        {
            if (callback == null)
            {
                throw new ArgumentNullException(nameof(callback));
            }

            AsTask().GetAwaiter().OnCompleted(() =>
            {
                try
                {
                    callback(this);
                }
                catch (Exception error)
                {
                    Debug.LogException(error);
                }
            });
        }

        /// <summary>尝试取消仍在等待的异步开窗。开始提交后无效，已展示时用 <see cref="Handle"/> 关闭。</summary>
        /// <exception cref="InvalidOperationException">在接受开窗请求的线程以外取消尚未结束的开窗。</exception>
        public void Abort() => _opening?.Abort();

        internal void Observe(OpenPanelRequest<DialogPanel> opening)
        {
            _opening = opening;
            opening.AddCompleteEvent(Opened);
        }

        private void Opened(OpenPanelRequest<DialogPanel> opening)
        {
            _opening = null;
            if (opening.Status == PanelOpenStatus.Succeeded)
            {
                Commit();
                return;
            }

            var result = opening.Status switch
            {
                PanelOpenStatus.Invalidated => DialogResult.Invalidated,
                PanelOpenStatus.Canceled => DialogResult.OpenCanceled,
                _ => DialogResult.Failed
            };
            var error = opening.Exception ?? new InvalidOperationException($"Dialog 开窗未交付，状态为 {opening.Status}。");
            // 来源租约可能在展示提交后、交付前释放失败。只撤销 OnOpen 捕获且仍有效的这次展示。
            if (Handle.IsValid)
            {
                try
                {
                    Handle.TryClose();
                }
                catch (Exception cleanup)
                {
                    RequestErrors.AttachCleanupError(error, cleanup);
                }
            }
            Finish(result, error);
        }

        internal void Prepare(PanelHandle handle) => Handle = handle;

        internal void Commit()
        {
            _hasOpened = true;
            if (!Handle.IsValid)
            {
                Finish(DialogResult.Dismissed);
            }
        }

        internal void Removed(bool isModuleClosing)
        {
            // 初始化回滚由开窗入口报告。主动关闭必须等 TryClose 返回才能判断是否成功。
            if (_hasOpened && !_isAnswering)
            {
                Finish(isModuleClosing ? DialogResult.Invalidated : DialogResult.Dismissed);
            }
        }

        internal void Answer(DialogResult choice)
        {
            if (!_hasOpened || _isAnswering || !Handle.IsValid)
            {
                return;
            }

            _isAnswering = true;
            try
            {
                if (Handle.TryClose())
                {
                    Finish(choice);
                }
                else if (!Handle.IsValid)
                {
                    Finish(DialogResult.Dismissed);
                }
            }
            catch (Exception error)
            {
                Finish(DialogResult.Failed, error);
            }
            finally
            {
                _isAnswering = false;
            }
        }

        private void Finish(DialogResult result, Exception error = null)
        {
            if (IsDone)
            {
                return;
            }

            Result = result;
            Exception = error;
            Handle = default;
            _completion.SetResult(this);
        }
    }
}
