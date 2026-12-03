namespace YLFramework.Editor.Resource
{
    public sealed partial class ResourceWorkbenchWindow
    {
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
