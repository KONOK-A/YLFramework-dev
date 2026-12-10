using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Skill;

namespace YLFramework.Editor.Skill
{
    /// <summary>技能配表编辑器。宽窗左右分栏，窄窗在列表和详情之间切换。</summary>
    public class ConfigsWindow : SplitWindow
    {
        private const string SelectGuidKey = "YLFramework.Skill.SelectedConfig";
        [SerializeField] private TreeViewStateGroup treeViewStateGroup = new TreeViewStateGroup();
        [SerializeField] private bool showDetails;

        internal SkillListTree SkillListTree;
        internal SkillsConfig CurrentSkillConfig;

        private readonly GameplayWindowGUI _gui = new();
        private Vector2 _rightScrollPosition;
        private SkillConfigData _detail;
        private int _selectedCount;
        private int? _pendingSelection;
        private bool _refresh = true;
        /// <summary>等待下一次 Layout 切换详情的事件数，保留原窗口的公开字段。</summary>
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

        [MenuItem("YLFramework/玩法/技能配置", false, 33)]
        private static void Open()
        {
            bool existing = HasOpenInstances<ConfigsWindow>();
            var window = GetWindow<ConfigsWindow>();
            if (!existing && !window.docked)
            {
                window.position = new Rect(window.position.position, new Vector2(900, 600));
            }
        }

        private void OnEnable()
        {
            titleContent = new GUIContent("YL 技能配置", "技能配置窗口");
            minSize = new Vector2(300, 240);
            _refresh = true;
        }

        private void OnProjectChange()
        {
            _refresh = true;
            Repaint();
        }

        private void OnDisable()
        {
            ReleaseTree();
        }

        private void ReleaseTree()
        {
            if (SkillListTree != null)
            {
                SkillListTree.OpenDetails -= ShowDetails;
                SkillListTree.Dispose();
                SkillListTree = null;
                SkillConfigDataInspector.Instance.ReleaseSelection();
            }
            _detail = null;
            _selectedCount = 0;
            idChangeCount = 0;
            _rightScrollPosition = Vector2.zero;
        }

        internal SkillsConfig GetCurrentConfig()
        {
            var path = AssetDatabase.GUIDToAssetPath(SelectGuid);
            var saved = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<SkillsConfig>(path);
            return saved ? saved : SkillsConfigController.GetAllConfigs().FirstOrDefault();
        }

        /// <summary>按配表恢复各自的树状态，清除旧详情和输入焦点。</summary>
        public void SetCurrentConfigs(SkillsConfig item)
        {
            ReleaseTree();
            CurrentSkillConfig = item;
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
                SkillListTree = new SkillListTree(state, item);
                SkillListTree.OpenDetails += ShowDetails;
                SkillListTree.Reload();
            }
            _refresh = false;
            Repaint();
        }

        private void RefreshTree()
        {
            if (!CurrentSkillConfig || SkillListTree == null || SkillListTree.SkillsConfig != CurrentSkillConfig)
            {
                int? pending = _pendingSelection;
                SetCurrentConfigs(CurrentSkillConfig ? CurrentSkillConfig : GetCurrentConfig());
                if (pending.HasValue && SkillListTree != null)
                {
                    SetSelection(pending.Value);
                }
            }
            else
            {
                SkillListTree.Reload();
            }
            _refresh = false;
        }

        /// <summary>支持从 Inspector 打开后立即定位技能，以及修改技能 ID 后重新选中原条目。</summary>
        public void SetSelection(int id)
        {
            if (SkillListTree == null)
            {
                _pendingSelection = id;
                _refresh = true;
                Repaint();
                return;
            }
            SkillListTree.SelectAndReveal(new[] { id });
        }

        private void ShowDetails()
        {
            showDetails = true;
            Repaint();
        }

        private static string TableName(SkillsConfig table) =>
            string.IsNullOrWhiteSpace(table.displayName) ? table.name : table.displayName;

        protected override void OnGUI()
        {
            if (Event.current.type == EventType.Layout && _refresh)
            {
                RefreshTree();
            }

            float width = position.width;
            if (!CurrentSkillConfig || SkillListTree == null)
            {
                GameplayWindowGUI.DrawEmpty(new Rect(0, 0, width, position.height), "尚未创建技能配表", "新建配表", CreateNew);
                return;
            }

            UpdateDetail();
            _gui.DrawTableToolbar(width, CurrentSkillConfig, SkillsConfigController.GetAllConfigs, TableName,
                SetCurrentConfigs, CreateNew);
            _gui.DrawBody(this, ref horizontalSplitPercent, ref showDetails, "技能", DrawGuiLeft, DrawGuiRight, GetStatus());
        }

        protected override void DrawGuiLeft(Rect rect)
        {
            _gui.DrawEntries(rect, SkillListTree, "技能", SkillListTree.TotalCount,
                SkillListTree.ShowCreateMenu);
        }

        // 仅在 Layout 时绑定新详情，防止上一个条目的延迟输入或布局数据落在新条目上。
        private void UpdateDetail()
        {
            int count = 0;
            int id = 0;
            foreach (var selected in SkillListTree.VisibleSelection())
            {
                id = selected;
                count++;
            }

            var data = count == 1 ? CurrentSkillConfig.GetSkillConfigData(id) : null;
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
            SkillConfigDataInspector.Instance.ReleaseSelection();
        }

        protected override void DrawGuiRight(Rect rect)
        {
            if (!_detail)
            {
                string text = _selectedCount > 1
                    ? $"已选择 {_selectedCount} 项技能，请选择单个条目进行编辑"
                    : "请选择要编辑的技能";
                GameplayWindowGUI.DrawEmpty(rect, text);
                return;
            }

            string title = string.IsNullOrWhiteSpace(_detail.skillName) ? "（未命名技能）" : _detail.skillName;
            _gui.DrawDetail(rect, title, $"ID {_detail.id}", _detail, ref _rightScrollPosition,
                () => SkillConfigDataInspector.Instance.OnInspectorGUI(_detail, this, CurrentSkillConfig));
        }

        private string GetStatus()
        {
            string count = string.IsNullOrEmpty(SkillListTree.searchString)
                ? $"共 {SkillListTree.TotalCount} 项"
                : $"匹配 {SkillListTree.MatchCount} / {SkillListTree.TotalCount} 项";
            int missing = CurrentSkillConfig.skills.Count - SkillListTree.TotalCount;
            string warning = missing > 0 ? $"    ·    {missing} 项引用失效，请检查配表" : string.Empty;
            return $"{count}    ·    已选择 {_selectedCount} 项{warning}";
        }

        private void CreateNew()
        {
            string folder = EditorUtility.OpenFolderPanel("选择技能配表目录", Application.dataPath, string.Empty);
            if (string.IsNullOrEmpty(folder))
            {
                return;
            }

            string path = FileUtil.GetProjectRelativePath(folder);
            if ((path != "Assets" && !path.StartsWith("Assets/", StringComparison.Ordinal)) || !AssetDatabase.IsValidFolder(path))
            {
                ShowNotification(new GUIContent("请选择 Assets 内的目录。"));
                return;
            }

            var table = CreateInstance<SkillsConfig>();
            int maxStart = SkillsConfigController.GetAllConfigs().Select(item => item.startId).DefaultIfEmpty().Max();
            table.startId = Mathf.Max(0, maxStart) + 1000;
            SkillsConfigController.CreateAsset(table, path);
            SetCurrentConfigs(table);
            if (Event.current != null)
            {
                GUIUtility.ExitGUI();
            }
        }
    }
}
