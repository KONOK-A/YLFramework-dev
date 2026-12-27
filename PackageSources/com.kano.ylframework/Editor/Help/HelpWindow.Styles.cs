using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;

namespace YLFramework.Editor.Help
{
    public sealed partial class HelpWindow
    {
        private Font _monoFont;
        private bool _isDarkTheme;
        private GUIStyle _code;
        private GUIStyle _codeWrap;
        private CSharpCodeRenderer _codeRenderer;
        private CSharpCodeRenderer _wrappedCodeRenderer;

        private Label AddText(VisualElement parent, string text, string style = "help-body", bool selectable = true)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }
            var label = new Label(text) { enableRichText = false, parseEscapeSequences = false };
            label.selection.isSelectable = selectable;
            if (!selectable)
            {
                label.pickingMode = PickingMode.Ignore;
            }
            label.AddToClassList("help-text");
            label.AddToClassList(style);
            var ranges = _highlights.GetRanges(text);
            if (ranges.Length == 0)
            {
                parent.Add(label);
                return label;
            }

            // 向 Label 添加子元素会禁用它的原生文本测量。用同级覆盖层保留原文的行高、换行和选择。
            var layer = AddElement(parent, "help-highlight");
            layer.AddToClassList(style);
            layer.pickingMode = PickingMode.Ignore;
            var marks = AddElement(layer, "help-match");
            marks.pickingMode = PickingMode.Ignore;
            layer.Add(label);
#if UNITY_6000_3_OR_NEWER
            var measurement = label;
#else
            // 2022 只能先设置光标再取坐标。用相同字体和宽度的只读副本，不改动用户的选择和焦点。
            var measurement = new Label(text) { enableRichText = false, parseEscapeSequences = false };
            measurement.selection.isSelectable = true;
            // 关闭 focusable 会让 2022 的原生选区返回 -1。只排除 Tab 与指针，不禁用测量。
            measurement.tabIndex = -1;
            measurement.pickingMode = PickingMode.Ignore;
            measurement.AddToClassList("help-measure");
            layer.Add(measurement);
#endif
            IVisualElementScheduledItem refresh = null;
            label.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                if (evt.newRect.size == evt.oldRect.size || evt.newRect.width <= 0)
                {
                    return;
                }
                refresh?.Pause();
                refresh = label.schedule.Execute(() => PositionMatches(marks, measurement, ranges));
            });
            return label;
        }

        // 原生 Label 不一定支持富文本的 mark 背景。按排版后的行位置绘制命中，不向原文注入任何标签。
        private static void PositionMatches(VisualElement marks, Label label, HelpSearchHighlight.Range[] ranges)
        {
            marks.Clear();
            var text = label.text;
            var lineHeight = Measure("示例").y;
            if (label.layout.height <= lineHeight * 1.5f)
            {
                foreach (var range in ranges)
                {
                    float left = range.Start == 0 ? 0 : Measure(text.Substring(0, range.Start)).x;
                    AddMark(left, 0, Measure(text.Substring(0, range.End)).x);
                }
                return;
            }

            float top = Cursor(0).y;
            foreach (var range in ranges)
            {
                var start = Cursor(range.Start);
                var end = Cursor(range.End);
                if (Mathf.Abs(end.y - start.y) > 0.5f)
                {
                    // 换行处光标已经属于下一行。仅跨行命中才按字符寻找上一行的最右字形。
                    for (int i = range.Start; i < range.End; i++)
                    {
                        var next = Cursor(i + 1);
                        if (Mathf.Abs(next.y - start.y) > 0.5f)
                        {
                            float right = Cursor(i).x + Measure(text.Substring(i, 1)).x;
                            AddMark(start.x, start.y - top, right);
                            start = next;
                        }
                    }
                }
                AddMark(start.x, start.y - top, end.x);
            }

            Vector2 Measure(string value) => label.MeasureTextSize(value, 0, VisualElement.MeasureMode.Undefined,
                0, VisualElement.MeasureMode.Undefined);

            Vector2 Cursor(int index)
            {
#if UNITY_6000_3_OR_NEWER
                return label.selection.GetCursorPositionFromStringIndex(index);
#else
                label.selection.cursorIndex = index;
                return label.selection.cursorPosition;
#endif
            }

            void AddMark(float left, float y, float right)
            {
                if (right <= left)
                {
                    return;
                }
                var mark = AddElement(marks, "help-match-background");
                mark.pickingMode = PickingMode.Ignore;
                mark.style.left = left;
                mark.style.top = y;
                mark.style.width = right - left;
                mark.style.height = lineHeight;
            }
        }

        private void EnsureCodeStyles()
        {
            bool dark = rootVisualElement.ClassListContains("yl-dark");
            var foreground = rootVisualElement.resolvedStyle.color;
            if (_code != null && _isDarkTheme == dark && _code.normal.textColor == foreground)
            {
                return;
            }
            _isDarkTheme = dark;
            if (!_monoFont)
            {
                _monoFont = Font.CreateDynamicFontFromOSFont(
                    new[] { "Consolas", "Menlo", "DejaVu Sans Mono", "Liberation Mono", "Microsoft YaHei UI" }, 13);
            }
            // CreateGUI 可能早于首次 IMGUI 绘制，此时 EditorStyles 的当前皮肤尚未初始化。
            var skin = EditorGUIUtility.GetBuiltinSkin(EditorSkin.Inspector);
            _code = new GUIStyle(skin.FindStyle("ControlLabel") ?? skin.label)
            {
                font = _monoFont,
                fontSize = 13,
                wordWrap = false,
                richText = false,
                alignment = TextAnchor.UpperLeft,
                padding = new RectOffset()
            };
            _code.normal.textColor = foreground;
            _codeWrap = new GUIStyle(_code) { wordWrap = true };
            _codeRenderer = new CSharpCodeRenderer(_code, dark);
            _wrappedCodeRenderer = new CSharpCodeRenderer(_codeWrap, dark);
            _highlights.ClearGeometry();
        }

        private void ReleaseCodeStyles()
        {
            _codeRenderer = _wrappedCodeRenderer = null;
            _code = _codeWrap = null;
            if (_monoFont)
            {
                DestroyImmediate(_monoFont);
                _monoFont = null;
            }
        }
    }
}
