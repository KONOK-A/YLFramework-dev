using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Mission;

namespace YLFramework.Editor.Mission
{
    /// <summary>任务配表窗口。在同一配表中分别保留任务和参数的搜索、选择及滚动位置。</summary>
    public partial class ConfigsWindow : SplitWindow
    {
        private const string SelectGuidKey = "YLFramework.MissionSystem.SELECT_GUID_KEY";

        [SerializeField] private TreeViewStateGroup treeViewStateGroup = new();
        [SerializeField] private TreeViewStateGroup treeViewStateGroupParam = new();
        [SerializeField] private bool showParameters;
        [SerializeField] private bool showDetails;

        internal MissionsConfig CurrentMissionConfig;
        private GameplayWindowView _view;
        private Missions _missions;
        private MissionConfigData _returnMission;
        private int? _pendingMissionId;
        private Vector2 _missionScroll;
        private Vector2 _parameterScroll;

        /// <summary>保留原有序列化计数。编辑器已改为同步切换任务。</summary>
        public int idChangeCount;

        /// <summary>保留原有序列化计数。编辑器已改为同步切换参数。</summary>
        public int parameterIdChangeCount;

        internal static string SelectGuid
        {
            get
            {
                string guid = EditorUserSettings.GetConfigValue(SelectGuidKey);
                return string.IsNullOrEmpty(guid) ? EditorPrefs.GetString(SelectGuidKey) : guid;
            }
            set => EditorUserSettings.SetConfigValue(SelectGuidKey, value);
        }

        [MenuItem("YLFramework/玩法/任务配置", false, 37)]
        private static void Open()
        {
            bool existing = HasOpenInstances<ConfigsWindow>();
            var window = GetWindow<ConfigsWindow>();
            if (!existing && !window.docked)
            {
                window.position = new Rect(window.position.position, new Vector2(950, 600));
            }
        }

        private void OnEnable()
        {
            titleContent = new GUIContent("YL 任务配置", "任务配置窗口");
            minSize = new Vector2(300, 240);
            Undo.undoRedoPerformed += HandleUndo;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= HandleUndo;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            ReleaseView();
        }

        private void ReleaseView()
        {
            _missions?.Dispose();
            _missions = null;
            ReleaseParameters();
            _view = null;
            idChangeCount = 0;
            parameterIdChangeCount = 0;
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
            if (!CurrentMissionConfig)
            {
                CurrentMissionConfig = GetCurrentConfig();
            }
            BuildView();
            if (_pendingMissionId is int id && CurrentMissionConfig)
            {
                _pendingMissionId = null;
                SetSelection(id);
            }
        }

        private void OnProjectChange()
        {
            if (_view == null)
            {
                return;
            }
            if (!CurrentMissionConfig)
            {
                SetCurrentConfigs(GetCurrentConfig());
                return;
            }
            CurrentMissionConfig.ClearCache();
            _missions?.Refresh(rebuildFields: false);
            _boundName = null;
            RefreshParameters();
        }

        private void HandleUndo()
        {
            if (_view == null || !CurrentMissionConfig)
            {
                OnProjectChange();
                return;
            }
            CurrentMissionConfig.ClearCache();
            _missions?.Refresh(rebuildFields: true);
            RefreshParameters(restoreSelection: true);
        }

        private void OnPlayModeChanged(PlayModeStateChange change)
        {
            if (CurrentMissionConfig && _parameters != null &&
                change is PlayModeStateChange.EnteredPlayMode or PlayModeStateChange.EnteredEditMode)
            {
                _columns.ShowHeader();
                _values.RefreshRuntimeValues();
                RefreshParameters(restoreSelection: true);
            }
        }

        private void OnInspectorUpdate()
        {
            if (!CurrentMissionConfig || _parameters == null)
            {
                return;
            }
            _view.UpdateDirtyState(EditorUtility.IsDirty(CurrentMissionConfig));
            if (EditorApplication.isPlaying)
            {
                RefreshRuntimeValues();
            }
        }

        internal MissionsConfig GetCurrentConfig()
        {
            string path = AssetDatabase.GUIDToAssetPath(SelectGuid);
            var selected = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<MissionsConfig>(path);
            return selected ? selected : MissionsConfigController.GetAllConfigs().FirstOrDefault();
        }

