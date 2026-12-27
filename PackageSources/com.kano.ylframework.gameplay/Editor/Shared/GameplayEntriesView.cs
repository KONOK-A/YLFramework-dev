using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
#if UNITY_6000_2_OR_NEWER
using TreeState = UnityEditor.IMGUI.Controls.TreeViewState<int>;
#else
using TreeState = UnityEditor.IMGUI.Controls.TreeViewState;
#endif

namespace YLFramework.Editor.Domain
{
    /// <summary>技能、Buff 和任务共用的列表会话。窗口保留旧的按表状态，操作只使用当前投影中的实际槽位。</summary>
    internal abstract class GameplayEntriesView<T> : IDisposable where T : ScriptableObject
    {
        private readonly ScriptableObject _owner;
        private readonly TreeState _state;
        private readonly ListView _list;
        private readonly YLEditorEntries<T> _entries;
        private readonly string _noun;
        private DomainFields _fields;
        private bool _disposed;
        private int _detailVersion;

        protected GameplayWindowView View
        {
            get;
        }
        internal T Current
        {
            get; private set;
        }

        protected Action RefreshReferences
        {
            get; set;
        }

        // 同帧改动并保存时，脏计数可能未变。保持详情草稿，由关联区核对当前绑定。
        internal void RefreshProject()
        {
            Refresh(rebuildFields: false);
            RefreshReferences?.Invoke();
        }

        protected GameplayEntriesView(GameplayWindowView view, ScriptableObject owner, TreeState state, string noun)
        {
            View = view;
            _owner = owner;
            _state = state;
            _noun = noun;
            View.AddListTools(state.searchString, Filter, ShowCreateMenu, SearchHint);
            _list = View.AddEntryList(ShowContextMenu);
            _list.bindItem = Bind;
            _entries = new YLEditorEntries<T>(_list, owner, () => Rows, CanWrite);
            _entries.Reordered += UpdateSelection;
            _list.schedule.Execute(CheckChanges).Every(500);
            _list.selectionChanged += HandleSelection;
            _list.itemsChosen += HandleChosen;
        }

        protected abstract IList<T> Rows
        {
            get;
        }
        protected abstract int Id(T data);
        protected abstract string Title(T data);
        protected abstract void BindRow(GameplayEntryRow row, int slot, T data);
        protected abstract Foldout BuildFields(DomainFields fields, T data);
        protected abstract void AddCreationItems(YLEditorMenu menu, string prefix);
        protected abstract int[] Copy(T[] targets);
        protected abstract bool Delete(T[] targets, Func<bool> isCurrent);

        protected bool CanWrite() => !_disposed && DomainRootInspectorGUI.CanEdit(_owner);
        protected bool IsCurrent(T data) => !_disposed && data && Current == data && _entries.IsCurrent();

        // 关联列表已在原地刷新。写入前若另有外部变更，保留旧版本，交给 CheckChanges 核对整份详情。
        protected void ReferenceChanged(T data, int previousVersion)
        {
            if (IsCurrent(data) && _detailVersion == previousVersion)
            {
                _detailVersion = EditorUtility.GetDirtyCount(data);
                if (KeepMatchingFilter && !string.IsNullOrEmpty(_state.searchString) && !Matches(data))
                {
                    RefreshAfterEdit(reveal: true);
                    return;
                }
                UpdateDirtyState();
            }
        }

        internal void Restore()
        {
            var scroll = _state.scrollPos;
            RefreshList();
            SelectIds(_state.selectedIDs);
            if (scroll != Vector2.zero)
            {
                _list.schedule.Execute(() =>
                {
                    if (!_disposed)
                    {
                        _list.Q<ScrollView>().scrollOffset = scroll;
                    }
                });
            }
        }

        internal void Refresh(bool rebuildFields)
        {
            if (rebuildFields)
            {
                ReleaseFields();
            }
            RefreshList();
            UpdateSelection();
        }

        private void Filter(string query)
        {
            _state.searchString = query;
            Refresh(rebuildFields: false);
            if (string.IsNullOrEmpty(query))
            {
                RevealSelection();
            }
        }

