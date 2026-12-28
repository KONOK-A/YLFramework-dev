using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace YLFramework.Editor.Common
{
    /// <summary>双栏编辑区。窗口持有分栏比例和当前页，窄窗只显示对应一栏。</summary>
    internal sealed class YLEditorSplit : TwoPaneSplitView
    {
        private const float MinRightWidth = 350f;
        private const float DividerSpace = 8f;
        private const string Dragging = "yl-split-dragging";
        private readonly SplitWindow _window;
        private readonly float _compactWidth;
        private readonly float _minLeftWidth;
        private readonly VisualElement _handle;
        private bool _showDetails;
        private bool _useLeft;
        private bool _useRight;

        internal YLEditorSplit(SplitWindow window, float compactWidth = 582f, float minLeftWidth = 224f)
            : base(0, minLeftWidth, TwoPaneSplitViewOrientation.Horizontal)
        {
            _window = window;
            _compactWidth = compactWidth;
            _minLeftWidth = minLeftWidth;
            name = "yl-editor-split";
            AddToClassList("yl-workbench-split");
            Left.AddToClassList("yl-pane");
            Right.AddToClassList("yl-pane");
            Left.style.minWidth = minLeftWidth;
            Right.style.minWidth = MinRightWidth;
#if !UNITY_6000_0_OR_NEWER
            // 2022 的第二栏向右偏移一个分隔线宽度。
            Right.style.marginRight = 1;
#endif
            Add(Left);
            Add(Right);
            _handle = this.Q(className: "unity-two-pane-split-view__dragline-anchor");
            BindDivider(_handle, Left, width =>
            {
                if (!IsCompact && layout.width > 0)
                {
                    _window.HorizontalSplitPercent = ClampWidth(width) / layout.width;
                    SyncRatio();
                }
            });
            RegisterCallback<GeometryChangedEvent>(HandleGeometry);
        }

        internal VisualElement Left { get; } = new() { name = "yl-split-left" };
        internal VisualElement Right { get; } = new() { name = "yl-split-right" };
        internal bool IsCompact
        {
            get; private set;
        }
        internal event Action<bool> CompactChanged;

        internal void ShowDetails(bool showDetails)
        {
            if (_showDetails == showDetails)
            {
                return;
            }
            _showDetails = showDetails;
            if (IsCompact)
            {
                UnCollapse();
                CollapseChild(_showDetails ? 0 : 1);
            }
        }

        private void HandleGeometry(GeometryChangedEvent evt)
        {
            if (evt.newRect.width <= 0)
            {
                return;
            }
            bool compact = evt.newRect.width < _compactWidth;
            if (compact != IsCompact)
            {
                IsCompact = compact;
                if (compact)
                {
                    Left.style.minWidth = Right.style.minWidth = 0;
                    CollapseChild(_showDetails ? 0 : 1);
                }
                else
                {
                    Left.style.minWidth = _minLeftWidth;
                    Right.style.minWidth = MinRightWidth;
                    UnCollapse();
                }
                CompactChanged?.Invoke(compact);
            }
            SyncRatio();
        }

        // 只有实际拖动才改变序列化值。调整窗口大小时临时限制可见宽度。
        internal void SyncRatio()
        {
            if (!IsCompact && !IsDragging(_handle) && layout.width > 0)
            {
                float width = ClampWidth(layout.width * _window.HorizontalSplitPercent);
                Left.style.width = width;
                _handle.style.left = width;
            }
        }

        private float ClampWidth(float width) =>
            Mathf.Clamp(width, _minLeftWidth, layout.width - DividerSpace - MinRightWidth);

        internal static bool IsDragging(VisualElement handle) => handle.ClassListContains(Dragging);

        // 原生分隔条负责左键捕获和布局。窗口只在真实拖动松开时持久化宽度，取消时还原临时布局。
        internal static void BindDivider(VisualElement handle, VisualElement left, Action<float> commit)
        {
            float startWidth = 0;
            VisualElement keyTarget = null;
            handle.RegisterCallback<PointerCaptureEvent>(evt =>
            {
                if (evt.target != handle || evt.pointerId != PointerId.mousePointerId)
                {
                    return;
                }
                startWidth = left.style.width.value.value;
                handle.AddToClassList(Dragging);
                keyTarget = handle.panel.visualTree;
                keyTarget.RegisterCallback<KeyDownEvent>(HandleKey, TrickleDown.TrickleDown);
            });
            handle.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (evt.button == 0 && evt.pointerId == PointerId.mousePointerId)
                {
                    Finish(released: true);
                }
            }, TrickleDown.TrickleDown);
            handle.RegisterCallback<PointerCaptureOutEvent>(_ => Finish(false));
            handle.RegisterCallback<PointerCancelEvent>(_ => Finish(false));
            handle.RegisterCallback<DetachFromPanelEvent>(_ => Finish(false));
            handle.RegisterCallback<PointerMoveEvent>(evt =>
            {
                // Esc 后仍需让 Unity 在松键时结束原生捕获，期间不再应用拖动位移。
                if (keyTarget == null && handle.HasPointerCapture(evt.pointerId))
                {
                    evt.StopImmediatePropagation();
                }
            }, TrickleDown.TrickleDown);

            void HandleKey(KeyDownEvent evt)
            {
                if (evt.keyCode != KeyCode.Escape)
                {
                    return;
                }
                Finish(released: false);
                evt.StopImmediatePropagation();
            }

            void Finish(bool released)
            {
                if (keyTarget == null)
                {
                    return;
                }
                keyTarget.UnregisterCallback<KeyDownEvent>(HandleKey, TrickleDown.TrickleDown);
                keyTarget = null;
                handle.RemoveFromClassList(Dragging);
                float width = left.style.width.value.value;
                if (released && Mathf.Abs(width - startWidth) > 0.5f)
                {
                    commit(width);
                    return;
                }
                left.style.width = startWidth;
                handle.style.left = startWidth;
            }
        }

        // 只由派生窗口的 OnGUI 调度。覆盖某一侧而未调 base 时，让出这一侧给外部绘制。
        internal void DrawExtensions(Action<Rect> drawLeft, Action<Rect> drawRight)
        {
            if (panel == null || !(layout.width > 0))
            {
                return;
            }
            SyncRatio();
            var root = _window.rootVisualElement;
            if (!IsCompact || !_showDetails)
            {
                _useLeft = false;
                drawLeft(root.WorldToLocal(Left.worldBound));
                Left.visible = _useLeft;
            }
            if (!IsCompact || _showDetails)
            {
                _useRight = false;
                drawRight(root.WorldToLocal(Right.worldBound));
                Right.visible = _useRight;
            }
            if (!Left.visible || !Right.visible)
            {
                // Unity 的窗口 OnGUI 位于根元素下方。保留接管侧的占位，放行该区域的绘制和输入。
                root.style.backgroundColor = Color.clear;
                style.backgroundColor = Color.clear;
                root.pickingMode = contentContainer.pickingMode = pickingMode = PickingMode.Ignore;
            }
        }

        internal void UseLeft() => _useLeft = true;
        internal void UseRight() => _useRight = true;
    }
}
