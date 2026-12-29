using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using UnityEngine.UI;
using YLFramework.Binding;
using YLFramework.UI;

namespace YLFramework.Tests
{
    public sealed partial class UIListPlayModeTests
    {
        [TestCase(UIListMode.Normal, UIListLayout.Vertical)]
        [TestCase(UIListMode.Normal, UIListLayout.Horizontal)]
        [TestCase(UIListMode.Normal, UIListLayout.Grid)]
        [TestCase(UIListMode.Virtual, UIListLayout.Vertical)]
        [TestCase(UIListMode.Virtual, UIListLayout.Horizontal)]
        [TestCase(UIListMode.Virtual, UIListLayout.Grid)]
        public void EmptySingleAndLastItemRespectSpacingPaddingAndAxis(UIListMode mode, UIListLayout layout)
        {
            ConfigureScroll(mode, layout);
            _list.padding = new RectOffset(3, 7, 3, 7);
            _list.spacing = new Vector2(2, 2);
            var data = new BindableList<int>();
            var views = new Dictionary<int, RectTransform>();
            _list.Bind(data, (item, _) =>
            {
                views.Add(item.Index, item.View);
                item.OnUnbind(() => views.Remove(item.Index));
            });
            Assert.That(_list.ActiveCount, Is.Zero);
            data.Add(0);
            Assert.That(views[0].anchoredPosition, Is.EqualTo(new Vector2(3, -3)));
            data.AddRange(new int[30]);
            bool grid = layout == UIListLayout.Grid;
            int axis = layout == UIListLayout.Horizontal ? 0 : 1;
            int lines = grid ? 11 : 31;
            float length = 10 + lines * 22 - 2;
            Assert.That(_content.rect.size[axis], Is.EqualTo(length));
            Assert.That(_list.ScrollTo(31), Is.False);
            Assert.That(_list.ScrollTo(30), Is.True);
            Assert.That(views.ContainsKey(30), Is.True);
            Assert.That(Mathf.Abs(views[30].anchoredPosition[axis]), Is.EqualTo(3 + (lines - 1) * 22));
            Assert.That(Mathf.Abs(_content.anchoredPosition[axis]), Is.EqualTo(length - 100));
            if (grid)
            {
                Assert.That(views[29].anchoredPosition.x, Is.EqualTo(47));
                Assert.That(views[30].anchoredPosition.x, Is.EqualTo(3));
            }
            Assert.That(_list.ScrollTo(0), Is.True);
            Assert.That(views[0].anchoredPosition, Is.EqualTo(new Vector2(3, -3)));
            data.Clear();
            Assert.That(views, Is.Empty);
            Assert.That(_content.anchoredPosition, Is.EqualTo(Vector2.zero));
        }

        [TestCase(UIListLayout.Vertical)]
        [TestCase(UIListLayout.Horizontal)]
        [TestCase(UIListLayout.Grid)]
        public void FixedVirtualWindowStabilizesAcrossLargeJumps(UIListLayout layout)
        {
            ConfigureScroll(UIListMode.Virtual, layout);
            _list.selection = UIListSelection.Multiple;
            int width = layout == UIListLayout.Grid ? 3 : 1;
            var active = new Dictionary<int, UIListItem>();
            void Draw(UIListItem item, int value)
            {
                active.Add(item.Index, item);
                item.OnUnbind(() => active.Remove(item.Index));
            }

            foreach (int length in new[] { 1000, 10000, 100000 })
            {
                _list.Refresh(new int[length], Draw);
                _list.SetSelected(42);
                for (int pass = 0; pass < 4; pass++)
                {
                    foreach (int target in new[] { 42, length - 1, 0, 501, length / 2 })
                    {
                        Assert.That(_list.ScrollTo(target), Is.True);
                        Assert.That(active[target].IsCurrent, Is.True);
                        Assert.That(active[target].IsSelected, Is.EqualTo(target == 42));
                        Assert.That(active.Count, Is.EqualTo(_list.ActiveCount));
                        Assert.That(_list.ActiveCount, Is.LessThanOrEqualTo(7 * width));
                        Assert.That(_list.CreatedCount, Is.EqualTo(7 * width));
                        Assert.That(_list.IdleCount + _list.ActiveCount, Is.EqualTo(_list.CreatedCount));
                    }
                }
            }
        }

