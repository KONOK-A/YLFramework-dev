#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
#if ENABLE_INPUT_SYSTEM
#if !ENABLE_LEGACY_INPUT_MANAGER && (UNITY_EDITOR || UNITY_IOS || UNITY_ANDROID)
using System.Collections;
using System.Collections.Generic;
#endif
using System.Reflection;
#endif
using UnityEngine;

namespace YLFramework.Diagnostics
{
    internal sealed class DebuggerInput
    {
        private const double HoldSeconds = 0.6;

        private enum Gesture
        {
            Idle,
            Holding,
            Releasing,
            Blocked
        }

        private Gesture _gesture;
        private double _deadline;
        private int _lastToggleFrame = -1;

        internal void Reset() => _gesture = Gesture.Blocked;

        internal bool Poll()
        {
            if (_lastToggleFrame == Time.frameCount)
            {
                return false;
            }

            bool toggle = false;
#if UNITY_EDITOR || UNITY_STANDALONE || UNITY_WEBGL
            toggle = ReadF3Release();
#endif
#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR && ENABLE_LEGACY_INPUT_MANAGER
            toggle = PollLegacyTouches();
#elif (UNITY_EDITOR || UNITY_ANDROID || UNITY_IOS) && ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
            toggle |= PollTouchscreen();
#endif
            if (toggle)
            {
                _lastToggleFrame = Time.frameCount;
            }
            return toggle;
        }

        // 达到阈值也必须等到全部松开，以免抢先响应 AudioKit 的四指手势。
        internal bool ConsumeTouches(int contactCount, double unscaledTime, bool canceled = false, int ended = 0)
        {
            int count = contactCount - ended;
            // 旧输入的 touchCount 含本帧结束的触点，必须与 AudioKit 的四指判定一致。
            if (canceled || contactCount > 3)
            {
                _gesture = Gesture.Blocked;
            }
            if (_gesture == Gesture.Idle && count == 3)
            {
                _gesture = Gesture.Holding;
                _deadline = unscaledTime + HoldSeconds;
            }
            if (_gesture == Gesture.Holding && count < 3)
            {
                _gesture = unscaledTime >= _deadline ? Gesture.Releasing : Gesture.Blocked;
            }
            if (count != 0)
            {
                return false;
            }
            bool toggle = _gesture == Gesture.Releasing;
            _gesture = Gesture.Idle;
            return toggle;
        }

#if UNITY_EDITOR || UNITY_STANDALONE || UNITY_WEBGL
#if ENABLE_INPUT_SYSTEM
        private static readonly Type _keyboardType = Type.GetType("UnityEngine.InputSystem.Keyboard, Unity.InputSystem");
        private static readonly Func<object> _keyboardCurrent = (Func<object>)_keyboardType?
            .GetProperty("current")?.GetMethod?.CreateDelegate(typeof(Func<object>));
        private static readonly PropertyInfo _f3Key = _keyboardType?.GetProperty("f3Key");
        private static readonly MethodInfo _released =
            Type.GetType("UnityEngine.InputSystem.Controls.ButtonControl, Unity.InputSystem")?
                .GetProperty("wasReleasedThisFrame")?.GetMethod;

        private static readonly Func<uint> _inputStep = (Func<uint>)Type
            .GetType("UnityEngine.InputSystem.LowLevel.InputState, Unity.InputSystem")?
            .GetProperty("updateCount")?.GetMethod?.CreateDelegate(typeof(Func<uint>));

        private object _keyboard;
        private Func<bool> _readReleased;
        private uint? _lastReleaseStep;
#endif

