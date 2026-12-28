using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.DataAssets;
using YLFramework.Editor.Common;
using Controller = YLFramework.Editor.DataAssets.ScriptableObjectConfigsController;

namespace YLFramework.Editor.DataAssets
{
    public sealed partial class ConfigsWindow
    {
        private YLEditorEntries<ScriptableObjectData> _entries;
        private ToolbarSearchField _search;
        private Button _create;
        private Button _sortId;
        private Button _sortName;
        private YLEditorIcon _idArrow;
        private YLEditorIcon _nameArrow;
        private Label _createIssue;
        private ListView _list;
        private Label _listPrompt;
        private Button _listAction;
        private DataAssetSort? _lastSort;
        private bool _ascending;

        private void BuildEntries()
        {
            var left = _split.Left;
            var tools = AddRegion(left, "data-tools");
            _search = YLEditorSearch.Add(tools, "data-search", "搜索名称或 ID", treeState.searchString);
            _search.RegisterValueChangedCallback(evt =>
            {
                treeState.searchString = evt.newValue;
                if (_entries != null)
                {
                    FilterEntries();
                    UpdateSelection();
                }
            });
            _create = AddButton(tools, "data-create", "新建条目", () => ShowEntryMenu(_create));
            YLEditorIcon.Dropdown(_create);
            _create.AddToClassList("yl-primary");
            YLEditorMenu.BindTrigger(_create);
            _createIssue = new Label { name = "data-create-issue" };
            _createIssue.AddToClassList("yl-muted");
            left.Add(_createIssue);

            var header = AddRegion(left, "data-header");
            header.Add(new Label("图标"));
            _sortId = AddButton(header, "data-sort-id", "ID", () => Sort(DataAssetSort.Id));
            _sortName = AddButton(header, "data-sort-name", "名称", () => Sort(DataAssetSort.Name));
            _idArrow = YLEditorIcon.Trailing(_sortId, "arrow-up");
            _nameArrow = YLEditorIcon.Trailing(_sortName, "arrow-up");
            _list = new ListView
            {
                name = "data-entries",
                fixedItemHeight = 30,
                selectionType = SelectionType.Multiple,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly,
                makeItem = () => new EntryRow(),
                bindItem = BindRow,
                unbindItem = (element, _) => ((EntryRow)element).ClearRow()
            };
            left.Add(_list);
            YLEditorInteraction.BindRowMenu(_list, hit =>
            {
                var row = hit as EntryRow ?? hit?.GetFirstAncestorOfType<EntryRow>();
                return (row?.Slot ?? -1, row?.Binding ?? 0);
            }, HandleListMenu);
            _list.itemsChosen += _ =>
            {
                if (_entries?.IsCurrent() == true && _entries.VisibleSelection.Count == 1)
                {
                    OpenPage(Page.Details);
                }
            };

            var placeholder = AddRegion(left, "data-empty");
            _listPrompt = new Label();
            placeholder.Add(_listPrompt);
            _listAction = AddButton(placeholder, "data-list-action", "", () =>
            {
                if (current && current.configs == null)
                {
                    OpenPage(Page.Settings);
                }
                else
                {
                    _search.value = string.Empty;
                    _search.Focus();
                }
            });
        }

        private void ReleaseEntries()
        {
            if (_entries == null)
            {
                return;
            }
            _list.selectionChanged -= HandleSelection;
            _entries.Dispose();
            _entries = null;
            _list.itemsSource = null;
            _lastSort = null;
        }

        private void RefreshEntries()
        {
            string issue = GetCreateIssue(out _);
            _create.SetEnabled(issue == null);
            _createIssue.text = issue ?? string.Empty;
            _createIssue.style.display = issue == null ? DisplayStyle.None : DisplayStyle.Flex;
            if (current.configs == null)
            {
                ReleaseEntries();
            }
            else if (_entries == null)
            {
                var root = current;
                _entries = new YLEditorEntries<ScriptableObjectData>(_list, root, () => root.configs,
                    () => root == current && !_isRootChangePending && Controller.CanEditRoot(root) &&
                        string.IsNullOrEmpty(_search.value));
                _entries.Reordered += () =>
                {
                    _lastSort = null;
                    RequestRefresh();
                };
                _list.selectionChanged += HandleSelection;
                FilterEntries();
                // 旧树从 1 开始编号。跨重载既要匹配源槽，也要能证明所选资产没有被替换。
                if (treeState.selectedIDs.Count == selectedAssets.Count)
                {
                    var slots = treeState.selectedIDs.Select(id => id - 1);
                    _entries.SetSelection(slots.Where((slot, index) => slot >= 0 && slot < root.configs.Count &&
                        selectedAssets[index] && ReferenceEquals(root.configs[slot], selectedAssets[index])));
                }
                _list.Q<ScrollView>().scrollOffset = treeState.scrollPos;
                return;
            }
            FilterEntries();
        }

