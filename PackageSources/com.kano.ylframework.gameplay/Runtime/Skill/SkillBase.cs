using System;
using System.Collections.Generic;
using UnityEngine;
using YLFramework.Foundation;

namespace YLFramework.Skill
{

    /// <summary>技能释放前的检查结果，失败时表示首先命中的限制。</summary>
    public enum ReleaseSkillStatus
    {
        /// <summary>当前检查允许释放，不表示技能已完成执行。</summary>
        [Tooltip("成功")]
        Success,
        /// <summary>该实例已处于释放中。</summary>
        [Tooltip("该技能正在释放中")]
        Releasing,
        /// <summary>宿主有正在释放且与本技能不允许并行的技能。</summary>
        [Tooltip("有其他的不能同时释放的技能正在释放")]
        OtherReleasing,
        /// <summary>技能自身的 CanRelease 检查未通过。</summary>
        [Tooltip("当前技能释放条件不满足")]
        DonotMeetTheCondition,
        /// <summary>本技能尚未冷却完成。</summary>
        [Tooltip("该技能正在冷却中")]
        InCooling,
        /// <summary>技能未有效挂接，或宿主当前不允许释放。</summary>
        [Tooltip("游戏角色当前的状态不能释放技能")]
        ReleaserCannotRelease
    }

    /// <summary>实现一次装备期间的技能行为。派生类应提供公开无参构造函数，供 SkillManager 按需创建池中实例。</summary>
    /// <remarks>
    /// 从宿主取得实例后用 <see cref="Release"/> 尝试施放。移除后实例可被复用，派生类在 OnAdd 初始化，
    /// 在 OnRemove 释放本次装备的资源。基类生命周期钩子为空，重写时无需调用。
    /// <para>委托的首个参数是当前技能。回调同步执行，异常会中断当前通知链。
    /// 订阅者退出时应解除自己的监听，实例归还时清空基类委托。</para>
    /// </remarks>
    public abstract class SkillBase
    {

        #region 字段
        private List<int> _simultaneousSkillIds = new List<int>();
        private bool _allowCancellation = false;


        private float _fixedTimer = 0;


        private bool _isCooldownComplete = true;

        private float _duration;

        private float _cooldownSeconds;
        private int _version;
        private int _releaseVersion;
        private bool _isRemoving;
        /// <summary>识别实例重置、移除和归还的版本，不随每次释放或中断递增。</summary>
        internal int Version => _version;
        /// <summary>实例尚未进入移除流程且仍有释放者引用。</summary>
        internal bool IsAttached => !_isRemoving && Releaser != null;

        #endregion

        #region 属性

        /// <summary>当前装备此技能的宿主，归还实例时清空。</summary>
        /// <remarks>由管理器装备时绑定；直接更换引用不会迁移宿主字典或管理器的宿主登记。</remarks>
        public IEquippableSkill Releaser
        {
            get; set;
        }

        /// <summary>当前装备独有的配置副本，移除后停止使用。</summary>
        /// <remarks>装备时从副本读取计时、并行列表和取消开关。修改副本不会自动刷新运行值。</remarks>
        public SkillConfigData SkillData
        {
            get; internal set;
        }

        /// <summary>冷却是否已完成。设为 true 可立即结束冷却，设为 false 从零开始计时。</summary>
        /// <remarks>重复设置相同值无操作。转为 true 后先通知 CooldownCompleted，本轮仍有效且冷却完成时再调用 OnCooldownComplete。</remarks>
        public bool IsCooldown
        {
            get
            {
                return _isCooldownComplete;
            }
            set
            {
                if (_isCooldownComplete == value)
                {
                    return;
                }

                _isCooldownComplete = value;
                if (!value)
                {
                    CooldownTimer = 0;
                    return;
                }

                int version = _version;
                int releaseVersion = _releaseVersion;
                float duration = CoolingTime;
                if (version != _version || releaseVersion != _releaseVersion || !IsCooldown)
                {
                    return;
                }
                CooldownTimer = Math.Max(0, duration);
                CooldownCompleted?.Invoke(this);
                if (version == _version && releaseVersion == _releaseVersion && IsCooldown)
                {
                    OnCooldownComplete();
                }

            }
        }

        /// <summary>已累计的冷却秒数。直接修改计时不会立即切换冷却标记。</summary>
        public float CooldownTimer
        {
            get; set;
        }

