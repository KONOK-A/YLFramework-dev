using System;
using UnityEngine;
using YLFramework.Foundation;

namespace YLFramework.Buff
{
    /// <summary>
    /// 承载单个 Buff 的运行状态与生命周期钩子，由 BuffManager 推进时间并回收。
    /// </summary>
    /// <remarks>通过 BuffManager 添加，移除后可能被其他宿主复用。基类的通知钩子为空，派生类自行初始化并清理每次添加的状态。</remarks>
    public class BuffBase
    {
        #region 字段

        /// <summary>本次添加传入的业务数据；实例归还时清空引用，不负责释放该对象。</summary>
        [Tooltip("用户自定义数据")]
        public object UserData;

        private float _fixedUpdateTimer;

        private float _duration;
        private int _version;
        internal int Version => _version;

        #endregion

        #region 属性

        /// <summary>本次添加的宿主。移除回调中仍可读取，归还后清空。</summary>
        public IAddableBuff Owner
        {
            get; internal set;
        }

        /// <summary>本次添加独有的配置和效果副本，移除后不可继续使用。</summary>
        /// <remarks>管理器按此列表销毁效果。勿向运行列表写入共享资产，也不要把它当作查询结果的输出列表。</remarks>
        public BuffConfigData BuffData
        {
            get; internal set;
        }

        /// <summary>累计收到的 Update 时间，单位为秒。管理器因宿主对象在层级中未激活而跳过分发时不增长。</summary>
        public float ExistedTime
        {
            get; private set;
        }

        /// <summary>
        /// 本次实例的持续秒数；小于等于零时不因时间到期而自动移除。
        /// </summary>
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

        /// <summary>
        /// 已存在时间与持续时间的比值，不限制上界；持续时间小于等于零时返回 -1。
        /// </summary>
        public float Progress
        {
            get
            {
                if (Duration <= 0)
                {
                    return -1;
                }

                return ExistedTime / Duration;
            }
        }

        #endregion

        #region 方法

        /// <summary>实例进入宿主列表、效果索引更新后调用，先于宿主的添加通知。</summary>
        /// <remarks>在这里移除自身会跳过宿主添加通知。抛错时管理器撤销本次挂接，不保证调用 OnRemove。</remarks>
        public virtual void OnAdd()
        {
        }

        /// <summary>从列表和效果索引移除后、通知宿主前调用。应在此撤销派生类施加的效果。</summary>
        public virtual void OnRemove()
        {
        }

        internal void Update() => Advance(UnityEngine.Time.deltaTime);
        internal void Advance(float deltaTime)
        {
            ExistedTime += deltaTime;
            OnUpdate();
        }

        // 补固定步可能赶在下一次 Update 前连续执行，限制固定步计时的领先幅度。
        internal void FixedUpdate()
        {
            if (_fixedUpdateTimer - ExistedTime > UnityEngine.Time.fixedDeltaTime * 2)
            {
                return;
            }

            _fixedUpdateTimer += UnityEngine.Time.fixedDeltaTime;
            OnFixedUpdate();
        }

        /// <summary>为一次新的添加重置计时和版本；宿主与外部数据随后由管理器设置。</summary>
        internal void ResetData()
        {
            _version++;
            _duration = BuffData.duration;
            ExistedTime = 0;
            Owner = null;
            _fixedUpdateTimer = 0;
        }

        /// <summary>
        /// 在本次 Update 时间累计后执行派生逻辑，随后由管理器判断是否到期。
        /// </summary>
        protected virtual void OnUpdate()
        {
        }

        /// <summary>
        /// 固定更新钩子，由管理器经实例的计时门限调用。
        /// </summary>
        public virtual void OnFixedUpdate()
        {
        }

        /// <summary>
        /// 在宿主参与 LateUpdate 分发时执行派生逻辑，不额外累计存在时间。
        /// </summary>
        public virtual void OnLateUpdate()
        {
        }

        /// <summary>改变版本，使移除前取得的分发快照失效。</summary>
        internal void Detach()
        {
            _version++;
        }
        /// <summary>归还对象池时清空框架持有的运行状态；派生类自有状态仍须自行管理。</summary>
        internal void ClearRuntime()
        {
            _version++;
            Owner = null;
            BuffData = null;
            UserData = null;
            ExistedTime = _fixedUpdateTimer = _duration = 0;
        }

        /// <summary>请求从当前宿主移除本实例。已离开列表时无操作，移除后不要再使用该引用。</summary>
        public void Remove()
        {
            BuffManager.RemoveBuff(Owner, this);
        }

        /// <summary>宿主许可后，使用已就绪的配置副本、时长和业务数据检查能否添加。此时尚未替换同 ID 实例。</summary>
        /// <returns>默认允许。返回 false 会归还候选实例，不触发添加或移除通知。</returns>
        public virtual bool CanAdd()
        {
            return true;
        }

        #endregion

    }
}
