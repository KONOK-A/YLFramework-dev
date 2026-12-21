using System;
using UnityEngine;

namespace YLFramework.Overlap
{
    /// <summary>为二维检测器保存可序列化的局部形状并集，不持有场景对象或采样数据。</summary>
    /// <remarks>体积形状变换后须保持轴正交且位于 XY 平面。矩形可沿轴非均匀缩放，圆、胶囊和扇区要求 XY 等比例缩放。</remarks>
    [Serializable]
    public sealed class OverlapComposite2D
    {
        [Serializable]
        private struct LocalShape
        {
            public OverlapShapeKind2D kind;
            public Vector2 center;
            public Vector2 size;
            public float radius;
            public float angle;
            public CapsuleDirection2D direction;
            public float outerRadius;
            public float innerRadius;
            public float angleDegrees;
            public float rotationDegrees;
        }

        [SerializeField] private LocalShape[] shapes;
        /// <summary>局部形状数量。显式传入空数组时为零。</summary>
        /// <exception cref="InvalidOperationException">序列化的形状数组为 null。</exception>
        public int Count => shapes == null ? throw new InvalidOperationException("Local shapes cannot be null.") : shapes.Length;

        /// <summary>在局部原点创建一个半径为 0.5 的圆形检测区域。</summary>
        public OverlapComposite2D() : this(OverlapShape2D.Circle(Vector2.zero, 0.5f)) { }

        /// <summary>复制并校验局部形状，后续修改传入数组不影响此配置。</summary>
        /// <param name="localShapes">按检测顺序排列的局部形状。传入空数组可表示空区域。</param>
        /// <exception cref="ArgumentNullException">数组为 null。</exception>
        /// <exception cref="ArgumentOutOfRangeException">某个形状的种类、尺寸、坐标或角度无效。</exception>
        public OverlapComposite2D(params OverlapShape2D[] localShapes)
        {
            if (localShapes == null)
            {
                throw new ArgumentNullException(nameof(localShapes));
            }
            shapes = new LocalShape[localShapes.Length];
            for (int i = 0; i < shapes.Length; i++)
            {
                var shape = localShapes[i];
                shape.Validate();
                shapes[i] = new LocalShape
                {
                    kind = shape.Kind,
                    center = shape.Center,
                    size = shape.Size,
                    radius = shape.Radius,
                    angle = shape.Angle,
                    direction = shape.CapsuleDirection,
                    outerRadius = shape.OuterRadius,
                    innerRadius = shape.InnerRadius,
                    angleDegrees = shape.AngleDegrees,
                    rotationDegrees = shape.RotationDegrees
                };
            }
        }

        /// <summary>读取指定局部形状，不应用检测器的世界变换。</summary>
        /// <param name="index">从零开始且小于 <see cref="Count"/> 的下标。</param>
        /// <returns>用当前序列化数据重建的形状值。</returns>
        /// <exception cref="IndexOutOfRangeException">下标越界。</exception>
        /// <exception cref="ArgumentOutOfRangeException">序列化的形状类型或几何参数无效。</exception>
        public OverlapShape2D GetShape(int index)
        {
            var shape = shapes[index];
            switch (shape.kind)
            {
                case OverlapShapeKind2D.Point:
                    return OverlapShape2D.Point(shape.center);
                case OverlapShapeKind2D.Circle:
                    return OverlapShape2D.Circle(shape.center, shape.radius);
                case OverlapShapeKind2D.Box:
                    return OverlapShape2D.Box(shape.center, shape.size, shape.angle);
                case OverlapShapeKind2D.Capsule:
                    return OverlapShape2D.Capsule(shape.center, shape.size, shape.direction, shape.angle);
                case OverlapShapeKind2D.Sector:
                    return OverlapShape2D.Sector(shape.center, shape.outerRadius, shape.angleDegrees,
                        shape.innerRadius, shape.rotationDegrees);
                default:
                    throw new ArgumentOutOfRangeException("kind");
            }
        }

        internal OverlapShape2D ToWorld(int index, Matrix4x4 matrix)
        {
            var shape = GetShape(index);
            Vector3 center = matrix.MultiplyPoint3x4(shape.Center);
            OverlapShape3D.ValidateVector(center, "center");
            if (shape.Kind == OverlapShapeKind2D.Point)
            {
                return OverlapShape2D.Point(center);
            }
            // 先变换已旋转的局部轴，才能同时发现剪切和离开 XY 平面的倾斜。变换后的 X 轴也给出镜像后的扇区中线。
            OverlapDetectionGeometry.Basis(matrix, Quaternion.Euler(0, 0, shape.Angle), out var x, out var y,
                out _, out var scale);
            if (Mathf.Abs(x.z) > 0.00001f || Mathf.Abs(y.z) > 0.00001f)
            {
                throw new InvalidOperationException("2D volume axes must remain in the XY plane.");
            }
            float angle = Mathf.Atan2(x.y, x.x) * Mathf.Rad2Deg;
            if (shape.Kind == OverlapShapeKind2D.Box)
            {
                return OverlapShape2D.Box(center, Vector2.Scale(shape.Size, scale), angle);
            }
            if (!OverlapDetectionGeometry.EqualScale(scale.x, scale.y))
            {
                throw new InvalidOperationException("Circles, capsules and sectors require uniform XY scale, not an elliptical bound.");
            }
            if (shape.Kind == OverlapShapeKind2D.Sector)
            {
                return OverlapShape2D.Sector(center, shape.OuterRadius * scale.x, shape.AngleDegrees,
                    shape.InnerRadius * scale.x, angle);
            }
            return shape.Kind == OverlapShapeKind2D.Circle ? OverlapShape2D.Circle(center, shape.Radius * scale.x) :
                OverlapShape2D.Capsule(center, shape.Size * scale.x, shape.CapsuleDirection, angle);
        }
    }
}
