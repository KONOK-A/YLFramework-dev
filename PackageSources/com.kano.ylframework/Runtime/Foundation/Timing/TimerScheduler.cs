using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using YLFramework.Pooling;
using YLFramework.Timing.Internal;

namespace YLFramework.Timing
{
    /// <summary>
    /// 在主线程按缩放秒、未缩放秒和渲染帧调度任务。手动实例只使用调用方提交的样本，不创建 Unity 宿主。
    /// 登记时不执行到期回调。每个任务每帧至多执行一次，跳过的周期不会补发。
    /// </summary>
    /// <remarks>调用方负责推进并释放手动实例。回调失败会终止仍归调度器管理的该次任务，其余就绪任务继续执行。</remarks>
    public sealed class TimerScheduler : IDisposable
    {
        private readonly TimerHeap _scaled = new(TimerClock.Scaled);
        private readonly TimerHeap _unscaled = new(TimerClock.Unscaled);
        private readonly TimerHeap _frames = new(TimerClock.RenderedFrame);
        private readonly HashSet<TimerRun> _ownedRuns = new();
        private readonly List<TimerRun> _pendingRuns = new();
        private readonly Dictionary<TimerLifetimeListener, int> _bindingOwners = new();
        private double _scaledTime;
        private double _unscaledTime;
        private long _renderedFrame;
        private ulong _order;
        private bool _isAdvancing;
        private bool _isDisposed;
        private readonly bool _isAutomatic;
        private Action _synchronize;
        private bool _isFrameReady = true;
        private bool _isSecondsReady = true;
        private long _lastDispatchedFrame;
        /// <summary>调度器是否已永久关闭；关闭后不再接收任务或样本推进。</summary>
        internal bool IsDisposed => _isDisposed;

        /// <summary>创建由宿主采样的自动内核，首个合法样本到达前延后锚定任务期限。</summary>
        internal TimerScheduler(Action synchronize) : this(0, 0, 0)
        {
            _isAutomatic = true;
            _synchronize = synchronize;
            _isFrameReady = _isSecondsReady = false;
        }

        /// <summary>请求自动宿主同步当前合法样本；手动内核不执行额外采样。</summary>
        internal void Refresh() => _synchronize?.Invoke();

        /// <summary>接收自动宿主的帧身份和样本就绪状态，秒样本不可用时保留先前双时钟值。</summary>
        internal void Sample(double scaledTime, double unscaledTime, long frame, bool isSecondsReady)
        {
            _renderedFrame = frame;
            _isFrameReady = true;
            _isSecondsReady = isSecondsReady;
            if (!isSecondsReady)
            {
                return;
            }

            _scaledTime = scaledTime;
            _unscaledTime = unscaledTime;
        }

        /// <summary>使用宿主最近提交的样本推进自动内核，执行权限由宿主在调用前核对。</summary>
        internal void AdvanceAutomatic() => AdvanceCore(_scaledTime, _unscaledTime, _renderedFrame);

        /// <summary>为命名替换预先检查期限是否可表示；取消通知可能改变样本，正式登记时仍需重新校验。</summary>
        internal (double Seconds, long Frame) GetDeadline(in TimerRequest request)
        {
            Refresh();
            ThrowIfDisposed();
            if (_renderedFrame == long.MaxValue)
            {
                throw new InvalidOperationException("Rendered frame clock is exhausted.");
            }

            return request.Clock == TimerClock.RenderedFrame
                ? (0d, checked(_renderedFrame + request.FrameDelay))
                : (AddSeconds(ReadClock(request.Clock), request.DelaySeconds), 0L);
        }

        /// <summary>用明确的初始秒时钟和渲染帧号创建手动调度器。</summary>
        /// <param name="scaledTime">受时间缩放影响的初始累计秒数。</param>
        /// <param name="unscaledTime">不受时间缩放影响的初始累计秒数。</param>
        /// <param name="renderedFrame">初始渲染帧号，第一次派发需提供更大的帧号。</param>
        /// <exception cref="ArgumentOutOfRangeException">任一样本为负或任一秒数非有限值。</exception>
        public TimerScheduler(double scaledTime, double unscaledTime, long renderedFrame)
        {
            ValidateSample(scaledTime, unscaledTime, renderedFrame);
            _scaledTime = scaledTime;
            _unscaledTime = unscaledTime;
            _renderedFrame = renderedFrame;
            _lastDispatchedFrame = renderedFrame;
        }

