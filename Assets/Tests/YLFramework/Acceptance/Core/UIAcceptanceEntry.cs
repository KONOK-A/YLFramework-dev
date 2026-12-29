using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;
using YLFramework.UI;

namespace YLFramework.Core.Tests
{
    public sealed class UIPanelAcceptancePointerProbe : MonoBehaviour, UnityEngine.EventSystems.IPointerClickHandler
    {
        public readonly int[] Clicks = new int[3];
        public void OnPointerClick(UnityEngine.EventSystems.PointerEventData data) => Clicks[(int)data.button]++;
    }

    public sealed class UIPanelAcceptanceDragProbe : MonoBehaviour, UnityEngine.EventSystems.IDragHandler
    {
        public int drags;
        public void OnDrag(UnityEngine.EventSystems.PointerEventData data) => drags++;
    }

    /// <summary>真实 Play 与图形 Player 共用的定向验收入口；不参与框架分发。</summary>
    public sealed class UIAcceptanceEntry : MonoBehaviour
    {
        public GameObject rootPrefab;
        public GameObject colorPrefab;
        public GameObject authoredPrefab;
        public GameObject dialogPrefab;
        public static int Round;
        public static string Result;
        private static GameObject _previousRoot;
        private static ColorSelectorWindow _previousWindow;
        private static OpenPanelRequest<ColorSelectorWindow> _previousPending;
        private static UITipHandle _previousTip;
        private static int _oldHookCalls;
        private static int _oldColorCalls;
        private static int _oldTipCalls;
        private static int _expectedTipCalls;
        private static bool _wasExitAcquisitionRejected;
        private readonly AcceptanceModule _owner = new AcceptanceModule();
        private GameObject _rootObject;
        private UIRootContext _root;
        private ColorSelectorWindow _first;
        private ColorSelectorWindow _second;
        private UITipsPresenter _tips;
        private Mouse _mouse;
        private Keyboard _keyboard;
        private InputActionAsset _actions;
        private UnityEngine.InputSystem.Utilities.ReadOnlyArray<InputDevice>? _previousDevices;
        private int _changes;
        private ColorSelectorWindow ColorPrefab => colorPrefab.GetComponent<ColorSelectorWindow>();

#if YL_UI_ACCEPTANCE && UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD
        private void OnGUI()
        {
            GUI.depth = -10000;
            DebuggerAcceptance.RouteWheel(Event.current);
            DebuggerAcceptance.ObserveDraw?.Invoke(Event.current.type);
        }
#endif

        private IEnumerator Start()
        {
            Result = "RUNNING";
            var routines = new System.Collections.Generic.Stack<IEnumerator>();
            routines.Push(Run());
            while (routines.Count != 0)
            {
                bool next;
                object current;
                try
                {
                    var routine = routines.Peek();
                    next = routine.MoveNext();
                    current = next ? routine.Current : null;
                }
                catch (Exception error)
                {
                    Exception failure = error;
                    // 子协程异常不会自动释放手工驱动的外层迭代器。
                    while (routines.Count > 0)
                    {
                        try
                        {
                            (routines.Pop() as IDisposable)?.Dispose();
                        }
                        catch (Exception cleanup)
                        {
                            failure = new AggregateException(failure, cleanup);
                        }
                    }
                    Result = "FAILED: " + failure;
                    Debug.LogError("UI34 " + Result);
                    ReleaseDevices();
                    if (!Application.isEditor)
                    {
                        Application.Quit(1);
                    }

                    yield break;
                }
                if (!next)
                {
                    routines.Pop();
                    continue;
                }
                if (current is IEnumerator nested && !(current is CustomYieldInstruction))
                {
                    routines.Push(nested);
                }
                else
                {
                    yield return current;
                }
            }
        }

