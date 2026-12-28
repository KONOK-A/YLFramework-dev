using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Buff;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;

#if UNITY_6000_2_OR_NEWER
using EffectTreeState = UnityEditor.IMGUI.Controls.TreeViewState<int>;
#else
using EffectTreeState = UnityEditor.IMGUI.Controls.TreeViewState;
#endif

namespace YLFramework.Editor.Buff
{
    /// <summary>以脚本类型分组浏览效果资产，并在宽窄布局中维护单项定义。</summary>
    public partial class EffectConfigsWindow : SplitWindow
    {
        [SerializeField] private EffectTreeState effectListState;
        [SerializeField] private bool showDetails;

        internal EffectData CurrentEffectData;

        private readonly EffectGroups _groups = new();
        private const string SettingsConflict = "磁盘设置已变化，请打开「分类设置」重新读取。";
        private BuffSystemSettings _settings;
        private GameplayWindowView _view;
        private MultiColumnTreeView _tree;
        private YLEditorReorder _reorder;
        private Button _categoryFilter;
        private DomainFields _fields;
        private EffectData _detail;
        private EffectData[] _selection = Array.Empty<EffectData>();
        private EffectData _pendingReveal;
        private string _query = string.Empty;
        private int? _category;
        private bool _refreshing;
        private bool _needsRefresh;
        private int _revision;

        private bool IsFiltered => !string.IsNullOrWhiteSpace(_query) || _category.HasValue;

        /// <summary>兼容旧窗口的选择等待计数，原生控件切换详情后归零。</summary>
        public int idChangeCount;

        [MenuItem("YLFramework/玩法/效果配置", false, 35)]
        private static void Open() => OpenEffect(null);

        // Inspector 只定位原资产。先用效果树相同的重号规则核对登记，避免打开窗口后选中其他资产或触发空表同步。
        internal static string InspectorOpenIssue(EffectData effect)
        {
            try
            {
                if (!BuffSystemSettings.HasSettingsFile)
                {
                    return "尚无效果登记设置。请先打开「YLFramework/玩法/效果配置」初始化登记。";
                }
                var settings = BuffSystemSettings.Instance;
                if (!settings.ContainsEffect(effect))
                {
                    return "该效果未登记。请在「项目设置 → YLFramework → Buff」核对登记。" +
                        "\n已有资产可用 BuffSystemSettings.Instance.AddEffectData 登记。";
                }
                if (settings.RegisteredEffects.Any(item => !item))
                {
                    return "登记中有失效引用。请先打开「YLFramework/玩法/效果配置」更新登记。";
                }
                var groups = new EffectGroups();
                groups.Refresh(string.Empty, null, synchronize: false);
                if (!groups.ById.TryGetValue(effect.id, out var visible))
                {
                    return "该效果缺少类型分组。请在「项目设置 → YLFramework → Buff」核对「按 C# 类型分组」及登记。";
                }
                return visible == effect ? null :
                    $"效果 ID {effect.id} 重复。请先在「效果配置」核对同 ID 的条目并修正编号，再重试。";
            }
            catch (Exception error) when (IsSettingsError(error))
            {
                return $"请检查「项目设置 → YLFramework → Buff」。\n{error.Message}";
            }
        }

        /// <summary>打开效果窗口。指定资产时清除筛选并展开它所在的分组。</summary>
        internal static void OpenEffect(EffectData effect)
        {
            bool alreadyOpen = HasOpenInstances<EffectConfigsWindow>();
            var window = GetWindow<EffectConfigsWindow>(typeof(BuffConfigsWindow));
            if (!alreadyOpen && !window.docked)
            {
                window.position = new Rect(window.position.position, new Vector2(1050, 600));
            }

            if (effect)
            {
                window.CurrentEffectData = effect;
                window.RefreshList();
            }
            window.Focus();
        }

        private void Awake() => horizontalSplitPercent = 0.46f;

        private void OnEnable()
        {
            titleContent = new GUIContent("YL 效果配置", "效果配置窗口");
            minSize = new Vector2(300, 240);
            Undo.undoRedoPerformed += QueueRefresh;
            EditorApplication.projectChanged += QueueRefresh;
            BuffSettingsProvider.SettingsReloaded += QueueRefresh;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= QueueRefresh;
            EditorApplication.projectChanged -= QueueRefresh;
            BuffSettingsProvider.SettingsReloaded -= QueueRefresh;
            ReleaseView();
        }

