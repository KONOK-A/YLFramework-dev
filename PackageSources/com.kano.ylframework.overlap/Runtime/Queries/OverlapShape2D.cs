using System;
using UnityEngine;

namespace YLFramework.Overlap
{
    /// <summary>决定二维查询使用的形状及其有效尺寸字段。</summary>
    public enum OverlapShapeKind2D
    {
        /// <summary>无面积的点，投射时作为射线起点。</summary>
        [InspectorName("点")]
        Point,
        /// <summary>用中心和半径定义的圆盘。</summary>
        [InspectorName("圆形")]
        Circle,
        /// <summary>可绕 Z 轴旋转的矩形。</summary>
        [InspectorName("矩形")]
        Box,
        /// <summary>带水平或竖直主轴的胶囊。</summary>
        [InspectorName("胶囊")]
        Capsule,
        /// <summary>支持内孔的扇区，完整一周时表示圆盘或圆环，仅用于重叠查询。</summary>
        [InspectorName("环形扇区")]
        Sector
    }

    /// <summary>通过工厂创建二维形状值。直接查询使用世界坐标，传给检测器组合时使用局部坐标。</summary>
    /// <remarks>长度以相应空间的单位计，角度用度表示。默认值是原点处的点。</remarks>
    public readonly struct OverlapShape2D
    {
        /// <summary>形状种类，决定其余字段的用途。</summary>
        public OverlapShapeKind2D Kind
        {
            get;
        }
        /// <summary>点的位置或形状中心，扇区使用内外圆弧的公共圆心。</summary>
        public Vector2 Center
        {
            get;
        }
        /// <summary>矩形或胶囊旋转前的完整宽高，包含胶囊两端。</summary>
        public Vector2 Size
        {
            get;
        }
        /// <summary>圆盘半径或扇区外半径。</summary>
        public float Radius
        {
            get;
        }
        /// <summary>矩形、胶囊或扇区绕 Z 轴的旋转角（度）。</summary>
        public float Angle
        {
            get;
        }
        /// <summary>胶囊旋转前的长轴方向。</summary>
        public CapsuleDirection2D CapsuleDirection
        {
            get;
        }
        /// <summary>扇区外半径，与 Radius 共用数值。</summary>
        public float OuterRadius => Radius;
        /// <summary>扇区内孔半径，为零时包含圆心。</summary>
        public float InnerRadius
        {
            get;
        }
        /// <summary>扇区的完整开口角（度），360 表示整周。</summary>
        public float AngleDegrees
        {
            get;
        }
        /// <summary>扇区中线相对于 +X 方向绕 Z 轴的旋转角（度），与开口角分开设置。</summary>
        public float RotationDegrees => Angle;

        private OverlapShape2D(OverlapShapeKind2D kind, Vector2 center, Vector2 size, float radius,
            float angle, CapsuleDirection2D capsuleDirection, float innerRadius = 0, float angleDegrees = 0)
        {
            Kind = kind;
            Center = center;
            Size = size;
            Radius = radius;
            Angle = angle;
            CapsuleDirection = capsuleDirection;
            InnerRadius = innerRadius;
            AngleDegrees = angleDegrees;
            Validate();
        }

        /// <summary>创建没有面积的查询点，Cast 时从这里发射射线。</summary>
        /// <param name="center">点的 XY 坐标。</param>
        /// <returns>可用于点重叠或射线查询的形状。</returns>
        /// <exception cref="ArgumentOutOfRangeException">坐标包含非有限值。</exception>
        public static OverlapShape2D Point(Vector2 center) =>
            new OverlapShape2D(OverlapShapeKind2D.Point, center, default, 0, 0, default);

        /// <summary>创建平面圆盘，用于检测覆盖范围或沿路径扫掠。</summary>
        /// <param name="center">圆心的 XY 坐标。</param>
        /// <param name="radius">有限正半径。</param>
        /// <returns>指定圆心和半径的圆形。</returns>
        /// <exception cref="ArgumentOutOfRangeException">圆心或半径非有限，或半径不为正。</exception>
        public static OverlapShape2D Circle(Vector2 center, float radius) =>
            new OverlapShape2D(OverlapShapeKind2D.Circle, center, default, radius, 0, default);

        /// <summary>创建绕中心旋转的矩形。</summary>
        /// <param name="center">矩形中心的 XY 坐标。</param>
        /// <param name="size">旋转前的完整宽和高，均须为正。</param>
        /// <param name="angle">绕 Z 轴的旋转角（度），默认与坐标轴对齐。</param>
        /// <returns>保留完整尺寸和旋转角的矩形。</returns>
        /// <exception cref="ArgumentOutOfRangeException">任一数值非有限，或宽高不为正。</exception>
        public static OverlapShape2D Box(Vector2 center, Vector2 size, float angle = 0) =>
            new OverlapShape2D(OverlapShapeKind2D.Box, center, size, 0, angle, default);

        /// <summary>创建旋转胶囊，轴向全长等于直径时形状为圆。</summary>
        /// <param name="center">胶囊中心的 XY 坐标。</param>
        /// <param name="size">旋转前完整宽高，轴向尺寸含两个端帽且不得小于横向直径。</param>
        /// <param name="capsuleDirection">旋转前的水平或竖直主轴。</param>
        /// <param name="angle">绕 Z 轴的旋转角（度），默认不旋转。</param>
        /// <returns>保持所选轴向的胶囊形状。</returns>
        /// <exception cref="ArgumentOutOfRangeException">数值非有限、尺寸非正、轴向过短或方向枚举无效。</exception>
        public static OverlapShape2D Capsule(Vector2 center, Vector2 size, CapsuleDirection2D capsuleDirection,
            float angle = 0) =>
            new OverlapShape2D(OverlapShapeKind2D.Capsule, center, size, 0, angle, capsuleDirection);

        /// <summary>创建扇区或带内孔的环形扇区。查询时需要 <see cref="OverlapQueryWorkspace2D"/>。</summary>
        /// <param name="center">内外圆弧的公共圆心。</param>
        /// <param name="outerRadius">正的外半径。</param>
        /// <param name="angleDegrees">完整开口角，大于 0 且不超过 360 度。</param>
        /// <param name="innerRadius">非负且小于外半径，默认零表示实心。</param>
        /// <param name="rotationDegrees">绕 Z 轴的旋转角（度），默认中线指向 +X。</param>
        /// <returns>仅用于重叠的扇区，开口为 360 度时得到圆盘或圆环。</returns>
        /// <exception cref="ArgumentOutOfRangeException">数值非有限，或半径、开口角超出上述范围。</exception>
        public static OverlapShape2D Sector(Vector2 center, float outerRadius, float angleDegrees,
            float innerRadius = 0, float rotationDegrees = 0) =>
            new OverlapShape2D(OverlapShapeKind2D.Sector, center, default, outerRadius, rotationDegrees,
                default, innerRadius, angleDegrees);

        internal void Validate()
        {
            ValidateVector(Center, "center");
            if (Kind == OverlapShapeKind2D.Sector)
            {
                ValidatePositive(OuterRadius, "outerRadius");
                if (!IsFinite(InnerRadius) || InnerRadius < 0 || InnerRadius >= OuterRadius)
                {
                    throw new ArgumentOutOfRangeException("innerRadius");
                }
                if (!IsFinite(AngleDegrees) || AngleDegrees <= 0 || AngleDegrees > 360)
                {
                    throw new ArgumentOutOfRangeException("angleDegrees");
                }
                if (!IsFinite(RotationDegrees))
                {
                    throw new ArgumentOutOfRangeException("rotationDegrees");
                }
            }
            else if (Kind == OverlapShapeKind2D.Circle)
            {
                ValidatePositive(Radius, "radius");
            }
            else if (Kind == OverlapShapeKind2D.Box || Kind == OverlapShapeKind2D.Capsule)
            {
                ValidatePositive(Size.x, "size");
                ValidatePositive(Size.y, "size");
                if (!IsFinite(Angle))
                {
                    throw new ArgumentOutOfRangeException("angle");
                }
                if (Kind == OverlapShapeKind2D.Capsule)
                {
                    if (CapsuleDirection != CapsuleDirection2D.Horizontal && CapsuleDirection != CapsuleDirection2D.Vertical)
                    {
                        throw new ArgumentOutOfRangeException("capsuleDirection");
                    }
                    if ((CapsuleDirection == CapsuleDirection2D.Horizontal && Size.x < Size.y) ||
                        (CapsuleDirection == CapsuleDirection2D.Vertical && Size.y < Size.x))
                    {
                        throw new ArgumentOutOfRangeException("size", "The capsule axis cannot be shorter than its diameter.");
                    }
                }
            }
            else if (Kind != OverlapShapeKind2D.Point)
            {
                throw new ArgumentOutOfRangeException("shape");
            }
        }

        internal static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        internal static void ValidateVector(Vector2 value, string parameter)
        {
            if (!IsFinite(value.x) || !IsFinite(value.y))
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
    }
}
