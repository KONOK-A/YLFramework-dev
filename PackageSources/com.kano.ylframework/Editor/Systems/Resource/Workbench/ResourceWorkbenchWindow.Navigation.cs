using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace YLFramework.Editor.Resource
{
    public sealed partial class ResourceWorkbenchWindow
    {
        private void BindSearch()
        {
            _searchParking = _shell.Q("workbench-search-parking");
            _searchParking.style.display = DisplayStyle.None;
            _searchWrapper = _searchParking.Q("workbench-search-wrapper");
            _searchWrapper.tooltip = "按资源地址、路径、标签或 GUID 搜索";
            _searchPlaceholder = _searchWrapper.Q<Label>("workbench-search-placeholder");
            _searchPlaceholder.pickingMode = PickingMode.Ignore;
            _search = _searchWrapper.Q<ToolbarSearchField>("workbench-search");
            _search.RegisterCallback<FocusInEvent>(_ => SetSearchFocus(true));
            _search.RegisterCallback<FocusOutEvent>(evt => SetSearchFocus(IsSearchElement(evt.relatedTarget as VisualElement)));
            _search.RegisterValueChangedCallback(evt =>
            {
                if (_authoringSession != null)
                {
                    _authoringSession.Search = evt.newValue;
                }
                UpdateSearchPlaceholder();
                _filterUpdate?.Pause();
                _filterUpdate = _search.schedule.Execute(() => _authoring?.SetFilter(_search.value)).StartingIn(100);
            });
            UpdateSearchPlaceholder();
        }

        private void UpdateSearchPlaceholder()
        {
            var focused = _search.focusController?.focusedElement as VisualElement;
            SetSearchFocus(IsSearchElement(focused));
        }

        private bool IsSearchElement(VisualElement element) =>
            element != null && (element == _search || _search.Contains(element));

        private void SetSearchFocus(bool isFocused)
        {
            _searchWrapper.EnableInClassList("yl-search-wrapper--focused", isFocused);
            _searchPlaceholder.style.display = !isFocused && string.IsNullOrEmpty(_search.value)
                ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void OnShellResize(GeometryChangedEvent evt)
        {
            _shell.EnableInClassList("yl-layout-compact", evt.newRect.width < MinimumLayoutWidth);
            _topbar.EnableInClassList("yl-topbar-compact", evt.newRect.width < CompactTopbarWidth);
            _topbar.EnableInClassList("yl-topbar-minimum", evt.newRect.width < MinimumLayoutWidth);
            _problems.style.maxHeight = Mathf.Min(200f, evt.newRect.height * 0.35f);
            UpdatePlatformLabel();
        }

        private void CreateTabs(VisualElement parent)
        {
            _tabHeaders.Clear();
#if UNITY_6000_0_OR_NEWER
            _tabs = new TabView { name = "workbench-pages" };
            _tabs.AddToClassList("yl-native-tabs");
            VisualElement strip = _tabs;
#else
            var strip = new VisualElement();
            strip.AddToClassList("yl-tab-strip");
#endif
            for (var i = 0; i < _pageNames.Length; i++)
            {
                var page = (Page)i;
#if UNITY_6000_0_OR_NEWER
                var tab = new Tab(_pageNames[i]) { name = TabName(page) };
                _tabs.Add(tab);
                var header = tab.tabHeader;
                // Unity 6 在 PointerDown 上选中原生 Tab，先挡住它未过滤的非主键。
                header.RegisterCallback<PointerDownEvent>(evt =>
                {
                    if (evt.button != 0)
                    {
                        evt.StopImmediatePropagation();
                    }
                }, TrickleDown.TrickleDown);
#else
                // Unity 2022 给 Button 添加子节点会移除原生文字测量，底线与按钮使用同一容器。
                var item = new VisualElement { pickingMode = PickingMode.Ignore };
                item.AddToClassList("yl-tab-item");
                var header = new Button(() => Navigate(page)) { name = TabName(page), text = _pageNames[i] };
                var underline = new VisualElement { pickingMode = PickingMode.Ignore };
                underline.AddToClassList("yl-tab-underline");
                item.Add(header);
                item.Add(underline);
                strip.Add(item);
#endif
                BindTabHeader(header, page);
                _tabHeaders.Add(header);
            }

            CreateTabScroll(parent, strip);
            SetTabStop(_page);
#if UNITY_6000_0_OR_NEWER
            _tabs.selectedTabIndex = (int)_page;
            _tabs.activeTabChanged += (_, next) =>
            {
                if (next != null)
                {
                    Navigate((Page)_tabs.selectedTabIndex);
                }
            };
#endif
        }

        private void CreateTabScroll(VisualElement parent, VisualElement strip)
        {
            // TabView 按页签宽度展开，按钮、滚轮和键盘共用外侧的水平视口。
            var scroll = new ScrollView(ScrollViewMode.Horizontal)
            {
                name = "workbench-tab-scroll",
                horizontalScrollerVisibility = ScrollerVisibility.Hidden,
                verticalScrollerVisibility = ScrollerVisibility.Hidden
            };
            _tabScroll = scroll;
            scroll.AddToClassList("yl-tab-scroll");
            scroll.Add(strip);
            parent.Add(scroll);
            var previous = AddScrollButton("workbench-tabs-previous", "‹", "向左滚动页签", -TabScrollStep);
            var next = AddScrollButton("workbench-tabs-next", "›", "向右滚动页签", TabScrollStep);
            parent.RegisterCallback<GeometryChangedEvent>(UpdateOverflow);
            strip.RegisterCallback<GeometryChangedEvent>(UpdateOverflow);
            scroll.contentViewport.RegisterCallback<GeometryChangedEvent>(_ => RevealCurrentTab());

            Button AddScrollButton(string name, string label, string tooltip, float delta)
            {
                var button = new Button(() => scroll.scrollOffset += new Vector2(delta, 0f))
                {
                    name = name,
                    text = label,
                    tooltip = tooltip,
                    focusable = false
                };
                button.AddToClassList("yl-tab-scroll-button");
                button.style.display = DisplayStyle.None;
                parent.Add(button);
                return button;
            }

            void UpdateOverflow(GeometryChangedEvent evt)
            {
                // 比较整栏的可用宽度，避免按钮自身占位导致放宽窗口后仍显示。
                var display = strip.layout.width > parent.contentRect.width ? DisplayStyle.Flex : DisplayStyle.None;
                previous.style.display = display;
                next.style.display = display;
                RevealCurrentTab();
            }
        }

        private void RevealCurrentTab()
        {
            var focused = _tabScroll.focusController?.focusedElement as VisualElement;
            RevealTab(focused != null && _tabHeaders.Contains(focused) ? focused : _tabHeaders[(int)_page]);
        }

        private void RevealTab(VisualElement header)
        {
            if (_tabScroll.panel != null && _tabScroll.contentViewport.layout.width > 0)
            {
                _tabScroll.ScrollTo(header);
            }
        }

        private void BindTabHeader(VisualElement header, Page page)
        {
            header.AddToClassList("yl-tab-key-target");
            header.focusable = true;
            ResourceWorkbenchInteraction.BindPress(header);
            header.RegisterCallback<FocusInEvent>(_ =>
            {
                SetTabStop(page);
                RevealTab(header);
            });
            header.RegisterCallback<FocusOutEvent>(evt =>
            {
                if (evt.relatedTarget is not VisualElement next || !_tabHeaders.Contains(next))
                {
                    SetTabStop(_page);
                }
            });
            header.RegisterCallback<KeyDownEvent, Page>(OnTabKeyDown, page, TrickleDown.TrickleDown);
            header.RegisterCallback<NavigationSubmitEvent>(evt =>
            {
                if (!evt.altKey && !evt.ctrlKey && !evt.commandKey && !evt.shiftKey)
                {
                    Navigate(page);
                }
                evt.StopImmediatePropagation();
            }, TrickleDown.TrickleDown);
        }

        private void SetTabStop(Page page)
        {
            for (int i = 0; i < _tabHeaders.Count; i++)
            {
                _tabHeaders[i].tabIndex = i == (int)page ? 0 : -1;
            }
        }

        private void OnTabKeyDown(KeyDownEvent evt, Page page)
        {
            if (evt.altKey || evt.ctrlKey || evt.commandKey || evt.shiftKey)
            {
                return;
            }

            // 方向键只移动键盘焦点。用户确认后才切换实际页面，避免浏览页签时反复重建内容。
            switch (evt.keyCode)
            {
                case KeyCode.LeftArrow:
                    _tabHeaders[((int)page + _tabHeaders.Count - 1) % _tabHeaders.Count].Focus();
                    break;
                case KeyCode.RightArrow:
                    _tabHeaders[((int)page + 1) % _tabHeaders.Count].Focus();
                    break;
                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                case KeyCode.Space:
                    Navigate(page);
                    break;
                default:
                    return;
            }

            // Editor 会从原始按键另发导航或提交事件，消费 IMGUI 事件防止重复处理。
            evt.imguiEvent?.Use();
            evt.StopImmediatePropagation();
        }

        private static string TabName(Page page) => "workbench-tab-" + page.ToString().ToLowerInvariant();

        private string ReadProfileName()
        {
            return ResourceActiveProfiles.Read(settings).ActiveName;
        }

        private static string BuildTargetName(BuildTarget target) => target switch
        {
            BuildTarget.StandaloneWindows64 => "Windows x64",
            BuildTarget.StandaloneWindows => "Windows",
            BuildTarget.StandaloneOSX => "macOS",
            BuildTarget.StandaloneLinux64 => "Linux x64",
            BuildTarget.Android => "Android",
            BuildTarget.iOS => "iOS",
            BuildTarget.WebGL => "WebGL",
            _ => target.ToString()
        };

        private void UpdateTopbarContext()
        {
            var snapshot = ResourceActiveProfiles.Read(settings);
            var profile = snapshot.ActiveName;
            UpdatePlatformLabel();
            _profileButton.text = string.IsNullOrEmpty(profile) ? "未选 Profile" : $"Profile · {profile}";
            var settingsPath = settings ? AssetDatabase.GetAssetPath(settings) : "";
            var help = snapshot.ReadOnlyReason ??
                "预览和构建使用此 Profile 的路径变量。切换可撤销，保存后才会写入项目。";
            _profileButton.tooltip = string.IsNullOrEmpty(settingsPath) ? help : settingsPath + "\n" + help;
            _profileButton.EnableInClassList("yl-profile-readonly", snapshot.ReadOnlyReason != null);
        }

        private void UpdatePlatformLabel()
        {
            var target = EditorUserBuildSettings.activeBuildTarget;
            var platform = BuildTargetName(target);
            var compactPlatform = target switch
            {
                BuildTarget.StandaloneWindows64 => "Win64",
                BuildTarget.StandaloneWindows => "Win32",
                BuildTarget.StandaloneLinux64 => "Linux",
                _ => platform
            };
            var caption = _topbar.ClassListContains("yl-topbar-minimum") ? compactPlatform : platform;
            _context.text = caption;
            _context.tooltip = caption != platform ? platform : null;
        }

        private void OpenProfileMenu()
        {
            if (_isModalActive)
            {
                return;
            }

            var owner = settings;
            var snapshot = ResourceActiveProfiles.Read(owner, checkFile: true);
            var menu = new ResourceWorkbenchMenu();
            if (snapshot.ReadOnlyReason != null)
            {
                menu.Add(snapshot.ReadOnlyReason, null, disabledReason: snapshot.ReadOnlyReason);
                if (snapshot.Profiles.Count != 0)
                {
                    menu.AddSeparator();
                }
            }
            foreach (var profile in snapshot.Profiles)
            {
                menu.Add(profile.Name, () =>
                {
                    if (_isModalActive || !owner || settings != owner)
                    {
                        return;
                    }
                    if (ResourceActiveProfiles.TrySwitch(owner, snapshot.ActiveId, profile.Id, out var message))
                    {
                        UpdateTopbarContext();
                        QueueRefresh();
                    }
                    if (!string.IsNullOrEmpty(message))
                    {
                        Feedback(message, HelpBoxMessageType.Warning);
                    }
                }, disabledReason: snapshot.ReadOnlyReason, isChecked: profile.Id == snapshot.ActiveId);
            }
            menu.Open(_profileButton);
        }

        private void LocateGroup(AddressableAssetGroup group)
        {
            if (_isModalActive)
            {
                return;
            }
            _pendingGroup = group;
            _pendingGroupGuid = _pendingAssetGuid = null;
            Navigate(Page.Authoring);
            FocusPending();
        }

        private void GuideDefaultGroup()
        {
            var (group, isFallback) = ResourceGroupLifecycleEdits.GetDefault(settings);
            if (group)
            {
                LocateGroup(group);
                _authoring?.FocusLocatedSelection("group-policy-set-default");
            }
            else
            {
                Navigate(Page.Authoring);
                _authoring?.Root.Q<Button>("workbench-new-group")?.Focus();
            }

            if (isFallback)
            {
                var message = group
                    ? "请在可写标准分组的详情中选择“设为默认分组”，然后重新检查构建条件。"
                    : "没有可用的默认分组。请新建可写标准分组，再在详情中选择“设为默认分组”。";
                Feedback(message, HelpBoxMessageType.Warning);
            }
        }

        private void Locate(string groupGuid, string assetGuid)
        {
            _pendingGroup = null;
            _pendingGroupGuid = groupGuid;
            _pendingAssetGuid = assetGuid;
            Navigate(Page.Authoring);
            FocusPending();
        }

        private void LocateEntry(string groupGuid, string assetGuid, string sourceGuid)
        {
#if !YL_ADDRESSABLES_5
            if (!string.IsNullOrEmpty(sourceGuid) && ResourceEntryCollection.IsCollection(AssetDatabase.GUIDToAssetPath(sourceGuid)))
            {
                Locate(groupGuid, sourceGuid);
                PingAsset(assetGuid);
                return;
            }
#endif
            Locate(groupGuid, assetGuid);
        }

        private void FocusPending()
        {
            if (_authoring == null || (!_pendingGroup && string.IsNullOrEmpty(_pendingGroupGuid)))
            {
                return;
            }
            ClearSearch();
            _authoring.SetFilter("");
            if (_pendingGroup)
            {
                _authoring.FocusGroup(_pendingGroup);
            }
            else if (!string.IsNullOrEmpty(_pendingAssetGuid))
            {
                _authoring.FocusEntry(_pendingGroupGuid, _pendingAssetGuid);
            }
            else
            {
                var group = settings ? settings.groups.FirstOrDefault(item => item && ResourceAddressablesAuthoring.ReadGroupIdentity(item).Guid == _pendingGroupGuid) : null;
                if (group)
                {
                    _authoring.FocusGroup(group);
                }
                else
                {
                    ShowError("分组已变化，请重新检查配置。");
                }
            }
            _pendingGroup = null;
            _pendingGroupGuid = _pendingAssetGuid = null;
        }
    }
}
