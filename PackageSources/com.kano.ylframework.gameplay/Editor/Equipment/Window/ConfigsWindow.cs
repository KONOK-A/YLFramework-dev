using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Equipment;
using YLFramework.Foundation;

#if UNITY_6000_2_OR_NEWER
using TreeViewState = UnityEditor.IMGUI.Controls.TreeViewState<int>;
#else
using TreeViewState = UnityEditor.IMGUI.Controls.TreeViewState;
#endif

namespace YLFramework.Editor.Equipment
{
    /// <summary>在列表和详情中维护装备配表，运行或切换 PlayMode 时禁用作者修改入口。</summary>
    public sealed partial class ConfigsWindow : SplitWindow
    {
        private const string SelectionKey = "YLFramework.Equipment.SelectedConfig";

        [SerializeField] private EquipmentsConfig currentEquipmentConfig;
        [SerializeField] private TreeViewState state = new();
        [SerializeField] private bool showDetails;

        private GameplayWindowView _view;
        private ListView _list;
        private YLEditorEntries<EquipmentConfigData> _entries;
        private EquipmentConfigData _detail;
        private DomainFields _fields;
        private EquipmentRowState[] _rows = Array.Empty<EquipmentRowState>();
        private int _detailVersion;
        private Action _refreshSource;
        private TextField _editingAddress;
        private int? _pendingSelection;
        private bool _isChangingMode;

        private bool CanWrite => !_isChangingMode && !EditorApplication.isPlayingOrWillChangePlaymode;
        private bool CanEditTable() => CanWrite && DomainRootInspectorGUI.CanEdit(currentEquipmentConfig);

        [MenuItem("YLFramework/玩法/装备配置", false, 36)]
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
            titleContent = new GUIContent("YL 装备配置");
            minSize = new Vector2(300, 240);
            Undo.undoRedoPerformed += HandleUndo;
            EditorApplication.playModeStateChanged += HandlePlayMode;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= HandleUndo;
            EditorApplication.playModeStateChanged -= HandlePlayMode;
            ReleaseView();
        }

        private void CreateGUI()
        {
            if (!currentEquipmentConfig)
            {
                currentEquipmentConfig = FindRememberedTable();
            }
            BuildView();
        }

        /// <summary>在双栏布局下按已保存的分栏比例同步列表宽度，拖动分隔条时保留当前预览。</summary>
        protected override void OnGUI() => _view?.Split.SyncRatio();

        private void HandlePlayMode(PlayModeStateChange change)
        {
            _isChangingMode = change is PlayModeStateChange.ExitingEditMode or PlayModeStateChange.ExitingPlayMode;
            if (_view != null)
            {
                BuildView();
            }
        }

        private void HandleUndo()
        {
            if (_entries != null && currentEquipmentConfig)
            {
                currentEquipmentConfig.ClearCache();
                ReleaseDetail();
                RefreshList();
            }
        }

        private void OnProjectChange()
        {
            if (_view == null)
            {
                return;
            }
            if (!currentEquipmentConfig)
            {
                SetCurrentConfigs(FindRememberedTable());
                return;
            }
            OnInspectorUpdate();
        }

        // 其他 Inspector 可以在不替换列表引用的情况下修改定义。仅刷新发生变化的投影和当前详情。
        private void OnInspectorUpdate()
        {
            if (_entries == null || !currentEquipmentConfig)
            {
                return;
            }

            var entries = currentEquipmentConfig.Equipments;
            if (!_entries.IsCurrent() || _rows.Length != entries.Count)
            {
                RefreshList();
                return;
            }
            // 外部保存还可能改变列表快照或脏计数。延迟输入提交前只同步来源，避免重建销毁草稿。
            if (_detail && _editingAddress != null && _editingAddress.text != _editingAddress.value)
            {
                _refreshSource?.Invoke();
                return;
            }
            for (int i = 0; i < entries.Count; i++)
            {
                if (!_rows[i].Matches(entries[i]))
                {
                    if (_detail && entries[i] == _detail)
                    {
                        ReleaseDetail();
                    }
                    RefreshList();
                    return;
                }
            }
            if (_detail && _detailVersion != EditorUtility.GetDirtyCount(_detail))
            {
                ReleaseDetail();
                UpdateSelection();
            }
            // 原生 Inspector 可在两次轮询间修改并保存来源，使脏计数恢复原值。
            _refreshSource?.Invoke();
            _view.UpdateDirtyState(HasUnsavedChanges(_detail));
        }

