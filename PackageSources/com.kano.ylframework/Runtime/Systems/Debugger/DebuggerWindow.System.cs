#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using UnityEngine;
using static YLFramework.Diagnostics.DebuggerTheme;

namespace YLFramework.Diagnostics
{
    internal sealed partial class DebuggerWindow
    {
        internal DebuggerSystemView SystemView { get; } = new();
        private Vector2 _systemScroll;
        private float _systemHeight;
        private bool _showApplication;
        private bool _showDisplay;
        private bool _showDevice;

        private void DrawSystem(Rect area)
        {
            float step = area.width / 3;
            Box(new Rect(area.x, area.y, area.width, 62), Panel, Line);
            void Metric(int index, string title, string value)
            {
                float x = area.x + index * step + 12;
                _theme.Label(new Rect(x, area.y + 6, step - 16, 22), title, Muted, small: true);
                _theme.Heading(new Rect(x, area.y + 26, step - 16, 28), value);
            }
            Metric(0, "帧率", SystemView.HasFrameRate ? $"{SystemView.FramesPerSecond:F1} FPS" : "采样中");
            Metric(1, "平均帧耗时", SystemView.HasFrameRate ? $"{SystemView.FrameMilliseconds:F2} ms" : "采样中");
            Metric(2, "托管内存", SystemView.HasMemorySample ? $"{SystemView.ManagedBytes / 1048576d:F1} MiB" : "采样中");

            float width = area.width - 20;
            float valueWidth = width - 126;
            var viewport = new Rect(area.x, area.y + 74, area.width, area.height - 74);
            Fill(viewport, Surface);
            _systemScroll = GUI.BeginScrollView(viewport, _systemScroll, new Rect(0, 0, width, _systemHeight));
            try
            {
                float y = 0;
                void Row(string name, string value)
                {
                    value ??= "未知";
                    float height = 34;
                    if (value.Length * 14 > valueWidth)
                    {
                        height = Mathf.Max(height, _theme.Details.CalcHeight(new GUIContent(value), valueWidth) + 10);
                    }
                    _theme.Label(new Rect(12, y, 100, 34), name, Muted);
                    GUI.Label(new Rect(114, y + 5, valueWidth, height - 8), value, _theme.Details);
                    y += height;
                    Fill(new Rect(12, y - 1, width - 16, 1), Line);
                }

                var uptime = TimeSpan.FromSeconds(Time.realtimeSinceStartupAsDouble);
                Row("活动场景", string.IsNullOrEmpty(SystemView.SceneName) ? "未命名" : SystemView.SceneName);
                Row("运行时长", $"{(long)uptime.TotalHours:00}:{uptime.Minutes:00}:{uptime.Seconds:00}");
                bool Section(string caption, ref bool open)
                {
                    var rect = new Rect(0, y, width, 36);
                    if (_theme.Button(rect, caption, ButtonKind.Section, selected: open))
                    {
                        open = !open;
                    }
                    y += rect.height;
                    return open;
                }

                if (Section("应用与版本", ref _showApplication))
                {
                    Row("应用版本", SystemView.AppVersion);
                    Row("Unity", SystemView.UnityVersion);
                    Row("平台", SystemView.Platform);
                    Row("内存口径", "GC.GetTotalMemory(false)，每秒采样");
                }
                if (Section("屏幕与安全区", ref _showDisplay))
                {
                    Row("分辨率", SystemView.ScreenSize);
                    Row("安全区", SystemView.SafeArea);
                }
                if (Section("设备与图形", ref _showDevice))
                {
                    Row("设备型号", SystemView.Device);
                    Row("操作系统", SystemView.OperatingSystem);
                    Row("图形设备", SystemView.Graphics);
                }
                _systemHeight = y;
            }
            finally
            {
                GUI.EndScrollView();
            }
        }
    }
}
#endif
