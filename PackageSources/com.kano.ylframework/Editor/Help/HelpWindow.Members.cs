using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace YLFramework.Editor.Help
{
    public sealed partial class HelpWindow
    {
        /// <summary>绘制当前类型的局部搜索与分类，将筛选后的同名成员归为重载组。</summary>
        private void DrawMemberBrowser(HelpApiType type)
        {
            DrawText("成员", _sectionTitle);
            var row = GUILayoutUtility.GetRect(_readingWidth, HelpHeaderLayout.ControlHeightPoints,
                GUILayout.Width(_readingWidth));
            var clear = new Rect(row.xMax - HelpHeaderLayout.ClearWidthPoints, row.y,
                HelpHeaderLayout.ClearWidthPoints, row.height);
            row.xMax = clear.xMin - HelpHeaderLayout.GapPoints;
            // Unity 搜索框的背景会向左偏移 1 pt，在滚动区内补偿该偏移。
            row.x += 1f;
            string query = DrawSearch(row, clear, MemberSearchControl, memberSearch, _memberSearchHint);
            if (query != memberSearch)
            {
                // 过滤只改变可见行；已展开的成员详情按稳定键保留，重新可见时继续展开。
                memberSearch = query;
                Repaint();
                GUIUtility.ExitGUI();
            }

            GUILayout.Space(6);
            var groups = _memberGroups.Where(group => type.Entries.Any(entry => entry.Group == group)).ToArray();
            DrawCategoryChips(type, groups);
            if (type.Entries.Length == 0)
            {
                DrawText("没有额外声明的成员；可从类型声明和相关接口了解其契约。", _body);
                return;
            }
            var entries = FilteredMembers(type);
            if (entries.Length == 0)
            {
                DrawText("没有匹配的成员。清空搜索或切换分类可恢复全部成员。", _body, false);
                return;
            }
            foreach (var overloads in entries.GroupBy(entry => entry.Name))
            {
                var items = overloads.ToArray();
                if (items.Length > 1)
                {
                    DrawOverloadGroup(type, overloads.Key, items);
                }
                else
                {
                    DrawMemberRow(type, items[0], 0f);
                }
            }
        }

        /// <summary>当前类型的成员筛选：分类过滤后按加权分数排序；同分保持原顺序，空查询保持原顺序。</summary>
        private HelpApiMember[] FilteredMembers(HelpApiType type)
        {
            var filterKey = type.Id + "\n" + memberSearch + "\n" + apiCategory;
            if (_memberFilterKey == filterKey)
            {
                return _memberFiltered;
            }

            _memberFilterKey = filterKey;
            _memberFiltered = HelpResultFilter.Members(type, apiCategory, memberSearch);
            return _memberFiltered;
        }

        /// <summary>成员分类芯片：只显示实际存在的类别与真实数量。</summary>
        private void DrawCategoryChips(HelpApiType type, string[] groups)
        {
            var labels = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("", "全部  " + type.Entries.Length) };
            foreach (var group in groups)
            {
                labels.Add(new KeyValuePair<string, string>(group, group + "  " + type.Entries.Count(entry => entry.Group == group)));
            }

            const float Gap = 6f;
            var sizes = labels.Select(label => _chip.CalcSize(new GUIContent(label.Value))).ToArray();
            var chipHeight = Mathf.Max(22f, _chip.lineHeight + 6);
            var rows = 1;
            var used = 0f;
            foreach (var size in sizes)
            {
                var chipWidth = size.x + 16;
                if (used > 0 && used + Gap + chipWidth > _readingWidth)
                {
                    rows++;
                    used = 0;
                }
                used += (used > 0 ? Gap : 0) + chipWidth;
            }
            var total = rows * chipHeight + (rows - 1) * Gap;
            var area = GUILayoutUtility.GetRect(_readingWidth, total, GUILayout.Width(_readingWidth));
            var x = area.x;
            var y = area.y;
            used = 0;
            for (var index = 0; index < labels.Count; index++)
            {
                var chipWidth = sizes[index].x + 16;
                if (used > 0 && used + Gap + chipWidth > _readingWidth)
                {
                    y += chipHeight + Gap;
                    x = area.x;
                    used = 0;
                }
                var rect = new Rect(x, y, chipWidth, chipHeight);
                var current = (labels[index].Key ?? "") == (apiCategory ?? "");
                if (current)
                {
                    EditorGUI.DrawRect(rect, _palette.ChipSelectedBg);
                }
                else if (rect.Contains(Event.current.mousePosition))
                {
                    EditorGUI.DrawRect(rect, _palette.ChipHoverBg);
                }
                else
                {
                    EditorGUI.DrawRect(rect, _palette.ChipBg);
                }

                HelpDraw.Outline(rect, _palette.ChipBorder);
                if (GUI.Button(rect, new GUIContent(labels[index].Value, "只显示该分类的成员"), current ? _chipSelected : _chip) && !current)
                {
                    apiCategory = labels[index].Key ?? "";
                    Repaint();
                    GUIUtility.ExitGUI();
                }
                x += chipWidth + Gap;
                used += (used > 0 ? Gap : 0) + chipWidth;
            }
            GUILayout.Space(10);
        }

        /// <summary>成员信息块：圆角弱轮廓 + 左侧强调线；顶部摘要可点击，展开详情仍在同一块内。</summary>
        private void DrawMemberRow(HelpApiType type, HelpApiMember entry, float indent)
        {
            var key = type.Id + "\n" + entry.Signature;
            var expanded = _detailExpanded.Contains(key);
            var blockWidth = Mathf.Max(120f, _readingWidth - indent);
            var style = expanded ? _memberBoxExpanded : _hoverBlockKey == key ? _memberBoxHover : _memberBox;
            var inner = Mathf.Max(60f, blockWidth - style.padding.horizontal);
            var display = HelpMemberPresentation.DisplayName(type, entry);
            var brief = HelpMemberPresentation.DescribeBrief(entry.Member, _shortNamespaces);
            var badges = HelpMemberPresentation.MemberBadges(type, entry, search);
            var nameHeight = Mathf.Max(18f, _memberName.lineHeight);
            var summaryHeight = Mathf.Max(16f, _memberSummary.lineHeight);
            GUILayout.BeginVertical(style, GUILayout.Width(blockWidth));
            var header = GUILayoutUtility.GetRect(inner, nameHeight + summaryHeight + 2, GUILayout.Width(inner));
            if (_revealMemberKey == key && Event.current.type == EventType.Repaint)
            {
                // 从搜索结果跳转：把目标成员滚到阅读区顶部附近，只做一次。
                _readerScroll = new Vector2(_readerScroll.x, Mathf.Max(0f, header.y - 10f));
                _revealMemberKey = null;
                Repaint();
            }
            if (GUI.Button(header, new GUIContent("", entry.Signature), GUIStyle.none))
            {
                // 多个成员详情可同时展开；再次点击同一成员只收起它自己。
                if (expanded)
                {
                    _detailExpanded.Remove(key);
                }
                else
                {
                    _detailExpanded.Add(key);
                }

                Repaint();
                GUIUtility.ExitGUI();
            }
            var badgesWidth = DrawBadges(header, header.y, badges);
            var lineWidth = Mathf.Max(40f, header.width - badgesWidth);
            var nameWidth = Mathf.Min(_memberName.CalcSize(new GUIContent(display)).x, lineWidth);
            GUI.Label(new Rect(header.x, header.y, nameWidth, nameHeight), new GUIContent(display, entry.Signature), _memberName);
            if (!string.IsNullOrEmpty(brief) && lineWidth > nameWidth + 10)
            {
                GUI.Label(new Rect(header.x + nameWidth, header.y, lineWidth - nameWidth, nameHeight),
                    new GUIContent(brief, entry.Signature), _memberBrief);
            }

            var summary = string.IsNullOrWhiteSpace(entry.Help.Summary) ? "未提供摘要说明。" : entry.Help.Summary;
            GUI.Label(new Rect(header.x, header.y + nameHeight, inner, summaryHeight), new GUIContent(summary, summary), _memberSummary);
            if (expanded)
            {
                // 摘要与详情之间：略强于普通边框的低对比分隔线，上下留出间距。
                GUILayout.Space(6);
                var divider = GUILayoutUtility.GetRect(inner, 1, GUILayout.Width(inner));
                EditorGUI.DrawRect(new Rect(divider.x + 2, divider.y, Mathf.Max(0, divider.width - 4), 1), _palette.MemberDivider);
                // 详情区在块内再水平内缩 4px，与外层边框和摘要文字都拉开距离。
                GUILayout.Space(8);
                GUILayout.BeginHorizontal();
                GUILayout.Space(4);
                GUILayout.BeginVertical(_memberDetailBox, GUILayout.Width(inner - 8));
                DrawMemberDetail(type, entry, Mathf.Max(60f, inner - 8 - _memberDetailBox.padding.horizontal));
                GUILayout.EndVertical();
                GUILayout.Space(4);
                GUILayout.EndHorizontal();
            }
            GUILayout.EndVertical();
            if (Event.current.type == EventType.Repaint)
            {
                var block = GUILayoutUtility.GetLastRect();
                var hovered = block.Contains(Event.current.mousePosition);
                if (hovered && _hoverBlockKey != key)
                {
                    _hoverBlockKey = key;
                    Repaint();
                }
                else if (!hovered && _hoverBlockKey == key)
                {
                    _hoverBlockKey = null;
                    Repaint();
                }
            }
            GUILayout.Space(6);
        }

        /// <summary>同名重载归组信息块：显示数量，展开后按块列出具体重载。</summary>
        private void DrawOverloadGroup(HelpApiType type, string name, HelpApiMember[] items)
        {
            var key = type.Id + "\n#" + name;
            var open = _overloadKey == key;
            var style = open ? _memberBoxExpanded : _hoverBlockKey == key ? _memberBoxHover : _memberBox;
            var inner = Mathf.Max(60f, _readingWidth - style.padding.horizontal);
            var display = name == ".ctor" ? type.Name : name;
            GUILayout.BeginVertical(style, GUILayout.Width(_readingWidth));
            var row = GUILayoutUtility.GetRect(inner, Mathf.Max(26f, _detailFoldout.lineHeight + 4), GUILayout.Width(inner));
            var label = new GUIContent(display + "  ·  " + items.Length + " 个重载", "展开选择具体的重载");
            var next = EditorGUI.Foldout(row, open, label, true, _detailFoldout);
            if (next != open)
            {
                _overloadKey = next ? key : null;
                Repaint();
                GUIUtility.ExitGUI();
            }
            GUILayout.EndVertical();
            if (Event.current.type == EventType.Repaint)
            {
                var block = GUILayoutUtility.GetLastRect();
                var hovered = block.Contains(Event.current.mousePosition);
                if (hovered && _hoverBlockKey != key)
                {
                    _hoverBlockKey = key;
                    Repaint();
                }
                else if (!hovered && _hoverBlockKey == key)
                {
                    _hoverBlockKey = null;
                    Repaint();
                }
            }
            GUILayout.Space(6);
            if (!open)
            {
                return;
            }

            foreach (var item in items)
            {
                DrawMemberRow(type, item, 16f);
            }
        }

        /// <summary>展示可复制声明及实际提供的参数、返回值和备注；缺失说明只提示缺失。</summary>
        private void DrawMemberDetail(HelpApiType type, HelpApiMember entry, float inner)
        {
            var help = entry.Help;
            var head = GUILayoutUtility.GetRect(inner, Mathf.Max(20f, _small.lineHeight), GUILayout.Width(inner));
            GUI.Label(new Rect(head.x, head.y, Mathf.Max(0, head.width - 60), head.height), "C# 签名", _small);
            var copyKey = type.Id + "\n" + entry.Signature + ":copy";
            var copied = _copiedKey == copyKey && EditorApplication.timeSinceStartup < _copyUntil;
            if (GUI.Button(new Rect(head.xMax - 52, head.y, 52, Mathf.Max(20f, head.height)), copied ? "已复制" : "复制", _button))
            {
                EditorGUIUtility.systemCopyBuffer = entry.Signature;
                _copiedKey = copyKey;
                _copyUntil = EditorApplication.timeSinceStartup + 1.6;
                ShowNotification(new GUIContent("已复制签名"));
                Repaint();
            }
            // 完整签名放进轻量 code 区域，和下面的 XML 正文样式区分开。
            var codeInner = Mathf.Max(40f, inner - 18);
            var signatureHeight = Mathf.Max(_codeWrap.lineHeight, _codeWrap.CalcHeight(new GUIContent(entry.Signature), codeInner));
            var codeArea = GUILayoutUtility.GetRect(inner, signatureHeight + 18, GUILayout.Width(inner));
            EditorGUI.DrawRect(codeArea, _palette.CodeBg);
            HelpDraw.Outline(codeArea, _palette.CodeBorder);
            DrawCodeText(new Rect(codeArea.x + 9, codeArea.y + 9, codeInner, signatureHeight), entry.Signature);
            GUILayout.Space(4);
            // 摘要行已经在成员块顶部显示同一段 XML summary，这里不再重复渲染。
            var hasContent = false;
            if (help.TypeParameters.Length != 0)
            {
                DrawTextAt("类型参数", _detailHeading, inner, false);
                foreach (var parameter in help.TypeParameters)
                {
                    DrawParameterRow(inner, parameter.Name, "", parameter.Description);
                }

                hasContent = true;
            }
            if (help.Parameters.Length != 0)
            {
                DrawTextAt("参数", _detailHeading, inner, false);
                foreach (var parameter in help.Parameters)
                {
                    DrawParameterRow(inner, parameter.Name, HelpMemberPresentation.ParameterType(entry.Member, parameter.Name, _shortNamespaces), parameter.Description);
                }

                hasContent = true;
            }
            if (!string.IsNullOrWhiteSpace(help.Returns))
            {
                DrawTextAt(entry.Member is PropertyInfo ? "属性值" : "返回值", _detailHeading, inner, false);
                DrawTextAt(help.Returns, _body, inner);
                hasContent = true;
            }
            if (!string.IsNullOrWhiteSpace(help.Remarks))
            {
                DrawTextAt("备注与注意事项", _detailHeading, inner, false);
                DrawTextAt(help.Remarks, _body, inner);
                hasContent = true;
            }
            if (!hasContent)
            {
                DrawTextAt("未提供参数、返回值或备注说明。", _small, inner, false);
            }
        }

        /// <summary>名称 / 类型 / 说明的对齐布局；窄窗口改为上下排列。</summary>
        private void DrawParameterRow(float width, string name, string type, string description)
        {
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(description))
            {
                return;
            }

            const float Gap = 10f;
            bool hasType = !string.IsNullOrWhiteSpace(type);
            if (width < 340f)
            {
                if (hasType)
                {
                    var label = name + "  " + type;
                    DrawCodeText(GetTextRect(label, _codeWrap, width), label);
                }
                else
                {
                    DrawTextAt(name, _codeWrap, width);
                }
                if (!string.IsNullOrWhiteSpace(description))
                {
                    DrawTextAt(description, _body, Mathf.Max(40, width - 14));
                }

                GUILayout.Space(3);
                return;
            }
            var nameWidth = Mathf.Clamp(width * 0.22f, 60f, 150f);
            var typeWidth = hasType ? Mathf.Clamp(width * 0.30f, 80f, 220f) : 0f;
            var descriptionOffset = nameWidth + Gap + (hasType ? typeWidth + Gap : 0f);
            var descriptionWidth = Mathf.Max(40f, width - descriptionOffset);
            var nameHeight = Mathf.Max(_codeWrap.lineHeight, _codeWrap.CalcHeight(new GUIContent(name ?? ""), nameWidth));
            var typeHeight = hasType ? Mathf.Max(_codeWrap.lineHeight, _codeWrap.CalcHeight(new GUIContent(type), typeWidth)) : 0f;
            var descriptionHeight = Mathf.Max(_body.lineHeight, _body.CalcHeight(new GUIContent(description ?? ""), descriptionWidth));
            var height = Mathf.Max(nameHeight, Mathf.Max(typeHeight, descriptionHeight));
            var row = GUILayoutUtility.GetRect(width, height, GUILayout.Width(width));
            if (!string.IsNullOrWhiteSpace(name))
            {
                DrawSelectable(new Rect(row.x, row.y, nameWidth, height), name, _codeWrap);
            }

            if (hasType)
            {
                DrawCodeText(new Rect(row.x + nameWidth + Gap, row.y, typeWidth, height), type);
            }

            if (!string.IsNullOrWhiteSpace(description))
            {
                DrawSelectable(new Rect(row.x + descriptionOffset, row.y, descriptionWidth, height), description, _body);
            }

            GUILayout.Space(2);
        }

        /// <summary>从成员标题行右侧排布标签并返回占用宽度，供名称区域避让。</summary>
        private float DrawBadges(Rect row, float y, string[] badges)
        {
            if (badges.Length == 0)
            {
                return 0;
            }

            var height = Mathf.Max(16f, _badge.lineHeight + 3);
            var total = 0f;
            var x = row.xMax;
            foreach (var badge in badges)
            {
                var width = _badge.CalcSize(new GUIContent(badge)).x + 12;
                x -= width;
                var rect = new Rect(x, y, width, height);
                EditorGUI.DrawRect(rect, _palette.BadgeBg);
                GUI.Label(rect, new GUIContent(badge, badge), _badge);
                x -= 5;
                total += width + 5;
            }
            return total;
        }
    }
}
