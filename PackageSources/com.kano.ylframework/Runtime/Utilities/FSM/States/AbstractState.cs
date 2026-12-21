namespace YLFramework.FSM
{
    /// <summary>为自定义状态保存注册上下文，并将状态机回调转发给可重写的方法。</summary>
    /// <typeparam name="TStateId">所属状态机使用的状态标识类型。</typeparam>
    /// <remarks>除 Init 和 DeInit 外，各生命周期钩子均有默认实现，无需调用基类。驱动回调中可切换状态，条件、进入和退出回调中不可重入切换。</remarks>
    public abstract class AbstractState<TStateId> : IState<TStateId>
    {
        /// <summary>所属状态机；注册后可用，回收后为 null。</summary>
        protected Fsm<TStateId> StateMachine;

        /// <summary>本次注册使用的状态标识，基类清理后恢复为默认值。</summary>
        protected TStateId StateId;

        /// <summary>状态机宿主；可能为 null（未 Init 或传入 null）。</summary>
        protected IFsmOwner Owner;

        /// <inheritdoc />
        /// <remarks>重写时先调用基类实现，再使用本次注入的 StateMachine、StateId 和 Owner。</remarks>
        public virtual void Init(Fsm<TStateId> machine, TStateId id, IFsmOwner owner)
        {
            StateMachine = machine;
            StateId = id;
            Owner = owner;
        }

        /// <inheritdoc />
        /// <remarks>若清理需要注册上下文，先完成派生类清理，再在 finally 中调用基类清空引用。</remarks>
        public virtual void DeInit()
        {
            StateMachine = null;
            StateId = default;
            Owner = null;
        }

        /// <inheritdoc />
        bool IState<TStateId>.Condition()
        {
            return OnCondition();
        }

        /// <inheritdoc />
        void IState<TStateId>.Enter()
        {
            OnEnter();
        }

        /// <inheritdoc />
        void IState<TStateId>.Update()
        {
            OnUpdate();
        }

        /// <inheritdoc />
        void IState<TStateId>.LateUpdate()
        {
            OnLateUpdate();
        }

        /// <inheritdoc />
        void IState<TStateId>.FixedUpdate()
        {
            OnFixedUpdate();
        }

        /// <summary>状态机运行且当前状态为此实例时，接收状态机转发的 OnGUI。基类留空。</summary>
        public virtual void OnGUI()
        {
        }

        /// <inheritdoc />
        void IState<TStateId>.Exit()
        {
            OnExit();
        }

        /// <summary>作为切换目标时决定是否接受切入，启动和原地恢复时不检查。</summary>
        /// <returns>默认返回 true，重写后可返回 false 拒绝本次切换。</returns>
        protected virtual bool OnCondition()
        {
            return true;
        }

        /// <summary>启动、恢复或切换进入本状态时准备本次运行所需的数据。</summary>
        protected virtual void OnEnter()
        {
        }

        /// <summary>运行中处理一次 Update，可同步切换状态，计时在回调之后结算。</summary>
        protected virtual void OnUpdate()
        {
        }

        /// <summary>运行中处理一次 LateUpdate，使用本次驱动时的当前状态。</summary>
        protected virtual void OnLateUpdate()
        {
        }

        /// <summary>运行中处理一次 FixedUpdate，不累计 Update 帧数或秒数。</summary>
        protected virtual void OnFixedUpdate()
        {
        }

        /// <summary>切出或暂停时结束本次运行，之后仍可能重新进入。</summary>
        protected virtual void OnExit()
        {
        }

        /// <summary>请求切换到不同的已注册状态。</summary>
        /// <param name="stateId">目标状态标识，不能为 null。</param>
        /// <returns>切换成功时为 true，未绑定、未运行、重入、同一状态或目标不可进入时为 false。</returns>
        protected bool ChangeState(TStateId stateId)
        {
            return StateMachine != null && StateMachine.ChangeState(stateId);
        }

        /// <summary>请求切换状态，可选择重新进入当前状态。</summary>
        /// <param name="stateId">目标状态标识，不能为 null。</param>
        /// <param name="reenterCurrentState">同一状态时设为 true 仍检查条件并执行退出和进入。</param>
        /// <returns>切换成功时为 true，未绑定或状态机拒绝请求时为 false。</returns>
        protected bool ChangeState(TStateId stateId, bool reenterCurrentState)
        {
            return StateMachine != null && StateMachine.ChangeState(stateId, reenterCurrentState);
        }

        /// <summary>所属状态机当前状态的累计秒数，未绑定时为 0，不单独跟踪本实例。</summary>
        protected float SecondsInState => StateMachine != null ? StateMachine.SecondsOfCurrentState : 0f;

        /// <summary>所属状态机当前状态的 Update 帧序号，首帧为 1，未绑定时为 0。</summary>
        protected long FramesInState => StateMachine != null ? StateMachine.FrameCountOfCurrentState : 0;

        /// <summary>按业务类型读取当前宿主。</summary>
        /// <typeparam name="TOwner">实现宿主接口的具体引用类型。</typeparam>
        /// <returns>兼容的宿主引用，未绑定或类型不符时为 null。</returns>
        protected TOwner GetOwner<TOwner>() where TOwner : class, IFsmOwner
        {
            return Owner as TOwner;
        }
    }
}
