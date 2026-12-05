using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using YLFramework.DataAssets;
using YLFramework.Editor.Common;

namespace YLFramework.Editor.DataAssets
{
    /// <summary>在同一窗口浏览条目、编辑配表设置并定位数据诊断。</summary>
    public sealed class ConfigsWindow : SplitWindow
    {
        private const float NarrowWidth = 640;
        private const float ToolbarHeight = 32;
        private const float ControlHeight = 20;
        private const float FooterHeight = 22;
        private const float ListMinWidth = 240;
        private const float DetailsMinWidth = 350;
        private const float DividerWidth = 8;
        private const float Inset = 8;
        private const string FinishTextEditingCommand = "YLDataAssetsFinishTextEditing";

        private enum Page
        {
            Entries,
            Details,
            Settings
        }

        private static readonly string[] _wideTabs = { "条目详情", "配表设置" };
        private static readonly string[] _narrowTabs = { "条目", "详情", "配表设置" };

        [SerializeField] private ScriptableObjectConfigs current;
        [SerializeField] private TreeViewState treeState = new TreeViewState();
        [SerializeField] private Page page;
        private ScriptableObjectConfigs _nextRoot;
        private bool _rootChangePending;
        private bool _viewChangePending;
        private Page? _nextPage;
        private ScriptableObjectListTree _tree;
        private ScriptableObjectData _selected;
        private UnityEditor.Editor _dataEditor;
        private SerializedObject _readOnlyFields;
        private SerializedObject _rootFields;
        private bool _canEditSelection;
        private bool _showReadOnlyBasic = true;
        private bool _showReadOnlyCustom = true;
        private int _selectionCount;
        private int _selectedSlot = -1;
        private bool _selectionPending = true;
        private bool _refreshPending = true;

        private readonly HashSet<int> _observedAssets = new HashSet<int>();
        private IReadOnlyList<DataAssetDiagnostic> _diagnostics = Array.Empty<DataAssetDiagnostic>();
        private bool _canEditRoot;
        private bool _hasUnsavedChanges;
        private string _createIssue;
        private SearchField _searchField;
        private Vector2 _detailScroll;
        private Vector2 _settingsScroll;
        private bool _scrollToDiagnostics;
        private float _dividerDragOffset;
        private GUIStyle _toolbarStyle;
        private GUIStyle _popupStyle;
        private GUIStyle _detailTitleStyle;

        /// <summary>按工程路径隔离当前配表的本机偏好键。</summary>
        private static string PreferenceKey => "YLFramework.DataAssets.SelectedRoot." + Hash128.Compute(Application.dataPath);

        private static Color SeparatorColor => EditorGUIUtility.isProSkin
            ? new Color(0, 0, 0, 0.45f)
            : new Color(0, 0, 0, 0.2f);

        private bool SearchHasFocus => (position.width >= NarrowWidth || page == Page.Entries) &&
            _searchField?.HasFocus() == true;

        private static bool IsEditingText => GUIUtility.keyboardControl != 0 && EditorGUIUtility.editingTextField;

        private bool CanSave => _canEditRoot && (_hasUnsavedChanges || (IsEditingText && !SearchHasFocus));

        /// <summary>新建独立窗口，并恢复本工程记住的配表。</summary>
        [MenuItem("YLFramework/数据/通用数据配置", false, 30)]
        public static void Open() => CreateWindow<ConfigsWindow>().Show();

        /// <summary>打开现有或新建的窗口，并切换到指定配表。</summary>
        public static void Open(ScriptableObjectConfigs root)
        {
            var window = GetWindow<ConfigsWindow>();
            window.SetCurrentConfigs(root);
            window.Show();
        }

