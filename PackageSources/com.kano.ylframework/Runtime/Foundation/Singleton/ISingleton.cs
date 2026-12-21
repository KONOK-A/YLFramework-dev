namespace YLFramework.Singletons
{
    /// <summary>提供单例初始化回调，由对应的单例入口管理实例的创建、缓存和释放。</summary>
    public interface ISingleton
    {
        /// <summary>
        /// 单例入口创建或采用实例后的初始化回调，是否去重由具体入口负责。
        /// 部分入口未做重入保护，初始化中访问 Instance 可能递归创建或重复初始化。
        /// </summary>
        void OnSingletonInit();
    }
}