        /// <summary>冷却所需秒数。仅在未施放时推进，重写后以属性返回值为准。</summary>
        public virtual float CoolingTime
        {
            get
            {
                return _cooldownSeconds;
            }
            set
            {
                _cooldownSeconds = value;
            }
        }

        /// <summary>是否处于本轮施放中。自然结束或中断时，在通知前置为 false。</summary>
        public bool IsReleasing
        {
            get; protected set;
        }

        /// <summary>本轮施放累计的秒数。结束或中断时归零。</summary>
        public float ReleasedTimer
        {
            get; protected set;
        }

        /// <summary>开始检查自然结束所需的施放秒数。达到后仍须 <see cref="IsComplete"/> 允许结束。</summary>
        public virtual float Duration
        {
            get
            {
                return _duration;
            }
            set
            {
                _duration = value;
            }
        }

        /// <summary>冷却进度，范围为 0 到 1。冷却已完成或所需时长非正时为 1。</summary>
        public float CooldownProgress
        {
            get
            {
                if (IsCooldown)
                {
                    return 1;
                }
                float duration = CoolingTime;
                return duration <= 0 ? 1 : Mathf.Clamp01(CooldownTimer / duration);
            }
        }

        /// <summary>已施放时间占持续时间的比例，限制在 0 到 1。持续时间为零时返回 0。</summary>
        /// <remarks>达到 1 仍可能等待完成条件。自然结束和中断都会清零计时，判断是否仍在施放请读 <see cref="IsReleasing"/>。</remarks>
        public float ReleasingProgress
        {
            get
            {

                float duration = Duration;
                return duration == 0 ? 0 : Mathf.Clamp01(ReleasedTimer / duration);
            }
        }

        /// <summary>允许与本技能同时施放的技能 ID。双方任一列表包含对方 ID 即可并行。</summary>
        /// <remarks>直接修改此运行列表不会修改配置。替换时请提供独立的非空列表，避免重置或归还时清空共享数据。</remarks>
        public List<int> CanbeReleasedAtTheSameTime
        {
            get
            {
                return _simultaneousSkillIds;
            }
            set
            {
                this._simultaneousSkillIds = value;
            }
        }

        /// <summary>是否允许通过 <see cref="Cancel"/> 主动取消。强制中断不受此开关限制。</summary>
        public bool ActiveCancellation
        {
            get
            {
                return _allowCancellation;
            }
            set
            {
                _allowCancellation = value;
            }
        }

        /// <summary>执行一轮释放检查并返回首个限制原因。检查通过也不会开始施放。</summary>
        /// <remarks>
        /// 依次检查挂接与宿主、已在释放、冷却、自身条件和并行限制。读取本属性也会调用业务检查。
        /// 检查期间换绑、移除或发生另一轮施放时，旧请求不能启动新一轮。
        /// </remarks>
        public ReleaseSkillStatus ReleaseSkillStatus
        {
            get
            {
                var releaser = Releaser;
                int version = _version;
                int releaseVersion = _releaseVersion;
                if (!IsAttached || !releaser.CanRelease())
                {
                    return ReleaseSkillStatus.ReleaserCannotRelease;
                }

                var status = CheckCurrentState();
                if (status != ReleaseSkillStatus.Success)
                {
                    return status;
                }

                if (!CanRelease())
                {
                    return ReleaseSkillStatus.DonotMeetTheCondition;
                }

                status = CheckCurrentState();
                if (status != ReleaseSkillStatus.Success)
                {
                    return status;
                }

                var skills = releaser.Skills;
                status = CheckCurrentState();
                return status == ReleaseSkillStatus.Success && !CanReleaseAlongside(skills)
                    ? ReleaseSkillStatus.OtherReleasing
                    : status;

                // 外部判断可以同步移除、复用或再次释放技能，不能重调业务方法来确认状态。
                ReleaseSkillStatus CheckCurrentState()
                {
                    if (!IsAttached || version != _version || !ReferenceEquals(releaser, Releaser))
                    {
                        return ReleaseSkillStatus.ReleaserCannotRelease;
                    }
                    if (IsReleasing)
                    {
                        return ReleaseSkillStatus.Releasing;
                    }
                    if (!IsCooldown)
                    {
                        return ReleaseSkillStatus.InCooling;
                    }
                    return releaseVersion == _releaseVersion
                        ? ReleaseSkillStatus.Success
                        : ReleaseSkillStatus.ReleaserCannotRelease;
                }
            }
        }

