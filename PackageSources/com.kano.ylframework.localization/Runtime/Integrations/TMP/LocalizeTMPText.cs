#if UNITY_6000_0_OR_NEWER || YL_LOCALIZATION_TMP
using TMPro;
using UnityEngine;
using UnityEngine.Localization;

namespace YLFramework.Localization
{
    /// <summary>TMP 文本和字体的强类型绑定，不要求消费者为 text/font 反射成员添加保留规则。</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(TMP_Text))]
    [AddComponentMenu("YLFramework/本地化/Localize TMP Text")]
    public sealed class LocalizeTMPText : LocalizationBehaviour
    {
        [Tooltip("选择要显示的官方字符串表项。")]
        [SerializeField] private LocalizedString _stringReference = new LocalizedString();
        [Tooltip("可选，留空时沿用原 TMP 字体。")]
        [SerializeField] private LocalizedTmpFont _fontReference = new LocalizedTmpFont();
        private readonly TextBinding<TMP_Text, TMP_FontAsset> _binding = new(
            static label => label.text, static (label, value) => label.text = value,
            static label => label.font, static (label, value) => label.font = value);

        /// <summary>官方字符串模板。</summary>
        public LocalizedString StringReference
        {
            get => _stringReference;
            set => SetTemplate(ref _stringReference, value);
        }

        /// <summary>可选官方 TMP 字体模板。</summary>
        public LocalizedTmpFont FontReference
        {
            get => _fontReference;
            set => SetTemplate(ref _fontReference, value);
        }

        /// <summary>本轮字符串绑定，可在组配置回调中连接业务变量。</summary>
        public LocalizedStringBinding StringBinding => _binding.StringBinding;

        /// <inheritdoc/>
        protected override void CreateBindings(LocalizationSession session) =>
            _binding.Bind(this, session, _stringReference, _fontReference);

        /// <inheritdoc/>
        protected override void RebindConfigured(LocalizationSession session) => CreateBindings(session);

        /// <inheritdoc/>
        protected override void RestoreValues() => _binding.Restore();
    }
}
#endif
