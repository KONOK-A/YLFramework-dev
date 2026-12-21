using System;

namespace YLFramework.Actions
{
    /// <summary>
    /// 每次启动时只检测一次条件，为真时创建子序列并在后续执行中推进，否则直接完成。
    /// </summary>
    public class ConditionSequence : IAction, IActionExecutionVersion
    {
        private ulong _executionVersion;
        ulong IActionExecutionVersion.ExecutionVersion => _executionVersion;

        private Func<bool> _condition;
        private Action<ISequence> _sequenceSetting;
        private ActionLease _sequence;

        private static ActionPool<ConditionSequence> _pool =
            new ActionPool<ConditionSequence>(() => new ConditionSequence(), null, 10, action =>
            {
                action.ActionId = ActionKit.IdGenerator++;
                action.IsDeinitialized = false;
                try
                {
                    action.Reset();
                }
                catch
                {
                    action.IsDeinitialized = true;
                    action._condition = null;
                    action._sequenceSetting = null;
                    throw;
                }
            });

        /// <summary>仅供对象池创建条件分支，不在构造时判断条件或创建子序列。</summary>
        private ConditionSequence()
        {
        }

        /// <summary>
        /// 分配条件分支动作，配置回调只在启动时条件为真后执行。
        /// </summary>
        /// <param name="condition">每次启动时求值一次的条件，不持续轮询。</param>
        /// <param name="sequenceSetting">条件为真时配置新子序列的回调。</param>
        /// <returns>尚未判断条件的分支动作；配置回调不在分配时执行。</returns>
        /// <exception cref="ArgumentNullException">条件或子序列配置委托为 null。</exception>
        public static ConditionSequence Allocate(Func<bool> condition, Action<ISequence> sequenceSetting)
        {
            if (condition == null)
            {
                throw new ArgumentNullException(nameof(condition));
            }
            if (sequenceSetting == null)
            {
                throw new ArgumentNullException(nameof(sequenceSetting));
            }
            var whenAction = _pool.Allocate();
            whenAction._condition = condition;
            whenAction._sequenceSetting = sequenceSetting;
            return whenAction;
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
        public ulong ActionId
        {
            get; set;
        }
        /// <inheritdoc />
        public ActionStatus Status
        {
            get; set;
        }
        /// <summary>判断一次条件；为真时配置新子序列，为假时直接标记完成。</summary>
        public void OnStart()
        {
            var execution = new ActionExecution(this);
            var shouldRun = _condition();
            if (!execution.IsCurrent)
            {
                return;
            }

            if (shouldRun)
            {
                var sequence = ActionKit.Sequence();
                var lease = new ActionLease(sequence);
                _sequence = lease;
                try
                {
                    _sequenceSetting.Invoke(sequence);
                }
                catch (Exception settingException)
                {
                    try
                    {
                        ReleaseConfiguredSequence(lease);
                    }
                    catch (Exception deinitException)
                    {
                        // 保留配置异常作为主异常，同时记录清理失败信息。
                        settingException.Data["ConditionSequence.DeinitException"] = deinitException;
                    }
                    throw;
                }
                if (!execution.IsCurrent)
                {
                    ReleaseConfiguredSequence(lease);
                }
                else if (!lease.IsActive)
                {
                    Deinit();
                }
            }
            else
            {
                this.Finish();
            }
        }

        /// <summary>推进已配置的子序列；子序列取消时取消当前分支。</summary>
        /// <param name="dt">传给子序列的时间增量，单位为秒。</param>
        public void OnExecute(float dt)
        {
            var sequence = _sequence;
            if (sequence.Action == null)
            {
                return;
            }

            if (!sequence.IsActive)
            {
                Deinit();
                return;
            }
            var execution = new ActionExecution(this);
            Exception executionError = null;
            try
            {
                if (sequence.Action.Execute(dt) && execution.IsCurrent && sequence.IsActive)
                {
                    this.Finish();
                }
            }
            catch (Exception exception)
            {
                executionError = exception;
                throw;
            }
            finally
            {
                if (execution.IsCurrent && !sequence.IsActive)
                {
                    try
                    {
                        Deinit();
                    }
                    catch (Exception cleanupError)
                    {
                        if (executionError == null)
                        {
                            throw;
                        }

                        executionError.Data["ConditionSequence.DeinitException"] = cleanupError;
                    }
                }
            }
        }

        /// <summary>正常完成后释放本轮子序列，不清除条件和配置回调。</summary>
        public void OnFinish() => ReleaseSequence();

        // 手动推进时 Shutdown 不接管子序列。Reset 后重启的分支则由新配置负责。
        private void ReleaseConfiguredSequence(ActionLease lease)
        {
            if (lease.Matches && ReferenceEquals(lease.Action, _sequence.Action))
            {
                ReleaseSequence();
            }
        }

        // 释放回调可能重入启动，先断开旧子序列，且只释放本次租约。
        private void ReleaseSequence()
        {
            var sequence = _sequence;
            _sequence = default;
            if (sequence.IsActive)
            {
                sequence.Action.Deinit();
            }
        }

        /// <summary>释放子序列并清除条件及配置回调，安排延迟回收。</summary>
        public void Deinit()
        {
            if (!IsDeinitialized)
            {
                IsDeinitialized = true;
                try
                {
                    ReleaseSequence();
                }
                finally
                {
                    _condition = null;
                    _sequenceSetting = null;
                    ActionQueue.AddCallback(new ActionQueueRecycleCallback<ConditionSequence>(_pool, this));
                }
            }
        }

        /// <summary>释放旧子序列并重置执行阶段；下次启动重新判断条件和配置子序列。</summary>
        public void Reset()
        {
            _executionVersion++;
            IsPaused = false;
            Status = ActionStatus.NotStart;
            ReleaseSequence();
        }
    }

    /// <summary>
    /// 向组合追加只在启动时判断条件的子序列分支。
    /// </summary>
    public static class ConditionSequenceExtension
    {
        /// <summary>
        /// 追加条件子序列；启动时条件为假则跳过，为真才配置并执行子序列。
        /// </summary>
        /// <param name="self">要追加条件子序列的父组合。</param>
        /// <param name="condition">每次启动时求值一次的条件，不等待其变为真。</param>
        /// <param name="sequenceSetting">条件为真时配置新子序列的回调。</param>
        /// <returns>父组合，可继续追加动作。</returns>
        /// <exception cref="ArgumentNullException">父组合、条件或配置委托为 null。</exception>
        public static ISequence ConditionSequence(this ISequence self, Func<bool> condition, Action<ISequence> sequenceSetting)
        {
            return ActionLease.AppendOwned(self, global::YLFramework.Actions.ConditionSequence.Allocate(condition, sequenceSetting));
        }
    }
}