        private bool ReadF3Release()
        {
#if ENABLE_INPUT_SYSTEM
            // Both 优先读新后端。同一键不从两个后端重复消费，换设备才重新绑定。
            object keyboard = _keyboardCurrent?.Invoke();
            if (!ReferenceEquals(_keyboard, keyboard))
            {
                _keyboard = keyboard;
                object key = keyboard == null ? null : _f3Key?.GetValue(keyboard);
                _readReleased = key == null ? null : (Func<bool>)_released?.CreateDelegate(typeof(Func<bool>), key);
            }
            if (_readReleased != null)
            {
                if (!_readReleased())
                {
                    return false;
                }
                // 手动或固定更新时，多个渲染帧可能看到同一次松开。
                uint step = _inputStep?.Invoke() ?? (uint)Time.frameCount;
                if (_lastReleaseStep == step)
                {
                    return false;
                }
                _lastReleaseStep = step;
                return true;
            }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            return Input.GetKeyUp(KeyCode.F3);
#else
            return false;
#endif
        }
#endif

#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR && ENABLE_LEGACY_INPUT_MANAGER
        private bool PollLegacyTouches()
        {
            int ended = 0;
            bool canceled = false;
            int count = Input.touchCount;
            for (int i = 0; i < count; i++)
            {
                TouchPhase phase = Input.GetTouch(i).phase;
                if (phase == TouchPhase.Canceled)
                {
                    canceled = true;
                }
                else if (phase == TouchPhase.Ended)
                {
                    ended++;
                }
            }
            return ConsumeTouches(count, Time.realtimeSinceStartupAsDouble, canceled, ended);
        }
#elif (UNITY_EDITOR || UNITY_ANDROID || UNITY_IOS) && ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
        private static readonly PropertyInfo _screenCurrent =
            Type.GetType("UnityEngine.InputSystem.Touchscreen, Unity.InputSystem")?.GetProperty("current");
        private static readonly PropertyInfo _touches =
            Type.GetType("UnityEngine.InputSystem.Touchscreen, Unity.InputSystem")?.GetProperty("touches");
        private static readonly MethodInfo _inProgress =
            Type.GetType("UnityEngine.InputSystem.Controls.TouchControl, Unity.InputSystem")?
                .GetProperty("isInProgress")?.GetMethod;
        private static readonly PropertyInfo _touchId =
            Type.GetType("UnityEngine.InputSystem.Controls.TouchControl, Unity.InputSystem")?.GetProperty("touchId");
        private static readonly MethodInfo _readId = _touchId?.PropertyType.GetMethod("ReadValue", Type.EmptyTypes);
        private static readonly PropertyInfo _phase =
            Type.GetType("UnityEngine.InputSystem.Controls.TouchControl, Unity.InputSystem")?.GetProperty("phase");
        private static readonly MethodInfo _readPhase =
            Type.GetType("UnityEngine.InputSystem.Controls.TouchPhaseControl, Unity.InputSystem")?
                .GetMethod("ReadValue", Type.EmptyTypes);

        private sealed class TouchSlot
        {
            internal readonly Func<bool> IsActive;
            internal readonly object PhaseControl;
            internal readonly Func<int> ReadId;
            internal int PreviousId;

            internal TouchSlot(object touch)
            {
                IsActive = (Func<bool>)_inProgress.CreateDelegate(typeof(Func<bool>), touch);
                PhaseControl = _phase.GetValue(touch);
                ReadId = (Func<int>)_readId.CreateDelegate(typeof(Func<int>), _touchId.GetValue(touch));
            }
        }

        private readonly List<TouchSlot> _slots = new();
        private object _screen;

        private bool PollTouchscreen()
        {
            object screen = _screenCurrent?.GetValue(null);
            if (!ReferenceEquals(screen, _screen))
            {
                if (_screen != null)
                {
                    Reset();
                }
                _screen = screen;
                _slots.Clear();
                if (screen != null && _touches != null && _inProgress != null && _readId != null &&
                    _phase != null && _readPhase != null)
                {
                    foreach (object touch in (IEnumerable)_touches.GetValue(screen))
                    {
                        _slots.Add(new TouchSlot(touch));
                    }
                }
            }

            int count = 0;
            bool canceled = false;
            foreach (var slot in _slots)
            {
                int id = slot.IsActive() ? slot.ReadId() : 0;
                if (id != 0)
                {
                    // 已取消的槽位可在同一输入步被复用，活动总数不一定变化。
                    if ((_gesture is Gesture.Holding or Gesture.Releasing) && slot.PreviousId != id)
                    {
                        canceled = true;
                    }
                    count++;
                }
                else if (slot.PreviousId != 0)
                {
                    // 槽位可长时间保留 Canceled。只在离开接触的那一帧检查，避免污染下一次手势。
                    canceled |= _readPhase.Invoke(slot.PhaseControl, null).ToString() != "Ended";
                }
                slot.PreviousId = id;
            }
            return ConsumeTouches(count, Time.realtimeSinceStartupAsDouble, canceled);
        }
#endif
    }
}
#endif
