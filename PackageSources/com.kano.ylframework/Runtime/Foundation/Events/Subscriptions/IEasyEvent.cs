using YLFramework.Pooling;

namespace YLFramework.Events
{
    /// <summary>通过无参入口观察事件并统一解除监听。带参监听和发送入口由各具体事件类型提供。</summary>
    public interface IEasyEvent : IEventSource, IOfPool, IPoolType
    {
        /// <summary>
        /// 注销当前事件上的所有回调。
        /// </summary>
        void UnregisterAll();
    }
}
