using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;
using YLFramework.UI;
using Object = UnityEngine.Object;

namespace YLFramework.Core.Tests
{
    internal static class UIInputAcceptance
    {
        internal sealed class InvalidSystem : IDisposable
        {
            private readonly GameObject _object = new GameObject("UI34.ExternalWithoutModule");
            private readonly EventSystem _system;

            internal InvalidSystem()
            {
                _system = _object.AddComponent<EventSystem>();
            }

            internal void Verify(EventSystem active)
            {
                Require(_system.isActiveAndEnabled && active != _system && active == EventSystem.current &&
                    _object.GetComponents<BaseInputModule>().Length == 0, "initial module-less EventSystem keeps owned input active");
                Dispose();
            }

            public void Dispose()
            {
                if (_object)
                {
                    _object.SetActive(false);
                    Object.Destroy(_object);
                }
            }
        }

        internal static InvalidSystem CreateInvalidSystem() => new InvalidSystem();

        internal static IEnumerator Run(Module owner, UIRootContext root, ColorSelectorWindow prefab, ColorSelectorWindow first,
            ColorSelectorWindow second, InputSystemUIInputModule module, Mouse mouse)
        {
            yield return VerifyButtonReparent(root, first, second, module, mouse);
            yield return VerifyReboundPointer(owner, root, prefab, first, second, module, mouse);
            yield return VerifyTextField(owner, root, prefab, first, typeof(InputField));
            var tmp = Type.GetType("TMPro.TMP_InputField, Unity.TextMeshPro");
            if (tmp != null)
            {
                yield return VerifyTextField(owner, root, prefab, first, tmp);
            }
#if UNITY_6000_0_OR_NEWER
            Require(tmp != null, "Unity 6's installed TextMesh Pro was exercised");
#endif
            Debug.Log("UI34 INPUT_TEXT_PASS");
            VerifyReentrantGate(owner, root, prefab, first);
            void QueueMouse(Vector2 point, bool held) => InputSystem.QueueStateEvent(mouse,
                new MouseState { position = point }.WithButton(MouseButton.Left, held));
            yield return VerifyDropdownPopup(root, first, typeof(Dropdown), QueueMouse, module.GetType().Name);
            var tmpDropdown = Type.GetType("TMPro.TMP_Dropdown, Unity.TextMeshPro");
#if UNITY_6000_0_OR_NEWER
            Require(tmpDropdown != null, "Unity 6's TMP_Dropdown is available in the Player");
#endif
            if (tmpDropdown != null)
            {
                yield return VerifyDropdownPopup(root, first, tmpDropdown, QueueMouse, module.GetType().Name);
            }
        }

