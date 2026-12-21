using System;
using UnityEngine;

namespace YLFramework.Actions
{
    /// <summary>标识缓动曲线，Count 仅用于统计数量。</summary>
    public enum EaseType
    {
        /// <summary>线性插值，进度钳制到 0 到 1。</summary>
        Linear,
        /// <summary>先在起点回退、再在终点超出的缓入缓出曲线。</summary>
        InOutBack,
        /// <summary>起点附近先回退再加速的缓入曲线。</summary>
        InBack,
        /// <summary>超出终点后回落的缓出曲线。</summary>
        OutBack,
        /// <summary>组合前后半程弹跳的缓入缓出曲线。</summary>
        InOutBounce,
        /// <summary>终点附近多次弹跳的缓出曲线。</summary>
        OutBounce,
        /// <summary>沿用现有反向弹跳公式的曲线，不保证精确落在端点。</summary>
        InBounce,
        /// <summary>圆弧形状的缓入缓出曲线。</summary>
        InOutCircle,
        /// <summary>圆弧形状的缓出曲线。</summary>
        OutCircle,
        /// <summary>圆弧形状的缓入曲线。</summary>
        InCircle,
        /// <summary>三次幂形状的缓入缓出曲线。</summary>
        InOutCubic,
        /// <summary>三次幂形状的缓出曲线。</summary>
        OutCubic,
        /// <summary>三次幂形状的缓入曲线。</summary>
        InCubic,
        /// <summary>前后半程均可超出端点的弹性缓入缓出曲线。</summary>
        InOutElastic,
        /// <summary>在终点附近振荡并收敛的弹性缓出曲线。</summary>
        OutElastic,
        /// <summary>在起点附近振荡后加速的弹性缓入曲线。</summary>
        InElastic,
        /// <summary>指数形状的缓入缓出曲线，沿用未精确归一到端点的公式。</summary>
        InOutExpo,
        /// <summary>指数形状的缓出曲线，终点仍保留公式中的微小偏差。</summary>
        OutExpo,
        /// <summary>指数形状的缓入曲线，起点仍保留公式中的微小偏差。</summary>
        InExpo,
        /// <summary>二次幂形状的缓入缓出曲线。</summary>
        InOutQuad,
        /// <summary>二次幂形状的缓出曲线。</summary>
        OutQuad,
        /// <summary>二次幂形状的缓入曲线。</summary>
        InQuad,
        /// <summary>四次幂形状的缓入缓出曲线。</summary>
        InoutQuart,
        /// <summary>四次幂形状的缓出曲线。</summary>
        OutQuart,
        /// <summary>四次幂形状的缓入曲线。</summary>
        InQuart,
        /// <summary>五次幂形状的缓入缓出曲线。</summary>
        InOutQuint,
        /// <summary>五次幂形状的缓出曲线。</summary>
        OutQuint,
        /// <summary>五次幂形状的缓入曲线。</summary>
        InQuint,
        /// <summary>正弦形状的缓入缓出曲线。</summary>
        InOutSine,
        /// <summary>正弦形状的缓出曲线。</summary>
        OutSine,
        /// <summary>正弦形状的缓入曲线。</summary>
        InSine,
        /// <summary>曲线数量的哨兵值，不表示可计算的缓动曲线。</summary>
        Count
    }

    /// <summary>根据起点、终点和归一化进度计算缓动插值。</summary>
    /// <remarks>
    /// 进度通常取 0 到 1。除 Linear 外不统一钳制输入。In、Out、InOut 分别表示缓入、缓出、缓入缓出。
    /// 回退幅度、振荡周期和时间尺度只影响计算，不驱动动作计时。
    /// 此类为无状态纯计算工具，不依赖执行器，也不缓存结果。
    /// </remarks>
    public class EaseUtility
    {
        /// <summary>计算线性插值，将进度钳制到 0 到 1。</summary>
        /// <param name="start">起始值。</param>
        /// <param name="end">结束值。</param>
        /// <param name="pos">归一化进度，超出 0 到 1 的部分按最近端点处理。</param>
        /// <returns>位于起始值和结束值之间的线性插值结果。</returns>
        public static float Linear(float start, float end, float pos)
        {
            return Mathf.Lerp(start, end, pos);
        }

        /// <summary>计算带回退的缓入缓出插值，bounciness 控制回退幅度。</summary>
        /// <param name="start">回退前的起始值。</param>
        /// <param name="end">曲线收敛的目标值。</param>
        /// <param name="pos">归一化进度，通常取 0 到 1，不自动钳制。</param>
        /// <param name="bounciness">回退和超出幅度的系数。默认 1.5，取 0 时去掉回退。</param>
        /// <returns>按进度计算的值，可能超出起止值范围。</returns>
        public static float InOutBack(float start, float end, float pos, float bounciness = 1.5f)
        {
            var mid = (start + end) * 0.5f;
            return pos < 0.5f
                ? InBack(start, mid, pos * 2, bounciness)
                : OutBack(mid, end, (pos - 0.5f) * 2, bounciness);
        }

