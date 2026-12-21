using UnityEngine;

namespace YLFramework.Actions
{
    /// <summary>通过共享画布遮罩调整透明度的屏幕过渡动作。</summary>
    /// <remarks>
    /// 请在 Unity 主线程执行，提供可用的画布及 colorImage 绑定；无场景画布时按资源键 <c>ActionKit/ScreenTransitionCanvas</c> 加载。
    /// 所有过渡共用同一遮罩，不保证并行执行互不影响。取消不触发正常完成，也不会自动应用目标透明度。
    /// 回收后恢复黑色、透明度 0 到 0 和一秒时长；Reset 只重置本轮执行状态，保留用于重复执行的配置。
    /// </remarks>
    public class ScreenTransitionFade : AbstractAction<ScreenTransitionFade>
    {
        private Color _color = UnityEngine.Color.black;
        private float _fromAlpha = 0;
        private float _toAlpha = 0;
        private float _duration = 1.0f;
        private float _currentSeconds = 0;

        /// <summary>设置启动时应用的遮罩颜色。</summary>
        /// <param name="color">使用 RGB 分量，透明度由 FromAlpha 和 ToAlpha 单独控制。</param>
        /// <returns>当前过渡动作，可继续配置。</returns>
        public ScreenTransitionFade Color(Color color)
        {
            _color = color;
            return this;
        }

        /// <summary>设置动作启动时立即写入的透明度。</summary>
        /// <param name="alpha">通常取 0 到 1，0 表示透明，1 表示不透明。</param>
        /// <returns>当前过渡动作，可继续配置。</returns>
        public ScreenTransitionFade FromAlpha(float alpha)
        {
            _fromAlpha = alpha;
            return this;
        }

        /// <summary>设置正常完成时的目标透明度。</summary>
        /// <param name="alpha">通常取 0 到 1。取消时不强制应用该值。</param>
        /// <returns>当前过渡动作，可继续配置。</returns>
        public ScreenTransitionFade ToAlpha(float alpha)
        {
            _toAlpha = alpha;
            return this;
        }

        /// <summary>设置过渡时长，按执行器提供的时间增量累计。</summary>
        /// <param name="duration">有限的秒数。非正时在启动后的首次更新结束。</param>
        /// <returns>当前过渡动作，可继续配置。</returns>
        /// <exception cref="System.ArgumentOutOfRangeException">时长为 NaN 或无穷大。</exception>
        public ScreenTransitionFade Duration(float duration)
        {
            ActionKit.ValidateDuration(duration, nameof(duration));
            _duration = duration;
            return this;
        }

        /// <summary>启动时应用遮罩颜色与起始透明度，并重置累计时间。</summary>
        public override void OnStart()
        {
            ScreenTransitionCanvas.Instance.colorImage.color = _color;
            SetAlpha(_fromAlpha);
            _currentSeconds = 0;
        }

        /// <summary>按时间增量推进透明度，到达时长时标记完成。</summary>
        /// <param name="dt">本次执行的时间增量，单位为秒。</param>
        public override void OnExecute(float dt)
        {
            if (_duration <= 0)
            {
                this.Finish();
                return;
            }
            _currentSeconds += dt;
            var alpha = Mathf.Lerp(_fromAlpha, _toAlpha, _currentSeconds / _duration);
            SetAlpha(alpha);
            if (_currentSeconds >= _duration)
            {
                this.Finish();
            }
        }

        /// <summary>回收前恢复配置与进度的默认值，不修改共享遮罩的显示状态。</summary>
        protected override void OnDeinit()
        {
            _color = UnityEngine.Color.black;
            _fromAlpha = 0;
            _toAlpha = 0;
            _duration = 1.0f;
            _currentSeconds = 0;
        }

        /// <summary>正常完成时将遮罩透明度设为目标值。</summary>
        public override void OnFinish() => SetAlpha(_toAlpha);

        /// <summary>保留共享遮罩的 RGB 颜色，只写入本次透明度。</summary>
        private static void SetAlpha(float alpha)
        {
            var image = ScreenTransitionCanvas.Instance.colorImage;
            var color = image.color;
            color.a = alpha;
            image.color = color;
        }
    }
}
