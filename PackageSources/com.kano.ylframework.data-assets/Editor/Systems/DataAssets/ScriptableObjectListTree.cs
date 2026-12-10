using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using YLFramework.DataAssets;
using YLFramework.Editor.Common;
#if UNITY_6000_2_OR_NEWER
using TreeViewItem = UnityEditor.IMGUI.Controls.TreeViewItem<int>;
#endif

namespace YLFramework.Editor.DataAssets
{
    /// <summary>将根列表槽位展示为多列树，保留坏引用的可选中性，并提供显式作者操作。</summary>
    public sealed class ScriptableObjectListTree : ReorderableTreeView<ScriptableObjectData>
    {
        private readonly ScriptableObjectConfigs _owner;
        private ScriptableObjectData[] _rows = Array.Empty<ScriptableObjectData>();
        private readonly GUIContent _content = new GUIContent();
        /// <summary>单选条目时返回条目引用，多选、空选或缺失槽位时通知空引用。</summary>
        public Action<ScriptableObjectData> Selected;
        /// <summary>作者命令刷新完成或实际拖动重排后的通知，不保证资产已保存。</summary>
        public Action Changed;
        internal Action OpenDetails;
        internal Action SearchUpdated;

        /// <summary>绑定根的实时列表并建立表头和行快照；使用方结束时须释放树的继承订阅。</summary>
        /// <param name="owner">列表及其 Undo 数据的所属根。</param>
        /// <param name="state">窗口保留的树展示状态。</param>
        public ScriptableObjectListTree(ScriptableObjectConfigs owner, TreeViewState state)
            : base(owner, () => owner.configs, state, new MultiColumnHeader(CreateHeader()))
        {
            this._owner = owner;
            rowHeight = 28;
            showAlternatingRowBackgrounds = true;
            multiColumnHeader.height = 22;
            multiColumnHeader.sortingChanged += SortChanged;
            Reload();
        }

        /// <summary>配置图标、ID 与名称列，仅允许按 ID 或名称排序。</summary>
        private static MultiColumnHeaderState CreateHeader() => new MultiColumnHeaderState(new[]
        {
            new MultiColumnHeaderState.Column { headerContent = new GUIContent("图标"), width = 42, minWidth = 42, maxWidth = 42, canSort = false, autoResize = false },
            new MultiColumnHeaderState.Column { headerContent = new GUIContent("ID"), width = 65, minWidth = 45, maxWidth = 90, canSort = true, autoResize = false },
            new MultiColumnHeaderState.Column { headerContent = new GUIContent("名称"), width = 220, minWidth = 80, canSort = true, autoResize = false }
        });

        /// <summary>保存当前列表引用快照，并为每个槽位创建独立行，不删除空项或合并重复 ID。</summary>
        protected override void OnBuildRoot(TreeViewItem root, IList<ScriptableObjectData> data)
        {
            _rows = data.ToArray();
            // TreeView ID是槽位，不是业务ID；坏配置/重复ID仍可选中并修复。
            for (var i = 0; i < _rows.Length; i++)
            {
                var item = _rows[i];
                root.AddChild(new TreeViewItem(i + 1, 0, item ? item.id + " " + item.configName : "（引用缺失）"));
            }
        }

        protected override IList<TreeViewItem> BuildRows(TreeViewItem root)
        {
            // 搜索只筛除不匹配的行，保留配表当前的排序。
            if (hasSearch && root.children != null)
            {
                return root.children.Where(item => DoesItemMatchSearch(item, searchString)).ToList();
            }
            return base.BuildRows(root);
        }

        protected override void SearchChanged(string newSearch)
        {
            base.SearchChanged(newSearch);
            SearchUpdated?.Invoke();
        }

        /// <summary>按树行 ID 借读快照条目；越界或缺失槽位返回空引用。</summary>
        /// <param name="rowId">从 1 开始的槽位行 ID，不是配置的业务 ID。</param>
        public ScriptableObjectData GetData(int rowId) => rowId > 0 && rowId <= _rows.Length ? _rows[rowId - 1] : null;

