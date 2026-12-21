using UnityEngine;
using UnityEngine.UI;
using YLFramework.Core;

namespace YLFramework.Samples.BasicPanels
{
    /// <summary>不需要展示参数的窗口，直接用预制体绑定的文本控件显示示例步骤。</summary>
    public sealed class GuidePanel : Panel
    {
        [SerializeField] private Text description;

        /// <summary>每次打开时显示操作步骤。无参 Panel 的默认实现为空。</summary>
        protected override void OnOpen()
        {
            description.text = "Open A, then present B in the same window. A's saved close callback returns False. " +
                "The current record can still be closed.";
        }

        /// <summary>响应关闭按钮，只在窗口仍加载且允许输入时尝试关闭本次展示。</summary>
        public void CloseGuide()
        {
            if (IsLoaded && !IsInputBlocked)
            {
                CaptureHandle().TryClose();
            }
        }
    }
}