        private IEnumerator Run()
        {
            Round++;
            Check(!_previousRoot && !_previousWindow, "previous Play objects destroyed");
            Check(PanelManager.CanvasCreated == null, "previous static canvas hook cleared");
            Check(ModuleManager.GetModule(typeof(AcceptanceModule)) == null, "previous owner not registered");
            if (_previousPending != null)
            {
                Check(_previousPending.IsDone && _previousPending.Status == PanelOpenStatus.Invalidated, "exit invalidates pending request");
                Check(_previousTip.IsDone && _oldTipCalls == _expectedTipCalls, "exit completes old Tips exactly once");
                Check(_oldHookCalls == 0 && _oldColorCalls == 0, "old closures never invoked by next Play");
                Check(_wasExitAcquisitionRejected, "pending completion cannot acquire UI during exit");
            }
            var startup = ModuleManager.StartUpModule(_owner);
            yield return startup;
            Check(startup.Exception == null && _owner.State == ModuleState.Running, "explicit owner started");
            using var invalidInput = UIInputAcceptance.CreateInvalidSystem();
            _rootObject = Instantiate(rootPrefab);
            _rootObject.name = "UI34.OwnedRoot";
            _root = _rootObject.GetComponentInChildren<UIRootContext>();
            _tips = _rootObject.GetComponentInChildren<UITipsPresenter>();
            Check(_root && _tips, "formal template root and Tips bindings");
            _root.Canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _root.Canvas.worldCamera = null;
            _root.GetComponent<AutomaticAdaptationCanvasScaler>().Configure(new Vector2(1280, 720), false, 0.5f);
            VerifyMissingLayerDiagnostic();
            _first = _owner.OpenPanel(ColorPrefab,
                new ColorSelectorArgs(new Color(1, 0, 0, 0.4f), _ => _changes++), _root, Multiple);
            _second = _owner.OpenPanel(ColorPrefab, new ColorSelectorArgs(Color.blue), _root, Multiple);
            _first.GetComponent<RectTransform>().anchoredPosition = new Vector2(-250, 0);
            _second.GetComponent<RectTransform>().anchoredPosition = new Vector2(250, 0);
            Check(_first != _second && _first.CurrentColor.r == 1 && _second.CurrentColor.b == 1, "independent initial colors");
            var system = EventSystem.current;
            yield return null;
            Check(system && system.currentInputModule is InputSystemUIInputModule, "Both selects real InputSystemUIInputModule");
            invalidInput.Verify(system);
            var input = (InputSystemUIInputModule)system.currentInputModule;
            // 仅过滤本验收场景自建输入模块的非持久 runtime actions；不触碰原游戏输入。
            _actions = input.actionsAsset;
            _mouse = InputSystem.AddDevice<Mouse>("UI34.Mouse");
            _keyboard = InputSystem.AddDevice<Keyboard>("UI34.Keyboard");
            _previousDevices = _actions.devices;
            _actions.devices = new InputDevice[] { _mouse, _keyboard };
            yield return null;
            yield return VerifyAuthoredControls();
            Canvas.ForceUpdateCanvases();
            var selector = _first.GetComponentInChildren<ColorSelector>();
            var wheel = selector.GetComponent<RectTransform>();
            QueueMouse(Point(wheel, new Vector2(-0.44f, 0.7621024f)), false);
            yield return null;
            QueueMouse(Point(wheel, new Vector2(-0.44f, 0.7621024f)), true);
            yield return null;
            Check(_first.CurrentColor.g > 0.99f && _changes == 1,
                $"module-dispatched Overlay hue selection: color={_first.CurrentColor} changes={_changes} focused={system.isFocused} " +
                $"point={input.point.action.ReadValue<Vector2>()} pressed={input.leftClick.action.IsPressed()} " +
                $"hit={input.GetLastRaycastResult(_mouse.deviceId).gameObject} screen={Screen.width}x{Screen.height} " +
                $"raw={_mouse.position.ReadValue()} mouseEnabled={_mouse.enabled} actionEnabled={input.point.action.enabled} " +
                $"applicationFocus={Application.isFocused} updateMode={InputSystem.settings.updateMode}");
            _root.GetComponent<AutomaticAdaptationCanvasScaler>().Configure(new Vector2(1000, 800), false, 0.25f);
            yield return null;
            Canvas.ForceUpdateCanvases();
            QueueMouse(Point(wheel, new Vector2(-0.44f, -0.7621024f)), true);
            yield return null;
            Check(_first.CurrentColor.b > 0.99f && Mathf.Abs(_first.CurrentColor.a - 0.4f) < 0.001f && _second.CurrentColor == Color.blue,
                "drag after adaptation preserves alpha and other instance");
            QueueMouse(Point(wheel, new Vector2(-0.44f, -0.7621024f)), false);
            yield return null;
            _first.UpdateDisplay(new PanelOverrides { Priority = 100 });
            var focus = _first.GetComponentInChildren<Button>();
            Check(PanelManager.GetFocusedPanel(_root) == _first, "focus restoration target is the current navigable window");
            system.SetSelectedGameObject(focus.gameObject);
            var modal = _owner.OpenPanel(ColorPrefab, new ColorSelectorArgs(Color.white), _root,
                new PanelOverrides { InstanceMode = PanelInstanceMode.Multiple, Modal = true, Layer = 1 });
            yield return null;
            Check(_first.IsInputBlocked && !focus.IsInteractable() && system.currentSelectedGameObject != focus.gameObject, "modal blocks navigation and focus");
            Check(UIPointer.CheckPositionOnUI(new Vector2(5, 5)), "formal mask blocks outside content");
            modal.Close();
            Check(!_first.IsInputBlocked && focus.IsInteractable() && system.currentSelectedGameObject == focus.gameObject, "modal restores valid focus");
            yield return VerifyRootHudModal();
            yield return VerifyNestedPanelOwnership();
            yield return VerifyOpenAndCloseOrder();
            yield return VerifyNativeCaptureGate();
            yield return UIInputAcceptance.Run(_owner, _root, ColorPrefab, _first, _second, input, _mouse);
            system.SetSelectedGameObject(focus.gameObject);
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.Enter));
            yield return null;
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
            yield return null;
            Check(_first.Module == null, "real keyboard Submit closes focused window");
            int oldChanges = _changes;
            _first = _owner.OpenPanel(ColorPrefab, new ColorSelectorArgs(Color.red), _root, Multiple);
            Check(_first.CurrentColor == Color.red, "new session resets initial color");
            Check(_changes == oldChanges, "initial synchronization does not invoke old callback");
            _first.GetComponent<RectTransform>().anchoredPosition = new Vector2(-250, 0);
            var camera = _rootObject.GetComponentInChildren<Camera>(true);
            camera.gameObject.SetActive(true);
            _root.Canvas.renderMode = RenderMode.ScreenSpaceCamera;
            _root.Canvas.worldCamera = camera;
            _root.Canvas.planeDistance = 5;
            yield return null;
            Canvas.ForceUpdateCanvases();
            wheel = _first.GetComponentInChildren<ColorSelector>().GetComponent<RectTransform>();
            QueueMouse(Point(wheel, new Vector2(-0.44f, 0.7621024f)), false);
            yield return null;
            QueueMouse(Point(wheel, new Vector2(-0.44f, 0.7621024f)), true);
            yield return null;
            QueueMouse(Point(wheel, new Vector2(-0.44f, 0.7621024f)), false);
            yield return null;
            Check(_first.CurrentColor.g > 0.99f && _changes == oldChanges, "Camera input on reused session has no old callback");
            CheckRender(_first, _second);
            var tip = _tips.Show(_owner, "UI34 Tips", duration: 0.05f, fade: false);
            var deadline = Time.realtimeSinceStartup + 3;
            while (!tip.IsDone && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Check(tip.IsDone && tip.Result == UITipResult.Completed && _tips.ActiveCount == 0, "formal Tips completes and returns owned item");
            var close = _first.GetComponentInChildren<Button>();
            var closePoint = RectTransformUtility.WorldToScreenPoint(EventCamera, close.transform.position);
            QueueMouse(closePoint, false);
            yield return null;
            QueueMouse(closePoint, true);
            yield return null;
            QueueMouse(closePoint, false);
            yield return null;
            Check(_first.Module == null, "module-dispatched close button");
            var pending = _owner.OpenPanelAsync(ColorPrefab, new ColorSelectorArgs(Color.white), root: _root, overrides: Multiple);
            pending.Abort();
            Check(pending.Status == PanelOpenStatus.Canceled, "pending Abort stable terminal state");
            pending = _owner.OpenPanelAsync(ColorPrefab, new ColorSelectorArgs(Color.white), root: _root, overrides: Multiple);
            _owner.Close();
            Check(pending.Status == PanelOpenStatus.Invalidated && _second.Module == null, "owner exit invalidates pending and both window sessions");
            var restart = ModuleManager.StartUpModule(_owner);
            yield return restart;
            Check(_owner.State == ModuleState.Running, "owner restarts without stale key");
            _first = _owner.OpenPanel(ColorPrefab, new ColorSelectorArgs(Color.magenta), _root, Multiple);
            Check(_first.CurrentColor == Color.magenta, "window safely rebuilt after owner restart");
            ReleaseDevices();
            yield return UIInputAcceptance.VerifyExternalHandoff(_root, _first);
            Result = "READY round=" + Round;
            Debug.Log("UI34 " + Result + " platform=" + Application.platform + " input=InputSystemUIInputModule");
            if (!Application.isEditor)
            {
                _owner.Close();
                Destroy(_rootObject);
                yield return null;
                yield return null;
                Check(!_rootObject && !EventSystem.current, "last owned root releases input host in Player");
#if YL_UI_ACCEPTANCE && UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD
                yield return new DebuggerAcceptance().Run();
#endif
                var lastStartup = ModuleManager.StartUpModule(_owner);
                yield return lastStartup;
                var quitting = _owner.OpenPanelAsync(ColorPrefab, new ColorSelectorArgs(Color.white), overrides: Multiple);
                Check(!quitting.IsDone, "Player quit probe is genuinely pending");
                quitting.AddCompleteEvent(request =>
                {
                    Check(request.Status == PanelOpenStatus.Invalidated, "actual Player quit invalidates pending");
                    Result = "PLAYER_PASS";
                    Debug.Log("UI34 " + Result);
                    Debug.Log("UI34 QUIT_PENDING_PASS");
                    WritePlayerEvidence();
                });
                Result = "PLAYER_READY_FOR_QUIT";
                Debug.Log("UI34 " + Result);
                Application.Quit(0);
            }
        }

