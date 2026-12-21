using System;
using System.Threading;
using DG.Tweening;
using YLFramework.Actions;

namespace YLFramework.Integrations.DOTween
{
    /// <summary>把一个独占持有的 Tween 桥接到 ActionKit 动作生命周期。</summary>
    /// <remarks>
    /// 使用工程须安装 DOTween Standard 1.2.825，定义 DOTWEEN，并显式引用 YLFramework.Actions.DOTween。
    /// 绑定或启动必须使用 Unity 主线程及原始 UnitySynchronizationContext；Tween 由 DOTween 驱动，不由动作时间增量推进。
    /// Tween 正常完成才算动作完成；未完成的 Kill(false) 或归属标记丢失会取消动作。
    /// 取消不触发正常完成；仅向 Unity 上下文延迟投递 Kill(false)，不保证立即终止或终止已失去归属的外部 Tween。
    /// </remarks>
    public class DOTweenAction : IAction, IActionExecutionVersion
    {
        private static readonly ActionPool<DOTweenAction> _pool = new ActionPool<DOTweenAction>(() => new DOTweenAction(), null, 10);
        private Func<Tween> _tweenGetter;
        private TweenLease _lease;
        private ulong _executionVersion;
        private bool _isPaused;
        private bool _isBound;
        private bool _hasBoundStarted;
        private static int _mainThread;
        ulong IActionExecutionVersion.ExecutionVersion => _executionVersion;

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void CaptureMainThread() => _mainThread = Thread.CurrentThread.ManagedThreadId;
#if UNITY_EDITOR
        // 在编辑器加载时补充尚未进入运行会话的线程标识。
        [UnityEditor.InitializeOnLoadMethod]
        private static void CaptureEditorThread() => CaptureMainThread();
#endif

        // 仅比较上下文实例或名称不能排除跨线程转交和仿冒类型。延迟清理必须能回到实际的 Unity 主线程。
        private static SynchronizationContext RequireContext()
        {
            var context = SynchronizationContext.Current;
            var type = context?.GetType();
            if (Thread.CurrentThread.ManagedThreadId != _mainThread || type == null ||
                type.FullName != "UnityEngine.UnitySynchronizationContext" ||
                type.Assembly != typeof(UnityEngine.Object).Assembly || !type.IsSealed)
            {
                throw new InvalidOperationException("DOTween actions require the Unity main thread and its original UnitySynchronizationContext.");
            }

            return context;
        }

        private DOTweenAction()
        {
        }

        /// <summary>分配尚未启动的池化动作，每次启动时才调用工厂创建 Tween。</summary>
        /// <param name="tweenGetter">每轮提供新的独立根 Tween。动作接管本轮执行与取消，不能复用已 Kill 的实例。</param>
        /// <returns>可独立启动或加入组合的动作，释放后不得继续使用原引用。</returns>
        /// <exception cref="ArgumentNullException">工厂为 null。工厂返回值在启动时才校验。</exception>
        /// <inheritdoc cref="OnFinish" />
        public static DOTweenAction Allocate(Func<Tween> tweenGetter)
        {
            if (tweenGetter == null)
            {
                throw new ArgumentNullException(nameof(tweenGetter));
            }

            var action = _pool.Allocate();
            action.ActionId = ActionKit.IdGenerator++;
            action.IsDeinitialized = false;
            action.Reset();
            action._isBound = false;
            action._hasBoundStarted = false;
            action._tweenGetter = tweenGetter;
            return action;
        }

        /// <summary>暂停本轮正在播放的 Tween，解除暂停时只恢复由此动作暂停的 Tween。</summary>
        /// <inheritdoc cref="OnFinish" />
        public bool IsPaused
        {
            get => _isPaused;
            set
            {
                _isPaused = value;
                _lease?.SetPaused(value);
            }
        }
        /// <summary>动作是否已释放。为 true 时本轮立即失效，Tween 的延迟清理可能尚未执行。</summary>
        /// <inheritdoc cref="OnFinish" />
        public bool IsDeinitialized
        {
            get; set;
        }
        /// <summary>本次从池中分配动作的标识，用于阻止旧回调操作重新分配的动作。</summary>
        /// <inheritdoc cref="OnFinish" />
        public ulong ActionId
        {
            get; set;
        }
        /// <summary>动作的执行阶段。Tween 完成时先标记 Finished，正常结束钩子由动作执行流程调用。</summary>
        /// <inheritdoc cref="OnFinish" />
        public ActionStatus Status
        {
            get; set;
        }

