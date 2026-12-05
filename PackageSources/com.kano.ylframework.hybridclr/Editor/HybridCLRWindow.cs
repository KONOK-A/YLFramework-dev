using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Resource;

namespace YLFramework.Integrations.HybridCLR.Editor
{
    /// <summary>编排 Addressables 原生基座及内容更新构建。</summary>
    public sealed class HybridCLRWindow : EditorWindow
    {
        private const float ToolbarPadding = 6;
        private const float ToolbarControlHeight = 20;
        private const float ToolbarHeight = ToolbarControlHeight + ToolbarPadding * 2;
        private const float FooterHeight = 22;
        private const float PaneGap = 8;
        private const float WideWindowWidth = 720;
        private const float TabHeight = 22;

        private static readonly string[] _wideTabs = { "构建", "结果" };
        private static readonly string[] _narrowTabs = { "配置", "构建", "结果" };
        private static readonly string[] _identityFields =
        {
            nameof(HybridCLRBuildProfile.projectId), nameof(HybridCLRBuildProfile.target),
            nameof(HybridCLRBuildProfile.development), nameof(HybridCLRBuildProfile.appContentCompatibilityId),
            nameof(HybridCLRBuildProfile.schemaVersion)
        };
        private static readonly string[] _addressablesFields =
        {
            nameof(HybridCLRBuildProfile.addressableSettings), nameof(HybridCLRBuildProfile.codeGroup)
        };
        private static readonly string[] _pathFields =
        {
            nameof(HybridCLRBuildProfile.generatedAssetDirectory), nameof(HybridCLRBuildProfile.baselineDirectory),
            nameof(HybridCLRBuildProfile.baseProfile)
        };
        private static readonly string[] _assemblyFields = { nameof(HybridCLRBuildProfile.hotUpdateAssemblies) };

        [SerializeField] private HybridCLRBuildProfile profile;
        private HybridCLRBuildProfile _displayedProfile;
        private Page _page;
        private Vector2 _profileScroll;
        private Vector2 _buildScroll;
        private Vector2 _resultScroll;
        private bool _showIdentity = true;
        private bool _showAddressables = true;
        private bool _showPaths = true;
        private bool _showAssemblies;
        private bool _showDiagnostics;
        private bool _isDarkSkin;
        private GUIStyle _toolbarStyle;
        private GUIStyle _valueStyle;
        private OperationResult _result;

        [MenuItem("YLFramework/HybridCLR 构建", false, 11)]
        private static void Open() => GetWindow<HybridCLRWindow>();

        private void OnEnable()
        {
            titleContent = new GUIContent("YL HybridCLR 构建");
            minSize = new Vector2(360, 240);
        }

        private void OnGUI()
        {
            SelectProfile(profile);
            if (Event.current.type == EventType.Layout)
            {
                _result?.RefreshProfileState();
            }

            var previous = profile;
            DrawToolbar(position.width);
            if (!ReferenceEquals(profile, previous))
            {
                GUI.FocusControl(null);
                GUIUtility.ExitGUI();
            }

            var body = new Rect(0, ToolbarHeight, position.width,
                Mathf.Max(0, position.height - ToolbarHeight - FooterHeight));
            if (profile)
            {
                DrawBody(body);
            }
            else
            {
                GUILayout.BeginArea(new Rect(PaneGap, body.y + PaneGap, body.width - PaneGap * 2,
                    Mathf.Max(0, body.height - PaneGap)));
                try
                {
                    EditorGUILayout.HelpBox("请从顶栏选择或新建构建配置。", MessageType.Info);
                    DrawRelatedTools(body.width);
                }
                finally
                {
                    GUILayout.EndArea();
                }
            }

            DrawFooter();
        }