        #endregion

        #region 事件

        /// <summary>非释放状态开始推进冷却且计时为零时调用，不在 Release 内立即调用。</summary>
        [Tooltip("开始冷却的事件回调")]
        public Action<SkillBase> CooldownStarted;

        /// <summary>冷却计时增加后同步通知实例与当前进度，先于 OnCooling。</summary>
        [Tooltip("冷却中的事件回调")]
        public Action<SkillBase, float> Cooling;

        /// <summary>冷却标记转为完成后同步调用，先于 OnCooldownComplete。</summary>
        [Tooltip("冷却完成的事件回调")]
        public Action<SkillBase> CooldownCompleted;

        /// <summary>OnRelease 返回后，仅在同一实例的本轮施放仍进行时通知开始。</summary>
        [Tooltip("开始释放的事件回调")]
        public Action<SkillBase> ReleaseStarted;

        /// <summary>释放计时增加后通知实例与当前进度，先于 OnUpdate 和自然结束判定。</summary>
        [Tooltip("释放中的事件回调")]
        public Action<SkillBase, float> Releasing;

        /// <summary>自然结束并清零释放计时后调用，先于 OnReleaseComplete；中断不调用本委托。</summary>
        [Tooltip("释放完成的事件回调")]
        public Action<SkillBase> ReleaseCompleted;



        /// <summary>清除释放状态与计时后调用，随后依次尝试 OnInterrupt 和 OnReleaseComplete。</summary>
        [Tooltip("中断的事件回调")]
        public Action<SkillBase> Interrupted;

        #endregion

        #region 方法

        /// <summary>使用当前帧增量推进释放或冷却。</summary>
        internal void Update() => Advance(Time.deltaTime);

        // 同一挂接期间也能中断并重新施放，不能只检查池实例版本或 IsReleasing。
        private bool IsCurrentRelease(int version, int releaseVersion) =>
            version == _version && releaseVersion == _releaseVersion && IsAttached && IsReleasing;

        /// <summary>推进释放与完成判定，或在非释放状态推进冷却，并在回调后检查实例与施放版本。</summary>
        internal void Advance(float deltaTime)
        {
            if (!IsAttached)
            {
                return;
            }

            var version = _version;
            int releaseVersion = _releaseVersion;
            if (IsReleasing)
            {
                ReleasedTimer += deltaTime;
                if (Releasing != null)
                {
                    float progress = ReleasingProgress;
                    if (!IsCurrentRelease(version, releaseVersion))
                    {
                        return;
                    }
                    Releasing?.Invoke(this, progress);
                    if (!IsCurrentRelease(version, releaseVersion))
                    {
                        return;
                    }
                }

                OnUpdate();
                if (!IsCurrentRelease(version, releaseVersion))
                {
                    return;
                }

                if (ReleasedTimer >= Duration && IsCurrentRelease(version, releaseVersion) &&
                    IsComplete() && IsCurrentRelease(version, releaseVersion))
                {
                    ReleasedTimer = 0;
                    IsReleasing = false;
                    ReleaseCompleted?.Invoke(this);
                    if (version == _version && releaseVersion == _releaseVersion && IsAttached)
                    {
                        OnReleaseComplete();
                    }
                }
            }
            else if (!IsCooldown)
            {
                AdvanceCooldown(deltaTime, version, releaseVersion);
            }
        }

        private bool IsCurrentCooldown(int version, int releaseVersion) =>
            version == _version && releaseVersion == _releaseVersion && IsAttached && !IsReleasing && !IsCooldown;

        private void AdvanceCooldown(float deltaTime, int version, int releaseVersion)
        {
            if (CooldownTimer == 0)
            {
                CooldownStarted?.Invoke(this);
                if (!IsCurrentCooldown(version, releaseVersion))
                {
                    return;
                }
            }

            CooldownTimer += deltaTime;
            if (Cooling != null)
            {
                float progress = CooldownProgress;
                if (!IsCurrentCooldown(version, releaseVersion))
                {
                    return;
                }
                Cooling?.Invoke(this, progress);
                if (!IsCurrentCooldown(version, releaseVersion))
                {
                    return;
                }
            }

            OnCooling();
            if (!IsCurrentCooldown(version, releaseVersion))
            {
                return;
            }
            if (CooldownTimer >= CoolingTime && IsCurrentCooldown(version, releaseVersion))
            {
                IsCooldown = true;
            }
        }