        /// <summary>立即恢复 NotStart 并保留 getter。首次启动前保留预绑定，启动后重置单次绑定再 Start 会取消。Kill 通过 Post 延后。</summary>
        /// <inheritdoc cref="OnFinish" />
        public void Reset()
        {
            _executionVersion++;
            Status = ActionStatus.NotStart;
            _isPaused = false;
            // 组合动作在首次启动前会重置子动作；保留原绑定，不重新占用 Tween。
            if (_isBound && !_hasBoundStarted && _lease != null)
            {
                _lease.RebaseVersion(_executionVersion);
                return;
            }
            Release(true);
        }

        /// <summary>立即标记 IsDeinitialized、清空 getter 并排队回收，不触发正常完成。仍持有的 Tween 通过 Post 延后终止。</summary>
        /// <inheritdoc cref="OnFinish" />
        public void Deinit()
        {
            if (IsDeinitialized)
            {
                return;
            }

            IsDeinitialized = true;
            _tweenGetter = null;
            try
            {
                Release(true);
            }
            finally
            {
                ActionQueue.AddCallback(new ActionQueueRecycleCallback<DOTweenAction>(_pool, this));
            }
        }

        private void Release(bool kill)
        {
            var lease = _lease;
            _lease = null;
            lease?.Close(kill);
        }

        /// <summary>首先校验 Unity 主线程和上下文，再调用工厂创建 Tween 或只复用预绑定的原生命周期，从头播放。</summary>
        /// <exception cref="InvalidOperationException">当前线程或上下文不符合要求，或工厂返回已终止或被占用的 Tween。</exception>
        /// <exception cref="ArgumentNullException">工厂返回 null。</exception>
        /// <exception cref="AggregateException">启动失败且随后的清理也抛出异常。</exception>
        /// <inheritdoc cref="OnFinish" />
        public void OnStart()
        {
            var context = RequireContext();
            if (_isBound)
            {
                var bound = _lease;
                if (bound == null || !IsCurrent(bound))
                {
                    Deinit();
                    return;
                }
                _hasBoundStarted = true;
                try
                {
                    bound.Restart();
                    if (IsCurrent(bound))
                    {
                        bound.SetPaused(_isPaused);
                    }
                }
                catch (Exception original)
                {
                    if (IsCurrent(bound))
                    {
                        try
                        {
                            Deinit();
                        }
                        catch (Exception cleanup)
                        {
                            throw new AggregateException(original, cleanup);
                        }
                    }
                    throw;
                }
                return;
            }
            var lease = new TweenLease(this, context);
            _lease = lease;
            try
            {
                // 工厂可能同步重置或释放动作，甚至开始下一轮。先登记本轮租约，再由 Attach 接手迟到的返回值。
                lease.Attach(_tweenGetter());
                if (!IsCurrent(lease))
                {
                    return;
                }

                lease.Restart();
                if (IsCurrent(lease))
                {
                    lease.SetPaused(_isPaused);
                }
            }
            catch (Exception original)
            {
                if (IsCurrent(lease))
                {
                    try
                    {
                        Deinit();
                    }
                    catch (Exception cleanup)
                    {
                        throw new AggregateException(original, cleanup);
                    }
                }
                throw;
            }
        }

        /// <summary>复核 Tween 的完成状态和持有标记，补查未收到回调的终止情况。</summary>
        /// <param name="dt">执行器传入的秒数增量，适配器不使用它推进 Tween。</param>
        /// <inheritdoc cref="OnFinish" />
        public void OnExecute(float dt) => _lease?.Poll();
        /// <summary>正常结束时只移除本轮回调，不 Kill Tween。工厂保留到 Deinit，自动回收由 Tween 自身配置决定。</summary>
        /// <remarks>
        /// 只接管独立根 Tween 或 DG.Tweening.Sequence 本身，不支持内部子 Tween。播放时钟由 DOTween 控制。
        /// 绑定和启动要求 Unity 主线程及原始 UnitySynchronizationContext，不支持自定义同步 Post 或人工 pump。
        /// 校验失败时不调用 factory、不 Pause Tween。
        /// <para>ToAction 只预绑定一次。外部暂停不会完成动作，恢复动作只会继续由它暂停的播放。
        /// 取消或重置时，实际 Kill(false) 通过 Post 延后。在此之前保留占用标记（pending marker），阻止其他动作接管。
        /// 清理时会在主线程再次确认归属。Shutdown 不保证同步物理 Kill，遇到 Domain Reload、投递未执行或归属不明时不保证物理清理。</para>
        /// <para>onComplete 和 onKill 为多播委托，safeMode 也无法隔离每个回调的异常。
        /// 外部改写回调后，适配器不能完全区分完成与终止的先后顺序，前序回调抛错可能漏掉完成或取消信号。</para>
        /// </remarks>
        public void OnFinish() => Release(false);