        private void OnEnable()
        {
            titleContent = new GUIContent("YL 通用数据配置");
            minSize = new Vector2(480, 320);
            if (!current)
            {
                string path = AssetDatabase.GUIDToAssetPath(EditorPrefs.GetString(PreferenceKey, string.Empty));
                current = AssetDatabase.LoadAssetAtPath<ScriptableObjectConfigs>(path);
            }
            treeState ??= new TreeViewState();
            Undo.undoRedoPerformed += RequestRefresh;
            EditorApplication.projectChanged += RequestRefresh;
            ObjectChangeEvents.changesPublished += OnAssetChanges;
            RequestRefresh();
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= RequestRefresh;
            EditorApplication.projectChanged -= RequestRefresh;
            ObjectChangeEvents.changesPublished -= OnAssetChanges;
            EditorApplication.delayCall -= FinishViewChange;
            _viewChangePending = false;
            if (current)
            {
                EditorPrefs.SetString(PreferenceKey, AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(current)));
            }
            ReleaseEditors();
        }

        /// <summary>切换配表并重置其搜索与条目选择。</summary>
        public void SetCurrentConfigs(ScriptableObjectConfigs root)
        {
            if (!_rootChangePending && ReferenceEquals(current, root))
            {
                return;
            }

            if (_rootFields == null)
            {
                ApplyCurrentConfigs(root);
                return;
            }
            _nextRoot = root;
            _rootChangePending = true;
            DeferViewChange();
        }

        private void ApplyCurrentConfigs(ScriptableObjectConfigs root)
        {
            ReleaseEditors();
            current = root;
            treeState = new TreeViewState();
            _settingsScroll = Vector2.zero;
            _scrollToDiagnostics = false;
            page = Page.Entries;
            _nextPage = null;
            _nextRoot = null;
            _rootChangePending = false;
            _diagnostics = Array.Empty<DataAssetDiagnostic>();
            _hasUnsavedChanges = false;
            RequestRefresh();
        }

        private void ReleaseEditors()
        {
            _tree?.Dispose();
            _tree = null;
            _rootFields?.Dispose();
            _rootFields = null;
            _observedAssets.Clear();
            ReleaseEntryEditor();
            _selected = null;
            _selectedSlot = -1;
            _selectionCount = 0;
            _selectionPending = true;
        }

        private void ReleaseEntryEditor()
        {
            if (_dataEditor)
            {
                DestroyImmediate(_dataEditor);
            }
            _dataEditor = null;
            _readOnlyFields?.Dispose();
            _readOnlyFields = null;
        }

        private void RequestRefresh()
        {
            _refreshPending = true;
            if (this)
            {
                Repaint();
            }
        }

        private void RequestSelection()
        {
            _selectionPending = true;
            Repaint();
        }

        private void OnAssetChanges(ref ObjectChangeEventStream stream)
        {
            for (var index = 0; index < stream.length; index++)
            {
                if (stream.GetEventType(index) != ObjectChangeKind.ChangeAssetObjectProperties)
                {
                    continue;
                }
                stream.GetChangeAssetObjectPropertiesEvent(index, out var change);
                if (_observedAssets.Contains(change.instanceId))
                {
                    RequestRefresh();
                    return;
                }
            }
        }

        private void ObserveCurrentAssets()
        {
            _observedAssets.Clear();
            _observedAssets.Add(current.GetInstanceID());
            if (current.configs == null)
            {
                return;
            }
            foreach (var item in current.configs)
            {
                if (item)
                {
                    _observedAssets.Add(item.GetInstanceID());
                }
            }
        }

        // 在 Layout 中切换页签与编辑目标，避免一个 IMGUI 事件在两个不同目标上布局。
        private void UpdateLayoutState()
        {
            if (_viewChangePending)
            {
                return;
            }
            if (_rootChangePending)
            {
                ApplyCurrentConfigs(_nextRoot);
            }
            if (_nextPage.HasValue)
            {
                page = _nextPage.Value;
                _nextPage = null;
            }
            if (!current)
            {
                if (_rootFields != null || _tree != null)
                {
                    ReleaseEditors();
                }
                _diagnostics = Array.Empty<DataAssetDiagnostic>();
                _canEditRoot = false;
                _hasUnsavedChanges = false;
                return;
            }

            _canEditRoot = ScriptableObjectConfigsController.CanEditRoot(current);
            _rootFields ??= new SerializedObject(current);
            if (current.configs == null)
            {
                if (_tree != null)
                {
                    _tree.Dispose();
                    _tree = null;
                    _selectionPending = true;
                }
            }
            else if (_tree == null)
            {
                _tree = new ScriptableObjectListTree(current, treeState);
                _tree.Selected = _ => RequestSelection();
                _tree.SearchUpdated = RequestSelection;
                _tree.Changed = RequestRefresh;
                _tree.OpenDetails = () => OpenPage(Page.Details);
                _refreshPending = true;
            }

            if (_refreshPending)
            {
                _refreshPending = false;
                current.ClearCache();
                _tree?.RefreshKeepingSelection();
                ObserveCurrentAssets();
                _diagnostics = ScriptableObjectConfigsController.Validate(current);
                _createIssue = GetCreateIssue();
            }
            UpdateSelection();
            _hasUnsavedChanges = EditorUtility.IsDirty(current) ||
                current.configs?.Any(item => item && EditorUtility.IsDirty(item) &&
                    ScriptableObjectConfigsController.IsOwned(current, item)) == true;
        }

