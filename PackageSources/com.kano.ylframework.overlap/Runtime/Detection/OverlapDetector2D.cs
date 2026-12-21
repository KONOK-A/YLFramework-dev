using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;

namespace YLFramework.Overlap
{
    /// <summary>在主线程检测所属二维物理场景中的局部形状并集或节点区域，只用完整结果更新接触。</summary>
    /// <remarks>默认随启用启动，手动模式需调用 <see cref="Sample"/>。场景迁移未触发停用时，下次采样先释放原场景的接触。
    /// <para>先提交完整集合，再依次通知退出、进入和停留。每个接触先执行 UnityEvent，再调用 C# 观察者。
    /// 回调中停止、重配或嵌套采样会使旧轮次剩余通知失效，已经开始的 UnityEvent 批次不因这些操作拆分。</para>
    /// <para>监听者抛错会中断通知并向外传播，已提交的结果不回滚。停止观察时应解除自己的 C# 订阅和运行时 UnityEvent 监听。</para></remarks>
    [DisallowMultipleComponent]
    public sealed class OverlapDetector2D : MonoBehaviour
    {
        private enum AreaSource
        {
            [InspectorName("局部形状并集")]
            Composite,
            [InspectorName("区域局部坐标")]
            Positions,
            [InspectorName("区域 Transform 节点")]
            Transforms
        }
        [SerializeField] private OverlapComposite2D composite = new OverlapComposite2D();
        [SerializeField] private AreaSource areaSource;
        [SerializeField] private Vector3[] areaPositions = Array.Empty<Vector3>();
        [SerializeField] private Transform[] areaTransforms = Array.Empty<Transform>();
        [SerializeField] private OverlapSamplingMode samplingMode;
        [SerializeField] private float frequency = 10;
        [SerializeField] private int initialCapacity = 32;
        [SerializeField] private int maxCapacity = 256;
        [SerializeField] private bool growBuffer;
        [SerializeField] private bool runOnEnable = true;
        [SerializeField] private UnityEvent<OverlapContact<Collider2D>> enteredEvent = new UnityEvent<OverlapContact<Collider2D>>();
        [SerializeField] private UnityEvent<OverlapContact<Collider2D>> stayedEvent = new UnityEvent<OverlapContact<Collider2D>>();
        [SerializeField] private UnityEvent<OverlapContact<Collider2D>, OverlapExitReason> exitedEvent = new UnityEvent<OverlapContact<Collider2D>, OverlapExitReason>();
        [SerializeField] private ContactFilter2D contactFilter = new ContactFilter2D { useLayerMask = true, layerMask = ~0 };
        [SerializeField] private Collider2D ignoredCollider;
        [SerializeField] private Transform ignoredRoot;
        [SerializeField] private bool groupByRigidbody;
        [SerializeField] private bool sortByDistance;
        [SerializeField] private int maxShapesPerCollider = 256;
        [SerializeField] private int maxVerticesPerShape = 4096;
        [SerializeField] private float geometryTolerance = 0.00001f;
        private OverlapQueryWorkspace2D _workspace;
        private Collider2D[] _buffer;
        private OverlapShape2D[] _worldShapes = Array.Empty<OverlapShape2D>();
        private int _worldShapeCount;
        private readonly OverlapContactTracker<OverlapContact<Collider2D>> _tracker = new OverlapContactTracker<OverlapContact<Collider2D>>();
        private readonly List<OverlapContact<Collider2D>> _released = new List<OverlapContact<Collider2D>>();
        // 留下上次提交时的过滤策略，才能识别 Inspector 绕过 Filter 属性直接写入的变化。
        private OverlapFilter2D _committedFilter;
        private bool _hasCommittedFilter;
        private OverlapSamplingState _sampling;
        private int _sceneHandle;
        private bool _hasFilterChanged;
        private bool _hasConfigurationChanged;
        private OverlapObservers<Action<OverlapContact<Collider2D>>> _enterObservers;
        private OverlapObservers<Action<OverlapContact<Collider2D>>> _stayObservers;
        private OverlapObservers<Action<OverlapContact<Collider2D>, OverlapExitReason>> _exitObservers;

