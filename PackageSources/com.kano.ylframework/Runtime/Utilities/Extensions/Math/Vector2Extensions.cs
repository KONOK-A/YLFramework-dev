using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Extensions
{

    /// <summary>
    /// 根据分量候选比例和距离容差，估算二维向量在线段上的插值位置。
    /// </summary>
    public class Vector2Extensions
    {

        /// <summary>依次用 x、y 分量反推线性插值比例，并用重建点到目标点的距离验证结果。</summary>
        /// <param name="from">插值起点。</param>
        /// <param name="to">插值终点。</param>
        /// <param name="current">待匹配的向量，须与端点使用相同坐标空间。</param>
        /// <returns>将候选比例限制在 0 到 1 后，返回首个使距离不超过 0.01 的正比例。起点和未匹配时都返回 0。</returns>
        /// <remarks>逐分量试算，不计算目标点在线段上的投影。</remarks>
        public static float InverseLerp(Vector2 from, Vector2 to, Vector2 current)
        {
            float lerp = Mathf.InverseLerp(from.x, to.x, current.x);

            if (lerp > 0 && lerp <= 1)
            {
                if (Vector2.Distance(current, Vector2.Lerp(from, to, lerp)) <= 0.01f)
                {
                    return lerp;
                }
            }

            lerp = Mathf.InverseLerp(from.y, to.y, current.y);

            if (lerp > 0 && lerp <= 1)
            {
                if (Vector2.Distance(current, Vector2.Lerp(from, to, lerp)) <= 0.01f)
                {
                    return lerp;
                }
            }

            return 0;
        }

    }
}
