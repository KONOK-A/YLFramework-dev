#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace YLFramework.Diagnostics
{
    internal sealed class DebuggerSystemView
    {
        private const double FrameInterval = 0.5;
        private const double MemoryInterval = 1;
        private double _startTime;
        private double _nextMemory;
        private int _startFrame;
        private bool _sampling;
        private Rect _safeArea;
        private int _width;
        private int _height;
        private Scene _scene;

        internal bool HasFrameRate { get; private set; }
        internal bool HasMemorySample { get; private set; }
        internal double FramesPerSecond { get; private set; }
        internal double FrameMilliseconds { get; private set; }
        internal long ManagedBytes { get; private set; }
        internal string SceneName { get; private set; } = string.Empty;
        internal string ScreenSize { get; private set; }
        internal string SafeArea { get; private set; }
        internal string AppVersion { get; private set; }
        internal string UnityVersion { get; private set; }
        internal string Device { get; private set; }
        internal string OperatingSystem { get; private set; }
        internal string Graphics { get; private set; }
        internal string Platform { get; private set; }

        internal void ResetInterval()
        {
            _sampling = false;
            HasFrameRate = false;
            HasMemorySample = false;
        }

        // 返回本次是否应读取托管内存。重新显示时不计入隐藏期间的时间和帧数。
        internal bool Sample(double now, int frame)
        {
            if (!_sampling)
            {
                _sampling = true;
                _startTime = now;
                _startFrame = frame;
                _nextMemory = now;
            }
            double seconds = now - _startTime;
            int frames = frame - _startFrame;
            if (seconds >= FrameInterval && frames > 0)
            {
                FramesPerSecond = frames / seconds;
                FrameMilliseconds = seconds * 1000 / frames;
                HasFrameRate = true;
                _startTime = now;
                _startFrame = frame;
            }

            if (now < _nextMemory)
            {
                return false;
            }
            _nextMemory = now + MemoryInterval;
            return true;
        }

        internal void Refresh()
        {
            if (UnityVersion == null)
            {
                AppVersion = Application.version;
                UnityVersion = Application.unityVersion;
                Platform = Application.platform.ToString();
                Device = SystemInfo.deviceModel;
                OperatingSystem = SystemInfo.operatingSystem;
                Graphics = SystemInfo.graphicsDeviceName;
            }
            if (Sample(Time.realtimeSinceStartupAsDouble, Time.frameCount))
            {
                ManagedBytes = GC.GetTotalMemory(false);
                HasMemorySample = true;
            }

            var scene = SceneManager.GetActiveScene();
            if (scene != _scene)
            {
                _scene = scene;
                SceneName = scene.name ?? string.Empty;
            }
            var safe = Screen.safeArea;
            int width = Screen.width;
            int height = Screen.height;
            if (_width != width || _height != height || _safeArea != safe || ScreenSize == null)
            {
                _width = width;
                _height = height;
                _safeArea = safe;
                ScreenSize = $"{width} × {height}";
                SafeArea = $"({safe.x:0}, {safe.y:0})   {safe.width:0} × {safe.height:0}";
            }
        }
    }
}
#endif
