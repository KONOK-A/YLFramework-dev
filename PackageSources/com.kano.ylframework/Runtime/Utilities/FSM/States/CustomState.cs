using System;

namespace YLFramework.FSM
{
    /// <summary>通过委托配置代码状态机的行为，可直接构造或由状态机按标识创建。</summary>
    /// <typeparam name="TStateId">注册此状态所用的标识类型。</typeparam>
    /// <remarks>每个设置入口替换原委托，传 null 可单独清除。Init 不保存上下文，需要时由委托捕获。DeInit 清空所有委托，复用前需重新配置。</remarks>
    public sealed class CustomState<TStateId> : IState<TStateId>
    {
        private Func<bool> _onCondition;
        private Action _onEnter;
        private Action _onUpdate;
        private Action _onFixedUpdate;
        private Action _onLateUpdate;
        private Action _onGui;
        private Action _onExit;

        /// <summary>设置切换到此状态前的条件，不影响初次启动和原地恢复。</summary>
        /// <param name="onCondition">返回 true 允许切入，未设置时默认允许。</param>
        /// <returns>当前状态，便于继续配置。</returns>
        public CustomState<TStateId> OnCondition(Func<bool> onCondition)
        {
            _onCondition = onCondition;
            return this;
        }

        /// <summary>设置启动、恢复或切入时的处理。</summary>
        /// <param name="onEnter">进入本状态时同步执行的回调。</param>
        /// <returns>当前状态，便于继续配置。</returns>
        public CustomState<TStateId> OnEnter(Action onEnter)
        {
            _onEnter = onEnter;
            return this;
        }

        /// <summary>设置当前状态的逐帧处理。</summary>
        /// <param name="onUpdate">收到 Update 时执行，状态计时在回调返回后结算。</param>
        /// <returns>当前状态，便于继续配置。</returns>
        public CustomState<TStateId> OnUpdate(Action onUpdate)
        {
            _onUpdate = onUpdate;
            return this;
        }

        /// <summary>设置后期更新处理。</summary>
        /// <param name="onLateUpdate">收到状态机转发的 LateUpdate 时执行的回调。</param>
        /// <returns>当前状态，便于继续配置。</returns>
        public CustomState<TStateId> OnLateUpdate(Action onLateUpdate)
        {
            _onLateUpdate = onLateUpdate;
            return this;
        }

        /// <summary>设置固定步更新处理。</summary>
        /// <param name="onFixedUpdate">收到状态机转发的 FixedUpdate 时执行的回调。</param>
        /// <returns>当前状态，便于继续配置。</returns>
        public CustomState<TStateId> OnFixedUpdate(Action onFixedUpdate)
        {
            _onFixedUpdate = onFixedUpdate;
            return this;
        }

        /// <summary>配置界面绘制回调，本次调用不触发绘制。</summary>
        /// <param name="onGui">收到状态机转发的 OnGUI 时执行的回调。</param>
        /// <returns>当前状态，便于继续配置。</returns>
        public CustomState<TStateId> OnGUI(Action onGui)
        {
            _onGui = onGui;
            return this;
        }

        /// <summary>设置本次运行结束时的处理。</summary>
        /// <param name="onExit">切出、暂停或清理运行中的状态机时执行的回调。</param>
        /// <returns>当前状态，便于继续配置。</returns>
        public CustomState<TStateId> OnExit(Action onExit)
        {
            _onExit = onExit;
            return this;
        }

        /// <inheritdoc />
        public bool Condition()
        {
            var result = _onCondition?.Invoke();
            return result == null || result.Value;
        }

        /// <inheritdoc />
        /// <remarks>此实现不保存参数，需要上下文时由业务委托自行捕获。</remarks>
        public void Init(Fsm<TStateId> machine, TStateId id, IFsmOwner owner)
        {
        }

        /// <summary>清空条件和全部生命周期委托，释放对回调目标的引用。</summary>
        public void DeInit()
        {
            _onCondition = null;
            _onEnter = null;
            _onExit = null;
            _onUpdate = null;
            _onFixedUpdate = null;
            _onLateUpdate = null;
            _onGui = null;
        }

        /// <inheritdoc />
        public void Enter()
        {
            _onEnter?.Invoke();
        }

        /// <inheritdoc />
        public void Update()
        {
            _onUpdate?.Invoke();
        }

        /// <inheritdoc />
        public void LateUpdate()
        {
            _onLateUpdate?.Invoke();
        }

        /// <inheritdoc />
        public void FixedUpdate()
        {
            _onFixedUpdate?.Invoke();
        }

        /// <inheritdoc />
        public void OnGUI()
        {
            _onGui?.Invoke();
        }

        /// <inheritdoc />
        public void Exit()
        {
            _onExit?.Invoke();
        }
    }
}
