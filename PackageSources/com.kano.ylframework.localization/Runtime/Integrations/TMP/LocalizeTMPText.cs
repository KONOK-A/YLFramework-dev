#if UNITY_6000_0_OR_NEWER || YL_LOCALIZATION_TMP
using TMPro;
using UnityEngine;
using UnityEngine.Localization;

namespace YLFramework.Localization
{
    /// <summary>为 TMP_Text 绑定官方本地化文本和可选字体。Unity 6 或启用 TMP 适配的工程才包含此组件。</summary>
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

        /// <summary>必填字符串模板。赋予同一实例会保留当前绑定，更换实例时按所属会话重新绑定。</summary>
        public LocalizedString StringReference
        {
            get => _stringReference;
            set => SetTemplate(ref _stringReference, value);
        }

        /// <summary>可选的 TMP 字体表项。留空沿用目标字体。自管或组会话会等字体与文本都就绪再交付。</summary>
        public LocalizedTmpFont FontReference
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
        protected override void RebindConfigured(LocalizationSession session) => CreateBindings(session);

        /// <inheritdoc/>
        protected override void RestoreValues() => _binding.Restore();
    }
}
#endif
