using UnityEngine;

namespace YLFramework.Timing
{
    /// <summary>在 Unity 主线程用协程等待本次计时结束。停止等待不会取消计时任务。</summary>
    /// <remarks>通过 <see cref="TimerHandle.WaitForTermination"/> 创建。首次观察到终态后保存结果并解除任务引用，只有 Completed 表示正常完成。
    /// 若复用计时器在观察前已重启，等待器会读到 Invalidated，既无法还原旧结果，也不会转而等待新任务。</remarks>
    public sealed class TimerWait : CustomYieldInstruction
    {
        private TimerHandle _handle;
        private TimerState _status;
        private bool _isFinished;

        /// <summary>捕获精确句柄并立即观察一次，使已经结束的任务直接保存终态快照。</summary>
        internal TimerWait(TimerHandle handle)
        {
            _handle = handle;
            Observe();
        }

        /// <summary>首次观察到终态前返回任务当前状态，此后固定返回观察到的终态。</summary>
        public TimerState Status
        {
            get
            {
                Observe();
                return _status;
            }
        }
        /// <summary>是否已观察到终态；末轮 Executing 仍为 false。</summary>
        public bool IsFinished
        {
            get
            {
                Observe();
                return _isFinished;
            }
        }
        /// <summary>仅正常 Completed 为 true；取消、故障、失效均为 false。</summary>
        public bool IsCompleted => Status == TimerState.Completed;
        /// <summary>供 Unity 协程判断是否仍需等待。查询不会推进或取消任务，也不重新抛出任务异常。</summary>
        public override bool keepWaiting => !IsFinished;

        /// <summary>更新捕获代次的观察状态，首次进入终态后固定结果并释放对任务存储的引用。</summary>
        private void Observe()
        {
            if (_isFinished)
            {
                return;
            }

            _status = _handle.Status;
            _isFinished = _status == TimerState.Completed || _status == TimerState.Cancelled ||
                _status == TimerState.Faulted || _status == TimerState.Invalidated;
            if (_isFinished)
            {
                _handle = default;
            }
        }
    }
}