        /// <summary>完整提交后通知新增目标及其代表接触，同一轮不会再为它发送 Stayed。</summary>
        public event Action<OverlapContact<Collider2D>> Entered
        {
            add => _enterObservers.Add(value);
            remove => _enterObservers.Remove(value);
        }

        /// <summary>进入通知结束后，为上次和本次均存在的目标通知更新后的接触。</summary>
        public event Action<OverlapContact<Collider2D>> Stayed
        {
            add => _stayObservers.Add(value);
            remove => _stayObservers.Remove(value);
        }

        /// <summary>目标离开完整集合或检测器清理接触时，传入上次提交的接触和退出原因。目标可能已经销毁。</summary>
        public event Action<OverlapContact<Collider2D>, OverlapExitReason> Exited
        {
            add => _exitObservers.Add(value);
            remove => _exitObservers.Remove(value);
        }

        /// <summary>进入接触的序列化事件，先于 <see cref="Entered"/> 调用，可在 Inspector 绑定。</summary>
        public UnityEvent<OverlapContact<Collider2D>> EnteredEvent => enteredEvent;
        /// <summary>停留接触的序列化事件，先于 <see cref="Stayed"/> 调用。</summary>
        public UnityEvent<OverlapContact<Collider2D>> StayedEvent => stayedEvent;
        /// <summary>退出接触的序列化事件，先于 <see cref="Exited"/> 传递上次接触及退出原因。</summary>
        public UnityEvent<OverlapContact<Collider2D>, OverlapExitReason> ExitedEvent => exitedEvent;

        /// <summary>检测器保存的局部形状并集。赋值会清除节点区域并切回并集模式，下次采样应用。</summary>
        /// <exception cref="ArgumentNullException">赋值为 null。</exception>
        public OverlapComposite2D Composite
        {
            get => composite;
            set
            {
                composite = value ?? throw new ArgumentNullException(nameof(value));
                areaSource = AreaSource.Composite;
                areaPositions = Array.Empty<Vector3>();
                areaTransforms = Array.Empty<Transform>();
                _hasConfigurationChanged = true;
                _sampling.Invalidate();
            }
        }
        /// <summary>下一次采样使用的过滤和分组规则。赋值使当前通知流程失效，保留已提交接触供下次比较。</summary>
        /// <exception cref="ArgumentOutOfRangeException">读取或设置的二维过滤范围无效。</exception>
        public OverlapFilter2D Filter
        {
            get => new OverlapFilter2D(contactFilter, ignoredCollider, ignoredRoot, groupByRigidbody, sortByDistance);
            set
            {
                value.Validate();
                contactFilter = value.ContactFilter;
                ignoredCollider = value.IgnoredCollider;
                ignoredRoot = value.IgnoredRoot;
                groupByRigidbody = value.GroupByRigidbody;
                sortByDistance = value.SortByDistance;
                _hasFilterChanged = true;
                _sampling.Invalidate();
            }
        }

        /// <summary>用局部节点链替代形状并集。每对相邻节点变换后组成一个世界 XY 轴对齐矩形，不自动闭合。</summary>
        /// <param name="positions">按顺序复制的局部坐标。零宽或零高的矩形跳过，空链或单点可提交空结果。</param>
        /// <remarks>非有限节点、变换结果或尺寸溢出使采样失效，不替换既有接触。</remarks>
        /// <exception cref="ArgumentNullException">节点数组为 null。</exception>
        public void SetAreaPositions(Vector3[] positions)
        {
            areaPositions = (Vector3[])(positions ?? throw new ArgumentNullException(nameof(positions))).Clone();
            areaTransforms = Array.Empty<Transform>();
            areaSource = AreaSource.Positions;
            _hasConfigurationChanged = true;
            _sampling.Invalidate();
        }

        /// <summary>用相邻 Transform 的实时世界位置生成 XY 轴对齐矩形，替代形状并集。</summary>
        /// <param name="transforms">复制引用数组，节点仍归调用方。缺失节点只跳过其相邻对，不跨缺口连接或自动闭合。</param>
        /// <remarks>跳过零宽或零高的矩形。全部跳过时可提交空结果，存在非有限坐标或尺寸溢出时采样失效。</remarks>
        /// <exception cref="ArgumentNullException">节点数组为 null。</exception>
        public void SetAreaTransforms(Transform[] transforms)
        {
            areaTransforms = (Transform[])(transforms ?? throw new ArgumentNullException(nameof(transforms))).Clone();
            areaPositions = Array.Empty<Vector3>();
            areaSource = AreaSource.Transforms;
            _hasConfigurationChanged = true;
            _sampling.Invalidate();
        }

