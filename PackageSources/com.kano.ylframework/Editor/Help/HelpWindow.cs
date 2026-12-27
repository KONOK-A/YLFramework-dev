using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;

namespace YLFramework.Editor.Help
{
    /// <summary>项目模块共用的只读帮助窗口，展示通过 <see cref="HelpRegistry"/> 注册的模块内容。</summary>
    /// <remarks>多个模块共用一个窗口实例。选中模块时才调用内容工厂并构建索引，不执行示例代码。</remarks>
    public sealed partial class HelpWindow : EditorWindow
    {
        internal const string MenuPath = "YLFramework/帮助";
        private const string WindowTitle = "YL 框架帮助";
        private const string SearchControl = "ProjectHelpSearch";
        private const string MemberSearchControl = "ProjectHelpMemberSearch";
        private const float CompactWidthPoints = 700f;
        private const float SplitterWidthPoints = 6f;
        private const float MinReaderWidthPoints = 480f;
        private const float MinSidebarWidthPoints = 160f;
        private const float MaxSidebarWidthPoints = 360f;
        // 页签索引随窗口状态序列化，与下方的标题和搜索提示保持同序。
        private const int GuideTab = 0;
        private const int ApiTab = 1;
        private const int AboutTab = 2;
        private static readonly string[] _tabs = { "使用指南", "API 参考", "关于" };
        private static readonly string[] _memberGroups = { "构造函数", "属性", "事件", "字段与常量", "枚举值", "方法", "扩展方法" };
        private static readonly GUIContent[] _searchHints =
        {
            new GUIContent("搜索指南", "搜索当前模块指南的标题、分组和正文，标题命中优先。空格分隔的词须同时匹配。"),
            new GUIContent("搜索类型或成员", "搜索当前模块的 API，名称命中优先，支持限定名，例如 ActionKit.Sequence。空格分隔的词须同时匹配。"),
            new GUIContent("搜索关于内容", "搜索当前模块的来源和说明。空格分隔的词须同时匹配。")
        };
        private static readonly GUIContent _memberSearchHint = new GUIContent("搜索此类型的成员",
            "按名称、签名和说明搜索当前类型的成员。空格分隔的词须同时匹配。");

        [SerializeField] private string moduleId = "";
        [SerializeField] private string search = "";
        [SerializeField] private string guideId = "";
        [SerializeField] private string apiId = "";
        [SerializeField] private string aboutId = "";
        [SerializeField] private string memberSearch = "";
        [SerializeField] private string apiCategory = "";
        [SerializeField] private int tab;
        [SerializeField] private float sidebarWidth = 230;
        [SerializeField] private List<string> collapsedGroups = new List<string>();
        [SerializeField] private bool hasInitializedGroups;
        private Vector2 _navScroll;
        private Vector2 _readerScroll;
        private bool _isDirectoryVisible;
        private HelpApiType[] _index = Array.Empty<HelpApiType>();
        private HelpApiType[] _visibleTypes = Array.Empty<HelpApiType>();
        private HelpPage[] _visibleTopics = Array.Empty<HelpPage>();
        private HelpPage[] _visibleAbout = Array.Empty<HelpPage>();
        private readonly Dictionary<string, HelpApiMember[]> _visibleMembers = new Dictionary<string, HelpApiMember[]>();
        private HelpRegistration[] _registrations = Array.Empty<HelpRegistration>();
        private HelpRegistration _registration;
        private HelpRegistration _failedRegistration;
        private string _loadError;
        private HelpModule _module;
        private bool _needsReload;
        private string[] _shortNamespaces = Array.Empty<string>();
        private string _filterKey;
        private string _revealMemberKey;
        private VisualElement _view;
        private TwoPaneSplitView _split;
        private ScrollView _directory;
        private ScrollView _reader;
        private ToolbarSearchField _search;
        private Label _placeholder;
        private Button _pane;
        private Button _back;
        private readonly VisualElement[] _tabItems = new VisualElement[_tabs.Length];
        private readonly List<HelpRegistration> _choices = new List<HelpRegistration>();
        private YLEditorMenu.SelectField<HelpRegistration> _moduleField;
        private bool _isCompact;
        private int _collapsedPane = -1;
        private VisualElement _navTarget;
        private VisualElement _memberTarget;
        private IVisualElementScheduledItem _restore;
        private readonly HelpSearchHighlight _highlights = new HelpSearchHighlight();
        private readonly HashSet<string> _searchCollapsed = new HashSet<string>();
        private readonly HashSet<string> _detailExpanded = new HashSet<string>();
        private readonly HashSet<string> _apiSections = new HashSet<string>();
        private readonly HashSet<string> _apiSummaryExpanded = new HashSet<string>();
        private string _apiStateId;
        private string _overloadKey;
        private readonly Dictionary<string, Vector2> _codeScroll = new Dictionary<string, Vector2>();
        private readonly Stack<Navigation> _history = new Stack<Navigation>();
        private bool _revealInNav;

