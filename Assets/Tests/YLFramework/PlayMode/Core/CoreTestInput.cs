#if UNITY_EDITOR && ENABLE_INPUT_SYSTEM
using System;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YLFramework.Core.Tests
{
    internal static class CoreTestInput
    {
        internal static Action RouteToGameView()
        {
            var inputType = Type.GetType("UnityEngine.InputSystem.InputSystem, Unity.InputSystem", true);
            var settingsProperty = inputType.GetProperty("settings", BindingFlags.Public | BindingFlags.Static);
            var backgroundProperty = inputType.GetProperty("runInBackground", BindingFlags.Public | BindingFlags.Static);
            var previousSettings = (Object)settingsProperty.GetValue(null);
            var previousFlags = previousSettings.hideFlags;
            var previousBackground = backgroundProperty.GetValue(null);
            var settings = Object.Instantiate(previousSettings);
            void Restore()
            {
                settingsProperty.SetValue(null, previousSettings);
                previousSettings.hideFlags = previousFlags;
                backgroundProperty.SetValue(null, previousBackground);
                if (settings)
                {
                    Object.DestroyImmediate(settings);
                }
            }
            // batchmode 没有 Game View 焦点；仅为自建设备克隆测试设置，不修改工程的输入资产。
            var focus = settings.GetType().GetProperty("editorInputBehaviorInPlayMode");
            var background = settings.GetType().GetProperty("backgroundBehavior");
            focus.SetValue(settings, Enum.Parse(focus.PropertyType, "AllDeviceInputAlwaysGoesToGameView"));
            background.SetValue(settings, Enum.Parse(background.PropertyType, "IgnoreFocus"));
            // InputManager 会销毁精确 HideAndDontSave 的旧临时设置，先保留其身份再替换。
            try
            {
                previousSettings.hideFlags = previousFlags | HideFlags.HideInInspector;
                settingsProperty.SetValue(null, settings);
                backgroundProperty.SetValue(null, true);
                return Restore;
            }
            catch
            {
                Restore();
                throw;
            }
        }
    }
}
#endif
