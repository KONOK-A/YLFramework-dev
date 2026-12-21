namespace YLFramework.FSM
{
    /// <summary>
    /// 状态机的运行状态。
    /// </summary>
    public enum MachineState
    {
        /// <summary>尚未成功启动，不能驱动或切换状态。清理后也会回到该值，不表示旧引用仍可用。</summary>
        NotStart,

        /// <summary>运行中，可驱动当前状态，初始化或切换回调内仍会拒绝嵌套切换。</summary>
        Running,

        /// <summary>已暂停并退出当前状态，保留当前引用，可恢复原状态或指定目标。</summary>
        Stop
    }
}
