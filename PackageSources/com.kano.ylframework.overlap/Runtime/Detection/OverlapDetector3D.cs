using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;

namespace YLFramework.Overlap
{
    /// <summary>在主线程检测所属三维物理场景中的局部形状并集，只有完整结果才会更新接触。</summary>
    /// <remarks>默认随启用启动，手动模式需调用 <see cref="Sample"/>。扇区和圆锥在播放模式按需创建私有物理场景。
    /// <para>先提交完整集合，再依次通知退出、进入和停留。每个接触先执行 UnityEvent，再调用 C# 观察者。
    /// 停止、重配或嵌套采样会使原流程后续通知失效，已经开始的 UnityEvent 批次不因这些操作拆分。</para>
    /// <para>监听者抛错会中断通知并向外传播，已提交的结果不回滚。停止观察时应解除自己的 C# 订阅和运行时 UnityEvent 监听。</para></remarks>
    [DisallowMultipleComponent]
    public sealed class OverlapDetector3D : MonoBehaviour
    {
        [SerializeField] private OverlapComposite3D composite = new OverlapComposite3D();
        [SerializeField] private OverlapSamplingMode samplingMode;
        [SerializeField] private float frequency = 10;
        [SerializeField] private int initialCapacity = 32;
        [SerializeField] private int maxCapacity = 256;
        [SerializeField] private bool growBuffer;
        [SerializeField] private bool runOnEnable = true;
        [SerializeField] private UnityEvent<OverlapContact<Collider>> enteredEvent = new UnityEvent<OverlapContact<Collider>>();
        [SerializeField] private UnityEvent<OverlapContact<Collider>> stayedEvent = new UnityEvent<OverlapContact<Collider>>();
        [SerializeField] private UnityEvent<OverlapContact<Collider>, OverlapExitReason> exitedEvent = new UnityEvent<OverlapContact<Collider>, OverlapExitReason>();
        [SerializeField] private LayerMask layerMask = ~0;
        [SerializeField] private QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.Ignore;
        [SerializeField] private Collider ignoredCollider;
        [SerializeField] private Transform ignoredRoot;
        [SerializeField] private bool groupByRigidbody;
        [SerializeField] private bool sortByDistance;
        [SerializeField] private float requestedBoundaryError = 0.01f;
        [SerializeField] private int maxSegments = 128;
        [SerializeField] private int maxParts = 128;
        [SerializeField] private int maxHierarchyDepth = 64;
        private OverlapQueryWorkspace3D _workspace;
        private Collider[] _buffer;
        private OverlapShape3D[] _worldShapes = Array.Empty<OverlapShape3D>();
        private readonly OverlapContactTracker<OverlapContact<Collider>> _tracker = new OverlapContactTracker<OverlapContact<Collider>>();
        private readonly List<OverlapContact<Collider>> _released = new List<OverlapContact<Collider>>();
        private OverlapFilter3D _committedFilter;
        private bool _hasCommittedFilter;
        private OverlapSamplingState _sampling;
        private int _sceneHandle;
        private bool _hasFilterChanged;
        private bool _hasConfigurationChanged;
        private OverlapObservers<Action<OverlapContact<Collider>>> _enterObservers;
        private OverlapObservers<Action<OverlapContact<Collider>>> _stayObservers;
        private OverlapObservers<Action<OverlapContact<Collider>, OverlapExitReason>> _exitObservers;

        /// <summary>完整提交后通知新增目标及其代表接触。新目标在本轮不会再触发 Stayed。</summary>
        public event Action<OverlapContact<Collider>> Entered
        {
            add => _enterObservers.Add(value);
            remove => _enterObservers.Remove(value);
        }

        /// <summary>进入通知结束后，为上次和本次均存在的目标通知更新后的接触。</summary>
        public event Action<OverlapContact<Collider>> Stayed
        {
            add => _stayObservers.Add(value);
            remove => _stayObservers.Remove(value);
        }

        /// <summary>接触消失或检测器清理接触时，通知上次提交的接触与退出原因。已销毁目标仍可通过缓存的实例 ID 辨认。</summary>
        public event Action<OverlapContact<Collider>, OverlapExitReason> Exited
        {
            add => _exitObservers.Add(value);
            remove => _exitObservers.Remove(value);
        }

