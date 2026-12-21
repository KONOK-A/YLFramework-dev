using System;

namespace YLFramework.Timing
{
    /// <summary>在 Unity 主线程使用的默认计时服务。首次有效投递时创建独立的跨场景宿主。</summary>
    /// <remarks>由 Update 推进。首次采样前的任务在首个 Update 确定起点，最早下一帧派发。回调异常由宿主记录。</remarks>
    public static class Timer
    {
        /// <summary>取得当前默认调度器；执行门禁关闭时拒绝，允许执行且没有宿主时才惰性创建。</summary>
        internal static TimerScheduler GetScheduler() => Internal.TimerDriver.GetScheduler();

        /// <summary>按所选秒时钟等待一次，默认忽略时间缩放。</summary>
        /// <param name="delay">从登记样本起等待的有限非负秒数。零秒也要等后续渲染帧。</param>
        /// <param name="callback">到期时的同步回调。传入 null 时仍计为执行一次。</param>
        /// <param name="clock">秒时钟，默认 Unscaled。选择 Scaled 时计入时间缩放。</param>
        /// <param name="onCancelled">可选取消通知。取消或调度器关闭后同步传入原因，正常完成和故障不通知。</param>
        /// <returns>只控制本次登记的句柄。提前结束等待时由持有者取消。</returns>
        /// <exception cref="ArgumentOutOfRangeException">秒数无效或时钟不是 Scaled、Unscaled。</exception>
        /// <exception cref="InvalidOperationException">当前不能运行默认计时服务，或宿主已停用且尚未关闭。</exception>
        public static TimerHandle Delay(double delay, Action callback = null, TimerClock clock = TimerClock.Unscaled,
            Action<TimerCancellationReason> onCancelled = null)
        {
            var request = TimerRequest.Delay(delay, callback, clock, onCancelled);
            return GetScheduler().Schedule(request);
        }

        /// <summary>首次等待与后续间隔分开指定，每帧最多执行一轮，不补发错过的轮次。</summary>
        /// <param name="firstDelay">首次等待的有限非负秒数，可与后续间隔不同。</param>
        /// <param name="interval">从实际派发样本起算的下一轮间隔，须为有限正秒数。</param>
        /// <param name="callback">每次到期同步传入从 1 开始的轮次。传入 null 时仍推进轮数。</param>
        /// <param name="count">包括首轮的总次数，须大于零。默认 null 表示无限重复。</param>
        /// <param name="clock">秒时钟，默认 Unscaled。选择 Scaled 时计入时间缩放。</param>
        /// <param name="onCancelled">可选取消通知。取消或调度器关闭后同步传入原因，正常完成和故障不通知。</param>
        /// <returns>只控制本次登记的句柄。提前结束等待时由持有者取消。</returns>
        /// <exception cref="ArgumentOutOfRangeException">首次等待、间隔、次数或秒时钟无效。</exception>
        /// <exception cref="InvalidOperationException">当前不能运行默认计时服务，或宿主已停用且尚未关闭。</exception>
        public static TimerHandle Repeat(double firstDelay, double interval, Action<long> callback = null, int? count = null,
            TimerClock clock = TimerClock.Unscaled, Action<TimerCancellationReason> onCancelled = null)
        {
            var request = TimerRequest.Repeat(firstDelay, interval, callback, count, clock, onCancelled);
            return GetScheduler().Schedule(request);
        }

        /// <summary>等待指定数量的渲染帧，冷启动时从首个 Update 开始计帧。</summary>
        /// <param name="frameDelay">要等待的未来渲染帧数，非负。0 和 1 都表示下一帧。</param>
        /// <param name="callback">到期时的同步回调。传入 null 时仍计为执行一次。</param>
        /// <param name="onCancelled">可选取消通知。取消或调度器关闭后同步传入原因，正常完成和故障不通知。</param>
        /// <returns>只控制本次登记的句柄。提前结束等待时由持有者取消。</returns>
        /// <exception cref="ArgumentOutOfRangeException">等待帧数为负。</exception>
        /// <exception cref="InvalidOperationException">当前不能运行默认计时服务，或宿主已停用且尚未关闭。</exception>
        public static TimerHandle DelayFrames(long frameDelay, Action callback = null,
            Action<TimerCancellationReason> onCancelled = null)
        {
            var request = TimerRequest.DelayFrames(frameDelay, callback, onCancelled);
            return GetScheduler().Schedule(request);
        }

        /// <summary>每次到期后从实际执行帧重新计算下一轮，不按 FixedUpdate 计数。</summary>
        /// <param name="firstDelay">首次等待的渲染帧数，非负，至少等待一帧。</param>
        /// <param name="interval">从实际派发帧起算的后续间隔，须为正帧数。</param>
        /// <param name="callback">每次到期同步传入从 1 开始的轮次。传入 null 时仍推进轮数。</param>
        /// <param name="count">包括首轮的总次数，须大于零。默认 null 表示无限重复。</param>
        /// <param name="onCancelled">可选取消通知。取消或调度器关闭后同步传入原因，正常完成和故障不通知。</param>
        /// <returns>只控制本次登记的句柄。提前结束等待时由持有者取消。</returns>
        /// <exception cref="ArgumentOutOfRangeException">首次等待为负，或间隔、指定次数不为正。</exception>
        /// <exception cref="InvalidOperationException">当前不能运行默认计时服务，或宿主已停用且尚未关闭。</exception>
        /// <exception cref="OverflowException">目标帧号超出可表示范围。</exception>
        public static TimerHandle RepeatFrames(long firstDelay, long interval, Action<long> callback = null, int? count = null,
            Action<TimerCancellationReason> onCancelled = null)
        {
            var request = TimerRequest.RepeatFrames(firstDelay, interval, callback, count, onCancelled);
            return GetScheduler().Schedule(request);
        }

