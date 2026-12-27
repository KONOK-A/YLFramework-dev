using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using static YLFramework.Editor.Resource.ResourceWorkbenchFocus;

namespace YLFramework.Editor.Resource
{
    internal sealed partial class ResourceWorkbenchAuthoringView
    {
        private void UpdateTableColumns(float width)
        {
            bool isCompact = width < CompactEntriesWidth;
            if (isCompact == _wideColumns.HasValue)
            {
                return;
            }
            var address = _table.columns["address"];
            var type = _table.columns["type"];
            var labels = _table.columns["labels"];
            if (isCompact)
            {
                // 窄窗的地址列临时填满可用空间，恢复时不能把单列宽度沿用到多列布局。
                _wideColumns = (address.width, type.visible, labels.visible);
                address.stretchable = true;
                address.width = Length.Percent(100);
                type.optional = false;
                labels.optional = false;
                type.visible = false;
                labels.visible = false;
            }
            else
            {
                var wide = _wideColumns.Value;
                _wideColumns = null;
                type.optional = true;
                labels.optional = true;
                type.visible = wide.Type;
                labels.visible = wide.Labels;
                address.stretchable = false;
                address.width = wide.AddressWidth;
            }
#if !UNITY_6000_0_OR_NEWER
            // 2022 的虚拟行可能还只有折叠时的单元格，表头按恢复后的列索引分派宽度。
            _table.Rebuild();
#endif
        }

        private MultiColumnListView CreateTable()
        {
            var table = Styled(new MultiColumnListView
            {
                name = "workbench-entries",
                fixedItemHeight = 28,
                selectionType = SelectionType.Multiple,
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly
            }, "yl-entry-table");
            table.style.flexGrow = 1;
            table.style.minHeight = 0;
            table.columns.stretchMode = Columns.StretchMode.GrowAndFill;
            table.columns.Add(new Column
            {
                name = "address",
                title = "资源地址",
                width = 298,
                minWidth = 144,
                stretchable = false,
                makeCell = CreateAddressCell,
                bindCell = (cell, index) => BindAddressCell(cell, _rows[index]),
                unbindCell = (cell, _) => BindAddressCell(cell, null)
            });
            table.columns.Add(new Column
            {
                name = "type",
                title = "类型",
                width = 92,
                minWidth = 84,
                stretchable = false,
                makeCell = () =>
                {
                    var cell = Styled(new VisualElement(), "yl-entry-cell", "yl-entry-cell-type");
                    cell.Add(Styled(LiteralLabel(""), "yl-type-pill"));
                    return cell;
                },
                bindCell = (cell, index) =>
                {
                    cell.userData = _rows[index];
                    cell.Q<Label>().text = _rows[index].Type;
                },
                unbindCell = (cell, _) =>
                {
                    cell.userData = null;
                    cell.Q<Label>().text = "";
                    cell.tooltip = null;
                }
            });
            table.columns.Add(new Column
            {
                name = "group",
                title = "所属分组",
                width = 106,
                minWidth = 88,
                stretchable = false,
                makeCell = () =>
                {
                    var cell = Styled(new VisualElement { name = "workbench-cell-group" }, "yl-entry-cell");
                    var caption = Styled(LiteralLabel(""), "yl-entry-cell-text");
                    cell.Add(caption);
                    YLEditorInteraction.ShowClippedText(cell, caption);
                    return cell;
                },
                bindCell = (cell, index) =>
                {
                    var row = _rows[index];
                    cell.userData = row;
                    cell.Q<Label>().text = row.Group.Name;
                },
                unbindCell = (cell, _) =>
                {
                    cell.userData = null;
                    cell.Q<Label>().text = "";
                }
            });
            table.columns.Add(new Column
            {
                name = "labels",
                title = "标签",
                width = 146,
                minWidth = 94,
                stretchable = true,
                makeCell = () => new TagCell(),
                bindCell = (cell, index) => ((TagCell)cell).Bind(_rows[index]),
                unbindCell = (cell, _) => ((TagCell)cell).Bind(null)
            });
#if UNITY_6000_0_OR_NEWER
            table.sortingMode = ColumnSortingMode.Custom;
            table.canStartDrag += args =>
            {
                var rows = args.selectedIds.Select(EntryById).ToArray();
                return rows.All(row => row != null) && EntryEditBlocked(rows) == null;
            };
            table.setupDragAndDrop += args =>
            {
                var drag = args.startDragArgs;
                var ids = args.selectedIds.Select(id => EntryById(id)?.AssetGuid)
                    .Where(guid => !string.IsNullOrEmpty(guid)).ToArray();
                drag.SetGenericData(EntryDragKey, new EntryDrag(_settings, ids));
                return drag;
            };
#else
            table.sortingEnabled = true;
#endif
            table.selectionChanged += OnSelection;
            table.columnSortingChanged += RefreshRows;
            table.itemsChosen += OnItemsChosen;
            return table;
        }