        private void DrawToolbar(float width)
        {
            // 原生工具栏背景有固定高度。按实际矩形绘制，给控件和底线各自留出空间。
            bool isDark = EditorGUIUtility.isProSkin;
            if (_toolbarStyle == null || _isDarkSkin != isDark)
            {
                _isDarkSkin = isDark;
                _toolbarStyle = new GUIStyle(EditorStyles.toolbar) { fixedHeight = 0 };
                _valueStyle = null;
            }

            GUI.Box(new Rect(0, 0, width, ToolbarHeight), GUIContent.none, _toolbarStyle);
            const float LabelWidth = 58;
            const float ActionWidth = 48;
            const float ActionGap = 6;
            const float ActionsWidth = (ActionWidth + ActionGap) * 3;
            bool isCompact = width < 330;
            float reserved = isCompact ? ActionWidth + ActionGap : ActionsWidth;
            GUI.Label(new Rect(PaneGap, ToolbarPadding, LabelWidth, ToolbarControlHeight), "构建配置",
                EditorStyles.boldLabel);
            var fieldHeight = EditorGUIUtility.singleLineHeight;
            var field = new Rect(PaneGap + LabelWidth, ToolbarPadding + (ToolbarControlHeight - fieldHeight) / 2,
                Mathf.Max(0, width - PaneGap * 2 - LabelWidth - reserved), fieldHeight);
            var selection = EditorGUI.ObjectField(field, profile, typeof(HybridCLRBuildProfile), false);
            SelectProfile(selection as HybridCLRBuildProfile);

            var action = new Rect(field.xMax + ActionGap, ToolbarPadding, ActionWidth, ToolbarControlHeight);
            if (isCompact)
            {
                DrawToolbarMenu(action);
                return;
            }

            using (new EditorGUI.DisabledScope(!profile))
            {
                if (GUI.Button(action, new GUIContent("定位", "在 Project 中定位当前构建配置")))
                {
                    EditorGUIUtility.PingObject(profile);
                }
            }

            action.x += ActionWidth + ActionGap;
            if (GUI.Button(action, new GUIContent("新建", "新建 Addressables 构建配置")))
            {
                CreateProfile();
            }

            action.x += ActionWidth + ActionGap;
            using (new EditorGUI.DisabledScope(!profile || !EditorUtility.IsDirty(profile)))
            {
                if (GUI.Button(action, new GUIContent("保存", "保存当前构建配置")))
                {
                    SaveProfile(profile);
                }
            }
        }

        private void DrawToolbarMenu(Rect anchor)
        {
            if (!EditorGUI.DropdownButton(anchor, new GUIContent("操作"), FocusType.Keyboard))
            {
                return;
            }

            var selected = profile;
            var menu = new GenericMenu();
            var locate = new GUIContent("定位当前配置");
            var save = new GUIContent("保存当前配置");
            if (selected)
            {
                menu.AddItem(locate, false, () => EditorGUIUtility.PingObject(selected));
            }
            else
            {
                menu.AddDisabledItem(locate);
            }

            menu.AddItem(new GUIContent("新建配置"), false, CreateProfile);
            if (selected && EditorUtility.IsDirty(selected))
            {
                menu.AddItem(save, false, () => SaveProfile(selected));
            }
            else
            {
                menu.AddDisabledItem(save);
            }

            menu.DropDown(anchor);
        }

        private void CreateProfile()
        {
            var path = EditorUtility.SaveFilePanelInProject(
                "新建 HybridCLR 构建配置", "HybridCLRBuildProfile", "asset", "请选择新配置的保存路径。");
            if (!string.IsNullOrEmpty(path))
            {
                EditAsset("新建配置失败", () => SelectProfile(HybridCLRProfileTools.Create(path)));
                Repaint();
            }
        }

        private static void SaveProfile(HybridCLRBuildProfile selected)
        {
            if (selected)
            {
                EditAsset("保存配置失败", () => AssetDatabase.SaveAssetIfDirty(selected));
            }
        }

