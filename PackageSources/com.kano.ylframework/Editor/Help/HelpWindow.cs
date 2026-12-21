using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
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
        private const double CopyFeedbackDurationSeconds = 1.6;
        private const float SplitterWidthPoints = 6f;
        private const float MinReaderWidthPoints = 480f;
        private const float MinSidebarWidthPoints = 160f;
        private const float MaxSidebarWidthPoints = 360f;
        private const float ReaderInsetPoints = 8f;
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
        private static readonly GUIContent _showDirectory = new GUIContent("目录", "显示目录和搜索结果");
        private static readonly GUIContent _showReader = new GUIContent("正文", "阅读当前条目");
        private static readonly GUIContent _clearSearch = new GUIContent("清空", "清空当前搜索");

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
        private int _splitterHotControl;
        private float _splitterGrabOffsetPoints;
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
        private string _memberFilterKey;
        private HelpApiMember[] _memberFiltered = Array.Empty<HelpApiMember>();
        [NonSerialized] private GUIStyle _title;
        [NonSerialized] private GUIStyle _heading;
        [NonSerialized] private GUIStyle _subheading;
        [NonSerialized] private GUIStyle _body;
        [NonSerialized] private GUIStyle _small;
        [NonSerialized] private GUIStyle _nav;
        [NonSerialized] private GUIStyle _selectedNav;
        [NonSerialized] private GUIStyle _link;
        [NonSerialized] private GUIStyle _code;
        [NonSerialized] private GUIStyle _signature;
        [NonSerialized] private GUIStyle _popup;
        [NonSerialized] private GUIStyle _tabButton;
        [NonSerialized] private GUIStyle _tabCurrent;
        [NonSerialized] private GUIStyle _searchField;
        [NonSerialized] private GUIStyle _searchPlaceholder;
        [NonSerialized] private GUIStyle _button;
        [NonSerialized] private GUIStyle _navGroup;
        [NonSerialized] private GUIStyle _apiGroup;
        [NonSerialized] private GUIStyle _detailFoldout;
        [NonSerialized] private GUIStyle _notice;
        [NonSerialized] private GUIStyle _tag;
        [NonSerialized] private GUIStyle _sectionTitle;
        [NonSerialized] private GUIStyle _sectionFoldout;
        [NonSerialized] private GUIStyle _memberName;
        [NonSerialized] private GUIStyle _memberBrief;
        [NonSerialized] private GUIStyle _memberSummary;
        [NonSerialized] private GUIStyle _badge;
        [NonSerialized] private GUIStyle _chip;
        [NonSerialized] private GUIStyle _chipSelected;
        [NonSerialized] private GUIStyle _codeWrap;
        [NonSerialized] private CSharpCodeRenderer _codeRenderer;
        [NonSerialized] private CSharpCodeRenderer _wrappedCodeRenderer;
        [NonSerialized] private GUIStyle _bodyClamp;
        [NonSerialized] private GUIStyle _smallLink;
        [NonSerialized] private GUIStyle _memberBox;
        [NonSerialized] private GUIStyle _memberBoxHover;
        [NonSerialized] private GUIStyle _memberBoxExpanded;
        [NonSerialized] private GUIStyle _memberDetailBox;
        [NonSerialized] private GUIStyle _detailHeading;
        private HelpPalette _palette;
        private Font _monoFont;
        private Texture2D _memberTexture;
        private Texture2D _memberHoverTexture;
        private Texture2D _memberExpandedTexture;
        private Texture2D _detailTexture;
        private string _hoverBlockKey;
        private bool _isDarkTheme;
        private float _readingWidth;
        private Rect _readerViewport;
        private readonly HelpSearchHighlight _highlights = new HelpSearchHighlight();
        private readonly HashSet<string> _searchCollapsed = new HashSet<string>();
        private readonly HashSet<string> _detailExpanded = new HashSet<string>();
        private readonly HashSet<string> _apiSections = new HashSet<string>();
        private readonly HashSet<string> _apiSummaryExpanded = new HashSet<string>();
        private string _apiStateId;
        private string _overloadKey;
        private readonly Dictionary<string, Vector2> _codeScroll = new Dictionary<string, Vector2>();
        private readonly Stack<Navigation> _history = new Stack<Navigation>();
        private string _copiedKey;
        private double _copyFeedbackUntilSeconds;
        private bool _revealInNav;
        private float _navViewportHeight;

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

        /// <summary>将模块快照标记为过期并请求重绘，不在注册通知栈中建立内容。</summary>
        private void RegistryChanged()
        {
            _needsReload = true;
            Repaint();
        }

        /// <summary>切换当前模块；与当前模块不同时清空阅读状态与返回历史。</summary>
        /// <remarks>未注册的标识由加载流程回退到第一个已注册模块。</remarks>
        internal void SelectModule(string id)
        {
            LoadRegistration(id);
            Repaint();
        }

        /// <summary>清除模块相关的搜索、选中项、展开状态、滚动缓存和返回历史。</summary>
        private void ResetReading()
        {
            _visibleTopics = _visibleAbout = Array.Empty<HelpPage>();
            _visibleTypes = Array.Empty<HelpApiType>();
            _memberFiltered = Array.Empty<HelpApiMember>();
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
            _memberFilterKey = null;
            _copiedKey = null;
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
            _copiedKey = null;
            memberSearch = "";
            apiCategory = "";
            _apiStateId = null;
            _overloadKey = null;
            _visibleMembers.Clear();
            _revealMemberKey = null;
            _memberFilterKey = null;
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

        /// <summary>退订注册变化，销毁窗口自有字体与纹理，并丢弃依赖它们的样式和高亮缓存。</summary>
        private void OnDisable()
        {
            ReleaseSplitter();
            HelpRegistry.Changed -= RegistryChanged;
            // 动态字体与成员块纹理由当前窗口创建和销毁；GUIStyle 是窗口副本，不修改 EditorStyles 的共享样式。
            if (_monoFont)
            {
                DestroyImmediate(_monoFont);
            }

            _monoFont = null;
            if (_memberTexture)
            {
                DestroyImmediate(_memberTexture);
            }

            if (_memberHoverTexture)
            {
                DestroyImmediate(_memberHoverTexture);
            }

            if (_memberExpandedTexture)
            {
                DestroyImmediate(_memberExpandedTexture);
            }

            if (_detailTexture)
            {
                DestroyImmediate(_detailTexture);
            }

            _memberTexture = _memberHoverTexture = _memberExpandedTexture = _detailTexture = null;
            _body = null;
            _tabCurrent = null;
            _tag = null;
            _palette = null;
            _highlights.Clear();
            _codeRenderer = null;
            _wrappedCodeRenderer = null;
        }

        private void OnLostFocus() => ReleaseSplitter();

        private bool IsCopyFeedbackVisible(string key) =>
            _copiedKey == key && EditorApplication.timeSinceStartup < _copyFeedbackUntilSeconds;

        private void CopyToClipboard(string text, string key, string confirmation)
        {
            EditorGUIUtility.systemCopyBuffer = text;
            _copiedKey = key;
            _copyFeedbackUntilSeconds = EditorApplication.timeSinceStartup + CopyFeedbackDurationSeconds;
            ShowNotification(new GUIContent(confirmation));
            Repaint();
        }

        /// <summary>在复制提示有效期间驱动重绘，到期后清除按钮反馈。</summary>
        private void OnInspectorUpdate()
        {
            if (_copiedKey == null)
            {
                return;
            }

            if (EditorApplication.timeSinceStartup >= _copyFeedbackUntilSeconds)
            {
                _copiedKey = null;
            }

            Repaint();
        }

        /// <summary>准备窗口数据并组织标题、目录与阅读区域，按当前 IMGUI 事件处理交互。</summary>
        private void OnGUI()
        {
            EnsureStyles();
            LoadModule();
            // 悬停态（页签、目录行、分隔条）需要鼠标移动时重绘。
            if (Event.current.type == EventType.MouseMove)
            {
                Repaint();
            }

            var header = new HelpHeaderLayout(position.width);
            if (header.IsCompact || position.height < header.BodyY + 36f)
            {
                ReleaseSplitter();
            }

            if (position.width < 360 || position.height < header.BodyY + 36)
            {
                GUI.Label(new Rect(6, 6, Mathf.Max(0, position.width - 12), Mathf.Max(0, position.height - 12)),
                    "窗口较小，请放大或调整停靠布局。", _body);
                return;
            }
            if (Event.current.type == EventType.KeyDown && Event.current.alt && Event.current.keyCode == KeyCode.LeftArrow && _history.Count != 0)
            {
                GoBack();
            }

            DrawHeader(header);
            if (_failedRegistration != null)
            {
                float width = position.width - 24f;
                var message = new Rect(12f, header.BodyY + 8f, width, 52f);
                EditorGUI.HelpBox(message, _loadError, MessageType.Error);
                if (GUI.Button(new Rect(message.x, message.yMax + 8f, 80f, 24f), "重试", _button))
                {
                    SelectModule(_failedRegistration.Id);
                    GUIUtility.ExitGUI();
                }
                return;
            }
            UpdateResults();
            var body = new Rect(0, header.BodyY, position.width, Mathf.Max(0, position.height - header.BodyY));
            if (header.IsCompact)
            {
                if (_isDirectoryVisible)
                {
                    DrawNavigation(body);
                }
                else
                {
                    DrawReader(body);
                }

                return;
            }

            float visibleSidebarWidth = ClampSidebar(sidebarWidth, body.width);
            var nav = new Rect(body.x, body.y, visibleSidebarWidth, body.height);
            var splitter = new Rect(nav.xMax, body.y, SplitterWidthPoints, body.height);
            var reading = new Rect(splitter.xMax, body.y, body.xMax - splitter.xMax, body.height);
            DrawSplitter(splitter, body.width);
            DrawNavigation(nav);
            DrawReader(reading);
        }

        /// <summary>计算宽窗侧栏的显示宽度，为正文区和分隔条留出空间。</summary>
        internal static float ClampSidebar(float width, float windowWidth)
        {
            float maximum = Mathf.Min(MaxSidebarWidthPoints, windowWidth - SplitterWidthPoints - MinReaderWidthPoints);
            return Mathf.Clamp(width, MinSidebarWidthPoints, Mathf.Max(MinSidebarWidthPoints, maximum));
        }
    }
}
