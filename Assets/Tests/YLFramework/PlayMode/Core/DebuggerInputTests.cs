#if ENABLE_INPUT_SYSTEM && (UNITY_EDITOR || DEVELOPMENT_BUILD)
using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using YLFramework.Audio;
using YLFramework.Diagnostics;
using Object = UnityEngine.Object;

namespace YLFramework.Core.Tests
{
    public sealed class DebuggerInputTests
    {
#if UNITY_EDITOR
        private Action _restoreInput;

        [SetUp]
        public void UseGameView() => _restoreInput = CoreTestInput.RouteToGameView();

        [TearDown]
        public void RestoreInput()
        {
            _restoreInput?.Invoke();
            _restoreInput = null;
        }
#endif

        [UnityTest]
        public IEnumerator F3OnlyTogglesTheDebuggerOnceWithGameTimePaused()
        {
            Assert.That(Object.FindFirstObjectByType<AudioKitDebugWindow>(FindObjectsInactive.Include), Is.Null);
            Assert.That(RuntimeDebugger.IsEnabled, Is.False);
            var input = Type.GetType("UnityEngine.InputSystem.InputSystem, Unity.InputSystem", true);
            var key = Type.GetType("UnityEngine.InputSystem.Key, Unity.InputSystem", true);
            var state = Type.GetType("UnityEngine.InputSystem.LowLevel.KeyboardState, Unity.InputSystem", true);
            var enqueue = input.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(method => method.Name == "QueueStateEvent" && method.IsGenericMethodDefinition)
                .MakeGenericMethod(state);
            var add = input.GetMethod("AddDevice", new[] { typeof(string), typeof(string), typeof(string) });
            var remove = input.GetMethod("RemoveDevice");
            var keyboard = add.Invoke(null, new object[] { "Keyboard", "Debugger.Shortcut", null });

            void Queue(string name)
            {
                var keys = Array.CreateInstance(key, name == null ? 0 : 1);
                if (name != null)
                {
                    keys.SetValue(Enum.Parse(key, name), 0);
                }
                var value = Activator.CreateInstance(state, new object[] { keys });
                enqueue.Invoke(null, new[] { keyboard, value, (object)(-1d) });
            }

            IEnumerator Press(string name)
            {
                Queue(name);
                yield return null;
                Queue(null);
                yield return null;
                yield return null;
            }

            var previousScale = Time.timeScale;
            RuntimeDebugger debugger = null;
            try
            {
                Time.timeScale = 0;
                Assert.That(RuntimeDebugger.TryEnable(out debugger), Is.True);
                AudioKitDebugWindow.SetShortcutsEnabled(true);
                yield return null;
                Assert.That(RuntimeDebugger.IsVisible, Is.False);
                yield return Press("F3");
                Assert.That(RuntimeDebugger.IsVisible, Is.True);
                Assert.That(AudioKitDebugWindow.IsVisible, Is.False);
                yield return Press("F1");
                Assert.That(RuntimeDebugger.IsVisible, Is.True);
#if !ENABLE_LEGACY_INPUT_MANAGER
                // Both 下 AudioKit 读取旧后端，虚拟键盘只向新后端发送输入。
                Assert.That(AudioKitDebugWindow.IsVisible, Is.True);
#endif
                bool audioVisible = AudioKitDebugWindow.IsVisible;
                remove.Invoke(null, new[] { keyboard });
                keyboard = null;
                yield return null;
                Assert.That(RuntimeDebugger.IsVisible, Is.True);
                keyboard = add.Invoke(null, new object[] { "Keyboard", "Debugger.Replacement", null });
                yield return null;
                yield return Press("F3");
                Assert.That(RuntimeDebugger.IsVisible, Is.False);
                Assert.That(AudioKitDebugWindow.IsVisible, Is.EqualTo(audioVisible));
#if UNITY_EDITOR
                // 只改 SetUp 克隆的设置。一次输入更新可能跨过多个渲染帧。
                var settings = input.GetProperty("settings").GetValue(null);
                var mode = settings.GetType().GetProperty("updateMode");
                var previousMode = mode.GetValue(settings);
                var update = input.GetMethod("Update", Type.EmptyTypes);
                try
                {
                    mode.SetValue(settings, Enum.Parse(mode.PropertyType, "ProcessEventsManually"));
                    Queue("F3");
                    update.Invoke(null, null);
                    yield return null;
                    Queue(null);
                    update.Invoke(null, null);
                    yield return null;
                    Assert.That(RuntimeDebugger.IsVisible, Is.True, "手动更新应处理 F3 松开。");
                    yield return null;
                    Assert.That(RuntimeDebugger.IsVisible, Is.True, "同一输入步不能重复消费松开。");
                    Queue("F3");
                    update.Invoke(null, null);
                    Queue(null);
                    update.Invoke(null, null);
                    yield return null;
                    Assert.That(RuntimeDebugger.IsVisible, Is.False, "新的松开仍可切换。");
                }
                finally
                {
                    mode.SetValue(settings, previousMode);
                }
#endif
                debugger.Disable();
                yield return Press("F3");
                Assert.That(RuntimeDebugger.IsEnabled, Is.False);
            }
            finally
            {
                Time.timeScale = previousScale;
                debugger?.Disable();
                AudioKitDebugWindow.SetShortcutsEnabled(false);
                var audio = Object.FindFirstObjectByType<AudioKitDebugWindow>(FindObjectsInactive.Include);
                if (audio)
                {
                    Object.Destroy(audio.gameObject);
                }
                if (keyboard != null)
                {
                    remove.Invoke(null, new[] { keyboard });
                }
            }
            yield return null;
        }

#if UNITY_EDITOR && !ENABLE_LEGACY_INPUT_MANAGER
        [UnityTest]
        public IEnumerator CanceledThreeFingerHoldAndDisconnectedScreenCannotToggleTheWindow()
        {
            var input = Type.GetType("UnityEngine.InputSystem.InputSystem, Unity.InputSystem", true);
            var state = Type.GetType("UnityEngine.InputSystem.LowLevel.TouchState, Unity.InputSystem", true);
            var phase = Type.GetType("UnityEngine.InputSystem.TouchPhase, Unity.InputSystem", true);
            var enqueue = input.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(method => method.Name == "QueueStateEvent" && method.IsGenericMethodDefinition)
                .MakeGenericMethod(state);
            var add = input.GetMethod("AddDevice", new[] { typeof(string), typeof(string), typeof(string) });
            var remove = input.GetMethod("RemoveDevice");
            object screen = null;

            void Touch(int id, string name)
            {
                var value = Activator.CreateInstance(state);
                state.GetField("touchId").SetValue(value, id);
                state.GetProperty("phase").SetValue(value, Enum.Parse(phase, name));
                enqueue.Invoke(null, new[] { screen, value, (object)(-1d) });
            }

            IEnumerator Hold()
            {
                Touch(1, "Began");
                Touch(2, "Began");
                Touch(3, "Began");
                yield return null;
                yield return new WaitForSecondsRealtime(0.7f);
                Assert.That(RuntimeDebugger.IsVisible, Is.False);
            }

            var previousScale = Time.timeScale;
            RuntimeDebugger debugger = null;
            try
            {
                Time.timeScale = 0;
                Assert.That(RuntimeDebugger.TryEnable(out debugger), Is.True);
                screen = add.Invoke(null, new object[] { "Touchscreen", "Debugger.Touch", null });
                yield return null;
                yield return Hold();
                Touch(2, "Canceled");
                Touch(1, "Ended");
                Touch(3, "Ended");
                yield return null;
                yield return null;
                Assert.That(RuntimeDebugger.IsVisible, Is.False);
                // 同一输入步内复用已取消的槽位，活动触点总数不变。
                yield return Hold();
                Touch(2, "Canceled");
                Touch(4, "Began");
                yield return null;
                Touch(1, "Ended");
                Touch(3, "Ended");
                Touch(4, "Ended");
                yield return null;
                yield return null;
                Assert.That(RuntimeDebugger.IsVisible, Is.False, "换指不能继承上轮长按。");
                // 触点持续按下时即便恢复焦点，也必须先全部松开。只通知自有宿主。
                var host = GameObject.Find("YLFramework.Diagnostics.RuntimeDebugger");
                foreach (string callback in new[] { "OnApplicationFocus", "OnApplicationPause" })
                {
                    yield return Hold();
                    bool focused = callback == "OnApplicationFocus";
                    host.SendMessage(callback, !focused, SendMessageOptions.RequireReceiver);
                    yield return null;
                    host.SendMessage(callback, focused, SendMessageOptions.RequireReceiver);
                    yield return null;
                    Touch(1, "Ended");
                    Touch(2, "Ended");
                    Touch(3, "Ended");
                    yield return null;
                    yield return null;
                    Assert.That(RuntimeDebugger.IsVisible, Is.False, callback);
                }
                yield return Hold();
                remove.Invoke(null, new[] { screen });
                screen = null;
                yield return null;
                Assert.That(RuntimeDebugger.IsVisible, Is.False);
                screen = add.Invoke(null, new object[] { "Touchscreen", "Debugger.Replacement", null });
                yield return null;
                yield return Hold();
                Touch(1, "Ended");
                Touch(2, "Ended");
                yield return null;
                Assert.That(RuntimeDebugger.IsVisible, Is.False);
                Touch(3, "Ended");
                yield return null;
                yield return null;
                Assert.That(RuntimeDebugger.IsVisible, Is.True);
            }
            finally
            {
                Time.timeScale = previousScale;
                debugger?.Disable();
                if (screen != null)
                {
                    remove.Invoke(null, new[] { screen });
                }
            }
            yield return null;
        }
#endif
    }
}
#endif
