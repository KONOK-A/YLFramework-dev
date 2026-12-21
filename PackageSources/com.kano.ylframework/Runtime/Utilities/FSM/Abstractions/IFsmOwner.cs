namespace YLFramework.FSM
{
    /// <summary>为代码状态机提供可选的业务上下文，不要求实现更新或释放方法。</summary>
    /// <remarks>业务通过 Fsm 的 Init 传入宿主，状态接收的引用可以为空。宿主的生命周期由业务管理。</remarks>
    public interface IFsmOwner
    {
    }
}
