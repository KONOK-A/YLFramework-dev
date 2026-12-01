namespace YLFramework.Editor.Resource
{
    /// <summary>当前所选 Addressables 设置的只读资产身份。</summary>
    public readonly struct ResourceWorkbenchDeliveryContext
    {
        /// <summary>本次检查所选 Settings 的工程相对资产路径。</summary>
        public string SettingsAssetPath
        {
            get;
        }

        /// <summary>已确认的默认分组资产路径；未确认时为空。</summary>
        public string ConfirmedDefaultGroupAssetPath
        {
            get;
        }

        internal ResourceWorkbenchDeliveryContext(string settingsAssetPath, string confirmedDefaultGroupAssetPath)
        {
            SettingsAssetPath = settingsAssetPath;
            ConfirmedDefaultGroupAssetPath = confirmedDefaultGroupAssetPath;
        }
    }
}
