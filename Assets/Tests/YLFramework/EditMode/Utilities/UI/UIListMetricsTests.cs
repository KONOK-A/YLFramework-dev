using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using YLFramework.UI;

namespace YLFramework.Tests
{
    public sealed class UIListMetricsTests
    {
        [TestCase(0, 0, 0, 0)]
        [TestCase(5, 0, 0, 0)]
        [TestCase(6, 0, 0, 1)]
        [TestCase(15, 0, 0, 1)]
        [TestCase(17, 0, 0, 1)]
        [TestCase(18, 0, 0, 2)]
        [TestCase(18, 1, 0, 3)]
        public void RangeExcludesTouchingEdgesAndCountsBufferInRows(int viewport, int buffer, int first, int end)
        {
            var metrics = new UIListMetrics();
            metrics.Reset(4, 1, 10, 2, 5, 3, measured: false);
            metrics.Range(0, viewport, buffer, out var begin, out var limit);
            Assert.That(begin, Is.EqualTo(first));
            Assert.That(limit, Is.EqualTo(end));
            Assert.That(metrics.Length, Is.EqualTo(54));
        }

        [TestCase(0, 0, 0)]
        [TestCase(1, 0, 1)]
        [TestCase(5, 0, 5)]
        [TestCase(100000, 99993, 100000)]
        public void GridClampsOverscrollAndIncludesPartialLastRow(int count, int first, int end)
        {
            var metrics = new UIListMetrics();
            metrics.Reset(count, 3, 12, 2, 0, 0, measured: false);
            metrics.Range(900000, 15, 1, out var begin, out var limit);
            Assert.That(begin, Is.EqualTo(first));
            Assert.That(limit, Is.EqualTo(end));
            metrics.Range(-400, 15, 1, out begin, out limit);
            Assert.That(begin, Is.Zero);
            Assert.That(limit, Is.EqualTo(Mathf.Min(count, 9)));
            if (count == 100000)
            {
                Assert.That(metrics.Start(count - 1), Is.EqualTo(33333 * 14));
            }
        }

        [Test]
        public void MeasuredRangeReplacesOnlyInvalidatedEstimates()
        {
            var metrics = new UIListMetrics();
            metrics.Reset(6, 1, 20, 4, 3, 1, measured: true);
            Assert.That(metrics.Measure(0, 45), Is.True);
            Assert.That(metrics.Measure(2, 30), Is.True);
            metrics.Recalculate(0);
            metrics.Range(48, 24, 0, out int first, out int end);
            Assert.That((first, end), Is.EqualTo((1, 2)));
            Assert.That(metrics.Anchor(48), Is.EqualTo(1));
            Assert.That(metrics.Start(3), Is.EqualTo(110));
            metrics.Reset(6, 1, 20, 4, 3, 1, measured: true, firstDirty: 2, lastDirty: 2);
            Assert.That(metrics.Start(3), Is.EqualTo(100));
            Assert.That(metrics.Size(0), Is.EqualTo(45));

            // 尾部局部变更沿用前缀，间距或起始留白变化则需同步更新前面的位置。
            metrics.Reset(7, 1, 20, 4, 3, 1, measured: true, firstDirty: 6);
            Assert.That(metrics.Start(6), Is.EqualTo(172));
            metrics.Reset(6, 1, 20, 2, 1, 1, measured: true, firstDirty: 5);
            Assert.That(metrics.Start(0), Is.EqualTo(1));
            Assert.That(metrics.Start(2), Is.EqualTo(70));
            Assert.That(metrics.Length, Is.EqualTo(157));
        }

        [Test]
        public void InspectorDefaultsUseNormalAndRejectSceneItemsWithoutRewritingReferences()
        {
            var go = new GameObject("list", typeof(RectTransform));
            var sceneItem = new GameObject("scene item", typeof(RectTransform));
            try
            {
                var list = go.AddComponent<UIList>();
                Assert.That(list.mode, Is.EqualTo(UIListMode.Normal));
                Assert.That(list.GetConfigurationError(), Does.Contain("Content"));
                list.content = (RectTransform)go.transform;
                Assert.That(list.GetConfigurationError(), Does.Contain("Item Prefab"));
                list.itemPrefab = (RectTransform)sceneItem.transform;
                Assert.That(list.GetConfigurationError(), Does.Contain("场景"));
                Assert.That(list.itemPrefab, Is.SameAs(sceneItem.transform));
                using var serialized = new SerializedObject(list);
                foreach (string path in new[] { "cellSize.x", "cellSize.y", "spacing.x", "spacing.y", "padding" })
                {
                    Assert.That(serialized.FindProperty(path), Is.Not.Null, path);
                }
            }
            finally
            {
                Object.DestroyImmediate(sceneItem);
                Object.DestroyImmediate(go);
            }
        }
    }
}
