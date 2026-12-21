using System;
using YLFramework.Singletons;
using YLFramework.Timing.Internal;

namespace YLFramework.Timing
{
    /// <summary>
    /// 由调用方在主线程持有和释放的可复用计时器。每次成功启动后，旧句柄失效。
    /// 活跃任务须先取消，单次或末轮回调中可直接重启。旧回调退出时不会覆盖新任务。
    /// </summary>
    public sealed class ReusableTimer : IDisposable
    {
        private readonly TimerScheduler _manual;
        private readonly object _session;
        private readonly TimerRun _storage = new();
        private bool _isDisposed;

        /// <summary>绑定当前执行会话，但不创建默认宿主；同会话 Shutdown 后可显式重新 Start。</summary>
        public ReusableTimer() => _session = SingletonSessionState.ExecutionSession;
        /// <summary>使用指定的手动调度器计时，不读取 Unity 时间，也不创建默认宿主。</summary>
        /// <param name="scheduler">由调用方推进和释放的手动调度器。</param>
        /// <exception cref="ArgumentNullException">调度器为 null。</exception>
        public ReusableTimer(TimerScheduler scheduler) => _manual = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        /// <summary>是否永久关闭；Dispose 后不能复活。</summary>
        public bool IsDisposed => _isDisposed;
        /// <summary>最近一次启动的任务句柄，尚未启动时无效。若需保留历史结果，请在再次 Start 前读取并保存。</summary>
        public TimerHandle Current => _storage.Generation == 0 ? default : new TimerHandle(_storage);

        /// <summary>复用当前存储启动一次秒等待，默认忽略时间缩放。</summary>
        /// <inheritdoc cref="TimerScheduler.Delay"/>
        /// <exception cref="ObjectDisposedException">复用计时器或绑定的调度器已关闭。</exception>
        /// <exception cref="InvalidOperationException">当前任务仍活跃，或默认执行会话、宿主或帧时钟不可用。</exception>
        /// <exception cref="OverflowException">任务代次、截止时间或登记序号溢出。</exception>
        public TimerHandle Start(double delay, Action callback = null, TimerClock clock = TimerClock.Unscaled,
            Action<TimerCancellationReason> onCancelled = null) =>
            StartRun(TimerRequest.Delay(delay, callback, clock, onCancelled));

        /// <summary>新建秒周期，count 为含首轮总次数，null 为无限。</summary>
        /// <inheritdoc cref="TimerScheduler.Repeat"/>
        /// <exception cref="ObjectDisposedException">复用计时器或绑定的调度器已关闭。</exception>
        /// <exception cref="InvalidOperationException">当前任务仍活跃，或默认执行会话、宿主或帧时钟不可用。</exception>
        /// <exception cref="OverflowException">任务代次、截止时间或登记序号溢出。</exception>
        public TimerHandle StartRepeat(double firstDelay, double interval, Action<long> callback = null, int? count = null,
            TimerClock clock = TimerClock.Unscaled, Action<TimerCancellationReason> onCancelled = null) =>
            StartRun(TimerRequest.Repeat(firstDelay, interval, callback, count, clock, onCancelled));

        /// <summary>复用当前存储等待未来的渲染帧，零帧也不会当场执行。</summary>
        /// <inheritdoc cref="TimerScheduler.DelayFrames"/>
        /// <exception cref="ObjectDisposedException">复用计时器或绑定的调度器已关闭。</exception>
        /// <exception cref="InvalidOperationException">当前任务仍活跃，或默认执行会话、宿主或帧时钟不可用。</exception>
        /// <exception cref="OverflowException">任务代次、截止时间或登记序号溢出。</exception>
        public TimerHandle StartFrames(long frameDelay, Action callback = null,
            Action<TimerCancellationReason> onCancelled = null) =>
            StartRun(TimerRequest.DelayFrames(frameDelay, callback, onCancelled));

        /// <summary>新建帧周期；首次 max(1, firstDelay)，interval 须大于零。</summary>
        /// <inheritdoc cref="TimerScheduler.RepeatFrames"/>
        /// <exception cref="ObjectDisposedException">复用计时器或绑定的调度器已关闭。</exception>
        /// <exception cref="InvalidOperationException">当前任务仍活跃，或默认执行会话、宿主或帧时钟不可用。</exception>
        /// <exception cref="OverflowException">任务代次、截止时间或登记序号溢出。</exception>
        public TimerHandle StartRepeatFrames(long firstDelay, long interval, Action<long> callback = null, int? count = null,
            Action<TimerCancellationReason> onCancelled = null) =>
            StartRun(TimerRequest.RepeatFrames(firstDelay, interval, callback, count, onCancelled));

        /// <summary>核对槽生命周期、执行会话及旧任务责任后，在原手动内核或当前默认内核上复用存储。</summary>
        private TimerHandle StartRun(in TimerRequest request)
        {
            if (_isDisposed)
            {
                throw new ObjectDisposedException(nameof(ReusableTimer));
            }

            if (_manual == null && !ReferenceEquals(_session, SingletonSessionState.ExecutionSession))
            {
                throw new InvalidOperationException("ReusableTimer belongs to an old execution session.");
            }

            if (Current.IsActive)
            {
                throw new InvalidOperationException("Cancel the active timer before starting a new run.");
            }

            return (_manual ?? Timer.GetScheduler()).Schedule(request, _storage);
        }

        /// <summary>永久关闭此计时器并取消当前任务。关闭在通知之前生效，取消回调无法再启动它。</summary>
        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            Current.Cancel();
        }
    }
}
