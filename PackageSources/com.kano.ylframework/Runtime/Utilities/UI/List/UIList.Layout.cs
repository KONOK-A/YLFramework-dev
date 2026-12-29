using UnityEngine;
using UnityEngine.UI;

namespace YLFramework.UI
{
    public sealed partial class UIList
    {
        private readonly UIListMetrics _metrics = new();
        private ScrollRect.ScrollRectEvent _scrollChanged;
        private Vector2 _lastViewport;
        private float _lastOffset;
        private int _targetIndex = -1;
        private int _arrivalFrame = -1;
        private float _duration;
        private float _elapsed;
        private float _startOffset;

        private int Axis => IsHorizontal ? 0 : 1;
        private int CrossAxis => 1 - Axis;
        private float Offset => !scrollRect ? 0f :
            IsHorizontal ? -content.anchoredPosition.x : content.anchoredPosition.y;

        private Vector2 ViewportSize
        {
            get
            {
                if (scrollRect)
                {
                    return scrollRect.viewport.rect.size;
                }
                var size = content.rect.size;
                size[Axis] = 0f;
                return size;
            }
        }

        /// <summary>请求把目标起点滚到视口前缘，在末尾按内容边界限制。动态尺寸实测后校正。</summary>
        /// <param name="index">从零开始的数据下标，无需事先创建目标实例。</param>
        /// <param name="duration">平滑定位的非负秒数，使用未缩放时间。默认零表示立即定位。</param>
        /// <returns>接受请求返回 true，越界、时长无效或缺少 ScrollRect 时返回 false。</returns>
        /// <remarks>
        /// 视口未就绪时等待有效尺寸。动态列表抵达后在下一帧复核原生布局结果，此后保留可见锚点。
        /// 手动滚动、换源、停用、清空或目标越界会中断定位。
        /// </remarks>
        public bool ScrollTo(int index, float duration = 0f)
        {
            if (!scrollRect || index < 0 || index >= Count || !IsGap(duration))
            {
                return false;
            }

            scrollRect.StopMovement();
            _targetIndex = index;
            _arrivalFrame = -1;
            _duration = duration;
            _elapsed = 0f;
            _startOffset = Offset;
            _lastOffset = _startOffset;
            RequestLayout();
            return true;
        }

        private void DetachScroll()
        {
            _scrollChanged?.RemoveListener(HandleScrollChanged);
            _scrollChanged = null;
        }

        private bool ObserveMovement()
        {
            float offset = Offset;
            if (offset == _lastOffset)
            {
                return false;
            }

            _targetIndex = -1;
            _lastOffset = offset;
            return true;
        }

        // ScrollRect 的惯性可能晚于本组件的 LateUpdate 生效，渲染前还要补齐这次位移经过的可见行。
        private void HandleScrollChanged(Vector2 _)
        {
            if (_scrollChanged != null && ObserveMovement())
            {
                RequestLayout();
            }
        }

        private void LateUpdate()
        {
            if (_source == null)
            {
                return;
            }

            bool moved = ObserveMovement();
            if (_targetIndex >= 0)
            {
                _elapsed += Time.unscaledDeltaTime;
            }
            if ((mode == UIListMode.Virtual && moved) || _targetIndex >= 0 ||
                _lastViewport != ViewportSize || UsesMeasuredSize)
            {
                RequestLayout();
            }
        }

        private void ResetLayout()
        {
            if (content && !_isDestroyed && _metrics.Length > 0f)
            {
                content.SetSizeWithCurrentAnchors((RectTransform.Axis)Axis, 0f);
                if (scrollRect)
                {
                    scrollRect.StopMovement();
                    content.anchoredPosition = Vector2.zero;
                }
            }
            _metrics.Reset(0, 1, 1, 0, 0, 0, false);
            _lastViewport = Vector2.zero;
            _lastOffset = 0f;
        }