        private string GetCreateIssue()
        {
            if (!_canEditRoot)
            {
                return "当前配表只读";
            }
            if (current.configs == null)
            {
                return "请先初始化条目列表";
            }
            try
            {
                return ScriptableObjectConfigsController.GetDataTypes(current).Count == 0
                    ? "当前绑定没有可创建的具体类型"
                    : null;
            }
            catch (InvalidOperationException)
            {
                return "请在配表设置中修复类型绑定";
            }
        }

        private void UpdateSelection()
        {
            if (!_selectionPending && _canEditSelection == CanEditEntry(_selected))
            {
                return;
            }
            var selection = _tree?.GetVisibleSelection();
            int count = selection?.Count ?? 0;
            int slot = count == 1 ? selection[0] - 1 : -1;
            var data = slot >= 0 ? _tree.GetData(slot + 1) : null;
            if (!data)
            {
                data = null;
            }
            bool canEdit = CanEditEntry(data);
            bool changesTarget = !ReferenceEquals(_selected, data) || _canEditSelection != canEdit;
            if (changesTarget && _selected && !SearchHasFocus && IsEditingText)
            {
                _selectionPending = true;
                DeferViewChange();
                return;
            }
            _selectionPending = false;
            _selectionCount = count;
            _selectedSlot = slot;
            if (!changesTarget)
            {
                return;
            }
            ReleaseEntryEditor();
            _selected = data;
            _canEditSelection = canEdit;
            _detailScroll = Vector2.zero;
            _showReadOnlyBasic = true;
            _showReadOnlyCustom = true;
            if (canEdit)
            {
                _dataEditor = UnityEditor.Editor.CreateEditor(data);
            }
        }

        private void DeferViewChange()
        {
            if (_viewChangePending)
            {
                return;
            }
            // 延迟字段用嵌套 IMGUI 命令提交失焦输入，命令结束前必须保留原目标和布局。
            _viewChangePending = true;
            EditorApplication.delayCall += FinishViewChange;
        }

        private void FinishViewChange()
        {
            if (!this)
            {
                return;
            }
            try
            {
                SendEvent(EditorGUIUtility.CommandEvent(FinishTextEditingCommand));
            }
            finally
            {
                _viewChangePending = false;
                Repaint();
            }
        }

        private static void FinishTextEditing()
        {
            if (IsEditingText)
            {
                GUI.FocusControl(null);
            }
        }

        private bool CanEditEntry(ScriptableObjectData data) =>
            _canEditRoot && data && ScriptableObjectConfigsController.IsOwned(current, data);

        protected override void OnGUI()
        {
            var evt = Event.current;
            if (evt.type == EventType.ExecuteCommand && evt.commandName == FinishTextEditingCommand)
            {
                if (_rootChangePending || _nextPage.HasValue || !SearchHasFocus)
                {
                    FinishTextEditing();
                }
                evt.Use();
            }
            if (evt.type == EventType.Layout)
            {
                UpdateLayoutState();
            }
            float width = position.width;
            float height = position.height;
            DrawToolbar(width);
            var body = new Rect(0, ToolbarHeight, width, Mathf.Max(0, height - ToolbarHeight - FooterHeight));
            if (!current || _rootFields == null)
            {
                DrawEmpty(body, "请在顶栏选择或新建配表");
            }
            else if (width < NarrowWidth)
            {
                DrawNarrow(body);
            }
            else
            {
                DrawSplit(body);
            }
            DrawFooter(width, height);
        }

