using System;
using UnityEngine;
using YLFramework.Pooling;
using YLFramework.Singletons;
using YLFramework.Events;

namespace YLFramework.Binding
{
    /// <summary>
    /// 只读可绑定属性契约：读取当前值并订阅值变化。
    /// 泛型协变（out），只读引用可赋给更宽泛的 T 使用；监听者只通过自己的注册句柄退订。
    /// </summary>
    /// <typeparam name="T">属性值类型。</typeparam>
    public interface IReadOnlyBindableProperty<out T> : IEventSource
    {
        /// <summary>
        /// 当前值；读取本身不会触发任何回调。
        /// </summary>
        T Value
        {
            get;
        }

        /// <summary>
        /// 先用当前值同步回调一次，成功返回后再注册后续值变化监听。
        /// </summary>
        /// <param name="onValueChanged">值变化回调，为 null 时不产生实际监听。</param>
        /// <returns>用于注销本次注册的句柄。</returns>
        /// <remarks>读取初值或初始回调抛出异常时不留下本次注册；初始回调期间的变化不会通知本次监听。属性换代时取消本次注册。</remarks>
        IUnregister RegisterWithInitValue(Action<T> onValueChanged);

        /// <summary>
        /// 注册值变化监听，返回用于注销本次注册的句柄。
        /// </summary>
        /// <param name="onValueChanged">值变化回调。</param>
        /// <returns>用于注销本次注册的句柄。</returns>
        IUnregister Register(Action<T> onValueChanged);
    }

    /// <summary>
    /// 可读写可绑定属性契约：在只读契约之上增加写入与强制通知。
    /// </summary>
    /// <typeparam name="T">属性值类型。</typeparam>
    public interface IBindableProperty<T> : IReadOnlyBindableProperty<T>
    {
        /// <summary>
        /// 读写当前值；赋值等价于 <see cref="TrySetValue"/>：仅在判定为变化时才通知。
        /// </summary>
        new T Value
        {
            get; set;
        }

        /// <summary>
        /// 直接写入存储值，不触发任何回调，也不做相等比较；写入后的值作为后续比较的当前值。
        /// </summary>
        /// <param name="value">下次比较使用的存储值，跳过变化通知及其附带的写回。</param>
        void SetValueWithoutCallback(T value);

        /// <summary>
        /// 值发生变化时写入并触发回调；返回是否实际发生变化（未变化时返回 false 且不通知）。
        /// </summary>
        /// <param name="value">用于与当前存储值比较的候选值。</param>
        /// <returns>发生变化并完成通知后返回 true，相等时返回 false。</returns>
        bool TrySetValue(T value);

        /// <summary>
        /// 主动按当前值通知监听者，适用于引用不变但对象内部数据已经修改的情况。
        /// </summary>
        void ForceNotify();
    }

    /// <summary>保存可订阅的值。写入不同的值时，先更新存储，再同步通知监听者。</summary>
    /// <typeparam name="T">属性保存并传给监听者的数据类型，可以是值类型或引用类型。</typeparam>
    /// <remarks>
    /// 用 <see cref="WithComparer"/> 为单个实例指定比较器，否则使用本类型的 <see cref="Comparer"/>。
    /// 写入 null 时直接检查存储值是否为 null。
    /// <para>修改了引用对象的内部数据时可调用 <see cref="ForceNotify"/>。需要静默写入时使用 <see cref="SetValueWithoutCallback"/>。</para>
    /// <para>请串行访问。仅将 <see cref="Allocate"/> 借出的实例交给 <see cref="Recycle"/>，归还时会清除监听、实例比较器和值。</para>
    /// </remarks>
    public class BindableProperty<T> : IBindableProperty<T>, IEasyEvent, IPoolBorrower<BindableProperty<T>>
    {
        PoolOrigin<BindableProperty<T>> IPoolBorrower<BindableProperty<T>>.Origin
        {
            get; set;
        }

        /// <summary>
        /// 创建值为 default 的属性（无参构造优先于带默认值的构造）。
        /// </summary>
        public BindableProperty()
        {
            StoredValue = default;
        }