        // 同时核对分配标识、执行版本和租约引用，隔离重入及池复用后的旧通知。
        private bool IsCurrent(TweenLease lease) => !IsDeinitialized && ActionId == lease.ActionId &&
            _executionVersion == lease.Version && ReferenceEquals(_lease, lease);

        // 为已有 Tween 建立首次执行的持有关系，并立即暂停它。
        internal static DOTweenAction Bind(Tween tween)
        {
            var context = RequireContext();
            ValidateTween(tween);
            var action = Allocate(() => tween);
            action._isBound = true;
            var lease = new TweenLease(action, context);
            action._lease = lease;
            try
            {
                lease.Attach(tween);
                tween.Pause();
            }
            catch
            {
                action.Deinit();
                throw;
            }
            return action;
        }

        internal static void ValidateTween(Tween tween)
        {
            if (tween == null)
            {
                throw new ArgumentNullException(nameof(tween));
            }

            if (!tween.IsActive())
            {
                throw new InvalidOperationException("A killed tween cannot be wrapped; create a new tween in the factory.");
            }

            if (tween.onKill == null)
            {
                return;
            }

            foreach (var callback in tween.onKill.GetInvocationList())
            {
                if (callback.Target is TweenLease)
                {
                    throw new InvalidOperationException("The tween is already owned by an active ActionKit execution.");
                }
            }
        }

        /// <summary>保存一次动作执行与 Tween 的持有标记、通知和延迟清理上下文。</summary>
        private sealed class TweenLease
        {
            internal readonly ulong ActionId;
            internal ulong Version
            {
                get; private set;
            }
            internal bool IsClosed;
            private DOTweenAction _target;
            private Tween _tween;
            private readonly TweenCallback _completedCallback;
            private readonly TweenCallback _killedCallback;
            private TweenCallback _verifiedKillCallback;
            private bool _isCompleted;
            private bool _isKilled;
            private bool _isPausedByAction;
            private readonly SynchronizationContext _context;

            internal TweenLease(DOTweenAction target, SynchronizationContext context)
            {
                _target = target;
                ActionId = target.ActionId;
                Version = target._executionVersion;
                _completedCallback = Completed;
                _killedCallback = Killed;
                _context = context;
            }

            // 首次启动前重置组合动作时，将原绑定同步到新的执行版本。
            internal void RebaseVersion(ulong version) => Version = version;

            // 附加自身回调；工厂返回前若已关闭租约，则接收后安排清理而不启动。
            internal void Attach(Tween tween)
            {
                ValidateTween(tween);
                _tween = tween;
                tween.onComplete += _completedCallback;
                tween.onKill += _killedCallback;
                if (IsClosed)
                {
                    _tween = null;
                    ScheduleKill(tween);
                }
            }

            // 以自身 onKill 委托确认当前活跃 Tween 仍保留本租约的持有标记。
            private bool HasMarker(Tween tween)
            {
                if (tween == null || !tween.IsActive() || tween.onKill == null)
                {
                    return false;
                }
                // 缓存已验证的委托引用，避免每帧分配调用列表。
                if (ReferenceEquals(tween.onKill, _verifiedKillCallback))
                {
                    return true;
                }

                if (Array.IndexOf(tween.onKill.GetInvocationList(), _killedCallback) < 0)
                {
                    return false;
                }

                _verifiedKillCallback = tween.onKill;
                return true;
            }
            // 只有未关闭且持有标记仍有效的租约可以操作 Tween。
            private bool Owns(Tween tween) => !IsClosed && HasMarker(tween);

            // 从头播放仍持有的 Tween，并复核同步回调后的终态。
            internal void Restart()
            {
                if (Owns(_tween))
                {
                    _isCompleted = false;
                    _tween.Restart();
                }
                Poll();
            }

            // 只转发自身可负责的暂停与恢复，不撤销外部暂停。
            internal void SetPaused(bool paused)
            {
                var tween = _tween;
                if (!Owns(tween))
                {
                    return;
                }

                if (paused)
                {
                    if (!tween.IsPlaying())
                    {
                        return;
                    }

                    _isPausedByAction = true;
                    tween.Pause();
                }
                else if (_isPausedByAction)
                {
                    _isPausedByAction = false;
                    tween.Play();
                }
            }

            private void Completed()
            {
                if (IsClosed)
                {
                    return;
                }

                _isCompleted = true;
                Deliver();
            }

