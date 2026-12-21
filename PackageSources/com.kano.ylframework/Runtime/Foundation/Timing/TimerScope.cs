using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using YLFramework.Pooling;
using YLFramework.Singletons;
using YLFramework.Timing.Internal;

namespace YLFramework.Timing
{
    /// <summary>
    /// 在主线程按作用域管理计时任务及其名称。创建者负责释放作用域，调度器仍由原持有者推进和关闭。
    /// 默认作用域仅在创建时的执行会话内有效，宿主重建后可重新登记，不恢复旧任务。
    /// </summary>
    /// <remarks>
    /// 名称按 Ordinal 比较。暂停和周期任务非末轮执行时仍占用名称，进入末轮回调前释放。
    /// 替换先验证截止时间，再取消旧任务。取消回调抛错时手动调度器向外传播，已提交的取消不会回滚。
    /// </remarks>
    public sealed class TimerScope : IDisposable
    {
        private readonly TimerScheduler _scheduler;
        private readonly object _session;
        private readonly HashSet<TimerRun> _runs = new();
        private readonly Dictionary<string, TimerRun> _names = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ulong> _replacements = new(StringComparer.Ordinal);
        private ulong _version;

        /// <summary>创建默认运行范围；不创建 Timer 宿主。</summary>
        public TimerScope() => _session = SingletonSessionState.ExecutionSession;

