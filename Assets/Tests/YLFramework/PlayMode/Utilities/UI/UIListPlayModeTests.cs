using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using UnityEngine.UI;
using YLFramework.Binding;
using YLFramework.UI;
using Object = UnityEngine.Object;

namespace YLFramework.Tests
{
    public sealed partial class UIListPlayModeTests
    {
        private GameObject _canvas;
        private RectTransform _viewport;
        private RectTransform _content;
        private RectTransform _template;
        private UIList _list;

        [SetUp]
        public void SetUp()
        {
            _canvas = new GameObject("list canvas", typeof(Canvas));
            _canvas.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            _viewport = CreateRect("viewport", _canvas.transform);
            _viewport.sizeDelta = new Vector2(100, 100);
            _content = CreateRect("content", _viewport);
            _content.pivot = _content.anchorMin = _content.anchorMax = Vector2.up;
            _content.anchoredPosition = Vector2.zero;
            _template = CreateRect("item", null);
            _template.gameObject.SetActive(false);
            _list = _viewport.gameObject.AddComponent<UIList>();
            _list.itemPrefab = _template;
            _list.content = _content;
            _list.cellSize = new Vector2(20, 20);
        }

        private static RectTransform CreateRect(string name, Transform parent)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            return rect;
        }

        private void ConfigureScroll(UIListMode mode, UIListLayout layout = UIListLayout.Vertical)
        {
            _list.mode = mode;
            _list.layout = layout;
            _list.columns = 3;
            var scroll = _viewport.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = layout == UIListLayout.Horizontal;
            scroll.vertical = !scroll.horizontal;
            scroll.viewport = _viewport;
            scroll.content = _content;
            _list.scrollRect = scroll;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_canvas);
            Object.DestroyImmediate(_template.gameObject);
        }

        [Test]
        public void TemplatePointerDownCannotClickTheReplacementBinding()
        {
            var source = new BindableList<int> { 1 };
            _template.gameObject.AddComponent<Image>();
            _template.gameObject.AddComponent<Button>().navigation = new Navigation { mode = Navigation.Mode.None };
            _template.gameObject.AddComponent<EventTrigger>();
            var clicks = new List<int>();
            Button current = null;
            _list.Bind(source, (item, value) =>
            {
                var button = item.View.GetComponent<Button>();
                current = button;
                void Click() => clicks.Add(value);
                button.onClick.AddListener(Click);
                item.OnUnbind(() => button.onClick.RemoveListener(Click));
            });
            // 模板上的处理器在列表添加的输入组件之前执行，此时 uGUI 已经完成射线命中。
            var trigger = current.GetComponent<EventTrigger>();
            var down = new EventTrigger.Entry { eventID = EventTriggerType.PointerDown };
            down.callback.AddListener(_ => source[0] = 2);
            trigger.triggers.Add(down);
            ClickButton(current);
            Assert.That(source[0], Is.EqualTo(2));
            Assert.That(clicks, Is.Empty);
            trigger.triggers.Remove(down);
            ClickButton(current);
            Assert.That(clicks, Is.EqualTo(new[] { 2 }));

            void ClickButton(Button button)
            {
                var data = new PointerEventData(EventSystem.current) { eligibleForClick = true };
                Assert.That(button.GetComponent<Image>().Raycast(Vector2.zero, null), Is.True);
                ExecuteEvents.Execute(button.gameObject, data, ExecuteEvents.pointerDownHandler);
                ExecuteEvents.Execute(button.gameObject, data, ExecuteEvents.pointerUpHandler);
                if (data.eligibleForClick)
                {
                    ExecuteEvents.Execute(button.gameObject, data, ExecuteEvents.pointerClickHandler);
                }
            }
        }

        [Test]
        public void StandaloneNormalKeepsOtherChildrenAndReusesItsOwnRows()
        {
            var roots = Resources.FindObjectsOfTypeAll<YLFrameworkRoot>();
            var other = CreateRect("decoration", _content);
            int unbound = 0;
            void Draw(UIListItem item, int value) => item.OnUnbind(() => unbound++);

            _list.Refresh(Array.Empty<int>(), Draw);
            Assert.That(_list.CreatedCount, Is.Zero);
            _list.Refresh(new int[10], Draw);
            Assert.That(_list.ActiveCount, Is.EqualTo(10));
            _list.Refresh(new int[3], Draw);
            Assert.That(_list.ActiveCount, Is.EqualTo(3));
            Assert.That(_list.IdleCount, Is.EqualTo(7));
            _list.Refresh(new int[10], Draw);
            Assert.That(_list.CreatedCount, Is.EqualTo(10));
            Assert.That(_list.IdleCount, Is.Zero);
            Assert.That(_list.RefreshItem(-1), Is.False);
            Assert.That(_list.RefreshItem(10), Is.False);
            Assert.That(_list.ScrollTo(0), Is.False);
            _list.Clear();
            _list.Clear();
            Assert.That(unbound, Is.EqualTo(23));
            Assert.That(_list.ActiveCount, Is.Zero);
            Assert.That(_list.IdleCount, Is.EqualTo(10));
            Assert.That(other.gameObject.activeSelf, Is.True);
            Assert.That(Resources.FindObjectsOfTypeAll<YLFrameworkRoot>(), Is.EquivalentTo(roots));
        }

        [Test]
        public void InPlaceRefreshInvalidatesOldWorkBeforeCleanupAndReleasesSubscription()
        {
            var source = new BindableList<int> { 1 };
            UIListItem current = default;
            int received = 0;
            Action changed = null;
            void Draw(UIListItem item, int value)
            {
                current = item;
                void Receive() => received += value;
                changed += Receive;
                item.OnUnbind(() =>
                {
                    Assert.That(item.IsCurrent, Is.False);
                    changed -= Receive;
                });
            }

            _list.Bind(source, Draw);
            var first = current;
            var view = first.View;
            source[0] = 2;
            Assert.That(first.IsCurrent, Is.False);
            Assert.That(current.View, Is.SameAs(view));
            Assert.That(view.gameObject.activeInHierarchy, Is.True);
            changed();
            Assert.That(received, Is.EqualTo(2));
            _list.Refresh(new[] { 5 }, Draw);
            source.Clear();
            changed();
            Assert.That(received, Is.EqualTo(7));
            _list.Clear();
            Assert.That(changed, Is.Null);
            int late = 0;
            first.OnUnbind(() => late++);
            Assert.That(late, Is.EqualTo(1));
        }

        [Test]
        public void CollectionNotificationsUseAffectedRangeAndReconcileReentrantMutation()
        {
            var source = new BindableList<int> { 1, 2, 3 };
            var draws = new List<int>();
            _list.Bind(source, (item, value) =>
            {
                draws.Add(value);
                if (value == 9)
                {
                    source.RemoveAt(item.Index);
                }
            });
            draws.Clear();
            source[1] = 4;
            Assert.That(draws, Is.EqualTo(new[] { 4 }));
            draws.Clear();
            source.Move(2, 1);
            Assert.That(draws, Is.EqualTo(new[] { 3, 4 }));
            draws.Clear();
            source.Add(9);
            Assert.That(draws, Is.EqualTo(new[] { 9, 1, 3, 4 }));
            Assert.That(_list.ActiveCount, Is.EqualTo(3));
            draws.Clear();
            using (source.BeginBatchScope())
            {
                source.RemoveAt(0);
                source.Add(7);
                Assert.That(draws, Is.Empty);
            }
            Assert.That(draws, Is.EqualTo(new[] { 3, 4, 7 }));
            draws.Clear();
            _list.RefreshItem(1);
            Assert.That(draws, Is.EqualTo(new[] { 4 }));
        }

        [TestCase("switch")]
        [TestCase("clear")]
        [TestCase("return")]
        [TestCase("destroy")]
        public void InFlightNotificationCannotChangeLaterBinding(string operation)
        {
            var a = new BindableList<int> { 1 };
            var b = new BindableList<int> { 8 };
            var draws = new List<int>();
            void Draw(UIListItem item, int value) => draws.Add(value);
            a.OnChanged.RegisterOnce(_ =>
            {
                switch (operation)
                {
                    case "clear":
                        _list.Clear();
                        break;
                    case "destroy":
                        Object.DestroyImmediate(_list);
                        break;
                    default:
                        _list.Bind(b, Draw);
                        if (operation == "return")
                        {
                            _list.Bind(a, Draw);
                        }
                        break;
                }
            });
            _list.Bind(a, Draw);
            _list.Bind(a, Draw);
            draws.Clear();
            a.Add(2);
            a.Add(3);
            if (operation == "return")
            {
                Assert.That(draws, Is.EqualTo(new[] { 8, 1, 2, 3 }));
            }
            else if (operation == "switch")
            {
                Assert.That(draws, Is.EqualTo(new[] { 8 }));
            }
            else
            {
                Assert.That(draws, Is.Empty);
            }
        }

        [Test]
        public void EarlierListenerFailureCanBeRepairedAndHiddenListRereadsSourceOnEnable()
        {
            var source = new BindableList<int> { 1 };
            source.OnChanged.RegisterOnce(_ => throw new InvalidOperationException("before"));
            int last = 0;
            _list.Bind(source, (_, value) => last = value);
            Assert.Throws<InvalidOperationException>(() => source.Add(2));
            Assert.That(last, Is.EqualTo(1));
            _list.Refresh();
            Assert.That(last, Is.EqualTo(2));
            _viewport.gameObject.SetActive(false);
            source.Add(3);
            Assert.That(last, Is.EqualTo(2));
            _viewport.gameObject.SetActive(true);
            Assert.That(last, Is.EqualTo(3));
            _list.Clear();
            source.Add(4);
            Assert.That(last, Is.EqualTo(3));
            Assert.That(source.Count, Is.EqualTo(4));
        }

        [Test]
        public void SelectionUsesPositionsOrStableUniqueKeysAndSupportsAllModes()
        {
            var source = new BindableList<int> { 1, 2, 3 };
            void Draw(UIListItem item, int value) => item.View.name = item.IsSelected ? "selected" : "normal";
            _list.Bind(source, Draw);
            Assert.That(_list.SetSelected(0), Is.False);
            _list.selection = UIListSelection.Single;
            Assert.That(_list.SetSelected(0), Is.True);
            Assert.That(_list.SetSelected(1), Is.True);
            Assert.That(_list.IsSelected(0), Is.False);
            source.Insert(0, 4);
            Assert.That(_list.IsSelected(1), Is.True);
            _list.selection = UIListSelection.Multiple;
            _list.Bind(source, Draw, value => value.ToString());
            _list.SetSelected(1);
            _list.SetSelected(3);
            source.Insert(0, 5);
            Assert.That(_list.IsSelected(2) && _list.IsSelected(4), Is.True);
            source.Move(4, 0);
            Assert.That(_list.IsSelected(0) && _list.IsSelected(3), Is.True);
            source.RemoveAt(0);
            _list.RefreshItem(2);
            Assert.That(_list.IsSelected(2), Is.True);
            source[2] = 8;
            Assert.That(_list.IsSelected(2), Is.False);
            _list.SetSelected(0);
            _list.ClearSelection();
            Assert.That(_list.IsSelected(0), Is.False);
            Assert.Throws<InvalidOperationException>(() => source.Add(8));
            Assert.That(_list.ActiveCount, Is.Zero);
        }

        [Test]
        public void EarlierCollectionListenerSelectsInsertedKeyBeforeListReceivesNotification()
        {
            _list.selection = UIListSelection.Single;
            var source = new BindableList<string> { "A", "B" };
            bool changed = false;
            source.OnChanged.RegisterOnce(_ => changed = _list.SetSelected(0));
            _list.Bind(source, (item, value) => item.View.name = value, value => value);

            source.Insert(0, "C");
            Assert.That(changed, Is.True);
            Assert.That(_list.IsSelected(0), Is.True, "前序监听选中的是插入后的 C");
            Assert.That(_list.IsSelected(1), Is.False, "不能把选择交给原下标的 A");
            source.Move(0, 2);
            Assert.That(_list.IsSelected(2), Is.True, "重排后保持 C 的选择");
        }

        [Test]
        public void BindingEmptySourceWhileComponentDisabledReleasesOldRowsAndListeners()
        {
            var old = new BindableList<string> { "A" };
            var next = new BindableList<string>();
            Action changed = null;
            var received = new List<string>();
            RectTransform view = null;
            void Draw(UIListItem item, string value)
            {
                view = item.View;
                void Receive() => received.Add(value);
                changed += Receive;
                item.OnUnbind(() => changed -= Receive);
            }

            _list.Bind(old, Draw);
            changed();
            _list.enabled = false;
            Assert.That(view.gameObject.activeInHierarchy, Is.True, "仅停用组件时应保留旧展示");
            _list.Bind(next, Draw);
            old.Add("obsolete");
            changed?.Invoke();
            Assert.That(received, Is.EqualTo(new[] { "A" }), "换源后旧业务监听必须立即解除");
            Assert.That(changed, Is.Null);
            Assert.That(_list.ActiveCount, Is.Zero);
            Assert.That(view.gameObject.activeInHierarchy, Is.False);
            next.Add("B");
            _list.enabled = true;
            changed();
            Assert.That(received, Is.EqualTo(new[] { "A", "B" }));
            Assert.That(_list.ActiveCount, Is.EqualTo(1));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DisableDuringSourceChangeStopsDrawingAndReleasesOldRows(bool duringUnbind)
        {
            var old = new BindableList<int> { 1, 2 };
            var next = new BindableList<int> { 3, 4 };
            int released = 0;
            bool hasPaused = false;
            var draws = new List<int>();
            void PauseAndRemoveLast()
            {
                hasPaused = true;
                _list.enabled = false;
                next.RemoveAt(1);
            }

            _list.Bind(old, (item, _) => item.OnUnbind(() =>
            {
                released++;
                if (duringUnbind && item.Index == 0)
                {
                    PauseAndRemoveLast();
                }
            }));
            _list.Bind(next, (item, value) =>
            {
                draws.Add(value);
                if (!duringUnbind && item.Index == 0 && !hasPaused)
                {
                    PauseAndRemoveLast();
                }
            });

            Assert.That(_list.enabled, Is.False);
            Assert.That(released, Is.EqualTo(2), "尚未轮到重绘的旧行也要解绑");
            Assert.That(_list.ActiveCount, Is.Zero);
            Assert.That(_list.Count, Is.EqualTo(1));
            Assert.That(draws.Count, Is.EqualTo(duringUnbind ? 0 : 1));
            draws.Clear();
            next.Add(5);
            Assert.That(draws, Is.Empty);
            _list.enabled = true;
            Assert.That(draws, Is.EqualTo(new[] { 3, 5 }));
            next[1] = 6;
            Assert.That(draws, Is.EqualTo(new[] { 3, 5, 6 }));
        }

        [Test]
        public void RebindingWhileDisabledPreservesSelectedKeyBeforeFirstDisplay()
        {
            _list.selection = UIListSelection.Single;
            _list.enabled = false;
            var selected = new List<string>();
            void Draw(UIListItem item, string value)
            {
                if (item.IsSelected)
                {
                    selected.Add(value);
                }
            }

            _list.Bind(new BindableList<string> { "A", "B" }, Draw, value => value);
            Assert.That(_list.SetSelected(0), Is.True);
            _list.Bind(new BindableList<string> { "B", "A" }, Draw, value => value);
            Assert.That(_list.IsSelected(0), Is.False);
            Assert.That(_list.IsSelected(1), Is.True);
            Assert.That(selected, Is.Empty);
            _list.enabled = true;
            Assert.That(selected, Is.EqualTo(new[] { "A" }));
        }

        [Test]
        public void InactiveWindowCanSelectBeforeFirstDisplayAndRebindFromDrawing()
        {
            var a = new BindableList<int> { 7 };
            var b = new BindableList<int> { 9 };
            _list.selection = UIListSelection.Single;
            _viewport.gameObject.SetActive(false);
            bool selectedWhenOpened = false;
            int final = 0;
            _list.Bind(a, (item, value) =>
            {
                selectedWhenOpened = item.IsSelected;
                _list.Bind(b, (_, next) => final = next);
                Assert.That(item.IsCurrent, Is.False);
            }, value => value.ToString());
            _list.SetSelected(0);
            Assert.That(_list.ActiveCount, Is.Zero);
            _viewport.gameObject.SetActive(true);
            Assert.That(selectedWhenOpened, Is.True);
            a.Add(8);
            Assert.That(final, Is.EqualTo(9));
            Assert.That(_list.Count, Is.EqualTo(1));
        }

        [Test]
        public void ReentrantCleanupKeepsOrderAndDoesNotCarryCallbacksIntoTheNextBinding()
        {
            var calls = new List<int>();
            _list.Refresh(new[] { 1 }, (item, _) =>
            {
                item.OnUnbind(() =>
                {
                    calls.Add(1);
                    item.OnUnbind(() => calls.Add(2));
                    _list.Refresh(new[] { 4 }, (next, value) => next.OnUnbind(() => calls.Add(value)));
                });
                item.OnUnbind(() => calls.Add(3));
            });
            _list.Refresh();
            Assert.That(calls, Is.EqualTo(new[] { 1, 2, 3 }));
            _list.Clear();
            _list.Clear();
            Assert.That(calls, Is.EqualTo(new[] { 1, 2, 3, 4 }));
        }

        [Test]
        public void ResetFailureRetiresBadRowAndCleansOthersExactlyOnce()
        {
            int released = 0;
            RectTransform broken = null;
            _list.Refresh(new[] { 1, 2 }, (item, value) =>
            {
                if (value == 1)
                {
                    broken = item.View;
                    item.OnUnbind(() => throw new InvalidOperationException("release"));
                }
                item.OnUnbind(() => released++);
            });

            var error = Assert.Throws<InvalidOperationException>(() => _list.Clear());
            Assert.That(error.Message, Is.EqualTo("release"));
            Assert.That(released, Is.EqualTo(2));
            Assert.That(_list.IdleCount, Is.EqualTo(1));
            _list.Clear();
            _list.Refresh(new[] { 3, 4 }, (item, _) => Assert.That(item.View, Is.Not.SameAs(broken)));
            Assert.That(_list.CreatedCount, Is.EqualTo(3));
            Assert.That(released, Is.EqualTo(2));
        }

        [Test]
        public void FailedDrawReleasesPartialBindingAndReportsBothFailures()
        {
            var source = new BindableList<int> { 1 };
            var error = Assert.Throws<AggregateException>(() => _list.Bind(source, (item, _) =>
            {
                item.OnUnbind(() => throw new InvalidOperationException("cleanup"));
                throw new InvalidOperationException("draw");
            }));
            Assert.That(error.InnerExceptions[0].Message, Is.EqualTo("draw"));
            Assert.That(error.InnerExceptions[1].Message, Is.EqualTo("cleanup"));
            source.Add(2);
            Assert.That(_list.ActiveCount, Is.Zero);
            _list.Bind(source, (_, _) => { });
            Assert.That(_list.ActiveCount, Is.EqualTo(2));
        }

        [UnityTest]
        public IEnumerator ComponentDestructionReleasesActiveAndIdleRows()
        {
            int unbinds = 0;
            var source = new BindableList<int> { 1, 2, 3 };
            _list.Bind(source, (item, _) => item.OnUnbind(() => unbinds++));
            source.RemoveAt(2);
            Object.Destroy(_list);
            yield return null;
            yield return null;
            source.Add(4);
            Assert.That(unbinds, Is.EqualTo(3));
            Assert.That(_content.childCount, Is.Zero);
        }
    }
}
