using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace YLFramework.Editor.Common
{
    /// <summary>固定行高列表与树的窗口内重排手势。只传递可见行和插入点，业务方依据起拖身份核对能否提交。</summary>
    internal sealed class YLEditorReorder : IDisposable
    {
        private readonly BaseVerticalCollectionView _view;
        private readonly Func<int, bool> _begin;
        private readonly Func<int, bool> _accepts;
        private readonly Action<int> _commit;
        private readonly ScrollView _scroll;
        private readonly VisualElement _line = new() { pickingMode = PickingMode.Ignore };
        private Label _rejection;
        private int _pressedRow = -1;
        private bool _dragging;
        private Vector2 _press;
        private Vector2 _dragPoint;
        private IVisualElementScheduledItem _edgeScroll;
        private double _lastScrollTime;

        internal YLEditorReorder(BaseVerticalCollectionView view, Func<int, bool> begin,
            Func<int, bool> accepts, Action<int> commit)
        {
            _view = view;
            _begin = begin;
            _accepts = accepts;
            _commit = commit;
            _scroll = view.Q<ScrollView>();
            _line.AddToClassList("yl-insertion-line");
            _line.style.display = DisplayStyle.None;
            view.hierarchy.Add(_line);
            view.RegisterCallback<PointerDownEvent>(OnPress, TrickleDown.TrickleDown);
            view.RegisterCallback<PointerMoveEvent>(OnMove, TrickleDown.TrickleDown);
            view.RegisterCallback<PointerUpEvent>(OnRelease, TrickleDown.TrickleDown);
            view.RegisterCallback<PointerCaptureOutEvent>(OnCaptureLost);
            view.RegisterCallback<FocusOutEvent>(OnFocusOut);
            view.RegisterCallback<PointerCancelEvent>(OnCancel);
            view.RegisterCallback<DetachFromPanelEvent>(OnDetach);
            view.RegisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown);
        }

        // 多选及普通点击留给原生列表，达到起拖距离才接手指针。
        private void OnPress(PointerDownEvent evt)
        {
            if (evt.button == 0 && evt.pointerId == PointerId.mousePointerId && evt.clickCount == 1)
            {
                _press = evt.position;
                _pressedRow = HitRow(_press, out _);
            }
        }

        private void OnMove(PointerMoveEvent evt)
        {
            if (_pressedRow < 0 || evt.pointerId != PointerId.mousePointerId)
            {
                return;
            }
            if ((evt.pressedButtons & 1) == 0)
            {
                Cancel();
                return;
            }
            Vector2 point = evt.position;
            if (!_dragging)
            {
                if ((point - _press).sqrMagnitude < 25)
                {
                    return;
                }
                if (!_view.enabledInHierarchy || !_begin(_pressedRow))
                {
                    Cancel();
                    return;
                }
                _dragging = true;
                _view.CapturePointer(evt.pointerId);
            }

            evt.StopImmediatePropagation();
            _dragPoint = point;
            if (UpdateInsertion() && EdgeSpeed() != 0)
            {
                if (_edgeScroll?.isActive != true)
                {
                    _lastScrollTime = UnityEditor.EditorApplication.timeSinceStartup;
                    _edgeScroll ??= _view.schedule.Execute(ScrollEdge).Every(16);
                    _edgeScroll.Resume();
                }
            }
            else
            {
                _edgeScroll?.Pause();
            }
        }

        private bool UpdateInsertion()
        {
            int insertion = InsertionAt(_dragPoint, out float y);
            bool valid = insertion >= 0 && _accepts(insertion);
            // 校验可能因来源变更而重建列表并取消本次拖动。
            if (!_dragging)
            {
                return false;
            }

            _line.style.display = valid ? DisplayStyle.Flex : DisplayStyle.None;
            if (valid)
            {
                _line.style.top = y - _view.worldBound.yMin - 1;
            }
            ShowRejection(!valid && _scroll.contentViewport.worldBound.Contains(_dragPoint));
            return valid;
        }

        private float EdgeSpeed()
        {
            var area = _scroll.contentViewport.worldBound;
            float band = Mathf.Min(_view.fixedItemHeight, area.height * .25f);
            if (band <= 0 || _scroll.verticalScroller.highValue <= 0 || !area.Contains(_dragPoint))
            {
                return 0;
            }
            float bottom = Mathf.Clamp01(1 - (area.yMax - _dragPoint.y) / band);
            float top = Mathf.Clamp01(1 - (_dragPoint.y - area.yMin) / band);
            return (bottom - top) * _view.fixedItemHeight * 12;
        }

        // 鼠标静止时没有移动事件。每次滚动前核对权限与来源，滚动后按当前虚拟行重新找落点。
        private void ScrollEdge()
        {
            if (!_dragging || !_view.enabledInHierarchy || !_view.HasPointerCapture(PointerId.mousePointerId))
            {
                Cancel();
                return;
            }

            float speed = EdgeSpeed();
            if (speed == 0 || !UpdateInsertion())
            {
                _edgeScroll.Pause();
                return;
            }

            double now = UnityEditor.EditorApplication.timeSinceStartup;
            float elapsed = Mathf.Clamp((float)(now - _lastScrollTime), 0, .05f);
            _lastScrollTime = now;
            float limit = _scroll.verticalScroller.highValue;
            float y = Mathf.Clamp(_scroll.scrollOffset.y + speed * elapsed, 0, limit);
            _scroll.scrollOffset = new Vector2(_scroll.scrollOffset.x, y);
            if (!UpdateInsertion() || (speed < 0 ? y <= 0 : y >= limit))
            {
                _edgeScroll.Pause();
            }
        }

        private void OnFocusOut(FocusOutEvent evt)
        {
            if (evt.relatedTarget is not VisualElement next || (next != _view && !_view.Contains(next)))
            {
                Cancel();
            }
        }

        private void ShowRejection(bool visible)
        {
            if (visible && _rejection == null)
            {
                _rejection = new Label("此处不可放置") { pickingMode = PickingMode.Ignore };
                _rejection.AddToClassList("yl-drop-rejected");
                _view.hierarchy.Add(_rejection);
            }
            if (_rejection != null)
            {
                _rejection.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            }
        }

        private void OnRelease(PointerUpEvent evt)
        {
            if (evt.button != 0 || evt.pointerId != PointerId.mousePointerId)
            {
                return;
            }
            if (!_dragging)
            {
                _pressedRow = -1;
                return;
            }

            evt.StopImmediatePropagation();
            int insertion = InsertionAt(evt.position, out _);
            Cancel();
            if (_view.enabledInHierarchy && insertion >= 0 && _accepts(insertion))
            {
                _commit(insertion);
            }
        }

        private int RowCount => _view.itemsSource?.Count ?? 0;

        private int HitRow(Vector2 point, out Rect bounds)
        {
            bounds = default;
            if (!_scroll.contentViewport.worldBound.Contains(point))
            {
                return -1;
            }
            // 逐行像素取整会交替出现一高一矮。用整列高度定位，再按实际行边界核实。
            var content = _scroll.contentContainer;
            if (RowCount == 0 || !(content.layout.height > 0))
            {
                return -1;
            }
            float step = content.layout.height > _scroll.contentViewport.layout.height
                ? content.layout.height / RowCount : _view.fixedItemHeight;
            int index = Mathf.FloorToInt(content.WorldToLocal(point).y / step);
            for (int i = Math.Max(0, index - 1); i <= Math.Min(RowCount - 1, index + 1); i++)
            {
                var row = _view.GetRootElementForIndex(i);
                if (row != null && row.worldBound.Contains(point))
                {
                    bounds = row.worldBound;
                    return i;
                }
            }
            return -1;
        }

        private int InsertionAt(Vector2 point, out float y)
        {
            int index = HitRow(point, out var bounds);
            if (index >= 0)
            {
                bool below = point.y >= bounds.center.y;
                y = below ? bounds.yMax : bounds.yMin;
                return below ? index + 1 : index;
            }

            y = 0;
            if (RowCount > 0 && _scroll.contentViewport.worldBound.Contains(point) &&
                _view.GetRootElementForIndex(RowCount - 1) is { } last && point.y >= last.worldBound.yMax)
            {
                y = last.worldBound.yMax;
                return RowCount;
            }
            return -1;
        }

        private void OnKey(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Escape && _dragging)
            {
                Cancel();
                evt.StopPropagation();
            }
        }

        private void OnCaptureLost(PointerCaptureOutEvent evt)
        {
            if (evt.target == _view)
            {
                Cancel();
            }
        }

        private void OnDetach(DetachFromPanelEvent evt) => Cancel();

        private void OnCancel(PointerCancelEvent evt) => Cancel();

        internal void Cancel()
        {
            _pressedRow = -1;
            if (!_dragging)
            {
                return;
            }
            _dragging = false;
            _edgeScroll?.Pause();
            _line.style.display = DisplayStyle.None;
            ShowRejection(false);
            if (_view.HasPointerCapture(PointerId.mousePointerId))
            {
                _view.ReleasePointer(PointerId.mousePointerId);
            }
        }

        public void Dispose()
        {
            Cancel();
            _view.UnregisterCallback<PointerDownEvent>(OnPress, TrickleDown.TrickleDown);
            _view.UnregisterCallback<PointerMoveEvent>(OnMove, TrickleDown.TrickleDown);
            _view.UnregisterCallback<PointerUpEvent>(OnRelease, TrickleDown.TrickleDown);
            _view.UnregisterCallback<PointerCaptureOutEvent>(OnCaptureLost);
            _view.UnregisterCallback<FocusOutEvent>(OnFocusOut);
            _view.UnregisterCallback<PointerCancelEvent>(OnCancel);
            _view.UnregisterCallback<DetachFromPanelEvent>(OnDetach);
            _view.UnregisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown);
            _line.RemoveFromHierarchy();
            _rejection?.RemoveFromHierarchy();
        }
    }
}
