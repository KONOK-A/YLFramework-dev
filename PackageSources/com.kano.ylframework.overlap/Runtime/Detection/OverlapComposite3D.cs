using System;
using UnityEngine;

namespace YLFramework.Overlap
{
    /// <summary>为三维检测器保存可序列化的局部形状并集，不持有场景对象或采样数据。</summary>
    /// <remarks>变换后的形状轴须正交。盒体允许沿轴非均匀缩放，球、胶囊、扇区和圆锥要求 XYZ 等比例缩放。</remarks>
    [Serializable]
    public sealed class OverlapComposite3D
    {
        [Serializable]
        private struct LocalShape
        {
            public OverlapShapeKind3D kind;
            public Vector3 center;
            public Vector3 size;
            public Quaternion orientation;
            public Vector3 point1;
            public Vector3 point2;
            public float radius;
            public float innerRadius;
            public float angleDegrees;
            public float height;
        }

        [SerializeField] private LocalShape[] shapes;
        /// <summary>局部形状数量。显式传入空数组时为零。</summary>
        /// <exception cref="InvalidOperationException">序列化的形状数组为 null。</exception>
        public int Count => shapes == null ? throw new InvalidOperationException("Local shapes cannot be null.") : shapes.Length;

        /// <summary>在局部原点创建一个半径为 0.5 的球形检测区域。</summary>
        public OverlapComposite3D() : this(OverlapShape3D.Sphere(Vector3.zero, 0.5f)) { }

        /// <summary>复制并校验三维局部形状，形状顺序决定跨子项重复命中时保留哪个代表。</summary>
        /// <param name="localShapes">按检测顺序排列的局部形状，可传入空数组。</param>
        /// <exception cref="ArgumentNullException">数组为 null。</exception>
        /// <exception cref="ArgumentOutOfRangeException">某个形状无效，例如默认的零半径球体。</exception>
        public OverlapComposite3D(params OverlapShape3D[] localShapes)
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
                    orientation = shape.Orientation,
                    point1 = shape.Point1,
                    point2 = shape.Point2,
                    radius = shape.Radius,
                    innerRadius = shape.InnerRadius,
                    angleDegrees = shape.AngleDegrees,
                    height = shape.Height
                };
            }
        }

        /// <summary>读取指定局部形状，不应用检测器的世界变换。</summary>
        /// <param name="index">从零开始且小于 <see cref="Count"/> 的下标。</param>
        /// <returns>用当前序列化数据重建的形状值。</returns>
        /// <exception cref="IndexOutOfRangeException">下标越界。</exception>
        /// <exception cref="ArgumentOutOfRangeException">序列化的形状类型或几何参数无效。</exception>
        public OverlapShape3D GetShape(int index)
        {
            var shape = shapes[index];
            switch (shape.kind)
            {
                case OverlapShapeKind3D.Sphere:
                    return OverlapShape3D.Sphere(shape.center, shape.radius);
                case OverlapShapeKind3D.Box:
                    return OverlapShape3D.Box(shape.center, shape.size, shape.orientation);
                case OverlapShapeKind3D.Capsule:
                    return OverlapShape3D.Capsule(shape.point1, shape.point2, shape.radius);
                case OverlapShapeKind3D.Sector:
                    return OverlapShape3D.Sector(shape.center, shape.orientation, shape.radius, shape.angleDegrees, shape.height, shape.innerRadius);
                case OverlapShapeKind3D.Cone:
                    return OverlapShape3D.Cone(shape.center, shape.orientation, shape.height, shape.radius);
                default:
                    throw new ArgumentOutOfRangeException("kind");
            }
        }

        internal OverlapShape3D ToWorld(int index, Matrix4x4 matrix)
        {
            var shape = GetShape(index);
            OverlapDetectionGeometry.Basis(matrix, shape.Kind == OverlapShapeKind3D.Box || shape.NeedsWorkspace ? shape.Orientation : Quaternion.identity,
                out _, out var y, out var z, out var scale);
            if (shape.Kind == OverlapShapeKind3D.Box)
            {
                return OverlapShape3D.Box(matrix.MultiplyPoint3x4(shape.Center), Vector3.Scale(shape.Size, scale),
                    Quaternion.LookRotation(z, y));
            }
            if (!OverlapDetectionGeometry.EqualScale(scale.x, scale.y) || !OverlapDetectionGeometry.EqualScale(scale.x, scale.z))
            {
                throw new InvalidOperationException("Round geometry requires uniform XYZ scale, not an ellipsoidal bound.");
            }
            if (shape.NeedsWorkspace)
            {
                // 扇区和圆锥对局部 X 轴反向都保持对称，镜像后用前向和上向恢复朝向即可。
                var orientation = Quaternion.LookRotation(z, y);
                var center = matrix.MultiplyPoint3x4(shape.Center);
                return shape.Kind == OverlapShapeKind3D.Sector ?
                    OverlapShape3D.Sector(center, orientation, shape.Radius * scale.x, shape.AngleDegrees,
                        shape.Height * scale.x, shape.InnerRadius * scale.x) :
                    OverlapShape3D.Cone(center, orientation, shape.Height * scale.x, shape.Radius * scale.x);
            }
            return shape.Kind == OverlapShapeKind3D.Sphere ?
                OverlapShape3D.Sphere(matrix.MultiplyPoint3x4(shape.Center), shape.Radius * scale.x) :
                OverlapShape3D.Capsule(matrix.MultiplyPoint3x4(shape.Point1), matrix.MultiplyPoint3x4(shape.Point2), shape.Radius * scale.x);
        }
    }
}
