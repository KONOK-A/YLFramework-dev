using System;
using UnityEngine;

namespace YLFramework.Grids
{
    /// <summary>用矩形数组存储从零开始的二维坐标，允许按原坐标保留交集并调整尺寸。</summary>
    /// <typeparam name="T">格子存储的值类型或引用类型。</typeparam>
    /// <remarks>越界时索引器会记录警告，无需警告时用 TryGet 或 TrySet。覆盖和缩小网格不会自动释放原元素持有的资源。</remarks>
    public class NormalGrid<T>
    {
        private T[,] _grid;

        /// <summary>
        /// 网格宽度（x 方向的有效坐标数量）。
        /// </summary>
        public int Width
        {
            get; private set;
        }

        /// <summary>
        /// 网格高度（y 方向的有效坐标数量）。
        /// </summary>
        public int Height
        {
            get; private set;
        }

        /// <summary>
        /// 网格总格子数（Width * Height）。
        /// </summary>
        public int Count => Width * Height;

        /// <summary>
        /// 网格是否为空（Width 或 Height 为 0）。
        /// </summary>
        public bool IsEmpty => Width == 0 || Height == 0;

        /// <summary>创建矩形网格，每个格子初始为 default(T)。</summary>
        /// <param name="width">非负的列数，允许为 0。</param>
        /// <param name="height">非负的行数，允许为 0。</param>
        /// <exception cref="ArgumentOutOfRangeException">任一尺寸为负数，或总格数超过 int.MaxValue。</exception>
        public NormalGrid(int width, int height)
        {
            ValidateSize(width, height);
            _grid = new T[width, height];
            Width = width;
            Height = height;
        }

        /// <summary>读写指定格子，越界时记录警告，读取返回默认值，写入被忽略。</summary>
        /// <param name="indexX">列坐标，从 0 到 Width 减一。</param>
        /// <param name="indexY">行坐标，从 0 到 Height 减一。</param>
        public T this[int indexX, int indexY]
        {
            get
            {
                if (IsInBounds(indexX, indexY))
                {
                    return _grid[indexX, indexY];
                }

                Debug.LogWarning($"FrameWorkError: out of bounds [{indexX}:{indexY}] in grid[{Width}:{Height}]");
                return default;
            }
            set
            {
                if (IsInBounds(indexX, indexY))
                {
                    _grid[indexX, indexY] = value;
                }
                else
                {
                    Debug.LogWarning($"FrameWorkError: out of bounds [{indexX}:{indexY}] in grid[{Width}:{Height}]");
                }
            }
        }

        /// <summary>检查坐标是否落在当前矩形内。</summary>
        /// <param name="x">从 0 开始的列坐标。</param>
        /// <param name="y">从 0 开始的行坐标。</param>
        /// <returns>两个坐标均非负且分别小于 Width、Height 时为 true。</returns>
        public bool IsInBounds(int x, int y)
        {
            return x >= 0 && x < Width && y >= 0 && y < Height;
        }

        /// <summary>按坐标读取格子，越界时不记录警告。</summary>
        /// <param name="x">从 0 开始的列坐标。</param>
        /// <param name="y">从 0 开始的行坐标。</param>
        /// <param name="value">格子当前的值，越界时为 default(T)。</param>
        /// <returns>坐标有效时为 true，即使格子仍为默认值。</returns>
        public bool TryGet(int x, int y, out T value)
        {
            if (IsInBounds(x, y))
            {
                value = _grid[x, y];
                return true;
            }

            value = default;
            return false;
        }

        /// <summary>按坐标写入格子，越界时不记录警告。</summary>
        /// <param name="x">从 0 开始的列坐标。</param>
        /// <param name="y">从 0 开始的行坐标。</param>
        /// <param name="value">要写入的新值。</param>
        /// <returns>写入成功时为 true，越界时返回 false 且保留原内容。</returns>
        public bool TrySet(int x, int y, T value)
        {
            if (!IsInBounds(x, y))
            {
                return false;
            }

            _grid[x, y] = value;
            return true;
        }

        /// <summary>用同一个值覆盖整个网格。</summary>
        /// <param name="t">写入每个格子的值，引用类型会让所有格子指向同一实例。</param>
        public void Fill(T t)
        {
            for (var x = 0; x < Width; x++)
            {
                for (var y = 0; y < Height; y++)
                {
                    _grid[x, y] = t;
                }
            }
        }

        /// <summary>逐列从小到大填充，每列按 y 递增生成新值。</summary>
        /// <param name="valueGetter">依次接收 x、y 并返回该格的新值，回调期间请勿调整网格尺寸。</param>
        /// <remarks>回调抛错会中断填充，之前写入的格子不会回滚。</remarks>
        /// <exception cref="ArgumentNullException">生成函数为 null。</exception>
        public void Fill(Func<int, int, T> valueGetter)
        {
            if (valueGetter == null)
            {
                throw new ArgumentNullException(nameof(valueGetter));
            }

            for (var x = 0; x < Width; x++)
            {
                for (var y = 0; y < Height; y++)
                {
                    _grid[x, y] = valueGetter(x, y);
                }
            }
        }

