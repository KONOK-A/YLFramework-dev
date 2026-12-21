using System.Linq;
using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Mission;

namespace YLFramework.Editor.Mission
{
    /// <summary>任务配表窗口，在同一配表中分别浏览和编辑任务与参数。</summary>
    public class ConfigsWindow : SplitWindow
    {
        private const string SelectGuidKey = "YLFramework.MissionSystem.SELECT_GUID_KEY";
        private static readonly string[] _tabs = { "任务", "参数" };
        private readonly GameplayWindowGUI _windowGui = new();

        [SerializeField] private TreeViewStateGroup treeViewStateGroup = new();
        [SerializeField] private TreeViewStateGroup treeViewStateGroupParam = new();
        [SerializeField] private bool showParameters;
        [SerializeField] private bool showDetails;

        internal MissionListTree MissionListTree;
        internal ParamListTree ParamListTree;
        internal MissionsConfig CurrentMissionConfig;

        private bool _shouldRefresh = true;
        private MissionConfigData _mission;
        private MissionParameter _parameter;
        private MissionConfigData _returnMission;
        private int _selectedCount;
        private int? _pendingMissionId;
        private Vector2 _missionScroll;
        private Vector2 _parameterScroll;

        /// <summary>任务选择切换等待下一次 Layout 时的 GUI 事件数。</summary>
        public int idChangeCount;

        /// <summary>参数选择切换等待下一次 Layout 时的 GUI 事件数。</summary>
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
            _shouldRefresh = true;
        }

        private void OnProjectChange()
        {
            _shouldRefresh = true;
            Repaint();
        }

        private void OnInspectorUpdate()
        {
            if (showParameters && EditorApplication.isPlaying)
            {
                Repaint();
            }
        }

        private void OnDisable() => ReleaseTrees();

        internal MissionsConfig GetCurrentConfig()
        {
            string path = AssetDatabase.GUIDToAssetPath(SelectGuid);
            var selected = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<MissionsConfig>(path);
            return selected ? selected : MissionsConfigController.GetAllConfigs().FirstOrDefault();
        }

        internal bool IsEmpty() => !CurrentMissionConfig || !CurrentMissionConfig.missions.Any(mission => mission);

        /// <summary>切换源配表，为任务和参数分别恢复该配表原有的树状态。</summary>
        /// <param name="missionsConfig">要编辑的源配表。为空时释放两棵列表树。</param>
        public void SetCurrentConfigs(MissionsConfig missionsConfig)
        {
            ReleaseTrees();
            CurrentMissionConfig = missionsConfig;
            _pendingMissionId = null;
            _returnMission = null;
            showParameters = false;
            showDetails = false;
            ClearTextFocus();
            if (missionsConfig)
            {
                string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(missionsConfig));
                if (!string.IsNullOrEmpty(guid) && EditorUserSettings.GetConfigValue(SelectGuidKey) != guid)
                {
                    SelectGuid = guid;
                }

                int hash = missionsConfig.GetHashCode();
                MissionListTree = new MissionListTree(treeViewStateGroup.Get(hash), missionsConfig);
                ParamListTree = new ParamListTree(treeViewStateGroupParam.Get(hash), missionsConfig);
                MissionListTree.DetailsRequested += ShowDetailPage;
                ParamListTree.DetailsRequested += ShowDetailPage;
                MissionListTree.Reload();
                ParamListTree.Reload();
            }

