using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YLFramework.Editor.Help
{
    public sealed partial class HelpWindow
    {
        /// <summary>返回导航使用的位置快照，包括目录、正文和成员筛选的当前位置。</summary>
        private struct Navigation
        {
            internal int Tab;
            internal string Guide;
            internal string Api;
            internal string About;
            internal string Search;
            internal string MemberSearch;
            internal string ApiCategory;
            internal string ApiStateId;
            internal string OverloadKey;
            internal bool IsDirectoryVisible;
            internal string[] Collapsed;
            internal string[] SearchCollapsed;
            internal Vector2 Reader;
            internal Vector2 Nav;
        }

        /// <summary>绘制模块选择、返回和全局搜索入口；条件变化时终止旧布局事件以待重绘。</summary>
        private void DrawHeader(HelpHeaderLayout layout)
        {
            EditorGUI.DrawRect(new Rect(0, 0, position.width, layout.BodyY), _palette.HeaderBg);
            HelpDraw.Rule(new Rect(0, layout.BodyY - 1, position.width, 1), _palette.HeaderRule);
            using (new EditorGUI.DisabledScope(_history.Count == 0))
            {
                if (GUI.Button(layout.Back, new GUIContent("返回", "返回上一阅读位置（Alt+左箭头）"), _button))
                {
                    GoBack();
                }
            }

            using (new EditorGUI.DisabledScope(_registrations.Length == 0))
            {
                var selected = Array.FindIndex(_registrations, module => module.Id == (_failedRegistration?.Id ?? moduleId));
                var next = EditorGUI.Popup(layout.Module, selected,
                    _registrations.Select(module => module.DisplayName).ToArray(), _popup);
                if (next >= 0 && next != selected)
                {
                    SelectModule(_registrations[next].Id);
                    GUIUtility.ExitGUI();
                }
            }

            if (layout.IsCompact &&
                GUI.Button(layout.PaneToggle, _isDirectoryVisible ? _showReader : _showDirectory, _button))
            {
                SetDirectoryVisible(!_isDirectoryVisible);
            }

            DrawTabs(layout);
            string query = DrawSearch(layout.Search, layout.Clear, SearchControl, search, _searchHints[tab]);
            if (query != search)
            {
                search = query;
                _searchCollapsed.Clear();
                _navScroll = _readerScroll = Vector2.zero;
                _filterKey = null;
                _revealInNav = true;
                if (layout.IsCompact && !string.IsNullOrWhiteSpace(query))
                {
                    _isDirectoryVisible = true;
                }

                _highlights.Clear();
                // 搜索框保持焦点，下一次布局再绘制更新后的结果。
                Repaint();
                GUIUtility.ExitGUI();
            }
        }

        private string DrawSearch(Rect field, Rect clear, string controlName, string value, GUIContent hint)
        {
            GUI.SetNextControlName(controlName);
            string query = GUI.TextField(field, value, _searchField);
            if (Event.current.type == EventType.Repaint)
            {
                if (string.IsNullOrEmpty(value) && GUI.GetNameOfFocusedControl() != controlName)
                {
                    GUI.Label(field, hint, _searchPlaceholder);
                }
                else
                {
                    GUI.Label(field, new GUIContent("", hint.tooltip), GUIStyle.none);
                }
            }

            using var disabled = new EditorGUI.DisabledScope(string.IsNullOrEmpty(value));
            if (GUI.Button(clear, _clearSearch, _button))
            {
                EditorGUI.FocusTextInControl(controlName);
                return "";
            }

            return query;
        }

        /// <summary>绘制指南、API 与关于页签，通过统一导航记录切换前的位置。</summary>
        private void DrawTabs(HelpHeaderLayout layout)
        {
            EditorGUI.DrawRect(layout.Tabs, _palette.TabBarBg);
            for (var index = 1; index < _tabs.Length; index++)
            {
                var edge = layout.Tab(index);
                EditorGUI.DrawRect(new Rect(edge.x, edge.y + 7, 1, edge.height - 14), _palette.HeaderRule);
            }
            for (var index = 0; index < _tabs.Length; index++)
            {
                var rect = layout.Tab(index);
                var current = index == tab;
                var inner = new Rect(rect.x + 1, rect.y + 1, rect.width - 2, rect.height - 2);
                if (current)
                {
                    EditorGUI.DrawRect(inner, _palette.TabSelectedBg);
                    EditorGUI.DrawRect(new Rect(inner.x, inner.yMax - 2, inner.width, 2), _palette.TabAccent);
                }
                else if (rect.Contains(Event.current.mousePosition))
                {
                    EditorGUI.DrawRect(inner, _palette.TabHoverBg);
                }

                if (GUI.Button(rect, _tabs[index], current ? _tabCurrent : _tabButton) && !current)
                {
                    var selectedId = index switch
                    {
                        GuideTab => guideId,
                        ApiTab => apiId,
                        _ => aboutId
                    };
                    NavigateTo(index, selectedId, clearSearch: false, isDirectoryVisible: _isDirectoryVisible);
                }
            }
        }

        /// <summary>按过滤键更新页面、类型与成员结果，并修正已被过滤掉的当前选中项。</summary>
        private void UpdateResults()
        {
            // 只在模块、页签或搜索词变化时重建过滤结果，避免每次 OnGUI 都扫描全部条目。
            var key = moduleId + "\n" + tab + "\n" + search;
            if (_filterKey == key)
            {
                return;
            }

            _filterKey = key;
            _highlights.Clear();
            _highlights.SetQuery(search);
            var terms = HelpSearch.Tokenize(search);
            var guides = _module?.Guides ?? Array.Empty<HelpPage>();
            var about = _module?.About ?? Array.Empty<HelpPage>();
            if (terms.Length == 0)
            {
                _visibleTopics = guides.ToArray();
                _visibleTypes = _index.ToArray();
                _visibleAbout = about.ToArray();
                _visibleMembers.Clear();
            }
            else
            {
                _visibleTopics = HelpResultFilter.Rank(guides, terms, (page, fields) => page.AppendSearchFields(fields));
                _visibleTypes = HelpResultFilter.Rank(_index, terms,
                    (type, fields) => type.AppendSearchFields(fields, includeMembers: true));
                _visibleAbout = HelpResultFilter.Rank(about, terms, (page, fields) => page.AppendSearchFields(fields));
                HelpResultFilter.MatchMembers(_visibleTypes, terms, _visibleMembers);
            }
            if (tab == GuideTab && !_visibleTopics.Any(topic => topic.Id == guideId))
            {
                guideId = _visibleTopics.FirstOrDefault()?.Id ?? "";
                _revealInNav = true;
            }
            if (tab == ApiTab && !_visibleTypes.Any(type => type.Id == apiId))
            {
                apiId = _visibleTypes.FirstOrDefault()?.Id ?? "";
                _revealInNav = true;
            }
            if (tab == AboutTab && !_visibleAbout.Any(page => page.Id == aboutId))
            {
                aboutId = _visibleAbout.FirstOrDefault()?.Id ?? "";
                _revealInNav = true;
            }
            if (_revealInNav)
            {
                RevealSelectedGroup();
            }
        }

        /// <summary>按当前页签分组展示过滤结果，搜索 API 时追加可跳转的成员行。</summary>
        private void DrawNavigation(Rect rect)
        {
            if (rect.width < 24 || rect.height < 24)
            {
                return;
            }

            _navViewportHeight = Mathf.Max(1, rect.height - 10);
            EditorGUI.DrawRect(rect, _palette.NavBg);
            GUILayout.BeginArea(new Rect(rect.x + 4, rect.y + 5, rect.width - 8, rect.height - 10));
            _navScroll = EditorGUILayout.BeginScrollView(_navScroll,
                alwaysShowHorizontal: false, alwaysShowVertical: false,
                horizontalScrollbar: GUIStyle.none, verticalScrollbar: GUI.skin.verticalScrollbar,
                background: GUIStyle.none);
            var count = tab switch
            {
                GuideTab => _visibleTopics.Length,
                ApiTab => _visibleTypes.Length,
                _ => _visibleAbout.Length
            };
            var searching = !string.IsNullOrWhiteSpace(search);
            var memberCount = 0;
            if (searching && tab == ApiTab)
            {
                foreach (var pair in _visibleMembers)
                {
                    memberCount += pair.Value.Length;
                }
            }

            GUILayout.Label(!searching ? $"{count} 项" :
                memberCount > 0 ? $"类型 {count} · 成员 {memberCount}" : $"{count} 项结果", _small);
            GUILayout.Space(2);
            HelpDraw.Rule(GUILayoutUtility.GetRect(0, 1, GUILayout.ExpandWidth(true)), _palette.NavRule);
            GUILayout.Space(5);
            if (tab == GuideTab)
            {
                foreach (var group in _visibleTopics.Select(topic => topic.Group).Distinct())
                {
                    var topics = _visibleTopics.Where(topic => topic.Group == group).ToArray();
                    if (topics.Length == 0 || !DrawGroup("guide:" + group, group, topics.Length, _navGroup))
                    {
                        continue;
                    }

                    var stripe = 0;
                    foreach (var topic in topics)
                    {
                        DrawNavItem(topic.Id, topic.Title, topic.Summary, guideId, stripe++);
                    }
                }
            }
            else if (tab == ApiTab)
            {
                foreach (var group in _visibleTypes.Select(type => type.Group).Distinct())
                {
                    var types = _visibleTypes.Where(type => type.Group == group).ToArray();
                    if (!DrawGroup("api:" + group, group, types.Length, _navGroup))
                    {
                        continue;
                    }

                    var stripe = 0;
                    foreach (var type in types)
                    {
                        DrawNavItem(type.Id, type.Name, type.Summary, apiId, stripe++);
                        if (!searching || !_visibleMembers.TryGetValue(type.Id, out var members))
                        {
                            continue;
                        }

                        foreach (var member in members)
                        {
                            var memberType = type;
                            var memberEntry = member;
                            DrawNavItem(type.Id + "::" + member.Signature, member.NavigationLabel, member.Signature, "", stripe++,
                                14f, () => JumpToMember(memberType, memberEntry));
                        }
                    }
                }
            }
            else
            {
                var stripe = 0;
                foreach (var page in _visibleAbout)
                {
                    DrawNavItem(page.Id, page.Title, page.Summary, aboutId, stripe++);
                }
            }
            if (count == 0)
            {
                GUILayout.Label("没有匹配内容。可减少关键词或清空搜索。", _body);
            }

            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        /// <summary>绘制目录或 API 分组标题，维护当前搜索上下文下的折叠状态并返回是否展开。</summary>
        private bool DrawGroup(string key, string title, int count, GUIStyle style)
        {
            // 搜索期间使用独立的折叠集合：搜索结果中的展开/折叠不会覆盖用户手动设置的组状态。
            var searching = !string.IsNullOrWhiteSpace(search);
            var open = searching ? !_searchCollapsed.Contains(key) : !collapsedGroups.Contains(key);
            GUILayout.Space(style == _apiGroup ? 14 : 6);
            var rect = GUILayoutUtility.GetRect(0, Mathf.Max(28, style.lineHeight + 6), GUILayout.ExpandWidth(true));
            if (style == _navGroup)
            {
                EditorGUI.DrawRect(rect, _palette.NavGroupBg);
            }

            var label = new GUIContent(title + "  " + count, title);
            if (style == _apiGroup)
            {
                DrawHighlight(EditorGUI.IndentedRect(rect), label.text, style);
            }

            var next = EditorGUI.Foldout(rect, open, label, true, style);
            if (style == _navGroup)
            {
                HelpDraw.Rule(new Rect(rect.x, rect.yMax - 1, rect.width, 1), _palette.NavGroupRule);
            }
            else
            {
                HelpDraw.Rule(new Rect(rect.x, rect.yMax - 1, rect.width, 1), _palette.Separator);
            }

            if (next != open)
            {
                if (searching)
                {
                    if (next)
                    {
                        _searchCollapsed.Remove(key);
                    }
                    else
                    {
                        _searchCollapsed.Add(key);
                    }
                }
                else
                {
                    if (next)
                    {
                        collapsedGroups.Remove(key);
                    }
                    else
                    {
                        collapsedGroups.Add(key);
                    }
                }
                Repaint();
                GUIUtility.ExitGUI();
            }
            return open;
        }

        /// <summary>绘制可点击目录行，处理选中定位；自定义点击用于成员跳转，否则导航到页面或类型。</summary>
        private void DrawNavItem(string id, string title, string summary, string selected, int stripe,
            float indent = 0f, Action click = null)
        {
            var rect = GUILayoutUtility.GetRect(0, 29, GUILayout.ExpandWidth(true));
            var current = id == selected;
            _palette.DrawStripe(rect, stripe);
            if (current)
            {
                EditorGUI.DrawRect(rect, _palette.NavSelected);
            }
            else if (rect.Contains(Event.current.mousePosition))
            {
                EditorGUI.DrawRect(rect, _palette.NavHover);
            }

            if (current)
            {
                EditorGUI.DrawRect(new Rect(rect.x, rect.y + 3, 3, rect.height - 6), _palette.NavSelectedAccent);
            }
            // 导航后把选中项滚入可视区域，只做一次；之后的滚动完全交给用户。
            if (current && _revealInNav && Event.current.type == EventType.Repaint)
            {
                if (rect.y < _navScroll.y)
                {
                    _navScroll.y = rect.y;
                }
                else if (rect.yMax > _navScroll.y + _navViewportHeight)
                {
                    _navScroll.y = rect.yMax - _navViewportHeight;
                }

                _revealInNav = false;
                Repaint();
            }
            var tooltip = string.IsNullOrWhiteSpace(summary) ? title : title + "\n" + summary;
            if (GUI.Button(rect, new GUIContent("", tooltip), GUIStyle.none))
            {
                if (click != null)
                {
                    click();
                }
                else if (!current)
                {
                    Navigate(tab, id, clearSearch: false);
                }
                else if (position.width < HelpHeaderLayout.CompactWidthPoints)
                {
                    // 搜索可能已选中首条结果，打开正文时仍要保存搜索目录的位置。
                    if (!string.IsNullOrWhiteSpace(search))
                    {
                        SaveNavigation();
                    }

                    SetDirectoryVisible(false);
                }
            }

            var textRect = new Rect(rect.x + indent, rect.y, Mathf.Max(0, rect.width - indent), rect.height);
            var style = current ? _selectedNav : _nav;
            DrawHighlight(textRect, title, style);
            GUI.Label(textRect, new GUIContent(title, tooltip), style);
        }

        /// <summary>从搜索结果跳到具体成员：切换类型、展开该成员并滚动到它的信息块。</summary>
        private void JumpToMember(HelpApiType type, HelpApiMember member)
        {
            SaveNavigation();
            _isDirectoryVisible = false;
            tab = ApiTab;
            apiId = type.Id;
            _apiStateId = type.Id;
            memberSearch = "";
            apiCategory = "";
            // 导航先按名称打开重载组，再按完整签名定位其中一项。实际滚动要等到成员行取得布局坐标。
            _overloadKey = type.Id + "\n#" + member.Name;
            var key = type.Id + "\n" + member.Signature;
            _detailExpanded.Add(key);
            _revealMemberKey = key;
            _readerScroll = Vector2.zero;
            _filterKey = null;
            _revealInNav = true;
            _highlights.Clear();
            RefreshView();
        }

        /// <summary>以 hotControl 持有一次分隔条拖动，在正文宽度约束内更新侧栏宽度。</summary>
        private void DrawSplitter(Rect rect, float windowWidth)
        {
            var hovered = rect.Contains(Event.current.mousePosition);
            EditorGUI.DrawRect(new Rect(rect.x + 2, rect.y, 1, rect.height), hovered ? _palette.TabAccent : _palette.Separator);
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.ResizeHorizontal);
            var id = GUIUtility.GetControlID("ProjectHelpSplitter".GetHashCode(), FocusType.Passive);
            var evt = Event.current;
            if (evt.type == EventType.MouseDown && evt.button == 0 && rect.Contains(evt.mousePosition))
            {
                _splitterHotControl = GUIUtility.hotControl = id;
                _splitterGrabOffsetPoints = evt.mousePosition.x - rect.x;
                evt.Use();
            }
            else if (_splitterHotControl == id && GUIUtility.hotControl == id && evt.type == EventType.MouseDrag)
            {
                sidebarWidth = ClampSidebar(evt.mousePosition.x - _splitterGrabOffsetPoints, windowWidth);
                evt.Use();
                Repaint();
                GUIUtility.ExitGUI();
            }
            else if (_splitterHotControl == id && (evt.type == EventType.MouseUp || evt.type == EventType.Ignore))
            {
                ReleaseSplitter();
                evt.Use();
            }
        }

        private void ReleaseSplitter()
        {
            if (_splitterHotControl != 0 && GUIUtility.hotControl == _splitterHotControl)
            {
                GUIUtility.hotControl = 0;
            }

            _splitterHotControl = 0;
        }

        /// <summary>记录当前位置后切换页签或条目，可按链接语义清除全局搜索并回到正文顶部。</summary>
        private void Navigate(int tab, string id, bool clearSearch) =>
            NavigateTo(tab, id, clearSearch, isDirectoryVisible: false);

        private void SaveNavigation()
        {
            _history.Push(new Navigation
            {
                Tab = this.tab,
                Guide = guideId,
                Api = apiId,
                About = aboutId,
                Search = search,
                MemberSearch = memberSearch,
                ApiCategory = apiCategory,
                ApiStateId = _apiStateId,
                OverloadKey = _overloadKey,
                IsDirectoryVisible = _isDirectoryVisible,
                Nav = _navScroll,
                Reader = _readerScroll,
                Collapsed = collapsedGroups.ToArray(),
                SearchCollapsed = _searchCollapsed.ToArray()
            });
        }

        private void NavigateTo(int tab, string id, bool clearSearch, bool isDirectoryVisible)
        {
            SaveNavigation();
            _isDirectoryVisible = isDirectoryVisible;
            if (this.tab != tab)
            {
                _navScroll = Vector2.zero;
            }

            this.tab = tab;
            if (tab == GuideTab)
            {
                guideId = id;
            }
            else if (tab == ApiTab)
            {
                apiId = id;
            }
            else
            {
                aboutId = id;
            }

            if (clearSearch)
            {
                search = "";
                _searchCollapsed.Clear();
            }
            _readerScroll = Vector2.zero;
            _filterKey = null;
            _revealInNav = true;
            _revealMemberKey = null;
            _highlights.Clear();
            RefreshView();
        }

        /// <summary>恢复最近的导航位置快照；调用方须先确认历史栈非空。</summary>
        private void GoBack()
        {
            var previous = _history.Pop();
            tab = previous.Tab;
            guideId = previous.Guide;
            apiId = previous.Api;
            aboutId = previous.About;
            search = previous.Search;
            memberSearch = previous.MemberSearch;
            apiCategory = previous.ApiCategory;
            _apiStateId = previous.ApiStateId;
            _overloadKey = previous.OverloadKey;
            _isDirectoryVisible = previous.IsDirectoryVisible;
            _navScroll = previous.Nav;
            _readerScroll = previous.Reader;
            _filterKey = null;
            collapsedGroups = previous.Collapsed.ToList();
            _searchCollapsed.Clear();
            _searchCollapsed.UnionWith(previous.SearchCollapsed);
            // 滚动位置随历史一起还原，不再自动滚动到选中项。
            _revealInNav = false;
            _revealMemberKey = null;
            _highlights.Clear();
            RefreshView();
        }

        private void SetDirectoryVisible(bool visible)
        {
            _isDirectoryVisible = visible;
            RefreshView();
        }

        private void RefreshView()
        {
            GUI.FocusControl(null);
            Repaint();
            GUIUtility.ExitGUI();
        }

        /// <summary>在当前普通或搜索折叠集合中展开选中条目所在的目录组。</summary>
        private void RevealSelectedGroup()
        {
            var group = tab switch
            {
                GuideTab => _visibleTopics.FirstOrDefault(topic => topic.Id == guideId)?.Group,
                ApiTab => _visibleTypes.FirstOrDefault(type => type.Id == apiId)?.Group,
                _ => null
            };
            if (group == null)
            {
                return;
            }

            var key = (tab == GuideTab ? "guide:" : "api:") + group;
            if (string.IsNullOrWhiteSpace(search))
            {
                collapsedGroups.Remove(key);
            }
            else
            {
                _searchCollapsed.Remove(key);
            }
        }
    }
}
