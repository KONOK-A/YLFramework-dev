using System;

namespace YLFramework.Binding
{
    // 只读源可以协变，映射时仍需复用通知已经采集的最新值。
    internal interface ISampledProperty<out T>
    {
        T SampledValue
        {
            get;
        }
    }

    /// <summary>将外部取值函数包装成可订阅属性。外部数据变化后，调用 ForceNotify 重新取值并通知。</summary>
    /// <typeparam name="T">取值函数返回的类型。</typeparam>
    /// <remarks>每次读取 Value 都会用取值函数的结果更新缓存。给 Value 赋值只改变内部存储，
    /// 一旦通知或读取就会重新取值，无法通过此属性改写外部数据。</remarks>
    [Serializable]
    public class CustomProperty<T> : BindableProperty<T>, ISampledProperty<T>
    {
        /// <summary>
        /// 创建由 getter 提供值的属性。
        /// </summary>
        /// <param name="valueGetter">取值委托，必须非 null；否则首次读取时会抛出 NullReferenceException。</param>
        public CustomProperty(Func<T> valueGetter)
        {
            _valueGetter = valueGetter;
        }

        private readonly Func<T> _valueGetter;

        T ISampledProperty<T>.SampledValue => StoredValue;

        /// <summary>
        /// 调用 getter 取值并更新内部缓存；getter 抛出异常时异常向上传播。
        /// </summary>
        /// <returns>本次外部取值的结果，同时作为映射监听读取的最新样本。</returns>
        /// <exception cref="NullReferenceException">构造时传入的取值委托为 null。</exception>
        protected override T GetValue()
        {
            StoredValue = _valueGetter.Invoke();
            return StoredValue;
        }
    }
}