        /// <summary>计算起点附近先回退再加速的插值，bounciness 控制回退幅度。</summary>
        /// <inheritdoc cref="InOutBack"/>
        public static float InBack(float start, float end, float pos, float bounciness = 1.5f)
        {
            var distance = end - start;
            return distance * pos * pos * ((bounciness + 1) * pos - bounciness) + start;
        }

        /// <summary>计算超出终点后回落的缓出插值，bounciness 控制超出幅度。</summary>
        /// <inheritdoc cref="InOutBack"/>
        public static float OutBack(float start, float end, float pos, float bounciness = 1.5f)
        {
            var distance = end - start;
            pos -= 1;
            return distance * (pos * pos * ((bounciness + 1) * pos + bounciness) + 1) + start;
        }

        /// <summary>组合前后半程的弹跳插值，使用两条子曲线的默认参数。</summary>
        /// <param name="start">前半段反向弹跳的起始参数。</param>
        /// <param name="end">后半段的目标值。</param>
        /// <param name="pos">归一化进度，0.5 处切换到缓出弹跳。</param>
        /// <returns>前半段沿用 InBounce 的偏移，切换点附近可能不连续。</returns>
        public static float InOutBounce(float start, float end, float pos)
        {
            return pos < 0.5f
                ? InBounce(start, (start + end) / 2, pos * 2)
                : OutBounce((start + end) / 2, end, (pos - 0.5f) * 2);
        }

        /// <summary>计算在终点附近多次弹跳的缓出插值，bounciness 控制各段幅度。</summary>
        /// <param name="start">弹跳开始时的值。</param>
        /// <param name="end">终点附近的基准值。</param>
        /// <param name="pos">归一化进度，通常取 0 到 1。</param>
        /// <param name="bounciness">各段抛物线的二次项系数，默认 7.5625。</param>
        /// <returns>分段弹跳值。更改系数后各段不一定连续，终点也可能偏移。</returns>
        public static float OutBounce(float start, float end, float pos, float bounciness = 7.5625f)
        {
            var distance = end - start;
            // 用逐渐缩短的时间区间模拟反弹。各段顶点和高度固定，只有默认系数能让相邻段在接点重合。
            if (pos < 1f / 2.75f)
            {
                return distance * (bounciness * pos * pos) + start;
            }

            if (pos < 2f / 2.75f)
            {
                pos -= 1.5f / 2.75f;
                return distance * (bounciness * pos * pos + 3f / 4f) + start;
            }

            if (pos < 2.5f / 2.75f)
            {
                pos -= 2.25f / 2.75f;
                return distance * (bounciness * pos * pos + 15f / 16f) + start;
            }

            pos -= 2.625f / 2.75f;
            return distance * (bounciness * pos * pos + 63f / 64f) + start;
        }

        /// <summary>反向取样 OutBounce，并从结果中扣除原始进度。</summary>
        /// <param name="start">传入缓出弹跳公式的起始参数。</param>
        /// <param name="end">传入缓出弹跳公式的结束参数。</param>
        /// <param name="pos">归一化进度，通常取 0 到 1。取样时使用 1 - pos，另外扣除的是原进度。</param>
        /// <param name="bounciness">反向取样时各段抛物线的二次项系数，默认 7.5625。</param>
        /// <returns>返回 end 减去原进度和反向弹跳值后再加 start 的结果。进度为 1 时结果为 end - 1。</returns>
        public static float InBounce(float start, float end, float pos, float bounciness = 7.5625f)
        {
            var distance = end - pos;
            pos = 1 - pos;
            return distance - OutBounce(start, end, pos, bounciness) + start;
        }

        /// <summary>计算圆弧曲线的缓入缓出插值，进度应处于 0 到 1。</summary>
        /// <param name="start">进度为 0 时的起始值。</param>
        /// <param name="end">进度为 1 时的结束值。</param>
        /// <param name="pos">归一化进度，请使用 0 到 1 之间的值。</param>
        /// <returns>圆弧插值结果。进度越界可能使平方根的被开方数为负，得到 NaN。</returns>
        public static float InOutCircle(float start, float end, float pos)
        {
            return pos < 0.5f
                ? InCircle(start, (start + end) / 2, pos * 2)
                : OutCircle((start + end) / 2, end, (pos - 0.5f) * 2);
        }

