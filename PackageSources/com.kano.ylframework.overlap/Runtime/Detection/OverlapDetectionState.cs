using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using UnityEngine;

namespace YLFramework.Overlap
{
    /// <summary>一次检测的提交与通知阶段。默认值表示未开始本轮检测。</summary>
    public enum OverlapSampleStatus
    {
        /// <summary>本次未开始查询，例如已停止、禁用、重入或迁场清理被打断。</summary>
        Skipped,
        /// <summary>准备失败、查询失效或结果可能截断，没有提交新的接触集合。</summary>
        NotCommitted,
        /// <summary>已提交接触，但回调中停止、重配或嵌套采样使原通知流程失效。</summary>
        Interrupted,
        /// <summary>接触已提交且通知正常结束，包括完整的空结果。</summary>
        Completed
    }

    /// <summary>当前采样的独立快照。Query 只描述本轮，不借用检测器上次的查询结果。</summary>
    /// <typeparam name="TQuery">对应维度的查询结果结构，记录本次计数和完整性。</typeparam>
    public readonly struct OverlapSampleResult<TQuery> where TQuery : struct
    {
        /// <summary>本次采样停在哪个阶段，默认值为 Skipped。</summary>
        public OverlapSampleStatus Status
        {
            get;
        }
        /// <summary>本轮是否实际发起过形状查询。准备失败或空区域不发起查询。</summary>
        public bool HasQuery
        {
            get;
        }
        /// <summary>本轮查询或准备阶段的诊断，跳过时为默认值。</summary>
        public TQuery Query
        {
            get;
        }
        /// <summary>是否已提交本次接触。即使后续通知被打断或接触又被清空，仍为 true。</summary>
        public bool IsCommitted => Status == OverlapSampleStatus.Completed || Status == OverlapSampleStatus.Interrupted;
        /// <summary>是否提交并正常完成通知。此值不表示一定有命中。</summary>
        public bool IsCompleted => Status == OverlapSampleStatus.Completed;

        internal OverlapSampleResult(OverlapSampleStatus status, bool hasQuery, TQuery query)
        {
            Status = status;
            HasQuery = hasQuery;
            Query = query;
        }
    }

    /// <summary>选择检测器的自动采样时机和计时来源，各模式均可显式调用 Sample。</summary>
    public enum OverlapSamplingMode
    {
        /// <summary>只在调用 Sample 时采样，默认使用此模式。</summary>
        [InspectorName("手动")]
        Manual,
        /// <summary>在 Update 中按受时间缩放影响的帧间隔累计采样时间。</summary>
        [InspectorName("逐帧更新（Update）")]
        Update,
        /// <summary>在 FixedUpdate 中累计固定步长，仍需引擎实际调度物理更新。</summary>
        [InspectorName("固定更新（FixedUpdate）")]
        FixedUpdate,
        /// <summary>在 Update 中按未缩放帧间隔计时，时间缩放为零时仍可采样。</summary>
        [InspectorName("逐帧更新（忽略时间缩放）")]
        UnscaledUpdate
    }

    /// <summary>检测器通知接触结束的原因，区分完整观测中的离开与主动清理。</summary>
    public enum OverlapExitReason
    {
        /// <summary>新一次完整观测中没有该目标，且未识别到其他离开原因。</summary>
        Separated,
        /// <summary>完整观测发现原接触消失，通知时目标已被销毁。</summary>
        TargetDestroyed,
        /// <summary>目标碰撞体被禁用、目标层级不再激活，或分组的二维刚体已关闭模拟。</summary>
        TargetDisabled,
        /// <summary>设置过滤器或检测到序列化过滤策略变化后，下一次完整观测不再包含该目标。</summary>
        FilterChanged,
        /// <summary>重新配置检测器后，下一次完整观测不再包含该目标。</summary>
        Reconfigured,
        /// <summary>显式调用 Stop 释放已提交接触。</summary>
        Stopped,
        /// <summary>检测器停用或销毁时释放仍持有的接触。</summary>
        Disabled,
        /// <summary>采样时发现检测器所属 Unity 场景已变，先清理原场景的接触。</summary>
        SceneChanged
    }

