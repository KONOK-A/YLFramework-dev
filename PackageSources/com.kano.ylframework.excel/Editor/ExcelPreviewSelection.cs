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

        internal List<int> FilteredChanges => _filter switch
        {
            Filter.Add => _added,
            Filter.Update => _updated,
            Filter.Delete => _deleted,
            _ => null
        };

        internal Filter Current => _filter;
        internal int DeleteCount => _deleted.Count;
        internal int SelectedError => _selectedError;
        internal int SelectedChange => _selectedChange;

        internal void Reset(IReadOnlyList<ExcelChange> changes)
        {
            _added.Clear();
            _updated.Clear();
            _deleted.Clear();
            for (int index = 0; index < changes.Count; index++)
            {
                GetKindIndices(changes[index].Kind)?.Add(index);
            }

            _selectedChange = -1;
            _selectedError = -1;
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

        internal int SetFilter(Filter filter, int changeCount, int errorCount)
        {
            _filter = filter;
            if (filter == Filter.Errors)
            {
                _selectedError = errorCount == 0 ? -1 : Mathf.Clamp(_selectedError, 0, errorCount - 1);
                return _selectedError;
            }

            var filtered = FilteredChanges;
            int selectedRow;
            if (filtered == null)
            {
                _selectedChange = changeCount == 0 ? -1 : Mathf.Clamp(_selectedChange, 0, changeCount - 1);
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