        /// <summary>
        /// 创建带初始值的属性。
        /// </summary>
        /// <param name="defaultValue">初始值。</param>
        public BindableProperty(T defaultValue = default)
        {
            StoredValue = defaultValue;
        }

        /// <summary>同一属性值类型共享的相等比较器，未指定实例比较器时生效。</summary>
        /// <remarks>初始实现对候选值调用 Equals。进入 Play 会重设常见类型的比较器，例如 float 使用 Mathf.Approximately。
        /// 不要设为 null，否则在未设置实例比较器时写入非 null 值会引发 <see cref="NullReferenceException"/>。</remarks>
        public static Func<T, T, bool> Comparer { get; set; } = (a, b) => a.Equals(b);

        /// <summary>
        /// 为当前实例设置专用比较器，覆盖静态 <see cref="Comparer"/>；仅影响本实例。
        /// </summary>
        /// <param name="comparer">相等判定委托。</param>
        /// <returns>当前实例，便于链式配置。</returns>
        /// <exception cref="ArgumentNullException">comparer 为 null。</exception>
        /// <remarks>比较器依次接收候选值与存储值；候选值为 null 时由属性直接判断，不调用比较器。</remarks>
        public BindableProperty<T> WithComparer(Func<T, T, bool> comparer)
        {
            _instanceComparer = comparer ?? throw new ArgumentNullException(nameof(comparer));
            return this;
        }

        #region 值的设置和读取

        /// <summary>
        /// 当前存储值；派生类请通过 <see cref="GetValue"/> / <see cref="SetValue"/> 或 Value 读写，直接访问不触发通知。
        /// </summary>
        protected T StoredValue;
        private Func<T, T, bool> _instanceComparer;

        private Func<T, T, bool> CurrentComparer => _instanceComparer ?? Comparer;

        /// <summary>
        /// 写入存储值（默认直接覆盖，不触发通知）；派生类可扩展写入行为。
        /// </summary>
        /// <param name="value">通过比较的候选值，或静默写入时直接提供的值。</param>
        /// <remarks>需要保留默认存储时调用基类实现。正常写入由调用方在此方法返回后发出通知。</remarks>
        protected virtual void SetValue(T value) => StoredValue = value;

        /// <summary>
        /// 读取存储值（默认直接返回内部字段）；派生类可扩展取值来源。
        /// </summary>
        /// <returns>对外读取和通知使用的值，默认取自 <see cref="StoredValue"/>。</returns>
        protected virtual T GetValue() => StoredValue;

        /// <summary>
        /// 读写当前值：get 取存储值；set 等价于 <see cref="TrySetValue"/>（未变化不通知）。
        /// </summary>
        public virtual T Value
        {
            get => GetValue();
            set => TrySetValue(value);
        }

        /// <summary>
        /// 按当前比较规则检查候选值，仅在值发生变化时写入并通知。
        /// </summary>
        /// <param name="value">参与相等比较的候选值。</param>
        /// <returns>未变化时返回 false；写入并完成通知后返回 true。</returns>
        /// <remarks>先写入再同步通知；监听异常会中断后续通知并向上传播，不回滚已写入的值。</remarks>
        public virtual bool TrySetValue(T value)
        {
            if (!WouldChange(value))
            {
                return false;
            }

            SetValue(value);
            OnValueChange();
            return true;
        }

        /// <summary>
        /// 不做相等比较，直接用当前值通知监听者。无需重新赋值。
        /// </summary>
        public virtual void ForceNotify() => OnValueChange();

        // 映射属性需要在用户比较器返回后复核绑定，再决定是否写入。
        internal bool WouldChange(T value) => !IsSameValue(value);

        /// <summary>判断候选值是否等于存储值。默认对 null 候选直接判空，其他候选交给当前比较器。</summary>
        /// <param name="value">即将写入的候选值，作为比较器的第一个参数。</param>
        /// <returns>返回 true 会同时跳过写入和通知。重写时可调用基类实现沿用默认规则。</returns>
        protected virtual bool IsSameValue(T value)
        {
            if (value == null)
            {
                return StoredValue == null;
            }

            return CurrentComparer(value, StoredValue);
        }

