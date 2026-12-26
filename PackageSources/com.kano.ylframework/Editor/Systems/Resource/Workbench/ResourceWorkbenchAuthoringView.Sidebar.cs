using System;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.GUI;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static YLFramework.Editor.Resource.ResourceWorkbenchFocus;

namespace YLFramework.Editor.Resource
{
    internal sealed partial class ResourceWorkbenchAuthoringView
    {
        private readonly ToolbarSearchField _groupSearch = new() { name = "workbench-group-search", tooltip = "搜索分组" };
        private readonly Button _noGroups = new() { name = "workbench-groups-empty", text = "无匹配分组 · 清空搜索" };
        private Action _expandGroups;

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

        private VisualElement CreateSidebarSections(SidebarSection groups, SidebarSection labels)
        {
            const string SplitName = "workbench-sidebar-split";
            var host = Styled(new VisualElement(), "yl-sidebar-sections");
            // 首次按组数给出两到九行空间，用户调整后仍由分栏自身的 viewData 恢复。
            int visibleGroups = Mathf.Clamp(_settings ? _settings.groups.Count : 0, 2, 9);
            float initialHeight = 37 + visibleGroups * 31;
            var split = Styled(new TwoPaneSplitView(0, initialHeight, TwoPaneSplitViewOrientation.Vertical)
            {
                name = SplitName,
                viewDataKey = SplitName
            }, "yl-sidebar-split");
            BindSplitter(split);
            split.Add(groups.Pane);
            split.Add(labels.Pane);
            host.Add(split);

            // 原生分隔器在窗口变矮时会压缩固定区，但放大时沿用压缩后的高度。
            // 只在当前视图保留压缩前的值，用户重新拖动和切页保存仍交给分隔器。
            var handle = split.Q(className: "unity-two-pane-split-view__dragline-anchor");
            float heightBeforeClamp = 0;
            handle.RegisterCallback<PointerCaptureOutEvent>(_ => heightBeforeClamp = 0);
            split.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                if (!groups.IsExpanded || !labels.IsExpanded || evt.newRect.height <= 0)
                {
                    return;
                }
                float height = groups.Pane.layout.height;
                if (heightBeforeClamp == 0 && height + labels.Pane.resolvedStyle.minHeight.value > evt.newRect.height)
                {
                    heightBeforeClamp = height;
                }
                if (heightBeforeClamp > 0 && evt.newRect.height > evt.oldRect.height)
                {
                    // 等本次原生布局结束再对齐拖杆，避免它仍按上一帧的分组高度定位。
                    split.schedule.Execute(RestoreGroupHeight);
                }
            });

            groups.Toggle.clicked += () => ToggleSection(groups);
            labels.Toggle.clicked += () => ToggleSection(labels);
            _expandGroups = () =>
            {
                if (!groups.IsExpanded)
                {
                    ToggleSection(groups, focusToggle: false);
                }
            };
            AddGroupSearch(groups);
            return host;

            void RestoreGroupHeight()
            {
                if (heightBeforeClamp == 0 || !groups.IsExpanded || !labels.IsExpanded)
                {
                    return;
                }
                float available = split.layout.height - labels.Pane.resolvedStyle.minHeight.value;
                float height = Mathf.Min(heightBeforeClamp, available);
                if (height >= heightBeforeClamp)
                {
                    heightBeforeClamp = 0;
                }
                if (height > groups.Pane.layout.height)
                {
                    groups.Pane.style.height = height;
                    handle.style.top = height;
                }
            }

            void ToggleSection(SidebarSection section, bool focusToggle = true)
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
                if (focusToggle)
                {
                    section.Toggle.Focus();
                    // 标题换父级会中断原生过渡。挂回面板后再让指针操作从上一朝向起步。
                    ResourceWorkbenchInteraction.Enter(section.Arrow, "yl-arrow-enter");
                }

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

