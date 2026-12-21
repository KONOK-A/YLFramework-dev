using System;
using System.Collections.Generic;
using UnityEngine.AddressableAssets;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.Localization.SmartFormat.PersistentVariables;
using UnityEngine.ResourceManagement.AsyncOperations;
using YLFramework.Binding;

namespace YLFramework.Localization
{
    /// <summary>通过 <see cref="LocalizationSession.BindString"/> 创建的私有字符串订阅，借用模板中的已有变量。</summary>
    public sealed class LocalizedStringBinding : IDisposable, ILocalizationBinding
    {
        private readonly LocalizationSession _session;
        private LocalizedString _template;
        private readonly Action<string> _apply;
        private readonly Dictionary<string, IBoundLocalizationVariable> _variables = new Dictionary<string, IBoundLocalizationVariable>(StringComparer.Ordinal);
        private LocalizedString _reference;
        private LocalizedString.ChangeHandler _changed;
        private AsyncOperationHandle<LocalizedStringDatabase.TableEntryResult> _monitor;
        private Action<AsyncOperationHandle<LocalizedStringDatabase.TableEntryResult>> _completed;
        private int _generation;
        private string _value;
        private bool _hasPendingValue;
        private Locale _locale;
        private bool _isCleanupComplete;

        /// <summary>当前语言的字符串已完成加载和格式化。官方缺译策略允许的空输出也可就绪。</summary>
        public bool IsReady
        {
            get; private set;
        }
        /// <summary>本绑定已停止接收更新。若清理失败，仍可再次请求释放。</summary>
        public bool IsDisposed
        {
            get; private set;
        }
        /// <summary>当前绑定的加载或交付错误。</summary>
        public Exception Error
        {
            get; private set;
        }
        int ILocalizationBinding.CommitOrder => 20;

        internal LocalizedStringBinding(LocalizationSession session, LocalizedString reference, Action<string> apply)
        {
            _session = session;
            _apply = apply ?? throw new ArgumentNullException(nameof(apply));
            _template = CopyTemplate(reference);
        }

        private static LocalizedString CopyTemplate(LocalizedString reference)
        {
            if (reference == null)
            {
                throw new ArgumentNullException(nameof(reference));
            }
            if (reference.IsEmpty)
            {
                throw new ArgumentException("Choose a String Table entry.", nameof(reference));
            }
            return Copy(reference);
        }

        internal void ReplaceTemplate(LocalizedString reference)
        {
            if (IsDisposed || !_session.IsConfiguring || _reference != null)
            {
                throw new InvalidOperationException("A string template can only be replaced before activation.");
            }
            var replacement = CopyTemplate(reference);
            try
            {
                foreach (var pair in _variables)
                {
                    if (replacement.ContainsKey(pair.Key))
                    {
                        throw new ArgumentException("The local variable already exists: " + pair.Key, nameof(reference));
                    }
                    replacement.Add(pair.Key, pair.Value);
                }
                ((IDisposable)_template).Dispose();
                _template = replacement;
            }
            catch
            {
                ((IDisposable)replacement).Dispose();
                throw;
            }
        }

        /// <summary>
        /// 绑定一个命名业务变量，保留 T 交给官方数值/复数格式化。释放句柄会退订并冻结最后值；
        /// 不允许覆盖模板变量或仍有效的本方变量，已释放的本方槽位可以显式重新绑定。
        /// </summary>
        /// <typeparam name="T">传给官方格式化器的业务值类型，数字无需预先转换成字符串。</typeparam>
        /// <param name="name">不含空白字符的局部变量名，不得与模板或未释放的业务变量重名。</param>
        /// <param name="source">提供当前值和变化通知的只读属性。请在 Unity 主线程更新。</param>
        /// <returns>在主线程释放的退订句柄。单独释放时保留最后值，绑定结束时也会尝试清理。</returns>
        /// <exception cref="ArgumentNullException">数据源为 null。</exception>
        /// <exception cref="ArgumentException">变量名缺失、含空白或已被占用。</exception>
        /// <exception cref="ObjectDisposedException">会话或本绑定已释放。</exception>
        /// <exception cref="InvalidOperationException">未在会话创建线程调用。</exception>
        public IDisposable BindVariable<T>(string name, IReadOnlyBindableProperty<T> source)
        {
            _session.CheckActive();
            if (IsDisposed)
            {
                throw new ObjectDisposedException(nameof(LocalizedStringBinding));
            }
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("A variable needs a name.", nameof(name));
            }
            foreach (var character in name)
            {
                if (char.IsWhiteSpace(character))
                {
                    throw new ArgumentException("Variable names cannot contain whitespace.", nameof(name));
                }
            }
            if (_template.ContainsKey(name))
            {
                if (!_variables.TryGetValue(name, out var existing) || !existing.IsDisposed)
                {
                    throw new ArgumentException("The local variable already exists: " + name, nameof(name));
                }
                existing.Dispose();
                _template.Remove(name);
            }
            var variable = new BindableLocalizationVariable<T>(source, _session.CheckThread, Fail);
            try
            {
                _template.Add(name, variable);
                _variables[name] = variable;
                if (_reference != null)
                {
                    Refresh(_locale);
                }
                return variable;
            }
            catch
            {
                _template.Remove(name);
                _variables.Remove(name);
                variable.Dispose();
                throw;
            }
        }

