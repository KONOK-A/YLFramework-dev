using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YLFramework.Editor.Resource
{
    internal sealed class ResourceWorkbenchMenu
    {
        private const float MinimumWidth = 216;
        private const string TriggerClass = "yl-menu-trigger";
        private const string OpenClass = "yl-menu-trigger-open";
        private readonly GenericDropdownMenu _menu = new();
        private VisualElement _actionOwner;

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
                ResourceWorkbenchInteraction.ShowClippedText(this, _caption);
                box.Add(new Label("▾") { pickingMode = PickingMode.Ignore });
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
                    _caption.text = _format(newValue);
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
                    menu.Add(_format(choice), () => value = choice,
                        isChecked: EqualityComparer<T>.Default.Equals(choice, value));
                }
                menu.Open(this, placement: _box);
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
            var bounds = trigger.worldBound;
            bool isAnchored = !pointerPosition.HasValue;
            float minimum = isAnchored ? Mathf.Max(MinimumWidth, bounds.width) : MinimumWidth;
            popup.style.minWidth = Mathf.Min(minimum, panelWidth);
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

            var origin = pointerPosition is Vector2 point ? new Rect(point, Vector2.zero) : bounds;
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
            if (isAnchored)
            {
                AnchorPopup(popup, scroll, trigger, placement != null);
            }
            anchor.AddToClassList(openClass);
            if (!ResourceWorkbenchInteraction.IsKeyboard(anchor))
            {
                ResourceWorkbenchInteraction.Enter(popup, "yl-menu-enter");
            }
        }

        private static void AnchorPopup(VisualElement popup, ScrollView scroll, VisualElement trigger,
            bool matchWidth)
        {
            // 两版原生菜单都会在测量后重新限制位置。以弹层父级为坐标系，按完整内容高度选边，
            // 两侧都放不下时只占较宽的一侧，交给菜单自带的 ScrollView 滚动。
            var dialog = trigger.hierarchy.parent;
            while (dialog != null && !dialog.ClassListContains("yl-entry-edit-dialog"))
            {
                dialog = dialog.hierarchy.parent;
            }
            var content = scroll.contentContainer;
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
                var bounds = overlay.WorldToLocal(trigger.worldBound);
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
                float desiredHeight = MeasureMenuHeight(popup, content);
                bool flip = desiredHeight > below && above > below;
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