        private static IEnumerator VerifyDropdownPopup(UIRootContext root, PanelBase lower, Type type,
            Action<Vector2, bool> queuePointer, string backend)
        {
            // 用完整层坐标测试，避免把下拉列表放进业务窗口的缩放、裁剪或屏幕边缘。
            var stageObject = new GameObject("UI34.DropdownWindow", typeof(RectTransform));
            var stageRect = (RectTransform)stageObject.transform;
            stageRect.SetParent(root.GetLayer(0), false);
            stageRect.anchorMin = Vector2.zero;
            stageRect.anchorMax = Vector2.one;
            stageRect.sizeDelta = Vector2.zero;
            var stage = lower.Module.AttachPanel(stageObject.AddComponent<UIAcceptanceDropdownModal>());
            stage.UpdateDisplay(new PanelOverrides { Priority = 2000 });
            var control = CreateControl(stageRect, type);
            ((RectTransform)control.transform).sizeDelta = new Vector2(120, 40);
            var dropdown = (Selectable)control.GetComponent(type);
            var templateObject = new GameObject("Template", typeof(RectTransform));
            var template = (RectTransform)templateObject.transform;
            template.SetParent(control.transform, false);
            template.anchorMin = Vector2.zero;
            template.anchorMax = Vector2.right;
            template.pivot = new Vector2(0.5f, 1f);
            template.sizeDelta = new Vector2(0, 64);
            var content = new GameObject("Content", typeof(RectTransform));
            var contentRect = (RectTransform)content.transform;
            contentRect.SetParent(template, false);
            contentRect.anchorMin = Vector2.up;
            contentRect.anchorMax = Vector2.one;
            contentRect.pivot = new Vector2(0.5f, 1f);
            contentRect.sizeDelta = new Vector2(0, 32);
            var item = CreateControl(content.transform, typeof(Toggle));
            var itemRect = (RectTransform)item.transform;
            itemRect.anchorMin = new Vector2(0, 0.5f);
            itemRect.anchorMax = new Vector2(1, 0.5f);
            itemRect.sizeDelta = new Vector2(0, 32);
            templateObject.SetActive(false);

            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            const string settings = "{\"m_AlphaFadeSpeed\":0.4,\"m_Options\":{\"m_Options\":[{\"m_Text\":\"A\"},{\"m_Text\":\"B\"}]}}";
            JsonUtility.FromJsonOverwrite(settings, dropdown);
            type.GetField("m_Template", fields).SetValue(dropdown, template);
            var listField = type.GetField("m_Dropdown", fields);
            var blockerField = type.GetField("m_Blocker", fields);
            UIAcceptanceDropdownModal modal = null;
            try
            {
                var modalObject = new GameObject("UI34.DropdownModal", typeof(RectTransform));
                modalObject.transform.SetParent(root.GetLayer(0), false);
                modal = modalObject.AddComponent<UIAcceptanceDropdownModal>();
                var target = CreateControl(modal.transform, typeof(Button));
                ((RectTransform)target.transform).anchoredPosition = new Vector2(170, 0);
                var button = target.GetComponent<Button>();
                int clicks = 0;
                button.onClick.AddListener(() => clicks++);
                lower.Module.AttachPanel(modal);
                modal.UpdateDisplay(new PanelOverrides { Layer = 1 });

                yield return null;
                Canvas.ForceUpdateCanvases();
                var sourcePoint = ScreenPoint(root, control.transform);
                queuePointer(sourcePoint, false);
                yield return null;
                queuePointer(sourcePoint, true);
                yield return null;
                queuePointer(sourcePoint, false);
                yield return null;
                var list = (GameObject)listField.GetValue(dropdown);
                var blocker = (GameObject)blockerField.GetValue(dropdown);
                Require(list && list.activeInHierarchy && blocker && blocker.activeInHierarchy,
                    backend + " dispatches a native opening click to " + type.Name);

                modal.UpdateDisplay(new PanelOverrides { Modal = true });
                Require((!blocker || !blocker.activeInHierarchy) && (!list || !list.activeInHierarchy),
                    type.Name + " retires both of its temporary objects on the frame the modal appears");

                Canvas.ForceUpdateCanvases();
                var point = ScreenPoint(root, target.transform);
                var system = EventSystem.current;
                var hits = new List<RaycastResult>();
                system.RaycastAll(new PointerEventData(system) { position = point }, hits);
                Require(hits.Count != 0 && hits[0].gameObject == target,
                    type.Name + " no longer intercepts the modal button's first raycast");
                queuePointer(point, false);
                yield return null;
                queuePointer(point, true);
                yield return null;
                queuePointer(point, false);
                yield return null;
                Require(clicks == 1 && system.currentSelectedGameObject == target,
                    type.Name + " lets the first native modal click reach its button exactly once");
                modal.Close();

                queuePointer(sourcePoint, false);
                yield return null;
                queuePointer(sourcePoint, true);
                yield return null;
                queuePointer(sourcePoint, false);
                yield return null;
                var reopened = (GameObject)listField.GetValue(dropdown);
                Require(reopened && reopened.activeInHierarchy && reopened != list,
                    type.Name + " can open a fresh list after the modal closes");
                var option = Array.Find(reopened.GetComponentsInChildren<Toggle>(), toggle => !toggle.isOn);
                Require(option && option.IsInteractable(), type.Name + " keeps the native second option interactive");
                var optionRect = (RectTransform)option.transform;
                var listRaycaster = reopened.GetComponent<GraphicRaycaster>();
                Vector2 optionPoint;
                GameObject hit;
                var deadline = Time.realtimeSinceStartup + 2f;
                do
                {
                    // Show 开启淡入并重建 Canvas。确认真实选项已能命中才发送鼠标按下。
                    yield return null;
                    Canvas.ForceUpdateCanvases();
                    optionPoint = RectTransformUtility.WorldToScreenPoint(listRaycaster.eventCamera, optionRect.TransformPoint(optionRect.rect.center));
                    hits.Clear();
                    system.RaycastAll(new PointerEventData(system) { position = optionPoint }, hits);
                    hit = hits.Count == 0 ? null : hits[0].gameObject;
                } while ((!hit || hit.GetComponentInParent<Toggle>() != option) && Time.realtimeSinceStartup < deadline);
                Require(hit && hit.GetComponentInParent<Toggle>() == option,
                    $"{backend}/{type.Name} option '{option.name}' at {optionPoint} must be the first hit; got {hit}, root projection={ScreenPoint(root, optionRect)}, source={sourcePoint}, screen={Screen.width}x{Screen.height}, camera={listRaycaster.eventCamera}");
                int optionSibling = option.transform.GetSiblingIndex();
                queuePointer(optionPoint, false);
                yield return null;
                queuePointer(optionPoint, true);
                yield return null;
                queuePointer(optionPoint, false);
                yield return null;
                Require((int)type.GetField("m_Value", fields).GetValue(dropdown) == 1,
                    $"{backend}/{type.Name} updates its native option index; sibling={optionSibling}, selected={system.currentSelectedGameObject}");
                Debug.Log($"UI34 INPUT_DROPDOWN_PASS {backend} {type.Name}");
            }
            finally
            {
                if (modal)
                {
                    if (modal.IsLoaded)
                    {
                        modal.Close();
                    }
                    Object.Destroy(modal.gameObject);
                }
                if (stage && stage.IsLoaded)
                {
                    stage.Close();
                }
                Object.Destroy(stageObject);
            }
        }

