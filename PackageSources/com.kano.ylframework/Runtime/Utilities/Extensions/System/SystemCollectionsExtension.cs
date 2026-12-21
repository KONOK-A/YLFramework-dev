using System;
using System.Collections.Generic;
using System.Linq;

namespace YLFramework.Extensions
{
    /// <summary>
    /// 集合扩展：遍历、字典合并与空集合判断。
    /// 各方法是否复制或修改原集合由具体操作决定，空判断不检查元素本身。
    /// </summary>
    public static class SystemCollectionsExtension
    {

        /// <summary>先取得数组，再按顺序同步处理其中的元素。</summary>
        /// <typeparam name="T">集合中元素的类型。</typeparam>
        /// <param name="self">要遍历的序列，传入数组时直接复用。</param>
        /// <param name="action">接收当前元素的回调，抛错时停止遍历。</param>
        /// <returns>实际遍历的数组，非数组输入会先浅复制为快照。</returns>
        /// <remarks>复用数组时，改写尚未遍历的位置会影响后续回调。</remarks>
        /// <exception cref="ArgumentNullException">序列为 null。</exception>
        public static IEnumerable<T> ForEach<T>(this IEnumerable<T> self, Action<T> action)
        {
            var items = self as T[] ?? self.ToArray();
            foreach (var item in items)
            {
                action(item);
            }

            return items;
        }

        /// <summary>从初始末项开始按索引递减访问原列表。</summary>
        /// <typeparam name="T">集合中元素的类型。</typeparam>
        /// <param name="selfList">实时读取的列表，不建立快照。</param>
        /// <param name="action">接收当前元素的回调，修改列表时须保持后续索引有效。</param>
        /// <returns>原列表。</returns>
        public static List<T> ForEachReverse<T>(this List<T> selfList, Action<T> action)
        {
            for (var i = selfList.Count - 1; i >= 0; --i)
            {
                action(selfList[i]);
            }
            return selfList;
        }


        /// <summary>从索引 0 正序遍历原列表，每轮重新检查元素数。</summary>
        /// <typeparam name="T">集合中元素的类型。</typeparam>
        /// <param name="list">要遍历的列表，不建立快照。</param>
        /// <param name="action">依次接收索引和当前元素，增删项会影响后续访问。</param>
        public static void ForEach<T>(this List<T> list, Action<int, T> action)
        {
            for (var i = 0; i < list.Count; i++)
            {
                action(i, list[i]);
            }
        }



        /// <summary>直接枚举字典并同步处理各个键值对。</summary>
        /// <typeparam name="TKey">字典键类型。</typeparam>
        /// <typeparam name="TValue">对应的值类型。</typeparam>
        /// <param name="dict">要枚举的字典，不建立快照。</param>
        /// <param name="action">依次接收键和值，须遵守字典在枚举期间的修改限制。</param>
        public static void ForEach<TKey, TValue>(this Dictionary<TKey, TValue> dict, Action<TKey, TValue> action)
        {
            var enumerator = dict.GetEnumerator();

            while (enumerator.MoveNext())
            {
                var current = enumerator.Current;
                action(current.Key, current.Value);
            }

            enumerator.Dispose();
        }


