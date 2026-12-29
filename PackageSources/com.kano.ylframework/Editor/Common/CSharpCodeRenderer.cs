using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace YLFramework.Editor.Common
{
    /// <summary>为 IMGUI 与 UI Toolkit 的只读代码预览提供 C# 词法着色。</summary>
    internal sealed class CSharpCodeRenderer
    {
        // 供 UI Toolkit 在原文选区上叠加高亮，原文单独保留用于选择和复制。
        internal static string ToRichText(string source, bool isDarkTheme)
        {
            var markup = new StringBuilder(source.Length);
            var position = 0;
            foreach (var token in CSharpSyntax.Tokenize(source))
            {
                AppendCodeLiteral(markup, source, position, token.Start);
                var color = CSharpCodePalette.ColorFor(token.Kind, isDarkTheme);
                markup.Append("<color=#").Append(ColorUtility.ToHtmlStringRGB(color)).Append('>');
                position = token.Start + token.Length;
                AppendCodeLiteral(markup, source, token.Start, position);
                markup.Append("</color>");
            }
            AppendCodeLiteral(markup, source, position, source.Length);
            return markup.ToString();
        }

        private static void AppendCodeLiteral(StringBuilder markup, string source, int start, int end)
        {
            if (start == end)
            {
                return;
            }

            markup.Append("<noparse>");
            for (var index = start; index < end; index++)
            {
                if (source[index] == '\\')
                {
                    markup.Append(source, start, index - start).Append(@"\\");
                }
                else if (source[index] == '<')
                {
                    // 将左尖括号和后续原文字面片段隔开，避免 C# 字符串被当成富文本标签。
                    markup.Append(source, start, index + 1 - start).Append("</noparse><noparse>");
                }
                else
                {
                    continue;
                }
                start = index + 1;
            }
            markup.Append(source, start, end - start).Append("</noparse>");
        }

        internal readonly struct Run
        {
            internal readonly GUIContent Content;
            internal readonly Vector2 Position;
            internal readonly CSharpTokenKind? Kind;
            internal readonly float LineY;
            internal readonly int SourceStart;

            internal Run(GUIContent content, Vector2 position, CSharpTokenKind? kind, float lineY, int sourceStart)
            {
                Content = content;
                Position = position;
                Kind = kind;
                LineY = lineY;
                SourceStart = sourceStart;
            }
        }

        /// <summary>同一视口内的着色片段，搜索高亮也可由这些片段定位要度量的原文范围。</summary>
        internal readonly struct VisibleRuns
        {
            internal readonly Run[] Runs;
            internal readonly int First;
            internal readonly int End;
            internal readonly ImGuiTextCursor Cursor;

            internal VisibleRuns(Run[] runs, int first, int end, ImGuiTextCursor cursor)
            {
                Runs = runs;
                First = first;
                End = end;
                Cursor = cursor;
            }

            internal bool IsEmpty => First == End;
            internal int SourceStart => Runs[First].SourceStart;
            internal int SourceEnd => Runs[End - 1].SourceStart + Runs[End - 1].Content.text.Length;
        }

        private sealed class CachedCode
        {
            internal float Scale;
            internal Vector2 NaturalSize;
            internal Vector2 LayoutSize;
            internal CSharpToken[] Tokens;
            internal Run[] Runs;
            internal ImGuiTextCursor Cursor;
        }

        private readonly GUIStyle _layout;
        private readonly GUIStyle _selectable;
        private readonly GUIStyle _plain;
        private readonly Color _selectionColor;
        private readonly Dictionary<CSharpTokenKind, GUIStyle> _colored = new Dictionary<CSharpTokenKind, GUIStyle>();
        private readonly Dictionary<string, CachedCode> _cache = new Dictionary<string, CachedCode>(StringComparer.Ordinal);

        /// <summary>使用调用方左对齐的原文样式做度量，并复制样式供选择层与绘制层使用。</summary>
        internal CSharpCodeRenderer(GUIStyle style, bool isDarkTheme)
        {
            _layout = style;
            _selectionColor = CSharpCodePalette.SelectionColor(isDarkTheme);
            _selectable = new GUIStyle(style);
            _selectable.normal.textColor = _selectable.hover.textColor = _selectable.active.textColor =
                _selectable.focused.textColor = Color.clear;
            _selectable.onNormal.textColor = _selectable.onHover.textColor = _selectable.onActive.textColor =
                _selectable.onFocused.textColor = Color.clear;
            _plain = new GUIStyle(style)
            {
                wordWrap = false,
                clipping = TextClipping.Overflow,
                alignment = TextAnchor.UpperLeft,
                padding = new RectOffset()
            };
            foreach (CSharpTokenKind kind in Enum.GetValues(typeof(CSharpTokenKind)))
            {
                var colored = new GUIStyle(_plain);
                colored.normal.textColor = CSharpCodePalette.ColorFor(kind, isDarkTheme);
                _colored.Add(kind, colored);
            }
        }

        internal void Clear() => _cache.Clear();

        /// <summary>以实际排版宽度绘制可自动换行的代码文本。</summary>
        internal void DrawSelectable(Rect rect, string text)
        {
            var visible = default(VisibleRuns);
            if (Event.current.type == EventType.Repaint)
            {
                var cached = GetLayout(text, EditorGUI.IndentedRect(rect).size);
                visible = new VisibleRuns(cached.Runs, 0, cached.Runs.Length, cached.Cursor);
            }

            DrawSelectable(rect, text, visible);
        }

        /// <summary>把完整原文交给 Unity 做选中与复制，再按原文的字符坐标绘制可见字形。</summary>
        internal void DrawSelectable(Rect rect, string text, VisibleRuns visible, Rect? selectionRect = null)
        {
            var control = selectionRect ?? rect;
            if (Event.current.type != EventType.Repaint)
            {
                EditorGUI.SelectableLabel(control, text, _selectable);
                return;
            }

            var settings = GUI.skin.settings;
            var previousColor = settings.selectionColor;
            try
            {
                settings.selectionColor = _selectionColor;
                EditorGUI.SelectableLabel(control, text, _selectable);
            }
            finally
            {
                settings.selectionColor = previousColor;
            }

            if (visible.IsEmpty)
            {
                return;
            }

            rect = EditorGUI.IndentedRect(rect);
            GUI.BeginClip(rect);
            for (var index = visible.First; index < visible.End; index++)
            {
                var run = visible.Runs[index];
                var style = run.Kind.HasValue ? _colored[run.Kind.Value] : _plain;
                var area = new Rect(run.Position, rect.size - run.Position);
                style.Draw(area, run.Content, isHover: false, isActive: false, on: false, hasKeyboardFocus: false);
            }
            GUI.EndClip();
        }

        /// <summary>缓存不自动换行的完整文本尺寸，供视口和原生选区共用。</summary>
        internal Vector2 GetNaturalSize(string text)
        {
            var cached = GetCachedCode(text);
            if (cached.NaturalSize.x <= 0)
            {
                var content = new GUIContent(text);
                var width = Mathf.Max(1f, _layout.CalcSize(content).x + 2f);
                var height = Mathf.Max(_layout.lineHeight, _layout.CalcHeight(content, width));
                cached.NaturalSize = new Vector2(width, height);
            }

            return cached.NaturalSize;
        }

        /// <summary>在滚动内容坐标中查找与视口相交的行，保留边缘可能露出的字形。</summary>
        internal VisibleRuns GetVisibleRuns(Rect rect, string text, Rect viewport)
        {
            if (Event.current.type != EventType.Repaint || viewport.width <= 0 || viewport.height <= 0)
            {
                return default;
            }

            rect = EditorGUI.IndentedRect(rect);
            if (!rect.Overlaps(viewport))
            {
                return default;
            }

            var cached = GetLayout(text, rect.size);
            var first = FindFirstRun(cached.Runs, viewport.yMin - rect.y - _layout.lineHeight - 1f);
            var end = FindFirstRun(cached.Runs, viewport.yMax - rect.y + 1f);
            return new VisibleRuns(cached.Runs, first, end, cached.Cursor);
        }

        private static int FindFirstRun(Run[] runs, float y)
        {
            int first = 0;
            int end = runs.Length;
            while (first < end)
            {
                int index = first + (end - first) / 2;
                if (runs[index].LineY < y)
                {
                    first = index + 1;
                }
                else
                {
                    end = index;
                }
            }

            return first;
        }

        internal Run[] GetRuns(string text, Vector2 size) => GetLayout(text, size).Runs;

        private CachedCode GetCachedCode(string text)
        {
            var scale = EditorGUIUtility.pixelsPerPoint;
            if (!_cache.TryGetValue(text, out var cached))
            {
                cached = new CachedCode { Scale = scale };
                _cache.Add(text, cached);
            }

            // 窗口移到不同缩放的屏幕后，要按新像素密度重新定位字形。词法区间仍指向同一份原文。
            if (cached.Scale != scale)
            {
                cached.Scale = scale;
                cached.NaturalSize = default;
                cached.Runs = null;
            }

            return cached;
        }

        private CachedCode GetLayout(string text, Vector2 size)
        {
            var cached = GetCachedCode(text);
            if (cached.Runs == null || cached.LayoutSize != size)
            {
                cached.LayoutSize = size;
                cached.Tokens ??= CSharpSyntax.Tokenize(text);
                cached.Cursor = new ImGuiTextCursor(text, _layout, new Rect(Vector2.zero, size), !_layout.wordWrap);
                cached.Runs = BuildRuns(text, size, cached.Tokens, cached.Cursor);
            }

            return cached;
        }

        private Run[] BuildRuns(string text, Vector2 size, CSharpToken[] tokens, ImGuiTextCursor cursor)
        {
            var bounds = new Rect(Vector2.zero, size);
            var runs = new List<Run>();
            var index = 0;
            foreach (var token in tokens)
            {
                AddRuns(index, token.Start, null);
                index = token.Start + token.Length;
                AddRuns(token.Start, index, token.Kind);
            }
            AddRuns(index, text.Length, null);
            return runs.ToArray();

            void AddRuns(int from, int to, CSharpTokenKind? kind)
            {
                var start = -1;
                var origin = Vector2.zero;
                for (var i = from; i < to; i++)
                {
                    // 制表符和换行由原文布局决定，分段绘制时不能重新从局部原点计算其宽度。
                    if (text[i] is '\r' or '\n' or '\t')
                    {
                        Finish(i);
                        start = -1;
                        continue;
                    }

                    if (start < 0 && char.IsWhiteSpace(text[i]))
                    {
                        continue;
                    }

                    if (start < 0 || _layout.wordWrap)
                    {
                        var position = cursor.GetPosition(i);
                        if (start >= 0 && Mathf.Abs(position.y - origin.y) > 0.5f)
                        {
                            Finish(i);
                            start = -1;
                        }

                        if (start < 0 && !char.IsWhiteSpace(text[i]))
                        {
                            start = i;
                            origin = position;
                        }
                    }
                }
                Finish(to);

                void Finish(int end)
                {
                    if (start >= 0 && origin.x < size.x && origin.y < size.y)
                    {
                        var content = new GUIContent(text.Substring(start, end - start));
                        // 原文和独立片段都包含各自的光标偏移，先换算到同一个绘制原点。
                        var offset = _plain.GetCursorPixelPosition(bounds, content, 0);
                        runs.Add(new Run(content, origin - offset, kind, origin.y, start));
                    }
                }
            }
        }
    }

    /// <summary>按实际样式测量单行标签，原地缩短文本并保留提示和图标。</summary>
    internal static class ImGuiText
    {
        internal static void FitLabel(GUIContent content, GUIStyle style, float width, bool hideIfTooNarrow = false)
        {
            const string Ellipsis = "…";
            string text = content.text;
            if (string.IsNullOrEmpty(text) || style.CalcSize(content).x <= width)
            {
                return;
            }

            // 图节点不显示半个省略号，列表和折叠栏则始终保留截断提示。
            content.text = Ellipsis;
            if (hideIfTooNarrow && style.CalcSize(content).x > width)
            {
                content.text = string.Empty;
                return;
            }

            // 二分查找可保留的最长前缀，避免截断代理对或组合标记。
            var starts = StringInfo.ParseCombiningCharacters(text);
            int first = 1;
            int last = starts.Length - 1;
            string fitted = Ellipsis;
            while (first <= last)
            {
                int middle = first + (last - first) / 2;
                content.text = text.Substring(0, starts[middle]) + Ellipsis;
                if (style.CalcSize(content).x <= width)
                {
                    fitted = content.text;
                    first = middle + 1;
                }
                else
                {
                    last = middle - 1;
                }
            }

            content.text = fitted;
        }
    }

    /// <summary>从原文的 UTF-16 位置取得 IMGUI 字形坐标，兼容 TextCore 的元素索引。</summary>
    internal readonly struct ImGuiTextCursor
    {
        private readonly GUIContent _content;
        private readonly GUIStyle _style;
        private readonly Rect _rect;
        private readonly Dictionary<int, Vector2> _positions;
#if UNITY_6000_2_OR_NEWER
        private readonly int[] _indices;
#endif

        internal ImGuiTextCursor(string text, GUIStyle style, Rect rect, bool cachePositions = false)
        {
            _content = new GUIContent(text);
            _style = style;
            _rect = rect;
            _positions = cachePositions ? new Dictionary<int, Vector2>() : null;
#if UNITY_6000_2_OR_NEWER
            // TextCore 把 CRLF 和有效的 UTF-16 代理对各算作一个元素，搜索和着色仍按原文索引定位。
            _indices = new int[text.Length + 1];
            var cursor = 0;
            for (var i = 0; i < text.Length; i++)
            {
                _indices[i] = cursor;
                if (i + 1 < text.Length && ((text[i] == '\r' && text[i + 1] == '\n') ||
                    (char.IsHighSurrogate(text[i]) && char.IsLowSurrogate(text[i + 1]))))
                {
                    _indices[++i] = cursor;
                }
                _indices[i + 1] = ++cursor;
            }
#endif
        }

        internal Vector2 GetPosition(int sourceIndex, GUIStyle style = null)
        {
#if UNITY_6000_2_OR_NEWER
            sourceIndex = _indices[sourceIndex];
#endif
            if (_positions == null || style != null)
            {
                return (style ?? _style).GetCursorPixelPosition(_rect, _content, sourceIndex);
            }

            if (!_positions.TryGetValue(sourceIndex, out var position))
            {
                position = _style.GetCursorPixelPosition(_rect, _content, sourceIndex);
                _positions.Add(sourceIndex, position);
            }

            return position;
        }
    }
}
