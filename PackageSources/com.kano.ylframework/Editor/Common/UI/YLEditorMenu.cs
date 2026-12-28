using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YLFramework.Editor.Common
{
    internal sealed class YLEditorMenu
    {
        private const float MinimumWidth = 216;
        private const string TriggerClass = "yl-menu-trigger";
        private const string OpenClass = "yl-menu-trigger-open";
        private readonly GenericDropdownMenu _menu = new();
        private VisualElement _actionOwner;
        private HashSet<string> _disabledReasons;

        private ScrollView Scroll => _menu.contentContainer.GetFirstAncestorOfType<ScrollView>();

        // 字段负责值与焦点，菜单只负责一次选择。用输入框定位，避免把左侧标题算进菜单宽度。
        internal sealed class SelectField<T> : BaseField<T>
        {
            private readonly List<T> _choices;
            private readonly Func<T, string> _format;
            private readonly Label _caption;
            private readonly VisualElement _box;

            internal SelectField(string label, List<T> options, T initial, Func<T, string> format)
                : this(label, options, initial, format, new VisualElement())
            {
            }

            private SelectField(string label, List<T> options, T initial, Func<T, string> format, VisualElement box)
                : base(label, box)
            {
                // 调用方可原地更新选项，索引始终对应最新列表。
                _choices = options;
                _format = format;
                _box = box;
                focusable = true;
                delegatesFocus = false;
                box.focusable = false;
                AddToClassList("yl-select");
                box.AddToClassList("yl-select-box");
                _caption = new Label { enableRichText = false, pickingMode = PickingMode.Ignore };
                _caption.AddToClassList("yl-select-caption");
                box.Add(_caption);
                YLEditorInteraction.ShowClippedText(this, _caption);
                var arrow = new YLEditorIcon("chevron-right");
                arrow.AddToClassList("yl-icon-down");
                arrow.AddToClassList("yl-select-arrow");
                box.Add(arrow);
                SetValueWithoutNotify(initial);
                BindChoiceTrigger(this, ShowChoices);
                this.AddManipulator(new Clickable(ShowChoices));
                RegisterCallback<NavigationSubmitEvent>(evt =>
                {
                    evt.StopImmediatePropagation();
                    ShowChoices();
                });
            }

            internal IReadOnlyList<T> Choices => _choices;

            internal Func<ScrollView, (VisualElement Header, VisualElement InitialFocus)> CreateHeader
            {
                private get;
                set;
            }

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


            private void ShowChoices()
            {
                if (!enabledInHierarchy || panel == null || ClassListContains(OpenClass))
                {
                    return;
                }
                Focus();
                var menu = new YLEditorMenu();
                var shown = _choices.ToArray();
                foreach (var choice in shown)
                {
                    menu.Add(_format(choice), () =>
                    {
                        // 预览刷新可能在鼠标抬起前改变行位置。旧菜单只关闭，不向新列表提交。
                        if (enabledInHierarchy && panel != null && _choices.SequenceEqual(shown))
                        {
                            value = choice;
                        }
                    }, isChecked: EqualityComparer<T>.Default.Equals(choice, value));
                }
                var (header, initialFocus) = CreateHeader?.Invoke(menu.Scroll) ?? default;
                menu.Open(this, placement: _box, header: header);
                // 原生菜单在打开时调度列表获焦，菜单头部的输入控件在它之后接手输入。
                if (initialFocus?.panel != null)
                {
                    initialFocus.schedule.Execute(initialFocus.Focus);
                }
            }
        }

        internal static void BindChoiceTrigger(VisualElement anchor, Action open)
        {
            BindTrigger(anchor);
            anchor.RegisterCallback<KeyDownEvent>(evt =>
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
                open();
            });
        }

        internal static void BindTrigger(VisualElement anchor)
        {
            anchor.AddToClassList(TriggerClass);
            YLEditorInteraction.BindPress(anchor);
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
                _menu.AddItem(itemId, isChecked, () => DispatchAfterClose(invoke));
            }

            var row = _menu.contentContainer[_menu.contentContainer.childCount - 1];
            row.AddToClassList("yl-workbench-menu-row");
            row.EnableInClassList("yl-workbench-menu-row--disabled", isDisabled);
            row.EnableInClassList("yl-workbench-menu-row--dangerous", isDangerous);
            var itemTooltip = disabledReason ?? tooltip;
            row.tooltip = itemTooltip == caption ? null : itemTooltip;
            if (!isDisabled)
            {
                YLEditorInteraction.BindPress(row);
            }

            var label = row.Q<Label>(className: GenericDropdownMenu.labelUssClassName);
            label.enableRichText = false;
            label.text = caption;
            label.AddToClassList("yl-workbench-menu-caption");
            YLEditorInteraction.ShowClippedText(row, label);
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
                // 相同限制只说明一次。若标题本身就是禁用原因，后续行也不再重复。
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

        private void DispatchAfterClose(Action invoke)
        {
            // 原生菜单在回调返回后才恢复焦点。延后一轮执行命令，避免抢走新弹窗的焦点。
            var owner = _actionOwner;
            var panel = owner?.panel;
            if (panel == null)
            {
                return;
            }
            _actionOwner = null;
            IVisualElementScheduledItem pending = null;
            pending = owner.schedule.Execute(() =>
            {
                // 命令抛错时 UI Toolkit 会跳过自动退订。先停止调度，避免重复执行已经产生副作用的操作。
                pending.Pause();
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
        }

        internal void AddSeparator()
        {
            _menu.AddSeparator("");
            _menu.contentContainer[_menu.contentContainer.childCount - 1].AddToClassList("yl-workbench-menu-separator");
        }

        internal void Open(VisualElement anchor, Vector2? pointerPosition = null, VisualElement actionOwner = null,
            VisualElement placement = null, VisualElement header = null)
        {
            var owner = actionOwner ?? anchor;
            string openClass = anchor.ClassListContains(TriggerClass) ? OpenClass : "yl-context-anchor-open";
            if (anchor.panel == null || owner.panel != anchor.panel || _menu.contentContainer.childCount == 0 ||
                anchor.ClassListContains(openClass))
            {
                return;
            }

            var scroll = Scroll;
            if (header != null)
            {
                scroll.hierarchy.Insert(0, header);
            }
            var popup = scroll.hierarchy.parent;
            popup.name = "workbench-menu";
            popup.AddToClassList("yl-workbench-menu");
            InheritStyles(popup, anchor);

            scroll.mode = ScrollViewMode.Vertical;
            scroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            float panelWidth = anchor.panel.visualTree.layout.width;
            var trigger = placement ?? anchor;
            // 右键菜单以点击位置选边，不能把整个表格的宽高当作锚点。
            Rect? pointerBounds = pointerPosition is Vector2 point ? new Rect(point, Vector2.zero) : null;
            var origin = pointerBounds ?? trigger.worldBound;
            popup.style.minWidth = Mathf.Min(Mathf.Max(MinimumWidth, origin.width), panelWidth);
            YLEditorInteraction.BindPopup(popup, anchor);
            // 原生菜单在释放指针时提交当前候选项，不区分鼠标按钮。
            popup.RegisterCallback<PointerDownEvent>(evt => IgnoreSecondaryButton(evt, evt.button),
                TrickleDown.TrickleDown);
            popup.RegisterCallback<PointerUpEvent>(evt => IgnoreSecondaryButton(evt, evt.button),
                TrickleDown.TrickleDown);
            popup.RegisterCallback<DetachFromPanelEvent>(evt =>
            {
                if (evt.target == popup)
                {
                    anchor.RemoveFromClassList(openClass);
                    owner.UnregisterCallback<DetachFromPanelEvent>(InvalidateOwner);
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

            // 锚点脱离时原生菜单会关闭。独立的命令所有者一旦脱离，即使重挂也不能提交旧菜单。
            _actionOwner = owner;
            if (owner != anchor)
            {
                owner.RegisterCallback<DetachFromPanelEvent>(InvalidateOwner);
            }
            // Unity 6 在 DropDown 内部清空 maxWidth，弹出后恢复当前面板的宽度限制。
            popup.style.maxWidth = panelWidth;
            AnchorPopup(popup, scroll, trigger, pointerBounds, header, matchWidth: placement != null);
            anchor.AddToClassList(openClass);
            if (!YLEditorInteraction.IsKeyboard(anchor))
            {
                YLEditorInteraction.Enter(popup, "yl-menu-enter");
            }

            void InvalidateOwner(DetachFromPanelEvent evt)
            {
                if (evt.target == owner)
                {
                    _actionOwner = null;
                    owner.UnregisterCallback<DetachFromPanelEvent>(InvalidateOwner);
                }
            }
        }

        private static void InheritStyles(VisualElement popup, VisualElement anchor)
        {
            // 浮层单独挂在面板根，按外到内的顺序继承样式，最近的局部主题优先。
            var ancestors = new Stack<VisualElement>();
            for (var element = anchor; element != null; element = element.hierarchy.parent)
            {
                ancestors.Push(element);
            }

            bool dark = EditorGUIUtility.isProSkin;
            foreach (var element in ancestors)
            {
                if (element.ClassListContains("yl-dark"))
                {
                    dark = true;
                }
                else if (element.ClassListContains("yl-light"))
                {
                    dark = false;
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
            YLEditorTheme.SetDark(popup, dark);
        }

        private static void AnchorPopup(VisualElement popup, ScrollView scroll, VisualElement trigger,
            Rect? pointerBounds, VisualElement header, bool matchWidth)
        {
            // 两版原生菜单都会在测量后重新限制位置。以弹层父级为坐标系，按完整内容高度选边，
            // 两侧都放不下时只占较宽的一侧，交给菜单自带的 ScrollView 滚动。
            var root = popup.panel.visualTree;
            var searchHost = header == null ? null : YLEditorInteraction.FindInputScope(trigger);
            var content = scroll.contentContainer;
            var layoutTargets = new List<VisualElement> { root, popup, scroll.contentViewport, content };
            if (header != null)
            {
                layoutTargets.Add(header);
            }
            if (!pointerBounds.HasValue)
            {
                // 父级单独移动时，输入框相对父级的矩形不变。记住整条链，脱离时树可能已经拆开。
                for (var element = trigger; element != null && element != root; element = element.hierarchy.parent)
                {
                    layoutTargets.Add(element);
                }
                // 入场的 translate 不产生布局事件，过渡结束后再对齐一次。
                root.RegisterCallback<TransitionEndEvent>(OnTransitionEnd, TrickleDown.TrickleDown);
            }
            foreach (var target in layoutTargets)
            {
                target.RegisterCallback<GeometryChangedEvent>(OnLayout);
            }
            var initialPlacement = popup.schedule.Execute(Place);
            popup.RegisterCallback<DetachFromPanelEvent>(OnDetach);

            void OnDetach(DetachFromPanelEvent evt)
            {
                if (evt.target != popup)
                {
                    return;
                }
                initialPlacement.Pause();
                popup.UnregisterCallback<DetachFromPanelEvent>(OnDetach);
                foreach (var target in layoutTargets)
                {
                    target.UnregisterCallback<GeometryChangedEvent>(OnLayout);
                }
                if (!pointerBounds.HasValue)
                {
                    root.UnregisterCallback<TransitionEndEvent>(OnTransitionEnd, TrickleDown.TrickleDown);
                }
            }

            void OnLayout(GeometryChangedEvent evt) => Place();

            void OnTransitionEnd(TransitionEndEvent evt)
            {
                if (evt.target is VisualElement parent && (parent == trigger || parent.Contains(trigger)))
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
                var panel = overlay.WorldToLocal(root.worldBound);
                if (searchHost != null)
                {
                    // 浮动窗口的面板包含原生标签栏，向上展开时首个搜索结果必须留在可点击的内容区。
                    panel.yMin = Mathf.Max(panel.yMin, overlay.WorldToLocal(searchHost.worldBound).yMin);
                }
                var bounds = overlay.WorldToLocal(pointerBounds ?? trigger.worldBound);
                float width = Mathf.Min(Mathf.Max(MinimumWidth, bounds.width), panel.width);
                popup.style.maxWidth = panel.width;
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
                float desiredHeight = MeasureMenuHeight(popup, content) + (header?.layout.height ?? 0);
                // 有固定头部时始终贴着触发字段，避免筛选结果数改变时弹层上下跳动。
                bool flip = (header != null || desiredHeight > below) && above > below;
                if (header != null)
                {
                    scroll.style.flexDirection = flip ? FlexDirection.ColumnReverse : FlexDirection.Column;
                    // 搜索头在滚动区外，按视口实际宽度避开滚动条。
                    if (scroll.contentViewport.layout.width > 0)
                    {
                        header.style.width = scroll.contentViewport.layout.width;
                    }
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
                    target.schedule.Execute(RemoveTarget);
                }
            });
            // 直接给文字按钮添加子节点会让 Unity 2022 停用其文字测量，展开期间保持锚点的树和宽度稳定。
            var host = YLEditorInteraction.FindInputScope(anchor) ?? anchor.hierarchy.parent ?? panel.visualTree;
            host.hierarchy.Add(target);
            return target;

            void HandleAnchorDetach(DetachFromPanelEvent evt)
            {
                if (evt.target == anchor)
                {
                    RemoveTarget();
                }
            }

            void RemoveTarget()
            {
                // Unity 2022 清空整页时先移除子项，再逐个派发 Detach。此时 parent 可能尚未清空。
                var parent = target.hierarchy.parent;
                if (parent != null && parent.hierarchy.IndexOf(target) >= 0)
                {
                    parent.hierarchy.Remove(target);
                }
            }
        }
#endif

        internal void OpenSearch(VisualElement anchor, string name, string hint, string emptyText)
        {
            var (header, focus) = CreateSearchHeader(Scroll, name, hint, emptyText);
            Open(anchor, header: header);
            if (focus?.panel != null)
            {
                focus.schedule.Execute(focus.Focus);
            }
        }

        // 仅供单层候选菜单使用。首项可能是占位符，不能按标题过滤同名的有效选项。
        internal static (VisualElement Header, VisualElement InitialFocus) CreateSearchHeader(
            ScrollView scroll, string name, string hint, string emptyText, int firstOption = 0)
        {
            const string FirstMatchClass = "yl-menu-first-match";
            var content = scroll.contentContainer;
            var rows = content.Children().Select(row => (Row: row, Name: row.Q<Label>(
                className: "yl-workbench-menu-caption").text)).ToArray();
            var header = new VisualElement();
            header.AddToClassList("yl-shell");
            header.AddToClassList("yl-menu-search");
            var search = YLEditorSearch.Add(header, name, hint);
            search.tooltip = hint;
            var empty = new Label(emptyText) { name = "workbench-menu-empty", pickingMode = PickingMode.Ignore };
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
                    var (row, caption) = rows[i];
                    bool matches = query.Length == 0 ||
                        (i >= firstOption && caption.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
                    // 原生键盘导航按可用性跳过候选项，仅隐藏仍会选到筛选外的条目。
                    row.SetEnabled(matches);
                    row.style.display = matches ? DisplayStyle.Flex : DisplayStyle.None;
                    if (matches && query.Length > 0)
                    {
                        firstMatch ??= row;
                    }
                }
                if (search.focusController?.focusedElement is VisualElement focus &&
                    (focus == search || search.Contains(focus)))
                {
                    firstMatch?.AddToClassList(FirstMatchClass);
                }
                empty.style.display = query.Length == 0 || firstMatch != null ? DisplayStyle.None : DisplayStyle.Flex;
                scroll.scrollOffset = Vector2.zero;
            });
            search.RegisterCallback<KeyDownEvent>(evt => NavigateSearch(evt, content,
                hasMatch: firstMatch != null, isEmpty: string.IsNullOrWhiteSpace(search.value)), TrickleDown.TrickleDown);
            return (header, search.Q<TextField>());
        }

        private static void NavigateSearch(KeyDownEvent evt, VisualElement content, bool hasMatch, bool isEmpty)
        {
            bool submit = evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter;
            if ((!submit && evt.keyCode is not (KeyCode.UpArrow or KeyCode.DownArrow or KeyCode.Escape)) ||
                !string.IsNullOrEmpty(Input.compositionString))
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
            // 清空搜索后仍可手动导航，但回车不默认提交未匹配的条目。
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
    }
}