        /// <summary>从公共菜单打开窗口，保留当前模块选择。</summary>
        [MenuItem(MenuPath, false, 120)]
        private static void OpenMenu() => Open();

        /// <summary>打开公共帮助窗口，可按模块标识定位。</summary>
        /// <param name="moduleId">模块注册标识。省略时保留选择，未知标识回退到首个注册项，列表为空时显示空状态。</param>
        /// <returns>已显示的公共帮助窗口，重复打开时复用现有窗口。</returns>
        public static HelpWindow Open(string moduleId = null)
        {
            var window = GetWindow<HelpWindow>();
            if (moduleId != null)
            {
                window.SelectModule(moduleId);
            }

            window.minSize = new Vector2(440, 360);
            window.Show();
            return window;
        }

        /// <summary>恢复窗口入口状态并订阅注册变化，将模块内容留到加载流程重建。</summary>
        private void OnEnable()
        {
            titleContent = new GUIContent(WindowTitle);
            minSize = new Vector2(440, 360);
            HelpRegistry.Changed += RegistryChanged;
            _registration = null;
            _needsReload = true;
        }

        /// <summary>将模块快照标记为过期并合并刷新，不在注册通知栈中建立内容。</summary>
        private void RegistryChanged()
        {
            if (_needsReload)
            {
                return;
            }
            _needsReload = true;
            _view?.schedule.Execute(() =>
            {
                if (_needsReload)
                {
                    SelectModule(_failedRegistration?.Id ?? moduleId);
                }
            });
        }

        /// <summary>切换当前模块；与当前模块不同时清空阅读状态与返回历史。</summary>
        /// <remarks>未注册的标识由加载流程回退到第一个已注册模块。</remarks>
        internal void SelectModule(string id)
        {
            CaptureScroll();
            var previous = _registration;
            LoadRegistration(id);
            if (_view != null)
            {
                RefreshModuleChoices();
                if (_registration != previous || _registration == null)
                {
                    RefreshView();
                }
            }
        }

        /// <summary>清除模块相关的搜索、选中项、展开状态、滚动缓存和返回历史。</summary>
        private void ResetReading()
        {
            _visibleTopics = _visibleAbout = Array.Empty<HelpPage>();
            _visibleTypes = Array.Empty<HelpApiType>();
            search = guideId = apiId = aboutId = "";
            tab = GuideTab;
            _isDirectoryVisible = false;
            _navScroll = _readerScroll = Vector2.zero;
            collapsedGroups.Clear();
            hasInitializedGroups = false;
            _searchCollapsed.Clear();
            _detailExpanded.Clear();
            _codeScroll.Clear();
            _codeRenderer?.Clear();
            _wrappedCodeRenderer?.Clear();
            _history.Clear();
            memberSearch = "";
            apiCategory = "";
            _apiStateId = null;
            _overloadKey = null;
            _apiSections.Clear();
            _apiSummaryExpanded.Clear();
            _visibleMembers.Clear();
            _revealMemberKey = null;
            _filterKey = null;
            _revealInNav = true;
            _highlights.Clear();
        }

