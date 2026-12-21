using System;
using UnityEngine.Localization.SmartFormat.Core.Extensions;
using UnityEngine.Localization.SmartFormat.PersistentVariables;
using YLFramework.Binding;
using YLFramework.Events;

namespace YLFramework.Localization
{
    internal interface IBoundLocalizationVariable : IVariable, IDisposable
    {
        bool IsDisposed
        {
            get;
        }
    }

    internal sealed class BindableLocalizationVariable<T> : IBoundLocalizationVariable, IVariableValueChanged
    {
        private IReadOnlyBindableProperty<T> _source;
        private readonly Action _checkThread;
        private readonly Action<Exception> _onError;
        private IUnregister _registration;
        private T _value;

        public bool IsDisposed
        {
            get; private set;
        }
        public event Action<IVariable> ValueChanged;

        public BindableLocalizationVariable(IReadOnlyBindableProperty<T> source, Action checkThread, Action<Exception> onError)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _checkThread = checkThread;
            _onError = onError;
            _value = source.Value;
            _registration = _source.Register(HandleChanged);
        }

        public object GetSourceValue(ISelectorInfo selector)
        {
            _checkThread();
            // 单独解除业务监听后，官方格式化仍可能读取变量。保留最后的原类型值，避免后续刷新再次访问已解绑的数据源。
            if (!IsDisposed)
            {
                _value = _source.Value;
            }
            return _value;
        }

        private void HandleChanged(T value)
        {
            if (IsDisposed)
            {
                return;
            }
            _checkThread();
            _value = value;
            try
            {
                ValueChanged?.Invoke(this);
            }
            catch (Exception error)
            {
                _onError(error);
            }
        }

        public void Dispose()
        {
            _checkThread();
            IsDisposed = true;
            _source = null;
            ValueChanged = null;
            // 注销异常时保留句柄，后续 Dispose 仍可重试。
            _registration?.Unregister();
            _registration = null;
        }
    }
}