        /// <summary>切换源配表，恢复其列表状态。切换前提交正在编辑的字段。</summary>
        /// <param name="missionsConfig">要编辑的源配表。为空时释放列表。</param>
        public void SetCurrentConfigs(MissionsConfig missionsConfig)
        {
            if (_view != null && !_view.CommitFields())
            {
                return;
            }
            CurrentMissionConfig = missionsConfig;
            _pendingMissionId = null;
            _returnMission = null;
            showParameters = false;
            showDetails = false;
            _missionScroll = _parameterScroll = Vector2.zero;
            if (missionsConfig)
            {
                string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(missionsConfig));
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

        /// <summary>选择当前配表中的唯一任务。尚未建立视图时先暂存。</summary>
        /// <param name="id">当前配表内的任务 ID。</param>
        public void SetSelection(int id)
        {
            if (_view == null || !CurrentMissionConfig)
            {
                _pendingMissionId = id;
                return;
            }
            if (SwitchPage(false))
            {
                _missions.SelectAndReveal(id);
            }
        }

        private void BuildView()
        {
            ReleaseView();
            _view = new GameplayWindowView(this, showParameters ? "参数" : "任务", showDetails, value => showDetails = value);
            var table = CurrentMissionConfig;
            if (!table)
            {
                _view.ShowEmpty("尚未创建任务配表", "新建配表", CreateNew);
                return;
            }

            _view.AddTableToolbar(table, MissionsConfigController.GetAllConfigs, TableName, SetCurrentConfigs, CreateNew);
            var tabs = new VisualElement();
            tabs.AddToClassList("yl-tab-strip");
            _view.ListPane.Add(tabs);
            AddTab("mission-tab", "任务", false);
            AddTab("parameter-tab", "参数", true);
            if (showParameters)
            {
                BuildParameters(table);
            }
            else
            {
                _missions = new Missions(this, table);
                _missions.Restore();
            }

            void AddTab(string name, string title, bool parameters)
            {
                var tab = new VisualElement();
                tab.AddToClassList("yl-tab-item");
                tab.EnableInClassList("yl-tab-active", showParameters == parameters);
                tab.Add(new Button(() => SwitchPage(parameters)) { text = title, name = name });
                var underline = new VisualElement { pickingMode = PickingMode.Ignore };
                underline.AddToClassList("yl-tab-underline");
                tab.Add(underline);
                tabs.Add(tab);
            }
        }

        private bool SwitchPage(bool parameters)
        {
            if (!_view.CommitFields())
            {
                return false;
            }
            if (showParameters != parameters)
            {
                if (showParameters)
                {
                    _parameterScroll = _view.Details.scrollOffset;
                    _returnMission = null;
                }
                else
                {
                    _missionScroll = _view.Details.scrollOffset;
                }
                showParameters = parameters;
                BuildView();
                var details = _view.Details;
                details.schedule.Execute(() => details.scrollOffset = parameters ? _parameterScroll : _missionScroll);
            }
            return true;
        }

        internal void LocateParameter(string name)
        {
            if (string.IsNullOrEmpty(name) || !CurrentMissionConfig ||
                CurrentMissionConfig.parameters.Count(item => item?.name == name) != 1)
            {
                return;
            }
            _returnMission = _missions?.Current;
            if (SwitchPage(true))
            {
                ShowParameters(new[] { CurrentMissionConfig.parameters.FindIndex(item => item?.name == name) });
            }
        }

        private void ReturnToMission()
        {
            if (_returnMission && CanLocate(CurrentMissionConfig, _returnMission, _returnMission.id))
            {
                SetSelection(_returnMission.id);
            }
        }

        private static string TableName(MissionsConfig table) =>
            string.IsNullOrWhiteSpace(table.displayName) ? table.name : table.displayName;

        /// <summary>为外部派生窗口按当前可见分栏转发绘制钩子。</summary>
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
            if (CurrentMissionConfig)
            {
                _view.Split.DrawExtensions(DrawGuiLeft, DrawGuiRight);
            }
        }

        /// <summary>使用默认任务或参数列表。完全自绘左栏时无需调用基类。</summary>
        /// <param name="rect">分配的左栏区域。</param>
        protected override void DrawGuiLeft(Rect rect) => _view?.Split.UseLeft();

        /// <summary>显示当前页详情。完全自绘右栏时无需调用基类。</summary>
        /// <param name="rect">分配的右栏区域。</param>
        protected override void DrawGuiRight(Rect rect) => _view?.Split.UseRight();

