using System;
using System.Collections.Generic;
using UnityEngine;
using YLFramework.Foundation;

namespace YLFramework.Mission
{

    /// <summary>决定任务是否监听条件和自动完成的运行状态。</summary>
    public enum MissionState
    {
        /// <summary>初始或重置后的状态，任务尚未监听条件变化。</summary>
        [Tooltip("未开始")]
        NotStarted,
        /// <summary>监听条件进度和满足通知，进入时也会检查能否完成。</summary>
        [Tooltip("执行中")]
        InProgress,
        /// <summary>已结束条件监听，进度固定为 1。奖励由业务另行发放。</summary>
        [Tooltip("已完成")]
        Completed,
    }

    /// <summary>
    /// 任务运行实例，协调条件监听、状态通知和完成后的共享参数重置。
    /// </summary>
    /// <remarks>
    /// 从 MissionManager 借用运行实例，移除配表后不可继续访问。框架不负责发奖和存档。
    /// 状态和进度回调同步执行，异常会中断后续通知。订阅者退出时应退订，重置任务也会清空委托。
    /// 基类钩子为空，派生实现无需调用基类。
    /// </remarks>
    public class MissionBase
    {

        #region 字段

        private MissionState _state = MissionState.NotStarted;
        private int _version;

        /// <summary>本次任务的业务数据。重置或回收时清空引用，资源由业务自行释放。</summary>
        [Tooltip("自定义数据")]
        public object UserData;

        #endregion

        #region 属性

        /// <summary>本次运行专用的任务定义和条件副本。配表移除后解除绑定。</summary>
        public MissionConfigData MissionConfig
        {
            get; internal set;
        }

        /// <summary>切换任务状态并同步通知。重复设置相同状态时无操作。</summary>
        /// <remarks>先调整条件监听，再执行钩子和委托。进入执行中会立即检查完成条件。直接设为 Completed 不执行完成后的参数归零。</remarks>
        /// <exception cref="InvalidOperationException">尝试切换状态时任务尚未绑定配置或已释放。</exception>
        public MissionState State
        {
            get
            {
                return _state;
            }
            set
            {
                if (_state == value)
                {
                    return;
                }

                ChangeState(value);
            }
        }

        internal int ConfigNameHash;

        /// <summary>完成时为 1，否则取各条件进度的乘积。无条件且未完成时为 0。</summary>
        /// <remarks>例如条件要求数值大于 10，当前值为 10 时进度已是 1。判断完成请读取 <see cref="State"/>。</remarks>
        public float Progress
        {
            get
            {
                if (State == MissionState.Completed)
                {
                    return 1;
                }

                if (!MissionConfig || MissionConfig.conditions.Count == 0)
                {
                    return 0;
                }

                if (MissionConfig.conditions.Count == 1)
                {
                    return MissionConfig.conditions[0].Progress;
                }

                float progress = MissionConfig.conditions[0].Progress;

                for (int i = 1; i < MissionConfig.conditions.Count; i++)
                {
                    progress *= MissionConfig.conditions[i].Progress;
                }

                return progress;
            }
        }

        #endregion


        #region 事件

        /// <summary>状态钩子返回后，若仍处于本次切换的状态，则以当前任务为参数通知。静默切换跳过此委托。</summary>
        [Tooltip("状态改变时触发")]
        public Action<MissionBase> StatusChanged;

        /// <summary>执行中的条件更新后，先调用 OnProgressChange，任务仍有效且在执行时再传入本任务和该条件。</summary>
        /// <remarks>即使总进度没有变化也可能收到通知。</remarks>
        [Tooltip("进度改变时触发")]
        public Action<MissionBase, MissionCondition> ProgressValueChanged;

        #endregion


        #region 方法

        /// <summary>进入执行中或收到任一满足通知时复查全部条件。只有非空的条件集合才能触发自动完成。</summary>
        private void OnCompleteConditionMeet()
        {
            if (State != MissionState.InProgress)
            {
                return;
            }

            if (MissionConfig.conditions.Count == 0)
            {
                return;
            }

            foreach (var item in MissionConfig.conditions)
            {
                if (!item.IsMet)
                {
                    return;
                }
            }

            // 状态回调可能重置或移除任务；仅当前实例版本仍有效时继续完成后的参数处理。
            var version = _version;
            State = MissionState.Completed;
            if (version == _version && State == MissionState.Completed)
            {
                OnMissionCompleted();
            }
        }

        /// <summary>仅向执行中的任务转发条件进度更新，并在钩子返回后检查实例版本与状态。</summary>
        private void OnConditionProgressChange(MissionCondition condition)
        {
            if (State != MissionState.InProgress)
            {
                return;
            }

            var version = _version;
            OnProgressChange();
            if (version != _version || State != MissionState.InProgress)
            {
                return;
            }

            ProgressValueChanged?.Invoke(this, condition);
        }

