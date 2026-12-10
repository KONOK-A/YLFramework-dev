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
    internal sealed partial class ResourceWorkbenchAuthoringView : IDisposable
    {
        private const float NarrowWidth = 960;
        private const float GroupsInitialWidth = 220;
        private const float GroupsInitialHeight = 218;
        private const float DetailsInitialWidth = 320;
        private const float CompactTableWidth = 420f;
        private const float SearchToolbarWidth = 420;
        private const float AddressToolbarWidth = 470;
        private const float AtlasToolbarWidth = 550;
        private const float LabelToolbarWidth = 645;
        private const float MoveToolbarWidth = 755;
        private readonly AddressableAssetSettings _settings;
        private readonly Action<bool> _changed;
        private readonly Action<string> _showError;
        private readonly Action<string> _showStatus;
        private readonly Action<bool> _modalChanged;
        private readonly SessionState _state;
        private readonly MultiColumnListView _table;
        private readonly VisualElement _groupOptions;
        private readonly VisualElement _labelOptions;
        private readonly Label _groupCount;
        private readonly Label _labelCount;
        private readonly Button _clearLabel;
        private readonly Button _labelSectionToggle;
        private readonly Button _manageLabels;
        private readonly Button _allEntries;
        private readonly Button _missingAssets;
        private readonly Label _allCount;
        private readonly Label _missingCount;
        private readonly TwoPaneSplitView _leftSplit;
        private readonly TwoPaneSplitView _rightSplit;
        private readonly VisualElement _detailsPane;
        private readonly VisualElement _drawer;
        private readonly VisualElement _details;
        private readonly ScrollView _detailContent;
        private readonly VisualElement _policyHost;
        private readonly VisualElement _filterChips;
        private readonly VisualElement _entryFeedbackActions;
        private readonly VisualElement _detailsShade;
        private readonly VisualElement _empty;
        private readonly Button _add;
        private readonly Button _createAtlas;
        private readonly Button _move;
        private readonly Button _address;
        private readonly Button _labels;
        private readonly Button _remove;
        private readonly Button _closeDetails;
        private readonly Button _viewDetails;
        private readonly Button _moreActions;
        private (bool Type, bool Labels)? _wideSecondaryColumns;
        private readonly Label _summary;
        private readonly HashSet<(AddressableAssetGroup Group, string Guid)> _expanded = new();
        private readonly HashSet<(AddressableAssetGroup Group, string Guid, string Source)> _selection = new();
        private ResourceWorkbenchQuery _query;
        private List<ResourceWorkbenchQuery.Row> _rows = new();
        private AddressableAssetGroup _activeGroup;
        private AddressableAssetGroup _policyGroup;
        private VisualElement _policyView;
        private VisualElement _editor;
        private VisualElement _searchField;
        private VisualElement _focusBeforeEditor;
        private Action _locateAfterLayout;
        private IVisualElementScheduledItem _scrollToEntry;
        private ResourceCodeGenerator.AddressConstantLookup _constantLookup;
        private string _filter = "";
        private ResourceWorkbenchQuery.LabelFilter? _label;
        private bool _isMissingFilterActive;
        private bool _isCompactToolbar = true;
        private bool _isNarrow;
        private bool _isDrawerOpen;
        private bool _isShowingGroupDetail;
        private bool _isRestoringSelection;

        internal sealed class SessionState
        {
            internal string Search { get; set; } = "";
            internal string GroupGuid
            {
                get; set;
            }
            internal ResourceWorkbenchQuery.LabelFilter? Label
            {
                get; set;
            }
            internal bool IsShowingGroupDetail
            {
                get; set;
            }
            internal bool IsMissingFilterActive
            {
                get; set;
            }
            internal HashSet<(string Group, string Guid)> Expanded { get; } = new();
            internal HashSet<(string Group, string Guid, string Source)> Selection { get; } = new();
            internal Dictionary<(AddressableAssetGroup Group, string Guid, string Source), InlineAddressDraft> AddressDrafts
            {
                get;
            } = new();
            internal ResourceGroupPolicyEdits.ViewState Policy { get; } = new();
        }

        internal VisualElement Root
        {
            get;
        }
        internal event Action SearchResetRequested;
        internal event Action DrawerOpened;

        internal ResourceWorkbenchAuthoringView(AddressableAssetSettings settings, Action<bool> changed, Action<string> showError,
            Action<string> showStatus = null, SessionState state = null, Action<bool> modalChanged = null)
        {
            _settings = settings;
            _changed = changed;
            _showError = showError;
            _showStatus = showStatus;
            _modalChanged = modalChanged;
            _state = state ?? new SessionState();
            _filter = _state.Search?.Trim() ?? "";
            _label = _state.Label;
            _isShowingGroupDetail = _state.IsShowingGroupDetail;
            _isMissingFilterActive = _state.IsMissingFilterActive;
            Root = Styled(new VisualElement { name = "workbench-authoring" }, "yl-authoring");
            Root.style.flexGrow = 1;
            Root.style.minHeight = 0;
            Root.RegisterCallback<GeometryChangedEvent>(OnResize);

            var sidebar = Styled(new VisualElement { name = "workbench-groups-pane" }, "yl-pane", "yl-authoring-sidebar");
            sidebar.style.minWidth = 180;
            var views = Styled(new VisualElement { name = "workbench-sidebar-views" }, "yl-sidebar-views");
            _allEntries = CreateQuickView("workbench-group-all", "全部条目", "DefaultAsset Icon",
                () => SelectGroup(null), out _allCount);
            _missingAssets = CreateQuickView("workbench-show-missing-assets", "丢失资产", "console.warnicon.sml",
                () => SelectMissingAssets(!_isMissingFilterActive), out _missingCount);
            _missingAssets.AddToClassList("yl-missing-filter");
            MarkSidebarFilter(_missingAssets);
            _missingAssets.SetEnabled(_settings);
            views.Add(_allEntries);
            views.Add(_missingAssets);
            sidebar.Add(views);

            var newGroup = Button("+ 新建", "yl-sidebar-action", () => BeginGroupLifecycle(ResourceGroupLifecycleEdits.Operation.Create));
            newGroup.name = "workbench-new-group";
            newGroup.SetEnabled(_settings);
            _clearLabel = Button("清除", "yl-sidebar-action", () => SelectLabel(null));
            _clearLabel.name = "workbench-label-reset";

            var groups = new SidebarSection("分组", "group", "workbench-group-section", newGroup);
            var labels = new SidebarSection("标签", "label", "workbench-label-filter", _clearLabel);
            _groupOptions = groups.Options;
            _labelOptions = labels.Options;
            _groupCount = groups.Count;
            _labelCount = labels.Count;
            _labelSectionToggle = labels.Toggle;
            sidebar.Add(CreateSidebarSections(groups, labels));

            var sidebarFooter = Styled(new VisualElement { name = "workbench-sidebar-footer" }, "yl-authoring-sidebar-footer");
            var newLabel = Button("新建标签", "yl-secondary", () => BeginEdit(ResourceEntryEditView.Operation.NewLabel, Array.Empty<string>()));
            newLabel.name = "workbench-new-label";
            newLabel.SetEnabled(_settings != null);
            sidebarFooter.Add(newLabel);
            _manageLabels = Button("管理标签…", "yl-secondary", OpenLabelManager);
            _manageLabels.name = "workbench-manage-labels";
            _manageLabels.tooltip = "在官方标签管理器中重命名、删除或整理标签。";
            RefreshEditorAvailability();
            sidebarFooter.Add(_manageLabels);
            sidebar.Add(sidebarFooter);

            var main = Styled(new VisualElement { name = "workbench-entries-pane" }, "yl-pane", "yl-authoring-main");
            main.style.minWidth = 252;
            var tools = Styled(new VisualElement { name = "workbench-entry-tools" }, "yl-entry-tools", "yl-entry-tools-compact");
            var searchSlot = Styled(new VisualElement { name = "workbench-search-slot" }, "yl-entry-search");
            tools.Add(searchSlot);
            var actions = Styled(new VisualElement(), "yl-entry-tools-actions");
            tools.Add(actions);
            _summary = Styled(new Label { name = "workbench-entry-count" }, "yl-muted", "yl-selected-summary");
            ResourceWorkbenchInteraction.ShowClippedText(_summary, _summary, tooltipIncludesFullText: true);
            actions.Add(_summary);
            actions.Add(Styled(new VisualElement(), "yl-entry-command-divider"));
            var commands = Styled(new VisualElement(), "yl-entry-actions");
            _add = Button("添加资产", "yl-primary", AddSelectedAssets);
            _add.name = "workbench-add-assets";
            _viewDetails = Button("查看详情", "yl-secondary", OpenDetails);
            _viewDetails.name = "workbench-view-details";
            _viewDetails.AddToClassList("yl-entry-details-button");
            _viewDetails.style.display = DisplayStyle.None;
            _createAtlas = Button("创建图集…", "yl-secondary", BeginCreateAtlas);
            _createAtlas.name = "workbench-create-atlas";
            _createAtlas.tooltip = "从 Sprite、Texture2D 或文件夹创建并登记 SpriteAtlas";
            _move = Button("移动到分组", "yl-secondary", () => BeginSelectedEdit(ResourceEntryEditView.Operation.Move));
            _move.name = "workbench-move-assets";
            _address = Button("编辑地址", "yl-secondary", EditSelectedAddresses);
            _address.name = "workbench-edit-addresses";
            _labels = Button("编辑标签", "yl-secondary", () => BeginSelectedEdit(ResourceEntryEditView.Operation.Labels));
            _labels.name = "workbench-edit-labels";
            _remove = Button("从分组移除", "yl-danger", () => BeginSelectedEdit(ResourceEntryEditView.Operation.Remove));
            _moreActions = Button("更多 ▾", "yl-secondary", OpenMoreActions);
            _moreActions.name = "workbench-more-actions";
            ResourceWorkbenchMenu.BindTrigger(_moreActions);
            _moreActions.AddToClassList("yl-overflow-button");
            commands.Add(_add);
            commands.Add(_viewDetails);
            commands.Add(_createAtlas);
            commands.Add(_address);
            commands.Add(_labels);
            commands.Add(_move);
            commands.Add(_moreActions);
            UpdateToolbarVisibility(0);
            actions.Add(commands);
            tools.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                float width = evt.newRect.width;
                UpdateToolbarVisibility(width);
                bool isCompact = width < SearchToolbarWidth;
                if (_isCompactToolbar != isCompact)
                {
                    _isCompactToolbar = isCompact;
                    tools.EnableInClassList("yl-entry-tools-compact", isCompact);
                    UpdateEntrySummary(_selection.Count);
                }
            });
            main.Add(tools);
            _filterChips = Styled(Toolbar(), "yl-entry-filter-chips");
            _filterChips.name = "workbench-filter-chips";
            main.Add(_filterChips);
            _entryFeedbackActions = Styled(Toolbar(), "yl-entry-feedback-actions");
            _entryFeedbackActions.style.display = DisplayStyle.None;
            main.Add(_entryFeedbackActions);

            _table = CreateTable();
            var tableViewport = _table.Q<ScrollView>().contentViewport;
            var updateColumns = tableViewport.schedule.Execute(() => UpdateTableColumns(tableViewport.layout.width));
            updateColumns.Pause();
            // Unity 2022 在本轮布局里仍会派发表头尺寸事件。完成这些事件后再切换可见列。
            tableViewport.RegisterCallback<GeometryChangedEvent>(_ => updateColumns.ExecuteLater(0));
            RegisterTableInteractions();
            var entries = new VisualElement { name = "workbench-entry-drop-zone" };
            entries.style.flexGrow = 1;
            entries.style.minHeight = 0;
            entries.Add(_table);
            _empty = Styled(new VisualElement { name = "workbench-entry-empty", focusable = true, tabIndex = -1 },
                "yl-card");
            entries.Add(_empty);
            RegisterProjectDropTarget(entries);
            main.Add(entries);

            _detailsPane = new VisualElement { name = "workbench-details-pane" };
            _detailsPane.style.minWidth = 260;
            _rightSplit = CreateSplit("workbench-right-split", 1, DetailsInitialWidth, main, _detailsPane);
            _rightSplit.style.minWidth = 252;
            _leftSplit = CreateSplit("workbench-left-split", 0, GroupsInitialWidth, sidebar, _rightSplit);
            Root.Add(_leftSplit);

            _detailsShade = Styled(new VisualElement { name = "workbench-details-shade" }, "yl-authoring-details-overlay",
                "yl-drawer-shade");
            Fill(_detailsShade);
            _detailsShade.AddManipulator(new Clickable(() => CloseDrawer(animate: true)));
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
            _closeDetails = Button("✕", "yl-secondary", () => CloseDrawer(animate: true));
            _closeDetails.name = "workbench-close-details";
            _closeDetails.tooltip = "收起详情";
            _closeDetails.AddToClassList("yl-detail-close");
            detailBar.Add(_closeDetails);
            _details.Add(detailBar);
            _detailContent = new ScrollView();
            _detailContent.contentContainer.AddToClassList("yl-detail-body");
            _detailContent.style.flexGrow = 1;
            _details.Add(_detailContent);
            _policyHost = new VisualElement();
            _policyHost.style.flexGrow = 1;
            _policyHost.style.minHeight = 0;
            _details.Add(_policyHost);
            _detailsPane.Add(_details);
            RegisterDetailInteractions();
            ResourceWorkbenchInteraction.BindCollection(_table);
            UpdateDrawer();
            Refresh(restoreState: true);
        }

        private sealed class SidebarSection
        {
            internal VisualElement Pane
            {
                get;
            }
            internal VisualElement Header
            {
                get;
            }
            internal VisualElement Options
            {
                get;
            }
            internal Button Toggle
            {
                get;
            }
            internal Label Count
            {
                get;
            }
            internal Label Arrow
            {
                get;
            }
            internal bool IsExpanded => Header.parent == Pane;

            internal SidebarSection(string caption, string id, string paneName, Button action)
            {
                Pane = Styled(new VisualElement { name = paneName }, "yl-sidebar-section");
                Header = Styled(new VisualElement { name = "workbench-" + id + "s-header" }, "yl-sidebar-section-header");
                Toggle = Styled(new Button { name = "workbench-toggle-" + id + "s" }, "yl-sidebar-section-toggle");
                Toggle.displayTooltipWhenElided = false;
                Arrow = Styled(LiteralLabel("▾"), "yl-sidebar-arrow");
                var title = Styled(LiteralLabel(caption), "yl-pane-title");
                Count = Styled(LiteralLabel(""), "yl-sidebar-section-count");
                Count.name = "workbench-" + id + "s-count";
                Toggle.Add(Arrow);
                Toggle.Add(title);
                Toggle.Add(Count);
                foreach (var child in Toggle.Children())
                {
                    child.pickingMode = PickingMode.Ignore;
                }
                Header.Add(Toggle);
                Header.Add(action);
                Pane.Add(Header);

                var scroll = Styled(new ScrollView(ScrollViewMode.Vertical)
                {
                    name = "workbench-" + id + "s"
                }, "yl-sidebar-scroll");
                Options = new VisualElement { name = "workbench-" + id + "-options" };
                scroll.Add(Options);
                Pane.Add(scroll);
            }
        }

        private static VisualElement CreateSidebarSections(SidebarSection groups, SidebarSection labels)
        {
            const string SplitName = "workbench-sidebar-split";
            var host = Styled(new VisualElement(), "yl-sidebar-sections");
            var split = Styled(new TwoPaneSplitView(0, GroupsInitialHeight, TwoPaneSplitViewOrientation.Vertical)
            {
                name = SplitName,
                viewDataKey = SplitName
            }, "yl-sidebar-split");
            BindSplitter(split);
            split.Add(groups.Pane);
            split.Add(labels.Pane);
            host.Add(split);
            groups.Toggle.clicked += () => ToggleSection(groups);
            labels.Toggle.clicked += () => ToggleSection(labels);
            return host;

            void ToggleSection(SidebarSection section)
            {
                bool expand = !section.IsExpanded;
                section.Arrow.EnableInClassList("yl-sidebar-arrow-closed", !expand);
                // 将折叠标题留在分割器外，内部高度继续由 Unity 的 viewData 管理。
                if (expand)
                {
                    section.Pane.Insert(0, section.Header);
                }
                else
                {
                    host.Insert(section == groups ? 0 : host.childCount, section.Header);
                }
                section.Toggle.Focus();

                bool hasExpandedSection = groups.IsExpanded || labels.IsExpanded;
                split.style.display = hasExpandedSection ? DisplayStyle.Flex : DisplayStyle.None;
                if (!hasExpandedSection)
                {
                    return;
                }

                split.UnCollapse();
                split.EnableInClassList("yl-sidebar-split-single", !groups.IsExpanded || !labels.IsExpanded);
                if (!groups.IsExpanded)
                {
                    split.CollapseChild(0);
                }
                else if (!labels.IsExpanded)
                {
                    split.CollapseChild(1);
                }
            }
        }

        private static Button CreateQuickView(string name, string caption, string iconName, Action click, out Label count)
        {
            var button = SidebarButton(caption, click);
            button.name = name;
            button.Insert(0, Styled(new Image
            {
                image = EditorGUIUtility.IconContent(iconName).image,
                pickingMode = PickingMode.Ignore
            }, "yl-sidebar-view-icon"));
            count = CreateSidebarCount(0);
            button.Add(count);
            return button;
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
            BindSplitter(split);
            split.Add(left);
            split.Add(right);
            return split;
        }

        private static void BindSplitter(TwoPaneSplitView split)
        {
            const string Dragging = "yl-split-dragging";
            var handle = split.Q(className: "unity-two-pane-split-view__dragline-anchor");
            handle.RegisterCallback<PointerCaptureEvent>(_ => handle.AddToClassList(Dragging));
            handle.RegisterCallback<PointerCaptureOutEvent>(_ => handle.RemoveFromClassList(Dragging));
            handle.RegisterCallback<PointerCancelEvent>(_ => handle.RemoveFromClassList(Dragging));
            handle.RegisterCallback<DetachFromPanelEvent>(_ => handle.RemoveFromClassList(Dragging));
        }

        private void UpdateToolbarVisibility(float width)
        {
            _createAtlas.style.display = width >= AtlasToolbarWidth ? DisplayStyle.Flex : DisplayStyle.None;
            _address.style.display = width >= AddressToolbarWidth ? DisplayStyle.Flex : DisplayStyle.None;
            _labels.style.display = width >= LabelToolbarWidth ? DisplayStyle.Flex : DisplayStyle.None;
            _move.style.display = width >= MoveToolbarWidth ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void UpdateTableColumns(float width)
        {
            if (!(width > 0))
            {
                return;
            }
            bool isCompact = width < CompactTableWidth;
            if (isCompact == _wideSecondaryColumns.HasValue)
            {
                return;
            }
            var type = _table.columns["type"];
            var labels = _table.columns["labels"];
            if (isCompact)
            {
                _wideSecondaryColumns = (type.visible, labels.visible);
                type.optional = false;
                labels.optional = false;
                type.visible = false;
                labels.visible = false;
            }
            else
            {
                var wide = _wideSecondaryColumns.Value;
                _wideSecondaryColumns = null;
                type.optional = true;
                labels.optional = true;
                type.visible = wide.Type;
                labels.visible = wide.Labels;
            }
        }

        private void OpenMoreActions()
        {
            var selected = SelectedRows();
            var editBlocked = EntryEditBlocked(selected);
            const string NoWritableGroup = "没有可写目标分组。";
            var menu = new ResourceWorkbenchMenu();
            AddAction(_createAtlas, BeginCreateAtlas,
                _createAtlas.enabledSelf ? null : CanAuthor ? NoWritableGroup : AuthoringBusy, requiresSelection: false);
            AddAction(_address, EditSelectedAddresses, editBlocked, "F2");
            menu.Add("简化地址",
                () => WithSelectedRows(selected, () => BeginSelectedEdit(ResourceEntryEditView.Operation.SimplifyAddress)),
                editBlocked);
            AddAction(_labels, () => BeginSelectedEdit(ResourceEntryEditView.Operation.Labels), editBlocked);
            AddAction(_move, () => BeginSelectedEdit(ResourceEntryEditView.Operation.Move),
                editBlocked ?? (_move.enabledSelf ? null : NoWritableGroup));
            menu.AddSeparator();
            AddAction(_remove, () => BeginSelectedEdit(ResourceEntryEditView.Operation.Remove),
                EntryEditBlocked(selected, requiresAsset: false), "Del", isDangerous: true);
            menu.Open(_moreActions);

            void AddAction(Button button, Action action, string disabledReason, string shortcut = null,
                bool isDangerous = false, bool requiresSelection = true)
            {
                if (!isDangerous && button.style.display != DisplayStyle.None)
                {
                    return;
                }
                menu.Add(button.text, requiresSelection ? () => WithSelectedRows(selected, action) : action,
                    disabledReason, shortcut, isDangerous: isDangerous);
            }
        }

        internal void SetSearchField(VisualElement field) => _searchField = field;

        internal void SetFilter(string value)
        {
            _state.Search = value ?? "";
            var filter = _state.Search.Trim();
            if (_filter == filter)
            {
                return;
            }

            _filter = filter;
            if (_isNarrow && _isDrawerOpen)
            {
                CloseDrawer();
            }
            RefreshRows();
        }

        internal void Refresh() => Refresh(restoreState: false);

        private void Refresh(bool restoreState)
        {
            _query = new ResourceWorkbenchQuery(_settings);
            _constantLookup = null;
            if (restoreState)
            {
                var byGuid = _query.Groups.Where(group => !string.IsNullOrEmpty(group.Guid))
                    .ToLookup(group => group.Guid, StringComparer.Ordinal);
                _activeGroup = byGuid[_state.GroupGuid].FirstOrDefault()?.Asset;
                if (!string.IsNullOrEmpty(_state.GroupGuid) && !_activeGroup)
                {
                    CloseDrawer();
                }
                foreach (var key in _state.Expanded)
                {
                    if (byGuid[key.Group].FirstOrDefault() is ResourceWorkbenchQuery.Group group)
                    {
                        _expanded.Add((group.Asset, key.Guid));
                    }
                }
                foreach (var key in _state.Selection)
                {
                    if (byGuid[key.Group].FirstOrDefault() is ResourceWorkbenchQuery.Group group)
                    {
                        _selection.Add((group.Asset, key.Guid, key.Source));
                    }
                }
            }
            if (!ReferenceEquals(_activeGroup, null) && !_query.Groups.Any(group => group.Asset == _activeGroup))
            {
                _activeGroup = null;
                _policyGroup = null;
                _policyView = null;
                CloseDrawer();
            }

            if (_label?.Label is string labelName && Array.IndexOf(_query.Labels, labelName) < 0)
            {
                _label = null;
            }

            ResourceGroupPolicyEdits.RefreshView(_policyView);

            _expanded.RemoveWhere(key => !_query.ContainsIdentity(key.Group, key.Guid, null));
            _selection.RemoveWhere(key => !_query.ContainsIdentity(key.Group, key.Guid, key.Source));
            foreach (var key in _state.AddressDrafts.Keys.Where(key => !_query.ContainsIdentity(key.Group, key.Guid, key.Source))
                .ToArray())
            {
                _state.AddressDrafts.Remove(key);
            }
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

        internal void FocusEntry(string groupGuid, string assetGuid, string sourceGuid = null)
        {
            var group = _query.Groups.FirstOrDefault(item => item.Guid == groupGuid)?.Asset;
            if (!group && !string.IsNullOrEmpty(groupGuid))
            {
                _showError("分组已变化，请重新校验。");
                return;
            }

            ResetNavigationFilters();
            SelectGroup(group);

            var index = _rows.FindIndex(row => row.AssetGuid == assetGuid && row.SourceGuid == sourceGuid);
            if (index < 0 && group)
            {
                if (!CanExpand(group))
                {
                    return;
                }

                var source = _query.FindInheritedSource(group, assetGuid, sourceGuid);
                if (source != null)
                {
                    _expanded.Add((group, source.AssetGuid));
                    RefreshRows();
                    index = _rows.FindIndex(row => row.AssetGuid == assetGuid && row.SourceGuid == source.AssetGuid);
                }
            }

            if (index < 0)
            {
                _showError("找不到此条目。请检查官方分组或重新校验。");
                return;
            }

            _table.SetSelection(index);
            ScrollToEntry(_rows[index].Identity);
            ShowItemDetails();
        }

        private void ScrollToEntry((AddressableAssetGroup Group, string Guid, string Source) identity)
        {
            _scrollToEntry?.Pause();
            _scrollToEntry = _table.schedule.Execute(() =>
            {
                int index = _rows.FindIndex(row => row.Identity == identity);
                if (index >= 0)
                {
                    _table.ScrollToItem(index);
                }
            });
        }

        public void Dispose()
        {
            CaptureState();
            _locateAfterLayout = null;
            Root.UnregisterCallback<GeometryChangedEvent>(OnResize);
            _table.UnregisterCallback<KeyDownEvent>(OnTableKeyDown, TrickleDown.TrickleDown);
            _table.selectionChanged -= OnSelection;
            _table.columnSortingChanged -= RefreshRows;
            _table.itemsChosen -= OnItemsChosen;
            ResetSingleEntryDetail();
            CloseEditor();
            DisposeDetailInteractions();
        }

        private void CaptureState()
        {
            _state.Label = _label;
            _state.GroupGuid = _query.Groups.FirstOrDefault(group => group.Asset == _activeGroup)?.Guid;
            _state.IsShowingGroupDetail = _isShowingGroupDetail;
            _state.IsMissingFilterActive = _isMissingFilterActive;
            _state.Expanded.Clear();
            foreach (var (group, guid) in _expanded)
            {
                var groupGuid = ResourceAddressablesAuthoring.ReadGroupIdentity(group).Guid;
                if (!string.IsNullOrEmpty(groupGuid))
                {
                    _state.Expanded.Add((groupGuid, guid));
                }
            }
            _state.Selection.Clear();
            foreach (var (group, guid, source) in _selection)
            {
                var groupGuid = ResourceAddressablesAuthoring.ReadGroupIdentity(group).Guid;
                if (!string.IsNullOrEmpty(groupGuid))
                {
                    _state.Selection.Add((groupGuid, guid, source));
                }
            }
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
                stretchable = true,
                makeCell = () =>
                {
                    var cell = Styled(new VisualElement { name = "workbench-cell-address" }, "yl-entry-cell");
                    cell.Add(Styled(new Image { pickingMode = PickingMode.Ignore }, "yl-entry-icon"));
                    var caption = Styled(LiteralLabel(""), "yl-entry-cell-text");
                    cell.Add(caption);
                    ResourceWorkbenchInteraction.ShowClippedText(cell, caption);
                    return cell;
                },
                bindCell = (cell, index) =>
                {
                    var row = _rows[index];
                    cell.userData = row;
                    var address = row.Address ?? "未设置";
                    cell.Q<Image>().image = GetAssetIcon(row);
                    cell.Q<Label>().text = row.IsInherited ? "↳ " + address :
                        row.Matches(_filter, _label, _isMissingFilterActive) ? address : "来源 · " + address;
                    var location = string.IsNullOrEmpty(row.Path) ? row.AssetGuid : row.Path;
                    cell.tooltip = address == location ? null : location;
                },
                unbindCell = (cell, _) =>
                {
                    cell.userData = null;
                    cell.Q<Image>().image = null;
                    cell.Q<Label>().text = "";
                    cell.tooltip = null;
                }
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
                    ResourceWorkbenchInteraction.ShowClippedText(cell, caption);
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
                args.selectedIds.Any() && args.selectedIds.All(id => EntryById(id) is { CanEdit: true, IsMissingAsset: false });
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
            private readonly IVisualElementScheduledItem _renderOnAttach;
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
            return icon ? icon : EditorGUIUtility.IconContent(row.Folder ? "Folder Icon" : "DefaultAsset Icon").image;
        }

        private void RefreshGroups()
        {
            _groupOptions.Clear();
            foreach (var group in _query.Groups)
            {
                AddGroupButton(group);
            }
            _groupCount.text = _query.Groups.Length.ToString();
            _allCount.text = _query.Groups.Sum(group => group.Asset.entries.Count).ToString();

            _labelOptions.Clear();
            _labelCount.text = _query.Labels.Length.ToString();
            if (_settings)
            {
                AddLabelFilter(ResourceWorkbenchQuery.LabelFilter.Unlabeled, _query.CountUnlabeledEntries());
                if (_query.Labels.Length != 0)
                {
                    _labelOptions.Add(Styled(new VisualElement { pickingMode = PickingMode.Ignore }, "yl-sidebar-label-divider"));
                }
            }
            foreach (var name in _query.Labels)
            {
                AddLabelFilter(new ResourceWorkbenchQuery.LabelFilter(name), _query.CountEntriesWithLabel(name));
            }
            UpdateLabelSelection();
        }

        private void AddLabelFilter(ResourceWorkbenchQuery.LabelFilter filter, int count)
        {
            var button = SidebarButton(filter.Caption, () => SelectLabel(_label.Equals(filter) ? null : filter));
            MarkSidebarFilter(button);
            button.userData = filter;
            if (filter.IsUnlabeled)
            {
                button.name = "workbench-label-unlabeled";
                button.AddToClassList("yl-unlabeled-filter");
                button.Insert(0, Styled(new VisualElement { pickingMode = PickingMode.Ignore }, "yl-label-indent"));
            }
            else
            {
                var icon = Styled(LiteralLabel("#"), "yl-label-symbol");
                icon.pickingMode = PickingMode.Ignore;
                button.Insert(0, icon);
            }
            button.Add(CreateSidebarCount(count));
            _labelOptions.Add(button);
        }

        private void SelectLabel(ResourceWorkbenchQuery.LabelFilter? filter)
        {
            _label = filter;
            UpdateLabelSelection();
            RefreshRows();
        }

        private void SelectMissingAssets(bool showMissingOnly)
        {
            _isMissingFilterActive = showMissingOnly;
            RefreshRows();
        }

        private void UpdateLabelSelection()
        {
            var focused = Root.focusController?.focusedElement as VisualElement;
            bool focusHeader = !_label.HasValue && IsInside(_clearLabel, focused);
            _clearLabel.style.display = _label.HasValue ? DisplayStyle.Flex : DisplayStyle.None;
            if (focusHeader)
            {
                _labelSectionToggle.Focus();
            }
            foreach (var button in _labelOptions.Children().OfType<Button>())
            {
                button.EnableInClassList("yl-group-button-active", _label.Equals(button.userData));
            }
        }

        private void OpenLabelManager()
        {
            if (!_settings)
            {
                return;
            }
            if (!CanAuthor)
            {
                RefreshEditorAvailability();
                _showError(AuthoringBusy);
                return;
            }
            EditorWindow.GetWindow<LabelWindow>(true).Intialize(_settings);
        }

        private static void MarkSidebarFilter(Button button)
        {
            button.AddToClassList("yl-choice-filter");
            var check = Styled(new Label("✓") { pickingMode = PickingMode.Ignore }, "yl-choice-check");
            var count = button.Q<Label>(className: "yl-group-count");
            button.Insert(count == null ? button.childCount : button.IndexOf(count), check);
        }

        private void AddGroupButton(ResourceWorkbenchQuery.Group group)
        {
            var asset = group.Asset;
            var button = SidebarButton(group.Name, () => SelectGroup(asset));
            button.name = "workbench-group-" + group.Guid;
            button.userData = asset;
            int count = asset.entries.Count;
            var badges = Styled(new VisualElement { pickingMode = PickingMode.Ignore }, "yl-group-badges");
            string status = group.Excluded ? "已排除" : group.CanEdit ? null : "只读";
            if (status != null)
            {
                var badge = Styled(LiteralLabel(status), "yl-group-status",
                    group.Excluded ? "yl-group-status-warning" : "yl-group-status-readonly");
                badge.pickingMode = PickingMode.Ignore;
                badges.Add(badge);
            }
            if (group.DefaultLabel is string defaultLabel)
            {
                var badge = Styled(LiteralLabel(defaultLabel), "yl-group-status", "yl-group-status-default");
                badge.name = "workbench-group-default-badge";
                badge.pickingMode = PickingMode.Ignore;
                badges.Add(badge);
            }
            badges.Add(CreateSidebarCount(count));
            button.Add(badges);
            if (group.Excluded)
            {
                button.tooltip = "内容构建和常量生成都会跳过此分组。";
            }
            button.EnableInClassList("yl-group-button-active", asset == _activeGroup);
            RegisterGroupMenu(button, group);
            if (group.CanEdit)
            {
                RegisterDropTarget(button, asset);
            }

            _groupOptions.Add(button);
        }

        private static Button SidebarButton(string caption, Action click)
        {
            var button = Button("", "yl-group-button", click);
            button.displayTooltipWhenElided = false;
            var label = Styled(LiteralLabel(caption), "yl-group-button-label");
            label.pickingMode = PickingMode.Ignore;
            button.Add(label);
            ResourceWorkbenchInteraction.ShowClippedText(button, label);
            return button;
        }

        private static Label CreateSidebarCount(int count)
        {
            var label = Styled(LiteralLabel(count.ToString()), "yl-group-count");
            label.pickingMode = PickingMode.Ignore;
            return label;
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
                _rows.Sort((left, right) => Compare(left, right, sort.column?.name ?? sort.columnName) *
                    (sort.direction == SortDirection.Descending ? -1 : 1));
            }

            var focused = Root.focusController?.focusedElement as VisualElement;
            bool hadTableFocus = IsInside(_table, focused);
            bool hadEmptyFocus = IsInside(_empty, focused);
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
            _missingCount.text = _query.CountMissingAssets(_activeGroup).ToString();
            RefreshEmpty();
            if (_rows.Count == 0 && (hadTableFocus || hadEmptyFocus))
            {
                (_empty.Q<Button>() as VisualElement ?? _empty).Focus();
            }
            else if (_rows.Count != 0 && (hadEmptyFocus ||
                (hadTableFocus && !IsInside(_table, Root.focusController?.focusedElement as VisualElement))))
            {
                GetTableFocusTarget().Focus();
            }
            RefreshFilterChips();
            RefreshDetails();
        }

        private static int Compare(ResourceWorkbenchQuery.Row left, ResourceWorkbenchQuery.Row right, string column)
        {
            string Field(ResourceWorkbenchQuery.Row row) => column switch
            {
                "type" => row.Type,
                "group" => row.Group.Name,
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
                    AddEmptyContent(_empty, "Search Icon", "当前范围没有丢失资产", "可清除筛选查看其他条目。");
                }
                else
                {
                    AddEmptyContent(_empty, "Search Icon", "未找到匹配条目", "试试其他地址、路径、标签或 GUID。");
                }
                _empty.Add(Button("清除全部筛选", "yl-secondary", ClearAllFilters));
            }
            else if (_activeGroup)
            {
                bool canEdit = _query.Groups.Any(group => group.Asset == _activeGroup && group.CanEdit);
                AddEmptyContent(_empty, "Folder Icon", "分组中还没有资源",
                    canEdit ? "将资产拖到这里，或打开添加资产对话框。" : "此分组不可写入。");
                if (canEdit)
                {
                    AddEmptyAction();
                }
            }
            else
            {
                AddEmptyContent(_empty, "Folder Icon", "还没有资源条目",
                    "将资产拖到这里，或打开添加资产对话框。");
                AddEmptyAction();
            }
        }

        private void AddEmptyAction()
        {
            var add = Button("添加资产", "yl-primary", AddSelectedAssets);
            add.name = "workbench-empty-add-assets";
            add.SetEnabled(CanAuthor && _query.Groups.Any(group => group.CanEdit));
            _empty.Add(add);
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

        private void RefreshFilterChips()
        {
            _filterChips.Clear();
            _filterChips.style.display = HasActiveFilters ? DisplayStyle.Flex : DisplayStyle.None;
            if (!HasActiveFilters)
            {
                return;
            }

            var group = _query.Groups.FirstOrDefault(item => item.Asset == _activeGroup);
            if (group != null)
            {
                var chip = Button("分组：" + group.Name + " ×", "yl-entry-filter-chip", () => SelectGroup(null));
                chip.name = "workbench-group-filter-chip";
                _filterChips.Add(chip);
            }
            if (_filter.Length != 0)
            {
                var search = Button("搜索：" + _filter + " ×", "yl-entry-filter-chip", ClearSearchText);
                search.name = "workbench-search-filter-chip";
                _filterChips.Add(search);
            }
            if (_label is ResourceWorkbenchQuery.LabelFilter label)
            {
                var chip = Button(label.Caption + " ×", "yl-entry-filter-chip", () => SelectLabel(null));
                chip.name = "workbench-label-filter-chip";
                _filterChips.Add(chip);
            }
            if (_isMissingFilterActive)
            {
                var chip = Button("丢失资产 ×", "yl-entry-filter-chip", () => SelectMissingAssets(false));
                chip.name = "workbench-missing-filter-chip";
                _filterChips.Add(chip);
            }
            var reset = Button("清除全部筛选", "yl-secondary", ClearAllFilters);
            reset.name = "workbench-clear-filters";
            _filterChips.Add(reset);
        }

        private bool HasActiveFilters => _filter.Length != 0 || _label.HasValue || _isMissingFilterActive;

        private void ClearSearchText()
        {
            SetFilter("");
            SearchResetRequested?.Invoke();
        }

        private void ClearAllFilters()
        {
            ResetNavigationFilters();
            SelectGroup(null);
        }

        private void ResetNavigationFilters()
        {
            _filter = "";
            _state.Search = "";
            _label = null;
            _isMissingFilterActive = false;
            UpdateLabelSelection();
            SearchResetRequested?.Invoke();
        }

        private void SelectGroup(AddressableAssetGroup group)
        {
            var hasChanged = _activeGroup != group;
            if (_isNarrow && hasChanged)
            {
                CloseDrawer();
            }
            _activeGroup = group;
            _selection.Clear();
            _isShowingGroupDetail = true;
            if (_policyGroup != group)
            {
                _policyGroup = null;
                _policyView = null;
                _policyHost.Clear();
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
            if (_isRestoringSelection)
            {
                return;
            }
            _selection.Clear();
            _selection.UnionWith(items.OfType<ResourceWorkbenchQuery.Row>().Select(row => row.Identity));
            if (_selection.Count != 0)
            {
                foreach (var key in _state.AddressDrafts.Keys.Where(key => !_selection.Contains(key)).ToArray())
                {
                    _state.AddressDrafts.Remove(key);
                }
            }
            _isShowingGroupDetail = false;
            RefreshDetails();
        }

        private void OpenDetails()
        {
            if (SelectedRows().Length != 0)
            {
                ShowItemDetails(_viewDetails);
            }
            else if (_activeGroup)
            {
                ShowGroupDetails(_activeGroup, _viewDetails);
            }
        }

        private void ShowGroupDetails(AddressableAssetGroup group, VisualElement trigger = null)
        {
            if (_activeGroup != group)
            {
                FocusGroup(group);
            }
            _isShowingGroupDetail = true;
            RefreshDetails();
            OpenDrawer(trigger);
        }

        private void OnItemsChosen(IEnumerable<object> items)
        {
            var row = items.OfType<ResourceWorkbenchQuery.Row>().FirstOrDefault();
            if (row == null)
            {
                return;
            }

            if (row.IsContainer && !row.IsInherited)
            {
                ToggleFolder(row);
            }
            else if (!_isNarrow)
            {
                PingAsset(row.Path);
            }

            ShowItemDetails(GetTableFocusTarget());
        }

        private ResourceWorkbenchQuery.Row[] SelectedRows() => _table.selectedItems.OfType<ResourceWorkbenchQuery.Row>().ToArray();

        private void RefreshDetails()
        {
            var selected = SelectedRows();
            var canEdit = selected.Length > 0 && selected.All(row => row.CanEdit) && CanAuthor;
            var canEditAssets = canEdit && selected.All(row => !row.IsMissingAsset);
            var group = _query.Groups.FirstOrDefault(item => item.Asset == _activeGroup);
            var canAddEntries = _query.Groups.Any(item => item.CanEdit) && CanAuthor;
            _add.SetEnabled(canAddEntries);
            _createAtlas.SetEnabled(canAddEntries);
            _move.SetEnabled(canEditAssets && _query.Groups.Any(item => item.CanEdit));
            _address.SetEnabled(canEditAssets);
            _labels.SetEnabled(canEditAssets);
            _remove.SetEnabled(canEdit);
            _viewDetails.SetEnabled(group != null || selected.Length != 0);
            _viewDetails.text = selected.Length != 0 || group == null ? "查看详情" : "分组设置";
            UpdateEntrySummary(selected.Length);

            if (group != null && (_isShowingGroupDetail || selected.Length == 0))
            {
                ResetSingleEntryDetail();
                if (_policyGroup != group.Asset || _policyView == null)
                {
                    _policyGroup = group.Asset;
                    _policyView = ResourceGroupPolicyEdits.CreateView(group.Asset, OnGroupPolicyApplied,
                        () => BeginGroupLifecycle(ResourceGroupLifecycleEdits.Operation.SetDefault, group.Asset),
                        () => BeginGroupLifecycle(ResourceGroupLifecycleEdits.Operation.Delete, group.Asset),
                        _state.Policy, _settings,
                        renameGroup: () => BeginGroupLifecycle(ResourceGroupLifecycleEdits.Operation.Rename, group.Asset));
                }

                _detailContent.style.display = DisplayStyle.None;
                _policyHost.style.display = DisplayStyle.Flex;
                if (_policyView.parent != _policyHost)
                {
                    _policyHost.Clear();
                    _policyHost.Add(_policyView);
                }
                return;
            }

            _policyHost.style.display = DisplayStyle.None;
            _detailContent.style.display = DisplayStyle.Flex;

            if (selected.Length == 1)
            {
                RefreshSingleEntryDetail(selected[0], canEdit, canEditAssets);
                return;
            }

            ResetSingleEntryDetail();
            _detailContent.Clear();
            var card = Styled(new VisualElement(), "yl-card");
            _detailContent.Add(card);
            if (selected.Length == 0)
            {
                AddEmptyContent(card, "DefaultAsset Icon", "选择分组或资源条目", "可以从左侧选择分组，或在列表里查看单个资源。");
                return;
            }

            card.Add(Styled(LiteralLabel($"已选择 {selected.Length} 项"), "yl-card-title"));
            if (!canEdit)
            {
                card.Add(Styled(LiteralLabel("选择范围包含只读条目，编辑前请调整选中范围。"), "yl-empty-copy"));
            }
            card.Add(EntryEditActions(canEditAssets));
        }

        private VisualElement EntryEditActions(bool canEdit)
        {
            var actions = Styled(Toolbar(), "yl-detail-actions");
            actions.name = "workbench-detail-actions";
            var address = Button("编辑地址", "yl-secondary", () => BeginSelectedEdit(ResourceEntryEditView.Operation.Address));
            var labels = Button("编辑标签", "yl-secondary", () => BeginSelectedEdit(ResourceEntryEditView.Operation.Labels));
            address.SetEnabled(canEdit);
            labels.SetEnabled(canEdit);
            actions.Add(address);
            actions.Add(labels);
            return actions;
        }

        private VisualElement GetTableFocusTarget() => _table.Q<ScrollView>()?.contentContainer ?? _table;

        private void UpdateEntrySummary(int selectedCount)
        {
            string count = HasActiveFilters
                ? $"筛选命中 {_rows.Count(row => row.IsInherited || row.Matches(_filter, _label, _isMissingFilterActive))} 项"
                : $"共 {_rows.Count} 项";
            string selected = $"已选 {selectedCount} 项";
            string full = selectedCount == 0 ? count : $"{count} · {selected}";
            bool isShortSummary = _isCompactToolbar && selectedCount != 0;
            _summary.text = isShortSummary ? selected : full;
            _summary.tooltip = isShortSummary ? full : null;
        }

        internal void FocusLocatedSelection(string groupControl = null)
        {
            if (!(Root.layout.width > 0))
            {
                // 跨页定位时，首次布局才决定详情是否需要移入抽屉。
                _locateAfterLayout = () => FocusLocatedSelection(groupControl);
                return;
            }
            if (_table.selectedIndex >= 0)
            {
                var table = GetTableFocusTarget();
                if (_isNarrow)
                {
                    ShowItemDetails(table);
                    _focusBeforeDrawer = table;
                    FocusDrawerIfNeeded();
                }
                else
                {
                    table.Focus();
                }
            }
            else if (_activeGroup)
            {
                ShowGroupDetails(_activeGroup, _viewDetails);
                FocusLocatedGroupControl(groupControl);
            }
            else
            {
                _allEntries.Focus();
            }
        }

        private void FocusLocatedGroupControl(string control)
        {
            if (_isNarrow && string.IsNullOrEmpty(control))
            {
                return;
            }

            var view = _policyView;
            var previous = Root.focusController?.focusedElement;
            view.schedule.Execute(() =>
            {
                var focused = Root.focusController?.focusedElement;
                if (_policyView != view || !_isShowingGroupDetail || _isDetailsWindowUnfocused ||
                    (_isNarrow && !_isDrawerOpen) || (focused != previous && focused != null && focused != _closeDetails))
                {
                    return;
                }

                var target = string.IsNullOrEmpty(control) ? null : view.Q(control);
                if (!CanReturnFocus(target))
                {
                    target = view.Q("group-policy-title");
                }
                target.GetFirstAncestorOfType<ScrollView>()?.ScrollTo(target);
                target.Focus();
            });
        }

        private static void AddMetadata(VisualElement metadata, string label, VisualElement value)
        {
            var row = Styled(new VisualElement(), "yl-metadata-row");
            var key = Styled(LiteralLabel(label), "yl-metadata-key");
            row.Add(key);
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
            var width = evt.newRect.width;
            if (!(width > 0))
            {
                return;
            }

            var isNarrow = width < NarrowWidth;
            if (_isNarrow == isNarrow)
            {
                FinishLocatedLayout();
                return;
            }

            bool focusDetailsButton = isNarrow &&
                IsInside(_details, Root.focusController?.focusedElement as VisualElement);
            _isNarrow = isNarrow;
            if (isNarrow)
            {
                _rightSplit.CollapseChild(1);
                _drawer.Add(_details);
            }
            else
            {
                CloseDrawer();
                _detailsPane.Add(_details);
                _rightSplit.UnCollapse();
            }
            UpdateDrawer();
            if (focusDetailsButton && _viewDetails.enabledInHierarchy)
            {
                _viewDetails.Focus();
            }
            FinishLocatedLayout();
        }

        private void FinishLocatedLayout()
        {
            var locate = _locateAfterLayout;
            _locateAfterLayout = null;
            locate?.Invoke();
        }

        private void ShowItemDetails(VisualElement trigger = null)
        {
            _isShowingGroupDetail = false;
            RefreshDetails();
            OpenDrawer(trigger);
        }

        private void BeginSelectedEdit(ResourceEntryEditView.Operation operation)
        {
            var selected = SelectedRows();
            if (selected.Length != 0 && selected.All(row => row.CanEdit))
            {
                BeginEdit(operation, selected.Select(row => row.AssetGuid));
            }
        }

        private void AddSelectedAssets() => BeginAddProjectAssets(Selection.objects);

        internal void BeginAddProjectAssets(Object[] assets) =>
            BeginEdit(ResourceEntryEditView.Operation.Add, target: ResolveAddTarget(), sources: assets);

        private AddressableAssetGroup ResolveAddTarget()
        {
            var target = _activeGroup;
            if (!target)
            {
                var (defaultGroup, isFallback) = ResourceGroupLifecycleEdits.GetDefault(_settings);
                if (isFallback)
                {
                    return null;
                }
                target = defaultGroup;
            }
            return _query.Groups.Any(group => group.Asset == target && group.CanEdit) && CanWriteGroup(target)
                ? target : null;
        }

        private bool CanWriteGroup(AddressableAssetGroup group) =>
            group && _settings && _settings.groups.Contains(group) && _query.CanExpand(group) &&
            !group.ReadOnly && (group.hideFlags & HideFlags.NotEditable) == 0 &&
            (!EditorUtility.IsPersistent(group) || AssetDatabase.IsOpenForEdit(group));

        private void BeginEdit(ResourceEntryEditView.Operation operation, IEnumerable<string> guids = null,
            AddressableAssetGroup target = null, IEnumerable<Object> sources = null, IReadOnlyList<string> skipped = null)
        {
            if (!CanAuthor)
            {
                _showError(AuthoringBusy);
                return;
            }

            try
            {
                var targets = _query.Groups.Where(group => group.CanEdit && CanWriteGroup(group.Asset)).ToArray();
                var dialog = ResourceEntryEditView.Create(_settings, operation, guids, targets, _query.Labels, target,
                    sources, (changedGuids, destination) => CompleteEntryEdit(operation, changedGuids, destination),
                    CloseEditor, skipped);
                ShowEditor(dialog, focusDialog: operation == ResourceEntryEditView.Operation.SimplifyAddress);
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException)
            {
                _showError(error.Message);
            }
        }

        private void OnGroupPolicyApplied()
        {
            _constantLookup = null;
            _changed(false);
        }

        private void BeginGroupLifecycle(ResourceGroupLifecycleEdits.Operation operation, AddressableAssetGroup group = null)
        {
            if (!_settings)
            {
                return;
            }

            ShowEditor(ResourceGroupLifecycleView.Create(_settings, group, operation, result =>
            {
                CloseEditor();
                Refresh();
                if (operation is ResourceGroupLifecycleEdits.Operation.Create or ResourceGroupLifecycleEdits.Operation.Delete)
                {
                    FocusGroup(result);
                }
                _changed(true);

                var message = operation switch
                {
                    ResourceGroupLifecycleEdits.Operation.Create => "已创建标准分组。",
                    ResourceGroupLifecycleEdits.Operation.Delete => "已删除分组并取消其 Addressables 登记。项目中的原始资源文件已保留。",
                    ResourceGroupLifecycleEdits.Operation.Rename => "已重命名分组。",
                    _ => "已切换默认分组并保存资源设置。"
                };
                if (operation != ResourceGroupLifecycleEdits.Operation.SetDefault && ResourceGroupLifecycleEdits.HasOpenGroupsWindow)
                {
                    message += " 若官方 Groups 窗口仍显示原有分组结构，请重新打开。";
                }
                _showStatus?.Invoke(message);
            }, CloseEditor));
        }

        private void BeginCreateAtlas()
        {
            if (!_settings || !CanAuthor)
            {
                return;
            }

            ShowEditor(ResourceAtlasCreateView.Create(_settings, _activeGroup, (group, guid) =>
            {
                CloseEditor();
                Refresh();
                FocusEntry(ResourceAddressablesAuthoring.ReadGroupIdentity(group).Guid, guid);
                _changed(true);
                _showStatus?.Invoke("图集已创建并登记。撤销可取消条目登记，已创建的 .spriteatlasv2 文件会保留。");
            }, CloseEditor));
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

        private static bool CanAuthor => !EditorApplication.isPlayingOrWillChangePlaymode &&
            !EditorApplication.isCompiling && !EditorApplication.isUpdating && !BuildPipeline.isBuildingPlayer;

        internal static T Styled<T>(T element, params string[] classes) where T : VisualElement
        {
            foreach (var cssClass in classes)
            {
                element.AddToClassList(cssClass);
            }
            return element;
        }

        internal static Button Button(string caption, string cssClass, Action action) =>
            Styled(new Button(action) { text = caption, enableRichText = false }, cssClass);

        internal static Label LiteralLabel(string text) => new(text) { enableRichText = false };

        internal static Label Wrapped(string text)
        {
            var label = LiteralLabel(text);
            label.style.whiteSpace = WhiteSpace.Normal;
            return label;
        }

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