        internal bool UsesArea => areaSource != AreaSource.Composite;

        internal void ValidateAreaNodes()
        {
            if (areaSource == AreaSource.Positions)
            {
                var matrix = transform.localToWorldMatrix;
                for (int i = 0; i < areaPositions.Length; i++)
                {
                    OverlapShape3D.ValidateVector(areaPositions[i], "Area local node");
                    OverlapShape3D.ValidateVector(matrix.MultiplyPoint3x4(areaPositions[i]), "Area world node");
                }
            }
            else if (areaSource == AreaSource.Transforms)
            {
                for (int i = 0; i < areaTransforms.Length; i++)
                {
                    if (areaTransforms[i])
                    {
                        OverlapShape3D.ValidateVector(areaTransforms[i].position, "Area world node");
                    }
                }
            }
        }

        internal int InputShapeCount
        {
            get
            {
                switch (areaSource)
                {
                    case AreaSource.Composite:
                        return (composite ?? throw new InvalidOperationException("Composite cannot be null.")).Count;
                    case AreaSource.Positions:
                        return Math.Max(0, (areaPositions ?? throw new InvalidOperationException("Area positions cannot be null.")).Length - 1);
                    case AreaSource.Transforms:
                        return Math.Max(0, (areaTransforms ?? throw new InvalidOperationException("Area transforms cannot be null.")).Length - 1);
                    default:
                        throw new InvalidOperationException("Unknown Area node source.");
                }
            }
        }

        // Runtime 和 Inspector 共用输入转换；缺节点保留原相邻对索引，不跨段连接。
        internal bool TryGetWorldShape(int index, out OverlapShape2D shape)
        {
            if (index < 0 || index >= InputShapeCount)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }
            if (!UsesArea)
            {
                shape = composite.ToWorld(index, transform.localToWorldMatrix);
                return true;
            }
            shape = default;
            if (areaSource == AreaSource.Transforms && (!areaTransforms[index] || !areaTransforms[index + 1]))
            {
                return false;
            }
            var matrix = transform.localToWorldMatrix;
            var from = areaSource == AreaSource.Positions
                ? matrix.MultiplyPoint3x4(areaPositions[index])
                : areaTransforms[index].position;
            var to = areaSource == AreaSource.Positions
                ? matrix.MultiplyPoint3x4(areaPositions[index + 1])
                : areaTransforms[index + 1].position;
            OverlapShape3D.ValidateVector(from, "Area start");
            OverlapShape3D.ValidateVector(to, "Area end");
            var size = new Vector2(Mathf.Abs(to.x - from.x), Mathf.Abs(to.y - from.y));
            OverlapShape3D.ValidateVector(size, "Area bounds");
            if (size.x == 0 || size.y == 0)
            {
                return false;
            }
            shape = OverlapShape2D.Box(from * 0.5f + to * 0.5f, size);
            return true;
        }

