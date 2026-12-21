using System;
using UnityEngine;
using UnityEngine.UI;
using YLFramework.Core;

namespace YLFramework.UI
{
    /// <summary>取色窗口的初始颜色和本次会话的颜色回调。</summary>
    public readonly struct ColorSelectorArgs
    {
        /// <summary>打开窗口时交给选择器的初始颜色。</summary>
        public Color Initial
        {
            get;
        }
        /// <summary>本次会话的同步颜色回调，可为 null。</summary>
        public Action<Color> Changed
        {
            get;
        }

        /// <summary>保存一次开窗的初始颜色和回调，颜色在开始会话时校验。</summary>
        /// <param name="initial">有限的初值，RGB 分量范围为 0 到 1，alpha 在取色时保持不变。</param>
        /// <param name="changed">颜色改变时同步接收新值的回调，默认不监听。初始化不会触发回调。</param>
        public ColorSelectorArgs(Color initial, Action<Color> changed = null)
        {
            Initial = initial;
            Changed = changed;
        }
    }

    /// <summary>由 Module 打开的取色面板，重开时替换初值与回调，移除时结束会话。</summary>
    public sealed class ColorSelectorWindow : Panel<ColorSelectorArgs>
    {
        [SerializeField] private ColorSelector selector;
        [SerializeField] private Button closeButton;
        /// <summary>读取已绑定选择器的当前颜色，不启动会话或触发颜色通知。</summary>
        public Color CurrentColor => selector.CurrentColor;

        /// <summary>每次打开都按本次参数重新开始取色，替换旧回调。</summary>
        /// <param name="args">本次会话使用的初始颜色和可选回调。</param>
        /// <exception cref="InvalidOperationException">缺少选择器或关闭按钮绑定。</exception>
        /// <exception cref="ArgumentException">初始颜色非有限或 RGB 分量超出 0 到 1。</exception>
        protected override void OnOpen(ColorSelectorArgs args)
        {
            if (!selector || !closeButton)
            {
                throw new InvalidOperationException("ColorSelectorWindow requires selector and close button bindings.");
            }

            selector.BeginSession(args.Initial, args.Changed);
        }

        /// <summary>仅在窗口已加载且输入未被阻挡时响应关闭按钮。</summary>
        private void CloseFromButton()
        {
            if (IsLoaded && !IsInputBlocked)
            {
                Close();
            }
        }
        /// <summary>开放表现事件时订阅关闭按钮，与停止表现时的退订配对。</summary>
        protected override void OnViewEnabled() => closeButton.onClick.AddListener(CloseFromButton);
        /// <summary>停止表现事件时撤销关闭按钮订阅，不在此结束取色会话。</summary>
        protected override void OnViewDisabled()
        {
            if (closeButton)
            {
                closeButton.onClick.RemoveListener(CloseFromButton);
            }
        }
        /// <summary>窗口会话退出或加载回滚时结束取色会话，解除选择器对调用方回调的持有。</summary>
        protected override void OnRemove()
        {
            if (selector)
            {
                selector.EndSession();
            }
        }
    }
}