        private void ReleaseView()
        {
            _revision++;
            _reorder?.Dispose();
            _reorder = null;
            _fields?.Dispose();
            _fields = null;
            _detail = null;
            _settings = null;
            if (_tree != null)
            {
                SaveExpansion();
                effectListState.scrollPos = _tree.Q<ScrollView>().scrollOffset;
                _tree = null;
            }
            _view = null;
        }

        private void QueueRefresh()
        {
            if (_needsRefresh || _view == null)
            {
                return;
            }
            _needsRefresh = true;
            rootVisualElement.schedule.Execute(() =>
            {
                if (_needsRefresh && _view != null)
                {
                    Refresh();
                }
            });
        }

        /// <summary>请求刷新列表。若有当前效果，会清除筛选并尝试重新定位。</summary>
        public void RefreshList()
        {
            _pendingReveal = CurrentEffectData;
            QueueRefresh();
        }

        private void CreateGUI()
        {
            if (GetType() == typeof(EffectConfigsWindow))
            {
                InitializeView();
            }
        }

        private void InitializeView()
        {
            ReleaseView();
            _needsRefresh = false;
            effectListState ??= new EffectTreeState();
            _view = new GameplayWindowView(this, "效果", showDetails, value => showDetails = value);
            BuildToolbar();
            BuildTree();
            Refresh(initial: true);
        }

        private void BuildToolbar()
        {
            _categoryFilter = new Button
            {
                name = "effect-category-filter",
                enableRichText = false,
                displayTooltipWhenElided = false
            };
            _categoryFilter.style.flexGrow = 1;
            _categoryFilter.style.flexShrink = 1;
            _categoryFilter.style.minWidth = 0;
            _categoryFilter.style.overflow = Overflow.Hidden;
            _categoryFilter.style.textOverflow = TextOverflow.Ellipsis;
            YLEditorIcon.Dropdown(_categoryFilter);
            YLEditorMenu.BindTrigger(_categoryFilter);
            _categoryFilter.clicked += () => CategoryMenu(_categoryFilter, null);
            _view.Toolbar.Add(_categoryFilter);
            _view.Toolbar.Add(new Button(() => _tree.ExpandAll()) { name = "effect-expand", text = "展开", tooltip = "展开全部分组" });
            _view.Toolbar.Add(new Button(() => _tree.CollapseAll()) { name = "effect-collapse", text = "折叠", tooltip = "折叠全部分组" });
            _view.Toolbar.Add(new Button(BuffSettingsProvider.Open) { name = "effect-settings", text = "分类设置" });
            _view.AddListTools(_query, query => Filter(query, _category), button => OpenMenu(button),
                "搜索名称、ID、分类或脚本类型");
        }

        private void Filter(string query, int? category)
        {
            SaveExpansion();
            _query = query;
            _category = category;
            _view.SetSearch(query);
            Refresh(filterChanged: true);
        }

        private void SaveExpansion()
        {
            if (!IsFiltered)
            {
                effectListState.expandedIDs = _groups.Visible.Where((group, index) => _tree.IsExpanded(index + 1))
                    .Select(group => group.Id).ToList();
            }
        }

        private void Refresh(bool initial = false, bool filterChanged = false)
        {
            _needsRefresh = false;
            if (!initial && !filterChanged)
            {
                SaveExpansion();
            }
            _revision++;
            _reorder.Cancel();
            _refreshing = true;
            try
            {
                bool reveal = _pendingReveal;
                if (reveal)
                {
                    _selection = new[] { _pendingReveal };
                    _pendingReveal = null;
                    _query = string.Empty;
                    _category = null;
                    _view.SetSearch(_query);
                }

                var settings = BuffSystemSettings.Instance;
                // 重读会换掉设置实例。只展示磁盘上的登记，避免刚读出的空表被扫描结果覆盖。
                bool synchronize = !filterChanged && (initial || settings == _settings);
                _settings = settings;
                _groups.Refresh(_query, _category, synchronize);
                if (initial && !reveal && _selection.Length == 0)
                {
                    _selection = effectListState.selectedIDs.Where(id => _groups.ById.ContainsKey(id))
                        .Select(id => _groups.ById[id]).ToArray();
                    if (effectListState.selectedIDs.Count == 0 && _groups.ById.Count > 0)
                    {
                        _selection = new[] { _groups.ById.Values.First() };
                    }
                }
                _selection = _selection.Where(item => item && _groups.ById.TryGetValue(item.id, out var current)
                    && current == item).ToArray();
                RebuildTree(initial || reveal);
                UpdateDetails(true);
                if (reveal && _detail)
                {
                    _view.ShowDetails(true);
                }
                else if (initial)
                {
                    _tree.Q<ScrollView>().scrollOffset = effectListState.scrollPos;
                }
            }
            catch (Exception error) when (IsSettingsError(error))
            {
                ShowFailure(error);
            }
            finally
            {
                _refreshing = false;
            }
        }

