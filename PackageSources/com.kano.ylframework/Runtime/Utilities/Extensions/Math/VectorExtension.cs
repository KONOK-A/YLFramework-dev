using UnityEngine;

namespace YLFramework.Extensions
{
    /// <summary>计算方向和距离，或从已有向量构造新值。</summary>
    /// <remarks>涉及 Transform 的查询要求两端对象都存活。局部距离直接比较各自的父空间坐标，父空间不同可能无法反映实际间距。</remarks>
    public static class VectorExtension
    {
        #region 计算方向

        /// <summary>求从自身指向目标的世界空间位移。</summary>
        /// <param name="self">提供起点位置的对象。</param>
        /// <param name="to">提供终点位置的对象。</param>
        /// <returns>终点减起点的三维向量，保留长度。</returns>
        public static Vector3 DirectionTo(this Component self, Component to) =>
            to.transform.position - self.transform.position;
        /// <inheritdoc cref="DirectionTo(Component, Component)"/>
        public static Vector3 DirectionTo(this GameObject self, GameObject to) =>
            to.transform.position - self.transform.position;
        /// <inheritdoc cref="DirectionTo(Component, Component)"/>
        public static Vector3 DirectionTo(this Component self, GameObject to) =>
            to.transform.position - self.transform.position;
        /// <inheritdoc cref="DirectionTo(Component, Component)"/>
        public static Vector3 DirectionTo(this GameObject self, Component to) =>
            to.transform.position - self.transform.position;
        /// <summary>求从指定起点指向自身的世界空间位移。</summary>
        /// <param name="self">提供终点位置的对象。</param>
        /// <param name="from">提供起点位置的对象。</param>
        /// <returns>自身位置减起点位置的三维向量，保留长度。</returns>
        public static Vector3 DirectionFrom(this Component self, Component from) =>
            self.transform.position - from.transform.position;
        /// <inheritdoc cref="DirectionFrom(Component, Component)"/>
        public static Vector3 DirectionFrom(this GameObject self, GameObject from) =>
            self.transform.position - from.transform.position;
        /// <inheritdoc cref="DirectionFrom(Component, Component)"/>
        public static Vector3 DirectionFrom(this GameObject self, Component from) =>
            self.transform.position - from.transform.position;
        /// <inheritdoc cref="DirectionFrom(Component, Component)"/>
        public static Vector3 DirectionFrom(this Component self, GameObject from) =>
            self.transform.position - from.transform.position;
        /// <summary>求从自身指向目标的世界空间单位方向。</summary>
        /// <param name="self">方向的起点。</param>
        /// <param name="to">方向的终点。</param>
        /// <returns>三维单位向量，位移过小无法归一化时为零向量。</returns>
        public static Vector3 NormalizedDirectionTo(this Component self, Component to) =>
            self.DirectionTo(to).normalized;
        /// <inheritdoc cref="NormalizedDirectionTo(Component, Component)"/>
        public static Vector3 NormalizedDirectionTo(this GameObject self, GameObject to) =>
            self.DirectionTo(to).normalized;
        /// <inheritdoc cref="NormalizedDirectionTo(Component, Component)"/>
        public static Vector3 NormalizedDirectionTo(this Component self, GameObject to) =>
            self.DirectionTo(to).normalized;
        /// <inheritdoc cref="NormalizedDirectionTo(Component, Component)"/>
        public static Vector3 NormalizedDirectionTo(this GameObject self, Component to) =>
            self.DirectionTo(to).normalized;
        /// <summary>求从起点指向自身的世界空间单位方向。</summary>
        /// <param name="self">方向的终点。</param>
        /// <param name="from">方向的起点。</param>
        /// <returns>三维单位向量，位移过小无法归一化时为零向量。</returns>
        public static Vector3 NormalizedDirectionFrom(this Component self, Component from) =>
            self.DirectionFrom(from).normalized;
        /// <inheritdoc cref="NormalizedDirectionFrom(Component, Component)"/>
        public static Vector3 NormalizedDirectionFrom(this GameObject self, GameObject from) =>
            self.DirectionFrom(from).normalized;
        /// <inheritdoc cref="NormalizedDirectionFrom(Component, Component)"/>
        public static Vector3 NormalizedDirectionFrom(this GameObject self, Component from) =>
            self.DirectionFrom(from).normalized;
        /// <inheritdoc cref="NormalizedDirectionFrom(Component, Component)"/>
        public static Vector3 NormalizedDirectionFrom(this Component self, GameObject from) =>
            self.DirectionFrom(from).normalized;
        /// <summary>求从自身到目标在世界 XY 平面上的位移。</summary>
        /// <param name="self">提供起点位置的对象。</param>
        /// <param name="to">提供终点位置的对象。</param>
        /// <returns>终点与起点的 x、y 坐标差，保留长度。</returns>
        public static Vector2 Direction2DTo(this Component self, Component to) =>
            to.transform.position - self.transform.position;
        /// <inheritdoc cref="Direction2DTo(Component, Component)"/>
        public static Vector2 Direction2DTo(this GameObject self, GameObject to) =>
            to.transform.position - self.transform.position;
        /// <inheritdoc cref="Direction2DTo(Component, Component)"/>
        public static Vector2 Direction2DTo(this Component self, GameObject to) =>
            to.transform.position - self.transform.position;
        /// <inheritdoc cref="Direction2DTo(Component, Component)"/>
        public static Vector2 Direction2DTo(this GameObject self, Component to) =>
            to.transform.position - self.transform.position;
        /// <summary>求从起点到自身在世界 XY 平面上的位移。</summary>
        /// <param name="self">提供终点位置的对象。</param>
        /// <param name="from">提供起点位置的对象。</param>
        /// <returns>自身与起点的 x、y 坐标差，保留长度。</returns>
        public static Vector2 Direction2DFrom(this Component self, Component from) =>
            self.transform.position - from.transform.position;
        /// <inheritdoc cref="Direction2DFrom(Component, Component)"/>
        public static Vector2 Direction2DFrom(this GameObject self, GameObject from) =>
            self.transform.position - from.transform.position;
        /// <inheritdoc cref="Direction2DFrom(Component, Component)"/>
        public static Vector2 Direction2DFrom(this GameObject self, Component from) =>
            self.transform.position - from.transform.position;
        /// <inheritdoc cref="Direction2DFrom(Component, Component)"/>
        public static Vector2 Direction2DFrom(this Component self, GameObject from) =>
            self.transform.position - from.transform.position;

