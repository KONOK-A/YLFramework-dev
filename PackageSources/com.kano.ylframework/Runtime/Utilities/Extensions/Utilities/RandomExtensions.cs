using System.Collections;
using System.Collections.Generic;
using UnityEngine;


namespace YLFramework.Extensions
{

    /// <summary>
    /// 使用 Unity 全局随机状态进行百分之一粒度的概率判定。
    /// </summary>
    public static class RandomExtensions
    {

        /// <summary>按最接近的整数百分比判定，概率在端点或范围外时不消耗随机数。</summary>
        /// <param name="probability">通常为 0 到 1，区间内用 Mathf.RoundToInt 换算为百分比。</param>
        /// <returns>不大于 0 时为 false，不小于 1 时为 true，其余按离散概率判定。</returns>
        public static bool Random(float probability)
        {
            if (probability >= 1)
            {
                return true;
            }

            if (probability <= 0)
            {
                return false;
            }

            int p = Mathf.RoundToInt(probability * 100);
            return UnityEngine.Random.Range(1, 101) <= p;
        }
    }

}