        [Serializable]
        private sealed class PlayerEvidence
        {
            public int schemaVersion = 1;
            public string resultId;
            public int pid;
            public string unityVersion = Application.unityVersion;
#if ENABLE_IL2CPP
            public string backend = "IL2CPP";
#else
            public string backend = "Mono";
#endif
            public string platform = Application.platform.ToString();
            public bool development = Debug.isDebugBuild;
            public bool batchMode = Application.isBatchMode;
            public string graphicsDevice = SystemInfo.graphicsDeviceType.ToString();
            public string status = Result;
        }

        // 手动构建仍可直接运行。自动验收仅在真实退出回调中创建本轮报告。
        private static void WritePlayerEvidence()
        {
            var args = Environment.GetCommandLineArgs();
            int option = Array.IndexOf(args, "-ylUIResult");
            if (option < 0)
            {
                return;
            }
            string path = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "result-1.json");
            if (option + 2 >= args.Length || !Guid.TryParseExact(args[option + 1], "N", out _) ||
                !string.Equals(Path.GetFullPath(args[option + 2]), path, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("UI Player report must belong to the running Player.");
            }

            using var process = System.Diagnostics.Process.GetCurrentProcess();
            var report = new PlayerEvidence { resultId = args[option + 1], pid = process.Id };
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            using var writer = new StreamWriter(file, new System.Text.UTF8Encoding(false));
            writer.Write(JsonUtility.ToJson(report));
        }