        private VisualElement CreateAddressCell()
        {
            var cell = Styled(new VisualElement { name = "workbench-cell-address" }, "yl-entry-cell");
            var toggle = Button("", "yl-folder-toggle", () =>
            {
                // 虚拟行会复用，回调读取当前绑定的来源。
                if (cell.userData is ResourceWorkbenchQuery.Row row && CanToggleFolder(row))
                {
                    ToggleFolder(row);
                }
            });
            toggle.name = "workbench-folder-toggle";
            toggle.tabIndex = -1;
            cell.Add(toggle);
            cell.Add(Styled(new Image { pickingMode = PickingMode.Ignore }, "yl-entry-icon"));
            var caption = Styled(LiteralLabel(""), "yl-entry-cell-text");
            cell.Add(caption);
            YLEditorInteraction.ShowClippedText(cell, caption);
            return cell;
        }

        // 搜索命中成员时必须展示来源。此时从详情查看全部成员，不提供无效的折叠入口。
        private bool CanToggleFolder(ResourceWorkbenchQuery.Row row) =>
            _filter.Length == 0 && row.IsContainer && !row.IsInherited && row.Group.HasOwner;

        private void BindAddressCell(VisualElement cell, ResourceWorkbenchQuery.Row row)
        {
            cell.userData = row;
            bool canToggle = row != null && CanToggleFolder(row);
            var toggle = cell.Q<Button>();
            toggle.style.display = canToggle ? DisplayStyle.Flex : DisplayStyle.None;
            if (canToggle)
            {
                bool expanded = _expanded.Contains((row.Group.Asset, row.AssetGuid));
                toggle.text = expanded ? "▾" : "▸";
                toggle.tooltip = expanded ? "折叠继承条目" : "展开继承条目";
            }
            else
            {
                toggle.text = "";
                toggle.tooltip = null;
            }

            bool isSource = row is { IsInherited: false } && !row.Matches(_filter, _label, _isMissingFilterActive);
            cell.EnableInClassList("yl-entry-cell--inherited", row?.IsInherited == true);
            cell.EnableInClassList("yl-entry-cell--source", isSource);
            cell.Q<Image>().image = row == null ? null : GetAssetIcon(row);
            var address = row == null ? "" : row.Address ?? "未设置";
            cell.Q<Label>().text = isSource ? "来源 · " + address : address;
            var location = string.IsNullOrEmpty(row?.Path) ? row?.AssetGuid : row.Path;
            cell.tooltip = address == location ? null : location;
        }

        private sealed class TagCell : VisualElement
        {
            private readonly Label _measure;
            private readonly VisualElement _strip;
            private readonly IVisualElementScheduledItem _renderOnAttach;
            private string[] _labels;

            internal TagCell()
            {
                name = "workbench-cell-labels";
                AddToClassList("yl-entry-cell");
                _strip = Styled(new VisualElement(), "yl-tag-strip");
                Add(_strip);
                // 用与标签相同的字体和间距实测宽度，中文字体回退时不能按字符数估算。
                _measure = Styled(LiteralLabel(""), "yl-tag-measure");
                _measure.pickingMode = PickingMode.Ignore;
                _measure.style.position = Position.Absolute;
                _measure.style.visibility = Visibility.Hidden;
                Add(_measure);
                _renderOnAttach = schedule.Execute(Render);
                _renderOnAttach.Pause();
                RegisterCallback<AttachToPanelEvent>(_ => _renderOnAttach.ExecuteLater(0));
                RegisterCallback<DetachFromPanelEvent>(_ => _renderOnAttach.Pause());
                RegisterCallback<GeometryChangedEvent>(evt =>
                {
                    if (evt.newRect.width != evt.oldRect.width)
                    {
                        Render();
                    }
                });
            }

