using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;
using static YLFramework.Editor.Resource.ResourceWorkbenchFocus;

namespace YLFramework.Editor.Resource
{
    internal sealed partial class ResourceWorkbenchAuthoringView
    {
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
                PingAsset(row);
            }

            ShowItemDetails(GetTableFocusTarget());
        }

        private ResourceWorkbenchQuery.Row[] SelectedRows() => _table.selectedItems.OfType<ResourceWorkbenchQuery.Row>().ToArray();

        private void RefreshDetails()
        {
            var selected = SelectedRows();
            bool canEdit = EntryEditBlocked(selected, requiresAsset: false) == null;
            // 原资产已丢失时仍能移除登记，但不允许对它改地址、改标签或移动分组。
            var canEditAssets = canEdit && selected.All(row => !row.IsMissingAsset);
            var group = _query.Groups.FirstOrDefault(item => item.Asset == _activeGroup);
            bool canAddEntries = CanAuthor && _query.Groups.Any(IsWritableTarget);
            bool canMove = canEditAssets && canAddEntries;
            _add.SetEnabled(canAddEntries);
            _createAtlas.SetEnabled(canAddEntries);
            _move.SetEnabled(canMove);
            _address.SetEnabled(canEditAssets);
            _labels.SetEnabled(canEditAssets);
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
                RefreshSingleEntryDetail(selected[0], canEdit, canEditAssets, canMove);
                return;
            }

            ResetSingleEntryDetail();
            _detailContent.Clear();
            var card = Styled(new VisualElement(), "yl-card");
            _detailContent.Add(card);
            if (selected.Length == 0)
            {
                AddEmptyContent(card, "DefaultAsset Icon", "选择分组或资源条目");
                return;
            }

            card.Add(Styled(LiteralLabel($"已选择 {selected.Length} 项"), "yl-card-title"));
            if (!canEditAssets)
            {
                card.Add(Styled(Wrapped(EntryEditBlocked(selected)), "yl-empty-copy"));
            }
            var edit = Styled(Toolbar(), "yl-detail-actions");
            edit.name = "workbench-detail-edit";
            edit.Add(Button("编辑地址", "yl-secondary", () => BeginSelectedEdit(ResourceEntryEditView.Operation.Address)));
            edit.Add(Button("编辑标签", "yl-secondary", () => BeginSelectedEdit(ResourceEntryEditView.Operation.Labels)));
            edit.SetEnabled(canEditAssets);
            card.Add(edit);

            var actions = CreateDetailActions();
            AddOwnershipActions(actions, canEdit, canMove);
            card.Add(actions);
        }

        private static VisualElement CreateDetailActions()
        {
            var actions = Styled(Toolbar(), "yl-detail-actions", "yl-detail-ownership");
            actions.name = "workbench-detail-actions";
            return actions;
        }

        private void AddOwnershipActions(VisualElement actions, bool canRemove, bool canMove)
        {
            var move = Button("移动到分组", "yl-secondary", () => BeginSelectedEdit(ResourceEntryEditView.Operation.Move));
            move.name = "workbench-detail-move";
            move.SetEnabled(canMove);
            actions.Add(move);
            var remove = Button("从分组移除", "yl-danger", () => BeginSelectedEdit(ResourceEntryEditView.Operation.Remove));
            remove.name = "workbench-detail-remove";
            remove.SetEnabled(canRemove);
            actions.Add(remove);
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

        internal void ReturnToProblems()
        {
            // 从总览定位后可能尚未完成首次布局。此时重开问题，旧的定位不能再把焦点带回表格或抽屉。
            _locateAfterLayout = null;
            CloseDrawer(restoreFocus: false);
        }

        internal void FocusLocatedSelection(string groupControl = null)
        {
            if (!(Root.layout.width > 0))
            {
                // 跨页定位时，首次布局才决定详情是否需要移入抽屉。
                var previous = Root.focusController?.focusedElement;
                _locateAfterLayout = () =>
                {
                    var focused = Root.focusController?.focusedElement;
                    if (_editor == null && (focused == null || focused == previous))
                    {
                        FocusLocatedSelection(groupControl);
                    }
                };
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

        private void PingAsset(ResourceWorkbenchQuery.Row row)
        {
            if (string.IsNullOrEmpty(row.Path) || string.IsNullOrEmpty(row.AssetGuid) ||
                AssetDatabase.AssetPathToGUID(row.Path, AssetPathToGUIDOptions.OnlyExistingAssets) != row.AssetGuid ||
                AssetDatabase.LoadMainAssetAtPath(row.Path) is not Object asset || !asset)
            {
                _showError("源资产已移动、被替换或丢失，请重新选择条目。");
                return;
            }
            Selection.activeObject = asset;
            EditorGUIUtility.PingObject(asset);
        }
    }
}
