using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Buff;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;

namespace YLFramework.Editor.Buff
{
    public partial class EffectConfigsWindow
    {
        private sealed class Row
        {
            internal readonly EffectGroups.Group Group;
            internal readonly EffectData Effect;

            internal Row(EffectGroups.Group group, EffectData effect = null)
            {
                Group = group;
                Effect = effect;
            }
        }

        private readonly Dictionary<EffectData, int> _rowIds = new();
        private int _nextItemId;
        private EffectGroups.Group _dragGroup;
        private EffectData[] _dragOrder;
        private int[] _dragSlots;
        private int _firstChild;
        private int _dragRevision;

        private void BuildTree()
        {
            _tree = new MultiColumnTreeView
            {
                name = "effect-tree",
                fixedItemHeight = 30,
                selectionType = SelectionType.Multiple,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly
            };
            _tree.style.flexGrow = 1;
            _tree.style.minHeight = 0;
            _tree.AddToClassList("yl-entry-table");
            _tree.columns.stretchMode = Columns.StretchMode.GrowAndFill;
            AddColumn("name", "名称", 132, 104);
            AddColumn("id", "ID", 56, 40);
            AddColumn("category", "效果分类", 97, 68);
            AddColumn("description", "描述", 115, 75);
#if UNITY_6000_0_OR_NEWER
            _tree.sortingMode = ColumnSortingMode.Custom;
#else
            _tree.sortingEnabled = true;
#endif
            // 首次重建前先让 Unity 创建带 Row 类型的树控制器，空列表同样可折叠、查询和恢复。
            _tree.SetRootItems(Array.Empty<TreeViewItemData<Row>>());
            _tree.columnSortingChanged += Sort;
            _tree.selectionChanged += _ => OnSelectionChanged();
            _tree.itemsChosen += _ =>
            {
                if (_detail && _view.CommitFields())
                {
                    _view.ShowDetails(true);
                }
            };
            YLEditorInteraction.BindRowMenu(_tree, hit => (ResolveEffect(hit), 0), OnContextMenu);
            YLEditorInteraction.BindCollection(_tree);
            YLEditorInteraction.BindColumnLayout(_tree, width =>
            {
                var description = _tree.columns["description"];
                var category = _tree.columns["category"];
                bool showDescription = width >= 400;
                bool showCategory = width >= 245;
                if (description.visible == showDescription && category.visible == showCategory)
                {
                    return;
                }
                description.visible = showDescription;
                category.visible = showCategory;
                // 表头先于虚拟行恢复。2022 会按旧行分派新列宽，Unity 6 也可能保留缺列的旧行。
                _tree.Rebuild();
            });
            _view.ListPane.Add(_tree);
            _reorder = new YLEditorReorder(_tree, BeginMove, AcceptsMove, CommitMove);
        }

        private void AddColumn(string key, string title, float width, float minWidth)
        {
            _tree.columns.Add(new Column
            {
                name = key,
                title = title,
                width = width,
                minWidth = minWidth,
                stretchable = key is "name" or "description",
                sortable = key != "description",
                makeCell = () =>
                {
                    if (key != "category")
                    {
                        var label = new Label { name = "effect-" + (key == "name" ? "item" : "cell-" + key), enableRichText = false };
                        YLEditorInteraction.ShowClippedText(label, label, tooltipIncludesFullText: true);
                        return label;
                    }
                    var button = new Button { name = "effect-category", enableRichText = false };
                    button.displayTooltipWhenElided = false;
                    YLEditorIcon.Dropdown(button);
                    YLEditorMenu.BindTrigger(button);
                    button.clicked += () =>
                    {
                        if (button.userData is EffectData effect && effect)
                        {
                            CategoryMenu(button, effect);
                        }
                    };
                    return button;
                },
                bindCell = (cell, index) =>
                {
                    var row = _tree.GetItemDataForIndex<Row>(index);
                    var item = row.Effect;
                    var label = (TextElement)cell;
                    cell.userData = item;
                    if (key == "category")
                    {
                        cell.style.display = item ? DisplayStyle.Flex : DisplayStyle.None;
                        cell.SetEnabled(item && DomainInspectorFields.CanEditEntry(item, _settings));
                    }
                    string text = key switch
                    {
                        "name" => item ? Title(item) : row.Group.DisplayTitle,
                        "id" when item => item.id.ToString(),
                        "category" when item => EffectGroups.CategoryName(item.type),
                        "description" when item => item.description?.Replace('\n', ' ').Replace('\r', ' '),
                        _ => string.Empty
                    };
                    label.EnableInClassList("effect-group-title", key == "name" && !item);
                    label.text = text;
                    label.tooltip = key switch
                    {
                        "name" when item => $"{text} · ID {item.id}\n{item.description}",
                        "category" when item => (cell.enabledSelf ? "更改效果分类 · " : "只读效果 · ") +
                            EffectGroups.CategoryName(item.type),
                        "name" => $"{text}\n{row.Group.TypeName}",
                        _ => null
                    };
                },
                unbindCell = (cell, _) =>
                {
                    cell.userData = null;
                    ((TextElement)cell).text = cell.tooltip = null;
                }
            });
        }