        /// <summary>按所选秒时钟登记一次等待，最早在下一渲染帧派发。</summary>
        /// <param name="delay">从登记样本起等待的有限非负秒数。零秒也要等后续渲染帧。</param>
        /// <param name="callback">到期时的同步回调。传入 null 时仍计为执行一次。</param>
        /// <param name="clock">秒时钟，默认 Unscaled。选择 Scaled 时计入时间缩放。</param>
        /// <param name="onCancelled">可选取消通知。取消或调度器关闭后同步传入原因，正常完成和故障不通知。</param>
        /// <returns>只控制本次登记的句柄。提前结束等待时由持有者取消。</returns>
        /// <exception cref="ArgumentOutOfRangeException">秒数无效或时钟不是 Scaled、Unscaled。</exception>
        /// <exception cref="ObjectDisposedException">调度器已关闭。</exception>
        /// <exception cref="InvalidOperationException">渲染帧计数已耗尽。</exception>
        /// <exception cref="OverflowException">截止时间、帧号或登记序号超出可表示范围。</exception>
        public TimerHandle Delay(double delay, Action callback = null, TimerClock clock = TimerClock.Unscaled,
            Action<TimerCancellationReason> onCancelled = null) =>
            Schedule(TimerRequest.Delay(delay, callback, clock, onCancelled));

        /// <summary>周期计时，每轮从实际派发样本重新计时，不补发错过的轮次。</summary>
        /// <param name="firstDelay">首次等待的有限非负秒数，可与后续间隔不同。</param>
        /// <param name="interval">从实际派发样本起算的下一轮间隔，须为有限正秒数。</param>
        /// <param name="callback">每次到期同步传入从 1 开始的轮次。传入 null 时仍推进轮数。</param>
        /// <param name="count">包括首轮的总次数，须大于零。默认 null 表示无限重复。</param>
        /// <param name="clock">秒时钟，默认 Unscaled。选择 Scaled 时计入时间缩放。</param>
        /// <param name="onCancelled">可选取消通知。取消或调度器关闭后同步传入原因，正常完成和故障不通知。</param>
        /// <returns>只控制本次登记的句柄。提前结束等待时由持有者取消。</returns>
        /// <exception cref="ArgumentOutOfRangeException">首次等待、间隔、次数或秒时钟无效。</exception>
        /// <exception cref="ObjectDisposedException">调度器已关闭。</exception>
        /// <exception cref="InvalidOperationException">渲染帧计数已耗尽。</exception>
        /// <exception cref="OverflowException">截止时间、帧号或登记序号超出可表示范围。</exception>
        public TimerHandle Repeat(double firstDelay, double interval, Action<long> callback = null, int? count = null,
            TimerClock clock = TimerClock.Unscaled, Action<TimerCancellationReason> onCancelled = null) =>
            Schedule(TimerRequest.Repeat(firstDelay, interval, callback, count, clock, onCancelled));

        /// <summary>按渲染帧登记一次等待，不使用秒时钟或固定时间步。</summary>
        /// <param name="frameDelay">要等待的未来渲染帧数，非负。0 和 1 都表示下一帧。</param>
        /// <param name="callback">到期时的同步回调。传入 null 时仍计为执行一次。</param>
        /// <param name="onCancelled">可选取消通知。取消或调度器关闭后同步传入原因，正常完成和故障不通知。</param>
        /// <returns>只控制本次登记的句柄。提前结束等待时由持有者取消。</returns>
        /// <exception cref="ArgumentOutOfRangeException">等待帧数为负。</exception>
        /// <exception cref="ObjectDisposedException">调度器已关闭。</exception>
        /// <exception cref="InvalidOperationException">渲染帧计数已耗尽。</exception>
        /// <exception cref="OverflowException">截止时间、帧号或登记序号超出可表示范围。</exception>
        public TimerHandle DelayFrames(long frameDelay, Action callback = null,
            Action<TimerCancellationReason> onCancelled = null) =>
            Schedule(TimerRequest.DelayFrames(frameDelay, callback, onCancelled));

