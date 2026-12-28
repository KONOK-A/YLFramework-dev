using System;
using System.IO;
using System.Linq;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using static YLFramework.Editor.Resource.ResourceWorkbenchAuthoringView;

namespace YLFramework.Editor.Resource
{
    /// <summary>交付页的报告视图。文件选择和返回由原页面托管，切换报告时不沿用上一次的选择或提取权限。</summary>
    internal sealed partial class ResourceWorkbenchAnalysisView : IDisposable
    {
        private readonly AddressableAssetSettings _settings;
        private readonly Action _back;
        private readonly Button _returnButton;
        private readonly Action<bool> _modalChanged;
        private readonly Button _browse;
        private readonly VisualElement _body;
        private IVisualElementScheduledItem _pendingRead;
        private ResourceBuildAnalysis _analysis;

        internal bool HasExtracted
        {
            get; private set;
        }

        internal VisualElement Root
        {
            get;
        }

        internal ResourceWorkbenchAnalysisView(AddressableAssetSettings settings, Action back, Action browse,
            Action<bool> modalChanged = null)
        {
            _settings = settings;
            _back = back;
            _modalChanged = modalChanged;
            Root = Styled(new VisualElement { name = "workbench-analysis" }, "yl-analysis");
            var heading = Styled(new VisualElement(), "yl-analysis-heading");
            _returnButton = Button("返回构建与交付", "yl-secondary", back);
            YLEditorIcon.Leading(_returnButton, "arrow-left");
            _returnButton.name = "workbench-analysis-back";
            heading.Add(_returnButton);
            heading.Add(Styled(LiteralLabel("构建分析"), "yl-card-title"));
            _browse = Button("打开其他报告…", "yl-secondary", browse);
            _browse.name = "workbench-analysis-browse";
            heading.Add(_browse);
            Root.Add(heading);
            _body = Styled(new VisualElement(), "yl-analysis-body");
            Root.Add(_body);
            Root.RegisterCallback<AttachToPanelEvent>(OnAttach);
            Root.RegisterCallback<DetachFromPanelEvent>(OnDetach);
        }

        internal void Read(string path)
        {
            Reset();
            _browse.SetEnabled(false);
            _body.Add(Styled(Wrapped("正在读取构建报告…"), "yl-muted"));
            _pendingRead = Root.schedule.Execute(() =>
            {
                _pendingRead = null;
                try
                {
                    Show(ResourceBuildLayoutReader.Read(path));
                }
                catch (InvalidDataException error)
                {
                    Reset();
                    _body.Add(Styled(Wrapped(error.Message), "yl-error"));
                    var retry = Button("重新读取", "yl-secondary", () => Read(path));
                    retry.name = "workbench-analysis-retry";
                    _body.Add(retry);
                    retry.Focus();
                }
            }).StartingIn(32);
        }

        internal void Show(ResourceBuildAnalysis analysis)
        {
            Reset();
            _analysis = analysis;
            var layout = analysis.Layout;
            var update = analysis.IsContentUpdate;
            var target = ResourceWorkbenchWindow.BuildTargetName(layout.BuildTarget);
            var time = layout.BuildStart == DateTime.MinValue ? "时间未知" : layout.BuildStart.ToString("yyyy-MM-dd HH:mm");
            var profile = layout.AddressablesEditorSettings?.ActiveProfile?.Name;
            var type = update ? "内容更新（总量非下载量）" :
                analysis.IsLinked ? "全量构建" : "全量标记待核实";
            var source = analysis.IsLinked ? "" : "只读报告（提取请用回执） · ";
            var profileName = string.IsNullOrWhiteSpace(profile) ? "Profile 未记录" : profile;
            var context = LiteralLabel($"{source}{target} · {type} · {time} · {profileName}");
            context.name = "workbench-analysis-context";
            YLEditorInteraction.ShowClippedText(context, context);
            _body.Add(Styled(context, "yl-muted", "yl-analysis-title"));
            if (!analysis.IsLinked)
            {
                context.tooltip = "手动打开的报告仅供查看，部分更新也会标为全量。如需提取，请从本次构建回执进入。";
            }
            _notice = Styled(Wrapped(""), "yl-lifecycle-warning");
            _notice.name = "workbench-analysis-status";
            _notice.style.display = DisplayStyle.None;
            _body.Add(_notice);
            BuildTable();
            CheckReport();
        }

        // 从回执进入或点击留白后，键盘事件可能直接送到面板根节点。
        private void OnAttach(AttachToPanelEvent evt)
        {
            if (evt.target == Root)
            {
                evt.destinationPanel.visualTree.RegisterCallback<KeyDownEvent>(OnKeyDown);
            }
        }

        private void OnDetach(DetachFromPanelEvent evt)
        {
            if (evt.target == Root)
            {
                evt.originPanel.visualTree.UnregisterCallback<KeyDownEvent>(OnKeyDown);
            }
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (_modal != null || ResourceWorkbenchFocus.IsComposingText() ||
                ResourceWorkbenchFocus.IsWithinMenu(evt.target as VisualElement))
            {
                return;
            }
            if (evt.keyCode == KeyCode.F && (evt.ctrlKey || evt.commandKey) && _analysis != null)
            {
                ResourceWorkbenchFocus.ConsumeEditorInput(evt);
                if (_isOpen && _isNarrow)
                {
                    CloseDetail();
                }
                _search.Focus();
            }
            else if (evt.keyCode == KeyCode.Escape)
            {
                ResourceWorkbenchFocus.ConsumeEditorInput(evt);
                if (_history.Count > 0)
                {
                    Previous();
                }
                else if (_analysis != null && _isOpen && _isNarrow)
                {
                    CloseDetail();
                }
                else
                {
                    _back();
                }
            }
        }

        private void Reset()
        {
            HasExtracted = false;
            _returnButton.text = "返回构建与交付";
            EndExtraction();
            _pendingRead?.Pause();
            _pendingRead = null;
            _browse.SetEnabled(true);
            _query?.Pause();
            _query = null;
            ReleaseTable();
            _body.Clear();
            _history.Clear();
            _selected = null;
            _current = null;
            _rows = null;
            _isOpen = false;
            _analysis = null;
            _notice = null;
        }

        public void Dispose()
        {
            Reset();
            Root.UnregisterCallback<AttachToPanelEvent>(OnAttach);
            Root.UnregisterCallback<DetachFromPanelEvent>(OnDetach);
            Root.panel?.visualTree.UnregisterCallback<KeyDownEvent>(OnKeyDown);
        }
    }
}
