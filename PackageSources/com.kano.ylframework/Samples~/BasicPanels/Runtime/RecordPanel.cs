using UnityEngine;
using UnityEngine.UI;
using YLFramework.Core;

namespace YLFramework.Samples.BasicPanels
{
    /// <summary>一次展示所需的文字和按钮状态。重新打开窗口时传入新的值。</summary>
    public readonly struct RecordPanelArgs
    {
        /// <summary>标识当前记录的标题。</summary>
        public string Title
        {
            get;
        }
        /// <summary>引导用户完成本步操作的说明。</summary>
        public string Description
        {
            get;
        }
        /// <summary>为 true 时允许切换到 B，为 false 时允许执行之前为 A 保存的回调。</summary>
        public bool IsRecordA
        {
            get;
        }

        /// <summary>为一条记录准备展示参数。</summary>
        /// <param name="title">本次窗口标题。</param>
        /// <param name="description">本次操作说明。</param>
        /// <param name="isRecordA">首次展示 A 时传 true，复用窗口展示 B 时传 false。</param>
        public RecordPanelArgs(string title, string description, bool isRecordA)
        {
            Title = title;
            Description = description;
            IsRecordA = isRecordA;
        }
    }

    /// <summary>由样例模块打开的单实例记录窗口，展示内容和关闭权限都随本次打开更新。</summary>
    public sealed class RecordPanel : Panel<RecordPanelArgs>
    {
        [SerializeField] private Text title;
        [SerializeField] private Text description;
        [SerializeField] private Text callbackResult;
        [SerializeField] private Button presentButton;
        [SerializeField] private Button staleCallbackButton;

        private BasicPanelsDemo Demo => ((BasicPanelsDemo.SampleModule)Module).Demo;

        /// <summary>每次打开都刷新文字和按钮。复用同一组件时不会再走一次 Awake。</summary>
        /// <param name="args">由示例入口传入的当前记录。</param>
        protected override void OnOpen(RecordPanelArgs args)
        {
            title.text = args.Title;
            description.text = args.Description;
            callbackResult.text = args.IsRecordA ? "A's close callback is saved." : "B is open.";
            presentButton.interactable = args.IsRecordA;
            staleCallbackButton.interactable = !args.IsRecordA;
        }

        /// <summary>再次打开同一预制体并传入记录 B，替换 A 的展示内容。</summary>
        public void PresentRecordB()
        {
            if (IsLoaded && !IsInputBlocked)
            {
                Demo.PresentRecordB();
            }
        }

        /// <summary>在 B 已显示后执行 A 保存的回调。旧句柄失效，界面应显示 False 且继续展示 B。</summary>
        public void RunSavedCallback()
        {
            if (IsLoaded && !IsInputBlocked)
            {
                callbackResult.text = $"A's saved close callback returned {Demo.TryCloseRecordA()}.";
            }
        }

        /// <summary>取得当前展示的句柄并尝试关闭，将结果显示到场景状态栏。</summary>
        public void CloseCurrent()
        {
            if (IsLoaded && !IsInputBlocked)
            {
                // 关闭成功后窗口会与模块解除关联，先取出负责显示结果的场景组件。
                var demo = Demo;
                demo.ReportClosed(CaptureHandle().TryClose());
            }
        }
    }
}
