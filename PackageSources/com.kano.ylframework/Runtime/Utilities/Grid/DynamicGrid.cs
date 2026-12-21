using System;
using System.Collections.Generic;

namespace YLFramework.Grids
{
    /// <summary>只记录已写入格子的稀疏二维网格，坐标可取任意 int 值，包括负数。</summary>
    /// <typeparam name="T">每个格子保存的值。</typeparam>
    /// <remarks>未写入时索引器返回默认值。可用 <see cref="Contains"/> 或 <see cref="TryGet"/> 区分空位与显式写入的默认值。</remarks>
    public class DynamicGrid<T>
    {
        private readonly Dictionary<(int x, int y), T> _grid = new();

        /// <summary>
        /// 已存储的格子数量。
        /// </summary>
        public int Count => _grid.Count;

        /// <summary>
        /// 是否没有任何已存储的格子。
        /// </summary>
        public bool IsEmpty => _grid.Count == 0;

        /// <summary>检查坐标是否仍有显式写入的条目。</summary>
        /// <param name="x">横坐标，可为负数。</param>
        /// <param name="y">纵坐标，可为负数。</param>
        /// <returns>存在条目时为 true，包括写入 default(T) 的坐标。</returns>
        public bool Contains(int x, int y)
        {
            return _grid.ContainsKey((x, y));
        }

        /// <summary>区分未存储的坐标和显式写入默认值的坐标。</summary>
        /// <param name="x">横坐标，可为负数。</param>
        /// <param name="y">纵坐标，可为负数。</param>
        /// <param name="value">已存储的值，缺失时为 default(T)。</param>
        /// <returns>找到条目时为 true，不取决于值是否为默认值。</returns>
        public bool TryGet(int x, int y, out T value)
        {
            return _grid.TryGetValue((x, y), out value);
        }

        /// <summary>实时访问所有已存储格子的坐标和值，顺序不固定。</summary>
        /// <param name="each">依次接收 x、y 和格子值，传 null 时不调用。</param>
        /// <remarks>遍历时请勿增删坐标。修改限制与异常由底层字典决定。</remarks>
        public void ForEach(Action<int, int, T> each)
        {
            foreach (var item in _grid)
            {
                each?.Invoke(item.Key.x, item.Key.y, item.Value);
            }
        }

        /// <summary>实时访问已存储的格子值，不传坐标，顺序不固定。</summary>
        /// <param name="each">接收每个条目的值，传 null 时不调用。</param>
        /// <remarks>遍历时请勿增删坐标。修改限制与异常由底层字典决定。</remarks>
        public void ForEach(Action<T> each)
        {
            foreach (var item in _grid)
            {
                each?.Invoke(item.Value);
            }
        }

        /// <summary>读取缺失坐标返回默认值，写入任何值都会创建或更新条目。</summary>
        /// <param name="indexX">横坐标，可为负数。</param>
        /// <param name="indexY">纵坐标，可为负数。</param>
        public T this[int indexX, int indexY]
        {
            get
            {
                return _grid.GetValueOrDefault((indexX, indexY));
            }
            set
            {
                _grid[(indexX, indexY)] = value;
            }
        }

        /// <summary>先处理全部已有条目，成功后再一次清空网格。</summary>
        /// <param name="cleanupItem">可选清理函数，每个条目调用一次，回调期间请勿修改网格。</param>
        /// <remarks>回调抛错时不会执行最后的清空，已完成的回调副作用保留。</remarks>
        public void Clear(Action<T> cleanupItem = null)
        {
            ForEach(cleanupItem);
            _grid.Clear();
        }
    }
}
