using System;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.GUI;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine.UIElements;
using static YLFramework.Editor.Resource.ResourceWorkbenchFocus;

namespace YLFramework.Editor.Resource
{
    internal sealed partial class ResourceWorkbenchAuthoringView
    {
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
            if (group.IsExcludedFromBuild || !group.CanEdit)
            {
                var status = group.IsExcludedFromBuild ? "已排除" : "只读";
                var badge = Styled(LiteralLabel(status), "yl-group-status",
                    group.IsExcludedFromBuild ? "yl-group-status-warning" : "yl-group-status-readonly");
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
            if (group.IsExcludedFromBuild)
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
    }
}
