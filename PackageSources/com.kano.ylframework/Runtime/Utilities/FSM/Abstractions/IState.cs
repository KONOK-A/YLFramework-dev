namespace YLFramework.FSM
{
    /// <summary>定义由代码状态机注册、驱动和清理的单个状态。</summary>
    /// <typeparam name="TStateId">与所属状态机相同的状态标识类型。</typeparam>
    /// <remarks>一个实例同一时间应只对应一个注册位置。状态机保存引用并调用 DeInit，外部资源的最终释放由业务负责。</remarks>
    public interface IState<TStateId>
    {
        /// <summary>判断是否允许切换到此状态，不用于持续检查当前状态。</summary>
        /// <returns>允许切入时返回 true，返回 false 会阻止退出、切换通知和进入回调。</returns>
        /// <remarks>仅 ChangeState 和带目标的 Continue 在切入前询问。初次启动和原地恢复跳过此检查。</remarks>
        bool Condition();

        /// <summary>注册或重新绑定宿主时接收状态上下文，同一实例可能被多次初始化。</summary>
        /// <param name="machine">登记本状态的状态机，初始化期间拒绝启动、切换、暂停和恢复。</param>
        /// <param name="id">本次登记使用的标识。</param>
        /// <param name="owner">当前业务宿主，未绑定或已解除绑定时为 null。</param>
        void Init(Fsm<TStateId> machine, TStateId id, IFsmOwner owner);

        /// <summary>状态机退出成功并摘除全部状态后，清理本状态持有的引用和订阅。</summary>
        /// <remarks>清理抛错时状态机会继续处理其余状态，最后传播首个异常。</remarks>
        void DeInit();

        /// <summary>启动、恢复或切换到此状态时执行，启动和原地恢复在此回调成功后才提交运行状态。</summary>
        void Enter();

        /// <summary>状态机运行时接受一次 Update 驱动，计时在回调正常返回后按当前状态决定是否累加。</summary>
        void Update();

        /// <summary>运行时接收宿主转发的 LateUpdate，不累计状态时间。</summary>
        void LateUpdate();

        /// <summary>运行时接收宿主转发的 FixedUpdate，不累计状态时间。</summary>
        void FixedUpdate();

        /// <summary>运行时接收宿主转发的 OnGUI，不累计状态时间。</summary>
        void OnGUI();

        /// <summary>切换、暂停或清理运行中的状态机时退出，抛错会阻止本次操作继续提交。</summary>
        void Exit();
    }
}
