using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace YLFramework.Editor.Common
{
    /// <summary>固定行高的配表列表。视图只持有源槽位，空项、重复引用和重复业务 ID 都能独立选择。</summary>
    internal sealed class YLEditorEntries<T> : IDisposable where T : class
    {
        private readonly BaseListView _view;
        private readonly ScriptableObject _owner;
        private readonly Func<IList<T>> _source;
        private readonly Func<bool> _canWrite;
        private readonly List<int> _visible = new();
        private readonly YLEditorReorder _reorder;
        private T[] _snapshot = Array.Empty<T>();
        private Func<T, bool> _filter;
        private int[] _selection = Array.Empty<int>();
        private int[] _visibleSelection = Array.Empty<int>();
        private int[] _drag;
        private IList<T> _dragSource;
        private bool _disposed;

        internal YLEditorEntries(BaseListView view, ScriptableObject owner, Func<IList<T>> source, Func<bool> canWrite)
        {
            _view = view;
            _owner = owner;
            _source = source;
            _canWrite = canWrite;
            view.itemsSource = _visible;
            YLEditorInteraction.BindCollection(view);
            _reorder = new YLEditorReorder(view, BeginDrag, Accepts, Move);
            view.selectionChanged += OnSelectionChanged;
        }

        internal event Action Reordered;
        internal IReadOnlyList<int> VisibleSlots => _visible;
        internal IReadOnlyList<int> Selection => _selection;
        internal IReadOnlyList<int> VisibleSelection => _visibleSelection;

        internal bool IsCurrent() => !_disposed && _owner && _source() is { } rows &&
            EntryOrder.Matches(rows, _snapshot);

        internal void Refresh(Func<T, bool> filter = null) => Rebuild(filter, clearSelection: false);

        private void Rebuild(Func<T, bool> filter, bool clearSelection)
        {
            _reorder.Cancel();
            _drag = null;
            _dragSource = null;
            _filter = filter;
            var rows = !_disposed && _owner ? _source() : null;
            var snapshot = rows?.ToArray() ?? Array.Empty<T>();
            int[] selected = clearSelection ? Array.Empty<int>() : RestoreSelection(snapshot);
            _snapshot = snapshot;
            _visible.Clear();
            for (int i = 0; i < snapshot.Length; i++)
            {
                if (filter == null || filter(snapshot[i]))
                {
                    _visible.Add(i);
                }
            }
            if (clearSelection)
            {
                // 详情消费者会忽略旧快照的通知。先替换快照和可见槽位，再通知它们释放原对象。
                _view.ClearSelection();
            }
            else
            {
                _view.SetSelectionWithoutNotify(Array.Empty<int>());
            }
            _view.RefreshItems();
            SetSelection(selected);
        }

        private int[] RestoreSelection(T[] next)
        {
            if (_selection.Length == 0 || EntryOrder.Matches(next, _snapshot))
            {
                return _selection;
            }

            // 先留住原槽。外部重排后只跟随仍能确定身份的对象，不把已消失的行转交给同 ID 的替代品。
            bool SameEntry(T a, T b) => ReferenceEquals(a, b) ||
                a is UnityEngine.Object obj && obj && b is UnityEngine.Object other && obj == other;

            var result = new HashSet<int>();
            foreach (int slot in _selection)
            {
                if (slot < next.Length && SameEntry(next[slot], _snapshot[slot]))
                {
                    result.Add(slot);
                }
            }
            foreach (int slot in _selection)
            {
                var item = _snapshot[slot];
                if (item == null || slot < next.Length && SameEntry(item, next[slot]))
                {
                    continue;
                }
                int match = Array.FindIndex(next, row => SameEntry(item, row));
                if (match >= 0 && Array.FindIndex(next, match + 1, row => SameEntry(item, row)) < 0)
                {
                    result.Add(match);
                }
            }
            return result.OrderBy(index => index).ToArray();
        }

        internal void SetSelection(IEnumerable<int> slots)
        {
            _selection = slots.Where(slot => slot >= 0 && slot < _snapshot.Length).Distinct().OrderBy(slot => slot).ToArray();
            var indices = _selection.Select(slot => _visible.BinarySearch(slot)).Where(index => index >= 0).ToArray();
            _visibleSelection = indices.Select(index => _visible[index]).ToArray();
            _view.SetSelectionWithoutNotify(indices);
        }

        private void OnSelectionChanged(IEnumerable<object> items)
        {
            _selection = _visibleSelection = items.Cast<int>().OrderBy(slot => slot).ToArray();
        }

        private bool BeginDrag(int index)
        {
            // 过滤掉源槽位后，屏幕上的行间距无法唯一指向原列表中的插入点。
            if (_visible.Count != _snapshot.Length || !_selection.Contains(index) ||
                !IsCurrent() || !_canWrite())
            {
                return false;
            }
            _drag = _selection;
            _dragSource = _source();
            return !_dragSource.IsReadOnly;
        }

        private bool Accepts(int insertion)
        {
            if (!IsCurrent() || !ReferenceEquals(_dragSource, _source()))
            {
                Rebuild(_filter, clearSelection: true);
                return false;
            }
            return insertion >= 0 && insertion <= _snapshot.Length &&
                !_dragSource.IsReadOnly && _selection.SequenceEqual(_drag) && _canWrite();
        }

        private void Move(int insertion)
        {
            int destination = EntryOrder.Move(_owner, _dragSource, _drag, insertion);
            if (destination < 0)
            {
                return;
            }

            int count = _drag.Length;
            Refresh(_filter);
            SetSelection(Enumerable.Range(destination, count));
            Reordered?.Invoke();
        }

        public void Dispose()
        {
            _disposed = true;
            _view.selectionChanged -= OnSelectionChanged;
            _reorder.Dispose();
        }
    }
}
