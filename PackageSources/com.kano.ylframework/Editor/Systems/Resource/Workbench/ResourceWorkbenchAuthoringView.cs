using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.GUI;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace YLFramework.Editor.Resource
{
    /// <summary>在同一视图中编排官方分组、条目和标签，交由明确的编辑命令写入。</summary>
    internal sealed class ResourceWorkbenchAuthoringView : IDisposable
    {
        private const float NarrowWidth = 960;
        private const float GroupsInitialWidth = 220;
        private const float DetailsInitialWidth = 320;
        private const float AddressToolbarWidth = 470;
        private const float LabelToolbarWidth = 565;
        private const float MoveToolbarWidth = 675;
        private readonly AddressableAssetSettings _settings;
        private readonly Action _changed;
        private readonly Action<string> _showError;
        private readonly MultiColumnListView _table;
        private readonly VisualElement _groupOptions;
        private readonly VisualElement _labelOptions;
        private readonly Button _clearLabel;
        private readonly TwoPaneSplitView _rightSplit;
        private readonly VisualElement _detailsPane;
        private readonly VisualElement _drawer;
        private readonly VisualElement _details;
        private readonly ScrollView _detailContent;
        private readonly VisualElement _detailsShade;
        private readonly VisualElement _empty;
        private readonly Button _add;
        private readonly Button _move;
        private readonly Button _address;
        private readonly Button _labels;
        private readonly Button _remove;
        private readonly Button _closeDetails;
        private readonly Button _moreActions;
        private readonly Label _summary;
        private readonly HashSet<(AddressableAssetGroup Group, string Guid)> _expanded = new();
        private readonly HashSet<(AddressableAssetGroup Group, string Guid, string Source)> _selection = new();
        private ResourceWorkbenchQuery _query;
        private List<ResourceWorkbenchQuery.Row> _rows = new();
        private AddressableAssetGroup _activeGroup;
        private AddressableAssetGroup _policyGroup;
        private VisualElement _policyView;
        private VisualElement _editor;
        private string _filter = "";
        private string _label;
        private bool _narrow;
        private bool _drawerOpen;
        private bool _showGroupDetail;
        private bool _restoringSelection;
        private bool _isSelectingWithPointer;

        internal VisualElement Root { get; }
        internal event Action SearchResetRequested;

        internal ResourceWorkbenchAuthoringView(AddressableAssetSettings settings, Action changed, Action<string> showError)
        {
            _settings = settings;
            _changed = changed;
            _showError = showError;
            Root = Styled(new VisualElement { name = "workbench-authoring" }, "yl-authoring");
            Root.style.flexGrow = 1;
            Root.style.minHeight = 0;
            Root.RegisterCallback<GeometryChangedEvent>(OnResize);

            var sidebar = Styled(new VisualElement { name = "workbench-groups-pane" }, "yl-pane", "yl-authoring-sidebar");
            sidebar.style.minWidth = 180;
            var sidebarScroll = new ScrollView { name = "workbench-groups" };
            sidebarScroll.style.flexGrow = 1;
            sidebar.Add(Styled(new Label("分组"), "yl-pane-title"));
            sidebar.Add(sidebarScroll);
            _groupOptions = new VisualElement();
            sidebarScroll.Add(_groupOptions);

            var labelFilter = Styled(new VisualElement { name = "workbench-label-filter" }, "yl-label-filter");
            var labelHeader = Styled(new VisualElement(), "yl-label-filter-header");
            labelHeader.Add(Styled(new Label("按标签筛选"), "yl-pane-title"));
            _clearLabel = Button("清除", "yl-label-clear", () => SelectLabel(null));
            _clearLabel.name = "workbench-label-reset";
            _clearLabel.tooltip = "清除标签筛选";
            labelHeader.Add(_clearLabel);
            labelFilter.Add(labelHeader);
            _labelOptions = new VisualElement { name = "workbench-label-options" };
            labelFilter.Add(_labelOptions);
            sidebarScroll.Add(labelFilter);
            var sidebarFooter = Styled(new VisualElement(), "yl-authoring-sidebar-footer");
            var newLabel = Button("新建标签", "yl-secondary", () => BeginEdit(ResourceEntryEditView.Operation.NewLabel, Array.Empty<string>()));
            newLabel.SetEnabled(_settings != null);
            sidebarFooter.Add(newLabel);
            var manageLabels = Button("管理标签…", "yl-secondary", OpenLabelManager);
            manageLabels.name = "workbench-manage-labels";
            manageLabels.tooltip = "在官方标签管理器中重命名、删除或整理标签。";
            manageLabels.SetEnabled(_settings != null);
            sidebarFooter.Add(manageLabels);
            sidebar.Add(sidebarFooter);

            var main = Styled(new VisualElement { name = "workbench-entries-pane" }, "yl-pane", "yl-authoring-main");
            main.style.minWidth = 252;
            var tools = Styled(new VisualElement { name = "workbench-entry-tools" }, "yl-entry-tools");
            var searchSlot = Styled(new VisualElement { name = "workbench-search-slot" }, "yl-entry-search");
            tools.Add(searchSlot);
            _summary = Styled(new Label { name = "workbench-entry-count" }, "yl-muted", "yl-selected-summary");
            tools.Add(_summary);
            tools.Add(Styled(new VisualElement(), "yl-entry-command-divider"));
            var commands = Styled(new VisualElement(), "yl-entry-actions");
            _add = Button("添加资产", "yl-primary", AddSelectedAssets);
            _add.name = "workbench-add-assets";
            _add.tooltip = "将 Project 窗口中所选主资产或文件夹添加到分组。";
            _move = Button("移动到分组", "yl-secondary", () => BeginSelectedEdit(ResourceEntryEditView.Operation.Move));
            _move.name = "workbench-move-assets";
            _address = Button("编辑地址", "yl-secondary", () => BeginSelectedEdit(ResourceEntryEditView.Operation.Address));
            _address.name = "workbench-edit-addresses";
            _labels = Button("编辑标签", "yl-secondary", () => BeginSelectedEdit(ResourceEntryEditView.Operation.Labels));
            _labels.name = "workbench-edit-labels";
            _remove = Button("从分组移除", "yl-danger", () => BeginSelectedEdit(ResourceEntryEditView.Operation.Remove));
            _moreActions = Button("更多 ▾", "yl-secondary", OpenMoreActions);
            _moreActions.name = "workbench-more-actions";
            _moreActions.AddToClassList("yl-overflow-button");
            commands.Add(_add);
            commands.Add(_address);
            commands.Add(_labels);
            commands.Add(_move);
            commands.Add(_moreActions);
            UpdateToolbarVisibility(0);
            tools.Add(commands);
            tools.RegisterCallback<GeometryChangedEvent>(OnToolbarGeometryChanged);
            main.Add(tools);

            _table = CreateTable();
            _table.RegisterCallback<PointerDownEvent>(OnTablePointerDown, TrickleDown.TrickleDown);
            Root.RegisterCallback<PointerUpEvent>(OnPointerUp, TrickleDown.TrickleDown);
            Root.RegisterCallback<PointerCaptureOutEvent>(OnPointerCaptureOut, TrickleDown.TrickleDown);
            main.Add(_table);
            _empty = Styled(new VisualElement { name = "workbench-entry-empty" }, "yl-card");
            main.Add(_empty);

            _detailsPane = new VisualElement { name = "workbench-details-pane" };
            _detailsPane.style.minWidth = 260;
            _rightSplit = CreateSplit("workbench-right-split", 1, DetailsInitialWidth, main, _detailsPane);
            _rightSplit.style.minWidth = 252;
            var leftSplit = CreateSplit("workbench-left-split", 0, GroupsInitialWidth, sidebar, _rightSplit);
            Root.Add(leftSplit);

            _detailsShade = Styled(new VisualElement(), "yl-authoring-details-overlay");
            Fill(_detailsShade);
            _detailsShade.RegisterCallback<PointerDownEvent>(_ => CloseDrawer());
            Root.Add(_detailsShade);
            _drawer = Styled(new VisualElement { name = "workbench-details-drawer" }, "yl-authoring-drawer");
            _drawer.style.position = Position.Absolute;
            _drawer.style.right = 0;
            _drawer.style.top = 0;
            _drawer.style.bottom = 0;
            _drawer.style.width = DetailsInitialWidth;
            Root.Add(_drawer);
            _details = Styled(new VisualElement { name = "workbench-entry-details" }, "yl-pane", "yl-authoring-details");
            _details.style.flexGrow = 1;
            _details.style.minHeight = 0;
            var detailBar = Styled(new VisualElement(), "yl-authoring-details-header");
            detailBar.Add(Styled(new Label("详情"), "yl-pane-title"));
            _closeDetails = Button("✕", "yl-secondary", CloseDrawer);
            _closeDetails.name = "workbench-close-details";
            _closeDetails.tooltip = "收起详情";
            _closeDetails.AddToClassList("yl-detail-close");
            detailBar.Add(_closeDetails);
            _details.Add(detailBar);
            _detailContent = new ScrollView();
            _detailContent.style.flexGrow = 1;
            _details.Add(_detailContent);
            _detailsPane.Add(_details);
            UpdateDrawer();
            Refresh();
        }

        private static TwoPaneSplitView CreateSplit(string name, int fixedPane, float initialWidth,
            VisualElement left, VisualElement right)
        {
            var split = Styled(new TwoPaneSplitView(fixedPane, initialWidth, TwoPaneSplitViewOrientation.Horizontal)
            {
                name = name,
                viewDataKey = name
            }, "yl-workbench-split");
            split.style.flexGrow = 1;
            split.style.minHeight = 0;
            var handle = split.Q(className: "unity-two-pane-split-view__dragline-anchor");
            handle.RegisterCallback<PointerCaptureEvent>(_ => handle.AddToClassList("yl-split-dragging"));
            handle.RegisterCallback<PointerCaptureOutEvent>(_ => handle.RemoveFromClassList("yl-split-dragging"));
            split.Add(left);
            split.Add(right);
            return split;
        }

        private void OnToolbarGeometryChanged(GeometryChangedEvent evt)
        {
            UpdateToolbarVisibility(evt.newRect.width);
        }

        private void UpdateToolbarVisibility(float width)
        {
            _address.style.display = width >= AddressToolbarWidth ? DisplayStyle.Flex : DisplayStyle.None;
            _labels.style.display = width >= LabelToolbarWidth ? DisplayStyle.Flex : DisplayStyle.None;
            _move.style.display = width >= MoveToolbarWidth ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void OpenMoreActions()
        {
            var menu = new GenericDropdownMenu();
            AddAction(_address, ResourceEntryEditView.Operation.Address);
            AddAction(_labels, ResourceEntryEditView.Operation.Labels);
            AddAction(_move, ResourceEntryEditView.Operation.Move);
            AddAction(_remove, ResourceEntryEditView.Operation.Remove, true);
#if UNITY_6000_0_OR_NEWER
            menu.DropDown(_moreActions.worldBound, _moreActions, DropdownMenuSizeMode.Auto);
#else
            menu.DropDown(_moreActions.worldBound, _moreActions, anchored: true);
#endif

            void AddAction(Button button, ResourceEntryEditView.Operation operation, bool always = false)
            {
                if (!always && button.style.display != DisplayStyle.None)
                {
                    return;
                }
                if (button.enabledSelf)
                {
                    menu.AddItem(button.text, false, () => BeginSelectedEdit(operation));
                }
                else
                {
                    menu.AddDisabledItem(button.text, false);
                }
            }
        }

        internal void SetFilter(string value)
        {
            var filter = value?.Trim() ?? "";
            if (_filter == filter)
                return;

            _filter = filter;
            if (_narrow && _drawerOpen)
                CloseDrawer();
            RefreshRows();
        }

        internal void Refresh()
        {
            _query = new ResourceWorkbenchQuery(_settings);
            if (!ReferenceEquals(_activeGroup, null) && !_query.Groups.Any(group => group.Asset == _activeGroup))
            {
                _activeGroup = null;
                _policyGroup = null;
                _policyView = null;
            }

            if (_label != null && Array.IndexOf(_query.Labels, _label) < 0)
                _label = null;

            ResourceGroupPolicyEdits.RefreshView(_policyView);

            _expanded.RemoveWhere(key => !_query.Groups.Any(group => group.Asset == key.Group));
            RefreshGroups();
            RefreshRows();
        }

        internal void FocusGroup(AddressableAssetGroup group)
        {
            if (group && !_query.Groups.Any(item => item.Asset == group))
            {
                _showError("当前设置下找不到此分组。");
                return;
            }

            ResetNavigationFilters();
            SelectGroup(group);
        }

        internal void FocusEntry(string groupGuid, string assetGuid)
        {
            var group = _query.Groups.FirstOrDefault(item => item.Guid == groupGuid)?.Asset;
            if (!group && !string.IsNullOrEmpty(groupGuid))
            {
                _showError("分组已变化，请重新校验。");
                return;
            }

            ResetNavigationFilters();
            SelectGroup(group);

            var index = _rows.FindIndex(row => row.AssetGuid == assetGuid);
            if (index < 0 && group)
            {
                if (!CanExpand(group))
                {
                    return;
                }

                var source = _query.FindSourceFolder(group, assetGuid);
                if (source != null)
                {
                    _expanded.Add((group, source.AssetGuid));
                    RefreshRows();
                    index = _rows.FindIndex(row => row.AssetGuid == assetGuid);
                }
            }

            if (index < 0)
            {
                _showError("找不到此条目。请检查官方分组或重新校验。");
                return;
            }

            _table.SetSelection(index);
            var selected = _rows[index].Identity;
            _table.schedule.Execute(() =>
            {
                var rowIndex = _rows.FindIndex(row => row.Identity == selected);
                if (rowIndex >= 0)
                    _table.ScrollToItem(rowIndex);
            });
            ShowItemDetails();
        }

        public void Dispose()
        {
            Root.UnregisterCallback<GeometryChangedEvent>(OnResize);
            _table.UnregisterCallback<PointerDownEvent>(OnTablePointerDown, TrickleDown.TrickleDown);
            Root.UnregisterCallback<PointerUpEvent>(OnPointerUp, TrickleDown.TrickleDown);
            Root.UnregisterCallback<PointerCaptureOutEvent>(OnPointerCaptureOut, TrickleDown.TrickleDown);
            _table.selectionChanged -= OnSelection;
            _table.columnSortingChanged -= RefreshRows;
            _table.itemsChosen -= OnItemsChosen;
            CloseEditor();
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
                width = 254,
                minWidth = 128,
                stretchable = true,
                makeCell = () =>
                {
                    var cell = Styled(new VisualElement { name = "workbench-cell-address" }, "yl-entry-cell");
                    cell.Add(Styled(new Image { pickingMode = PickingMode.Ignore }, "yl-entry-icon"));
                    cell.Add(Styled(LiteralLabel(""), "yl-entry-cell-text"));
                    return cell;
                },
                bindCell = (cell, index) =>
                {
                    var row = _rows[index];
                    var address = row.Address ?? "未设置";
                    cell.Q<Image>().image = GetAssetIcon(row);
                    cell.Q<Label>().text = row.IsInherited ? "↳ " + address : address;
                    cell.tooltip = address + "\n" + (string.IsNullOrEmpty(row.Path) ? row.AssetGuid : row.Path);
                },
                unbindCell = (cell, _) =>
                {
                    cell.Q<Image>().image = null;
                    cell.Q<Label>().text = "";
                    cell.tooltip = null;
                }
            });
            table.columns.Add(new Column
            {
                name = "type",
                title = "类型",
                width = 120,
                minWidth = 108,
                stretchable = false,
                makeCell = () =>
                {
                    var cell = Styled(new VisualElement(), "yl-entry-cell");
                    cell.Add(Styled(LiteralLabel(""), "yl-type-pill"));
                    return cell;
                },
                bindCell = (cell, index) =>
                {
                    cell.Q<Label>().text = _rows[index].Type;
                    cell.tooltip = _rows[index].Type;
                },
                unbindCell = (cell, _) =>
                {
                    cell.Q<Label>().text = "";
                    cell.tooltip = null;
                }
            });
            table.columns.Add(new Column
            {
                name = "labels",
                title = "标签",
                width = 174,
                minWidth = 114,
                stretchable = true,
                makeCell = () => new TagCell(),
                bindCell = (cell, index) => ((TagCell)cell).Bind(_rows[index]),
                unbindCell = (cell, _) => ((TagCell)cell).Bind(null)
            });
#if UNITY_6000_0_OR_NEWER
            table.sortingMode = ColumnSortingMode.Custom;
            table.canStartDrag += args =>
                args.selectedIds.Any() && args.selectedIds.All(id => EntryById(id)?.CanEdit == true);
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

        private sealed class TagCell : VisualElement
        {
            private readonly Label _measure;
            private readonly VisualElement _strip;
            private string[] _labels;

            internal TagCell()
            {
                name = "workbench-cell-labels";
                AddToClassList("yl-entry-cell");
                _strip = Styled(new VisualElement(), "yl-tag-strip");
                Add(_strip);
                // Use the real pill font and spacing, including the editor's font fallback for CJK.
                _measure = Styled(LiteralLabel(""), "yl-tag-measure");
                _measure.pickingMode = PickingMode.Ignore;
                _measure.style.position = Position.Absolute;
                _measure.style.visibility = Visibility.Hidden;
                Add(_measure);
                RegisterCallback<AttachToPanelEvent>(_ => schedule.Execute(Render));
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
                _labels = row?.Labels;
                tooltip = row?.LabelText;
                Render();
            }

            private void Render()
            {
                _strip.Clear();
                if (_labels == null)
                {
                    return;
                }
                if (_labels.Length == 0)
                {
                    _strip.Add(Styled(LiteralLabel("—"), "yl-muted"));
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
                    var indicatorWidth = remaining == 0 ? 0 : MeasureWidth($"+{remaining}");
                    if (usedWidth + labelWidth + indicatorWidth > availableWidth)
                    {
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
            return icon ? icon : EditorGUIUtility.IconContent(row.Folder ? "Folder Icon" : "DefaultAsset Icon").image;
        }

        private void RefreshGroups()
        {
            _groupOptions.Clear();
            AddGroupButton("全部条目", null, "all");
            foreach (var group in _query.Groups)
            {
                AddGroupButton(group.Name, group, group.Guid);
            }

            _labelOptions.Clear();
            foreach (var name in _query.Labels)
            {
                var button = SidebarButton(name, () => SelectLabel(_label == name ? null : name));
                button.userData = name;
                var symbol = Styled(LiteralLabel("#"), "yl-label-symbol");
                symbol.pickingMode = PickingMode.Ignore;
                button.Insert(0, symbol);
                var quantity = Styled(LiteralLabel(_query.CountEntriesWithLabel(name).ToString()),
                    "yl-group-count", "yl-label-count");
                quantity.pickingMode = PickingMode.Ignore;
                button.Add(quantity);
                _labelOptions.Add(button);
            }
            if (_settings && _query.Labels.Length == 0)
                _labelOptions.Add(Styled(new Label("暂无标签"), "yl-label-filter-empty", "yl-muted"));
            UpdateLabelSelection();
        }

        private void SelectLabel(string name)
        {
            _label = name;
            UpdateLabelSelection();
            RefreshRows();
        }

        private void UpdateLabelSelection()
        {
            _clearLabel.style.display = _label != null ? DisplayStyle.Flex : DisplayStyle.None;
            foreach (var button in _labelOptions.Children().OfType<Button>())
            {
                button.EnableInClassList("yl-group-button-active", Equals(button.userData, _label));
            }
        }

        private void OpenLabelManager()
        {
            if (!_settings || !CanAuthor)
                return;
            EditorWindow.GetWindow<LabelWindow>(true).Intialize(_settings);
        }

        private void AddGroupButton(string caption, ResourceWorkbenchQuery.Group group, string id)
        {
            var asset = group?.Asset;
            var button = SidebarButton(caption, () => SelectGroup(asset));
            button.name = "workbench-group-" + id;
            button.userData = asset;
            int count = group == null ? _query.Groups.Sum(item => item.Asset.entries.Count) : asset.entries.Count;
            var badges = Styled(new VisualElement { pickingMode = PickingMode.Ignore }, "yl-group-badges");
            string status = group?.Excluded == true ? "已排除" : group?.CanEdit == false ? "只读" : null;
            if (status != null)
            {
                var badge = Styled(LiteralLabel(status), "yl-group-status",
                    group.Excluded ? "yl-group-status-warning" : "yl-group-status-readonly");
                badge.pickingMode = PickingMode.Ignore;
                badges.Add(badge);
            }
            var quantity = Styled(LiteralLabel(count.ToString()), "yl-group-count");
            quantity.pickingMode = PickingMode.Ignore;
            badges.Add(quantity);
            button.Add(badges);
            button.tooltip = status == null ? caption + $" · {count} 个登记条目" : caption + $" · {count} 个登记条目 · {status}";
            button.EnableInClassList("yl-group-button-active", asset == _activeGroup);
            if (group?.CanEdit == true)
                RegisterDropTarget(button, asset);

            _groupOptions.Add(button);
        }

        private static Button SidebarButton(string caption, Action click)
        {
            var button = Button("", "yl-group-button", click);
            // The visible caption lives in a child. Keep the custom tooltip when the empty button text is measured.
            button.displayTooltipWhenElided = false;
            button.tooltip = caption;
            var label = Styled(LiteralLabel(caption), "yl-group-button-label");
            label.pickingMode = PickingMode.Ignore;
            button.Add(label);
            return button;
        }

        private void RefreshRows()
        {
            if (_query == null)
                return;

            _rows = _query.FindRows(_activeGroup, _filter, _label, _expanded);
            var sort = _table.sortedColumns.FirstOrDefault();
            if (sort != null)
                _rows.Sort((left, right) => Compare(left, right, sort.column?.name ?? sort.columnName) *
                    (sort.direction == SortDirection.Descending ? -1 : 1));

            _restoringSelection = true;
            try
            {
                _table.itemsSource = _rows;
                _table.SetSelectionWithoutNotify(Enumerable.Range(0, _rows.Count).Where(index => _selection.Contains(_rows[index].Identity)));
            }
            finally
            {
                _restoringSelection = false;
            }

            _table.style.display = _rows.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            RefreshEmpty();
            RefreshDetails();
        }

        private static int Compare(ResourceWorkbenchQuery.Row left, ResourceWorkbenchQuery.Row right, string column)
        {
            string Field(ResourceWorkbenchQuery.Row row) => column switch
            {
                "type" => row.Type,
                "labels" => row.LabelText,
                _ => row.Address
            };
            var byColumn = StringComparer.OrdinalIgnoreCase.Compare(Field(left), Field(right));
            return byColumn != 0 ? byColumn : StringComparer.Ordinal.Compare(left.AssetGuid, right.AssetGuid);
        }

        private void RefreshEmpty()
        {
            _empty.style.display = _rows.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            _empty.Clear();
            if (_rows.Count != 0)
                return;

            if (!_settings)
            {
                AddEmptyContent(_empty, "Folder Icon", "尚未配置 Addressables", "在官方分组窗口创建项目的默认资源设置。");
                _empty.Add(Button("打开官方分组窗口", "yl-primary", () =>
                    EditorApplication.ExecuteMenuItem("Window/Asset Management/Addressables/Groups")));
            }
            else if (_filter.Length != 0 || _label != null)
            {
                AddEmptyContent(_empty, "Search Icon", "未找到匹配条目", "试试其他地址、路径、标签或 GUID。");
                _empty.Add(Button("清除筛选", "yl-secondary", ClearSearch));
            }
            else if (_activeGroup)
            {
                AddEmptyContent(_empty, "Folder Icon", "分组中还没有资源", "从项目窗口拖入资产，或先选择要添加的资源。");
                if (_query.Groups.Any(group => group.Asset == _activeGroup && group.CanEdit))
                {
                    var add = Button("添加所选资产", "yl-primary", AddSelectedAssets);
                    add.SetEnabled(CanAuthor);
                    _empty.Add(add);
                }
            }
            else
            {
                AddEmptyContent(_empty, "Folder Icon", "还没有资源条目", "选择一个分组，然后拖入要编排的资源。");
            }
        }

        private static void AddEmptyContent(VisualElement target, string iconName, string title, string copy)
        {
            target.AddToClassList("yl-empty-card");
            target.Add(Styled(new Image
            {
                image = EditorGUIUtility.IconContent(iconName).image,
                pickingMode = PickingMode.Ignore
            }, "yl-empty-icon"));
            target.Add(Styled(LiteralLabel(title), "yl-empty-title"));
            target.Add(Styled(LiteralLabel(copy), "yl-empty-copy"));
        }

        private void ClearSearch()
        {
            _filter = "";
            SelectLabel(null);
            SearchResetRequested?.Invoke();
        }

        private void ResetNavigationFilters()
        {
            _filter = "";
            _label = null;
            UpdateLabelSelection();
            SearchResetRequested?.Invoke();
        }

        private void SelectGroup(AddressableAssetGroup group)
        {
            _activeGroup = group;
            _selection.Clear();
            _showGroupDetail = true;
            _drawerOpen = group != null;
            if (_policyGroup != group)
            {
                _policyGroup = null;
                _policyView = null;
            }

            foreach (var button in _groupOptions.Children().OfType<Button>())
            {
                button.EnableInClassList("yl-group-button-active", button.userData as AddressableAssetGroup == group);
            }
            RefreshRows();
            UpdateDrawer();
        }

        private void OnSelection(IEnumerable<object> items)
        {
            if (_restoringSelection)
                return;
            _selection.Clear();
            _selection.UnionWith(items.OfType<ResourceWorkbenchQuery.Row>().Select(row => row.Identity));
            _showGroupDetail = false;
            if (_selection.Count != 0 && !_isSelectingWithPointer)
            {
                _drawerOpen = true;
                UpdateDrawer();
            }
            RefreshDetails();
        }

        private void OnTablePointerDown(PointerDownEvent evt)
        {
            if (_narrow && evt.button == 0 && IsEntryRow(evt.target))
            {
                // The list selects on pointer down. Wait before covering it with the drawer
                // so its drag gesture can still reach the group targets.
                _isSelectingWithPointer = true;
            }
        }

        private void OnPointerCaptureOut(PointerCaptureOutEvent evt) => _isSelectingWithPointer = false;

        private void OnPointerUp(PointerUpEvent evt)
        {
            if (evt.button != 0)
            {
                return;
            }
            _isSelectingWithPointer = false;
            if (!_narrow || _drawerOpen || !IsEntryRow(evt.target))
            {
                return;
            }

            // Clicking the selected row does not raise selectionChanged when reopening the drawer.
            _table.schedule.Execute(() =>
            {
                if (_narrow && !_drawerOpen && _table.selectedIndex >= 0)
                {
                    ShowItemDetails();
                }
            });
        }

        private bool IsEntryRow(IEventHandler handler)
        {
            var target = handler as VisualElement;
            bool isItem = false;
            while (target != null && target != _table)
            {
                isItem |= target.ClassListContains(BaseVerticalCollectionView.itemUssClassName);
                target = target.parent;
            }
            return target == _table && isItem;
        }

        private void OnItemsChosen(IEnumerable<object> items)
        {
            var row = items.OfType<ResourceWorkbenchQuery.Row>().FirstOrDefault();
            if (row?.Folder == true)
                ToggleFolder(row);
            else if (row != null)
                PingAsset(row.Path);

            if (row != null && _narrow && !_drawerOpen)
            {
                ShowItemDetails();
            }
        }

        private ResourceWorkbenchQuery.Row[] SelectedRows() => _table.selectedItems.OfType<ResourceWorkbenchQuery.Row>().ToArray();

        private void RefreshDetails()
        {
            var selected = SelectedRows();
            var writable = selected.Length > 0 && selected.All(row => row.CanEdit) && CanAuthor;
            var group = _query.Groups.FirstOrDefault(item => item.Asset == _activeGroup);
            _add.SetEnabled(_query.Groups.Any(item => item.CanEdit) && CanAuthor);
            _move.SetEnabled(writable && _query.Groups.Any(item => item.CanEdit));
            _address.SetEnabled(writable);
            _labels.SetEnabled(writable);
            _remove.SetEnabled(writable);
            _summary.text = selected.Length == 0 ? $"共 {_rows.Count} 项" : $"共 {_rows.Count} 项 · 已选 {selected.Length}";

            if (group != null && (_showGroupDetail || selected.Length == 0))
            {
                if (_policyGroup != group.Asset || _policyView == null)
                {
                    _policyGroup = group.Asset;
                    _policyView = ResourceGroupPolicyEdits.CreateView(group.Asset, _changed);
                }

                if (_detailContent.contentContainer.childCount == 1 && _policyView.parent == _detailContent.contentContainer)
                    return;

                _detailContent.Clear();
                _detailContent.Add(_policyView);
                return;
            }

            _detailContent.Clear();
            var card = Styled(new VisualElement(), "yl-card");
            _detailContent.Add(card);
            if (selected.Length == 0)
            {
                AddEmptyContent(card, "DefaultAsset Icon", "选择分组或资源条目", "可以从左侧选择分组，或在列表里查看单个资源。");
                return;
            }

            if (selected.Length > 1)
            {
                card.Add(Styled(LiteralLabel($"已选择 {selected.Length} 项"), "yl-card-title"));
                if (!writable)
                {
                    card.Add(Styled(LiteralLabel("选择范围包含只读条目，编辑前请调整选中范围。"), "yl-empty-copy"));
                }
                card.Add(EntryEditActions(writable));
                return;
            }

            var row = selected[0];
            var heading = Styled(new VisualElement(), "yl-entry-heading");
            heading.Add(Styled(new Image { image = GetAssetIcon(row), pickingMode = PickingMode.Ignore }, "yl-detail-icon"));
            var headingCopy = Styled(new VisualElement(), "yl-entry-heading-copy");
            var address = row.Address ?? "未设置地址";
            headingCopy.Add(Styled(new Label(address) { enableRichText = false, tooltip = address }, "yl-entry-heading-address"));
            headingCopy.Add(Styled(new Label(row.Group.Name) { enableRichText = false, tooltip = row.Group.Name }, "yl-group-badge"));
            heading.Add(headingCopy);
            card.Add(heading);

            var metadata = Styled(new VisualElement { name = "workbench-detail-metadata" }, "yl-entry-metadata");
            AddMetadata(metadata, "路径", MetadataLabel(string.IsNullOrEmpty(row.Path) ? "未找到资产" : row.Path));
            AddMetadata(metadata, "类型", MetadataLabel(row.Type));
            AddMetadata(metadata, "GUID", MetadataLabel(string.IsNullOrEmpty(row.AssetGuid) ? "—" : row.AssetGuid));
            var tags = Styled(new VisualElement { tooltip = row.LabelText }, "yl-tag-wrap");
            foreach (var label in row.Labels)
            {
                tags.Add(Tag(label));
            }
            AddMetadata(metadata, "标签", row.Labels.Length == 0 ? MetadataLabel("—") : tags);
            card.Add(metadata);

            var actions = EntryEditActions(writable);
            if (row.IsInherited)
            {
                card.Add(Styled(LiteralLabel("此条目继承自文件夹。"), "yl-muted"));
                actions.Add(Button("定位来源文件夹", "yl-secondary", () => FocusEntry(row.Group.Guid, row.SourceGuid)));
            }

            if (row.Folder)
            {
                actions.Add(Button(_expanded.Contains((row.Group.Asset, row.AssetGuid)) ? "折叠继承条目" : "展开继承条目",
                    "yl-secondary", () => ToggleFolder(row)));
            }
            if (!string.IsNullOrEmpty(row.Path))
            {
                actions.Add(Button("在项目中定位", "yl-secondary", () => PingAsset(row.Path)));
            }
            card.Add(actions);
        }

        private VisualElement EntryEditActions(bool writable)
        {
            var actions = Styled(Toolbar(), "yl-detail-actions");
            actions.name = "workbench-detail-actions";
            var address = Button("编辑地址", "yl-secondary", () => BeginSelectedEdit(ResourceEntryEditView.Operation.Address));
            var labels = Button("编辑标签", "yl-secondary", () => BeginSelectedEdit(ResourceEntryEditView.Operation.Labels));
            address.SetEnabled(writable);
            labels.SetEnabled(writable);
            actions.Add(address);
            actions.Add(labels);
            return actions;
        }

        private static Label MetadataLabel(string value) =>
            new(value) { enableRichText = false, tooltip = value };

        private static void AddMetadata(VisualElement metadata, string label, VisualElement value)
        {
            var row = Styled(new VisualElement(), "yl-metadata-row");
            row.Add(Styled(LiteralLabel(label), "yl-metadata-key"));
            row.Add(Styled(value, "yl-metadata-value"));
            metadata.Add(row);
        }

        private static void PingAsset(string path)
        {
            if (!string.IsNullOrEmpty(path) && AssetDatabase.LoadMainAssetAtPath(path) is Object asset && asset)
            {
                Selection.activeObject = asset;
                EditorGUIUtility.PingObject(asset);
            }
        }

        private void ToggleFolder(ResourceWorkbenchQuery.Row row)
        {
            var key = (row.Group.Asset, row.AssetGuid);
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

        private void OnResize(GeometryChangedEvent evt)
        {
            var narrow = evt.newRect.width < NarrowWidth;
            if (_narrow == narrow)
                return;

            _narrow = narrow;
            if (narrow)
            {
                _rightSplit.CollapseChild(1);
                _drawer.Add(_details);
            }
            else
            {
                _detailsPane.Add(_details);
                _rightSplit.UnCollapse();
            }
            UpdateDrawer();
        }

        private void UpdateDrawer()
        {
            _details.EnableInClassList("yl-authoring-details-narrow", _narrow);
            _details.style.display = _narrow && !_drawerOpen ? DisplayStyle.None : DisplayStyle.Flex;
            var visibility = _narrow && _drawerOpen ? DisplayStyle.Flex : DisplayStyle.None;
            _drawer.style.display = visibility;
            _detailsShade.style.display = visibility;
            _closeDetails.style.display = _narrow ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void CloseDrawer()
        {
            _drawerOpen = false;
            UpdateDrawer();
        }

        private void ShowItemDetails()
        {
            _showGroupDetail = false;
            _drawerOpen = true;
            RefreshDetails();
            UpdateDrawer();
        }

        private void BeginSelectedEdit(ResourceEntryEditView.Operation operation)
        {
            var selected = SelectedRows();
            if (selected.Length != 0 && selected.All(row => row.CanEdit))
                BeginEdit(operation, selected.Select(row => row.AssetGuid));
        }

        private void AddSelectedAssets()
        {
            var guids = GetProjectSelection(Selection.objects, Array.Empty<string>(), out var skipped);
            if (guids.Length == 0)
            {
                _showError("请在 Project 中选择可登记的主资产或文件夹。");
                return;
            }

            BeginEdit(ResourceEntryEditView.Operation.Add, guids, _activeGroup, skipped);
        }

        private void BeginEdit(ResourceEntryEditView.Operation operation, IEnumerable<string> guids,
            AddressableAssetGroup target = null, IReadOnlyList<string> skipped = null)
        {
            if (!CanAuthor)
            {
                _showError("编辑器正忙。请返回编辑状态后重试。");
                return;
            }

            CloseEditor();
            try
            {
                var keys = guids.Distinct(StringComparer.Ordinal).ToArray();
                var draft = ResourceEntryEdits.Capture(_settings, keys);
                var targets = _query.Groups.Where(group => group.CanEdit).ToArray();
                var overlay = Styled(new VisualElement(), "yl-authoring-details-overlay");
                Fill(overlay);
                overlay.style.justifyContent = Justify.Center;
                overlay.style.alignItems = Align.Center;
                overlay.Add(ResourceEntryEditView.Create(draft, operation, keys.Length, targets, _query.Labels, target, skipped,
                    () =>
                    {
                        CloseEditor();
                        _changed();
                    }, CloseEditor));
                overlay.RegisterCallback<KeyDownEvent>(evt =>
                {
                    var targetElement = evt.target as VisualElement;
                    if (evt.keyCode == KeyCode.Escape && targetElement is not TextField &&
                        targetElement?.GetFirstAncestorOfType<TextField>() == null)
                    {
                        CloseEditor();
                        evt.StopPropagation();
                    }
                });
                foreach (var child in Root.Children())
                    child.SetEnabled(false);
                _editor = overlay;
                Root.Add(_editor);
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException)
            {
                _showError(error.Message);
            }
        }

        private void CloseEditor()
        {
            if (_editor == null)
                return;
            _editor.RemoveFromHierarchy();
            _editor = null;
            foreach (var child in Root.Children())
                child.SetEnabled(true);
        }

        private const string EntryDragKey = "YLFramework.Resource.Workbench.Entries";

        private sealed class EntryDrag
        {
            internal readonly AddressableAssetSettings Settings;
            internal readonly string[] Guids;

            internal EntryDrag(AddressableAssetSettings settings, string[] guids)
            {
                Settings = settings;
                Guids = guids;
            }
        }

#if UNITY_6000_0_OR_NEWER
        private ResourceWorkbenchQuery.Row EntryById(int id)
        {
            var index = _table.viewController.GetIndexForId(id);
            return index >= 0 && index < _rows.Count ? _rows[index] : null;
        }
#endif

        private void RegisterDropTarget(Button button, AddressableAssetGroup group)
        {
            button.RegisterCallback<DragUpdatedEvent>(evt =>
            {
                var ownDrag = DragAndDrop.GetGenericData(EntryDragKey) as EntryDrag;
                var acceptable = CanAuthor && (ownDrag == null
                    ? CanAcceptProjectDrop()
                    : ownDrag.Settings == _settings && ownDrag.Guids.Length != 0);
                button.EnableInClassList("yl-group-drop-target", acceptable);
                DragAndDrop.visualMode = acceptable ? DragAndDropVisualMode.Link : DragAndDropVisualMode.Rejected;
                evt.StopPropagation();
            });
            button.RegisterCallback<DragLeaveEvent>(_ => button.RemoveFromClassList("yl-group-drop-target"));
            button.RegisterCallback<DragExitedEvent>(_ => button.RemoveFromClassList("yl-group-drop-target"));
            button.RegisterCallback<DragPerformEvent>(evt =>
            {
                button.RemoveFromClassList("yl-group-drop-target");
                if (!CanAuthor)
                    return;

                var ownDrag = DragAndDrop.GetGenericData(EntryDragKey) as EntryDrag;
                if (ownDrag != null)
                {
                    if (ownDrag.Settings != _settings || ownDrag.Guids.Length == 0)
                        return;
                    DragAndDrop.AcceptDrag();
                    BeginEdit(ResourceEntryEditView.Operation.Move, ownDrag.Guids, group);
                }
                else
                {
                    var guids = GetProjectSelection(DragAndDrop.objectReferences, DragAndDrop.paths, out var skipped);
                    if (guids.Length == 0)
                        return;
                    DragAndDrop.AcceptDrag();
                    BeginEdit(ResourceEntryEditView.Operation.Add, guids, group, skipped);
                }

                evt.StopPropagation();
            });
        }

        private static bool CanAcceptProjectDrop()
        {
            var assets = DragAndDrop.objectReferences;
            return assets.Length > 0 ? assets.Any(IsProjectMainAsset) : DragAndDrop.paths.Any(IsProjectPath);
        }

        private static bool IsProjectPath(string path) => !string.IsNullOrEmpty(path) && path.StartsWith("Assets/", StringComparison.Ordinal);
        private static bool IsProjectMainAsset(Object asset) => asset && AssetDatabase.IsMainAsset(asset) &&
            IsProjectPath(AssetDatabase.GetAssetPath(asset));

        private static string[] GetProjectSelection(Object[] assets, string[] paths, out IReadOnlyList<string> skipped)
        {
            var notes = new List<string>();
            var guids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var asset in assets)
            {
                if (IsProjectMainAsset(asset))
                    AddPath(AssetDatabase.GetAssetPath(asset));
                else if (asset)
                    notes.Add($"跳过“{asset.name}”。只能登记项目中的主资产或文件夹。");
            }

            // Project 拖拽带有对象时，保留主资产与子对象的区分。
            if (assets.Length == 0)
            {
                foreach (var path in paths.Where(IsProjectPath))
                    AddPath(path);
            }

            skipped = notes;
            return guids.ToArray();

            void AddPath(string path)
            {
                var guid = AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);
                if (string.IsNullOrEmpty(guid))
                    notes.Add($"跳过“{path}”。找不到对应资产。");
                else
                    guids.Add(guid);
            }
        }

        private static bool CanAuthor => !EditorApplication.isPlayingOrWillChangePlaymode &&
            !EditorApplication.isCompiling && !EditorApplication.isUpdating && !BuildPipeline.isBuildingPlayer;

        internal static T Styled<T>(T element, params string[] classes) where T : VisualElement
        {
            foreach (var cssClass in classes)
                element.AddToClassList(cssClass);
            return element;
        }

        internal static Button Button(string caption, string cssClass, Action action) =>
            Styled(new Button(action) { text = caption, enableRichText = false }, cssClass);

        internal static Label LiteralLabel(string text) => new(text) { enableRichText = false };

        internal static void DisableRichText(VisualElement element) =>
            element.Query<TextElement>().ForEach(text => text.enableRichText = false);

        internal static VisualElement Toolbar()
        {
            var element = Styled(new VisualElement(), "yl-toolbar");
            element.style.flexDirection = FlexDirection.Row;
            element.style.flexWrap = Wrap.Wrap;
            return element;
        }

        private static void Fill(VisualElement element)
        {
            element.style.position = Position.Absolute;
            element.style.top = 0;
            element.style.bottom = 0;
            element.style.left = 0;
            element.style.right = 0;
        }
    }
}
