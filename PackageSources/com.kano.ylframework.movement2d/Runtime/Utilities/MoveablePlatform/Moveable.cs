using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace YLFramework.Platform2D
{


    /// <summary>在固定更新中沿世界坐标折线路径移动对象。</summary>
    /// <remarks>
    /// 默认在 Awake 启动。路径初始化时复制运行快照，直接修改公开集合或节点 Transform 不会同步当前快照。
    /// UnscaledTime 只改变固定步长的取值。停用保留进度，复用对象前如需重置请调用 <see cref="Stop"/>。
    /// <para>各事件同步执行，回调抛错会中断当前调用，已提交的状态不回滚。运行时监听由订阅方解除。</para>
    /// <para>调用 AddPosition、RemovePosition 或 ClearPosition 会立即按当前来源重建，失败时记录错误并取消运行，不触发停止通知。需要先验证再换路时使用 SetPath。</para>
    /// </remarks>
    public class Moveable : MonoBehaviour
    {
        #region 字段

        [SerializeField]
        [Tooltip("移动速度")]
        private float speed = 4;

        [SerializeField]
        [Tooltip("更新模式,Normal:普通模式 UnscaledTime:忽略时间缩放")]
        private UpdateMode updateMode = UpdateMode.Normal;

        [SerializeField]
        [Tooltip("移动类型")]
        private MoveType moveType;

        [SerializeField]
        [Tooltip("路径类型,Positions:使用坐标点作为路径 Transforms:使用transform作为路径")]
        private PositionType positionType;

        [SerializeField]
        private List<Transform> transforms = new List<Transform>();
        [SerializeField]
        private List<Vector3> positions = new List<Vector3>();

        private MoveablePath _path = new MoveablePath();
        private readonly List<Vector3> _pathPoints = new List<Vector3>();
        private bool _hasStarted;
        private int _pathVersion;

        private float _elapsedMoveSeconds;

        [SerializeField]
        [Tooltip("延迟时间")]
        private float delay = 0;
        private float _elapsedDelaySeconds = 0;

        [SerializeField]
        [Tooltip("是否自动运行?")]
        private bool runOnAwake = true;

        private bool _isRunning = false;

        #endregion

        #region 属性

        /// <summary>沿路径移动的速度，单位为世界单位/秒，须为有限正值。移动时发现非法速度会停止。</summary>
        /// <remarks>进度根据已累计时间和当前速度计算。中途改速可能使目标位置跳变。</remarks>
        public float Speed
        {
            get
            {
                return speed;
            }
            set
            {
                speed = value;
            }
        }

        /// <summary>当前采用的往返、循环或单次进度模式。</summary>
        public MoveType MoveType
        {
            get
            {
                return moveType;
            }
            set
            {
                moveType = value;
            }
        }

        /// <summary>直接可写的 Transform 路径源，初始化时读取节点的世界位置。</summary>
        public List<Transform> Transforms => transforms;
        /// <summary>直接可写的世界坐标路径源，不是当前运行快照的只读副本。</summary>
        public List<Vector3> Positions => positions;

        /// <summary>下一次路径初始化采用的节点来源，修改后不自动重建运行快照。</summary>
        public PositionType PositionType
        {
            get => positionType;
            set => positionType = value;
        }
        /// <summary>固定更新中累计移动和延迟时间时使用的时间步来源。</summary>
        public UpdateMode UpdateMode
        {
            get => updateMode;
            set => updateMode = value;
        }

        /// <summary>移动前的等待秒数，须为有限非负值。暂停期间不累计，达到延迟后的下一个固定更新才推进路径。</summary>
        public float Delay
        {
            get
            {
                return delay;
            }
            set
            {
                delay = value;
            }
        }

        /// <summary>是否处于运行状态，包含启动延迟期间；暂停或停止时为 false。</summary>
        public bool IsRunning => _isRunning;

        /// <summary>运行或暂停时返回快照总长度，未启动时按配置节点估算。</summary>
        /// <remarks>以世界单位计。未启动且节点缺失或坐标无效时返回零，距离累加溢出时可能为正无穷。读取不会替换运行快照。</remarks>
        public float Distance
        {
            get
            {
                if (_hasStarted)
                {
                    return _path.Distance;
                }
                if (!TryGetPathPoints(out _))
                {
                    return 0;
                }

                float distance = 0;
                for (int i = 1; i < _pathPoints.Count; i++)
                {
                    distance += Vector3.Distance(_pathPoints[i - 1], _pathPoints[i]);
                }

                return distance;
            }
        }

        /// <summary>用 <see cref="Distance"/> 和当前速度估算单程秒数，不含启动延迟。速度无效时返回零。</summary>
        public float Time => speed > 0 && !float.IsInfinity(speed) ? Distance / speed : 0;


        #endregion

        #region 事件

        /// <summary>Run 或 SetPath 成功启动后同步通知。此时计时已归零，尚未提交首个目标位置。</summary>
        [Header("开始移动时触发")]
        [Tooltip("开始移动时触发")]
        public UnityEvent onStartRun;

        /// <summary>提交位置前通知目标世界坐标。回调中停止、换路或停用组件都会阻止本轮提交。</summary>
        /// <remarks>通知时已累计本步时间。即使回调内立即重新启用组件，本次目标仍会被丢弃。</remarks>
        [Header("移动时触发")]
        [Tooltip("移动时触发")]
        public Vector3UnityEvent onMove;

        /// <summary>已启动的移动切换暂停状态后触发，参数为是否暂停。</summary>
        [Header("暂停时或取消暂停时触发")]
        [Tooltip("暂停时或取消暂停时触发")]
        public BoolUnityEvent onPause;

        /// <summary>Stop 清除运行状态与计时后触发，包括单次路径完成或运行速度失效导致的停止。</summary>
        [Header("结束移动时触发")]
        [Tooltip("结束移动时触发")]
        public UnityEvent onStop;

        #endregion

        #region 生命周期

        /// <summary>默认在 Awake 启动路径。重写时应先准备路径及依赖，再调用基类以保留自动启动。</summary>
        protected virtual void Awake()
        {
            if (runOnAwake)
            {
                Run();
            }
        }

        /// <summary>按选定的固定步长累计延迟或推进移动。重写时每个物理步调用一次基类以保留路径驱动。</summary>
        protected virtual void FixedUpdate()
        {
            if (!_isRunning)
            {
                return;
            }

            if (_elapsedDelaySeconds >= delay)
            {
                Move();
            }
            else
            {
                switch (updateMode)
                {
                    case UpdateMode.Normal:
                        _elapsedDelaySeconds += UnityEngine.Time.fixedDeltaTime;
                        break;
                    case UpdateMode.UnscaledTime:
                        _elapsedDelaySeconds += UnityEngine.Time.fixedUnscaledDeltaTime;
                        break;
                }
            }
        }

        /// <summary>让停用前的移动回调失效，不重置路径进度、延迟或暂停状态。派生类重写时应调用基类实现。</summary>
        protected virtual void OnDisable()
        {
            _pathVersion++;
        }

        #endregion

        #region 方法

        /// <summary>检查速度、延迟及所选路径源，填充待构建节点但不替换运行快照。</summary>
        /// <param name="error">失败原因，节点问题包含索引；成功时为 null。</param>
        /// <returns>速度、延迟和节点是否通过此处校验；路径总长度溢出由构建阶段继续检查。</returns>
        public bool ValidatePath(out string error) =>
            ValidateTiming(out error) && TryGetPathPoints(out error);

        private bool ValidateTiming(out string error)
        {
            if (speed <= 0 || float.IsNaN(speed) || float.IsInfinity(speed))
            {
                error = "Speed must be finite and greater than zero.";
                return false;
            }
            if (delay < 0 || float.IsNaN(delay) || float.IsInfinity(delay))
            {
                error = "Delay must be finite and non-negative.";
                return false;
            }
            error = null;
            return true;
        }

        /// <summary>清空临时节点列表，从当前路径源读取并验证世界坐标。</summary>
        /// <param name="error">失败原因；成功时为 null。</param>
        private bool TryGetPathPoints(out string error)
        {
            _pathPoints.Clear();
            int count = positionType == PositionType.Positions ? positions?.Count ?? 0 : transforms?.Count ?? 0;
            if (count == 0)
            {
                error = "Path has no nodes (index 0).";
                return false;
            }
            for (int i = 0; i < count; i++)
            {
                if (positionType == PositionType.Transforms && !transforms[i])
                {
                    error = $"Missing Transform at path node {i}.";
                    return false;
                }
                var point = positionType == PositionType.Positions ? positions[i] : transforms[i].position;
                if (!MoveablePath.IsFinite(point))
                {
                    error = $"Path node {i} contains NaN/Infinity.";
                    return false;
                }
                _pathPoints.Add(point);
            }
            error = null;
            return true;
        }

        /// <summary>使旧路径流程失效并重建运行快照，失败时取消运行状态并记录诊断。</summary>
        private bool TryRebuildPath()
        {
            _pathVersion++;
            if (ValidatePath(out string error) && _path.TryBuild(_pathPoints, out error))
            {
                return true;
            }

            _isRunning = _hasStarted = false;
            Debug.LogError($"{GetType().Name} on '{name}': {error}", this);
            return false;
        }


        /// <summary>按固定步长计算目标并通知监听者，确认状态仍有效后提交位置和处理路径结束。</summary>
        private void Move()
        {
            if (speed <= 0 || float.IsNaN(speed) || float.IsInfinity(speed))
            {
                Stop();
                return;
            }

            switch (updateMode)
            {
                case UpdateMode.Normal:
                    _elapsedMoveSeconds += UnityEngine.Time.fixedDeltaTime;
                    break;
                case UpdateMode.UnscaledTime:
                    _elapsedMoveSeconds += UnityEngine.Time.fixedUnscaledDeltaTime;
                    break;
            }

            // 用累计时间换算整条路径的进度，再按各段长度插值。改变速度会同时改变此前累计时间对应的路程。
            float progress = MoveablePath.Progress(_elapsedMoveSeconds, _path.Distance / speed, moveType);
            Vector3 target = _path.Evaluate(progress);
            int version = _pathVersion;
            onMove?.Invoke(target);
            // 监听者可能销毁、停用、停止或重建路径，不能继续提交旧版本的目标。
            if (!this || !isActiveAndEnabled || !_isRunning || version != _pathVersion)
            {
                return;
            }

            Move(target);
            if ((moveType == MoveType.Once && progress >= 1) || _path.Distance == 0)
            {
                Stop();
            }
        }

        /// <summary>在 onMove 通知后提交目标世界位置。重写时可调用基类直接设置 Transform，或自行完成位置提交。</summary>
        /// <param name="target">本次计算出的目标世界位置。</param>
        protected virtual void Move(Vector3 target)
        {
            transform.position = target;
        }

        /// <summary>未运行时重建路径并从零计时启动。暂停中调用也会重新开始，运行中调用无操作。</summary>
        /// <remarks>路径、速度或延迟无效时记录错误并取消运行。恢复暂停进度请使用 <see cref="Pause"/>。</remarks>
        public void Run()
        {
            if (_isRunning)
            {
                return;
            }

            if (!TryRebuildPath())
            {
                return;
            }

            StartPath();
        }

        /// <summary>校验并替换整条世界坐标路径，从零开始计时。参数无效时原路径继续运行。</summary>
        /// <param name="points">按行进顺序排列的世界坐标，至少一个，允许重合。复制列表，不持有传入的集合。</param>
        /// <remarks>成功时切换到坐标来源并触发 onStartRun。单点或总长度为零时，在延迟结束后定位并停止。</remarks>
        /// <exception cref="ArgumentNullException">坐标列表为 null。</exception>
        /// <exception cref="ArgumentException">路径为空、坐标非有限或总长溢出，或当前速度、延迟不合法。</exception>
        public void SetPath(IReadOnlyList<Vector3> points)
        {
            if (points == null)
            {
                throw new ArgumentNullException(nameof(points));
            }

            var copy = new List<Vector3>(points);
            var path = BuildPath(copy);
            positions = copy;
            positionType = PositionType.Positions;
            _path = path;
            StartPath();
        }

        /// <summary>复制节点引用并一次读取世界位置，校验成功后替换整条路径并重新启动。</summary>
        /// <param name="points">至少一个有效节点。保留节点引用供下次重建，当前快照不跟随节点移动。</param>
        /// <remarks>验证失败时保留原路径及进度。成功时切换到 Transform 来源并触发 onStartRun。</remarks>
        /// <exception cref="ArgumentNullException">节点列表为 null。</exception>
        /// <exception cref="ArgumentException">路径为空、节点缺失、世界坐标非有限或总长溢出，或当前速度、延迟不合法。</exception>
        public void SetPath(IReadOnlyList<Transform> points)
        {
            if (points == null)
            {
                throw new ArgumentNullException(nameof(points));
            }

            var copy = new List<Transform>(points);
            _pathPoints.Clear();
            for (var i = 0; i < copy.Count; i++)
            {
                if (!copy[i])
                {
                    throw new ArgumentException($"Missing Transform at path node {i}.", nameof(points));
                }
                _pathPoints.Add(copy[i].position);
            }

            var path = BuildPath(_pathPoints);
            transforms = copy;
            positionType = PositionType.Transforms;
            _path = path;
            StartPath();
        }

        private MoveablePath BuildPath(List<Vector3> points)
        {
            // TryBuild 会先清空接收者。整条换路先构建候选快照，避免失败时破坏正在移动的路径。
            var path = new MoveablePath();
            if (!ValidateTiming(out var error) || !path.TryBuild(points, out error))
            {
                throw new ArgumentException(error, nameof(points));
            }
            return path;
        }

        private void StartPath()
        {
            _pathVersion++;
            _elapsedMoveSeconds = 0;
            _elapsedDelaySeconds = 0;
            _hasStarted = true;
            _isRunning = true;
            onStartRun?.Invoke();
        }

        /// <summary>切换已启动路径的暂停状态，保留进度和延迟计时；不能恢复已停止的路径。</summary>
        /// <param name="pause">true 暂停，false 继续。</param>
        public void Pause(bool pause)
        {
            if (!_hasStarted || _isRunning == !pause)
            {
                return;
            }

            _isRunning = !pause;
            onPause?.Invoke(pause);
        }

        /// <summary>使当前路径流程失效并清零计时，不将对象移回起点；重复停止不再通知。</summary>
        public void Stop()
        {
            if (!_hasStarted && !_isRunning)
            {
                return;
            }

            _pathVersion++;
            _hasStarted = false;
            _isRunning = false;
            _elapsedDelaySeconds = 0;
            _elapsedMoveSeconds = 0;
            onStop?.Invoke();
        }

        /// <summary>向坐标路径源添加节点，并按当前节点来源重建运行快照，不清零已有计时。</summary>
        /// <param name="position">新增节点的世界坐标。</param>
        public void AddPosition(Vector3 position)
        {
            positions.Add(position);
            TryRebuildPath();
        }

        /// <summary>向 Transform 路径源添加节点，并按当前节点来源重建运行快照，不清零已有计时。</summary>
        /// <param name="transform">新增节点，构建时读取其世界位置。</param>
        public void AddPosition(Transform transform)
        {
            transforms.Add(transform);
            TryRebuildPath();
        }

        /// <summary>移除当前路径源的指定节点并重建快照；索引越界时仍执行重建。</summary>
        /// <param name="index">从零开始的节点索引。</param>
        public void RemovePosition(int index)
        {
            if (positionType == PositionType.Positions)
            {
                if (index >= 0 && index < positions.Count)
                {
                    positions.RemoveAt(index);
                }
            }
            else
            {
                if (index >= 0 && index < transforms.Count)
                {
                    transforms.RemoveAt(index);
                }
            }

            TryRebuildPath();
        }

        /// <summary>清空当前路径源并尝试重建；空路径校验失败会取消运行并记录诊断。</summary>
        public void ClearPosition()
        {
            if (positionType == PositionType.Positions)
            {
                positions.Clear();
            }
            else
            {
                transforms.Clear();
            }

            TryRebuildPath();
        }

        #endregion

    }

}
