using System;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;

namespace YLFramework.Core.Tests
{
    public class UIRootConfigurationTests
    {
        [Test]
        public void RootPreservesNativeCameraAndScalerConfigurationWithoutAddingAuthorities()
        {
            var go = new GameObject("YLRoot.Configuration", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            var cameraObject = new GameObject("YLRoot.Camera", typeof(Camera));
            try
            {
                go.SetActive(false);
                var canvas = go.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                var camera = cameraObject.GetComponent<Camera>();
                canvas.worldCamera = camera;
                canvas.planeDistance = 5;
                var scaler = go.GetComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(800, 600);
                scaler.matchWidthOrHeight = 0.25f;
                var context = ConfigureRoot(go, out var layer);
                go.SetActive(true);
                typeof(UIRootContext).GetMethod("OnEnable", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(context, null);
                Assert.That(context.Canvas, Is.SameAs(canvas));
                Assert.That(context.GetLayer(0), Is.SameAs(layer));
                Assert.That(canvas.renderMode, Is.EqualTo(RenderMode.ScreenSpaceCamera));
                Assert.That(canvas.worldCamera, Is.SameAs(camera));
                Assert.That(canvas.planeDistance, Is.EqualTo(5));
                Assert.That(scaler.uiScaleMode, Is.EqualTo(CanvasScaler.ScaleMode.ScaleWithScreenSize));
                Assert.That(scaler.referenceResolution, Is.EqualTo(new Vector2(800, 600)));
                Assert.That(scaler.matchWidthOrHeight, Is.EqualTo(0.25f));
                Assert.That(go.GetComponents<CanvasScaler>(), Has.Length.EqualTo(1));
                Assert.That(go.GetComponent<AutomaticAdaptationCanvasScaler>(), Is.Null);
                Assert.That(go.GetComponentsInChildren<Camera>(), Is.Empty);
            }
            finally
            {
                var context = go.GetComponent<UIRootContext>();
                if (context)
                {
                    typeof(UIRootContext).GetMethod("OnDestroy", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(context, null);
                }

                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(cameraObject);
            }
        }

        [Test]
        public void MissingDestroyedAndForeignLayersFailWithoutCreatingOrReplacingContainers()
        {
            var go = new GameObject("YLRoot.Explicit", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
            var other = new GameObject("YLRoot.Foreign", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
            try
            {
                go.SetActive(false);
                other.SetActive(false);
                var context = ConfigureRoot(go, out var layer);
                var foreign = ConfigureRoot(other, out var foreignLayer);
                Assert.That(context.GetLayer(0), Is.SameAs(layer));
                Assert.Throws<ArgumentOutOfRangeException>(() => context.GetLayer(-1));
                var unavailable = Assert.Throws<ArgumentOutOfRangeException>(() => context.GetLayer(1));
                StringAssert.Contains("Panel Layer 1", unavailable.Message);
                StringAssert.Contains(go.name, unavailable.Message);
                StringAssert.DoesNotContain("uiLayers[0].root", unavailable.Message);
                Assert.That(go.transform.childCount, Is.EqualTo(1), "Missing layers must not be synthesized at runtime.");

                layer.SetParent(foreignLayer, false);
                var foreignBinding = Assert.Throws<ArgumentOutOfRangeException>(() => context.GetLayer(0));
                StringAssert.Contains(go.name, foreignBinding.Message);
                StringAssert.DoesNotContain("uiLayers[0].root", foreignBinding.Message);
                Assert.That(foreign.GetLayer(0), Is.SameAs(foreignLayer));
                Assert.That(layer.parent, Is.SameAs(foreignLayer), "A rejected mapping must not move the external object.");
                UnityEngine.Object.DestroyImmediate(layer.gameObject);
                var destroyedBinding = Assert.Throws<ArgumentOutOfRangeException>(() => context.GetLayer(0));
                StringAssert.Contains("uiLayers[0].root", destroyedBinding.Message);
                Assert.That(go.transform.childCount, Is.Zero);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(other);
            }
        }

        [Test]
        public void MissingLayerZeroPointsToItsInspectorBindingAndCanBeConfigured()
        {
            var go = new GameObject("YLRoot.Unconfigured", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
            try
            {
                go.SetActive(false);
                var context = go.AddComponent<UIRootContext>();
                var error = Assert.Throws<InvalidOperationException>(() => context.GetLayer(0));
                StringAssert.Contains("Layer 0", error.Message);
                StringAssert.Contains(go.name, error.Message);
                StringAssert.Contains("Inspector", error.Message);
                StringAssert.Contains("uiLayers[0].root", error.Message);
                StringAssert.DoesNotContain("迁移", error.Message);
                Assert.That(go.transform.childCount, Is.Zero);
                Assert.That(go.GetComponent<CanvasScaler>(), Is.Null);
                Assert.That(go.GetComponent<AutomaticAdaptationCanvasScaler>(), Is.Null);

                var higherLayer = Assert.Throws<InvalidOperationException>(() => context.GetLayer(7));
                StringAssert.Contains("Panel Layer 7", higherLayer.Message);
                StringAssert.Contains(go.name, higherLayer.Message);
                StringAssert.Contains("uiLayers[0].root", higherLayer.Message);

                using (var inspector = new UnityEditor.SerializedObject(context))
                {
                    var layers = inspector.FindProperty("uiLayers");
                    layers.arraySize = 1;
                    inspector.ApplyModifiedPropertiesWithoutUndo();
                    var missingBinding = Assert.Throws<InvalidOperationException>(() => PanelManager.RegisterRoot(context));
                    Assert.That(missingBinding.Message, Is.EqualTo(error.Message));
                    var lookup = Assert.Throws<ArgumentOutOfRangeException>(() => context.GetLayer(0));
                    StringAssert.Contains(error.Message, lookup.Message);

                    var container = new GameObject("Layer 0", typeof(RectTransform)).transform;
                    container.SetParent(go.transform, false);
                    layers.GetArrayElementAtIndex(0).FindPropertyRelative("root").objectReferenceValue = container;
                    inspector.ApplyModifiedPropertiesWithoutUndo();
                    Assert.That(context.GetLayer(0), Is.SameAs(container));
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void RegisteringRootIdentifiesItsUnboundLayerSlot()
        {
            var go = new GameObject("YLRoot.UnboundInventoryLayer", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
            try
            {
                go.SetActive(false);
                var context = ConfigureRoot(go, out var layer);
                using var inspector = new UnityEditor.SerializedObject(context);
                var layers = inspector.FindProperty("uiLayers");
                layers.arraySize = 2;
                layers.GetArrayElementAtIndex(1).FindPropertyRelative("root").objectReferenceValue = null;
                inspector.ApplyModifiedPropertiesWithoutUndo();

                var error = Assert.Throws<InvalidOperationException>(() => PanelManager.RegisterRoot(context));
                StringAssert.Contains(go.name, error.Message);
                StringAssert.Contains("Panel Layer 1", error.Message);
                Assert.That(context.GetLayer(0), Is.SameAs(layer));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        private static UIRootContext ConfigureRoot(GameObject host, out Transform layer)
        {
            Assert.That(host.activeSelf, Is.False);
            var context = host.AddComponent<UIRootContext>();
            layer = new GameObject("Layer0", typeof(RectTransform)).transform;
            layer.SetParent(host.transform, false);
            typeof(UIRootContext).GetField("uiLayers", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(context,
                new[] { new UIRootContext.Layer { root = layer, enableMask = false } });
            return context;
        }
    }
}