            internal void Bind(ResourceWorkbenchQuery.Row row)
            {
                userData = row;
                _labels = row?.Labels;
                if (row == null)
                {
                    _renderOnAttach.Pause();
                }
                Render();
            }

            private void Render()
            {
                _strip.Clear();
                tooltip = null;
                if (_labels == null)
                {
                    return;
                }
                if (_labels.Length == 0)
                {
                    _strip.Add(Styled(LiteralLabel("—"), "yl-muted", "yl-tag-empty"));
                    return;
                }

                var availableWidth = contentRect.width;
                if (!(availableWidth > 0) || panel == null)
                {
                    return;
                }

                float usedWidth = 0;
                int visibleCount = 0;
                foreach (var label in _labels)
                {
                    var labelWidth = MeasureWidth(label);
                    var remaining = _labels.Length - visibleCount - 1;
                    // 预留剩余数量的提示宽度。连第一个标签都放不下时仍保留它，由悬浮提示展示完整列表。
                    var indicatorWidth = remaining == 0 ? 0 : MeasureWidth($"+{remaining}");
                    if (usedWidth + labelWidth + indicatorWidth > availableWidth)
                    {
                        tooltip = ((ResourceWorkbenchQuery.Row)userData).LabelText;
                        if (visibleCount == 0)
                        {
                            _strip.Add(Styled(Tag(label), "yl-tag-first"));
                            visibleCount++;
                        }
                        break;
                    }
                    _strip.Add(Tag(label));
                    usedWidth += labelWidth;
                    visibleCount++;
                }
                if (visibleCount < _labels.Length)
                {
                    _strip.Add(Styled(Tag($"+{_labels.Length - visibleCount}"), "yl-tag-overflow"));
                }
            }

            private float MeasureWidth(string value)
            {
                var textWidth = _measure.MeasureTextSize(value, float.NaN, MeasureMode.Undefined,
                    float.NaN, MeasureMode.Undefined).x;
                var style = _measure.resolvedStyle;
                return Mathf.Ceil(textWidth) + style.paddingLeft + style.paddingRight +
                    style.borderLeftWidth + style.borderRightWidth + style.marginLeft + style.marginRight;
            }
        }

        private static Label Tag(string label) =>
            Styled(new Label(label) { enableRichText = false, pickingMode = PickingMode.Ignore }, "yl-tag");

        private static Texture GetAssetIcon(ResourceWorkbenchQuery.Row row)
        {
            var icon = string.IsNullOrEmpty(row.Path) ? null : AssetDatabase.GetCachedIcon(row.Path);
            if (icon)
            {
                return icon;
            }

            return EditorGUIUtility.IconContent(row.IsFolder ? "Folder Icon" : "DefaultAsset Icon").image;
        }

        private void RefreshRows()
        {
            if (_query == null)
            {
                return;
            }

            _table.columns["group"].visible = !_activeGroup;
            _rows = _query.FindRows(_activeGroup, _filter, _label, _expanded, _isMissingFilterActive);
            var sort = _table.sortedColumns.FirstOrDefault();
            if (sort != null)
            {
                _query.Sort(_rows, sort.column?.name ?? sort.columnName,
                    sort.direction == SortDirection.Descending, keepSources: _filter.Length != 0);
            }

            var focused = Root.focusController?.focusedElement as VisualElement;
            bool hadTableFocus = IsInside(_table, focused);
            bool hadEmptyFocus = IsInside(_empty, focused);
            // 重绑数据源会触发选择变化。恢复期间只更新可见行，不让这次通知清掉被筛选隐藏的选区。
            _isRestoringSelection = true;
            try
            {
                _table.itemsSource = _rows;
                _table.SetSelectionWithoutNotify(Enumerable.Range(0, _rows.Count).Where(index => _selection.Contains(_rows[index].Identity)));
            }
            finally
            {
                _isRestoringSelection = false;
            }

            _table.style.display = _rows.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            _allEntries.EnableInClassList("yl-group-button-active", !_activeGroup);
            _missingAssets.EnableInClassList("yl-group-button-active", _isMissingFilterActive);
            int missingCount = _query.CountMissingAssets(_activeGroup);
            _missingAssets.EnableInClassList("yl-has-missing-assets", missingCount > 0);
            SetSidebarCount(_missingCount, missingCount);
            RefreshEmpty();
            RefreshFilterChips();
            if (_rows.Count == 0 && (hadTableFocus || hadEmptyFocus))
            {
                (_empty.Q<Button>() as VisualElement ?? _empty).Focus();
            }
            else if (_rows.Count != 0 && (hadEmptyFocus ||
                (hadTableFocus && !IsInside(_table, Root.focusController?.focusedElement as VisualElement))))
            {
                GetTableFocusTarget().Focus();
            }
            RefreshDetails();
        }

