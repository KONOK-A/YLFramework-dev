using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using UnityEngine.UI;
using YLFramework.Events;
using Object = UnityEngine.Object;

namespace YLFramework.Core.Tests
{
    public sealed class UIDisplayReentrancyPanel : Panel
    {
        public Action ParentChanged;
        private void OnTransformParentChanged() => ParentChanged?.Invoke();
    }

    public sealed class UIDisplayReentrancyTests
    {
        private sealed class TestModule : Module
        {
            public override void OnStart()
            {
            }
        }

        private TestModule _module;
        private UIRootContext _root;
        private GameObject _template;

        [UnitySetUp]
        public IEnumerator Prepare()
        {
            _module = new TestModule();
            var startup = ModuleManager.StartUpModule(_module);
            yield return startup;
            Assert.That(startup.Exception, Is.Null);

            var root = new GameObject("Display reentrancy root", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
            root.SetActive(false);
            root.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            _root = root.AddComponent<UIRootContext>();
            var layers = new UIRootContext.Layer[3];
            for (int i = 0; i < layers.Length; i++)
            {
                layers[i] = new UIRootContext.Layer { root = Child(root.transform, "Layer " + i) };
            }
            SetField(_root, "uiLayers", layers);
            root.SetActive(true);
        }

        [UnityTearDown]
        public IEnumerator CleanUp()
        {
            _module?.Close();
            if (_root)
            {
                Object.Destroy(_root.gameObject);
            }
            if (_template)
            {
                Object.Destroy(_template);
            }

            yield return null;
        }

        [Test]
        public void LayerUpdatePreservesNewerLayerAndVisibilityFromNativeCallback()
        {
            var item = Child(_root.GetLayer(0), "Window").gameObject.AddComponent<UIDisplayReentrancyPanel>();
            _module.AttachPanel(item);
            int nativeCallbacks = 0;
            item.ParentChanged = () =>
            {
                item.ParentChanged = null;
                nativeCallbacks++;
                item.UpdateDisplay(new PanelOverrides { Layer = 2, Priority = 40 });
                item.Hide();
            };

            item.UpdateDisplay(new PanelOverrides { Layer = 1, Priority = 10 });

            Assert.That(nativeCallbacks, Is.EqualTo(1));
            Assert.That(item.EffectiveSettings.layer, Is.EqualTo(2));
            Assert.That(item.EffectiveSettings.priority, Is.EqualTo(40));
            Assert.That(item.transform.parent, Is.SameAs(_root.GetLayer(2)));
            Assert.That(item.IsVisible, Is.False);
            Assert.That(item.Canvas.enabled, Is.False);
            item.Show();
            Assert.That(item.IsVisible && item.Canvas.enabled, Is.True);
        }

        [UnityTest]
        public IEnumerator ModalRetiresNativeDropdownBeforeFirstClick() => VerifyDropdownModal(typeof(Dropdown), true);

#if UNITY_6000_0_OR_NEWER
        [UnityTest]
        public IEnumerator ModalRetiresTmpDropdownBeforeFirstClick()
        {
            var type = Type.GetType("TMPro.TMP_Dropdown, Unity.TextMeshPro");
            Assert.That(type, Is.Not.Null, "TMP_Dropdown is included in this project's Unity 6 uGUI package.");
            yield return VerifyDropdownModal(type, true);
        }
#endif

        [UnityTest]
        public IEnumerator ModalRetiresUnmanagedRootDropdown() => VerifyDropdownModal(typeof(Dropdown), false);

        [UnityTest]
        public IEnumerator ModalClosesOnlyItsRootsDropdownAndKeepsOtherFocus()
        {
            var other = new GameObject("Other dropdown root", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
            other.SetActive(false);
            other.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            var otherRoot = other.AddComponent<UIRootContext>();
            SetField(otherRoot, "uiLayers", new[] { new UIRootContext.Layer { root = Child(other.transform, "Layer 0") } });
            other.SetActive(true);
            var lower = _module.AttachPanel(Child(_root.GetLayer(0), "Lower").gameObject.AddComponent<UIDisplayReentrancyPanel>());
            var external = _module.AttachPanel(Child(otherRoot.GetLayer(0), "Unrelated").gameObject.AddComponent<UIDisplayReentrancyPanel>());
            Type type = Type.GetType("TMPro.TMP_Dropdown, Unity.TextMeshPro") ?? typeof(Dropdown);
            var first = CreateDropdown(lower.transform, type);
            var second = CreateDropdown(external.transform, type);
            try
            {
                yield return null;
                Canvas.ForceUpdateCanvases();
                type.GetMethod("Show").Invoke(first, null);
                type.GetMethod("Show").Invoke(second, null);
                var firstList = DropdownObject(type, first, "m_Dropdown");
                var otherList = DropdownObject(type, second, "m_Dropdown");
                var otherBlocker = DropdownObject(type, second, "m_Blocker");
                var system = EventSystem.current;
                var otherSelection = system.currentSelectedGameObject;
                Assert.That(otherList && otherBlocker && otherSelection && otherSelection.transform.IsChildOf(otherList.transform), Is.True);

                CreateDropdownTestPanel(out _).UpdateDisplay(new PanelOverrides { Modal = true });

                Assert.That(!firstList || !firstList.activeInHierarchy, Is.True);
                Assert.That(otherList.activeInHierarchy && otherBlocker.activeInHierarchy, Is.True);
                Assert.That(DropdownObject(type, second, "m_Dropdown"), Is.SameAs(otherList));
                Assert.That(system.currentSelectedGameObject, Is.SameAs(otherSelection));
                var otherToggle = otherSelection.GetComponent<Toggle>();
                Assert.That(otherToggle && otherToggle.IsInteractable(), Is.True);
                var alternate = Array.Find(otherList.GetComponentsInChildren<Toggle>(false), toggle => toggle != otherToggle);
                Assert.That(alternate, Is.Not.Null);
                ExecuteEvents.Execute(alternate.gameObject, new PointerEventData(system) { button = PointerEventData.InputButton.Left },
                    ExecuteEvents.pointerClickHandler);
                Assert.That(type.GetProperty("value").GetValue(second), Is.EqualTo(1));
            }
            finally
            {
                Object.Destroy(other);
            }
        }

        private IEnumerator VerifyDropdownModal(Type type, bool managed)
        {
            Transform parent = managed
                ? _module.AttachPanel(Child(_root.GetLayer(0), "Lower").gameObject.AddComponent<UIDisplayReentrancyPanel>()).transform
                : _root.GetLayer(0);
            var dropdown = CreateDropdown(parent, type);
            var modal = CreateDropdownTestPanel(out var button);
            int clicks = 0;
            button.onClick.AddListener(() => clicks++);
            yield return null;
            Canvas.ForceUpdateCanvases();
            var system = EventSystem.current;
            var pointer = new PointerEventData(system)
            {
                button = PointerEventData.InputButton.Left,
                position = RectTransformUtility.WorldToScreenPoint(null, button.transform.position)
            };
            var hits = new List<RaycastResult>();
            system.RaycastAll(pointer, hits);
            Assert.That(hits.Exists(hit => hit.gameObject == button.gameObject), Is.True,
                $"The prewarmed foreground Button must be raycastable at {pointer.position} in {Screen.width}x{Screen.height}.");

            type.GetMethod("Show").Invoke(dropdown, null);
            var list = DropdownObject(type, dropdown, "m_Dropdown");
            var blocker = DropdownObject(type, dropdown, "m_Blocker");
            Assert.That(list && list.activeInHierarchy && blocker && blocker.activeInHierarchy, Is.True,
                "The native dropdown must create a real list and blocker.");
            yield return null;
            Canvas.ForceUpdateCanvases();
            system.RaycastAll(pointer, hits);
            Assert.That(hits, Is.Not.Empty);
            Assert.That(hits[0].gameObject, Is.SameAs(blocker), "The generated blocker intercepted the same point before the modal.");

            modal.UpdateDisplay(new PanelOverrides { Modal = true });
            Canvas.ForceUpdateCanvases();
            system.RaycastAll(pointer, hits);
            Assert.That(hits, Is.Not.Empty);
            var clickTarget = ExecuteEvents.GetEventHandler<IPointerClickHandler>(hits[0].gameObject);
            Assert.That(clickTarget, Is.SameAs(button.gameObject),
                "The first hit on the modal's opening frame belongs to its Button.");
            ExecuteEvents.Execute(clickTarget, pointer, ExecuteEvents.pointerClickHandler);
            Assert.That(clicks, Is.EqualTo(1));
            Assert.That(!blocker || !blocker.activeInHierarchy, Is.True);
            Assert.That(!list || !list.activeInHierarchy, Is.True);
            Assert.That(DropdownObject(type, dropdown, "m_Dropdown"), Is.Null);
            Assert.That(system.currentSelectedGameObject, Is.SameAs(button.gameObject));

            modal.Close();
            type.GetMethod("Show").Invoke(dropdown, null);
            var nextList = DropdownObject(type, dropdown, "m_Dropdown");
            Assert.That(nextList && nextList.activeInHierarchy, Is.True);
            Assert.That(nextList, Is.Not.SameAs(list));
            yield return new WaitForSecondsRealtime(0.45f);
            Assert.That(DropdownObject(type, dropdown, "m_Dropdown"), Is.SameAs(nextList));
        }

        private UIDisplayReentrancyPanel CreateDropdownTestPanel(out Button button)
        {
            var panel = Child(_root.GetLayer(0), "Modal").gameObject.AddComponent<UIDisplayReentrancyPanel>();
            var target = Child(panel.transform, "Modal button");
            target.sizeDelta = new Vector2(90, 60);
            target.gameObject.AddComponent<Image>();
            button = target.gameObject.AddComponent<Button>();
            _module.AttachPanel(panel);
            panel.UpdateDisplay(new PanelOverrides { Layer = 1 });
            return panel;
        }

        private static Selectable CreateDropdown(Transform parent, Type type)
        {
            var control = Child(parent, type.Name);
            control.anchoredPosition = new Vector2(-120, 0);
            control.sizeDelta = new Vector2(100, 60);
            control.gameObject.AddComponent<Image>();
            var dropdown = (Selectable)control.gameObject.AddComponent(type);
            var template = Child(control, "Template");
            template.sizeDelta = new Vector2(100, 60);
            var item = Child(Child(template, "Content"), "Toggle");
            item.sizeDelta = new Vector2(100, 30);
            item.gameObject.AddComponent<Image>();
            item.gameObject.AddComponent<Toggle>();
            template.gameObject.SetActive(false);
            type.GetProperty("template").SetValue(dropdown, template);
            type.GetProperty("alphaFadeSpeed").SetValue(dropdown, 0.4f);
            type.GetMethod("AddOptions", new[] { typeof(List<string>) }).Invoke(dropdown, new object[] { new List<string> { "A", "B" } });
            return dropdown;
        }

        private static GameObject DropdownObject(Type type, Selectable source, string field) =>
            (GameObject)type.GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(source);

        [UnityTest]
        public IEnumerator DisablingTipsHostDuringGlobalRemovedCompletesTheOriginalHandleExactlyOnce()
        {
            var presenter = _root.gameObject.AddComponent<UITipsPresenter>();
            _template = new GameObject("Tip template", typeof(RectTransform));
            _template.SetActive(false);
            var template = _template.AddComponent<UITipsItem>();
            SetField(template, "bg", _template.AddComponent<Image>());
            SetField(template, "text", Child(_template.transform, "Text").gameObject.AddComponent<Text>());
            SetField(presenter, "uiTipItemPrefab", _template);
            SetField(presenter, "uiTipItemPool", Child(_root.transform, "Pool"));
            SetField(presenter, "middleTipRoot", _root.GetLayer(0));

            int completions = 0;
            var handle = presenter.Show(_module, "Tip", duration: 10, completed: completed =>
            {
                completions++;
                Assert.That(completed.IsDone, Is.True);
                Assert.That(completed.Result, Is.EqualTo(UITipResult.Canceled));
                Assert.That(completed.Item.Module, Is.Null);
                Assert.That(completed.Item.gameObject.activeSelf, Is.False);
                Assert.That(presenter.ActiveCount, Is.Zero);
            });
            int broadcasts = 0;
            var token = EventBus.Default.Register<View>(CoreEvents.ViewRemoved, removed =>
            {
                if (removed == handle.Item)
                {
                    broadcasts++;
                    Assert.That(handle.IsDone, Is.True);
                    presenter.enabled = false;
                    Assert.That(completions, Is.Zero, "Return runs after the global removal broadcast.");
                }
            });
            try
            {
                handle.Dispose();
                yield return null;
                handle.Dispose();
                Assert.That(broadcasts, Is.EqualTo(1));
                Assert.That(completions, Is.EqualTo(1));
                Assert.That(handle.Item == null, Is.True);
            }
            finally
            {
                token.Unregister();
            }
        }

        private static RectTransform Child(Transform parent, string name)
        {
            var child = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            child.SetParent(parent, false);
            return child;
        }

        private static void SetField(object target, string name, object value) => target.GetType()
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);
    }
}