        /// <summary>按注册快照惰性加载选中模块及 API 索引；同一注册项复用内容，新注册项清除旧缓存。</summary>
        private void LoadModule()
        {
            if (!_needsReload)
            {
                return;
            }

            LoadRegistration(_failedRegistration?.Id ?? moduleId);
        }

        private void LoadRegistration(string id)
        {
            _needsReload = false;
            _registrations = HelpRegistry.GetModules();
            var next = _registrations.FirstOrDefault(item => item.Id == id) ?? _registrations.FirstOrDefault();
            // 同一标识可以重新注册工厂，必须按注册项实例判断缓存能否复用。上次加载失败时也要允许重新尝试。
            if (next == _registration && _failedRegistration == null && (next != null || (_module == null && string.IsNullOrEmpty(moduleId))))
            {
                return;
            }

            // 工厂和文档回调都可能失败。完成索引构建之前，不发布模块身份、标题或任何页面。
            HelpModule module;
            HelpApiType[] index;
            string[] shortNamespaces;
            try
            {
                module = next?.Create();
                index = module == null ? Array.Empty<HelpApiType>() : HelpApiIndex.Build(module);
                shortNamespaces = index.Select(entry => entry.Type.Namespace)
                    .Where(name => !string.IsNullOrEmpty(name)).Distinct().ToArray();
            }
            catch (Exception error) when (error is not ExitGUIException)
            {
                ResetReading();
                moduleId = "";
                _registration = null;
                _module = null;
                _index = Array.Empty<HelpApiType>();
                _shortNamespaces = Array.Empty<string>();
                titleContent = new GUIContent(WindowTitle);
                _failedRegistration = next;
                _loadError = $"无法加载 {next.DisplayName} 的帮助。{error.Message}";
                return;
            }

            if (next?.Id != moduleId || _registration != null)
            {
                ResetReading();
            }
            _failedRegistration = null;
            _loadError = null;
            _registration = next;
            moduleId = next?.Id ?? "";
            _module = module;
            _index = index;
            _shortNamespaces = shortNamespaces;
            titleContent = new GUIContent(next == null ? WindowTitle : $"YL {next.DisplayName} 帮助");
            _filterKey = null;
            _history.Clear();
            _detailExpanded.Clear();
            _codeScroll.Clear();
            _searchCollapsed.Clear();
            // 同一模块冷读时沿用序列化筛选，显式切换已由 ResetReading 清空。
            _apiStateId = apiId;
            _overloadKey = null;
            _visibleMembers.Clear();
            _revealMemberKey = null;
            _apiSections.Clear();
            _apiSummaryExpanded.Clear();
            _highlights.Clear();
            tab = Mathf.Clamp(tab, GuideTab, AboutTab);
            if (!hasInitializedGroups)
            {
                collapsedGroups.AddRange((_module?.CollapsedGuideGroups ?? Array.Empty<string>()).Select(group => "guide:" + group));
                collapsedGroups.AddRange((_module?.CollapsedApiGroups ?? Array.Empty<string>()).Select(group => "api:" + group));
                hasInitializedGroups = true;
            }
        }

        private void OnDisable()
        {
            HelpRegistry.Changed -= RegistryChanged;
            CaptureScroll();
            _restore?.Pause();
            _view?.RemoveFromHierarchy();
            _view = null;
            _reader = _directory = null;
            ReleaseCodeStyles();
            _highlights.Clear();
        }