        internal IList<int> GetVisibleSelection()
        {
            var selection = GetSelection();
            if (!hasSearch || selection.Count == 0)
            {
                return selection;
            }
            var visibleRows = new HashSet<int>(GetRows().Select(row => row.id));
            return selection.Where(visibleRows.Contains).ToArray();
        }

        internal bool TrySelectSlot(int row, ScriptableObjectData expected)
        {
            var rows = _owner.configs;
            if (rows == null || row < 0 || row >= rows.Count || row >= _rows.Length ||
                !ReferenceEquals(rows[row], expected) || !ReferenceEquals(_rows[row], expected))
            {
                return false;
            }
            SetSelection(new[] { row + 1 }, TreeViewSelectionOptions.FireSelectionChanged | TreeViewSelectionOptions.RevealAndFrame);
            return true;
        }

        internal void FitColumns(float width, bool canSort)
        {
            var header = multiColumnHeader.state;
            header.columns[1].canSort = canSort;
            header.columns[2].canSort = canSort;
            var name = header.columns[2];
            // 预留滚动条槽位，列表滚动与分栏拖动都沿用同一个名称列宽。
            float reserved = Mathf.Max(GUI.skin.verticalScrollbar.fixedWidth, 14) + 2;
            foreach (int index in header.visibleColumns)
            {
                if (index != 2)
                {
                    reserved += header.columns[index].width;
                }
            }
            name.width = Mathf.Max(name.minWidth, Mathf.Floor(width - reserved));
        }

        /// <summary>重建树后按真实对象引用恢复选择，避免列表重排将选择转移到其他条目。</summary>
        public void RefreshKeepingSelection()
        {
            var selection = GetSelection().ToArray();
            var previousRows = _rows;
            var selected = selection.Select(GetData).Where(item => item).ToArray();
            Reload();
            if (previousRows.Length == _rows.Length &&
                Enumerable.Range(0, _rows.Length).All(row => ReferenceEquals(previousRows[row], _rows[row])))
            {
                SetSelection(selection);
                Selected?.Invoke(selection.Length == 1 ? GetData(selection[0]) : null);
                return;
            }
            RestoreSelection(selected);
        }

        /// <summary>逐个匹配仍存在的选中引用，并通知当前单选结果。</summary>
        private void RestoreSelection(IEnumerable<ScriptableObjectData> selected)
        {
            var remaining = new List<ScriptableObjectData>(selected);
            var ids = new List<int>();
            for (var i = 0; i < _rows.Length; i++)
            {
                var index = remaining.FindIndex(item => ReferenceEquals(item, _rows[i]));
                if (index < 0)
                {
                    continue;
                }

                ids.Add(i + 1);
                remaining.RemoveAt(index);
            }
            SetSelection(ids);
            Selected?.Invoke(ids.Count == 1 ? GetData(ids[0]) : null);
        }

        /// <summary>在基类检测到列表或 Undo 变化时使用保留选择的刷新路径。</summary>
        protected override void RefreshDatas() => RefreshKeepingSelection();

        /// <summary>将树的单选槽位转换为条目回调，不将多选解释为单个编辑目标。</summary>
        protected override void SelectionChanged(IList<int> selectedIds)
        {
            Selected?.Invoke(selectedIds.Count == 1 ? GetData(selectedIds[0]) : null);
        }

        protected override void DoubleClickedItem(int id)
        {
            SetSelection(new[] { id }, TreeViewSelectionOptions.FireSelectionChanged);
            OpenDetails?.Invoke();
        }