    /// <summary>保存一次已提交接触的代表碰撞体和目标身份，退出时仍可读取上次记录的标识和位置。</summary>
    /// <typeparam name="T">二维的 Collider2D 或三维的 Collider。</typeparam>
    /// <remarks>对象引用均为借用，使用前检查 Unity 对象是否仍有效。</remarks>
    public readonly struct OverlapContact<T>
    {
        /// <summary>该次接触的代表碰撞体。多个子形状命中同一目标时保留先命中子项的代表。</summary>
        public T Collider
        {
            get;
        }
        /// <summary>参与接触比较的对象。开启分组且有附属刚体时为该刚体，否则为碰撞体。</summary>
        public UnityEngine.Object Target
        {
            get;
        }
        /// <summary>记录接触时的目标实例 ID，目标销毁后仍可用于辨认本次退出。</summary>
        public int Identity
        {
            get;
        }
        /// <summary>代表碰撞体的实例 ID，按刚体分组时可能与 Identity 不同。</summary>
        public int ColliderInstanceId
        {
            get;
        }
        /// <summary>代表碰撞体相对检测器世界位置的最近点快照。二维的 Z 为零，目标销毁时沿用最后提交的值。</summary>
        /// <remarks>三维盒、球、胶囊和凸网格使用 Collider.ClosestPoint。其余三维类型取世界轴对齐包围盒的最近点，
        /// 该近似值可能不在实际碰撞体上。</remarks>
        public Vector3 Point
        {
            get;
        }

        internal OverlapContact(T collider, UnityEngine.Object target, int identity, int colliderInstanceId, Vector3 point)
        {
            Collider = collider;
            Target = target;
            Identity = identity;
            ColliderInstanceId = colliderInstanceId;
            Point = point;
        }
    }

    // 只把完整候选与上次提交的接触按身份比较。通知使用独立列表，回调中释放基线不会改变当前分发顺序。
    internal sealed class OverlapContactTracker<T>
    {
        private List<T> _baseline = new List<T>();
        private List<T> _retired = new List<T>();
        private ReadOnlyCollection<T> _view;
        private ReadOnlyCollection<T> _retiredView;
        private readonly HashSet<int> _baselineIds = new HashSet<int>();
        private readonly List<int> _pendingIds = new List<int>();
        private readonly HashSet<int> _pendingSet = new HashSet<int>();
        internal readonly List<T> Pending = new List<T>();
        internal readonly List<T> Enters = new List<T>();
        internal readonly List<T> Stays = new List<T>();
        internal readonly List<T> Exits = new List<T>();
        internal ReadOnlyCollection<T> View => _view;
        private readonly List<int> _identities = new List<int>();

        internal OverlapContactTracker()
        {
            _view = _baseline.AsReadOnly();
            _retiredView = _retired.AsReadOnly();
        }

        internal bool Add(int identity, T contact, int capacity)
        {
            // 同一目标可能来自多个子形状，保留首次出现的代表。已有身份不占新名额，即使容量已满也仍可接受。
            if (_pendingSet.Contains(identity))
            {
                return true;
            }
            if (Pending.Count == capacity)
            {
                return false;
            }
            _pendingSet.Add(identity);
            _pendingIds.Add(identity);
            Pending.Add(contact);
            return true;
        }

        internal void Begin()
        {
            Pending.Clear();
            _pendingIds.Clear();
            _pendingSet.Clear();
        }

        internal void Commit()
        {
            for (int i = 0; i < _baseline.Count; i++)
            {
                if (!_pendingSet.Contains(_identities[i]))
                {
                    Exits.Add(_baseline[i]);
                }
            }
            for (int i = 0; i < Pending.Count; i++)
            {
                (_baselineIds.Contains(_pendingIds[i]) ? Stays : Enters).Add(Pending[i]);
            }
            _baseline.Clear();
            _baseline.AddRange(Pending);
            _identities.Clear();
            _identities.AddRange(_pendingIds);
            _baselineIds.Clear();
            _baselineIds.UnionWith(_pendingSet);
        }

        internal void Release(List<T> destination)
        {
            destination.AddRange(_baseline);
            // 退出回调需要立刻看到空基线，但调用 Stop 的外层回调还可能正在遍历旧视图。交换两份列表，等 End 再清空旧列表。
            var old = _baseline;
            _baseline = _retired;
            _retired = old;
            var oldView = _view;
            _view = _retiredView;
            _retiredView = oldView;
            _baselineIds.Clear();
            _identities.Clear();
        }

        internal void End()
        {
            Begin();
            Enters.Clear();
            Stays.Clear();
            Exits.Clear();
            _retired.Clear();
        }
    }

    // 每个检测器独占一份。控制采样时钟和通知代次，不持有任何物理对象。
    internal struct OverlapSamplingState
    {
        private double _elapsed;
        private int _notificationDepth;
        private OverlapExitReason? _deferredRelease;
        private bool _clearObservers;