        protected virtual string SearchHint => "搜索名称或 ID";
        protected virtual bool KeepMatchingFilter => false;

        protected virtual bool Matches(T item)
        {
            string query = _state.searchString;
            return item && (string.IsNullOrEmpty(query) ||
                Title(item).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                Id(item).ToString().Contains(query));
        }

        private void RefreshList()
        {
            _entries.Refresh(Matches);
            bool empty = _entries.VisibleSlots.Count == 0;
            _list.style.display = empty ? DisplayStyle.None : DisplayStyle.Flex;
            bool writable = CanWrite();
            View.CreateButton.SetEnabled(writable);
            View.CreateButton.tooltip = writable ? $"新建{_noun}" : "当前配表不可编辑";
            if (!empty)
            {
                View.SetListEmpty(null);
            }
            else if (Rows.Any(item => item))
            {
                View.SetListEmpty($"没有匹配的{_noun}", "清除搜索", _ => View.Search.value = string.Empty);
            }
            else
            {
                View.SetListEmpty($"配表中还没有{_noun}", $"新建{_noun}", writable ? ShowCreateMenu : null);
            }
        }

        private void Bind(VisualElement element, int index)
        {
            var row = (GameplayEntryRow)element;
            int slot = _entries.VisibleSlots[index];
            if (!_owner || slot >= Rows.Count || !Rows[slot])
            {
                row.Unbind();
                return;
            }
            BindRow(row, slot, Rows[slot]);
        }

        internal void SelectAndReveal(params int[] ids)
        {
            if (!KeepMatchingFilter || (!string.IsNullOrEmpty(_state.searchString) &&
                ids.Except(Rows.Where(Matches).Select(Id)).Any()))
            {
                View.SetSearch("");
                _state.searchString = "";
            }
            RefreshList();
            SelectIds(ids);
            RevealSelection();
            if (Current)
            {
                View.ShowDetails(true);
            }
        }

        private void SelectIds(IList<int> ids)
        {
            // 重复 ID 不能决定应打开哪一个对象。用户仍可逐行选中并修正它。
            if (ids.Count == 0)
            {
                _entries.SetSelection(Array.Empty<int>());
                UpdateSelection();
                return;
            }

            var slots = new Dictionary<int, int>();
            for (int i = 0; i < Rows.Count; i++)
            {
                if (Rows[i])
                {
                    int id = Id(Rows[i]);
                    if (!slots.TryAdd(id, i))
                    {
                        slots[id] = -1;
                    }
                }
            }
            _entries.SetSelection(ids.Where(id => slots.TryGetValue(id, out int slot) && slot >= 0).Select(id => slots[id]));
            UpdateSelection();
        }

        private void RevealSelection()
        {
            if (_list.selectedIndex >= 0)
            {
                _list.ScrollToItem(_list.selectedIndex);
            }
        }

        private void HandleSelection(IEnumerable<object> _) => UpdateSelection();

        private void HandleChosen(IEnumerable<object> items)
        {
            if (Current && _entries.IsCurrent())
            {
                View.ShowDetails(true);
            }
        }

