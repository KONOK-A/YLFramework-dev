using System;
using UnityEngine.Localization;

namespace YLFramework.Localization
{
    internal interface ILocalizationBinding : IDisposable
    {
        bool IsReady
        {
            get;
        }
        bool IsDisposed
        {
            get;
        }
        Exception Error
        {
            get;
        }
        // 同一轮已就绪的绑定按此值升序提交，先替换字体等资产，再写文本，最后由组刷新布局。
        int CommitOrder
        {
            get;
        }
        void Refresh(Locale locale);
        void Commit();
    }
}
