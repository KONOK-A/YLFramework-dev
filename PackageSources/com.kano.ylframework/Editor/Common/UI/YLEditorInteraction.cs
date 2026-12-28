using System;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.UIElements;

namespace YLFramework.Editor.Common
{
    /// <summary>在各自面板内处理输入方式、焦点、按压与虚拟列表的视觉反馈。</summary>
    internal static class YLEditorInteraction
    {
        private const string InputScope = "yl-input-scope";
        private const string Keyboard = "yl-focus-keyboard";
        private const string Pointer = "yl-input-pointer";
        private const string Reduced = "yl-reduced-motion";
        private const string Pressed = "yl-is-pressed";
        private const string PressTarget = "yl-press-target";
        private const string CollectionFocus = "yl-collection-focused";
        private static readonly ConditionalWeakTable<VisualElement, Entrance> _entrances = new();

        // 悬停时按最新布局补全文字。选项说明与全文一起显示，缩写已有全文时直接使用该提示。
        internal static void ShowClippedText(VisualElement owner, TextElement caption, bool tooltipIncludesFullText = false)
        {
            caption.displayTooltipWhenElided = false;
            owner.RegisterCallback<TooltipEvent>(evt =>
            {
                // 可折叠行内的独立按钮需要自己的操作提示，不能被长标题抢走。
                if (evt.target is Button action && action != owner && !string.IsNullOrEmpty(action.tooltip))
                {
                    return;
                }

                var hint = owner.tooltip;
                // 复用行可能把完整值同时用作标题和提示。完整可见时不弹，截断时只补一遍。
                if (!string.IsNullOrEmpty(hint) && hint == caption.text)
                {
                    bool clipped = IsClipped(caption);
#if !UNITY_6000_0_OR_NEWER
                    // Unity 2022 会在不可取消的默认动作中再次读取目标的 tooltip。仅去掉重复的原生提示，
                    // 标题仍由 caption 持有，变窄时可重新测量并显示。
                    if (!clipped && evt.target == owner)
                    {
                        owner.tooltip = string.Empty;
                    }
#endif
                    evt.tooltip = clipped ? hint : string.Empty;
                }
                else
                {
                    if ((tooltipIncludesFullText && !string.IsNullOrEmpty(hint)) || !IsClipped(caption))
                    {
                        return;
                    }
                    evt.tooltip = string.IsNullOrEmpty(hint) ? caption.text : caption.text + "\n" + hint;
                }
                evt.rect = owner.worldBound;
                evt.StopImmediatePropagation();
            }, TrickleDown.TrickleDown);
        }

        private static bool IsClipped(TextElement caption)
        {
            if (caption.isElided)
            {
                return true;
            }

            // Unity 2022 切换选中粗体后，宽度未变的省略文本有时会丢失 isElided。只在请求提示时核对。
            var style = caption.resolvedStyle;
            if (style.textOverflow != TextOverflow.Ellipsis || style.whiteSpace != WhiteSpace.NoWrap)
            {
                return false;
            }

            var width = caption.MeasureTextSize(caption.text, float.NaN, VisualElement.MeasureMode.Undefined,
                float.NaN, VisualElement.MeasureMode.Undefined).x;
            return width > caption.contentRect.width + 1f;
        }

        internal static bool IsKeyboard(VisualElement element) => HasAncestorClass(element, Keyboard);

        internal static bool IsPointer(VisualElement element) => HasAncestorClass(element, Pointer);

        internal static bool IsReduced(VisualElement element) => HasAncestorClass(element, Reduced);

        private static bool HasAncestorClass(VisualElement element, string className)
        {
            for (; element != null; element = element.hierarchy.parent)
            {
                if (element.ClassListContains(className))
                {
                    return true;
                }
            }
            return false;
        }

        internal static void BindWindow(VisualElement root) => BindInput(root, root);

        internal static void UseKeyboard(VisualElement element)
        {
            var scope = FindInputScope(element);
            if (scope != null)
            {
                SetInput(scope, isKeyboard: true, isPointer: false);
            }
        }

        internal static VisualElement FindInputScope(VisualElement element)
        {
            while (element != null && !element.ClassListContains(InputScope))
            {
                element = element.hierarchy.parent;
            }
            return element;
        }

        internal static void BindPopup(VisualElement popup, VisualElement anchor)
        {
            // 弹出菜单挂在面板根下，无法从锚点继承输入状态。先同步一次，随后在菜单内切换输入方式时一并更新原窗口。
            InheritInput(popup, anchor);
            BindInput(popup, FindInputScope(anchor) ?? popup);
        }

        // 独立 PopupWindow 已有自己的输入监听器，只需继承开启时的输入方式和动效偏好。
        internal static void InheritInput(VisualElement popup, VisualElement anchor)
        {
            SetInput(popup, IsKeyboard(anchor), IsPointer(anchor));
            popup.EnableInClassList(Reduced, IsReduced(anchor));
        }

