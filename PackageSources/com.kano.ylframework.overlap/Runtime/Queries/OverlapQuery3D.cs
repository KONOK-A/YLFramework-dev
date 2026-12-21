using System;
using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Overlap
{
    /// <summary>在主线程同步查询三维重叠、形状扫掠或射线命中，写入调用方的数组。</summary>
    /// <remarks>调用方负责物理位姿同步。数组不会扩容或保留，参数校验失败时不改写。
    /// <para>原生候选恰好填满数组即可能截断。清除忽略项、剔除曲面外候选或按刚体分组后仍须检查 Status。</para></remarks>
    public static class OverlapQuery3D
    {
        /// <summary>在默认三维物理场景中查询球、盒或胶囊的重叠对象。</summary>
        /// <param name="shape">世界形状。扇区和圆锥需使用带工作区的重载。</param>
        /// <param name="filter">层掩码、Trigger、忽略对象、刚体分组和排序策略。</param>
        /// <param name="results">调用方提供的非空碰撞体数组，返回后只读前 Count 项，其余槽位清空。</param>
        /// <returns>命中数、候选数与状态。扇区和圆锥返回失效结果。</returns>
        /// <exception cref="ArgumentNullException">结果数组为 null。</exception>
        /// <exception cref="ArgumentException">结果数组长度为零。</exception>
        /// <exception cref="ArgumentOutOfRangeException">形状无效，例如传入默认的零半径形状。</exception>
        public static OverlapQueryResult3D Query(in OverlapShape3D shape, in OverlapFilter3D filter,
            Collider[] results) => Query(Physics.defaultPhysicsScene, shape, filter, results);

        /// <summary>在指定三维物理场景中查询无需工作区的重叠形状。</summary>
        /// <param name="scene">要读取的三维物理场景，无效时返回失效结果。</param>
        /// <param name="shape">世界空间的球、盒或胶囊。</param>
        /// <param name="filter">层掩码、Trigger、忽略对象、刚体分组和排序策略。</param>
        /// <param name="results">调用方提供的非空碰撞体数组，返回后只读前 Count 项，其余槽位清空。</param>
        /// <returns>筛选后的命中数及完整性。扇区和圆锥需播放模式和工作区，否则查询失效。</returns>
        /// <exception cref="ArgumentNullException">结果数组为 null。</exception>
        /// <exception cref="ArgumentException">结果数组长度为零。</exception>
        /// <exception cref="ArgumentOutOfRangeException">形状无效，例如传入默认的零半径形状。</exception>
        public static OverlapQueryResult3D Query(PhysicsScene scene, in OverlapShape3D shape,
            in OverlapFilter3D filter, Collider[] results) => Query(scene, shape, filter, results, null);

        /// <summary>在默认三维物理场景中查询重叠，支持用凸部件近似扇区和圆锥。</summary>
        /// <param name="shape">世界形状。曲面查询的原生候选来自包围形状。</param>
        /// <param name="filter">层掩码、Trigger、忽略对象、刚体分组和排序策略。</param>
        /// <param name="results">调用方提供的非空碰撞体数组，返回后只读前 Count 项，其余槽位清空。</param>
        /// <param name="workspace">由调用方独占、复用并释放，普通形状可传 null。扇区和圆锥在播放模式下需要此工作区。</param>
        /// <returns>有效命中数、原生候选数及完整性。曲面处理失败时清空输出，保留已取得的候选数。</returns>
        /// <exception cref="ArgumentNullException">结果数组为 null。</exception>
        /// <exception cref="ArgumentException">结果数组长度为零。</exception>
        /// <exception cref="ArgumentOutOfRangeException">形状无效，例如传入默认的零半径形状。</exception>
        /// <exception cref="ObjectDisposedException">传入的工作区已释放。</exception>
        /// <exception cref="InvalidOperationException">传入的工作区正在执行另一查询。</exception>
        public static OverlapQueryResult3D Query(in OverlapShape3D shape, in OverlapFilter3D filter,
            Collider[] results, OverlapQueryWorkspace3D workspace) => Query(Physics.defaultPhysicsScene, shape, filter, results, workspace);

        /// <summary>在指定三维物理场景中查询重叠，曲面查询用工作区比较凸部件与候选几何副本。</summary>
        /// <param name="scene">要读取的三维物理场景，无效时返回失效结果。</param>
        /// <param name="shape">世界形状，扇区和圆锥的近似精度由工作区配置。</param>
        /// <param name="filter">层掩码、Trigger、忽略对象、刚体分组和排序策略。</param>
        /// <param name="results">调用方提供的非空碰撞体数组，返回后只读前 Count 项，其余槽位清空。</param>
        /// <param name="workspace">由调用方独占、复用并释放，普通形状可传 null。扇区和圆锥在播放模式下需要此工作区。</param>
        /// <returns>原场景的命中数与完整性。失效时清空输出，原因见 <see cref="OverlapQueryResult3D.InvalidationReason"/>。</returns>
        /// <exception cref="ArgumentNullException">结果数组为 null。</exception>
        /// <exception cref="ArgumentException">结果数组长度为零。</exception>
        /// <exception cref="ArgumentOutOfRangeException">形状无效，例如传入默认的零半径形状。</exception>
        /// <exception cref="ObjectDisposedException">传入的工作区已释放。</exception>
        /// <exception cref="InvalidOperationException">传入的工作区正在执行另一查询。</exception>
        public static OverlapQueryResult3D Query(PhysicsScene scene, in OverlapShape3D shape,
            in OverlapFilter3D filter, Collider[] results, OverlapQueryWorkspace3D workspace)
        {
            ValidateBuffer(results);
            shape.Validate();
            workspace?.Begin();
            try
            {
                if (!scene.IsValid())
                {
                    Array.Clear(results, 0, results.Length);
                    return new OverlapQueryResult3D(0, 0, OverlapQueryStatus.Invalidated, OverlapQueryInvalidationReason.InvalidScene);
                }
                if (shape.NeedsWorkspace && (!Application.isPlaying || workspace == null))
                {
                    Array.Clear(results, 0, results.Length);
                    return new OverlapQueryResult3D(0, 0, OverlapQueryStatus.Invalidated,
                        Application.isPlaying ? OverlapQueryInvalidationReason.WorkspaceRequired : OverlapQueryInvalidationReason.RequiresPlayMode);
                }
                if (shape.NeedsWorkspace)
                {
                    var reason = workspace.Prepare(shape);
                    if (reason != OverlapQueryInvalidationReason.None)
                    {
                        Array.Clear(results, 0, results.Length);
                        return new OverlapQueryResult3D(0, 0, OverlapQueryStatus.Invalidated, reason);
                    }
                }
                // 曲面先用包围形状取得候选，再在私有场景验证。候选已满时，即使验证后零命中也不能恢复完整性。
                int rawCount = QueryRaw(scene, shape.NeedsWorkspace ? workspace.BroadShape : shape, filter, results);
                var status = rawCount == results.Length ? OverlapQueryStatus.MayBeTruncated : OverlapQueryStatus.Complete;
                int count = 0;
                for (int i = 0; i < rawCount; i++)
                {
                    if (filter.Allows(results[i]))
                    {
                        if (shape.NeedsWorkspace)
                        {
                            var reason = workspace.Intersects(results[i], shape, out bool hit);
                            if (reason != OverlapQueryInvalidationReason.None)
                            {
                                Array.Clear(results, 0, results.Length);
                                return new OverlapQueryResult3D(0, rawCount, OverlapQueryStatus.Invalidated, reason);
                            }
                            if (!hit)
                            {
                                continue;
                            }
                        }
                        results[count++] = results[i];
                    }
                }
                // 先按刚体身份聚集，再按距离和碰撞体 ID 排列。每组只取第一项，之后才按需对代表做全局排序。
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
                return new OverlapQueryResult3D(count, rawCount, status);
            }
            finally
            {
                workspace?.End();
            }
        }

        /// <summary>在默认三维物理场景中扫掠球、盒或胶囊。</summary>
        /// <param name="shape">起始世界形状。起始重叠的命中由原生查询决定。</param>
        /// <param name="direction">非零且有限的世界方向，内部会归一化。</param>
        /// <param name="distance">最大投射距离，单位为世界单位，允许零，须有限且非负。</param>
        /// <param name="filter">层掩码、Trigger、忽略对象、刚体分组和排序策略。</param>
        /// <param name="results">调用方提供的非空命中数组，返回后只读前 Count 项，其余槽位清空。</param>
        /// <returns>筛选后的命中数和完整性。扇区或圆锥返回 UnsupportedCast。</returns>
        /// <exception cref="ArgumentNullException">结果数组为 null。</exception>
        /// <exception cref="ArgumentException">结果数组长度为零。</exception>
        /// <exception cref="ArgumentOutOfRangeException">形状、方向或投射距离无效。</exception>
        public static OverlapQueryResult3D Cast(in OverlapShape3D shape, Vector3 direction, float distance,
            in OverlapFilter3D filter, RaycastHit[] results) =>
            Cast(Physics.defaultPhysicsScene, shape, direction, distance, filter, results);

        /// <summary>在指定三维物理场景中扫掠，保留原生命中，不补造起始重叠的接触。</summary>
        /// <param name="scene">要读取的三维物理场景，无效时返回失效结果。</param>
        /// <param name="shape">起始处的世界空间球、盒或胶囊。</param>
        /// <param name="direction">非零且有限的世界方向，内部会归一化。</param>
        /// <param name="distance">最大投射距离，单位为世界单位，允许零，须有限且非负。</param>
        /// <param name="filter">层掩码、Trigger、忽略对象、刚体分组和排序策略。</param>
        /// <param name="results">调用方提供的非空命中数组，返回后只读前 Count 项，其余槽位清空。</param>
        /// <returns>有效命中数与状态。扇区或圆锥不执行扫掠，清空输出并报告 UnsupportedCast。</returns>
        /// <exception cref="ArgumentNullException">结果数组为 null。</exception>
        /// <exception cref="ArgumentException">结果数组长度为零。</exception>
        /// <exception cref="ArgumentOutOfRangeException">形状、方向或投射距离无效。</exception>
        public static OverlapQueryResult3D Cast(PhysicsScene scene, in OverlapShape3D shape,
            Vector3 direction, float distance, in OverlapFilter3D filter, RaycastHit[] results)
        {
            ValidateBuffer(results);
            shape.Validate();
            direction = ValidateCast(direction, distance);
            if (shape.NeedsWorkspace)
            {
                Array.Clear(results, 0, results.Length);
                return new OverlapQueryResult3D(0, 0, OverlapQueryStatus.Invalidated, OverlapQueryInvalidationReason.UnsupportedCast);
            }
            if (!scene.IsValid())
            {
                Array.Clear(results, 0, results.Length);
                return new OverlapQueryResult3D(0, 0, OverlapQueryStatus.Invalidated, OverlapQueryInvalidationReason.InvalidScene);
            }
            return ProcessHits(CastRaw(scene, shape, direction, distance, filter, results), filter, results);
        }

        /// <summary>在默认三维物理场景中发射无体积射线。</summary>
        /// <param name="origin">有限的世界空间起点。</param>
        /// <param name="direction">非零且有限的世界方向，内部会归一化。</param>
        /// <param name="distance">最大投射距离，单位为世界单位，允许零，须有限且非负。</param>
        /// <param name="filter">层掩码、Trigger、忽略对象、刚体分组和排序策略。</param>
        /// <param name="results">调用方提供的非空命中数组，返回后只读前 Count 项，其余槽位清空。</param>
        /// <returns>原生候选数、筛选后的射线命中数及结果完整性。</returns>
        /// <exception cref="ArgumentNullException">结果数组为 null。</exception>
        /// <exception cref="ArgumentException">结果数组长度为零。</exception>
        /// <exception cref="ArgumentOutOfRangeException">起点、方向或投射距离无效。</exception>
        public static OverlapQueryResult3D Raycast(Vector3 origin, Vector3 direction, float distance,
            in OverlapFilter3D filter, RaycastHit[] results) =>
            Raycast(Physics.defaultPhysicsScene, origin, direction, distance, filter, results);

        /// <summary>在指定三维物理场景中按起点和方向查询射线命中。</summary>
        /// <param name="scene">要读取的三维物理场景，无效时返回失效结果。</param>
        /// <param name="origin">有限的世界空间起点。</param>
        /// <param name="direction">非零且有限的世界方向，内部会归一化。</param>
        /// <param name="distance">最大投射距离，单位为世界单位，允许零，须有限且非负。</param>
        /// <param name="filter">层掩码、Trigger、忽略对象、刚体分组和排序策略。</param>
        /// <param name="results">调用方提供的非空命中数组，返回后只读前 Count 项，其余槽位清空。</param>
        /// <returns>命中数和完整性。场景失效时清空输出并报告 InvalidScene。</returns>
        /// <exception cref="ArgumentNullException">结果数组为 null。</exception>
        /// <exception cref="ArgumentException">结果数组长度为零。</exception>
        /// <exception cref="ArgumentOutOfRangeException">起点、方向或投射距离无效。</exception>
        public static OverlapQueryResult3D Raycast(PhysicsScene scene, Vector3 origin, Vector3 direction,
            float distance, in OverlapFilter3D filter, RaycastHit[] results)
        {
            ValidateBuffer(results);
            OverlapShape3D.ValidateVector(origin, nameof(origin));
            direction = ValidateCast(direction, distance);
            if (!scene.IsValid())
            {
                Array.Clear(results, 0, results.Length);
                return new OverlapQueryResult3D(0, 0, OverlapQueryStatus.Invalidated, OverlapQueryInvalidationReason.InvalidScene);
            }
            int rawCount = scene.Raycast(origin, direction, results, distance, filter.LayerMask, filter.TriggerInteraction);
            return ProcessHits(rawCount, filter, results);
        }

        private static OverlapQueryResult3D ProcessHits(int rawCount, in OverlapFilter3D filter, RaycastHit[] results)
        {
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
            return new OverlapQueryResult3D(count, rawCount, status);
        }

        internal static int QueryRaw(PhysicsScene scene, in OverlapShape3D shape,
            in OverlapFilter3D filter, Collider[] results)
        {
            switch (shape.Kind)
            {
                case OverlapShapeKind3D.Sphere:
                    return RawSphere(scene, shape.Center, shape.Radius, results, filter.LayerMask, filter.TriggerInteraction);
                case OverlapShapeKind3D.Box:
                    return RawBox(scene, shape.Center, shape.Size * 0.5f, results, shape.Orientation,
                        filter.LayerMask, filter.TriggerInteraction);
                case OverlapShapeKind3D.Capsule:
                    return RawCapsule(scene, shape.Point1, shape.Point2, shape.Radius, results,
                        filter.LayerMask, filter.TriggerInteraction);
                default:
                    throw new ArgumentOutOfRangeException(nameof(shape));
            }
        }

        internal static int RawSphere(PhysicsScene scene, Vector3 center, float radius, Collider[] results,
            int layerMask, QueryTriggerInteraction triggerInteraction) =>
            scene.OverlapSphere(center, radius, results, layerMask, triggerInteraction);

        internal static int RawBox(PhysicsScene scene, Vector3 center, Vector3 halfExtents, Collider[] results,
            Quaternion orientation, int layerMask, QueryTriggerInteraction triggerInteraction) =>
            scene.OverlapBox(center, halfExtents, results, orientation, layerMask, triggerInteraction);

        internal static int RawCapsule(PhysicsScene scene, Vector3 point1, Vector3 point2, float radius,
            Collider[] results, int layerMask, QueryTriggerInteraction triggerInteraction) =>
            scene.OverlapCapsule(point1, point2, radius, results, layerMask, triggerInteraction);

        internal static int CastRaw(PhysicsScene scene, in OverlapShape3D shape, Vector3 direction,
            float distance, in OverlapFilter3D filter, RaycastHit[] results)
        {
            switch (shape.Kind)
            {
                case OverlapShapeKind3D.Sphere:
                    return scene.SphereCast(shape.Center, shape.Radius, direction, results, distance,
                        filter.LayerMask, filter.TriggerInteraction);
                case OverlapShapeKind3D.Box:
                    return scene.BoxCast(shape.Center, shape.Size * 0.5f, direction, results, shape.Orientation,
                        distance, filter.LayerMask, filter.TriggerInteraction);
                case OverlapShapeKind3D.Capsule:
                    return scene.CapsuleCast(shape.Point1, shape.Point2, shape.Radius, direction, results, distance,
                        filter.LayerMask, filter.TriggerInteraction);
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

        private static Vector3 ValidateCast(Vector3 direction, float distance)
        {
            OverlapShape3D.ValidateVector(direction, nameof(direction));
            if (!OverlapShape3D.IsFinite(distance) || distance < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(distance));
            }
            float max = Mathf.Max(Mathf.Abs(direction.x), Mathf.Max(Mathf.Abs(direction.y), Mathf.Abs(direction.z)));
            if (max == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(direction));
            }
            return new Vector3(direction.x / max, direction.y / max, direction.z / max).normalized;
        }

        private static int Identity(Collider collider)
        {
            if (!collider)
            {
                return 0;
            }
            var body = collider.attachedRigidbody;
            return body ? body.GetInstanceID() : collider.GetInstanceID();
        }

        private readonly struct ColliderComparer : IComparer<Collider>
        {
            private readonly Vector3 _center;
            private readonly bool _byIdentity;

            public ColliderComparer(Vector3 center, bool byIdentity)
            {
                _center = center;
                _byIdentity = byIdentity;
            }

            public int Compare(Collider left, Collider right)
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
                // 原生重叠也支持非凸网格和地形。统一用世界包围盒测距，避开这些形状不支持的几何最近点查询。
                int distanceComparison = DistanceSquared(left.bounds.ClosestPoint(_center))
                    .CompareTo(DistanceSquared(right.bounds.ClosestPoint(_center)));
                if (distanceComparison != 0)
                {
                    return distanceComparison;
                }

                return left.GetInstanceID().CompareTo(right.GetInstanceID());
            }

            private double DistanceSquared(Vector3 point)
            {
                double x = (double)point.x - _center.x;
                double y = (double)point.y - _center.y;
                double z = (double)point.z - _center.z;
                return x * x + y * y + z * z;
            }
        }

        private readonly struct HitComparer : IComparer<RaycastHit>
        {
            private readonly bool _byIdentity;

            public HitComparer(bool byIdentity) => _byIdentity = byIdentity;

            public int Compare(RaycastHit left, RaycastHit right)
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
