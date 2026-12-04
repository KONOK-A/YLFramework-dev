using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Resource;

namespace YLFramework.Editor.Resource
{
    /// <summary>浏览和编辑官方 Addressables 作者数据，显式执行校验、生成和构建。</summary>
    public sealed partial class ResourceWorkbenchWindow : EditorWindow
    {
        private const string OpenMenu = "YLFramework/Resource/工作台";
        private const string RecordMenu = "YLFramework/Resource/录制下次运行";
        private const string LayoutDirectory = "Editor/Systems/Resource/Workbench/";
        private const float CompactTopbarWidth = 790f;
        private const float MinimumTopbarWidth = 620f;
        private const float CompactDashboardWidth = 700f;
        private const float TabScrollStep = 80f;
        private static readonly string[] PageNames = { "总览", "资源编排", "构建与交付", "运行诊断" };
        private enum Page
        {
            Overview, Authoring, Delivery, Diagnostics
        }

        [SerializeField] private AddressableAssetSettings settings;
        [SerializeField] private string referenceDirectory = ResourceReferenceOutput.DirectoryPath;

        private Page _page = Page.Authoring;
        private VisualElement _shell;
        private VisualElement _topbar;
        private readonly HashSet<int> _observedAssetIds = new();
        private VisualElement _content;
        private VisualElement _problems;
        private ScrollView _issueList;
        private bool _isResultDismissed;
        private VisualElement _searchParking;
        private VisualElement _searchWrapper;
        private VisualElement _validationDot;
        private ToolbarSearchField _search;
        private Label _searchPlaceholder;
        private Button _mode;
        private Button _validate;
        private IVisualElementScheduledItem _filterUpdate;
        private Button _profileButton;
        private Label _context;
        private HelpBox _feedback;
        private ResourceWorkbenchAuthoringView _authoring;
        private readonly Dictionary<(string Guid, long LocalId, AddressableAssetSettings Transient), ResourceWorkbenchAuthoringView.SessionState>
            _authoringSessions = new();
        private ResourceWorkbenchAuthoringView.SessionState _authoringSession;
        private UnityEngine.Object[] _pendingAddition;
        private bool _isModalActive;
        private bool _isRefreshQueued;
        private ResourceWorkbenchAuthoringView _refreshedAuthoring;
        private bool _isDarkTheme;
        private bool _isValidationStale;
        private int _issueLimit = 24;
        private IReadOnlyList<ResourceAuthoringIssue> _issues;
        private AddressableAssetGroup _pendingGroup;
        private string _pendingGroupGuid;
        private string _pendingAssetGuid;
        private string _pendingError;
        private readonly List<VisualElement> _tabHeaders = new();
        private ScrollView _tabScroll;
#if UNITY_6000_0_OR_NEWER
        private TabView _tabs;
#endif

        internal static void ArmNextPlay() => ResourceEventHistory.SetNextPlayRecording(true);

        [MenuItem(RecordMenu)]
        private static void ToggleNextPlay()
        {
            ResourceEventHistory.SetNextPlayRecording(!ResourceEventHistory.IsNextPlayArmed);
            Menu.SetChecked(RecordMenu, ResourceEventHistory.IsNextPlayArmed);
        }

        [MenuItem(RecordMenu, true)]
        private static bool CanArmNextPlay()
        {
            Menu.SetChecked(RecordMenu, ResourceEventHistory.IsNextPlayArmed);
            return !EditorApplication.isPlayingOrWillChangePlaymode;
        }

        [MenuItem(OpenMenu + " %#r")]
        public static void OpenWorkbench()
        {
            var group = Selection.activeObject as AddressableAssetGroup;
            var selected = group ? ResourceGroupPolicyEdits.ReadGroupSettings(group) : Selection.activeObject as AddressableAssetSettings;
            var window = Open(selected ? selected : ExistingSettings());
            if (window._isModalActive)
            {
                return;
            }

            if (EditorApplication.isPlaying && (ResourceEventHistory.IsRecording ||
                ResourceEventHistory.IsWaitingForSession || ResourceEventHistory.Count != 0))
            {
                window.Navigate(Page.Diagnostics);
            }
            else if (group)
            {
                window.LocateGroup(group);
            }
        }