        /// <summary>开启新的实例版本，并将各条件绑定到当前配表的运行参数。</summary>
        internal void Init(IReadOnlyDictionary<int, MissionParameter> parameters)
        {
            _version++;
            foreach (var item in MissionConfig.conditions)
            {
                item.Init(parameters);
            }
        }

        /// <summary>解除条件和参数订阅，清空任务回调与自定义数据，静默恢复未开始状态。</summary>
        internal void Reset()
        {
            _version++;
            if (MissionConfig)
            {
                RemoveListener();
                foreach (var condition in MissionConfig.conditions)
                {
                    condition.Dispose();
                }
            }
            StatusChanged = null;
            ProgressValueChanged = null;

            _state = MissionState.NotStarted;
            UserData = null;
        }

        /// <summary>为每个条件登记本任务的满足和进度回调，先移除一次同委托以避免常规重复登记。</summary>
        internal void AddListener()
        {

            foreach (var item in MissionConfig.conditions)
            {
                item.Met -= OnCompleteConditionMeet;
                item.Met += OnCompleteConditionMeet;

                item.ProgressValueChanged -= OnConditionProgressChange;
                item.ProgressValueChanged += OnConditionProgressChange;
            }

        }

        /// <summary>移除本任务的条件回调，不解除条件自身对参数的订阅。</summary>
        internal void RemoveListener()
        {

            foreach (var item in MissionConfig.conditions)
            {
                item.Met -= OnCompleteConditionMeet;
                item.ProgressValueChanged -= OnConditionProgressChange;
            }
        }

        /// <summary>状态和条件监听已更新，在 StatusChanged 通知之前调用。静默切换不调用。</summary>
        /// <param name="state">本次提交的新状态。重入更改状态可能使外层通知失效。</param>
        protected virtual void OnStateChange(MissionState state)
        {

        }

        /// <summary>任务执行期间收到条件进度通知时调用，先于 ProgressValueChanged。可从配置副本读取已更新的条件。</summary>
        protected virtual void OnProgressChange()
        {

        }


        /// <summary>按配置将未被其他执行中任务引用的参数置零，回调使实例版本失效时停止后续处理。</summary>
        private void OnMissionCompleted()
        {
            var version = _version;
            if (!MissionConfig.resetParamOnCompleted)
            {
                return;
            }

            // 参数在同表任务间共享。每次写零可能同步改变其他任务的状态，因此要逐项重新检查引用。

            foreach (var condition in MissionConfig.conditions)
            {
                if (!CanResetParameter(condition))
                {
                    continue;
                }
                if (condition.Param != null)
                {
                    condition.Param.Value = 0;
                }

                if (version != _version)
                {
                    return;
                }
            }

        }

        /// <summary>检查同配表中是否还有其他执行中任务引用该条件的参数。</summary>
        private bool CanResetParameter(MissionCondition condition)
        {
            var missions = MissionManager.GetMissionsReferencingParameter(ConfigNameHash, condition.ParamNameHash);

            foreach (var mission in missions)
            {
                if (mission == this)
                {
                    continue;
                }

                if (mission.State == MissionState.InProgress)
                {
                    return false;
                }
            }

            return true;
        }


        /// <summary>跳过本次状态切换的钩子和通知，仍调整条件监听。</summary>
        /// <param name="state">目标状态。与当前状态相同时无操作。</param>
        /// <remarks>进入执行中仍会立即检查条件。若因此自动完成，切换到 Completed 时会正常通知。</remarks>
        /// <exception cref="InvalidOperationException">切换时任务尚未绑定配置或已释放。</exception>
        public void SetStateWithoutNotify(MissionState state)
        {
            if (this._state == state)
            {
                return;
            }

            ChangeState(state, triggerEvent: false);
        }

        /// <summary>提交状态、切换条件监听，并按需执行状态通知和进入执行中后的完成检查。</summary>
        private void ChangeState(MissionState state, bool triggerEvent = true)
        {
            var version = _version;
            if (!MissionConfig)
            {
                throw new InvalidOperationException("任务已释放或尚未绑定配表。");
            }

            this._state = state;


            if (state == MissionState.InProgress)
            {
                AddListener();
            }
            else
            {
                RemoveListener();
            }

            if (triggerEvent)
            {
                OnStateChange(state);
                if (_version != version || this._state != state)
                {
                    return;
                }

                StatusChanged?.Invoke(this);
            }

            // 参数可能在任务开始前就已满足，此后未必再有变化。状态回调也可能移除或重置任务，须先核对版本。
            if (version == _version && this._state == state && state == MissionState.InProgress)
            {
                OnCompleteConditionMeet();
            }
        }

        #endregion

    }
}