        /// <summary>进入接触的序列化事件，先于 <see cref="Entered"/> 调用，可在 Inspector 绑定。</summary>
        public UnityEvent<OverlapContact<Collider>> EnteredEvent => enteredEvent;
        /// <summary>停留接触的序列化事件，先于 <see cref="Stayed"/> 调用。</summary>
        public UnityEvent<OverlapContact<Collider>> StayedEvent => stayedEvent;
        /// <summary>退出接触的序列化事件，先于 <see cref="Exited"/> 传递上次接触及退出原因。</summary>
        public UnityEvent<OverlapContact<Collider>, OverlapExitReason> ExitedEvent => exitedEvent;

        /// <summary>下次采样转换到世界空间的局部形状并集。赋值中断旧通知，保留已提交接触。</summary>
        /// <exception cref="ArgumentNullException">赋值为 null。</exception>
        public OverlapComposite3D Composite
        {
            get => composite;
            set
            {
                composite = value ?? throw new ArgumentNullException(nameof(value));
                _hasConfigurationChanged = true;
                _sampling.Invalidate();
            }
        }
        /// <summary>下次采样的层、Trigger 和分组等规则。赋值中断旧通知，保留已提交接触。</summary>
        /// <exception cref="ArgumentOutOfRangeException">读取时序列化的触发器策略既非 Ignore 也非 Collide。</exception>
        public OverlapFilter3D Filter
        {
            get => new OverlapFilter3D(layerMask, triggerInteraction, ignoredCollider, ignoredRoot, groupByRigidbody, sortByDistance);
            set
            {
                layerMask = value.LayerMask;
                triggerInteraction = value.TriggerInteraction;
                ignoredCollider = value.IgnoredCollider;
                ignoredRoot = value.IgnoredRoot;
                groupByRigidbody = value.GroupByRigidbody;
                sortByDistance = value.SortByDistance;
                _hasFilterChanged = true;
                _sampling.Invalidate();
            }
        }
        /// <inheritdoc cref="OverlapDetector2D.SamplingMode"/>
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
        /// <inheritdoc cref="OverlapDetector2D.Frequency"/>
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
        /// <inheritdoc cref="OverlapDetector2D.IsRunning"/>
        public bool IsRunning
        {
            get; private set;
        }
        /// <inheritdoc cref="OverlapDetector2D.IsSampling"/>
        public bool IsSampling
        {
            get; private set;
        }
        /// <inheritdoc cref="OverlapDetector2D.BufferCapacity"/>
        public int BufferCapacity => _buffer == null ? 0 : _buffer.Length;
        /// <summary>曲面细分时请求的边界误差上限，单位为世界单位。</summary>
        public float RequestedBoundaryError => requestedBoundaryError;
        /// <summary>单个扇区或圆锥可用的角度分段上限。</summary>
        public int MaxSegments => maxSegments;
        /// <summary>工作区内所有缓存曲面可保留的凸部件总数上限。</summary>
        public int MaxParts => maxParts;
        /// <summary>曲面查询可复制的目标变换层数上限，包括碰撞体自身。</summary>
        public int MaxHierarchyDepth => maxHierarchyDepth;
        /// <summary>是否持有曲面查询工作区。仅检测球、盒和胶囊时无需创建。</summary>
        public bool HasGeometryWorkspace => _workspace != null;
        /// <summary>当前工作区所选曲面的凸部件数，不是并集总数。没有工作区时为零。</summary>
        public int GeometryPartCount => _workspace?.PartCount ?? 0;
        /// <summary>当前工作区累计的烘焙尝试次数，释放后归零。</summary>
        public int GeometryCookCount => _workspace?.CookCount ?? 0;
        /// <summary>当前所选曲面的细分误差估计，单位为世界单位。尚未生成或工作区已释放时为零。</summary>
        public float GeneratedBoundaryError => _workspace?.GeneratedBoundaryError ?? 0;
        internal OverlapQueryWorkspace3D GeometryWorkspace => _workspace;
        /// <inheritdoc cref="OverlapDetector2D.ConfigurationError"/>
        public string ConfigurationError { get; private set; } = string.Empty;
        /// <summary>最近一次采样尝试的计数与状态。清理会重置此值，需要保留本轮诊断时请读取 Sample 返回值。</summary>
        public OverlapQueryResult3D LastQuery
        {
            get; private set;
        }
        /// <summary>最近完整提交的只读接触视图。不会暴露本轮部分结果，需长期保存时自行复制。</summary>
        public ReadOnlyCollection<OverlapContact<Collider>> LastComplete => _tracker.View;

        /// <inheritdoc cref="OverlapDetector2D.ConfigureCapacity"/>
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

        /// <inheritdoc cref="OverlapDetector2D.StartDetection"/>
        public void StartDetection()
        {
            if (!isActiveAndEnabled)
            {
                throw new InvalidOperationException("Enable the detector before starting detection.");
            }
            IsRunning = true;
            _sampling.Restart();
        }

