using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine.UIElements;
using static YLFramework.Editor.Resource.ResourceWorkbenchFocus;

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
            ResourceWorkbenchInteraction.BindColumnLayout(_table.Q<ScrollView>().contentViewport, UpdateTableColumns);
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
                // 切页重建后行对象已换新。先用分组 GUID 找回资产，再按来源和资产 GUID 恢复展开与选择。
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
            if (_editor?.Q("workbench-edit-preview")?.userData is ResourceEntryEditView edit)
            {
                edit.RefreshTargetSummary();
            }

            _expanded.RemoveWhere(key => !_query.ContainsIdentity(key.Group, key.Guid, null));
            _selection.RemoveWhere(key => !_query.ContainsIdentity(key.Group, key.Guid, key.Source));
            // 被筛选隐藏的行仍有登记，可以保留草稿。已移除或改换来源的登记不能沿用旧地址草稿。
            foreach (var key in _state.AddressDrafts.Keys.Where(key => !_query.ContainsIdentity(key.Group, key.Guid, key.Source))
                .ToArray())
            {
                _state.AddressDrafts.Remove(key);
            }
            RefreshGroups();
            RefreshRows();
            if (restoreState)
            {
                RevealActiveGroup();
            }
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
            RevealActiveGroup();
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
            RevealActiveGroup();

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
                // 调度期间列表可能被重新筛选或排序，滚动时再按身份查位置。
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

        internal static void Fill(VisualElement element)
        {
            element.style.position = Position.Absolute;
            element.style.top = 0;
            element.style.bottom = 0;
            element.style.left = 0;
            element.style.right = 0;
        }
    }
}
