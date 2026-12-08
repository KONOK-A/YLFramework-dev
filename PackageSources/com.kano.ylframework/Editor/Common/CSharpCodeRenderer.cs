using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YLFramework.Editor.Common
{
    /// <summary>在 IMGUI 的原文选区上按字符位置绘制 C# 词法颜色。</summary>
    internal sealed class CSharpCodeRenderer
    {
        internal readonly struct Run
        {
            internal readonly GUIContent Content;
            internal readonly Vector2 Position;
            internal readonly CSharpTokenKind? Kind;

            internal Run(GUIContent content, Vector2 position, CSharpTokenKind? kind)
            {
                Content = content;
                Position = position;
                Kind = kind;
            }
        }

        private readonly GUIStyle _layout;
        private readonly GUIStyle _selectable;
        private readonly GUIStyle _plain;
        private readonly Color _selectionColor;
        private readonly Dictionary<CSharpTokenKind, GUIStyle> _colored = new Dictionary<CSharpTokenKind, GUIStyle>();
        private readonly Dictionary<string, (CSharpToken[] Tokens, Vector2 Size, float Scale, Run[] Runs)> _cache =
            new Dictionary<string, (CSharpToken[], Vector2, float, Run[])>(StringComparer.Ordinal);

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

        /// <summary>把原始字符串交给 Unity 做选中与复制，按同一套字符坐标叠加可见字形。</summary>
        internal void DrawSelectable(Rect rect, string text)
        {
            if (Event.current.type != EventType.Repaint)
            {
                EditorGUI.SelectableLabel(rect, text, _selectable);
                return;
            }

            var settings = GUI.skin.settings;
            var previousColor = settings.selectionColor;
            try
            {
                settings.selectionColor = _selectionColor;
                EditorGUI.SelectableLabel(rect, text, _selectable);
            }
            finally
            {
                settings.selectionColor = previousColor;
            }

            rect = EditorGUI.IndentedRect(rect);
            var runs = GetRuns(text, rect.size);
            GUI.BeginClip(rect);
            foreach (var run in runs)
            {
                var style = run.Kind.HasValue ? _colored[run.Kind.Value] : _plain;
                var area = new Rect(run.Position, rect.size - run.Position);
                style.Draw(area, run.Content, false, false, false, false);
            }
            GUI.EndClip();
        }

        internal Run[] GetRuns(string text, Vector2 size)
        {
            var scale = EditorGUIUtility.pixelsPerPoint;
            if (!_cache.TryGetValue(text, out var cached))
            {
                cached.Tokens = CSharpSyntax.Tokenize(text);
            }

            if (cached.Runs == null || cached.Size != size || cached.Scale != scale)
            {
                cached.Size = size;
                cached.Scale = scale;
                cached.Runs = BuildRuns(text, size, cached.Tokens);
                _cache[text] = cached;
            }

            return cached.Runs;
        }

        private Run[] BuildRuns(string text, Vector2 size, CSharpToken[] tokens)
        {
            var bounds = new Rect(Vector2.zero, size);
            var cursor = new ImGuiTextCursor(text, _layout, bounds);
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
                        runs.Add(new Run(content, origin - offset, kind));
                    }
                }
            }
        }
    }

    /// <summary>从原文的 UTF-16 位置取得 IMGUI 字形坐标，兼容 TextCore 的元素索引。</summary>
    internal readonly struct ImGuiTextCursor
    {
        private readonly GUIContent _content;
        private readonly GUIStyle _style;
        private readonly Rect _rect;
#if UNITY_6000_2_OR_NEWER
        private readonly int[] _indices;
#endif

        internal ImGuiTextCursor(string text, GUIStyle style, Rect rect)
        {
            _content = new GUIContent(text);
            _style = style;
            _rect = rect;
#if UNITY_6000_2_OR_NEWER
            // CRLF 和有效 surrogate pair 各占一个元素，语法和搜索的区间继续使用原文索引。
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
            return (style ?? _style).GetCursorPixelPosition(_rect, _content, sourceIndex);
        }
    }
}