        private static IEnumerator VerifyButtonReparent(UIRootContext root, ColorSelectorWindow first,
            ColorSelectorWindow second, InputSystemUIInputModule module, Mouse mouse)
        {
            Require(first != second && first.Root == root && second.Root == root,
                "button reparent starts with two distinct windows in the same root");
            var control = CreateControl(first.transform, typeof(Button), typeof(UIAcceptanceButtonPressProbe));
            var button = control.GetComponent<Button>();
            var press = control.GetComponent<UIAcceptanceButtonPressProbe>();
            int clicks = 0;
            button.onClick.AddListener(() => clicks++);

            void VerifyHit(ColorSelectorWindow window, string phase)
            {
                var hit = module.GetLastRaycastResult(mouse.deviceId);
                Require(EventSystem.current && EventSystem.current.currentInputModule == module &&
                    first.IsLoaded && second.IsLoaded && !first.IsInputBlocked && !second.IsInputBlocked &&
                    control.GetComponentInParent<ColorSelectorWindow>() == window &&
                    button.isActiveAndEnabled && button.IsInteractable() && hit.gameObject == control &&
                    hit.module && hit.module.gameObject == window.gameObject,
                    $"button reparent {phase} must hit the same interactive Button in {window.name}; hit={hit.gameObject}");
            }

            try
            {
                yield return null;
                Canvas.ForceUpdateCanvases();
                // 两个窗口之间留有空隙，按钮在换父级前后可共用同一屏幕点。
                control.transform.position = (first.transform.position + second.transform.position) * 0.5f;
                Canvas.ForceUpdateCanvases();
                var point = ScreenPoint(root, control.transform);

                void Queue(bool held) => InputSystem.QueueStateEvent(mouse,
                    new MouseState { position = point }.WithButton(MouseButton.Left, held));

                Queue(false);
                yield return null;
                VerifyHit(first, "before pressing");
                Require(!ExecuteEvents.GetEventHandler<IDragHandler>(control),
                    "button reparent exercises an ordinary Button with no drag handler");
                Queue(true);
                yield return null;
                VerifyHit(first, "on press");
                Require(mouse.leftButton.isPressed && press.DownCount == 1 && press.Module == module &&
                    press.PressTarget == control && EventSystem.current.currentSelectedGameObject == control && clicks == 0,
                    "the physical left press reached the Button in the first window");

                control.transform.SetParent(second.transform, true);
                yield return null;
                Canvas.ForceUpdateCanvases();
                VerifyHit(second, "while held after moving");
                Require(mouse.leftButton.isPressed && (ScreenPoint(root, control.transform) - point).sqrMagnitude < 0.25f,
                    "button reparent preserves both the physical hold and screen position");
                Queue(false);
                yield return null;
                VerifyHit(second, "on release");
                Require(!mouse.leftButton.isPressed && clicks == 0,
                    $"releasing the old press over the reparented Button must produce zero clicks; clicks={clicks}");

                Queue(true);
                yield return null;
                Require(mouse.leftButton.isPressed && press.DownCount == 2 && clicks == 0,
                    "a new physical press reaches the Button in the second window");
                Queue(false);
                yield return null;
                VerifyHit(second, "on fresh release");
                Require(!mouse.leftButton.isPressed && clicks == 1,
                    $"a fresh click on the reparented Button must produce exactly one click; clicks={clicks}");
                Debug.Log("UI34 BUTTON_REPARENT_PASS");
            }
            finally
            {
                Object.Destroy(control);
            }
        }

