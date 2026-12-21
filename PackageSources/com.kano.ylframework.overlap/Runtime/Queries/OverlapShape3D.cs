using System;
using UnityEngine;

namespace YLFramework.Overlap
{
    /// <summary>三维重叠和扫掠使用的形状种类。</summary>
    public enum OverlapShapeKind3D
    {
        /// <summary>中心和半径定义的球体。</summary>
        [InspectorName("球体")]
        Sphere,
        /// <summary>具有完整尺寸与朝向的盒体。</summary>
        [InspectorName("盒体")]
        Box,
        /// <summary>由两个球帽中心和半径定义的胶囊。</summary>
        [InspectorName("胶囊")]
        Capsule,
        /// <summary>可带内孔的等厚扇区，仅支持重叠检测。</summary>
        [InspectorName("环形扇区")]
        Sector,
        /// <summary>有底面的有限圆锥，仅支持重叠检测。</summary>
        [InspectorName("圆锥")]
        Cone
    }

    /// <summary>通过工厂创建三维形状值。直接查询使用世界坐标，传给检测器组合时使用局部坐标。</summary>
    /// <remarks>长度以相应空间的单位计。默认值半径为零，不能直接查询。扇区与圆锥使用凸部件近似，需在播放模式提供三维工作区。</remarks>
    public readonly struct OverlapShape3D
    {
        /// <summary>形状种类，决定有效的几何字段。</summary>
        public OverlapShapeKind3D Kind
        {
            get;
        }
        /// <summary>球心、盒中心、胶囊中点、扇区中心或圆锥顶点，也是距离排序的参考点。</summary>
        public Vector3 Center
        {
            get;
        }
        /// <summary>盒体旋转前沿各轴的完整尺寸。</summary>
        public Vector3 Size
        {
            get;
        }
        /// <summary>盒体、扇区或圆锥的单位旋转，其他形状为恒等旋转。</summary>
        public Quaternion Orientation
        {
            get;
        }
        /// <summary>胶囊第一端的球帽中心。</summary>
        public Vector3 Point1
        {
            get;
        }
        /// <summary>胶囊第二端的球帽中心，与第一端重合时形成球体。</summary>
        public Vector3 Point2
        {
            get;
        }
        /// <summary>球或胶囊的半径、扇区外半径或圆锥底面半径。</summary>
        public float Radius
        {
            get;
        }
        /// <summary>扇区内半径，零表示无内孔。</summary>
        public float InnerRadius
        {
            get;
        }
        /// <summary>扇区的完整开口角（度）。圆锥由底面半径和高度定义，不保留输入角。</summary>
        public float AngleDegrees
        {
            get;
        }
        /// <summary>扇区沿局部 Y 轴的完整厚度或圆锥沿局部 +Z 的高度。</summary>
        public float Height
        {
            get;
        }
        internal bool NeedsWorkspace => Kind == OverlapShapeKind3D.Sector || Kind == OverlapShapeKind3D.Cone;

        private OverlapShape3D(OverlapShapeKind3D kind, Vector3 center, Vector3 size, Quaternion orientation,
            Vector3 point1, Vector3 point2, float radius, float innerRadius = 0, float angleDegrees = 0, float height = 0)
        {
            Kind = kind;
            Center = center;
            Size = size;
            Orientation = orientation;
            Point1 = point1;
            Point2 = point2;
            Radius = radius;
            InnerRadius = innerRadius;
            AngleDegrees = angleDegrees;
            Height = height;
            Validate();
        }

        /// <summary>创建球体，用于重叠检测或球形扫掠。</summary>
        /// <param name="center">球心坐标。</param>
        /// <param name="radius">有限正半径。</param>
        /// <returns>具有指定球心和半径的球体。</returns>
        /// <exception cref="ArgumentOutOfRangeException">数值非有限或半径不为正。</exception>
        public static OverlapShape3D Sphere(Vector3 center, float radius) =>
            new OverlapShape3D(OverlapShapeKind3D.Sphere, center, default, Quaternion.identity, default, default, radius);

        /// <summary>创建定向盒体，传入完整尺寸。</summary>
        /// <param name="center">盒体中心坐标。</param>
        /// <param name="size">旋转前沿 X、Y、Z 的完整边长，各分量均须为正。</param>
        /// <param name="orientation">有限非零四元数，工厂会归一化。</param>
        /// <returns>保留完整尺寸、朝向已归一化的盒体。</returns>
        /// <exception cref="ArgumentOutOfRangeException">数值非有限、边长非正或四元数全零。</exception>
        public static OverlapShape3D Box(Vector3 center, Vector3 size, Quaternion orientation) =>
            new OverlapShape3D(OverlapShapeKind3D.Box, center, size, Normalize(orientation), default, default, 0);

        /// <summary>用两个球帽中心定义胶囊的轴段，允许两端重合。</summary>
        /// <param name="point1">第一端球心，外侧端点还要再延伸一个半径。</param>
        /// <param name="point2">第二端球心。</param>
        /// <param name="radius">球帽与柱体共用的正半径。</param>
        /// <returns>以两球心的中点为中心的胶囊。两端重合时几何范围为球体。</returns>
        /// <exception cref="ArgumentOutOfRangeException">数值非有限或半径不为正。</exception>
        public static OverlapShape3D Capsule(Vector3 point1, Vector3 point2, float radius) =>
            new OverlapShape3D(OverlapShapeKind3D.Capsule, point1 * 0.5f + point2 * 0.5f,
                default, Quaternion.identity, point1, point2, radius);

        /// <summary>创建可旋转的等厚扇区，旋转前位于 XZ 平面，中线沿 +Z。</summary>
        /// <param name="center">圆心所在的厚度中点。</param>
        /// <param name="rotation">有限非零四元数，工厂会归一化。</param>
        /// <param name="outerRadius">扇区的正外半径。</param>
        /// <param name="angleDegrees">完整开口角，大于 0 且不超过 360 度。</param>
        /// <param name="height">沿局部 Y 轴向两侧等分的完整正厚度。</param>
        /// <param name="innerRadius">非负且小于外半径，默认零表示实心。</param>
        /// <returns>用于曲面重叠查询的扇区，整周时为圆柱或圆环。</returns>
        /// <exception cref="ArgumentOutOfRangeException">任一数值非有限，四元数全零，或半径、开口角、厚度超出范围。</exception>
        public static OverlapShape3D Sector(Vector3 center, Quaternion rotation, float outerRadius,
            float angleDegrees, float height, float innerRadius = 0) =>
            new OverlapShape3D(OverlapShapeKind3D.Sector, center, default, Normalize(rotation), default, default,
                outerRadius, innerRadius, angleDegrees, height);

        /// <summary>创建中线沿 +Z、厚度沿 Y 轴的扇区，使用恒等旋转。</summary>
        /// <param name="center">圆心所在的厚度中点。</param>
        /// <param name="outerRadius">扇区的正外半径。</param>
        /// <param name="angleDegrees">完整开口角，大于 0 且不超过 360 度。</param>
        /// <param name="height">沿 Y 轴的完整正厚度。</param>
        /// <param name="innerRadius">内孔半径，默认零，须非负且小于外半径。</param>
        /// <returns>仅用于重叠检测的水平扇区。</returns>
        /// <exception cref="ArgumentOutOfRangeException">任一数值非有限或尺寸、开口角超出范围。</exception>
        public static OverlapShape3D Sector(Vector3 center, float outerRadius, float angleDegrees, float height,
            float innerRadius = 0) => Sector(center, Quaternion.identity, outerRadius, angleDegrees, height, innerRadius);

        /// <summary>按先内后外的半径顺序创建可旋转的环形扇区。</summary>
        /// <param name="center">圆心所在的厚度中点。</param>
        /// <param name="rotation">有限非零四元数，指定扇区相对 XZ 平面的朝向。</param>
        /// <param name="innerRadius">内孔半径，须非负且小于外半径，允许显式传零。</param>
        /// <param name="outerRadius">扇区外半径，须为正。</param>
        /// <param name="angleDegrees">完整开口角，大于 0 且不超过 360 度。</param>
        /// <param name="height">沿局部 Y 轴的完整正厚度。</param>
        /// <returns>与指定相同内外半径的 Sector 等价的形状。</returns>
        /// <exception cref="ArgumentOutOfRangeException">数值非有限、四元数全零或尺寸、开口角超出范围。</exception>
        public static OverlapShape3D AnnularSector(Vector3 center, Quaternion rotation, float innerRadius,
            float outerRadius, float angleDegrees, float height) => Sector(center, rotation, outerRadius, angleDegrees, height, innerRadius);

        /// <summary>创建可旋转的整周圆环，内半径为零时得到实心圆柱。</summary>
        /// <param name="center">圆心所在的厚度中点。</param>
        /// <param name="rotation">有限非零四元数，将局部 Y 轴转到圆环轴向。</param>
        /// <param name="innerRadius">内孔半径，须非负且小于外半径。</param>
        /// <param name="outerRadius">圆环外半径，须为正。</param>
        /// <param name="height">沿圆环轴向的完整正厚度。</param>
        /// <returns>开口角为 360 度的扇区形状。</returns>
        /// <exception cref="ArgumentOutOfRangeException">任一数值非有限、四元数全零或尺寸超出范围。</exception>
        public static OverlapShape3D Ring(Vector3 center, Quaternion rotation, float innerRadius, float outerRadius,
            float height) => Sector(center, rotation, outerRadius, 360, height, innerRadius);

        /// <summary>创建轴向为 Y 的整周圆环，内半径为零时得到实心圆柱。</summary>
        /// <param name="center">圆心所在的厚度中点。</param>
        /// <param name="innerRadius">内孔半径，须非负且小于外半径。</param>
        /// <param name="outerRadius">圆环外半径，须为正。</param>
        /// <param name="height">沿 Y 轴的完整正厚度。</param>
        /// <returns>使用恒等旋转、开口角为 360 度的扇区形状。</returns>
        /// <exception cref="ArgumentOutOfRangeException">任一数值非有限或尺寸超出范围。</exception>
        public static OverlapShape3D Ring(Vector3 center, float innerRadius, float outerRadius, float height) =>
            Ring(center, Quaternion.identity, innerRadius, outerRadius, height);

        /// <summary>按底面半径创建可旋转的有限圆锥，旋转前沿 +Z 展开。</summary>
        /// <param name="apex">顶点坐标，也是查询排序的参考点。</param>
        /// <param name="rotation">有限非零四元数，决定从顶点指向底面中心的方向。</param>
        /// <param name="height">顶点到底面中心的正距离。</param>
        /// <param name="baseRadius">闭合底面的正半径。</param>
        /// <returns>用于曲面重叠查询的闭底圆锥。</returns>
        /// <exception cref="ArgumentOutOfRangeException">任一数值非有限、四元数全零、高度或半径非正。</exception>
        public static OverlapShape3D Cone(Vector3 apex, Quaternion rotation, float height, float baseRadius) =>
            new OverlapShape3D(OverlapShapeKind3D.Cone, apex, default, Normalize(rotation), default, default,
                baseRadius, 0, 0, height);

        /// <summary>创建从顶点沿 +Z 展开的闭底圆锥。</summary>
        /// <param name="apex">顶点坐标。</param>
        /// <param name="height">顶点到底面中心的正距离。</param>
        /// <param name="baseRadius">闭合底面的正半径。</param>
        /// <returns>使用恒等旋转的有限圆锥。</returns>
        /// <exception cref="ArgumentOutOfRangeException">任一数值非有限，或高度、半径非正。</exception>
        public static OverlapShape3D Cone(Vector3 apex, float height, float baseRadius) =>
            Cone(apex, Quaternion.identity, height, baseRadius);

        /// <summary>按完整顶角创建可旋转的有限圆锥，底面半径为高度乘以半角的正切。</summary>
        /// <param name="apex">圆锥顶点坐标。</param>
        /// <param name="rotation">有限非零四元数，将 +Z 转到圆锥轴向。</param>
        /// <param name="height">顶点到底面中心的正距离。</param>
        /// <param name="angleDegrees">完整顶角，严格介于 0 与 180 度之间。</param>
        /// <returns>保存计算所得底面半径的闭底圆锥。</returns>
        /// <exception cref="ArgumentOutOfRangeException">数值非有限、四元数全零、顶角越界，或高度、换算半径非正或溢出。</exception>
        public static OverlapShape3D ConeFromAngle(Vector3 apex, Quaternion rotation, float height, float angleDegrees)
        {
            if (!IsFinite(angleDegrees) || angleDegrees <= 0 || angleDegrees >= 180)
            {
                throw new ArgumentOutOfRangeException(nameof(angleDegrees));
            }
            ValidatePositive(height, nameof(height));
            return Cone(apex, rotation, height, (float)(height * Math.Tan(angleDegrees * (Math.PI / 360))));
        }

        internal void Validate()
        {
            ValidateVector(Center, "center");
            switch (Kind)
            {
                case OverlapShapeKind3D.Sphere:
                    ValidatePositive(Radius, "radius");
                    break;
                case OverlapShapeKind3D.Box:
                    ValidatePositive(Size.x, "size");
                    ValidatePositive(Size.y, "size");
                    ValidatePositive(Size.z, "size");
                    Normalize(Orientation);
                    break;
                case OverlapShapeKind3D.Capsule:
                    ValidateVector(Point1, "point1");
                    ValidateVector(Point2, "point2");
                    ValidatePositive(Radius, "radius");
                    break;
                case OverlapShapeKind3D.Sector:
                    ValidatePositive(Radius, "outerRadius");
                    ValidatePositive(Height, "height");
                    Normalize(Orientation);
                    if (!IsFinite(InnerRadius) || InnerRadius < 0 || InnerRadius >= Radius)
                    {
                        throw new ArgumentOutOfRangeException("innerRadius");
                    }
                    if (!IsFinite(AngleDegrees) || AngleDegrees <= 0 || AngleDegrees > 360)
                    {
                        throw new ArgumentOutOfRangeException("angleDegrees");
                    }
                    break;
                case OverlapShapeKind3D.Cone:
                    ValidatePositive(Radius, "baseRadius");
                    ValidatePositive(Height, "height");
                    Normalize(Orientation);
                    break;
                default:
                    throw new ArgumentOutOfRangeException("shape");
            }
        }

        internal static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        internal static void ValidateVector(Vector3 value, string parameter)
        {
            if (!IsFinite(value.x) || !IsFinite(value.y) || !IsFinite(value.z))
            {
                throw new ArgumentOutOfRangeException(parameter);
            }
        }

        private static void ValidatePositive(float value, string parameter)
        {
            if (!IsFinite(value) || value <= 0)
            {
                throw new ArgumentOutOfRangeException(parameter, "A finite positive dimension is required.");
            }
        }

        private static Quaternion Normalize(Quaternion value)
        {
            if (!IsFinite(value.x) || !IsFinite(value.y) || !IsFinite(value.z) || !IsFinite(value.w))
            {
                throw new ArgumentOutOfRangeException("orientation");
            }
            // 先把最大分量缩放到 1，避免合法四元数在求平方和时上溢或下溢。
            float max = Mathf.Max(Mathf.Max(Mathf.Abs(value.x), Mathf.Abs(value.y)),
                Mathf.Max(Mathf.Abs(value.z), Mathf.Abs(value.w)));
            if (max == 0)
            {
                throw new ArgumentOutOfRangeException("orientation");
            }
            value = new Quaternion(value.x / max, value.y / max, value.z / max, value.w / max);
            float length = Mathf.Sqrt(value.x * value.x + value.y * value.y + value.z * value.z + value.w * value.w);
            return new Quaternion(value.x / length, value.y / length, value.z / length, value.w / length);
        }
    }
}