        [Test]
        public void KeyedVirtualScrollReusesTheValidatedKeySnapshot()
        {
            ConfigureScroll(UIListMode.Virtual);
            _list.selection = UIListSelection.Single;
            var source = new int[10000];
            for (int i = 0; i < source.Length; i++)
            {
                source[i] = i;
            }
            int reads = 0;
            string Key(int value)
            {
                reads++;
                return value.ToString();
            }

            UIListItem target = default;
            _list.Refresh(source, (item, value) =>
            {
                if (value == 5000)
                {
                    target = item;
                }
            }, Key);
            Assert.That(reads, Is.EqualTo(source.Length));
            _list.SetSelected(5000);
            reads = 0;
            _list.ScrollTo(9999);
            _list.ScrollTo(0);
            _list.ScrollTo(5000);
            Assert.That(reads, Is.Zero, "滚动不应重新提取稳定键");
            Assert.That(target.IsSelected, Is.True);
        }

        [TestCase(UIListMode.Normal, UIListLayout.Vertical)]
        [TestCase(UIListMode.Normal, UIListLayout.Horizontal)]
        [TestCase(UIListMode.Virtual, UIListLayout.Vertical)]
        [TestCase(UIListMode.Virtual, UIListLayout.Horizontal)]
        public void LinearMeasurementRepositionsRowsAfterPreferredSizeChanges(UIListMode mode, UIListLayout layout)
        {
            ConfigureScroll(mode, layout);
            _list.dynamicSize = true;
            _template.gameObject.AddComponent<LayoutElement>();
            var rows = new RectTransform[3];
            var data = new BindableList<int> { 40, 20, 25 };
            int axis = layout == UIListLayout.Horizontal ? 0 : 1;
            _list.Bind(data, (item, size) =>
            {
                rows[item.Index] = item.View;
                var element = item.View.GetComponent<LayoutElement>();
                element.preferredHeight = element.preferredWidth = size;
            });
            Assert.That(_content.rect.size[axis], Is.EqualTo(85));
            Assert.That(Mathf.Abs(rows[2].anchoredPosition[axis]), Is.EqualTo(60));
            data[1] = 35;
            Assert.That(_content.rect.size[axis], Is.EqualTo(100));
            Assert.That(Mathf.Abs(rows[2].anchoredPosition[axis]), Is.EqualTo(75));
        }

        [UnityTest]
        public IEnumerator NormalScrollToLastUsesNativeLayoutSizes() =>
            ScrollToLastUsesNativeLayoutSizes(UIListMode.Normal);

        [UnityTest]
        public IEnumerator VirtualScrollToLastUsesNativeLayoutSizes() =>
            ScrollToLastUsesNativeLayoutSizes(UIListMode.Virtual);

        private IEnumerator ScrollToLastUsesNativeLayoutSizes(UIListMode mode)
        {
            ConfigureScroll(mode);
            _list.dynamicSize = true;
            _list.buffer = 0;
            var layout = _template.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.childControlHeight = true;
            layout.childForceExpandHeight = false;
            CreateRect("label", _template).gameObject.AddComponent<LayoutElement>().preferredHeight = 60;
            UIListItem last = default;
            _list.Refresh(new int[100], (item, _) =>
            {
                if (item.Index == 99)
                {
                    last = item;
                }
            });

            // 首次布局前 LayoutGroup 尚未计算子节点的首选高度。估算一屏 5 项，实测仅能完整显示 1 项。
            Assert.That(_list.ScrollTo(99), Is.True);
            Canvas.ForceUpdateCanvases();
            yield return null;
            yield return null;
            Assert.That(last.IsCurrent, Is.True);
            Assert.That(last.View.rect.height, Is.EqualTo(60));
            Assert.That(_content.anchoredPosition.y + last.View.anchoredPosition.y, Is.EqualTo(-40).Within(0.01f));
            _content.anchoredPosition = Vector2.zero;
            yield return null;
            Assert.That(_content.anchoredPosition.y, Is.Zero, "完成定位后不应持续锁定目标");
        }