        /// <summary>限制固定步计时领先于释放计时的程度，再调用固定步业务钩子。</summary>
        internal void FixedUpdate()
        {
            // 卡顿补固定步时限制其领先幅度，避免固定步表现过度超前；并不保证与 Update 一一对应。
            if (_fixedTimer - ReleasedTimer > Time.fixedDeltaTime * 2)
            {
                return;
            }

            _fixedTimer += Time.fixedDeltaTime;
            OnFixedUpdate();
        }

        /// <summary>执行一轮检查，通过后立即开始施放。</summary>
        /// <returns>未通过检查时返回限制原因；已接受释放则返回 Success，即使回调中移除了技能。</returns>
        /// <remarks>先重置计时并标记未冷却与释放中，调用 OnRelease 后仅对仍在进行的本轮施放通知开始。</remarks>
        public ReleaseSkillStatus Release()
        {
            var status = ReleaseSkillStatus;
            if (status != ReleaseSkillStatus.Success)
            {
                return status;
            }

            CooldownTimer = 0;
            IsCooldown = false;
            IsReleasing = true;
            ReleasedTimer = 0;
            _fixedTimer = 0;
            var version = _version;
            int releaseVersion = ++_releaseVersion;
            OnRelease();
            if (!IsCurrentRelease(version, releaseVersion))
            {
                return ReleaseSkillStatus.Success;
            }
            ReleaseStarted?.Invoke(this);

            return ReleaseSkillStatus.Success;
        }

        /// <summary>允许主动取消且正在施放时调用 <see cref="Interrupt"/>，否则无操作。</summary>
        public void Cancel()
        {
            if (ActiveCancellation && IsReleasing)
            {
                Interrupt();
            }
        }

        /// <summary>强制结束正在进行的施放，保留冷却状态。未施放时无操作。</summary>
        /// <remarks>先通知 Interrupted，再调用 OnInterrupt 和 OnReleaseComplete，不触发 ReleaseCompleted。异常或本轮失效会阻止后续钩子。</remarks>
        public void Interrupt()
        {
            if (!IsReleasing)
            {
                return;
            }

            IsReleasing = false;
            ReleasedTimer = 0;
            var version = _version;
            int releaseVersion = _releaseVersion;

            Interrupted?.Invoke(this);
            if (version != _version || releaseVersion != _releaseVersion)
            {
                return;
            }

            OnInterrupt();
            if (version != _version || releaseVersion != _releaseVersion)
            {
                return;
            }

            OnReleaseComplete();
        }

        /// <summary>在宿主许可且技能就绪后检查业务条件，查询释放状态也会调用。</summary>
        /// <returns>默认返回 true。返回 false 时本次检查停止，结果为 DonotMeetTheCondition。</returns>
        protected virtual bool CanRelease()
        {

            return true;
        }


        /// <summary>本轮施放达到持续时间后，在每次更新中决定是否自然结束。</summary>
        /// <returns>默认返回 true。返回 false 则继续施放，后续更新会再次检查。</returns>
        protected virtual bool IsComplete()
        {
            return true;
        }


        /// <summary>
        /// 检查宿主正在释放的技能，双方任一列表允许对方 ID 即可并行，同 ID 不允许重复释放。
        /// </summary>
        private bool CanReleaseAlongside(Dictionary<int, SkillBase> skills)
        {
            foreach (var item in skills.Values)
            {
                if (!item.IsReleasing)
                {
                    continue;
                }
                if (item.SkillData.id == this.SkillData.id)
                {
                    return false;
                }

                bool release = CanbeReleasedAtTheSameTime.Contains(item.SkillData.id);
                release |= item.CanbeReleasedAtTheSameTime.Contains(SkillData.id);

                if (!release)
                {
                    return false;
                }
            }

            return true;
        }


