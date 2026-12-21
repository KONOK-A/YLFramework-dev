using System;
using UnityEngine;

namespace YLFramework.Overlap
{
    /// <summary>在主线程为二维扇区查询复用形状和顶点缓冲区，不缓存目标碰撞体。</summary>
    /// <remarks>由创建者独占并在最后一次查询后释放。查询先检查每个碰撞体的形状数与顶点上界，超预算时失效，不擅自扩容。</remarks>
    public sealed class OverlapQueryWorkspace2D : IDisposable
    {
        /// <summary>每个候选碰撞体允许导出的最大原生形状数。</summary>
        public int MaxShapesPerCollider
        {
            get;
        }
        /// <summary>每个原生形状可容纳的顶点数。提取前使用该类型的保守上界检查，实际顶点较少也可能超出预算。</summary>
        public int MaxVerticesPerShape
        {
            get;
        }
        /// <summary>扇区边界判断的正容差，单位为世界单位。外圆候选范围也按此值扩展。</summary>
        public float GeometryTolerance
        {
            get;
        }
        private PhysicsShapeGroup2D _group;
        private Point[] _vertices;
        private bool _isInUse;
        private const double Roundoff = 2.2204460492503131e-16;

        /// <summary>为连续多次扇区查询预留单个原生形状槽和顶点存储。</summary>
        /// <param name="maxShapesPerCollider">单个碰撞体可包含的形状数上限，默认 256。</param>
        /// <param name="maxVerticesPerShape">单个形状的顶点数上限，默认 4096。</param>
        /// <param name="geometryTolerance">距离容差，默认 0.00001 个世界单位。</param>
        /// <exception cref="ArgumentOutOfRangeException">任一上限非正，或容差非有限、非正。</exception>
        public OverlapQueryWorkspace2D(int maxShapesPerCollider = 256, int maxVerticesPerShape = 4096,
            float geometryTolerance = 0.00001f)
        {
            ValidateConfiguration(maxShapesPerCollider, maxVerticesPerShape, geometryTolerance);
            MaxShapesPerCollider = maxShapesPerCollider;
            MaxVerticesPerShape = maxVerticesPerShape;
            GeometryTolerance = geometryTolerance;
            _group = new PhysicsShapeGroup2D(1, maxVerticesPerShape);
            _vertices = new Point[maxVerticesPerShape];
        }