        [UnityTest]
        public IEnumerator InertiaAfterListUpdateFillsTheViewportBeforeRendering()
        {
            var host = CreateRect("scroll host", _canvas.transform);
            _viewport.SetParent(host, false);
            var scroll = host.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.viewport = _viewport;
            scroll.content = _content;
            scroll.decelerationRate = 1f;
            _list.scrollRect = scroll;
            _list.mode = UIListMode.Virtual;
            _list.buffer = 0;
            var active = new HashSet<int>();
            _list.Refresh(new int[100], (item, _) =>
            {
                active.Add(item.Index);
                item.OnUnbind(() => active.Remove(item.Index));
            });
            yield return null;

            // 分开宿主，按最不利的执行顺序触发真实惯性更新。当帧就要补齐所有部分可见行。
            _viewport.SendMessage("LateUpdate", SendMessageOptions.RequireReceiver);
            Assert.That(Time.unscaledDeltaTime, Is.Positive);
            scroll.velocity = Vector2.up * (203f / Time.unscaledDeltaTime);
            host.SendMessage("LateUpdate", SendMessageOptions.RequireReceiver);
            scroll.StopMovement();
            Assert.That(_content.anchoredPosition.y, Is.EqualTo(203).Within(0.01f));
            Assert.That(active, Is.EquivalentTo(new[] { 10, 11, 12, 13, 14, 15 }));
        }

        [UnityTest]
        public IEnumerator VirtualListWaitsForViewportAndTracksAsynchronousResize()
        {
            ConfigureScroll(UIListMode.Virtual);
            _list.dynamicSize = true;
            _viewport.sizeDelta = Vector2.zero;
            _template.gameObject.AddComponent<LayoutElement>().preferredHeight = 20;
            UIListItem last = default;
            _list.Refresh(new int[100], (item, _) =>
            {
                if (item.Index == 99)
                {
                    last = item;
                }
            });
            Assert.That(_list.ActiveCount, Is.Zero);
            Assert.That(_list.ScrollTo(99), Is.True);
            _viewport.sizeDelta = new Vector2(180, 100);
            yield return null;
            yield return null;
            Assert.That(last.IsCurrent, Is.True);
            Assert.That(last.View.rect.width, Is.EqualTo(180));
            last.View.GetComponent<LayoutElement>().preferredHeight = 37;
            yield return null;
            Assert.That(last.View.rect.height, Is.EqualTo(37));
            _viewport.sizeDelta = new Vector2(90, 120);
            yield return null;
            Assert.That(last.View.rect.width, Is.EqualTo(90));
        }

