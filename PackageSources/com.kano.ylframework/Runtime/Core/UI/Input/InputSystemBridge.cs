using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using YLFramework.Singletons;

namespace YLFramework.Core
{
    /// <summary>
    /// 运行时为 EventSystem 补充输入模块，并以反射方式访问 InputSystem，
    /// 避免框架程序集在未安装 InputSystem 包的工程产生编译依赖。
    /// </summary>
    internal static class InputSystemBridge
    {
        private const string InputSystemAssembly = "Unity.InputSystem";
        private const string InputSystemModuleName = "UnityEngine.InputSystem.UI.InputSystemUIInputModule";
        private const string InputSystemModuleTypeName = InputSystemModuleName + ", " + InputSystemAssembly;
        private const string MouseTypeName = "UnityEngine.InputSystem.Mouse, " + InputSystemAssembly;
        private const string Vector2ControlTypeName = "UnityEngine.InputSystem.Controls.Vector2Control, " + InputSystemAssembly;

        private static bool _hasWarnedAboutInputModuleFallback;
        private static bool _hasWarnedAboutMouseReflection;
        private static readonly FieldInfo _activeSystems = typeof(EventSystem).GetField("m_EventSystems", BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly (string Property, string Action)[] _uiActions =
        {
            ("point", "Point"), ("leftClick", "Click"), ("rightClick", "RightClick"),
            ("middleClick", "MiddleClick"), ("scrollWheel", "ScrollWheel"), ("move", "Navigate"),
            ("submit", "Submit"), ("cancel", "Cancel"), ("trackedDevicePosition", "TrackedDevicePosition"),
            ("trackedDeviceOrientation", "TrackedDeviceOrientation")
        };

        // UGUI 没有公开 active 系统枚举 API。仅只读现有小集合，避免自建系统服务时每帧全场景扫描。
        internal static EventSystem FindExternalSystem(GameObject owned, List<BaseInputModule> modules, out int externalCount)
        {
            if (_activeSystems == null)
            {
                throw new MissingFieldException(typeof(EventSystem).FullName, "m_EventSystems");
            }

            externalCount = 0;
            EventSystem usable = null;
            var systems = (List<EventSystem>)_activeSystems.GetValue(null);
            foreach (var candidate in systems)
            {
                if (!candidate || candidate.gameObject == owned || !candidate.isActiveAndEnabled)
                {
                    continue;
                }

                externalCount++;
                if (!usable && HasUsableModule(candidate, modules))
                {
                    usable = candidate;
                }
            }

            modules.Clear();
            return usable;
        }

        /// <summary>按后端和模块配置判断 UGUI 能否安全地使用此系统。</summary>
        private static bool HasUsableModule(EventSystem system, List<BaseInputModule> modules)
        {
            system.GetComponents(modules);
            bool usable = false;
            foreach (var module in modules)
            {
                if (!module || !module.isActiveAndEnabled)
                {
                    continue;
                }

                // EventSystem 也会 Tick 和探测非当前的启用模块，混入无法保证精确捕获的模块仍会影响输入。
                if (!SupportsPointerCapture(module))
                {
                    return false;
                }
                if (!IsModuleSupported(module))
                {
                    continue;
                }

                if (IsInputSystemModule(module) && !HasEnabledInputAction(system, module))
                {
                    return false;
                }

                usable = true;
            }

            modules.Clear();
            return usable;
        }

        private static bool IsModuleSupported(BaseInputModule module)
        {
#if ENABLE_LEGACY_INPUT_MANAGER
#pragma warning disable CS0618
            if (module is TouchInputModule touch)
            {
                // 直接判断原生条件。TouchInputModule.IsModuleSupported 访问 input 时可能懒挂 BaseInput。
                return touch.forceModuleActive || (touch.inputOverride ? touch.inputOverride.touchSupported : Input.touchSupported);
            }
#pragma warning restore CS0618
#endif
            return module.IsModuleSupported();
        }

        internal static bool IsInputSystemModule(BaseInputModule module)
        {
            for (var type = module ? module.GetType() : null; type != null; type = type.BaseType)
            {
                if (type.FullName == InputSystemModuleName)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsLegacyPointerModule(BaseInputModule module)
        {
#pragma warning disable CS0618
            // UGUI 仍允许运行旧场景所带的 TouchInputModule，其捕获直接存放在 PointerEventData。
            return module is StandaloneInputModule || module is TouchInputModule;
#pragma warning restore CS0618
        }

        internal static bool SupportsPointerCapture(BaseInputModule module)
        {
#if ENABLE_LEGACY_INPUT_MANAGER
            if (IsLegacyPointerModule(module))
            {
                return true;
            }
#endif
#if ENABLE_INPUT_SYSTEM
            return IsInputSystemModule(module);
#else
            return false;
#endif
        }

        private static bool HasEnabledInputAction(EventSystem system, BaseInputModule module)
        {
#if ENABLE_INPUT_SYSTEM
            var type = module.GetType();
            foreach (var binding in _uiActions)
            {
                if (!system.sendNavigationEvents && (binding.Property == "move" || binding.Property == "submit" || binding.Property == "cancel"))
                {
                    continue;
                }

                var reference = type.GetProperty(binding.Property).GetValue(module) as UnityEngine.Object;
                var action = reference ? reference.GetType().GetProperty("action").GetValue(reference) : null;
                if (action != null && (bool)action.GetType().GetProperty("enabled").GetValue(action) && HasEffectiveBinding(action))
                {
                    return true;
                }
            }
#endif
            return false;
        }

#if ENABLE_INPUT_SYSTEM
        private static bool HasEffectiveBinding(object action)
        {
            var actionType = action.GetType();
            var actionMask = actionType.GetProperty("bindingMask").GetValue(action);
            var map = actionType.GetProperty("actionMap").GetValue(action);
            var mapMask = map?.GetType().GetProperty("bindingMask").GetValue(map);
            var asset = map?.GetType().GetProperty("asset").GetValue(map);
            var assetMask = asset?.GetType().GetProperty("bindingMask").GetValue(asset);
            // map.devices 的 getter 已合并其 asset 的设备范围。未限定设备时保留热插拔能力。
            if (map?.GetType().GetProperty("devices").GetValue(map) != null)
            {
                var controls = actionType.GetProperty("controls").GetValue(action);
                if ((int)controls.GetType().GetProperty("Count").GetValue(controls) == 0)
                {
                    return false;
                }
            }
            var bindings = (IEnumerable)actionType.GetProperty("bindings").GetValue(action);
            bool hasComposite = false;
            foreach (var binding in bindings)
            {
                var type = binding.GetType();
                var path = (string)type.GetProperty("effectivePath").GetValue(binding);
                if ((bool)type.GetProperty("isComposite").GetValue(binding))
                {
                    hasComposite = !string.IsNullOrEmpty(path);
                    continue;
                }

                bool isPart = (bool)type.GetProperty("isPartOfComposite").GetValue(binding);
                if (!isPart)
                {
                    hasComposite = false;
                }

                // 沿用 InputBinding 自身的 mask 匹配规则，无需等待任何物理设备在线。
                if (!string.IsNullOrEmpty(path) && (!isPart || hasComposite) &&
                    MatchesBindingMask(binding, assetMask) && MatchesBindingMask(binding, mapMask) && MatchesBindingMask(binding, actionMask))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool MatchesBindingMask(object binding, object mask)
        {
            if (mask == null)
            {
                return true;
            }

            // Resolver 把无 group 的绑定视为匹配任意 group，其他筛选仍由公开 Matches 判断。
            var type = binding.GetType();
            var groups = type.GetProperty("groups");
            var maskGroups = groups.GetValue(mask);
            if (string.IsNullOrEmpty((string)groups.GetValue(binding)))
            {
                groups.SetValue(mask, null);
            }
            try
            {
                var matches = type.GetMethod("Matches", new[] { type });
                return (bool)matches.Invoke(mask, new[] { binding });
            }
            finally
            {
                groups.SetValue(mask, maskGroups);
            }
        }
#endif

        // 标准 UGUI 指针没有这两个扩展属性。派生类型仍按实际布局读取设备和触点。
        internal static object GetPointerDevice(PointerEventData data) => data.GetType() == typeof(PointerEventData)
            ? null : data.GetType().GetProperty("device")?.GetValue(data);

        internal static int GetTouchId(PointerEventData data) => data.GetType() == typeof(PointerEventData)
            ? 0 : (int?)data.GetType().GetProperty("touchId")?.GetValue(data) ?? 0;

        /// <summary>按 Input System 的 added 状态确认设备移除；Legacy 无设备对象不视为已移除。</summary>
        internal static bool IsPointerDeviceRemoved(object device)
        {
            if (device == null)
            {
                return false; // Legacy PointerEventData 没有 InputDevice。
            }

            var added = device.GetType().GetProperty("added");
            if (added == null || added.PropertyType != typeof(bool))
            {
                throw new InvalidOperationException("Input System 设备存活布局不匹配，不能确认旧捕获已结束。");
            }

            return !(bool)added.GetValue(device);
        }

        /// <summary>经字段类型核验的 Input System 指针状态访问表，用于精确写回嵌套值类型。</summary>
        private sealed class PointerAdapter
        {
            internal readonly FieldInfo States;
            internal readonly FieldInfo Length;
            internal readonly FieldInfo First;
            internal readonly FieldInfo Additional;
            internal readonly FieldInfo EventData;
            internal readonly FieldInfo ScreenPosition;
            internal readonly FieldInfo ScrollDelta;
            internal readonly FieldInfo[] Buttons;
            internal readonly FieldInfo[] Objects;
            internal readonly FieldInfo Pressed;
            internal readonly FieldInfo Dragging;
            internal readonly FieldInfo IgnoreClick;
            internal readonly FieldInfo ClickCount;
            internal readonly FieldInfo ClickTime;
            internal readonly FieldInfo SameObject;
            internal readonly FieldInfo PressRaycast;
            /// <summary>解析并校验当前模块的内部布局，成员缺失或类型变化时拒绝建立适配器。</summary>
            internal PointerAdapter(Type moduleType)
            {
                FieldInfo Field(Type type, string name) => type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) ??
                    throw new MissingFieldException(type.FullName, name);
                States = Field(moduleType, "m_PointerStates");
                Length = Field(States.FieldType, "length");
                First = Field(States.FieldType, "firstValue");
                Additional = Field(States.FieldType, "additionalValues");
                var pointer = First.FieldType;
                EventData = Field(pointer, "eventData");
                ScreenPosition = Field(pointer, "m_ScreenPosition");
                ScrollDelta = Field(pointer, "m_ScrollDelta");
                Buttons = new[] { Field(pointer, "leftButton"), Field(pointer, "rightButton"), Field(pointer, "middleButton") };
                var button = Buttons[0].FieldType;
                Objects = new[] { Field(button, "m_PressObject"), Field(button, "m_RawPressObject"), Field(button, "m_LastPressObject"), Field(button, "m_DragObject") };
                Pressed = Field(button, "m_IsPressed");
                Dragging = Field(button, "m_Dragging");
                IgnoreClick = Field(button, "m_IgnoreNextClick");
                ClickCount = Field(button, "m_ClickCount");
                ClickTime = Field(button, "m_ClickTime");
                SameObject = Field(button, "m_ClickedOnSameGameObject");
                PressRaycast = Field(button, "m_PressRaycast");
                if (!States.FieldType.IsValueType || !pointer.IsValueType || !button.IsValueType ||
                    Additional.FieldType.GetElementType() != pointer || Length.FieldType != typeof(int) ||
                    !typeof(PointerEventData).IsAssignableFrom(EventData.FieldType) || ScreenPosition.FieldType != typeof(Vector2) ||
                    ScrollDelta.FieldType != typeof(Vector2) || Array.Exists(Buttons, member => member.FieldType != button) ||
                    Array.Exists(Objects, member => member.FieldType != typeof(GameObject)) || SameObject.FieldType != typeof(bool) ||
                    ClickCount.FieldType != typeof(int) || ClickTime.FieldType != typeof(float) ||
                    Pressed.FieldType != typeof(bool) || Dragging.FieldType != typeof(bool) || IgnoreClick.FieldType != typeof(bool) ||
                    PressRaycast.FieldType != typeof(RaycastResult))
                {
                    throw new InvalidOperationException("Input System 指针布局不匹配；需要核实实际包版本和 IL2CPP 保留结果，不能回退为业务字段覆盖。");
                }
            }
        }
        private static PointerAdapter _pointerAdapter;
#if ENABLE_LEGACY_INPUT_MANAGER
        private static readonly MethodInfo _getLegacyPointerData = typeof(PointerInputModule)
            .GetMethod("GetLastPointerEventData", BindingFlags.Instance | BindingFlags.NonPublic);
#endif
        private static readonly MethodInfo _setLastPress = typeof(PointerEventData).GetProperty("lastPress")?.GetSetMethod(true);
        private static readonly Type _tmpInputField = Type.GetType("TMPro.TMP_InputField, Unity.TextMeshPro");
        private static readonly FieldInfo _pendingInputActivation = typeof(InputField)
            .GetField("m_ShouldActivateNextUpdate", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo _pendingTmpActivation = _tmpInputField?
            .GetField("m_ShouldActivateNextUpdate", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly PropertyInfo _tmpIsFocused = _tmpInputField?.GetProperty("isFocused");
        private static readonly FieldInfo _tmpKeyboard = _tmpInputField?
            .GetField("m_SoftKeyboard", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly MethodInfo _deactivateTmp = _tmpInputField?
            .GetMethod("DeactivateInputField", new[] { typeof(bool) });

        internal static bool IsTextInput(Selectable selectable) =>
            selectable is InputField || (_tmpInputField != null && _tmpInputField.IsInstanceOfType(selectable));

        internal static bool IsTextFocused(Selectable selectable)
        {
            if (selectable is InputField input)
            {
                return input.isFocused;
            }

            if (!IsTextInput(selectable))
            {
                return false;
            }
            if (_tmpIsFocused == null)
            {
                throw new MissingMemberException(_tmpInputField.FullName, "isFocused");
            }

            return (bool)_tmpIsFocused.GetValue(selectable);
        }

        /// <summary>清除两个原生文本输入控件已排队的下一帧激活。</summary>
        internal static void CancelPendingTextActivation(Selectable selectable)
        {
            if (!IsTextInput(selectable))
            {
                return;
            }

            var field = selectable is InputField ? _pendingInputActivation : _pendingTmpActivation;
            if (field == null || field.FieldType != typeof(bool))
            {
                throw new InvalidOperationException("文本输入控件延迟激活布局不匹配，不能完成门禁收尾。");
            }

            field.SetValue(selectable, false);
        }

        /// <summary>补收尾在选择回调开出模态后，才完成自身激活的文本控件。</summary>
        internal static void DeactivateBlockedTextInput(Selectable selectable)
        {
            CancelPendingTextActivation(selectable);
            // 原生 Deactivate 在 IsInteractable 已关闭时不关闭软键盘，仍需释放该控件自己打开的键盘。
            TouchScreenKeyboard keyboard;
            if (selectable is InputField input)
            {
                keyboard = input.touchScreenKeyboard;
                if (input.isFocused)
                {
                    input.DeactivateInputField();
                }
            }
            else
            {
                if (_deactivateTmp == null || _tmpKeyboard == null)
                {
                    throw new MissingMemberException(_tmpInputField.FullName, "DeactivateInputField/m_SoftKeyboard");
                }

                keyboard = (TouchScreenKeyboard)_tmpKeyboard.GetValue(selectable);
                if (IsTextFocused(selectable))
                {
                    _deactivateTmp.Invoke(selectable, new object[] { false });
                }
            }

            if (keyboard != null && keyboard.active)
            {
                keyboard.active = false;
            }
        }

        private static PointerAdapter GetPointerAdapter(BaseInputModule module)
        {
            if (_pointerAdapter == null)
            {
                var type = module.GetType();
                while (type.FullName != InputSystemModuleName)
                {
                    type = type.BaseType;
                }

                _pointerAdapter = new PointerAdapter(type);
            }

            return _pointerAdapter;
        }

        private static int FindPointer(PointerAdapter adapter, object states, PointerEventData data, out object pointer)
        {
            int count = (int)adapter.Length.GetValue(states);
            var additional = (Array)adapter.Additional.GetValue(states);
            for (int i = 0; i < count; i++)
            {
                pointer = i == 0 ? adapter.First.GetValue(states) : additional.GetValue(i - 1);
                if (ReferenceEquals(adapter.EventData.GetValue(pointer), data))
                {
                    return i;
                }
            }

            pointer = null;
            return -1;
        }

        /// <summary>撤销仍路由到被阻挡 ScrollRect 的原生滚轮，保留同模块其它窗口和根的输入。</summary>
        internal static void CancelBlockedScroll(PanelInputState owner)
        {
            var system = EventSystem.current;
            var module = system ? system.currentInputModule : null;
            if (!module || !module.isActiveAndEnabled)
            {
                return;
            }

#if ENABLE_LEGACY_INPUT_MANAGER
            if (module is StandaloneInputModule)
            {
                if (_getLegacyPointerData == null || _getLegacyPointerData.ReturnType != typeof(PointerEventData))
                {
                    throw new InvalidOperationException("Legacy 输入模块的鼠标事件缓存布局不匹配，不能取消已缓存的滚轮。");
                }

                var data = (PointerEventData)_getLegacyPointerData.Invoke(module, new object[] { PointerInputModule.kMouseLeftId });
                if (data != null && data.scrollDelta != Vector2.zero && OwnsScrollTarget(owner, data))
                {
                    data.scrollDelta = Vector2.zero;
                }
                return;
            }
#endif
            if (!IsInputSystemModule(module))
            {
                return;
            }

            var adapter = GetPointerAdapter(module);
            object states = adapter.States.GetValue(module);
            int count = (int)adapter.Length.GetValue(states);
            var additional = (Array)adapter.Additional.GetValue(states);
            for (int i = 0; i < count; i++)
            {
                var pointer = i == 0 ? adapter.First.GetValue(states) : additional.GetValue(i - 1);
                if ((Vector2)adapter.ScrollDelta.GetValue(pointer) == Vector2.zero)
                {
                    continue;
                }

                var data = (PointerEventData)adapter.EventData.GetValue(pointer);
                // 其它指针可能已有新位置、仍在等待本帧 Raycast。旧命中不能吞掉它移往另一根时的滚轮。
                if (data == null || (Cursor.lockState != CursorLockMode.Locked &&
                    !data.position.Equals((Vector2)adapter.ScreenPosition.GetValue(pointer))) || !OwnsScrollTarget(owner, data))
                {
                    continue;
                }

                adapter.ScrollDelta.SetValue(pointer, Vector2.zero);
                if (i == 0)
                {
                    adapter.First.SetValue(states, pointer);
                    adapter.States.SetValue(module, states);
                }
                else
                {
                    additional.SetValue(pointer, i - 1);
                }
            }
        }

        private static bool OwnsScrollTarget(PanelInputState owner, PointerEventData data)
        {
            // PointerEnter/Exit 正在派发时 pointerEnter 可能仍是旧值，当前 Raycast 决定该轮滚动目标。
            var target = ExecuteEvents.GetEventHandler<IScrollHandler>(data.pointerCurrentRaycast.gameObject);
            return target && target.TryGetComponent<ScrollRect>(out var scroll) && scroll.IsActive() && owner.Owns(target);
        }

        /// <summary>只撤销匹配设备、触点、按钮及目标的捕获，返回是否已找到可清理的原状态。</summary>
        // 对应 Input System 1.14.0 的 ButtonState。所有值类型逐层写回，物理 isPressed/framePressState/pressTime 保留。
        internal static bool CancelPointer(BaseInputModule module, PointerEventData data, int pointerId,
            PointerEventData.InputButton button, object device, int touchId, GameObject target, bool acceptingDown = false)
        {
            if (!module || data.pointerId != pointerId || !ReferenceEquals(GetPointerDevice(data), device) || GetTouchId(data) != touchId)
            {
                return false;
            }

            bool matched = false;
            if (IsInputSystemModule(module))
            {
                var adapter = GetPointerAdapter(module);
                object states = adapter.States.GetValue(module);
                int index = FindPointer(adapter, states, data, out var pointer);
                if (index >= 0)
                {
                    var field = adapter.Buttons[(int)button];
                    object state = field.GetValue(pointer);
                    bool owns = acceptingDown;
                    owns |= HasNativeCapture(adapter, state, target);

                    if (owns)
                    {
                        foreach (var member in adapter.Objects)
                        {
                            member.SetValue(state, null);
                        }

                        adapter.Dragging.SetValue(state, false);
                        adapter.IgnoreClick.SetValue(state, true);
                        adapter.SameObject.SetValue(state, false);
                        adapter.ClickCount.SetValue(state, 0);
                        adapter.ClickTime.SetValue(state, 0f);
                        adapter.PressRaycast.SetValue(state, default(RaycastResult));
                        field.SetValue(pointer, state);
                        if (index == 0)
                        {
                            adapter.First.SetValue(states, pointer);
                        }
                        else
                        {
                            ((Array)adapter.Additional.GetValue(states)).SetValue(pointer, index - 1);
                        }

                        adapter.States.SetValue(module, states);
                        matched = true;
                    }
                }
            }
            else if (!IsLegacyPointerModule(module))
            {
                throw new InvalidOperationException("Panel 捕获取消需要可用的标准 Legacy 指针模块或 InputSystemUIInputModule。");
            }

            if (data.button == button && (acceptingDown || data.pointerPress == target || data.rawPointerPress == target || data.pointerDrag == target))
            {
                data.eligibleForClick = false;
                data.pointerPress = null;
                data.rawPointerPress = null;
                data.pointerClick = null;
                data.pointerDrag = null;
                data.dragging = false;
                data.clickCount = 0;
                data.clickTime = 0;
                data.pointerPressRaycast = default;
                if (_setLastPress == null)
                {
                    throw new InvalidOperationException("UGUI PointerEventData.lastPress 布局不匹配，不能完成捕获取消。");
                }

                _setLastPress.Invoke(data, new object[] { null });
                matched = true;
            }
            return matched;
        }

        private static bool HasNativeCapture(PointerAdapter adapter, object state, GameObject target)
        {
            return (GameObject)adapter.Objects[0].GetValue(state) == target ||
                (GameObject)adapter.Objects[1].GetValue(state) == target ||
                (GameObject)adapter.Objects[3].GetValue(state) == target;
        }

        /// <summary>读取模块对同一指针和逻辑按钮的按压状态，保留尚待模块派发 Up 的原捕获。</summary>
        internal static bool PointerStillPressed(BaseInputModule module, PointerEventData data, int pointerId,
            PointerEventData.InputButton button, GameObject target)
        {
            if (IsInputSystemModule(module))
            {
                var adapter = GetPointerAdapter(module);
                object states = adapter.States.GetValue(module);
                if (FindPointer(adapter, states, data, out var pointer) < 0)
                {
                    return false;
                }

                object state = adapter.Buttons[(int)button].GetValue(pointer);
                return (bool)adapter.Pressed.GetValue(state) || HasNativeCapture(adapter, state, target);
            }
#if ENABLE_LEGACY_INPUT_MANAGER
            if (IsLegacyPointerModule(module))
            {
                if (data.pointerPress == target || data.rawPointerPress == target || data.pointerDrag == target)
                {
                    return true;
                }

                if (pointerId < 0)
                {
                    return module.input.GetMouseButton((int)button);
                }

                for (int i = 0; i < module.input.touchCount; i++)
                {
                    var touch = module.input.GetTouch(i);
                    if (touch.fingerId == pointerId)
                    {
                        return touch.phase != TouchPhase.Ended && touch.phase != TouchPhase.Canceled;
                    }
                }
                return false;
            }
#endif
            // 自定义输入模块没有公开捕获状态时，等待其真实 Up/Drag 取消，不臆造释放或清全局输入。
            return true;
        }

        /// <summary>随执行会话重置警告与反射缓存，不跨运行沿用指针适配器和鼠标访问结果。</summary>
        static InputSystemBridge() => SingletonSessionState.RegisterSessionReset(() =>
        {
            _hasWarnedAboutInputModuleFallback = _hasWarnedAboutMouseReflection = false;
            _pointerAdapter = null;
#if ENABLE_INPUT_SYSTEM
            _hasInitializedMouseReflection = false;
            _mouseCurrentProperty = _mousePositionProperty = null;
            _readValueMethod = null;
#endif
        });

#if ENABLE_INPUT_SYSTEM
        private static bool _hasInitializedMouseReflection;
        private static PropertyInfo _mouseCurrentProperty;
        private static PropertyInfo _mousePositionProperty;
        private static MethodInfo _readValueMethod;
#endif

        /// <summary>
        /// 为框架自建 EventSystem 补充缺少的输入模块。
        /// 仅供自建系统配置；已有模块不替换。Both 优先 Input System，只有 Legacy 可用时才允许回退。
        /// </summary>
        public static List<UnityEngine.Object> EnsureEventSystemInputModule(EventSystem eventSystem)
        {
            if (!eventSystem)
            {
                throw new ArgumentNullException(nameof(eventSystem));
            }

            if (eventSystem.GetComponent<BaseInputModule>() != null)
            {
                return null;
            }

#if ENABLE_INPUT_SYSTEM
            if (TryAddInputSystemModule(eventSystem, out var resources))
            {
                return resources;
            }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            eventSystem.gameObject.AddComponent<StandaloneInputModule>();
            return null;
#else
            throw new InvalidOperationException("Input System-only UI requires an available InputSystemUIInputModule; no Legacy fallback is permitted.");
#endif
        }

        /// <summary>
        /// 反射读取 InputSystem 的鼠标位置；无设备或读取失败时明确返回 false，不把零坐标当有效输入。
        /// </summary>
        public static bool TryGetMousePosition(out Vector2 position)
        {
            position = default;
#if ENABLE_INPUT_SYSTEM
            if (!EnsureMouseReflection())
            {
                return false;
            }

            try
            {
                var current = _mouseCurrentProperty.GetValue(null);
                if (current == null)
                {
                    return false;
                }

                var positionControl = _mousePositionProperty.GetValue(current);
                if (positionControl == null)
                {
                    return false;
                }

                if (!(_readValueMethod.Invoke(positionControl, null) is Vector2 result))
                {
                    return false;
                }

                position = result;
                return true;
            }
            catch (Exception e)
            {
                WarnMouseReflectionOnce(e.Message);
                return false;
            }
#else
            return false;
#endif
        }

        /// <summary>按当前运行模式销毁本次尝试创建的组件，供输入模块安装失败时收尾。</summary>
        private static void DestroyObject(UnityEngine.Object component)
        {
            if (component == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(component);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(component);
            }
        }

        internal static void ReleaseInputResources(List<UnityEngine.Object> resources)
        {
            if (resources == null)
            {
                return;
            }

            foreach (var resource in resources)
            {
                DestroyObject(resource);
            }
        }

        /// <summary>每轮执行最多报告一次 Input System 模块不可用及其回退限制。</summary>
        private static void WarnInputModuleFallbackOnce(string reason)
        {
            if (_hasWarnedAboutInputModuleFallback)
            {
                return;
            }

            _hasWarnedAboutInputModuleFallback = true;
            Debug.LogWarning($"[InputSystemBridge] InputSystem 输入模块不可用（{reason}）。仅启用 Legacy 时允许回退 StandaloneInputModule。");
        }

        /// <summary>每轮执行最多报告一次鼠标反射失败，不把失败结果伪装为有效零坐标。</summary>
        private static void WarnMouseReflectionOnce(string reason)
        {
            if (_hasWarnedAboutMouseReflection)
            {
                return;
            }

            _hasWarnedAboutMouseReflection = true;
            Debug.LogWarning($"[InputSystemBridge] 反射读取 InputSystem 鼠标位置失败（{reason}），本次没有有效鼠标输入。");
        }

#if ENABLE_INPUT_SYSTEM
        /// <summary>反射安装 Input System UI 模块，必要时分配默认 actions；失败则销毁本次组件并报告原因。</summary>
        private static bool TryAddInputSystemModule(EventSystem eventSystem, out List<UnityEngine.Object> resources)
        {
            resources = null;
            var moduleType = Type.GetType(InputSystemModuleTypeName);
            if (moduleType == null)
            {
                WarnInputModuleFallbackOnce("找不到类型 InputSystemUIInputModule");
                return false;
            }

            BaseInputModule module = null;
            try
            {
                module = (BaseInputModule)eventSystem.gameObject.AddComponent(moduleType);
                if (!Application.isPlaying)
                {
                    // Editor 预览只验证原生组件装配，独立 action 的寿命由运行时协调器管理。
                    return true;
                }

                // 在自有对象启用前安装私有 actions。外部默认模块禁用时可销毁它的包级默认资产。
                var defaultsType = moduleType.Assembly.GetType("UnityEngine.InputSystem.DefaultInputActions", true);
                var defaults = Activator.CreateInstance(defaultsType);
                var asset = (UnityEngine.Object)defaultsType.GetProperty("asset").GetValue(defaults);
                resources = new List<UnityEngine.Object>(_uiActions.Length + 1) { asset };
                moduleType.GetProperty("actionsAsset").SetValue(module, asset);
                var findAction = asset.GetType().GetMethod("FindAction", new[] { typeof(string), typeof(bool) });
                var referenceType = moduleType.GetProperty("leftClick").PropertyType;
                var createReference = referenceType.GetMethod("Create", BindingFlags.Public | BindingFlags.Static);
                foreach (var binding in _uiActions)
                {
                    var action = findAction.Invoke(asset, new object[] { "UI/" + binding.Action, true });
                    var reference = (UnityEngine.Object)createReference.Invoke(null, new[] { action });
                    resources.Add(reference);
                    moduleType.GetProperty(binding.Property).SetValue(module, reference);
                }

                return true;
            }
            catch (Exception e)
            {
                if (module)
                {
                    module.enabled = false;
                    DestroyObject(module);
                }
                ReleaseInputResources(resources);
                resources = null;
                WarnInputModuleFallbackOnce(e.Message);
                return false;
            }
        }

        /// <summary>每轮执行只解析一次鼠标位置访问成员；缺失时保留不可用结果供调用方明确返回失败。</summary>
        private static bool EnsureMouseReflection()
        {
            if (_hasInitializedMouseReflection)
            {
                return _mouseCurrentProperty != null && _mousePositionProperty != null && _readValueMethod != null;
            }

            _hasInitializedMouseReflection = true;

            var mouseType = Type.GetType(MouseTypeName);
            _mouseCurrentProperty = mouseType?.GetProperty("current", BindingFlags.Public | BindingFlags.Static);
            _mousePositionProperty = mouseType?.GetProperty("position", BindingFlags.Public | BindingFlags.Instance);

            var controlType = Type.GetType(Vector2ControlTypeName);
            _readValueMethod = controlType?.GetMethod("ReadValue", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);

            if (_mouseCurrentProperty == null || _mousePositionProperty == null || _readValueMethod == null)
            {
                WarnMouseReflectionOnce("反射成员缺失");
                return false;
            }

            return true;
        }
#endif
    }
}