        /// <summary>自动采样的调度方式，默认手动。赋值会重新计时并使当前通知流程失效。</summary>
        /// <exception cref="ArgumentOutOfRangeException">传入未定义的采样模式。</exception>
        public OverlapSamplingMode SamplingMode
        {
            get => samplingMode;
            set
            {
                OverlapDetectionGeometry.ValidateMode(value);
                samplingMode = value;
                _sampling.Restart();
            }
        }
        /// <summary>每秒自动采样次数，默认 10。赋值后重新计时，每个引擎回调至多采样一次。</summary>
        /// <exception cref="ArgumentOutOfRangeException">频率非有限或不为正，手动模式也会检查。</exception>
        public float Frequency
        {
            get => frequency;
            set
            {
                OverlapDetectionGeometry.ValidateFrequency(value);
                frequency = value;
                _sampling.Restart();
            }
        }
        /// <summary>是否接受采样请求。运行不表示已经执行过查询。</summary>
        public bool IsRunning
        {
            get; private set;
        }
        /// <summary>是否正在采样或分发接触清理通知。在此期间重入 Sample 会跳过并中断旧流程。</summary>
        public bool IsSampling
        {
            get; private set;
        }
        /// <summary>当前已分配的候选数组长度。尚未分配或重配容量后为零。</summary>
        public int BufferCapacity => _buffer == null ? 0 : _buffer.Length;
        /// <summary>扇区检查单个候选碰撞体时允许读取的原生形状数上限。</summary>
        public int MaxShapesPerCollider => maxShapesPerCollider;
        /// <summary>扇区工作区为单个原生形状预留的顶点数上限。</summary>
        public int MaxVerticesPerShape => maxVerticesPerShape;
        /// <summary>扇区几何判断的距离容差，单位为世界单位。</summary>
        public float GeometryTolerance => geometryTolerance;
        /// <summary>最近一次准备采样时的配置错误，无错误时为空字符串。查询阶段的失效原因见 LastQuery。</summary>
        public string ConfigurationError { get; private set; } = string.Empty;
        /// <summary>最近一次采样尝试的计数与状态，包含截断或失效结果。清理时重置，回调后判断本次采样请使用 Sample 返回值。</summary>
        public OverlapQueryResult2D LastQuery
        {
            get; private set;
        }
        /// <summary>最近完整提交的只读接触视图。后续提交或释放会改变内容，需长期保存时自行复制。</summary>
        public ReadOnlyCollection<OverlapContact<Collider2D>> LastComplete => _tracker.View;

        /// <summary>配置每个子项的候选容量和并集的唯一接触容量。丢弃旧缓冲区，保留已提交接触。</summary>
        /// <param name="initialCapacity">下一次分配的初始容量，须大于零。</param>
        /// <param name="maxCapacity">扩容上限，不得小于初始容量。</param>
        /// <param name="growBuffer">是否在可能截断时扩容并重查整个并集，默认关闭。</param>
        /// <exception cref="ArgumentOutOfRangeException">初始容量非正或超过上限。</exception>
        public void ConfigureCapacity(int initialCapacity, int maxCapacity, bool growBuffer = false)
        {
            OverlapDetectionGeometry.ValidateCapacity(initialCapacity, maxCapacity);
            this.initialCapacity = initialCapacity;
            this.maxCapacity = maxCapacity;
            this.growBuffer = growBuffer;
            if (_buffer != null)
            {
                Array.Clear(_buffer, 0, _buffer.Length);
            }
            _buffer = null;
            _sampling.Invalidate();
        }

        /// <summary>更新扇区查询预算并释放旧工作区，下次需要扇区检测时重新分配。</summary>
        /// <param name="maxShapesPerCollider">单个候选碰撞体的最大原生形状数。</param>
        /// <param name="maxVerticesPerShape">单个原生形状的顶点上限，按类型上界检查。</param>
        /// <param name="geometryTolerance">以世界单位计的有限正距离容差。</param>
        /// <exception cref="ArgumentOutOfRangeException">任一参数非正或容差非有限。</exception>
        public void ConfigureGeometryWorkspace(int maxShapesPerCollider = 256, int maxVerticesPerShape = 4096,
            float geometryTolerance = 0.00001f)
        {
            OverlapQueryWorkspace2D.ValidateConfiguration(maxShapesPerCollider, maxVerticesPerShape, geometryTolerance);
            this.maxShapesPerCollider = maxShapesPerCollider;
            this.maxVerticesPerShape = maxVerticesPerShape;
            this.geometryTolerance = geometryTolerance;
            _workspace?.Dispose();
            _workspace = null;
            _hasConfigurationChanged = true;
            _sampling.Invalidate();
        }

        /// <summary>开始接受采样并将计时归零，不立即查询。运行中再次调用会中断旧通知，保留已提交接触。</summary>
        /// <exception cref="InvalidOperationException">检测器未启用或对象未激活。</exception>
        public void StartDetection()
        {
            if (!isActiveAndEnabled)
            {
                throw new InvalidOperationException("Enable the detector before starting detection.");
            }
            IsRunning = true;
            _sampling.Restart();
        }