        /// <summary>绑定明确的手动实例；实例关闭后不切换到默认或其他实例。</summary>
        /// <param name="scheduler">由调用方负责推进和释放的手动调度器。</param>
        /// <exception cref="ArgumentNullException">调度器为 null。</exception>
        public TimerScope(TimerScheduler scheduler) =>
            _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));

        /// <summary>作用域是否已永久关闭。关闭后登记任务会抛出 ObjectDisposedException。</summary>
        public bool IsDisposed
        {
            get; private set;
        }

        /// <summary>在当前作用域登记一次匿名秒等待。</summary>
        /// <inheritdoc cref="TimerScheduler.Delay"/>
        /// <exception cref="ObjectDisposedException">作用域或绑定的调度器已关闭。</exception>
        /// <exception cref="InvalidOperationException">默认执行会话已更换、宿主不可用或帧时钟已耗尽。</exception>
        public TimerHandle Delay(double delay, Action callback = null, TimerClock clock = TimerClock.Unscaled,
            Action<TimerCancellationReason> onCancelled = null) =>
            Schedule(TimerRequest.Delay(delay, callback, clock, onCancelled));

        /// <summary>匿名秒周期任务，count 含首轮，null 为无限。</summary>
        /// <inheritdoc cref="TimerScheduler.Repeat"/>
        /// <exception cref="ObjectDisposedException">作用域或绑定的调度器已关闭。</exception>
        /// <exception cref="InvalidOperationException">默认执行会话已更换、宿主不可用或帧时钟已耗尽。</exception>
        public TimerHandle Repeat(double firstDelay, double interval, Action<long> callback = null, int? count = null,
            TimerClock clock = TimerClock.Unscaled, Action<TimerCancellationReason> onCancelled = null) =>
            Schedule(TimerRequest.Repeat(firstDelay, interval, callback, count, clock, onCancelled));

        /// <summary>在当前作用域登记一次匿名渲染帧等待。</summary>
        /// <inheritdoc cref="TimerScheduler.DelayFrames"/>
        /// <exception cref="ObjectDisposedException">作用域或绑定的调度器已关闭。</exception>
        /// <exception cref="InvalidOperationException">默认执行会话已更换、宿主不可用或帧时钟已耗尽。</exception>
        public TimerHandle DelayFrames(long frameDelay, Action callback = null,
            Action<TimerCancellationReason> onCancelled = null) =>
            Schedule(TimerRequest.DelayFrames(frameDelay, callback, onCancelled));

        /// <summary>匿名帧周期任务，interval 须为正数，count 含首轮。</summary>
        /// <inheritdoc cref="TimerScheduler.RepeatFrames"/>
        /// <exception cref="ObjectDisposedException">作用域或绑定的调度器已关闭。</exception>
        /// <exception cref="InvalidOperationException">默认执行会话已更换、宿主不可用或帧时钟已耗尽。</exception>
        public TimerHandle RepeatFrames(long firstDelay, long interval, Action<long> callback = null, int? count = null,
            Action<TimerCancellationReason> onCancelled = null) =>
            Schedule(TimerRequest.RepeatFrames(firstDelay, interval, callback, count, onCancelled));

        /// <summary>按名称登记一次以秒计的延迟任务。同名任务仍在运行或暂停时，无法重复登记。</summary>
        /// <param name="name">本作用域内区分大小写的任务名，不能为 null、空串或纯空白。</param>
        /// <param name="delay">从登记样本起等待的有限非负秒数。零秒也要等后续渲染帧。</param>
        /// <param name="callback">到期时的同步回调。传入 null 时仍计为执行一次。</param>
        /// <param name="clock">秒时钟，默认 Unscaled。选择 Scaled 时计入时间缩放。</param>
        /// <param name="onCancelled">可选取消通知。取消或调度器关闭后同步传入原因，正常完成和故障不通知。</param>
        /// <returns>由本作用域持有的任务句柄，任务进入末轮时即释放名称。</returns>
        /// <exception cref="ArgumentException">名称为 null、空串或纯空白。</exception>
        /// <exception cref="InvalidOperationException">同名任务仍活跃，或执行会话、默认宿主或帧时钟不可用。</exception>
        /// <exception cref="ObjectDisposedException">作用域或绑定的调度器已关闭。</exception>
        /// <exception cref="OverflowException">本次截止时间或登记序号溢出。</exception>
        /// <exception cref="ArgumentOutOfRangeException">秒数或秒时钟无效。</exception>
        public TimerHandle PostNamed(string name, double delay, Action callback = null,
            TimerClock clock = TimerClock.Unscaled, Action<TimerCancellationReason> onCancelled = null)
        {
            ValidateName(name);
            return Schedule(TimerRequest.Delay(delay, callback, clock, onCancelled), name);
        }

        /// <summary>登记命名秒周期任务；firstDelay 与 interval 独立，count 含首轮。</summary>
        /// <param name="name">本作用域内区分大小写的任务名，不能为 null、空串或纯空白。</param>
        /// <param name="firstDelay">首次等待的有限非负秒数，可与后续间隔不同。</param>
        /// <param name="interval">从实际派发样本起算的下一轮间隔，须为有限正秒数。</param>
        /// <param name="callback">每次到期同步传入从 1 开始的轮次。传入 null 时仍推进轮数。</param>
        /// <param name="count">包括首轮的总次数，须大于零。默认 null 表示无限重复。</param>
        /// <param name="clock">秒时钟，默认 Unscaled。选择 Scaled 时计入时间缩放。</param>
        /// <param name="onCancelled">可选取消通知。取消或调度器关闭后同步传入原因，正常完成和故障不通知。</param>
        /// <returns>由本作用域持有的任务句柄，任务进入末轮时即释放名称。</returns>
        /// <exception cref="ArgumentException">名称为 null、空串或纯空白。</exception>
        /// <exception cref="InvalidOperationException">同名任务仍活跃，或执行会话、默认宿主或帧时钟不可用。</exception>
        /// <exception cref="ObjectDisposedException">作用域或绑定的调度器已关闭。</exception>
        /// <exception cref="OverflowException">本次截止时间或登记序号溢出。</exception>
        /// <exception cref="ArgumentOutOfRangeException">首次等待、间隔、次数或秒时钟无效。</exception>
        public TimerHandle PostNamed(string name, double firstDelay, double interval, Action<long> callback = null,
            int? count = null, TimerClock clock = TimerClock.Unscaled,
            Action<TimerCancellationReason> onCancelled = null)
        {
            ValidateName(name);
            return Schedule(TimerRequest.Repeat(firstDelay, interval, callback, count, clock, onCancelled),
                name);
        }

        /// <summary>登记命名帧等待。</summary>
        /// <param name="name">本作用域内区分大小写的任务名，不能为 null、空串或纯空白。</param>
        /// <param name="frameDelay">要等待的未来渲染帧数，非负。0 和 1 都表示下一帧。</param>
        /// <param name="callback">到期时的同步回调。传入 null 时仍计为执行一次。</param>
        /// <param name="onCancelled">可选取消通知。取消或调度器关闭后同步传入原因，正常完成和故障不通知。</param>
        /// <returns>由本作用域持有的任务句柄，任务进入末轮时即释放名称。</returns>
        /// <exception cref="ArgumentException">名称为 null、空串或纯空白。</exception>
        /// <exception cref="InvalidOperationException">同名任务仍活跃，或执行会话、默认宿主或帧时钟不可用。</exception>
        /// <exception cref="ObjectDisposedException">作用域或绑定的调度器已关闭。</exception>
        /// <exception cref="OverflowException">本次截止时间或登记序号溢出。</exception>
        /// <exception cref="ArgumentOutOfRangeException">等待帧数为负。</exception>
        public TimerHandle PostNamedFrames(string name, long frameDelay, Action callback = null,
            Action<TimerCancellationReason> onCancelled = null)
        {
            ValidateName(name);
            return Schedule(TimerRequest.DelayFrames(frameDelay, callback, onCancelled), name);
        }

        /// <summary>登记命名帧周期任务，count 含首轮。</summary>
        /// <param name="name">本作用域内区分大小写的任务名，不能为 null、空串或纯空白。</param>
        /// <param name="firstDelay">首次等待的渲染帧数，非负，至少等待一帧。</param>
        /// <param name="interval">从实际派发帧起算的后续间隔，须为正帧数。</param>
        /// <param name="callback">每次到期同步传入从 1 开始的轮次。传入 null 时仍推进轮数。</param>
        /// <param name="count">包括首轮的总次数，须大于零。默认 null 表示无限重复。</param>
        /// <param name="onCancelled">可选取消通知。取消或调度器关闭后同步传入原因，正常完成和故障不通知。</param>
        /// <returns>由本作用域持有的任务句柄，任务进入末轮时即释放名称。</returns>
        /// <exception cref="ArgumentException">名称为 null、空串或纯空白。</exception>
        /// <exception cref="InvalidOperationException">同名任务仍活跃，或执行会话、默认宿主或帧时钟不可用。</exception>
        /// <exception cref="ObjectDisposedException">作用域或绑定的调度器已关闭。</exception>
        /// <exception cref="OverflowException">本次截止时间或登记序号溢出。</exception>
        /// <exception cref="ArgumentOutOfRangeException">首次等待为负，或间隔、指定次数不为正。</exception>
        public TimerHandle PostNamedFrames(string name, long firstDelay, long interval, Action<long> callback = null,
            int? count = null, Action<TimerCancellationReason> onCancelled = null)
        {
            ValidateName(name);
            return Schedule(TimerRequest.RepeatFrames(firstDelay, interval, callback, count, onCancelled),
                name);
        }

        /// <summary>先校验秒数和截止时间，再取消旧同名任务并登记新的单次等待。</summary>
        /// <remarks>手动调度器的取消通知若抛错，本次替换中止，旧任务仍保持已取消状态。</remarks>
        /// <inheritdoc cref="PostNamed(string, double, Action, TimerClock, Action{TimerCancellationReason})"/>
        /// <returns>新任务的句柄。取消通知中若成功登记过同名任务，外层返回默认无效句柄，即使内层任务随后已取消。</returns>
        /// <exception cref="InvalidOperationException">默认执行会话已更换、宿主不可用或帧时钟已耗尽。</exception>
        public TimerHandle ReplaceNamed(string name, double delay, Action callback = null,
            TimerClock clock = TimerClock.Unscaled, Action<TimerCancellationReason> onCancelled = null)
        {
            ValidateName(name);
            return Schedule(TimerRequest.Delay(delay, callback, clock, onCancelled), name, replace: true);
        }

        /// <summary>用新的周期和首次等待时间替换同名的秒计时任务。</summary>
        /// <inheritdoc
        ///     cref="PostNamed(string,double,double,Action{long},int?,TimerClock,Action{TimerCancellationReason})"/>
        /// <returns>新任务的句柄。取消通知中若成功登记过同名任务，外层返回默认无效句柄，即使内层任务随后已取消。</returns>
        /// <exception cref="InvalidOperationException">默认执行会话已更换、宿主不可用或帧时钟已耗尽。</exception>
        public TimerHandle ReplaceNamed(string name, double firstDelay, double interval, Action<long> callback = null,
            int? count = null, TimerClock clock = TimerClock.Unscaled,
            Action<TimerCancellationReason> onCancelled = null)
        {
            ValidateName(name);
            return Schedule(TimerRequest.Repeat(firstDelay, interval, callback, count, clock, onCancelled),
                name, replace: true);
        }

        /// <summary>先校验等待帧数，再取消旧同名任务并登记新的单次等待。</summary>
        /// <inheritdoc cref="PostNamedFrames(string, long, Action, Action{TimerCancellationReason})"/>
        /// <returns>新任务的句柄。取消通知中若成功登记过同名任务，外层返回默认无效句柄，即使内层任务随后已取消。</returns>
        /// <exception cref="InvalidOperationException">默认执行会话已更换、宿主不可用或帧时钟已耗尽。</exception>
        public TimerHandle ReplaceNamedFrames(string name, long frameDelay, Action callback = null,
            Action<TimerCancellationReason> onCancelled = null)
        {
            ValidateName(name);
            return Schedule(TimerRequest.DelayFrames(frameDelay, callback, onCancelled), name, replace: true);
        }

        /// <summary>用新的帧间隔和首次等待帧数替换同名周期任务。</summary>
        /// <inheritdoc cref="PostNamedFrames(string,long,long,Action{long},int?,Action{TimerCancellationReason})"/>
        /// <returns>新任务的句柄。取消通知中若成功登记过同名任务，外层返回默认无效句柄，即使内层任务随后已取消。</returns>
        /// <exception cref="InvalidOperationException">默认执行会话已更换、宿主不可用或帧时钟已耗尽。</exception>
        public TimerHandle ReplaceNamedFrames(string name, long firstDelay, long interval, Action<long> callback = null,
            int? count = null, Action<TimerCancellationReason> onCancelled = null)
        {
            ValidateName(name);
            return Schedule(TimerRequest.RepeatFrames(firstDelay, interval, callback, count, onCancelled),
                name, replace: true);
        }

        /// <summary>登记计时任务。替换时用版本号识别取消回调中新登记的同名任务，避免外层覆盖它。</summary>
        private TimerHandle Schedule(in TimerRequest request, string name = null, bool replace = false)
        {
            ThrowIfUnavailable();
            if (!replace && name != null && Contains(name))
            {
                throw new InvalidOperationException("Timer name already exists in this scope: " + name);
            }

            ulong version = 0;
            ulong previousVersion = 0;
            if (replace)
            {
                version = checked(++_version);
                _replacements.TryGetValue(name, out previousVersion);
                _replacements[name] = version;
            }

            try
            {
                if (replace)
                {
                    (_scheduler ?? Timer.GetScheduler()).GetDeadline(request);
                    ThrowIfUnavailable();
                    if (!IsCurrentReplacement(name, version))
                    {
                        return default;
                    }

                    Cancel(name);
                    ThrowIfUnavailable();
                    if (!IsCurrentReplacement(name, version))
                    {
                        return default;
                    }
                }

                var scheduler = _scheduler ?? Timer.GetScheduler();
                // 取得调度器时可能清理旧宿主，取消通知可重入登记同名任务，返回后必须再次核对版本。
                ThrowIfUnavailable();
                if (replace && !IsCurrentReplacement(name, version))
                {
                    return default;
                }

                if (!replace && name != null && Contains(name))
                {
                    throw new InvalidOperationException("Timer name already exists in this scope: " + name);
                }

                var handle = scheduler.Schedule(request);
                var run = handle.Run;
                run.Scope = this;
                run.Name = name;
                _runs.Add(run);
                if (name != null)
                {
                    _names.Add(name, run);
                    _replacements.Remove(name);
                }
                return handle;
            }
            finally
            {
                if (replace && IsCurrentReplacement(name, version))
                {
                    // 嵌套替换在登记前失败时，保留外层仍合法的投递。成功登记会摘除版本，不能恢复。
                    if (previousVersion != 0)
                    {
                        _replacements[name] = previousVersion;
                    }
                    else
                    {
                        _replacements.Remove(name);
                    }
                }
            }
        }

        /// <summary>取消回调可以重入替换同名任务，只有本次替换仍有效时才能提交或恢复外层版本。</summary>
        private bool IsCurrentReplacement(string name, ulong version) =>
            _replacements.TryGetValue(name, out var current) && current == version;

        /// <summary>查询本作用域是否仍在管理指定名称的任务，不创建默认宿主。</summary>
        /// <param name="name">本作用域内区分大小写的任务名，不能为 null、空串或纯空白。</param>
        /// <exception cref="ArgumentException">名称为 null、空串或纯空白。</exception>
        /// <returns>同名任务仍可控制时返回 true。作用域关闭、任务不存在或已进入末轮时返回 false。</returns>
        public bool Contains(string name) => TryGet(name, out _);

        /// <summary>按名称取得仍可控制的任务句柄，不创建宿主。</summary>
        /// <param name="name">本作用域内区分大小写的任务名，不能为 null、空串或纯空白。</param>
        /// <exception cref="ArgumentException">名称为 null、空串或纯空白。</exception>
        /// <param name="handle">找到时为当前任务的控制句柄，否则为默认无效句柄。</param>
        /// <returns>仅当同名任务仍活跃并归此作用域管理时返回 true。</returns>
        public bool TryGet(string name, out TimerHandle handle)
        {
            ValidateName(name);
            if (!IsDisposed && _names.TryGetValue(name, out var run))
            {
                handle = new TimerHandle(run);
                if (handle.IsActive && ReferenceEquals(run.Scope, this))
                {
                    return true;
                }

                Detach(run);
            }
            handle = default;
            return false;
        }

        /// <summary>取消当前同名任务。即使取消回调抛出异常，旧任务也不会恢复。</summary>
        /// <param name="name">本作用域内区分大小写的任务名，不能为 null、空串或纯空白。</param>
        /// <exception cref="ArgumentException">名称为 null、空串或纯空白。</exception>
        /// <returns>本次成功取消返回 true，未找到可取消的同名任务时返回 false。</returns>
        public bool Cancel(string name) => TryGet(name, out var handle) && handle.Cancel();

        /// <summary>暂停当前同名任务并冻结剩余量。</summary>
        /// <param name="name">本作用域内区分大小写的任务名，不能为 null、空串或纯空白。</param>
        /// <exception cref="ArgumentException">名称为 null、空串或纯空白。</exception>
        /// <returns>已暂停或已接受暂停请求时返回 true，没有可控任务时返回 false。</returns>
        public bool Pause(string name) => TryGet(name, out var handle) && handle.Pause();

        /// <summary>恢复当前同名任务，不创建或重建宿主。</summary>
        /// <param name="name">本作用域内区分大小写的任务名，不能为 null、空串或纯空白。</param>
        /// <exception cref="ArgumentException">名称为 null、空串或纯空白。</exception>
        /// <returns>已恢复或已撤销回调中的暂停请求时返回 true，不存在或未暂停时返回 false。</returns>
        public bool Resume(string name) => TryGet(name, out var handle) && handle.Resume();

        /// <summary>尝试取消调用时已有的全部任务。作用域可继续使用，取消回调中新登记的任务会保留。</summary>
        /// <exception cref="AggregateException">多个取消通知抛错。仅一个失败时抛出原异常。</exception>
        public void CancelAll()
        {
            var snapshot = ListPool<TimerHandle>.Allocate(_runs.Count);
            List<Exception> errors = null;
            try
            {
                foreach (var run in _runs)
                {
                    snapshot.Add(new TimerHandle(run));
                }

                foreach (var handle in snapshot)
                {
                    try
                    {
                        handle.Cancel();
                    }
                    catch (Exception error)
                    {
                        (errors ??= new List<Exception>()).Add(error);
                    }
                }
            }
            finally
            {
                ListPool<TimerHandle>.Recycle(snapshot);
            }
            if (errors == null)
            {
                return;
            }

            if (errors.Count == 1)
            {
                ExceptionDispatchInfo.Capture(errors[0]).Throw();
            }

            throw new AggregateException(errors);
        }

        /// <summary>先关闭作用域再取消所有任务。取消回调不能再向此处登记任务，所属调度器不受影响。</summary>
        /// <exception cref="AggregateException">多个取消通知抛错。仅一个失败时抛出原异常。</exception>
        public void Dispose()
        {
            if (IsDisposed)
            {
                return;
            }

            IsDisposed = true;
            CancelAll();
        }

        /// <summary>解除仍归属于本范围的任务与名称占用，不移除已经被其他任务替换的同名条目。</summary>
        internal void Detach(TimerRun run)
        {
            if (!ReferenceEquals(run.Scope, this))
            {
                return;
            }

            if (run.Name != null && _names.TryGetValue(run.Name, out var current) && ReferenceEquals(current, run))
            {
                _names.Remove(run.Name);
            }

            _runs.Remove(run);
            run.Scope = null;
            run.Name = null;
        }

        /// <summary>拒绝空白名称，避免命名入口与匿名任务混用。</summary>
        private static void ValidateName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("Timer name cannot be empty.", nameof(name));
            }
        }

        /// <summary>拒绝已关闭范围、已关闭的绑定内核，以及默认范围捕获的旧执行会话。</summary>
        private void ThrowIfUnavailable()
        {
            if (IsDisposed)
            {
                throw new ObjectDisposedException(nameof(TimerScope));
            }

            if (_scheduler != null)
            {
                if (_scheduler.IsDisposed)
                {
                    throw new ObjectDisposedException(nameof(TimerScheduler));
                }
            }
            else if (!ReferenceEquals(_session, SingletonSessionState.ExecutionSession))
            {
                throw new InvalidOperationException("Timer scope belongs to an earlier execution session.");
            }
        }
    }
}
