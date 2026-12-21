namespace YLFramework.Editor.Resource
{
    public sealed partial class ResourceWorkbenchWindow
    {
        // 窗口持有选择和快照，页面只持有控件与事件订阅。切页可释放视图，返回时仍能查看上次采集结果。
        private readonly ResourceWorkbenchDiagnosticsView.State _diagnosticEvents = new();
        private readonly ResourceWorkbenchSnapshotView.State _diagnosticSnapshots = new();
        private ResourceWorkbenchDiagnosticsView _diagnostics;

        internal string[] DisplayedEvents => _diagnosticEvents.DisplayedEvents;

        private void ShowDiagnostics()
        {
            _diagnostics = new ResourceWorkbenchDiagnosticsView(_diagnosticEvents, _diagnosticSnapshots);
            _content.Add(_diagnostics.Root);
        }

        private void ClearDiagnostics()
        {
            _diagnostics?.Dispose();
            _diagnostics = null;
        }
    }
}
