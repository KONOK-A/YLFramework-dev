namespace YLFramework.Localization
{
    /// <summary>查询当前编译环境是否包含 TMP 本地化组件。</summary>
    public static class LocalizationTMPSupport
    {
        /// <summary>Unity 6 或 TMP 包满足版本条件时为 true，仅表示适配代码已编译。</summary>
        public static bool IsAvailable
        {
            get
            {
#if UNITY_6000_0_OR_NEWER || YL_LOCALIZATION_TMP
                return true;
#else
                return false;
#endif
            }
        }
    }
}