        private static IEnumerator VerifyReboundPointer(Module owner, UIRootContext root, ColorSelectorWindow prefab,
            PanelBase first, PanelBase second, InputSystemUIInputModule module, Mouse mouse)
        {
            var container = new GameObject("UI34.TransferContainer", typeof(RectTransform));
            container.transform.SetParent(first.transform, false);
            var control = CreateControl(container.transform, typeof(ScrollRect), typeof(UIPanelAcceptanceDragProbe));
            var scroll = control.GetComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.inertia = false;
            var content = new GameObject("Content", typeof(RectTransform)).GetComponent<RectTransform>();
            content.SetParent(control.transform, false);
            content.sizeDelta = new Vector2(140, 460);
            scroll.content = content;
            var probe = control.GetComponent<UIPanelAcceptanceDragProbe>();
            var action = module.leftClick.action;
            int binding = action.GetBindingIndex(new InputBinding { path = "<Mouse>/leftButton" });
            Require(binding >= 0, "default logical Click mouse binding exists");
            var priorOverride = action.bindings[binding].overridePath;
            action.ApplyBindingOverride(binding, "<Mouse>/forwardButton");

            void Queue(Vector2 point, bool forward) => InputSystem.QueueStateEvent(mouse,
                new MouseState { position = point }.WithButton(MouseButton.Forward, forward));

            PanelBase modal = null;
            try
            {
                yield return null;
                Canvas.ForceUpdateCanvases();
                var point = ScreenPoint(root, control.transform);
                Queue(point, false);
                yield return null;
                Queue(point, true);
                yield return null;
                Queue(point + new Vector2(0, 24), true);
                yield return null;
                Require(probe.drags > 0 && !mouse.leftButton.isPressed && mouse.forwardButton.isPressed,
                    "rebound logical Left press starts a native ScrollRect drag");
                int drags = probe.drags;
                modal = OpenModal(owner, root, prefab);
                Require(first.IsInputBlocked, "rebound drag's owning panel is modal-blocked");
                Queue(point + new Vector2(0, 48), true);
                yield return null;
                Require(probe.drags == drags, "modal cancels held logical Click on the rebound button");
                modal.Close();
                modal = null;
                Queue(point + new Vector2(0, 55), false);
                yield return null;

                Queue(point, true);
                yield return null;
                Queue(point + new Vector2(0, 30), true);
                yield return null;
                Require(probe.drags > drags, "rebound drag remains available after unblocking");
                drags = probe.drags;
                // 移动祖先本身，捕获组件不会收到目标 GameObject 的 OnTransformParentChanged。
                container.transform.SetParent(second.transform, true);
                Queue(point + new Vector2(0, 52), true);
                yield return null;
                Require(probe.drags == drags, "moving the control across panels cancels the old drag");
                Queue(point, false);
                yield return null;
                ((RectTransform)container.transform).anchoredPosition = Vector2.zero;
                Canvas.ForceUpdateCanvases();
                point = ScreenPoint(root, control.transform);
                Queue(point, true);
                yield return null;
                Queue(point + new Vector2(0, 25), true);
                yield return null;
                Require(probe.drags > drags, "the new owning panel accepts a fresh drag");
                Queue(point, false);
                yield return null;
                Debug.Log("UI34 INPUT_REBOUND_PASS");
            }
            finally
            {
                if (modal && modal.IsLoaded)
                {
                    modal.Close();
                }
                if (priorOverride == null)
                {
                    action.RemoveBindingOverride(binding);
                }
                else
                {
                    action.ApplyBindingOverride(binding, priorOverride);
                }
                Object.Destroy(container);
            }
        }

        private static IEnumerator VerifyTextField(Module owner, UIRootContext root, ColorSelectorWindow prefab,
            PanelBase first, Type fieldType)
        {
            var control = CreateControl(first.transform, fieldType, typeof(UIAcceptanceSelectRelay));
            var field = control.GetComponent(fieldType) as Selectable;
            var relay = control.GetComponent<UIAcceptanceSelectRelay>();
            var isFocused = fieldType.GetProperty("isFocused");
            var system = EventSystem.current;
            PanelBase modal = null;
            try
            {
                yield return null;
                system.SetSelectedGameObject(null);
                // 原生 Submit 排队真正的字段 LateUpdate；该更新内的选择回调会同步打开模态。
                relay.Selected = () => modal = OpenModal(owner, root, prefab);
                ExecuteEvents.Execute(control, new BaseEventData(system), ExecuteEvents.submitHandler);
                yield return null;
                Require(modal && first.IsInputBlocked && !field.IsInteractable() && !(bool)isFocused.GetValue(field),
                    fieldType.Name + " activation cannot complete under a modal opened by its own OnSelect");
                yield return null;
                Require(system.currentSelectedGameObject != control && !(bool)isFocused.GetValue(field),
                    fieldType.Name + " stays deactivated after selection lock releases");
                modal.Close();
                modal = null;

                system.SetSelectedGameObject(control);
                ExecuteEvents.Execute(control, new BaseEventData(system), ExecuteEvents.submitHandler);
                modal = OpenModal(owner, root, prefab);
                yield return null;
                Require(!(bool)isFocused.GetValue(field), fieldType.Name + " queued activation is canceled before LateUpdate");
                modal.Close();
                modal = null;

                system.SetSelectedGameObject(control);
                ExecuteEvents.Execute(control, new BaseEventData(system), ExecuteEvents.submitHandler);
                yield return null;
                Require((bool)isFocused.GetValue(field), fieldType.Name + " can focus after modal closes");
                modal = OpenModal(owner, root, prefab);
                Require(!(bool)isFocused.GetValue(field), fieldType.Name + " releases an already active editing session");
                Debug.Log("UI34 INPUT_TEXT_FIELD_PASS " + fieldType.Name);
            }
            finally
            {
                if (modal && modal.IsLoaded)
                {
                    modal.Close();
                }
                Object.Destroy(control);
            }
        }

