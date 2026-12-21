using System;

namespace YLFramework.Core
{
    /// <summary>Core 生命周期通知使用的固定事件键，发布与订阅均通过共享 EventBus.Default 路由。</summary>
    public class CoreEvents
    {
        /// <summary>已加载的 View 退出会话、撤销索引并完成实例处理后，向已存在的共享总线同步发送通知。</summary>
        /// <remarks>订阅签名为 <c>Action&lt;View&gt;</c>，订阅者负责退订。其他回调可能已复用该组件，请勿假设引用仍代表原会话。
        /// 单个监听抛错不会阻断其他监听，异常并入清理结果。</remarks>
        public const string ViewRemoved = "ON_REMOVE_VIEW";
    }

}
