using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.DataAssets;
using YLFramework.Editor.Common;
using Controller = YLFramework.Editor.DataAssets.ScriptableObjectConfigsController;
using TreeViewState = UnityEditor.IMGUI.Controls.TreeViewState;

namespace YLFramework.Editor.DataAssets
{
    /// <summary>在同一窗口浏览条目、编辑配表设置并定位数据诊断。</summary>
    public sealed partial class ConfigsWindow : SplitWindow
    {
        private enum Page
        {
            Entries,
            Details,
            Settings
        }

        [SerializeField] private ScriptableObjectConfigs current;
        [SerializeField] private TreeViewState treeState = new TreeViewState();
        [SerializeField] private Page page;
        [SerializeField] private List<ScriptableObjectData> selectedAssets = new();

        private readonly HashSet<int> _observedAssets = new();
        private IReadOnlyList<DataAssetDiagnostic> _diagnostics = Array.Empty<DataAssetDiagnostic>();
        private ScriptableObjectConfigs _nextRoot;
        private bool _isRootChangePending;
        private bool _canEditRoot;
        private bool _hasUnsavedChanges;
        private int _rootVersion;

        private VisualElement _view;
        private IVisualElementScheduledItem _refresh;
        private YLEditorSplit _split;
        private Button _table;
        private Button _locate;
        private Button _save;
        private VisualElement _empty;
        private VisualElement _tabs;
        private Button _entriesTab;
        private Button _detailsTab;
        private Button _settingsTab;
        private Label _status;
        private Label _dirty;
        private Button _issues;
        private ScrollView _details;
        private ScrollView _settings;

        /// <summary>按工程路径隔离当前配表的本机偏好键。</summary>
        private static string PreferenceKey => "YLFramework.DataAssets.SelectedRoot." + Hash128.Compute(Application.dataPath);

        /// <summary>新建独立窗口，并恢复本工程记住的配表。</summary>
        [MenuItem("YLFramework/数据/通用数据配置", false, 30)]
        public static void Open() => CreateWindow<ConfigsWindow>().Show();

