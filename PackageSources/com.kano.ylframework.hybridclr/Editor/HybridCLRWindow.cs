using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Resource;

namespace YLFramework.Integrations.HybridCLR.Editor
{
    /// <summary>编排 Addressables 原生基座及内容更新构建。</summary>
    public sealed partial class HybridCLRWindow : EditorWindow
    {
        private const float WideWindowWidth = 720;

        [SerializeField] private HybridCLRBuildProfile profile;
        private HybridCLRBuildProfile _displayedProfile;
        private SerializedObject _profileData;
        private Page _page;
        private OperationResult _result;
        private readonly HashSet<string> _collapsedSections = new();
        private bool _isWide;
        private VisualElement _view;
        private ObjectField _picker;
        private Button _locate;
        private Button _save;
        private VisualElement _empty;
        private VisualElement _tabs;
        private VisualElement _panes;
        private VisualElement _profileTab;
        private VisualElement _buildTab;
        private VisualElement _resultTab;
        private ScrollView _profilePane;
        private ScrollView _buildPane;
        private VisualElement _resultPage;
        private ScrollView _resultPane;
        private Label _target;
        private Label _baseOwner;
        private Button _buildBase;
        private Button _buildUpdate;
        private VisualElement _saveRow;
        private Label _saveHint;
        private Button _saveBeforeBuild;
        private Label _resultTitle;
        private Button _copyReport;
        private VisualElement _staleRow;
        private Label _stale;
        private Label _inspectionWarnings;
        private Label _footer;

        [MenuItem("YLFramework/HybridCLR 构建", false, 11)]
        private static void Open() => GetWindow<HybridCLRWindow>();

        private void OnEnable()
        {
            titleContent = new GUIContent("YL HybridCLR 构建");
            minSize = new Vector2(360, 240);
            Undo.undoRedoPerformed += RefreshState;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= RefreshState;
            ReleaseProfile();
            _view = null;
        }

        // 从基座资产的 Inspector 回到构建窗口时，保存状态可能已经改变。
        private void OnFocus() => RefreshState();

        private void OnInspectorUpdate()
        {
            if (_view != null)
            {
                SelectProfile(profile);
                RefreshState();
            }
        }

