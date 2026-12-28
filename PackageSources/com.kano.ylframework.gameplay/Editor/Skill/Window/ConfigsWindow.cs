using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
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


        internal SkillsConfig CurrentSkillConfig;

        private GameplayWindowView _view;
        private Entries _entries;
        private int? _pendingSelection;

        /// <summary>保留已有序列化计数。切换选择时同步绑定详情，不再等待下一轮布局。</summary>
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
            Undo.undoRedoPerformed += HandleUndo;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= HandleUndo;
            _entries?.Dispose();
            _entries = null;
            _view = null;
        }

        private void CreateGUI()
        {
            if (GetType() == typeof(ConfigsWindow))
            {
                InitializeView();
            }
        }

        private void InitializeView()
        {
            if (!CurrentSkillConfig)
            {
                CurrentSkillConfig = GetCurrentConfig();
            }
            BuildView();
        }

        private void OnProjectChange()
        {
            if (_view == null)
            {
                return;
            }
            if (!CurrentSkillConfig)
            {
                SetCurrentConfigs(GetCurrentConfig());
            }
            else
            {
                _entries?.RefreshProject();
            }
        }

        private void HandleUndo()
        {
            if (CurrentSkillConfig)
            {
                _entries?.Refresh(rebuildFields: true);
            }
            else
            {
                OnProjectChange();
            }
        }

        internal SkillsConfig GetCurrentConfig()
        {
            var path = AssetDatabase.GUIDToAssetPath(SelectGuid);
            var saved = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<SkillsConfig>(path);
            return saved ? saved : SkillsConfigController.GetAllConfigs().FirstOrDefault();
        }


        /// <summary>切换配表，按表恢复搜索、选区与滚动位置。</summary>
        /// <param name="item">目标技能配表。传入空引用时释放当前列表。</param>
        public void SetCurrentConfigs(SkillsConfig item)
        {
            if (_view != null && !_view.CommitFields())
            {
                return;
            }
            CurrentSkillConfig = item;
            _pendingSelection = null;
            showDetails = false;
            if (item)
            {
                string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(item));
                if (!string.IsNullOrEmpty(guid) && EditorUserSettings.GetConfigValue(SelectGuidKey) != guid)
                {
                    SelectGuid = guid;
                }
            }
            if (_view != null)
            {
                BuildView();
            }
        }

        private void BuildView()
        {
            _entries?.Dispose();
            _entries = null;
            idChangeCount = 0;
            _view = new GameplayWindowView(this, "技能", showDetails, value => showDetails = value);
            var table = CurrentSkillConfig;
            if (!table)
            {
                _view.ShowEmpty("尚未创建技能配表", "新建配表", CreateNew);
                return;
            }

            _view.AddTableToolbar(table, SkillsConfigController.GetAllConfigs, TableName, SetCurrentConfigs, CreateNew);
            _entries = new Entries(_view, table, treeViewStateGroup);
            _entries.Restore();
            if (_pendingSelection is int id)
            {
                _pendingSelection = null;
                SetSelection(id);
            }
        }

        /// <summary>清除搜索并定位到唯一的技能条目。视图尚未创建时暂存选择。</summary>
        /// <param name="id">当前配表中的技能ID。</param>
        public void SetSelection(int id)
        {
            if (_entries == null)
            {
                _pendingSelection = id;
                return;
            }
            if (_view.CommitFields())
            {
                _entries.SelectAndReveal(id);
            }
        }

        private static string TableName(SkillsConfig table) =>
            string.IsNullOrWhiteSpace(table.displayName) ? table.name : table.displayName;

        /// <summary>同步分栏比例，仅为派生窗口调度可见栏的扩展绘制。</summary>
        /// <remarks>派生窗口调用基类一次以使用默认布局。整窗自绘时不调用基类，默认控件不会挂载。</remarks>
        protected override void OnGUI()
        {
            if (GetType() == typeof(ConfigsWindow))
            {
                _view?.Split.SyncRatio();
                return;
            }

            if (_view == null)
            {
                InitializeView();
            }
            if (_entries != null)
            {
                _view.Split.DrawExtensions(DrawGuiLeft, DrawGuiRight);
            }
        }

        /// <summary>让左侧显示默认列表。派生类完全接管该栏时无需调用基类。</summary>
        /// <param name="rect">分配给列表的窗口区域。</param>
        protected override void DrawGuiLeft(Rect rect) => _view?.Split.UseLeft();

        /// <summary>让右侧显示默认详情。派生类完全接管该栏时无需调用基类。</summary>
        /// <param name="rect">分配给详情的窗口区域。</param>
        protected override void DrawGuiRight(Rect rect) => _view?.Split.UseRight();

        private void CreateNew()
        {
            if (!GameplayWindowGUI.TrySelectTableFolder(this, "选择技能配表目录", out var path))
            {
                return;
            }

            var table = CreateInstance<SkillsConfig>();
            table.startId = GameplayWindowGUI.NextTableStartId(
                SkillsConfigController.GetAllConfigs().Select(item => item.startId));
            SkillsConfigController.CreateAsset(table, path);
            SetCurrentConfigs(table);
        }

        private sealed class Entries : GameplayEntriesView<SkillConfigData>
        {
            private readonly SkillsConfig _table;

            internal Entries(GameplayWindowView view, SkillsConfig table, TreeViewStateGroup states)
                : base(view, table, states.Get(table.GetHashCode()), "技能")
            {
                _table = table;
            }

            protected override IList<SkillConfigData> Rows => _table.skills;

            protected override int Id(SkillConfigData data) => data.id;

            protected override string Title(SkillConfigData data) =>
                string.IsNullOrWhiteSpace(data.skillName) ? "（未命名技能）" : data.skillName;

            protected override void BindRow(GameplayEntryRow row, int slot, SkillConfigData data)
            {
                var icon = GameplayWindowGUI.GetIcon(data.icon?.projectName, data.icon?.iconName);
                row.Bind(slot, icon, data.id.ToString(), Title(data), data.description);
            }

            protected override Foldout BuildFields(DomainFields fields, SkillConfigData data)
            {
                var details = View.Details;
                fields.AddSection(details, "基础信息", nameof(data.skillName), nameof(data.id),
                    nameof(data.parent), nameof(data.icon), nameof(data.description));
                fields.AddSection(details, "技能参数", nameof(data.cooldownSeconds), nameof(data.duration),
                    nameof(data.allowCancellation));
                fields.AddSpecial(details, nameof(data.simultaneousSkillIds), (parent, _) =>
                    RefreshReferences = SkillLinksView.Add(parent, _table, data, () => IsCurrent(data),
                        version => ReferenceChanged(data, version)));
                return fields.AddSection(details, "脚本绑定", nameof(data.skillClassFullName), "m_Script");
            }

            protected override void AddCreationItems(YLEditorMenu menu, string prefix)
            {
                DomainScriptField.AddCreationItems(menu, prefix, () => _table.GetDataType(),
                    typeof(SkillConfigData), typeof(SkillBase), (type, script) =>
                    {
                        if (CanWrite())
                        {
                            SelectAndReveal(SkillsConfigController.Create(type, _table, script));
                        }
                    });
            }

            protected override int[] Copy(SkillConfigData[] targets) => SkillsConfigController.Copy(_table, targets);

            protected override bool Delete(SkillConfigData[] targets, Func<bool> isCurrent) =>
                SkillAuthoring.ConfirmDelete(_table, targets, EditorUtility.DisplayDialog, isCurrent);
        }
    }
}
