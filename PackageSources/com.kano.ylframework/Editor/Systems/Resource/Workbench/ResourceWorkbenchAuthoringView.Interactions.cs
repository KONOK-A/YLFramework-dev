using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.Compilation;
using UnityEngine;
using UnityEngine.UIElements;

namespace YLFramework.Editor.Resource
{
    internal sealed partial class ResourceWorkbenchAuthoringView
    {
        private const int DrawerExitMilliseconds = 80;
        private const string AuthoringBusy = "编辑器正忙。请返回编辑状态后重试。";
        private VisualElement _inputScope;
        private VisualElement _focusBeforeDrawer;
        private IVisualElementScheduledItem _finishDrawerExit;
        private IVisualElementScheduledItem _focusDrawer;
        private IVisualElementScheduledItem _focusInlineControl;
        private IVisualElementScheduledItem _restoreAddressSelection;
        private bool _isDrawerClosing;
        private bool _isDetailsWindowUnfocused;
        private bool _hasModalLock;
        private SingleEntryDetail _singleEntryDetail;
        private SingleEntryDetail _addressBeforeWindowSwitch;
        private InlineLabelDraft _inlineLabelDraft;

        private void RegisterDetailInteractions()
        {
            Root.RegisterCallback<AttachToPanelEvent>(OnDetailAttached);
            Root.RegisterCallback<DetachFromPanelEvent>(OnDetailDetached);
            Root.RegisterCallback<KeyDownEvent>(OnDrawerKeyDown, TrickleDown.TrickleDown);
            _finishDrawerExit = Root.schedule.Execute(FinishDrawerExit);
            _finishDrawerExit.Pause();
            _focusDrawer = Root.schedule.Execute(FocusDrawerIfNeeded);
            _focusDrawer.Pause();
        }

        private void OnDetailAttached(AttachToPanelEvent evt)
        {
            if (evt.target != Root || _inputScope != null)
            {
                return;
            }
            _inputScope = evt.destinationPanel.visualTree;
            _inputScope.RegisterCallback<FocusInEvent>(OnDrawerFocusIn, TrickleDown.TrickleDown);
            _inputScope.RegisterCallback<FocusOutEvent>(OnDrawerFocusOut, TrickleDown.TrickleDown);
            _inputScope.RegisterCallback<KeyDownEvent>(OnDrawerPanelKeyDown, TrickleDown.TrickleDown);
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            CompilationPipeline.compilationStarted += OnCompilationChanged;
            CompilationPipeline.compilationFinished += OnCompilationChanged;
            RefreshEditorAvailability();
        }

        private void OnDetailDetached(DetachFromPanelEvent evt)
        {
            if (evt.target == Root)
            {
                SuspendDetailInteractions();
            }
        }

        private void DisposeDetailInteractions()
        {
            Root.UnregisterCallback<AttachToPanelEvent>(OnDetailAttached);
            Root.UnregisterCallback<DetachFromPanelEvent>(OnDetailDetached);
            Root.UnregisterCallback<KeyDownEvent>(OnDrawerKeyDown, TrickleDown.TrickleDown);
            _focusBeforeDrawer = null;
            _addressBeforeWindowSwitch = null;
            _isDrawerOpen = false;
            SuspendDetailInteractions();
        }

        private void SuspendDetailInteractions()
        {
            if (_inputScope != null)
            {
                _inputScope.UnregisterCallback<FocusInEvent>(OnDrawerFocusIn, TrickleDown.TrickleDown);
                _inputScope.UnregisterCallback<FocusOutEvent>(OnDrawerFocusOut, TrickleDown.TrickleDown);
                _inputScope.UnregisterCallback<KeyDownEvent>(OnDrawerPanelKeyDown, TrickleDown.TrickleDown);
                _inputScope = null;
                EditorApplication.playModeStateChanged -= OnPlayModeChanged;
                CompilationPipeline.compilationStarted -= OnCompilationChanged;
                CompilationPipeline.compilationFinished -= OnCompilationChanged;
            }
            _focusInlineControl?.Pause();
            _focusDrawer?.Pause();
            _scrollToEntry?.Pause();
            _restoreAddressSelection?.Pause();
            FinishDrawerExit();
        }

        internal void SetDetailsWindowFocus(bool isFocused)
        {
            bool isUnfocused = !isFocused;
            if (_isDetailsWindowUnfocused == isUnfocused)
            {
                return;
            }
            _isDetailsWindowUnfocused = isUnfocused;
            if (isUnfocused)
            {
                _focusDrawer?.Pause();
                _focusInlineControl?.Pause();
                _restoreAddressSelection?.Pause();
                var detail = _singleEntryDetail;
                if (detail != null && IsInside(detail.AddressInput, Root.focusController?.focusedElement as VisualElement))
                {
                    // HostView 在 OnLostFocus 之后才 Blur，先保留原生编辑器的选区。
                    detail.AddressSelection = new InlineAddressDraft(detail.BaselineAddress, detail.AddressInput);
                    _addressBeforeWindowSwitch = detail;
                    // 部分原生窗口切换只转移窗口焦点，面板仍保留文本焦点。给 HostView 一轮正常交接。
                    detail.AddressInput.schedule.Execute(() =>
                    {
                        if (_isDetailsWindowUnfocused && _addressBeforeWindowSwitch == detail &&
                            _singleEntryDetail == detail &&
                            IsInside(detail.AddressInput, Root.focusController?.focusedElement as VisualElement))
                        {
                            detail.AddressInput.Blur();
                        }
                    });
                }
                return;
            }

            var previous = _addressBeforeWindowSwitch;
            _addressBeforeWindowSwitch = null;
            if (previous?.AddressSelection is { } selection && previous == _singleEntryDetail &&
                _editor == null && CanReturnFocus(previous.AddressInput))
            {
                // 主动失焦后原生面板可能没有返焦目标。已有其他输入目标时尊重用户选择。
                if (Root.focusController?.focusedElement == null)
                {
                    previous.AddressInput.Focus();
                }
                // 等 HostView 恢复原来的输入焦点，原生文本编辑器可能在这个过程中全选。
                RestoreAddressSelection(previous, selection, hasFocus: true, deferUntilLayout: true);
            }
        }

        private void OnPlayModeChanged(PlayModeStateChange state) => RefreshEditorAvailability();

        private void OnCompilationChanged(object context) => RefreshEditorAvailability();

        internal void RefreshEditorAvailability()
        {
            bool canManage = _settings && CanAuthor;
            if (_manageLabels.enabledSelf != canManage)
            {
                _manageLabels.SetEnabled(canManage);
            }
        }

