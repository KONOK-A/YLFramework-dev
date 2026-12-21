using System.Linq;
using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Buff;

namespace YLFramework.Editor.Buff
{
    /// <summary>Buff 配表编辑器。宽窗左右分栏，窄窗在列表和详情之间切换。</summary>
    public class BuffConfigsWindow : SplitWindow
    {
        private const string SelectGuidKey = "YLFramework.Buff.SelectedConfig";

        [SerializeField] private TreeViewStateGroup treeViewStateGroup = new TreeViewStateGroup();
        [SerializeField] private bool showDetails;

        internal BuffListTree BuffListTree;
        internal BuffsConfig CurrentBuffConfig;

        private readonly GameplayWindowGUI _gui = new();
        private Vector2 _rightScrollPosition;
        private BuffConfigData _detail;
        private int _selectedCount;
        private int? _pendingSelection;
        private bool _isRefreshPending = true;

        /// <summary>选择变化后等待 Layout 切换详情的事件数，完成绑定或释放列表时归零。</summary>
        public int idChangeCount;

        internal static string SelectGuid
        {
            // 旧版本共用全局偏好。首次打开仍可恢复原选择，之后各工程分别记住自己的配表。
            get
            {
                string guid = EditorUserSettings.GetConfigValue(SelectGuidKey);
                return string.IsNullOrEmpty(guid) ? EditorPrefs.GetString(SelectGuidKey) : guid;
            }
            set => EditorUserSettings.SetConfigValue(SelectGuidKey, value);
        }

        [MenuItem("YLFramework/玩法/Buff 配置", false, 34)]
        private static void Open()
        {
            bool existing = HasOpenInstances<BuffConfigsWindow>();
            var window = GetWindow<BuffConfigsWindow>();
            if (!existing && !window.docked)
            {
                window.position = new Rect(window.position.position, new Vector2(900, 600));
            }
        }

        private void OnEnable()
        {
            titleContent = new GUIContent("YL Buff 配置", "Buff 配置窗口");
            minSize = new Vector2(300, 240);
            _isRefreshPending = true;
        }

        private void OnProjectChange()
        {
            _isRefreshPending = true;
            Repaint();
        }

        private void OnDisable()
        {
            ReleaseTree();
        }

        private void ReleaseTree()
        {
            if (BuffListTree != null)
            {
                BuffListTree.DetailsRequested -= ShowDetails;
                BuffListTree.Dispose();
                BuffListTree = null;
                BuffConfigDataInspector.Instance.ReleaseSelection();
            }
            _detail = null;
            _selectedCount = 0;
            idChangeCount = 0;
            _rightScrollPosition = Vector2.zero;
        }

        internal BuffsConfig GetCurrentConfig()
        {
            var path = AssetDatabase.GUIDToAssetPath(SelectGuid);
            var saved = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<BuffsConfig>(path);
            return saved ? saved : BuffsConfigController.GetAllConfigs().FirstOrDefault();
        }

        /// <summary>按配表恢复各自的树状态，清除旧详情和输入焦点。</summary>
        /// <param name="item">目标 Buff 配表。传入空引用时释放当前列表。</param>
        public void SetCurrentConfigs(BuffsConfig item)
        {
            ReleaseTree();
            CurrentBuffConfig = item;
            _pendingSelection = null;
            showDetails = false;
            if (Event.current != null)
            {
                GUI.FocusControl(null);
            }
            if (item)
            {
                string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(item));
                if (!string.IsNullOrEmpty(guid) && EditorUserSettings.GetConfigValue(SelectGuidKey) != guid)
                {
                    SelectGuid = guid;
                }
                var state = treeViewStateGroup.Get(item.GetHashCode());
                BuffListTree = new BuffListTree(state, item);
                BuffListTree.DetailsRequested += ShowDetails;
                BuffListTree.Reload();
            }
            _isRefreshPending = false;
            Repaint();
        }

        private void RefreshTree()
        {
            if (!CurrentBuffConfig || BuffListTree == null || BuffListTree.BuffsConfig != CurrentBuffConfig)
            {
                int? pending = _pendingSelection;
                SetCurrentConfigs(CurrentBuffConfig ? CurrentBuffConfig : GetCurrentConfig());
                if (pending.HasValue && BuffListTree != null)
                {
                    SetSelection(pending.Value);
                }
            }
            else
            {
                BuffListTree.Reload();
            }
            _isRefreshPending = false;
        }

