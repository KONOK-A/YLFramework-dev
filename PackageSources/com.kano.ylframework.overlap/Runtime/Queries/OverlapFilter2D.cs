using System;
using UnityEngine;

namespace YLFramework.Overlap
{
    /// <summary>为二维单次查询或持续检测指定原生过滤、忽略对象、刚体分组和排序策略。</summary>
    /// <remarks>忽略对象由调用方持有，已销毁时视为未指定。被忽略的碰撞体仍占用原生查询的候选容量。
    /// 检测器分别查询各子形状，再按子形状顺序合并。同一目标保留首次命中的代表，不对整个并集重新排序。</remarks>
    public readonly struct OverlapFilter2D
    {
        /// <summary>传给二维物理查询的原生过滤器。请求包含 Trigger 时要求全局也开启 Trigger 查询。</summary>
        public ContactFilter2D ContactFilter
        {
            get;
        }
        /// <summary>单独排除的碰撞体，默认不排除。</summary>
        public Collider2D IgnoredCollider
        {
            get;
        }
        /// <summary>排除该 Transform 本身及其所有后代上的碰撞体，默认不限制层级。</summary>
        public Transform IgnoredRoot
        {
            get;
        }
        /// <summary>单次查询是否为每个附属刚体保留最近的代表碰撞体。无刚体时各自独立。</summary>
        public bool GroupByRigidbody
        {
            get;
        }
        /// <summary>单次查询是否按距离升序、等距时按碰撞体实例 ID 排列。重叠用中心到世界包围盒的 XY 距离，投射用命中距离。</summary>
        public bool SortByDistance
        {
            get;
        }

        /// <summary>创建二维过滤策略，默认逐碰撞体返回且不按距离重排。</summary>
        /// <param name="contactFilter">按值复制的层、Trigger、深度和法线角度设置，实际适用项由原生查询决定。</param>
        /// <param name="ignoredCollider">可选的单个排除对象。</param>
        /// <param name="ignoredRoot">可选的排除层级根，包含根自身。</param>
        /// <param name="groupByRigidbody">是否按附属 Rigidbody2D 合并结果。</param>
        /// <param name="sortByDistance">是否按 <see cref="SortByDistance"/> 的距离规则排序。</param>
        /// <exception cref="ArgumentOutOfRangeException">启用的深度范围倒置或含 NaN，或启用的法线角范围倒置、非有限或超出 0 到 360 度。</exception>
        public OverlapFilter2D(ContactFilter2D contactFilter, Collider2D ignoredCollider = null,
            Transform ignoredRoot = null, bool groupByRigidbody = false, bool sortByDistance = false)
        {
            ContactFilter = contactFilter;
            IgnoredCollider = ignoredCollider;
            IgnoredRoot = ignoredRoot;
            GroupByRigidbody = groupByRigidbody;
            SortByDistance = sortByDistance;
            Validate();
        }

        internal void Validate()
        {
            if (ContactFilter.useDepth && (float.IsNaN(ContactFilter.minDepth) ||
                float.IsNaN(ContactFilter.maxDepth) || ContactFilter.minDepth > ContactFilter.maxDepth))
            {
                throw new ArgumentOutOfRangeException("contactFilter", "Depth bounds must be ordered and not NaN.");
            }
            if (ContactFilter.useNormalAngle && (!OverlapShape2D.IsFinite(ContactFilter.minNormalAngle) ||
                !OverlapShape2D.IsFinite(ContactFilter.maxNormalAngle) || ContactFilter.minNormalAngle < 0 ||
                ContactFilter.maxNormalAngle > 360 || ContactFilter.minNormalAngle > ContactFilter.maxNormalAngle))
            {
                throw new ArgumentOutOfRangeException("contactFilter", "Normal angles must be ordered within [0, 360].");
            }
        }

        internal bool Allows(Collider2D collider) => collider &&
            (!IgnoredCollider || collider != IgnoredCollider) &&
            (!IgnoredRoot || !collider.transform.IsChildOf(IgnoredRoot));
    }
}