        /// <summary>停止后续采样，释放扇区工作区并以 Stopped 通知已提交接触退出。</summary>
        /// <remarks>在 UnityEvent 内调用时立即改变运行标记，清理延后到当前批次结束。停止后可用 <see cref="StartDetection"/> 重启。</remarks>
        public void Stop()
        {
            IsRunning = false;
            Release(OverlapExitReason.Stopped);
        }

        private void OnEnable()
        {
            _sceneHandle = gameObject.scene.handle;
            if (runOnEnable)
            {
                StartDetection();
            }
        }

        private void OnDisable()
        {
            IsRunning = false;
            Release(OverlapExitReason.Disabled);
        }

        private void OnDestroy()
        {
            // 停用通常已释放接触。这里只清理剩余部分，避免销毁时重复发送退出。
            try
            {
                IsRunning = false;
                Release(OverlapExitReason.Disabled);
            }
            finally
            {
                if (!_sampling.DeferObserverClear())
                {
                    ClearObservers();
                }
            }
        }

        private void OnValidate()
        {
            _sampling.Invalidate();
            _hasConfigurationChanged = true;
        }

        private void Update()
        {
            if (samplingMode == OverlapSamplingMode.UnscaledUpdate)
            {
                Tick(OverlapSamplingMode.UnscaledUpdate, Time.unscaledDeltaTime);
            }
            else
            {
                Tick(OverlapSamplingMode.Update, Time.deltaTime);
            }
        }

        private void FixedUpdate() => Tick(OverlapSamplingMode.FixedUpdate, Time.fixedDeltaTime);

        private void Tick(OverlapSamplingMode mode, float delta)
        {
            if (IsRunning && samplingMode == mode && _sampling.IsDue(frequency, delta))
            {
                Sample();
            }
        }

