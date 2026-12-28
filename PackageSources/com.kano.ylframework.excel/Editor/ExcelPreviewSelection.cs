using System;
using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Integrations.Excel.Editor
{
    /// <summary>保存导入差异的分类索引和选中位置，切换筛选时优先显示原选中项。</summary>
    internal sealed class ExcelPreviewSelection
    {
        internal enum Filter
        {
            All,
            Add,
            Update,
            Delete,
            Errors
        }

        private readonly List<int> _added = new List<int>();
        private readonly List<int> _updated = new List<int>();
        private readonly List<int> _deleted = new List<int>();

        private readonly List<(string Key, string Before, string After)> _rows = new List<(string, string, string)>();
        private Filter _filter;
        private int _selectedChange = -1;
        private int _selectedError = -1;

        internal string ChangeSummary => $"新增 {_added.Count}  ·  更新 {_updated.Count}  ·  删除 {_deleted.Count}";

        private List<int> GetKindIndices(ExcelChangeKind kind) => kind switch
        {
            ExcelChangeKind.Add => _added,
            ExcelChangeKind.Update => _updated,
            ExcelChangeKind.Delete => _deleted,
            _ => null
        };

        private List<int> KindIndices => _filter switch
        {
            Filter.Add => _added,
            Filter.Update => _updated,
            Filter.Delete => _deleted,
            _ => null
        };

        internal Filter Current => _filter;
        internal string Search { get; set; } = "";
        internal bool HasNames
        {
            get; private set;
        }
        internal List<int> FilteredChanges
        {
            get; private set;
        }
        internal int AddCount => _added.Count;
        internal int UpdateCount => _updated.Count;
        internal int DeleteCount => _deleted.Count;
        internal int SelectedError => _selectedError;
        internal int SelectedChange => _selectedChange;

        internal void Reset(IReadOnlyList<ExcelChange> changes, string nameField)
        {
            Search = "";
            HasNames = false;
            _rows.Clear();
            _added.Clear();
            _updated.Clear();
            _deleted.Clear();
            for (int index = 0; index < changes.Count; index++)
            {
                var change = changes[index];
                GetKindIndices(change.Kind)?.Add(index);
                // 每份计划只解析一次。改名前后的名称都要可查，即便只有价格等其他字段发生变化。
                string before = ExcelPreviewText.ReadName(change.Before, nameField);
                string after = ExcelPreviewText.ReadName(change.After, nameField);
                HasNames |= !string.IsNullOrWhiteSpace(before) || !string.IsNullOrWhiteSpace(after);
                _rows.Add((change.Key, before, after));
            }

            _selectedChange = -1;
            _selectedError = -1;
        }

        internal string RowName(int index)
        {
            var (_, before, after) = _rows[index];
            return string.IsNullOrWhiteSpace(after) ? before : after;
        }

        private List<int> FilterChanges()
        {
            var indices = KindIndices;
            string query = Search.Trim();
            if (query.Length == 0)
            {
                return indices;
            }

            bool Matches(string value) => value?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
            var matches = new List<int>();
            int count = indices?.Count ?? _rows.Count;
            for (int row = 0; row < count; row++)
            {
                int index = indices?[row] ?? row;
                var item = _rows[index];
                if (Matches(item.Key) || Matches(item.Before) || Matches(item.After))
                {
                    matches.Add(index);
                }
            }
            return matches;
        }

        internal bool SelectRow(int index, bool error)
        {
            ref int current = ref (error ? ref _selectedError : ref _selectedChange);
            if (current == index)
            {
                return false;
            }
            current = index;
            return true;
        }

        internal int SetFilter(Filter filter, int errorCount)
        {
            _filter = filter;
            if (filter == Filter.Errors)
            {
                FilteredChanges = null;
                _selectedError = errorCount == 0 ? -1 : Mathf.Clamp(_selectedError, 0, errorCount - 1);
                return _selectedError;
            }

            FilteredChanges = FilterChanges();
            var filtered = FilteredChanges;
            int selectedRow;
            if (filtered == null)
            {
                _selectedChange = _rows.Count == 0 ? -1 : Mathf.Clamp(_selectedChange, 0, _rows.Count - 1);
                selectedRow = _selectedChange;
            }
            else
            {
                // 分类列表按原差异索引递增保存。把原选中索引换算为筛选后的可见行，未命中才选首项。
                selectedRow = filtered.BinarySearch(_selectedChange);
                if (filtered.Count > 0 && selectedRow < 0)
                {
                    selectedRow = 0;
                    _selectedChange = filtered[0];
                }
            }

            return selectedRow;
        }
    }
}