        internal static void OpenForSelection(UnityEngine.Object target)
        {
            if (target is AddressableAssetGroup group)
            {
                Open(ResourceGroupPolicyEdits.ReadGroupSettings(group)).LocateGroup(group);
            }
            else if (target is AddressableAssetSettings selected)
            {
                Open(selected).Navigate(Page.Authoring);
            }
        }

        internal static AddressableAssetSettings GetProjectMenuSettings()
        {
            var current = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>()
                .FirstOrDefault(window => window._shell?.panel != null);
            return current && current.settings ? current.settings : ExistingSettings();
        }

        internal static void OpenForProjectEntry(AddressableAssetSettings owner, AddressableAssetEntry entry)
        {
            var window = Open(owner);
            if (!window._isModalActive && entry != null && entry.parentGroup)
            {
                var source = entry.ParentEntry ?? entry;
                window.Locate(ResourceAddressablesAuthoring.ReadGroupIdentity(entry.parentGroup).Guid, source.guid);
            }
        }

        internal static void AddProjectSelection(UnityEngine.Object[] assets)
        {
            var window = Open(GetProjectMenuSettings());
            if (window._isModalActive)
            {
                return;
            }
            if (!window.settings)
            {
                window.ShowError("请先在总览中选择要添加资产的 Addressables 设置。");
                return;
            }

            window._pendingAddition = assets;
            window.Navigate(Page.Authoring);
            window.OpenPendingAddition();
        }

        private void OpenPendingAddition()
        {
            if (_authoring == null || _pendingAddition == null)
            {
                return;
            }
            var assets = _pendingAddition;
            _pendingAddition = null;
            _authoring.BeginAddProjectAssets(assets);
        }

        internal static void OpenForAddress(string address, string assetGuid)
        {
            var selected = ExistingSettings();
            var window = Open(selected);
            if (window._isModalActive)
            {
                return;
            }
            try
            {
                if (!selected)
                {
                    throw new InvalidOperationException("尚未配置本工程的官方资源设置。");
                }
                var entry = !string.IsNullOrEmpty(assetGuid)
                    ? ResourceAddressablesAuthoring.FindEntryByGuid(selected, assetGuid)
                    : ResourceAddressablesAuthoring.FindUniqueEntry(selected, address);
                if (entry == null || !entry.parentGroup)
                {
                    throw new InvalidOperationException("引用的资产没有对应的官方资源条目。");
                }
                window.LocateEntry(ResourceAddressablesAuthoring.ReadGroupIdentity(entry.parentGroup).Guid,
                    entry.guid, entry.ParentEntry?.guid);
            }
            catch (Exception error)
            {
                window.Navigate(Page.Authoring);
                window.ShowError("无法定位资源：" + error.Message);
            }
        }

        private static (string Guid, long LocalId, AddressableAssetSettings Transient) SettingsIdentity(AddressableAssetSettings selected) =>
            selected && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(selected, out string guid, out long localId)
                ? (guid, localId, null)
                : (null, 0L, selected);

        private static AddressableAssetSettings ExistingSettings()
        {
            var guid = ResourcePlayModeScripts.ReadProjectDefaultGuid();
            var path = string.IsNullOrEmpty(guid) ? null : AssetDatabase.GUIDToAssetPath(guid);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<AddressableAssetSettings>(path);
        }

        private static ResourceWorkbenchWindow Open(AddressableAssetSettings selected)
        {
            var window = GetWindow<ResourceWorkbenchWindow>();
            if (window._isModalActive)
            {
                window.Focus();
                return window;
            }
            window.Configure(selected);
            window.Navigate(selected ? Page.Authoring : Page.Overview);
            window.Show();
            return window;
        }

        private void OnEnable()
        {
            titleContent = new GUIContent("YL 资源工作台");
            minSize = new Vector2(540, 360);
            AddressableAssetSettings.OnModificationGlobal += OnModified;
            EditorApplication.projectChanged += QueueRefresh;
            ObjectChangeEvents.changesPublished += OnObjectChanges;
            Undo.undoRedoPerformed += QueueRefresh;
        }

        private void OnFocus() => _authoring?.SetDetailsWindowFocus(true);

        private void OnLostFocus() => _authoring?.SetDetailsWindowFocus(false);

