using YLFramework.Timing.Internal;

namespace YLFramework.Timing
{
    /// <summary>
    /// 在主线程观察和控制一次计时任务。默认句柄和复用前的旧句柄显示 Invalidated，控制请求无效。
    /// 普通任务结束后保留终态和执行次数，释放回调与调度器引用。
    /// </summary>
    public readonly struct TimerHandle
    {
        private readonly TimerRun _run;
        private readonly ulong _generation;

        /// <summary>同时捕获任务存储与当前代次，防止旧句柄控制复用后的新任务。</summary>
        internal TimerHandle(TimerRun run)
        {
            _run = run;
            _generation = run.Generation;
        }
        private bool IsCurrent => _run != null && _run.Generation == _generation;
        internal TimerRun Run => IsCurrent ? _run : null;

        /// <summary>本次任务的状态。末轮回调期间仍为 Executing，尚未进入终态。</summary>
        public TimerState Status => IsCurrent ? _run.State : TimerState.Invalidated;
        /// <summary>调度器是否仍在管理本次任务。暂停和非末轮回调期间为 true，进入末轮回调前已为 false。</summary>
        public bool IsActive
        {
            get
            {
                if (!IsCurrent)
                {
                    return false;
                }

                _run.Owner?.Refresh();
                return IsCurrent && _run.Owner != null;
            }
        }
        /// <summary>任务是否已结束。末轮回调中 IsActive 已为 false，此时任务仍未结束。</summary>
        public bool IsFinished => Status == TimerState.Completed || Status == TimerState.Cancelled ||
            Status == TimerState.Faulted || Status == TimerState.Invalidated;
        /// <summary>已到期的轮数，从零开始，在调用回调前递增。未设置回调时也计数，失效的旧句柄返回零。</summary>
        public long ExecutionCount => IsCurrent ? _run.ExecutionCount : 0;
        /// <summary>按当前时钟计算的剩余秒数，手动调度器使用最近的输入。暂停时保持不变，帧任务、执行中或已结束时为零。</summary>
        public double RemainingSeconds => IsActive ? _run.Owner.RemainingSeconds(_run) : 0;
        /// <summary>帧任务剩余的渲染帧数。秒任务、执行中或已结束的任务返回零。</summary>
        public long RemainingFrames => IsActive ? _run.Owner.RemainingFrames(_run) : 0;
        /// <summary>先取消任务并清除引用，再通知调用方。手动调度器会传播通知异常，默认调度器将其记入日志。</summary>
        /// <returns>本次取消成功返回 true。句柄已失效、进入末轮回调或任务已结束时返回 false。</returns>
        public bool Cancel() => IsActive && _run.Owner.Cancel(_run, _generation);
        /// <summary>冻结剩余量；非末轮回调内冻结完整下一周期。重复暂停返回 true。</summary>
        /// <returns>已暂停或已请求在回调结束后暂停时返回 true，失去控制权时返回 false。</returns>
        public bool Pause() => IsActive && _run.Owner.Pause(_run, _generation);
        /// <summary>按当前样本恢复等待，最早在下一渲染帧派发。回调内可撤销刚请求的暂停。</summary>
        /// <returns>成功恢复或撤销暂停请求时返回 true，没有可恢复的等待时返回 false。</returns>
        /// <exception cref="System.OverflowException">恢复时截止时间、帧号或登记序号超出可表示范围。</exception>
        public bool Resume() => IsActive && _run.Owner.Resume(_run, _generation);

        /// <summary>
        /// 等待本次计时任务进入终态，结束后读取 TimerWait.Status 区分完成、取消、故障和失效。
        /// 停止等待协程不会取消任务。每次调用都会创建独立的等待器。
        /// </summary>
        /// <returns>可交给协程的独立等待器，首次观察到终态后保存结果。</returns>
        public TimerWait WaitForTermination() => new TimerWait(this);
    }
}