        private void OpenDrawer(VisualElement trigger)
        {
            if (!_isNarrow || _isDrawerOpen)
            {
                return;
            }

            FinishDrawerExit();
            _focusBeforeDrawer = trigger ?? Root.focusController?.focusedElement as VisualElement;
            _isDrawerOpen = true;
            UpdateDrawer();
            DrawerOpened?.Invoke();
            ResourceWorkbenchInteraction.Enter(_detailsShade, "yl-overlay-enter");
            ResourceWorkbenchInteraction.Enter(_drawer, "yl-drawer-enter");
            if (!_isDetailsWindowUnfocused)
            {
                _closeDetails.Focus();
                if (!IsInside(_drawer, Root.focusController?.focusedElement as VisualElement))
                {
                    _focusDrawer.ExecuteLater(0);
                }
            }
        }

        private void UpdateDrawer()
        {
            _details.EnableInClassList("yl-authoring-details-narrow", _isNarrow);
            bool isVisible = _isNarrow && (_isDrawerOpen || _isDrawerClosing);
            _details.style.display = !_isNarrow || isVisible ? DisplayStyle.Flex : DisplayStyle.None;
            var visibility = isVisible ? DisplayStyle.Flex : DisplayStyle.None;
            _drawer.style.display = visibility;
            _detailsShade.style.display = visibility;
            _closeDetails.style.display = _isNarrow ? DisplayStyle.Flex : DisplayStyle.None;
            _viewDetails.style.display = _isNarrow ? DisplayStyle.Flex : DisplayStyle.None;
            _drawer.pickingMode = _isDrawerClosing ? PickingMode.Ignore : PickingMode.Position;
            UpdateInteractionLock();
        }

        private void UpdateInteractionLock()
        {
            bool isModal = _editor != null;
            bool isLocked = isModal || (_isNarrow && _isDrawerOpen);
            _leftSplit.SetEnabled(!isLocked);
            _drawer.SetEnabled(!isModal && !_isDrawerClosing);
            _detailsShade.SetEnabled(!isModal);
            if (_hasModalLock != isModal)
            {
                _hasModalLock = isModal;
                _modalChanged?.Invoke(isModal);
            }
        }

        internal void CloseDrawer(bool animate = false)
        {
            if (!_isDrawerOpen)
            {
                if (!animate && _isDrawerClosing)
                {
                    FinishDrawerExit();
                }
                return;
            }

            _isDrawerOpen = false;
            _focusDrawer?.Pause();
            _focusInlineControl?.Pause();
            _restoreAddressSelection?.Pause();
            ResourceWorkbenchInteraction.CancelEnter(_drawer, "yl-drawer-enter");
            ResourceWorkbenchInteraction.CancelEnter(_detailsShade, "yl-overlay-enter");
            _isDrawerClosing = animate && _isNarrow &&
                ResourceWorkbenchInteraction.IsPointer(Root) && !ResourceWorkbenchInteraction.IsReduced(Root);
            if (_isDrawerClosing)
            {
                _drawer.AddToClassList("yl-drawer-exit");
                _detailsShade.AddToClassList("yl-drawer-exit");
                _detailsShade.BringToFront();
                _finishDrawerExit.ExecuteLater(DrawerExitMilliseconds);
            }
            UpdateDrawer();
            var focus = _focusBeforeDrawer;
            _focusBeforeDrawer = null;
            if (_isDetailsWindowUnfocused)
            {
                return;
            }
            if (CanReturnFocus(focus) && !IsInside(_drawer, focus) &&
                (focus != _viewDetails || _isNarrow))
            {
                focus.Focus();
            }
            else if (_editor == null && Root.panel != null)
            {
                if (_isNarrow && _viewDetails.enabledInHierarchy)
                {
                    _viewDetails.Focus();
                }
                else if (_rows.Count != 0)
                {
                    GetTableFocusTarget().Focus();
                }
                else
                {
                    _allEntries.Focus();
                }
            }
        }

        private void FinishDrawerExit()
        {
            _finishDrawerExit.Pause();
            _isDrawerClosing = false;
            ResourceWorkbenchInteraction.CancelEnter(_drawer, "yl-drawer-enter");
            _drawer.RemoveFromClassList("yl-drawer-exit");
            ResourceWorkbenchInteraction.CancelEnter(_detailsShade, "yl-overlay-enter");
            _detailsShade.RemoveFromClassList("yl-drawer-exit");
            _drawer.BringToFront();
            if (_editor != null)
            {
                _editor.BringToFront();
            }
            UpdateDrawer();
        }

        private bool HasDrawerInput() =>
            !_isDetailsWindowUnfocused && _isNarrow && _isDrawerOpen && _editor == null;

        private void OnDrawerFocusIn(FocusInEvent evt)
        {
            if (HasDrawerInput() && evt.target is VisualElement target &&
                !IsInside(_drawer, target) && !IsWithinMenu(target))
            {
                _closeDetails.Focus();
            }
        }

        private void OnDrawerFocusOut(FocusOutEvent evt)
        {
            if (HasDrawerInput() && evt.relatedTarget == null &&
                IsInside(_drawer, evt.target as VisualElement))
            {
                // Unity 以空目标结束一次无效的焦点请求，等该事件分派完成再恢复焦点。
                _focusDrawer.ExecuteLater(0);
            }
        }

        private void FocusDrawerIfNeeded()
        {
            var focused = Root.focusController?.focusedElement as VisualElement;
            if (HasDrawerInput() && !IsInside(_drawer, focused) &&
                !IsWithinMenu(focused))
            {
                _closeDetails.Focus();
            }
        }

        private void OnDrawerPanelKeyDown(KeyDownEvent evt)
        {
            if (!IsInside(Root, evt.target as VisualElement))
            {
                OnDrawerKeyDown(evt);
            }
        }

        private void OnDrawerKeyDown(KeyDownEvent evt)
        {
            var focused = evt.target as VisualElement;
            if (!HasDrawerInput() || IsWithinMenu(focused) || IsComposingText())
            {
                return;
            }

            bool isEscape = evt.keyCode == KeyCode.Escape;
            if (isEscape)
            {
                if (_inlineLabelDraft is { IsOpen: true } draft && IsInside(draft.Input, focused))
                {
                    return;
                }
            }
            else if (!IsTabNavigation(evt))
            {
                return;
            }

            if (evt.currentTarget == _inputScope)
            {
                ResourceWorkbenchInteraction.UseKeyboard(Root);
            }
            ConsumeEditorInput(evt);
            if (isEscape)
            {
                CloseDrawer();
            }
            else
            {
                FocusNextTarget(_drawer, focused, evt.shiftKey);
            }
        }