        private void RebuildTree(bool reveal)
        {
            var category = _category.HasValue ? EffectGroups.CategoryName(_category.Value) : "全部分类";
            _categoryFilter.text = category;
            _categoryFilter.tooltip = $"{category} · 与搜索同时生效。按列排序只调整各组内的匹配项，折叠不改变范围。";
            ClearStaleSort();
            _rowIds.Clear();
            var roots = new List<TreeViewItemData<Row>>();
            var expanded = new List<int>();
            var selected = new HashSet<EffectData>(_selection);
            // UI Toolkit 的节点 ID 只服务本次投影，避免业务 ID 与保留编号或分组冲突。
            // 重建后避免复用旧行编号，右键按下和唤起菜单之间换表时旧请求自然失效。
            _nextItemId = Math.Max(_nextItemId, _groups.Visible.Count);
            foreach (var group in _groups.Visible)
            {
                int groupId = roots.Count + 1;
                bool expand = IsFiltered || effectListState.expandedIDs.Contains(group.Id);
                var children = new List<TreeViewItemData<Row>>();
                foreach (var effect in group.Effects)
                {
                    int id = ++_nextItemId;
                    _rowIds.Add(effect, id);
                    children.Add(new TreeViewItemData<Row>(id, new Row(group, effect)));
                    if (reveal && selected.Contains(effect))
                    {
                        expand = true;
                    }
                }
                if (expand)
                {
                    expanded.Add(groupId);
                }
                roots.Add(new TreeViewItemData<Row>(groupId, new Row(group), children));
            }
            _tree.SetSelectionWithoutNotify(Array.Empty<int>());
            _tree.CollapseAll();
            _tree.SetRootItems(roots);
            foreach (int groupId in expanded)
            {
                _tree.viewController.ExpandItem(groupId, false, false);
            }
            _tree.RefreshItems();
            // 暂时被筛选隐藏的选择留待恢复。恢复折叠状态后没有勾选的行必须退出选区。
            _selection = _selection.Where(item => !_rowIds.ContainsKey(item) || IsVisible(item)).ToArray();
            var selectedIds = _selection.Where(_rowIds.ContainsKey).Select(item => _rowIds[item]).ToList();
            _tree.SetSelectionByIdWithoutNotify(selectedIds);
            if (reveal && _tree.selectedIndex >= 0)
            {
                _tree.ScrollToItem(_tree.selectedIndex);
            }

            _tree.style.display = roots.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            if (_groups.ById.Count == 0)
            {
                _view.SetListEmpty("还没有效果定义", "新建效果", button => OpenMenu(button));
            }
            else if (roots.Count == 0)
            {
                _view.SetListEmpty("没有匹配的效果", "清除筛选", _ => Filter(string.Empty, null));
            }
            else
            {
                _view.SetListEmpty(null);
            }
        }

