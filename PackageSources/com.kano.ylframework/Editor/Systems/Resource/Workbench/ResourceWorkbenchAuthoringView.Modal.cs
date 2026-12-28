using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using static YLFramework.Editor.Resource.ResourceWorkbenchFocus;

namespace YLFramework.Editor.Resource
{
    internal sealed partial class ResourceWorkbenchAuthoringView
    {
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
                // 遮罩可能随视图重挂到新面板。每次挂载都要重新订阅面板事件，入场动画和首次聚焦只执行一次。
                inputScope = evt.destinationPanel.visualTree;
                inputScope.RegisterCallback<KeyDownEvent>(OnPanelKeyDown, TrickleDown.TrickleDown);
                inputScope.RegisterCallback<NavigationSubmitEvent>(OnNavigationSubmit, TrickleDown.TrickleDown);
                if (hasOpened)
                {
                    return;
                }
                hasOpened = true;
                YLEditorInteraction.Enter(shade, "yl-overlay-enter");
                YLEditorInteraction.Enter(dialog, "yl-modal-enter");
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
                    YLEditorInteraction.UseKeyboard(overlay);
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

            // 同一个确认键还可能被 UI Toolkit 转成导航提交。点击背景后两条输入路径都要拦截。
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
    }
}