        /// <summary>按目标时刻换算一次未缩放秒数，后续不跟踪系统时间变化，也不提供后台唤醒。</summary>
        /// <param name="target">带时区偏移的目标时间。已到或已过时按零秒等待。</param>
        /// <param name="callback">到期时的同步回调。传入 null 时仍计为执行一次。</param>
        /// <param name="onCancelled">可选取消通知。取消或调度器关闭后同步传入原因，正常完成和故障不通知。</param>
        /// <returns>只控制本次登记的句柄。提前结束等待时由持有者取消。</returns>
        /// <exception cref="InvalidOperationException">当前不能运行默认计时服务，或宿主已停用且尚未关闭。</exception>
        public static TimerHandle At(DateTimeOffset target, Action callback = null,
            Action<TimerCancellationReason> onCancelled = null) =>
            Delay(DelayUntil(target, DateTimeOffset.UtcNow), callback, TimerClock.Unscaled, onCancelled);

        /// <summary>将目标时刻相对给定当前时刻换算为非负秒数，不保留墙钟跟踪责任。</summary>
        internal static double DelayUntil(DateTimeOffset target, DateTimeOffset now) => Math.Max(0, (target - now).TotalSeconds);

        /// <summary>关闭现有默认宿主，令其仍持有的任务失效并通知取消。不影响手动实例，之后可重新投递。</summary>
        public static void Shutdown() => Internal.TimerDriver.Shutdown();
    }

    /// <summary>四种计时请求共用的只读参数。创建时校验输入，调度器按实际样本计算截止时间。</summary>
    internal readonly struct TimerRequest
    {
        internal readonly TimerClock Clock;
        internal readonly double DelaySeconds;
        internal readonly long FrameDelay;
        internal readonly double IntervalSeconds;
        internal readonly long IntervalFrames;
        internal readonly int? Count;
        internal readonly Action Callback;
        internal readonly Action<long> TickCallback;
        internal readonly Action<TimerCancellationReason> OnCancelled;

        private TimerRequest(TimerClock clock, Action<TimerCancellationReason> onCancelled,
            double delaySeconds = 0, long frameDelay = 0, Action callback = null, Action<long> tickCallback = null,
            double intervalSeconds = 0, long intervalFrames = 0, int? count = 1)
        {
            Clock = clock;
            OnCancelled = onCancelled;
            DelaySeconds = delaySeconds;
            FrameDelay = frameDelay;
            Callback = callback;
            TickCallback = tickCallback;
            IntervalSeconds = intervalSeconds;
            IntervalFrames = intervalFrames;
            Count = count;
        }

        internal static TimerRequest Delay(double delay, Action callback, TimerClock clock,
            Action<TimerCancellationReason> onCancelled)
        {
            TimerScheduler.ValidateSeconds(delay, nameof(delay));
            TimerScheduler.ValidateSecondClock(clock);
            return new TimerRequest(clock, onCancelled, delaySeconds: delay, callback: callback);
        }

        internal static TimerRequest Repeat(double firstDelay, double interval, Action<long> callback, int? count,
            TimerClock clock, Action<TimerCancellationReason> onCancelled)
        {
            TimerScheduler.ValidateSeconds(firstDelay, nameof(firstDelay));
            TimerScheduler.ValidateSeconds(interval, nameof(interval));
            if (interval == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(interval));
            }
            TimerScheduler.ValidateCount(count);
            TimerScheduler.ValidateSecondClock(clock);
            return new TimerRequest(clock, onCancelled, delaySeconds: firstDelay, tickCallback: callback,
                intervalSeconds: interval, count: count);
        }

        internal static TimerRequest DelayFrames(long frameDelay, Action callback,
            Action<TimerCancellationReason> onCancelled)
        {
            if (frameDelay < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(frameDelay));
            }
            return new TimerRequest(TimerClock.RenderedFrame, onCancelled,
                frameDelay: Math.Max(1, frameDelay), callback: callback);
        }

        internal static TimerRequest RepeatFrames(long firstDelay, long interval, Action<long> callback,
            int? count, Action<TimerCancellationReason> onCancelled)
        {
            if (firstDelay < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(firstDelay));
            }
            if (interval <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(interval));
            }
            TimerScheduler.ValidateCount(count);
            return new TimerRequest(TimerClock.RenderedFrame, onCancelled,
                frameDelay: Math.Max(1, firstDelay), tickCallback: callback, intervalFrames: interval, count: count);
        }
    }
}
