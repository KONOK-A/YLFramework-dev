using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using UnityEngine;
using YLFramework.Pooling;

namespace YLFramework.FSM
{
    /// <summary>由业务代码注册状态、显式切换并转发更新的轻量状态机。</summary>
    /// <typeparam name="TStateId">用作字典键的非空标识类型，常用枚举或字符串。</typeparam>
    /// <remarks>
    /// <para>直接构造的实例用 <see cref="Dispose"/> 结束，通过 <see cref="Allocate"/> 借出的实例用 <see cref="RecycleToCache"/> 归还。</para>
    /// <para>可先调用 Init 绑定宿主，再用 AddState 或 State 注册状态，SetUp 成功后自行驱动更新。此类型不读取配置式状态机资产。</para>
    /// <para>初始化、条件、退出、切换通知和进入回调期间，启动、切换、暂停和两个恢复入口均返回 false。
    /// 驱动回调可以同步切换状态，须等回调退出后再释放或归还。回调抛错不会撤销业务侧的副作用。</para>
    /// </remarks>
    public class Fsm<TStateId> : IDisposable, IOfPool, IPoolType, IPoolBorrower<Fsm<TStateId>>, IPoolReturnGuard
    {
        PoolOrigin<Fsm<TStateId>> IPoolBorrower<Fsm<TStateId>>.Origin
        {
            get; set;
        }

        /// <summary>当前运行状态（NotStart / Running / Stop）。其中 Stop 表示已暂停而非终止。</summary>
        public MachineState MachineState { get; private set; } = MachineState.NotStart;

        /// <summary>当前状态标识，初次 Enter 期间已可读，尚未选择状态或清理后为默认值。</summary>
        public TStateId CurrentStateId
        {
            get; private set;
        }

        /// <summary>最近一次已提交切换之前的状态 ID，只保留一层历史。初始化后为起始状态，回收后为默认值。</summary>
        /// <remarks>指定目标的 Continue 也会提交切换。提交前失败则保持原值，提交后即使通知或进入回调抛错也不会回滚。</remarks>
        public TStateId PreviousStateId
        {
            get; private set;
        }

        /// <summary>当前状态实例，启动时在 Enter 前设置，启动失败时清空，暂停期间保留。</summary>
        public IState<TStateId> CurrentState
        {
            get; private set;
        }

        /// <summary>
        /// 上一个状态实例，由 PreviousStateId 解析得到；未启动（NotStart）或无法解析时为 null。
        /// 仅一层 Previous，不提供历史栈。
        /// </summary>
        public IState<TStateId> PreviousState =>
            MachineState == MachineState.NotStart ? null : GetState(PreviousStateId);

        /// <summary>已注册状态数量。</summary>
        public int StateCount => _statesById.Count;

        /// <summary>是否处于运行中（MachineState == Running）。</summary>
        public bool IsRunning => MachineState == MachineState.Running;

        /// <summary>是否处于暂停状态（MachineState == Stop）；暂停不是终止，可通过 Continue 恢复。</summary>
        public bool IsPaused => MachineState == MachineState.Stop;

        /// <summary>当前状态的 Update 帧序号，从 1 开始，回调正常返回后按 <see cref="Update"/> 的规则递增。</summary>
        public long FrameCountOfCurrentState { get; private set; } = 1;

        /// <summary>当前状态累计运行的秒数，仅在 Update 中累加 Time.deltaTime。</summary>
        /// <remarks>只有回调结束时仍在运行且状态实例与开始时相同才累加。暂停不计时，无参 Continue 保留累计值。
        /// 指定目标的 Continue 提交后会重置计时，即使目标与原状态相同。</remarks>
        public float SecondsOfCurrentState
        {
            get; private set;
        }

        /// <summary>切换提交后同步通知监听者，依次传入上一状态和当前状态的标识。</summary>
        /// <remarks>ChangeState 和带目标的 Continue 更新状态后、重置计时前调用。启动和原地恢复不触发。用 -= 退订，清理时置空。
        /// 通知期间不能再次切换。监听抛错会中断后续监听，但仍重置计时并执行 Enter，两者都抛错时传播 Enter 的异常。</remarks>
        public Action<TStateId, TStateId> OnStateChanged
        {
            get; set;
        }

        private IFsmOwner Owner
        {
            get; set;
        }

        private readonly Dictionary<TStateId, IState<TStateId>> _statesById = new();

        // 状态初始化或切换期间不能重入启动、切换、暂停或恢复。
        private bool _isTransitioning;

