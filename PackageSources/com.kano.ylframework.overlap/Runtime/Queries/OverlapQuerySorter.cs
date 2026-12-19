using System.Collections.Generic;

namespace YLFramework.Overlap
{
    internal static class OverlapQuerySorter
    {
        // 仅对前 count 个有效结果原地堆排序，不共享工作区。保留结构体泛型约束以避免比较器装箱。
        internal static void Sort<T, TComparer>(T[] results, int count, TComparer comparer)
            where TComparer : struct, IComparer<T>
        {
            for (int start = count / 2 - 1; start >= 0; start--)
            {
                Sift(results, start, count, comparer);
            }
            for (int end = count - 1; end > 0; end--)
            {
                T value = results[0];
                results[0] = results[end];
                results[end] = value;
                Sift(results, 0, end, comparer);
            }
        }

        private static void Sift<T, TComparer>(T[] results, int root, int count, TComparer comparer)
            where TComparer : struct, IComparer<T>
        {
            while (root < count / 2)
            {
                int child = root * 2 + 1;
                if (child + 1 < count && comparer.Compare(results[child], results[child + 1]) < 0)
                {
                    child++;
                }
                if (comparer.Compare(results[root], results[child]) >= 0)
                {
                    break;
                }
                T value = results[root];
                results[root] = results[child];
                results[child] = value;
                root = child;
            }
        }
    }
}