        private static bool IsTabNavigation(KeyDownEvent evt) =>
            evt.keyCode == KeyCode.Tab && !evt.ctrlKey && !evt.commandKey && !evt.altKey;

        private static bool IsWithinMenu(VisualElement target)
        {
            for (var element = target; element != null; element = element.hierarchy.parent)
            {
                if (element.ClassListContains(GenericDropdownMenu.ussClassName))
                {
                    return true;
                }
            }
            return false;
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
            if (!_table.selectedIndices.Contains(index))
            {
                _table.SetSelection(index);
            }

            var selected = SelectedRows();
            string removeBlocked = EntryEditBlocked(selected, requiresAsset: false);
            string editBlocked = EntryEditBlocked(selected);
            string moveBlocked = editBlocked ?? (_query.Groups.Any(group => group.CanEdit && CanWriteGroup(group.Asset))
                ? null : "没有可写目标分组。");
            string copyBlocked = selected.All(item => !string.IsNullOrEmpty(item.Address))
                ? null : "所选条目中有空地址。";
            string constBlocked = selected.Select(ConstantBlock).FirstOrDefault(reason => reason != null);
            var menu = new ResourceWorkbenchMenu();
            menu.Add("编辑地址", () => WithSelectedRows(selected, EditSelectedAddresses), editBlocked, "F2");
            menu.Add("简化地址", () => EditRows(ResourceEntryEditView.Operation.SimplifyAddress), editBlocked);
            menu.Add("编辑标签", () => EditRows(ResourceEntryEditView.Operation.Labels), editBlocked);
            menu.Add("移动到分组", () => EditRows(ResourceEntryEditView.Operation.Move), moveBlocked);
            menu.AddSeparator();
            menu.Add("复制地址", () => CopyAddresses(selected), copyBlocked, "Ctrl+C");
            menu.Add("复制常量名", () => CopyConstants(selected), constBlocked);
            menu.Add("在项目中定位", () => PingAsset(row.Path), string.IsNullOrEmpty(row.Path) ? "资产已丢失。" : null);
            menu.AddSeparator();
            menu.Add("从分组移除", () => EditRows(ResourceEntryEditView.Operation.Remove), removeBlocked, "Del",
                isDangerous: true);

            var content = _table.Q<ScrollView>().contentContainer;
            var bounds = _table.GetRootElementForIndex(index)?.worldBound ?? _table.worldBound;
            menu.Open(content, pointerPosition ?? new Vector2(bounds.xMin, bounds.yMax));

            void EditRows(ResourceEntryEditView.Operation operation) =>
                WithSelectedRows(selected, () => BeginSelectedEdit(operation));
        }

        private void WithSelectedRows(ResourceWorkbenchQuery.Row[] selected, Action edit)
        {
            if (_editor != null)
            {
                return;
            }
            if (!SelectedRows().Select(item => item.Identity).SequenceEqual(selected.Select(item => item.Identity)))
            {
                _showStatus?.Invoke("资源选区已变化，请重新打开菜单。");
                return;
            }
            edit();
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
            if (rows.Any(row => !row.CanEdit || !CanWriteGroup(row.Group.Asset)))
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
            var menu = new ResourceWorkbenchMenu();
            Add("添加资产到该组…",
                () => BeginEdit(ResourceEntryEditView.Operation.Add, target: group.Asset, sources: Selection.objects),
                editBlocked ?? (group.CanEdit && CanWriteGroup(group.Asset) ? null : "该分组只读。"));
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

        private static bool IsMenuKey(KeyDownEvent evt) =>
            !evt.ctrlKey && !evt.commandKey && !evt.altKey &&
            (evt.keyCode == KeyCode.Menu || (evt.shiftKey && evt.keyCode == KeyCode.F10));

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
                EditSelectedAddresses();
            }
            else if (!evt.shiftKey && evt.keyCode == KeyCode.Delete && EntryEditBlocked(selected, requiresAsset: false) == null)
            {
                BeginSelectedEdit(ResourceEntryEditView.Operation.Remove);
            }
            else
            {
                return;
            }

            evt.StopImmediatePropagation();
        }

        private void CopyAddresses(IEnumerable<ResourceWorkbenchQuery.Row> rows) =>
            CopyToClipboard(string.Join("\n", rows.Select(row => row.Address)), "已复制地址");

        private void CopyToClipboard(string text, string confirmation)
        {
            EditorGUIUtility.systemCopyBuffer = text;
            ResourceWorkbenchInteraction.ShowToast(Root, confirmation);
        }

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
                CopyToClipboard(string.Join("\n", names), "已复制常量名");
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

        private void EditSelectedAddresses()
        {
            if (EntryEditBlocked(SelectedRows()) == null)
            {
                BeginSelectedEdit(ResourceEntryEditView.Operation.Address);
            }
        }

        private sealed class SingleEntryDetail
        {
            internal ResourceWorkbenchQuery.Row Row;
            internal Image Icon;
            internal Label Heading;
            internal Label Group;
            internal Label Path;
            internal Label Type;
            internal Label LabelCount;
            internal Label NoLabels;
            internal ScrollView LabelScroll;
            internal VisualElement LabelOptions;
            internal readonly Dictionary<string, Button> Chips = new(StringComparer.Ordinal);
            internal VisualElement AddressEditor;
            internal TextField AddressInput;
            internal Button ApplyAddress;
            internal VisualElement AddressConflict;
            internal string BaselineAddress;
            internal InlineAddressDraft? AddressSelection;
            internal VisualElement Actions;
            internal Label SourceNote;
            internal bool CanEdit;
            internal bool CanMove;
            internal bool IsExpanded;
            internal string SourceAddress;
        }

        internal readonly struct InlineAddressDraft
        {
            internal readonly string BaselineAddress;
            internal readonly string Value;
            internal readonly int CursorIndex;
            internal readonly int SelectIndex;

            internal InlineAddressDraft(string baselineAddress, TextField field)
            {
                BaselineAddress = baselineAddress;
                Value = field.value;
                CursorIndex = field.cursorIndex;
                SelectIndex = field.selectIndex;
            }
        }

        private void ResetSingleEntryDetail()
        {
            if (_singleEntryDetail is not { } detail)
            {
                return;
            }
            var identity = detail.Row.Identity;
            if (_selection.Contains(identity) && detail.AddressInput.value != detail.BaselineAddress &&
                _query.ContainsIdentity(identity.Group, identity.Guid, identity.Source))
            {
                var input = detail.AddressInput;
                var focused = Root.focusController?.focusedElement as VisualElement;
                _state.AddressDrafts[identity] = !IsInside(input, focused) &&
                    detail.AddressSelection is { } selection && selection.Value == input.value
                        ? selection
                        : new InlineAddressDraft(detail.BaselineAddress, input);
            }
            _focusInlineControl?.Pause();
            _restoreAddressSelection?.Pause();
            _addressBeforeWindowSwitch = null;
            _singleEntryDetail = null;
            _inlineLabelDraft = null;
            _detailContent.Clear();
        }

