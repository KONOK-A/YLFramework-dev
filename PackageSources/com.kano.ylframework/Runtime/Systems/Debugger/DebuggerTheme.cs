#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using UnityEngine;

namespace YLFramework.Diagnostics
{
    // 对齐 YLEditorTheme 的深色语义，只保留 Player 实际使用的值，不加载 Editor 资产。
    internal sealed class DebuggerTheme : IDisposable
    {
        internal static readonly Color Window = new Color32(38, 44, 54, 253);
        internal static readonly Color Surface = new Color32(33, 40, 48, 255);
        internal static readonly Color Panel = new Color32(42, 49, 60, 255);
        internal static readonly Color Field = new Color32(28, 34, 43, 255);
        internal static readonly Color Stripe = new Color32(37, 45, 55, 255);
        internal static readonly Color Hover = new Color32(51, 61, 74, 255);
        internal static readonly Color Selected = new Color32(47, 72, 106, 255);
        internal static readonly Color SelectedText = new Color32(156, 200, 255, 255);
        internal static readonly Color Line = new Color32(61, 68, 77, 255);
        internal static readonly Color ControlLine = new Color32(82, 93, 108, 255);
        internal static readonly Color Text = new Color32(209, 215, 224, 255);
        internal static readonly Color Muted = new Color32(178, 186, 198, 255);
        internal static readonly Color Accent = new Color32(71, 139, 230, 255);
        internal static readonly Color Warning = new Color32(242, 196, 109, 255);
        internal static readonly Color WarningSurface = new Color32(66, 55, 36, 255);
        internal static readonly Color Error = new Color32(255, 175, 173, 255);
        internal static readonly Color Success = new Color32(127, 214, 173, 255);
        private static readonly Color Pressed = new Color32(61, 70, 84, 255);
        private static readonly Color Focus = new Color32(143, 201, 255, 255);
        private static readonly Color Primary = new Color32(49, 109, 202, 255);
        private static readonly Color PrimaryHover = new Color32(53, 115, 211, 255);
        private static readonly Color PrimaryPressed = new Color32(40, 92, 175, 255);
        private static readonly Color Placeholder = new Color32(145, 152, 161, 255);

        private readonly Font _font;
        private readonly GUIStyle _label;
        private readonly GUIStyle _small;
        private readonly GUIStyle _heading;
        private readonly GUIStyle _center;
        private readonly GUIStyle _search;
        internal readonly GUIStyle Details;
        private int _pressedButton;

        internal DebuggerTheme()
        {
            _font = Font.CreateDynamicFontFromOSFont(new[]
            {
                "Microsoft YaHei UI", "Microsoft YaHei", "PingFang SC", "Noto Sans CJK SC", "Noto Sans", "Arial"
            }, 14);
            _label = Style(13);
            _small = Style(12);
            _heading = Style(14);
            _heading.fontStyle = FontStyle.Bold;
            _center = Style(13);
            _center.alignment = TextAnchor.MiddleCenter;
            _search = Style(13);
            _search.padding = new RectOffset(9, 7, 0, 0);
            Details = Style(13);
            Details.wordWrap = true;
            Details.alignment = TextAnchor.UpperLeft;
            Details.padding = new RectOffset(4, 4, 4, 4);
        }

        private GUIStyle Style(int size)
        {
            var style = new GUIStyle
            {
                font = _font ? _font : GUI.skin.font,
                fontSize = size,
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip,
                richText = false
            };
            style.normal.textColor = Text;
            style.focused.textColor = Text;
            style.active.textColor = Text;
            style.hover.textColor = Text;
            return style;
        }

        internal static void Fill(Rect area, Color color, float radius = 0)
        {
            if (Event.current.type == EventType.Repaint && area.width > 0 && area.height > 0)
            {
                GUI.DrawTexture(area, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0, color, 0, radius);
            }
        }

        internal static void Box(Rect rect, Color background, Color border, float radius = 5)
        {
            Fill(rect, border, radius);
            Fill(new Rect(rect.x + 1, rect.y + 1, rect.width - 2, rect.height - 2), background, radius - 1);
        }

        internal void Label(Rect area, string text, Color color, bool small = false) =>
            Draw(area, text, color, small ? _small : _label);