        /// <summary>用当前配置副本的技能 ID 重新填充运行中的并行列表，覆盖临时修改。</summary>
        public void ResetCanbeReleasedAtTheSameTime()
        {
            if (_simultaneousSkillIds == null)
            {
                _simultaneousSkillIds = new List<int>();
            }

            _simultaneousSkillIds.Clear();
            _simultaneousSkillIds.AddRange(SkillData.simultaneousSkillIds);
        }

        /// <summary>从当前配置副本恢复主动取消开关。</summary>
        public void ResetActiveCancellation()
        {
            ActiveCancellation = SkillData.allowCancellation;
        }

        /// <summary>从配置副本重建运行设置，清空全部基类回调与计时，并开启新的挂接版本。</summary>
        internal void ResetData()
        {
            _version++;
            _isRemoving = false;
            _duration = SkillData.duration;
            _cooldownSeconds = SkillData.cooldownSeconds;
            ResetCanbeReleasedAtTheSameTime();
            ResetActiveCancellation();
            _isCooldownComplete = true;
            CooldownTimer = 0;
            IsReleasing = false;
            ReleasedTimer = 0;
            _fixedTimer = 0;

            CooldownStarted = null;
            Cooling = null;
            CooldownCompleted = null;

            ReleaseStarted = null;
            Releasing = null;
            ReleaseCompleted = null;

            Interrupted = null;
        }

        /// <summary>标记开始移除并使旧版本失效，在中断和移除业务钩子前阻止再次释放。</summary>
        internal void BeginRemove()
        {
            _isRemoving = true;
            _version++;
        }

        /// <summary>归还池时解除宿主和配置引用，清空运行状态及基类回调，不代替派生类资源清理。</summary>
        internal void ClearRuntime()
        {
            _version++;
            _isRemoving = true;
            Releaser = null;
            SkillData = null;
            IsReleasing = false;
            _isCooldownComplete = true;
            CooldownTimer = ReleasedTimer = _fixedTimer = 0;
            _simultaneousSkillIds.Clear();
            CooldownStarted = null;
            Cooling = null;
            CooldownCompleted = null;
            ReleaseStarted = null;
            Releasing = null;
            ReleaseCompleted = null;
            Interrupted = null;
        }

        #endregion



        #region 生命周期

        /// <summary>技能加入宿主字典并接入更新后调用，可使用配置副本初始化派生状态。</summary>
        /// <remarks>如果本方法抛出异常，管理器会撤回本次装备，不保证调用 OnRemove。重写时自行清理未完成的初始化。</remarks>
        internal protected virtual void OnAdd()
        {
        }

        /// <summary>从宿主字典移除并尝试中断后调用。此时仍可读取宿主和配置，应在此清理派生类资源。</summary>
        internal protected virtual void OnRemove()
        {
        }

        /// <summary>施放状态和计时已更新，在发送 ReleaseStarted 前调用。此时中断会阻止开始通知。</summary>
        protected virtual void OnRelease()
        {
        }

        /// <summary>自然结束和中断共用的收尾钩子。</summary>
        /// <remarks>分别在 ReleaseCompleted 和 OnInterrupt 之后执行。前序回调抛错、移除或开始新一轮施放会阻止旧钩子继续。</remarks>
        protected virtual void OnReleaseComplete()
        {
        }

        /// <summary>在 Cooling 通知之后、当次冷却完成判定之前调用。</summary>
        protected virtual void OnCooling()
        {
        }

        /// <summary>CooldownCompleted 返回后，若仍为同一次装备、同一轮施放且冷却仍已完成，则调用此钩子。</summary>
        protected virtual void OnCooldownComplete()
        {
        }

        /// <summary>强制中断或主动取消时，在 Interrupted 通知之后、结束钩子之前调用。</summary>
        protected virtual void OnInterrupt()
        {
        }

        /// <summary>本轮仍在施放时，在 Releasing 通知之后、自然结束判定之前执行逐帧逻辑。</summary>
        protected virtual void OnUpdate()
        {
        }

        /// <summary>施放期间执行固定步逻辑。固定步计时过度领先时会跳过本次调用。</summary>
        internal protected virtual void OnFixedUpdate()
        {
        }
        /// <summary>在 LateUpdate 阶段处理仍在施放的技能，本帧已经结束的技能会跳过此钩子。</summary>
        internal protected virtual void OnLateUpdate()
        {
        }


        #endregion

    }
}