        /// <summary>按键值对去重后合并字典，拒绝同键不同值的冲突。</summary>
        /// <typeparam name="TKey">用于新字典默认相等比较的键类型。</typeparam>
        /// <typeparam name="TValue">参与键值对去重的值类型。</typeparam>
        /// <param name="dictionary">起始字典，合并过程不修改其内容。</param>
        /// <param name="dictionaries">依次合并的其他字典，均应非空引用。</param>
        /// <returns>未提供其他字典时返回原实例，否则返回使用默认键比较器的新字典。</returns>
        /// <exception cref="ArgumentException">去重后仍有多个键按默认比较器判为相等。</exception>
        public static Dictionary<TKey, TValue> Merge<TKey, TValue>(this Dictionary<TKey, TValue> dictionary,
            params Dictionary<TKey, TValue>[] dictionaries)
        {
            return dictionaries.Aggregate(dictionary,
                (current, dict) => dict.Union(current).ToDictionary(kv => kv.Key, kv => kv.Value));
        }
        /// <summary>将源字典的条目写入接收字典，默认保留已有值。</summary>
        /// <typeparam name="TKey">字典键类型。</typeparam>
        /// <typeparam name="TValue">对应的值类型。</typeparam>
        /// <param name="dict">接收条目的字典，由其比较器判断键是否重复。</param>
        /// <param name="addInDict">提供条目的字典，允许与接收字典为同一实例。</param>
        /// <param name="isOverride">true 时用源值覆盖重复键对应的旧值。</param>
        public static void AddRange<TKey, TValue>(this Dictionary<TKey, TValue> dict,
            Dictionary<TKey, TValue> addInDict, bool isOverride = false)
        {
            // 自合并时先复制源字典，避免覆盖写入使正在遍历的枚举器失效。
            if (ReferenceEquals(dict, addInDict))
            {
                addInDict = new Dictionary<TKey, TValue>(addInDict);
            }

            var enumerator = addInDict.GetEnumerator();

            while (enumerator.MoveNext())
            {
                var current = enumerator.Current;
                if (dict.ContainsKey(current.Key))
                {
                    if (isOverride)
                    {
                        dict[current.Key] = current.Value;
                    }

                    continue;
                }

                dict.Add(current.Key, current.Value);
            }

            enumerator.Dispose();
        }


        /// <summary>检查数组是否缺失或没有元素。</summary>
        /// <typeparam name="T">集合中元素的类型。</typeparam>
        /// <param name="collection">待测数组，允许为 null。</param>
        /// <returns>引用为空或长度为 0 时为 true，元素本身可以为空。</returns>
        public static bool IsNullOrEmpty<T>(this T[] collection) => collection == null || collection.Length == 0;
        /// <summary>检查列表是否缺失或没有元素。</summary>
        /// <typeparam name="T">集合中元素的类型。</typeparam>
        /// <param name="collection">待测列表，允许为 null。</param>
        /// <returns>引用为空或 Count 为 0 时为 true。</returns>
        public static bool IsNullOrEmpty<T>(this IList<T> collection) => collection == null || collection.Count == 0;
        /// <summary>检查序列是否缺失或没有元素，可能触发枚举。</summary>
        /// <typeparam name="T">集合中元素的类型。</typeparam>
        /// <param name="collection">待测序列，允许为 null。</param>
        /// <returns>引用为空或 Any 未发现元素时为 true。</returns>
        public static bool IsNullOrEmpty<T>(this IEnumerable<T> collection) => collection == null || !collection.Any();
        /// <summary>检查数组是否至少有一个位置。</summary>
        /// <typeparam name="T">集合中元素的类型。</typeparam>
        /// <param name="collection">待测数组，允许为 null。</param>
        /// <returns>引用非空且长度大于 0 时为 true，不检查元素值。</returns>
        public static bool IsNotNullAndEmpty<T>(this T[] collection) => !IsNullOrEmpty(collection);
        /// <summary>检查列表是否至少包含一项。</summary>
        /// <typeparam name="T">集合中元素的类型。</typeparam>
        /// <param name="collection">待测列表，允许为 null。</param>
        /// <returns>引用非空且 Count 大于 0 时为 true。</returns>
        public static bool IsNotNullAndEmpty<T>(this IList<T> collection) => !IsNullOrEmpty(collection);
        /// <summary>检查序列是否至少包含一项，可能触发枚举。</summary>
        /// <typeparam name="T">集合中元素的类型。</typeparam>
        /// <param name="collection">待测序列，允许为 null。</param>
        /// <returns>引用非空且 Any 发现元素时为 true。</returns>
        public static bool IsNotNullAndEmpty<T>(this IEnumerable<T> collection) => !IsNullOrEmpty(collection);
    }
}