        private void DrawToolbar(float width)
        {
            _toolbarStyle ??= new GUIStyle(EditorStyles.toolbar) { fixedHeight = 0 };
            _popupStyle ??= new GUIStyle(EditorStyles.popup) { fixedHeight = 0 };
            GUI.Box(new Rect(0, 0, width, ToolbarHeight), GUIContent.none, _toolbarStyle);

            const float LabelWidth = 34;
            const float ActionGap = 6;
            const float ShortActionWidth = 48;
            const float CreateWidth = 74;
            const float ActionsWidth = ShortActionWidth * 2 + CreateWidth + ActionGap * 3;
            bool compact = width < 340;
            var tag = new Rect(Inset, 6, LabelWidth, ControlHeight);
            GUI.Label(tag, "配表", EditorStyles.boldLabel);
            var chooser = new Rect(tag.xMax, tag.y,
                Mathf.Max(0, width - Inset - tag.xMax - (compact ? 0 : ActionsWidth)), ControlHeight);
            var label = current
                ? new GUIContent(TableName(current), AssetDatabase.GetAssetPath(current))
                : new GUIContent("选择配表");
            if (EditorGUI.DropdownButton(chooser, label, FocusType.Keyboard, _popupStyle))
            {
                OpenTableMenu(chooser, compact);
            }
            if (compact)
            {
                return;
            }
            var locate = new Rect(chooser.xMax + ActionGap, tag.y, ShortActionWidth, ControlHeight);
            using (new EditorGUI.DisabledScope(!current))
            {
                if (GUI.Button(locate, new GUIContent("定位", "在 Project 中定位当前配表")))
                {
                    EditorGUIUtility.PingObject(current);
                }
            }
            var create = new Rect(locate.xMax + ActionGap, tag.y, CreateWidth, ControlHeight);
            if (GUI.Button(create, "新建配表"))
            {
                CreateRoot();
                GUIUtility.ExitGUI();
            }
            var save = new Rect(create.xMax + ActionGap, tag.y, ShortActionWidth, ControlHeight);
            using (new EditorGUI.DisabledScope(!CanSave))
            {
                if (GUI.Button(save, new GUIContent("保存", "保存当前配表及其自有条目")))
                {
                    SaveRoot();
                }
            }
        }

        private static string TableName(ScriptableObjectConfigs root) =>
            string.IsNullOrWhiteSpace(root.displayName) ? root.name : root.displayName;

        private void OpenTableMenu(Rect anchor, bool compact)
        {
            var menu = new GenericMenu();
            var roots = ScriptableObjectConfigsController.GetAllConfigs();
            foreach (var root in roots)
            {
                if (!root)
                {
                    continue;
                }
                string label = $"{TableName(root)}    {AssetDatabase.GetAssetPath(root)}".Replace('/', '／');
                menu.AddItem(new GUIContent(label), current == root, () => SetCurrentConfigs(root));
            }
            if (roots.Count == 0)
            {
                menu.AddDisabledItem(new GUIContent("没有可选的配表"));
            }
            if (compact)
            {
                menu.AddSeparator(string.Empty);
                if (current)
                {
                    menu.AddItem(new GUIContent("定位当前配表"), false, () => EditorGUIUtility.PingObject(current));
                }
                menu.AddItem(new GUIContent("新建配表"), false, CreateRoot);
                if (CanSave)
                {
                    menu.AddItem(new GUIContent("保存"), false, SaveRoot);
                }
            }
            menu.DropDown(anchor);
        }

        private void DrawNarrow(Rect body)
        {
            int next = GUI.Toolbar(new Rect(Inset, body.y + 4, Mathf.Max(0, body.width - Inset * 2), 22),
                (int)page, _narrowTabs);
            if (next != (int)page)
            {
                OpenPage((Page)next);
            }
            body.yMin = Mathf.Min(body.yMax, body.y + 30);
            if (page == Page.Entries)
            {
                DrawGuiLeft(body);
            }
            else
            {
                DrawRightContent(body);
            }
        }