        private void OnDisable()
        {
            ResourceWorkbenchInteraction.DismissToast(_shell);
            CancelPendingDeliveryBuild();
            AddressableAssetSettings.OnModificationGlobal -= OnModified;
            EditorApplication.projectChanged -= QueueRefresh;
            ObjectChangeEvents.changesPublished -= OnObjectChanges;
            Undo.undoRedoPerformed -= QueueRefresh;
            EditorApplication.delayCall -= Refresh;
            _refreshedAuthoring = null;
            _isRefreshQueued = false;
            _filterUpdate?.Pause();
            _filterUpdate = null;
            _authoring?.Dispose();
            _authoring = null;
            ClearDelivery();
            ClearDiagnostics();
            _shell = null;
        }

        public void CreateGUI()
        {
            CancelPendingDeliveryBuild();
            _filterUpdate?.Pause();
            _filterUpdate = null;
            _authoring?.Dispose();
            _authoring = null;
            ClearDelivery();
            ClearDiagnostics();
            var root = rootVisualElement;
            root.Clear();
            root.name = "yl-workbench";
            ResourceWorkbenchInteraction.BindWindow(root);
            ApplyTheme();
            var assembly = typeof(ResourceWorkbenchWindow).Assembly;
            var layout = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(FrameworkPackagePaths.AssetPath(assembly, LayoutDirectory + "ResourceWorkbench.uxml"));
            var style = AssetDatabase.LoadAssetAtPath<StyleSheet>(FrameworkPackagePaths.AssetPath(assembly, LayoutDirectory + "ResourceWorkbench.uss"));
            if (!layout || !style)
            {
                root.Add(new HelpBox("工作台布局或样式未导入。请检查主包的 Editor/Systems/Resource/Workbench 目录。", HelpBoxMessageType.Error));
                return;
            }
            if (!root.styleSheets.Contains(style))
            {
                root.styleSheets.Add(style);
            }
            layout.CloneTree(root);
            _shell = root.Q("workbench-shell");
            _topbar = _shell.Q("workbench-topbar");
            _content = _shell.Q("workbench-page");
            _problems = _shell.Q("workbench-problems");
            _issueList = _problems.Q<ScrollView>("workbench-issue-list");
            _problems.Q<Button>("workbench-result-recheck").clicked += ValidateSettings;
            _problems.Q<Button>("workbench-result-close").clicked += () =>
            {
                _isResultDismissed = true;
                _problems.style.display = DisplayStyle.None;
                _validate.Focus();
            };
            _feedback = _shell.Q<HelpBox>("workbench-feedback");
            _feedback.style.display = DisplayStyle.None;
            _profileButton = _shell.Q<Button>("workbench-active-profile");
            _profileButton.enableRichText = false;
            ResourceWorkbenchMenu.BindTrigger(_profileButton);
            _profileButton.clicked += OpenProfileMenu;
            _context = _shell.Q<Label>("workbench-context");
            _context.enableRichText = false;
            _shell.RegisterCallback<GeometryChangedEvent>(OnShellResize);
            _validate = _topbar.Q<Button>("workbench-validate");
            _validationDot = _topbar.Q("workbench-validation-dot");
            _validate.clicked += ValidateSettings;
            BindSearch();
            _mode = ResourcePlayModeScripts.CreateButton(() => settings);
            _shell.Q("workbench-mode-slot").Add(_mode);
            if (!settings && _page == Page.Authoring)
            {
                _page = Page.Overview;
            }
            CreateTabs(_shell.Q("workbench-tabs"));
            DisplayPage();
            if (_pendingError != null)
            {
                var error = _pendingError;
                _pendingError = null;
                ShowError(error);
            }
        }