        private void UpdateLayout(int firstDirty, int lastDirty)
        {
            // 前序监听可在集合提交后、列表收到通知前定位。保留目标，由结构通知或显式刷新重建范围。
            if (lastDirty < 0 && Count != _metrics.Count)
            {
                return;
            }

            // 拖动先改 Content，滚动通知可能晚于同帧的 RefreshItem。
            if (_targetIndex >= 0)
            {
                ObserveMovement();
            }

            if (mode == UIListMode.Virtual && _scrollChanged == null)
            {
                _scrollChanged = scrollRect.onValueChanged;
                _scrollChanged.AddListener(HandleScrollChanged);
            }

            var viewport = ViewportSize;
            bool resized = viewport != _lastViewport;
            if (lastDirty >= 0 || resized)
            {
                RecalculateLayout(viewport, firstDirty, lastDirty, resized);
            }

            int first = 0;
            int end = _metrics.Count;
            // 抵达后如数据已变，沿用本轮重建的锚点，不再用旧下标纠偏。
            if (_targetIndex >= _metrics.Count || (_arrivalFrame >= 0 && lastDirty >= 0))
            {
                _targetIndex = -1;
            }
            if (scrollRect && viewport[Axis] > 0f && _targetIndex >= 0)
            {
                float target = _metrics.ClampOffset(_metrics.Start(_targetIndex), viewport[Axis]);
                float t = _duration <= 0f ? 1f : Mathf.Clamp01(_elapsed / _duration);
                SetOffset(Mathf.SmoothStep(_startOffset, target, t));
            }
            if (mode == UIListMode.Virtual)
            {
                _metrics.Range(Offset, viewport[Axis], buffer, out first, out end);
            }

            // 固定尺寸的普通列表在单纯定位时只移动 Content，不遍历全量条目。
            if (mode == UIListMode.Virtual || UsesMeasuredSize || resized || lastDirty >= 0 || _selectionDirty)
            {
                _selectionDirty = false;
                UpdateRows(first, end, firstDirty, lastDirty);
            }
            if (_lastDirty >= 0)
            {
                return;
            }

            if (UsesMeasuredSize && MeasureRows())
            {
                // 实测后视口可能还缺条目，下一轮只补齐新范围，不重复绘制已绑定项。
                _pending = true;
            }
            else if (_targetIndex >= 0 && viewport[Axis] > 0 && _elapsed >= _duration)
            {
                // LayoutGroup 要到 Canvas 布局阶段才更新首选尺寸。只保留本次定位到下一帧，
                // 避免估算末屏实测变高后仍锚在旧首项，或把之后的内容变化持续拉回目标。
                if (!UsesMeasuredSize || (_arrivalFrame >= 0 && _arrivalFrame != Time.frameCount))
                {
                    _targetIndex = -1;
                }
                else
                {
                    _arrivalFrame = Time.frameCount;
                }
            }
            _lastOffset = Offset;
        }

        private void RecalculateLayout(Vector2 viewport, int firstDirty, int lastDirty, bool resized)
        {
            int anchor = _metrics.Anchor(Offset);
            float distance = anchor >= 0 ? Offset - _metrics.Start(anchor) : 0f;
            if (lastDirty >= 0)
            {
                anchor = RebuildKeys(anchor);
            }
            _lastViewport = viewport;
            _metrics.Reset(Count, IsGrid ? columns : 1, cellSize[Axis], spacing[Axis],
                IsHorizontal ? padding.left : padding.top, IsHorizontal ? padding.right : padding.bottom,
                UsesMeasuredSize, resized ? 0 : firstDirty, resized ? int.MaxValue : lastDirty);

            if (scrollRect)
            {
                content.SetSizeWithCurrentAnchors((RectTransform.Axis)CrossAxis, viewport[CrossAxis]);
            }
            ResizeAndRestore(anchor, distance);
        }

        private void ResizeAndRestore(int anchor, float distance)
        {
            content.SetSizeWithCurrentAnchors((RectTransform.Axis)Axis, _metrics.Length);
            if (scrollRect)
            {
                int index = Mathf.Min(anchor, _metrics.Count - 1);
                float offset = index < 0 ? 0f : _metrics.Start(index) + distance;
                SetOffset(_metrics.ClampOffset(offset, _lastViewport[Axis]));
            }
        }

        private void SetOffset(float offset)
        {
            content.anchoredPosition = IsHorizontal ? new Vector2(-offset, 0f) : new Vector2(0f, offset);
            _lastOffset = offset;
        }

        private void Position(RectTransform view, int index)
        {
            float offset = _metrics.Start(index);
            float size = _metrics.Size(index);
            int margin = IsHorizontal ? padding.vertical : padding.horizontal;
            float cross = Mathf.Max(0f, _lastViewport[CrossAxis] - margin);
            Vector2 dimensions;
            Vector2 position;
            if (IsGrid)
            {
                dimensions = cellSize;
                position = new Vector2(padding.left + index % columns * (cellSize.x + spacing.x), -offset);
            }
            else if (IsHorizontal)
            {
                dimensions = new Vector2(size, cross);
                position = new Vector2(offset, -padding.top);
            }
            else
            {
                dimensions = new Vector2(cross, size);
                position = new Vector2(padding.left, -offset);
            }
            if (view.sizeDelta != dimensions)
            {
                view.sizeDelta = dimensions;
            }
            if (view.anchoredPosition != position)
            {
                view.anchoredPosition = position;
            }
        }

        private bool MeasureRows()
        {
            int anchor = _metrics.Anchor(Offset);
            float distance = anchor >= 0 ? Offset - _metrics.Start(anchor) : 0f;
            int first = int.MaxValue;
            foreach (var pair in _rows)
            {
                float preferred = LayoutUtility.GetPreferredSize(pair.Value.View, Axis);
                if (_metrics.Measure(pair.Key, preferred))
                {
                    first = Mathf.Min(first, pair.Key);
                }
            }
            if (first == int.MaxValue)
            {
                return false;
            }
            _metrics.Recalculate(first);
            ResizeAndRestore(anchor, distance);
            return true;
        }
    }
}