        internal void Label(Rect area, GUIContent content, Color color, bool small = false)
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }
            var style = small ? _small : _label;
            style.normal.textColor = color;
            style.Draw(area, content, false, false, false, false);
        }

        internal void Heading(Rect area, string text) => Draw(area, text, Text, _heading);

        internal void Center(Rect area, string text, Color color) => Draw(area, text, color, _center);

        private static void Draw(Rect area, string text, Color color, GUIStyle style)
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }
            style.normal.textColor = color;
            style.Draw(area, text, false, false, false, false);
        }

        internal enum ButtonKind
        {
            Secondary,
            Primary,
            Tab,
            Toggle,
            Section,
            Record,
            Quiet
        }

        internal bool Button(Rect rect, string text, ButtonKind kind = ButtonKind.Secondary,
            bool selected = false, bool enabled = true, Color? ink = null)
        {
            int id = GUIUtility.GetControlID(enabled ? FocusType.Keyboard : FocusType.Passive, rect);
            var evt = Event.current;
            bool over = enabled && rect.Contains(evt.mousePosition);
            bool focused = enabled && GUIUtility.keyboardControl == id;
            if (evt.type != EventType.Repaint)
            {
                return Activate(id, over, focused);
            }

            bool held = over && _pressedButton == id && GUIUtility.hotControl == id;
            Color background = held ? Pressed : over ? Hover : selected ? Selected : Surface;
            Color foreground = enabled ? ink ?? Text : Placeholder;
            if (kind == ButtonKind.Primary && enabled)
            {
                background = held ? PrimaryPressed : over ? PrimaryHover : Primary;
                Box(rect, background, focused ? Focus : background);
                Center(rect, text, Color.white);
            }
            else if (kind == ButtonKind.Secondary || !enabled)
            {
                Box(rect, enabled ? background : Field, focused ? Focus : over ? ControlLine : Line);
                Center(rect, text, foreground);
            }
            else
            {
                if (over || focused)
                {
                    Box(rect, background, focused ? Focus : background);
                }
                if (kind == ButtonKind.Toggle)
                {
                    Checkmark(rect.x + 3, rect.center.y, selected);
                    Label(new Rect(rect.x + 22, rect.y, rect.width - 22, rect.height), text, selected ? foreground : Muted);
                }
                else if (kind == ButtonKind.Tab)
                {
                    Center(rect, text, selected ? SelectedText : over ? Text : Muted);
                    if (selected)
                    {
                        Fill(new Rect(rect.x + 9, rect.yMax - 2, rect.width - 18, 2), Accent, 1);
                    }
                }
                else if (kind is ButtonKind.Section or ButtonKind.Record)
                {
                    var label = new Rect(rect.x + 26, rect.y, rect.width - 30, rect.height);
                    if (kind == ButtonKind.Record)
                    {
                        label.y += 2;
                        Draw(label, text, foreground, Details);
                    }
                    else
                    {
                        Label(label, text, foreground);
                    }
                    for (int i = -4; i <= 4; i++)
                    {
                        float left = selected ? 13 + i : 15 - Mathf.Abs(i);
                        float top = selected ? 1 - Mathf.Abs(i) : i;
                        Fill(new Rect(rect.x + left, rect.center.y + top, 1.6f, 1.6f), Muted);
                    }
                }
                else
                {
                    Center(rect, text, foreground);
                }
            }
            return false;
        }

        // 使用同一控件身份处理点击、拖出取消和键盘确认。窗口中断时只释放自己的捕获。
        private bool Activate(int id, bool over, bool focused)
        {
            var evt = Event.current;
            switch (evt.GetTypeForControl(id))
            {
                case EventType.MouseDown when over && evt.button == 0:
                    GUIUtility.keyboardControl = 0;
                    GUIUtility.hotControl = _pressedButton = id;
                    evt.Use();
                    break;
                case EventType.MouseUp when _pressedButton == id && evt.button == 0:
                    bool click = over && GUIUtility.hotControl == id;
                    ReleaseButton();
                    evt.Use();
                    return click;
                case EventType.KeyDown when focused && GUIUtility.hotControl == 0 &&
                    evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter or KeyCode.Space:
                    evt.Use();
                    return true;
            }
            return false;
        }

        internal void ReleaseButton()
        {
            if (_pressedButton != 0 && GUIUtility.hotControl == _pressedButton)
            {
                GUIUtility.hotControl = 0;
            }
            _pressedButton = 0;
        }

        private static void Checkmark(float x, float center, bool selected)
        {
            var box = new Rect(x, center - 7, 14, 14);
            Box(box, selected ? Selected : Field, selected ? Accent : ControlLine, 3);
            if (!selected)
            {
                return;
            }
            // 在同一局部坐标系绘制，避免缩放后绕屏幕原点旋转。
            for (int i = 0; i < 9; i++)
            {
                float top = center + 1 - Mathf.Abs(3 - i);
                Fill(new Rect(x + 3 + i, top, 1.1f, 2), Text);
            }
        }

        internal string Search(Rect rect, string name, string value, string placeholder)
        {
            bool focused = GUI.GetNameOfFocusedControl() == name;
            Box(rect, Field, focused ? Focus : ControlLine);
            var input = new Rect(rect.x, rect.y, rect.width - (value.Length == 0 ? 0 : 44), rect.height);
            if (value.Length == 0 && !focused)
            {
                Label(new Rect(input.x + 9, input.y, input.width - 12, input.height), placeholder, Placeholder);
            }
            GUI.SetNextControlName(name);
            string result = GUI.TextField(input, value, 256, _search);
            if (value.Length != 0 && Button(new Rect(rect.xMax - 43, rect.y + 1, 42, rect.height - 2),
                "清除", ButtonKind.Quiet, ink: Muted))
            {
                return string.Empty;
            }
            return result;
        }

        public void Dispose()
        {
            if (_font)
            {
                UnityEngine.Object.Destroy(_font);
            }
        }
    }
}
#endif