        private void FilterEntries()
        {
            bool filtered = !string.IsNullOrEmpty(_search.value);
            _entries?.Refresh(filtered ? MatchesSearch : null);
            var count = _entries?.VisibleSlots.Count ?? 0;
            _list.style.display = count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            _listPrompt.parent.style.display = count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            _listPrompt.text = _entries == null ? "配表缺少条目列表" :
                filtered ? "没有匹配的条目" : "还没有条目";
            _listAction.text = _entries == null ? "配表设置" : "清除搜索";
            _listAction.style.display = _entries == null || filtered ? DisplayStyle.Flex : DisplayStyle.None;
            foreach (var button in new[] { _sortId, _sortName })
            {
                button.SetEnabled(_canEditRoot && current.configs?.Count > 1);
                button.tooltip = !_canEditRoot ? "当前配表只读" :
                    current.configs?.Count > 1 ? "按此列重排整张表，包含筛选外的条目。可撤销。" : "至少需要两个条目才能排序。";
            }
            ClearStaleSort();
            UpdateSortArrow(_idArrow, DataAssetSort.Id);
            UpdateSortArrow(_nameArrow, DataAssetSort.Name);
        }

        private void UpdateSortArrow(YLEditorIcon arrow, DataAssetSort field)
        {
            arrow.style.display = _lastSort == field ? DisplayStyle.Flex : DisplayStyle.None;
            arrow.style.rotate = new Rotate(Angle.Degrees(_ascending ? 0 : 180));
        }

