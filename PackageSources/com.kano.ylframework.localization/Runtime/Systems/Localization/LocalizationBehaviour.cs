using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Localization;

namespace YLFramework.Localization
{
    internal interface ILocalizationGroupOwner
    {
        void RequestRebind(LocalizationBehaviour member);
        bool Owns(LocalizationBehaviour member);
    }

    /// <summary>类型化表现绑定的共同生命周期；独立使用时自管会话，组内则借用组会话。</summary>
    public abstract class LocalizationBehaviour : MonoBehaviour
    {
        private readonly List<IDisposable> _bindings = new List<IDisposable>();
        private LocalizationSession _session;
        private int _bindingVersion;
        private int? _creatingVersion;
        private LocalizationSession _standalone;
        private MonoBehaviour _groupOwner;
        private Exception _error;

        /// <summary>配置或当前加载的错误。</summary>
        public Exception Error => _error ?? _session?.Error;

        /// <summary>当前所在消费者会话已就绪。</summary>
        public bool IsReady => _session != null && _session.IsReady;

        /// <summary>显式借用会话，替换本组件的旧绑定；不取得外部会话所有权。</summary>
        public void Bind(LocalizationSession session)
        {
            if (session == null)
            {
                throw new ArgumentNullException(nameof(session));
            }
            session.CheckActive();
            bool isActiveBeforeUnbind = isActiveAndEnabled;
            int version = ++_bindingVersion;
            Unbind();
            // 允许在启用前显式绑定，但恢复旧值期间发生的停用必须终止当前换绑。
            if (!this || (isActiveBeforeUnbind && !isActiveAndEnabled) || session.IsDisposed ||
                version != _bindingVersion || _session != null)
            {
                return;
            }
            _session = session;
            _error = null;
            var previousVersion = _creatingVersion;
            _creatingVersion = version;
            try
            {
                CreateBindings(session);
            }
            catch (Exception error)
            {
                if (IsCurrentBinding(session, version))
                {
                    Unbind();
                    if (version == _bindingVersion)
                    {
                        _error = error;
                    }
                }
                throw;
            }
            finally
            {
                _creatingVersion = previousVersion;
            }
        }

        internal bool IsBoundTo(LocalizationSession session) => session != null && ReferenceEquals(_session, session);

        // 同一借用会话可以被反复绑定，只有最新一轮能接管句柄或写回显示值。
        private bool IsCurrentBinding(LocalizationSession session, int version) =>
            version == _bindingVersion && IsBoundTo(session);

        /// <summary>归还本组件的绑定并恢复仍由本组件持有的显示值。</summary>
        public void Unbind()
        {
            if (_session == null && _standalone == null && _bindings.Count == 0)
            {
                return;
            }

            // 恢复显示值和释放句柄都可能重入 Bind。清理只处理进入本方法时持有的绑定。
            var bindings = _bindings.ToArray();
            _bindings.Clear();
            _session = null;
            var standalone = _standalone;
            _standalone = null;
            if (standalone != null)
            {
                standalone.Changed -= CommitStandalone;
            }

            List<Exception> errors = null;
            try
            {
                RestoreValues();
            }
            catch (Exception error)
            {
                (errors ??= new List<Exception>()).Add(error);
            }
            foreach (var binding in bindings)
            {
                try
                {
                    binding.Dispose();
                }
                catch (Exception error)
                {
                    (errors ??= new List<Exception>()).Add(error);
                }
            }
            try
            {
                standalone?.Dispose();
            }
            catch (Exception error)
            {
                (errors ??= new List<Exception>()).Add(error);
            }
            if (errors != null)
            {
                throw new AggregateException(errors);
            }
        }

        /// <summary>创建具体目标的绑定；通过 Own 登记返回的释放句柄。</summary>
        protected abstract void CreateBindings(LocalizationSession session);
        /// <summary>仅恢复仍等于最后一次本方写入的值，不能覆盖业务后续修改。</summary>
        protected abstract void RestoreValues();
        /// <summary>登记本轮绑定。创建期间发生重绑时，立即释放旧轮次迟到的句柄。</summary>
        protected void Own(IDisposable binding) => TryOwn(binding, _creatingVersion);

