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

        public ColorSelectorArgs(Color initial, Action<Color> changed = null)
        {
            Initial = initial;
            Changed = changed;
        }
    }

    /// <summary>按需打开的取色工具窗口；复用 Core 的 Module/Panel 生命周期，不创建全局 UI Manager。</summary>
    public sealed class ColorSelectorWindow : Panel<ColorSelectorArgs>
    {
        [SerializeField] private ColorSelector selector;
        [SerializeField] private Button closeButton;
        /// <summary>读取已绑定选择器的当前颜色，不启动会话或触发颜色通知。</summary>
        public Color CurrentColor => selector.CurrentColor;

        /// <summary>每次打开都按本次参数开始取色会话。</summary>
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