        /// <summary>
        /// 直接设置值，不触发回调，也不做相等比较。
        /// </summary>
        /// <inheritdoc cref="IBindableProperty{T}.SetValueWithoutCallback"/>
        public virtual void SetValueWithoutCallback(T value) => SetValue(value);

        #endregion

        /// <summary>
        /// 返回当前值的字符串表示；值为 null 时返回空字符串。
        /// </summary>
        /// <returns>当前值的显示文本，无值时为 <see cref="string.Empty"/>。</returns>
        public override string ToString() => Value?.ToString() ?? string.Empty;


        private readonly EventChannel<T> _onValueChanged = new();

        /// <summary>
        /// 触发一次值变化通知（回调参数为当前值）；派生类可扩展通知渠道，扩展时通常应先调用 base。
        /// </summary>
        protected virtual void OnValueChange()
        {
            _onValueChanged.Trigger(Value);
        }

        /// <inheritdoc />
        IUnregister IEventSource.Register(Action eventAction)
        {
            return eventAction == null ? EmptyUnregister.Instance : Register(NotifyWithoutValue);

            void NotifyWithoutValue(T _) => eventAction();
        }

        /// <summary>
        /// 注销所有值变化监听并使旧句柄失效；不撤回已进入分发快照的回调。
        /// </summary>
        public void UnregisterAll()
        {
            _onValueChanged.ClearListeners();
        }

        /// <summary>
        /// 先读取 <see cref="Value"/> 并同步回调一次，成功返回后再注册后续值变化监听。
        /// </summary>
        /// <param name="onValueChanged">值变化回调，为 null 时不产生实际监听。</param>
        /// <returns>用于注销本次注册的句柄。</returns>
        /// <remarks>回调为 null 时不读取初值。读取初值或初始回调抛出异常或导致属性换代时不留下本次注册。</remarks>
        public IUnregister RegisterWithInitValue(Action<T> onValueChanged)
        {
            if (onValueChanged == null)
            {
                return EmptyUnregister.Instance;
            }

            var incarnation = _onValueChanged.Incarnation;
            onValueChanged(Value);
            return _onValueChanged.IsCurrent(incarnation) ? Register(onValueChanged) : EmptyUnregister.Instance;
        }

        /// <summary>
        /// 注册值变化监听，返回用于注销本次注册的句柄。
        /// </summary>
        /// <param name="onValueChanged">值变化回调。</param>
        /// <returns>用于注销本次注册的句柄。</returns>
        /// <remarks>
        /// 重复委托各自注册，不去重；调用方负责保存句柄并按生命周期取消。
        /// 普通取消不撤回已有分发快照，只影响后续或嵌套通知；null 回调返回空句柄。
        /// </remarks>
        public virtual IUnregister Register(Action<T> onValueChanged)
        {
            return _onValueChanged.Register(onValueChanged);
        }

        /// <summary>
        /// 监听下一次值变化。在进入回调前注销，即使回调再次修改值也不会重复执行。
        /// </summary>
        /// <param name="onValueChanged">单次变化回调；为 null 时不产生实际监听。</param>
        /// <returns>本次注册的取消句柄；触发前取消应使用此句柄，而非按委托注销。</returns>
        public IUnregister RegisterOnce(Action<T> onValueChanged)
        {
            return _onValueChanged.RegisterOnce(onValueChanged);
        }

        /// <summary>
        /// 移除最后一个匹配的普通委托子序列；未注册时为空操作，单次监听须通过其句柄取消。
        /// </summary>
        /// <param name="onValueChanged">要移除的普通监听。传入 null 无效果。</param>
        public virtual void Unregister(Action<T> onValueChanged)
        {
            _onValueChanged.Unregister(onValueChanged);
        }

        #region 对象池相关

