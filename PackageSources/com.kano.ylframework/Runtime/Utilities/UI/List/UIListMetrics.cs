using System;
using UnityEngine;

namespace YLFramework.UI
{
    // 统一在主轴坐标计算。固定网格每行是一个单元，动态线性按实测值维护前缀位置。
    internal sealed class UIListMetrics
    {
        private int _columns;
        private int _lines;
        private float _estimate;
        private float _gap;
        private float _leading;
        private float _trailing;
        private float[] _sizes;
        private float[] _starts;

        internal int Count
        {
            get; private set;
        }
        internal float Length
        {
            get; private set;
        }

        internal void Reset(int count, int columns, float estimate, float gap, float leading, float trailing,
            bool measured, int firstDirty = 0, int lastDirty = int.MaxValue)
        {
            // 局部更新保留前面的测量结果；起始留白或间距改变时，所有后续位置都受影响。
            int first = Math.Min(Count, firstDirty);
            bool resetOffsets = _starts == null || leading != _leading || gap != _gap;
            Count = count;
            _columns = columns;
            _lines = count == 0 ? 0 : 1 + (count - 1) / columns;
            _estimate = estimate;
            _gap = gap;
            _leading = leading;
            _trailing = trailing;
            if (measured)
            {
                if (_sizes == null || _sizes.Length < count)
                {
                    int capacity = Math.Max(count, (_sizes?.Length ?? 0) * 2);
                    Array.Resize(ref _sizes, capacity);
                    Array.Resize(ref _starts, capacity);
                }
                for (int i = first; i < count && i <= lastDirty; i++)
                {
                    _sizes[i] = estimate;
                }
            }
            else
            {
                _sizes = null;
                _starts = null;
            }
            Recalculate(resetOffsets ? 0 : first);
        }

        internal float Start(int index) => LineStart(index / _columns);
        internal float Size(int index) => _sizes == null ? _estimate : _sizes[index];

        private float LineStart(int line) =>
            _starts == null ? _leading + line * (_estimate + _gap) : _starts[line];

        internal bool Measure(int index, float size)
        {
            if (!(size > 0) || float.IsInfinity(size))
            {
                size = _estimate;
            }
            if (Mathf.Abs(_sizes[index] - size) < 0.01f)
            {
                return false;
            }
            _sizes[index] = size;
            return true;
        }

        internal void Recalculate(int first)
        {
            if (_starts != null)
            {
                for (int i = first; i < Count; i++)
                {
                    _starts[i] = i == 0 ? _leading : _starts[i - 1] + _sizes[i - 1] + _gap;
                }
            }
            Length = (_lines == 0 ? _leading : LineStart(_lines - 1) + Size(Count - 1)) + _trailing;
        }

        internal float ClampOffset(float offset, float viewport) =>
            Mathf.Clamp(offset, 0f, Mathf.Max(0f, Length - viewport));

        internal int Anchor(float offset)
        {
            if (_lines == 0)
            {
                return -1;
            }
            return Math.Min(_lines - 1, FindLine(offset, byEnd: true)) * _columns;
        }

        // 区间左闭右开。与视口恰好相切的条目不计入可见数，弹性越界时按最近边界预留条目。
        internal void Range(float offset, float viewport, int buffer, out int first, out int end)
        {
            if (viewport <= 0 || Count == 0)
            {
                first = 0;
                end = 0;
                return;
            }
            float start = ClampOffset(offset, viewport);
            int firstLine = Math.Max(0, FindLine(start, byEnd: true) - buffer);
            long endLine = (long)FindLine(start + viewport, byEnd: false) + buffer;
            first = (int)Math.Min(Count, (long)firstLine * _columns);
            end = (int)Math.Min(Count, endLine * _columns);
        }

        private int FindLine(float position, bool byEnd)
        {
            if (_starts == null)
            {
                float stride = _estimate + _gap;
                float offset = position - _leading;
                int line = byEnd
                    ? Mathf.FloorToInt((offset + _gap) / stride)
                    : Mathf.CeilToInt(offset / stride);
                return Mathf.Clamp(line, 0, _lines);
            }

            int low = 0;
            int high = _lines;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                bool before = byEnd
                    ? _starts[middle] + _sizes[middle] <= position
                    : _starts[middle] < position;
                if (before)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }
            return low;
        }
    }
}