        /// <summary>绘制每行的图标预览、业务 ID 和名称说明，缺失条目仍保留行展示。</summary>
        protected override void RowGUI(RowGUIArgs args)
        {
            var data = GetData(args.item.id);
            for (var i = 0; i < args.GetNumVisibleColumns(); i++)
            {
                var rect = args.GetCellRect(i);
                rect.y = rect.center.y - EditorGUIUtility.singleLineHeight / 2;
                rect.height = EditorGUIUtility.singleLineHeight;
                switch (args.GetColumn(i))
                {
                    case 0:
                        if (data)
                        {
                            var icon = IconInfoDrawer.GetPreview(data.icon?.projectName, data.icon?.iconName);
                            var preview = new Rect(rect.center.x - 10, rect.center.y - 10, 20, 20);
                            GUI.Label(preview, icon, icon.image ? GUIStyle.none : EditorStyles.centeredGreyMiniLabel);
                        }

                        break;
                    case 1:
                        DefaultGUI.Label(rect, data ? data.id.ToString() : "—", args.selected, args.focused);
                        break;
                    case 2:
                        string name = data
                            ? string.IsNullOrWhiteSpace(data.configName) ? "（未命名）" : data.configName
                            : "（引用缺失）";
                        rect.xMax -= 4;
                        DefaultGUI.Label(rect, FitName(name, rect.width), args.selected, args.focused);
                        _content.text = string.Empty;
                        _content.tooltip = data ? $"{name} · ID {data.id}\n{data.description}".TrimEnd()
                            : "使用「解除引用」移除此空槽。";
                        GUI.Label(rect, _content, GUIStyle.none);
                        break;
                }
            }
        }

        private string FitName(string name, float width)
        {
            _content.text = name;
            if (EditorStyles.label.CalcSize(_content).x <= width)
            {
                return name;
            }

            var starts = StringInfo.ParseCombiningCharacters(name);
            int first = 1;
            int last = starts.Length - 1;
            string fitted = "…";
            while (first <= last)
            {
                int length = (first + last) / 2;
                _content.text = name.Substring(0, starts[length]) + "…";
                if (EditorStyles.label.CalcSize(_content).x <= width)
                {
                    fitted = _content.text;
                    first = length + 1;
                }
                else
                {
                    last = length - 1;
                }
            }
            return fitted;
        }

        /// <summary>在树空白区域打开新条目创建菜单。</summary>
        protected override void ContextClicked() => ShowCreateMenu();

        /// <summary>基于当前选中槽位构建解除引用、复制、确认删除和创建菜单。</summary>
        protected override void ContextClickedItem(int id)
        {
            if (!GetSelection().Contains(id))
            {
                SetSelection(new[] { id }, TreeViewSelectionOptions.FireSelectionChanged);
            }

            var selected = GetVisibleSelection().OrderBy(value => value)
                .Select(value => (row: value - 1, data: GetData(value))).ToArray();
            var menu = new GenericMenu();
            if (!ScriptableObjectConfigsController.CanEditRoot(_owner))
            {
                menu.AddDisabledItem(new GUIContent("当前配表只读"));
                menu.ShowAsContext();
                return;
            }
            menu.AddItem(new GUIContent("解除引用（可撤销）"), false, () => Run(() =>
            {
                foreach (var item in selected.Reverse())
                {
                    ScriptableObjectConfigsController.RemoveReference(_owner, item.row, item.data);
                }
            }));
            if (selected.All(item => item.data))
            {
                menu.AddItem(new GUIContent("创建副本"), false, () =>
                {
                    var copies = new List<ScriptableObjectData>();
                    Run(() =>
                    {
                        foreach (var item in selected)
                        {
                            copies.Add(ScriptableObjectConfigsController.CopyData(_owner, item.data));
                        }
                    }, () => copies);
                });
                var deleteLabel = new GUIContent("删除条目资产…");
                if (selected.All(item => ScriptableObjectConfigsController.IsOwned(_owner, item.data)))
                {
                    menu.AddItem(deleteLabel, false, () => Run(() =>
                    {
                        if (selected.Any(item => !ScriptableObjectConfigsController.IsOwned(_owner, item.data)))
                        {
                            throw new InvalidOperationException("所选条目已变更。请重新选择要删除的自有条目。");
                        }

                        if (!EditorUtility.DisplayDialog("删除条目资产",
                            "删除所选条目的资产？独立资产文件删除后无法撤销。", "删除", "取消"))
                        {
                            return;
                        }

                        foreach (var item in selected)
                        {
                            if (item.data)
                            {
                                ScriptableObjectConfigsController.DeleteData(_owner, item.data, true);
                            }
                        }
                    }));
                }
                else
                {
                    menu.AddDisabledItem(deleteLabel);
                }
            }
            menu.AddSeparator(string.Empty);
            AddCreateItems(menu);
            menu.ShowAsContext();
        }

