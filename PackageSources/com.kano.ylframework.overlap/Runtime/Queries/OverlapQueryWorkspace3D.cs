using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace YLFramework.Overlap
{
    /// <summary>在播放模式的主线程为扇区和圆锥创建私有三维物理场景，用凸部件近似曲面。</summary>
    /// <remarks>由创建者独占，结束后调用 <see cref="Dispose"/> 发起卸载。工作区只复制候选几何及变换，不接管目标对象。
    /// <para>曲面查询只支持盒、球和胶囊碰撞体，附属刚体须关闭插值。精度预算仅约束生成的近似边界，不保证精确相切。</para></remarks>
    public sealed class OverlapQueryWorkspace3D : IDisposable
    {
        /// <summary>请求的曲面细分误差上限，单位为世界单位，不包括原生烘焙和接触计算的误差。</summary>
        public float RequestedBoundaryError
        {
            get;
        }
        /// <summary>单个曲面允许的最大角度分段数。精度要求不能满足时查询失效。</summary>
        public int MaxSegments
        {
            get;
        }
        /// <summary>工作区可保留的凸部件总数上限，检测器的两组几何缓存共用此预算。</summary>
        public int MaxParts
        {
            get;
        }
        /// <summary>可复制的目标 Transform 层数上限，包括碰撞体自身和全部祖先。</summary>
        public int MaxHierarchyDepth
        {
            get;
        }
        /// <summary>工作区自建的局部物理场景，供诊断使用。卸载由工作区负责。</summary>
        public Scene OwnedScene
        {
            get;
        }
        /// <summary>释放时发起的场景卸载操作。尚未发起时为 null，调用方可等待此操作确认卸载完成。</summary>
        public AsyncOperation ReleaseOperation
        {
            get; private set;
        }
        /// <summary>工作区累计创建的 GameObject 数量，包含已经请求销毁的对象。</summary>
        public int CreatedObjectCount
        {
            get; private set;
        }
        /// <summary>是否已开始永久释放。为 true 时拒绝新查询，私有场景可能还在卸载。</summary>
        public bool IsDisposed => _isDisposed;
        /// <summary>当前几何最近一次选出的分段数，尚未选出时为零。</summary>
        public int SegmentCount
        {
            get => _geometry.SegmentCount;
            private set => _geometry.SegmentCount = value;
        }
        /// <summary>当前细分方案需要的凸部件数，可超过预算。实际已保留的数量见 <see cref="PartCount"/>。</summary>
        public int RequiredPartCount
        {
            get => _geometry.RequiredPartCount;
            private set => _geometry.RequiredPartCount = value;
        }
        /// <summary>当前几何持有的凸部件数，不含检测器缓存的另一组几何。</summary>
        public int PartCount => _geometry.Parts.Count;
        /// <summary>自创建以来尝试调用 BakeMesh 的次数，包含失败尝试。</summary>
        public int CookCount
        {
            get; private set;
        }
        /// <summary>通过预算检查后开始构建几何的累计次数。复用相同尺寸的部件不计入。</summary>
        public int GeometryBuildCount
        {
            get; private set;
        }
        /// <summary>候选几何与层级成功复制到代理的累计次数，同一目标可重复计入。</summary>
        public int TargetCopyCount
        {
            get; private set;
        }
        /// <summary>当前细分方案的边界误差估计，单位为世界单位。尚未选出方案时为零。</summary>
        public float GeneratedBoundaryError
        {
            get => _geometry.GeneratedBoundaryError;
            private set => _geometry.GeneratedBoundaryError = value;
        }
        /// <summary>最近一次曲面准备的失效原因。候选复制等后续步骤的错误需查看本次查询结果。</summary>
        public OverlapQueryInvalidationReason GeometryReason
        {
            get; private set;
        }
        /// <summary>烘焙失败时的部件编号和错误详情。查询报告 CookingFailed 后应在下次准备曲面前读取。</summary>
        public string CookingError { get; private set; } = string.Empty;
        /// <summary>曲面准备成功后用于收集候选的世界包围盒。准备失败时不能将该值当作本次包围盒。</summary>
        public OverlapShape3D BroadShape
        {
            get; private set;
        }

        private const int MaxSingleConeSegments = 128;

        private readonly Transform[] _ancestors;
        private readonly Transform[] _chain;
        private BoxCollider _box;
        private SphereCollider _sphere;
        private CapsuleCollider _capsule;
        private bool _isDisposed;
        private bool _isInUse;
        private BoxCollider _cookProbe;
        private Geometry _geometry = new();
        private Geometry _alternate;
        private bool _canAlternate;

        // 两组尺寸各自保存凸部件。私有场景、目标代理和烘焙探针可以共用，候选包围盒则按当前位姿更新。
        private sealed class Geometry
        {
            internal readonly List<Mesh> Meshes = new();
            internal readonly List<MeshCollider> Parts = new();
            internal int SegmentCount;
            internal int RequiredPartCount;
            internal float GeneratedBoundaryError;
            internal float ExpandedRadius;
            internal OverlapShape3D Shape;
            internal bool IsReady;

            internal bool Matches(in OverlapShape3D shape) =>
                IsReady && Shape.Kind == shape.Kind && Shape.Radius == shape.Radius &&
                Shape.InnerRadius == shape.InnerRadius && Shape.AngleDegrees == shape.AngleDegrees &&
                Shape.Height == shape.Height;

            internal void Clear()
            {
                IsReady = false;
                foreach (var part in Parts)
                {
                    if (part)
                    {
                        part.enabled = false;
                        UnityEngine.Object.Destroy(part.gameObject);
                    }
                }
                foreach (var mesh in Meshes)
                {
                    if (mesh)
                    {
                        UnityEngine.Object.Destroy(mesh);
                    }
                }
                Parts.Clear();
                Meshes.Clear();
            }
        }

        // 显式单形状 Query 仍只维护一份几何。Detector 每轮传入当前世界形状，及时释放退出组合的尺寸。
        internal void RetainComposite(OverlapShape3D[] shapes, int count)
        {
            _canAlternate = false;
            if (count == 1 && _alternate == null)
            {
                return;
            }

            bool shouldRetainCurrent = false;
            bool shouldRetainAlternate = false;
            bool hasCurve = false;
            for (var i = 0; i < count; i++)
            {
                if (!shapes[i].NeedsWorkspace)
                {
                    continue;
                }
                _canAlternate = hasCurve;
                hasCurve = true;
                shouldRetainCurrent |= _geometry.Matches(shapes[i]);
                shouldRetainAlternate |= _alternate != null && _alternate.Matches(shapes[i]);
            }
            if (!shouldRetainCurrent)
            {
                _geometry.Clear();
            }
            if (!shouldRetainAlternate)
            {
                _alternate?.Clear();
            }
        }

        /// <summary>创建并持有私有物理场景与目标代理，首次处理曲面时再生成凸部件。</summary>
        /// <param name="requestedBoundaryError">细分边界误差上限，默认 0.01 个世界单位。</param>
        /// <param name="maxSegments">每个曲面的分段上限，默认 128。</param>
        /// <param name="maxParts">缓存凸部件总数上限，默认 128。</param>
        /// <param name="maxHierarchyDepth">目标自身及祖先的层数上限，默认 64。</param>
        /// <exception cref="ArgumentOutOfRangeException">误差非有限，或任一参数不为正。</exception>
        /// <exception cref="InvalidOperationException">当前不在播放模式。</exception>
        public OverlapQueryWorkspace3D(float requestedBoundaryError = 0.01f, int maxSegments = 128,
            int maxParts = 128, int maxHierarchyDepth = 64)
        {
            ValidateConfiguration(requestedBoundaryError, maxSegments, maxParts, maxHierarchyDepth);
            if (!Application.isPlaying)
            {
                throw new InvalidOperationException("RequiresPlayMode: the runtime workspace owns a local physics scene.");
            }
            RequestedBoundaryError = requestedBoundaryError;
            MaxSegments = maxSegments;
            MaxParts = maxParts;
            MaxHierarchyDepth = maxHierarchyDepth;
            _ancestors = new Transform[maxHierarchyDepth];
            _chain = new Transform[maxHierarchyDepth];
            OwnedScene = SceneManager.CreateScene("YL.Overlap3D." + Guid.NewGuid().ToString("N"),
                new CreateSceneParameters(LocalPhysicsMode.Physics3D));
            try
            {
                _box = CreateObject("BoxProxy").AddComponent<BoxCollider>();
                _sphere = CreateObject("SphereProxy").AddComponent<SphereCollider>();
                _capsule = CreateObject("CapsuleProxy").AddComponent<CapsuleCollider>();
                DisableProxies();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal static void ValidateConfiguration(float requestedBoundaryError, int maxSegments, int maxParts,
            int maxHierarchyDepth)
        {
            if (!OverlapShape3D.IsFinite(requestedBoundaryError) || requestedBoundaryError <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(requestedBoundaryError));
            }
            if (maxSegments <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxSegments));
            }
            if (maxParts <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxParts));
            }
            if (maxHierarchyDepth <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxHierarchyDepth));
            }
        }

        private GameObject CreateObject(string name)
        {
            var result = new GameObject("YL.Overlap3D." + name);
            result.SetActive(false);
            SceneManager.MoveGameObjectToScene(result, OwnedScene);
            CreatedObjectCount++;
            return result;
        }

        internal void Begin()
        {
            if (_isDisposed)
            {
                throw new ObjectDisposedException(nameof(OverlapQueryWorkspace3D));
            }
            if (_isInUse)
            {
                throw new InvalidOperationException("A workspace cannot be shared by reentrant queries.");
            }
            _isInUse = true;
        }

        internal void End()
        {
            Array.Clear(_ancestors, 0, _ancestors.Length);
            DisableProxies();
            _isInUse = false;
        }

        private void DisableProxies()
        {
            if (_box)
            {
                _box.enabled = false;
            }
            if (_sphere)
            {
                _sphere.enabled = false;
            }
            if (_capsule)
            {
                _capsule.enabled = false;
            }
        }

        internal OverlapQueryInvalidationReason CopyTarget(Collider source, out Collider proxy)
        {
            proxy = null;
            if (_isDisposed)
            {
                throw new ObjectDisposedException(nameof(OverlapQueryWorkspace3D));
            }
            if (!source || !OwnedScene.IsValid() || !OwnedScene.isLoaded)
            {
                return OverlapQueryInvalidationReason.InvalidGeometry;
            }
            if (!(source is BoxCollider) && !(source is SphereCollider) && !(source is CapsuleCollider))
            {
                return OverlapQueryInvalidationReason.UnsupportedGeometry;
            }
            if (source.attachedRigidbody && source.attachedRigidbody.interpolation != RigidbodyInterpolation.None)
            {
                return OverlapQueryInvalidationReason.UnsupportedGeometry;
            }
            DisableProxies();
            int depth = 0;
            try
            {
                // 逐层复制局部变换，才能保留旋转叠加非均匀缩放的效果。代理的世界矩阵仍须与源对象一致。
                for (var node = source.transform; node; node = node.parent)
                {
                    if (depth == _ancestors.Length)
                    {
                        return OverlapQueryInvalidationReason.GeometryBudgetExceeded;
                    }
                    _ancestors[depth++] = node;
                }
                for (int i = 0; i < depth; i++)
                {
                    var original = _ancestors[depth - i - 1];
                    Vector3 position = original.localPosition, scale = original.localScale;
                    Quaternion rotation = original.localRotation;
                    if (!Finite(position) || !Finite(scale) || scale.x == 0 || scale.y == 0 || scale.z == 0 ||
                        !OverlapShape3D.IsFinite(rotation.x) || !OverlapShape3D.IsFinite(rotation.y) ||
                        !OverlapShape3D.IsFinite(rotation.z) || !OverlapShape3D.IsFinite(rotation.w))
                    {
                        return OverlapQueryInvalidationReason.InvalidGeometry;
                    }
                    if (!_chain[i])
                    {
                        _chain[i] = CreateObject("TargetTransform").transform;
                        _chain[i].SetParent(i == 0 ? null : _chain[i - 1], false);
                        _chain[i].gameObject.SetActive(true);
                    }
                    _chain[i].localPosition = position;
                    _chain[i].localRotation = rotation;
                    _chain[i].localScale = scale;
                }
                var matrix = source.transform.localToWorldMatrix;
                for (int i = 0; i < 16; i++)
                {
                    if (!OverlapShape3D.IsFinite(matrix[i]))
                    {
                        return OverlapQueryInvalidationReason.InvalidGeometry;
                    }
                }
                if (!OverlapShape3D.IsFinite(matrix.determinant) || matrix.determinant == 0)
                {
                    return OverlapQueryInvalidationReason.InvalidGeometry;
                }

                if (source is BoxCollider box)
                {
                    if (!Finite(box.center) || !Positive(box.size.x) || !Positive(box.size.y) || !Positive(box.size.z))
                    {
                        return OverlapQueryInvalidationReason.InvalidGeometry;
                    }
                    _box.center = box.center;
                    _box.size = box.size;
                    proxy = _box;
                }
                else if (source is SphereCollider sphere)
                {
                    if (!Finite(sphere.center) || !Positive(sphere.radius))
                    {
                        return OverlapQueryInvalidationReason.InvalidGeometry;
                    }
                    _sphere.center = sphere.center;
                    _sphere.radius = sphere.radius;
                    proxy = _sphere;
                }
                else if (source is CapsuleCollider capsule)
                {
                    if (!Finite(capsule.center) || !Positive(capsule.radius) || !Positive(capsule.height) ||
                        capsule.direction < 0 || capsule.direction > 2)
                    {
                        return OverlapQueryInvalidationReason.InvalidGeometry;
                    }
                    _capsule.center = capsule.center;
                    _capsule.radius = capsule.radius;
                    _capsule.height = capsule.height;
                    _capsule.direction = capsule.direction;
                    proxy = _capsule;
                }
                proxy.transform.SetParent(_chain[depth - 1], false);
                proxy.transform.localPosition = Vector3.zero;
                proxy.transform.localRotation = Quaternion.identity;
                proxy.transform.localScale = Vector3.one;
                if (!proxy.transform.localToWorldMatrix.Equals(matrix))
                {
                    proxy = null;
                    return OverlapQueryInvalidationReason.InvalidGeometry;
                }
                proxy.enabled = true;
                proxy.gameObject.SetActive(true);
                TargetCopyCount++;
                return OverlapQueryInvalidationReason.None;
            }
            finally
            {
                Array.Clear(_ancestors, 0, _ancestors.Length);
            }
        }

        private static bool Positive(float value) => OverlapShape3D.IsFinite(value) && value > 0;
        private static bool Finite(Vector3 value) => OverlapShape3D.IsFinite(value.x) &&
            OverlapShape3D.IsFinite(value.y) && OverlapShape3D.IsFinite(value.z);

        internal OverlapQueryInvalidationReason Prepare(in OverlapShape3D shape)
        {
            GeometryReason = OverlapQueryInvalidationReason.None;
            if (!OwnedScene.IsValid() || !OwnedScene.isLoaded)
            {
                GeometryReason = OverlapQueryInvalidationReason.InvalidScene;
                return GeometryReason;
            }

            CookingError = string.Empty;
            if (!TryReuseGeometry(shape))
            {
                var reason = BuildGeometry(shape);
                if (reason != OverlapQueryInvalidationReason.None)
                {
                    GeometryReason = reason;
                    return reason;
                }
            }

            // 缓存只匹配尺寸。即使命中缓存，也要按本次位置和朝向更新宽相包围盒。
            if (shape.Kind == OverlapShapeKind3D.Cone)
            {
                if (!TryConeBroad(shape))
                {
                    GeometryReason = OverlapQueryInvalidationReason.InvalidGeometry;
                    return GeometryReason;
                }
                return OverlapQueryInvalidationReason.None;
            }

            Vector3 center = shape.Center;
            Vector3 size = new Vector3(_geometry.ExpandedRadius * 2, shape.Height, _geometry.ExpandedRadius * 2);
            if (!Finite(center) || !Finite(size))
            {
                GeometryReason = OverlapQueryInvalidationReason.InvalidGeometry;
                return GeometryReason;
            }
            BroadShape = OverlapShape3D.Box(center, size, shape.Orientation);
            return OverlapQueryInvalidationReason.None;
        }

        private bool TryReuseGeometry(in OverlapShape3D shape)
        {
            if (_alternate != null && _alternate.Matches(shape))
            {
                (_geometry, _alternate) = (_alternate, _geometry);
            }
            if (_geometry.Matches(shape))
            {
                return true;
            }

            // 组合查询保留当前已完成的几何，改用另一组缓存构建新尺寸。
            if (_canAlternate && _geometry.IsReady)
            {
                _alternate ??= new Geometry();
                (_geometry, _alternate) = (_alternate, _geometry);
            }
            return false;
        }

        private OverlapQueryInvalidationReason BuildGeometry(in OverlapShape3D shape)
        {
            _geometry.Clear();
            SegmentCount = RequiredPartCount = 0;
            GeneratedBoundaryError = 0;
            double arcRadians = shape.Kind == OverlapShapeKind3D.Cone
                ? Math.PI * 2
                : shape.AngleDegrees * (Math.PI / 180);
            if (!TrySelectSegments(shape, arcRadians))
            {
                return OverlapQueryInvalidationReason.GeometryBudgetExceeded;
            }

            // 圆锥用 n 个侧面和 n−2 个底面三角形。超过单部件 255 个三角形的限制时改用逐段四面体。
            bool isSinglePartCone = shape.Kind == OverlapShapeKind3D.Cone && SegmentCount <= MaxSingleConeSegments;
            RequiredPartCount = isSinglePartCone ? 1 : SegmentCount;
            if (RequiredPartCount > MaxParts)
            {
                return OverlapQueryInvalidationReason.GeometryBudgetExceeded;
            }
            if (!Positive(_geometry.ExpandedRadius * 2))
            {
                return OverlapQueryInvalidationReason.InvalidGeometry;
            }
            // 在淘汰缓存或启动原生烘焙前，确认圆锥包围盒能用 float 表示。
            if (shape.Kind == OverlapShapeKind3D.Cone && !TryConeBroad(shape))
            {
                return OverlapQueryInvalidationReason.InvalidGeometry;
            }

            // 预算限制两份缓存的合计部件数。单项可容纳但合计超额时淘汰旧项，不改变查询结果。
            if (_alternate != null && _alternate.Parts.Count > MaxParts - RequiredPartCount)
            {
                _alternate.Clear();
            }

            GeometryBuildCount++;
            if (!_cookProbe)
            {
                _cookProbe = CreateObject("CookControl").AddComponent<BoxCollider>();
                _cookProbe.gameObject.SetActive(true);
            }

            bool isCooked = shape.Kind == OverlapShapeKind3D.Sector
                ? CookSector(shape, arcRadians)
                : CookCone(shape);
            if (!isCooked)
            {
                if (_cookProbe)
                {
                    _cookProbe.enabled = false;
                }
                _geometry.Clear();
                return OverlapQueryInvalidationReason.CookingFailed;
            }

            // 仅在全部部件烘焙成功后发布尺寸，防止失败的半成品与上次的宽相半径混用。
            _cookProbe.enabled = false;
            _geometry.Shape = shape;
            _geometry.IsReady = true;
            return OverlapQueryInvalidationReason.None;
        }

        private bool TrySelectSegments(in OverlapShape3D shape, double arcRadians)
        {
            // 外弧用外切边覆盖，内弧用弦连接。两侧都可能偏离理想圆弧，先求分段下界，再用向外舍入后的半径复核。
            double maxHalfAngleRadians = Math.Min(Math.PI / 4,
                Math.Acos(shape.Radius / ((double)shape.Radius + RequestedBoundaryError)));
            if (shape.InnerRadius > RequestedBoundaryError)
            {
                maxHalfAngleRadians = Math.Min(maxHalfAngleRadians,
                    Math.Acos(1 - (double)RequestedBoundaryError / shape.InnerRadius));
            }

            double required = maxHalfAngleRadians > 0
                ? Math.Ceiling(arcRadians / (2 * maxHalfAngleRadians))
                : double.PositiveInfinity;
            if (required > MaxSegments)
            {
                return false;
            }

            int minimum = shape.Kind == OverlapShapeKind3D.Cone ? 4 : 1;
            for (int segments = Math.Max(minimum, (int)required); segments <= MaxSegments; segments++)
            {
                double halfAngleRadians = arcRadians / (2 * segments);
                float radius = RoundUp(shape.Radius / Math.Cos(halfAngleRadians));
                double error = Math.Max((double)radius - shape.Radius,
                    shape.InnerRadius * (1 - Math.Cos(halfAngleRadians)));
                if (Positive(radius) && error <= RequestedBoundaryError)
                {
                    SegmentCount = segments;
                    GeneratedBoundaryError = RoundUp(error);
                    _geometry.ExpandedRadius = radius;
                    return true;
                }
                if (segments == MaxSegments)
                {
                    break;
                }
            }
            return false;
        }

        private bool CookSector(in OverlapShape3D shape, double arcRadians)
        {
            // 分段生成三棱柱或四棱柱，避免整个扇区一起取凸包时填平内孔或凹角。
            double start = -arcRadians * 0.5;
            for (int i = 0; i < SegmentCount; i++)
            {
                double a = start + arcRadians * i / SegmentCount;
                double b = shape.AngleDegrees == 360 && i == SegmentCount - 1
                    ? start
                    : start + arcRadians * (i + 1) / SegmentCount;
                var corners = shape.InnerRadius == 0
                    ? new[] { Vector3.zero, Radial(a, _geometry.ExpandedRadius), Radial(b, _geometry.ExpandedRadius) }
                    : new[]
                    {
                        Radial(a, shape.InnerRadius), Radial(a, _geometry.ExpandedRadius),
                        Radial(b, _geometry.ExpandedRadius), Radial(b, shape.InnerRadius)
                    };
                int n = corners.Length;
                var vertices = new Vector3[n * 2];
                var triangles = new List<int>();
                for (int j = 0; j < n; j++)
                {
                    vertices[j] = corners[j] - Vector3.up * (shape.Height * 0.5f);
                    vertices[j + n] = corners[j] + Vector3.up * (shape.Height * 0.5f);
                    int next = (j + 1) % n;
                    triangles.AddRange(new[] { j, next, next + n, j, next + n, j + n });
                }
                for (int j = 1; j < n - 1; j++)
                {
                    triangles.AddRange(new[] { 0, j + 1, j, n, n + j, n + j + 1 });
                }
                if (!Cook(vertices, triangles.ToArray()))
                {
                    return false;
                }
            }
            return true;
        }

        private bool CookCone(in OverlapShape3D shape)
        {
            if (SegmentCount <= MaxSingleConeSegments)
            {
                var vertices = new Vector3[SegmentCount + 1];
                var triangles = new List<int>();
                for (int i = 0; i < SegmentCount; i++)
                {
                    vertices[i + 1] = ConeBase(i, SegmentCount, _geometry.ExpandedRadius, shape.Height);
                    triangles.AddRange(new[] { 0, (i + 1) % SegmentCount + 1, i + 1 });
                }
                for (int i = 1; i < SegmentCount - 1; i++)
                {
                    triangles.AddRange(new[] { 1, i + 1, i + 2 });
                }
                return Cook(vertices, triangles.ToArray());
            }

            for (int i = 0; i < SegmentCount; i++)
            {
                var vertices = new[]
                {
                    Vector3.zero, Vector3.forward * shape.Height,
                    ConeBase(i, SegmentCount, _geometry.ExpandedRadius, shape.Height),
                    ConeBase((i + 1) % SegmentCount, SegmentCount, _geometry.ExpandedRadius, shape.Height)
                };
                if (!Cook(vertices, new[] { 0, 2, 1, 0, 1, 3, 0, 3, 2, 1, 2, 3 }))
                {
                    return false;
                }
            }
            return true;
        }

        private bool TryConeBroad(in OverlapShape3D shape)
        {
            // 以顶点为中心，避免世界坐标中点舍入导致包围盒偏移。局部半尺寸取半径、半径、高度，旋转后再求世界轴对齐范围。
            double x = shape.Orientation.x, y = shape.Orientation.y, z = shape.Orientation.z, w = shape.Orientation.w;
            double xx = 2 * x * x, yy = 2 * y * y, zz = 2 * z * z;
            double xy = 2 * x * y, xz = 2 * x * z, yz = 2 * y * z;
            double wx = 2 * w * x, wy = 2 * w * y, wz = 2 * w * z;
            double radius = _geometry.ExpandedRadius, height = shape.Height;
            double boundX = (Math.Abs(1 - yy - zz) + Math.Abs(xy - wz)) * radius + Math.Abs(xz + wy) * height;
            double boundY = (Math.Abs(xy + wz) + Math.Abs(1 - xx - zz)) * radius + Math.Abs(yz - wx) * height;
            double boundZ = (Math.Abs(xz - wy) + Math.Abs(yz + wx)) * radius + Math.Abs(1 - xx - yy) * height;
            var size = new Vector3(RoundUp(2 * boundX), RoundUp(2 * boundY), RoundUp(2 * boundZ));
            // 验证原生查询实际接收的 float 半尺寸仍覆盖各轴范围，防止尺寸减半时向内舍入。
            if (!Finite(size) || size.x * 0.5f < boundX || size.y * 0.5f < boundY || size.z * 0.5f < boundZ ||
                !Positive(size.x) || !Positive(size.y) || !Positive(size.z))
            {
                return false;
            }
            BroadShape = OverlapShape3D.Box(shape.Center, size, Quaternion.identity);
            return true;
        }

        private static float RoundUp(double value)
        {
            float result = (float)value;
            if (result < value && OverlapShape3D.IsFinite(result))
            {
                result = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(result) + 1);
            }
            return result;
        }

        private static Vector3 Radial(double angle, float radius) =>
            new Vector3((float)(Math.Sin(angle) * radius), 0, (float)(Math.Cos(angle) * radius));

        private static Vector3 ConeBase(int index, int count, float radius, float height)
        {
            double angle = Math.PI * 2 * index / count;
            return new Vector3((float)(Math.Cos(angle) * radius), (float)(Math.Sin(angle) * radius), height);
        }

        private bool Cook(Vector3[] vertices, int[] triangles)
        {
            string part = "Part " + _geometry.Parts.Count + ": ";
            if (triangles.Length / 3 > 255)
            {
                CookingError = part + "TriangleBudgetExceeded";
                return false;
            }
            Vector3 witness = Vector3.zero;
            Vector3 minimum = vertices[0], maximum = vertices[0];
            foreach (var vertex in vertices)
            {
                if (!Finite(vertex))
                {
                    CookingError = part + "NonfiniteVertex";
                    return false;
                }
                witness += vertex / vertices.Length;
                minimum = Vector3.Min(minimum, vertex);
                maximum = Vector3.Max(maximum, vertex);
            }
            if (minimum.x == maximum.x || minimum.y == maximum.y || minimum.z == maximum.z)
            {
                CookingError = part + "FloatDegenerateBounds";
                return false;
            }
            var mesh = new Mesh { name = "YL.Overlap3D.ConvexPart", vertices = vertices, triangles = triangles };
            _geometry.Meshes.Add(mesh);
            mesh.RecalculateBounds();
            var collider = CreateObject("ConvexPart").AddComponent<MeshCollider>();
            _geometry.Parts.Add(collider);
            collider.convex = true;
            collider.gameObject.SetActive(true);
            // BakeMesh 没有成功返回值。用同一物理场景中位于部件内部的小盒验证确实能检测到穿透。
            try
            {
                CookCount++;
                Physics.BakeMesh(mesh.GetInstanceID(), true, collider.cookingOptions);
                collider.sharedMesh = mesh;
                _cookProbe.center = witness;
                _cookProbe.size = Vector3.one * 0.0001f;
                _cookProbe.enabled = true;
                bool isProbeValid = mesh.isReadable &&
                    Physics.ComputePenetration(collider, Vector3.zero, Quaternion.identity,
                        _cookProbe, Vector3.zero, Quaternion.identity, out _, out float distance) &&
                    distance > 0;
                if (!isProbeValid)
                {
                    CookingError = part + "NativeInteriorControlFailed (readable=" + mesh.isReadable + ")";
                }
                return isProbeValid;
            }
            catch (UnityException error)
            {
                CookingError = part + "NativeCookException: " + error.Message;
                return false;
            }
            catch (ArgumentException error)
            {
                CookingError = part + "NativeCookArgument: " + error.Message;
                return false;
            }
        }

        internal OverlapQueryInvalidationReason Intersects(Collider source, in OverlapShape3D shape, out bool hit)
        {
            hit = false;
            var reason = CopyTarget(source, out var proxy);
            if (reason != OverlapQueryInvalidationReason.None)
            {
                return reason;
            }
            for (int i = 0; i < _geometry.Parts.Count; i++)
            {
                if (Physics.ComputePenetration(_geometry.Parts[i], shape.Center, shape.Orientation, proxy,
                    proxy.transform.position, proxy.transform.rotation, out _, out _))
                {
                    hit = true;
                    break;
                }
            }
            return OverlapQueryInvalidationReason.None;
        }

        /// <summary>停用代理，销毁自有网格和对象，并为仍加载的私有场景请求异步卸载。重复释放无操作。</summary>
        /// <remarks>返回时场景可能尚未卸载，可通过 <see cref="ReleaseOperation"/> 观察进度。</remarks>
        /// <exception cref="InvalidOperationException">工作区正在执行查询。</exception>
        public void Dispose()
        {
            if (_isInUse)
            {
                throw new InvalidOperationException("Cannot dispose a workspace during its query.");
            }
            if (_isDisposed)
            {
                return;
            }
            _isDisposed = true;
            DisableProxies();
            _alternate?.Clear();
            _geometry.Clear();
            if (_cookProbe)
            {
                _cookProbe.enabled = false;
                UnityEngine.Object.Destroy(_cookProbe.gameObject);
                _cookProbe = null;
            }
            Array.Clear(_ancestors, 0, _ancestors.Length);
            if (_box)
            {
                UnityEngine.Object.Destroy(_box.gameObject);
            }
            if (_sphere)
            {
                UnityEngine.Object.Destroy(_sphere.gameObject);
            }
            if (_capsule)
            {
                UnityEngine.Object.Destroy(_capsule.gameObject);
            }
            if (_chain[0])
            {
                UnityEngine.Object.Destroy(_chain[0].gameObject);
            }
            Array.Clear(_chain, 0, _chain.Length);
            _box = null;
            _sphere = null;
            _capsule = null;
            if (OwnedScene.IsValid() && OwnedScene.isLoaded)
            {
                ReleaseOperation = SceneManager.UnloadSceneAsync(OwnedScene);
            }
        }
    }
}