        /// <summary>更新曲面精度和预算，发起旧工作区的异步卸载，下次需要时重建。</summary>
        /// <param name="requestedBoundaryError">有限正数，表示以世界单位计的细分误差上限。</param>
        /// <param name="maxSegments">每个扇区或圆锥的最大分段数。</param>
        /// <param name="maxParts">缓存凸部件总数上限，多个曲面共用。</param>
        /// <param name="maxHierarchyDepth">允许复制的目标层级深度，含碰撞体自身。</param>
        /// <exception cref="ArgumentOutOfRangeException">误差非有限或任一参数非正。</exception>
        public void ConfigureGeometryWorkspace(float requestedBoundaryError = 0.01f, int maxSegments = 128,
            int maxParts = 128, int maxHierarchyDepth = 64)
        {
            OverlapQueryWorkspace3D.ValidateConfiguration(requestedBoundaryError, maxSegments, maxParts, maxHierarchyDepth);
            this.requestedBoundaryError = requestedBoundaryError;
            this.maxSegments = maxSegments;
            this.maxParts = maxParts;
            this.maxHierarchyDepth = maxHierarchyDepth;
            _workspace?.Dispose();
            _workspace = null;
            _hasConfigurationChanged = true;
            _sampling.Invalidate();
        }

        /// <summary>停止后续采样，以 Stopped 通知已提交接触退出，并发起自有曲面场景的异步卸载。</summary>
        /// <remarks>在 UnityEvent 中调用时立即改变运行标记，释放延后到当前批次结束。停止后可用 <see cref="StartDetection"/> 重启。</remarks>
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