        private void RefreshSingleEntryDetail(ResourceWorkbenchQuery.Row row, bool canEdit, bool canEditAssets)
        {
            if (_singleEntryDetail?.Row.Identity != row.Identity)
            {
                ResetSingleEntryDetail();
                _detailContent.Clear();
                _singleEntryDetail = CreateSingleEntryDetail(row);
            }

            var detail = _singleEntryDetail;
            var previous = detail.Row;
            detail.Row = row;
            if (previous == null || previous.Path != row.Path || previous.IsMissingAsset != row.IsMissingAsset)
            {
                detail.Icon.image = GetAssetIcon(row);
            }
            detail.Heading.text = row.Address ?? "未设置地址";
            detail.Group.text = row.Group.Name;
            detail.Path.text = string.IsNullOrEmpty(row.Path) ? "未找到资产" : row.Path;
            detail.Type.text = row.Type;
            detail.LabelCount.text = $"已选 {row.Labels.Length}";
            UpdateInlineLabels(detail, canEditAssets);
            detail.AddressEditor.style.display = canEditAssets ? DisplayStyle.Flex : DisplayStyle.None;
            detail.AddressEditor.SetEnabled(canEditAssets);
            if (detail.AddressInput.value == detail.BaselineAddress)
            {
                AcceptRegisteredAddress(detail, row.Address);
            }
            UpdateInlineAddressState(detail);

            bool canMove = canEditAssets && _query.Groups.Any(group => group.CanEdit && CanWriteGroup(group.Asset));
            bool isExpanded = _expanded.Contains((row.Group.Asset, row.AssetGuid));
            var source = row.IsInherited ? _query.ReadSource(row) : null;
            if (previous == null || previous.Path != row.Path || previous.IsContainer != row.IsContainer ||
                previous.Address != row.Address || detail.CanEdit != canEdit || detail.CanMove != canMove ||
                detail.IsExpanded != isExpanded || detail.SourceAddress != source?.Address)
            {
                detail.CanEdit = canEdit;
                detail.CanMove = canMove;
                detail.IsExpanded = isExpanded;
                detail.SourceAddress = source?.Address;
                detail.Actions.Clear();
                AddSingleEntryActions(detail.Actions, row, canEdit, canMove);
                if (row.IsInherited)
                {
                    string kind = source?.IsCollection == true ? "官方集合" : "文件夹";
                    detail.SourceNote.text = $"此条目继承自{kind}：{source?.Address ?? row.SourceGuid}";
                    detail.Actions.Add(Button("定位来源" + kind, "yl-secondary", () => FocusEntry(row.Group.Guid, row.SourceGuid)));
                }
                if (row.IsContainer && !row.IsInherited)
                {
                    detail.Actions.Add(Button(isExpanded ? "折叠继承条目" : "展开继承条目", "yl-secondary",
                        () => ToggleFolder(row)));
                }
            }
            RefreshConstantAction();
        }

        private SingleEntryDetail CreateSingleEntryDetail(ResourceWorkbenchQuery.Row row)
        {
            var detail = new SingleEntryDetail();
            var card = Styled(new VisualElement(), "yl-card");
            var heading = Styled(new VisualElement(), "yl-entry-heading");
            detail.Icon = Styled(new Image { pickingMode = PickingMode.Ignore }, "yl-detail-icon");
            heading.Add(detail.Icon);
            var headingCopy = Styled(new VisualElement(), "yl-entry-heading-copy");
            detail.Heading = Styled(LiteralLabel(""), "yl-entry-heading-address");
            detail.Group = Styled(LiteralLabel(""), "yl-group-badge");
            headingCopy.Add(detail.Heading);
            headingCopy.Add(detail.Group);
            heading.Add(headingCopy);
            card.Add(heading);

            var metadata = Styled(new VisualElement { name = "workbench-detail-metadata" }, "yl-entry-metadata");
            detail.Path = LiteralLabel("");
            detail.Type = LiteralLabel("");
            AddMetadata(metadata, "路径", detail.Path);
            AddMetadata(metadata, "类型", detail.Type);
            AddMetadata(metadata, "GUID", LiteralLabel(string.IsNullOrEmpty(row.AssetGuid) ? "—" : row.AssetGuid));
            detail.LabelScroll = Styled(new ScrollView
            {
                name = "workbench-inline-label-scroll",
                verticalScrollerVisibility = ScrollerVisibility.Auto,
                horizontalScrollerVisibility = ScrollerVisibility.Hidden
            }, "yl-entry-label-scroll");
            detail.LabelOptions = Styled(new VisualElement { name = "workbench-inline-labels" }, "yl-entry-label-chips");
            detail.LabelScroll.Add(detail.LabelOptions);
            var labels = new VisualElement();
            detail.LabelCount = Styled(new Label { name = "workbench-inline-label-count" }, "yl-inline-label-count");
            detail.NoLabels = LiteralLabel("—");
            labels.Add(detail.LabelCount);
            labels.Add(detail.NoLabels);
            labels.Add(detail.LabelScroll);
            AddMetadata(metadata, "标签", labels);
            card.Add(metadata);

            _inlineLabelDraft = CreateInlineLabelDraft();
            detail.LabelOptions.Add(_inlineLabelDraft.Add);
            detail.LabelOptions.Add(_inlineLabelDraft.Input);
            card.Add(CreateInlineAddressEditor(detail, row.Address));

            detail.SourceNote = Styled(Wrapped(""), "yl-muted");
            detail.SourceNote.style.display = row.IsInherited ? DisplayStyle.Flex : DisplayStyle.None;
            card.Add(detail.SourceNote);
            detail.Actions = Styled(Toolbar(), "yl-detail-actions");
            detail.Actions.name = "workbench-detail-actions";
            card.Add(detail.Actions);
            _detailContent.Add(card);
            if (_state.AddressDrafts.Remove(row.Identity, out var draft))
            {
                RestoreAddressDraft(detail, draft);
            }
            return detail;
        }

        private void RestoreAddressDraft(SingleEntryDetail detail, InlineAddressDraft draft)
        {
            detail.BaselineAddress = draft.BaselineAddress;
            detail.AddressInput.SetValueWithoutNotify(draft.Value);
            detail.AddressSelection = draft;
            RestoreAddressSelection(detail, draft, hasFocus: false);
        }

