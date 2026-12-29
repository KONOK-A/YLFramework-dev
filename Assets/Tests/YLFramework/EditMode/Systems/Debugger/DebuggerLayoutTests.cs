#if UNITY_EDITOR || DEVELOPMENT_BUILD
using NUnit.Framework;
using UnityEngine;
using YLFramework.Diagnostics;

namespace YLFramework.Tests.Diagnostics
{
    public sealed class DebuggerLayoutTests
    {
        [TestCase(440, 4)]
        [TestCase(456, 4)]
        [TestCase(1120, 4)]
        [TestCase(440, 5)]
        public void TabsKeepTheirHitAreasClearOfShareAndReturn(int width, int count)
        {
            float right = 0;
            for (int i = 0; i < count; i++)
            {
                var tab = DebuggerLayout.PageTab(width, i, count);
                Assert.That(tab.xMin, Is.GreaterThan(right));
                Assert.That(tab.width, Is.GreaterThanOrEqualTo(56));
                right = tab.xMax;
            }

            var share = DebuggerLayout.ShareButton(width);
            Assert.That(share.xMin, Is.GreaterThan(right));
            Assert.That(share.xMax, Is.LessThan(width));
        }

        [TestCase(1088, true)]
        [TestCase(744, false)]
        [TestCase(408, false)]
        public void OnlyAnOpenDetailTakesSpaceFromTheList(int width, bool split)
        {
            var bounds = new Rect(16, 130, width, 300);
            var initial = DebuggerLayout.LogPanes(bounds, false);
            Assert.That(initial.list, Is.EqualTo(bounds));
            Assert.That(initial.detail, Is.EqualTo(default(Rect)));
            var selected = DebuggerLayout.LogPanes(bounds, true);
            Assert.That(selected.detail.xMax, Is.EqualTo(bounds.xMax));
            Assert.That(selected.detail.height, Is.EqualTo(bounds.height));
            Assert.That(selected.list.width > 0, Is.EqualTo(split));
            Assert.That(selected.detail.x, Is.EqualTo(split ? selected.list.xMax + 8 : bounds.x));
        }

        [TestCase(1920, 1080, 0, 0, 0)]
        [TestCase(1280, 720, 0, 0, 0)]
        [TestCase(800, 600, 0, 0, 0)]
        [TestCase(480, 480, 0, 0, 0)]
        [TestCase(464, 444, 0, 0, 0)]
        [TestCase(1080, 2400, 0, 128, 84)]
        [TestCase(2400, 1080, 130, 30, 22)]
        public void DragAndRotationKeepWindowInsideTheScreen(int width, int height, int left, int top, int bottom)
        {
            var safe = new Rect(left, bottom, width - left, height - top - bottom);
            var layout = new DebuggerLayout(width, height, safe);
            Assert.That(layout.Safe.yMin * layout.Scale, Is.EqualTo(top).Within(0.01f));
            Assert.That(layout.Safe.yMax * layout.Scale, Is.EqualTo(height - bottom).Within(0.01f));
            foreach (var position in new[] { Vector2.zero, new Vector2(6000, -100), new Vector2(-100, 6000) })
            {
                var window = layout.Place(position);
                Assert.That(window.xMin, Is.GreaterThanOrEqualTo(layout.Safe.xMin - 0.01f));
                Assert.That(window.yMin, Is.GreaterThanOrEqualTo(layout.Safe.yMin - 0.01f));
                Assert.That(window.xMax, Is.LessThanOrEqualTo(layout.Safe.xMax + 0.01f));
                Assert.That(window.yMax, Is.LessThanOrEqualTo(layout.Safe.yMax + 0.01f));
                Assert.That(window.width, Is.GreaterThanOrEqualTo(440));
                Assert.That(window.height, Is.GreaterThanOrEqualTo(420));
            }
        }
    }
}
#endif