        // 驱动回调允许切换状态，但不能在回调中结束本次使用。
        private int _callbackDepth;

        private bool _isRecycling;
        private bool _isDisposed;

        // 回收时先摘除全部状态引用，再执行 DeInit 回调，避免 DeInit 异常留下半清理对象
        private readonly List<IState<TStateId>> _recycleBuffer = new();

        /// <summary>更新业务宿主，并同步重新初始化全部已注册状态。</summary>
        /// <param name="owner">传给每个状态的宿主，传 null 可解除绑定。</param>
        /// <returns>原状态机，便于继续注册状态。</returns>
        /// <remarks>先更新宿主，再实时遍历状态表。回调中不要修改状态表或递归绑定。初始化失败会中断遍历，已更新的宿主和状态不回滚。</remarks>
        /// <exception cref="ObjectDisposedException">状态机正在清理或普通实例已释放。</exception>
        public Fsm<TStateId> Init(IFsmOwner owner)
        {
            ThrowIfClosed();
            Owner = owner;
            foreach (var pair in _statesById)
            {
                InitializeState(pair.Value, pair.Key);
            }
            return this;
        }

        private void InitializeState(IState<TStateId> state, TStateId id)
        {
            // 切换回调中允许注册状态，嵌套初始化完成后仍须保留外层保护。
            bool wasTransitioning = _isTransitioning;
            _isTransitioning = true;
            try
            {
                state.Init(this, id, Owner);
            }
            finally
            {
                _isTransitioning = wasTransitioning;
            }
        }

        private void ThrowIfClosed()
        {
            if (_isDisposed || _isRecycling)
            {
                throw new ObjectDisposedException(nameof(Fsm<TStateId>));
            }
        }

        /// <summary>从未启动状态进入已注册的起始状态，不检查其 Condition。</summary>
        /// <param name="startStateId">起始状态标识，同时作为首次切换前的上一状态标识。</param>
        /// <returns>进入成功后返回 true，已启动、正在清理、重入或未找到状态时返回 false。</returns>
        /// <remarks>Enter 成功后才进入 Running。若 Enter 抛错，清空当前状态和两个标识，保留状态表以便重试。</remarks>
        /// <exception cref="ArgumentNullException">查表时状态标识为 null。</exception>
        public bool SetUp(TStateId startStateId)
        {
            if (MachineState != MachineState.NotStart || _isTransitioning || _isRecycling)
            {
                return false;
            }
            var startState = GetState(startStateId);
            if (startState == null)
            {
                return false;
            }
            // 首次 Enter 要能读取当前状态与起始计时，但还不能驱动更新。成功后才切到 Running。
            FrameCountOfCurrentState = 1;
            SecondsOfCurrentState = 0.0f;
            PreviousStateId = startStateId;
            CurrentStateId = startStateId;
            CurrentState = startState;
            _isTransitioning = true;
            try
            {
                startState.Enter();
            }
            catch
            {
                // 启动失败：回滚启动数据，保持干净的 NotStart 以便重试；异常继续向上传播
                CurrentState = null;
                CurrentStateId = default;
                PreviousStateId = default;
                throw;
            }
            finally
            {
                _isTransitioning = false;
            }
            MachineState = MachineState.Running;
            return true;
        }