        private static void VerifyReentrantGate(Module owner, UIRootContext root, ColorSelectorWindow prefab, PanelBase first)
        {
            var control = CreateControl(first.transform, typeof(UIAcceptanceReentrantButton));
            var button = control.GetComponent<UIAcceptanceReentrantButton>();
            var modal = OpenModal(owner, root, prefab);
            PanelBase replacement = null;
            try
            {
                Require(first.IsInputBlocked && !button.IsInteractable(), "original modal blocks the real Selectable");
                button.BecameInteractable = () => replacement = OpenModal(owner, root, prefab);
                modal.Close();
                Require(replacement && first.IsLoaded && first.IsInputBlocked && !button.IsInteractable(),
                    "CanvasGroup callback opening a replacement modal settles the real Selectable before Close returns");
                replacement.Close();
                Require(!first.IsInputBlocked && button.IsInteractable(), "closing the replacement opens the native gate");
                Debug.Log("UI34 INPUT_REENTRANT_GATE_PASS");
            }
            finally
            {
                button.BecameInteractable = null;
                if (modal && modal.IsLoaded)
                {
                    modal.Close();
                }
                if (replacement && replacement.IsLoaded)
                {
                    replacement.Close();
                }
                Object.Destroy(control);
            }
        }

        internal static IEnumerator VerifyExternalHandoff(UIRootContext root, PanelBase panel)
        {
            var owned = EventSystem.current;
            var ownedModule = (InputSystemUIInputModule)owned.currentInputModule;
            var ownedActions = ownedModule.actionsAsset;
            var invalidObject = new GameObject("UI34.ExternalWithEmptyActions");
            invalidObject.SetActive(false);
            var invalidSystem = invalidObject.AddComponent<EventSystem>();
            var invalidModule = invalidObject.AddComponent<InputSystemUIInputModule>();
            var emptyActions = ScriptableObject.CreateInstance<InputActionAsset>();
            invalidModule.actionsAsset = emptyActions;
            invalidObject.SetActive(true);
            var unknownObject = new GameObject("UI34.ExternalWithUnsupportedModule", typeof(EventSystem), typeof(UIAcceptanceUnknownInput));
            var unknownModule = unknownObject.GetComponent<UIAcceptanceUnknownInput>();
            var externalObject = new GameObject("UI34.ExternalWithDefaultActions");
            externalObject.SetActive(false);
            var externalSystem = externalObject.AddComponent<EventSystem>();
            var externalModule = externalObject.AddComponent<InputSystemUIInputModule>();
            var keyboard = InputSystem.AddDevice<Keyboard>();
            var wrongDevice = InputSystem.AddDevice<Gamepad>();
            var originalField = CreateHandoffTextField(panel, "UI34.OriginalField");
            var borrowedField = CreateHandoffTextField(panel, "UI34.BorrowedField");
            int originalEndEdits = 0;
            int borrowedEndEdits = 0;
            originalField.onEndEdit.AddListener(_ => originalEndEdits++);
            borrowedField.onEndEdit.AddListener(_ => borrowedEndEdits++);
            InputActionReference submitReference = null;
            try
            {
                yield return null;
                Require(EventSystem.current == owned && invalidSystem.isActiveAndEnabled && invalidModule.isActiveAndEnabled &&
                    invalidModule.actionsAsset == emptyActions && unknownModule.isActiveAndEnabled && ownedActions,
                    "unusable and unsupported external modules leave owned input running");

                var map = emptyActions.AddActionMap("UI");
                var submit = map.AddAction("Submit", InputActionType.Button);
                submit.AddBinding("<Keyboard>/enter", groups: "UI34Eligible");
                submit.ApplyBindingOverride(0, string.Empty);
                submitReference = InputActionReference.Create(submit);
                invalidModule.submit = submitReference;
                yield return null;
                Require(EventSystem.current == owned && submit.enabled, "empty effective override does not make external usable");

                var exclusion = InputBinding.MaskByGroup("UI34Excluded");
                map.bindingMask = exclusion;
                submit.RemoveBindingOverride(0);
                yield return null;
                Require(EventSystem.current == owned, "map binding mask that excludes all bindings keeps owned input");
                emptyActions.bindingMask = exclusion;
                map.bindingMask = null;
                yield return null;
                Require(EventSystem.current == owned, "asset binding mask that excludes all bindings keeps owned input");
                submit.bindingMask = exclusion;
                emptyActions.bindingMask = null;
                yield return null;
                Require(EventSystem.current == owned, "action binding mask that excludes all bindings keeps owned input");

                emptyActions.devices = Array.Empty<InputDevice>();
                submit.bindingMask = null;
                yield return null;
                Require(EventSystem.current == owned && submit.controls.Count == 0,
                    "an explicit empty asset device set keeps owned input even with a valid binding");
                emptyActions.devices = new InputDevice[] { keyboard };
                map.devices = new InputDevice[] { wrongDevice };
                yield return null;
                Require(EventSystem.current == owned && submit.controls.Count == 0,
                    "a nonmatching explicit map overrides the matching asset device");
                map.devices = Array.Empty<InputDevice>();
                yield return null;
                Require(EventSystem.current == owned && submit.controls.Count == 0,
                    "an explicit empty map device set also overrides the asset filter");
                submit.bindingMask = exclusion;
                map.devices = null;

                owned.SetSelectedGameObject(originalField.gameObject);
                originalField.ActivateInputField();
                yield return null;
                Require(originalField.isFocused, "the owned system must start a real editing session before handoff");

                externalModule.AssignDefaultActions();
                var externalActions = externalModule.actionsAsset;
                externalActions.devices = new InputDevice[] { keyboard };
                externalSystem.firstSelectedGameObject = borrowedField.gameObject;
                externalObject.SetActive(true);
                Require(externalActions && externalActions != ownedActions, "external and framework defaults have independent ownership");
                yield return null;
                yield return null;
                Require(EventSystem.current == externalSystem && externalSystem.currentInputModule == externalModule &&
                    externalModule.actionsAsset == externalActions && externalModule.leftClick.action.enabled && !owned,
                    "valid external takes over without losing its action configuration");
                Require(externalActions.devices.HasValue && externalActions.devices.Value.Count == 1 &&
                    externalActions.devices.Value[0] == keyboard, "the framework preserves the borrowed device filter");
                Require(!originalField.isFocused && originalEndEdits == 1,
                    "owned handoff deselects the old field and completes EndEdit exactly once");
                Require(externalSystem.currentSelectedGameObject == borrowedField.gameObject, "borrowed selection remains in place");
                InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Enter));
                yield return null;
                InputSystem.QueueStateEvent(keyboard, new KeyboardState());
                yield return null;
                Require(borrowedField.isFocused, "the borrowed keyboard submits and focuses the new field");
                borrowedField.ProcessEvent(new Event { type = EventType.KeyDown, character = 'x' });
                Require(borrowedField.text == "x" && originalEndEdits == 1, "the new field accepts text after handoff");