        private static void BindInput(VisualElement scope, VisualElement owner)
        {
            if (scope.ClassListContains(InputScope))
            {
                return;
            }
            scope.AddToClassList(InputScope);
            VisualElement pressed = null;
            scope.RegisterCallback<PointerDownEvent>(evt =>
            {
                Update(false, evt.pointerType == UnityEngine.UIElements.PointerType.mouse);
                ClearPress();
                if (evt.button != 0)
                {
                    return;
                }
                pressed = FindPressTarget(evt.target as VisualElement) ??
                    FindPressTarget(scope.panel?.Pick((Vector2)evt.position));
                if (pressed != null)
                {
                    pressed.AddToClassList(Pressed);
                    pressed.RegisterCallback<DetachFromPanelEvent>(OnTargetDetached);
                    pressed.RegisterCallback<PointerLeaveEvent>(OnTargetLeave);
                }
            }, TrickleDown.TrickleDown);
            // 拖出控件或失去指针捕获时未必收到松开事件。按压外观随捕获、焦点和控件生命周期一同结束。
            scope.RegisterCallback<PointerUpEvent>(_ => ClearPress(), TrickleDown.TrickleDown);
            scope.RegisterCallback<PointerCancelEvent>(_ => ClearPress(), TrickleDown.TrickleDown);
            scope.RegisterCallback<PointerCaptureOutEvent>(evt =>
            {
                if (pressed != null && evt.target is VisualElement target && (target == pressed || pressed.Contains(target)))
                {
                    ClearPress();
                }
            }, TrickleDown.TrickleDown);
            scope.RegisterCallback<FocusOutEvent>(evt =>
            {
                if (pressed != null && evt.target is VisualElement target && (target == pressed || pressed.Contains(target)) &&
                    (evt.relatedTarget is not VisualElement next || (next != pressed && !pressed.Contains(next))))
                {
                    ClearPress();
                }
            }, TrickleDown.TrickleDown);
            scope.RegisterCallback<NavigationMoveEvent>(_ => Update(true), TrickleDown.TrickleDown);
            scope.RegisterCallback<NavigationSubmitEvent>(_ => Update(true), TrickleDown.TrickleDown);
            scope.RegisterCallback<NavigationCancelEvent>(_ => CancelPress(), TrickleDown.TrickleDown);
            scope.RegisterCallback<KeyDownEvent>(evt =>
            {
                switch (evt.keyCode)
                {
                    case KeyCode.Escape:
                        CancelPress();
                        break;
                    case KeyCode.Tab:
                    case KeyCode.LeftArrow:
                    case KeyCode.RightArrow:
                    case KeyCode.UpArrow:
                    case KeyCode.DownArrow:
                    case KeyCode.F2:
                    case KeyCode.F10:
                    case KeyCode.Menu:
                    case KeyCode.Delete:
                    case KeyCode.Return:
                    case KeyCode.KeypadEnter:
                        Update(true);
                        break;
                    case KeyCode.Space:
                        if (evt.target is Button or Toggle ||
                            evt.target is VisualElement target && target.ClassListContains("yl-tab-key-target"))
                        {
                            Update(true);
                        }
                        break;
                }
            }, TrickleDown.TrickleDown);
            scope.RegisterCallback<DetachFromPanelEvent>(evt =>
            {
                if (evt.target == scope)
                {
                    ClearPress();
                    SetInput(scope, isKeyboard: false, isPointer: false);
                }
            });

            VisualElement FindPressTarget(VisualElement hit)
            {
                if (hit == null || !scope.Contains(hit))
                {
                    return null;
                }
                for (var element = hit; element != scope; element = element.hierarchy.parent)
                {
                    if (element.ClassListContains(PressTarget) || element.ClassListContains("unity-base-popup-field") ||
                        element.ClassListContains("unity-enum-field") || element.ClassListContains("unity-object-field__selector"))
                    {
                        return element.enabledInHierarchy ? element : null;
                    }
                }
                return null;
            }

            void OnTargetDetached(DetachFromPanelEvent evt)
            {
                if (evt.target == pressed)
                {
                    ClearPress();
                }
            }

            void OnTargetLeave(PointerLeaveEvent evt)
            {
                if (evt.target == pressed)
                {
                    ClearPress();
                }
            }

            void CancelPress()
            {
                ClearPress();
                Update(true);
            }

            void ClearPress()
            {
                if (pressed == null)
                {
                    return;
                }
                pressed.RemoveFromClassList(Pressed);
                pressed.UnregisterCallback<DetachFromPanelEvent>(OnTargetDetached);
                pressed.UnregisterCallback<PointerLeaveEvent>(OnTargetLeave);
                pressed = null;
            }

            void Update(bool isKeyboard, bool isPointer = false)
            {
                SetInput(scope, isKeyboard, isPointer);
                if (owner != scope && owner.panel != null)
                {
                    SetInput(owner, isKeyboard, isPointer);
                }
            }
        }

        private static void SetInput(VisualElement scope, bool isKeyboard, bool isPointer)
        {
            scope.EnableInClassList(Keyboard, isKeyboard);
            scope.EnableInClassList(Pointer, isPointer);
        }