        /// <summary>在世界 XY 平面上求从自身指向目标的单位方向。</summary>
        /// <param name="self">方向的起点。</param>
        /// <param name="to">方向的终点。</param>
        /// <returns>忽略 z 后归一化的方向，平面位移过小时为零向量。</returns>
        public static Vector2 NormalizedDirection2DTo(this Component self, Component to) =>
            self.Direction2DTo(to).normalized;

        /// <inheritdoc cref="NormalizedDirection2DTo(Component, Component)"/>
        public static Vector2 NormalizedDirection2DTo(this GameObject self, GameObject to) =>
            self.Direction2DTo(to).normalized;

        /// <inheritdoc cref="NormalizedDirection2DTo(Component, Component)"/>
        public static Vector2 NormalizedDirection2DTo(this Component self, GameObject to) =>
            self.Direction2DTo(to).normalized;

        /// <inheritdoc cref="NormalizedDirection2DTo(Component, Component)"/>
        public static Vector2 NormalizedDirection2DTo(this GameObject self, Component to) =>
            self.Direction2DTo(to).normalized;

        /// <summary>在世界 XY 平面上求从起点指向自身的单位方向。</summary>
        /// <param name="self">方向的终点。</param>
        /// <param name="from">方向的起点。</param>
        /// <returns>忽略 z 后归一化的方向，平面位移过小时为零向量。</returns>
        public static Vector2 NormalizedDirection2DFrom(this Component self, Component from) =>
            self.Direction2DFrom(from).normalized;

