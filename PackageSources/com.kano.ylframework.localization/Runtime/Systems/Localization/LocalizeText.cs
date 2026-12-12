using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.UI;

namespace YLFramework.Localization
{
    /// <summary>UGUI Text 的官方字符串及可选字体绑定，无反射或 ResourceImage 依赖。</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Text))]
    [AddComponentMenu("YLFramework/本地化/Localize Text")]
    public sealed class LocalizeText : LocalizationBehaviour
    {
        [Tooltip("选择要显示的官方字符串表项。")]
        [SerializeField] private LocalizedString _stringReference = new LocalizedString();
        [Tooltip("可选，留空时沿用原字体。")]
        [SerializeField] private LocalizedFont _fontReference = new LocalizedFont();
        private Text _target;
        private string _originalText;
        private string _lastText;
        private Font _originalFont;
        private Font _lastFont;
        private bool _wroteText;
        private bool _wroteFont;

        /// <summary>官方字符串模板；替换时重建本组件绑定。</summary>
        public LocalizedString StringReference
        {
            get => _stringReference;
            set
            {
                _stringReference = value;
                Rebind();
            }
        }

        /// <summary>可选官方字体引用；为空则保留 Text 原字体。</summary>
        public LocalizedFont FontReference
        {
            get => _fontReference;
            set
            {
                _fontReference = value;
                Rebind();
            }
        }

        /// <summary>本轮私有字符串绑定，用于配置业务局部变量。</summary>
        public LocalizedStringBinding StringBinding
        {
            get; private set;
        }

        /// <inheritdoc/>
        protected override void CreateBindings(LocalizationSession session)
        {
            // 恢复旧文本期间可能同步重绑。先完成尚未处理的字体恢复，再记录本轮初值。
            RestoreFont();
            if (!IsBoundTo(session))
            {
                return;
            }

            _target = GetComponent<Text>();
            _originalText = _target.text;
            _originalFont = _target.font;
            if (_fontReference != null && !_fontReference.IsEmpty)
            {
                Own(session.BindAsset(_fontReference, font =>
                {
                    if (!this || !isActiveAndEnabled || !_target || !IsBoundTo(session))
                    {
                        return;
                    }
                    _wroteFont = true;
                    _target.font = _lastFont = font;
                }));
            }
            StringBinding = session.BindString(_stringReference, value =>
            {
                if (!this || !isActiveAndEnabled || !_target || !IsBoundTo(session))
                {
                    return;
                }
                _wroteText = true;
                _target.text = _lastText = value;
            });
            Own(StringBinding);
        }

        /// <inheritdoc/>
        protected override void RestoreValues()
        {
            // UGUI 的属性赋值会同步通知监听者，不能在回调之后再清空新绑定。
            StringBinding = null;
            bool restoreText = _wroteText && _target && _target.text == _lastText;
            _wroteText = false;
            if (restoreText)
            {
                _target.text = _originalText;
            }
            if (StringBinding == null)
            {
                RestoreFont();
            }
        }

        private void RestoreFont()
        {
            bool restoreFont = _wroteFont && _target && _target.font == _lastFont;
            _wroteFont = false;
            if (restoreFont)
            {
                _target.font = _originalFont;
            }
        }
    }
}