        private void AddGroupSearch(SidebarSection groups)
        {
            var toggle = Button("", "yl-sidebar-action", null);
            toggle.name = "workbench-toggle-group-search";
            toggle.tooltip = "搜索分组";
            toggle.SetEnabled(_settings);
            toggle.Add(new Image
            {
                image = EditorGUIUtility.IconContent("Search Icon").image,
                pickingMode = PickingMode.Ignore
            });
            groups.Header.Insert(1, toggle);
            var header = Styled(new VisualElement(), "yl-group-search");
            header.style.display = DisplayStyle.None;
            header.Add(_groupSearch);
            ResourceWorkbenchInteraction.BindSearchFocus(_groupSearch);
            groups.Header.Insert(1, header);
            _noGroups.AddToClassList("yl-clear-group-search");
            _noGroups.clicked += () =>
            {
                _groupSearch.value = "";
                _groupSearch.Q<TextField>().Focus();
            };
            _groupOptions.parent.Add(_noGroups);
            toggle.clicked += () => ShowSearch(!groups.IsExpanded || header.style.display.value == DisplayStyle.None);
            groups.Toggle.clicked += () =>
            {
                if (!groups.IsExpanded)
                {
                    ShowSearch(false);
                }
            };
            _groupSearch.RegisterValueChangedCallback(_ =>
            {
                FilterGroups();
                _groupOptions.GetFirstAncestorOfType<ScrollView>().scrollOffset = Vector2.zero;
                if (!HasActiveFilters)
                {
                    RefreshFilterChips();
                }
            });
            _groupSearch.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Escape && !IsComposingText())
                {
                    evt.StopImmediatePropagation();
                    ShowSearch(false);
                }
            }, TrickleDown.TrickleDown);

            void ShowSearch(bool show)
            {
                header.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
                groups.Header.EnableInClassList("yl-sidebar-searching", show);
                toggle.EnableInClassList("yl-searching", show);
                toggle.tooltip = show ? "收起分组搜索" : "搜索分组";
                if (show)
                {
                    _expandGroups();
                    _groupSearch.schedule.Execute(() => _groupSearch.Q<TextField>().Focus());
                }
                else
                {
                    _groupSearch.value = "";
                    if (groups.IsExpanded)
                    {
                        toggle.Focus();
                        RevealActiveGroup();
                    }
                }
            }
        }

        private Button ActiveGroupButton => _groupOptions.Children().OfType<Button>()
            .FirstOrDefault(button => button.userData as AddressableAssetGroup == _activeGroup);

        private void FilterGroups()
        {
            string query = _groupSearch.value?.Trim() ?? "";
            bool hasMatch = false;
            for (int i = 0; i < _query.Groups.Length; i++)
            {
                bool matches = _query.Groups[i].Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                _groupOptions[i].style.display = matches ? DisplayStyle.Flex : DisplayStyle.None;
                hasMatch |= matches;
            }
            _noGroups.style.display = !hasMatch && query.Length != 0 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void RevealActiveGroup()
        {
            if (!_activeGroup)
            {
                return;
            }
            _expandGroups();
            if (ActiveGroupButton?.style.display.value == DisplayStyle.None)
            {
                _groupSearch.value = "";
            }
            // 首次打开先布局分栏，再由 ScrollView 计算可滚范围。两个阶段之间按钮可能被重建。
            _groupOptions.schedule.Execute(() =>
            {
                _groupOptions.schedule.Execute(() =>
                {
                    var target = ActiveGroupButton;
                    target?.GetFirstAncestorOfType<ScrollView>()?.ScrollTo(target);
                });
            });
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
            FilterGroups();
            SetSidebarCount(_allCount, _query.Groups.Sum(group => group.Asset.entries.Count));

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
            if (group.IsExcludedFromBuild || !IsWritableTarget(group))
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
            var label = Styled(LiteralLabel(""), "yl-group-count");
            label.pickingMode = PickingMode.Ignore;
            SetSidebarCount(label, count);
            return label;
        }

        private static void SetSidebarCount(Label label, int count)
        {
            label.text = count.ToString();
            label.EnableInClassList("yl-count-zero", count == 0);
        }

        private void RefreshFilterChips()
        {
            _filterChips.Clear();
            // 窄窗的分组可能滚出左栏或被折叠。范围随选择保持稳定，避免滚动时反复挤压表格。
            bool showScope = HasActiveFilters || (_activeGroup &&
                (_isNarrow || ActiveGroupButton?.style.display.value == DisplayStyle.None));
            _filterChips.style.display = showScope ? DisplayStyle.Flex : DisplayStyle.None;
            if (!showScope)
            {
                return;
            }

            var group = _query.Groups.FirstOrDefault(item => item.Asset == _activeGroup);
            if (group != null)
            {
                var chip = AddChip("group", "分组：" + group.Name, () => SelectGroup(null));
                chip.tooltip = group.Name + "\n返回全部条目，保留其他筛选";
            }
            if (!HasActiveFilters)
            {
                return;
            }
            if (_filter.Length != 0)
            {
                AddChip("search", "搜索：" + _filter, ClearSearchText);
            }
            if (_label is ResourceWorkbenchQuery.LabelFilter label)
            {
                var caption = label.IsUnlabeled ? label.Caption : "#" + label.Caption;
                AddChip("label", caption, () => SelectLabel(null));
            }
            if (_isMissingFilterActive)
            {
                AddChip("missing", "丢失资产", () => SelectMissingAssets(false));
            }
            var reset = Button("清除全部筛选", "yl-secondary", ClearAllFilters);
            reset.name = "workbench-clear-filters";
            var actions = _settings && _rows.Count == 0 ? _empty : _filterChips;
            actions.Add(reset);

            Button AddChip(string id, string caption, Action clear)
            {
                var chip = Button("", "yl-entry-filter-chip", clear);
                chip.name = $"workbench-{id}-filter-chip";
                var title = Styled(LiteralLabel(caption), "yl-filter-title");
                title.pickingMode = PickingMode.Ignore;
                chip.Add(title);
                chip.Add(Styled(new Label("×") { pickingMode = PickingMode.Ignore }, "yl-filter-remove"));
                ResourceWorkbenchInteraction.ShowClippedText(chip, title, tooltipIncludesFullText: true);
                _filterChips.Add(chip);
                return chip;
            }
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
