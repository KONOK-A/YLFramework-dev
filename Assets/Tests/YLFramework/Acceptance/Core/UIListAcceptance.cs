using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using YLFramework.Binding;
using YLFramework.UI;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace YLFramework.Core.Tests
{
    /// <summary>在同一已打开的窗口中使用相同数据和条目，验证真实点击并记录列表的同步调用与整帧分配。</summary>
    internal static class UIListAcceptance
    {
        private const int SampleFrames = 8;
        private const float RowHeight = 48f;
        private const float Stride = RowHeight + 6f;
        private const int Buffer = 1;

        internal static IEnumerator Run(UIList normal, UIList virtualList, Action<Vector2, bool> queueMouse, int round)
        {
            bool held = false;
            Vector2 position = default;
            void Send(Vector2 point, bool down)
            {
                position = point;
                held = down;
                queueMouse(point, down);
            }

            try
            {
                Canvas.ForceUpdateCanvases();
                var all = new Probe(normal, isVirtual: false);
                var window = new Probe(virtualList, isVirtual: true);
                Require(all.Viewport.rect.size == window.Viewport.rect.size && all.Viewport.rect.height > 0,
                    "列表视口应有相同的有效尺寸");
                Debug.Log($"UI34 LIST start round={round} unity={Application.unityVersion} backend={Backend} " +
                    $"viewport={all.Viewport.rect.size} row={RowHeight} stride={Stride} buffer={Buffer} " +
                    "cpu=sync-api-including-draw gc=whole-player-frame");
                int[] sizes = Application.isEditor ? new[] { 10 } : new[] { 10, 100, 1000, 10000 };
                foreach (int count in sizes)
                {
                    long start = Stopwatch.GetTimestamp();
                    var data = CreateData(count);
                    double build = MillisecondsSince(start);
                    Debug.Log($"UI34 LIST round={round} n={count} dataMs={build:F3}");
                    if (count <= 1000)
                    {
                        yield return Measure(all, data, round);
                    }
                    yield return Measure(window, data, round);
                }
                if (!Application.isEditor)
                {
                    VerifyLargeIndices(window, round);
                }

                yield return VerifyDelayedIcons(normal);
                yield return VerifyDelayedIcons(virtualList);
                Debug.Log($"UI34 LIST delayed icons pass round={round}");
                yield return VerifyPointer(all, Send, round);
                yield return VerifyPointer(window, Send, round);
            }
            finally
            {
                try
                {
                    if (held)
                    {
                        queueMouse(position, false);
                    }
                }
                finally
                {
                    try
                    {
                        normal.Clear();
                    }
                    finally
                    {
                        virtualList.Clear();
                    }
                }
            }
            Debug.Log($"UI34 LIST pass round={round}");
        }

#if UNITY_EDITOR
        private const string Backend = "Editor";
#elif ENABLE_IL2CPP
        private const string Backend = "IL2CPP";
#else
        private const string Backend = "Mono";
#endif

        private static BindableList<int> CreateData(int count)
        {
            var values = new List<int>(count);
            for (int i = 0; i < count; i++)
            {
                values.Add(i);
            }
            return new BindableList<int>(values);
        }

        private static IEnumerator Measure(Probe probe, BindableList<int> data, int round)
        {
            var list = probe.List;
            int count = data.Count;
            int before = list.CreatedCount;
            long start = Stopwatch.GetTimestamp();
            list.Bind(data, probe.Draw);
            double bind = MillisecondsSince(start);
            int created = list.CreatedCount;
            int initial = list.ActiveCount;
            probe.CheckRow(0, data[0]);
            Require(list.Count == count && list.ScrollTo(count - 1), "绑定后应能按数据下标定位末项");
            probe.CheckRow(count - 1, data[count - 1]);
            Require(list.ScrollTo(0), "能从末项返回首项");
            yield return null;

            start = Stopwatch.GetTimestamp();
            list.Refresh();
            double refresh = MillisecondsSince(start);
            Require(list.CreatedCount == created, "固定视口的首尾往返与同规模刷新应复用已创建条目");
            start = Stopwatch.GetTimestamp();
            using (data.BeginBatchScope())
            {
                data[0] = -1;
                data[count - 1] = -2;
            }
            double batch = MillisecondsSince(start);
            probe.CheckRow(0, -1);
            list.ScrollTo(count - 1);
            probe.CheckRow(count - 1, -2);
            list.ScrollTo(0);
            if (count == 10)
            {
                data.Insert(0, -3);
                probe.CheckRow(0, -3);
                data.RemoveAt(0);
                probe.CheckRow(0, -1);
                Require(list.Count == count, "临时插入再移除后应回到原规模");
            }
            Debug.Log($"UI34 LIST round={round} mode={probe.Mode} n={count} priorCreated={before} " +
                $"cold={before == 0} bindMs={bind:F3} activeAtBind={initial} createdAtBind={created} " +
                $"warmRefreshMs={refresh:F3} batchResetMs={batch:F3}");

            if (!Application.isEditor)
            {
                yield return MeasureScrolling(probe, data, round);
            }

            probe.ClearAndVerify(data, round);
            data[0] = 0;
            data[count - 1] = count - 1;
        }

        private static IEnumerator MeasureScrolling(Probe probe, BindableList<int> data, int round)
        {
            var list = probe.List;
            int count = data.Count;
            int first = count > 20 ? count / 2 : 0;
            int steps = count >= 1000 ? 8 : 1;
            int distance = steps * SampleFrames;
            // 先走完同一路径，确保缓冲区与回收池都达到本次视口的稳定规模。
            for (int i = 0; i <= distance; i++)
            {
                Require(list.ScrollTo(first + i), "预热滚动目标应有效");
            }
            list.ScrollTo(first);
            int created = list.CreatedCount;
            long ticks = 0;
            long bytes = 0;
            int firstFrame;
            using (var gc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 1))
            {
                Require(gc.Valid, "整帧 GC 分配计数器不可用");
                yield return null;
                firstFrame = Time.frameCount;
                for (int frame = 0; frame < SampleFrames; frame++)
                {
                    int target = first + frame * steps;
                    long start = Stopwatch.GetTimestamp();
                    for (int i = 1; i <= steps; i++)
                    {
                        Require(list.ScrollTo(target + i), "稳态滚动应接受有效下标");
                    }
                    ticks += Stopwatch.GetTimestamp() - start;
                    Require(probe.HasCurrent(target + steps), "滚动后目标缺失或绑定失效");
                    yield return null;
                    Require(Time.frameCount == firstFrame + frame + 1 && gc.Count == 1, "整帧采样不连续");
                    var allocation = gc.GetSample(0);
                    Require(allocation.Count == 1 && allocation.Value >= 0, "未读取到对应帧的分配量");
                    bytes += allocation.Value;
                }
            }
            Require(created == list.CreatedCount, "预热后同一路径仍在创建新实例");
            probe.CheckRow(first + distance, data[first + distance]);
            double milliseconds = ticks * 1000d / Stopwatch.Frequency;
            Debug.Log($"UI34 LIST round={round} mode={probe.Mode} n={count} firstFrame={firstFrame} " +
                $"frames={SampleFrames} warmupCalls={distance + 2} scrollCalls={distance} " +
                $"scrollTotalMs={milliseconds:F3} wholeFrameGcTotalBytes={bytes} " +
                $"active={list.ActiveCount} idle={list.IdleCount} created={list.CreatedCount}");
        }

        private static void VerifyLargeIndices(Probe probe, int round)
        {
            var list = probe.List;
            var data = CreateData(100000);
            list.Bind(data, probe.Draw);
            probe.CheckRow(0, 0);
            Require(!list.ScrollTo(-1) && !list.ScrollTo(data.Count), "越界定位必须被拒绝");
            foreach (int index in new[] { 65536, 99999, 0 })
            {
                Require(list.ScrollTo(index), "大下标定位失败");
                probe.CheckRow(index, index);
            }
            Debug.Log($"UI34 LIST round={round} mode={probe.Mode} boundary={data.Count} " +
                $"active={list.ActiveCount} idle={list.IdleCount} created={list.CreatedCount}");
            probe.ClearAndVerify(data, round);
        }

        // 用真实 Sprite 和可控的跨帧交付验证业务对图标的归还责任，列表本身不接入资源服务。
        private sealed class IconLease : IDisposable
        {
            internal readonly Sprite Icon = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 1, 1), Vector2.zero);
            internal int Returns
            {
                get; private set;
            }

            public void Dispose()
            {
                Returns++;
                UnityEngine.Object.Destroy(Icon);
            }
        }

        private static IEnumerator VerifyDelayedIcons(UIList list)
        {
            var data = new BindableList<int> { 1 };
            UIListItem bound = default;
            list.Bind(data, (item, _) => bound = item);
            var first = bound;
            var view = first.View;
            var image = view.GetComponent<Image>();
            var original = image.sprite;
            data[0] = 2;
            Require(!first.IsCurrent && bound.IsCurrent && bound.View == view, "图标测试须原位换绑");
            var newer = new IconLease();
            Deliver(bound, newer);
            yield return null;
            var delayed = new IconLease();
            Deliver(first, delayed);
            Require(delayed.Returns == 1 && newer.Returns == 0 && image.sprite == newer.Icon,
                "旧图标迟到时只归还自己的租约，不替换新图标");
            list.Clear();
            list.Clear();
            Require(delayed.Returns == 1 && newer.Returns == 1 && image.sprite == original,
                "关窗清理后图标恢复原值，每份租约只归还一次");

            void Deliver(UIListItem item, IconLease lease)
            {
                if (!item.IsCurrent)
                {
                    lease.Dispose();
                    return;
                }
                image.sprite = lease.Icon;
                item.OnUnbind(() =>
                {
                    if (image && image.sprite == lease.Icon)
                    {
                        image.sprite = original;
                    }
                    lease.Dispose();
                });
            }
        }

        private static IEnumerator VerifyPointer(Probe probe, Action<Vector2, bool> send, int round)
        {
            var list = probe.List;
            var source = CreateData(20);
            list.Bind(source, probe.Draw);
            list.ScrollTo(0);
            yield return null;
            Canvas.ForceUpdateCanvases();
            var old = probe.CheckRow(0, 0);
            var view = old.View;
            var point = RectTransformUtility.WorldToScreenPoint(null, view.TransformPoint(view.rect.center));
            send(point, false);
            yield return null;
            send(point, true);
            yield return null;
            Require(EventSystem.current && EventSystem.current.currentSelectedGameObject == view.gameObject,
                "按压必须由当前输入模块实际命中条目 Button");

            if (probe.IsVirtual)
            {
                list.ScrollTo(source.Count - 1);
                probe.CheckRow(source.Count - 1, source.Count - 1);
                list.ScrollTo(0);
            }
            var replacement = new BindableList<int> { 100, 101 };
            list.Bind(replacement, probe.Draw);
            source.Clear();
            Require(list.Count == 2 && !old.IsCurrent, "换源后旧集合和旧异步绑定不应再生效");
            yield return null;
            var current = probe.CheckRow(0, 100);
            Require(!old.IsCurrent && current.IsCurrent, "跨帧到达的旧结果不能获得新条目的写入权");
            send(point, false);
            yield return null;
            Require(probe.Clicks == 0, "旧手势释放时误触了新数据");
            send(point, true);
            yield return null;
            send(point, false);
            yield return null;
            Require(probe.Clicks == 1 && probe.LastClicked == 100, "新点击应只提交一次新条目");
            send(point, true);
            yield return null;
            replacement.Move(0, 1);
            yield return null;
            send(point, false);
            yield return null;
            Require(probe.Clicks == 1 && !current.IsCurrent, "按下后交换位置不能误点另一个条目");
            send(point, true);
            yield return null;
            send(point, false);
            yield return null;
            Require(probe.Clicks == 2 && probe.LastClicked == 101, "重排后的新点击应命中新的首项");
            Debug.Log($"UI34 LIST round={round} mode={probe.Mode} heldRebind=pass heldReorder=pass clicks={probe.Clicks} " +
                $"value={probe.LastClicked} oldCurrent={old.IsCurrent}");
            yield return VerifyDispatchRebind(probe, replacement, send, point, EventTriggerType.Deselect);
            yield return VerifyDispatchRebind(probe, replacement, send, point, EventTriggerType.PointerUp);
            probe.ClearAndVerify(replacement, round);
        }

        // 输入模块先命中旧行，再派发失焦、按下、松开和点击。用真实派发顺序触发同步换绑。
        private static IEnumerator VerifyDispatchRebind(Probe probe, BindableList<int> source,
            Action<Vector2, bool> send, Vector2 point, EventTriggerType phase)
        {
            int initialClicks = probe.Clicks;
            int next = source[0] + 1;
            var old = probe.CheckRow(0, source[0]);
            bool onRelease = phase == EventTriggerType.PointerUp;
            var receiver = onRelease ? old.View : probe.CheckRow(1, source[1]).View;
            var trigger = receiver.gameObject.AddComponent<EventTrigger>();
            var entry = new EventTrigger.Entry { eventID = phase };
            int changes = 0;
            entry.callback.AddListener(_ =>
            {
                changes++;
                source[0] = next;
            });
            trigger.triggers.Add(entry);
            try
            {
                if (!onRelease)
                {
                    EventSystem.current.SetSelectedGameObject(receiver.gameObject);
                }
                send(point, true);
                yield return null;
                send(point, false);
                yield return null;
                Require(changes == 1 && !old.IsCurrent, $"没有在 {phase} 同步更换原行");
                Require(probe.Clicks == initialClicks, $"{phase} 换绑使旧手势误点新行");
                probe.CheckRow(0, next);
            }
            finally
            {
                if (trigger)
                {
                    trigger.triggers.Remove(entry);
                    UnityEngine.Object.Destroy(trigger);
                }
            }
            send(point, true);
            yield return null;
            send(point, false);
            yield return null;
            Require(probe.Clicks == initialClicks + 1 && probe.LastClicked == next, $"{phase} 后新点击必须只响应一次");
            Debug.Log($"UI34 LIST mode={probe.Mode} dispatch={phase} rebind=pass");
        }

        private sealed class Probe
        {
            private readonly Dictionary<int, UIListItem> _rows = new();
            private int _subscriptions;

            internal UIList List
            {
                get;
            }
            internal bool IsVirtual
            {
                get;
            }
            internal RectTransform Viewport
            {
                get;
            }
            internal string Mode => IsVirtual ? "Virtual" : "Normal";
            internal int Clicks
            {
                get; private set;
            }
            internal int LastClicked
            {
                get; private set;
            }

            internal Probe(UIList list, bool isVirtual)
            {
                List = list;
                IsVirtual = isVirtual;
                Viewport = list.GetComponent<ScrollRect>().viewport;
            }

            internal void Draw(UIListItem item, int value)
            {
                var row = item.View.GetComponent<UIAuthoredItem>();
                row.Draw(value);
                _rows.Add(item.Index, item);
                row.Clicked = Click;
                _subscriptions++;
                item.OnUnbind(() =>
                {
                    Require(!item.IsCurrent, "解绑前应先撤销本轮条目身份");
                    if (row)
                    {
                        row.Clicked = null;
                    }
                    _subscriptions--;
                    Require(_rows.Remove(item.Index), "同一次绘制被重复解绑");
                });

                void Click()
                {
                    Clicks++;
                    LastClicked = value;
                }
            }

            internal bool HasCurrent(int index) => _rows.TryGetValue(index, out var item) && item.IsCurrent;

            internal UIListItem CheckRow(int index, int value)
            {
                Require(HasCurrent(index), "目标条目未在当前展示中");
                Require(_subscriptions == List.ActiveCount && _rows.Count == List.ActiveCount,
                    "在用实例、有效绑定和按钮监听数量不一致");
                int limit = Mathf.CeilToInt(Viewport.rect.height / Stride) + 1 + Buffer * 2;
                Require(IsVirtual ? List.ActiveCount <= limit : List.ActiveCount == List.Count,
                    "列表活跃数量不符合显示模式");
                Require(!IsVirtual || List.ActiveCount + List.IdleCount <= limit,
                    "虚拟列表不应在空闲池中持有整份集合的实例");
                var item = _rows[index];
                var view = item.View;
                var label = view.Find("Label").GetComponent<Text>();
                Require(view.gameObject.activeInHierarchy && label.text == value.ToString(), "可见条目未展示最新数据");
                Require(Mathf.Approximately(view.rect.height, RowHeight) &&
                    Mathf.Approximately(view.anchoredPosition.y, -Stride * index), "条目高度或逻辑位置错误");
                var center = Viewport.InverseTransformPoint(view.TransformPoint(view.rect.center));
                Require(Viewport.rect.Contains((Vector2)center), "目标条目中心未进入视口");
                return item;
            }

            internal void ClearAndVerify(BindableList<int> data, int round)
            {
                int count = data.Count;
                List.Clear();
                Require(data.Count == count, "Clear 不得修改业务集合");
                data.Add(-4);
                data.RemoveAt(count);
                Require(List.Count == 0 && List.ActiveCount == 0 && _rows.Count == 0 && _subscriptions == 0,
                    "Clear 后仍保留数据源、条目或监听");
                Debug.Log($"UI34 LIST round={round} mode={Mode} clearedN={count} active={List.ActiveCount} " +
                    $"idle={List.IdleCount} created={List.CreatedCount} liveBindings={_rows.Count} " +
                    $"liveButtonListeners={_subscriptions}");
            }
        }

        private static double MillisecondsSince(long start) =>
            (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency;

        private static void Require(bool condition, string contract)
        {
            if (!condition)
            {
                throw new InvalidOperationException("UI34 LIST " + contract);
            }
        }
    }
}