        /// <summary>计算圆弧曲线的缓出插值，进度应处于 0 到 1。</summary>
        /// <inheritdoc cref="InOutCircle"/>
        public static float OutCircle(float start, float end, float pos)
        {
            var distance = end - start;
            pos -= 1;
            return distance * Mathf.Sqrt(1 - pos * pos) + start;
        }

        /// <summary>计算圆弧曲线的缓入插值，进度应处于 0 到 1。</summary>
        /// <inheritdoc cref="InOutCircle"/>
        public static float InCircle(float start, float end, float pos)
        {
            var distance = end - start;
            return -distance * (Mathf.Sqrt(1 - pos * pos) - 1) + start;
        }

        /// <summary>计算三次曲线的缓入缓出插值。</summary>
        /// <param name="start">插值的起始值。</param>
        /// <param name="end">插值的目标值。</param>
        /// <param name="pos">归一化进度，通常取 0 到 1，不自动钳制。</param>
        /// <returns>给定进度在该曲线上的插值结果。</returns>
        public static float InOutCubic(float start, float end, float pos)
        {
            return pos < 0.5f
                ? InCubic(start, (start + end) * 0.5f, pos * 2)
                : OutCubic((start + end) * 0.5f, end, (pos - 0.5f) * 2);
        }

        /// <summary>计算三次曲线的缓出插值。</summary>
        /// <inheritdoc cref="InOutCubic"/>
        public static float OutCubic(float start, float end, float pos)
        {
            var distance = end - start;
            return distance * (Mathf.Pow(pos - 1, 3) + 1) + start;
        }

        /// <summary>计算三次曲线的缓入插值。</summary>
        /// <inheritdoc cref="InOutCubic"/>
        public static float InCubic(float start, float end, float pos)
        {
            var distance = end - start;
            return distance * Mathf.Pow(pos, 3) + start;
        }

        /// <summary>计算弹性振荡的缓入缓出插值，允许结果超出端点范围。</summary>
        /// <param name="start">起始值。</param>
        /// <param name="end">结束值。</param>
        /// <param name="pos">归一化进度，通常为 0 到 1。</param>
        /// <param name="elasticity">振荡周期相对时间尺度的比例，默认 0.3。</param>
        /// <param name="duration">计算周期所用的时间尺度，默认 5，不代替动作计时。</param>
        /// <returns>带振荡的插值结果，可能超出两端。应避免周期为 0，否则中间值可能为 NaN。</returns>
        public static float InOutElastic(float start, float end, float pos, float elasticity = 0.3f, float duration = 5.0f)
        {
            return pos < 0.5f
                ? InElastic(start, (start + end) * 0.5f, pos * 2, elasticity, duration)
                : OutElastic((start + end) * 0.5f, end, (pos - 0.5f) * 2, elasticity, duration);
        }

        /// <summary>计算在终点附近振荡收敛的弹性缓出插值。</summary>
        /// <inheritdoc cref="InOutElastic" />
        public static float OutElastic(float start, float end, float pos, float elasticity = 0.3f, float duration = 5.0f)
        {
            var distance = end - start;

            if (pos == 0 || distance == 0)
            {
                return start;
            }

            if (Math.Abs(pos - 1.0f) < 0.01f)
            {
                return end;
            }

            var p = duration * elasticity;
            var s = Mathf.Sign(distance) < 0 ? p * 0.25f : p / (2 * Mathf.PI) * Mathf.Asin(1);

            return distance * Mathf.Pow(2, -10 * pos) * Mathf.Sin((pos * duration - s) * (2 * Mathf.PI) / p) +
                   distance + start;
        }

        /// <summary>计算起点附近振荡后加速的弹性缓入插值。</summary>
        /// <inheritdoc cref="InOutElastic" />
        public static float InElastic(float start, float end, float pos, float elasticity = 0.3f, float duration = 5.0f)
        {
            var distance = end - start;

            if (pos == 0 || distance == 0)
            {
                return start;
            }

            if (Math.Abs(pos - 1) < 0.01f)
            {
                return end;
            }

            var p = duration * elasticity;
            var s = Mathf.Sign(distance) < -1 ? p * 0.25f : p / (2 * Mathf.PI) * Mathf.Asin(1);

            return -(distance * Mathf.Pow(2, 10 * --pos) * Mathf.Sin((pos * duration - s) * (Mathf.PI * 2) / p)) +
                   start;
        }

        /// <summary>计算指数曲线的缓入缓出插值。</summary>
        /// <returns>前后半段分别使用指数缓入和缓出，两端均保留微小偏差。</returns>
        /// <inheritdoc cref="InOutCubic"/>
        public static float InOutExpo(float start, float end, float pos)
        {
            return pos < 0.5f
                ? InExpo(start, (start + end) * 0.5f, pos * 2)
                : OutExpo((start + end) * 0.5f, end, (pos - 0.5f) * 2);
        }