                externalActions.devices = null;
                yield return null;
                Require(EventSystem.current == externalSystem && !externalActions.devices.HasValue,
                    "an unrestricted borrowed module remains valid and is not reconfigured");
                Debug.Log("UI34 INPUT_ROUTING_PASS");

                externalActions.devices = Array.Empty<InputDevice>();
                yield return null;
                yield return null;
                Require(EventSystem.current && EventSystem.current != invalidSystem && EventSystem.current != externalSystem &&
                    EventSystem.current.currentInputModule is InputSystemUIInputModule,
                    "self-owned input returns when the remaining external is invalid");
                Require(externalSystem.isActiveAndEnabled && externalModule.isActiveAndEnabled &&
                    !borrowedField.isFocused && borrowedEndEdits == 1, "losing the borrowed device route releases its managed field once");

                var fallback = EventSystem.current;
                var relay = originalField.gameObject.AddComponent<UIAcceptanceSelectRelay>();
                bool keptCurrentWhileSelecting = false;
                relay.Selected = () =>
                {
                    externalActions.devices = new InputDevice[] { keyboard };
                    PanelManager.RegisterRoot(root);
                    keptCurrentWhileSelecting = EventSystem.current == fallback && fallback.isActiveAndEnabled && fallback.alreadySelecting;
                };
                originalField.shouldActivateOnSelect = true;
                fallback.SetSelectedGameObject(originalField.gameObject);
                Require(keptCurrentWhileSelecting, "external discovery during native selection must defer changing systems");
                yield return null;
                yield return null;
                Require(EventSystem.current == externalSystem && !originalField.isFocused && borrowedEndEdits == 1,
                    "handoff after the lock clears cannot leave the old field active");
                var tmpType = Type.GetType("TMPro.TMP_InputField, Unity.TextMeshPro");
                if (tmpType != null)
                {
                    yield return VerifyTmpHandoff(panel, tmpType, externalSystem, externalActions);
                }
                Debug.Log("UI34 INPUT_HANDOFF_FOCUS_PASS");
            }
            finally
            {
                invalidObject.SetActive(false);
                unknownObject.SetActive(false);
                externalObject.SetActive(false);
                Object.Destroy(invalidObject);
                Object.Destroy(unknownObject);
                Object.Destroy(externalObject);
                Object.Destroy(emptyActions);
                Object.Destroy(submitReference);
                Object.Destroy(originalField.gameObject);
                Object.Destroy(borrowedField.gameObject);
                InputSystem.RemoveDevice(keyboard);
                InputSystem.RemoveDevice(wrongDevice);
            }
#if ENABLE_LEGACY_INPUT_MANAGER
            yield return VerifyLegacyClick(root, panel, false);
            yield return VerifyLegacyClick(root, panel, true);
#endif
            Debug.Log("UI34 INPUT_HANDOFF_PASS");
        }

        private static IEnumerator VerifyTmpHandoff(PanelBase panel, Type type, EventSystem external, InputActionAsset actions)
        {
            var control = new GameObject("UI34.TmpHandoff", typeof(RectTransform), typeof(Image));
            control.SetActive(false);
            control.transform.SetParent(panel.transform, false);
            try
            {
                var field = control.AddComponent(type);
                var textType = Type.GetType("TMPro.TextMeshProUGUI, Unity.TextMeshPro", true);
                var label = new GameObject("Text", typeof(RectTransform), textType);
                label.transform.SetParent(control.transform, false);
                const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                // 等价于 Prefab 的序列化绑定；空白输入框也需要真实文本组件，原生 TMP 才派发 EndEdit。
                type.GetField("m_TextComponent", fields).SetValue(field, label.GetComponent(textType));
                type.GetField("m_TextViewport", fields).SetValue(field, control.transform);
                var onEnd = (UnityEngine.Events.UnityEvent<string>)type.GetField("m_OnEndEdit", fields).GetValue(field);
                int ends = 0;
                onEnd.AddListener(_ => ends++);
                control.SetActive(true);
                yield return null;
                external.SetSelectedGameObject(control);
                ExecuteEvents.Execute(control, new BaseEventData(external), ExecuteEvents.submitHandler);
                yield return null;
                var focused = type.GetProperty("isFocused");
                Require((bool)focused.GetValue(field), "TMP field was editing on the borrowed system");
                actions.devices = Array.Empty<InputDevice>();
                yield return null;
                yield return null;
                Require(EventSystem.current != external && !(bool)focused.GetValue(field) && ends == 1,
                    "losing the borrowed route completes the native TMP EndEdit once");
                Debug.Log("UI34 TMP_HANDOFF_END_EDIT_PASS");
            }
            finally
            {
                control.SetActive(false);
                Object.Destroy(control);
            }
        }

        private static InputField CreateHandoffTextField(PanelBase panel, string name)
        {
            var control = CreateControl(panel.transform, typeof(InputField));
            control.name = name;
            var label = new GameObject("Text", typeof(RectTransform), typeof(Text)).GetComponent<Text>();
            label.transform.SetParent(control.transform, false);
            label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var field = control.GetComponent<InputField>();
            field.textComponent = label;
            field.shouldActivateOnSelect = false;
            return field;
        }