        /// <inheritdoc cref="NormalizedDirection2DFrom(Component, Component)"/>
        public static Vector2 NormalizedDirection2DFrom(this GameObject self, GameObject from) =>
            self.Direction2DFrom(from).normalized;

        /// <inheritdoc cref="NormalizedDirection2DFrom(Component, Component)"/>
        public static Vector2 NormalizedDirection2DFrom(this GameObject self, Component from) =>
            self.Direction2DFrom(from).normalized;

        /// <inheritdoc cref="NormalizedDirection2DFrom(Component, Component)"/>
        public static Vector2 NormalizedDirection2DFrom(this Component self, GameObject from) =>
            self.Direction2DFrom(from).normalized;


        #endregion

        #region Vector2、Vector3转换

        /// <summary>截取 Vector3 的 x/y 生成 Vector2。</summary>
        /// <param name="self">要舍弃 z 分量的向量。</param>
        /// <returns>原向量的 x、y 组成的二维向量。</returns>
        public static Vector2 ToVector2(this Vector3 self) => new Vector2(self.x, self.y);

        /// <summary>用 Vector2 的 x/y 与指定 z 生成 Vector3（z 默认 0）。</summary>
        /// <param name="self">提供 x、y 分量的向量。</param>
        /// <param name="z">新增的第三个分量，默认 0。</param>
        /// <returns>组合后的三维向量。</returns>
        public static Vector3 ToVector3(this Vector2 self, float z = 0)
        {
            return new Vector3(self.x, self.y, z);
        }

        #endregion

        #region 单一属性设置

        /// <summary>在三维向量的副本上替换 x 分量。</summary>
        /// <param name="self">提供其余分量的原向量。</param>
        /// <param name="x">新的横向分量。</param>
        /// <returns>保留原 y、z 的新向量。</returns>
        public static Vector3 X(this Vector3 self, float x)
        {
            self.x = x;
            return self;
        }
        /// <summary>在三维向量的副本上替换 y 分量。</summary>
        /// <param name="self">提供其余分量的原向量。</param>
        /// <param name="y">新的纵向分量。</param>
        /// <returns>保留原 x、z 的新向量。</returns>
        public static Vector3 Y(this Vector3 self, float y)
        {
            self.y = y;
            return self;
        }
        /// <summary>在三维向量的副本上替换 z 分量。</summary>
        /// <param name="self">提供其余分量的原向量。</param>
        /// <param name="z">新的第三个分量。</param>
        /// <returns>保留原 x、y 的新向量。</returns>
        public static Vector3 Z(this Vector3 self, float z)
        {
            self.z = z;
            return self;
        }
        /// <summary>在二维向量的副本上替换 x 分量。</summary>
        /// <param name="self">提供 y 的原向量。</param>
        /// <param name="x">新的横向分量。</param>
        /// <returns>保留原 y 的新向量。</returns>
        public static Vector2 X(this Vector2 self, float x)
        {
            self.x = x;
            return self;
        }
        /// <summary>在二维向量的副本上替换 y 分量。</summary>
        /// <param name="self">提供 x 的原向量。</param>
        /// <param name="y">新的纵向分量。</param>
        /// <returns>保留原 x 的新向量。</returns>
        public static Vector2 Y(this Vector2 self, float y)
        {
            self.y = y;
            return self;
        }

        #endregion

        #region 计算距离