        internal static void BindColumnLayout(VisualElement viewport, Action<float> updateColumns)
        {
            // Unity 2022 在本轮布局里仍会按原列索引派发表头尺寸事件。等派发完成后再切换可见列。
            var update = viewport.schedule.Execute(() =>
            {
                // 隐藏页的宽度为零，保留上次列布局，避免重新显示时先复用已失效的行。
                if (viewport.layout.width > 0)
                {
                    updateColumns(viewport.layout.width);
                }
            });
            update.Pause();
            viewport.RegisterCallback<GeometryChangedEvent>(_ => update.ExecuteLater(0));
        }

        internal static void RevealSelectedItem(BaseListView list)
        {
            int index = list.selectedIndex;
            if (index < 0)
            {
                return;
            }

            // Unity 2022 在不足两行高的视口按索引滚动会切掉行首。已生成的行按实际边界露出。
            var row = list.GetRootElementForIndex(index);
            if (row != null)
            {
                list.Q<ScrollView>().ScrollTo(row);
            }
            else
            {
                list.ScrollToItem(index);
            }
        }

        internal static void BindCollection(VisualElement list)
        {
            const string Selectable = "yl-selectable-list";
            if (list.ClassListContains(Selectable))
            {
                return;
            }
            list.AddToClassList(Selectable);
            // 焦点和拖放提示覆盖列表，不挤占表头、滚动条或虚拟行的布局空间。
            var outline = new VisualElement { pickingMode = PickingMode.Ignore };
            outline.AddToClassList("yl-list-outline");
            list.hierarchy.Add(outline);
            list.RegisterCallback<FocusInEvent>(_ => list.AddToClassList(CollectionFocus));
            list.RegisterCallback<FocusOutEvent>(evt =>
            {
                var next = evt.relatedTarget as VisualElement;
                list.EnableInClassList(CollectionFocus, next == list || (next != null && list.Contains(next)));
            });
            list.RegisterCallback<DetachFromPanelEvent>(evt =>
            {
                if (evt.target == list)
                {
                    list.RemoveFromClassList(CollectionFocus);
                }
            });
        }

        // Unity 2022 可能将抬起事件发给捕获指针的列表。两次都从实际指针位置找行，
        // 并在列表自身处理右键前保留已有多选。虚拟行换绑后不沿用上次按压。
        internal static void BindRowMenu(BaseVerticalCollectionView list,
            Func<VisualElement, (int Slot, int Binding)> resolve, Action<int, Vector2> show)
        {
            (VisualElement Element, int Slot, int Binding)? pressed = null;
            list.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button == 1)
                {
                    pressed = Hit(evt);
                    evt.StopImmediatePropagation();
                }
            }, TrickleDown.TrickleDown);
            list.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (evt.button != 1)
                {
                    return;
                }
                var original = pressed;
                pressed = null;
                evt.StopImmediatePropagation();
                if (original is { } down && down == Hit(evt))
                {
                    show(down.Slot, evt.position);
                }
            }, TrickleDown.TrickleDown);
            list.RegisterCallback<PointerCancelEvent>(_ => pressed = null);
            list.RegisterCallback<DetachFromPanelEvent>(_ => pressed = null);

            (VisualElement, int, int) Hit(IPointerEvent evt)
            {
                var hit = list.panel.Pick(evt.position) ?? (evt as EventBase)?.target as VisualElement;
                var (slot, binding) = resolve(hit);
                return (hit, slot, binding);
            }
        }

        internal static void BindPress(VisualElement target) => target.AddToClassList(PressTarget);

        internal static void Enter(VisualElement element, string initialClass) =>
            _entrances.GetValue(element, target => new Entrance(target)).Begin(initialClass);

        internal static void CancelEnter(VisualElement element, string initialClass)
        {
            if (_entrances.TryGetValue(element, out var entrance))
            {
                entrance.Cancel(initialClass);
            }
        }

        private sealed class Entrance
        {
            private readonly VisualElement _element;
            private IVisualElementScheduledItem _pending;
            private string _initialClass;

            internal Entrance(VisualElement element)
            {
                _element = element;
                element.RegisterCallback<AttachToPanelEvent>(evt =>
                {
                    if (evt.target == element && _initialClass != null)
                    {
                        Start();
                    }
                });
                element.RegisterCallback<DetachFromPanelEvent>(evt =>
                {
                    if (evt.target == element)
                    {
                        Cancel(_initialClass);
                    }
                });
            }

            internal void Begin(string initialClass)
            {
                Cancel(_initialClass);
                _initialClass = initialClass;
                if (_element.panel != null)
                {
                    Start();
                }
            }

            private void Start()
            {
                if (!IsPointer(_element) || IsReduced(_element))
                {
                    Cancel(_initialClass);
                    return;
                }
                _element.AddToClassList(_initialClass);
                // 首次挂载之前没有已解析的起始值，跨一次面板样式更新再启动过渡。
                _pending = _element.schedule.Execute(() =>
                    _pending = _element.schedule.Execute(() => Cancel(_initialClass)));
            }

            internal void Cancel(string initialClass)
            {
                if (initialClass == null || _initialClass != initialClass)
                {
                    return;
                }
                _pending?.Pause();
                _pending = null;
                _element.RemoveFromClassList(initialClass);
                _initialClass = null;
            }
        }
    }
}
