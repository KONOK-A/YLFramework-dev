using System;
using System.Collections.Generic;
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
        internal Action<string> WriteClipboard
        {
            get; set;
        }

        private void RegisterTableInteractions()
        {
            _table.RegisterCallback<KeyDownEvent>(OnTableKeyDown, TrickleDown.TrickleDown);
            _table.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button == 1 && FindPointerRow(evt) != null)
                {
                    evt.StopImmediatePropagation();
                }
            }, TrickleDown.TrickleDown);
            _table.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (evt.button == 1 && _editor == null && FindPointerRow(evt) is { } row)
                {
                    OpenEntryMenu(row, (Vector2)evt.position);
                    evt.StopImmediatePropagation();
                }
            }, TrickleDown.TrickleDown);
        }

        private ResourceWorkbenchQuery.Row FindPointerRow(IPointerEvent evt) =>
            FindBoundRow(_table.panel?.Pick((Vector2)evt.position)) ??
            FindBoundRow((evt as EventBase)?.target as VisualElement);

        private void OpenEntryMenu(ResourceWorkbenchQuery.Row row, Vector2? pointerPosition = null)
        {
            int index = _rows.FindIndex(current => current.Identity == row.Identity);
            if (index < 0)
            {
                return;
            }

            row = _rows[index];
            // 右击多选范围内的任一行都沿用整组选区，只有点到范围外才把命令目标切换为单行。
            if (!_table.selectedIndices.Contains(index))
            {
                _table.SetSelection(index);
            }

            var content = _table.Q<ScrollView>().contentContainer;
            var bounds = _table.GetRootElementForIndex(index)?.worldBound ?? _table.worldBound;
            EntryMenu(row).Open(content, pointerPosition ?? new Vector2(bounds.xMin, bounds.yMax));
        }

        private void OpenMoreActions() => EntryMenu(null).Open(_moreActions);

        private YLEditorMenu EntryMenu(ResourceWorkbenchQuery.Row clickedRow)
        {
            // “更多”只补充工具栏放不下的操作，行菜单额外提供复制及对当前单项的定位。
            var menu = new YLEditorMenu();
            var selected = SelectedRows();
            bool isContextMenu = clickedRow != null;
            string count = selected.Length > 1 ? $"（{selected.Length} 项）" : "";
            string editBlocked = EntryEditBlocked(selected);
            const string NoWritableGroup = "没有可写目标分组。";
            if (!isContextMenu && _createAtlas.style.display == DisplayStyle.None)
            {
                menu.Add(_createAtlas.text, BeginCreateAtlas,
                    _createAtlas.enabledSelf ? null : CanAuthor ? NoWritableGroup : AuthoringBusy);
            }
            if (isContextMenu || _address.style.display == DisplayStyle.None)
            {
                AddEdit(_address.text, ResourceEntryEditView.Operation.Address, editBlocked, "F2");
            }
            AddEdit("简化地址", ResourceEntryEditView.Operation.SimplifyAddress, editBlocked);
            if (isContextMenu || _labels.style.display == DisplayStyle.None)
            {
                AddEdit(_labels.text, ResourceEntryEditView.Operation.Labels, editBlocked);
            }
            if (isContextMenu || _move.style.display == DisplayStyle.None)
            {
                string reason = editBlocked ?? (_query.Groups.Any(IsWritableTarget) ? null : NoWritableGroup);
                AddEdit(_move.text, ResourceEntryEditView.Operation.Move, reason);
            }

            if (isContextMenu)
            {
                menu.AddSeparator();
                var copyBlocked = selected.All(item => !string.IsNullOrEmpty(item.Address)) ? null : "所选条目中有空地址。";
                menu.Add("复制地址" + count, () => WithSelectedRows(selected, CopyAddresses),
                    copyBlocked, "Ctrl+C");
                menu.Add("复制常量名" + count, () => WithSelectedRows(selected, CopyConstants),
                    selected.Select(ConstantBlock).FirstOrDefault(reason => reason != null));
                string locate = selected.Length == 1 ? "在项目中定位" : "定位 · " + clickedRow.Address;
                menu.Add(locate, () => PingAsset(clickedRow), string.IsNullOrEmpty(clickedRow.Path) ? "资产已丢失。" : null,
                    tooltip: clickedRow.Path);
            }
            menu.AddSeparator();
            AddEdit("从分组移除", ResourceEntryEditView.Operation.Remove,
                EntryEditBlocked(selected, requiresAsset: false), "Del");
            return menu;

            void AddEdit(string caption, ResourceEntryEditView.Operation operation, string reason, string shortcut = null)
            {
                bool remove = operation == ResourceEntryEditView.Operation.Remove;
                menu.Add(caption + count + "…", () => WithSelectedRows(selected, current =>
                {
                    var blocked = EntryEditBlocked(current, requiresAsset: !remove);
                    if (blocked != null)
                    {
                        _showError(blocked);
                        return;
                    }
                    BeginEdit(operation, current.Select(item => item.AssetGuid));
                }), reason, shortcut, isDangerous: remove);
            }
        }

        private void WithSelectedRows(ResourceWorkbenchQuery.Row[] selected, Action<ResourceWorkbenchQuery.Row[]> invoke)
        {
            if (_editor != null)
            {
                return;
            }
            // 菜单关闭后才执行命令。等待期间选区可能已经改变，因此按条目身份再次核对，而非沿用行号。
            var current = SelectedRows();
            if (!current.Select(item => item.Identity).SequenceEqual(selected.Select(item => item.Identity)))
            {
                _showStatus?.Invoke("资源选区已变化，请重新打开菜单。");
                return;
            }
            invoke(current);
        }

        private string EntryEditBlocked(ResourceWorkbenchQuery.Row[] rows, bool requiresAsset = true)
        {
            if (!CanAuthor)
            {
                return AuthoringBusy;
            }
            if (rows.Length == 0)
            {
                return "请先选择条目。";
            }
            if (rows.Any(row => !row.CanEdit) ||
                rows.Select(row => row.Group.Asset).Distinct().Any(group => !CanWriteGroup(group)))
            {
                return "所选条目包含只读或继承的条目。";
            }
            return requiresAsset && rows.Any(row => row.IsMissingAsset) ? "所选条目包含丢失的资产。" : null;
        }

        private ResourceWorkbenchQuery.Row FindBoundRow(VisualElement element)
        {
            if (element == null || !_table.Contains(element))
            {
                return null;
            }
            for (; element != _table; element = element.parent)
            {
                if (element.userData is ResourceWorkbenchQuery.Row row)
                {
                    return row;
                }
            }
            return null;
        }

        private void RegisterGroupMenu(Button button, ResourceWorkbenchQuery.Group group)
        {
            button.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (evt.button == 1 && _editor == null)
                {
                    OpenGroupMenu(button, group, (Vector2)evt.position);
                    evt.StopImmediatePropagation();
                }
            }, TrickleDown.TrickleDown);
            button.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (_editor == null && IsMenuKey(evt))
                {
                    OpenGroupMenu(button, group);
                    evt.StopImmediatePropagation();
                }
            }, TrickleDown.TrickleDown);
        }

        private void OpenGroupMenu(Button button, ResourceWorkbenchQuery.Group group, Vector2? position = null)
        {
            string editBlocked = CanAuthor ? null : AuthoringBusy;
            string manageBlocked = editBlocked ?? (ResourceGroupLifecycleEdits.CanManage(_settings, group.Asset)
                ? null : "该分组不可管理。");
            string renameBlocked = editBlocked ?? (ResourceGroupLifecycleEdits.CanRename(_settings, group.Asset)
                ? null : "该分组或其文件不可重命名。");
            string defaultBlocked = manageBlocked ?? (group.DefaultLabel == "默认分组" ? "已是默认分组。" :
                group.Asset.CanBeSetAsDefault() ? null : "该分组不能设为默认分组。");
            string deleteBlocked = manageBlocked ?? (group.DefaultLabel == null ? null : "不能删除当前默认分组。");
            var menu = new YLEditorMenu();
            Add("添加资产到该组…",
                () => BeginEdit(ResourceEntryEditView.Operation.Add, target: group.Asset, sources: Selection.objects),
                editBlocked ?? (IsWritableTarget(group) ? null : "该分组只读。"));
            Add("重命名分组…", () => BeginGroupLifecycle(ResourceGroupLifecycleEdits.Operation.Rename, group.Asset),
                renameBlocked);
            Add("设为默认分组…", () => BeginGroupLifecycle(ResourceGroupLifecycleEdits.Operation.SetDefault, group.Asset),
                defaultBlocked);
            Add("在项目中选中", () =>
            {
                Selection.activeObject = group.Asset;
                EditorGUIUtility.PingObject(group.Asset);
            }, group.Asset && AssetDatabase.Contains(group.Asset) ? null : "项目中没有对应的分组资产。");
            menu.AddSeparator();
            Add("删除分组…", () => BeginGroupLifecycle(ResourceGroupLifecycleEdits.Operation.Delete, group.Asset),
                deleteBlocked, isDangerous: true);
            // 刷新会重建分组按钮，已选中的命令仍归当前编排页所有。
            menu.Open(button, position, actionOwner: _groupOptions);

            void Add(string caption, Action invoke, string disabledReason, bool isDangerous = false)
            {
                menu.Add(caption, () =>
                {
                    if (_editor == null && _settings && group.Asset && _settings.groups.Contains(group.Asset))
                    {
                        invoke();
                    }
                }, disabledReason, isDangerous: isDangerous);
            }
        }

        private void OnTableKeyDown(KeyDownEvent evt)
        {
            var focused = _table.focusController?.focusedElement as VisualElement;
            var target = evt.target as VisualElement;
            if (_editor != null || (_isNarrow && _isDrawerOpen) ||
                !IsInside(_table, focused) || IsTextInput(focused) || IsTextInput(target) ||
                IsComposingText() || evt.altKey)
            {
                return;
            }

            var selected = SelectedRows();
            if (IsMenuKey(evt) && selected.Length != 0)
            {
                OpenEntryMenu(selected[0]);
            }
            else if (evt.ctrlKey || evt.commandKey)
            {
                if (evt.keyCode == KeyCode.F && _searchField != null)
                {
                    (_searchField.Q<TextField>() as VisualElement ?? _searchField).Focus();
                }
                else if (evt.keyCode == KeyCode.C && selected.Length != 0 &&
                    selected.All(row => !string.IsNullOrEmpty(row.Address)))
                {
                    CopyAddresses(selected);
                }
                else
                {
                    return;
                }
            }
            else if (!evt.shiftKey && evt.keyCode == KeyCode.F2 && EntryEditBlocked(selected) == null)
            {
                BeginEdit(ResourceEntryEditView.Operation.Address, selected.Select(row => row.AssetGuid));
            }
            else if (!evt.shiftKey && evt.keyCode == KeyCode.Delete && EntryEditBlocked(selected, requiresAsset: false) == null)
            {
                BeginEdit(ResourceEntryEditView.Operation.Remove, selected.Select(row => row.AssetGuid));
            }
            else
            {
                return;
            }

            evt.StopImmediatePropagation();
        }

        private void CopyAddresses(IEnumerable<ResourceWorkbenchQuery.Row> rows) =>
            YLEditorFeedback.CopyToClipboard(Root, string.Join("\n", rows.Select(row => row.Address)), "已复制地址", WriteClipboard);

        // 浏览时只判断当前条目和已知错误。完整发布校验会遍历所有组和继承资产，留到显式复制时执行。
        private string ConstantBlock(ResourceWorkbenchQuery.Row row)
        {
            if (!row.Group.Asset)
            {
                return "该条目缺少分组";
            }
            if (!row.Group.HasOwner)
            {
                return "此分组不归属当前资源设置";
            }
            var blocked = ResourceAddressablesAuthoring.GetAddressPublicationBlock(row.Group.Asset);
            if (blocked != null)
            {
                return blocked;
            }
            if (row.IsContainer || row.IsMissingAsset || string.IsNullOrWhiteSpace(row.Address) ||
                !ResourceAddressablesAuthoring.IsRuntimeAsset(row.AssetType))
            {
                return "此条目没有可生成的地址常量";
            }
            if (_constantLookup != null &&
                !_constantLookup.TryGetName(row.Group.Asset, row.AssetGuid, row.Address, out _, out string reason))
            {
                return reason;
            }
            return null;
        }

        private void CopyConstants(IReadOnlyList<ResourceWorkbenchQuery.Row> rows)
        {
            // 菜单打开后设置仍可能变化。全部通过最新生成规则才一次性替换剪贴板。
            _constantLookup = ResourceCodeGenerator.CreateAddressConstantLookup(_settings);
            var names = new List<string>(rows.Count);
            foreach (var row in rows)
            {
                if (!_constantLookup.TryGetName(row.Group.Asset, row.AssetGuid, row.Address, out var name, out string reason))
                {
                    _showError(reason);
                    RefreshConstantAction();
                    return;
                }
                names.Add(name);
            }

            if (names.Count != 0)
            {
                YLEditorFeedback.CopyToClipboard(Root, string.Join("\n", names), "已复制常量名", WriteClipboard);
            }
            RefreshConstantAction();
        }

        private void RefreshConstantAction()
        {
            var button = _detailContent.Q<Button>("workbench-copy-constant");
            if (button?.userData is not ResourceWorkbenchQuery.Row row)
            {
                return;
            }

            string reason = ConstantBlock(row);
            button.SetEnabled(reason == null);
            button.tooltip = reason ?? "复制前检查全部发布键和常量名冲突";
        }

        private void CompleteEntryEdit(ResourceEntryEditView.Operation operation, IReadOnlyList<string> guids,
            AddressableAssetGroup destination)
        {
            CloseEditor();
            bool hasRefreshed = destination && (operation == ResourceEntryEditView.Operation.Add ||
                operation == ResourceEntryEditView.Operation.Move);
            if (hasRefreshed)
            {
                Refresh();
            }
            if (operation == ResourceEntryEditView.Operation.Add && destination)
            {
                FocusEditedEntries(destination, guids);
                _showStatus?.Invoke($"已添加 {guids.Count} 项资源。");
            }
            else if (operation == ResourceEntryEditView.Operation.Move && destination)
            {
                var group = _query.Groups.FirstOrDefault(item => item.Asset == destination);
                if (group != null)
                {
                    _entryFeedbackActions.Clear();
                    var viewDestination = Button("查看目标组", "yl-secondary", () => FocusEditedEntries(destination, guids));
                    viewDestination.name = "workbench-view-move-destination";
                    _entryFeedbackActions.Add(viewDestination);
                    _entryFeedbackActions.style.display = DisplayStyle.Flex;
                    _showStatus?.Invoke($"已将 {guids.Count} 项移动到“{group.Name}”。");
                }
            }
            _changed(hasRefreshed);
        }

        private void FocusEditedEntries(AddressableAssetGroup destination, IReadOnlyList<string> guids)
        {
            _entryFeedbackActions.Clear();
            _entryFeedbackActions.style.display = DisplayStyle.None;
            FocusGroup(destination);
            if (_activeGroup != destination)
            {
                return;
            }

            var changed = new HashSet<string>(guids, StringComparer.Ordinal);
            var indices = Enumerable.Range(0, _rows.Count)
                .Where(index => !_rows[index].IsInherited && changed.Contains(_rows[index].AssetGuid)).ToArray();
            if (indices.Length != 0)
            {
                _table.SetSelection(indices);
                ScrollToEntry(_rows[indices[0]].Identity);
            }
        }

        private void RegisterProjectDropTarget(VisualElement viewport)
        {
            RegisterDropTarget(viewport, null, "yl-entry-drop-target", isViewport: true);
        }

        internal static void BindSourceDrop(VisualElement drop, Func<bool> canAccept, Action accept)
        {
            const string Highlight = "yl-entry-drop-target";
            drop.RegisterCallback<DragUpdatedEvent>(evt =>
            {
                bool isValid = canAccept();
                drop.EnableInClassList(Highlight, isValid);
                DragAndDrop.visualMode = isValid ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
                evt.StopPropagation();
            });
            drop.RegisterCallback<DragLeaveEvent>(_ => drop.RemoveFromClassList(Highlight));
            drop.RegisterCallback<DragExitedEvent>(_ => drop.RemoveFromClassList(Highlight));
            drop.RegisterCallback<DetachFromPanelEvent>(_ => drop.RemoveFromClassList(Highlight));
            drop.RegisterCallback<DragPerformEvent>(evt =>
            {
                drop.RemoveFromClassList(Highlight);
                evt.StopPropagation();
                if (!canAccept())
                {
                    DragAndDrop.visualMode = DragAndDropVisualMode.Rejected;
                    return;
                }
                DragAndDrop.AcceptDrag();
                accept();
            });
        }

        private void RegisterDropTarget(VisualElement target, AddressableAssetGroup group,
            string highlight = "yl-group-drop-target", bool isViewport = false)
        {
            target.RegisterCallback<DragUpdatedEvent>(evt =>
            {
                var ownDrag = DragAndDrop.GetGenericData(EntryDragKey) as EntryDrag;
                var canDrop = CanTargetDrop(ownDrag, group, isViewport) && (ownDrag != null ||
                    ResourceEntryEditView.ReadDroppedSources(DragAndDrop.objectReferences, DragAndDrop.paths).Length != 0);
                target.EnableInClassList(highlight, canDrop);
                if (isViewport && ownDrag != null)
                {
                    return;
                }
                DragAndDrop.visualMode = canDrop
                    ? ownDrag == null ? DragAndDropVisualMode.Link : DragAndDropVisualMode.Move
                    : DragAndDropVisualMode.Rejected;
                evt.StopPropagation();
            }, TrickleDown.TrickleDown);
            target.RegisterCallback<DragLeaveEvent>(_ => target.RemoveFromClassList(highlight));
            target.RegisterCallback<DragExitedEvent>(_ => target.RemoveFromClassList(highlight));
            target.RegisterCallback<PointerCaptureOutEvent>(_ => target.RemoveFromClassList(highlight));
            target.RegisterCallback<PointerCancelEvent>(_ => target.RemoveFromClassList(highlight));
            target.RegisterCallback<DetachFromPanelEvent>(_ => target.RemoveFromClassList(highlight));
            target.RegisterCallback<DragPerformEvent>(evt =>
            {
                target.RemoveFromClassList(highlight);
                var ownDrag = DragAndDrop.GetGenericData(EntryDragKey) as EntryDrag;
                if (!CanTargetDrop(ownDrag, group, isViewport))
                {
                    return;
                }
                // 表内拖动转移已有登记，Project 拖动打开添加表单。两种来源都等用户确认后才写入分组。
                if (ownDrag != null)
                {
                    DragAndDrop.AcceptDrag();
                    BeginEdit(ResourceEntryEditView.Operation.Move, ownDrag.Guids, group);
                }
                else
                {
                    var skipped = new List<string>();
                    var assets = ResourceEntryEditView.ReadDroppedSources(DragAndDrop.objectReferences, DragAndDrop.paths,
                        skipped);
                    if (assets.Length == 0)
                    {
                        DragAndDrop.visualMode = DragAndDropVisualMode.Rejected;
                        return;
                    }

                    DragAndDrop.AcceptDrag();
                    BeginEdit(ResourceEntryEditView.Operation.Add, target: isViewport ? ResolveAddTarget() : group,
                        sources: assets, skipped: skipped);
                }
                evt.StopPropagation();
            }, TrickleDown.TrickleDown);
        }

        private bool CanTargetDrop(EntryDrag ownDrag, AddressableAssetGroup group, bool isViewport)
        {
            if (!CanAuthor)
            {
                return false;
            }
            if (ownDrag != null)
            {
                return !isViewport && CanWriteGroup(group) && ownDrag.Settings == _settings && ownDrag.Guids.Length != 0;
            }
            if (!isViewport)
            {
                return CanWriteGroup(group);
            }
            return _activeGroup ? ResolveAddTarget() != null : _query.Groups.Any(IsWritableTarget);
        }
    }
}
