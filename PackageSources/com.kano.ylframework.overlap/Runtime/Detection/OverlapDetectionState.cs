using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using UnityEngine;

namespace YLFramework.Overlap
{
    /// <summary>一次检测的提交与通知阶段。默认值表示未开始本轮检测。</summary>
    public enum OverlapSampleStatus
    {
        Skipped,
        NotCommitted,
        Interrupted,
        Completed
    }

    /// <summary>当前采样的独立快照。Query 只描述本轮，不借用检测器上次的查询结果。</summary>
    public readonly struct OverlapSampleResult<TQuery> where TQuery : struct
    {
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
        public bool IsCommitted => Status == OverlapSampleStatus.Completed || Status == OverlapSampleStatus.Interrupted;
        public bool IsCompleted => Status == OverlapSampleStatus.Completed;

        internal OverlapSampleResult(OverlapSampleStatus status, bool hasQuery, TQuery query)
        {
            Status = status;
            HasQuery = hasQuery;
            Query = query;
        }
    }

    public enum OverlapSamplingMode
    {
        [InspectorName("手动")]
        Manual,
        [InspectorName("逐帧更新（Update）")]
        Update,
        [InspectorName("固定更新（FixedUpdate）")]
        FixedUpdate,
        [InspectorName("逐帧更新（忽略时间缩放）")]
        UnscaledUpdate
    }

    public enum OverlapExitReason
    {
        Separated,
        TargetDestroyed,
        TargetDisabled,
        FilterChanged,
        Reconfigured,
        Stopped,
        Disabled,
        SceneChanged
    }

    /// <summary>Borrowed objects with identity captured while alive. Target is the collider or its grouped body.</summary>
    public readonly struct OverlapContact<T>
    {
        public T Collider
        {
            get;
        }
        public UnityEngine.Object Target
        {
            get;
        }
        public int Identity
        {
            get;
        }
        public int ColliderInstanceId
        {
            get;
        }
        /// <summary>当轮以 Detector 世界位置求得的实际代表碰撞体最近点；2D 的 Z 为零，销毁退出保留最后提交值。</summary>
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

    // Pure indexed snapshots. Clearing a baseline never mutates the lists being dispatched.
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
            // The callback may still be enumerating the old view after its nested Stop returns.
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