        private void CreateGUI()
        {
            CaptureScroll();
            _restore?.Pause();
            var root = rootVisualElement;
            root.Clear();
            _view = null;
            if (!YLEditorTheme.Apply(root))
            {
                return;
            }
            var path = FrameworkPackagePaths.AssetPath(typeof(HelpWindow).Assembly, "Editor/Help/HelpWindow.uss");
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
            if (!sheet)
            {
                root.Add(new HelpBox($"未导入帮助样式，请检查 {path}。", HelpBoxMessageType.Error));
                return;
            }
            if (!root.styleSheets.Contains(sheet))
            {
                root.styleSheets.Add(sheet);
            }
            _isCompact = position.width < CompactWidthPoints;
            _collapsedPane = -1;
            _view = new VisualElement();
            _view.AddToClassList("yl-page");
            // 切换条目会移除原焦点按钮，下一次 Alt+左箭头可直接发往面板根。
            _view.RegisterCallback<AttachToPanelEvent>(evt =>
                evt.destinationPanel.visualTree.RegisterCallback<KeyDownEvent>(HandleKey, TrickleDown.TrickleDown));
            _view.RegisterCallback<DetachFromPanelEvent>(evt =>
                evt.originPanel.visualTree.UnregisterCallback<KeyDownEvent>(HandleKey, TrickleDown.TrickleDown));
            root.Add(_view);
            // 提供方工厂可能再注册其他模块。先挂载调度宿主，避免首次加载丢失变更通知。
            LoadModule();
            BuildHeader();
            BuildSplit();
            RefreshModuleChoices();
            RefreshView();
        }

        private void HandleKey(KeyDownEvent evt)
        {
            if (!evt.altKey || evt.keyCode != KeyCode.LeftArrow || _history.Count == 0)
            {
                return;
            }
            evt.StopImmediatePropagation();
            evt.imguiEvent?.Use();
            GoBack();
        }

        private void BuildHeader()
        {
            var navigation = AddElement(_view, "help-navigation");
            var header = AddElement(navigation, "help-switcher");
            _back = AddButton(header, "help-back", "返回", GoBack);
            _back.tooltip = "返回上一阅读位置（Alt+左箭头）";
            _moduleField = new YLEditorMenu.SelectField<HelpRegistration>(null, _choices, null,
                item => item?.DisplayName ?? "暂无模块")
            {
                name = "help-module"
            };
            _moduleField.RegisterValueChangedCallback(evt => SelectModule(evt.newValue.Id));
            header.Add(_moduleField);
            _pane = AddButton(header, "help-pane", "", () =>
            {
                CaptureScroll();
                _isDirectoryVisible = !_isDirectoryVisible;
                UpdatePanes();
                RestoreAfterLayout();
            });

            var tools = AddElement(navigation, "help-tools");
            var strip = AddElement(tools, "yl-tab-strip");
            for (int i = 0; i < _tabs.Length; i++)
            {
                int index = i;
                var item = _tabItems[i] = AddElement(strip, "yl-tab-item");
                var button = AddButton(item, "help-tab-" + i, _tabs[i], () =>
                {
                    if (tab == index)
                    {
                        return;
                    }
                    string id = index == GuideTab ? guideId : index == ApiTab ? apiId : aboutId;
                    NavigateTo(index, id, clearSearch: false, isDirectoryVisible: _isDirectoryVisible);
                });
                button.AddToClassList("yl-tab-key-target");
                AddElement(item, "yl-tab-underline").pickingMode = PickingMode.Ignore;
            }
            _search = YLEditorSearch.Add(tools, SearchControl, _searchHints[tab].text, search);
            _placeholder = tools.Q<Label>(SearchControl + "-placeholder");
            _search.RegisterValueChangedCallback(evt =>
            {
                CaptureScroll();
                search = evt.newValue;
                _searchCollapsed.Clear();
                _navScroll = _readerScroll = Vector2.zero;
                _revealInNav = true;
                _revealMemberKey = null;
                if (_isCompact && !string.IsNullOrWhiteSpace(search))
                {
                    _isDirectoryVisible = true;
                }
                RefreshView();
            });
        }

