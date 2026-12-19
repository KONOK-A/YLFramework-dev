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

        /// <summary>官方字符串模板；替换时重建本组件绑定。</summary>
        public LocalizedString StringReference
        {
            get => _stringReference;
            set => SetTemplate(ref _stringReference, value);
        }

        /// <summary>可选官方字体引用；为空则保留 Text 原字体。</summary>
        public LocalizedFont FontReference
        {
            get => _fontReference;
            set => SetTemplate(ref _fontReference, value);
        }

        /// <summary>本轮私有字符串绑定，用于配置业务局部变量。</summary>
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
