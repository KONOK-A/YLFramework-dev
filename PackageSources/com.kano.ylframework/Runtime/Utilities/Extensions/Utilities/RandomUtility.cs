using UnityEngine;

namespace YLFramework.Extensions
{
    /// <summary>
    /// 随机工具，基于 <see cref="UnityEngine.Random"/> 的全局随机状态。
    /// </summary>
    public static class RandomUtility
    {
        /// <summary>每次抽取 0 到 99 的整数判定是否触发，包含概率为 0 或 1 的调用。</summary>
        /// <param name="p">通常为 0 到 1，小数百分比向上离散，例如 0.005 对应 1%。</param>
        /// <returns>随机整数小于 p 乘以 100 时为 true，不大于 0 的概率必定失败，不小于 1 必定成功。</returns>
        public static bool Percent(float p)
        {
            return Random.Range(0, 100) < p * 100;
        }

        /// <summary>按候选项的位置等概率选择一项，重复值占多个位置。</summary>
        /// <typeparam name="T">候选元素的类型。</typeparam>
        /// <param name="args">至少含一项的候选数组，不修改原数组。</param>
        /// <returns>选中位置的元素。</returns>
        /// <exception cref="System.IndexOutOfRangeException">未提供任何候选项。</exception>
        /// <exception cref="System.NullReferenceException">显式传入 null 数组。</exception>
        public static T Choose<T>(params T[] args)
        {
            return args[Random.Range(0, args.Length)];
        }
    }
}