        /// <summary>按渲染帧重复调度，每轮从实际派发帧重新计数。</summary>
        /// <param name="firstDelay">首次等待的渲染帧数，非负，至少等待一帧。</param>
        /// <param name="interval">从实际派发帧起算的后续间隔，须为正帧数。</param>
        /// <param name="callback">每次到期同步传入从 1 开始的轮次。传入 null 时仍推进轮数。</param>
        /// <param name="count">包括首轮的总次数，须大于零。默认 null 表示无限重复。</param>
        /// <param name="onCancelled">可选取消通知。取消或调度器关闭后同步传入原因，正常完成和故障不通知。</param>
        /// <returns>只控制本次登记的句柄。提前结束等待时由持有者取消。</returns>
        /// <exception cref="ArgumentOutOfRangeException">首次等待为负，或间隔、指定次数不为正。</exception>
        /// <exception cref="ObjectDisposedException">调度器已关闭。</exception>
        /// <exception cref="InvalidOperationException">渲染帧计数已耗尽。</exception>
        /// <exception cref="OverflowException">截止时间、帧号或登记序号超出可表示范围。</exception>
        public TimerHandle RepeatFrames(long firstDelay, long interval, Action<long> callback = null, int? count = null,
            Action<TimerCancellationReason> onCancelled = null) =>
            Schedule(TimerRequest.RepeatFrames(firstDelay, interval, callback, count, onCancelled));

        /// <summary>为已校验的入口分配或复用任务存储，更新代次并加入延后队列，不内联执行到期回调。</summary>
        internal TimerHandle Schedule(in TimerRequest request, TimerRun storage = null)
        {
            var deadline = GetDeadline(request);
            var run = storage ?? new TimerRun();
            if (run.Owner != null)
            {
                throw new InvalidOperationException("Timer run is still active.");
            }

            run.Generation = checked(run.Generation + 1);
            run.Owner = this;
            run.State = TimerState.Scheduled;
            run.Clock = request.Clock;
            run.Callback = request.Callback;
            run.TickCallback = request.TickCallback;
            run.OnCancelled = request.OnCancelled;
            run.RemainingCount = request.Count;
            run.IntervalSeconds = request.IntervalSeconds;
            run.IntervalFrames = request.IntervalFrames;
            run.DueSeconds = deadline.Seconds;
            run.DueFrame = deadline.Frame;
            run.ExecutionCount = 0;
            run.ExecutingGeneration = 0;
            run.PauseNext = false;
            run.FrozenSeconds = request.DelaySeconds;
            run.FrozenFrames = request.FrameDelay;
            run.NeedsAnchor = request.Clock == TimerClock.RenderedFrame ? !_isFrameReady : !_isSecondsReady;
            Queue(run);
            _ownedRuns.Add(run);
            return new TimerHandle(run);
        }

        /// <summary>向手动调度器提交时间样本，只有渲染帧号前进时才派发到期任务。</summary>
        /// <param name="scaledTime">受时间缩放影响的累计秒数，允许保持不变。</param>
        /// <param name="unscaledTime">未缩放的累计秒数，不是本帧增量。</param>
        /// <param name="renderedFrame">渲染帧号。跳帧只检查一次到期任务。</param>
        /// <remarks>
        /// 样本不能回退。同帧只更新时钟，递归推进会被忽略。依次处理未缩放时间、缩放时间和帧计数，各自按期限派发。
        /// <para>回调中新建、恢复的任务和下一周期最早在后续帧执行。单项失败不阻止其他就绪任务，收尾后再报告异常。</para>
        /// </remarks>
        /// <exception cref="InvalidOperationException">尝试手动推进由 TimerDriver 驱动的调度器。</exception>
        /// <exception cref="ArgumentOutOfRangeException">秒数非有限或任一样本小于上次提交的值。</exception>
        /// <exception cref="ObjectDisposedException">调度器已关闭。</exception>
        /// <exception cref="AggregateException">多项任务或绑定检查失败，仅一项失败时抛出原异常。</exception>
        public void Advance(double scaledTime, double unscaledTime, long renderedFrame)
        {
            if (_isAutomatic)
            {
                throw new InvalidOperationException("Default timers are driven by TimerDriver.");
            }

            AdvanceCore(scaledTime, unscaledTime, renderedFrame);
        }

