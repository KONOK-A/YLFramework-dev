using UnityEngine;
using UnityEngine.UI;
using YLFramework.Core;

namespace YLFramework.Samples.BasicPanels
{
    public sealed class GuidePanel : Panel
    {
        [SerializeField] private Text description;

        protected override void OnOpen()
        {
            description.text = "Open A, then present B in the same window. A's saved close callback returns False. " +
                "The current record can still be closed.";
        }

        public void CloseGuide()
        {
            if (IsLoaded && !IsInputBlocked)
            {
                CaptureHandle().TryClose();
            }
        }
    }
}