        /// <summary>在 Editor 已暂停的真实 Play 内调用，留下真正在途请求供退出路径处理。</summary>
        public void PrepareExit()
        {
            Check(Application.isPlaying && _first.IsLoaded, "exit probe requires live session");
            _first.Close();
            _wasExitAcquisitionRejected = false;
            _previousPending = _owner.OpenPanelAsync(ColorPrefab,
                new ColorSelectorArgs(Color.red, _ => _oldColorCalls++), _root, Multiple);
            Check(!_previousPending.IsDone, "exit probe is genuinely pending");
            _previousPending.AddCompleteEvent(_ =>
            {
                try
                {
                    _owner.OpenPanel(ColorPrefab, new ColorSelectorArgs(Color.white), root: _root, overrides: Multiple);
                }
                catch (InvalidOperationException error)
                {
                    _wasExitAcquisitionRejected = error.Message == "Views cannot be acquired outside an active execution session.";
                }
            });
            _previousTip = _tips.Show(_owner, "Exit-owned tip", duration: 60, completed: _ => _oldTipCalls++);
            _expectedTipCalls = _oldTipCalls + 1;
            _previousRoot = _rootObject;
            _previousWindow = _second;
            PanelManager.CanvasCreated = _ => _oldHookCalls++;
            Debug.Log("UI34 EXIT_ARMED round=" + Round);
        }

        public static string VerifyExit()
        {
            Check(_previousPending.IsDone && _previousPending.Status == PanelOpenStatus.Invalidated, "real Play exit terminates pending");
            Check(_previousTip.IsDone && _oldTipCalls == _expectedTipCalls, "real Play exit terminates Tips exactly once");
            Check(!_previousRoot && !_previousWindow && PanelManager.CanvasCreated == null, "real Play exit destroys own root and clears hook");
            Check(_wasExitAcquisitionRejected, "real Play exit rejects callback acquisition");
            return "EXIT_PASS round=" + Round;
        }

        private IEnumerator VerifyAuthoredControls()
        {
            var template = authoredPrefab.GetComponent<UIAuthoredPanel>();
            var dialog = dialogPrefab.GetComponent<DialogPanel>();
            var panel = _owner.OpenPanel(template, Round, _root);
            yield return null;
            Check(panel.Round == Round && panel.Normal && panel.Virtual && PanelManager.GetFocusedPanel(_root) == panel,
                "typed panel and generated references are live");
            yield return UIListAcceptance.Run(panel.Normal, panel.Virtual, QueueMouse, Round);

            // 用列表内的真实 Button 和 ScrollRect 检查输入被模态窗口打断后的归属。
            int clicks = 0;
            int listeners = 0;
            var records = new YLFramework.Binding.BindableList<int>();
            for (int index = 0; index < 30; index++)
            {
                records.Add(index);
            }
            void Draw(UIListItem item, int value)
            {
                var row = item.View.GetComponent<UIAuthoredItem>();
                row.Draw(value);
                row.Clicked = () => clicks++;
                listeners++;
                item.OnUnbind(() =>
                {
                    row.Clicked = null;
                    listeners--;
                });
            }
            panel.Virtual.Bind(records, Draw);
            Check(panel.Virtual.ScrollTo(0), "inventory can return to its first row");
            panel.Hide();
            records.Add(30);
            panel.Show();
            yield return null;
            Canvas.ForceUpdateCanvases();
            var scroll = panel.Virtual.GetComponent<ScrollRect>();
            Check(listeners == panel.Virtual.ActiveCount && listeners > 1 && panel.Virtual.Count == records.Count,
                "show restores current list data");
            var position = Point(scroll.viewport, Vector2.zero);
            QueueMouse(position, false);
            yield return null;
            InputSystem.QueueStateEvent(_mouse, new MouseState { position = position, scroll = Vector2.down * 120 });
            yield return null;
            Check(scroll.content.anchoredPosition.y > 0, "mouse wheel moves the virtual list");
            Check(panel.Virtual.ScrollTo(0), "can return after mouse wheel input");
            yield return null;
            QueueMouse(position, true);
            yield return null;
            var drag = position + Vector2.up * 42;
            QueueMouse(drag, true);
            yield return null;
            QueueMouse(drag + Vector2.up * 45, true);
            yield return null;
            Check(scroll.content.anchoredPosition.y > 0, "native drag moves the virtual list");
            var answer = DialogPanel.Confirm(_owner, dialog, "Remove entry?", "Keep the list behind this dialog.", root: _root);
            yield return null;
            Check(answer.Handle.IsValid && panel.IsInputBlocked &&
                PanelManager.GetModalPanel(_root) is DialogPanel, "modal owns input over a dragging list");
            QueueMouse(drag, false);
            yield return null;
            Check(clicks == 0, "drag release cannot click an entry under the modal");
            yield return Press(Key.Escape);
            Check(answer.Result == DialogResult.Canceled && !panel.IsInputBlocked, "navigation cancellation restores inventory");

            var focus = panel.transform.Find("Surface/Close").GetComponent<Button>();
            EventSystem.current.SetSelectedGameObject(focus.gameObject);
            var lower = DialogPanel.Confirm(_owner, dialog, "Remove entry?", "Waiting for your answer.", root: _root);
            var upper = DialogPanel.Message(_owner, dialog, "Inventory", "Return to the previous question.", root: _root);
            yield return null;
            Check(PanelManager.GetFocusedPanel(_root) is DialogPanel &&
                EventSystem.current.currentSelectedGameObject.name == "Confirm", "message focuses the visible button");
            yield return Press(Key.Enter);
            Check(upper.Result == DialogResult.Confirmed && !lower.IsDone &&
                EventSystem.current.currentSelectedGameObject.name == "Cancel", "Submit only answers the message");
            var modal = (DialogPanel)PanelManager.GetModalPanel(_root);
            var confirm = (RectTransform)modal.transform.Find("Card/Actions/Confirm");
            Vector2 point = Point(confirm, Vector2.zero);
            QueueMouse(point, false);
            yield return null;
            QueueMouse(point, true);
            yield return null;
            QueueMouse(point, false);
            yield return null;
            Check(lower.Result == DialogResult.Confirmed && EventSystem.current.currentSelectedGameObject == focus.gameObject,
                "mouse confirms the lower request and restores the panel's selection");
            Check(panel.Virtual.ScrollTo(0), "reset position before closing during a press");
            QueueMouse(position, false);
            yield return null;
            QueueMouse(position, true);
            yield return null;
            Check(EventSystem.current.currentSelectedGameObject &&
                EventSystem.current.currentSelectedGameObject.GetComponent<UIAuthoredItem>(), "pressed a live inventory row");
            Check(panel.CaptureHandle().TryClose(), "close inventory");
            records.Clear();
            Check(listeners == 0 && panel.Virtual.Count == 0, "cached panel left no item listeners");
            var reopened = _owner.OpenPanel(template, Round + 1, _root);
            Check(reopened == panel && reopened.Round == Round + 1, "cached panel receives fresh typed arguments");
            reopened.Virtual.Refresh(new int[20], Draw);
            yield return null;
            QueueMouse(position, false);
            yield return null;
            Check(clicks == 0, "releasing a pre-close pointer must not click the new display");
            QueueMouse(position, true);
            yield return null;
            QueueMouse(position, false);
            yield return null;
            Check(clicks == 1, "new display accepts a fresh click");
            EventSystem.current.SetSelectedGameObject(focus.gameObject);
            yield return Press(Key.Enter);
            Check(!reopened.IsLoaded && listeners == 0, "generated close handler removes the reopened panel and listeners");
            Debug.Log("UI34 AUTHORED_CONTROLS_PASS");
        }

