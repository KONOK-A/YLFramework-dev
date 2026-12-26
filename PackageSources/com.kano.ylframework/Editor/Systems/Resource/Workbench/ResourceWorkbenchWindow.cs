using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Resource;

namespace YLFramework.Editor.Resource
{
    /// <summary>在编辑器中编排 Addressables 资源，检查配置、生成常量、构建内容并查看运行诊断。</summary>
    /// <remarks>通过 <see cref="OpenWorkbench"/> 打开。浏览时读取已有设置，生成和构建须显式触发。</remarks>
    public sealed partial class ResourceWorkbenchWindow : EditorWindow
    {
        private const string OpenMenu = "YLFramework/资源工作台";
        private const string LayoutDirectory = "Editor/Systems/Resource/Workbench/";
        private const float CompactTopbarWidth = 960f;
        private const float MinimumLayoutWidth = 620f;
        private const float CompactDashboardWidth = 700f;
        private const float TabScrollStep = 80f;
        private const int IssuePageSize = 24;
        private static readonly string[] _pageNames = { "总览", "资源编排", "构建与交付", "运行诊断" };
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
        private bool _isResultOpen;
        private VisualElement _searchParking;
        private VisualElement _searchWrapper;
        private VisualElement _validationDot;
        private ToolbarSearchField _search;
        private Label _searchPlaceholder;
        private Button _mode;
        private Button _validate;
        private Button _validationStatus;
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
        private ResourceEditorOperations.BuildCheck _configurationCheck;
        private AddressableAssetGroup _pendingGroup;
        private string _pendingGroupGuid;
        private string _pendingAssetGuid;
        private string _pendingSourceGuid;
        private string _pendingError;
        private readonly List<VisualElement> _tabHeaders = new();
        private ScrollView _tabScroll;
#if UNITY_6000_0_OR_NEWER
        private TabView _tabs;
#endif

        /// <summary>打开或聚焦资源工作台，优先使用当前选中的设置或分组所属的设置，否则读取工程已有的默认设置。</summary>
        /// <remarks>没有设置时显示总览，不自动创建配置。运行中已录制、正在录制或等待会话时优先显示诊断。
        /// 已有模态操作时只聚焦窗口，保留当前选择。</remarks>
        [MenuItem(OpenMenu + " %#r", false, 10)]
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

        // 用资产 GUID 和文件内 ID 关联各页的草稿与回执，避免同名设置串用状态。未保存的设置只在原实例内复用。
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
            ClearProblemFocus(forgetLocation: true);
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

        /// <summary>由 Unity 调用，重建工作台页面和交互绑定。重建会取消尚未执行的排队构建。</summary>
        /// <remarks>从当前安装包加载布局和样式。资源缺失时显示错误提示，不会创建替代资产。</remarks>
        public void CreateGUI()
        {
            ClearProblemFocus(forgetLocation: true);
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
            _problems.Q<Button>("workbench-result-close").clicked += CloseProblems;
            _problems.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Escape && string.IsNullOrEmpty(Input.compositionString))
                {
                    CloseProblems();
                    evt.StopPropagation();
                }
            });
            _feedback = _shell.Q<HelpBox>("workbench-feedback");
            _feedback.style.display = DisplayStyle.None;
            _profileButton = _shell.Q<Button>("workbench-active-profile");
            _profileButton.enableRichText = false;
            _profileButton.displayTooltipWhenElided = false;
            ResourceWorkbenchMenu.BindTrigger(_profileButton);
            _profileButton.clicked += OpenProfileMenu;
            _context = _shell.Q<Label>("workbench-context");
            _context.enableRichText = false;
            ResourceWorkbenchInteraction.ShowClippedText(_context, _context, tooltipIncludesFullText: true);
            _shell.RegisterCallback<GeometryChangedEvent>(OnShellResize);
            _validate = _topbar.Q<Button>("workbench-validate");
            _validationDot = _topbar.Q("workbench-validation-dot");
            _validate.clicked += ValidateSettings;
            _validationStatus = _topbar.Q<Button>("workbench-validation-status");
            ResourceWorkbenchInteraction.ShowClippedText(_validationStatus, _validationStatus);
            _validationStatus.clicked += () =>
            {
                if (_isResultOpen)
                {
                    CloseProblems();
                }
                else
                {
                    OpenProblems();
                }
            };
            BindSearch();
            _mode = ResourcePlayModeScripts.CreateButton(() => settings);
            _shell.Q("workbench-mode-slot").Insert(0, _mode);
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

        private void Configure(AddressableAssetSettings selected)
        {
            if (settings == selected)
            {
                return;
            }
            CancelPendingDeliveryBuild();
            ClearProblemFocus(forgetLocation: true);
            settings = selected;
            _configurationCheck = null;
            _isValidationStale = false;
            _isResultOpen = false;
            _pendingGroup = null;
            _pendingGroupGuid = _pendingAssetGuid = _pendingSourceGuid = null;
            _pendingAddition = null;
            if (_shell == null)
            {
                return;
            }
            _issueList.Clear();
            ResourcePlayModeScripts.Refresh(_mode);
            DisplayPage();
        }

        private void SetModalActive(bool isActive)
        {
            _isModalActive = isActive;
            // 连续编排时，上一项的完成消息不应占用新弹窗的高度。仍保留警告和错误。
            if (isActive && _authoring != null && _feedback.messageType == HelpBoxMessageType.Info)
            {
                _feedback.style.display = DisplayStyle.None;
            }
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
            // 搜索框跨页复用，先将它移出即将释放的页面。重新进入编排页时再恢复对应设置的查询条件。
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
                    _authoring.DrawerOpened += HideProblems;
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
            // 确认和真正构建之间有延迟回调，通知到达时立即让旧确认失效。
            _buildRevision++;
            // 只使通知前的结果过期。等待刷新期间主动完成的新检查仍有效。
            _isValidationStale = _configurationCheck != null;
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
            ObserveSelectedSettings();
            UpdateTopbarContext();
            if (_authoring != refreshed)
            {
                _authoring?.Refresh();
            }
            _delivery?.MarkChanged();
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
            // 切换原生页签时可能没有对应的 OnLostFocus，沿用窗口刷新校准实际焦点。
            if (_authoring != null && focusedWindow)
            {
                _authoring.SetDetailsWindowFocus(focusedWindow == this);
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
            _feedback.text = text ?? "";
            _feedback.messageType = type;
            _feedback.style.display = string.IsNullOrEmpty(text) ? DisplayStyle.None : DisplayStyle.Flex;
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