        private void DrawSplit(Rect body)
        {
            float split = Mathf.Clamp(Mathf.Round(body.width * horizontalSplitPercent), ListMinWidth,
                body.width - DetailsMinWidth - DividerWidth);
            DrawDivider(new Rect(split, body.y, DividerWidth, body.height));
            DrawGuiLeft(new Rect(0, body.y, split, body.height));
            DrawGuiRight(new Rect(split + DividerWidth, body.y, body.width - split - DividerWidth, body.height));
        }

        private void DrawDivider(Rect divider)
        {
            int control = GUIUtility.GetControlID(FocusType.Passive, divider);
            var evt = Event.current;
            EditorGUIUtility.AddCursorRect(divider, MouseCursor.ResizeHorizontal);
            switch (evt.GetTypeForControl(control))
            {
                case EventType.MouseDown when evt.button == 0 && divider.Contains(evt.mousePosition):
                    GUIUtility.hotControl = control;
                    _dividerDragOffset = evt.mousePosition.x - divider.x;
                    evt.Use();
                    break;
                case EventType.MouseDrag when GUIUtility.hotControl == control:
                    horizontalSplitPercent = Mathf.Clamp(evt.mousePosition.x - _dividerDragOffset,
                        ListMinWidth, position.width - DetailsMinWidth - DividerWidth) / position.width;
                    evt.Use();
                    Repaint();
                    break;
                case EventType.MouseUp when GUIUtility.hotControl == control:
                    GUIUtility.hotControl = 0;
                    evt.Use();
                    break;
                case EventType.Repaint:
                    var color = GUIUtility.hotControl == control ? GUI.skin.settings.selectionColor : SeparatorColor;
                    EditorGUI.DrawRect(new Rect(divider.center.x, divider.y, 1, divider.height), color);
                    break;
            }
        }

        protected override void DrawGuiLeft(Rect rect)
        {
            if (_tree == null)
            {
                DrawEmpty(rect, "配表缺少条目列表", "配表设置", () => OpenPage(Page.Settings));
                return;
            }

            float width = Mathf.Max(0, rect.width - Inset * 2);
            var search = new Rect(rect.x + Inset, rect.y + 8, width, 20);
            _searchField ??= new SearchField();
            _tree.searchString = _searchField.OnGUI(search, _tree.searchString);
            if (!_tree.hasSearch && !_searchField.HasFocus())
            {
                GUI.Label(new Rect(search.x + 18, search.y, Mathf.Max(0, search.width - 36), 18),
                    "搜索名称或 ID", EditorStyles.centeredGreyMiniLabel);
            }

            var create = new Rect(search.x, search.yMax + 5, width, 24);
            using (new EditorGUI.DisabledScope(!_canEditRoot || _createIssue != null))
            {
                var label = new GUIContent("＋ 新建条目", _createIssue);
                if (EditorGUI.DropdownButton(create, label, FocusType.Keyboard, EditorStyles.miniPullDown))
                {
                    _tree.ShowCreateMenu(create);
                }
            }
            float listTop = create.yMax + 8;
            if (_createIssue != null)
            {
                GUI.Label(new Rect(search.x, listTop - 2, width, 18),
                    new GUIContent(_createIssue, _createIssue), EditorStyles.miniLabel);
                listTop += 18;
            }
            var list = new Rect(rect.x, listTop, rect.width, Mathf.Max(0, rect.yMax - listTop));
            _tree.FitColumns(list.width, _canEditRoot);
            _tree.OnGUI(list);

            if (current.configs.Count == 0)
            {
                DrawEmpty(list, "还没有条目");
            }
            else if (_tree.hasSearch && _tree.GetRows().Count == 0)
            {
                DrawEmpty(list, "没有匹配的条目", "清除搜索", () => _tree.searchString = string.Empty);
            }
        }

        protected override void DrawGuiRight(Rect rect)
        {
            int active = page == Page.Settings ? 1 : 0;
            int next = GUI.Toolbar(new Rect(rect.x + Inset, rect.y + 4, Mathf.Max(0, rect.width - Inset * 2), 22),
                active, _wideTabs);
            if (next != active)
            {
                OpenPage(next == 0 ? Page.Details : Page.Settings);
            }
            rect.yMin = Mathf.Min(rect.yMax, rect.y + 30);
            DrawRightContent(rect);
        }