        private void DrawBody(Rect body)
        {
            bool isWide = body.width >= WideWindowWidth;
            var right = body;
            if (isWide)
            {
                float leftWidth = Mathf.Floor(body.width * 0.42f);
                var left = new Rect(0, body.y, leftWidth, body.height);
                DrawPane(left, ref _profileScroll, () => DrawProfile(left.width));
                if (Event.current.type == EventType.Repaint)
                {
                    var color = new Color(0, 0, 0, EditorGUIUtility.isProSkin ? 0.45f : 0.2f);
                    EditorGUI.DrawRect(new Rect(leftWidth + PaneGap / 2, body.y, 1, body.height), color);
                }

                right.xMin = leftWidth + PaneGap;
            }

            var tabs = new Rect(right.x + PaneGap, right.y + 6, right.width - PaneGap * 2, TabHeight);
            int selected = isWide ? (_page == Page.Result ? 1 : 0) : (int)_page;
            int next = GUI.Toolbar(tabs, selected, isWide ? _wideTabs : _narrowTabs);
            if (selected != next)
            {
                OpenPage((Page)(next + (isWide ? 1 : 0)));
            }

            right.yMin = tabs.yMax + 2;
            if (!isWide && _page == Page.Profile)
            {
                DrawPane(right, ref _profileScroll, () => DrawProfile(right.width));
            }
            else if (_page == Page.Result)
            {
                DrawPane(right, ref _resultScroll, DrawResultPage);
            }
            else
            {
                DrawPane(right, ref _buildScroll, () => DrawBuildPage(isWide, right.width));
            }
        }

        private static void DrawPane(Rect area, ref Vector2 scroll, Action draw)
        {
            area.xMin += PaneGap;
            area.xMax -= PaneGap;
            GUILayout.BeginArea(area);
            try
            {
                using var view = new EditorGUILayout.ScrollViewScope(scroll);
                scroll = view.scrollPosition;
                EditorGUILayout.Space(6);
                draw();
                EditorGUILayout.Space(8);
            }
            finally
            {
                GUILayout.EndArea();
            }
        }

        private void DrawProfile(float width)
        {
            EditorGUILayout.LabelField(new GUIContent(profile.name, AssetDatabase.GetAssetPath(profile)),
                EditorStyles.boldLabel);
            DrawRelatedTools(width);

            float oldLabelWidth = EditorGUIUtility.labelWidth;
            bool wasWideMode = EditorGUIUtility.wideMode;
            EditorGUIUtility.labelWidth = Mathf.Clamp(width * 0.36f, 112, 150);
            EditorGUIUtility.wideMode = true;
            try
            {
                using var data = new SerializedObject(profile);
                data.Update();
                DrawProfileSection(data, "构建身份", ref _showIdentity, _identityFields);
                DrawProfileSection(data, "Addressables", ref _showAddressables, _addressablesFields);
                DrawProfileSection(data, "路径与基座", ref _showPaths, _pathFields);
                DrawProfileSection(data, "热更新程序集", ref _showAssemblies, _assemblyFields,
                    "留空时使用官方登记的全部热更新程序集。");

                data.ApplyModifiedProperties();
            }
            finally
            {
                EditorGUIUtility.wideMode = wasWideMode;
                EditorGUIUtility.labelWidth = oldLabelWidth;
            }
        }

        private static void DrawProfileSection(SerializedObject data, string label, ref bool isExpanded, string[] fields,
            string hint = null)
        {
            EditorGUILayout.Space(6);
            isExpanded = EditorGUILayout.BeginFoldoutHeaderGroup(isExpanded, label);
            EditorGUILayout.EndFoldoutHeaderGroup();
            if (!isExpanded)
            {
                return;
            }

            if (hint != null)
            {
                DrawHint(hint);
            }

            foreach (var field in fields)
            {
                using var property = data.FindProperty(field);
                HybridCLRBuildProfileInspector.DrawProperty(property);
            }
        }

        private static void DrawRelatedTools(float width)
        {
            using var row = width >= 280 ? new EditorGUILayout.HorizontalScope() : null;
            if (GUILayout.Button("打开 HybridCLR 官方设置", EditorStyles.miniButton))
            {
                SettingsService.OpenProjectSettings("Project/HybridCLR Settings");
            }

            if (GUILayout.Button("打开资源工作台", EditorStyles.miniButton))
            {
                ResourceWorkbenchWindow.OpenWorkbench();
            }
        }