        /// <summary>清除搜索并定位指定的 Buff。列表尚未创建时暂存选择。</summary>
        /// <param name="id">当前配表中的 Buff ID。</param>
        public void SetSelection(int id)
        {
            if (BuffListTree == null)
            {
                _pendingSelection = id;
                _isRefreshPending = true;
                Repaint();
                return;
            }
            BuffListTree.SelectAndReveal(new[] { id });
        }

        private void ShowDetails()
        {
            showDetails = true;
            Repaint();
        }

        private static string TableName(BuffsConfig table) =>
            string.IsNullOrWhiteSpace(table.displayName) ? table.name : table.displayName;

        /// <summary>在布局阶段刷新列表和详情，绘制当前 Buff 配表的工具栏与编辑区域。</summary>
        protected override void OnGUI()
        {
            if (Event.current.type == EventType.Layout && _isRefreshPending)
            {
                RefreshTree();
            }

            float width = position.width;
            if (!CurrentBuffConfig || BuffListTree == null)
            {
                GameplayWindowGUI.DrawEmpty(new Rect(0, 0, width, position.height), "尚未创建 Buff 配表", "新建配表", CreateNew);
                return;
            }

            UpdateDetail();
            _gui.DrawTableToolbar(width, CurrentBuffConfig, BuffsConfigController.GetAllConfigs, TableName,
                SetCurrentConfigs, CreateNew);
            _gui.DrawBody(this, ref horizontalSplitPercent, ref showDetails, "Buff ", DrawGuiLeft, DrawGuiRight,
                GetStatus());
        }

        /// <summary>绘制 Buff 列表、搜索框和创建菜单。</summary>
        /// <param name="rect">分配给列表的窗口区域。</param>
        protected override void DrawGuiLeft(Rect rect)
        {
            _gui.DrawEntries(rect, BuffListTree, "Buff", BuffListTree.TotalCount,
                BuffListTree.ShowCreateMenu, searchHint: "搜索 Buff 名称或 ID");
        }

        private void UpdateDetail()
        {
            int count = 0;
            int id = 0;
            foreach (var selected in BuffListTree.VisibleSelection())
            {
                id = selected;
                count++;
            }

            var data = count == 1 ? CurrentBuffConfig.GetBuffData(id) : null;
            if (_detail == data && _selectedCount == count)
            {
                return;
            }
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
            _detail = data;
            _selectedCount = count;
            idChangeCount = 0;
            _rightScrollPosition = Vector2.zero;
            BuffConfigDataInspector.Instance.ReleaseSelection();
        }

        /// <summary>显示唯一可见选中项的 Buff 详情，多选或无选择时显示提示。</summary>
        /// <param name="rect">分配给详情的窗口区域。</param>
        protected override void DrawGuiRight(Rect rect)
        {
            if (!_detail)
            {
                string text = _selectedCount > 1
                    ? $"已选择 {_selectedCount} 项Buff，请选择单个条目进行编辑"
                    : "请选择要编辑的Buff";
                GameplayWindowGUI.DrawEmpty(rect, text);
                return;
            }

            string title = string.IsNullOrWhiteSpace(_detail.buffName) ? "（未命名 Buff）" : _detail.buffName;
            _gui.DrawDetail(rect, title, $"ID {_detail.id}", _detail, ref _rightScrollPosition,
                () => BuffConfigDataInspector.Instance.OnInspectorGUI(this, _detail.id));
        }

        private string GetStatus()
        {
            string count = string.IsNullOrEmpty(BuffListTree.searchString)
                ? $"共 {BuffListTree.TotalCount} 项"
                : $"匹配 {BuffListTree.MatchCount} / {BuffListTree.TotalCount} 项";
            int missing = CurrentBuffConfig.buffs.Count - BuffListTree.TotalCount;
            string warning = missing > 0 ? $"    ·    {missing} 项引用失效，请检查配表" : string.Empty;
            return $"{count}    ·    已选择 {_selectedCount} 项{warning}";
        }

        private void CreateNew()
        {
            if (!GameplayWindowGUI.TrySelectTableFolder(this, "选择Buff 配表目录", out var path))
            {
                return;
            }

            var table = CreateInstance<BuffsConfig>();
            table.startId = GameplayWindowGUI.NextTableStartId(
                BuffsConfigController.GetAllConfigs().Select(item => item.startId));
            BuffsConfigController.CreateAsset(table, path);
            SetCurrentConfigs(table);
            if (Event.current != null)
            {
                GUIUtility.ExitGUI();
            }
        }
    }
}
