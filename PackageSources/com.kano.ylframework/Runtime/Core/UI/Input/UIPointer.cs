using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using YLFramework.Singletons;

namespace YLFramework.Core
{
    /// <summary>主线程 UGUI 命中查询。不创建 EventSystem 或 Manager，模态遮罩作为真实 UI 命中，不按对象名称跳过。</summary>
    public static class UIPointer
    {
        private static EventSystem _system;
        private static PointerEventData _pointer;
        private static readonly List<RaycastResult> _results = new List<RaycastResult>();
        private static bool _isQuerying;

        /// <summary>在执行会话重置时放下缓存的 EventSystem、事件数据和命中结果。</summary>
        static UIPointer()
        {
            SingletonSessionState.RegisterSessionReset(() =>
            {
                _system = null;
                _pointer = null;
                _results.Clear();
            });
        }

        /// <summary>查询屏幕上的点是否命中任意 GraphicRaycaster，包含可接收射线的模态遮罩。</summary>
        /// <param name="position">以屏幕左下为原点的像素坐标。</param>
        /// <returns>至少命中一个 UGUI 对象时为 true。无可用 EventSystem 或只有其他射线结果时为 false。</returns>
        /// <exception cref="InvalidOperationException">在本次射线查询结束前再次进入同一查询。</exception>
        public static bool CheckPositionOnUI(Vector2 position)
        {
            if (_isQuerying)
            {
                throw new InvalidOperationException("UI pointer query cannot reenter a raycast.");
            }

            var current = EventSystem.current;
            if (!current || !current.isActiveAndEnabled)
            {
                _system = null;
                _pointer = null;
                return false;
            }
            if (_system != current)
            {
                _system = current;
                _pointer = new PointerEventData(current);
            }
            _isQuerying = true;
            try
            {
                _pointer.Reset();
                _pointer.position = position;
                current.RaycastAll(_pointer, _results);
                foreach (var result in _results)
                {
                    if (result.module is GraphicRaycaster)
                    {
                        return true;
                    }
                }

                return false;
            }
            finally
            {
                _results.Clear();
                _isQuerying = false;
            }
        }

        /// <summary>按当前输入模块和可用输入后端取得鼠标位置后查询 UGUI 命中。</summary>
        /// <returns>命中 UGUI 时为 true。无可用事件系统、无命中或 Input System 无法取得鼠标位置时为 false。</returns>
        /// <exception cref="InvalidOperationException">在本次射线查询结束前再次进入位置查询。</exception>
        public static bool CheckMouseOnUI()
        {
#if ENABLE_INPUT_SYSTEM
            var current = EventSystem.current;
            var module = current ? current.currentInputModule : null;
            if (InputSystemBridge.IsInputSystemModule(module))
            {
                return InputSystemBridge.TryGetMousePosition(out var position) && CheckPositionOnUI(position);
            }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            return CheckPositionOnUI(Input.mousePosition);
#elif ENABLE_INPUT_SYSTEM
            return InputSystemBridge.TryGetMousePosition(out var fallbackPosition) && CheckPositionOnUI(fallbackPosition);
#else
            return false;
#endif
        }
    }
}
