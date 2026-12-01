namespace YLFramework.Editor.Resource
{
    /// <summary>为资源工作台“构建与交付”页提供只读配置报告。</summary>
    /// <remarks>工作台通过 TypeCache 发现公开的具体实现。实现须有公开无参构造函数，可通过 IDisposable 释放页级状态。</remarks>
    public interface IResourceWorkbenchExtension
    {
        /// <summary>报告卡片标题。</summary>
        string Title
        {
            get;
        }

        /// <summary>读取当前设置，向本次检查的报告填入状态。</summary>
        /// <remarks>在 Editor 主线程同步执行。实现不得修改资产、启动构建或在返回后继续写入报告。</remarks>
        void InspectDelivery(ResourceWorkbenchDeliveryContext context, IResourceWorkbenchReport report);
    }
}