#if ENABLE_LEGACY_INPUT_MANAGER
        private static IEnumerator VerifyLegacyClick(UIRootContext root, PanelBase panel, bool touch)
        {
            var external = new GameObject("UI34.ExternalLegacy");
            external.SetActive(false);
            var system = external.AddComponent<EventSystem>();
            var input = external.AddComponent<UIAcceptanceLegacyInput>();
            input.IsTouch = touch;
#pragma warning disable CS0618
            BaseInputModule module = touch ? external.AddComponent<TouchInputModule>() : external.AddComponent<StandaloneInputModule>();
#pragma warning restore CS0618
            module.inputOverride = input;
            var control = CreateControl(panel.transform, typeof(Button));
            var button = control.GetComponent<Button>();
            int clicks = 0;
            button.onClick.AddListener(() => clicks++);
            try
            {
                external.SetActive(true);
                yield return null;
                yield return null;
                Canvas.ForceUpdateCanvases();
                Require(EventSystem.current == system && system.currentInputModule == module, "Both borrows a usable Legacy module");
                input.Position = ScreenPoint(root, control.transform);
                input.Held = true;
                input.DownFrame = Time.frameCount + 1;
                yield return null;
                panel.Hide();
                Require(panel.IsLoaded && panel.IsInputBlocked, "blocking a held Legacy pointer keeps its business panel loaded");
                panel.Show();
                input.Held = false;
                input.UpFrame = Time.frameCount + 1;
                yield return null;
                Require(clicks == 0, "release of a canceled Legacy press does not click after the panel is shown");
                input.Held = true;
                input.DownFrame = Time.frameCount + 1;
                yield return null;
                input.Held = false;
                input.UpFrame = Time.frameCount + 1;
                yield return null;
                Require(clicks == 1 && module.inputOverride == input, "real Legacy module dispatches a fresh click");
                Debug.Log("UI34 INPUT_LEGACY_PASS " + module.GetType().Name);
                if (!touch)
                {
                    void QueueMouse(Vector2 point, bool held)
                    {
                        input.Position = point;
                        if (input.Held == held)
                        {
                            return;
                        }

                        input.Held = held;
                        if (held)
                        {
                            input.DownFrame = Time.frameCount + 1;
                        }
                        else
                        {
                            input.UpFrame = Time.frameCount + 1;
                        }
                    }
                    control.SetActive(false);
                    yield return VerifyDropdownPopup(root, panel, typeof(Dropdown), QueueMouse, module.GetType().Name);
                    var tmpDropdown = Type.GetType("TMPro.TMP_Dropdown, Unity.TextMeshPro");
                    if (tmpDropdown != null)
                    {
                        yield return VerifyDropdownPopup(root, panel, tmpDropdown, QueueMouse, module.GetType().Name);
                    }
                }
            }
            finally
            {
                external.SetActive(false);
                Object.Destroy(external);
                Object.Destroy(control);
            }
        }
