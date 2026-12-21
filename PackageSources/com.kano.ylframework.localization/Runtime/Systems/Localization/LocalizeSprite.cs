using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.UI;

namespace YLFramework.Localization
{
    /// <summary>UGUI Image 的官方 Sprite 绑定，资产由 Localization/Addressables 管理。</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Image))]
    [AddComponentMenu("YLFramework/本地化/Localize Sprite")]
    public sealed class LocalizeSprite : LocalizationBehaviour
    {
        [Tooltip("选择要显示的官方资产表 Sprite 项。")]
        [SerializeField] private LocalizedSprite spriteReference = new LocalizedSprite();
        private Image _target;
        private Sprite _original;
        private Sprite _last;
        private bool _hasWrittenSprite;

        /// <summary>必填的 Sprite 表项。相同实例不会触发重绑，解除时仅在仍显示本方最后写入的图片时恢复原图。</summary>
        public LocalizedSprite SpriteReference
        {
            get => spriteReference;
            set => SetTemplate(ref spriteReference, value);
        }

        /// <inheritdoc/>
        protected override void CreateBindings(LocalizationSession session)
        {
            _target = GetComponent<Image>();
            _original = _target.sprite;
            Own(session.BindAsset(spriteReference, value =>
            {
                if (!this || !isActiveAndEnabled || !_target || !IsBoundTo(session))
                {
                    return;
                }
                _hasWrittenSprite = true;
                _target.sprite = _last = value;
            }));
        }

        /// <inheritdoc/>
        protected override void RestoreValues()
        {
            bool shouldRestoreSprite = _hasWrittenSprite && _target && _target.sprite == _last;
            _hasWrittenSprite = false;
            if (shouldRestoreSprite)
            {
                _target.sprite = _original;
            }
        }
    }
}