        internal long Generation
        {
            get; private set;
        }

        internal void Invalidate() => Generation++;

        internal void Restart()
        {
            _elapsed = 0;
            Invalidate();
        }

        internal bool IsDue(float frequency, float delta)
        {
            if (!OverlapShape2D.IsFinite(frequency) || frequency <= 0)
            {
                // 非法序列化配置仍交给 Sample 的校验路径报告。
                return true;
            }

            double interval = 1d / frequency;
            _elapsed += delta;
            if (_elapsed >= interval)
            {
                // 只保留不足一个周期的余数。一次引擎回调最多采样一次，避免卡顿后连续重查同一物理状态。
                _elapsed %= interval;
                return true;
            }
            return false;
        }

        // 先使旧周期失效。UnityEvent 的监听批次不可拆分，实际释放须等最外层批次退出。
        internal bool TryBeginRelease(OverlapExitReason reason, out long generation)
        {
            generation = ++Generation;
            if (_notificationDepth != 0)
            {
                _deferredRelease ??= reason;
                return false;
            }
            _elapsed = 0;
            return true;
        }

        internal bool DeferObserverClear()
        {
            if (_notificationDepth == 0)
            {
                return false;
            }
            _clearObservers = true;
            return true;
        }

        internal void BeginNotification() => _notificationDepth++;

        internal (OverlapExitReason? Reason, bool ClearObservers) EndNotification()
        {
            if (--_notificationDepth != 0)
            {
                return default;
            }
            var pending = (_deferredRelease, _clearObservers);
            _deferredRelease = null;
            _clearObservers = false;
            return pending;
        }
    }

    // 只在增删订阅时更新快照，派发中的订阅变更从下一批生效。
    internal struct OverlapObservers<T> where T : Delegate
    {
        private T _callbacks;
        private Delegate[] _snapshot;

        internal Delegate[] Snapshot => _snapshot ?? Array.Empty<Delegate>();

        internal void Add(T callback) => Set((T)Delegate.Combine(_callbacks, callback));

        internal void Remove(T callback) => Set((T)Delegate.Remove(_callbacks, callback));

        private void Set(T callbacks)
        {
            _callbacks = callbacks;
            _snapshot = callbacks?.GetInvocationList();
        }
    }

    internal static class OverlapDetectionGeometry
    {
        internal static void Basis(Matrix4x4 matrix, Quaternion rotation, out Vector3 x, out Vector3 y,
            out Vector3 z, out Vector3 scale)
        {
            // 用完整的层级矩阵变换形状自身的轴。仅看 lossyScale 无法检测旋转叠加非均匀缩放产生的剪切。
            x = matrix.MultiplyVector(rotation * Vector3.right);
            y = matrix.MultiplyVector(rotation * Vector3.up);
            z = matrix.MultiplyVector(rotation * Vector3.forward);
            scale = new Vector3(x.magnitude, y.magnitude, z.magnitude);
            OverlapShape3D.ValidateVector(scale, "scale");
            if (scale.x <= 0 || scale.y <= 0 || scale.z <= 0)
            {
                throw new InvalidOperationException("The local-to-world transform must be nonsingular.");
            }
            x /= scale.x;
            y /= scale.y;
            z /= scale.z;
            if (Mathf.Abs(Vector3.Dot(x, y)) > 0.00001f || Mathf.Abs(Vector3.Dot(x, z)) > 0.00001f ||
                Mathf.Abs(Vector3.Dot(y, z)) > 0.00001f)
            {
                throw new InvalidOperationException("Sheared local geometry cannot be represented by an exact physics shape.");
            }
        }

        internal static bool EqualScale(float a, float b) => Mathf.Abs(a - b) <= Mathf.Max(a, b) * 0.00001f;

        internal static void ValidateFrequency(float frequency)
        {
            if (!OverlapShape2D.IsFinite(frequency) || frequency <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(frequency), "A finite positive sampling frequency is required.");
            }
        }

        internal static void ValidateMode(OverlapSamplingMode mode)
        {
            if (mode < OverlapSamplingMode.Manual || mode > OverlapSamplingMode.UnscaledUpdate)
            {
                throw new ArgumentOutOfRangeException(nameof(mode));
            }
        }

        internal static void ValidateCapacity(int initialCapacity, int maxCapacity)
        {
            if (initialCapacity <= 0 || maxCapacity < initialCapacity)
            {
                throw new ArgumentOutOfRangeException(nameof(initialCapacity), "Require 0 < initialCapacity <= maxCapacity.");
            }
        }
    }
}