            // 在终止回调中保留可观察的完成结果，再解除 Tween 引用并交付终态。
            private void Killed()
            {
                if (IsClosed)
                {
                    return;
                }

                var tween = _tween;
                // DOTween 1.2.825 在仍活跃时调用 onKill，随后重置完成状态与回调字段。
                if (Owns(tween) && tween.IsComplete())
                {
                    _isCompleted = true;
                }

                _tween = null;
                _isKilled = true;
                Deliver();
            }

            // 只向仍匹配的执行交付完成或取消，预绑定尚未启动时不交付成功。
            private void Deliver()
            {
                var target = _target;
                if (target == null || !target.IsCurrent(this))
                {
                    return;
                }

                if (target._isBound && !target._hasBoundStarted)
                {
                    if (_isKilled)
                    {
                        target.Deinit();
                    }

                    return;
                }
                if (_isCompleted)
                {
                    target.Finish();
                }
                else if (_isKilled)
                {
                    target.Deinit();
                }
            }

            // 在回调被覆盖等情况下补查完成状态与持有标记。
            internal void Poll()
            {
                if (IsClosed)
                {
                    return;
                }

                if (!_isCompleted && !_isKilled)
                {
                    var tween = _tween;
                    if (!Owns(tween))
                    {
                        _isKilled = true;
                    }
                    else if (tween.IsComplete())
                    {
                        _isCompleted = true;
                    }
                }
                Deliver();
            }

            // 关闭通知通道，对仍持有的 Tween 选择延迟终止或仅退订自身回调。
            internal void Close(bool kill)
            {
                if (IsClosed)
                {
                    return;
                }

                var tween = _tween;
                var owned = Owns(tween);
                IsClosed = true;
                _target = null;
                _tween = null;
                if (!owned)
                {
                    return; // 归属标记丢失时，对象可能已被回收并交给其他持有者。
                }

                if (kill)
                {
                    ScheduleKill(tween);
                }
                else
                {
                    tween.onComplete -= _completedCallback;
                    tween.onKill -= _killedCallback;
                }
            }

            private void ScheduleKill(Tween tween)
            {
                // 保留占用标记直到离开当前 DOTween 回调栈。对象可能已被回收重用，执行清理前再核对标记和其他持有者。
                _context.Post(_ =>
                {
                    if (Thread.CurrentThread.ManagedThreadId != _mainThread || !HasMarker(tween))
                    {
                        return;
                    }

                    foreach (var callback in tween.onKill.GetInvocationList())
                    {
                        if (callback.Target is TweenLease other && !ReferenceEquals(other, this))
                        {
                            return;
                        }
                    }

                    tween.onComplete -= _completedCallback;
                    tween.onKill -= _killedCallback;
                    tween.Kill(false);
                }, null);
            }
        }
    }

    /// <summary>DOTween 与 ActionKit 动作的桥接扩展。</summary>
    public static class ActionKitDOTweenExtension
    {
        /// <summary>在 Pause 前预绑定已有独立根 Tween，首次启动动作时从头播放。</summary>
        /// <param name="self">仍活跃且未被占用的根 Tween。首次启动即消耗绑定，Reset 后不可重新认领原生命周期。</param>
        /// <returns>单次绑定动作。首次启动前重置会保留绑定。已启动的动作在 Reset 后再 Start 取消本轮执行。</returns>
        /// <exception cref="ArgumentNullException">传入的 Tween 为 null。</exception>
        /// <exception cref="InvalidOperationException">线程或上下文不合要求，或 Tween 已终止或仍被其他动作占用。</exception>
        /// <inheritdoc cref="DOTweenAction.OnFinish" />
        public static IAction ToAction(this Tween self)
        {
            return DOTweenAction.Bind(self);
        }

        /// <summary>向动作序列追加工厂动作，执行到该步骤时才创建 Tween。</summary>
        /// <param name="self">接收并管理子动作的序列，不能为 null。</param>
        /// <param name="tweenGetter">每次执行时创建新的独占根 Tween 的工厂，播放时间模式由 DOTween 控制。</param>
        /// <returns>序列 Append 的结果。框架序列返回自身，追加被拒时会清理新分配的动作。</returns>
        /// <exception cref="ArgumentNullException">序列或工厂为 null。</exception>
        /// <inheritdoc cref="DOTweenAction.OnFinish" />
        public static ISequence DOTween(this ISequence self, Func<Tween> tweenGetter)
        {
            if (self == null)
            {
                throw new ArgumentNullException(nameof(self));
            }

            return ActionLease.AppendOwned(self, DOTweenAction.Allocate(tweenGetter));
        }
    }
}