        /// <summary>立即采样并返回独立结果。任何子项可能截断或失效时，不用本轮结果判断退出。</summary>
        /// <returns>本轮的查询诊断和提交状态。未运行、停用、重入或迁场清理被打断时为 Skipped，空区域也可完整提交。</returns>
        /// <remarks>回调中再次调用会中断外层通知。回调异常向调用方传播，已发出的通知不会重放。</remarks>
        public OverlapSampleResult<OverlapQueryResult2D> Sample()
        {
            if (IsSampling)
            {
                _sampling.Invalidate();
                return default;
            }
            if (!IsRunning || !isActiveAndEnabled)
            {
                return default;
            }
            IsSampling = true;
            try
            {
                if (_sceneHandle != gameObject.scene.handle)
                {
                    _sceneHandle = gameObject.scene.handle;
                    bool uninterrupted = Release(OverlapExitReason.SceneChanged);
                    // 先结清旧快照。退出回调若改变代次或再次迁场，本轮不能继续提交。
                    _tracker.End();
                    if (!uninterrupted || !IsRunning || !isActiveAndEnabled || _sceneHandle != gameObject.scene.handle)
                    {
                        return default;
                    }
                }
                if (!Prepare())
                {
                    return new OverlapSampleResult<OverlapQueryResult2D>(OverlapSampleStatus.NotCommitted,
                        hasQuery: false, query: LastQuery);
                }
                long generation = _sampling.Generation;
                var filter = Filter;
                var scene = gameObject.scene.GetPhysicsScene2D();
                Vector2 reference = transform.position;
                // 每个子项和最终并集都必须完整。扩容后从第一个形状重查，不能把不同尝试的部分结果拼成一次观测。
                while (true)
                {
                    _tracker.Begin();
                    bool complete = true;
                    int rawCount = 0;
                    for (int i = 0; i < _worldShapeCount; i++)
                    {
                        var query = OverlapQuery2D.Query(scene, _worldShapes[i], filter, _buffer, _workspace);
                        rawCount = rawCount > int.MaxValue - query.RawCount ? int.MaxValue : rawCount + query.RawCount;
                        if (query.Status == OverlapQueryStatus.Invalidated)
                        {
                            LastQuery = new OverlapQueryResult2D(0, rawCount, OverlapQueryStatus.Invalidated,
                                query.InvalidationReason);
                            return new OverlapSampleResult<OverlapQueryResult2D>(OverlapSampleStatus.NotCommitted,
                                hasQuery: true, query: LastQuery);
                        }
                        complete &= query.Status == OverlapQueryStatus.Complete;
                        for (int j = 0; j < query.Count; j++)
                        {
                            var collider = _buffer[j];
                            var body = collider.attachedRigidbody;
                            UnityEngine.Object target = filter.GroupByRigidbody && body
                                ? (UnityEngine.Object)body
                                : collider;
                            int identity = target.GetInstanceID();
                            var contact = new OverlapContact<Collider2D>(collider, target, identity,
                                collider.GetInstanceID(), collider.ClosestPoint(reference));
                            complete &= _tracker.Add(identity, contact, _buffer.Length);
                        }
                    }
                    LastQuery = new OverlapQueryResult2D(_tracker.Pending.Count, rawCount,
                        complete ? OverlapQueryStatus.Complete : OverlapQueryStatus.MayBeTruncated);
                    if (complete)
                    {
                        break;
                    }
                    if (!growBuffer || _buffer.Length == maxCapacity)
                    {
                        return new OverlapSampleResult<OverlapQueryResult2D>(OverlapSampleStatus.NotCommitted,
                            hasQuery: true, query: LastQuery);
                    }
                    int size = _buffer.Length <= maxCapacity / 2 ? _buffer.Length * 2 : maxCapacity;
                    Array.Clear(_buffer, 0, _buffer.Length);
                    _buffer = new Collider2D[size];
                }

                bool serializedFilterChanged = _hasConfigurationChanged && _hasCommittedFilter &&
                    !filter.Equals(_committedFilter);
                var reason = OverlapExitReason.Separated;
                if (_hasFilterChanged || serializedFilterChanged)
                {
                    reason = OverlapExitReason.FilterChanged;
                }
                else if (_hasConfigurationChanged)
                {
                    reason = OverlapExitReason.Reconfigured;
                }

                _committedFilter = filter;
                _hasCommittedFilter = true;
                _hasFilterChanged = _hasConfigurationChanged = false;
                // 回调中的 Stop 可能清空 LastQuery。先保存本轮结果，再提交完整接触供退出、进入和停留通知读取。
                var querySnapshot = LastQuery;
                bool hasQuery = _worldShapeCount > 0;
                _tracker.Commit();
                DispatchExits(_tracker.Exits, reason, generation, inspectTarget: true);
                Dispatch(_tracker.Enters, enteredEvent, _enterObservers.Snapshot, generation);
                Dispatch(_tracker.Stays, stayedEvent, _stayObservers.Snapshot, generation);
                var status = _sampling.Generation == generation
                    ? OverlapSampleStatus.Completed : OverlapSampleStatus.Interrupted;
                return new OverlapSampleResult<OverlapQueryResult2D>(status, hasQuery, querySnapshot);
            }
            finally
            {
                if (_buffer != null)
                {
                    Array.Clear(_buffer, 0, _buffer.Length);
                }
                _tracker.End();
                IsSampling = false;
            }
        }

        private bool Prepare()
        {
            ConfigurationError = string.Empty;
            try
            {
                OverlapDetectionGeometry.ValidateFrequency(frequency);
                OverlapDetectionGeometry.ValidateMode(samplingMode);
                OverlapDetectionGeometry.ValidateCapacity(initialCapacity, maxCapacity);
                Filter.Validate();
                OverlapQueryWorkspace2D.ValidateConfiguration(maxShapesPerCollider, maxVerticesPerShape, geometryTolerance);
                int count = InputShapeCount;
                ValidateAreaNodes();
                if (_worldShapes.Length < count)
                {
                    _worldShapes = new OverlapShape2D[count];
                }
                bool needsWorkspace = false;
                _worldShapeCount = 0;
                for (int i = 0; i < count; i++)
                {
                    if (TryGetWorldShape(i, out var shape))
                    {
                        _worldShapes[_worldShapeCount++] = shape;
                        needsWorkspace |= shape.Kind == OverlapShapeKind2D.Sector;
                    }
                }
                if (!needsWorkspace || _workspace != null && (_workspace.MaxShapesPerCollider != maxShapesPerCollider ||
                    _workspace.MaxVerticesPerShape != maxVerticesPerShape || _workspace.GeometryTolerance != geometryTolerance))
                {
                    _workspace?.Dispose();
                    _workspace = null;
                }
                if (needsWorkspace && _workspace == null)
                {
                    _workspace = new OverlapQueryWorkspace2D(maxShapesPerCollider, maxVerticesPerShape, geometryTolerance);
                }
            }
            catch (ArgumentException error)
            {
                ConfigurationError = error.Message;
            }
            catch (InvalidOperationException error)
            {
                ConfigurationError = error.Message;
            }
            if (ConfigurationError.Length != 0)
            {
                LastQuery = new OverlapQueryResult2D(0, 0, OverlapQueryStatus.Invalidated,
                    OverlapQueryInvalidationReason.InvalidGeometry);
                return false;
            }
            if (_buffer == null || _buffer.Length > maxCapacity || _buffer.Length < initialCapacity)
            {
                _buffer = new Collider2D[initialCapacity];
            }
            return true;
        }

