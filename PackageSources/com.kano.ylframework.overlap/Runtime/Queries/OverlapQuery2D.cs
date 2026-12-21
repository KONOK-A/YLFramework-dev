using System;
using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Overlap
{
    /// <summary>在主线程同步查询二维世界形状，或沿指定方向扫掠，结果写入调用方的数组。</summary>
    /// <remarks>调用方负责物理位姿同步。数组不会扩容或保留，参数校验失败时不改写。
    /// <para>原生候选恰好填满数组即可能截断，后续忽略、几何筛选和分组不会恢复完整性。
    /// 全局关闭二维 Trigger 查询时，请求包含 Trigger 会得到失效结果，不能视为未命中。</para></remarks>
    public static class OverlapQuery2D
    {
        /// <summary>在默认二维物理场景中查询点、圆、矩形或胶囊的重叠对象。</summary>
        /// <param name="shape">世界形状。扇区应使用带工作区的重载。</param>
        /// <param name="filter">二维接触过滤、忽略对象、刚体分组和排序策略。</param>
        /// <param name="results">调用方提供的非空碰撞体数组，返回后只读前 Count 项，其余槽位清空。</param>
        /// <returns>命中数和完整性。扇区返回 Invalidated，原因为 WorkspaceRequired。</returns>
        /// <exception cref="ArgumentNullException">结果数组为 null。</exception>
        /// <exception cref="ArgumentException">结果数组长度为零。</exception>
        /// <exception cref="ArgumentOutOfRangeException">形状或过滤范围无效。</exception>
        public static OverlapQueryResult2D Query(in OverlapShape2D shape, in OverlapFilter2D filter,
            Collider2D[] results) => Query(Physics2D.defaultPhysicsScene, shape, filter, results);

        /// <summary>在指定二维物理场景中查询无需工作区的重叠形状。</summary>
        /// <param name="scene">要读取的二维物理场景，无效时返回失效结果。</param>
        /// <param name="shape">世界空间的点、圆、矩形或胶囊。</param>
        /// <param name="filter">二维接触过滤、忽略对象、刚体分组和排序策略。</param>
        /// <param name="results">调用方提供的非空碰撞体数组，返回后只读前 Count 项，其余槽位清空。</param>
        /// <returns>筛选后的命中数与状态。传入扇区会清空数组并报告 WorkspaceRequired。</returns>
        /// <exception cref="ArgumentNullException">结果数组为 null。</exception>
        /// <exception cref="ArgumentException">结果数组长度为零。</exception>
        /// <exception cref="ArgumentOutOfRangeException">形状或过滤范围无效。</exception>
        public static OverlapQueryResult2D Query(PhysicsScene2D scene, in OverlapShape2D shape,
            in OverlapFilter2D filter, Collider2D[] results) => Query(scene, shape, filter, results, null);

        /// <summary>在默认二维物理场景中查询重叠，支持扇区及带内孔的圆环。</summary>
        /// <param name="shape">世界形状，扇区先按外圆取得候选再检查实际交集。</param>
        /// <param name="filter">二维接触过滤、忽略对象、刚体分组和排序策略。</param>
        /// <param name="results">调用方提供的非空碰撞体数组，返回后只读前 Count 项，其余槽位清空。</param>
        /// <param name="workspace">本次查询独占的工作区，由调用方复用并释放。扇区传 null 会使查询失效。</param>
        /// <returns>有效命中数、原生候选数及完整性。几何处理失败时清空输出并保留候选数。</returns>
        /// <exception cref="ArgumentNullException">结果数组为 null。</exception>
        /// <exception cref="ArgumentException">结果数组长度为零。</exception>
        /// <exception cref="ArgumentOutOfRangeException">形状或过滤范围无效。</exception>
        /// <exception cref="ObjectDisposedException">传入的工作区已释放。</exception>
        /// <exception cref="InvalidOperationException">传入的工作区正在执行另一查询。</exception>
        public static OverlapQueryResult2D Query(in OverlapShape2D shape, in OverlapFilter2D filter,
            Collider2D[] results, OverlapQueryWorkspace2D workspace) =>
            Query(Physics2D.defaultPhysicsScene, shape, filter, results, workspace);

        /// <summary>在指定二维物理场景中同步查询重叠，扇区使用工作区逐项检查候选几何。</summary>
        /// <param name="scene">要读取的二维物理场景，无效时返回失效结果。</param>
        /// <param name="shape">世界形状，默认值为原点处的点。</param>
        /// <param name="filter">二维接触过滤、忽略对象、刚体分组和排序策略。</param>
        /// <param name="results">调用方提供的非空碰撞体数组，返回后只读前 Count 项，其余槽位清空。</param>
        /// <param name="workspace">本次查询独占的工作区，由调用方复用并释放。扇区传 null 会使查询失效。</param>
        /// <returns>本次命中及候选数。失效时清空输出，具体原因见 <see cref="OverlapQueryResult2D.InvalidationReason"/>。</returns>
        /// <exception cref="ArgumentNullException">结果数组为 null。</exception>
        /// <exception cref="ArgumentException">结果数组长度为零。</exception>
        /// <exception cref="ArgumentOutOfRangeException">形状或过滤范围无效。</exception>
        /// <exception cref="ObjectDisposedException">传入的工作区已释放。</exception>
        /// <exception cref="InvalidOperationException">传入的工作区正在执行另一查询。</exception>
        public static OverlapQueryResult2D Query(PhysicsScene2D scene, in OverlapShape2D shape,
            in OverlapFilter2D filter, Collider2D[] results, OverlapQueryWorkspace2D workspace)
        {
            ValidateBuffer(results);
            shape.Validate();
            filter.Validate();
            workspace?.Begin();
            try
            {
                return QueryCore(scene, shape, filter, results, workspace);
            }
            finally
            {
                workspace?.End();
            }
        }

        private static OverlapQueryResult2D QueryCore(PhysicsScene2D scene, in OverlapShape2D shape,
            in OverlapFilter2D filter, Collider2D[] results, OverlapQueryWorkspace2D workspace)
        {
            bool isSector = shape.Kind == OverlapShapeKind2D.Sector;
            if (isSector && workspace == null)
            {
                Array.Clear(results, 0, results.Length);
                return new OverlapQueryResult2D(0, 0, OverlapQueryStatus.Invalidated,
                    OverlapQueryInvalidationReason.WorkspaceRequired);
            }
            bool isSceneValid = scene.IsValid();
            if (!isSceneValid || (filter.ContactFilter.useTriggers && !Physics2D.queriesHitTriggers))
            {
                Array.Clear(results, 0, results.Length);
                return new OverlapQueryResult2D(0, 0, OverlapQueryStatus.Invalidated,
                    isSceneValid
                        ? OverlapQueryInvalidationReason.TriggerQueriesDisabled
                        : OverlapQueryInvalidationReason.InvalidScene);
            }
            float broadRadius = 0;
            if (isSector && !workspace.TryBroadRadius(shape.OuterRadius, out broadRadius))
            {
                Array.Clear(results, 0, results.Length);
                return new OverlapQueryResult2D(0, 0, OverlapQueryStatus.Invalidated,
                    OverlapQueryInvalidationReason.InvalidGeometry);
            }
            int rawCount = isSector
                ? RawCircle(scene, shape.Center, broadRadius, filter.ContactFilter, results)
                : QueryRaw(scene, shape, filter.ContactFilter, results);
            // 完整性取决于原生候选是否饱和。即使随后剔除了环内孔中的全部对象，也不能断言没有漏项。
            var status = rawCount == results.Length ? OverlapQueryStatus.MayBeTruncated : OverlapQueryStatus.Complete;
            int count = 0;
            for (int i = 0; i < rawCount; i++)
            {
                if (filter.Allows(results[i]))
                {
                    if (isSector)
                    {
                        var reason = workspace.Intersects(results[i], shape, out bool hit);
                        if (reason != OverlapQueryInvalidationReason.None)
                        {
                            Array.Clear(results, 0, results.Length);
                            return new OverlapQueryResult2D(0, rawCount, OverlapQueryStatus.Invalidated, reason);
                        }
                        if (!hit)
                        {
                            continue;
                        }
                    }
                    results[count++] = results[i];
                }
            }
            // 单形状重叠按碰撞体返回。按刚体分组时先按身份、距离、实例 ID 排序，每组首项就是要保留的代表。
            if (filter.GroupByRigidbody)
            {
                OverlapQuerySorter.Sort(results, count, new ColliderComparer(shape.Center, byIdentity: true));
                int uniqueCount = 0;
                int previousIdentity = 0;
                for (int i = 0; i < count; i++)
                {
                    int identity = Identity(results[i]);
                    if (uniqueCount == 0 || identity != previousIdentity)
                    {
                        results[uniqueCount++] = results[i];
                        previousIdentity = identity;
                    }
                }
                count = uniqueCount;
            }
            if (filter.SortByDistance)
            {
                OverlapQuerySorter.Sort(results, count, new ColliderComparer(shape.Center, byIdentity: false));
            }
            Array.Clear(results, count, results.Length - count);
            return new OverlapQueryResult2D(count, rawCount, status);
        }

        /// <summary>在默认二维物理场景中扫掠单个形状，传入点时发射射线。</summary>
        /// <param name="shape">扫掠起始处的世界形状，不支持扇区。</param>
        /// <param name="direction">非零且有限的世界方向，内部会归一化。</param>
        /// <param name="distance">最大投射距离，单位为世界单位，允许零，须有限且非负。</param>
        /// <param name="filter">二维接触过滤、忽略对象、刚体分组和排序策略。</param>
        /// <param name="results">调用方提供的非空命中数组，返回后只读前 Count 项，其余槽位清空。</param>
        /// <returns>筛选后的原生命中数与完整性，扇区返回 UnsupportedCast。</returns>
        /// <exception cref="ArgumentNullException">结果数组为 null。</exception>
        /// <exception cref="ArgumentException">结果数组长度为零。</exception>
        /// <exception cref="ArgumentOutOfRangeException">形状、方向或投射距离无效。</exception>
        public static OverlapQueryResult2D Cast(in OverlapShape2D shape, Vector2 direction, float distance,
            in OverlapFilter2D filter, RaycastHit2D[] results) =>
            Cast(Physics2D.defaultPhysicsScene, shape, direction, distance, filter, results);

        /// <summary>在指定二维物理场景中扫掠。点按射线处理，起点在碰撞体内时遵循 Physics2D.queriesStartInColliders。</summary>
        /// <param name="scene">要读取的二维物理场景，无效时返回失效结果。</param>
        /// <param name="shape">世界空间的起始点、圆、矩形或胶囊。</param>
        /// <param name="direction">非零且有限的世界方向，内部会归一化。</param>
        /// <param name="distance">最大投射距离，单位为世界单位，允许零，须有限且非负。</param>
        /// <param name="filter">二维接触过滤、忽略对象、刚体分组和排序策略。</param>
        /// <param name="results">调用方提供的非空命中数组，返回后只读前 Count 项，其余槽位清空。</param>
        /// <returns>原生候选数、有效命中数及状态。扇区不执行投射，清空输出并报告 UnsupportedCast。</returns>
        /// <exception cref="ArgumentNullException">结果数组为 null。</exception>
        /// <exception cref="ArgumentException">结果数组长度为零。</exception>
        /// <exception cref="ArgumentOutOfRangeException">形状、方向或投射距离无效。</exception>
        public static OverlapQueryResult2D Cast(PhysicsScene2D scene, in OverlapShape2D shape,
            Vector2 direction, float distance, in OverlapFilter2D filter, RaycastHit2D[] results)
        {
            ValidateBuffer(results);
            shape.Validate();
            filter.Validate();
            direction = ValidateCast(direction, distance);
            if (shape.Kind == OverlapShapeKind2D.Sector)
            {
                Array.Clear(results, 0, results.Length);
                return new OverlapQueryResult2D(0, 0, OverlapQueryStatus.Invalidated,
                    OverlapQueryInvalidationReason.UnsupportedCast);
            }
            bool isSceneValid = scene.IsValid();
            if (!isSceneValid || (filter.ContactFilter.useTriggers && !Physics2D.queriesHitTriggers))
            {
                Array.Clear(results, 0, results.Length);
                return new OverlapQueryResult2D(0, 0, OverlapQueryStatus.Invalidated,
                    isSceneValid
                        ? OverlapQueryInvalidationReason.TriggerQueriesDisabled
                        : OverlapQueryInvalidationReason.InvalidScene);
            }
            int rawCount = CastRaw(scene, shape, direction, distance, filter.ContactFilter, results);
            var status = rawCount == results.Length ? OverlapQueryStatus.MayBeTruncated : OverlapQueryStatus.Complete;
            int count = 0;
            for (int i = 0; i < rawCount; i++)
            {
                if (filter.Allows(results[i].collider))
                {
                    results[count++] = results[i];
                }
            }
            if (filter.GroupByRigidbody)
            {
                OverlapQuerySorter.Sort(results, count, new HitComparer(byIdentity: true));
                int uniqueCount = 0;
                int previousIdentity = 0;
                for (int i = 0; i < count; i++)
                {
                    int identity = Identity(results[i].collider);
                    if (uniqueCount == 0 || identity != previousIdentity)
                    {
                        results[uniqueCount++] = results[i];
                        previousIdentity = identity;
                    }
                }
                count = uniqueCount;
            }
            if (filter.SortByDistance)
            {
                OverlapQuerySorter.Sort(results, count, new HitComparer(byIdentity: false));
            }
            Array.Clear(results, count, results.Length - count);
            return new OverlapQueryResult2D(count, rawCount, status);
        }

        // 扇区先走外圆查询，再由工作区判断交集。这里仅转发 Unity 原生支持的形状。
        internal static int QueryRaw(PhysicsScene2D scene, in OverlapShape2D shape,
            ContactFilter2D contactFilter, Collider2D[] results)
        {
            switch (shape.Kind)
            {
                case OverlapShapeKind2D.Point:
                    return RawPoint(scene, shape.Center, contactFilter, results);
                case OverlapShapeKind2D.Circle:
                    return RawCircle(scene, shape.Center, shape.Radius, contactFilter, results);
                case OverlapShapeKind2D.Box:
                    return RawBox(scene, shape.Center, shape.Size, shape.Angle, contactFilter, results);
                case OverlapShapeKind2D.Capsule:
                    return RawCapsule(scene, shape.Center, shape.Size, shape.CapsuleDirection, shape.Angle, contactFilter, results);
                default:
                    throw new ArgumentOutOfRangeException(nameof(shape));
            }
        }

        internal static int RawPoint(PhysicsScene2D scene, Vector2 point, ContactFilter2D filter, Collider2D[] results) =>
            scene.OverlapPoint(point, filter, results);

        internal static int RawCircle(PhysicsScene2D scene, Vector2 point, float radius,
            ContactFilter2D filter, Collider2D[] results) => scene.OverlapCircle(point, radius, filter, results);

        internal static int RawBox(PhysicsScene2D scene, Vector2 point, Vector2 size, float angle,
            ContactFilter2D filter, Collider2D[] results) => scene.OverlapBox(point, size, angle, filter, results);

        internal static int RawCapsule(PhysicsScene2D scene, Vector2 point, Vector2 size,
            CapsuleDirection2D direction, float angle, ContactFilter2D filter, Collider2D[] results) =>
            scene.OverlapCapsule(point, size, direction, angle, filter, results);

        internal static int CastRaw(PhysicsScene2D scene, in OverlapShape2D shape, Vector2 direction,
            float distance, ContactFilter2D contactFilter, RaycastHit2D[] results)
        {
            switch (shape.Kind)
            {
                case OverlapShapeKind2D.Point:
                    return scene.Raycast(shape.Center, direction, distance, contactFilter, results);
                case OverlapShapeKind2D.Circle:
                    return scene.CircleCast(shape.Center, shape.Radius, direction, distance, contactFilter, results);
                case OverlapShapeKind2D.Box:
                    return scene.BoxCast(shape.Center, shape.Size, shape.Angle, direction, distance, contactFilter, results);
                case OverlapShapeKind2D.Capsule:
                    return scene.CapsuleCast(shape.Center, shape.Size, shape.CapsuleDirection, shape.Angle,
                        direction, distance, contactFilter, results);
                default:
                    throw new ArgumentOutOfRangeException(nameof(shape));
            }
        }

        private static void ValidateBuffer<T>(T[] results)
        {
            if (results == null)
            {
                throw new ArgumentNullException(nameof(results));
            }
            if (results.Length == 0)
            {
                throw new ArgumentException("A nonempty caller buffer is required.", nameof(results));
            }
        }

        private static Vector2 ValidateCast(Vector2 direction, float distance)
        {
            OverlapShape2D.ValidateVector(direction, nameof(direction));
            if (!OverlapShape2D.IsFinite(distance) || distance < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(distance));
            }
            float max = Mathf.Max(Mathf.Abs(direction.x), Mathf.Abs(direction.y));
            if (max == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(direction));
            }
            // 先按最大分量缩放到单位量级，避免极大或极小的有限方向在求模时溢出或下溢。
            return new Vector2(direction.x / max, direction.y / max).normalized;
        }

        private static int Identity(Collider2D collider)
        {
            if (!collider)
            {
                return 0;
            }
            var body = collider.attachedRigidbody;
            return body ? body.GetInstanceID() : collider.GetInstanceID();
        }

        private readonly struct ColliderComparer : IComparer<Collider2D>
        {
            private readonly Vector2 _center;
            private readonly bool _byIdentity;

            public ColliderComparer(Vector2 center, bool byIdentity)
            {
                _center = center;
                _byIdentity = byIdentity;
            }

            public int Compare(Collider2D left, Collider2D right)
            {
                if (_byIdentity)
                {
                    int identityComparison = Identity(left).CompareTo(Identity(right));
                    if (identityComparison != 0)
                    {
                        return identityComparison;
                    }
                }
                if (!left || !right)
                {
                    return (left ? 1 : 0).CompareTo(right ? 1 : 0);
                }
                int distanceComparison = DistanceSquared(left.bounds.ClosestPoint(_center))
                    .CompareTo(DistanceSquared(right.bounds.ClosestPoint(_center)));
                if (distanceComparison != 0)
                {
                    return distanceComparison;
                }

                return left.GetInstanceID().CompareTo(right.GetInstanceID());
            }

            private double DistanceSquared(Vector2 point)
            {
                double x = (double)point.x - _center.x;
                double y = (double)point.y - _center.y;
                return x * x + y * y;
            }
        }

        private readonly struct HitComparer : IComparer<RaycastHit2D>
        {
            private readonly bool _byIdentity;

            public HitComparer(bool byIdentity) => _byIdentity = byIdentity;

            public int Compare(RaycastHit2D left, RaycastHit2D right)
            {
                var leftCollider = left.collider;
                var rightCollider = right.collider;
                if (_byIdentity)
                {
                    int identityComparison = Identity(leftCollider).CompareTo(Identity(rightCollider));
                    if (identityComparison != 0)
                    {
                        return identityComparison;
                    }
                }
                int distanceComparison = left.distance.CompareTo(right.distance);
                if (distanceComparison != 0)
                {
                    return distanceComparison;
                }

                int leftId = leftCollider ? leftCollider.GetInstanceID() : 0;
                int rightId = rightCollider ? rightCollider.GetInstanceID() : 0;
                return leftId.CompareTo(rightId);
            }
        }
    }
}