        /// <summary>
        /// 从对象池分配一个实例；池首次使用时自动初始化（容量 50、预热 1）。
        /// 分配出的实例带 default 值且没有监听。
        /// </summary>
        /// <returns>由调用方管理的属性。用完归还原池，之后不得继续使用原引用。</returns>
        public static BindableProperty<T> Allocate()
        {
            EnsurePoolInitialized();
            return SafeObjectPool<BindableProperty<T>>.Instance.Allocate();
        }

        /// <summary>
        /// 归还原借出池，清空监听、比较器并重置值。原池关闭后只清理，不创建新池。
        /// 外部构造的对象不可归还。
        /// </summary>
        /// <param name="property">本次从池中取得的实例。为 null 时忽略。</param>
        /// <exception cref="InvalidOperationException">传入自行构造的实例，或尝试绕过租约归还。</exception>
        public static void Recycle(BindableProperty<T> property)
        {
            SafeObjectPool<BindableProperty<T>>.RecycleOriginal(property);
        }

        // 池实例不存在（首次使用 / Session 重置 / 手动 Dispose 后）时重新初始化配置，
        // 避免静态初始化标志跨会话残留导致池按默认容量运行
        private static void EnsurePoolInitialized()
        {
            if (!SingletonProperty<SafeObjectPool<BindableProperty<T>>>.HasInstance)
            {
                SafeObjectPool<BindableProperty<T>>.Instance.Init(50, 1);
            }
        }


        /// <summary>
        /// 池回收时调用：终结旧通知代次、清空监听与实例比较器并重置值；保留自有事件，不将其归池。
        /// 直接调用不会入池，入池应使用 <see cref="Recycle"/>。
        /// </summary>
        /// <remarks>派生类应调用基类清理，避免把旧通知或比较规则带到下一次使用。</remarks>
        public virtual void OnRecycle()
        {
            _onValueChanged.ResetOwner();
            _instanceComparer = null;
            StoredValue = default;
        }

        /// <summary>
        /// 池维护的回收标记，仅凭此值无法判断属性是否由某个池借出。
        /// </summary>
        public bool IsRecycled
        {
            get; set;
        }

        /// <summary>
        /// 将当前属性归还原借出池，等价于 <see cref="Recycle"/>。
        /// </summary>
        /// <exception cref="InvalidOperationException">当前实例由调用方自行构造，或仍须通过租约归还。</exception>
        public void RecycleToCache()
        {
            Recycle(this);
        }

        #endregion
    }

    /// <summary>每次进入 Play 时重设常见类型的默认比较器，即使未启用域重载也会覆盖上次的静态配置。</summary>
    internal static class ComparerAutoRegister
    {
        /// <summary>在场景加载前重设常见值类型的静态比较器，不覆盖属性实例的专用比较器。</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        public static void AutoRegister()
        {
            BindableProperty<int>.Comparer = (a, b) => a == b;
            BindableProperty<float>.Comparer = Mathf.Approximately;
            BindableProperty<double>.Comparer = (a, b) => Math.Abs(a - b) < double.Epsilon;
            BindableProperty<string>.Comparer = (a, b) => a == b;
            BindableProperty<long>.Comparer = (a, b) => a == b;
            BindableProperty<Vector2>.Comparer = (a, b) => a == b;
            BindableProperty<Vector3>.Comparer = (a, b) => a == b;
            BindableProperty<Vector4>.Comparer = (a, b) => a == b;
            BindableProperty<Color>.Comparer = (a, b) => a == b;
            BindableProperty<Color32>.Comparer =
                (a, b) => a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;
            BindableProperty<Bounds>.Comparer = (a, b) => a == b;
            BindableProperty<Rect>.Comparer = (a, b) => a == b;
            BindableProperty<Quaternion>.Comparer = (a, b) => a == b;
            BindableProperty<Vector2Int>.Comparer = (a, b) => a == b;
            BindableProperty<Vector3Int>.Comparer = (a, b) => a == b;
            BindableProperty<BoundsInt>.Comparer = (a, b) => a == b;
            BindableProperty<RangeInt>.Comparer = (a, b) => a.start == b.start && a.length == b.length;
            BindableProperty<RectInt>.Comparer = (a, b) => a.Equals(b);
        }
    }
}
