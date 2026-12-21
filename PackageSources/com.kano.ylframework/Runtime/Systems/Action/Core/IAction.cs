namespace YLFramework.Actions
{
    /// <summary>
    /// 动作的执行阶段；取消和资源清理由 IsDeinitialized 表示，不是独立的状态值。
    /// </summary>
    public enum ActionStatus
    {
        /// <summary>尚未执行 OnStart，或已通过 Reset 回到起点。</summary>
        NotStart,
        /// <summary>已启动，后续更新调用 OnExecute。</summary>
        Started,
        /// <summary>已标记完成，执行器随后处理完成通知和清理。</summary>
        Finished,
    }

    /// <summary>
    /// 执行器传给动作的时间增量来源，不改变更新频率。
    /// </summary>
    public enum ActionUpdateModes
    {
        /// <summary>使用受 Time.timeScale 影响的 Time.deltaTime。</summary>
        ScaledDeltaTime,
        /// <summary>使用不受 Time.timeScale 影响的 Time.unscaledDeltaTime。</summary>
        UnscaledDeltaTime,
    }

    /// <summary>
    /// 动作的状态、执行钩子和清理契约。
    /// </summary>
    /// <typeparam name="TStatus">动作使用的状态类型。</typeparam>
    public interface IAction<TStatus>
    {
        /// <summary>本次分配的标识，用于区分同一池对象的不同使用周期。</summary>
        ulong ActionId
        {
            get; set;
        }
        /// <summary>由执行驱动维护的当前阶段。</summary>
        TStatus Status
        {
            get; set;
        }
        /// <summary>首次推进时执行的初始化钩子，可以在此标记立即完成。</summary>
        void OnStart();
        /// <summary>启动后未暂停时执行的更新钩子。</summary>
        /// <param name="dt">执行器选定的时间增量，单位为秒。</param>
        void OnExecute(float dt);
        /// <summary>正常完成后的钩子；取消清理不应调用此钩子。</summary>
        void OnFinish();
        /// <summary>是否已清理；为 true 时不可再推进当前使用周期。</summary>
        bool IsDeinitialized
        {
            get; set;
        }
        /// <summary>是否暂停后续 OnExecute；不阻止首次 OnStart。</summary>
        bool IsPaused
        {
            get; set;
        }
        /// <summary>重置执行进度和暂停状态，不重新分配标识，也不复活已清理的动作。</summary>
        void Reset();
        /// <summary>清除本次使用的资源和回调；实现应避免重复清理。</summary>
        void Deinit();
    }

    /// <summary>
    /// 使用 ActionStatus 的标准动作，可交给 Start 或组合动作执行。
    /// </summary>
    public interface IAction : IAction<ActionStatus>
    {
    }

    // 可复用池对象在一次 Execute 调用内被 Reset/复用时，版本号随之变化，供重入保护判断本次执行是否仍然有效。
    internal interface IActionExecutionVersion
    {
        /// <summary>当前执行进度的版本，用于识别 Execute 调用期间发生的重置或复用。</summary>
        ulong ExecutionVersion
        {
            get;
        }
    }

    // Reset 保留租约，但旧推进不能再提交结果。手动 Execute 也可能在回调内经历完整的 Shutdown。
    internal readonly struct ActionExecution
    {
        private readonly ActionLease _lease;
        private readonly IActionExecutionVersion _versioned;
        private readonly ulong _version;
        private readonly ulong _shutdownVersion;

        internal ActionExecution(IAction action)
        {
            _lease = new ActionLease(action);
            _versioned = action as IActionExecutionVersion;
            _version = _versioned?.ExecutionVersion ?? 0;
            _shutdownVersion = ActionKit.ShutdownVersion;
        }

        internal bool Matches => !ActionKit.IsShuttingDown && ActionKit.ShutdownVersion == _shutdownVersion &&
                                 _lease.Matches && (_versioned == null || _versioned.ExecutionVersion == _version);

        internal bool IsCurrent => Matches && !_lease.Action.IsDeinitialized;

        // 只推进到完成标记。执行器在根动作进入 OnFinish 前提交终态并释放名字。
        internal bool Advance(float dt)
        {
            var self = _lease.Action;
            if (!IsCurrent)
            {
                return false;
            }

            if (self.Status == ActionStatus.NotStart)
            {
                self.OnStart();
                if (IsCurrent && self.Status != ActionStatus.Finished)
                {
                    self.Status = ActionStatus.Started;
                    return false;
                }
            }
            else if (self.Status == ActionStatus.Started)
            {
                if (self.IsPaused)
                {
                    return false;
                }

                self.OnExecute(dt);
            }

            // 同一轮中既取消又标记完成时仍返回终止结果。是否允许调用结束钩子由 NotifyFinish 另行判断。
            return Matches && self.Status == ActionStatus.Finished;
        }

        internal bool NotifyFinish()
        {
            if (IsCurrent)
            {
                _lease.Action.OnFinish();
            }
            return Matches;
        }
    }

    // 记录子动作加入组合时的使用周期；池对象被重新分配后 Matches 为 false，组合据此取消而不是误操作新动作。
    internal readonly struct ActionLease
    {
        internal readonly IAction Action;
        private readonly ulong _actionId;

        internal ActionLease(IAction action)
        {
            Action = action;
            _actionId = action.ActionId;
        }

        internal bool Matches => Action != null && Action.ActionId == _actionId;
        internal bool IsActive => Matches && !Action.IsDeinitialized;

        // 构建扩展在成功转移前仍拥有新子项；直接 Append 调用方的子项不走这条失败收尾。
        internal static ISequence AppendOwned(ISequence parent, IAction child)
        {
            try
            {
                if (parent == null)
                {
                    throw new System.ArgumentNullException(nameof(parent));
                }
                return parent.Append(child);
            }
            catch (System.Exception original)
            {
                ActionKit.CleanupFailedConfiguration(child, original);
                throw;
            }
        }

        internal static void ValidateAppend(IAction parent, IAction action, System.Collections.Generic.List<ActionLease> children)
        {
            if (parent.IsDeinitialized)
            {
                throw new System.InvalidOperationException("Cannot append to a deinitialized action.");
            }
            if (ReferenceEquals(parent, action))
            {
                throw new System.InvalidOperationException("An action cannot contain itself.");
            }
            MonoUpdateActionExecutor.ValidateAction(action);
            foreach (var child in children)
            {
                if (ReferenceEquals(child.Action, action))
                {
                    throw new System.InvalidOperationException("The same child instance cannot be appended twice.");
                }
            }
        }
    }

    /// <summary>
    /// 带对象池和延迟回收的动作基类，派生类通过生命周期钩子实现行为。
    /// </summary>
    /// <typeparam name="T">派生动作自身的类型，必须提供公开无参构造函数。</typeparam>
    /// <remarks>请通过 Allocate 取得动作，完成或取消后不要继续使用旧引用。各虚拟钩子的基类实现为空，派生类可按需重写。</remarks>
    public abstract class AbstractAction<T> : IAction, IActionExecutionVersion where T : AbstractAction<T>, new()
    {
        private ulong _executionVersion;
        ulong IActionExecutionVersion.ExecutionVersion => _executionVersion;

        private static readonly ActionPool<T> _pool = new ActionPool<T>(() => new T(), null, 10,
            action =>
            {
                action.ActionId = ActionKit.IdGenerator++;
                action.IsDeinitialized = false;
                try
                {
                    action.Reset();
                }
                catch (System.Exception original)
                {
                    // 交付前失败由公共池结束本次取得；尝试一次领域清理并保留原始异常。
                    if (!action.IsDeinitialized)
                    {
                        action.IsDeinitialized = true;
                        try
                        {
                            action.OnDeinit();
                        }
                        catch (System.Exception cleanup)
                        {
                            original.Data["ActionKit.CleanupException"] = original.Data["ActionKit.CleanupException"] is System.Exception previous
                                ? new System.AggregateException(previous, cleanup) : cleanup;
                        }
                    }
                    throw;
                }
            });

        /// <summary>初始化动作基类；实际使用应通过 Allocate 从池中取得实例。</summary>
        protected AbstractAction()
        {
        }

        /// <summary>
        /// 从池中取得动作，分配新标识并调用 Reset。
        /// </summary>
        /// <returns>尚未启动的动作，调用方应在执行前设置本次使用的数据。</returns>
        public static T Allocate()
        {
            return _pool.Allocate();
        }

        /// <inheritdoc />
        public ulong ActionId
        {
            get; set;
        }
        /// <inheritdoc />
        public ActionStatus Status
        {
            get; set;
        }
        /// <inheritdoc />
        public bool IsPaused
        {
            get; set;
        }
        /// <inheritdoc />
        public bool IsDeinitialized
        {
            get; set;
        }

        /// <inheritdoc />
        public virtual void OnStart()
        {
        }

        /// <inheritdoc />
        public virtual void OnExecute(float dt)
        {
        }

        /// <inheritdoc />
        public virtual void OnFinish()
        {
        }

        /// <summary>在阶段恢复为未启动且暂停标记清除后重置进度。分配时也会调用，应保留重复执行所需的配置。</summary>
        protected virtual void OnReset()
        {
        }

        /// <summary>标记已清理后释放派生类持有的资源和回调。抛错时该实例将被丢弃，不会重试本钩子。</summary>
        protected virtual void OnDeinit()
        {
        }

        /// <inheritdoc />
        public void Reset()
        {
            _executionVersion++;
            Status = ActionStatus.NotStart;
            IsPaused = false;
            OnReset();
        }

        /// <summary>
        /// 仅清理一次，并将对象加入延迟回收队列，不触发正常完成通知；清理失败时延迟丢弃，不重试清理。
        /// </summary>
        public void Deinit()
        {
            if (!IsDeinitialized)
            {
                IsDeinitialized = true;
                var cleaned = false;
                try
                {
                    OnDeinit();
                    cleaned = true;
                }
                finally
                {
                    // 此处只入队，实际复用留给队列 Drain，不在 Deinit 调用内直接还池。
                    ActionQueue.AddCallback(new ActionQueueRecycleCallback<T>(_pool, this as T, discard: !cleaned));
                }
            }
        }
    }

    /// <summary>
    /// 动作的推进、完成标记和宿主启动扩展。
    /// </summary>
    public static partial class IActionExtensions
    {
        /// <summary>
        /// 将动作标记为 Finished；不立即调用 OnFinish，也不负责清理或回收。
        /// </summary>
        /// <param name="self">需要正常结束的动作。</param>
        public static void Finish(this IAction self)
        {
            self.Status = ActionStatus.Finished;
        }

        /// <summary>
        /// 推进动作一次。若在本轮启动或执行钩子中取消后再标记 Finished，仍可能返回 true。
        /// </summary>
        /// <param name="self">仍属于当前使用周期的动作。</param>
        /// <param name="dt">本次时间增量，单位为秒；首次启动不调用 OnExecute，但可同步完成并调用 OnFinish。</param>
        /// <returns>到达完成分支且仍属同一使用周期时为 true，否则为 false。true 不一定表示成功，还需检查 IsDeinitialized。</returns>
        /// <remarks>调用前已清理的动作直接返回 false。本次推进中已清理的动作不调用结束钩子。
        /// 手动推进不负责回收。再次推进未清理的 Finished 动作会再次执行 OnFinish。
        /// ActionKit 关停期间返回 false，且不触发任何钩子。</remarks>
        public static bool Execute(this IAction self, float dt)
        {
            var execution = new ActionExecution(self);
            return execution.Advance(dt) && execution.NotifyFinish();
        }
    }
}