        private void UpdateSelection()
        {
            if (_disposed || !_owner || !_entries.IsCurrent())
            {
                return;
            }
            var visible = _entries.VisibleSelection;
            var data = visible.Count == 1 ? Rows[visible[0]] : null;
            _state.selectedIDs = _entries.Selection.Where(i => Rows[i]).Select(i => Id(Rows[i])).ToList();
            int total = Rows.Count(item => item);
            int missing = Rows.Count - total;
            string count = string.IsNullOrEmpty(_state.searchString)
                ? $"共 {total} 项" : $"匹配 {_entries.VisibleSlots.Count} / {total} 项";
            string issue = missing > 0 ? $"    ·    {missing} 项引用失效，请检查配表" : string.Empty;
            View.ShowStatus($"{count}    ·    已选择 {visible.Count} 项{issue}",
                EditorUtility.IsDirty(_owner) || (data && EditorUtility.IsDirty(data)));

            if (!data)
            {
                ReleaseFields();
                View.ShowPlaceholder(visible.Count > 1
                    ? $"已选择 {visible.Count} 项，请选择单个条目进行编辑" : $"请选择要编辑的{_noun}");
                return;
            }

            View.Details.SetEnabled(DomainInspectorFields.CanEditEntry(data, _owner));
            if (Current == data)
            {
                View.UpdateTitle(Title(data), $"ID {Id(data)}");
                return;
            }
            ReleaseFields();
            Current = data;
            _detailVersion = EditorUtility.GetDirtyCount(data);
            View.ShowEntry(Title(data), $"ID {Id(data)}", data);
            _fields = new DomainFields(data, HandleChanged, _owner);
            // 先登记脚本字段，避免自动收集时重复。日常编辑的业务参数排在脚本绑定之前。
            var scriptSection = BuildFields(_fields, data);
            _fields.AddCustomFields(View.Details)?.PlaceBehind(scriptSection);
        }

        private void CheckChanges()
        {
            if (_disposed || !_owner)
            {
                return;
            }

            // 编辑期间保留当前输入。只有重建详情或提交本地修改后才能推进版本。
            bool stale = _fields != null && !Current;
            if (Current)
            {
                var focused = View.Details.focusController?.focusedElement as VisualElement;
                bool editing = View.HasFocus && focused != null && View.Details.Contains(focused);
                stale = !editing && EditorUtility.GetDirtyCount(Current) != _detailVersion;
            }
            if (stale || !_entries.IsCurrent())
            {
                Refresh(rebuildFields: stale);
                return;
            }
            UpdateDirtyState();
        }

        private void UpdateDirtyState()
        {
            View.UpdateDirtyState(EditorUtility.IsDirty(_owner) || (Current && EditorUtility.IsDirty(Current)));
        }

        private void HandleChanged(string path, bool reload)
        {
            if (!Current || _disposed || !_owner)
            {
                return;
            }

            _detailVersion = EditorUtility.GetDirtyCount(Current);
            if (!reload && path is not ("id" or "skillName" or "buffName" or "missionName") && Matches(Current))
            {
                if (path == "description" || path.StartsWith("icon", StringComparison.Ordinal))
                {
                    if (path == "description" && KeepMatchingFilter && !string.IsNullOrEmpty(_state.searchString))
                    {
                        Refresh(rebuildFields: false);
                    }
                    else if (_list.selectedIndex >= 0)
                    {
                        _list.RefreshItem(_list.selectedIndex);
                    }
                }
                UpdateDirtyState();
                return;
            }

            RefreshAfterEdit(!Matches(Current));
        }

        private void RefreshAfterEdit(bool reveal)
        {
            if (reveal)
            {
                // 编辑后不再匹配筛选时，原本隐藏的选中行不应重新抢走当前字段的焦点。
                _entries.SetSelection(_entries.VisibleSelection);
                View.SetSearch("");
                _state.searchString = "";
            }
            Refresh(rebuildFields: false);
            if (reveal)
            {
                RevealSelection();
            }
        }

        private void ShowCreateMenu(Button button)
        {
            if (CanWrite())
            {
                var menu = new YLEditorMenu();
                AddCreationItems(menu, "");
                menu.Open(button);
            }
        }

        protected virtual void AddClipboardItems(YLEditorMenu menu, T[] targets, Func<bool> isCurrent)
        {
        }

