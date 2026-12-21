using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Common;

namespace YLFramework.Editor.Help
{
    /// <summary>按窗口宽度为帮助工具栏分配无重叠的控件区域。</summary>
    internal readonly struct HelpHeaderLayout
    {
        internal const float CompactWidthPoints = 700f;
        internal const float ControlHeightPoints = 24f;
        internal const float GapPoints = 6f;
        internal const float ClearWidthPoints = 50f;

        private const float InsetPoints = 8f;
        private const float BackWidthPoints = 56f;
        private const float PaneToggleWidthPoints = 60f;
        private const float WideModuleWidthPoints = 250f;
        private const float WideTabsWidthPoints = 264f;

        internal readonly bool IsCompact;
        internal readonly Rect Module;
        internal readonly Rect Back;
        internal readonly Rect PaneToggle;
        internal readonly Rect Tabs;
        internal readonly Rect Search;
        internal readonly Rect Clear;
        internal readonly float BodyY;

        internal HelpHeaderLayout(float width)
        {
            IsCompact = width < CompactWidthPoints;
            float right = width - InsetPoints;
            Back = new Rect(InsetPoints, InsetPoints, BackWidthPoints, ControlHeightPoints);
            PaneToggle = IsCompact
                ? new Rect(right - PaneToggleWidthPoints, Back.y, PaneToggleWidthPoints, ControlHeightPoints)
                : default;
            float moduleX = Back.xMax + GapPoints;
            float moduleWidth = IsCompact ? Mathf.Max(0, PaneToggle.xMin - GapPoints - moduleX) : WideModuleWidthPoints;
            Module = new Rect(moduleX, Back.y, moduleWidth, ControlHeightPoints);

            float tabsWidth = IsCompact ? Mathf.Max(0, right - InsetPoints) : WideTabsWidthPoints;
            Tabs = new Rect(InsetPoints, Back.yMax + GapPoints, tabsWidth, ControlHeightPoints);
            float searchX = IsCompact ? InsetPoints : Tabs.xMax + GapPoints;
            float searchY = IsCompact ? Tabs.yMax + GapPoints : Tabs.y;
            Clear = new Rect(right - ClearWidthPoints, searchY, ClearWidthPoints, ControlHeightPoints);
            Search = new Rect(searchX, searchY, Mathf.Max(0, Clear.xMin - GapPoints - searchX), ControlHeightPoints);
            BodyY = Search.yMax + InsetPoints;
        }

        /// <summary>取得三个等宽页签之一的矩形；调用方提供 0 到 2 的索引。</summary>
        internal Rect Tab(int index) => new Rect(Tabs.x + Tabs.width * index / 3, Tabs.y, Tabs.width / 3, Tabs.height);
    }

    /// <summary>搜索结果高亮：匹配区间与像素矩形按文本缓存，绘制时在文本下方叠加色块。</summary>
    /// <remarks>几何缓存以文本、样式和 DPI 为键；阅读宽度变化由窗口清除缓存，尺寸不同也不会复用。</remarks>
    internal sealed class HelpSearchHighlight
    {
        /// <summary>文本中左闭右开的字符索引区间，不包含像素坐标。</summary>
        internal readonly struct Range
        {
            internal readonly int Start;
            internal readonly int End;
            /// <summary>保存一次匹配的起始索引与排他结束索引。</summary>
            internal Range(int start, int end)
            {
                Start = start;
                End = end;
            }
        }

        private string _query;
        private string[] _terms = Array.Empty<string>();
        private readonly Dictionary<string, Range[]> _ranges = new Dictionary<string, Range[]>();
        private readonly Dictionary<(string, GUIStyle, float), (Vector2 Size, Rect[] Fragments)> _geometry =
            new Dictionary<(string, GUIStyle, float), (Vector2, Rect[])>();

        /// <summary>丢弃查询、字符区间和几何缓存，供模块或搜索上下文变化时重新建立。</summary>
        internal void Clear()
        {
            _query = null;
            _terms = Array.Empty<string>();
            _ranges.Clear();
            _geometry.Clear();
        }