        /// <summary>防止递归推进，接收非回拨样本，并在新渲染帧依次检查绑定、转移待登记任务和派发三个域。</summary>
        private void AdvanceCore(double scaledTime, double unscaledTime, long renderedFrame)
        {
            if (_isAdvancing)
            {
                return;
            }

            ThrowIfDisposed();
            ValidateSample(scaledTime, unscaledTime, renderedFrame);
            if (scaledTime < _scaledTime)
            {
                throw new ArgumentOutOfRangeException(nameof(scaledTime));
            }

            if (unscaledTime < _unscaledTime)
            {
                throw new ArgumentOutOfRangeException(nameof(unscaledTime));
            }

            if (renderedFrame < _renderedFrame)
            {
                throw new ArgumentOutOfRangeException(nameof(renderedFrame));
            }

            var isNewFrame = renderedFrame > _lastDispatchedFrame;
            _scaledTime = scaledTime;
            _unscaledTime = unscaledTime;
            _renderedFrame = renderedFrame;
            if (!isNewFrame)
            {
                return;
            }

            _lastDispatchedFrame = renderedFrame;

            List<Exception> errors = null;
            _isAdvancing = true;
            try
            {
                CheckBindings(ref errors);
                // 在三个时钟域派发前统一转移任务，防止回调新建的任务在同一帧的下一个域提前执行。
                for (var i = 0; i < _pendingRuns.Count;)
                {
                    var run = _pendingRuns[i];
                    if (run.NeedsAnchor)
                    {
                        try
                        {
                            SetNextDeadline(run, run.FrozenSeconds, run.FrozenFrames);
                            run.NeedsAnchor = false;
                            run.EarliestFrame = checked(_renderedFrame + 1);
                        }
                        catch (Exception error)
                        {
                            Finish(run, TimerState.Faulted);
                            AddError(ref errors, error);
                            continue;
                        }
                    }
                    if (run.EarliestFrame > _renderedFrame)
                    {
                        i++;
                        continue;
                    }
                    RemoveQueued(run);
                    Heap(run.Clock).Insert(run);
                }
                Dispatch(_unscaled, ref errors);
                Dispatch(_scaled, ref errors);
                Dispatch(_frames, ref errors);
            }
            finally
            {
                _isAdvancing = false;
            }
            ThrowErrors(errors);
        }

        /// <summary>逐项派发当前域的到期任务，收集失败，并为仍有调度责任的周期任务安排下一轮。</summary>
        private void Dispatch(TimerHeap heap, ref List<Exception> errors)
        {
            while (!_isDisposed && heap.Count > 0)
            {
                var run = heap.Top;
                var isBeforeDeadline = run.Clock == TimerClock.RenderedFrame
                    ? _renderedFrame < run.DueFrame
                    : ReadClock(run.Clock) < run.DueSeconds;
                if (isBeforeDeadline)
                {
                    break;
                }

                heap.Pop();
                var generation = run.Generation;
                var callback = run.Callback;
                var tickCallback = run.TickCallback;
                run.ExecutingGeneration = generation;
                run.State = TimerState.Executing;
                var isLastTick = run.RemainingCount == 1;
                if (run.RemainingCount.HasValue)
                {
                    run.RemainingCount--;
                }

                if (isLastTick)
                {
                    Detach(run); // 末轮完成责任已预留，Cancel/Dispose 不再接管它。
                }

                Exception failure = null;
                try
                {
                    run.ExecutionCount = checked(run.ExecutionCount + 1);
                    callback?.Invoke();
                    tickCallback?.Invoke(run.ExecutionCount);
                }
                catch (Exception error)
                {
                    failure = error;
                }
                finally
                {
                    // 末轮回调可以重启复用计时器。只有代次未变化时，才能向原存储提交本轮结果。
                    if (run.Generation == generation)
                    {
                        run.ExecutingGeneration = 0;
                        if (isLastTick)
                        {
                            Finish(run, failure == null ? TimerState.Completed : TimerState.Faulted);
                        }
                        else if (ReferenceEquals(run.Owner, this))
                        {
                            if (failure != null)
                            {
                                Finish(run, TimerState.Faulted);
                            }
                            else if (run.PauseNext)
                            {
                                run.PauseNext = false;
                                run.State = TimerState.Paused;
                            }
                            else
                            {
                                try
                                {
                                    SetNextDeadline(run, run.IntervalSeconds, run.IntervalFrames);
                                    run.State = TimerState.Scheduled;
                                    Queue(run);
                                }
                                catch (Exception error)
                                {
                                    failure = error;
                                    Finish(run, TimerState.Faulted);
                                }
                            }
                        }
                    }
                }
                if (failure != null)
                {
                    AddError(ref errors, failure);
                }
            }
        }

