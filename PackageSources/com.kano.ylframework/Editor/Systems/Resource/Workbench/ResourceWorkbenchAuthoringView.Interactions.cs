using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using UnityEngine.UIElements;
using static YLFramework.Editor.Resource.ResourceWorkbenchFocus;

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
