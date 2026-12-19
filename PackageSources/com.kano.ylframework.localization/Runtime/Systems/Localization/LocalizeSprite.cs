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
        [SerializeField] private LocalizedSprite _spriteReference = new LocalizedSprite();
        private Image _target;
        private Sprite _original;
        private Sprite _last;
        private bool _wroteValue;

        /// <summary>官方 Sprite 模板。</summary>
        public LocalizedSprite SpriteReference
        {
            get => _spriteReference;
            set
            {
                _spriteReference = value;
                Rebind();
            }
        }

        /// <inheritdoc/>
        protected override void CreateBindings(LocalizationSession session)
        {
            _target = GetComponent<Image>();
            _original = _target.sprite;
            Own(session.BindAsset(_spriteReference, value =>
            {
                if (!this || !isActiveAndEnabled || !_target || !IsBoundTo(session))
                {
                    return;
                }
                _wroteValue = true;
                _target.sprite = _last = value;
            }));
        }

        /// <inheritdoc/>
        protected override void RestoreValues()
        {
            bool restore = _wroteValue && _target && _target.sprite == _last;
            _wroteValue = false;
            if (restore)
            {
                _target.sprite = _original;
            }
        }
    }
}