        private static bool IsSettingsError(Exception error) =>
            error is IOException or UnauthorizedAccessException or InvalidOperationException;

        private void ShowFailure(Exception error)
        {
            _revision++;
            if (_settings && _settings.HasFileConflict)
            {
                // 保留列表与重读入口，排序失败时不能把未写入的顺序留在表头。
                ClearStaleSort();
                _view.Status.text = SettingsConflict;
                return;
            }
            _view.ShowEmpty($"无法读写效果配置。请检查项目设置与资产路径。\n{error.Message}",
                "重新加载", InitializeView);
        }

        private void RunCommand(Action change)
        {
            try
            {
                change();
                Refresh();
            }
            catch (Exception error) when (IsSettingsError(error))
            {
                ShowFailure(error);
            }
        }

        private bool MatchesFilter(EffectData effect) => effect && _groups.ById.TryGetValue(effect.id, out var registered) &&
            registered == effect && _rowIds.ContainsKey(effect);

        private bool IsVisible(EffectData effect) => _tree != null && MatchesFilter(effect) &&
            _settings && _settings == BuffSystemSettings.Instance && _settings.ContainsEffect(effect) &&
            _tree.viewController.GetIndexForId(_rowIds[effect]) >= 0;

        private void UpdateDetails(bool rebuild)
        {
            var visible = _selection.Where(IsVisible).ToArray();
            effectListState.selectedIDs = _selection.Select(effect => effect.id).ToList();
            int matches = _groups.Visible.Sum(group => group.Effects.Count);
            string count = IsFiltered ? $"匹配 {matches} / {_groups.ById.Count} 项" : $"共 {matches} 项";
            _view.Status.text = _settings.HasFileConflict ? SettingsConflict :
                $"{count}    ·    {_groups.Visible.Count} 个分组    ·    已选择 {visible.Length} 项";
            CurrentEffectData = visible.Length == 1 ? visible[0] : null;
            if (!rebuild && _detail && _detail == CurrentEffectData)
            {
                return;
            }

            _fields?.Dispose();
            _fields = null;
            _detail = CurrentEffectData;
            idChangeCount = 0;
            if (!_detail)
            {
                _view.ShowPlaceholder(visible.Length > 1
                    ? $"已选择 {visible.Length} 项效果，请选择单个条目进行编辑"
                    : "请选择要编辑的效果");
                return;
            }
            _view.ShowEntry(Title(_detail), $"ID {_detail.id}", _detail);
            _fields = new DomainFields(_detail, (_, _) => _tree.RefreshItems(), _settings);
            AddFields(_detail, _fields);
        }

        private static string Title(EffectData effect) =>
            string.IsNullOrWhiteSpace(effect.effectName) ? effect.name : effect.effectName;

        /// <summary>同步分栏比例，仅为派生窗口调度可见栏的扩展绘制。</summary>
        /// <remarks>派生窗口调用基类一次以使用默认布局。整窗自绘时不调用基类，默认控件不会挂载。</remarks>
        protected override void OnGUI()
        {
            if (GetType() == typeof(EffectConfigsWindow))
            {
                _view?.Split.SyncRatio();
                return;
            }

            if (_view == null)
            {
                InitializeView();
            }
            _view.Split.DrawExtensions(DrawGuiLeft, DrawGuiRight);
        }

        /// <summary>请求显示默认效果树。</summary>
        /// <param name="rect">分配给列表的区域。</param>
        protected override void DrawGuiLeft(Rect rect) => _view?.Split.UseLeft();

        /// <summary>请求显示默认效果详情。</summary>
        /// <param name="rect">分配给详情的区域。</param>
        protected override void DrawGuiRight(Rect rect) => _view?.Split.UseRight();
    }
}
