using System;
using UnityEngine;

namespace YLFramework.Overlap
{
    /// <summary>为三维查询和持续检测显式指定层与 Trigger 策略，独立于全局 Trigger 开关。</summary>
    /// <remarks>忽略对象为借用引用，销毁后视为未指定。忽略过滤晚于原生查询，早于曲面目标复制。
    /// 检测器分别查询各子形状，再按子形状顺序合并。同一目标保留首次命中的代表，不对整个并集重新排序。</remarks>
    public readonly struct OverlapFilter3D
    {
        private readonly bool _includeTriggers;

        /// <summary>原生查询包含的层掩码。默认结构体的掩码为零，不包含任何层。</summary>
        public LayerMask LayerMask
        {
            get;
        }
        /// <summary>是否纳入触发器，默认忽略。</summary>
        public QueryTriggerInteraction TriggerInteraction =>
            _includeTriggers ? QueryTriggerInteraction.Collide : QueryTriggerInteraction.Ignore;
        /// <summary>单独排除的碰撞体，默认不排除。</summary>
        public Collider IgnoredCollider
        {
            get;
        }
        /// <summary>排除该 Transform 自身及后代上的所有碰撞体，默认不限制层级。</summary>
        public Transform IgnoredRoot
        {
            get;
        }
        /// <summary>单次查询是否为每个附属刚体保留最近的代表碰撞体。无刚体时各自独立。</summary>
        public bool GroupByRigidbody
        {
            get;
        }
        /// <summary>单次查询是否按距离升序、等距时按碰撞体实例 ID 排列。重叠用中心到世界包围盒的距离，投射用命中距离。</summary>
        public bool SortByDistance
        {
            get;
        }

        /// <summary>创建三维过滤策略，默认忽略触发器，逐碰撞体返回且不按距离重排。</summary>
        /// <param name="layerMask">允许查询的物理层位掩码。</param>
        /// <param name="triggerInteraction">用 Ignore 排除触发器，或用 Collide 包含触发器。</param>
        /// <param name="ignoredCollider">可选的单个排除对象。</param>
        /// <param name="ignoredRoot">可选的排除层级根，包含根自身。</param>
        /// <param name="groupByRigidbody">是否按附属 Rigidbody 合并结果。</param>
        /// <param name="sortByDistance">是否按 <see cref="SortByDistance"/> 的距离规则排序。</param>
        /// <exception cref="ArgumentOutOfRangeException">传入 UseGlobal 或其他不支持的触发器策略。</exception>
        public OverlapFilter3D(LayerMask layerMask, QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.Ignore,
            Collider ignoredCollider = null, Transform ignoredRoot = null,
            bool groupByRigidbody = false, bool sortByDistance = false)
        {
            if (triggerInteraction != QueryTriggerInteraction.Ignore && triggerInteraction != QueryTriggerInteraction.Collide)
            {
                throw new ArgumentOutOfRangeException(nameof(triggerInteraction), "Choose Ignore or Collide explicitly.");
            }
            LayerMask = layerMask;
            _includeTriggers = triggerInteraction == QueryTriggerInteraction.Collide;
            IgnoredCollider = ignoredCollider;
            IgnoredRoot = ignoredRoot;
            GroupByRigidbody = groupByRigidbody;
            SortByDistance = sortByDistance;
        }

        internal bool Allows(Collider collider) => collider &&
            (!IgnoredCollider || collider != IgnoredCollider) &&
            (!IgnoredRoot || !collider.transform.IsChildOf(IgnoredRoot));
    }
}
