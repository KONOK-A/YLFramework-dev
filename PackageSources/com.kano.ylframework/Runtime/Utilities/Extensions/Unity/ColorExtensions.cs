using UnityEngine;

namespace YLFramework.Extensions
{

    /// <summary>
    /// 将 RGBA 颜色作为四维向量，按分量候选比例匹配插值颜色。
    /// </summary>
    public static class ColorExtensions
    {

        /// <summary>依次用 r、g、b、a 分量反推插值比例，按重建颜色与目标颜色的四维距离验证结果。</summary>
        /// <param name="from">插值起始颜色。</param>
        /// <param name="to">插值结束颜色。</param>
        /// <param name="current">待匹配颜色，须与端点采用相同的颜色空间。</param>
        /// <returns>将候选比例限制在 0 到 1 后，返回首个使距离不超过 0.01 的正比例。起点和未匹配时都返回 0。</returns>
        /// <remarks>直接使用 RGBA 分量，不转换颜色空间，也不计算感知色差或投影比例。</remarks>
        public static float InverseLerp(Color from, Color to, Color current)
        {

            Vector4 fromColor = new Vector4(from.r, from.g, from.b, from.a);
            Vector4 toColor = new Vector4(to.r, to.g, to.b, to.a);
            Vector4 currentColor = new Vector4(current.r, current.g, current.b, current.a);

            float lerp = Mathf.InverseLerp(fromColor.x, toColor.x, currentColor.x);

            if (lerp > 0 && lerp <= 1)
            {
                if (Vector4.Distance(currentColor, Vector4.Lerp(fromColor, toColor, lerp)) <= 0.01f)
                {
                    return lerp;
                }
            }

            lerp = Mathf.InverseLerp(fromColor.y, toColor.y, currentColor.y);

            if (lerp > 0 && lerp <= 1)
            {
                if (Vector4.Distance(currentColor, Vector4.Lerp(fromColor, toColor, lerp)) <= 0.01f)
                {
                    return lerp;
                }
            }

            lerp = Mathf.InverseLerp(fromColor.z, toColor.z, currentColor.z);

            if (lerp > 0 && lerp <= 1)
            {
                if (Vector4.Distance(currentColor, Vector4.Lerp(fromColor, toColor, lerp)) <= 0.01f)
                {
                    return lerp;
                }
            }

            lerp = Mathf.InverseLerp(fromColor.w, toColor.w, currentColor.w);

            if (lerp > 0 && lerp <= 1)
            {
                if (Vector4.Distance(currentColor, Vector4.Lerp(fromColor, toColor, lerp)) <= 0.01f)
                {
                    return lerp;
                }
            }

            return 0;
        }

    }

}