        private void DrawBuildPage(bool isWide, float width)
        {
            string mode = profile.development ? "Development Build" : "常规构建";
            DrawHint($"目标  {profile.target}  ·  {mode}");
            DrawHint(profile.baseProfile ? $"已绑定基座所属配置  {profile.baseProfile.name}" : "基座归属  当前配置");

            DrawHeading("构建前检查");
            if (isWide)
            {
                using var row = new EditorGUILayout.HorizontalScope();
                float columnWidth = Mathf.Floor((width - PaneGap * 5) / 2);
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(columnWidth)))
                {
                    DrawInputCheck();
                }

                using (new EditorGUILayout.VerticalScope(GUILayout.Width(columnWidth)))
                {
                    DrawEnvironmentCheck();
                }
            }
            else
            {
                DrawInputCheck();
                DrawEnvironmentCheck();
            }

            DrawHeading("资源登记");
            DrawHint("将已有生成资产登记到所选代码分组。完成后请手动保存对应分组和设置。");
            if (GUILayout.Button("登记已生成的 Addressables 条目"))
            {
                Run(Operation.Register, result => HybridCLRProfileTools.MapGeneratedResources(result.Profile));
            }

            DrawHeading("新原生基座");
            DrawHint("生成完整 Addressables 内容、Windows x64 Player 和新冻结基线。请使用新建或空的 Player 输出目录。");
            bool isBound = profile.baseProfile;
            if (isBound)
            {
                EditorGUILayout.HelpBox($"请通过所属配置「{profile.baseProfile.name}」构建新基座。", MessageType.Info);
            }

            using (new EditorGUI.DisabledScope(isBound))
            {
                if (GUILayout.Button("构建新基座", GUILayout.Height(24)))
                {
                    BuildBase();
                }
            }

