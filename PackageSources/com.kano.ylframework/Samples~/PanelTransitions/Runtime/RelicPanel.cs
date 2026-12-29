using UnityEngine;
using UnityEngine.UI;
using YLFramework.Actions;
using YLFramework.Core;

namespace YLFramework.Samples.PanelTransitions
{
    /// <summary>在窗口自己的内容层播放进退场动作，独占的星环特效只在窗口可见时运行。</summary>
    public sealed class RelicPanel : Panel<int>
    {
        [SerializeField] private CanvasGroup content;
        [SerializeField] private RectTransform orbit;
        [SerializeField] private Text edition;

        private ActionHandle _motion;

        /// <summary>每次展示都中断旧动画，从相同位置重新入场。此时不关闭或重开窗口。</summary>
        /// <param name="args">主模块本次展示的序号，从 1 开始。</param>
        protected override void OnOpen(int args)
        {
            ResetMotion();
            edition.text = $"RELIC   /   {args:000}";
            SetOrbit(IsVisible);
            _motion = ActionKit.Lerp(0f, 1f, 0.45f, ApplyPose).Start(this);
            _motion.SetUpdateMode(ActionUpdateModes.UnscaledDeltaTime);
        }

        internal void Exit()
        {
            if (!IsLoaded || IsInputBlocked)
            {
                return;
            }

            PanelHandle display = CaptureHandle();
            _motion.Cancel();
            _motion = ActionKit.Lerp(content.alpha, 0f, 0.7f, ApplyPose)
                .Start(this, () => display.TryClose());
            _motion.SetUpdateMode(ActionUpdateModes.UnscaledDeltaTime);
        }

        private void ApplyPose(float progress)
        {
            var card = (RectTransform)content.transform;
            content.alpha = progress;
            float eased = 1f - (1f - progress) * (1f - progress);
            card.localScale = Vector3.one * Mathf.Lerp(0.82f, 1f, eased);
            card.anchoredPosition = Vector2.down * Mathf.Lerp(90f, 0f, eased);
        }

        private void Update()
        {
            if (orbit.gameObject.activeInHierarchy)
            {
                orbit.Rotate(0f, 0f, 30f * Time.unscaledDeltaTime);
            }
        }

        /// <summary>恢复可见时重新启用星环，基类钩子为空。</summary>
        protected override void Visible() => SetOrbit(true);

        /// <summary>隐藏或受完整覆盖时停止星环，保留展示。基类钩子为空。</summary>
        protected override void Invisible() => SetOrbit(false);

        /// <summary>组件重新启用时按当前可见性恢复星环，基类钩子为空。</summary>
        protected override void OnViewEnabled() => SetOrbit(IsVisible);

        /// <summary>停用时中断动作并复位。取消动作不会触发完成回调。</summary>
        protected override void OnViewDisabled() => ResetMotion();

        /// <summary>包括打开回滚在内，退出会话时确保自有动作和特效已停止。</summary>
        protected override void OnRemove() => ResetMotion();

        private void SetOrbit(bool isVisible)
        {
            if (orbit)
            {
                orbit.gameObject.SetActive(isVisible && isActiveAndEnabled);
            }
        }

        private void ResetMotion()
        {
            _motion.Cancel();
            _motion = default;
            if (content)
            {
                ApplyPose(1f);
            }
            SetOrbit(false);
            if (orbit)
            {
                orbit.localRotation = Quaternion.identity;
            }
        }
    }
}
