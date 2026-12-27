using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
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


        internal BuffsConfig CurrentBuffConfig;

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
            if (GetType() == typeof(BuffConfigsWindow))
            {
                InitializeView();
            }
        }

        private void InitializeView()
        {
            if (!CurrentBuffConfig)
            {
                CurrentBuffConfig = GetCurrentConfig();
            }
            BuildView();
        }

        private void OnProjectChange()
        {
            if (_view == null)
            {
                return;
            }
            if (!CurrentBuffConfig)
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
            if (CurrentBuffConfig)
            {
                _entries?.Refresh(rebuildFields: true);
            }
            else
            {
                OnProjectChange();
            }
        }

        internal BuffsConfig GetCurrentConfig()
        {
            var path = AssetDatabase.GUIDToAssetPath(SelectGuid);
            var saved = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<BuffsConfig>(path);
            return saved ? saved : BuffsConfigController.GetAllConfigs().FirstOrDefault();
        }


        /// <summary>切换配表，按表恢复搜索、选区与滚动位置。</summary>
        /// <param name="item">目标 Buff 配表。传入空引用时释放当前列表。</param>
        public void SetCurrentConfigs(BuffsConfig item)
        {
            if (_view != null && !_view.CommitFields())
            {
                return;
            }
            CurrentBuffConfig = item;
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
            _view = new GameplayWindowView(this, "Buff", showDetails, value => showDetails = value);
            var table = CurrentBuffConfig;
            if (!table)
            {
                _view.ShowEmpty("尚未创建 Buff 配表", "新建配表", CreateNew);
                return;
            }

            _view.AddTableToolbar(table, BuffsConfigController.GetAllConfigs, TableName, SetCurrentConfigs, CreateNew);
            _entries = new Entries(_view, table, treeViewStateGroup);
            _entries.Restore();
            if (_pendingSelection is int id)
            {
                _pendingSelection = null;
                SetSelection(id);
            }
        }

        /// <summary>清除搜索并定位到唯一的 Buff 条目。视图尚未创建时暂存选择。</summary>
        /// <param name="id">当前配表中的 Buff ID。</param>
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

        private static string TableName(BuffsConfig table) =>
            string.IsNullOrWhiteSpace(table.displayName) ? table.name : table.displayName;

        /// <summary>同步分栏比例，仅为派生窗口调度可见栏的扩展绘制。</summary>
        /// <remarks>派生窗口调用基类一次以使用默认布局。整窗自绘时不调用基类，默认控件不会挂载。</remarks>
        protected override void OnGUI()
        {
            if (GetType() == typeof(BuffConfigsWindow))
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
            if (!GameplayWindowGUI.TrySelectTableFolder(this, "选择Buff 配表目录", out var path))
            {
                return;
            }

            var table = CreateInstance<BuffsConfig>();
            table.startId = GameplayWindowGUI.NextTableStartId(
                BuffsConfigController.GetAllConfigs().Select(item => item.startId));
            BuffsConfigController.CreateAsset(table, path);
            SetCurrentConfigs(table);
        }

        private sealed class Entries : GameplayEntriesView<BuffConfigData>
        {
            private readonly BuffsConfig _table;

            internal Entries(GameplayWindowView view, BuffsConfig table, TreeViewStateGroup states)
                : base(view, table, states.Get(table.GetHashCode()), "Buff")
            {
                _table = table;
            }

            protected override IList<BuffConfigData> Rows => _table.buffs;

            protected override int Id(BuffConfigData data) => data.id;

            protected override string Title(BuffConfigData data) =>
                string.IsNullOrWhiteSpace(data.buffName) ? "（未命名 Buff）" : data.buffName;

            protected override void BindRow(GameplayEntryRow row, int slot, BuffConfigData data)
            {
                var icon = GameplayWindowGUI.GetIcon(data.icon?.projectName, data.icon?.iconName);
                row.Bind(slot, icon, data.id.ToString(), Title(data), data.description);
            }

            protected override Foldout BuildFields(DomainFields fields, BuffConfigData data)
            {
                var details = View.Details;
                fields.AddSection(details, "基础信息", nameof(data.buffName), nameof(data.id),
                    nameof(data.parent), nameof(data.icon), nameof(data.description));
                fields.AddSection(details, "Buff 参数", nameof(data.duration), nameof(data.mode));
                fields.AddSpecial(details, nameof(data.effects), (parent, _) =>
                    RefreshReferences = BuffEffectsView.Add(parent, _table, data, () => IsCurrent(data),
                        version => ReferenceChanged(data, version)));
                return fields.AddSection(details, "脚本绑定", nameof(data.buffClassFullName), "m_Script");
            }

            protected override void AddCreationItems(YLEditorMenu menu, string prefix)
            {
                DomainScriptField.AddCreationItems(menu, prefix, () => _table.GetDataType(),
                    typeof(BuffConfigData), typeof(BuffBase), (type, script) =>
                    {
                        if (CanWrite())
                        {
                            SelectAndReveal(BuffsConfigController.Create(type, _table, script));
                        }
                    });
            }

            protected override int[] Copy(BuffConfigData[] targets) => BuffsConfigController.Copy(_table, targets);

            protected override bool Delete(BuffConfigData[] targets, Func<bool> isCurrent) =>
                BuffAuthoring.ConfirmDelete(_table, targets, EditorUtility.DisplayDialog, isCurrent);
        }
    }
}