#endif

        private static ColorSelectorWindow OpenModal(Module owner, UIRootContext root, ColorSelectorWindow prefab) =>
            owner.OpenPanel(prefab, new ColorSelectorArgs(Color.white), root,
                new PanelOverrides { InstanceMode = PanelInstanceMode.Multiple, Modal = true, Layer = 1 });

        private static GameObject CreateControl(Transform parent, Type component, Type probe = null)
        {
            var control = new GameObject("UI34." + component.Name, typeof(RectTransform), typeof(Image), component);
            control.transform.SetParent(parent, false);
            ((RectTransform)control.transform).sizeDelta = new Vector2(140, 120);
            if (probe != null)
            {
                control.AddComponent(probe);
            }

            return control;
        }

        private static Vector2 ScreenPoint(UIRootContext root, Transform target) =>
            RectTransformUtility.WorldToScreenPoint(root.Canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : root.Canvas.worldCamera,
                target.position);

        private static void Require(bool condition, string contract)
        {
            if (!condition)
            {
                throw new InvalidOperationException("UI34 input contract: " + contract);
            }
        }
    }

    public sealed class UIAcceptanceButtonPressProbe : MonoBehaviour, IPointerDownHandler
    {
        public int DownCount
        {
            get; private set;
        }
        public BaseInputModule Module
        {
            get; private set;
        }
        public GameObject PressTarget
        {
            get; private set;
        }

        public void OnPointerDown(PointerEventData data)
        {
            if (data.button == PointerEventData.InputButton.Left && data.eligibleForClick)
            {
                DownCount++;
                Module = data.currentInputModule;
                PressTarget = data.pointerPressRaycast.gameObject;
            }
        }
    }

    public sealed class UIAcceptanceDropdownModal : Panel
    {
    }

    public sealed class UIAcceptanceSelectRelay : MonoBehaviour, ISelectHandler
    {
        public Action Selected;

        public void OnSelect(BaseEventData eventData)
        {
            var selected = Selected;
            Selected = null;
            selected?.Invoke();
        }
    }

    public sealed class UIAcceptanceUnknownInput : BaseInputModule
    {
        public override void Process()
        {
        }
    }

    public sealed class UIAcceptanceReentrantButton : Button
    {
        public Action BecameInteractable;

        protected override void OnCanvasGroupChanged()
        {
            base.OnCanvasGroupChanged();
            if (IsInteractable() && BecameInteractable != null)
            {
                var callback = BecameInteractable;
                BecameInteractable = null;
                callback();
            }
        }
    }

#if ENABLE_LEGACY_INPUT_MANAGER
    public sealed class UIAcceptanceLegacyInput : BaseInput
    {
        public Vector2 Position;
        public bool Held;
        public bool IsTouch;
        public int DownFrame = -1;
        public int UpFrame = -1;

        public override bool mousePresent => true;
        public override Vector2 mousePosition => Position;
        public override Vector2 mouseScrollDelta => Vector2.zero;
        public override bool touchSupported => IsTouch;
        public override int touchCount => IsTouch && (Held || Time.frameCount == UpFrame) ? 1 : 0;
        public override Touch GetTouch(int index) => new Touch
        {
            fingerId = 4,
            phase = Time.frameCount == DownFrame ? UnityEngine.TouchPhase.Began :
                Time.frameCount == UpFrame ? UnityEngine.TouchPhase.Ended : UnityEngine.TouchPhase.Stationary,
            position = Position
        };
        public override float GetAxisRaw(string axisName) => 0;
        public override bool GetButtonDown(string buttonName) => false;
        public override bool GetMouseButton(int button) => button == 0 && Held;
        public override bool GetMouseButtonDown(int button) => button == 0 && Time.frameCount == DownFrame;
        public override bool GetMouseButtonUp(int button) => button == 0 && Time.frameCount == UpFrame;
    }
#endif
}
