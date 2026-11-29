using UnityEngine;
using UnityEngine.UI;
using YLFramework.Core;

namespace YLFramework.Samples.BasicPanels
{
    public readonly struct RecordPanelArgs
    {
        public string Title
        {
            get;
        }
        public string Description
        {
            get;
        }
        public bool IsRecordA
        {
            get;
        }

        public RecordPanelArgs(string title, string description, bool isRecordA)
        {
            Title = title;
            Description = description;
            IsRecordA = isRecordA;
        }
    }

    public sealed class RecordPanel : Panel<RecordPanelArgs>
    {
        [SerializeField] private Text title;
        [SerializeField] private Text description;
        [SerializeField] private Text callbackResult;
        [SerializeField] private Button presentButton;
        [SerializeField] private Button staleCallbackButton;

        private BasicPanelsDemo Demo => ((BasicPanelsDemo.SampleModule)Module).Demo;

        protected override void OnOpen(RecordPanelArgs args)
        {
            title.text = args.Title;
            description.text = args.Description;
            callbackResult.text = args.IsRecordA ? "A's close callback is saved." : "B is open.";
            presentButton.interactable = args.IsRecordA;
            staleCallbackButton.interactable = !args.IsRecordA;
        }

        public void PresentRecordB()
        {
            if (IsLoaded && !IsInputBlocked)
            {
                Demo.PresentRecordB();
            }
        }

        public void RunSavedCallback()
        {
            if (IsLoaded && !IsInputBlocked)
            {
                callbackResult.text = $"A's saved close callback returned {Demo.TryCloseRecordA()}.";
            }
        }

        public void CloseCurrent()
        {
            if (IsLoaded && !IsInputBlocked)
            {
                var demo = Demo;
                demo.ReportClosed(CaptureHandle().TryClose());
            }
        }
    }
}