        private IEnumerator Press(Key key)
        {
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState(key));
            yield return null;
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
            yield return null;
        }

        private Vector2 Point(RectTransform wheel, Vector2 normalized)
            => RectTransformUtility.WorldToScreenPoint(EventCamera, wheel.TransformPoint(wheel.rect.center + normalized * Mathf.Min(wheel.rect.width, wheel.rect.height) * 0.5f));
        private Camera EventCamera => _root.Canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _root.Canvas.worldCamera;
        private static PanelOverrides Multiple => new PanelOverrides { InstanceMode = PanelInstanceMode.Multiple };

        // 同一个入口在 Editor 和 Windows64 IL2CPP 中运行；私有指针布局不匹配必须明确失败。
        private IEnumerator VerifyRootHudModal()
        {
            var hud = new GameObject("Launcher", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
            var template = new GameObject("HudModal", typeof(RectTransform));
            template.SetActive(false);
            var prefab = template.AddComponent<UIAcceptanceDropdownModal>();
            var confirm = new GameObject("Confirm", typeof(RectTransform), typeof(Image), typeof(Button));
            confirm.transform.SetParent(template.transform, false);
            var open = new GameObject("Open A", typeof(RectTransform), typeof(Image), typeof(Button));
            UIAcceptanceDropdownModal modal = null;
            try
            {
                hud.transform.SetParent(_root.transform, false);
                hud.GetComponent<Canvas>().overrideSorting = true;
                hud.GetComponent<Canvas>().sortingOrder = 30000;
                open.transform.SetParent(hud.transform, false);
                int opens = 0, submits = 0;
                var options = new PanelOverrides { Modal = true, ParticipatesInTop = false, Layer = 1, InstanceMode = PanelInstanceMode.Multiple };
                open.GetComponent<Button>().onClick.AddListener(() =>
                {
                    opens++;
                    modal = _owner.OpenPanel(prefab, _root, options);
                    modal.gameObject.SetActive(true);
                    modal.GetComponentInChildren<Button>().onClick.AddListener(() => submits++);
                });
                yield return null;
                Canvas.ForceUpdateCanvases();
                Vector2 point = RectTransformUtility.WorldToScreenPoint(EventCamera, open.transform.position);
                QueueMouse(point, false);
                yield return null;
                QueueMouse(point, true);
                yield return null;
                QueueMouse(point, false);
                yield return null;
                Check(opens == 1 && modal && EventSystem.current.currentSelectedGameObject == modal.GetComponentInChildren<Button>().gameObject,
                    "native launcher click gives the modal navigation focus");
                InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.Enter));
                yield return null;
                InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
                yield return null;
                Check(opens == 1 && submits == 1, "Submit reaches only modal");
                modal.Close();
                Check(EventSystem.current.currentSelectedGameObject == open, "launcher focus restored");
                QueueMouse(point, true);
                yield return null;
                modal = _owner.OpenPanel(prefab, _root, options);
                modal.gameObject.SetActive(true);
                modal.Close();
                QueueMouse(point, false);
                yield return null;
                Check(opens == 1, "old HUD press cannot click through modal close");
                Debug.Log("UI34 ROOT_HUD_MODAL_PASS");
            }
            finally
            {
                if (modal && modal.IsLoaded)
                {
                    modal.Close();
                }
                hud.SetActive(false);
                Destroy(hud);
                Destroy(template);
            }
        }

        private void VerifyMissingLayerDiagnostic()
        {
            const int layer = 99;
            try
            {
                _owner.OpenPanel(ColorPrefab, new ColorSelectorArgs(Color.white), _root, new PanelOverrides { Layer = layer });
                throw new InvalidOperationException("Opening a Panel in an unconfigured layer unexpectedly succeeded.");
            }
            catch (ArgumentOutOfRangeException error)
            {
                Check(error.Message.Contains($"Panel Layer {layer}") && error.Message.Contains($"「{_root.name}」"),
                    "missing layer reports the requested number and the actual root");
                Debug.Log("UI34 MISSING_LAYER_DIAGNOSTIC_PASS " + error.Message);
            }
        }

        private IEnumerator VerifyOpenAndCloseOrder()
        {
            var template = new GameObject("OpenOrder", typeof(RectTransform));
            template.SetActive(false);
            var prefab = template.AddComponent<UIAcceptanceNestedPanel>();
            try
            {
                var first = _owner.OpenPanel(prefab, 1, _root);
                var firstHandle = first.CaptureHandle();
                var reopen = _owner.OpenPanelAsync(prefab, 2, _root, new PanelOverrides { Modal = true, Layer = 1 });
                yield return reopen;
                Check(reopen.Status == PanelOpenStatus.Succeeded && reopen.Panel == first && !firstHandle.IsValid &&
                    first.OpenTarget.layer == 1 && first.OpenTarget.modal && first.DisplayInHook.layer == 0 && first.EffectiveSettings.layer == 1,
                    "OnOpen receives this request's configuration before the previous display is replaced");
                var before = _owner.OpenPanelAsync(prefab, 3, _root);
                OpenPanelRequest<UIAcceptanceNestedPanel> after = null;
                first.Removing = () =>
                {
                    _owner.OpenPanel(prefab, 4, _root);
                    after = _owner.OpenPanelAsync(prefab, 5, _root);
                };
                first.Close();
                yield return before;
                yield return after;
                Check(before.Status == PanelOpenStatus.Invalidated && after != null && after.Status == PanelOpenStatus.Succeeded &&
                    after.Panel.Token == 5 && !reopen.Handle.TryClose() && after.Handle.TryClose(),
                    "only consumers accepted before close are invalidated");
                Debug.Log("UI34 OPEN_CLOSE_ORDER_PASS");
            }
            finally
            {
                Destroy(template);
            }
        }

        private IEnumerator VerifyNestedPanelOwnership()
        {
            var simpleTemplate = new GameObject("ReparentWindow", typeof(RectTransform));
            simpleTemplate.SetActive(false);
            var source = simpleTemplate.AddComponent<UIAcceptanceNestedPanel>();
            var nestedTemplate = new GameObject("CachedWindow", typeof(RectTransform));
            nestedTemplate.SetActive(false);
            var nestedSource = nestedTemplate.AddComponent<UIAcceptanceNestedPanel>();
            var typedChild = new GameObject("TypedChild", typeof(RectTransform));
            typedChild.SetActive(false);
            typedChild.transform.SetParent(nestedTemplate.transform, false);
            typedChild.AddComponent<UIAcceptanceNestedPanel>();
            var control = new GameObject("Action", typeof(RectTransform), typeof(Image), typeof(Button));
            control.transform.SetParent(typedChild.transform, false);
            ((RectTransform)control.transform).sizeDelta = new Vector2(150, 70);

            try
            {
                for (int step = 0; step < 2; step++)
                {
                    var a = _owner.OpenPanel(source, 0, _root, Multiple);
                    var b = _owner.OpenPanel(source, 1, _root, Multiple);
                    var external = new GameObject("BorrowedChild", typeof(RectTransform));
                    try
                    {
                        external.transform.SetParent(a.transform, false);
                        var borrowed = _owner.AttachPanel(external.AddComponent<UIAcceptanceNestedPanel>(), 7);
                        var captured = borrowed.CaptureHandle();
                        external.transform.SetParent(b.transform, false);
                        if (step == 0)
                        {
                            a.Close();
                            Check(captured.IsValid && borrowed.RemovedCount == 0, "closing the former parent preserves the moved child");
                        }
                        b.Close();
                        if (step == 1)
                        {
                            a.Close();
                        }
                        Check(!captured.IsValid && borrowed.Module == null && borrowed.RemovedCount == 1 &&
                              !external.activeSelf && external.transform.parent == _root.GetLayer(0),
                            "closing the current parent retires borrowed child once and leaves it outside the pool");
                    }
                    finally
                    {
                        a.Close();
                        b.Close();
                        Destroy(external);
                    }
                }

                var parent = _owner.OpenPanel(nestedSource, 0, _root);
                var child = parent.transform.Find("TypedChild").GetComponent<UIAcceptanceNestedPanel>();
                var button = child.GetComponentInChildren<Button>(true);
                int clicks = 0;
                button.onClick.AddListener(() => clicks++);
                _owner.AttachPanel(child, 19);
                child.UpdateDisplay(new PanelOverrides { Priority = int.MaxValue });
                child.gameObject.SetActive(true);
                var handle = child.CaptureHandle();
                yield return null;
                Canvas.ForceUpdateCanvases();
                var point = RectTransformUtility.WorldToScreenPoint(EventCamera, button.transform.position);
                yield return Click(point);
                Check(clicks == 1 && EventSystem.current.currentSelectedGameObject == button.gameObject,
                    "first typed child accepts an actual pointer click");
                parent.Close();
                Check(_owner.OpenPanel(nestedSource, 1, _root) == parent && !handle.IsValid && child.RemovedCount == 1,
                    "parent reuses its instance after retiring the typed child session");
                yield return null;
                Canvas.ForceUpdateCanvases();
                yield return Click(point);
                InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.Enter));
                yield return null;
                InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
                yield return null;
                Check(clicks == 1 && !child.gameObject.activeSelf && !child.IsVisible,
                    "cached typed child receives neither click nor Submit until it is explicitly attached");
                _owner.AttachPanel(child, 29);
                child.UpdateDisplay(new PanelOverrides { Priority = int.MaxValue });
                child.gameObject.SetActive(true);
                yield return null;
                Canvas.ForceUpdateCanvases();
                yield return Click(point);
                Check(clicks == 2 && child.Token == 29 && !handle.TryClose(), "new attachment receives input and new data only");
                parent.Close();
                Debug.Log("UI34 NESTED_PANEL_OWNERSHIP_PASS");
            }
            finally
            {
                Destroy(simpleTemplate);
                Destroy(nestedTemplate);
            }

            IEnumerator Click(Vector2 point)
            {
                QueueMouse(point, false);
                yield return null;
                QueueMouse(point, true);
                yield return null;
                QueueMouse(point, false);
                yield return null;
            }
        }

        private IEnumerator VerifyNativeCaptureGate()
        {
            var container = new GameObject("UIAcceptance.NativeLayout", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            container.transform.SetParent(_first.transform, false);
            ((RectTransform)container.transform).sizeDelta = new Vector2(180, 90);
            var layout = container.GetComponent<HorizontalLayoutGroup>();
            layout.childControlWidth = layout.childControlHeight = false;
            layout.childForceExpandWidth = layout.childForceExpandHeight = false;
            layout.childScaleWidth = layout.childScaleHeight = true;
            layout.childAlignment = TextAnchor.MiddleCenter;
            var control = new GameObject("UIAcceptance.NativeCapture", typeof(RectTransform), typeof(Image), typeof(Button), typeof(CanvasGroup), typeof(UIPanelAcceptancePointerProbe));
            control.transform.SetParent(container.transform, false);
            var rect = (RectTransform)control.transform;
            rect.sizeDelta = new Vector2(120, 70);
            rect.localScale = new Vector3(.9f, 1.1f, 1);
            var business = control.GetComponent<CanvasGroup>();
            business.alpha = .65f;
            var probe = control.GetComponent<UIPanelAcceptancePointerProbe>();
            yield return null;
            yield return null;
            Canvas.ForceUpdateCanvases();
            Check(rect.sizeDelta == new Vector2(120, 70) && control.GetComponents<CanvasGroup>().Length == 1,
                "native layout and readonly driven getter preserve the business control");
            var point = RectTransformUtility.WorldToScreenPoint(EventCamera, rect.position);
            for (int button = 0; button < 3; button++)
            {
                QueueNativeButton(point, (MouseButton)button, false);
                yield return null;
                QueueNativeButton(point, (MouseButton)button, true);
                yield return null;
                var modal = _owner.OpenPanel(ColorPrefab, new ColorSelectorArgs(Color.white), _root,
                    new PanelOverrides { InstanceMode = PanelInstanceMode.Multiple, Modal = true, Layer = 1 });
                yield return null;
                Check(control.GetComponent<Button>().interactable && control.GetComponent<Button>().enabled, "gate preserves business control fields");
                Check(business.interactable && business.blocksRaycasts && !business.ignoreParentGroups && business.alpha == .65f,
                    "gate preserves the original business CanvasGroup");
                Check(!control.GetComponent<Button>().IsInteractable(), "native selectable is blocked without disabling it");
                modal.Close();
                QueueNativeButton(point, (MouseButton)button, false);
                yield return null;
                Check(probe.Clicks[button] == 0, "old physical button cannot click after modal release: " + button);
                QueueNativeButton(point, (MouseButton)button, true);
                yield return null;
                QueueNativeButton(point, (MouseButton)button, false);
                yield return null;
                Check(probe.Clicks[button] == 1, "a fresh button gesture works: " + button);
            }
            Destroy(container);
            yield return null;
            foreach (var movement in new[] { ScrollRect.MovementType.Elastic, ScrollRect.MovementType.Clamped })
            {
                var viewport = new GameObject("UIAcceptance.NativeScroll", typeof(RectTransform), typeof(Image), typeof(ScrollRect), typeof(UIPanelAcceptanceDragProbe));
                viewport.transform.SetParent(_first.transform, false);
                ((RectTransform)viewport.transform).sizeDelta = new Vector2(220, 220);
                var content = new GameObject("Content", typeof(RectTransform));
                content.transform.SetParent(viewport.transform, false);
                var contentRect = (RectTransform)content.transform;
                contentRect.anchorMin = contentRect.anchorMax = contentRect.pivot = Vector2.up;
                contentRect.sizeDelta = new Vector2(800, 800);
                var scroll = viewport.GetComponent<ScrollRect>();
                scroll.content = contentRect;
                scroll.viewport = (RectTransform)viewport.transform;
                scroll.movementType = movement;
                scroll.inertia = true;
                yield return null;
                yield return null;
                Canvas.ForceUpdateCanvases();
                point = RectTransformUtility.WorldToScreenPoint(EventCamera, viewport.transform.position);
                QueueNativeButton(point, MouseButton.Left, false);
                yield return null;
                QueueNativeButton(point, MouseButton.Left, true);
                yield return null;
                QueueNativeButton(point + new Vector2(-30, 30), MouseButton.Left, true);
                yield return null;
                QueueNativeButton(point + new Vector2(-70, 70), MouseButton.Left, true);
                yield return null;
                yield return null; // 由真实 LateUpdate 采样速度，不直接赋值或调用内部更新。
                Check(contentRect.anchoredPosition.sqrMagnitude > 0 && scroll.velocity.sqrMagnitude > 0, "native drag and inertia are exercised");
                if (movement == ScrollRect.MovementType.Elastic)
                {
                    QueueNativeButton(point + new Vector2(120, -120), MouseButton.Left, true);
                    yield return null;
                }
                var modal = _owner.OpenPanel(ColorPrefab, new ColorSelectorArgs(Color.white), _root,
                    new PanelOverrides { InstanceMode = PanelInstanceMode.Multiple, Modal = true, Layer = 1 });
                var stopped = contentRect.anchoredPosition;
                var dragProbe = viewport.GetComponent<UIPanelAcceptanceDragProbe>();
                int stoppedDrags = dragProbe.drags;
                Check(scroll.velocity == Vector2.zero && scroll.enabled && scroll.inertia, "cancel stops inertia without disabling business state");
                yield return null;
                yield return null;
                Check(dragProbe.drags == stoppedDrags, "blocked scroll cannot receive the old drag for " + movement);
                if (movement == ScrollRect.MovementType.Clamped)
                {
                    Check(contentRect.anchoredPosition == stopped, "clamped content has no remaining inertia");
                }

                modal.Close();
                QueueNativeButton(point, MouseButton.Left, true);
                yield return null;
                Check(dragProbe.drags == stoppedDrags, "the old held gesture cannot resume; elastic return is allowed");
                QueueNativeButton(point, MouseButton.Left, false);
                yield return null;
                Destroy(viewport);
                yield return null;
            }
            Debug.Log("UI_PANEL_NATIVE_CAPTURE_GATE_REACHED: runtime checks completed; no independent final acceptance claim");
        }
        private void QueueNativeButton(Vector2 point, MouseButton button, bool pressed)
            => InputSystem.QueueStateEvent(_mouse, new MouseState { position = point }.WithButton(button, pressed));

        private void QueueMouse(Vector2 position, bool pressed)
            => InputSystem.QueueStateEvent(_mouse, new MouseState { position = position, buttons = (ushort)(pressed ? 1 : 0) });

        private void CheckRender(ColorSelectorWindow green, ColorSelectorWindow blue)
        {
            var camera = _root.Canvas.worldCamera;
            var target = new RenderTexture(Screen.width, Screen.height, 24);
            var texture = new Texture2D(Screen.width, Screen.height, TextureFormat.RGB24, false);
            var previous = camera.targetTexture;
            var active = RenderTexture.active;
            try
            {
                camera.targetTexture = target;
                camera.Render();
                RenderTexture.active = target;
                texture.ReadPixels(new Rect(0, 0, Screen.width, Screen.height), 0, 0);
                texture.Apply();
                foreach (var window in new[] { green, blue })
                {
                    var wheel = window.GetComponentInChildren<ColorSelector>().GetComponent<RectTransform>();
                    var point = Point(wheel, new Vector2(0, 0.4f));
                    var pixel = texture.GetPixel((int)point.x, (int)point.y);
                    var color = window.CurrentColor;
                    Check(color.g > 0.9f ? pixel.g > pixel.r + 0.1f && pixel.g > pixel.b + 0.1f : pixel.b > pixel.r + 0.1f && pixel.b > pixel.g + 0.1f,
                        "native Camera render matches independent triangle hue: " + pixel);
                }
            }
            finally
            {
                camera.targetTexture = previous;
                RenderTexture.active = active;
                Destroy(texture);
                Destroy(target);
            }
        }

        private void ReleaseDevices()
        {
            if (_actions)
            {
                _actions.devices = _previousDevices;
            }

            _actions = null;
            if (_mouse != null)
            {
                InputSystem.RemoveDevice(_mouse);
            }

            if (_keyboard != null)
            {
                InputSystem.RemoveDevice(_keyboard);
            }

            _mouse = null;
            _keyboard = null;
        }

        private void OnDestroy() => ReleaseDevices();
        private static void Check(bool condition, string contract)
        {
            if (!condition)
            {
                throw new InvalidOperationException("UI34 contract: " + contract);
            }

            Debug.Log("UI34 CHECK " + contract);
        }

        private sealed class AcceptanceModule : Module
        {
        }
    }

    public sealed class UIAcceptanceNestedPanel : Panel<int>
    {
        internal int Token
        {
            get; private set;
        }
        internal int RemovedCount
        {
            get; private set;
        }

        internal PanelConfig OpenTarget;
        internal PanelConfig DisplayInHook;
        internal Action Removing;

        protected override void OnOpen(int token)
        {
            Token = token;
            OpenTarget = OpeningSettings;
            DisplayInHook = EffectiveSettings;
        }

        protected override void OnRemove()
        {
            RemovedCount++;
            var callback = Removing;
            Removing = null;
            callback?.Invoke();
        }
    }
}