        /// <summary>计算指数曲线的缓出插值。</summary>
        /// <returns>缓出插值结果。进度为 1 时仍与终点相差总变化量的 1/1024。</returns>
        /// <inheritdoc cref="InOutCubic"/>
        public static float OutExpo(float start, float end, float pos)
        {
            var distance = end - start;
            return distance * (-Mathf.Pow(2, -10 * pos) + 1) + start;
        }

        /// <summary>计算指数曲线的缓入插值。</summary>
        /// <returns>缓入插值结果。进度为 0 时已从起点移动总变化量的 1/1024。</returns>
        /// <inheritdoc cref="InOutCubic"/>
        public static float InExpo(float start, float end, float pos)
        {
            var distance = end - start;
            return distance * Mathf.Pow(2, 10 * (pos - 1)) + start;
        }

        /// <summary>计算二次曲线的缓入缓出插值。</summary>
        /// <inheritdoc cref="InOutCubic"/>
        public static float InOutQuad(float start, float end, float pos)
        {
            return pos < 0.5f
                ? InQuad(start, (start + end) * 0.5f, pos * 2)
                : OutQuad((start + end) * 0.5f, end, (pos - 0.5f) * 2);
        }

        /// <summary>计算二次曲线的缓出插值。</summary>
        /// <inheritdoc cref="InOutCubic"/>
        public static float OutQuad(float start, float end, float pos)
        {
            var distance = end - start;
            return -distance * pos * (pos - 2) + start;
        }

        /// <summary>计算二次曲线的缓入插值。</summary>
        /// <inheritdoc cref="InOutCubic"/>
        public static float InQuad(float start, float end, float pos)
        {
            var distance = end - start;
            return distance * pos * pos + start;
        }

        /// <summary>计算四次曲线的缓入缓出插值。</summary>
        /// <inheritdoc cref="InOutCubic"/>
        public static float InOutQuart(float start, float end, float pos)
        {
            return pos < 0.5f
                ? InQuart(start, (start + end) * 0.5f, pos * 2)
                : OutQuart((start + end) * 0.5f, end, (pos - 0.5f) * 2);
        }

        /// <summary>计算四次曲线的缓出插值。</summary>
        /// <inheritdoc cref="InOutCubic"/>
        public static float OutQuart(float start, float end, float pos)
        {
            var distance = end - start;
            return -distance * ((pos - 1) * (pos - 1) * (pos - 1) * (pos - 1) - 1) + start;
        }

        /// <summary>计算四次曲线的缓入插值。</summary>
        /// <inheritdoc cref="InOutCubic"/>
        public static float InQuart(float start, float end, float pos)
        {
            var distance = end - start;
            return distance * (pos * pos * pos * pos) + start;
        }

        /// <summary>计算五次曲线的缓入缓出插值。</summary>
        /// <inheritdoc cref="InOutCubic"/>
        public static float InOutQuint(float start, float end, float pos)
        {
            return pos < 0.5f
                ? InQuint(start, (start + end) * 0.5f, pos * 2)
                : OutQuint((start + end) * 0.5f, end, (pos - 0.5f) * 2);
        }

        /// <summary>计算五次曲线的缓出插值。</summary>
        /// <inheritdoc cref="InOutCubic"/>
        public static float OutQuint(float start, float end, float pos)
        {
            var distance = end - start;
            return distance * ((pos - 1) * (pos - 1) * (pos - 1) * (pos - 1) * (pos - 1) + 1) + start;
        }

        /// <summary>计算五次曲线的缓入插值。</summary>
        /// <inheritdoc cref="InOutCubic"/>
        public static float InQuint(float start, float end, float pos)
        {
            var distance = end - start;
            return distance * pos * pos * pos * pos * pos + start;
        }

        /// <summary>计算正弦曲线的缓入缓出插值。</summary>
        /// <inheritdoc cref="InOutCubic"/>
        public static float InOutSine(float start, float end, float pos)
        {
            var distance = end - start;
            return distance * 0.5f * (1 - Mathf.Cos(Mathf.PI * pos)) + start;
        }

        /// <summary>计算正弦曲线的缓出插值。</summary>
        /// <inheritdoc cref="InOutCubic"/>
        public static float OutSine(float start, float end, float pos)
        {
            var distance = end - start;
            return distance * Mathf.Sin(pos * 1.570796f) + start;
        }

        /// <summary>计算正弦曲线的缓入插值。</summary>
        /// <inheritdoc cref="InOutCubic"/>
        public static float InSine(float start, float end, float pos)
        {
            var distance = end - start;
            return distance * (1 - Mathf.Cos(pos * 1.570796f)) + start;
        }
    }
}
