#if UNITY_EDITOR || DEVELOPMENT_BUILD
using UnityEngine;
using static YLFramework.Diagnostics.DebuggerTheme;

namespace YLFramework.Diagnostics
{
    internal sealed partial class DebuggerWindow
    {
        internal DebuggerUIView UIView { get; private set; }
        private Vector2 _uiScroll;
        private float _uiHeight;

        internal void CaptureUI()
        {
            if (!IsVisible)
            {
                return;
            }

            UIView = new DebuggerUIView();
            _uiScroll = Vector2.zero;
            _uiHeight = 0;
        }

        private void DrawUI(Rect area)
        {
            if (_theme.Button(new Rect(area.x, area.y, 100, 30), "采集快照", ButtonKind.Primary))
            {
                CaptureUI();
            }
            var summary = new Rect(area.x + 112, area.y, area.width - 112, 30);
            _theme.Label(summary, UIView?.Summary ?? "尚未采集", Text);
            _theme.Label(new Rect(area.x, area.y + 34, area.width, 24),
                "已加载场景 · 含停用根和隐藏窗口 · 列表顺序不代表输入顺序", Muted, small: true);
            if (UIView == null)
            {
                return;
            }

            _theme.Label(new Rect(area.x, area.y + 58, area.width, 26), UIView.Selection, Text);
            var viewport = new Rect(area.x, area.y + 90, area.width, area.height - 90);
            Fill(viewport, Surface);
            if (UIView.RootCount == 0)
            {
                _theme.Center(viewport, "未找到 UI 根", Muted);
                return;
            }

            float width = area.width - 20;
            _uiScroll = GUI.BeginScrollView(viewport, _uiScroll, new Rect(0, 0, width, _uiHeight));
            try
            {
                float y = 0;
                var content = new GUIContent();
                foreach (var row in UIView.Rows)
                {
                    float left = row.IsRoot ? 12 : 26;
                    float textWidth = width - left - 8;
                    content.text = row.Details;
                    float height = _theme.Details.CalcHeight(content, textWidth);
                    Fill(new Rect(0, y, width, height + 36), row.IsRoot ? Panel : Surface);
                    Color ink = row.HasWarning ? Warning : row.IsRoot ? SelectedText : Success;
                    _theme.Label(new Rect(left, y + 4, textWidth, 24), row.Title, ink);
                    GUI.Label(new Rect(left - 4, y + 26, textWidth, height), content, _theme.Details);
                    y += height + 36;
                    Fill(new Rect(0, y - 1, width, 1), Line);
                }
                _uiHeight = y;
            }
            finally
            {
                GUI.EndScrollView();
            }
        }
    }
}
#endif