        /// <summary>保留相同坐标的交集数据，丢弃越界项，新增格子使用 default(T)。</summary>
        /// <param name="width">非负的列数，允许为 0。</param>
        /// <param name="height">非负的行数，允许为 0。</param>
        /// <exception cref="ArgumentOutOfRangeException">任一尺寸为负数，或总格数超过 int.MaxValue。</exception>
        public void Resize(int width, int height)
        {
            ResizeInternal(width, height, null);
        }

        /// <summary>保留交集数据，仅对新增格子调用初值函数，丢弃新范围外的数据。</summary>
        /// <param name="width">非负的列数，允许为 0。</param>
        /// <param name="height">非负的行数，允许为 0。</param>
        /// <param name="addValueGetter">接收新增格子的 x、y，先按 x 递增，每列按 y 递增。</param>
        /// <remarks>全部初值生成成功后才替换数组和尺寸。回调自行修改原网格或外部对象的副作用不会回滚。</remarks>
        /// <exception cref="ArgumentNullException">生成函数为 null，即使没有新增格子也会拒绝。</exception>
        /// <exception cref="ArgumentOutOfRangeException">任一尺寸为负数，或总格数超过 int.MaxValue。</exception>
        public void Resize(int width, int height, Func<int, int, T> addValueGetter)
        {
            if (addValueGetter == null)
            {
                throw new ArgumentNullException(nameof(addValueGetter));
            }

            ResizeInternal(width, height, addValueGetter);
        }

        /// <summary>在新数组中保留交集并填充新增格子，全部准备完成后再替换网格与尺寸。</summary>
        private void ResizeInternal(int width, int height, Func<int, int, T> addValueGetter)
        {
            ValidateSize(width, height);

            var newGrid = new T[width, height];

            var copyWidth = Math.Min(Width, width);
            var copyHeight = Math.Min(Height, height);
            for (var x = 0; x < copyWidth; x++)
            {
                for (var y = 0; y < copyHeight; y++)
                {
                    newGrid[x, y] = _grid[x, y];
                }
            }

            if (addValueGetter != null)
            {
                for (var x = 0; x < width; x++)
                {
                    for (var y = 0; y < height; y++)
                    {
                        if (x >= copyWidth || y >= copyHeight)
                        {
                            newGrid[x, y] = addValueGetter(x, y);
                        }
                    }
                }
            }

            Width = width;
            Height = height;
            _grid = newGrid;
        }

        /// <summary>逐列访问每个格子的坐标和值，列内按 y 递增。</summary>
        /// <param name="each">依次接收 x、y 和格子值，传 null 时不调用。</param>
        /// <remarks>遍历固定使用开始时的数组及尺寸。回调中 Resize 不改变本轮范围，但未复制元素，仍可看到对原数组后续格子的修改。</remarks>
        public void ForEach(Action<int, int, T> each)
        {
            // 快照本次遍历的存储与边界，避免回调中 Resize 后旧索引访问新数组。
            var grid = _grid;
            var width = Width;
            var height = Height;
            for (var x = 0; x < width; x++)
            {
                for (var y = 0; y < height; y++)
                {
                    each?.Invoke(x, y, grid[x, y]);
                }
            }
        }

        /// <summary>逐列访问每个格子的值，列内按 y 递增。</summary>
        /// <param name="each">接收格子值，传 null 时不调用。</param>
        /// <remarks>遍历固定使用开始时的数组及尺寸。回调中 Resize 不改变本轮范围，但未复制元素，仍可看到对原数组后续格子的修改。</remarks>
        public void ForEach(Action<T> each)
        {
            var grid = _grid;
            var width = Width;
            var height = Height;
            for (var x = 0; x < width; x++)
            {
                for (var y = 0; y < height; y++)
                {
                    each?.Invoke(grid[x, y]);
                }
            }
        }

        /// <summary>逐格清理并写回 default(T)，保留网格尺寸。</summary>
        /// <param name="cleanupItem">可选的清理函数，写回前接收当前值，包括默认值和重复引用。回调期间请勿调整尺寸。</param>
        /// <remarks>回调抛错时停止，之前的格子已重置，当前格子尚未写回。</remarks>
        public void Clear(Action<T> cleanupItem = null)
        {
            for (var x = 0; x < Width; x++)
            {
                for (var y = 0; y < Height; y++)
                {
                    cleanupItem?.Invoke(_grid[x, y]);
                    _grid[x, y] = default;
                }
            }
        }

        /// <summary>拒绝负尺寸或总格子数超出 int 上限的请求，实际数组分配仍受可用内存限制。</summary>
        private static void ValidateSize(int width, int height)
        {
            if (width < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(width), width, "网格宽度不能为负数。");
            }

            if (height < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(height), height, "网格高度不能为负数。");
            }

            if ((long)width * height > int.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(width), "网格总元素数超出支持上限。");
            }
        }
    }
}
