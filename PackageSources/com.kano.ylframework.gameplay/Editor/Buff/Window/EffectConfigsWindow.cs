using System.Linq;
using UnityEditor;
using UnityEngine;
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
    public class EffectConfigsWindow : SplitWindow
    {
        private readonly GameplayWindowGUI _gui = new GameplayWindowGUI();
        [SerializeField] private EffectTreeState effectListState;
        [SerializeField] private bool showDetails;

        internal EffectListTree EffectListTree;
        internal EffectData CurrentEffectData;

        private EffectData _detail;
        private EffectData _pendingReveal;
        private EffectData _editedEffect;
        private Vector2 _detailScroll;
        private bool _needsRefresh = true;
        private int _selectedCount;
        private GUIStyle _toolbarPopup;

        /// <summary>选择变化后等待 Layout 切换效果详情的事件数。</summary>
        public int idChangeCount;

        [MenuItem("YLFramework/玩法/效果配置", false, 35)]
        private static void Open() => OpenEffect(null);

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
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= QueueRefresh;
            EditorApplication.projectChanged -= QueueRefresh;
            if (EffectListTree != null)
            {
                EffectListTree.DetailsRequested -= ShowDetails;
                EffectListTree.Dispose();
                EffectListTree = null;
                EffectDataInspector.Instance.ReleaseSelection();
            }
        }

        private void QueueRefresh()
        {
            _needsRefresh = true;
            Repaint();
        }

        /// <summary>请求下一次布局时刷新列表。若有当前效果，会清除筛选并尝试重新定位。</summary>
        public void RefreshList()
        {
            _pendingReveal = CurrentEffectData;
            QueueRefresh();
        }

        internal void RefreshEditedEffect(EffectData effect)
        {
            _editedEffect = effect;
            QueueRefresh();
        }

        private void UpdateTree()
        {
            if (EffectListTree == null)
            {
                effectListState ??= new EffectTreeState();
                EffectListTree = new EffectListTree(effectListState, EffectListTree.CreateDefaultMultiColumnHeaderState());
                EffectListTree.DetailsRequested += ShowDetails;
                EffectListTree.Reload();
                if (!_pendingReveal && effectListState.selectedIDs.Count == 0)
                {
                    var first = BuffSystemSettings.Instance.AllEffectDatas.FirstOrDefault(effect => effect);
                    if (first)
                    {
                        EffectListTree.SelectEffect(first);
                    }
                }
            }
            else if (_needsRefresh)
            {
                var selected = EffectListTree.GetSelection().Select(EffectListTree.GetVisibleEffectData)
                    .Where(effect => effect).ToArray();
                EffectListTree.Reload();
                var ids = selected.Where(effect => EffectListTree.GetVisibleEffectData(effect.id) == effect)
                    .Select(effect => effect.id).ToArray();
                EffectListTree.SetSelection(ids);
            }

            if (_pendingReveal)
            {
                EffectListTree.ClearFilters();
                if (EffectListTree.SelectEffect(_pendingReveal))
                {
                    ShowDetails();
                }
            }
            else if (_editedEffect)
            {
                EffectListTree.SelectEffect(_editedEffect);
            }

            _pendingReveal = null;
            _editedEffect = null;
            _needsRefresh = false;
        }

        private void ShowDetails()
        {
            showDetails = true;
            Repaint();
        }

        /// <summary>在布局阶段处理刷新和定位请求，绘制分组列表与效果详情。</summary>
        protected override void OnGUI()
        {
            if (Event.current.type == EventType.Layout && (_needsRefresh || EffectListTree == null))
            {
                UpdateTree();
            }

            if (EffectListTree == null)
            {
                return;
            }

            UpdateDetail();
            DrawToolbar();
            string count = EffectListTree.IsFiltered
                ? $"匹配 {EffectListTree.MatchCount} / {EffectListTree.TotalCount} 项"
                : $"共 {EffectListTree.TotalCount} 项";
            _gui.DrawBody(this, ref horizontalSplitPercent, ref showDetails, "效果", DrawGuiLeft, DrawGuiRight,
                $"{count}    ·    {EffectListTree.GroupCount} 个分组    ·    已选择 {_selectedCount} 项");
        }

        private void DrawToolbar()
        {
            var row = _gui.DrawToolbarBackground(position.width);
            _toolbarPopup ??= new GUIStyle(EditorStyles.popup) { fixedHeight = 0 };
            var create = new Rect(row.x, row.y, 116, row.height);
            if (EditorGUI.DropdownButton(create, new GUIContent("＋ 新建效果"), FocusType.Keyboard, _toolbarPopup))
            {
                EffectListTree.ShowCreateMenu(create);
            }

            var categories = new Rect(row.xMax - 96, row.y, 96, row.height);
            if (GUI.Button(categories, "效果分类设置"))
            {
                BuffSettingsProvider.Open();
            }
        }

        /// <summary>绘制文本搜索、分类筛选及按脚本类型分组的效果树。</summary>
        /// <param name="rect">分配给效果列表的区域。</param>
        protected override void DrawGuiLeft(Rect rect)
        {
            var search = new Rect(rect.x + 8, rect.y + 8, rect.width - 16, 20);
            string query = _gui.DrawSearch(search, EffectListTree.Query, "搜索名称、ID、分类或脚本类型");
            if (query != EffectListTree.Query)
            {
                EffectListTree.SetFilters(query, EffectListTree.Category);
            }

            var filter = new Rect(search.x, search.yMax + 5, search.width - 120, 24);
            int? category = EffectListTree.Category;
            string label = category.HasValue ? EffectListTree.CategoryName(category.Value) : "全部分类";
            if (EditorGUI.DropdownButton(filter, new GUIContent(label, "按业务分类筛选"), FocusType.Keyboard,
                EditorStyles.miniPullDown))
            {
                var menu = new GenericMenu();
                menu.AddItem(new GUIContent("全部分类"), !category.HasValue, () => ChangeCategory(null));
                menu.AddItem(new GUIContent("未分类"), category == 0, () => ChangeCategory(0));
                foreach (var item in BuffSystemSettings.Instance.AllEffectType.Where(item => item != null && item.type != 0))
                {
                    int id = item.type;
                    string name = EffectListTree.CategoryName(id).Replace('/', '／');
                    menu.AddItem(new GUIContent(name), category == id, () => ChangeCategory(id));
                }
                menu.DropDown(filter);
            }

            var expand = new Rect(filter.xMax + 4, filter.y, 56, filter.height);
            if (GUI.Button(expand, "展开全部", EditorStyles.miniButton))
            {
                EffectListTree.ExpandAll();
            }
            var collapse = new Rect(expand.xMax + 4, filter.y, 56, filter.height);
            if (GUI.Button(collapse, "折叠全部", EditorStyles.miniButton))
            {
                EffectListTree.CollapseAll();
            }

            var list = new Rect(rect.x, filter.yMax + 8, rect.width, Mathf.Max(0, rect.yMax - filter.yMax - 8));
            EffectListTree.OnGUI(list);
            var content = new Rect(list.x, list.y + 24, list.width, Mathf.Max(0, list.height - 24));
            if (EffectListTree.TotalCount == 0)
            {
                var center = new Rect(content.center.x - 50, content.center.y + 2, 100, 24);
                GameplayWindowGUI.DrawEmpty(content, "还没有效果定义", "新建效果", () => EffectListTree.ShowCreateMenu(center));
            }
            else if (EffectListTree.MatchCount == 0)
            {
                GameplayWindowGUI.DrawEmpty(content, "没有匹配的效果", "清除筛选", EffectListTree.ClearFilters);
            }
        }

        private void ChangeCategory(int? category)
        {
            if (EffectListTree != null)
            {
                EffectListTree.SetFilters(EffectListTree.Query, category);
                Repaint();
            }
        }

        private void UpdateDetail()
        {
            var selected = EffectListTree.GetSelection().Select(EffectListTree.GetVisibleEffectData)
                .Where(effect => effect).ToArray();
            var effect = selected.Length == 1 ? selected[0] : null;
            if (_detail == effect && _selectedCount == selected.Length)
            {
                return;
            }

            // 延迟字段在下一次 Layout 前继续绑定旧目标，避免焦点切换把输入提交给另一个效果。
            if (Event.current.type != EventType.Layout)
            {
                idChangeCount++;
                Repaint();
                return;
            }

            if (_detail && EditorGUIUtility.editingTextField && !_gui.SearchHasFocus)
            {
                GUI.FocusControl(null);
            }
            _detail = effect;
            CurrentEffectData = effect;
            _selectedCount = selected.Length;
            idChangeCount = 0;
            _detailScroll = Vector2.zero;
            EffectDataInspector.Instance.ReleaseSelection();
        }

        /// <summary>绘制当前效果的可编辑字段，未选中单项时显示提示。</summary>
        /// <param name="rect">分配给效果详情的区域。</param>
        protected override void DrawGuiRight(Rect rect)
        {
            if (!_detail)
            {
                string text = _selectedCount > 1
                    ? $"已选择 {_selectedCount} 项效果，请选择单个条目进行编辑"
                    : "请选择要编辑的效果";
                GameplayWindowGUI.DrawEmpty(rect, text);
                return;
            }

            string name = string.IsNullOrWhiteSpace(_detail.effectName) ? _detail.name : _detail.effectName;
            _gui.DrawDetail(rect, name, $"ID {_detail.id}", _detail, ref _detailScroll,
                () => EffectDataInspector.Instance.OnInspectorGUI(this, _detail));
        }
    }
}
