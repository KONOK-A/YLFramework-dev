namespace YLFramework.Overlap
{
    /// <summary>三维重叠、扫掠或射线查询的计数与完整性。命中引用属于原物理场景，结果不保活这些对象。</summary>
    public readonly struct OverlapQueryResult3D
    {
        /// <summary>单次查询可读的数组前缀长度。检测器报告本次尝试中已收集的唯一接触数，失效时为零。</summary>
        public int Count
        {
            get;
        }
        /// <summary>原生查询取得的候选数，曲面按包围形状统计。检测器累加最后一次尝试的各子项，达到整数上限后不再增加。</summary>
        public int RawCount
        {
            get;
        }
        /// <summary>只有 Complete 表示结果完整。原生缓冲区已满时，即使 Count 为零也可能漏项。</summary>
        public OverlapQueryStatus Status
        {
            get;
        }
        /// <summary>查询失效的具体原因。None 不保证结果完整，仍需检查 Status。</summary>
        public OverlapQueryInvalidationReason InvalidationReason
        {
            get;
        }

        internal OverlapQueryResult3D(int count, int rawCount, OverlapQueryStatus status,
            OverlapQueryInvalidationReason invalidationReason = OverlapQueryInvalidationReason.None)
        {
            Count = count;
            RawCount = rawCount;
            Status = status;
            InvalidationReason = invalidationReason;
        }
    }
}
