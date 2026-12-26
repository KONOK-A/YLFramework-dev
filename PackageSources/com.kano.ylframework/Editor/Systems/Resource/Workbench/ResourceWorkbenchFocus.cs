using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace YLFramework.Editor.Resource
{
    /// <summary>管理工作台键盘事件、可聚焦目标和模态控件间的焦点切换。</summary>
    internal static class ResourceWorkbenchFocus
    {
        internal static bool IsTabNavigation(KeyDownEvent evt) =>
            evt.keyCode == KeyCode.Tab && !evt.ctrlKey && !evt.commandKey && !evt.altKey;

        internal static bool IsMenuKey(KeyDownEvent evt) =>
            !evt.ctrlKey && !evt.commandKey && !evt.altKey &&
            (evt.keyCode == KeyCode.Menu || (evt.shiftKey && evt.keyCode == KeyCode.F10));

        internal static bool IsWithinMenu(VisualElement target)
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

        internal static void FocusNextTarget(VisualElement host, VisualElement focused, bool backwards)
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

        internal static void FocusTarget(VisualElement host, VisualElement target, bool backwards)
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

        internal static void ConsumeEditorInput(EventBase evt)
        {
#if !UNITY_6000_0_OR_NEWER
            evt.PreventDefault();
#endif
            // 消费原始 IMGUI 事件，避免 Editor 将同一个按键再次分派为导航事件。
            evt.imguiEvent?.Use();
            evt.StopImmediatePropagation();
        }

        internal static IEnumerable<VisualElement> ModalFocusTargets(VisualElement root)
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
                // 输入列表的行会被虚拟化。Tab 先把整个列表视作一个目标，再由列表负责滚动和选中首末输入框。
                if (child is ListView list && (list.ClassListContains("yl-entry-input-list") ||
                    list.ClassListContains("yl-modal-selection-list")))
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

        internal static bool IsModalFocusControl(VisualElement element) =>
            element.focusable && element is not ScrollView && element is not BaseVerticalCollectionView &&
            !element.ClassListContains(ScrollView.contentUssClassName);

        internal static bool IsInside(VisualElement root, VisualElement element) =>
            element != null && (root == element || root.Contains(element));

        internal static bool CanReturnFocus(VisualElement element)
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

        internal static bool IsTextInput(VisualElement element) =>
            element is TextField || element?.GetFirstAncestorOfType<TextField>() != null;

        internal static bool IsComposingText() => !string.IsNullOrEmpty(Input.compositionString);
    }
}