        private static LocalizedString Copy(LocalizedString source)
        {
            var result = new LocalizedString
            {
                TableReference = source.TableReference,
                TableEntryReference = source.TableEntryReference,
                FallbackState = source.FallbackState,
                WaitForCompletion = source.WaitForCompletion,
                LocaleOverride = source.LocaleOverride,
                Arguments = source.Arguments == null ? null : new List<object>(source.Arguments)
            };
            // 参数列表独立复制，已有变量仍借用原实例，确保共享变量后续变化仍能参与官方格式化。
            foreach (var variable in (IEnumerable<KeyValuePair<string, IVariable>>)source)
            {
                result.Add(variable.Key, variable.Value);
            }
            return result;
        }

        void ILocalizationBinding.Refresh(Locale locale) => Refresh(locale);

        internal void Refresh(Locale locale)
        {
            if (IsDisposed)
            {
                return;
            }
            _locale = locale;
            ClearReference();
            IsReady = false;
            Error = null;
            _hasPendingValue = false;
            var generation = ++_generation;
            _session.NotifyChanged();
            try
            {
                _reference = Copy(_template);
                _changed = value =>
                {
                    if (IsDisposed || generation != _generation)
                    {
                        return;
                    }
                    _value = value;
                    Error = null;
                    IsReady = true;
                    _hasPendingValue = true;
                    _session.NotifyChanged();
                };
                // 缺译时官方策略可能正常交付空串，加载失败时则可能没有变化通知。分别跟踪交付标记和加载句柄的终态。
                _reference.StringChanged += _changed;
                var operation = _reference.CurrentLoadingOperationHandle;
                if (!operation.IsValid())
                {
                    if (!IsReady)
                    {
                        Fail(new InvalidOperationException("The String Table entry could not be loaded."));
                    }
                    return;
                }
                _monitor = Addressables.ResourceManager.Acquire(operation);
                _completed = result =>
                {
                    if (IsDisposed || generation != _generation)
                    {
                        return;
                    }
                    if (result.Status != AsyncOperationStatus.Succeeded)
                    {
                        Fail(result.OperationException ?? new InvalidOperationException("String Table loading failed."));
                    }
                    else if (!IsReady)
                    {
                        Fail(new FormatException("The String Table entry did not produce a localized value."));
                    }
                };
                if (_monitor.IsDone)
                {
                    _completed(_monitor);
                }
                else
                {
                    _monitor.Completed += _completed;
                }
            }
            catch (Exception error)
            {
                Fail(error);
            }
        }

        private void Fail(Exception error)
        {
            Error = error;
            IsReady = false;
            _hasPendingValue = false;
            _session.NotifyChanged();
        }

        void ILocalizationBinding.Commit()
        {
            if (IsDisposed || !IsReady || !_hasPendingValue)
            {
                return;
            }
            _hasPendingValue = false;
            try
            {
                _apply(_value);
            }
            catch (Exception error)
            {
                Fail(error);
            }
        }

        private void ClearReference()
        {
            var reference = _reference;
            _reference = null;
            if (_monitor.IsValid())
            {
                _monitor.Completed -= _completed;
                Addressables.Release(_monitor);
            }
            _monitor = default;
            _completed = null;
            if (reference != null)
            {
                reference.StringChanged -= _changed;
                _session.RetireReference(reference);
            }
            _changed = null;
        }

        /// <summary>解除当前官方引用和本方局部变量的监听，不清除外部模板或全局订阅。</summary>
        /// <remarks>即使个别变量注销失败，也会尝试其余清理。未清理完的绑定仍归会话管理，可再次释放。</remarks>
        /// <exception cref="InvalidOperationException">需要清理时未在会话创建线程调用。</exception>
        /// <exception cref="AggregateException">至少一项清理失败。</exception>
        public void Dispose()
        {
            if (_isCleanupComplete)
            {
                return;
            }
            _session.CheckThread();
            IsDisposed = true;
            ++_generation;
            List<Exception> errors = null;
            try
            {
                ClearReference();
            }
            catch (Exception error)
            {
                (errors ??= new List<Exception>()).Add(error);
            }
            foreach (var variable in _variables.Values)
            {
                try
                {
                    variable.Dispose();
                }
                catch (Exception error)
                {
                    (errors ??= new List<Exception>()).Add(error);
                }
            }
            try
            {
                ((IDisposable)_template).Dispose();
            }
            catch (Exception error)
            {
                (errors ??= new List<Exception>()).Add(error);
            }
            IsReady = false;
            if (errors != null)
            {
                throw new AggregateException(errors);
            }
            _isCleanupComplete = true;
            _session.Remove(this);
        }
    }
}