        /// <summary>立即采样并返回本轮独立结果。截断或失效不会将未见目标当作已离开。</summary>
        /// <returns>查询诊断及提交状态。停用、未启动、重入或迁场清理被打断时返回 Skipped。空并集可完整提交。</returns>
        /// <remarks>检测器所属 Unity 场景改变时先清理旧接触。回调内再次采样会中断外层通知。回调异常向调用方传播。</remarks>
        public OverlapSampleResult<OverlapQueryResult3D> Sample()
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
                long generation = _sampling.Generation;
                if (!Prepare())
                {
                    return new OverlapSampleResult<OverlapQueryResult3D>(OverlapSampleStatus.NotCommitted,
                        hasQuery: false, query: LastQuery);
                }
                // 准备曲面时可能创建私有场景。若此时的回调已改变检测状态，释放刚取得的工作区，不向旧流程交付。
                if (generation != _sampling.Generation || !IsRunning || !isActiveAndEnabled)
                {
                    _workspace?.Dispose();
                    _workspace = null;
                    LastQuery = new OverlapQueryResult3D(0, 0, OverlapQueryStatus.Invalidated);
                    return new OverlapSampleResult<OverlapQueryResult3D>(OverlapSampleStatus.NotCommitted,
                        hasQuery: false, query: LastQuery);
                }
                var filter = Filter;
                var scene = gameObject.scene.GetPhysicsScene();
                Vector3 reference = transform.position;
                // 原生结果恰好填满时也无法断定是否完整，合并多个子形状后还可能超出并集容量。
                // 只有允许扩容且未达上限时才从第一个子形状重查，避免把漏掉的目标误报为离开。
                while (true)
                {
                    _tracker.Begin();
                    bool complete = true;
                    int rawCount = 0;
                    for (int i = 0; i < composite.Count; i++)
                    {
                        var query = OverlapQuery3D.Query(scene, _worldShapes[i], filter, _buffer, _workspace);
                        rawCount = rawCount > int.MaxValue - query.RawCount ? int.MaxValue : rawCount + query.RawCount;
                        if (query.Status == OverlapQueryStatus.Invalidated)
                        {
                            LastQuery = new OverlapQueryResult3D(0, rawCount, OverlapQueryStatus.Invalidated, query.InvalidationReason);
                            return new OverlapSampleResult<OverlapQueryResult3D>(OverlapSampleStatus.NotCommitted,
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
                            // 原生重叠查询能命中非凸网格等不支持 ClosestPoint 的目标，仍保留命中并记录包围盒上的近似点。
                            var point = collider is BoxCollider or SphereCollider or CapsuleCollider
                                or MeshCollider { convex: true }
                                ? collider.ClosestPoint(reference)
                                : collider.bounds.ClosestPoint(reference);
                            var contact = new OverlapContact<Collider>(collider, target, identity,
                                collider.GetInstanceID(), point);
                            complete &= _tracker.Add(identity, contact, _buffer.Length);
                        }
                    }
                    LastQuery = new OverlapQueryResult3D(_tracker.Pending.Count, rawCount,
                        complete ? OverlapQueryStatus.Complete : OverlapQueryStatus.MayBeTruncated);
                    if (complete)
                    {
                        break;
                    }
                    if (!growBuffer || _buffer.Length == maxCapacity)
                    {
                        return new OverlapSampleResult<OverlapQueryResult3D>(OverlapSampleStatus.NotCommitted,
                            hasQuery: true, query: LastQuery);
                    }
                    int size = _buffer.Length <= maxCapacity / 2 ? _buffer.Length * 2 : maxCapacity;
                    Array.Clear(_buffer, 0, _buffer.Length);
                    _buffer = new Collider[size];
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
                // 在本轮完整接触提交后才通知。即使回调中的 Stop 清空 LastQuery，返回值仍要保留本轮诊断。
                var querySnapshot = LastQuery;
                bool hasQuery = composite.Count > 0;
                _tracker.Commit();
                DispatchExits(_tracker.Exits, reason, generation, inspectTarget: true);
                Dispatch(_tracker.Enters, enteredEvent, _enterObservers.Snapshot, generation);
                Dispatch(_tracker.Stays, stayedEvent, _stayObservers.Snapshot, generation);
                var status = _sampling.Generation == generation
                    ? OverlapSampleStatus.Completed : OverlapSampleStatus.Interrupted;
                return new OverlapSampleResult<OverlapQueryResult3D>(status, hasQuery, querySnapshot);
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
                OverlapQueryWorkspace3D.ValidateConfiguration(requestedBoundaryError, maxSegments, maxParts, maxHierarchyDepth);
                _ = Filter;
                if (composite == null)
                {
                    throw new InvalidOperationException("Composite cannot be null.");
                }
                int count = composite.Count;
                if (_worldShapes.Length < count)
                {
                    _worldShapes = new OverlapShape3D[count];
                }
                var matrix = transform.localToWorldMatrix;
                bool needsWorkspace = false;
                for (int i = 0; i < count; i++)
                {
                    _worldShapes[i] = composite.ToWorld(i, matrix);
                    needsWorkspace |= _worldShapes[i].NeedsWorkspace;
                }
                if (needsWorkspace && !Application.isPlaying)
                {
                    _workspace?.Dispose();
                    _workspace = null;
                    ConfigurationError = "RequiresPlayMode: curved 3D sampling does not create Edit-mode physics scenes.";
                    LastQuery = new OverlapQueryResult3D(0, 0, OverlapQueryStatus.Invalidated, OverlapQueryInvalidationReason.RequiresPlayMode);
                    return false;
                }
                if (!needsWorkspace || _workspace != null && (_workspace.RequestedBoundaryError != requestedBoundaryError ||
                    _workspace.MaxSegments != maxSegments || _workspace.MaxParts != maxParts || _workspace.MaxHierarchyDepth != maxHierarchyDepth))
                {
                    _workspace?.Dispose();
                    _workspace = null;
                }
                if (needsWorkspace && _workspace == null)
                {
                    _workspace = new OverlapQueryWorkspace3D(requestedBoundaryError, maxSegments, maxParts, maxHierarchyDepth);
                }
                _workspace?.RetainComposite(_worldShapes, count);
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
                LastQuery = new OverlapQueryResult3D(0, 0, OverlapQueryStatus.Invalidated,
                    OverlapQueryInvalidationReason.InvalidGeometry);
                return false;
            }
            if (_buffer == null || _buffer.Length > maxCapacity || _buffer.Length < initialCapacity)
            {
                _buffer = new Collider[initialCapacity];
            }
            return true;
        }

        private void Dispatch(List<OverlapContact<Collider>> contacts,
            UnityEvent<OverlapContact<Collider>> serialized, Delegate[] observers, long generation)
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
                    ((Action<OverlapContact<Collider>>)observers[j])(contact);
                }
            }
        }

        private void DispatchExits(List<OverlapContact<Collider>> contacts, OverlapExitReason reason,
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
                    else if (contact.Target is Collider collider && (!collider.enabled || !collider.gameObject.activeInHierarchy) ||
                        contact.Target is Rigidbody body && !body.gameObject.activeInHierarchy)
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
                    ((Action<OverlapContact<Collider>, OverlapExitReason>)observers[j])(contact, actual);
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
            LastQuery = new OverlapQueryResult3D(0, 0, OverlapQueryStatus.Invalidated);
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
