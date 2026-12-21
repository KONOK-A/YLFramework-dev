namespace YLFramework.Core
{
    /// <summary>只控制当前这一次展示的关闭句柄。窗口重开后旧回调无法用它关闭新窗口，默认句柄无效。</summary>
    public readonly struct PanelHandle
    {
        private readonly PanelBase _panel;
        private readonly object _session;
        private readonly long _generation;

        internal PanelHandle(PanelBase panel, object session, long generation)
        {
            _panel = panel;
            _session = session;
            _generation = generation;
        }

        /// <summary>捕获的展示已成功提交且尚未更替或结束。</summary>
        public bool IsValid => _panel && _panel.IsOpenCurrent(_session, _generation);

        /// <summary>只关闭捕获的那次展示，不会关闭重开后的同一组件。</summary>
        /// <returns>完成关闭时为 true。句柄已失效、仍在初始化、挂载或有打开尚未提交时为 false。</returns>
        /// <remarks>清理过程抛出的异常会向调用方传播。</remarks>
        public bool TryClose()
        {
            if (!IsValid || _panel.IsInitializing || _panel.IsAttaching || _panel.HasPendingOpen)
            {
                return false;
            }

            ViewManager.RemoveView(_panel.Module, _panel, _session);
            return true;
        }
    }
}