        private void CreateNew()
        {
            if (!GameplayWindowGUI.TrySelectTableFolder(this, "选择任务配表目录", out var path))
            {
                return;
            }

            var table = CreateInstance<MissionsConfig>();
            table.startId = GameplayWindowGUI.NextTableStartId(
                MissionsConfigController.GetAllConfigs().Select(item => item.startId));
            MissionsConfigController.CreateAsset(table, path);
            SetCurrentConfigs(table);
        }

        private sealed class Missions : GameplayEntriesView<MissionConfigData>
        {
            private readonly ConfigsWindow _window;
            private readonly MissionsConfig _table;

            internal Missions(ConfigsWindow window, MissionsConfig table)
                : base(window._view, table, window.treeViewStateGroup.Get(table.GetHashCode()), "任务")
            {
                _window = window;
                _table = table;
            }

            protected override IList<MissionConfigData> Rows => _table.missions;
            protected override string SearchHint => "搜索任务、ID、说明或参数";
            protected override bool KeepMatchingFilter => true;
            protected override int Id(MissionConfigData data) => data.id;

            protected override string Title(MissionConfigData data) =>
                string.IsNullOrWhiteSpace(data.missionName) ? "（未命名任务）" : data.missionName;

            protected override bool Matches(MissionConfigData item)
            {
                if (base.Matches(item))
                {
                    return true;
                }
                string query = View.Search.value;
                return item && (item.description?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    item.conditions.Any(condition =>
                        condition?.paramName?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0));
            }

            protected override void BindRow(GameplayEntryRow row, int slot, MissionConfigData data)
            {
                var icon = GameplayWindowGUI.GetIcon(data.icon?.projectName, data.icon?.iconName);
                row.Bind(slot, icon, data.id.ToString(), Title(data), data.description);
            }

            protected override Foldout BuildFields(DomainFields fields, MissionConfigData data)
            {
                var details = View.Details;
                fields.AddSection(details, "基础信息", nameof(data.missionName), nameof(data.id),
                    nameof(data.parent), nameof(data.icon), nameof(data.description));
                var conditions = fields.AddSection(details, "完成条件", nameof(data.resetParamOnCompleted));
                fields.AddSpecial(conditions, nameof(data.conditions), (parent, property) =>
                    MissionConditionsView.Add(parent, _window, data, property, () => IsCurrent(data),
                        version => ReferenceChanged(data, version)));
                fields.AddCollection(details, nameof(data.rewards), "任务奖励");
                return fields.AddSection(details, "脚本绑定", nameof(data.missionTypeClassFullName), "m_Script");
            }

            protected override void AddCreationItems(YLEditorMenu menu, string prefix)
            {
                DomainScriptField.AddCreationItems(menu, prefix, () => _table.GetDataType(),
                    typeof(MissionConfigData), typeof(MissionBase), (type, script) =>
                    {
                        if (CanWrite())
                        {
                            SelectAndReveal(MissionsConfigController.Create(type, _table, script));
                        }
                    });
            }

            protected override int[] Copy(MissionConfigData[] targets) => MissionsConfigController.Copy(_table, targets);

            protected override bool Delete(MissionConfigData[] targets, Func<bool> isCurrent) =>
                MissionAuthoring.ConfirmDelete(_table, targets, EditorUtility.DisplayDialog, isCurrent);

            protected override void AddClipboardItems(YLEditorMenu menu, MissionConfigData[] targets, Func<bool> isCurrent)
            {
                string reason = isCurrent() ? null : "请先核对任务和配表状态";
                if (targets.Length > 0)
                {
                    menu.Add("复制", () =>
                    {
                        if (isCurrent())
                        {
                            MissionAuthoring.CopyToClipboard(targets);
                        }
                    }, reason);
                }

                menu.Add("粘贴", () =>
                {
                    if (isCurrent())
                    {
                        var ids = MissionAuthoring.Paste(_table);
                        if (ids.Length == 0)
                        {
                            YLEditorFeedback.ShowToast(View.Status, "任务已失效，请重新复制", YLEditorFeedback.FeedbackKind.Warning);
                            return;
                        }
                        SelectAndReveal(ids);
                    }
                }, reason ?? (GUIUtility.systemCopyBuffer.StartsWith(MissionAuthoring.MissionCopyFlag,
                    StringComparison.Ordinal) ? null : "请先复制任务"));
            }
        }
    }
}