        private void Dispatch(List<OverlapContact<Collider2D>> contacts,
            UnityEvent<OverlapContact<Collider2D>> serialized, Delegate[] observers, long generation)
        {
            for (int i = 0; i < contacts.Count && generation == _sampling.Generation; i++)
            {
                var contact = contacts[i];
                _sampling.BeginNotification();
                try
                {
                    serialized.Invoke(contact);
                }
                finally
                {
                    EndSerializedNotification();
                }
                for (int j = 0; j < observers.Length && generation == _sampling.Generation; j++)
                {
                    ((Action<OverlapContact<Collider2D>>)observers[j])(contact);
                }
            }
        }

        private void DispatchExits(List<OverlapContact<Collider2D>> contacts, OverlapExitReason reason,
            long generation, bool inspectTarget)
        {
            var observers = _exitObservers.Snapshot;
            for (int i = 0; i < contacts.Count && generation == _sampling.Generation; i++)
            {
                var contact = contacts[i];
                var actual = reason;
                if (inspectTarget)
                {
                    if (!contact.Target)
                    {
                        actual = OverlapExitReason.TargetDestroyed;
                    }
                    else if (contact.Target is Collider2D collider && (!collider.enabled || !collider.gameObject.activeInHierarchy) ||
                        contact.Target is Rigidbody2D body && (!body.simulated || !body.gameObject.activeInHierarchy))
                    {
                        actual = OverlapExitReason.TargetDisabled;
                    }
                }
                _sampling.BeginNotification();
                try
                {
                    exitedEvent.Invoke(contact, actual);
                }
                finally
                {
                    EndSerializedNotification();
                }
                for (int j = 0; j < observers.Length && generation == _sampling.Generation; j++)
                {
                    ((Action<OverlapContact<Collider2D>, OverlapExitReason>)observers[j])(contact, actual);
                }
            }
        }

        private void EndSerializedNotification()
        {
            var pending = _sampling.EndNotification();
            try
            {
                if (pending.Reason.HasValue)
                {
                    Release(pending.Reason.Value);
                }
            }
            finally
            {
                if (pending.ClearObservers)
                {
                    ClearObservers();
                }
            }
        }

        private void ClearObservers()
        {
            _enterObservers = default;
            _stayObservers = default;
            _exitObservers = default;
        }

        // 迁场时只允许本次释放自身改变代次，回调中的额外失效须由外层 Sample 观察到。
        private bool Release(OverlapExitReason reason)
        {
            if (!_sampling.TryBeginRelease(reason, out long generation))
            {
                return false;
            }
            _workspace?.Dispose();
            _workspace = null;
            _committedFilter = default;
            _hasCommittedFilter = false;
            LastQuery = new OverlapQueryResult2D(0, 0, OverlapQueryStatus.Invalidated);
            if (_tracker.View.Count == 0)
            {
                return generation == _sampling.Generation;
            }
            bool wasSampling = IsSampling;
            IsSampling = true;
            _tracker.Release(_released);
            try
            {
                DispatchExits(_released, reason, generation, inspectTarget: false);
            }
            finally
            {
                _released.Clear();
                if (_buffer != null)
                {
                    Array.Clear(_buffer, 0, _buffer.Length);
                }
                if (!wasSampling)
                {
                    _tracker.End();
                }
                IsSampling = wasSampling;
            }
            return generation == _sampling.Generation;
        }
    }
}