        /// <summary>按新标识登记状态并立即初始化，允许在运行中追加。</summary>
        /// <param name="id">当前状态机中唯一的标识。</param>
        /// <param name="state">业务持有的状态，避免同一实例重复注册到不同位置。</param>
        /// <returns>注册并初始化成功时为 true，标识重复或正在清理时为 false。</returns>
        /// <remarks>登记在 Init 之前，便于初始化时查询自身。若 Init 抛错，撤销此次登记并传播异常，不调用 DeInit。</remarks>
        /// <exception cref="ArgumentNullException">尝试注册的标识或状态为 null。</exception>
        /// <exception cref="ObjectDisposedException">普通实例已释放。</exception>
        public bool AddState(TStateId id, IState<TStateId> state)
        {
            // 回收清理期间拒绝注册，避免污染即将入池的实例
            if (_isRecycling)
            {
                return false;
            }
            ThrowIfClosed();
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state),
                    $"[FSM<{typeof(TStateId).Name}>] AddState 的 state 不能为 null。");
            }
            if (!_statesById.TryAdd(id, state))
            {
                return false;
            }
            try
            {
                InitializeState(state, id);
            }
            catch
            {
                // 初始化失败时不保留未就绪的状态
                _statesById.Remove(id);
                throw;
            }
            return true;
        }

        /// <summary>取得已注册的委托状态，标识不存在时创建并注册。</summary>
        /// <param name="stateId">要配置的状态标识。</param>
        /// <returns>已有或新建的委托状态，标识已绑定其他状态类型时为 null。</returns>
        /// <remarks>仅检查是否存在时请用 <see cref="HasState"/>，查询任意状态类型请用 <see cref="TryGetState"/>。</remarks>
        /// <exception cref="ArgumentNullException">查表时状态标识为 null。</exception>
        /// <exception cref="ObjectDisposedException">状态机正在清理或普通实例已释放。</exception>
        public CustomState<TStateId> State(TStateId stateId)
        {
            ThrowIfClosed();
            var state = GetState(stateId);
            if (state != null)
            {
                return state as CustomState<TStateId>;
            }
            var created = new CustomState<TStateId>();
            AddState(stateId, created);
            return created;
        }

        /// <summary>只检查状态是否已注册，不创建或初始化状态。</summary>
        /// <param name="stateId">查询的状态标识。</param>
        /// <returns>状态表中已有该标识时为 true。</returns>
        /// <exception cref="ArgumentNullException">查表时状态标识为 null。</exception>
        public bool HasState(TStateId stateId)
        {
            return _statesById.ContainsKey(stateId);
        }

        /// <summary>尝试获取状态，不创建、不转换。</summary>
        /// <param name="stateId">状态 ID。</param>
        /// <param name="state">获取到的状态；不存在时为 null。</param>
        /// <returns>存在返回 true。</returns>
        /// <exception cref="ArgumentNullException">状态标识为 null。</exception>
        public bool TryGetState(TStateId stateId, out IState<TStateId> state)
        {
            return _statesById.TryGetValue(stateId, out state);
        }

        /// <summary>驱动当前状态的 FixedUpdate；仅 Running 时生效。回调内切换状态会立即生效。</summary>
        public void FixedUpdate()
        {
            if (MachineState != MachineState.Running)
            {
                return;
            }

            _callbackDepth++;
            try
            {
                CurrentState?.FixedUpdate();
            }
            finally
            {
                _callbackDepth--;
            }
        }

        /// <summary>运行时驱动当前状态一次，回调正常结束后结算帧序号和 Time.deltaTime。</summary>
        /// <remarks>仅当仍在运行且当前实例与回调开始时相同时累加。期间重进同一实例、切走又切回或暂停后原地恢复仍可能计入。</remarks>
        public void Update()
        {
            if (MachineState != MachineState.Running)
            {
                return;
            }

            var stateAtFrameStart = CurrentState;
            _callbackDepth++;
            try
            {
                CurrentState?.Update();
            }
            finally
            {
                _callbackDepth--;
            }
            // 按回调结束时的状态实例归属本帧时间。若中途切出又切回同一实例且仍在运行，本帧也会计入。
            if (MachineState == MachineState.Running && ReferenceEquals(CurrentState, stateAtFrameStart))
            {
                FrameCountOfCurrentState++;
                SecondsOfCurrentState += Time.deltaTime;
            }
        }

        /// <summary>驱动当前状态的 LateUpdate；仅 Running 时生效，执行的是调用时的最新 CurrentState。</summary>
        public void LateUpdate()
        {
            if (MachineState != MachineState.Running)
            {
                return;
            }

            _callbackDepth++;
            try
            {
                CurrentState?.LateUpdate();
            }
            finally
            {
                _callbackDepth--;
            }
        }

        /// <summary>驱动当前状态的 OnGUI；仅 Running 时生效，执行的是调用时的最新 CurrentState。</summary>
        public void OnGUI()
        {
            if (MachineState != MachineState.Running)
            {
                return;
            }

            _callbackDepth++;
            try
            {
                CurrentState?.OnGUI();
            }
            finally
            {
                _callbackDepth--;
            }
        }

        /// <summary>从暂停状态重新进入原状态，延续计时，不检查条件或触发切换通知。</summary>
        /// <returns>恢复成功返回 true，未暂停、正在清理或重入时返回 false。</returns>
        /// <remarks>Enter 成功后才提交 Running。若抛错则保持暂停和原有计时，可以重试。</remarks>
        public bool Continue()
        {
            if (MachineState != MachineState.Stop || _isTransitioning || _isRecycling)
            {
                return false;
            }

            _isTransitioning = true;
            try
            {
                CurrentState?.Enter();
            }
            finally
            {
                _isTransitioning = false;
            }
            MachineState = MachineState.Running;
            return true;
        }

        /// <summary>从暂停状态切换到指定目标，即使目标是原状态也会检查条件并重置计时。</summary>
        /// <param name="stateId">已注册的目标状态标识。</param>
        /// <returns>切换完成时为 true，未暂停、正在清理、重入、目标不存在或条件不通过时为 false。</returns>
        /// <remarks>条件通过后提交 Running 和目标状态，通知监听者，再重置计时并进入。此后抛错不会恢复暂停状态，详见 <see cref="OnStateChanged"/>。</remarks>
        /// <exception cref="ArgumentNullException">查表时状态标识为 null。</exception>
        public bool Continue(TStateId stateId)
        {
            if (MachineState != MachineState.Stop || _isTransitioning || _isRecycling)
            {
                return false;
            }

            var nextState = GetState(stateId);
            if (nextState == null || !EvaluateCondition(nextState))
            {
                return false;
            }

            MachineState = MachineState.Running;
            _isTransitioning = true;
            try
            {
                // Pause 已完成旧状态的 Exit，这次只提交目标并进入。
                CommitTransition(nextState, stateId, exitCurrentState: false);
            }
            finally
            {
                _isTransitioning = false;
            }

            return true;
        }

        /// <summary>在运行中检查目标条件，退出当前状态后提交切换。</summary>
        /// <param name="newStateId">目标状态标识，不能为 null。</param>
        /// <param name="reenterCurrentState">默认忽略同一状态，设为 true 时仍执行条件检查、退出、通知和进入。</param>
        /// <returns>切换完成返回 true，未运行、重入、忽略同一状态、目标不存在或条件不通过时返回 false。</returns>
        /// <remarks>
        /// <para>Condition 或 Exit 抛错时仍保留当前状态、上一状态和计时。退出成功后更新两个状态标识和当前实例。</para>
        /// <para>提交后先触发 <see cref="OnStateChanged"/>，再重置计时并进入目标。Enter 抛错时仍保持运行，可显式重进目标。</para>
        /// </remarks>
        /// <exception cref="NullReferenceException">引用类型的目标标识为 null 且已进入相等性判断。</exception>
        /// <exception cref="ArgumentNullException">查表时可空值类型的标识没有值。</exception>
        public bool ChangeState(TStateId newStateId, bool reenterCurrentState = false)
        {
            if (MachineState != MachineState.Running)
            {
                return false;
            }

            if (_isTransitioning)
            {
                return false;
            }

            if (newStateId.Equals(CurrentStateId) && !reenterCurrentState)
            {
                return false;
            }

            var nextState = GetState(newStateId);
            if (nextState == null || !EvaluateCondition(nextState))
            {
                return false;
            }

            _isTransitioning = true;
            try
            {
                CommitTransition(nextState, newStateId, exitCurrentState: true);
            }
            finally
            {
                _isTransitioning = false;
            }

            return true;
        }

        /// <summary>退出当前状态并暂停，保留当前状态引用和计时。</summary>
        /// <returns>暂停成功时为 true，未运行或正在初始化、切换时为 false。</returns>
        /// <remarks>Exit 抛错时维持运行状态，可以重试。暂停后可原地恢复或恢复到指定目标。</remarks>
        public bool Pause()
        {
            if (MachineState != MachineState.Running || _isTransitioning)
            {
                return false;
            }
            _isTransitioning = true;
            try
            {
                CurrentState?.Exit();
            }
            finally
            {
                _isTransitioning = false;
            }
            MachineState = MachineState.Stop;
            return true;
        }

        /// <summary>从对象池借用状态机，使用完由调用方在回调之外调用 <see cref="RecycleToCache"/>。</summary>
        /// <returns>需要重新注册状态并启动的实例，归还后不得再使用旧引用。</returns>
        public static Fsm<TStateId> Allocate() => SafeObjectPool<Fsm<TStateId>>.Instance.Allocate();

        /// <summary>结束直接构造的状态机，退出运行中的状态后摘除并清理全部状态。</summary>
        /// <remarks>Exit 抛错时尚未释放。退出成功后实例关闭，重复释放无效。各状态的 DeInit 依次尝试，最后传播首个异常。</remarks>
        /// <exception cref="InvalidOperationException">对象来自池，或在尚未关闭的状态机的生命周期回调中尝试释放。</exception>
        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }
            if (((IPoolBorrower<Fsm<TStateId>>)this).Origin.WasPooled)
            {
                throw new InvalidOperationException("[FSM] 池借用须归还原池或结束对应租约。");
            }
            ClearStates(dispose: true);
        }

        // 原池已接管归还。退出或清理失败时由池隔离该实例，业务仍需处理未释放的外部资源。
        void IOfPool.OnRecycle() => ClearStates(dispose: false);

        /// <summary>普通释放和归还共用同一清理顺序，只有普通实例需要永久关闭。</summary>
        private void ClearStates(bool dispose)
        {
            ThrowIfInCallback();
            _isRecycling = true;
            try
            {
                // Exit 失败时保留状态表和上下文，不能在状态仍运行时继续 DeInit。
                Pause();

                // 退出成功后普通对象即关闭，即使后续 DeInit 抛错也不重新开放。
                _isDisposed = dispose;

                // 先摘除所有状态，再执行用户回调，避免某个 DeInit 抛错后状态机还挂着一部分旧引用。
                _recycleBuffer.Clear();
                foreach (var pair in _statesById)
                {
                    _recycleBuffer.Add(pair.Value);
                }
                Owner = null;
                CurrentState = null;
                _statesById.Clear();
                CurrentStateId = default;
                PreviousStateId = default;
                OnStateChanged = null;
                FrameCountOfCurrentState = 1;
                SecondsOfCurrentState = 0.0f;
                MachineState = MachineState.NotStart;
                _isTransitioning = false;
                _callbackDepth = 0;

                // 继续清理其余状态；只向上传播第一个异常
                Exception firstError = null;
                foreach (var state in _recycleBuffer)
                {
                    if (state == null)
                    {
                        continue;
                    }

                    try
                    {
                        state.DeInit();
                    }
                    catch (Exception ex)
                    {
                        firstError ??= ex;
                    }
                }
                _recycleBuffer.Clear();

                if (firstError != null)
                {
                    ExceptionDispatchInfo.Capture(firstError).Throw();
                }
            }
            finally
            {
                _isRecycling = false;
            }
        }

        /// <inheritdoc />
        public bool IsRecycled
        {
            get; set;
        }

        /// <summary>将 Allocate 借出的状态机交还原池，退出当前状态并清除本次登记。</summary>
        /// <remarks>回调期间拒绝归还，待回调结束后可再试。池接管后若退出或清理抛错，实例会被隔离，不要重试或继续使用。</remarks>
        /// <exception cref="InvalidOperationException">处于生命周期回调中、实例未经池借出或借用仍由租约持有。</exception>
        public void RecycleToCache()
        {
            ThrowIfInCallback();
            SafeObjectPool<Fsm<TStateId>>.RecycleOriginal(this);
        }

        // 直接归还原池和释放租约也要在池消费本次借用前检查，拒绝后调用方仍可在回调外归还。
        void IPoolReturnGuard.ValidateReturn() => ThrowIfInCallback();

        private void ThrowIfInCallback()
        {
            if (_isTransitioning || _isRecycling || _callbackDepth > 0)
            {
                throw new InvalidOperationException(
                    $"[FSM<{typeof(TStateId).Name}>] 生命周期回调中不能释放或回收状态机。");
            }
        }

        /// <summary>在切换提交之前单独保护条件求值，防止目标条件重入时改变外层调用正在检查的状态。</summary>
        private bool EvaluateCondition(IState<TStateId> state)
        {
            _isTransitioning = true;
            try
            {
                return state.Condition();
            }
            finally
            {
                _isTransitioning = false;
            }
        }

        /// <summary>在调用方的切换保护内提交目标状态，并在通知失败时仍尝试重置计时和进入目标。</summary>
        private void CommitTransition(IState<TStateId> nextState, TStateId nextStateId, bool exitCurrentState)
        {
            if (exitCurrentState)
            {
                CurrentState?.Exit();
            }
            PreviousStateId = CurrentStateId;
            CurrentState = nextState;
            CurrentStateId = nextStateId;
            try
            {
                OnStateChanged?.Invoke(PreviousStateId, CurrentStateId);
            }
            finally
            {
                // 监听者已经看到了新状态。即使通知失败，也要重置计时并尝试 Enter。
                FrameCountOfCurrentState = 1;
                SecondsOfCurrentState = 0.0f;
                CurrentState?.Enter();
            }
        }

        /// <summary>按 ID 查询已注册状态，不存在时返回 null，不创建状态。</summary>
        private IState<TStateId> GetState(TStateId stateType)
        {
            return _statesById.GetValueOrDefault(stateType);
        }
    }
}