        private void OpenPage(Page next)
        {
            if (page != next || _nextPage.HasValue)
            {
                _nextPage = next;
                DeferViewChange();
            }
            if (next == Page.Settings)
            {
                RequestRefresh();
            }
            else
            {
                Repaint();
            }
        }

        private void DrawRightContent(Rect rect)
        {
            if (page == Page.Settings)
            {
                DrawSettings(rect);
            }
            else if (_selected)
            {
                DrawDetails(rect);
            }
            else if (_selectedSlot >= 0)
            {
                DrawEmpty(rect, $"第 {_selectedSlot + 1} 行的条目引用缺失", "查看诊断", OpenDiagnostics);
            }
            else
            {
                string prompt = _selectionCount > 1 ? $"已选 {_selectionCount} 项，请单选条目进行编辑" : "请选择要查看的条目";
                DrawEmpty(rect, prompt);
            }
        }

        private void DrawDetails(Rect rect)
        {
            var header = new Rect(rect.x + 12, rect.y + 8, Mathf.Max(0, rect.width - 24), 24);
            var locate = new Rect(header.xMax - 72, header.y, 72, 22);
            var id = new Rect(locate.x - 94, header.y, 88, header.height);
            var title = new Rect(header.x, header.y, Mathf.Max(0, id.x - header.x - 4), header.height);
            string name = string.IsNullOrWhiteSpace(_selected.configName) ? "（未命名）" : _selected.configName;
            _detailTitleStyle ??= new GUIStyle(EditorStyles.boldLabel) { fontSize = 15, clipping = TextClipping.Clip };
            GUI.Label(title, new GUIContent(name, $"{name}\n{_selected.GetType().FullName}"), _detailTitleStyle);
            GUI.Label(id, $"ID {_selected.id}", EditorStyles.miniLabel);
            if (GUI.Button(locate, new GUIContent("定位资产", AssetDatabase.GetAssetPath(_selected))))
            {
                EditorGUIUtility.PingObject(_selected);
            }
            EditorGUI.DrawRect(new Rect(rect.x, header.yMax + 5, rect.width, 1), SeparatorColor);
            rect.yMin = Mathf.Min(rect.yMax, header.yMax + 12);
            DrawScrollPane(rect, ref _detailScroll, DrawEntryInspector);
        }

        private void DrawEntryInspector()
        {
            bool canEditEntry = CanEditEntry(_selected);
            if (_dataEditor && canEditEntry)
            {
                int before = EditorUtility.GetDirtyCount(_selected);
                _dataEditor.OnInspectorGUI();
                if (_selected && EditorUtility.GetDirtyCount(_selected) != before)
                {
                    RequestRefresh();
                }
                return;
            }

            // 从当前配表浏览外部引用时，不实例化或调用该资产的业务 Inspector。
            string message = (_canEditRoot, canEditEntry) switch
            {
                (false, _) => "当前配表只读。可在 Project 中定位此条目的资产。",
                (true, true) => "条目的 Inspector 暂不可用。可查看序列化字段。",
                _ => "外部引用 · 只读。可定位原资产，或在列表中解除引用。"
            };
            EditorGUILayout.HelpBox(message, MessageType.Info);
            _readOnlyFields ??= new SerializedObject(_selected);
            ScriptableObjectDataInspector.DrawFields(_readOnlyFields, false, ref _showReadOnlyBasic, ref _showReadOnlyCustom);
        }