        private void RestoreAddressSelection(SingleEntryDetail detail, InlineAddressDraft selection, bool hasFocus,
            bool deferUntilLayout = false)
        {
            var input = detail.AddressInput;
            if (!deferUntilLayout)
            {
                input.SelectRange(selection.CursorIndex, selection.SelectIndex);
            }
            // Unity 2022 在文本控件首次布局时初始化编辑器的选区。
            _restoreAddressSelection?.Pause();
            _restoreAddressSelection = Root.schedule.Execute(() =>
                _restoreAddressSelection = Root.schedule.Execute(RestoreAfterLayout));

            void RestoreAfterLayout()
            {
                if (!_isDetailsWindowUnfocused && _singleEntryDetail == detail && input.panel != null &&
                    input.value == selection.Value && detail.BaselineAddress == selection.BaselineAddress &&
                    IsInside(input, Root.focusController?.focusedElement as VisualElement) == hasFocus)
                {
                    input.SelectRange(selection.CursorIndex, selection.SelectIndex);
                }
            }
        }

        private VisualElement CreateInlineAddressEditor(SingleEntryDetail detail, string address)
        {
            var editor = Styled(new VisualElement { name = "workbench-inline-address-editor" }, "yl-inline-address-editor");
            detail.AddressEditor = editor;
            editor.Add(Styled(LiteralLabel("地址"), "yl-inline-address-title"));
            var line = Styled(new VisualElement(), "yl-form-row", "yl-inline-address");
            var field = Styled(new TextField { name = "workbench-inline-address" }, "yl-form-field");
            detail.AddressInput = field;
            AcceptRegisteredAddress(detail, address);
            var apply = Button("应用", "yl-primary", Apply);
            apply.name = "workbench-apply-address";
            detail.ApplyAddress = apply;
            bool isAddressPointerDown = false;
            field.RegisterValueChangedCallback(_ =>
            {
                _restoreAddressSelection?.Pause();
                UpdateInlineAddressState(detail);
            });
            field.RegisterCallback<PointerDownEvent>(_ =>
            {
                isAddressPointerDown = true;
                _restoreAddressSelection?.Pause();
            }, TrickleDown.TrickleDown);
            field.RegisterCallback<PointerUpEvent>(_ => isAddressPointerDown = false, TrickleDown.TrickleDown);
            field.RegisterCallback<PointerCancelEvent>(_ => isAddressPointerDown = false, TrickleDown.TrickleDown);
            field.RegisterCallback<PointerCaptureOutEvent>(_ => isAddressPointerDown = false, TrickleDown.TrickleDown);
            field.RegisterCallback<DetachFromPanelEvent>(_ => isAddressPointerDown = false);
            field.RegisterCallback<FocusOutEvent>(evt =>
            {
                if (!_isDetailsWindowUnfocused && !IsInside(field, evt.relatedTarget as VisualElement))
                {
                    detail.AddressSelection = new InlineAddressDraft(detail.BaselineAddress, field);
                }
            }, TrickleDown.TrickleDown);
            field.RegisterCallback<FocusInEvent>(evt =>
            {
                if (!isAddressPointerDown && !IsInside(field, evt.relatedTarget as VisualElement) &&
                    detail.AddressSelection is { } selection && field.value == selection.Value)
                {
                    RestoreAddressSelection(detail, selection, hasFocus: true);
                }
            }, TrickleDown.TrickleDown);
            field.RegisterCallback<KeyDownEvent>(evt =>
            {
                _restoreAddressSelection?.Pause();
                if ((evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter) && !IsComposingText())
                {
                    ConsumeEditorInput(evt);
                    Apply();
                }
            }, TrickleDown.TrickleDown);
            line.Add(field);
            line.Add(apply);
            editor.Add(line);

            var conflict = Styled(Toolbar(), "yl-inline-address-conflict");
            conflict.name = "workbench-inline-address-conflict";
            conflict.Add(Wrapped("已登记地址在编辑期间发生变化。"));
            var reload = Button("载入当前地址", "yl-secondary", () =>
            {
                AcceptRegisteredAddress(detail, detail.Row.Address);
                UpdateInlineAddressState(detail);
                field.Focus();
            });
            reload.name = "workbench-reload-inline-address";
            conflict.Add(reload);
            detail.AddressConflict = conflict;
            editor.Add(conflict);
            return editor;

            void Apply()
            {
                if (_singleEntryDetail != detail || !detail.ApplyAddress.enabledInHierarchy)
                {
                    return;
                }

                var row = detail.Row;
                ApplyInline(row, new ResourceEntryEdits.Edit
                {
                    Addresses = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [row.AssetGuid] = field.value
                    }
                }, address =>
                {
                    AcceptRegisteredAddress(detail, address);
                    UpdateInlineAddressState(detail);
                });
            }
        }

        private static void AcceptRegisteredAddress(SingleEntryDetail detail, string address)
        {
            detail.BaselineAddress = address ?? "";
            if (detail.AddressInput.value != detail.BaselineAddress)
            {
                detail.AddressSelection = null;
                detail.AddressInput.SetValueWithoutNotify(detail.BaselineAddress);
            }
        }

        private static void UpdateInlineAddressState(SingleEntryDetail detail)
        {
            bool hasDraft = detail.AddressInput.value != detail.BaselineAddress;
            bool hasConflict = detail.BaselineAddress != (detail.Row.Address ?? "");
            detail.AddressConflict.style.display = hasConflict ? DisplayStyle.Flex : DisplayStyle.None;
            detail.ApplyAddress.SetEnabled(hasDraft && !hasConflict);
        }

        private void UpdateInlineLabels(SingleEntryDetail detail, bool canEdit)
        {
            var row = detail.Row;
            var selectedLabels = new HashSet<string>(row.Labels, StringComparer.Ordinal);
            var labels = canEdit ? _query.Labels.Concat(row.Labels).Distinct(StringComparer.Ordinal) : row.Labels;
            var ordered = labels.OrderByDescending(selectedLabels.Contains).ThenBy(label => label, StringComparer.Ordinal)
                .ToArray();
            var available = new HashSet<string>(ordered, StringComparer.Ordinal);
            foreach (var name in detail.Chips.Keys.Where(name => !available.Contains(name)).ToArray())
            {
                detail.Chips[name].RemoveFromHierarchy();
                detail.Chips.Remove(name);
            }
            for (int index = 0; index < ordered.Length; index++)
            {
                var name = ordered[index];
                if (!detail.Chips.TryGetValue(name, out var chip))
                {
                    chip = Button(name, "yl-entry-label-chip", () => ToggleInlineLabel(detail, name));
                    chip.userData = name;
                    detail.Chips.Add(name, chip);
                    detail.LabelOptions.Insert(index, chip);
                }
                else if (detail.LabelOptions[index] != chip)
                {
                    chip.PlaceBehind(detail.LabelOptions[index]);
                }
                bool isSelected = selectedLabels.Contains(name);
                chip.EnableInClassList("yl-entry-label-chip--selected", isSelected);
                chip.SetEnabled(canEdit);
            }

            _inlineLabelDraft.Row = row;
            _inlineLabelDraft.Add.style.display = canEdit ? DisplayStyle.Flex : DisplayStyle.None;
            _inlineLabelDraft.Input.SetEnabled(canEdit);
            bool hasLabels = canEdit || ordered.Length != 0;
            detail.LabelScroll.style.display = hasLabels ? DisplayStyle.Flex : DisplayStyle.None;
            detail.LabelCount.style.display = hasLabels ? DisplayStyle.Flex : DisplayStyle.None;
            detail.NoLabels.style.display = hasLabels ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void ToggleInlineLabel(SingleEntryDetail detail, string name)
        {
            if (_singleEntryDetail != detail || !detail.Chips.TryGetValue(name, out var chip) || !chip.enabledInHierarchy)
            {
                return;
            }
            var row = detail.Row;
            bool isSelected = row.Labels.Contains(name, StringComparer.Ordinal);
            bool shouldRestoreChipFocus = ResourceWorkbenchInteraction.IsKeyboard(Root) &&
                IsInside(chip, Root.focusController?.focusedElement as VisualElement);
            if (ApplyInline(row, new ResourceEntryEdits.Edit
            {
                AddLabels = isSelected ? null : new[] { name },
                RemoveLabels = isSelected ? new[] { name } : null
            }) && shouldRestoreChipFocus)
            {
                if (!_isNarrow && _singleEntryDetail?.Row.Identity != row.Identity)
                {
                    // 标签区标题和搜索框在窗口的延迟刷新中仍保留。
                    var target = _label.HasValue ? _clearLabel : _searchField?.Q<TextField>() ?? _searchField;
                    if (CanReturnFocus(target) && CanRestoreInlineLabelFocus(chip, target))
                    {
                        target.Focus();
                    }
                    return;
                }
                FocusInlineLabel(row, name);
            }
        }

        private sealed class InlineLabelDraft
        {
            internal ResourceWorkbenchQuery.Row Row;
            internal Button Add;
            internal TextField Input;
            internal bool IsOpen => Input.style.display.value == DisplayStyle.Flex;
        }

        private InlineLabelDraft CreateInlineLabelDraft()
        {
            const string PasteCommand = "Paste";
            var field = Styled(new TextField { name = "workbench-inline-new-label" }, "yl-entry-label-input");
            field.tooltip = "输入标签名，按 Enter 新建并添加，按 Esc 取消。";
            field.style.display = DisplayStyle.None;
            var draft = new InlineLabelDraft { Input = field };
            var add = Button("+ 新标签", "yl-entry-label-chip", () =>
            {
                field.style.display = DisplayStyle.Flex;
                FocusInlineLabelInput(draft, Root.focusController?.focusedElement as VisualElement);
            });
            add.name = "workbench-inline-add-label";
            add.AddToClassList("yl-entry-label-chip--add");
            draft.Add = add;
            field.RegisterCallback<ExecuteCommandEvent>(evt =>
            {
                if (evt.commandName == PasteCommand && RejectMultilinePaste())
                {
                    ConsumeEditorInput(evt);
                }
            }, TrickleDown.TrickleDown);
            field.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (_inlineLabelDraft != draft || IsComposingText())
                {
                    return;
                }
                if (!evt.altKey && ((evt.actionKey && evt.keyCode == KeyCode.V) ||
                    (evt.shiftKey && evt.keyCode == KeyCode.Insert)) && RejectMultilinePaste())
                {
                    ConsumeEditorInput(evt);
                    return;
                }
                if (evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter)
                {
                    ConsumeEditorInput(evt);
                    var label = field.value ?? "";
                    if (_settings.GetLabels().Contains(label, StringComparer.Ordinal))
                    {
                        _showError($"标签“{label}”已存在，请点击对应的标签芯片。");
                        return;
                    }
                    var row = draft.Row;
                    if (ApplyInline(row, new ResourceEntryEdits.Edit
                    {
                        NewLabel = label,
                        AddLabels = new[] { label }
                    }))
                    {
                        field.SetValueWithoutNotify("");
                        field.style.display = DisplayStyle.None;
                        FocusInlineLabel(row, label);
                    }
                }
                else if (evt.keyCode == KeyCode.Escape)
                {
                    ConsumeEditorInput(evt);
                    field.SetValueWithoutNotify("");
                    field.style.display = DisplayStyle.None;
                    add.Focus();
                }
            }, TrickleDown.TrickleDown);
            return draft;

            bool RejectMultilinePaste()
            {
                bool hasMultipleLines = EditorGUIUtility.systemCopyBuffer?.Any(
                    character => character is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029') == true;
                if (IsComposingText() || !hasMultipleLines)
                {
                    return false;
                }

                // 单行输入控件可能在值校验前移除换行。
                _showError("一次只能粘贴一个标签名。");
                return true;
            }
        }

        private void FocusInlineLabelInput(InlineLabelDraft draft, VisualElement previousFocus)
        {
            _focusInlineControl?.Pause();
            draft.Input.Focus();
            if (IsInside(draft.Input, Root.focusController?.focusedElement as VisualElement))
            {
                return;
            }
            // 新显示的输入框可能还未完成布局，重试时尊重期间发生的下一次焦点切换。
            _focusInlineControl = Root.schedule.Execute(() =>
            {
                var input = draft.Input;
                if (_inlineLabelDraft == draft && draft.IsOpen && input.enabledInHierarchy &&
                    _detailContent.Contains(input) && (!_isNarrow || _isDrawerOpen) &&
                    (CanRestoreInlineLabelFocus(previousFocus, input) ||
                        Root.focusController?.focusedElement == draft.Add))
                {
                    input.Focus();
                }
            });
        }

        private void FocusInlineLabel(ResourceWorkbenchQuery.Row row, string label)
        {
            var detail = _singleEntryDetail;
            if ((_isNarrow && !_isDrawerOpen) || detail?.Row.Identity != row.Identity ||
                !detail.Chips.TryGetValue(label, out var chip) || !chip.enabledInHierarchy)
            {
                return;
            }
            var previousFocus = Root.focusController?.focusedElement as VisualElement;
            chip.Focus();
            _focusInlineControl?.Pause();
            _focusInlineControl = Root.schedule.Execute(() =>
            {
                if (_singleEntryDetail == detail && (!_isNarrow || _isDrawerOpen) && chip.panel != null &&
                    chip.enabledInHierarchy &&
                    CanRestoreInlineLabelFocus(previousFocus, chip))
                {
                    detail.LabelScroll.ScrollTo(chip);
                    chip.Focus();
                }
            });
        }

        private bool CanRestoreInlineLabelFocus(VisualElement previousFocus, VisualElement target)
        {
            var focused = Root.focusController?.focusedElement as VisualElement;
            return focused == null || focused == previousFocus || IsInside(target, focused);
        }

        private bool ApplyInline(ResourceWorkbenchQuery.Row row, ResourceEntryEdits.Edit edit,
            Action<string> addressApplied = null)
        {
            if (!CanAuthor)
            {
                _showError(AuthoringBusy);
                return false;
            }

            try
            {
                edit.RequiresExistingEntry = true;
                var draft = ResourceEntryEdits.Capture(_settings, new[] { row.AssetGuid });
                var registered = draft.Selection.SingleOrDefault();
                bool hasChanged = registered == null || registered.Group != row.Group.Asset ||
                    registered.Address != row.Address || registered.Path != row.Path ||
                    !registered.Labels.SequenceEqual(row.Labels);
                var preview = draft.Preview(edit);
                if (hasChanged)
                {
                    _showError(preview.Errors.Count == 0
                        ? "条目已变化，请重新选择后编辑。"
                        : string.Join("\n", preview.Errors));
                    Refresh();
                    return false;
                }

                int applied = draft.Apply(edit, preview);
                addressApplied?.Invoke(preview.Rows.Single().NewAddress);
                if (applied > 0)
                {
                    Refresh();
                    _changed(true);
                }
                return true;
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException)
            {
                _showError(error.Message);
                return false;
            }
        }

        private void AddSingleEntryActions(VisualElement actions, ResourceWorkbenchQuery.Row row, bool canEdit, bool canMove)
        {
            var copy = Button("复制地址", "yl-secondary", () => CopyAddresses(new[] { row }));
            copy.name = "workbench-copy-address";
            copy.SetEnabled(!string.IsNullOrEmpty(row.Address));
            actions.Add(copy);

            var copyConstant = Button("复制常量名", "yl-secondary", () => CopyConstants(new[] { row }));
            copyConstant.name = "workbench-copy-constant";
            copyConstant.userData = row;
            actions.Add(copyConstant);
            var move = Button("移动到分组", "yl-secondary", () => BeginSelectedEdit(ResourceEntryEditView.Operation.Move));
            move.SetEnabled(canMove);
            actions.Add(move);
            var remove = Button("从分组移除", "yl-danger", () => BeginSelectedEdit(ResourceEntryEditView.Operation.Remove));
            remove.SetEnabled(canEdit);
            actions.Add(remove);

            if (!string.IsNullOrEmpty(row.Path))
            {
                actions.Add(Button("在项目中定位", "yl-secondary", () => PingAsset(row.Path)));
                if (ResourceAtlasCreateView.CanOpenSourcesInInspector(row.Path))
                {
                    var atlas = Button("编辑图集来源", "yl-secondary",
                        () => ResourceAtlasCreateView.OpenSourcesInInspector(row.Path));
                    atlas.name = "workbench-edit-atlas-sources";
                    actions.Add(atlas);
                }
            }
            actions.Add(Button("返回分组设置", "yl-secondary", () => ShowGroupDetails(row.Group.Asset)));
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
            return _activeGroup ? ResolveAddTarget() != null :
                _query.Groups.Any(item => item.CanEdit && CanWriteGroup(item.Asset));
        }

        private void ShowEditor(VisualElement dialog, bool focusDialog = false)
        {
            CloseEditor();
            if (_isDrawerClosing)
            {
                FinishDrawerExit();
            }
            _focusBeforeEditor = Root.focusController?.focusedElement as VisualElement;
            _editor = CreateModal(dialog, CloseEditor, focusDialog);
            UpdateInteractionLock();
            Root.Add(_editor);
        }

        internal static VisualElement CreateModal(VisualElement dialog, Action close, bool focusDialog = false)
        {
            var overlay = Styled(new VisualElement { focusable = true, tabIndex = -1 }, "yl-authoring-details-overlay");
            Fill(overlay);
            overlay.style.justifyContent = Justify.Center;
            overlay.style.alignItems = Align.Center;
            var shade = Styled(new VisualElement { pickingMode = PickingMode.Ignore }, "yl-modal-shade");
            Fill(shade);
            overlay.Add(shade);
            overlay.Add(dialog);
            VisualElement inputScope = null;
            IVisualElementScheduledItem focusRetry = null;
            bool hasOpened = false;
            bool wasBackdropPressed = false;
            overlay.RegisterCallback<AttachToPanelEvent>(evt =>
            {
                if (evt.target != overlay)
                {
                    return;
                }
                inputScope = evt.destinationPanel.visualTree;
                inputScope.RegisterCallback<KeyDownEvent>(OnPanelKeyDown, TrickleDown.TrickleDown);
                inputScope.RegisterCallback<NavigationSubmitEvent>(OnNavigationSubmit, TrickleDown.TrickleDown);
                if (hasOpened)
                {
                    return;
                }
                hasOpened = true;
                ResourceWorkbenchInteraction.Enter(shade, "yl-overlay-enter");
                ResourceWorkbenchInteraction.Enter(dialog, "yl-modal-enter");
                FocusInitialTarget();
                if (!IsInside(dialog, overlay.focusController?.focusedElement as VisualElement))
                {
                    focusRetry = overlay.schedule.Execute(FocusInitialTarget);
                }
            });
            overlay.RegisterCallback<DetachFromPanelEvent>(evt =>
            {
                if (evt.target != overlay || inputScope == null)
                {
                    return;
                }
                focusRetry?.Pause();
                inputScope.UnregisterCallback<KeyDownEvent>(OnPanelKeyDown, TrickleDown.TrickleDown);
                inputScope.UnregisterCallback<NavigationSubmitEvent>(OnNavigationSubmit, TrickleDown.TrickleDown);
                inputScope = null;
            });
            overlay.RegisterCallback<PointerDownEvent>(OnPointerDown, TrickleDown.TrickleDown);
            overlay.RegisterCallback<PointerUpEvent>(OnPointerUp, TrickleDown.TrickleDown);
            overlay.RegisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
            return overlay;

            void OnPointerDown(PointerDownEvent evt)
            {
                if (evt.button != 0)
                {
                    return;
                }
                wasBackdropPressed = FocusBackdrop(evt.target as VisualElement);
                if (!wasBackdropPressed)
                {
                    return;
                }
#if !UNITY_6000_0_OR_NEWER
                evt.PreventDefault();
#endif
                evt.StopPropagation();
            }

            void OnPointerUp(PointerUpEvent evt)
            {
                if (evt.button == 0 && FocusBackdrop(evt.target as VisualElement))
                {
                    wasBackdropPressed = true;
                }
            }

            bool FocusBackdrop(VisualElement target)
            {
                if (!IsInside(overlay, target))
                {
                    return false;
                }
                for (var element = target; element != dialog && element != overlay; element = element.hierarchy.parent)
                {
                    if (element is Scroller or IMGUIContainer ||
                        (element.enabledInHierarchy && IsModalFocusControl(element)))
                    {
                        return false;
                    }
                }

                // 点击说明或遮罩后，Enter 不应继承对话框默认的确认动作。
                focusRetry?.Pause();
                overlay.Focus();
                return true;
            }

            void OnPanelKeyDown(KeyDownEvent evt)
            {
                // 遮罩和非聚焦区域可能把按键交给面板根节点。
                if (!IsInside(overlay, evt.target as VisualElement))
                {
                    OnKeyDown(evt);
                }
            }

            void OnKeyDown(KeyDownEvent evt)
            {
                // 从事件目标读取实际控件。面板的焦点属性在虚拟列表外层返回 ListView。
                var focused = evt.target as VisualElement;
                if (inputScope == null || IsComposingText() || IsWithinMenu(focused))
                {
                    return;
                }
                if (wasBackdropPressed && (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter))
                {
                    ConsumeEditorInput(evt);
                    return;
                }
                bool isEscape = evt.keyCode == KeyCode.Escape;
                if (!isEscape && !IsTabNavigation(evt))
                {
                    return;
                }
                if (evt.currentTarget == inputScope)
                {
                    ResourceWorkbenchInteraction.UseKeyboard(overlay);
                }

                ConsumeEditorInput(evt);
                if (isEscape)
                {
                    close();
                }
                else
                {
                    wasBackdropPressed = false;
                    if (!ResourceEntryEditView.TryNavigateInputList(dialog, focused, evt.shiftKey))
                    {
                        FocusNextTarget(dialog, focused, evt.shiftKey);
                    }
                }
            }

            void OnNavigationSubmit(NavigationSubmitEvent evt)
            {
                if (wasBackdropPressed && !IsComposingText() && !IsWithinMenu(evt.target as VisualElement))
                {
                    ConsumeEditorInput(evt);
                }
            }

            void FocusInitialTarget()
            {
                var focused = overlay.focusController?.focusedElement as VisualElement;
                if (inputScope == null || IsInside(dialog, focused) || IsWithinMenu(focused))
                {
                    return;
                }
                var initial = focusDialog ? dialog : dialog.Q(className: "yl-modal-initial-focus") ??
                    ModalFocusTargets(dialog).FirstOrDefault() ?? dialog;
                FocusTarget(dialog, initial, backwards: false);
            }
        }

        private static void FocusNextTarget(VisualElement host, VisualElement focused, bool backwards)
        {
            var elements = ModalFocusTargets(host).ToArray();
            if (elements.Length > 0)
            {
                int index = Array.FindIndex(elements, element => IsInside(element, focused));
                int next = backwards
                    ? index <= 0 ? elements.Length - 1 : index - 1
                    : (index + 1) % elements.Length;
                FocusTarget(host, elements[next], backwards);
            }
        }

        private static void FocusTarget(VisualElement host, VisualElement target, bool backwards)
        {
            if (ResourceEntryEditView.TryFocusInputListBoundary(host, target, backwards))
            {
                return;
            }

            for (var element = target.hierarchy.parent; element != null && element != host;
                element = element.hierarchy.parent)
            {
                if (element is ScrollView scroll && scroll.contentContainer.Contains(target))
                {
                    scroll.ScrollTo(target);
                }
            }
            target.Focus();
        }

        private static void ConsumeEditorInput(EventBase evt)
        {
#if !UNITY_6000_0_OR_NEWER
            evt.PreventDefault();
#endif
            // 消费原始 IMGUI 事件，避免 Editor 将同一个按键再次分派为导航事件。
            evt.imguiEvent?.Use();
            evt.StopImmediatePropagation();
        }

        private static IEnumerable<VisualElement> ModalFocusTargets(VisualElement root)
        {
            foreach (var child in root.hierarchy.Children())
            {
                if (!child.enabledInHierarchy || !child.visible || child.style.display == DisplayStyle.None ||
                    child.resolvedStyle.display == DisplayStyle.None)
                {
                    continue;
                }

                if (child is Scroller)
                {
                    continue;
                }
                if (child is ListView list && list.ClassListContains("yl-entry-input-list"))
                {
                    if (list.itemsSource?.Count > 0)
                    {
                        yield return list;
                    }
                    continue;
                }
                if (child.tabIndex >= 0 && IsModalFocusControl(child))
                {
                    yield return child;
                    continue;
                }

                foreach (var nested in ModalFocusTargets(child))
                {
                    yield return nested;
                }
            }
        }

        private static bool IsModalFocusControl(VisualElement element) =>
            element.focusable && element is not ScrollView && element is not BaseVerticalCollectionView &&
            !element.ClassListContains(ScrollView.contentUssClassName);

        private static bool IsInside(VisualElement root, VisualElement element) =>
            element != null && (root == element || root.Contains(element));

        private static bool CanReturnFocus(VisualElement element)
        {
            if (element?.panel == null || !element.enabledInHierarchy || !element.visible)
            {
                return false;
            }
            for (var ancestor = element; ancestor != null; ancestor = ancestor.hierarchy.parent)
            {
                if (ancestor.style.display == DisplayStyle.None || ancestor.resolvedStyle.display == DisplayStyle.None)
                {
                    return false;
                }
            }
            return true;
        }

        private static bool IsTextInput(VisualElement element) =>
            element is TextField || element?.GetFirstAncestorOfType<TextField>() != null;

        private static bool IsComposingText() => !string.IsNullOrEmpty(Input.compositionString);

        private void CloseEditor()
        {
            if (_editor == null)
            {
                return;
            }
            _editor.RemoveFromHierarchy();
            _editor = null;
            UpdateInteractionLock();
            var focus = _focusBeforeEditor;
            _focusBeforeEditor = null;
            if (_isDetailsWindowUnfocused)
            {
                return;
            }
            if (CanReturnFocus(focus))
            {
                focus.Focus();
            }
            else if (_isNarrow && _isDrawerOpen)
            {
                _closeDetails.Focus();
            }
            else if (Root.panel != null)
            {
                (_rows.Count > 0 ? GetTableFocusTarget() : _allEntries).Focus();
            }
        }
    }
}