            DrawHeading("冻结基座内容更新");
            DrawHint("使用冻结基座与归档的 Addressables 内容状态构建更新。运行中的应用重启后加载新代码。");
            if (GUILayout.Button("构建内容更新", GUILayout.Height(24)))
            {
                BuildUpdate();
            }
        }

        private void DrawInputCheck()
        {
            if (GUILayout.Button("检查构建输入（只读）"))
            {
                Run(Operation.Inspect, result => result.Inspection = HybridCLRProfileTools.Inspect(result.Profile));
            }

            DrawHint("检查程序集、目录和 Addressables 映射。");
        }

        private void DrawEnvironmentCheck()
        {
            if (GUILayout.Button("检查原生构建环境"))
            {
                Run(Operation.Preflight, result => result.Report = HybridCLRBuildPipeline.Validate(result.Profile));
            }

            DrawHint("检查保存状态、目标平台和原生工具链。");
        }

        private void BuildBase()
        {
            var selected = profile;
            var path = EditorUtility.SaveFilePanel("新建 Windows 原生 Player", "", "YLHybridCLR.exe", "exe");
            if (!string.IsNullOrEmpty(path) && EditorUtility.DisplayDialog("构建新基座",
                $"配置  {selected.name}\nPlayer 输出  {path}\n冻结基线  {selected.baselineDirectory}\n\n" +
                "将构建完整 Addressables 内容和原生 Player。请使用新建或空的本地输出目录。",
                "构建", "取消") && selected && ReferenceEquals(profile, selected))
            {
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
        }

        private void BuildUpdate()
        {
            var selected = profile;
            if (EditorUtility.DisplayDialog("构建内容更新",
                $"配置  {selected.name}\n冻结基线  {selected.baselineDirectory}\n\n" +
                "将编译代码并校验冻结基座，随后在本地构建 Addressables 内容更新。运行中的应用需要重启以加载更新后的代码。",
                "构建更新", "取消") && selected && ReferenceEquals(profile, selected))
            {
                Run(Operation.BuildUpdate, result => result.Report = HybridCLRBuildPipeline.PublishPatch(result.Profile));
            }
        }

        private void DrawFooter()
        {
            var area = new Rect(0, position.height - FooterHeight, position.width, FooterHeight);
            string text = profile
                ? (EditorUtility.IsDirty(profile) ? "配置有未保存修改" : "配置已保存")
                : "未选择构建配置";
            if (_result != null)
            {
                text += "  ·  " + _result.Status;
                if (_result.IsStale)
                {
                    text += "（修改前）";
                }
            }

            GUI.Box(area, GUIContent.none, EditorStyles.toolbar);
            area.xMin += PaneGap;
            area.xMax -= PaneGap;
            GUI.Label(area, new GUIContent(text, text), EditorStyles.miniLabel);
        }

        private void SelectProfile(HybridCLRBuildProfile selected)
        {
            profile = selected ? selected : null;
            if (ReferenceEquals(_displayedProfile, profile))
            {
                return;
            }

            _displayedProfile = profile;
            _page = Page.Profile;
            _profileScroll = Vector2.zero;
            _buildScroll = Vector2.zero;
            _resultScroll = Vector2.zero;
            _result = null;
        }

        private void OpenPage(Page page)
        {
            _page = page;
            GUI.FocusControl(null);
            Repaint();
            GUIUtility.ExitGUI();
        }

        private static void DrawHeading(string title)
        {
            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
        }

        private static void DrawHint(string hint) => EditorGUILayout.LabelField(hint, EditorStyles.wordWrappedMiniLabel);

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

        private void Run(Operation operation, Action<OperationResult> action)
        {
            var result = new OperationResult(operation, profile);
            try
            {
                action(result);
            }
            catch (Exception error) when (!(error is ExitGUIException))
            {
                result.Error = error;
            }

            if (profile && ReferenceEquals(profile, result.Profile))
            {
                _result = result;
                _resultScroll = Vector2.zero;
                _showDiagnostics = false;
                OpenPage(Page.Result);
            }
        }

        private void DrawResultPage()
        {
            var result = _result;
            if (result == null)
            {
                EditorGUILayout.HelpBox("执行检查、登记或构建后，结果会显示在这里。", MessageType.Info);
                return;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(result.Status, EditorStyles.boldLabel);
                if (GUILayout.Button("复制报告", GUILayout.Width(72)))
                {
                    EditorGUIUtility.systemCopyBuffer = FormatResult(result);
                }
            }

            EditorGUILayout.LabelField(new GUIContent($"配置  {result.ProfileName}", result.ProfilePath),
                EditorStyles.miniLabel);
            if (result.IsStale)
            {
                EditorGUILayout.HelpBox("配置已修改，此结果来自修改前的配置。", MessageType.Warning);
            }

            if (result.Error != null)
            {
                EditorGUILayout.HelpBox(result.Error.Message, MessageType.Error);
                DrawDiagnostics(result);
            }
            else if (result.Inspection != null)
            {
                DrawInspection(result.Inspection);
            }
            else if (result.Report != null)
            {
                DrawBuildResult(result);
            }
            else if (result.Kind == Operation.Register)
            {
                EditorGUILayout.HelpBox("已登记生成条目。请手动保存对应分组和设置。", MessageType.Info);
            }
        }

        private static void DrawInspection(HybridCLRProfileInspection inspection)
        {
            foreach (var error in inspection.Errors)
            {
                EditorGUILayout.HelpBox(error, MessageType.Error);
            }

            foreach (var warning in inspection.Warnings)
            {
                EditorGUILayout.HelpBox(warning, MessageType.Warning);
            }

            DrawHeading("程序集");
            DrawHint(inspection.Assemblies.Length == 0 ? "无可用程序集结果" : string.Join("、", inspection.Assemblies));
            if (inspection.Dependencies.Length > 0)
            {
                DrawHeading("包含的热更依赖");
                DrawHint(string.Join("、", inspection.Dependencies));
            }
        }

        private void DrawBuildResult(OperationResult result)
        {
            var report = result.Report;
            var firstFailure = report.Stages.FirstOrDefault(stage => !stage.HasSucceeded);
            if (firstFailure != null)
            {
                string failure = StageLabel(firstFailure.Name) + "失败";
                string reason = firstFailure.Error.Message;
                EditorGUILayout.HelpBox(failure == result.Status ? reason : $"{failure}\n{reason}", MessageType.Error);
            }

            if (report.Stages.Count > 0)
            {
                DrawHeading("已执行阶段");
                foreach (var stage in report.Stages)
                {
                    DrawHint(FormatStage(stage));
                }
            }

            var outputs = GetOutputs(result);
            if (outputs.Count > 0)
            {
                DrawHeading(report.HasSucceeded ? "构建输出" : "部分输出");
                foreach (var output in outputs)
                {
                    DrawCopyableValue(output.Label, output.Value);
                }
            }

            if (firstFailure != null || report.Stages.Any(stage => stage.Diagnostics.Count > 0))
            {
                DrawDiagnostics(result);
            }
        }

        private void DrawCopyableValue(string title, string value)
        {
            EditorGUILayout.LabelField(title, EditorStyles.miniLabel);

            using var row = new EditorGUILayout.HorizontalScope();
            _valueStyle ??= new GUIStyle(EditorStyles.textField) { clipping = TextClipping.Clip };
            var rect = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight, GUILayout.MinWidth(0));
            GUI.Label(rect, new GUIContent(value, value), _valueStyle);
            if (GUILayout.Button(new GUIContent("复制", $"复制{title}"), GUILayout.Width(48)))
            {
                EditorGUIUtility.systemCopyBuffer = value;
            }
        }

        private void DrawDiagnostics(OperationResult result)
        {
            EditorGUILayout.Space(8);
            _showDiagnostics = EditorGUILayout.BeginFoldoutHeaderGroup(_showDiagnostics, "异常与诊断");
            EditorGUILayout.EndFoldoutHeaderGroup();
            if (_showDiagnostics)
            {
                EditorGUILayout.LabelField(FormatDiagnostics(result), EditorStyles.wordWrappedLabel);
            }
        }

        private static List<(string Label, string Value)> GetOutputs(OperationResult result)
        {
            var report = result.Report;
            var resource = report.ResourceBuild;
            var outputs = new List<(string Label, string Value)>();
            Add("代码包 ID", report.Manifest?.CodePackageId);
            Add("Player 路径", report.PlayerBuild != null ? report.PlayerBuild.summary.outputPath : null);
            Add("Addressables 配置 ID", resource?.ProfileId);
            Add("Addressables 输出路径", resource?.Result?.OutputPath);
            Add("Addressables 内容状态文件", resource?.ContentStatePath);
            Add(result.Kind == Operation.BuildUpdate ? "使用的冻结基线目录" : "冻结基线目录", report.BaselineDirectory);
            return outputs;

            void Add(string label, string value)
            {
                if (!string.IsNullOrEmpty(value))
                {
                    outputs.Add((label, value));
                }
            }
        }

        private static string FormatResult(OperationResult result)
        {
            var text = new StringBuilder(result.Status);
            text.AppendLine().Append("配置  ").AppendLine(result.ProfileName);
            text.AppendLine(result.ProfilePath);
            if (result.IsStale)
            {
                text.AppendLine("配置已修改，此结果来自修改前的配置。");
            }

            if (result.Inspection != null)
            {
                foreach (var error in result.Inspection.Errors)
                {
                    text.Append("错误  ").AppendLine(error);
                }

                foreach (var warning in result.Inspection.Warnings)
                {
                    text.Append("警告  ").AppendLine(warning);
                }

                text.Append("程序集  ").AppendLine(string.Join("、", result.Inspection.Assemblies));
                if (result.Inspection.Dependencies.Length > 0)
                {
                    text.Append("包含的热更依赖  ").AppendLine(string.Join("、", result.Inspection.Dependencies));
                }
            }

            if (result.Report != null)
            {
                foreach (var stage in result.Report.Stages)
                {
                    text.AppendLine(FormatStage(stage, includeId: true));
                }

                var outputs = GetOutputs(result);
                if (outputs.Count > 0)
                {
                    text.AppendLine(result.Report.HasSucceeded ? "构建输出" : "部分输出");
                    foreach (var (label, value) in outputs)
                    {
                        text.Append(label).Append("  ").AppendLine(value);
                    }
                }
            }

            string diagnostics = FormatDiagnostics(result);
            if (diagnostics.Length != 0)
            {
                text.AppendLine().AppendLine("异常与诊断").AppendLine(diagnostics);
            }

            return text.ToString().TrimEnd();
        }

        private static string FormatDiagnostics(OperationResult result)
        {
            if (result.Error != null)
            {
                return result.Error.ToString();
            }

            var text = new StringBuilder();
            if (result.Report != null)
            {
                foreach (var stage in result.Report.Stages)
                {
                    if (stage.Error == null && stage.Diagnostics.Count == 0)
                    {
                        continue;
                    }

                    text.AppendLine(FormatStage(stage, includeId: true));
                    if (stage.Error != null)
                    {
                        text.AppendLine(stage.Error.ToString());
                    }

                    foreach (var diagnostic in stage.Diagnostics)
                    {
                        text.AppendLine(diagnostic);
                    }
                }
            }

            return text.ToString().TrimEnd();
        }

        private static string FormatStage(HybridCLRBuildStageResult stage, bool includeId = false)
        {
            string label = StageLabel(stage.Name);
            if (includeId && label != stage.Name)
            {
                label += $" [{stage.Name}]";
            }

            return label + (stage.HasSucceeded ? "  ·  成功" : "  ·  失败");
        }

        private static string StageLabel(string name) => name switch
        {
            "Preflight" => "原生构建环境检查",
            "PlayerPreflight" => "Player 构建选项检查",
            "Compile" => "编译程序集",
            "Il2CppDef" => "生成 Il2CppDef",
            "LinkXml" => "生成 link.xml",
            "EmptyMethodBridge" => "生成空 MethodBridge",
            "StripAot" => "裁剪 AOT 程序集",
            "FullMethodBridge" => "生成完整 MethodBridge",
            "Manifest" => "生成代码清单",
            "PayloadCommit" => "写入代码资产",
            "AddressablesContent" => "构建 Addressables 内容",
            "Player" => "构建原生 Player",
            "Baseline" => "冻结基线",
            "ReadBaseline" => "读取冻结基线",
            "PatchCompatibility" => "校验补丁兼容性",
            "AddressablesContentUpdate" => "构建 Addressables 内容更新",
            _ => name
        };

        private enum Page
        {
            Profile,
            Build,
            Result
        }

        private enum Operation
        {
            Inspect,
            Preflight,
            Register,
            BuildBase,
            BuildUpdate
        }

        private sealed class OperationResult
        {
            private readonly string _inputState;

            public HybridCLRBuildProfile Profile
            {
                get;
            }
            public string ProfileName
            {
                get;
            }
            public string ProfilePath
            {
                get;
            }
            public Operation Kind
            {
                get;
            }
            public HybridCLRProfileInspection Inspection
            {
                get; set;
            }
            public HybridCLRBuildReport Report
            {
                get; set;
            }
            public Exception Error
            {
                get; set;
            }
            public bool IsStale
            {
                get; private set;
            }

            private bool HasSucceeded => Error == null &&
                (Inspection?.HasSucceeded ?? Report?.HasSucceeded ?? Kind == Operation.Register);

            public string Status
            {
                get
                {
                    string title = Kind switch
                    {
                        Operation.Inspect => "构建输入检查",
                        Operation.Preflight => "原生构建环境检查",
                        Operation.Register => "资源登记",
                        Operation.BuildBase => "新基座构建",
                        _ => "内容更新构建"
                    };
                    if (!HasSucceeded)
                    {
                        return title + "失败";
                    }

                    return title + (Kind is Operation.Inspect or Operation.Preflight ? "通过" : "完成");
                }
            }

            public OperationResult(Operation kind, HybridCLRBuildProfile profile)
            {
                Kind = kind;
                Profile = profile;
                ProfileName = profile.name;
                ProfilePath = AssetDatabase.GetAssetPath(profile);
                _inputState = EditorJsonUtility.ToJson(profile);
            }

            public void RefreshProfileState()
            {
                // Inspector 在本窗口刷新前保存时，脏计数可能已还原。布局时比对实际输入。
                IsStale = !string.Equals(_inputState, EditorJsonUtility.ToJson(Profile), StringComparison.Ordinal);
            }
        }
    }
}
