using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace YLFramework.Editor.Resource
{
    internal sealed class ResourceWorkbenchMenu
    {
        private const float MinimumWidth = 216;
        private const int GroupSearchThreshold = 8;
        private const string FirstMatchClass = "yl-menu-first-match";
        private const string TriggerClass = "yl-menu-trigger";
        private const string OpenClass = "yl-menu-trigger-open";
        private readonly GenericDropdownMenu _menu = new();
        private VisualElement _actionOwner;
        private HashSet<string> _disabledReasons;

        // 选择字段按值找索引。占位符和实际组不能共用一个值，重名时才附带身份。
        internal static List<string> GroupChoices(IEnumerable<(string Guid, string Name)> groups, string placeholder)
        {
            var items = groups.ToArray();
            var duplicates = items.GroupBy(item => item.Name, StringComparer.Ordinal).Where(group => group.Count() > 1)
                .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
            duplicates.Add(placeholder);
            var names = new List<string> { placeholder };
            // 先保留真实组名。另一个合法组名可能正好等于追加 GUID 后的文字。
            var reserved = items.Select(item => item.Name).ToHashSet(StringComparer.Ordinal);
            reserved.Add(placeholder);
            foreach (var (guid, name) in items)
            {
                if (!duplicates.Contains(name))
                {
                    names.Add(name);
                    continue;
                }

                string qualified = $"{name}  [{guid}]";
                string caption = qualified;
                for (int suffix = 2; !reserved.Add(caption); suffix++)
                {
                    caption = $"{qualified} ({suffix})";
                }
                names.Add(caption);
            }
            return names;
        }

        // 字段负责值与焦点，菜单只负责一次选择。用输入框定位，避免把左侧标题算进菜单宽度。
        internal sealed class SelectField<T> : BaseField<T>
        {
            private readonly List<T> _choices;
            private readonly Func<T, string> _format;
            private readonly Label _caption;
            private readonly VisualElement _box;
            private readonly bool _searchGroups;

            internal SelectField(string label, List<T> options, T initial, Func<T, string> format, bool searchGroups = false)
                : this(label, options, initial, format, searchGroups, new VisualElement())
            {
            }

            private SelectField(string label, List<T> options, T initial, Func<T, string> format, bool searchGroups,
                VisualElement box)
                : base(label, box)
            {
                _choices = options;
                _format = format;
                _box = box;
                _searchGroups = searchGroups;
                focusable = true;
                delegatesFocus = false;
                box.focusable = false;
                AddToClassList("yl-select");
                box.AddToClassList("yl-select-box");
                _caption = new Label { enableRichText = false, pickingMode = PickingMode.Ignore };
                _caption.AddToClassList("yl-select-caption");
                box.Add(_caption);
                ResourceWorkbenchInteraction.ShowClippedText(this, _caption);
                var arrow = new Label("▾") { pickingMode = PickingMode.Ignore };
                arrow.AddToClassList("yl-select-arrow");
                box.Add(arrow);
                SetValueWithoutNotify(initial);
                BindTrigger(this);
                this.AddManipulator(new Clickable(ShowChoices));
                RegisterCallback<KeyDownEvent>(HandleKey);
                RegisterCallback<NavigationSubmitEvent>(evt =>
                {
                    evt.StopImmediatePropagation();
                    ShowChoices();
                });
            }

            internal IReadOnlyList<T> Choices => _choices;

            internal int Index
            {
                get => _choices.IndexOf(value);
                set => this.value = _choices[value];
            }

            public override void SetValueWithoutNotify(T newValue)
            {
                base.SetValueWithoutNotify(newValue);
                if (_caption != null)
                {
                    // 字符串选项只由字段本身发出通知，避免标题的变化事件再次到达调用方。
                    ((INotifyValueChanged<string>)_caption).SetValueWithoutNotify(_format(newValue));
                }
            }

            private void HandleKey(KeyDownEvent evt)
            {
                if (evt.keyCode is not (KeyCode.Return or KeyCode.KeypadEnter or KeyCode.Space or KeyCode.DownArrow) ||
                    !string.IsNullOrEmpty(Input.compositionString))
                {
                    return;
                }
#if !UNITY_6000_0_OR_NEWER
                evt.PreventDefault();
#endif
                evt.imguiEvent?.Use();
                evt.StopImmediatePropagation();
                ShowChoices();
            }

            private void ShowChoices()
            {
                if (!enabledInHierarchy || panel == null || ClassListContains(OpenClass))
                {
                    return;
                }
                Focus();
                var menu = new ResourceWorkbenchMenu();
                foreach (var choice in _choices)
                {
                    menu.Add(_format(choice), () =>
                    {
                        // 弹出期间重新预览可能移除自定义地址等选项，旧菜单不能再写回失效的选项。
                        if (_choices.Contains(choice))
                        {
                            value = choice;
                        }
                    }, isChecked: EqualityComparer<T>.Default.Equals(choice, value));
                }
                var search = _searchGroups && _choices.Count - 1 > GroupSearchThreshold ? menu.AddGroupSearch() : null;
                menu.Open(this, placement: _box);
                // 原生菜单在打开时调度列表获焦，分组搜索在它之后接手输入。
                search?.schedule.Execute(() => search.Q<TextField>().Focus());
            }
        }

        internal static void BindTrigger(VisualElement anchor)
        {
            anchor.AddToClassList(TriggerClass);
            ResourceWorkbenchInteraction.BindPress(anchor);
        }

        internal void Add(string caption, Action invoke, string disabledReason = null, string shortcut = null,
            bool isChecked = false, bool isDangerous = false, string tooltip = null)
        {
            bool isDisabled = !string.IsNullOrEmpty(disabledReason);
            var itemId = $"Item {_menu.contentContainer.childCount}";
            if (isDisabled)
            {
                _menu.AddDisabledItem(itemId, isChecked);
            }
            else
            {
                _menu.AddItem(itemId, isChecked, () =>
                {
                    // 原生菜单在回调返回后才恢复焦点。把命令排到下一次调度，避免抢走新弹窗的焦点，来源已离开面板则取消。
                    var owner = _actionOwner;
                    var panel = owner?.panel;
                    if (panel == null)
                    {
                        return;
                    }
                    IVisualElementScheduledItem pending = null;
                    pending = owner.schedule.Execute(() =>
                    {
                        owner.UnregisterCallback<DetachFromPanelEvent>(CancelOnDetach);
                        if (owner.panel == panel && owner.enabledInHierarchy)
                        {
                            invoke();
                        }
                    });
                    owner.RegisterCallback<DetachFromPanelEvent>(CancelOnDetach);

                    void CancelOnDetach(DetachFromPanelEvent evt)
                    {
                        if (evt.target == owner)
                        {
                            pending.Pause();
                            owner.UnregisterCallback<DetachFromPanelEvent>(CancelOnDetach);
                        }
                    }
                });
            }

            var row = _menu.contentContainer[_menu.contentContainer.childCount - 1];
            row.AddToClassList("yl-workbench-menu-row");
            row.EnableInClassList("yl-workbench-menu-row--disabled", isDisabled);
            row.EnableInClassList("yl-workbench-menu-row--dangerous", isDangerous);
            var itemTooltip = disabledReason ?? tooltip;
            row.tooltip = itemTooltip == caption ? null : itemTooltip;
            if (!isDisabled)
            {
                ResourceWorkbenchInteraction.BindPress(row);
            }

            var label = row.Q<Label>(className: GenericDropdownMenu.labelUssClassName);
            label.enableRichText = false;
            label.text = caption;
            label.AddToClassList("yl-workbench-menu-caption");
            ResourceWorkbenchInteraction.ShowClippedText(row, label);
            var itemContent = label.parent;
            if (itemContent != row)
            {
                itemContent.AddToClassList("yl-workbench-menu-content");
            }

            if (!string.IsNullOrEmpty(shortcut))
            {
                var hint = new Label(shortcut) { enableRichText = false, pickingMode = PickingMode.Ignore };
                hint.AddToClassList("yl-workbench-menu-shortcut");
                itemContent.Add(hint);
            }

            if (isDisabled)
            {
                // 相同限制只说明一次。Profile 菜单已经把只读原因作为首行标题。
                _disabledReasons ??= new HashSet<string>(StringComparer.Ordinal);
                if (_disabledReasons.Add(disabledReason) && disabledReason != caption)
                {
                    // 两版原生菜单的图标与文字层级不同，只对文字分栏，避免原因换行后覆盖下一条命令。
                    var text = new VisualElement { pickingMode = PickingMode.Ignore };
                    text.AddToClassList("yl-workbench-menu-text");
                    itemContent.Insert(itemContent.IndexOf(label), text);
                    text.Add(label);
                    var reason = new Label(disabledReason) { enableRichText = false, pickingMode = PickingMode.Ignore };
                    reason.AddToClassList("yl-workbench-menu-reason");
                    text.Add(reason);
                    row.AddToClassList("yl-workbench-menu-row--with-reason");
                }
            }
        }

        private ToolbarSearchField AddGroupSearch()
        {
            var content = _menu.contentContainer;
            var rows = content.Children().Select(row => (Row: row, Name: row.Q<Label>(
                className: "yl-workbench-menu-caption").text)).ToArray();
            var scroll = content.GetFirstAncestorOfType<ScrollView>();
            var header = new VisualElement();
            header.AddToClassList("yl-shell");
            header.AddToClassList("yl-group-search");
            var search = new ToolbarSearchField { name = "workbench-menu-group-search", tooltip = "搜索分组" };
            header.Add(search);
            ResourceWorkbenchInteraction.BindSearchFocus(search);
            scroll.hierarchy.Insert(0, header);
            var empty = new Label("未找到匹配分组") { name = "workbench-menu-empty", pickingMode = PickingMode.Ignore };
            empty.style.display = DisplayStyle.None;
            content.Add(empty);

            // 原生菜单把列表失焦当作关闭，把指针松开当作选择。搜索框仅在菜单内转移焦点。
            scroll.RegisterCallback<FocusOutEvent>(evt =>
            {
                if (evt.relatedTarget is VisualElement next && scroll.Contains(next))
                {
                    evt.StopPropagation();
                }
            }, TrickleDown.TrickleDown);
            header.RegisterCallback<PointerDownEvent>(evt => evt.StopPropagation());
            header.RegisterCallback<PointerUpEvent>(evt => evt.StopPropagation());
            // 输入框持有焦点时提示回车目标。转交给原生列表后，只保留其键盘导航高亮。
            VisualElement firstMatch = null;
            search.RegisterCallback<FocusEvent>(_ => firstMatch?.AddToClassList(FirstMatchClass), TrickleDown.TrickleDown);
            search.RegisterCallback<BlurEvent>(_ => firstMatch?.RemoveFromClassList(FirstMatchClass), TrickleDown.TrickleDown);
            search.RegisterValueChangedCallback(evt =>
            {
                string query = evt.newValue?.Trim() ?? "";
                firstMatch?.RemoveFromClassList(FirstMatchClass);
                firstMatch = null;
                for (int i = 0; i < rows.Length; i++)
                {
                    // GroupChoices 的首项是占位符。实际组名可以与它相同，不能按名称排除。
                    var (row, name) = rows[i];
                    bool matches = query.Length == 0 || (i > 0 && name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
                    // 原生键盘导航按可用性跳过候选项，仅隐藏仍会选到筛选外的分组。
                    row.SetEnabled(matches);
                    row.style.display = matches ? DisplayStyle.Flex : DisplayStyle.None;
                    if (matches && query.Length > 0)
                    {
                        firstMatch ??= row;
                    }
                }
                if (ResourceWorkbenchFocus.IsInside(search, search.focusController?.focusedElement as VisualElement))
                {
                    firstMatch?.AddToClassList(FirstMatchClass);
                }
                empty.style.display = query.Length == 0 || firstMatch != null ? DisplayStyle.None : DisplayStyle.Flex;
                scroll.scrollOffset = Vector2.zero;
            });
            search.RegisterCallback<KeyDownEvent>(evt => NavigateGroupSearch(evt, content,
                hasMatch: firstMatch != null, isEmpty: string.IsNullOrWhiteSpace(search.value)), TrickleDown.TrickleDown);
            return search;
        }

        private static void NavigateGroupSearch(KeyDownEvent evt, VisualElement content, bool hasMatch, bool isEmpty)
        {
            bool submit = evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter;
            if ((!submit && evt.keyCode is not (KeyCode.UpArrow or KeyCode.DownArrow or KeyCode.Escape)) ||
                ResourceWorkbenchFocus.IsComposingText())
            {
                return;
            }
            evt.StopImmediatePropagation();
#if !UNITY_6000_0_OR_NEWER
            evt.PreventDefault();
#endif
            evt.imguiEvent?.Use();
            if (evt.keyCode == KeyCode.Escape)
            {
                using var cancel = NavigationCancelEvent.GetPooled();
                cancel.target = content;
                content.SendEvent(cancel);
                return;
            }
            // 清空搜索后仍可手动导航，但回车不能把目标组重置成占位符。
            if (!hasMatch && (submit || !isEmpty))
            {
                return;
            }
            // 交给原生菜单定位首尾可见项，保留其滚动、提交和焦点归还行为。
            content.Focus();
            var key = evt.keyCode == KeyCode.UpArrow ? KeyCode.End : KeyCode.Home;
            using var move = KeyDownEvent.GetPooled('\0', key, EventModifiers.None);
            move.target = content;
            content.SendEvent(move);
            if (submit)
            {
                using var choose = NavigationSubmitEvent.GetPooled();
                choose.target = content;
                content.SendEvent(choose);
            }
        }

        internal void AddSeparator()
        {
            _menu.AddSeparator("");
            _menu.contentContainer[_menu.contentContainer.childCount - 1].AddToClassList("yl-workbench-menu-separator");
        }

        internal void Open(VisualElement anchor, Vector2? pointerPosition = null, VisualElement actionOwner = null,
            VisualElement placement = null)
        {
            if (anchor.panel == null || _menu.contentContainer.childCount == 0)
            {
                return;
            }

            _actionOwner = actionOwner ?? anchor;
            var scroll = _menu.contentContainer.GetFirstAncestorOfType<ScrollView>();
            var popup = scroll.hierarchy.parent;
            popup.name = "workbench-menu";
            popup.AddToClassList("yl-workbench-menu");
            // 下拉挂在面板根而非工作台内容下，显式继承触发源的样式表。
            string theme = null;
            for (var element = anchor; element != null; element = element.hierarchy.parent)
            {
                if (theme == null)
                {
                    theme = element.ClassListContains("yl-dark") ? "yl-dark" :
                        element.ClassListContains("yl-light") ? "yl-light" : null;
                }
                for (int i = 0; i < element.styleSheets.count; i++)
                {
                    var sheet = element.styleSheets[i];
                    if (!popup.styleSheets.Contains(sheet))
                    {
                        popup.styleSheets.Add(sheet);
                    }
                }
            }
            popup.AddToClassList(theme ?? (EditorGUIUtility.isProSkin ? "yl-dark" : "yl-light"));

            scroll.mode = ScrollViewMode.Vertical;
            scroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            float panelWidth = anchor.panel.visualTree.layout.width;
            var trigger = placement ?? anchor;
            // 右键菜单以点击位置选边，不能把整个表格的宽高当作锚点。
            Rect? pointerBounds = pointerPosition is Vector2 point ? new Rect(point, Vector2.zero) : null;
            var origin = pointerBounds ?? trigger.worldBound;
            popup.style.minWidth = Mathf.Min(Mathf.Max(MinimumWidth, origin.width), panelWidth);
            ResourceWorkbenchInteraction.BindPopup(popup, anchor);
            // 原生菜单在释放指针时提交当前候选项，不区分鼠标按钮。
            popup.RegisterCallback<PointerDownEvent>(evt => IgnoreSecondaryButton(evt, evt.button),
                TrickleDown.TrickleDown);
            popup.RegisterCallback<PointerUpEvent>(evt => IgnoreSecondaryButton(evt, evt.button),
                TrickleDown.TrickleDown);
            bool isTrigger = anchor.ClassListContains(TriggerClass);
            string openClass = isTrigger ? OpenClass : "yl-context-anchor-open";
            popup.RegisterCallback<DetachFromPanelEvent>(evt =>
            {
                if (evt.target == popup)
                {
                    anchor.RemoveFromClassList(openClass);
                }
            });

#if UNITY_6000_3_OR_NEWER
            _menu.DropDown(origin, anchor, DropdownMenuSizeMode.Content);
#elif UNITY_2023_1_OR_NEWER
            _menu.DropDown(origin, anchor, anchored: false);
#else
            var target = CreateDropdownTarget(anchor, popup);
            _menu.DropDown(origin, target, anchored: false);
            if (popup.panel == null)
            {
                target.RemoveFromHierarchy();
                return;
            }
            // 代理刚挂载时尚未计算继承样式，保留真实锚点的字体。
            var overlayStyle = popup.hierarchy.parent.style;
            overlayStyle.fontSize = anchor.resolvedStyle.fontSize;
            overlayStyle.unityFont = anchor.resolvedStyle.unityFont;
            overlayStyle.unityFontDefinition = anchor.resolvedStyle.unityFontDefinition;
#endif
            if (popup.panel == null)
            {
                return;
            }

            // Unity 6 在 DropDown 内部清空 maxWidth，弹出后恢复当前面板的宽度限制。
            popup.style.maxWidth = panelWidth;
            AnchorPopup(popup, scroll, trigger, pointerBounds, matchWidth: placement != null);
            anchor.AddToClassList(openClass);
            if (!ResourceWorkbenchInteraction.IsKeyboard(anchor))
            {
                ResourceWorkbenchInteraction.Enter(popup, "yl-menu-enter");
            }
        }

        private static void AnchorPopup(VisualElement popup, ScrollView scroll, VisualElement trigger,
            Rect? pointerBounds, bool matchWidth)
        {
            // 两版原生菜单都会在测量后重新限制位置。以弹层父级为坐标系，按完整内容高度选边，
            // 两侧都放不下时只占较宽的一侧，交给菜单自带的 ScrollView 滚动。
            var dialog = trigger.hierarchy.parent;
            while (dialog != null && !dialog.ClassListContains("yl-entry-edit-dialog"))
            {
                dialog = dialog.hierarchy.parent;
            }
            var content = scroll.contentContainer;
            var search = scroll.Q(className: "yl-group-search");
            popup.RegisterCallback<GeometryChangedEvent>(OnLayout);
            scroll.contentViewport.RegisterCallback<GeometryChangedEvent>(OnLayout);
            content.RegisterCallback<GeometryChangedEvent>(OnLayout);
            trigger.RegisterCallback<GeometryChangedEvent>(OnLayout);
            // 弹窗入场的 translate 不产生布局事件，结束后再对齐一次。
            dialog?.RegisterCallback<TransitionEndEvent>(OnTransitionEnd);
            popup.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                trigger.UnregisterCallback<GeometryChangedEvent>(OnLayout);
                dialog?.UnregisterCallback<TransitionEndEvent>(OnTransitionEnd);
            });
            popup.schedule.Execute(Place);

            void OnLayout(GeometryChangedEvent evt) => Place();

            void OnTransitionEnd(TransitionEndEvent evt)
            {
                if (evt.target == dialog)
                {
                    Place();
                }
            }

            void Place()
            {
                var overlay = popup.hierarchy.parent;
                if (overlay == null || trigger.panel == null || popup.layout.width <= 0 || content.layout.height <= 0)
                {
                    return;
                }
                var panel = overlay.WorldToLocal(trigger.panel.visualTree.worldBound);
                var bounds = overlay.WorldToLocal(pointerBounds ?? trigger.worldBound);
                float width = Mathf.Min(Mathf.Max(MinimumWidth, bounds.width), panel.width);
                popup.style.minWidth = width;
                if (matchWidth)
                {
                    popup.style.width = width;
                }
                else
                {
                    width = popup.layout.width;
                }
                float above = Mathf.Clamp(bounds.yMin - panel.yMin, 0, panel.height);
                float below = Mathf.Clamp(panel.yMax - bounds.yMax, 0, panel.height);
                float desiredHeight = MeasureMenuHeight(popup, content) + (search?.layout.height ?? 0);
                // 搜索时结果数会变化。搜索框始终贴着触发字段，避免输入过程中弹层上下跳动。
                bool flip = (search != null || desiredHeight > below) && above > below;
                if (search != null)
                {
                    scroll.style.flexDirection = flip ? FlexDirection.ColumnReverse : FlexDirection.Column;
                }
                float available = flip ? above : below;
                bool needsScroll = desiredHeight > available;
                var visibility = needsScroll ? ScrollerVisibility.Auto : ScrollerVisibility.Hidden;
                if (scroll.verticalScrollerVisibility != visibility)
                {
                    scroll.verticalScrollerVisibility = visibility;
                }
                popup.style.maxHeight = available;
                popup.style.height = needsScroll ? new StyleLength(available) : StyleKeyword.Auto;

                // 向上展开时跟随实际布局高度，自动测量完成后由几何事件再次贴齐输入框。
                float height = needsScroll ? available : Mathf.Min(popup.layout.height, available);
                popup.style.left = Mathf.Clamp(bounds.xMin, panel.xMin, Mathf.Max(panel.xMin, panel.xMax - width));
                popup.style.top = Mathf.Clamp(flip ? bounds.yMin - height : bounds.yMax, panel.yMin, panel.yMax - height);
            }
        }

        private static float MeasureMenuHeight(VisualElement popup, VisualElement content)
        {
            // 内容布局已包含自身的边框和内边距。逐层加上外边距和父级开销，
            // 兼容两版 ScrollView 在视口外使用的不同容器，避免把已被限制的视口高度当作内容高度。
            float height = content.layout.height;
            for (var child = content; child != popup; child = child.hierarchy.parent)
            {
                var style = child.resolvedStyle;
                var parent = child.hierarchy.parent.resolvedStyle;
                height += style.marginTop + style.marginBottom + parent.paddingTop + parent.paddingBottom +
                    parent.borderTopWidth + parent.borderBottomWidth;
            }
#if UNITY_6000_0_OR_NEWER
            float pixelsPerPoint = popup.scaledPixelsPerPoint;
#else
            float pixelsPerPoint = EditorGUIUtility.pixelsPerPoint;
#endif
            return Mathf.Ceil(height * pixelsPerPoint) / pixelsPerPoint;
        }

        private static void IgnoreSecondaryButton(EventBase evt, int button)
        {
            if (button != 0)
            {
                evt.StopImmediatePropagation();
#if !UNITY_6000_0_OR_NEWER
                evt.PreventDefault();
#endif
            }
        }

#if !UNITY_2023_1_OR_NEWER
        private static VisualElement CreateDropdownTarget(VisualElement anchor, VisualElement popup)
        {
            // 旧版原生菜单关闭后仍订阅 target 的 DetachFromPanelEvent，让代理只活在本次菜单期间。
            var target = new VisualElement
            {
                pickingMode = PickingMode.Ignore,
                focusable = anchor.canGrabFocus,
                tabIndex = -1,
                style = { position = Position.Absolute, width = 0, height = 0 }
            };
            var panel = anchor.panel;
            target.RegisterCallback<FocusEvent>(_ =>
            {
                if (anchor.panel == panel && anchor.canGrabFocus)
                {
                    anchor.Focus();
                }
            });
            target.RegisterCallback<DetachFromPanelEvent>(_ =>
                anchor.UnregisterCallback<DetachFromPanelEvent>(HandleAnchorDetach));
            anchor.RegisterCallback<DetachFromPanelEvent>(HandleAnchorDetach);
            popup.RegisterCallback<DetachFromPanelEvent>(evt =>
            {
                if (evt.target == popup && target.hierarchy.parent != null)
                {
                    // 原生菜单先移除弹层，再把焦点交给 target。
                    target.schedule.Execute(target.RemoveFromHierarchy);
                }
            });
            // 直接给文字按钮添加子节点会让 Unity 2022 停用其文字测量，展开期间保持锚点的树和宽度稳定。
            var host = ResourceWorkbenchInteraction.FindInputScope(anchor) ?? anchor.hierarchy.parent ?? panel.visualTree;
            host.hierarchy.Add(target);
            return target;

            void HandleAnchorDetach(DetachFromPanelEvent evt)
            {
                if (evt.target == anchor)
                {
                    target.RemoveFromHierarchy();
                }
            }
        }
#endif
    }
}
