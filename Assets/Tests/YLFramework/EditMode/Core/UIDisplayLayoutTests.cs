using System;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace YLFramework.Core.Tests
{
    public sealed class UIDisplayLayoutTests
    {
        [Test]
        public void LayerRequiresLayerZeroAndAContainedMaskInTheNearestRoot()
        {
            var host = Root("Outer root");
            try
            {
                var layer = Child(host.transform, "Outer layer");
                var nested = Root("Nested root");
                nested.transform.SetParent(layer, false);
                var mask = Child(nested.transform, "Mask").gameObject.AddComponent<Image>();
                var context = host.GetComponent<UIRootContext>();
                var setting = new UIRootContext.Layer { root = layer, enableMask = true, maskImage = mask };
                SetField(context, "uiLayers", new[] { setting });
                Assert.Throws<ArgumentOutOfRangeException>(() => context.GetLayer(0));

                mask.transform.SetParent(layer, false);
                Assert.That(context.GetLayer(0), Is.SameAs(layer));

                SetField(context, "uiLayers", new[] { null, setting });
                Assert.Throws<ArgumentOutOfRangeException>(() => context.GetLayer(1));
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void RuntimeRootRejectsCanvasAndRaycasterFromAnotherObject()
        {
            var host = Root("Root");
            try
            {
                var child = Child(host.transform, "Child");
                var context = host.GetComponent<UIRootContext>();
                SetField(context, "uiLayers", new[] { new UIRootContext.Layer { root = child } });
                var foreignCanvas = child.gameObject.AddComponent<Canvas>();
                var foreignRaycaster = child.gameObject.AddComponent<GraphicRaycaster>();

                SetField(context, "canvas", foreignCanvas);
                Assert.Throws<InvalidOperationException>(() => context.GetLayer(0));

                SetField(context, "canvas", host.GetComponent<Canvas>());
                SetField(context, "graphicRaycaster", foreignRaycaster);
                Assert.Throws<InvalidOperationException>(() => context.GetLayer(0));

                SetField(context, "graphicRaycaster", host.GetComponent<GraphicRaycaster>());
                Assert.That(context.GetLayer(0), Is.SameAs(child));
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void BackgroundCoversActualCanvasCornersThroughHalfScaleParent()
        {
            var host = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            try
            {
                host.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
                var viewport = (RectTransform)host.transform;
                viewport.sizeDelta = new Vector2(1000, 600);
                var mount = Child(viewport, "Half scale");
                mount.localScale = Vector3.one * 0.5f;
                var image = Child(mount, "Background");
                image.sizeDelta = new Vector2(400, 400);
                var adaptation = image.gameObject.AddComponent<BackgroundAdaptation>();

                Assert.That(adaptation.Refresh(), Is.True);
                Assert.That(image.localScale.x, Is.EqualTo(5).Within(0.0001f));
                AssertCornersCovered(viewport, image);

                mount.localRotation = Quaternion.Euler(0, 0, 15);
                image.anchoredPosition = new Vector2(40, 25);
                Assert.That(adaptation.Refresh(), Is.True);
                AssertCornersCovered(viewport, image);
                Assert.That(image.sizeDelta, Is.EqualTo(new Vector2(400, 400)));
                Assert.That(image.anchoredPosition, Is.EqualTo(new Vector2(40, 25)));
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        private static void AssertCornersCovered(RectTransform viewport, RectTransform image)
        {
            var corners = new Vector3[4];
            viewport.GetWorldCorners(corners);
            var rect = image.rect;
            foreach (var corner in corners)
            {
                var local = image.InverseTransformPoint(corner);
                Assert.That(local.x, Is.InRange(rect.xMin - 0.001f, rect.xMax + 0.001f));
                Assert.That(local.y, Is.InRange(rect.yMin - 0.001f, rect.yMax + 0.001f));
            }
        }

        private static GameObject Root(string name)
        {
            var root = new GameObject(name, typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
            root.SetActive(false);
            root.AddComponent<UIRootContext>();
            return root;
        }

        private static RectTransform Child(Transform parent, string name)
        {
            var child = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            child.SetParent(parent, false);
            return child;
        }

        private static void SetField(UIRootContext root, string name, object value) => typeof(UIRootContext)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(root, value);
    }
}