        [Test]
        public void StableKeyPreservesViewportAnchorAcrossFrontInsertionBatchAndRemoval()
        {
            ConfigureScroll(UIListMode.Virtual);
            var data = new BindableList<int>();
            for (int i = 0; i < 50; i++)
            {
                data.Add(i);
            }
            _list.Bind(data, (_, _) => { }, value => value.ToString());
            _list.ScrollTo(15);
            _content.anchoredPosition = new Vector2(0, 307);
            data.Insert(0, -1);
            Assert.That(_content.anchoredPosition.y, Is.EqualTo(327));
            using (data.BeginBatchScope())
            {
                data.Insert(0, -2);
                data.Insert(0, -3);
            }
            Assert.That(_content.anchoredPosition.y, Is.EqualTo(367));
            data.Remove(15);
            Assert.That(_content.anchoredPosition.y, Is.EqualTo(367));
            data.Clear();
            Assert.That(_content.anchoredPosition.y, Is.Zero);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void EarlierCollectionListenerCanScrollToTheNewLastItem(bool remove)
        {
            ConfigureScroll(UIListMode.Virtual);
            var source = new BindableList<int> { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 };
            var active = new Dictionary<int, int>();
            bool accepted = false;
            int keyReads = 0;
            source.OnChanged.RegisterOnce(_ => accepted = _list.ScrollTo(source.Count - 1));
            _list.Bind(source, (item, value) =>
            {
                active.Add(item.Index, value);
                item.OnUnbind(() => active.Remove(item.Index));
            }, value =>
            {
                keyReads++;
                return value.ToString();
            });

            keyReads = 0;
            if (remove)
            {
                source.RemoveAt(0);
            }
            else
            {
                source.Add(10);
            }

            Assert.That(accepted, Is.True);
            Assert.That(keyReads, Is.EqualTo(source.Count), "同一条结构通知只需要重建一次稳定键");
            Assert.That(_content.anchoredPosition.y, Is.EqualTo(source.Count * 20 - 100));
            int last = source.Count - 1;
            Assert.That(active[last], Is.EqualTo(source[last]));
            Assert.That(active.ContainsKey(source.Count), Is.False);
            source[last] = 42;
            Assert.That(active[last], Is.EqualTo(42), "定位后仍应接收集合变化");
        }

        [UnityTest]
        public IEnumerator ManualMovementBeforeSameFrameRefreshCancelsSmoothScroll()
        {
            ConfigureScroll(UIListMode.Virtual);
            _list.Bind(new BindableList<int>(new int[100]), (_, _) => { });
            Assert.That(_list.ScrollTo(99, 10f), Is.True);

            // ScrollRect.OnDrag 已改变位置，但本帧的 LateUpdate 还没有发出滚动通知。
            _content.anchoredPosition = new Vector2(0, 154);
            Assert.That(_list.RefreshItem(0), Is.True);
            Assert.That(_content.anchoredPosition.y, Is.EqualTo(154).Within(0.01f));
            yield return null;
            yield return null;
            Assert.That(_content.anchoredPosition.y, Is.EqualTo(154).Within(0.01f));
        }

        [UnityTest]
        public IEnumerator SmoothScrollStopsOnManualMovementOrMissingTarget()
        {
            ConfigureScroll(UIListMode.Virtual);
            var data = new BindableList<int>(new int[100]);
            _list.Bind(data, (_, _) => { });
            _list.ScrollTo(99, 0.02f);
            yield return new WaitForSecondsRealtime(0.1f);
            yield return null;
            Assert.That(_content.anchoredPosition.y, Is.EqualTo(1900).Within(0.01f));
            _list.ScrollTo(0, 10f);
            _content.anchoredPosition = new Vector2(0, 154);
            yield return null;
            yield return null;
            Assert.That(_content.anchoredPosition.y, Is.EqualTo(154).Within(0.01f));
            _list.ScrollTo(90, 10f);
            data.Clear();
            yield return null;
            Assert.That(_content.anchoredPosition, Is.EqualTo(Vector2.zero));
            Assert.That(_list.ActiveCount, Is.Zero);
        }

        [TestCase(UIListMode.Normal)]
        [TestCase(UIListMode.Virtual)]
        public void HeldButtonCannotClickReplacementButNewPressWorks(UIListMode mode)
        {
            ConfigureScroll(mode);
            CreateRect("child", _template).gameObject.AddComponent<Button>();
            var source = new BindableList<int>(new int[30]);
            Button current = null;
            int clicked = -1;
            _list.Bind(source, (item, value) =>
            {
                var button = item.View.GetComponentInChildren<Button>();
                if (item.Index == 0)
                {
                    current = button;
                }
                void Click() => clicked = value;
                button.onClick.AddListener(Click);
                item.OnUnbind(() =>
                {
                    if (button)
                    {
                        button.onClick.RemoveListener(Click);
                    }
                });
            });
            var data = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left };
            var held = current.gameObject;
            ExecuteEvents.Execute(held, data, ExecuteEvents.pointerDownHandler);
            if (mode == UIListMode.Virtual)
            {
                _list.ScrollTo(29);
                _list.ScrollTo(0);
            }
            source[0] = 7;
            Assert.That(held.activeInHierarchy, Is.False);
            Assert.That(current.gameObject, Is.Not.SameAs(held));
            ExecuteEvents.Execute(held, data, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(held, data, ExecuteEvents.pointerClickHandler);
            Assert.That(clicked, Is.EqualTo(-1));
            ExecuteEvents.Execute(current.gameObject, data, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(current.gameObject, data, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(current.gameObject, data, ExecuteEvents.pointerClickHandler);
            Assert.That(clicked, Is.EqualTo(7));
        }

        [Test]
        public void SelectDuringPointerDownCannotClickReboundButton()
        {
            var system = EventSystem.current;
            if (!system)
            {
                system = CreateRect("events", _canvas.transform).gameObject.AddComponent<EventSystem>();
            }
            var previous = system.currentSelectedGameObject;
            try
            {
                _template.gameObject.AddComponent<Button>();
                var source = new BindableList<string> { "A" };
                var clicks = new List<string>();
                Button current = null;
                _list.Bind(source, (item, value) =>
                {
                    var button = item.View.GetComponent<Button>();
                    current = button;
                    void Click() => clicks.Add(value);
                    button.onClick.AddListener(Click);
                    item.OnUnbind(() =>
                    {
                        if (button)
                        {
                            button.onClick.RemoveListener(Click);
                        }
                    });
                });

                var held = current.gameObject;
                var selected = new EventTrigger.Entry { eventID = EventTriggerType.Select };
                selected.callback.AddListener(_ => source[0] = "B");
                held.AddComponent<EventTrigger>().triggers.Add(selected);

                // 原生 Button 在处理 PointerDown 时同步选中自己，先于后挂组件的 PointerDown。
                var press = new PointerEventData(system)
                {
                    button = PointerEventData.InputButton.Left,
                    eligibleForClick = true
                };
                ExecuteEvents.Execute(held, press, ExecuteEvents.pointerDownHandler);
                Assert.That(source[0], Is.EqualTo("B"), "原生选中路径应在按下期间触发换项");
                Assert.That(system.currentSelectedGameObject, Is.Not.SameAs(held), "旧按压不能留下失效焦点");
                ExecuteEvents.Execute(held, press, ExecuteEvents.pointerUpHandler);
                if (press.eligibleForClick && held == current.gameObject)
                {
                    ExecuteEvents.Execute(held, press, ExecuteEvents.pointerClickHandler);
                }
                Assert.That(clicks, Is.Empty, "A 的手势不能点击 B");

                var fresh = new PointerEventData(system) { button = PointerEventData.InputButton.Left };
                var target = current.gameObject;
                ExecuteEvents.Execute(target, fresh, ExecuteEvents.pointerDownHandler);
                ExecuteEvents.Execute(target, fresh, ExecuteEvents.pointerUpHandler);
                ExecuteEvents.Execute(target, fresh, ExecuteEvents.pointerClickHandler);
                Assert.That(clicks, Is.EqualTo(new[] { "B" }));
                Assert.That(system.currentSelectedGameObject, Is.SameAs(target));
            }
            finally
            {
                system.SetSelectedGameObject(previous);
            }
        }

        [UnityTest]
        public IEnumerator WrappingTextRemeasuresAfterWidthChangesWithoutRedrawingData()
        {
            ConfigureScroll(UIListMode.Virtual);
            _list.dynamicSize = true;
            var text = _template.gameObject.AddComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = 16;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            int draws = 0;
            _list.Refresh(new[] { "one two three four five six seven eight nine ten" }, (item, value) =>
            {
                draws++;
                item.View.GetComponent<Text>().text = value;
            });
            yield return null;
            float narrow = _content.rect.height;
            _viewport.sizeDelta = new Vector2(400, 100);
            yield return null;
            yield return null;
            float wide = _content.rect.height;
            Assert.That(wide, Is.Positive.And.LessThan(narrow));
            yield return null;
            Assert.That(_content.rect.height, Is.EqualTo(wide));
            Assert.That(draws, Is.EqualTo(1));
        }

        [Test]
        public void RecyclingForgetsOnlyTheDepartingButtonAndAllowsFreshSubmit()
        {
            ConfigureScroll(UIListMode.Virtual);
            _template.gameObject.AddComponent<Button>();
            var system = EventSystem.current;
            if (!system)
            {
                system = CreateRect("events", _canvas.transform).gameObject.AddComponent<EventSystem>();
            }
            var previous = system.currentSelectedGameObject;
            int submitted = -1;
            var visible = new Dictionary<int, GameObject>();
            try
            {
                _list.Refresh(new int[50], (item, _) =>
                {
                    var button = item.View.GetComponent<Button>();
                    visible.Add(item.Index, button.gameObject);
                    void Submit() => submitted = item.Index;
                    button.onClick.AddListener(Submit);
                    item.OnUnbind(() =>
                    {
                        visible.Remove(item.Index);
                        if (button)
                        {
                            button.onClick.RemoveListener(Submit);
                        }
                    });
                });
                system.SetSelectedGameObject(visible[0]);
                _list.ScrollTo(49);
                Assert.That(system.currentSelectedGameObject, Is.Null);
                system.SetSelectedGameObject(visible[49]);
                ExecuteEvents.Execute(system.currentSelectedGameObject, new BaseEventData(system),
                    ExecuteEvents.submitHandler);
                Assert.That(submitted, Is.EqualTo(49));
                var other = CreateRect("other", _canvas.transform).gameObject;
                system.SetSelectedGameObject(other);
                _list.ScrollTo(0);
                Assert.That(system.currentSelectedGameObject, Is.SameAs(other));
            }
            finally
            {
                system.SetSelectedGameObject(previous);
            }
        }

        [Test]
        public void ConfigurationOnlyRejectsLayoutThatDrivesListOwnedProperties()
        {
            var parent = _viewport.gameObject.AddComponent<VerticalLayoutGroup>();
            parent.childControlHeight = false;
            Assert.That(_list.GetConfigurationError(), Is.Null, "无滚动容器时父布局可以只控制宽度和位置");
            parent.childControlHeight = true;
            Assert.That(_list.GetConfigurationError(), Does.Contain("父").And.Contain("LayoutGroup"));
            var element = _content.gameObject.AddComponent<LayoutElement>();
            element.ignoreLayout = true;
            Assert.That(_list.GetConfigurationError(), Is.Null);
            element.ignoreLayout = false;
            parent.enabled = false;
            Assert.That(_list.GetConfigurationError(), Is.Null);

            var size = _content.gameObject.AddComponent<ContentSizeFitter>();
            size.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            Assert.That(_list.GetConfigurationError(), Is.Null);
            size.verticalFit = ContentSizeFitter.FitMode.MinSize;
            Assert.That(_list.GetConfigurationError(), Does.Contain("Fitter"));
            size.enabled = false;
            var aspect = _template.gameObject.AddComponent<AspectRatioFitter>();
            Assert.That(_list.GetConfigurationError(), Is.Null);
            aspect.aspectMode = AspectRatioFitter.AspectMode.WidthControlsHeight;
            Assert.That(_list.GetConfigurationError(), Does.Contain("Item Prefab"), "未激活模板上的启用组件仍会控制尺寸");
            aspect.enabled = false;
            Assert.That(_list.GetConfigurationError(), Is.Null);
        }

        [Test]
        public void ScrollContentCannotBePositionedByItsParentLayout()
        {
            ConfigureScroll(UIListMode.Virtual);
            var parent = _viewport.gameObject.AddComponent<VerticalLayoutGroup>();
            parent.childControlHeight = false;
            Assert.That(_list.GetConfigurationError(), Does.Contain("父").And.Contain("LayoutGroup"));
            _content.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            Assert.That(_list.GetConfigurationError(), Is.Null);

            var layout = _content.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.enabled = false;
            Assert.That(_list.GetConfigurationError(), Is.Null);
            _template.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            layout.enabled = true;
            Assert.That(_list.GetConfigurationError(), Is.Null, "忽略原生布局的模板不会被 Content 的 LayoutGroup 接管");
            layout.enabled = false;
            var fitter = _content.gameObject.AddComponent<ContentSizeFitter>();
            Assert.That(_list.GetConfigurationError(), Is.Null);
            fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            Assert.That(_list.GetConfigurationError(), Does.Contain("Fitter"), "滚动容器的两轴尺寸都由列表控制");
        }

        [Test]
        public void InvalidVirtualConfigurationPreservesNativeLayoutAndOtherChildren()
        {
            _list.mode = UIListMode.Virtual;
            Assert.That(_list.GetConfigurationError(), Does.Contain("Scroll Rect"));
            ConfigureScroll(UIListMode.Virtual);
            var layout = _content.gameObject.AddComponent<VerticalLayoutGroup>();
            Assert.That(_list.GetConfigurationError(), Does.Contain("LayoutGroup"));
            Assert.That(layout.enabled, Is.True);
            Object.DestroyImmediate(layout);
            _list.buffer = -1;
            Assert.That(_list.GetConfigurationError(), Does.Contain("Buffer"));
            _list.buffer = 0;
            _content.pivot = Vector2.zero;
            Assert.That(_list.GetConfigurationError(), Does.Contain("左上角"));
        }
    }
}