        private void OnSelectionChanged()
        {
            if (_refreshing || _tree == null)
            {
                return;
            }
            if (_view.Details.focusController?.focusedElement is VisualElement focused &&
                _view.Details.Contains(focused) && !_view.CommitFields())
            {
                _tree.SetSelectionByIdWithoutNotify(_selection.Where(IsVisible).Select(item => _rowIds[item]).ToList());
                return;
            }
            _selection = _tree.selectedIndices.Select(index => _tree.GetItemDataForIndex<Row>(index)?.Effect)
                .Where(effect => effect).ToArray();
            _revision++;
            UpdateDetails(false);
        }

        private static int SortColumn(SortColumnDescription sort) =>
            (sort?.column?.name ?? sort?.columnName) switch
            {
                "name" => 0,
                "id" => 1,
                "category" => 2,
                _ => -1
            };

        // 排序的范围是各分组内匹配筛选的条目。撤销、重排或切换筛选后，只移除不再符合实际顺序的箭头。
        private void ClearStaleSort()
        {
            var sort = _tree.sortedColumns.FirstOrDefault();
            int column = SortColumn(sort);
            if (column < 0)
            {
                return;
            }

            bool ascending = sort.direction == SortDirection.Ascending;
            foreach (var group in _groups.Visible)
            {
                var rows = group.Effects;
                for (int i = 1; i < rows.Count; i++)
                {
                    if (EffectAuthoring.CompareEffects(rows[i - 1], rows[i], column, ascending) > 0)
                    {
                        _tree.sortColumnDescriptions.Clear();
                        return;
                    }
                }
            }
        }

        private void Sort()
        {
            if (_refreshing)
            {
                return;
            }
            var sort = _tree.sortedColumns.FirstOrDefault();
            int column = SortColumn(sort);
            if (column < 0)
            {
                return;
            }
            if (!_view.CommitFields())
            {
                ClearStaleSort();
                return;
            }
            bool ascending = sort.direction == SortDirection.Ascending;
            RunCommand(() => EffectAuthoring.SortEffects(column, ascending, MatchesFilter));
        }

        private bool BeginMove(int index)
        {
            if (IsFiltered || _selection.Length == 0)
            {
                return false;
            }
            var row = _tree.GetItemDataForIndex<Row>(index);
            if (row == null || !row.Effect || !_selection.Contains(row.Effect))
            {
                return false;
            }
            _dragGroup = row.Group;
            _dragSlots = _selection.Select(effect => _dragGroup.Effects.IndexOf(effect)).OrderBy(slot => slot).ToArray();
            if (_dragSlots[0] < 0 || !EntryOrder.Matches(_dragGroup.Effects, _dragGroup.Source.effectDatas))
            {
                return false;
            }
            _firstChild = index - _dragGroup.Effects.IndexOf(row.Effect);
            _dragOrder = _settings.RegisteredEffects.ToArray();
            _dragRevision = _revision;
            return true;
        }

        private bool AcceptsMove(int insertion)
        {
            // 边缘滚动会反复核对落点。只核对已有登记，不通过可能重扫并写盘的属性重新取表。
            if (IsFiltered || _dragRevision != _revision || _dragGroup == null || insertion < _firstChild ||
                insertion > _firstChild + _dragGroup.Effects.Count || !_settings || _settings.HasFileConflict ||
                !_settings.RegisteredGroups.Contains(_dragGroup.Source) ||
                _settings.RegisteredEffects is not IList<EffectData> order || !EntryOrder.Matches(order, _dragOrder) ||
                !EntryOrder.Matches(_dragGroup.Effects, _dragGroup.Source.effectDatas))
            {
                return false;
            }
            var first = _dragGroup.Effects[0];
            return first && _tree.viewController.GetIndexForId(_rowIds[first]) == _firstChild;
        }

        private void CommitMove(int insertion)
        {
            // 结束编辑可能触发其他回调，写入前按最新来源与选择再次校验。
            if (!_view.CommitFields() || !AcceptsMove(insertion) || !_dragGroup.Effects.All(IsVisible))
            {
                Refresh();
                return;
            }
            RunCommand(() => EffectAuthoring.MoveEffects(_dragGroup.Source, _dragSlots, insertion - _firstChild));
        }
    }
}
