namespace YLFramework.Overlap
{
    /// <summary>描述查询结果的完整性。只有完整结果才能用于判断先前命中的对象是否已离开。</summary>
    public enum OverlapQueryStatus
    {
        /// <summary>未取得可靠结果。默认值也属于此状态，应结合采样状态和失效原因判断。</summary>
        Invalidated = 0,
        /// <summary>候选未填满原生缓冲区且处理成功，允许零命中。</summary>
        Complete = 1,
        /// <summary>候选恰好填满缓冲区或并集超出容量，可能漏项。过滤后数量减少也不能证明结果完整。</summary>
        MayBeTruncated = 2
    }

    /// <summary>查询无法提供可靠结果的原因，与候选容量不足导致的截断分开报告。</summary>
    public enum OverlapQueryInvalidationReason
    {
        /// <summary>未记录失效原因。仍须查看查询状态，尤其是截断和未执行查询的情况。</summary>
        None = 0,
        /// <summary>指定的物理场景无效或已卸载。</summary>
        InvalidScene = 1,
        /// <summary>二维过滤器要求查询触发器，但 Physics2D 全局查询开关禁止命中触发器。</summary>
        TriggerQueriesDisabled = 2,
        /// <summary>扇区或圆锥查询缺少对应维度的几何工作区。</summary>
        WorkspaceRequired = 3,
        /// <summary>候选碰撞体类型或物理位姿超出曲面查询支持范围。</summary>
        UnsupportedGeometry = 4,
        /// <summary>形状、顶点、细分段、凸部件或目标层级超过工作区预算。</summary>
        GeometryBudgetExceeded = 5,
        /// <summary>几何输入、变换、导出结果或数值精度无法通过检查。</summary>
        InvalidGeometry = 6,
        /// <summary>请求扫掠扇区或圆锥，当前仅支持对它们做重叠查询。</summary>
        UnsupportedCast = 7,
        /// <summary>三维曲面查询需要在播放模式中使用私有物理场景。</summary>
        RequiresPlayMode = 8,
        /// <summary>三维凸部件生成或烘焙验证失败，可查看 <see cref="OverlapQueryWorkspace3D.CookingError"/>。</summary>
        CookingFailed = 9
    }
}