        /// <summary>只丢弃像素矩形，保留当前查询及文本匹配区间。</summary>
        internal void ClearGeometry() => _geometry.Clear();

        /// <summary>更新按空白分词并去重的查询；查询变化时同时失效所有缓存。</summary>
        internal void SetQuery(string query)
        {
            // 每次绘制前都会调用；查询未变时保留已有缓存。
            if (_query == query)
            {
                return;
            }

            Clear();
            _query = query;
            _terms = (query ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        /// <summary>缓存当前查询在文本中的字面匹配，合并重叠与相接区间；返回数组只供借读。</summary>
        internal Range[] GetRanges(string text)
        {
            if (_terms.Length == 0 || string.IsNullOrEmpty(text))
            {
                return Array.Empty<Range>();
            }

            if (_ranges.TryGetValue(text, out var cached))
            {
                return cached;
            }

            var found = new List<Range>();
            foreach (var term in _terms)
            {
                for (var start = text.IndexOf(term, StringComparison.OrdinalIgnoreCase); start >= 0;
                    start = text.IndexOf(term, start + 1, StringComparison.OrdinalIgnoreCase))
                {
                    found.Add(new Range(start, start + term.Length));
                }
            }

            found.Sort((a, b) => a.Start.CompareTo(b.Start));
            // 合并重叠或相接的区间，避免高亮在连接处重复绘制或留缝。
            var merged = new List<Range>();
            foreach (var range in found)
            {
                if (merged.Count != 0 && range.Start <= merged[merged.Count - 1].End)
                {
                    var previous = merged[merged.Count - 1];
                    merged[merged.Count - 1] = new Range(previous.Start, Math.Max(previous.End, range.End));
                }
                else
                {
                    merged.Add(range);
                }
            }
            return _ranges[text] = merged.ToArray();
        }

        /// <summary>取得给定样式、DPI 和绘制尺寸下相对原点的高亮矩形，优先复用缓存。</summary>
        internal Rect[] GetFragments(string text, GUIStyle style, Vector2 size)
        {
            var ranges = GetRanges(text);
            if (ranges.Length == 0)
            {
                return Array.Empty<Rect>();
            }

            var key = (text, style, EditorGUIUtility.pixelsPerPoint);
            // 尺寸不参与缓存键，需要单独比较：同一文本会按不同阅读宽度绘制。
            if (_geometry.TryGetValue(key, out var cached) && cached.Size == size)
            {
                return cached.Fragments;
            }

            var fragments = BuildFragments(text, style, new Rect(Vector2.zero, size), ranges);
            _geometry[key] = (size, fragments);
            return fragments;
        }

        /// <summary>仅在 Repaint 时将缓存片段平移到目标区域并绘制高亮背景。</summary>
        internal void Draw(Rect rect, string text, GUIStyle style, bool dark)
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }

            var color = MatchColor(dark);
            foreach (var fragment in GetFragments(text, style, rect.size))
            {
                EditorGUI.DrawRect(new Rect(rect.position + fragment.position, fragment.size), color);
            }
        }

        /// <summary>沿用全文匹配结果，只为当前代码视口覆盖的行绘制背景。</summary>
        internal void DrawVisibleCode(Rect rect, string text, GUIStyle style, CSharpCodeRenderer.VisibleRuns visible, bool dark)
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }

            var ranges = GetRanges(text);
            if (visible.IsEmpty || ranges.Length == 0)
            {
                return;
            }

