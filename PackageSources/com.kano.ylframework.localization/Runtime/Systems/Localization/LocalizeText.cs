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
        private readonly TextBinding<Text, Font> _binding = new(
            static label => label.text, static (label, value) => label.text = value,
            static label => label.font, static (label, value) => label.font = value);

        /// <summary>必填的官方字符串模板。赋予同一实例时保留当前绑定，更换实例时按所属会话重绑。</summary>
        public LocalizedString StringReference
        {
            get => _stringReference;
            set => SetTemplate(ref _stringReference, value);
        }

        /// <summary>可选的字体表项。留空沿用原字体。自管或组会话会等字体与文本都就绪再交付。</summary>
        public LocalizedFont FontReference
        {
            get => _fontReference;
            set => SetTemplate(ref _fontReference, value);
        }

        /// <summary>当前文本绑定，可在组配置回调中添加业务变量。尚未绑定或已解除时为 null。</summary>
        public LocalizedStringBinding StringBinding => _binding.StringBinding;

        /// <inheritdoc/>
        protected override void CreateBindings(LocalizationSession session) =>
            _binding.Bind(this, session, _stringReference, _fontReference);

        /// <inheritdoc/>
        protected internal override void RebindConfigured(LocalizationSession session) => CreateBindings(session);

        /// <inheritdoc/>
        protected override void RestoreValues() => _binding.Restore();
    }
}