        private void CreateGUI()
        {
            ReleaseProfile();
            var root = rootVisualElement;
            bool wasLight = root.ClassListContains("yl-light");
            bool wasDark = root.ClassListContains("yl-dark");
            _view = null;
            root.Clear();
            if (!YLEditorTheme.Apply(root))
            {
                return;
            }
            if (wasLight || wasDark)
            {
                YLEditorTheme.SetDark(root, wasDark);
            }

            string path = FrameworkPackagePaths.AssetPath(typeof(HybridCLRWindow).Assembly, "Editor/HybridCLRWindow.uss");
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
            if (!sheet)
            {
                root.Add(new HelpBox($"未导入窗口样式，请检查 {path}。", HelpBoxMessageType.Error));
                return;
            }

            _view = new VisualElement { name = "hybrid-window" };
            _view.styleSheets.Add(sheet);
            root.Add(_view);
            BuildToolbar();
            BuildNavigation();

            _empty = AddRow(_view, "hybrid-empty");
            AddText(_empty, "请从顶栏选择或新建构建配置。", "yl-empty-title");
            _panes = AddRow(_view, "hybrid-panes");
            _profilePane = AddPane(_panes, "hybrid-fields");
            _buildPane = AddPane(_panes, "hybrid-build");
            _resultPage = new VisualElement { name = "hybrid-result-page" };
            _panes.Add(_resultPage);
            _staleRow = AddRow(_resultPage, "hybrid-stale-row");
            _resultPane = AddPane(_resultPage, "hybrid-result");
            BuildActions();
            _footer = AddText(_view, "", "yl-muted");
            _footer.name = "hybrid-status";
            YLEditorInteraction.ShowClippedText(_footer, _footer);

            _isWide = position.width >= WideWindowWidth;
            _view.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                bool wide = evt.newRect.width >= WideWindowWidth;
                if (wide != _isWide)
                {
                    _isWide = wide;
                    UpdatePanes();
                }
            });
            BindProfile();
        }

        private void BuildToolbar()
        {
            var toolbar = AddRow(_view, "hybrid-toolbar");
            toolbar.AddToClassList("yl-topbar");
            _picker = new ObjectField("构建配置")
            {
                name = "hybrid-profile",
                objectType = typeof(HybridCLRBuildProfile),
                allowSceneObjects = false
            };
            toolbar.Add(_picker);
            _picker.RegisterValueChangedCallback(evt =>
            {
                if (evt.target == _picker)
                {
                    SelectProfile(evt.newValue as HybridCLRBuildProfile);
                }
            });
            _locate = AddButton(toolbar, "hybrid-locate", "定位", () => EditorGUIUtility.PingObject(profile));
            _locate.tooltip = "在 Project 中定位当前构建配置";
            AddButton(toolbar, "hybrid-create", "新建", CreateProfile).tooltip = "新建 HybridCLR 构建配置";
            _save = AddButton(toolbar, "hybrid-save", "保存", SaveProfile);
            _save.tooltip = "请先选择已有构建配置。";
        }

        private void BuildNavigation()
        {
            var navigation = AddRow(_view, "hybrid-nav");
            var links = AddRow(navigation, "hybrid-links");
            AddButton(links, "hybrid-settings", "官方设置",
                () => SettingsService.OpenProjectSettings("Project/HybridCLR Settings")).tooltip = "打开 HybridCLR 官方设置";
            AddButton(links, "hybrid-resources", "资源工作台", () => ResourceWorkbenchWindow.OpenWorkbench());

            _tabs = AddRow(navigation, "hybrid-tabs");
            _tabs.AddToClassList("yl-tab-strip");
            _profileTab = AddTab(Page.Profile, "hybrid-tab-profile", "配置");
            _buildTab = AddTab(Page.Build, "hybrid-tab-build", "构建");
            _resultTab = AddTab(Page.Result, "hybrid-tab-result", "结果");
        }

        private VisualElement AddTab(Page page, string name, string caption)
        {
            var item = new VisualElement();
            item.AddToClassList("yl-tab-item");
            _tabs.Add(item);
            var button = new Button(() =>
            {
                _page = page;
                UpdatePanes();
            })
            {
                name = name,
                text = caption
            };
            button.AddToClassList("yl-tab-key-target");
            item.Add(button);
            var underline = new VisualElement { pickingMode = PickingMode.Ignore };
            underline.AddToClassList("yl-tab-underline");
            item.Add(underline);
            return item;
        }

        private void UpdatePanes()
        {
            _view.EnableInClassList("hybrid-wide", _isWide);
            _empty.style.display = profile ? DisplayStyle.None : DisplayStyle.Flex;
            _panes.style.display = profile ? DisplayStyle.Flex : DisplayStyle.None;
            _tabs.style.display = profile ? DisplayStyle.Flex : DisplayStyle.None;
            _profileTab.style.display = _isWide ? DisplayStyle.None : DisplayStyle.Flex;
            bool showBuild = _page == Page.Build || (_isWide && _page == Page.Profile);
            _profileTab.EnableInClassList("yl-tab-active", _page == Page.Profile);
            _buildTab.EnableInClassList("yl-tab-active", showBuild);
            _resultTab.EnableInClassList("yl-tab-active", _page == Page.Result);
            _profilePane.style.display = profile && (_isWide || _page == Page.Profile) ? DisplayStyle.Flex : DisplayStyle.None;
            _buildPane.style.display = profile && showBuild ? DisplayStyle.Flex : DisplayStyle.None;
            _resultPage.style.display = profile && _page == Page.Result ? DisplayStyle.Flex : DisplayStyle.None;
            // 退出编辑页可能刚提交字段，不等下一次 Inspector 刷新才更新构建权限。
            RefreshState();
        }

        private void SelectProfile(HybridCLRBuildProfile selected)
        {
            profile = selected ? selected : null;
            if (_view != null && !ReferenceEquals(_displayedProfile, profile))
            {
                ReleaseProfile();
                BindProfile();
            }
        }

        private void ReleaseProfile()
        {
            if (_profileData != null)
            {
                _profilePane.Unbind();
                _profilePane.Clear();
                _profileData.Dispose();
                _profileData = null;
            }
        }

        private void BindProfile()
        {
            if (!ReferenceEquals(_displayedProfile, profile))
            {
                _displayedProfile = profile;
                _page = Page.Profile;
                _result = null;
                _profilePane.scrollOffset = Vector2.zero;
                _buildPane.scrollOffset = Vector2.zero;
            }
            _picker.SetValueWithoutNotify(profile);
            _locate.SetEnabled(profile);
            if (profile)
            {
                _profileData = new SerializedObject(profile);
                AddSection("构建身份", nameof(profile.projectId), nameof(profile.target), nameof(profile.development),
                    nameof(profile.appContentCompatibilityId), nameof(profile.schemaVersion));
                AddSection("Addressables", nameof(profile.addressableSettings), nameof(profile.codeGroup));
                AddSection("路径与基座", nameof(profile.generatedAssetDirectory), nameof(profile.baselineDirectory),
                    nameof(profile.baseProfile));

                var assemblies = AddCard(_profilePane);
                AddProperty(assemblies, nameof(profile.hotUpdateAssemblies));
                AddText(assemblies, "留空时使用官方登记的全部热更新程序集。", "yl-card-copy");
                _profilePane.Bind(_profileData);
                _profilePane.TrackSerializedObjectValue(_profileData, _ => RefreshState());
            }

            BuildResult();
            UpdatePanes();
        }

        private void AddSection(string title, params string[] fields)
        {
            var section = new Foldout { text = title, value = !_collapsedSections.Contains(title) };
            section.RegisterValueChangedCallback(evt =>
            {
                if (evt.target != section)
                {
                    return;
                }
                if (evt.newValue)
                {
                    _collapsedSections.Remove(title);
                }
                else
                {
                    _collapsedSections.Add(title);
                }
            });
            AddCard(_profilePane).Add(section);
            foreach (string name in fields)
            {
                AddProperty(section, name);
            }
        }

        private void AddProperty(VisualElement parent, string name)
        {
            using var property = _profileData.FindProperty(name);
            var field = new PropertyField
            {
                name = "hybrid-field-" + name,
                bindingPath = name,
                label = HybridCLRBuildProfileInspector.LabelFor(property),
                tooltip = property.tooltip
            };
            if (property.propertyType == SerializedPropertyType.ObjectReference)
            {
                field.AddToClassList("hybrid-full-field");
            }
            else if (name is nameof(profile.generatedAssetDirectory) or nameof(profile.baselineDirectory))
            {
                field.AddToClassList("hybrid-full-field");
                BindPathHint(field, property.stringValue);
            }
            else if (name == nameof(profile.target))
            {
                // 只格式化下拉框显示值，保留 Unity 的原始枚举列表和序列化绑定。
                field.RegisterCallback<GeometryChangedEvent>(_ =>
                {
                    var choices = field.Q<PopupField<string>>();
                    if (choices != null && choices.formatSelectedValueCallback == null)
                    {
                        choices.formatSelectedValueCallback = TargetCaption;
                        choices.formatListItemCallback = TargetCaption;
                    }
                });
            }
            parent.Add(field);
        }

        private static void BindPathHint(PropertyField field, string initial)
        {
            string hint = field.tooltip;
            string title = field.label;
            Update(initial);
            field.RegisterCallback<ChangeEvent<string>>(evt => Update(evt.newValue));
            field.RegisterCallback<GeometryChangedEvent>(_ => Update(field.Q<TextField>()?.value));

            // 保留原生输入和光标。路径超出可见宽度时，在标题中补上最后一级目录。
            void Update(string value)
            {
                field.tooltip = string.IsNullOrEmpty(value) ? hint : $"{value}\n{hint}";
                var input = field.Q<TextField>();
                var box = input?.Q(className: "unity-base-field__input");
                if (box == null || !(box.contentRect.width > 0))
                {
                    return;
                }

                var label = input.labelElement;
                label.enableRichText = false;
                string caption = title;
                if (!string.IsNullOrEmpty(value) && label.MeasureTextSize(value, float.NaN, VisualElement.MeasureMode.Undefined,
                    float.NaN, VisualElement.MeasureMode.Undefined).x > box.contentRect.width)
                {
                    string path = value.TrimEnd('/', '\\');
                    int start = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1;
                    caption = $"{title}  ·  {path.Substring(start)}";
                }
                // 标题属于同一个 PropertyField。直接赋 text 会冒泡为第二次路径修改。
                ((INotifyValueChanged<string>)label).SetValueWithoutNotify(caption);
            }
        }

        private static string TargetCaption(string target) =>
            target is "Standalone Windows 64" or nameof(BuildTarget.StandaloneWindows64) ? "Windows x64" : target;

        private void RefreshState()
        {
            if (_view == null || !ReferenceEquals(_displayedProfile, profile))
            {
                return;
            }
            bool persistent = profile && EditorUtility.IsPersistent(profile);
            bool dirty = persistent && EditorUtility.IsDirty(profile);
            _save.SetEnabled(dirty);
            _save.tooltip = !persistent ? "请先选择已有构建配置。" :
                dirty ? "仅保存当前构建配置。" : "当前配置已保存。";
            if (!profile)
            {
                _picker.tooltip = "请选择构建配置";
                _footer.style.display = DisplayStyle.None;
                return;
            }

            _picker.tooltip = AssetDatabase.GetAssetPath(profile);
            string mode = profile.development ? "Development Build" : "常规构建";
            _target.text = $"{TargetCaption(profile.target.ToString())}  ·  {mode}";
            bool ready = persistent && !dirty && HasSavedBase(profile);
            _saveRow.style.display = ready ? DisplayStyle.None : DisplayStyle.Flex;
            _saveBeforeBuild.style.display = dirty ? DisplayStyle.Flex : DisplayStyle.None;
            _saveHint.text = !persistent ? "临时配置不能保存或构建。新建不会保留当前输入。" :
                dirty ? "请先保存配置再构建。" : !ready ? "请先单独保存所绑定的基座配置。" : "";
            _buildBase.SetEnabled(ready && !profile.baseProfile);
            _buildUpdate.SetEnabled(ready);
            _baseOwner.text = profile.baseProfile
                ? $"请在「{profile.baseProfile.name}」配置中构建基座。" : "基座归属 · 当前配置";
            _baseOwner.EnableInClassList("yl-warning", profile.baseProfile);
            _buildBase.tooltip = profile.baseProfile ? _baseOwner.text : ready ? null : _saveHint.text;
            _buildUpdate.tooltip = ready ? null : _saveHint.text;

            bool showBuild = _buildPane.style.display.value == DisplayStyle.Flex;
            string status = !persistent ? "临时配置" : dirty ? "配置有未保存修改" : "配置已保存";
            if (_result != null)
            {
                _result.RefreshProfileState();
                bool stale = _result.IsStale;
                _resultTitle.text = stale ? "上次" + _result.Status : _result.Status;
                _resultTitle.EnableInClassList("yl-error", !stale && !_result.HasSucceeded);
                _resultTitle.EnableInClassList("yl-success", !stale && _result.HasSucceeded);
                _copyReport.text = stale ? "复制上次报告" : "复制报告";
                _resultPane.EnableInClassList("hybrid-history", stale);
                _staleRow.style.display = stale ? DisplayStyle.Flex : DisplayStyle.None;
                _stale.text = _result.StaleReason;
                // 旧检查的操作提示（例如要求保存已保存的配置）只留在历史报告中。
                if (_inspectionWarnings != null)
                {
                    _inspectionWarnings.style.display = stale ? DisplayStyle.None : DisplayStyle.Flex;
                }
                if (stale)
                {
                    status += "  ·  修改前的结果";
                }
                else if (_page != Page.Result)
                {
                    status += "  ·  " + _result.Status;
                }
            }
            _footer.style.display = showBuild && !ready && _result == null ? DisplayStyle.None : DisplayStyle.Flex;
            _footer.text = status;
            _footer.EnableInClassList("yl-warning", !ready || _result?.IsStale == true);
        }

        private void CreateProfile()
        {
            var path = EditorUtility.SaveFilePanelInProject(
                "新建 HybridCLR 构建配置", "HybridCLRBuildProfile", "asset", "请选择新配置的保存路径。");
            if (!string.IsNullOrEmpty(path))
            {
                EditAsset("新建配置失败", () => SelectProfile(HybridCLRProfileTools.Create(path)));
            }
        }

        private void SaveProfile()
        {
            var selected = profile;
            if (selected && EditorUtility.IsPersistent(selected))
            {
                EditAsset("保存配置失败", () => AssetDatabase.SaveAssetIfDirty(selected));
                RefreshState();
            }
        }

        private static void EditAsset(string failureTitle, Action action)
        {
            try
            {
                action();
            }
            catch (Exception error) when (!(error is ExitGUIException))
            {
                EditorUtility.DisplayDialog(failureTitle, error.Message, "确定");
            }
        }

        private void BuildActions()
        {
            var checks = AddCard(_buildPane);
            AddText(checks, "构建前检查", "yl-card-title");
            _target = AddText(checks, "", "yl-card-copy");
            _saveRow = AddRow(checks, "hybrid-save-row");
            _saveHint = AddText(_saveRow, "", "yl-warning");
            _saveBeforeBuild = AddButton(_saveRow, "hybrid-save-before-build", "保存配置", SaveProfile);
            var row = AddRow(checks, "hybrid-checks");
            AddButton(row, "hybrid-inspect", "检查构建输入（只读）", () => RunCheck(Operation.Inspect), primary: true)
                .tooltip = "检查程序集、目录和 Addressables 映射";
            AddButton(row, "hybrid-preflight", "检查原生构建环境", () => RunCheck(Operation.Preflight))
                .tooltip = "检查保存状态、目标平台和原生工具链";

            var build = AddCard(_buildPane);
            AddText(build, "原生基座", "yl-card-title");
            _baseOwner = AddText(build, "", "yl-card-copy");
            AddText(build, "生成完整内容、原生 Player 和冻结基线。请选择新建或空的输出目录。", "yl-card-copy");
            _buildBase = AddButton(build, "hybrid-base", "构建新基座", BuildBase);

            var update = AddCard(_buildPane);
            AddText(update, "冻结基座内容更新", "yl-card-title");
            AddText(update, "复用已冻结的基座和归档内容状态。运行中的应用重启后加载新代码。", "yl-card-copy");
            _buildUpdate = AddButton(update, "hybrid-update", "构建内容更新", BuildUpdate);

            var register = AddCard(_buildPane);
            AddButton(register, "hybrid-register", "登记已生成的 Addressables 条目", () =>
                Run(Operation.Register, result => HybridCLRProfileTools.MapGeneratedResources(result.Profile)));
            AddText(register, "登记后需手动保存当前代码分组和设置。", "yl-card-copy");
        }

        private static bool HasSavedBase(HybridCLRBuildProfile selected) =>
            !selected.baseProfile || (EditorUtility.IsPersistent(selected.baseProfile) && !EditorUtility.IsDirty(selected.baseProfile));

        // 选路径、确认都可能让用户切换窗口或更改配置。管线仍负责最终的完整预检。
        private bool IsSavedSelection(HybridCLRBuildProfile selected)
        {
            if (!this || _view == null || !selected || selected != profile || selected != _displayedProfile)
            {
                return false;
            }
            if (EditorUtility.IsPersistent(selected) && !EditorUtility.IsDirty(selected) && HasSavedBase(selected))
            {
                return true;
            }

            // 确认或选路径期间，其他窗口可能改脏了配置。拒绝提交的同时显示恢复入口。
            RefreshState();
            return false;
        }

        private void BuildBase()
        {
            var selected = profile;
            if (!IsSavedSelection(selected) || selected.baseProfile)
            {
                return;
            }
            string path = EditorUtility.SaveFilePanel("新建 Windows 原生 Player", "", "YLHybridCLR.exe", "exe");
            if (string.IsNullOrEmpty(path) || !IsSavedSelection(selected) || selected.baseProfile)
            {
                return;
            }
            // 文件选择和构建确认是两次独立的交互，返回后重新核对目标。
            if (!ConfirmBase(selected, path) || !IsSavedSelection(selected) || selected.baseProfile)
            {
                return;
            }

            Run(Operation.BuildBase, result =>
            {
                result.Report = HybridCLRBuildPipeline.BuildBasePlayer(result.Profile, new BuildPlayerOptions
                {
                    target = result.Profile.target,
                    targetGroup = BuildTargetGroup.Standalone,
                    subtarget = (int)StandaloneBuildSubtarget.Player,
                    scenes = EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray(),
                    options = result.Profile.development ? BuildOptions.Development : BuildOptions.None,
                    locationPathName = Path.GetFullPath(path)
                });
            });
        }

        private static bool ConfirmBase(HybridCLRBuildProfile selected, string path) =>
            EditorUtility.DisplayDialog("构建新基座",
                $"配置  {selected.name}\nPlayer 输出  {path}\n冻结基线  {selected.baselineDirectory}\n\n" +
                "将构建完整 Addressables 内容和原生 Player。请使用新建或空的本地输出目录。",
                "构建", "取消");

        private void BuildUpdate()
        {
            var selected = profile;
            if (!IsSavedSelection(selected) || !ConfirmUpdate(selected))
            {
                return;
            }
            if (IsSavedSelection(selected))
            {
                Run(Operation.BuildUpdate, result => result.Report = HybridCLRBuildPipeline.PublishPatch(result.Profile));
            }
        }

        private static bool ConfirmUpdate(HybridCLRBuildProfile selected) =>
            EditorUtility.DisplayDialog("构建内容更新",
                $"配置  {selected.name}\n冻结基线  {selected.baselineDirectory}\n\n" +
                "将编译代码并校验冻结基座，随后在本地构建 Addressables 内容更新。运行中的应用需要重启以加载更新后的代码。",
                "构建更新", "取消");

        // 结果页只能重做原只读检查，不重放构建和资源登记。
        private void RunCheck(Operation operation)
        {
            if (operation == Operation.Inspect)
            {
                Run(operation, result => result.Inspection = HybridCLRProfileTools.Inspect(result.Profile));
            }
            else if (operation == Operation.Preflight)
            {
                Run(operation, result => result.Report = HybridCLRBuildPipeline.Validate(result.Profile));
            }
        }

        private void Run(Operation operation, Action<OperationResult> action)
        {
            if (!profile || !ReferenceEquals(_displayedProfile, profile))
            {
                return;
            }
            var result = new OperationResult(operation, profile);
            try
            {
                action(result);
            }
            catch (Exception error) when (!(error is ExitGUIException))
            {
                result.Error = error;
            }

            if (this && _view != null && profile && ReferenceEquals(profile, result.Profile))
            {
                _result = result;
                _page = Page.Result;
                BuildResult();
                UpdatePanes();
            }
        }

        private static ScrollView AddPane(VisualElement parent, string name)
        {
            var pane = new ScrollView { name = name };
            pane.contentContainer.AddToClassList("hybrid-content");
            parent.Add(pane);
            return pane;
        }

        private static VisualElement AddCard(VisualElement parent)
        {
            var card = new VisualElement();
            card.AddToClassList("yl-card");
            parent.Add(card);
            return card;
        }

        private static VisualElement AddRow(VisualElement parent, string name)
        {
            var row = new VisualElement { name = name };
            row.AddToClassList("yl-form-row");
            parent.Add(row);
            return row;
        }

        private static Label AddText(VisualElement parent, string text, string style)
        {
            var label = new Label(text) { enableRichText = false };
            label.AddToClassList(style);
            parent.Add(label);
            return label;
        }

        private static Button AddButton(VisualElement parent, string name, string text, Action action, bool primary = false)
        {
            var button = new Button(action) { name = name, text = text };
            button.AddToClassList(primary ? "yl-primary" : "yl-secondary");
            parent.Add(button);
            return button;
        }
    }
}