            _shouldRefresh = false;
            Repaint();
        }

        /// <summary>定位当前配表中的任务，并打开任务详情。</summary>
        /// <param name="id">当前配表内的任务 ID。任务列表尚未建立时暂存到刷新后再定位。</param>
        public void SetSelection(int id)
        {
            if (MissionListTree == null)
            {
                _pendingMissionId = id;
                _shouldRefresh = true;
                Repaint();
                return;
            }
            showParameters = false;
            MissionListTree.SelectAndReveal(new[] { id });
        }

        internal void LocateParameter(string name)
        {
            if (ParamListTree == null || !ParamListTree.TrySelectParameter(name))
            {
                return;
            }

            _returnMission = _mission;
            showParameters = true;
            showDetails = true;
            ExitCurrentGui();
        }

        private void ReturnToMission()
        {
            var mission = _returnMission;
            _returnMission = null;
            if (mission && CurrentMissionConfig && CurrentMissionConfig.missions.Contains(mission))
            {
                SetSelection(mission.id);
                ExitCurrentGui();
            }
        }

        private void RefreshTrees()
        {
            if (!CurrentMissionConfig || MissionListTree == null || ParamListTree == null ||
                MissionListTree.MissionsConfig != CurrentMissionConfig)
            {
                int? pending = _pendingMissionId;
                SetCurrentConfigs(CurrentMissionConfig ? CurrentMissionConfig : GetCurrentConfig());
                if (pending.HasValue && MissionListTree != null)
                {
                    SetSelection(pending.Value);
                }
            }
            else
            {
                CurrentMissionConfig.ClearCache();
                MissionListTree.Reload();
                ParamListTree.Reload();
            }

            _shouldRefresh = false;
        }

        private void ReleaseTrees()
        {
            MissionListTree?.Dispose();
            ParamListTree?.Dispose();
            MissionListTree = null;
            ParamListTree = null;
            _mission = null;
            _parameter = null;
            _selectedCount = 0;
            _missionScroll = Vector2.zero;
            _parameterScroll = Vector2.zero;
            idChangeCount = 0;
            parameterIdChangeCount = 0;
            MissionConfigDataInspector.Instance.ReleaseSelection();
            MissionParameterInspector.ReleaseSelection();
        }

        private void ShowDetailPage()
        {
            showDetails = true;
            Repaint();
        }

        private static string TableName(MissionsConfig table) =>
            string.IsNullOrWhiteSpace(table.displayName) ? table.name : table.displayName;

        /// <summary>在布局阶段刷新配表和运行值，绘制当前任务或参数页。</summary>
        protected override void OnGUI()
        {
            bool layout = Event.current.type == EventType.Layout;
            if (layout && _shouldRefresh)
            {
                RefreshTrees();
            }

            if (!CurrentMissionConfig || MissionListTree == null || ParamListTree == null)
            {
                GameplayWindowGUI.DrawEmpty(new Rect(0, 0, position.width, position.height),
                    "尚未创建任务配表", "新建配表", CreateNew);
                return;
            }

            if (layout && showParameters)
            {
                ParamListTree.RefreshRuntimeValues();
            }

            UpdateDetail(layout);
            bool wasShowingDetails = showDetails;
            _windowGui.DrawTableToolbar(position.width, CurrentMissionConfig, MissionsConfigController.GetAllConfigs,
                TableName, SetCurrentConfigs, CreateNew);
            _windowGui.DrawBody(this, ref horizontalSplitPercent, ref showDetails,
                showParameters ? "参数" : "任务", DrawGuiLeft, DrawGuiRight, Status());
            if (wasShowingDetails != showDetails)
            {
                Repaint();
            }
        }

        /// <summary>切换任务与参数列表，分别保留搜索和选择。</summary>
        /// <param name="rect">当前列表页的显示范围。</param>
        protected override void DrawGuiLeft(Rect rect)
        {
            int page = GUI.Toolbar(new Rect(rect.x + 8, rect.y + 6, rect.width - 16, 22),
                showParameters ? 1 : 0, _tabs);
            if (showParameters != (page == 1))
            {
                showParameters = page == 1;
                ExitCurrentGui();
            }

            rect.yMin += 26;
            if (showParameters)
            {
                _windowGui.DrawEntries(rect, ParamListTree, "参数", ParamListTree.TotalCount, ParamListTree.ShowCreateMenu,
                    searchHint: "搜索参数名称或说明", drawHeader: ParamListTree.DrawHeader);
            }
            else
            {
                _windowGui.DrawEntries(rect, MissionListTree, "任务", MissionListTree.TotalCount,
                    MissionListTree.ShowCreateMenu, searchHint: "搜索任务名称、ID 或说明");
            }
        }

        private string Status()
        {
            int total = showParameters ? ParamListTree.TotalCount : MissionListTree.TotalCount;
            int matches = showParameters ? ParamListTree.MatchCount : MissionListTree.MatchCount;
            string search = showParameters ? ParamListTree.searchString : MissionListTree.searchString;
            string count = string.IsNullOrEmpty(search) ? $"共 {total} 项" : $"匹配 {matches} / {total} 项";
            return $"{count}    ·    已选择 {_selectedCount} 项";
        }

        private void UpdateDetail(bool layout)
        {
            var selection = showParameters ? ParamListTree.VisibleSelection() : MissionListTree.VisibleSelection();
            MissionConfigData mission = selection.Length == 1 && !showParameters
                ? CurrentMissionConfig.GetMissionConfigData(selection[0]) : null;
            MissionParameter parameter = selection.Length == 1 && showParameters
                ? ParamListTree.GetMissionParameter(selection[0]) : null;
            if (_mission == mission && ReferenceEquals(_parameter, parameter) && _selectedCount == selection.Length)
            {
                return;
            }

            // 同一帧中输入事件可能先改变选择。等到 Layout 再更换序列化目标，让延迟输入仍提交给原条目。
            if (!layout)
            {
                if (showParameters)
                {
                    parameterIdChangeCount++;
                }
                else
                {
                    idChangeCount++;
                }
                Repaint();
                return;
            }

            if ((_mission || _parameter != null) && EditorGUIUtility.editingTextField && !_windowGui.SearchHasFocus)
            {
                ClearTextFocus();
            }
            if (_mission != mission)
            {
                MissionConfigDataInspector.Instance.ReleaseSelection();
                if (_mission && mission)
                {
                    _missionScroll = Vector2.zero;
                }
            }
            if (!ReferenceEquals(_parameter, parameter))
            {
                MissionParameterInspector.ReleaseSelection();
                if (_parameter != null && parameter != null)
                {
                    _parameterScroll = Vector2.zero;
                }
            }

            _mission = mission;
            _parameter = parameter;
            _selectedCount = selection.Length;
            idChangeCount = 0;
            parameterIdChangeCount = 0;
        }

        /// <summary>按当前页绘制单个任务或参数的详情。由任务定位参数时提供返回入口。</summary>
        /// <param name="rect">详情页的绘制范围。</param>
        protected override void DrawGuiRight(Rect rect)
        {
            if (_selectedCount > 1)
            {
                GameplayWindowGUI.DrawEmpty(rect, $"已选择 {_selectedCount} 项，请选择单个条目进行编辑");
            }
            else if (showParameters && _parameter != null)
            {
                _windowGui.DrawDetail(rect, _parameter.name, MissionParameterInspector.GetTypeLabel(_parameter.type),
                    null, ref _parameterScroll, DrawParameterFields);
            }
            else if (!showParameters && _mission)
            {
                string title = string.IsNullOrWhiteSpace(_mission.missionName) ? "（未命名任务）" : _mission.missionName;
                _windowGui.DrawDetail(rect, title, $"ID {_mission.id}", _mission, ref _missionScroll,
                    () => MissionConfigDataInspector.Instance.OnInspectorGUI(_mission, this, CurrentMissionConfig));
            }
            else
            {
                GameplayWindowGUI.DrawEmpty(rect, showParameters ? "请选择要编辑的参数" : "请选择要编辑的任务");
            }
        }

        private void DrawParameterFields()
        {
            if (_returnMission && GUILayout.Button($"返回任务 · {_returnMission.missionName}"))
            {
                ReturnToMission();
            }
            MissionParameterInspector.OnInspectorGUI(CurrentMissionConfig, _parameter, ParamListTree);
        }

        private static void ClearTextFocus()
        {
            if (Event.current != null)
            {
                GUI.FocusControl(null);
            }
        }

        private void ExitCurrentGui()
        {
            ClearTextFocus();
            Repaint();
            if (Event.current != null)
            {
                GUIUtility.ExitGUI();
            }
        }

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
            ExitCurrentGui();
        }
    }
}
