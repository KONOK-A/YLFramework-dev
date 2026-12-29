#if UNITY_EDITOR || DEVELOPMENT_BUILD
using UnityEngine;
using static YLFramework.Diagnostics.DebuggerTheme;

namespace YLFramework.Diagnostics
{
    internal sealed partial class DebuggerWindow
    {
        private enum Page
        {
            Logs,
            Resources,
            System,
            UI
        }

        private static readonly string[] PageNames = { "日志", "资源", "系统", "UI" };
        private DebuggerTheme _theme;
        private Page _page;
        private Rect _window;
        private Rect _lastSafe;
        private int _preparedFrame = -1;
        private int _pointer;
        private Vector2 _windowPointer;
        private Vector2 _dragOrigin;
        private Vector2 _dragPosition;
        private bool _releaseFocus;

        private void ResetInteraction(bool keepFrame = false)
        {
            EndShare();
            if (!keepFrame)
            {
                _preparedFrame = -1;
            }
            _releaseFocus = true;
            ReleasePointer();
        }

        private void ReleasePointer()
        {
            if (_pointer != 0 && GUIUtility.hotControl == _pointer)
            {
                GUIUtility.hotControl = 0;
            }
            _pointer = 0;
            _theme?.ReleaseButton();
        }

        private void OnGUI()
        {
            if (_owner == null || (!IsVisible && _shortcuts))
            {
                return;
            }

            _theme ??= new DebuggerTheme();
            var layout = new DebuggerLayout(Screen.width, Screen.height, Screen.safeArea);
            // 在矩阵缩放和 BeginGroup 裁剪前取一次事件坐标，列表命中和拖拽使用同一窗口坐标系。
            Vector2 pointer = Event.current.mousePosition / layout.Scale;
            var matrix = GUI.matrix;
            int depth = GUI.depth;
            Color previous = GUI.color;
            try
            {
                GUI.depth = -9000;
                GUI.color = Color.white;
                GUI.matrix = Matrix4x4.Scale(new Vector3(layout.Scale, layout.Scale, 1));
                if (!IsVisible)
                {
                    if (_theme.Button(new Rect(layout.Safe.xMax - 86, layout.Safe.y + 12, 74, 38), "调试",
                        ButtonKind.Primary))
                    {
                        _owner.Show();
                    }
                    return;
                }

                if (_lastSafe != layout.Safe)
                {
                    _window = layout.Place(null);
                    _lastSafe = layout.Safe;
                    ReleasePointer();
                }
                if (_releaseFocus)
                {
                    _releaseFocus = false;
                    GUI.FocusControl(null);
                }
                if (_preparedFrame != Time.frameCount)
                {
                    _preparedFrame = Time.frameCount;
                    PrepareFrame();
                }
                _windowPointer = pointer - _window.position;
                DrawWindow(layout);
            }
            finally
            {
                if (Event.current.rawType is EventType.MouseUp or EventType.Ignore)
                {
                    ReleasePointer();
                }
                GUI.matrix = matrix;
                GUI.depth = depth;
                GUI.color = previous;
            }
        }

        // 使用固定矩形和同帧快照。新日志与筛选变化不改变本帧余下事件的控件顺序。
        private void PrepareFrame()
        {
            // 分享期间保留用户最后看过的列表。后台继续收日志，但不能悄悄扩大待确认范围。
            if (_page == Page.Logs && !_sharing)
            {
                PrepareLogs();
            }
        }

        private void DrawWindow(DebuggerLayout layout)
        {
            float width = _window.width;
            float height = _window.height;
            HandleDrag(layout, new Rect(_window.x, _window.y, width - 222, 42));
            Fill(new Rect(_window.x + 2, _window.y + 4, width, height), new Color(0, 0, 0, 0.28f), 6);
            Box(_window, Window, ControlLine, 6);
            GUI.BeginGroup(_window);
            try
            {
                _theme.Heading(new Rect(16, 5, 102, 32), "运行时调试");
                string shortcut = Application.isMobilePlatform ? "三指长按" : "F3 快捷键";
                if (_theme.Button(new Rect(width - 210, 5, 114, 32), shortcut, ButtonKind.Toggle,
                    selected: _shortcuts))
                {
                    SetShortcuts(!_shortcuts);
                }
                if (_theme.Button(new Rect(width - 86, 6, 70, 30), "隐藏"))
                {
                    _owner.Hide();
                    return;
                }

                Fill(new Rect(1, 41, width - 2, 1), Line);
                Fill(new Rect(1, 80, width - 2, 1), Line);
                for (int i = 0; i < PageNames.Length; i++)
                {
                    var rect = DebuggerLayout.PageTab(width, i, PageNames.Length);
                    if (_theme.Button(rect, PageNames[i], ButtonKind.Tab, selected: (int)_page == i) &&
                        (_sharing || _page != (Page)i))
                    {
                        _page = (Page)i;
                        ResetInteraction();
                        return;
                    }
                }

                var area = new Rect(16, 92, width - 32, height - 108);
                if (_theme.Button(DebuggerLayout.ShareButton(width), _sharing ? "返回面板" : "分享与导出"))
                {
                    bool open = !_sharing;
                    ResetInteraction();
                    _sharing = open;
                    return;
                }
                if (_sharing)
                {
                    DrawShare(area);
                    return;
                }
                switch (_page)
                {
                    case Page.Logs:
                        DrawLogs(area);
                        break;
                    case Page.Resources:
                        DrawResources(area);
                        break;
                    case Page.System:
                        DrawSystem(area);
                        break;
                    case Page.UI:
                        DrawUI(area);
                        break;
                }
            }
            finally
            {
                GUI.EndGroup();
            }
        }

        private void HandleDrag(DebuggerLayout layout, Rect title)
        {
            int id = GUIUtility.GetControlID(FocusType.Passive, title);
            var evt = Event.current;
            switch (evt.GetTypeForControl(id))
            {
                case EventType.MouseDown when evt.button == 0 && title.Contains(evt.mousePosition):
                    _dragOrigin = evt.mousePosition;
                    _dragPosition = _window.position;
                    GUIUtility.hotControl = _pointer = id;
                    evt.Use();
                    break;
                case EventType.MouseDrag when GUIUtility.hotControl == id:
                    _window = layout.Place(_dragPosition + evt.mousePosition - _dragOrigin);
                    evt.Use();
                    break;
                case EventType.MouseUp when GUIUtility.hotControl == id:
                    ReleasePointer();
                    evt.Use();
                    break;
            }
        }
    }
}
#endif