        private void DrawSettings(Rect rect)
        {
            DrawScrollPane(rect, ref _settingsScroll, () =>
            {
                if (ScriptableObjectConfigsInspector.DrawSettings(_rootFields, current, _canEditRoot))
                {
                    RequestRefresh();
                }

                EditorGUILayout.Space(10);
                EditorGUILayout.LabelField("诊断", EditorStyles.boldLabel);
                if (_scrollToDiagnostics && Event.current.type == EventType.Repaint)
                {
                    _settingsScroll.y = GUILayoutUtility.GetLastRect().y;
                    _scrollToDiagnostics = false;
                    Repaint();
                }

                if (_diagnostics.Count == 0)
                {
                    EditorGUILayout.LabelField("未发现问题", EditorStyles.miniLabel);
                }
                else
                {
                    ScriptableObjectConfigsInspector.DrawDiagnostics(_diagnostics, LocateDiagnostic,
                        _canEditRoot ? RemoveDiagnosticReference : null, true);
                }
                if (current.configs == null)
                {
                    using var readOnly = new EditorGUI.DisabledScope(!_canEditRoot);
                    if (GUILayout.Button("初始化空列表", EditorStyles.miniButton))
                    {
                        Undo.RegisterCompleteObjectUndo(current, "修复通用数据条目列表");
                        current.configs = new List<ScriptableObjectData>();
                        EditorUtility.SetDirty(current);
                        RequestRefresh();
                        GUIUtility.ExitGUI();
                    }
                }

                EditorGUILayout.Space(10);
                using var row = new EditorGUILayout.HorizontalScope();
                GUILayout.FlexibleSpace();
                var more = EditorGUILayout.GetControlRect(false, ControlHeight, GUILayout.Width(66));
                if (EditorGUI.DropdownButton(more, new GUIContent("更多"), FocusType.Keyboard, EditorStyles.miniPullDown))
                {
                    OpenSettingsMenu(more);
                }
            });
        }

        private static void DrawScrollPane(Rect rect, ref Vector2 scroll, Action draw)
        {
            rect.xMin = Mathf.Min(rect.xMax, rect.x + Inset);
            rect.xMax = Mathf.Max(rect.xMin, rect.xMax - Inset);
            float oldLabelWidth = EditorGUIUtility.labelWidth;
            using var area = new GUILayout.AreaScope(rect);
            try
            {
                EditorGUIUtility.labelWidth = Mathf.Clamp(rect.width * 0.35f, 84, 150);
                using var view = new EditorGUILayout.ScrollViewScope(scroll);
                scroll = view.scrollPosition;
                EditorGUILayout.Space(6);
                draw();
                EditorGUILayout.Space(8);
            }
            finally
            {
                EditorGUIUtility.labelWidth = oldLabelWidth;
            }
        }

        private void OpenDiagnostics()
        {
            _scrollToDiagnostics = true;
            OpenPage(Page.Settings);
        }

        private void LocateDiagnostic(DataAssetDiagnostic issue)
        {
            if (!IsCurrentDiagnostic(issue))
            {
                return;
            }
            if (_tree != null)
            {
                _tree.searchString = string.Empty;
                if (_tree.TrySelectSlot(issue.Row, issue.SlotAsset))
                {
                    RequestSelection();
                    OpenPage(position.width < NarrowWidth ? Page.Entries : Page.Details);
                    return;
                }
            }
            RequestRefresh();
            ShowNotification(new GUIContent("条目列表已变更，请重新定位。"));
        }

        private void RemoveDiagnosticReference(DataAssetDiagnostic issue)
        {
            if (!IsCurrentDiagnostic(issue))
            {
                return;
            }
            RunAuthorCommand(() => ScriptableObjectConfigsController.RemoveReference(current, issue.Row, issue.SlotAsset),
                "解除引用失败");
            GUIUtility.ExitGUI();
        }

        private bool IsCurrentDiagnostic(DataAssetDiagnostic issue)
        {
            if (current && ScriptableObjectConfigsController.Validate(current).Any(candidate =>
                candidate.Row == issue.Row && ReferenceEquals(candidate.SlotAsset, issue.SlotAsset) &&
                candidate.Message == issue.Message))
            {
                return true;
            }
            RequestRefresh();
            ShowNotification(new GUIContent("诊断已更新，请重新选择。"));
            return false;
        }

        private void OpenSettingsMenu(Rect anchor)
        {
            var menu = new GenericMenu();
            var label = new GUIContent("删除配表…");
            if (_canEditRoot)
            {
                var root = current;
                menu.AddItem(label, false, () => DeleteRoot(root));
            }
            else
            {
                menu.AddDisabledItem(label);
            }
            menu.DropDown(anchor);
        }

