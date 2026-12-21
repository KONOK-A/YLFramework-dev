using System;
using YLFramework.Events;

namespace YLFramework.Binding
{
    /// <summary>将一个源属性映射为只读属性，映射结果发生变化时通知监听者。</summary>
    /// <typeparam name="TSource">源属性值类型。</typeparam>
    /// <typeparam name="TTarget">映射后的值类型。</typeparam>
    /// <remarks>映射对象持有源订阅。使用结束时调用 Dispose 或通过 IUnregister 注销。
    /// 重复释放无影响，释放后仍可读取最后的值和显式通知目标监听者。</remarks>
    public sealed class MappedProperty<TSource, TTarget> : IReadOnlyBindableProperty<TTarget>, IUnregister, IDisposable
    {
        private readonly BindableProperty<TTarget> _target = new();
        private readonly Func<TSource, TTarget> _selector;
        private IReadOnlyBindableProperty<TSource> _source;
        private IUnregister _sourceSubscription;
        private ulong _evaluationVersion;
        private readonly bool _isInitialized;
        private bool _isDisposed;

        /// <summary>
        /// 先订阅源，再计算初值。初次计算失败会解除订阅。
        /// </summary>
        /// <param name="source">源属性；不能为 null。</param>
        /// <param name="selector">源值到目标值的映射委托；不能为 null。</param>
        /// <exception cref="ArgumentNullException">source 或 selector 为 null。</exception>
        /// <remarks>
        /// 由调用方负责释放映射。嵌套通知可能重复计算相同源值，建议保持映射函数无副作用。
        /// 映射函数或比较器执行期间，若映射属性再次收到源通知或被释放，外层结果不再提交。
        /// </remarks>
        public MappedProperty(IReadOnlyBindableProperty<TSource> source, Func<TSource, TTarget> selector)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }
            if (selector == null)
            {
                throw new ArgumentNullException(nameof(selector));
            }

            _selector = selector;
            _source = source;
            _sourceSubscription = source.Register(OnSourceValueChanged);
            try
            {
                // 初次计算也可能写回源属性，必须让嵌套通知参与代次判断。
                Refresh(readInitialValue: true);
                _isInitialized = true;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>
        /// 当前映射值；由 selector 在源值变化时重新计算。
        /// </summary>
        public TTarget Value => _target.Value;

        /// <summary>
        /// 是否已释放；释放后不再响应源属性变化。
        /// </summary>
        public bool IsDisposed => _isDisposed;

        /// <summary>
        /// 注册目标值变化监听，返回用于注销本次注册的句柄；语义与 BindableProperty 一致。
        /// </summary>
        /// <inheritdoc cref="IReadOnlyBindableProperty{TTarget}.Register"/>
        public IUnregister Register(Action<TTarget> onValueChanged) => _target.Register(onValueChanged);

        /// <summary>
        /// 先用当前映射值同步回调一次，成功后再注册目标值变化监听。
        /// </summary>
        /// <inheritdoc cref="IReadOnlyBindableProperty{TTarget}.RegisterWithInitValue"/>
        public IUnregister RegisterWithInitValue(Action<TTarget> onValueChanged) =>
            _target.RegisterWithInitValue(onValueChanged);

        /// <summary>
        /// 只监听下一次目标值变化，进入回调前即注销，嵌套通知不会重复触发。
        /// </summary>
        /// <inheritdoc cref="BindableProperty{TTarget}.RegisterOnce"/>
        public IUnregister RegisterOnce(Action<TTarget> onValueChanged) => _target.RegisterOnce(onValueChanged);

        /// <summary>
        /// 按委托注销普通目标值监听；未注册时为空操作，单次监听须通过其返回句柄取消。
        /// </summary>
        /// <inheritdoc cref="BindableProperty{TTarget}.Unregister"/>
        public void Unregister(Action<TTarget> onValueChanged) => _target.Unregister(onValueChanged);

        /// <summary>
        /// 注销全部目标值监听（不解除对源属性的订阅，源变化仍会更新内部值）。
        /// </summary>
        public void UnregisterAll() => _target.UnregisterAll();

        /// <summary>
        /// 不改变值，按当前映射值强制触发一次通知；释放后仍可通知保留的目标监听。
        /// </summary>
        public void ForceNotify() => _target.ForceNotify();

        /// <summary>
        /// 解除对源属性的订阅；重复调用安全。释放后已有目标监听保留，但不会再收到源驱动的更新。
        /// </summary>
        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            _source = null;
            _sourceSubscription?.Unregister();
            _sourceSubscription = null;
        }

        /// <summary>
        /// 返回当前映射值的字符串表示；值为 null 时返回空字符串。
        /// </summary>
        /// <inheritdoc cref="BindableProperty{TTarget}.ToString"/>
        public override string ToString() => _target.ToString();

        /// <summary>通过统一注销契约释放源订阅，不清除目标监听。</summary>
        void IUnregister.Unregister() => Dispose();

        /// <inheritdoc />
        IUnregister IEventSource.Register(Action eventAction) => ((IEventSource)_target).Register(eventAction);

        // 较早的监听可能已经嵌套写入新值，快照参数仍是外层旧值。
        private void OnSourceValueChanged(TSource _) => Refresh(readInitialValue: false);

        private void Refresh(bool readInitialValue)
        {
            if (_isDisposed)
            {
                return;
            }

            var version = ++_evaluationVersion;
            var value = !readInitialValue && _source is ISampledProperty<TSource> sampled
                ? sampled.SampledValue
                : _source.Value;
            var result = _selector(value);
            if (_isDisposed || version != _evaluationVersion)
            {
                return;
            }

            // 初次计算中写回源时，实际提交初值的是嵌套通知，也必须绕过比较器。
            if (!_isInitialized)
            {
                _target.SetValueWithoutCallback(result);
            }
            else if (_target.WouldChange(result) && !_isDisposed && version == _evaluationVersion)
            {
                // 比较器也可能重入，提交时不再调用它。
                _target.SetValueWithoutCallback(result);
                _target.ForceNotify();
            }
        }
    }

    /// <summary>
    /// <see cref="MappedProperty{TSource,TTarget}"/> 的创建扩展。
    /// </summary>
    public static class MappedPropertyExtensions
    {
        /// <summary>
        /// 由单个源属性创建只读派生属性。调用方负责释放返回对象：调用 Dispose 或接入已有注销机制。
        /// </summary>
        /// <typeparam name="TSource">用于计算的源值类型。</typeparam>
        /// <typeparam name="TTarget">映射后的类型，按此类型的默认绑定比较规则判断变化。</typeparam>
        /// <param name="source">源属性，不能为 null。</param>
        /// <param name="selector">源值到目标值的映射委托，不能为 null；构造时即会调用。</param>
        /// <returns>持有源订阅的映射属性。</returns>
        /// <exception cref="ArgumentNullException">source 或 selector 为 null。</exception>
        public static MappedProperty<TSource, TTarget> Map<TSource, TTarget>(
            this IReadOnlyBindableProperty<TSource> source, Func<TSource, TTarget> selector) =>
            new(source, selector);
    }
}
