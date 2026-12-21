namespace YLFramework.Editor.Resource
{
    /// <summary>为资源工作台“构建与交付”页提供只读配置报告。</summary>
    /// <remarks>
    /// 工作台通过 TypeCache 查找具有公开无参构造函数的公开、非抽象、已闭合的实现类。
    /// 交付页在首次检查时创建实例并在后续检查中复用。若实现 <see cref="System.IDisposable"/>，页面释放时会调用 Dispose。
    /// </remarks>
    public interface IResourceWorkbenchExtension
    {
        /// <summary>报告的非空白标题。只在提交了状态行或构建提示后读取。</summary>
        string Title
        {
            get;
        }

        /// <summary>在编辑器主线程同步检查当前设置，只提交可供显示的状态和提示。</summary>
        /// <param name="context">本次检查所选设置及已确认默认分组的资产路径，刷新时可能改变。</param>
        /// <param name="report">只在本次回调内有效的报告。需要隐藏扩展时可不添加任何内容。</param>
        /// <remarks>实现不得修改资产、发起构建或保留报告继续写入。检查失败时工作台舍弃该扩展本轮的报告，仍检查其他扩展。</remarks>
        void InspectDelivery(ResourceWorkbenchDeliveryContext context, IResourceWorkbenchReport report);
    }
}