        /// <summary>显示根绑定允许的具体类型创建菜单，创建后选择新条目。</summary>
        public void ShowCreateMenu()
        {
            var menu = new GenericMenu();
            AddCreateItems(menu);
            menu.ShowAsContext();
        }

        internal void ShowCreateMenu(Rect anchor)
        {
            var menu = new GenericMenu();
            AddCreateItems(menu, string.Empty);
            menu.DropDown(anchor);
        }

        /// <summary>按可用条目类型填充创建命令，绑定失效时用禁用菜单项显示原因。</summary>
        private void AddCreateItems(GenericMenu menu, string prefix = "新建/")
        {
            if (!ScriptableObjectConfigsController.CanEditRoot(_owner))
            {
                menu.AddDisabledItem(new GUIContent("当前配表只读"));
                return;
            }
            try
            {
                var types = ScriptableObjectConfigsController.GetDataTypes(_owner);
                if (types.Count == 0)
                {
                    menu.AddDisabledItem(new GUIContent("没有可创建的具体类型"));
                }
                foreach (var type in types)
                {
                    var selectedType = type;
                    menu.AddItem(new GUIContent(prefix + type.FullName.Replace('.', '/')), false,
                        () =>
                        {
                            ScriptableObjectData created = null;
                            Run(() => created = ScriptableObjectConfigsController.CreateData(selectedType, _owner), () => new[] { created });
                        });
                }
            }
            catch (InvalidOperationException error)
            {
                menu.AddDisabledItem(new GUIContent(error.Message.Replace('/', '／')));
            }
        }

        /// <summary>将表头排序选择转交作者控制器，并沿用命令后的树刷新流程。</summary>
        private void SortChanged(MultiColumnHeader header)
        {
            if (header.sortedColumnIndex < 0 || !ScriptableObjectConfigsController.CanEditRoot(_owner))
            {
                return;
            }
            Run(() => ScriptableObjectConfigsController.Sort(_owner, header.sortedColumnIndex == 1
                ? DataAssetSort.Id
                : DataAssetSort.Name, header.IsSortedAscending(header.sortedColumnIndex)));
        }

        protected override bool CanStartDrag(CanStartDragArgs args) =>
            ScriptableObjectConfigsController.CanEditRoot(_owner) && base.CanStartDrag(args);

        /// <summary>执行作者命令，显示预期输入或文件错误，再重建树并恢复原选择或指定新选择。</summary>
        private void Run(Action operation, Func<IEnumerable<ScriptableObjectData>> selectAfter = null)
        {
            var selected = GetSelection().Select(GetData).Where(item => item).ToArray();
            try
            {
                operation();
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException || error is System.IO.IOException)
            {
                EditorUtility.DisplayDialog("通用数据配置", error.Message, "关闭");
            }
            Reload();
            var created = selectAfter?.Invoke().Where(item => item).ToArray();
            if (created != null && created.Length > 0)
            {
                if (hasSearch)
                {
                    var visible = new HashSet<ScriptableObjectData>(GetRows().Select(row => GetData(row.id)));
                    if (created.Any(item => !visible.Contains(item)))
                    {
                        searchString = string.Empty;
                    }
                }
                RestoreSelection(created);
                var result = GetVisibleSelection();
                if (result.Count > 0)
                {
                    FrameItem(result[0]);
                }
            }
            else
            {
                RestoreSelection(selected);
            }
            Changed?.Invoke();
        }

        /// <summary>在基类完成带 Undo 的实际列表重排后使根索引失效并通知窗口。</summary>
        protected override void OnDragEnd()
        {
            _owner.ClearCache();
            Changed?.Invoke();
        }
    }
}
