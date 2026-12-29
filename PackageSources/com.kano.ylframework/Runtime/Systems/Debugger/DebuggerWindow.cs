#if UNITY_EDITOR || DEVELOPMENT_BUILD
using UnityEngine;
using YLFramework.Logging;

namespace YLFramework.Diagnostics
{
    [AddComponentMenu("")]
    [DisallowMultipleComponent]
    internal sealed partial class DebuggerWindow : MonoBehaviour
    {
        private readonly DebuggerInput _input = new();
        private RuntimeDebugger _owner;
        private bool _shortcuts = true;
        private bool _hasFocus = true;
        private bool _isPaused;
        private bool _captureErrorStack;

        internal bool IsVisible { get; private set; }
        internal LogHistory History { get; private set; }
        private string _loggingStatus;

        internal void Initialize(RuntimeDebugger owner)
        {
            _owner = owner;
            useGUILayout = false;
            BindLogger();
        }

        private void BindLogger()
        {
            var session = LoggerManager.Current;
            if (ReferenceEquals(History?.Session, session))
            {
                return;
            }

            History?.Dispose();
            History = null;
            _loggingStatus = null;
            ResetLogView();
            if (session != null)
            {
                History = new LogHistory(session, captureErrorStack: _captureErrorStack);
                _loggingStatus = $"日志接入于 {History.StartedUtc:HH:mm:ss} UTC";
            }
        }

        private void Update()
        {
            if (_owner == null)
            {
                return;
            }
            BindLogger();
            if (IsVisible && !_isPaused && _hasFocus)
            {
                SystemView.Refresh();
            }
            if (_shortcuts && _hasFocus && !_isPaused && _input.Poll())
            {
                _owner.Toggle();
            }
        }

        internal void SetVisible(bool visible)
        {
            if (visible == IsVisible)
            {
                return;
            }

            IsVisible = visible;
            useGUILayout = visible;
            SystemView.ResetInterval();
            if (visible)
            {
                SystemView.Refresh();
            }
            ResetInteraction();
        }

        private void SetShortcuts(bool enabled)
        {
            _shortcuts = enabled;
            _input.Reset();
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            _hasFocus = hasFocus;
            ResetInput();
        }

        private void OnApplicationPause(bool paused)
        {
            _isPaused = paused;
            ResetInput();
        }

        private void ResetInput()
        {
            ReleasePointer();
            SystemView.ResetInterval();
            _input.Reset();
        }

        private void OnDisable() => _owner?.Disable();
        private void OnDestroy() => _owner?.Disable();
        private void OnApplicationQuit() => _owner?.Disable();

        internal void Release()
        {
            _owner = null;
            History?.Dispose();
            History = null;
            IsVisible = false;
            UIView = null;
            ResetLogView();
            _theme?.Dispose();
            _theme = null;
        }
    }
}
#endif