        private void RefreshModuleChoices()
        {
            _choices.Clear();
            _choices.AddRange(_registrations);
            _moduleField.SetValueWithoutNotify(_failedRegistration ?? _registration);
            _moduleField.SetEnabled(_choices.Count > 0);
        }

        private void BuildSplit()
        {
            _split = new TwoPaneSplitView(0, ClampSidebar(sidebarWidth, position.width),
                TwoPaneSplitViewOrientation.Horizontal)
            {
                name = "help-split"
            };
            _split.AddToClassList("yl-workbench-split");
            _directory = new ScrollView { name = "help-directory" };
            _reader = new ScrollView { name = "help-reader" };
            _directory.contentContainer.AddToClassList("help-directory-content");
            _reader.contentContainer.AddToClassList("help-reader-content");
            _split.Add(_directory);
            _split.Add(_reader);
            _view.Add(_split);
            var handle = _split.Q(className: "unity-two-pane-split-view__dragline-anchor");
            // Unity 会按分栏初始化时的宽度重设拖杆。以目录最终尺寸对齐拖杆，不改用户保存的宽度。
            _directory.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                if (_collapsedPane < 0 && !YLEditorSplit.IsDragging(handle) && evt.newRect.width > 0)
                {
                    handle.style.left = evt.newRect.xMax;
                }
            });
            YLEditorSplit.BindDivider(handle, _directory, width =>
            {
                if (_collapsedPane < 0)
                {
                    sidebarWidth = ClampSidebar(width, _split.layout.width);
                }
            });

            _split.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                var width = evt.newRect.width;
                if (width <= 0 || Mathf.Approximately(width, evt.oldRect.width))
                {
                    return;
                }
                bool compact = width < CompactWidthPoints;
                if (_isCompact != compact)
                {
                    CaptureScroll();
                    _isCompact = compact;
                    UpdatePanes();
                    RestoreAfterLayout();
                }
                if (_collapsedPane < 0 && !YLEditorSplit.IsDragging(handle))
                {
                    float dimension = ClampSidebar(sidebarWidth, width);
                    _directory.style.width = dimension;
                    handle.style.left = dimension;
                }
            });
        }

        private void UpdatePanes()
        {
            _view.EnableInClassList("help-compact", _isCompact);
            _pane.style.display = _isCompact && _module != null ? DisplayStyle.Flex : DisplayStyle.None;
            _pane.text = _isDirectoryVisible ? "正文" : "目录";
            _pane.tooltip = _isDirectoryVisible ? "阅读当前条目" : "显示目录和搜索结果";
            int hidden = _module == null ? 0 : !_isCompact ? -1 : _isDirectoryVisible ? 1 : 0;
            if (_collapsedPane == hidden)
            {
                return;
            }
            if (_collapsedPane >= 0)
            {
                _split.UnCollapse();
            }
            _collapsedPane = hidden;
            _split.EnableInClassList("help-single", hidden >= 0);
            if (hidden >= 0)
            {
                _split.CollapseChild(hidden);
            }
        }

        private static VisualElement AddElement(VisualElement parent, string className)
        {
            var element = new VisualElement();
            element.AddToClassList(className);
            parent.Add(element);
            return element;
        }

        private static Button AddButton(VisualElement parent, string name, string label, Action clicked = null)
        {
            var button = new Button(clicked) { name = name, text = label, enableRichText = false };
            parent.Add(button);
            return button;
        }

        /// <summary>计算宽窗侧栏的显示宽度，为正文区和分隔条留出空间。</summary>
        internal static float ClampSidebar(float width, float windowWidth)
        {
            float maximum = Mathf.Min(MaxSidebarWidthPoints, windowWidth - SplitterWidthPoints - MinReaderWidthPoints);
            return Mathf.Clamp(width, MinSidebarWidthPoints, Mathf.Max(MinSidebarWidthPoints, maximum));
        }
    }
}