        internal static void ValidateConfiguration(int maxShapesPerCollider, int maxVerticesPerShape, float geometryTolerance)
        {
            if (maxShapesPerCollider <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxShapesPerCollider));
            }
            if (maxVerticesPerShape <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxVerticesPerShape));
            }
            if (!OverlapShape2D.IsFinite(geometryTolerance) || geometryTolerance <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(geometryTolerance));
            }
        }

        /// <summary>解除对形状和顶点缓冲区的引用，重复释放无操作，释放后不能再参与查询。</summary>
        /// <exception cref="InvalidOperationException">工作区仍在查询中。</exception>
        public void Dispose()
        {
            if (_isInUse)
            {
                throw new InvalidOperationException("Cannot dispose a workspace during its query.");
            }
            _group = null;
            _vertices = null;
        }

        internal void Begin()
        {
            if (_group == null)
            {
                throw new ObjectDisposedException(nameof(OverlapQueryWorkspace2D));
            }
            if (_isInUse)
            {
                throw new InvalidOperationException("A workspace cannot be shared by reentrant queries.");
            }
            _isInUse = true;
        }

        internal void End()
        {
            _group.Clear();
            _isInUse = false;
        }

        internal bool TryBroadRadius(float outerRadius, out float radius)
        {
            double expanded = (double)outerRadius + GeometryTolerance;
            radius = (float)expanded;
            if (!OverlapShape2D.IsFinite(radius))
            {
                return false;
            }
            // 原生外圆也要覆盖窄相允许的容差。转成 float 后若半径缩小，就向外取相邻可表示值。
            if (radius < expanded)
            {
                radius = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(radius) + 1);
            }
            return OverlapShape2D.IsFinite(radius);
        }

        internal OverlapQueryInvalidationReason Intersects(Collider2D collider, in OverlapShape2D sector, out bool hit)
        {
            hit = false;
            int shapeCount = collider.shapeCount;
            long vertexBound;
            if (collider is CircleCollider2D)
            {
                vertexBound = 1;
            }
            else if (collider is CapsuleCollider2D)
            {
                vertexBound = 2;
            }
            else if (collider is BoxCollider2D || collider is PolygonCollider2D)
            {
                vertexBound = Physics2D.MaxPolygonShapeVertices;
            }
            else if (collider is EdgeCollider2D edge)
            {
                vertexBound = edge.pointCount;
            }
            else if (collider is CompositeCollider2D composite)
            {
                if (composite.geometryType == CompositeCollider2D.GeometryType.Polygons)
                {
                    vertexBound = Physics2D.MaxPolygonShapeVertices;
                }
                else if (composite.geometryType == CompositeCollider2D.GeometryType.Outlines)
                {
                    // 闭合边链会重复起点。用所有路径的总点数再加一，为单条路径预留上界。
                    vertexBound = (long)composite.pointCount + 1;
                }
                else
                {
                    return OverlapQueryInvalidationReason.UnsupportedGeometry;
                }
            }
            else
            {
                // Tilemap、自定义及未知类型在导出前缺少可靠的单形状顶点上界，不能先写满缓冲再判断。
                return OverlapQueryInvalidationReason.UnsupportedGeometry;
            }
            if (shapeCount <= 0 || vertexBound <= 0)
            {
                return OverlapQueryInvalidationReason.InvalidGeometry;
            }
            if (shapeCount > MaxShapesPerCollider || vertexBound > MaxVerticesPerShape)
            {
                return OverlapQueryInvalidationReason.GeometryBudgetExceeded;
            }
            var region = new Region(sector, GeometryTolerance);
            double rotationRadians = (sector.RotationDegrees % 360d) * (Math.PI / 180d);
            double cosine = Math.Cos(rotationRadians);
            double sine = Math.Sin(rotationRadians);
            for (int i = 0; i < shapeCount; i++)
            {
                int read;
                try
                {
                    read = collider.GetShapes(_group, i, 1);
                }
                catch (ArgumentException)
                {
                    return OverlapQueryInvalidationReason.InvalidGeometry;
                }
                catch (InvalidOperationException)
                {
                    return OverlapQueryInvalidationReason.InvalidGeometry;
                }
                if (read != 1 || _group.shapeCount != 1)
                {
                    return OverlapQueryInvalidationReason.InvalidGeometry;
                }
                var shape = _group.GetShape(0);
                int count = shape.vertexCount;
                if (!OverlapShape2D.IsFinite(shape.radius) || shape.radius < 0 || count > vertexBound || count <= 0)
                {
                    return OverlapQueryInvalidationReason.InvalidGeometry;
                }
                switch (shape.shapeType)
                {
                    case PhysicsShapeType2D.Circle:
                        if (count != 1)
                        {
                            return OverlapQueryInvalidationReason.InvalidGeometry;
                        }
                        break;
                    case PhysicsShapeType2D.Capsule:
                        if (count != 2)
                        {
                            return OverlapQueryInvalidationReason.InvalidGeometry;
                        }
                        break;
                    case PhysicsShapeType2D.Polygon:
                        if (count < 3 || count > Physics2D.MaxPolygonShapeVertices)
                        {
                            return OverlapQueryInvalidationReason.InvalidGeometry;
                        }
                        break;
                    case PhysicsShapeType2D.Edges:
                        if (count < 2)
                        {
                            return OverlapQueryInvalidationReason.InvalidGeometry;
                        }
                        break;
                    default:
                        return OverlapQueryInvalidationReason.UnsupportedGeometry;
                }
                var matrix = _group.localToWorldMatrix;
                for (int j = 0; j < count; j++)
                {
                    var vertex = _group.GetShapeVertex(0, j);
                    // 导出顶点已包含碰撞体偏移及缩放。只使用返回的位姿矩阵，再转到以扇区圆心为原点的坐标系。
                    if (!TryRelativeCoordinate((double)matrix.m00 * vertex.x, (double)matrix.m01 * vertex.y,
                        matrix.m03, sector.Center.x, GeometryTolerance, out double x) ||
                        !TryRelativeCoordinate((double)matrix.m10 * vertex.x, (double)matrix.m11 * vertex.y,
                        matrix.m13, sector.Center.y, GeometryTolerance, out double y))
                    {
                        return OverlapQueryInvalidationReason.InvalidGeometry;
                    }
                    double rotatedX = cosine * x + sine * y;
                    double rotatedY = -sine * x + cosine * y;
                    double errorX = ProductErrorBound(cosine, x, cosine * x) + ProductErrorBound(sine, y, sine * y) +
                        Math.Abs(SumError(cosine * x, sine * y, rotatedX));
                    double errorY = ProductErrorBound(-sine, x, -sine * x) + ProductErrorBound(cosine, y, cosine * y) +
                        Math.Abs(SumError(-sine * x, cosine * y, rotatedY));
                    if (Math.Max(errorX, errorY) > GeometryTolerance / 16d)
                    {
                        return OverlapQueryInvalidationReason.InvalidGeometry;
                    }
                    _vertices[j] = new Point(rotatedX, rotatedY);
                }
                // 统一比较圆心或边线到扇区的距离。即使已命中仍检查后续形状，不能漏报导出或精度错误。
                double margin = (double)shape.radius + GeometryTolerance;
                double squaredMargin = margin * margin;
                if (shape.shapeType == PhysicsShapeType2D.Circle)
                {
                    double distanceSquared = region.PointDistanceSquared(_vertices[0]);
                    if (double.IsNaN(distanceSquared) || double.IsInfinity(distanceSquared))
                    {
                        return OverlapQueryInvalidationReason.InvalidGeometry;
                    }
                    hit |= distanceSquared <= squaredMargin;
                }
                else
                {
                    int segments = shape.shapeType == PhysicsShapeType2D.Polygon ? count : count - 1;
                    for (int j = 0; j < segments; j++)
                    {
                        double distanceSquared = region.SegmentDistanceSquared(
                            _vertices[j], _vertices[(j + 1) % count]);
                        if (double.IsNaN(distanceSquared) || double.IsInfinity(distanceSquared))
                        {
                            return OverlapQueryInvalidationReason.InvalidGeometry;
                        }
                        hit |= distanceSquared <= squaredMargin;
                    }
                    if (shape.shapeType == PhysicsShapeType2D.Polygon)
                    {
                        double area = 0;
                        bool hasPositiveSide = false;
                        bool hasNegativeSide = false;
                        var representative = new Point(((double)sector.InnerRadius + sector.OuterRadius) * 0.5d, 0);
                        for (int j = 0; j < count; j++)
                        {
                            var a = _vertices[j];
                            var b = _vertices[(j + 1) % count];
                            area += Point.Cross(a, b);
                            double side = Point.Cross(b - a, representative - a);
                            hasPositiveSide |= side > 0;
                            hasNegativeSide |= side < 0;
                        }
                        if (area == 0)
                        {
                            return OverlapQueryInvalidationReason.InvalidGeometry;
                        }
                        // 凸多边形可能完全包住扇区而边界互不相交。再检查扇区中线上的代表点是否位于各边同一侧。
                        hit |= !(hasPositiveSide && hasNegativeSide);
                    }
                }
            }
            return OverlapQueryInvalidationReason.None;
        }

        private static bool TryRelativeCoordinate(double first, double second, double translation, double center,
            double tolerance, out double coordinate)
        {
            // 先抵消刚体与扇区共有的大世界平移，再加局部偏移，避免小偏移在远离原点时被舍去。
            double delta = translation - center;
            double local = first + second;
            coordinate = delta + local;
            double error = Math.Abs(SumError(translation, -center, delta)) + Math.Abs(SumError(first, second, local)) +
                Math.Abs(SumError(delta, local, coordinate));
            return !double.IsNaN(coordinate) && !double.IsInfinity(coordinate) && error <= tolerance / 16d;
        }

        private static double SumError(double first, double second, double sum)
        {
            double recovered = sum - first;
            return (first - (sum - recovered)) + (second - recovered);
        }

        private static double ProductErrorBound(double first, double second, double product) =>
            first == 0 || Math.Abs(first) == 1 || second == 0 || Math.Abs(second) == 1 ? 0 :
            4 * Roundoff * Math.Abs(product);

        private readonly struct Point
        {
            internal readonly double X;
            internal readonly double Y;
            internal Point(double x, double y)
            {
                X = x;
                Y = y;
            }
            internal double Squared => X * X + Y * Y;
            public static Point operator +(Point a, Point b) => new Point(a.X + b.X, a.Y + b.Y);
            public static Point operator -(Point a, Point b) => new Point(a.X - b.X, a.Y - b.Y);
            public static Point operator *(Point a, double scale) => new Point(a.X * scale, a.Y * scale);
            internal static double Dot(Point a, Point b) => a.X * b.X + a.Y * b.Y;
            internal static double Cross(Point a, Point b) => a.X * b.Y - a.Y * b.X;
        }

        private readonly struct Region
        {
            // 无法在容差预算内判定的消去误差或区间关系用 NaN 传回。上层将整次查询标为失效，不能当成未命中。
            private readonly double _outer;
            private readonly double _inner;
            private readonly double _halfAngleRadians;
            private readonly bool _isFullCircle;
            private readonly Point _start;
            private readonly Point _end;
            private readonly double _precisionBudget;

            internal Region(in OverlapShape2D sector, double tolerance)
            {
                _outer = sector.OuterRadius;
                _inner = sector.InnerRadius;
                _halfAngleRadians = sector.AngleDegrees * (Math.PI / 360d);
                _isFullCircle = sector.AngleDegrees == 360;
                _start = new Point(Math.Cos(_halfAngleRadians), -Math.Sin(_halfAngleRadians));
                _end = new Point(_start.X, -_start.Y);
                _precisionBudget = tolerance / 16d;
            }

            private bool InAngle(Point point) =>
                _isFullCircle || Math.Abs(Math.Atan2(point.Y, point.X)) <= _halfAngleRadians;

            internal double PointDistanceSquared(Point point)
            {
                double radius = Math.Sqrt(point.Squared);
                if ((radius == 0 && _inner == 0) || radius >= _inner && radius <= _outer && InAngle(point))
                {
                    return 0;
                }
                double distance = PointArcDistanceSquared(point, _outer);
                if (_inner > 0)
                {
                    distance = Math.Min(distance, PointArcDistanceSquared(point, _inner));
                }
                if (!_isFullCircle)
                {
                    distance = Math.Min(distance, PointSegmentDistanceSquared(point, _start * _inner, _start * _outer));
                    distance = Math.Min(distance, PointSegmentDistanceSquared(point, _end * _inner, _end * _outer));
                }
                return distance;
            }

            private double PointArcDistanceSquared(Point point, double radius)
            {
                if (InAngle(point) || point.Squared == 0)
                {
                    double distance = Math.Sqrt(point.Squared) - radius;
                    return distance * distance;
                }
                return Math.Min((point - _start * radius).Squared, (point - _end * radius).Squared);
            }

            internal double SegmentDistanceSquared(Point a, Point b)
            {
                // 依次检查端点、内外圆弧和两条径向边。已确认最小距离为零时，后续边界不会再改变结论。
                double distance = Math.Min(PointDistanceSquared(a), PointDistanceSquared(b));
                if (distance == 0)
                {
                    return 0;
                }
                distance = Math.Min(distance, SegmentArcDistanceSquared(a, b, _outer));
                if (distance == 0)
                {
                    return 0;
                }
                if (_inner > 0)
                {
                    distance = Math.Min(distance, SegmentArcDistanceSquared(a, b, _inner));
                    if (distance == 0)
                    {
                        return 0;
                    }
                }
                if (!_isFullCircle)
                {
                    distance = Math.Min(distance, SegmentSegmentDistanceSquared(a, b, _start * _inner, _start * _outer));
                    if (distance == 0)
                    {
                        return 0;
                    }
                    distance = Math.Min(distance, SegmentSegmentDistanceSquared(a, b, _end * _inner, _end * _outer));
                    if (distance == 0)
                    {
                        return 0;
                    }
                }
                return distance;
            }

            private double SegmentArcDistanceSquared(Point a, Point b, double radius)
            {
                double distance = Math.Min(PointArcDistanceSquared(a, radius), PointArcDistanceSquared(b, radius));
                distance = Math.Min(distance, PointSegmentDistanceSquared(_start * radius, a, b));
                distance = Math.Min(distance, PointSegmentDistanceSquared(_end * radius, a, b));
                if ((b - a).Squared == 0)
                {
                    return distance;
                }
                var line = new SegmentLine(a, b);
                if (!line.Reliable(radius, _precisionBudget))
                {
                    return double.NaN;
                }
                double radialGap = radius - Math.Abs(line.Offset);
                if (radialGap >= -line.OffsetError)
                {
                    double radialSum = radius + Math.Abs(line.Offset);
                    double squared = Math.Max(0, radialGap * radialSum);
                    double error = 8 * Roundoff * squared + 2 * Math.Abs(line.Offset) * line.OffsetError +
                        radialSum * Math.Abs(SumError(radius, -Math.Abs(line.Offset), radialGap)) +
                        Math.Abs(radialGap) * Math.Abs(SumError(radius, Math.Abs(line.Offset), radialSum));
                    double offset = line.Offset == 0 && line.OffsetError == 0 ? radius : Math.Sqrt(squared);
                    double rootError = line.OffsetError == 0 && (line.Offset == 0 || radialGap == 0) ? 0 :
                        Math.Sqrt(squared + error) - Math.Sqrt(Math.Max(0, squared - error)) + 8 * Roundoff * offset;
                    if (rootError > _precisionBudget || !line.RangeReliable(-offset, rootError, _precisionBudget) ||
                        !line.RangeReliable(offset, rootError, _precisionBudget))
                    {
                        return double.NaN;
                    }
                    // 从垂足沿单位方向定位交点。极长线段的两个插值参数可能都被舍入为 0.5，直接插值会丢失交点。
                    var nearest = line.Normal * line.Offset;
                    if (-offset >= line.Start && -offset <= line.End && InAngle(nearest - line.Unit * offset) ||
                        offset >= line.Start && offset <= line.End && InAngle(nearest + line.Unit * offset))
                    {
                        return 0;
                    }
                }
                // 线段内部的距离极值出现在半径垂直于线段处。开口超过 180 度时，正反两侧都可能落在弧内。
                var normal = line.Normal * radius;
                if (InAngle(normal))
                {
                    distance = Math.Min(distance, PointSegmentDistanceSquared(normal, a, b));
                }
                normal = normal * -1;
                if (InAngle(normal))
                {
                    distance = Math.Min(distance, PointSegmentDistanceSquared(normal, a, b));
                }
                return distance;
            }

            private double PointSegmentDistanceSquared(Point point, Point a, Point b)
            {
                if ((b - a).Squared == 0)
                {
                    return (point - a).Squared;
                }
                var line = new SegmentLine(a, b);
                double along = Point.Dot(point, line.Unit);
                double alongError = line.ProjectionError(point, line.Unit);
                if (!line.Reliable(0, _precisionBudget) || !line.RangeReliable(along, alongError, _precisionBudget))
                {
                    return double.NaN;
                }
                if (along < line.Start)
                {
                    return (point - a).Squared;
                }
                if (along > line.End)
                {
                    return (point - b).Squared;
                }
                double projection = Point.Dot(point, line.Normal);
                double perpendicular = projection - line.Offset;
                if (line.ProjectionError(point, line.Normal) + line.OffsetError +
                    Math.Abs(SumError(projection, -line.Offset, perpendicular)) > _precisionBudget)
                {
                    return double.NaN;
                }
                return perpendicular * perpendicular;
            }

            private double SegmentSegmentDistanceSquared(Point a, Point b, Point c, Point d)
            {
                var first = b - a;
                var second = d - c;
                double cross = Point.Cross(first, second);
                if (cross != 0)
                {
                    double t = Point.Cross(c - a, second) / cross;
                    double u = Point.Cross(c - a, first) / cross;
                    if (t >= 0 && t <= 1 && u >= 0 && u <= 1)
                    {
                        return 0;
                    }
                }
                return Math.Min(Math.Min(PointSegmentDistanceSquared(a, c, d), PointSegmentDistanceSquared(b, c, d)),
                    Math.Min(PointSegmentDistanceSquared(c, a, b), PointSegmentDistanceSquared(d, a, b)));
            }
        }

        private readonly struct SegmentLine
        {
            internal readonly Point Unit;
            internal readonly Point Normal;
            internal readonly double Offset;
            internal readonly double OffsetError;
            internal readonly double Start;
            internal readonly double End;
            private readonly double _unitError;
            private readonly double _startError;
            private readonly double _endError;

            internal SegmentLine(Point a, Point b)
            {
                // 沿线投影给出有限区间，法向投影给出直线到圆心的有符号距离。分别跟踪误差以判断靠近端点的交点。
                var direction = b - a;
                if (direction.X == 0 || direction.Y == 0)
                {
                    Unit = direction.X == 0 ? new Point(0, Math.Sign(direction.Y)) : new Point(Math.Sign(direction.X), 0);
                    _unitError = 0;
                    Normal = new Point(-Unit.Y, Unit.X);
                    Offset = Point.Dot(a, Normal);
                    OffsetError = 0;
                }
                else
                {
                    double length = Math.Sqrt(direction.Squared);
                    Unit = direction * (1 / length);
                    _unitError = 16 * Roundoff + 4 * (Math.Abs(SumError(b.X, -a.X, direction.X)) +
                        Math.Abs(SumError(b.Y, -a.Y, direction.Y))) / length;
                    Normal = new Point(-Unit.Y, Unit.X);
                    double first = a.X * b.Y;
                    double second = a.Y * b.X;
                    double cross = first - second;
                    Offset = -cross / length;
                    OffsetError = (ProductErrorBound(a.X, b.Y, first) + ProductErrorBound(a.Y, b.X, second) +
                        Math.Abs(SumError(first, -second, cross))) / length + Math.Abs(Offset) * (_unitError + 4 * Roundoff);
                }
                Start = Point.Dot(a, Unit);
                End = Point.Dot(b, Unit);
                _startError = _endError = 0;
                _startError = ProjectionError(a, Unit);
                _endError = ProjectionError(b, Unit);
            }

            internal bool Reliable(double scale, double budget) =>
                !double.IsNaN(OffsetError) && !double.IsInfinity(OffsetError) &&
                OffsetError + _unitError * scale <= budget && Start <= End;

            internal double ProjectionError(Point point, Point axis)
            {
                double first = point.X * axis.X;
                double second = point.Y * axis.Y;
                return ProductErrorBound(point.X, axis.X, first) + ProductErrorBound(point.Y, axis.Y, second) +
                    Math.Abs(SumError(first, second, first + second)) + _unitError * (Math.Abs(point.X) + Math.Abs(point.Y));
            }

            internal bool RangeReliable(double value, double error, double budget) =>
                !(Math.Abs(value - Start) <= error + _startError && error + _startError > budget) &&
                !(Math.Abs(value - End) <= error + _endError && error + _endError > budget);
        }
    }
}