        /// <summary>取消仍归属本内核的精确代次，先提交终态及解除引用，再按手动或自动边界通知取消。</summary>
        internal bool Cancel(TimerRun run, ulong generation)
        {
            Refresh();
            if (!Owns(run, generation))
            {
                return false;
            }

            var notify = run.OnCancelled;
            Finish(run, TimerState.Cancelled);
            try
            {
                notify?.Invoke(TimerCancellationReason.Cancelled);
            }
            catch (Exception error)
            {
                if (!_isAutomatic)
                {
                    throw;
                }

                UnityEngine.Debug.LogException(error);
            }
            return true;
        }

        /// <summary>冻结当前等待量；非末轮回调内只请求下一轮暂停，保留 Executing 状态直至回调返回。</summary>
        internal bool Pause(TimerRun run, ulong generation)
        {
            Refresh();
            if (!Owns(run, generation))
            {
                return false;
            }

            if (run.State == TimerState.Paused)
            {
                return true;
            }

            if (run.State == TimerState.Executing)
            {
                run.PauseNext = true;
                run.FrozenSeconds = run.IntervalSeconds;
                run.FrozenFrames = run.IntervalFrames;
                return true;
            }
            else
            {
                run.FrozenSeconds = RemainingSeconds(run);
                run.FrozenFrames = RemainingFrames(run);
                RemoveQueued(run);
            }
            run.State = TimerState.Paused;
            return true;
        }

        /// <summary>恢复精确代次的冻结等待，或在回调尚未退出时撤销暂停请求。</summary>
        internal bool Resume(TimerRun run, ulong generation)
        {
            Refresh();
            if (!Owns(run, generation))
            {
                return false;
            }
            // 在回调中仅撤销暂停。由当前轮次退出时统一安排下一轮，避免重复入队。
            if (run.State == TimerState.Executing && run.ExecutingGeneration == generation && run.PauseNext)
            {
                run.PauseNext = false;
                return true;
            }
            if (run.State != TimerState.Paused)
            {
                return false;
            }

            run.NeedsAnchor = run.Clock == TimerClock.RenderedFrame ? !_isFrameReady : !_isSecondsReady;
            if (!run.NeedsAnchor)
            {
                SetNextDeadline(run, run.FrozenSeconds, run.FrozenFrames);
            }

            Queue(run);
            run.State = TimerState.Scheduled;
            return true;
        }

        /// <summary>读取秒任务的当前或冻结剩余量；未锚定任务保留原等待量，其他状态返回零。</summary>
        internal double RemainingSeconds(TimerRun run)
        {
            if (run.Clock == TimerClock.RenderedFrame)
            {
                return 0;
            }

            return run.State switch
            {
                TimerState.Paused => run.FrozenSeconds,
                TimerState.Scheduled when run.NeedsAnchor => run.FrozenSeconds,
                TimerState.Scheduled => Math.Max(0, run.DueSeconds - ReadClock(run.Clock)),
                _ => 0
            };
        }

        /// <summary>读取帧任务的当前或冻结剩余量，不将秒域或执行中任务换算为帧数。</summary>
        internal long RemainingFrames(TimerRun run)
        {
            if (run.Clock != TimerClock.RenderedFrame)
            {
                return 0;
            }

            return run.State switch
            {
                TimerState.Paused => run.FrozenFrames,
                TimerState.Scheduled when run.NeedsAnchor => run.FrozenFrames,
                TimerState.Scheduled => Math.Max(0, run.DueFrame - _renderedFrame),
                _ => 0
            };
        }