        private void DeleteRoot(ScriptableObjectConfigs root)
        {
            if (!root || current != root || !ScriptableObjectConfigsController.CanEditRoot(root))
            {
                return;
            }
            if (EditorUtility.DisplayDialog("删除配表",
                $"删除配表「{TableName(root)}」及其自有条目资产？此操作无法撤销。仅引用的外部资产会保留。",
                "删除", "取消"))
            {
                RunAuthorCommand(() =>
                {
                    if (ScriptableObjectConfigsController.DeleteRoot(root, true))
                    {
                        SetCurrentConfigs(null);
                    }
                }, "删除配表失败");
            }
        }

        private void DrawFooter(float width, float height)
        {
            var footer = new Rect(0, Mathf.Max(0, height - FooterHeight), width, FooterHeight);
            GUI.Box(footer, GUIContent.none, _toolbarStyle);
            if (!current)
            {
                return;
            }
            float right = footer.xMax - Inset;
            if (_diagnostics.Count > 0)
            {
                var label = new GUIContent($"{_diagnostics.Count} 个问题", "查看配表诊断");
                float size = Mathf.Max(72, EditorStyles.miniButton.CalcSize(label).x + 6);
                if (GUI.Button(new Rect(right - size, footer.y + 2, size, 18), label, EditorStyles.miniButton))
                {
                    OpenDiagnostics();
                }
                right -= size + 8;
            }
            if (_hasUnsavedChanges)
            {
                GUI.Label(new Rect(right - 44, footer.y, 44, FooterHeight), "未保存", EditorStyles.miniLabel);
                right -= 52;
            }

            string status = $"共 {current.configs?.Count ?? 0} 项";
            if (_tree != null && _tree.hasSearch)
            {
                status += $" · 显示 {_tree.GetRows().Count} 项";
            }
            if (_selectionCount > 0)
            {
                status += $" · 已选 {_selectionCount} 项";
            }
            GUI.Label(new Rect(Inset, footer.y, Mathf.Max(0, right - Inset), FooterHeight),
                new GUIContent(status, status), EditorStyles.miniLabel);
        }

        private static void DrawEmpty(Rect area, string message, string action = null, Action click = null)
        {
            float y = Mathf.Max(area.y, area.center.y - (click == null ? 11 : 25));
            GUI.Label(new Rect(area.x, y, area.width, 22), new GUIContent(message, message),
                EditorStyles.centeredGreyMiniLabel);
            if (click != null && GUI.Button(new Rect(area.center.x - 54, y + 25, 108, 22), action))
            {
                click();
            }
        }

        private void SaveRoot()
        {
            var root = current;
            if (Event.current != null)
            {
                FinishTextEditing();
            }
            // 保存按钮先于详情绘制，等失焦输入提交后再写入点击时的配表。
            EditorApplication.delayCall += () =>
            {
                if (root)
                {
                    RunAuthorCommand(() => ScriptableObjectConfigsController.Save(root), "保存配表失败");
                }
            };
        }

        private void CreateRoot()
        {
            var path = EditorUtility.SaveFilePanelInProject("新建配表", "DataConfigs", "asset", "请选择配表的保存位置。");
            if (string.IsNullOrEmpty(path))
            {
                return;
            }
            RunAuthorCommand(() =>
            {
                if (AssetDatabase.LoadMainAssetAtPath(path) || File.Exists(path))
                {
                    throw new IOException("保存位置已有资产，请选择新的文件名。");
                }
                var root = CreateInstance<ScriptableObjectConfigs>();
                try
                {
                    AssetDatabase.CreateAsset(root, path);
                }
                catch
                {
                    if (!EditorUtility.IsPersistent(root))
                    {
                        DestroyImmediate(root);
                    }
                    throw;
                }
                SetCurrentConfigs(root);
                EditorGUIUtility.PingObject(root);
            }, "新建配表失败");
        }

        private void RunAuthorCommand(Action action, string failureTitle)
        {
            try
            {
                action();
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException || error is IOException)
            {
                EditorUtility.DisplayDialog(failureTitle, error.Message, "关闭");
            }
            finally
            {
                RequestRefresh();
            }
        }
    }
}