        private void ShowContextMenu(int slot, Vector2 point)
        {
            if (!View.CommitFields() || !_entries.IsCurrent())
            {
                return;
            }
            var menu = new YLEditorMenu();
            if (slot >= 0 && _entries.VisibleSlots.Contains(slot))
            {
                var visible = _entries.VisibleSelection;
                var slots = visible.Contains(slot) ? visible.ToArray() : new[] { slot };
                var targets = slots.Select(i => Rows[i]).ToArray();
                string query = _state.searchString;
                bool StillCurrent() => CanWrite() && query == _state.searchString && _entries.IsCurrent() &&
                    slots.All(i => i < Rows.Count) && slots.Select(i => Rows[i]).SequenceEqual(targets) && targets.All(Matches) &&
                    GameplayEntrySelection.ContainsTargets(Rows, targets, Id);
                string reason = !CanWrite() ? "当前配表不可编辑" :
                    !StillCurrent() ? "请先修正重复 ID 或失效引用" : null;
                menu.Add("创建副本", () =>
                {
                    if (StillCurrent())
                    {
                        SelectAndReveal(Copy(targets));
                    }
                }, reason);
                AddClipboardItems(menu, targets, StillCurrent);
                if (targets.Length == 1)
                {
                    menu.Add("定位资产", () =>
                    {
                        if (targets[0])
                        {
                            EditorGUIUtility.PingObject(targets[0]);
                        }
                    });
                }
                menu.AddSeparator();
                menu.Add("删除…", () =>
                {
                    if (!StillCurrent())
                    {
                        return;
                    }
                    try
                    {
                        if (Delete(targets, StillCurrent))
                        {
                            _entries.SetSelection(Array.Empty<int>());
                        }
                    }
                    finally
                    {
                        // 物理删除可能只完成了前几项。确认被取消时保留原选区和输入。
                        if (!_disposed && _owner && !_entries.IsCurrent())
                        {
                            Refresh(rebuildFields: true);
                        }
                    }
                }, reason, isDangerous: true);
            }
            else if (slot < 0)
            {
                string query = _state.searchString;
                AddClipboardItems(menu, Array.Empty<T>(),
                    () => CanWrite() && query == _state.searchString && _entries.IsCurrent());
            }
            // 可创建的脚本类型可能很多，优先显示针对选中行的操作。
            if (CanWrite())
            {
                if (slot >= 0)
                {
                    menu.AddSeparator();
                }
                AddCreationItems(menu, "新建 · ");
            }
            menu.Open(_list, point);
        }

        private void ReleaseFields()
        {
            RefreshReferences = null;
            _fields?.Dispose();
            _fields = null;
            Current = null;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _state.scrollPos = _list.Q<ScrollView>().scrollOffset;
            _list.selectionChanged -= HandleSelection;
            _list.itemsChosen -= HandleChosen;
            _entries.Reordered -= UpdateSelection;
            _entries.Dispose();
            ReleaseFields();
        }
    }

    /// <summary>公共扩展树与独立窗口共用目标复核和删除风险提示。实际写入仍由原领域命令负责。</summary>
    internal static class GameplayEntrySelection
    {
        internal static bool ContainsTargets<T>(IList<T> rows, T[] targets, Func<T, int> id) where T : ScriptableObject
        {
            if (rows == null || targets.Length == 0)
            {
                return false;
            }

            var expected = new Dictionary<int, T>();
            foreach (var target in targets)
            {
                if (!target || !expected.TryAdd(id(target), target))
                {
                    return false;
                }
            }

            int matched = 0;
            foreach (var row in rows)
            {
                if (row && expected.TryGetValue(id(row), out var target))
                {
                    if (row != target)
                    {
                        return false;
                    }
                    expected[id(row)] = null;
                    matched++;
                }
            }
            return matched == expected.Count;
        }

        internal static bool ConfirmDelete(ScriptableObject root, string noun, string[] titles,
            Func<string, string, string, string, bool> confirm)
        {
            var names = string.Join("\n", titles.Take(8).Select(title => "• " + title));
            if (titles.Length > 8)
            {
                names += $"\n另有 {titles.Length - 8} 项";
            }
            string message = $"从「{root.name}」移除以下 {titles.Length} 项{noun}？\n\n{names}\n\n" +
                $"配表内的子资产和受管目录下的独占{noun}文件会被删除，外部资产仅解除引用。删除文件无法撤销，其他引用可能失效。";
            return confirm("删除" + noun, message, "删除", "取消");
        }
    }
}