        private bool MatchesSearch(ScriptableObjectData data)
        {
            string text = data ? data.id + " " + data.configName : "（引用缺失）";
            return string.IsNullOrEmpty(_search.value) || text.IndexOf(_search.value, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // 箭头描述整表当前的顺序，不因筛选隐藏失序行，也不替用户重新排序。
        private void ClearStaleSort()
        {
            if (_lastSort is not DataAssetSort field)
            {
                return;
            }
            var rows = current.configs;
            if (rows == null || rows.Count < 2)
            {
                _lastSort = null;
                return;
            }
            for (int i = 1; i < rows.Count; i++)
            {
                if (Controller.CompareEntries(rows[i - 1], rows[i], field, _ascending) > 0)
                {
                    _lastSort = null;
                    return;
                }
            }
        }

        private void Sort(DataAssetSort field)
        {
            if (!CommitInput() || _isRootChangePending || _entries?.IsCurrent() != true)
            {
                RequestRefresh();
                return;
            }
            ClearStaleSort();
            bool ascending = _lastSort != field || !_ascending;
            RunAuthorCommand(() =>
            {
                Controller.Sort(current, field, ascending);
                _lastSort = field;
                _ascending = ascending;
            }, "排序失败");
        }

        private string GetCreateIssue(out IReadOnlyList<Type> types)
        {
            types = null;
            if (!_canEditRoot)
            {
                return "当前配表只读";
            }
            if (current.configs == null)
            {
                return "请先初始化条目列表";
            }
            try
            {
                types = Controller.GetDataTypes(current);
                return types.Count == 0
                    ? "当前绑定没有可创建的具体类型"
                    : null;
            }
            catch (InvalidOperationException)
            {
                return "请在配表设置中修复类型绑定";
            }
        }

        private void HandleSelection(IEnumerable<object> _)
        {
            if (_entries?.IsCurrent() == true && !_isRootChangePending)
            {
                UpdateSelection();
                return;
            }
            RequestRefresh();
        }

        private void BindRow(VisualElement element, int index)
        {
            var row = (EntryRow)element;
            if (_entries == null || !current || current.configs == null || index >= _entries.VisibleSlots.Count)
            {
                row.ClearRow();
                return;
            }
            int slot = _entries.VisibleSlots[index];
            if (slot >= current.configs.Count)
            {
                row.ClearRow();
                RequestRefresh();
                return;
            }
            row.Show(slot, current.configs[slot]);
        }

        private void HandleListMenu(int slot, Vector2 position)
        {
            if (_entries?.IsCurrent() != true)
            {
                return;
            }
            if (slot < 0)
            {
                ShowEntryMenu(_list, position);
                return;
            }
            if (!_entries.VisibleSelection.Contains(slot))
            {
                _entries.SetSelection(new[] { slot });
                UpdateSelection();
            }
            ShowEntryMenu(_list, position, _entries.VisibleSelection.ToArray());
        }

        private void ShowEntryMenu(VisualElement anchor, Vector2? point = null, int[] slots = null)
        {
            if (_entries?.IsCurrent() != true || _isRootChangePending || !CommitInput())
            {
                return;
            }

            var menu = new YLEditorMenu();
            var entries = _entries;
            string filter = _search.value;
            if (!Controller.CanEditRoot(current))
            {
                menu.Add("当前配表只读", null, "当前配表只读");
                menu.Open(anchor, point);
                return;
            }
            if (slots?.Length > 0)
            {
                var selection = new DataAssetSelection(current, slots);
                menu.Add("解除引用（可撤销）", () => Execute(selection.Unlink));
                if (selection.HasData)
                {
                    var copies = new List<ScriptableObjectData>();
                    menu.Add("创建副本", () => Execute(() => selection.CopyTo(copies), copies));
                    menu.Add("删除条目资产…", () => Execute(selection.Delete),
                        selection.CanDelete ? null : "外部条目只能解除引用", isDangerous: true);
                }
                menu.AddSeparator();
            }
            string issue = GetCreateIssue(out var types);
            if (issue != null)
            {
                menu.Add("新建条目", null, issue);
            }
            else
            {
                foreach (var type in types)
                {
                    string prefix = point.HasValue ? "新建 · " : "";
                    menu.Add(prefix + type.FullName, () =>
                    {
                        var created = new List<ScriptableObjectData>();
                        Execute(() => created.Add(Controller.CreateData(type, current)), created);
                    });
                }
            }
            menu.Open(anchor, point);

            void Execute(Action command, List<ScriptableObjectData> created = null)
            {
                if (_entries != entries || !entries.IsCurrent() || _isRootChangePending || filter != _search.value ||
                    slots != null && !entries.VisibleSelection.SequenceEqual(slots))
                {
                    ShowNotification(new GUIContent("当前列表已变更，请重新选择。"));
                    RequestRefresh();
                    return;
                }
                RunAuthorCommand(command, "通用数据配置");
                if (created?.Count > 0 && _entries == entries)
                {
                    if (created.Any(item => !MatchesSearch(item)))
                    {
                        _search.value = string.Empty;
                    }
                    FilterEntries();
                    entries.SetSelection(created.Select(item => current.configs.IndexOf(item)));
                    UpdateSelection();
                    _list.ScrollToItem(_list.selectedIndex);
                }
            }
        }

        private sealed class EntryRow : VisualElement
        {
            private readonly Image _icon = new();
            private readonly Label _empty = new("–");
            private readonly Label _id = new() { name = "data-row-id" };
            private readonly Label _title = new() { name = "data-row-name", enableRichText = false };
            internal int Slot { get; private set; } = -1;
            internal int Binding
            {
                get; private set;
            }

            internal EntryRow()
            {
                AddToClassList("data-row");
                _icon.AddToClassList("data-row-icon");
                _empty.AddToClassList("data-row-icon");
                Add(_icon);
                Add(_empty);
                YLEditorInteraction.ShowClippedText(_id, _id);
                Add(_id);
                Add(_title);
            }

            internal void Show(int slot, ScriptableObjectData data)
            {
                Binding++;
                Slot = slot;
                var icon = data ? EditorAssetTool.GetIconPreview(data.icon?.projectName, data.icon?.iconName) : default;
                YLEditorIcon.BindPreview(_icon, icon);
                _icon.style.display = icon.IsEmpty ? DisplayStyle.None : DisplayStyle.Flex;
                _empty.style.display = icon.IsEmpty ? DisplayStyle.Flex : DisplayStyle.None;
                _empty.tooltip = data ? icon.Hint : "条目引用缺失";
                if (!icon.IsEmpty && data)
                {
                    string address = $"{data.icon.projectName}/{data.icon.iconName}";
                    _icon.tooltip = icon.Hint == null ? address : address + "\n" + icon.Hint;
                }
                _id.text = data ? data.id.ToString() : "—";
                _title.text = data ? EntryName(data) : "（引用缺失）";
                tooltip = data ? $"{_title.text} · ID {data.id}\n{data.description}".TrimEnd() :
                    "使用「解除引用」移除此空槽。";
            }

            internal void ClearRow()
            {
                Slot = -1;
                YLEditorIcon.BindPreview(_icon, default);
                _icon.tooltip = _empty.tooltip = null;
                _icon.style.display = _empty.style.display = DisplayStyle.None;
                _id.text = string.Empty;
                _title.text = string.Empty;
                tooltip = null;
            }
        }
    }
}