        private void RefreshEmpty()
        {
            _empty.style.display = _rows.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            _empty.Clear();
            if (_rows.Count != 0)
            {
                return;
            }

            if (!_settings)
            {
                AddEmptyContent(_empty, "Folder Icon", "尚未配置 Addressables", "在官方分组窗口创建项目的默认资源设置。");
                _empty.Add(Button("打开官方分组窗口", "yl-primary", () =>
                    EditorApplication.ExecuteMenuItem("Window/Asset Management/Addressables/Groups")));
            }
            else if (HasActiveFilters)
            {
                if (_isMissingFilterActive && _filter.Length == 0 && !_label.HasValue)
                {
                    AddEmptyContent(_empty, "Search Icon", "当前范围没有丢失资产");
                }
                else
                {
                    AddEmptyContent(_empty, "Search Icon", "未找到匹配条目");
                }
            }
            else if (_activeGroup)
            {
                bool canEdit = _query.Groups.Any(group => group.Asset == _activeGroup && IsWritableTarget(group));
                AddEmptyContent(_empty, "Folder Icon", "分组中还没有资源",
                    canEdit ? "拖入资产或文件夹" : "此分组不可写入。");
                if (canEdit)
                {
                    AddEmptyAction();
                }
            }
            else if (!_query.Groups.Any(IsWritableTarget))
            {
                AddEmptyContent(_empty, "Folder Icon", "暂无可写分组", "点左侧「+ 新建」创建分组。");
            }
            else
            {
                AddEmptyContent(_empty, "Folder Icon", "还没有资源条目", "拖入资产或文件夹");
                AddEmptyAction();
            }
        }

        private void AddEmptyAction()
        {
            var add = Button("添加资产", "yl-primary", AddSelectedAssets);
            add.name = "workbench-empty-add-assets";
            add.SetEnabled(CanAuthor);
            _empty.Add(add);
        }

        private static void AddEmptyContent(VisualElement target, string iconName, string title, string copy = null)
        {
            target.AddToClassList("yl-empty-card");
            target.Add(Styled(new Image
            {
                image = EditorGUIUtility.IconContent(iconName).image,
                pickingMode = PickingMode.Ignore
            }, "yl-empty-icon"));
            target.Add(Styled(LiteralLabel(title), "yl-empty-title"));
            if (copy != null)
            {
                target.Add(Styled(LiteralLabel(copy), "yl-empty-copy"));
            }
        }

        private void ToggleFolder(ResourceWorkbenchQuery.Row row)
        {
            var key = (row.Group.Asset, row.AssetGuid);
            if (_filter.Length != 0)
            {
                if (CanExpand(row.Group.Asset))
                {
                    _expanded.Add(key);
                    FocusEntry(row.Group.Guid, row.AssetGuid);
                }
                return;
            }
            if (!_expanded.Remove(key))
            {
                if (!CanExpand(row.Group.Asset))
                {
                    return;
                }

                _expanded.Add(key);
            }

            RefreshRows();
        }

        private bool CanExpand(AddressableAssetGroup group)
        {
            if (_query.CanExpand(group))
            {
                return true;
            }

            _showError("分组缺少有效的 Addressables 设置归属。请选择该分组并检查配置。");
            return false;
        }

#if UNITY_6000_0_OR_NEWER
        private ResourceWorkbenchQuery.Row EntryById(int id)
        {
            var index = _table.viewController.GetIndexForId(id);
            return index >= 0 && index < _rows.Count ? _rows[index] : null;
        }
#endif
    }
}
