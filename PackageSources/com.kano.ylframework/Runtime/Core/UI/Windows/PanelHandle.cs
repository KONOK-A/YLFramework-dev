namespace YLFramework.Core
{
    /// <summary>一次成功展示的会话与代次身份。</summary>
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

        /// <summary>关闭捕获的展示。句柄已失效或仍在打开事务中时返回 false。</summary>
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