        /// <summary>复用或打开配表窗口，并请求显示指定配表。</summary>
        /// <param name="root">要显示的配置根，传 null 进入未选中状态。</param>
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
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= RequestRefresh;
            EditorApplication.projectChanged -= RequestRefresh;
            ObjectChangeEvents.changesPublished -= OnAssetChanges;
            var root = _isRootChangePending ? _nextRoot : current;
            if (root)
            {
                EditorPrefs.SetString(PreferenceKey, AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(root)));
            }
            ReleaseView();
        }

        /// <summary>分隔条由 UI Toolkit 管理，外部显式修改分栏比例时同步到当前布局。</summary>
        protected override void OnGUI() => _split?.SyncRatio();

        private void CreateGUI()
        {
            ReleaseView();
            var root = rootVisualElement;
            root.Clear();
            if (!YLEditorTheme.Apply(root))
            {
                return;
            }
            const string Styles = "Editor/Systems/DataAssets/ConfigsWindow.uss";
            var path = FrameworkPackagePaths.AssetPath(typeof(ConfigsWindow).Assembly, Styles);
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
            if (!sheet)
            {
                root.Add(new HelpBox($"未导入配表样式，请检查 {path}。", HelpBoxMessageType.Error));
                return;
            }

            _view = new VisualElement { name = "data-window" };
            _view.styleSheets.Add(sheet);
            root.Add(_view);
            // 其他工具直接改列表再 SetDirty 时，Unity 不一定发布可撤销的属性变更事件。
            _view.schedule.Execute(() =>
            {
                if ((current && (EditorUtility.GetDirtyCount(current) != _rootVersion ||
                    Controller.CanEditRoot(current) != _canEditRoot)) ||
                    (_selected && (EditorUtility.GetDirtyCount(_selected) != _detailVersion ||
                    Controller.CanEditEntry(current, _selected) != _canEditSelection)))
                {
                    RequestRefresh();
                }
            }).Every(500);
            var toolbar = AddRegion(_view, "yl-topbar");
            toolbar.Add(new Label("配表"));
            _table = AddButton(toolbar, "data-table", "", OpenTableMenu);
            _table.enableRichText = false;
            YLEditorIcon.Dropdown(_table);
            YLEditorInteraction.ShowClippedText(_table, _table);
            YLEditorMenu.BindTrigger(_table);
            _locate = AddButton(toolbar, "data-locate", "定位配表", () => EditorGUIUtility.PingObject(current));
            AddButton(toolbar, "data-create-root", "新建配表", CreateRoot);
            _save = AddButton(toolbar, "data-save", "保存", SaveRoot);
            _save.AddToClassList("yl-primary");
            _save.tooltip = "保存当前配表及其自有条目";

            _empty = AddRegion(_view, "data-empty");
            _empty.Add(new Label("请在顶栏选择或新建配表"));
            _split = new YLEditorSplit(this, compactWidth: 640, minLeftWidth: 240);
            _view.Add(_split);
            _split.CompactChanged += _ => UpdatePage();
            BuildEntries();
            _tabs = AddRegion(_split.Right, "yl-tab-strip");
            _entriesTab = AddTab("data-tab-entries", "条目", Page.Entries);
            _detailsTab = AddTab("data-tab-detail", "条目详情", Page.Details);
            _settingsTab = AddTab("data-tab-settings", "配表设置", Page.Settings);
            _details = new ScrollView { name = "data-details" };
            _settings = new ScrollView { name = "data-settings" };
            _details.contentContainer.AddToClassList("data-scroll-content");
            _settings.contentContainer.AddToClassList("data-scroll-content");
            YLEditorForm.AdaptToWidth(_details.contentContainer);
            YLEditorForm.AdaptToWidth(_settings.contentContainer);
            _split.Right.Add(_details);
            _split.Right.Add(_settings);
            _split.Right.RegisterCallback<FocusInEvent>(evt => UpdateSaveState(evt.target as VisualElement));
            _split.Right.RegisterCallback<FocusOutEvent>(_ => _view?.schedule.Execute(() => UpdateSaveState()));

            var footer = AddRegion(_view, "data-footer");
            _status = new Label { name = "data-count" };
            YLEditorInteraction.ShowClippedText(_status, _status);
            footer.Add(_status);
            _dirty = new Label("未保存");
            _dirty.AddToClassList("yl-warning");
            footer.Add(_dirty);
            _issues = AddButton(footer, "data-issues", "", OpenDiagnostics);
            _issues.AddToClassList("yl-danger");
            Refresh();
        }

        private static VisualElement AddRegion(VisualElement parent, string className)
        {
            var region = new VisualElement();
            region.AddToClassList(className);
            parent.Add(region);
            return region;
        }

        private static Button AddButton(VisualElement parent, string name, string caption, Action clicked)
        {
            var button = new Button(clicked) { name = name, text = caption };
            parent.Add(button);
            return button;
        }

        private Button AddTab(string name, string caption, Page target)
        {
            var item = AddRegion(_tabs, "yl-tab-item");
            var button = AddButton(item, name, caption, () => OpenPage(target));
            button.AddToClassList("yl-tab-key-target");
            AddRegion(item, "yl-tab-underline").pickingMode = PickingMode.Ignore;
            return button;
        }

        private void OpenPage(Page next)
        {
            if (!CommitInput())
            {
                return;
            }
            page = next;
            UpdatePage();
            RequestRefresh();
        }

        private void UpdatePage()
        {
            bool compact = _split.IsCompact;
            var parent = compact ? _view : _split.Right;
            if (_tabs.parent != parent)
            {
                parent.Insert(compact ? _view.IndexOf(_split) : 0, _tabs);
            }
            _tabs.style.display = current ? DisplayStyle.Flex : DisplayStyle.None;
            _entriesTab.parent.style.display = compact ? DisplayStyle.Flex : DisplayStyle.None;
            _detailsTab.text = compact ? "详情" : "条目详情";
            _entriesTab.parent.EnableInClassList("yl-tab-active", page == Page.Entries);
            _detailsTab.parent.EnableInClassList("yl-tab-active", page == Page.Details || (!compact && page == Page.Entries));
            _settingsTab.parent.EnableInClassList("yl-tab-active", page == Page.Settings);
            _settings.style.display = page == Page.Settings ? DisplayStyle.Flex : DisplayStyle.None;
            _details.style.display = page != Page.Settings ? DisplayStyle.Flex : DisplayStyle.None;
            _split.ShowDetails(page != Page.Entries);
        }

        private bool CommitInput()
        {
            if (!string.IsNullOrEmpty(Input.compositionString))
            {
                return false;
            }
            if (_view?.focusController?.focusedElement is VisualElement field && _view.Contains(field))
            {
                field.Blur();
            }
            return true;
        }

        /// <summary>切换配表时重置搜索和条目选择，不自动保存旧配表。</summary>
        /// <param name="root">目标配置根，传 null 取消当前选择。</param>
        /// <remarks>已有编辑目标时先提交失焦输入，再在后续布局阶段应用新的选择。</remarks>
        public void SetCurrentConfigs(ScriptableObjectConfigs root)
        {
            if (!_isRootChangePending && ReferenceEquals(current, root))
            {
                return;
            }
            if (_view == null || !current)
            {
                ApplyCurrentConfigs(root);
            }
            else if (CommitInput())
            {
                _nextRoot = root;
                _isRootChangePending = true;
            }
            RequestRefresh();
        }

        private void ApplyCurrentConfigs(ScriptableObjectConfigs root)
        {
            ReleaseTable();
            current = root;
            _nextRoot = null;
            _isRootChangePending = false;
            page = Page.Entries;
            treeState = new TreeViewState();
            selectedAssets.Clear();
            if (_view != null)
            {
                _search.value = string.Empty;
                _settings.scrollOffset = Vector2.zero;
            }
        }

        private void ReleaseView()
        {
            if (_entries != null)
            {
                treeState.scrollPos = _list.Q<ScrollView>().scrollOffset;
            }
            ReleaseTable();
            _refresh?.Pause();
            _refresh = null;
            _split = null;
            _view = null;
        }

        private void ReleaseTable()
        {
            ReleaseEntries();
            ReleaseDetails();
            _scrollToDiagnostics = false;
            ReleaseSettings();
            _observedAssets.Clear();
            _diagnostics = Array.Empty<DataAssetDiagnostic>();
        }

        private void RequestRefresh()
        {
            if (_view != null && _refresh == null)
            {
                _refresh = _view.schedule.Execute(Refresh);
                Repaint();
            }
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

        private void Refresh()
        {
            _refresh = null;
            if (_isRootChangePending)
            {
                ApplyCurrentConfigs(_nextRoot);
            }
            bool canEditRoot = Controller.CanEditRoot(current);
            if (_canEditRoot != canEditRoot)
            {
                ReleaseSettings();
                ReleaseDetails();
                _canEditRoot = canEditRoot;
            }
            _table.text = current ? TableName(current) : "选择配表";
            _table.tooltip = current ? AssetDatabase.GetAssetPath(current) : "选择配表";
            _locate.tooltip = current ? "在 Project 中定位当前配表" : "请先选择配表";
            _locate.SetEnabled(current);
            _split.style.display = current ? DisplayStyle.Flex : DisplayStyle.None;
            _empty.style.display = current ? DisplayStyle.None : DisplayStyle.Flex;
            UpdatePage();
            if (!current)
            {
                ReleaseTable();
                _hasUnsavedChanges = false;
                UpdateFooter();
                return;
            }

            current.ClearCache();
            _rootVersion = EditorUtility.GetDirtyCount(current);
            _rootFields?.UpdateIfRequiredOrScript();
            ObserveCurrentAssets();
            _diagnostics = Controller.Validate(current);
            RefreshEntries();
            if (page == Page.Settings)
            {
                RefreshSettings();
            }
            _hasUnsavedChanges = EditorUtility.IsDirty(current) || current.configs?.Any(item => item &&
                EditorUtility.IsDirty(item) && Controller.IsOwned(current, item)) == true;
            UpdateSelection();
        }

        private void UpdateSaveState(VisualElement field = null)
        {
            field ??= _split?.Right.focusController?.focusedElement as VisualElement;
            bool editing = field != null && _split.Right.Contains(field) && (field is TextField or IntegerField ||
                field.GetFirstAncestorOfType<TextField>() != null || field.GetFirstAncestorOfType<IntegerField>() != null);
            _save.SetEnabled(_canEditRoot && (_hasUnsavedChanges || editing));
        }

        private void UpdateFooter()
        {
            var count = _entries?.VisibleSelection.Count ?? 0;
            string status = current ? $"共 {current.configs?.Count ?? 0} 项" : "";
            if (current && !string.IsNullOrEmpty(_search.value))
            {
                status += $" · 显示 {_entries?.VisibleSlots.Count ?? 0} 项";
                if (_canEditRoot && current.configs?.Count > 1)
                {
                    // 使用现有页脚，避免输入首个关键词时把列表和右键目标推离指针。
                    status += " · 整表排序，清除筛选后可拖动";
                }
            }
            if (count > 0)
            {
                status += $" · 已选 {count} 项";
            }
            _status.text = status;
            _issues.text = $"{_diagnostics.Count} 个问题";
            _issues.style.display = _diagnostics.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            _dirty.style.display = _hasUnsavedChanges ? DisplayStyle.Flex : DisplayStyle.None;
            UpdateSaveState();
        }

        private static string TableName(ScriptableObjectConfigs root) =>
            string.IsNullOrWhiteSpace(root.displayName) ? root.name : root.displayName;

        private void OpenTableMenu()
        {
            var menu = new YLEditorMenu();
            var roots = Controller.GetAllConfigs();
            foreach (var root in roots)
            {
                menu.Add($"{TableName(root)}    {AssetDatabase.GetAssetPath(root)}", () =>
                {
                    if (root)
                    {
                        SetCurrentConfigs(root);
                    }
                }, isChecked: current == root);
            }
            if (roots.Count == 0)
            {
                menu.Add("没有可选的配表", null, "请先新建配表");
            }
            menu.Open(_table);
        }

        private void SaveRoot()
        {
            var root = current;
            if (!Controller.CanEditRoot(root) || !CommitInput())
            {
                return;
            }
            // 延迟字段提交后保存点击时的根，即便用户已经切换配表。
            EditorApplication.delayCall += () =>
            {
                if (Controller.CanEditRoot(root))
                {
                    RunAuthorCommand(() => Controller.Save(root), "保存配表失败");
                }
                else if (this && root == current)
                {
                    RequestRefresh();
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
                if (AssetDatabase.LoadMainAssetAtPath(path) || File.Exists(path) || File.Exists(path + ".meta"))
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
