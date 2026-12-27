using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;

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
            internal string[] Details;
            internal string[] Sections;
            internal string[] Summaries;
            internal KeyValuePair<string, Vector2>[] CodeScroll;
            internal Vector2 Reader;
            internal Vector2 Nav;
        }

        /// <summary>按过滤键更新页面、类型与成员结果，并修正已被过滤掉的当前选中项。</summary>
        private void UpdateResults()
        {
            // 只在模块、页签或搜索词变化时重建过滤结果，复用已有窗口的结果。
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

        private void BuildDirectory()
        {
            bool searching = !string.IsNullOrWhiteSpace(search);
            var count = tab switch
            {
                GuideTab => _visibleTopics.Length,
                ApiTab => _visibleTypes.Length,
                _ => _visibleAbout.Length
            };
            var memberCount = tab == ApiTab && searching ? _visibleMembers.Values.Sum(items => items.Length) : 0;
            if (searching)
            {
                string label = memberCount > 0 ? $"类型 {count} · 成员 {memberCount}" : $"{count} 项结果";
                var summary = new Label(label);
                summary.AddToClassList("yl-pane-title");
                _directory.Add(summary);
            }
            if (count == 0)
            {
                AddEmpty(_directory);
                return;
            }
            if (searching && tab == GuideTab && count == 1)
            {
                var page = _visibleTopics[0];
                AddPage(_directory, page.Id, page.Title, page.Summary, page.Id == guideId);
                return;
            }
            if (tab == GuideTab)
            {
                foreach (var group in _visibleTopics.GroupBy(page => page.Group))
                {
                    var section = AddGroup("guide:", group.Key, group.Count());
                    foreach (var page in group)
                    {
                        AddPage(section, page.Id, page.Title, page.Summary, page.Id == guideId);
                    }
                }
            }
            else if (tab == ApiTab)
            {
                foreach (var group in _visibleTypes.GroupBy(type => type.Group))
                {
                    var section = AddGroup("api:", group.Key, group.Count());
                    foreach (var type in group)
                    {
                        AddPage(section, type.Id, type.Name, type.Summary, type.Id == apiId);
                        if (!searching || !_visibleMembers.TryGetValue(type.Id, out var members))
                        {
                            continue;
                        }
                        foreach (var member in members)
                        {
                            var row = AddNavItem(section, member.NavigationLabel, member.Signature,
                                () => JumpToMember(type, member));
                            row.AddToClassList("help-member-result");
                        }
                    }
                }
            }
            else
            {
                foreach (var page in _visibleAbout)
                {
                    AddPage(_directory, page.Id, page.Title, page.Summary, page.Id == aboutId);
                }
            }
        }

        private Foldout AddGroup(string prefix, string title, int count)
        {
            // 搜索结果中的折叠不覆盖未搜索时的手动设置。
            string key = prefix + title;
            ICollection<string> collapsed = string.IsNullOrWhiteSpace(search) ? collapsedGroups : _searchCollapsed;
            var group = new Foldout { text = $"{title}  {count}" };
            group.Q<Label>().enableRichText = false;
            group.SetValueWithoutNotify(!collapsed.Contains(key));
            group.RegisterValueChangedCallback(evt =>
            {
                if (evt.target != group)
                {
                    return;
                }
                if (evt.newValue)
                {
                    collapsed.Remove(key);
                }
                else
                {
                    collapsed.Add(key);
                }
            });
            _directory.Add(group);
            return group;
        }

        private void AddPage(VisualElement parent, string id, string title, string summary, bool selected)
        {
            var row = AddNavItem(parent, string.IsNullOrWhiteSpace(title) ? id : title, summary, () =>
            {
                if (!selected)
                {
                    Navigate(tab, id, clearSearch: false);
                    return;
                }
                if (!_isCompact)
                {
                    return;
                }
                // 搜索会自动选中第一项，点开它也要能返回原搜索目录。
                if (!string.IsNullOrWhiteSpace(search))
                {
                    SaveNavigation();
                    _back.SetEnabled(true);
                }
                else
                {
                    CaptureScroll();
                }
                _isDirectoryVisible = false;
                UpdatePanes();
                RestoreAfterLayout();
            });
            row.name = "help-page-" + id;
            if (selected)
            {
                row.AddToClassList("help-current");
                _navTarget = row;
            }
        }

        private Button AddNavItem(VisualElement parent, string title, string summary, Action clicked)
        {
            var row = AddButton(parent, "help-result", "", clicked);
            row.AddToClassList("help-result");
            row.tooltip = string.IsNullOrWhiteSpace(summary) || title == summary ? null : summary;
            AddText(row, title, "help-caption", selectable: false);
            return row;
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

        /// <summary>记录当前位置后切换页签或条目，可按链接语义清除全局搜索并回到正文顶部。</summary>
        private void Navigate(int tab, string id, bool clearSearch) =>
            NavigateTo(tab, id, clearSearch, isDirectoryVisible: false);

        private void SaveNavigation()
        {
            CaptureScroll();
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
                SearchCollapsed = _searchCollapsed.ToArray(),
                Details = _detailExpanded.ToArray(),
                Sections = _apiSections.ToArray(),
                Summaries = _apiSummaryExpanded.ToArray(),
                CodeScroll = _codeScroll.ToArray()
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
            _detailExpanded.Clear();
            _detailExpanded.UnionWith(previous.Details);
            _apiSections.Clear();
            _apiSections.UnionWith(previous.Sections);
            _apiSummaryExpanded.Clear();
            _apiSummaryExpanded.UnionWith(previous.Summaries);
            _codeScroll.Clear();
            foreach (var pair in previous.CodeScroll)
            {
                _codeScroll.Add(pair.Key, pair.Value);
            }
            // 滚动位置随历史一起还原，不再自动滚动到选中项。
            _revealInNav = false;
            _revealMemberKey = null;
            _highlights.Clear();
            RefreshView();
        }

        private void RefreshView()
        {
            UpdateResults();
            UpdatePanes();
            _back.SetEnabled(_history.Count > 0);
            for (int i = 0; i < _tabItems.Length; i++)
            {
                _tabItems[i].EnableInClassList("yl-tab-active", tab == i);
                _tabItems[i].SetEnabled(_module != null);
            }
            _search.SetEnabled(_module != null);
            _search.SetValueWithoutNotify(search);
            _placeholder.text = _searchHints[tab].text;
            _search.tooltip = _searchHints[tab].tooltip;
            YLEditorSearch.Refresh(_search, _placeholder);
            YLEditorFeedback.DismissToast(rootVisualElement);
            _directory.Clear();
            _reader.Clear();
            _navTarget = _memberTarget = null;
            _codeViews.Clear();
            if (_failedRegistration != null)
            {
                AddText(_reader, _loadError, "help-error");
                AddButton(_reader, "help-retry", "重试", () => SelectModule(_failedRegistration.Id));
                RestoreAfterLayout();
                return;
            }
            if (_module != null)
            {
                BuildDirectory();
            }
            BuildReader();
            RestoreAfterLayout();
        }

        private void CaptureScroll()
        {
            if (_view == null || _restore != null)
            {
                return;
            }
            if (_collapsedPane != 0)
            {
                _navScroll = _directory.scrollOffset;
            }
            if (_collapsedPane != 1)
            {
                _readerScroll = _reader.scrollOffset;
                foreach (var pair in _codeViews)
                {
                    // 新建代码块默认停在原点。滚回原点时也要清掉上次偏移，避免带入后续快照。
                    var offset = pair.Value.scrollOffset;
                    if (offset == Vector2.zero)
                    {
                        _codeScroll.Remove(pair.Key);
                    }
                    else
                    {
                        _codeScroll[pair.Key] = offset;
                    }
                }
            }
        }

        private void RestoreAfterLayout()
        {
            // 连续搜索、切页或改变停靠宽度时，仅最新一次布局可以恢复滚动。
            _restore?.Pause();
            // 首次调度仍可能早于新正文布局。等签名完成按宽度换行，再读取滚动范围与成员坐标。
            _restore = _view.schedule.Execute(() => _restore = _view.schedule.Execute(Restore));

            void Restore()
            {
                _restore = null;
                if (_collapsedPane != 0)
                {
                    _directory.scrollOffset = _navScroll;
                    if (_revealInNav && _navTarget != null)
                    {
                        _directory.ScrollTo(_navTarget);
                    }
                    _revealInNav = false;
                }
                if (_collapsedPane != 1)
                {
                    _reader.scrollOffset = _readerScroll;
                    if (_memberTarget != null && _revealMemberKey != null)
                    {
                        var top = _memberTarget.worldBound.yMin - _reader.contentContainer.worldBound.yMin;
                        _reader.scrollOffset = new Vector2(0, Mathf.Max(0, top - 10f));
                        _revealMemberKey = null;
                    }
                    foreach (var pair in _codeViews)
                    {
                        if (_codeScroll.TryGetValue(pair.Key, out var offset))
                        {
                            pair.Value.scrollOffset = offset;
                        }
                    }
                }
            }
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