        private static EquipmentsConfig FindRememberedTable()
        {
            // 旧版使用全局偏好。保留首次读取，新的配表选择由当前工程记住。
            string guid = EditorUserSettings.GetConfigValue(SelectionKey);
            if (string.IsNullOrEmpty(guid))
            {
                guid = EditorPrefs.GetString(SelectionKey);
            }
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var root = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<EquipmentsConfig>(path);
            return root ? root : EquipmentsConfigController.GetAllEquipmentsConfig().FirstOrDefault();
        }

        private void ReleaseView()
        {
            ReleaseDetail();
            if (_entries != null)
            {
                state.scrollPos = _list.Q<ScrollView>().scrollOffset;
                _entries.Reordered -= HandleReorder;
                _list.selectionChanged -= HandleSelection;
                _list.itemsChosen -= HandleChosen;
                _entries.Dispose();
                _entries = null;
                _list = null;
            }
            _rows = Array.Empty<EquipmentRowState>();
            _view = null;
        }

        private void ReleaseDetail()
        {
            _refreshSource = null;
            _editingAddress = null;
            _fields?.Dispose();
            _fields = null;
            _detail = null;
        }

        /// <summary>切换配表并重建选择状态。传入 null 清空当前配表。</summary>
        /// <param name="root">目标源配表。有效资产的 GUID 会保存为当前工程的上次选择。</param>
        public void SetCurrentConfigs(EquipmentsConfig root)
        {
            if (_view != null && !_view.CommitFields())
            {
                return;
            }
            bool mounted = _view != null;
            ReleaseView();
            currentEquipmentConfig = root;
            _pendingSelection = null;
            showDetails = false;
            state = new TreeViewState();
            if (root)
            {
                string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(root));
                if (!string.IsNullOrEmpty(guid) && EditorUserSettings.GetConfigValue(SelectionKey) != guid)
                {
                    EditorUserSettings.SetConfigValue(SelectionKey, guid);
                }
            }
            if (mounted)
            {
                BuildView();
            }
        }

        private void BuildView()
        {
            var selected = _entries?.IsCurrent() == true ? _entries.Selection : null;
            ReleaseView();
            _view = new GameplayWindowView(this, "装备", showDetails, value => showDetails = value);
            var table = currentEquipmentConfig;
            if (!table)
            {
                if (CanWrite)
                {
                    _view.ShowEmpty("尚未创建装备配表", "新建配表", CreateRoot);
                }
                else
                {
                    _view.ShowEmpty("尚无装备配表。退出运行模式后可新建。");
                }
                return;
            }

            _view.AddTableToolbar(table, EquipmentsConfigController.GetAllEquipmentsConfig,
                root => string.IsNullOrWhiteSpace(root.displayName) ? root.name : root.displayName,
                SetCurrentConfigs, CreateRoot, RefreshEntries, () => CanWrite,
                refreshTooltip: "扫描当前配表目录，并修正和保存项目内所有装备表的脚本绑定。");
            _view.AddListTools(state.searchString, Filter, ShowCreateMenu);
            _list = _view.AddEntryList(ShowContextMenu);
            _list.bindItem = BindRow;
            _entries = new YLEditorEntries<EquipmentConfigData>(_list, table, () => table.Equipments, CanEditTable);
            _entries.Reordered += HandleReorder;
            _list.selectionChanged += HandleSelection;
            _list.itemsChosen += HandleChosen;

            // 旧树的普通行 ID 是实例标识，空槽或重复引用的临时编号不能跨会话解析。
            var scroll = state.scrollPos;
            var slots = selected ?? RestoreSlots(table.Equipments);
            RefreshList(slots);
            if (_pendingSelection is int id)
            {
                _pendingSelection = null;
                SetSelection(id);
            }
            else if (scroll != Vector2.zero)
            {
                var list = _list;
                list.schedule.Execute(() => list.Q<ScrollView>().scrollOffset = scroll);
            }
        }

        private int[] RestoreSlots(List<EquipmentConfigData> rows)
        {
            var ids = new HashSet<int>(state.selectedIDs);
            var slots = new Dictionary<int, int>();
            for (int i = 0; i < rows.Count && ids.Count > 0; i++)
            {
                if (!rows[i])
                {
                    continue;
                }
                int id = rows[i].GetInstanceID();
                if (ids.Contains(id) && !slots.TryAdd(id, i))
                {
                    slots[id] = -1;
                }
            }
            return slots.Values.Where(i => i >= 0).ToArray();
        }

        /// <summary>清除搜索并定位到第一个命中的装备定义，无配表时不操作。</summary>
        /// <param name="id">当前表内的装备业务 ID，未匹配时清空选择。</param>
        public void SetSelection(int id)
        {
            if (!currentEquipmentConfig)
            {
                return;
            }
            if (_entries == null)
            {
                _pendingSelection = id;
                return;
            }
            if (_view.CommitFields())
            {
                int slot = currentEquipmentConfig.Equipments.FindIndex(item => item && item.id == id);
                SelectAndReveal(new[] { slot });
            }
        }

        private void SelectAndReveal(IEnumerable<int> slots)
        {
            _view.SetSearch("");
            state.searchString = "";
            RefreshList(slots);
            if (_list.selectedIndex >= 0)
            {
                _list.ScrollToItem(_list.selectedIndex);
            }
            if (_detail)
            {
                _view.ShowDetails(true);
            }
        }

        private void HandleReorder()
        {
            currentEquipmentConfig.ClearCache();
            RefreshList();
        }

        private void Filter(string query)
        {
            state.searchString = query;
            RefreshList();
        }

        private bool Matches(EquipmentConfigData data)
        {
            string query = state.searchString;
            return string.IsNullOrEmpty(query) || (data ? data.id + "  " + data.equipmentName : "（缺失）")
                .IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void RefreshList(IEnumerable<int> slots = null)
        {
            var items = currentEquipmentConfig.Equipments;
            _rows = items.Select(item => new EquipmentRowState(item)).ToArray();
            _entries.Refresh(Matches);
            if (slots != null)
            {
                _entries.SetSelection(slots);
            }
            bool writable = CanEditTable();
            _view.CreateButton.SetEnabled(writable);
            _view.CreateButton.tooltip = writable ? "新建装备" : "当前配表只读";
            bool empty = _entries.VisibleSlots.Count == 0;
            _list.style.display = empty ? DisplayStyle.None : DisplayStyle.Flex;
            if (!empty)
            {
                _view.SetListEmpty(null);
            }
            else if (!string.IsNullOrEmpty(state.searchString))
            {
                _view.SetListEmpty("没有匹配的装备", "清除搜索", _ => _view.Search.value = "");
            }
            else
            {
                _view.SetListEmpty("配表中还没有装备", "新建装备", writable ? ShowCreateMenu : null);
            }
            UpdateSelection();
        }

        private void BindRow(VisualElement element, int index)
        {
            var row = (GameplayEntryRow)element;
            int slot = _entries.VisibleSlots[index];
            if (!currentEquipmentConfig || slot >= currentEquipmentConfig.Equipments.Count)
            {
                row.Unbind();
                return;
            }
            var data = currentEquipmentConfig.Equipments[slot];
            if (!data)
            {
                row.Bind(slot, default, "—", "（缺失）", "这条装备引用已失效");
                return;
            }
            var icon = GameplayWindowGUI.GetIcon(data.icon?.projectName, data.icon?.iconName);
            row.Bind(slot, icon, data.id.ToString(), EquipmentListTree.DisplayName(data), data.description);
        }

        private void HandleSelection(IEnumerable<object> _) => UpdateSelection();

        private void HandleChosen(IEnumerable<object> _)
        {
            if (_detail && _entries.IsCurrent())
            {
                _view.ShowDetails(true);
            }
        }

        private bool HasUnsavedChanges(EquipmentConfigData entry)
        {
            return CanWrite && (EditorUtility.IsDirty(currentEquipmentConfig) || (entry && EditorUtility.IsDirty(entry)));
        }

        private void UpdateStatus(EquipmentConfigData entry)
        {
            string count = string.IsNullOrEmpty(state.searchString) ? $"共 {currentEquipmentConfig.Equipments.Count} 项"
                : $"匹配 {_entries.VisibleSlots.Count} / {currentEquipmentConfig.Equipments.Count} 项";
            string status = CanWrite ? "" : "    ·    运行期间只读";
            _view.ShowStatus($"{count}    ·    已选择 {_entries.VisibleSelection.Count} 项{status}", HasUnsavedChanges(entry));
        }

        private void UpdateSelection()
        {
            if (_entries?.IsCurrent() != true)
            {
                return;
            }
            var items = currentEquipmentConfig.Equipments;
            state.selectedIDs = _entries.Selection.Where(i => items[i]).Select(i => items[i].GetInstanceID()).ToList();
            var selected = _entries.VisibleSelection;
            var data = selected.Count == 1 ? items[selected[0]] : null;
            UpdateStatus(data);
            if (!data)
            {
                ReleaseDetail();
                _view.ShowPlaceholder(selected.Count switch
                {
                    0 => "请选择要编辑的装备",
                    1 => "这条装备引用已失效",
                    _ => $"已选择 {selected.Count} 项装备，请选择单个条目进行编辑"
                });
                return;
            }
            string title = EquipmentListTree.DisplayName(data);
            if (_detail == data)
            {
                _view.UpdateTitle(title, $"ID {data.id}");
                return;
            }
            ReleaseDetail();
            _detail = data;
            _detailVersion = EditorUtility.GetDirtyCount(data);
            _view.ShowEntry(title, $"ID {data.id}", data);
            BuildFields(data);
        }

        private void BuildFields(EquipmentConfigData data)
        {
            var properties = _view.Details;
            properties.SetEnabled(CanEditTable() && DomainRootInspectorGUI.CanEdit(data));
            var prefab = new VisualElement { name = "equipment-prefab-source" };
            var script = new VisualElement { name = "equipment-script-source" };
            _fields = new DomainFields(data, Changed, currentEquipmentConfig);
            var basic = _fields.AddSection(properties, "基础信息", nameof(data.equipmentName), nameof(data.id),
                nameof(data.parent), nameof(data.icon), nameof(data.description), "m_Script");
            basic.Q<ObjectField>("domain-m_Script").label = "配置类型";
            var source = _fields.AddSection(properties, "来源设置", nameof(data.equipmentType));
            source.Add(prefab);
            _fields.AddField(prefab, nameof(data.projectName));
            _fields.AddField(prefab, nameof(data.assetName));
            WatchAddress(prefab, nameof(data.projectName), () => data.projectName);
            WatchAddress(prefab, nameof(data.assetName), () => data.assetName);
            var hint = new Label("Prefab 根节点须有且仅有一个 IEquipment。运行前请初始化 ResourceSystem。");
            hint.AddToClassList("yl-card-copy");
            prefab.Add(hint);
            source.Add(script);
            _fields.AddSpecial(script, nameof(data.equipmentClassFullName), (parent, _) => AddScriptChoice(parent, data));
            ShowSource();
            _fields.AddCustomFields(properties);

            void ShowSource()
            {
                prefab.style.display = data.equipmentType == EquipmentType.Asset ? DisplayStyle.Flex : DisplayStyle.None;
                script.style.display = data.equipmentType == EquipmentType.Script ? DisplayStyle.Flex : DisplayStyle.None;
            }

            void Changed(string path, bool reload)
            {
                if (_detail != data || _entries?.IsCurrent() != true || _entries.VisibleSelection.Count != 1)
                {
                    return;
                }
                _detailVersion = EditorUtility.GetDirtyCount(data);
                if (path == nameof(data.equipmentType))
                {
                    ShowSource();
                }
                // 名称或 ID 离开筛选时只重绑列表，不重建正在输入的字段。
                bool reveal = !Matches(data);
                if (reveal)
                {
                    _entries.SetSelection(_entries.VisibleSelection);
                    _view.SetSearch("");
                    state.searchString = "";
                }
                if (reload || reveal || !_rows[_entries.VisibleSelection[0]].Matches(data))
                {
                    RefreshList();
                }
                if (reveal)
                {
                    _list.ScrollToItem(_list.selectedIndex);
                }
            }
        }

        private void WatchAddress(VisualElement parent, string path, Func<string> read)
        {
            var field = parent.Q<TextField>("domain-" + path);
            if (field == null)
            {
                return;
            }
            field.RegisterCallback<FocusInEvent>(_ => _editingAddress = field);
            field.RegisterCallback<FocusOutEvent>(_ =>
            {
                if (_editingAddress == field)
                {
                    _editingAddress = null;
                }
            });
            var issue = parent.Q<Label>(field.name + "-error");
            const string Conflict = "其他位置已修改此值。当前输入不会覆盖外部修改，请核对后重试。";
            _refreshSource += () =>
            {
                string current = read() ?? "";
                if (current != field.value && field.text != field.value)
                {
                    // 保留键入中的延迟文本，实际提交仍由 DomainFields 核对原值。
                    if (issue.text != Conflict)
                    {
                        YLEditorForm.SetIssue(issue, Conflict);
                    }
                    return;
                }
                if (issue.text == Conflict)
                {
                    YLEditorForm.SetIssue(issue, null);
                }
                if (current != field.value)
                {
                    field.SetValueWithoutNotify(current);
                }
            };
        }

        private void AddScriptChoice(VisualElement parent, EquipmentConfigData data)
        {
            var row = new VisualElement();
            row.AddToClassList("yl-form-row");
            row.AddToClassList("yl-form-next");
            parent.Add(row);
            var picker = new Button { name = "domain-equipmentClassFullName", enableRichText = false };
            picker.AddToClassList("gameplay-script-choice");
            picker.style.flexGrow = 1;
            picker.style.flexShrink = 1;
            picker.style.minWidth = 0;
            picker.style.overflow = Overflow.Hidden;
            picker.style.textOverflow = TextOverflow.Ellipsis;
            YLEditorMenu.BindTrigger(picker);
            row.Add(picker);
            var open = new Button(() => DomainRootInspectorGUI.OpenAsset(data.equipmentClassGuid)) { text = "打开" };
            var locate = new Button(() => DomainRootInspectorGUI.SelectAsset(data.equipmentClassGuid)) { text = "定位" };
            row.Add(open);
            row.Add(locate);
            var warning = YLEditorForm.AddIssue(parent, "equipment-class-warning");
            (string Name, string Guid) displayed = default;
            Refresh();
            _refreshSource += () =>
            {
                if (displayed != (data.equipmentClassFullName, data.equipmentClassGuid))
                {
                    Refresh();
                }
            };

            void Refresh()
            {
                displayed = (data.equipmentClassFullName, data.equipmentClassGuid);
                string fullName = data.equipmentClassFullName;
                var type = AssemblyTool.GetType(fullName);
                picker.text = type != null ? YLEditorPicker.ShortTypeName(type, CustomEquipmentConfigDataClassGui.Candidates()) :
                    string.IsNullOrEmpty(fullName) ? "选择装备类" : "装备类未找到";
                picker.tooltip = string.IsNullOrEmpty(fullName) ? "选择可实例化的 IEquipment 类型。" : fullName;
                string guid = data.equipmentClassGuid;
                var script = AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(guid));
                open.SetEnabled(script);
                locate.SetEnabled(script);
                open.tooltip = script ? "打开装备脚本" : "无可用装备脚本";
                locate.tooltip = script ? "定位脚本 · " + AssetDatabase.GetAssetPath(script) : "无可用装备脚本";
                var message = !ScriptBindController.IsEquipmentType(type) ? "请选择有 public 无参构造函数的 IEquipment 类。" :
                    !string.IsNullOrEmpty(guid) && !script ? "装备脚本 GUID 失效，请重新选择。" : null;
                YLEditorForm.SetIssue(warning, message);
            }

            picker.clicked += () =>
            {
                if (!CanEditTable() || data != _detail)
                {
                    return;
                }
                string previous = data.equipmentClassFullName;
                string previousGuid = data.equipmentClassGuid;
                var menu = new YLEditorMenu();
                var choices = CustomEquipmentConfigDataClassGui.Candidates();
                foreach (var type in choices)
                {
                    menu.Add(type.FullName, () =>
                    {
                        if (CanEditTable() && data && _detail == data && _entries.IsCurrent() &&
                            data.equipmentClassFullName == previous && data.equipmentClassGuid == previousGuid &&
                            CustomEquipmentConfigDataClassGui.BindType(data, type))
                        {
                            _detailVersion = EditorUtility.GetDirtyCount(data);
                            Refresh();
                        }
                    }, isChecked: previous == type.FullName);
                }
                if (choices.Length == 0)
                {
                    menu.Add("没有可用的 IEquipment 实现类", null, "请检查类型是否可实例化。");
                }
                menu.Open(picker);
            };
        }
    }
}
