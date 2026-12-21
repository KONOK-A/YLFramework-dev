namespace YLFramework.Timing
{
    /// <summary>计时域；帧域仅代表 Unity rendered frame，不代表 FixedUpdate 或 Action 步数。</summary>
    public enum TimerClock
    {
        /// <summary>受时间缩放影响的秒域；默认驱动采样 Time.timeAsDouble。</summary>
        Scaled,
        /// <summary>不受时间缩放影响的秒域；默认驱动采样 Time.unscaledTimeAsDouble。</summary>
        Unscaled,
        /// <summary>按渲染帧号计时，同一帧内的多个固定时间步不会重复计数。</summary>
        RenderedFrame
    }
}
