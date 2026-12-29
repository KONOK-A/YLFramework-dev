using System;
using System.Collections.Generic;

namespace YLFramework.UI
{
    public sealed partial class UIList
    {
        private bool _selectionDirty;
        private readonly HashSet<int> _selected = new();
        private readonly List<string> _keys = new();
        private readonly Dictionary<string, int> _indices = new(StringComparer.Ordinal);
        private readonly HashSet<string> _selectedKeys = new(StringComparer.Ordinal);

        /// <summary>查询当前选中状态，不要求已经创建实例。</summary>
        /// <param name="index">从零开始的数据下标。</param>
        /// <returns>仅在有效且已选中时返回 true。</returns>
        public bool IsSelected(int index)
        {
            if (index < 0 || index >= Count)
            {
                return false;
            }
            // 集合已提交，但 UIList 可能排在调用方的 OnChanged 监听之后，不能查询上次布局的键。
            return _source.HasKeys ? _selectedKeys.Contains(_source.Key(index)) : _selected.Contains(index);
        }

        // 布局只读取本轮已验证的条目快照，滚动过程中无须重复运行调用方的取键函数。
        internal bool IsRowSelected(int index) =>
            _source.HasKeys ? _selectedKeys.Contains(_keys[index]) : _selected.Contains(index);

        /// <summary>设置条目的选中状态。单选模式选中新项会取消旧项，重绘受影响的可见项。</summary>
        /// <param name="index">从零开始的数据下标。</param>
        /// <param name="selected">默认选中，false 表示取消。</param>
        /// <returns>状态发生变化时返回 true，越界、未启用选择或状态相同时返回 false。</returns>
        public bool SetSelected(int index, bool selected = true)
        {
            if (selection == UIListSelection.None || index < 0 || index >= Count)
            {
                return false;
            }
            string key = _source.HasKeys ? _source.Key(index) : null;
            bool previous = _source.HasKeys ? _selectedKeys.Contains(key) : _selected.Contains(index);
            if (previous == selected)
            {
                return false;
            }

            if (selected && selection == UIListSelection.Single)
            {
                ClearSelectionState();
            }
            if (_source.HasKeys)
            {
                SetMembership(_selectedKeys, key, selected);
            }
            else
            {
                SetMembership(_selected, index, selected);
            }
            bool keyChanged = _source.HasKeys && (index >= _keys.Count || _keys[index] != key);
            RequestSelectionLayout(keyChanged);
            return true;
        }

        /// <summary>清除全部选择并重绘受影响的可见项，保留数据和滚动位置。</summary>
        public void ClearSelection()
        {
            if (_selected.Count != 0 || _selectedKeys.Count != 0)
            {
                ClearSelectionState();
                RequestSelectionLayout(keyChanged: false);
            }
        }

        private void RequestSelectionLayout(bool keyChanged)
        {
            _selectionDirty = true;
            if (keyChanged || Count != _metrics.Count)
            {
                Refresh();
            }
            else
            {
                RequestLayout();
            }
        }

        private void ClearSelectionState()
        {
            _selected.Clear();
            _selectedKeys.Clear();
        }

        private static void SetMembership<T>(HashSet<T> selected, T value, bool included)
        {
            if (included)
            {
                selected.Add(value);
            }
            else
            {
                selected.Remove(value);
            }
        }

        // 更新前从旧快照取得滚动锚点，选择始终按当前数据源判断。没有标识时选择跟随位置。
        private int RebuildKeys(int anchor)
        {
            _indices.Clear();
            if (!_source.HasKeys)
            {
                _keys.Clear();
                _selected.RemoveWhere(index => index >= Count);
                return anchor;
            }

            string prior = anchor >= 0 && anchor < _keys.Count ? _keys[anchor] : null;
            _keys.Clear();
            for (int i = 0; i < Count; i++)
            {
                string key = _source.Key(i);
                if (string.IsNullOrEmpty(key) || !_indices.TryAdd(key, i))
                {
                    throw new InvalidOperationException($"UIList 第 {i} 项的稳定标识为空或重复。");
                }
                _keys.Add(key);
            }

            _selectedKeys.RemoveWhere(key => !_indices.ContainsKey(key));
            return prior != null && _indices.TryGetValue(prior, out int current) ? current : anchor;
        }
    }
}