        private void BindSearch()
        {
            _searchParking = _shell.Q("workbench-search-parking");
            _searchParking.style.display = DisplayStyle.None;
            _searchWrapper = _searchParking.Q("workbench-search-wrapper");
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
            _shell.EnableInClassList("yl-layout-compact", evt.newRect.width < MinimumTopbarWidth);
            _topbar.EnableInClassList("yl-topbar-compact", evt.newRect.width < CompactTopbarWidth);
            _topbar.EnableInClassList("yl-topbar-minimum", evt.newRect.width < MinimumTopbarWidth);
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
            for (var i = 0; i < PageNames.Length; i++)
            {
                var page = (Page)i;
#if UNITY_6000_0_OR_NEWER
                var tab = new Tab(PageNames[i]) { name = TabName(page) };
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
                var header = new Button(() => Navigate(page)) { name = TabName(page), text = PageNames[i] };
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

        private void Configure(AddressableAssetSettings selected)
        {
            if (settings == selected)
            {
                return;
            }
            CancelPendingDeliveryBuild();
            settings = selected;
            _issues = null;
            _isValidationStale = false;
            _pendingGroup = null;
            _pendingGroupGuid = _pendingAssetGuid = null;
            _pendingAddition = null;
            if (_shell == null)
            {
                return;
            }
            ResourcePlayModeScripts.Refresh(_mode);
            DisplayPage();
        }

        private void SetModalActive(bool isActive)
        {
            _isModalActive = isActive;
            _topbar?.SetEnabled(!isActive);
            _problems?.SetEnabled(!isActive);
        }

        private void Navigate(Page page)
        {
            if (_isModalActive)
            {
                return;
            }
            var changed = _page != page;
            _page = page;
            if (_shell == null)
            {
                return;
            }
#if UNITY_6000_0_OR_NEWER
            if (_tabs != null && _tabs.selectedTabIndex != (int)page)
            {
                _tabs.selectedTabIndex = (int)page;
            }
#endif
            if (changed)
            {
                DisplayPage();
                if (_tabScroll != null)
                {
                    RevealCurrentTab();
                }
            }
        }

        private void DisplayPage()
        {
            ResourceWorkbenchInteraction.DismissToast(_shell);
            _filterUpdate?.Pause();
            _searchParking.Add(_searchWrapper);
            _authoring?.Dispose();
            _authoringSession = null;
            _authoring = null;
            ClearDelivery();
            ClearDiagnostics();
            _content.Clear();
            ObserveSelectedSettings();
            UpdateTopbarContext();
            _feedback.style.display = DisplayStyle.None;
            if (rootVisualElement.focusController?.focusedElement is not VisualElement focused ||
                !_tabHeaders.Contains(focused))
            {
                SetTabStop(_page);
            }
#if !UNITY_6000_0_OR_NEWER
            for (var i = 0; i < _tabHeaders.Count; i++)
            {
                _tabHeaders[i].parent.EnableInClassList("yl-tab-active", i == (int)_page);
            }
#endif
            switch (_page)
            {
                case Page.Overview:
                    ShowOverview();
                    break;
                case Page.Authoring:
                    var identity = SettingsIdentity(settings);
                    if (!settings || !_authoringSessions.TryGetValue(identity, out _authoringSession))
                    {
                        _authoringSession = new ResourceWorkbenchAuthoringView.SessionState();
                        if (settings)
                        {
                            _authoringSessions.Add(identity, _authoringSession);
                        }
                    }

                    _search.SetValueWithoutNotify(_authoringSession.Search ?? string.Empty);
                    _authoring = new ResourceWorkbenchAuthoringView(settings, OnAuthoringChanged, ShowError,
                        message => Feedback(message, HelpBoxMessageType.Info), _authoringSession, SetModalActive);
                    _authoring.SetSearchField(_search);
                    _authoring.SearchResetRequested += ClearSearch;
                    _content.Add(_authoring.Root);
                    _authoring.Root.Q("workbench-search-slot")?.Add(_searchWrapper);
                    UpdateSearchPlaceholder();
                    _authoring.SetFilter(_search.value);
                    FocusPending();
                    OpenPendingAddition();
                    break;
                case Page.Delivery:
                    _delivery = new DeliveryView(this);
                    break;
                case Page.Diagnostics:
                    ShowDiagnostics();
                    break;
            }
            ShowProblems();
        }

        private void ClearSearch()
        {
            _filterUpdate?.Pause();
            _filterUpdate = null;
            if (_authoringSession != null)
            {
                _authoringSession.Search = string.Empty;
            }
            _search?.SetValueWithoutNotify(string.Empty);
            if (_search != null)
            {
                UpdateSearchPlaceholder();
            }
        }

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
            var platform = UpdatePlatformLabel();
            var summary = (string.IsNullOrEmpty(profile) ? "环境未配置" : profile) + " · " + platform;
            _profileButton.text = (string.IsNullOrEmpty(profile) ? "未选环境" : profile) + " ▾";
            _profileButton.tooltip = snapshot.ReadOnlyReason == null
                ? $"{summary}\n选择当前资源设置的 Profile，预览和构建会使用它的路径变量。切换可撤销，保存后才会写入项目。"
                : summary + "\n" + snapshot.ReadOnlyReason;
            _profileButton.EnableInClassList("yl-profile-readonly", snapshot.ReadOnlyReason != null);
            _context.tooltip = summary;
        }

        private string UpdatePlatformLabel()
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
            _context.text = _topbar.ClassListContains("yl-topbar-compact") ? compactPlatform : platform;
            return platform;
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
            }
            else
            {
                Navigate(Page.Authoring);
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

        private void OnModified(AddressableAssetSettings source, AddressableAssetSettings.ModificationEvent kind, object changed)
        {
            if (source == settings && kind != AddressableAssetSettings.ModificationEvent.ActivePlayModeScriptChanged)
            {
                QueueRefresh();
            }
        }

        private void OnAuthoringChanged(bool hasRefreshed)
        {
            QueueRefresh();
            if (hasRefreshed)
            {
                _refreshedAuthoring = _authoring;
            }
        }

        private void QueueRefresh()
        {
            // 本地编辑可能已同步重建列表。之后收到外部变更时，即使已排队也必须重新读取。
            _refreshedAuthoring = null;
            if (_isRefreshQueued || _shell == null)
            {
                return;
            }
            _isRefreshQueued = true;
            EditorApplication.delayCall += Refresh;
        }

        private void Refresh()
        {
            _isRefreshQueued = false;
            if (_shell == null)
            {
                return;
            }
            var refreshed = _refreshedAuthoring;
            _refreshedAuthoring = null;
            _isValidationStale = _issues != null;
            ObserveSelectedSettings();
            UpdateTopbarContext();
            if (_authoring != refreshed)
            {
                _authoring?.Refresh();
            }
            _delivery?.MarkChanged();
            _pendingDeliveryBuild?.MarkDetachedViewChanged(_delivery);
            if (_page == Page.Overview)
            {
                _content.Clear();
                ShowOverview();
            }
            ShowProblems();
        }

        private void OnObjectChanges(ref ObjectChangeEventStream stream)
        {
            for (var index = 0; index < stream.length; index++)
            {
                if (stream.GetEventType(index) != ObjectChangeKind.ChangeAssetObjectProperties)
                {
                    continue;
                }

                stream.GetChangeAssetObjectPropertiesEvent(index, out var change);
                if (_observedAssetIds.Contains(change.instanceId))
                {
                    // Inspector 可通过序列化直接改 Schema，合并到工作台的延迟刷新。
                    QueueRefresh();
                    return;
                }
            }
        }

        private void ObserveSelectedSettings()
        {
            _observedAssetIds.Clear();
            if (!settings)
            {
                return;
            }

            _observedAssetIds.Add(settings.GetInstanceID());
            foreach (var group in settings.groups)
            {
                if (!group)
                {
                    continue;
                }

                _observedAssetIds.Add(group.GetInstanceID());
                foreach (var schema in group.Schemas)
                {
                    if (schema)
                    {
                        _observedAssetIds.Add(schema.GetInstanceID());
                    }
                }
            }
        }

        private void OnInspectorUpdate()
        {
            if (_shell == null)
            {
                return;
            }
            _authoring?.RefreshEditorAvailability();
            if (_isDarkTheme != EditorGUIUtility.isProSkin)
            {
                ApplyTheme();
            }
            _diagnostics?.Refresh();
        }

        private void ApplyTheme()
        {
            _isDarkTheme = EditorGUIUtility.isProSkin;
            rootVisualElement.EnableInClassList("yl-dark", _isDarkTheme);
            rootVisualElement.EnableInClassList("yl-light", !_isDarkTheme);
        }

        private void ShowOverview()
        {
            var panel = NewPage();
            var grid = new VisualElement { name = "workbench-kpi-grid" };
            grid.AddToClassList("yl-kpi-grid");
            grid.RegisterCallback<GeometryChangedEvent>(evt =>
                grid.EnableInClassList("yl-page-compact", evt.newRect.width < CompactDashboardWidth));
            panel.Add(grid);

            var profile = ReadProfileName();
            var target = EditorUserBuildSettings.activeBuildTarget;
            var groups = settings ? settings.groups.Where(group => group).ToArray() : Array.Empty<AddressableAssetGroup>();
            var entryCount = groups.Sum(group => group.entries.Count);
            AddMetric(grid, "当前环境", string.IsNullOrEmpty(profile) ? "未配置" : profile);
            var targetMetric = AddMetric(grid, "构建目标", BuildTargetName(target));
            targetMetric.tooltip = target.ToString();
            targetMetric.AddToClassList("yl-kpi-compact-row-end");
            var authoringMetric = AddMetric(grid, "资源编排", settings ? $"{groups.Length} 分组 · {entryCount} 条目" : "未配置",
                () => Navigate(Page.Authoring));
            authoringMetric.name = "workbench-authoring-metric";

            var startupPolicy = AddMetric(grid, "启动更新检查",
                settings ? (settings.DisableCatalogUpdateOnStartup ? "手动检查" : "自动检查") : "未配置",
                () => Navigate(Page.Delivery));
            startupPolicy.name = "workbench-startup-policy";
            startupPolicy.AddToClassList("yl-kpi-row-end");
            startupPolicy.tooltip = "查看构建与交付中的启动更新配置";
            var policyValue = startupPolicy.Q<Label>(className: "yl-kpi-value");
            policyValue.AddToClassList("yl-kpi-status");
            policyValue.AddToClassList(!settings ? "yl-kpi-status-neutral" :
                settings.DisableCatalogUpdateOnStartup ? "yl-kpi-status-success" : "yl-kpi-status-warning");

            var settingsCard = Card(panel, "workbench-overview-settings", "官方资源设置与校验");
            AddCopy(settingsCard, settings
                ? "选择要浏览的配置，或检查当前配置的地址及标签是否有效。"
                : "请先在官方 Groups 窗口创建资源设置，再将资产加入分组。");
            var picker = new ObjectField("当前设置")
            {
                name = "workbench-settings",
                objectType = typeof(AddressableAssetSettings),
                allowSceneObjects = false
            };
            picker.AddToClassList("yl-form-field");
            picker.AddToClassList("yl-form-next");
            picker.SetValueWithoutNotify(settings);
            picker.RegisterValueChangedCallback(evt => Configure(evt.newValue as AddressableAssetSettings));
            settingsCard.Add(picker);
            var settingsActions = ActionRow(settingsCard);
            if (settings)
            {
                AddButton(settingsActions, "检查配置", ValidateSettings, "yl-primary");
            }
            else if (AddressableAssetSettingsDefaultObject.SettingsExists)
            {
                AddButton(settingsActions, "使用工程默认设置", () => OpenForSelection(ExistingSettings()), "yl-primary");
            }

            var tools = Card(panel, "workbench-official-tools", "官方工具快捷入口");
            var row = ActionRow(tools);
            AddButton(row, "打开分组", () => OpenOfficial("Groups"), settings ? "yl-secondary" : "yl-primary");
            AddButton(row, "打开环境配置", () => OpenOfficial("Profiles"), "yl-secondary");
            AddButton(row, "打开分析", () => OpenOfficial("Analyze"), "yl-secondary");
#if YL_ADDRESSABLES_5
            AddButton(row, "打开构建报告", () => OpenOfficial("Report"), "yl-secondary");
#else
            AddButton(row, "打开构建报告", () => OpenOfficial("Addressables Report"), "yl-secondary");
#endif
        }

        private static VisualElement AddMetric(VisualElement parent, string caption, string value, Action activate = null)
        {
            VisualElement card = activate == null ? new VisualElement() : new Button(activate);
            card.EnableInClassList("yl-kpi-action", activate != null);
            card.AddToClassList("yl-kpi-card");
            var captionLabel = new Label(caption);
            captionLabel.AddToClassList("yl-kpi-caption");
            card.Add(captionLabel);
            var valueLabel = new Label(value) { enableRichText = false };
            valueLabel.AddToClassList("yl-kpi-value");
            card.Add(valueLabel);
            if (activate != null)
            {
                captionLabel.pickingMode = PickingMode.Ignore;
                valueLabel.pickingMode = PickingMode.Ignore;
                ResourceWorkbenchInteraction.ShowClippedText(card, valueLabel);
                var chevron = new Label("›") { pickingMode = PickingMode.Ignore };
                chevron.AddToClassList("yl-kpi-chevron");
                card.Add(chevron);
            }

            parent.Add(card);
            return card;
        }

        private void OpenOfficial(string menu)
        {
            var path = "Window/Asset Management/Addressables/" + menu;
            if (!EditorApplication.ExecuteMenuItem(path))
            {
                ShowError("未找到官方入口：" + path);
            }
        }

        private VisualElement NewPage()
        {
            var panel = new ScrollView();
            panel.AddToClassList("yl-page-scroll");
            panel.contentContainer.AddToClassList("yl-page-content");
            var body = new VisualElement();
            body.AddToClassList("yl-page-body");
            panel.Add(body);
            _content.Add(panel);
            return body;
        }

        private static VisualElement Card(VisualElement parent, string name, string title)
        {
            var card = new VisualElement { name = name };
            card.AddToClassList("yl-card");
            card.AddToClassList("yl-settings-card");
            var label = new Label(title);
            label.AddToClassList("yl-card-title");
            card.Add(label);
            parent.Add(card);
            return card;
        }

        internal static void AddSectionHelp(VisualElement section, VisualElement heading, string name, string description)
        {
            int index = section.IndexOf(heading);
            var header = new VisualElement();
            header.AddToClassList("yl-help-heading");
            heading.RemoveFromHierarchy();
            heading.AddToClassList("yl-help-heading-content");
            header.Add(heading);
            section.Insert(index, header);

            var note = new Label(description) { name = name + "-note", enableRichText = false };
            note.AddToClassList("yl-inline-help");
            note.style.display = DisplayStyle.None;
            section.Insert(index + 1, note);

            var button = new Button { name = name, text = "?", tooltip = "展开说明" };
            button.AddToClassList("yl-help-button");
            button.clicked += () =>
            {
                bool isOpening = note.style.display.value == DisplayStyle.None;
                note.style.display = isOpening ? DisplayStyle.Flex : DisplayStyle.None;
                button.EnableInClassList("yl-help-button-open", isOpening);
                button.tooltip = isOpening ? "收起说明" : "展开说明";
                if (isOpening && !ResourceWorkbenchInteraction.IsKeyboard(button))
                {
                    ResourceWorkbenchInteraction.Enter(note, "yl-help-enter");
                }
                else
                {
                    ResourceWorkbenchInteraction.CancelEnter(note, "yl-help-enter");
                }
            };
            header.Add(button);
        }

        private static void AddCopy(VisualElement parent, string text)
        {
            var label = new Label(text);
            label.AddToClassList("yl-card-copy");
            parent.Add(label);
        }

        private static VisualElement ActionRow(VisualElement parent)
        {
            var row = new VisualElement();
            row.AddToClassList("yl-page-actions");
            parent.Add(row);
            return row;
        }

        private static Button AddButton(VisualElement parent, string label, Action action, string style)
        {
            var button = new Button(action) { text = label, enableRichText = false };
            button.AddToClassList(style);
            parent.Add(button);
            return button;
        }

        private void ValidateSettings() => Run(() =>
        {
            _issues = ResourceAddressablesAuthoring.Inspect(settings, validateStartup: true).Issues;
            _issueLimit = 24;
            _isValidationStale = false;
            _isResultDismissed = false;
            _feedback.style.display = DisplayStyle.None;
            ShowProblems();
        });

        private void ShowProblems()
        {
            UpdateValidationStatus();
            _issueList.Clear();
            var visible = !_isResultDismissed && _issues != null;
            _problems.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            if (!visible)
            {
                return;
            }

            _problems.Q<Button>("workbench-result-recheck").style.display = _isValidationStale ? DisplayStyle.Flex : DisplayStyle.None;
            var showList = !_isValidationStale && _issues.Count > 0;
            _issueList.style.display = showList ? DisplayStyle.Flex : DisplayStyle.None;
            if (!showList)
            {
                return;
            }
            foreach (var issue in _issues.Take(_issueLimit))
            {
                var row = new VisualElement();
                row.AddToClassList("yl-issue-row");
                var text = new Label((issue.IsError ? "错误  " : "提示  ") + issue.Title) { tooltip = issue.Detail, enableRichText = false };
                text.AddToClassList(issue.IsError ? "yl-error" : "yl-warning");
                row.Add(text);
                var actions = new VisualElement();
                actions.AddToClassList("yl-issue-actions");
                foreach (var target in issue.Targets)
                {
                    AddButton(actions, target.Label, () =>
                    {
                        if (target.IsBuiltIn)
                        {
                            Locate(target.GroupGuid, null);
                            PingAsset(target.AssetGuid);
                        }
                        else if (!string.IsNullOrEmpty(target.GroupGuid))
                        {
                            LocateEntry(target.GroupGuid, target.AssetGuid, target.SourceAssetGuid);
                        }
                        else
                        {
                            Navigate(Page.Overview);
                            var field = string.IsNullOrEmpty(target.Field) ? "workbench-settings" : "workbench-startup-policy";
                            _content.Q(field)?.Focus();
                            if (settings)
                            {
                                EditorGUIUtility.PingObject(settings);
                            }
                        }
                    }, "yl-secondary");
                }
                if (actions.childCount > 0)
                {
                    row.Add(actions);
                }
                _issueList.Add(row);
            }
            if (_issues.Count > _issueLimit)
            {
                AddButton(_issueList, $"再显示问题（剩余 {_issues.Count - _issueLimit}）", () =>
                {
                    _issueLimit += 24;
                    ShowProblems();
                }, "yl-secondary");
            }
        }

        private void UpdateValidationStatus()
        {
            var state = "yl-status-neutral";
            var summary = "尚未检查";
            string icon = null;
            if (_isValidationStale)
            {
                state = "yl-status-warning";
                summary = "配置已变更，请重新检查";
                icon = "console.warnicon.sml";
            }
            else if (_issues != null)
            {
                var errorCount = _issues.Count(issue => issue.IsError);
                if (errorCount > 0)
                {
                    state = "yl-status-error";
                    summary = $"配置检查发现 {errorCount} 个错误";
                    icon = "console.erroricon.sml";
                }
                else if (_issues.Count > 0)
                {
                    state = "yl-status-warning";
                    summary = $"配置检查有 {_issues.Count} 条提示";
                    icon = "console.warnicon.sml";
                }
                else
                {
                    state = "yl-status-success";
                    summary = "配置检查通过";
                    icon = "TestPassed";
                }
            }

            _validationDot.EnableInClassList("yl-status-neutral", state == "yl-status-neutral");
            _validationDot.EnableInClassList("yl-status-error", state == "yl-status-error");
            _validationDot.EnableInClassList("yl-status-warning", state == "yl-status-warning");
            _validationDot.EnableInClassList("yl-status-success", state == "yl-status-success");
            _validate.tooltip = "检查分组、地址与发布键，查看冲突并定位到对应资源。\n" + summary;
            _problems.Q<Label>("workbench-result-message").text = summary;
            _problems.Q<Image>("workbench-result-icon").image = icon == null ? null : EditorGUIUtility.IconContent(icon).image;
        }

        private static void PingAsset(string assetGuid)
        {
            var path = AssetDatabase.GUIDToAssetPath(assetGuid);
            var asset = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadMainAssetAtPath(path);
            if (asset)
            {
                EditorGUIUtility.PingObject(asset);
            }
        }

        private void Feedback(string text, HelpBoxMessageType type)
        {
            _feedback.text = text;
            _feedback.messageType = type;
            _feedback.style.display = DisplayStyle.Flex;
        }

        private void ShowError(string text)
        {
            if (_shell == null)
            {
                _pendingError = text;
                return;
            }
            Feedback(text, HelpBoxMessageType.Error);
        }

        private void Run(Action action)
        {
            try
            {
                action();
            }
            catch (Exception error) when (!(error is ExitGUIException))
            {
                ShowError(error.Message);
            }
        }
    }
}