        /// <summary>同时核对调度归属和代次，拒绝终态任务及复用前的旧控制请求。</summary>
        private bool Owns(TimerRun run, ulong generation) =>
            ReferenceEquals(run.Owner, this) && run.Generation == generation;
        /// <summary>取得指定秒域最近保存的样本，调用方负责排除帧域。</summary>
        private double ReadClock(TimerClock clock) => clock == TimerClock.Scaled ? _scaledTime : _unscaledTime;
        /// <summary>取得指定计时域独立维护的到期堆。</summary>
        private TimerHeap Heap(TimerClock clock) => clock switch
        {
            TimerClock.RenderedFrame => _frames,
            TimerClock.Scaled => _scaled,
            _ => _unscaled
        };

        /// <summary>以当前样本计算新的秒或帧期限，不以旧期限补发遗漏周期，并检查范围溢出。</summary>
        private void SetNextDeadline(TimerRun run, double seconds, long frames)
        {
            if (run.Clock == TimerClock.RenderedFrame)
            {
                run.DueFrame = checked(_renderedFrame + frames);
            }
            else
            {
                run.DueSeconds = AddSeconds(ReadClock(run.Clock), seconds);
            }
        }

        /// <summary>分配新的稳定顺序并加入待登记列表，确保本轮新建、恢复或续期任务最早下一帧执行。</summary>
        private void Queue(TimerRun run)
        {
            run.EarliestFrame = checked(_renderedFrame + 1);
            run.Order = checked(++_order);
            run.PendingIndex = _pendingRuns.Count;
            _pendingRuns.Add(run);
        }

        /// <summary>解除任务的堆或待登记位置，待登记列表以尾项补位并维护反向索引。</summary>
        private void RemoveQueued(TimerRun run)
        {
            run.Heap?.Remove(run);
            if (run.PendingIndex < 0)
            {
                return;
            }

            var index = run.PendingIndex;
            var last = _pendingRuns[_pendingRuns.Count - 1];
            _pendingRuns.RemoveAt(_pendingRuns.Count - 1);
            if (index < _pendingRuns.Count)
            {
                _pendingRuns[index] = last;
                last.PendingIndex = index;
            }
            run.PendingIndex = -1;
        }

        /// <summary>解除队列、调度器、范围与对象绑定责任，并清空用户委托；不在此处改写任务状态。</summary>
        private void Detach(TimerRun run)
        {
            RemoveQueued(run);
            _ownedRuns.Remove(run);
            run.Scope?.Detach(run);
            run.Binding?.Detach();
            run.Owner = null;
            run.Callback = null;
            run.TickCallback = null;
            run.OnCancelled = null;
            run.PauseNext = false;
        }

        /// <summary>增加监听器在本内核中的绑定计数，确保暂停任务仍参与对象存活检查。</summary>
        internal void AddBinding(TimerLifetimeListener listener)
        {
            _bindingOwners.TryGetValue(listener, out var count);
            _bindingOwners[listener] = count + 1;
        }
        /// <summary>减少监听器的绑定计数，最后一项解除后停止由本内核检查该监听器。</summary>
        internal void RemoveBinding(TimerLifetimeListener listener)
        {
            if (!_bindingOwners.TryGetValue(listener, out var count))
            {
                return;
            }

            if (count == 1)
            {
                _bindingOwners.Remove(listener);
            }
            else
            {
                _bindingOwners[listener] = count - 1;
            }
        }

        /// <summary>快照检查本内核持有的对象监听器，容许取消过程改动绑定集合，并收集通知异常。</summary>
        private void CheckBindings(ref List<Exception> errors)
        {
            if (_bindingOwners.Count == 0)
            {
                return;
            }

            var snapshot = ListPool<TimerLifetimeListener>.Allocate();
            try
            {
                snapshot.AddRange(_bindingOwners.Keys);
                foreach (var listener in snapshot)
                {
                    try
                    {
                        listener.CheckOwner();
                    }
                    catch (Exception error)
                    {
                        AddError(ref errors, error);
                    }
                }
            }
            finally
            {
                ListPool<TimerLifetimeListener>.Recycle(snapshot);
            }
        }

