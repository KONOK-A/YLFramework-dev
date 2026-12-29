using UnityEngine;
using UnityEngine.UI;
using YLFramework.Core;

namespace YLFramework.Samples.PanelTransitions
{
    /// <summary>由主模块打开的全屏遮挡窗口。关闭后底层预览恢复运行。</summary>
    public sealed class CoverPanel : Panel
    {
        [SerializeField] private Button returnButton;

        /// <summary>每个实例只注册一次返回按钮，基类钩子为空。</summary>
        protected override void Awake()
        {
            returnButton.onClick.AddListener(Return);
        }

        private void Return()
        {
            if (IsLoaded && !IsInputBlocked)
            {
                CaptureHandle().TryClose();
            }
        }
    }
}
