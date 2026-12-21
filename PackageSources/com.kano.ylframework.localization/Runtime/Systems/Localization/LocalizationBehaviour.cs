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

    /// <summary>在 Unity 主线程管理一个显示组件的本地化绑定。独立使用时自管会话，组内借用组会话。</summary>
    /// <remarks>派生类通过 <see cref="CreateBindings"/> 建立本轮订阅，通过 <see cref="RestoreValues"/> 仅恢复仍由自己控制的值。
    /// 显示属性的 setter 可能同步触发换绑或停用，写回后不要覆盖回调建立的新绑定。</remarks>
    public abstract class LocalizationBehaviour : MonoBehaviour
    {
        private readonly List<IDisposable> _bindings = new List<IDisposable>();
        private LocalizationSession _session;
        private int _bindingVersion;
        private int? _creatingVersion;
        private LocalizationSession _standalone;
        private MonoBehaviour _groupOwner;
        private Exception _error;

        /// <summary>最近的绑定配置错误或当前会话错误，没有已知错误时为 null。</summary>
        public Exception Error => _error ?? _session?.Error;

        /// <summary>所绑定的会话是否已就绪。组内其他成员正在加载时也为 false，不表示布局已经刷新。</summary>
        public bool IsReady => _session != null && _session.IsReady;

        /// <summary>显式借用会话，替换本组件的旧绑定；不取得外部会话所有权。</summary>
        /// <param name="session">由外部持有的有效会话。允许在组件启用前显式绑定。</param>
        /// <remarks>先恢复旧显示并释放原绑定。若期间发生重绑或停用，旧调用不继续。创建失败时尝试清理本轮并传播异常。</remarks>
        /// <exception cref="ArgumentNullException">会话为 null。</exception>
        /// <exception cref="ObjectDisposedException">传入的会话已释放。</exception>
        /// <exception cref="InvalidOperationException">未在会话创建线程调用。</exception>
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
        /// <remarks>先恢复显示值，再依次释放绑定和自管会话。外部会话仍由创建者释放，重复解除无操作。</remarks>
        /// <exception cref="AggregateException">恢复或清理时发生错误，已尝试其余清理。</exception>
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
        /// <param name="session">本次已登记的会话。在其中创建绑定，记录原显示值，不要自行释放会话。</param>
        protected abstract void CreateBindings(LocalizationSession session);
        /// <summary>在原会话已从组件解除、旧句柄尚未释放时恢复显示。仅恢复仍等于本方最后写入的值。</summary>
        protected abstract void RestoreValues();
        /// <summary>登记本轮绑定。创建期间发生重绑时，立即释放旧轮次迟到的句柄。</summary>
        /// <param name="binding">由当前组件负责释放的非空句柄，不能传入借用的会话本身。</param>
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
        /// <typeparam name="T">按对象身份比较的引用模板类型。</typeparam>
        /// <param name="field">派生组件持有的模板字段。</param>
        /// <param name="value">新的模板引用，必填项在建立绑定时校验。</param>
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
        /// <param name="session">正在配置且尚未激活加载的本轮会话。</param>
        /// <remarks>基类调用 Bind 完整换绑。需要保留本轮变量时应自行替换模板，避免调用基类拆除已有订阅。</remarks>
        protected internal virtual void RebindConfigured(LocalizationSession session) => Bind(session);

        /// <summary>在启用时请求所属组重绑，或重用显式借入的会话，独立组件则重建自管会话。</summary>
        protected void Rebind()
        {
            if (!isActiveAndEnabled)
            {
                return;
            }
            if (FindGroup() is ILocalizationGroupOwner group)
            {
                group.RequestRebind(this);
                return;
            }
            var borrowed = _standalone == null ? _session : null;
            if (borrowed != null)
            {
                Bind(borrowed);
            }
            else
            {
                StartStandalone();
            }
        }

        internal MonoBehaviour FindGroup()
        {
            foreach (var component in GetComponentsInParent<MonoBehaviour>(true))
            {
                if (component is ILocalizationGroupOwner group)
                {
                    return group.Owns(this) ? component : null;
                }
            }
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
            {
                _standalone.Commit();
            }
        }

        /// <summary>启用时通知最近的所属组，未归组时尝试建立独立绑定。重写时先准备好目标和模板，再调用基类。</summary>
        protected virtual void OnEnable()
        {
            _groupOwner = FindGroup();
            if (_groupOwner is ILocalizationGroupOwner group)
            {
                group.RequestRebind(this);
            }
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

        /// <summary>解除绑定并通知原组移除此成员。重写时应调用基类，保留显示目标供恢复原值。</summary>
        protected virtual void OnDisable()
        {
            var previous = _groupOwner;
            _groupOwner = null;
            Unbind();
            if (previous && previous is ILocalizationGroupOwner group)
            {
                group.RequestRebind(this);
            }
        }

        /// <summary>播放中父级变动时切换绑定归属。重写时调用基类，避免旧组继续等待已移出的组件。</summary>
        protected virtual void OnTransformParentChanged()
        {
            if (!Application.isPlaying || !isActiveAndEnabled)
            {
                return;
            }
            var current = FindGroup();
            if (current == _groupOwner)
            {
                return;
            }
            var previous = _groupOwner;
            _groupOwner = current;
            Unbind();
            if (previous && previous is ILocalizationGroupOwner oldGroup)
            {
                oldGroup.RequestRebind(this);
            }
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
        /// <typeparam name="TLabel">与本地化组件挂在同一对象上的文本组件类型。</typeparam>
        /// <typeparam name="TFont">该文本组件使用的 Unity 字体资产类型。</typeparam>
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

            /// <summary>为同一个显示目标保存文本与字体的访问方式。每个组件应持有独立实例。</summary>
            /// <param name="readText">读取当前文本，用于记录初值和检查是否仍可恢复。</param>
            /// <param name="writeText">写入译文或恢复原文。</param>
            /// <param name="readFont">读取当前字体，用于记录初值和检测外部修改。</param>
            /// <param name="writeFont">切换字体或恢复原字体。</param>
            public TextBinding(Func<TLabel, string> readText, Action<TLabel, string> writeText,
                Func<TLabel, TFont> readFont, Action<TLabel, TFont> writeFont)
            {
                _readText = readText;
                _writeText = writeText;
                _readFont = readFont;
                _writeFont = writeFont;
            }

            /// <summary>本轮持有的字符串绑定，可用于登记局部变量。尚未建立或恢复后为 null。</summary>
            public LocalizedStringBinding StringBinding
            {
                get; private set;
            }

            /// <summary>为当前轮次建立文本与可选字体绑定。配置阶段更换模板时保留已登记的字符串变量。</summary>
            /// <param name="owner">持有此辅助对象的本地化组件，须与目标标签位于同一对象。</param>
            /// <param name="session">组件正在使用的会话，已失效的轮次不再接管新绑定。</param>
            /// <param name="textReference">必须已选择字符串表项的模板。</param>
            /// <param name="fontReference">可选的字体模板，null 或空引用沿用原字体。</param>
            /// <exception cref="ArgumentNullException">文本模板为 null。</exception>
            /// <exception cref="ArgumentException">文本模板为空或替换后的局部变量名冲突。</exception>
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

            /// <summary>仅恢复仍由本轮写入的文本和字体。恢复文本期间若已重绑，保留新绑定，由组件释放旧句柄。</summary>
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