        /// <summary>先提交指定终态，再解除该任务的全部调度及订阅责任。</summary>
        private void Finish(TimerRun run, TimerState state)
        {
            run.State = state;
            Detach(run);
        }

        /// <summary>永久关闭实例，先提交全部待调度/暂停/非末轮执行任务失效，再逐项通知并汇总异常。</summary>
        /// <remarks>末轮开始前已解除调度归属，关闭不会改变该回调最终的完成或故障状态。重复关闭无效果。</remarks>
        /// <exception cref="AggregateException">多个取消通知失败，仅一个失败时抛出原异常。</exception>
        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            _synchronize = null;
            var snapshot = ListPool<TimerRun>.Allocate();
            var notifications = ListPool<Action<TimerCancellationReason>>.Allocate();
            List<Exception> errors = null;
            try
            {
                snapshot.AddRange(_ownedRuns);
                foreach (var run in snapshot)
                {
                    if (!ReferenceEquals(run.Owner, this))
                    {
                        continue;
                    }

                    if (run.OnCancelled != null)
                    {
                        notifications.Add(run.OnCancelled);
                    }

                    Finish(run, TimerState.Invalidated);
                }
                foreach (var notify in notifications)
                {
                    try
                    {
                        notify?.Invoke(TimerCancellationReason.SchedulerDisposed);
                    }
                    catch (Exception error)
                    {
                        AddError(ref errors, error);
                    }
                }
            }
            finally
            {
                ListPool<TimerRun>.Recycle(snapshot);
                ListPool<Action<TimerCancellationReason>>.Recycle(notifications);
            }
            ThrowErrors(errors);
        }

        /// <summary>拒绝在永久关闭的内核上继续登记或推进工作。</summary>
        private void ThrowIfDisposed()
        {
            if (_isDisposed)
            {
                throw new ObjectDisposedException(nameof(TimerScheduler));
            }
        }
        /// <summary>按调用方提供的参数名拒绝负数及非有限秒值。</summary>
        internal static void ValidateSeconds(double value, string name)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0)
            {
                throw new ArgumentOutOfRangeException(name);
            }
        }
        /// <summary>校验双时钟样本有限且非负、渲染帧非负；是否回拨由推进入口另行检查。</summary>
        private static void ValidateSample(double scaledTime, double unscaledTime, long renderedFrame)
        {
            ValidateSeconds(scaledTime, nameof(scaledTime));
            ValidateSeconds(unscaledTime, nameof(unscaledTime));
            if (renderedFrame < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(renderedFrame));
            }
        }
        /// <summary>允许 null 表示无限周期，指定有限总次数时要求大于零。</summary>
        internal static void ValidateCount(int? count)
        {
            if (count.HasValue && count.Value <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }
        }
        /// <summary>限制秒入口仅使用 Scaled 或 Unscaled，拒绝帧域及未定义枚举值。</summary>
        internal static void ValidateSecondClock(TimerClock clock)
        {
            if (clock != TimerClock.Scaled && clock != TimerClock.Unscaled)
            {
                throw new ArgumentOutOfRangeException(nameof(clock));
            }
        }
        /// <summary>相加有限秒样本与延迟，结果超出可表示范围时抛出溢出异常。</summary>
        private static double AddSeconds(double now, double delay)
        {
            var due = now + delay;
            if (double.IsInfinity(due))
            {
                throw new OverflowException("Timer deadline exceeds the seconds clock range.");
            }

            return due;
        }
        /// <summary>仅在首次失败时创建错误列表，保留本轮所有待报告异常。</summary>
        private static void AddError(ref List<Exception> errors, Exception error) =>
            (errors ??= new List<Exception>()).Add(error);
        /// <summary>自动内核逐项记录异常；手动内核保留单个异常的原始栈，多异常以 AggregateException 抛出。</summary>
        private void ThrowErrors(List<Exception> errors)
        {
            if (errors == null)
            {
                return;
            }

            if (_isAutomatic)
            {
                foreach (var error in errors)
                {
                    UnityEngine.Debug.LogException(error);
                }

                return;
            }
            if (errors.Count == 1)
            {
                ExceptionDispatchInfo.Capture(errors[0]).Throw();
            }

            throw new AggregateException(errors);
        }
    }
}