        private bool TryOwn(IDisposable binding, int? version)
        {
            if (version.HasValue && (!this || _session == null || version != _bindingVersion))
            {
                binding.Dispose();
                return false;
            }
            _bindings.Add(binding);
            return true;
        }

        /// <summary>替换模板引用。重复赋予同一实例时保留现有会话与变量。</summary>
        protected void SetTemplate<T>(ref T field, T value) where T : class
        {
            if (ReferenceEquals(field, value))
            {
                return;
            }
            field = value;
            Rebind();
        }

        /// <summary>在本轮加载之前应用配置回调中的模板变动。持有业务变量的组件须保留已登记的变量。</summary>
        protected internal virtual void RebindConfigured(LocalizationSession session) => Bind(session);

        /// <summary>引用通过属性被替换后，重新建立当前有效绑定。</summary>
        protected void Rebind()
        {
            if (!isActiveAndEnabled)
                return;
            if (FindGroup() is ILocalizationGroupOwner group)
            {
                group.RequestRebind(this);
                return;
            }
            var borrowed = _standalone == null ? _session : null;
            if (borrowed != null)
                Bind(borrowed);
            else
                StartStandalone();
        }

        internal MonoBehaviour FindGroup()
        {
            foreach (var component in GetComponentsInParent<MonoBehaviour>(true))
                if (component is ILocalizationGroupOwner group)
                    return group.Owns(this) ? component : null;
            return null;
        }

        private void StartStandalone()
        {
            Unbind();
            // 恢复属性的同步回调可能已接管绑定、停用组件或将其移入组内。
            if (!this || !isActiveAndEnabled || _session != null || _groupOwner)
            {
                return;
            }

            var session = new LocalizationSession { DeferDelivery = true };
            try
            {
                Bind(session);
            }
            finally
            {
                // 外层创建失败时，重入成功的新一轮仍可能在使用这个自管会话。
                if (IsBoundTo(session))
                {
                    _standalone = session;
                    _standalone.Changed += CommitStandalone;
                }
                else
                {
                    session.Dispose();
                }
            }
        }

        private void CommitStandalone()
        {
            if (_standalone != null && _standalone.IsReady)
                _standalone.Commit();
        }

        /// <summary>启用独立绑定，或通知最近的表现组重新收集参与者。</summary>
        protected virtual void OnEnable()
        {
            _groupOwner = FindGroup();
            if (_groupOwner is ILocalizationGroupOwner group)
                group.RequestRebind(this);
            else
            {
                try
                {
                    StartStandalone();
                }
                catch (Exception error)
                {
                    if (_session == null)
                    {
                        _error = error;
                    }
                    Debug.LogException(error, this);
                }
            }
        }

        /// <summary>停用后不保留本组件监听或资源引用。</summary>
        protected virtual void OnDisable()
        {
            var previous = _groupOwner;
            _groupOwner = null;
            Unbind();
            if (previous && previous is ILocalizationGroupOwner group)
                group.RequestRebind(this);
        }

        /// <summary>成员移出组时立即撤销旧所有权，不能让旧面板继续等待或写入新层级。</summary>
        protected virtual void OnTransformParentChanged()
        {
            if (!Application.isPlaying || !isActiveAndEnabled)
                return;
            var current = FindGroup();
            if (current == _groupOwner)
                return;
            var previous = _groupOwner;
            _groupOwner = current;
            Unbind();
            if (previous && previous is ILocalizationGroupOwner oldGroup)
                oldGroup.RequestRebind(this);
            if (current is ILocalizationGroupOwner group)
            {
                group.RequestRebind(this);
            }
            else if (_session == null)
            {
                try
                {
                    StartStandalone();
                }
                catch (Exception error)
                {
                    if (_session == null)
                    {
                        _error = error;
                    }
                    Debug.LogException(error, this);
                }
            }
        }