        /// <summary>求两个对象之间的世界空间距离。</summary>
        /// <param name="self">测量起点。</param>
        /// <param name="other">测量终点。</param>
        /// <returns>两个世界坐标间的三维直线距离。</returns>
        public static float Distance(this GameObject self, GameObject other)
        {
            return Vector3.Distance(self.Position(), other.Position());
        }
        /// <inheritdoc cref="Distance(GameObject, GameObject)"/>
        public static float Distance(this Component self, GameObject other)
        {
            return Vector3.Distance(self.Position(), other.Position());
        }
        /// <inheritdoc cref="Distance(GameObject, GameObject)"/>
        public static float Distance(this GameObject self, Component other)
        {
            return Vector3.Distance(self.Position(), other.Position());
        }
        /// <inheritdoc cref="Distance(GameObject, GameObject)"/>
        public static float Distance(this Component self, Component other)
        {
            return Vector3.Distance(self.Position(), other.Position());
        }
        /// <summary>求两个对象在世界 XY 平面上的间距。</summary>
        /// <param name="self">测量起点。</param>
        /// <param name="other">测量终点。</param>
        /// <returns>忽略 z 后的平面直线距离。</returns>
        public static float Distance2D(this GameObject self, GameObject other)
        {
            return Vector2.Distance(self.Position2D(), other.Position2D());
        }
        /// <inheritdoc cref="Distance2D(GameObject, GameObject)"/>
        public static float Distance2D(this Component self, GameObject other)
        {
            return Vector2.Distance(self.Position2D(), other.Position2D());
        }
        /// <inheritdoc cref="Distance2D(GameObject, GameObject)"/>
        public static float Distance2D(this GameObject self, Component other)
        {
            return Vector2.Distance(self.Position2D(), other.Position2D());
        }
        /// <inheritdoc cref="Distance2D(GameObject, GameObject)"/>
        public static float Distance2D(this Component self, Component other)
        {
            return Vector2.Distance(self.Position2D(), other.Position2D());
        }
        /// <summary>直接比较两个对象的局部坐标，不转换父空间。</summary>
        /// <param name="self">提供起点局部位置的对象。</param>
        /// <param name="other">提供终点局部位置的对象。</param>
        /// <returns>两个局部位置间的三维距离。</returns>
        public static float LocalDistance(this GameObject self, GameObject other)
        {
            return Vector3.Distance(self.LocalPosition(), other.LocalPosition());
        }
        /// <inheritdoc cref="LocalDistance(GameObject, GameObject)"/>
        public static float LocalDistance(this Component self, GameObject other)
        {
            return Vector3.Distance(self.LocalPosition(), other.LocalPosition());
        }
        /// <inheritdoc cref="LocalDistance(GameObject, GameObject)"/>
        public static float LocalDistance(this GameObject self, Component other)
        {
            return Vector3.Distance(self.LocalPosition(), other.LocalPosition());
        }
        /// <inheritdoc cref="LocalDistance(GameObject, GameObject)"/>
        public static float LocalDistance(this Component self, Component other)
        {
            return Vector3.Distance(self.LocalPosition(), other.LocalPosition());
        }
        /// <summary>比较两个对象局部坐标的 x、y，不转换父空间。</summary>
        /// <param name="self">提供起点局部位置的对象。</param>
        /// <param name="other">提供终点局部位置的对象。</param>
        /// <returns>忽略局部 z 后的平面直线距离。</returns>
        public static float LocalDistance2D(this GameObject self, GameObject other)
        {
            return Vector2.Distance(self.LocalPosition2D(), other.LocalPosition2D());
        }
        /// <inheritdoc cref="LocalDistance2D(GameObject, GameObject)"/>
        public static float LocalDistance2D(this Component self, GameObject other)
        {
            return Vector2.Distance(self.LocalPosition2D(), other.LocalPosition2D());
        }
        /// <inheritdoc cref="LocalDistance2D(GameObject, GameObject)"/>
        public static float LocalDistance2D(this GameObject self, Component other)
        {
            return Vector2.Distance(self.LocalPosition2D(), other.LocalPosition2D());
        }
        /// <inheritdoc cref="LocalDistance2D(GameObject, GameObject)"/>
        public static float LocalDistance2D(this Component self, Component other)
        {
            return Vector2.Distance(self.LocalPosition2D(), other.LocalPosition2D());
        }

        #endregion
    }
}
