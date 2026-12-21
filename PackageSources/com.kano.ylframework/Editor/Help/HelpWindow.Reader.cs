using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YLFramework.Editor.Help
{
    public sealed partial class HelpWindow
    {
        /// <summary>在阅读滚动区展示当前页面或类型，并在可用宽度变化时失效高亮几何。</summary>
        private void DrawReader(Rect rect)
        {
            if (rect.width < 48 || rect.height < 24)
            {
                return;
            }

            var area = new Rect(rect.x + ReaderInsetPoints, rect.y + 6, rect.width - ReaderInsetPoints * 2, rect.height - 12);
            var scrollbar = GUI.skin.verticalScrollbar;
            float width = Mathf.Max(1f, area.width - scrollbar.fixedWidth - scrollbar.margin.left);
            // 阅读宽度变化后字符位置失效，丢弃高亮几何缓存。
            if (_readingWidth != width)
            {
                _readingWidth = width;
                _highlights.ClearGeometry();
            }
            GUILayout.BeginArea(area);
            _readerScroll = EditorGUILayout.BeginScrollView(_readerScroll,
                alwaysShowHorizontal: false, alwaysShowVertical: false,
                horizontalScrollbar: GUIStyle.none, verticalScrollbar: scrollbar, background: GUIStyle.none);
            _readerViewport = new Rect(_readerScroll, area.size);
            if (tab == GuideTab)
            {
                var topic = _visibleTopics.FirstOrDefault(entry => entry.Id == guideId);
                if (topic != null)
                {
                    DrawPage(topic);
                }
                else
                {
                    DrawEmpty();
                }
            }
            else if (tab == ApiTab)
            {
                var type = _visibleTypes.FirstOrDefault(entry => entry.Id == apiId);
                if (type != null)
                {
                    DrawType(type);
                }
                else
                {
                    DrawEmpty();
                }
            }
            else
            {
                var page = _visibleAbout.FirstOrDefault(entry => entry.Id == aboutId);
                if (page != null)
                {
                    DrawPage(page);
                }
                else
                {
                    DrawEmpty();
                }
            }
            GUILayout.Space(20);
            if (tab != AboutTab && _module != null && _module.About.Length != 0 &&
                DrawLink("关于", "查看模块信息", highlight: false))
            {
                Navigate(AboutTab, _module.About[0].Id, clearSearch: true);
            }

            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        /// <summary>分别提示尚无模块、缺少关于页或当前搜索无匹配，不编造替代内容。</summary>
        private void DrawEmpty()
        {
            if (_module == null)
            {
                DrawText("暂无已注册的帮助模块", _title, false);
                DrawText("模块提供方注册内容后即可在这里查阅。", _body, false);
                return;
            }
            if (tab == AboutTab && _module.About.Length == 0)
            {
                DrawText("该模块未提供关于信息", _title, false);
                return;
            }
            DrawText("没有匹配内容", _title, false);
            DrawText("可减少关键词或清空搜索。", _body, false);
        }

        /// <summary>按内容块顺序绘制静态页面与精选 API；链接只在用户点击后打开。</summary>
        private void DrawPage(HelpPage page)
        {
            DrawText(tab == GuideTab ? "使用指南  ›  " + page.Group : "关于", _small);
            DrawText(page.Title, _title);
            DrawText(page.Summary, _body);
            if (!string.IsNullOrWhiteSpace(page.Summary))
            {
                GUILayout.Space(4);
            }

            for (var i = 0; i < page.Blocks.Length; i++)
            {
                var block = page.Blocks[i];
                if (block.Kind == HelpBlockKind.Link)
                {
                    if (DrawLink(block.Title, block.Url))
                    {
                        Application.OpenURL(block.Url);
                    }

                    GUILayout.Space(4);
                    continue;
                }
                DrawText(block.Title, _heading);
                if (block.Kind == HelpBlockKind.Code)
                {
                    DrawText(block.Context, _body);
                    if (block.Content.Length != 0)
                    {
                        DrawCode(page.Id + ":" + i, block.Content);
                    }
                }
                else if (block.Kind == HelpBlockKind.Notice)
                {
                    DrawNotice(block.Content);
                }
                else
                {
                    DrawText(block.Content, _body);
                    GUILayout.Space(6);
                }
            }
            var related = _index.Where(entry => page.FeaturedTypes.Contains(entry.Type)).ToArray();
            if (related.Length == 0)
            {
                return;
            }

            DrawText("相关 API", _heading);
            foreach (var type in related)
            {
                if (DrawLink(type.Name, type.Summary))
                {
                    Navigate(ApiTab, type.Id, clearSearch: true);
                }
            }
        }

        /// <summary>组织类型声明、真实说明、继承入口和成员浏览器，切换类型时重置局部筛选。</summary>
        private void DrawType(HelpApiType type)
        {
            // 切换类型时只重置该类型浏览器的筛选状态；展开状态按类型/成员标识保留。
            if (_apiStateId != type.Id)
            {
                _apiStateId = type.Id;
                apiCategory = "";
                memberSearch = "";
                _overloadKey = null;
            }
            DrawText("API 参考  ›  " + type.Group, _small);
            DrawText(type.Name, _title);
            DrawText("命名空间：" + (type.Type.Namespace ?? "（全局）"), _small);
            DrawTypeSummary(type);
            DrawCompactCode(type.Id + ":declaration", type.Declaration);
            DrawInheritance(type);
            DrawTypeNotes(type);
            DrawMemberBrowser(type);
            DrawRelatedGuides(type);
        }

        /// <summary>类型摘要：超过三行时折叠显示，展开状态按类型标识保存。</summary>
        private void DrawTypeSummary(HelpApiType type)
        {
            if (string.IsNullOrWhiteSpace(type.Summary))
            {
                DrawText("未提供摘要说明。", _small, false);
                return;
            }
            var limit = _body.lineHeight * 3;
            if (_body.CalcHeight(new GUIContent(type.Summary), _readingWidth) <= limit + 1f)
            {
                DrawText(type.Summary, _body);
                GUILayout.Space(2);
                return;
            }
            if (_apiSummaryExpanded.Contains(type.Id))
            {
                DrawText(type.Summary, _body);
                if (DrawSmallLink("收起说明"))
                {
                    _apiSummaryExpanded.Remove(type.Id);
                    Repaint();
                    GUIUtility.ExitGUI();
                }
                return;
            }
            var rect = GUILayoutUtility.GetRect(_readingWidth, limit, GUILayout.Width(_readingWidth));
            DrawHighlight(rect, type.Summary, _bodyClamp);
            EditorGUI.SelectableLabel(rect, type.Summary, _bodyClamp);
            if (DrawSmallLink("展开全部说明"))
            {
                _apiSummaryExpanded.Add(type.Id);
                Repaint();
                GUIUtility.ExitGUI();
            }
        }

        /// <summary>紧凑只读代码条：高度随内容换行，不嵌套滚动条，保留复制。</summary>
        private void DrawCompactCode(string key, string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            var inner = Mathf.Max(40, _readingWidth - 20);
            var textHeight = Mathf.Max(_codeWrap.lineHeight, _codeWrap.CalcHeight(new GUIContent(text), inner));
            var block = GUILayoutUtility.GetRect(_readingWidth, textHeight + 44, GUILayout.Width(_readingWidth));
            EditorGUI.DrawRect(block, _palette.CodeBg);
            HelpDraw.Outline(block, _palette.CodeBorder);
            var header = new Rect(block.x + 1, block.y + 1, block.width - 2, 24);
            EditorGUI.DrawRect(header, _palette.CodeHeaderBg);
            HelpDraw.Rule(new Rect(header.x, header.yMax, header.width, 1), _palette.CodeBorder);
            var tag = new GUIContent("C#");
            var tagSize = _tag.CalcSize(tag);
            var tagRect = new Rect(block.x + 10, block.y + 3, tagSize.x + 10, 20);
            EditorGUI.DrawRect(tagRect, _palette.CodeTagBg);
            GUI.Label(tagRect, tag, _tag);
            var copyLabel = IsCopyFeedbackVisible(key) ? "已复制" : "复制";
            if (GUI.Button(new Rect(block.xMax - 66, block.y + 2, 56, 22), copyLabel, _button))
            {
                CopyToClipboard(text, key, "已复制到剪贴板");
            }
            var view = new Rect(block.x + 10, header.yMax + 8, inner, textHeight);
            DrawCodeText(view, text);
            GUILayout.Space(10);
        }

        /// <summary>可折叠的信息区；默认折叠，展开状态按稳定键保存。</summary>
        private bool DrawSection(string key, string title, int count)
        {
            var open = _apiSections.Contains(key);
            GUILayout.Space(12);
            var rect = GUILayoutUtility.GetRect(0, Mathf.Max(26, _sectionFoldout.lineHeight + 6), GUILayout.ExpandWidth(true));
            var label = count > 0 ? title + "  " + count : title;
            var next = EditorGUI.Foldout(rect, open, new GUIContent(label, label), true, _sectionFoldout);
            HelpDraw.Rule(new Rect(rect.x, rect.yMax - 2, rect.width, 1), _palette.Separator);
            if (next != open)
            {
                if (next)
                {
                    _apiSections.Add(key);
                }
                else
                {
                    _apiSections.Remove(key);
                }

                Repaint();
                GUIUtility.ExitGUI();
            }
            return open;
        }

        /// <summary>展示基类与接口；只有已进入当前模块索引的类型才提供内部跳转。</summary>
        private void DrawInheritance(HelpApiType type)
        {
            // 排除 object、ValueType 和 Enum：它们是类、结构体与枚举的隐式基类型，列出只会干扰阅读。
            var bases = type.Type.GetInterfaces().Concat(type.Type.BaseType == null ? Type.EmptyTypes : new[] { type.Type.BaseType })
                .Where(contract => contract != typeof(object) && contract != typeof(ValueType) && contract != typeof(Enum)).Distinct().ToArray();
            if (bases.Length == 0 || !DrawSection(type.Id + ":bases", "继承与接口", bases.Length))
            {
                return;
            }

            DrawText("本页展示当前类型声明的成员；继承成员可从下面的基类与接口查阅。", _body);
            foreach (var contract in bases)
            {
                var definition = contract.IsGenericType ? contract.GetGenericTypeDefinition() : contract;
                var entry = _index.FirstOrDefault(item => item.Type == definition);
                var name = HelpApiFormatter.FormatType(contract, _shortNamespaces);
                if (entry == null)
                {
                    DrawText(name, _body);
                }
                else if (DrawLink(name, entry.Summary))
                {
                    Navigate(ApiTab, entry.Id, clearSearch: true);
                }
            }
        }

        /// <summary>在确有说明时展示可折叠的类型参数与备注区，不从声明推断文档。</summary>
        private void DrawTypeNotes(HelpApiType type)
        {
            var parameters = type.Help.TypeParameters;
            var remarks = type.Help.Remarks;
            if (parameters.Length == 0 && string.IsNullOrWhiteSpace(remarks))
            {
                return;
            }

            if (!DrawSection(type.Id + ":notes", "类型参数与备注", parameters.Length))
            {
                return;
            }

            if (parameters.Length != 0)
            {
                DrawText("类型参数", _subheading);
                foreach (var parameter in parameters)
                {
                    DrawParameterRow(_readingWidth, parameter.Name, "", parameter.Description);
                }

                GUILayout.Space(4);
            }
            if (!string.IsNullOrWhiteSpace(remarks))
            {
                DrawText("备注", _subheading);
                DrawText(remarks, _body);
                GUILayout.Space(6);
            }
        }

        /// <summary>将类型索引中已关联的页面列为指南导航入口。</summary>
        private void DrawRelatedGuides(HelpApiType type)
        {
            if (type.RelatedPages.Length == 0 || !DrawSection(type.Id + ":related", "相关指南", type.RelatedPages.Length))
            {
                return;
            }

            foreach (var topic in type.RelatedPages)
            {
                if (DrawLink(topic.Title, topic.Summary))
                {
                    Navigate(GuideTab, topic.Id, clearSearch: true);
                }
            }
        }

        /// <summary>绘制短文本链接按钮并返回点击结果，不自行执行导航。</summary>
        private bool DrawSmallLink(string label)
        {
            var size = _smallLink.CalcSize(new GUIContent(label));
            var rect = GUILayoutUtility.GetRect(_readingWidth, Mathf.Max(20f, _smallLink.lineHeight), GUILayout.Width(_readingWidth));
            return GUI.Button(new Rect(rect.x, rect.y, Mathf.Min(size.x + 4, rect.width), rect.height),
                new GUIContent(label, label), _smallLink);
        }

        /// <summary>按当前阅读宽度绘制文本，供页面和类型正文共用。</summary>
        private void DrawText(string text, GUIStyle style, bool highlight = true) => DrawTextAt(text, style, _readingWidth, highlight);

        /// <summary>按给定宽度绘制可选择文本；正文自动换行且换行后对齐内容起点。</summary>
        private void DrawTextAt(string text, GUIStyle style, float width, bool highlight = true)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            DrawSelectable(GetTextRect(text, style, width), text, style, highlight);
        }

        private static Rect GetTextRect(string text, GUIStyle style, float width)
        {
            var height = Mathf.Max(style.lineHeight, style.CalcHeight(new GUIContent(text), width));
            return GUILayoutUtility.GetRect(width, height, GUILayout.Width(width));
        }

        /// <summary>将全局搜索词同步给高亮缓存，并在目标文字下绘制匹配背景。</summary>
        private void DrawHighlight(Rect rect, string text, GUIStyle style)
        {
            _highlights.SetQuery(search);
            _highlights.Draw(rect, text, style, _isDarkTheme);
        }

        /// <summary>在给定区域绘制可选择文本，可选在缩进后的文字区域叠加搜索高亮。</summary>
        private void DrawSelectable(Rect rect, string text, GUIStyle style, bool highlight = true)
        {
            if (highlight)
            {
                DrawHighlight(EditorGUI.IndentedRect(rect), text, style);
            }

            EditorGUI.SelectableLabel(rect, text, style);
        }

        private void DrawCodeText(Rect rect, string text)
        {
            DrawHighlight(EditorGUI.IndentedRect(rect), text, _codeWrap);
            _wrappedCodeRenderer.DrawSelectable(rect, text);
        }

        /// <summary>按正文高度绘制带图标和边框的提示块，空内容不占用布局。</summary>
        private void DrawNotice(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            var padding = _notice.padding;
            var width = Mathf.Max(1, _readingWidth - padding.horizontal - 36);
            var height = Mathf.Max(24, _body.CalcHeight(new GUIContent(text), width));
            var rect = GUILayoutUtility.GetRect(_readingWidth, height + padding.vertical, GUILayout.Width(_readingWidth));
            EditorGUI.DrawRect(rect, _palette.NoticeBg);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, 3, rect.height), _palette.NoticeAccent);
            HelpDraw.Outline(new Rect(rect.x + 1, rect.y, rect.width - 1, rect.height), _palette.NoticeBorder);
            GUI.Label(new Rect(rect.x + padding.left, rect.y + padding.top, 24, 24),
                EditorGUIUtility.IconContent("console.infoicon"), GUIStyle.none);
            DrawSelectable(new Rect(rect.x + padding.left + 34, rect.y + padding.top, width, height), text, _body);
            GUILayout.Space(10);
        }

        /// <summary>按阅读宽度绘制可换行链接并返回点击状态，具体打开或导航由调用方决定。</summary>
        private bool DrawLink(string label, string tooltip, bool highlight = true)
        {
            var height = Mathf.Max(22, _link.CalcHeight(new GUIContent(label), _readingWidth));
            var rect = GUILayoutUtility.GetRect(_readingWidth, height, GUILayout.Width(_readingWidth));
            if (highlight)
            {
                DrawHighlight(rect, label, _link);
            }

            return GUI.Button(rect, new GUIContent(label, tooltip), _link);
        }
    }
}