        /// <summary>管理同一标签的文本、可选字体和恢复顺序，具体 UI 适配器只提供属性访问。</summary>
        protected sealed class TextBinding<TLabel, TFont>
            where TLabel : Component
            where TFont : UnityEngine.Object
        {
            private readonly Func<TLabel, string> _readText;
            private readonly Action<TLabel, string> _writeText;
            private readonly Func<TLabel, TFont> _readFont;
            private readonly Action<TLabel, TFont> _writeFont;
            private TLabel _target;
            private string _originalText;
            private string _lastText;
            private TFont _originalFont;
            private TFont _lastFont;
            private bool _hasWrittenText;
            private bool _hasWrittenFont;
            private IDisposable _fontBinding;

            public TextBinding(Func<TLabel, string> readText, Action<TLabel, string> writeText,
                Func<TLabel, TFont> readFont, Action<TLabel, TFont> writeFont)
            {
                _readText = readText;
                _writeText = writeText;
                _readFont = readFont;
                _writeFont = writeFont;
            }

            public LocalizedStringBinding StringBinding
            {
                get; private set;
            }

            public void Bind(LocalizationBehaviour owner, LocalizationSession session, LocalizedString textReference,
                LocalizedAsset<TFont> fontReference)
            {
                // 恢复旧文本可能同步重绑。先完成旧字体的恢复，再记录新一轮初值。
                int version = owner._creatingVersion ?? owner._bindingVersion;
                if (!owner.IsCurrentBinding(session, version))
                {
                    return;
                }
                RestoreFont();
                if (!owner || !owner.IsCurrentBinding(session, version))
                {
                    return;
                }

                if (StringBinding != null)
                {
                    // 尚未激活加载，保留回调刚配置的业务变量及其注销句柄。
                    StringBinding.ReplaceTemplate(textReference);
                    if (_fontBinding != null)
                    {
                        _fontBinding.Dispose();
                        owner._bindings.Remove(_fontBinding);
                        _fontBinding = null;
                    }
                }
                _target = owner.GetComponent<TLabel>();
                _originalText = _readText(_target);
                _originalFont = _readFont(_target);
                if (fontReference != null && !fontReference.IsEmpty)
                {
                    var fontBinding = session.BindAsset(fontReference, font =>
                    {
                        if (!CanApply())
                        {
                            return;
                        }
                        _hasWrittenFont = true;
                        _lastFont = font;
                        _writeFont(_target, font);
                    });
                    if (!owner.TryOwn(fontBinding, version))
                    {
                        return;
                    }
                    _fontBinding = fontBinding;
                }
                if (StringBinding != null)
                {
                    return;
                }
                var stringBinding = session.BindString(textReference, text =>
                {
                    if (!CanApply())
                    {
                        return;
                    }
                    _hasWrittenText = true;
                    _lastText = text;
                    _writeText(_target, text);
                });
                if (owner.TryOwn(stringBinding, version))
                {
                    StringBinding = stringBinding;
                }

                bool CanApply() =>
                    owner && owner.isActiveAndEnabled && _target && owner.IsCurrentBinding(session, version);
            }

            public void Restore()
            {
                // 两种标签的 setter 都会触发同步通知。写回后不能再清空回调建立的新绑定。
                StringBinding = null;
                _fontBinding = null;
                bool restoreText = _hasWrittenText && _target && _readText(_target) == _lastText;
                _hasWrittenText = false;
                if (restoreText)
                {
                    _writeText(_target, _originalText);
                }
                if (StringBinding == null)
                {
                    RestoreFont();
                }
            }

            private void RestoreFont()
            {
                bool restoreFont = _hasWrittenFont && _target && _readFont(_target) == _lastFont;
                _hasWrittenFont = false;
                if (restoreFont)
                {
                    _writeFont(_target, _originalFont);
                }
            }
        }
    }
}