            var color = MatchColor(dark);
            var origin = rect.position;
            rect.position = Vector2.zero;
            var limit = visible.SourceEnd;
            var height = style.lineHeight;
            GUIStyle unwrapped = null;
            List<Rect> fragments = null;
            for (var index = FirstOverlappingRange(ranges, visible.SourceStart);
                index < ranges.Length && ranges[index].Start < limit; index++)
            {
                var range = ranges[index];
                var start = visible.Cursor.GetPosition(range.Start);
                var end = visible.Cursor.GetPosition(range.End);
                // 搜索按空白分词。同一视觉行内可以直接用匹配的两端，避免逐字调用 Unity。
                if (Mathf.Abs(start.y - end.y) <= 0.5f && end.x >= start.x)
                {
                    var fragment = FragmentRect(rect, start, end.x, height);
                    if (fragment.width > 0 && fragment.height > 0)
                    {
                        fragment.position += origin;
                        EditorGUI.DrawRect(fragment, color);
                    }

                    continue;
                }

                fragments ??= new List<Rect>();
                fragments.Clear();
                AppendRange(text, style, rect, visible.Cursor, range, fragments, ref unwrapped);
                foreach (var fragment in fragments)
                {
                    EditorGUI.DrawRect(new Rect(fragment.position + origin, fragment.size), color);
                }
            }
        }

        private static int FirstOverlappingRange(Range[] ranges, int sourceStart)
        {
            int first = 0;
            int end = ranges.Length;
            // 目标可能从视口上方就已开始。按结束位置查找，才不会跳过横跨可见边界的第一段高亮。
            while (first < end)
            {
                int index = first + (end - first) / 2;
                if (ranges[index].End <= sourceStart)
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

        private static Color MatchColor(bool dark) =>
            dark ? new Color(0.66f, 0.46f, 0.13f, 0.42f) : new Color(0.92f, 0.65f, 0.20f, 0.36f);

        /// <summary>把字符区间转换成逐行的像素矩形；换行处不绘制，同一行的相邻片段合并。</summary>
        internal static Rect[] BuildFragments(string text, GUIStyle style, Rect rect, Range[] ranges)
        {
            // 与缓存路径共用局部原点，避免 TextCore 的绝对坐标像素取整改变平移后的几何。
            var origin = rect.position;
            rect.position = Vector2.zero;
            var cursor = new ImGuiTextCursor(text, style, rect);
            var fragments = new List<Rect>();
            GUIStyle unwrapped = null;
            foreach (var range in ranges)
            {
                AppendRange(text, style, rect, cursor, range, fragments, ref unwrapped);
            }

            for (var index = 0; index < fragments.Count; index++)
            {
                var fragment = fragments[index];
                fragment.position += origin;
                fragments[index] = fragment;
            }

            return fragments.ToArray();
        }

        private static void AppendRange(string text, GUIStyle style, Rect rect, ImGuiTextCursor cursor, Range range,
            List<Rect> fragments, ref GUIStyle unwrapped)
        {
            var start = cursor.GetPosition(range.Start);
            var height = style.lineHeight;
            for (var i = range.Start; i < range.End; i++)
            {
                var end = cursor.GetPosition(i + 1);
                if (text[i] != '\r' && text[i] != '\n')
                {
                    var right = end.x;
                    if (Mathf.Abs(end.y - start.y) > 0.5f)
                    {
                        // 换行边界的光标属于下一行，关闭自动换行来度量本行末尾的字形。
                        unwrapped ??= new GUIStyle(style) { wordWrap = false };
                        right = start.x + cursor.GetPosition(i + 1, unwrapped).x - cursor.GetPosition(i, unwrapped).x;
                    }

                    var fragment = FragmentRect(rect, start, right, height);
                    if (fragment.width > 0 && fragment.height > 0)
                    {
                        if (fragments.Count != 0 && Mathf.Abs(fragments[fragments.Count - 1].y - fragment.y) < 0.5f &&
                            fragment.xMin <= fragments[fragments.Count - 1].xMax + 0.5f)
                        {
                            var previous = fragments[fragments.Count - 1];
                            previous.xMax = Mathf.Max(previous.xMax, fragment.xMax);
                            fragments[fragments.Count - 1] = previous;
                        }
                        else
                        {
                            fragments.Add(fragment);
                        }
                    }
                }

                start = end;
            }
        }

        private static Rect FragmentRect(Rect rect, Vector2 start, float right, float height) =>
            Rect.MinMaxRect(Mathf.Max(rect.xMin, start.x), Mathf.Max(rect.yMin, start.y),
                Mathf.Min(rect.xMax, right), Mathf.Min(rect.yMax, start.y + height));
    }
}
