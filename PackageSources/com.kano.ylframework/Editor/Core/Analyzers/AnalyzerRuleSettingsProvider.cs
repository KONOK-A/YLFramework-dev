using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Help;

namespace YLFramework.Editor.Core.Analyzers
{
    /// <summary>展示分析器接入证据并编辑业务叶子规则集的 Project Settings 页面。</summary>
    /// <remarks>本地覆盖、编译图与编译活动分别观察，均不被当作诊断规则已实际执行的证明。</remarks>
    internal sealed class AnalyzerRuleSettingsProvider : SettingsProvider
    {
        internal const string SettingsPath = "Project/YLFramework/Analyzers";
        private const string DllName = "YLFramework.Analyzers.dll";
        private const string CompileActivityKey = "YLFramework.Analyzers.Settings.CompileActivity";
        private const string AwaitingCompilation = "已写入，等待编译";
        private const string ObservingCompilation = "等待编译完成";
        private const string UnobservedCompilation = "未完整观察本轮编译";
        private const float CompactWidth = 340;
        private const float ActionWidth = 104;
        private const float DocumentWidth = 52;
        private const float ColumnGap = 6;
        private const float ButtonHeight = 20;
        private static readonly string[] _actionValues = { null, "Warning", "Error", "None" };
        private static readonly GUIContent[] _actionLabels =
        {
            new GUIContent("继承", "移除本地覆盖，级别由编译配置决定。"),
            new GUIContent("Warning", "为目标程序集报告警告。"),
            new GUIContent("Error", "报告错误，可能阻止目标程序集编译。"),
            new GUIContent("None", "关闭目标程序集中的这条规则。")
        };
        // 编辑意图与磁盘读取快照、待应用预览分开保存；再次编辑规则会使旧预览失效。
        private readonly Dictionary<string, string> _changes = new Dictionary<string, string>(StringComparer.Ordinal);
        private CompilerTarget[] _assemblies = Array.Empty<CompilerTarget>();
        private string _targetName;
        private GUIContent[] _assemblyLabels = Array.Empty<GUIContent>();
        private string _root;
        private int _selected;
        private RuleSetPreview _loaded;
        private RuleSetPreview _preview;
        private string _scopeBlock;
        private string _message;
        private MessageType _messageType;
        private string _activity;
        private bool _hasObservedCompilationStart;
        private bool _hasCompileErrors;
        private Vector2 _scroll;
        private VisualElement _settingsRoot;
        private float _contentWidth;
        private bool _showConnection;
        private bool _showXml;
        private int _dllCount;
        // null 表示缺少可核实的证据，不能按 false 或接入成功展示。
        private bool? _hasLabel;
        private bool? _isPlatformImportDisabled;
        private bool? _hasExplicitReference;
        private bool? _isIncluded;
        private string _dllDetails;
        private string _readError;

        /// <summary>配置设置页入口、标题与搜索关键词，不在构造时读取或修改规则文件。</summary>
        private AnalyzerRuleSettingsProvider() : base(SettingsPath, SettingsScope.Project)
        {
            label = "分析器规则";
            keywords = new HashSet<string>(AnalyzerRuleCatalog.Rules.Select(rule => rule.Id)
                .Concat(new[] { "YLFramework", "分析器", "Analyzers", "ruleset", "Warning", "Error", "Inject", "Panel", "Audio" }));
        }

        /// <summary>供 Unity 设置页发现机制创建页面实例。</summary>
        [SettingsProvider]
        internal static SettingsProvider CreateProvider() => new AnalyzerRuleSettingsProvider();

        /// <summary>重新订阅当前页面所需的编译事件，并刷新程序集与配置快照。</summary>
        /// <param name="searchContext">Unity 传入的设置搜索上下文。</param>
        /// <param name="rootElement">Unity 提供的根节点；本页使用 OnGUI 绘制。</param>
        public override void OnActivate(string searchContext, VisualElement rootElement)
        {
            OnDeactivate();
            CompilationPipeline.compilationStarted += CompilationStarted;
            CompilationPipeline.assemblyCompilationFinished += AssemblyFinished;
            CompilationPipeline.compilationFinished += CompilationFinished;
            _settingsRoot = rootElement;
            _activity = SessionState.GetString(CompileActivityKey, "");
            if (_activity is AwaitingCompilation or ObservingCompilation)
            {
                SetCompileActivity(UnobservedCompilation);
            }
            Refresh();
        }

        /// <summary>解除本页面的编译事件订阅；重复调用不会累积监听。</summary>
        public override void OnDeactivate()
        {
            CompilationPipeline.compilationStarted -= CompilationStarted;
            CompilationPipeline.assemblyCompilationFinished -= AssemblyFinished;
            CompilationPipeline.compilationFinished -= CompilationFinished;
            _settingsRoot = null;
            _hasObservedCompilationStart = false;
            _hasCompileErrors = false;
        }

        /// <summary>绘制接入状态、规则和预览，保存入口固定在内容滚动区下方。</summary>
        public override void OnGUI(string searchContext)
        {
            if (Event.current.type == EventType.Layout || _contentWidth <= 0)
            {
                // Project Settings 的 IMGUI 视图宽度包含左侧导航，实际内容区由根容器决定。
                float paneWidth = _settingsRoot?.contentRect.width ?? 0;
                _contentWidth = paneWidth > 0 ? paneWidth : EditorGUIUtility.currentViewWidth;
            }
            bool compact = _contentWidth < CompactWidth;
            string block = _scopeBlock ?? _loaded?.BlockedReason;
            using (var scroll = new EditorGUILayout.ScrollViewScope(_scroll))
            {
                _scroll = scroll.scrollPosition;
                DrawTarget(compact);
                if (_selected < 0)
                {
                    EditorGUILayout.HelpBox(_scopeBlock, MessageType.Warning);
                    return;
                }

                block = _scopeBlock ?? _loaded?.BlockedReason;
                DrawConnection();
                if (block != null)
                {
                    EditorGUILayout.HelpBox("当前目标只读\n" + block, MessageType.Warning);
                }
                if (_message != null)
                {
                    EditorGUILayout.HelpBox(_message, _messageType);
                }
                DrawPreview();

                if (_loaded != null)
                {
                    EditorGUILayout.Space(8);
                    EditorGUILayout.LabelField("分析器规则", EditorStyles.boldLabel);
                    foreach (var rule in AnalyzerRuleCatalog.Rules)
                    {
                        DrawRule(rule, compact, block == null);
                    }
                }
            }

            DrawFooter(compact, block);
        }

        private void DrawTarget(bool compact)
        {
            if (_assemblies.Length != 0)
            {
                var label = new GUIContent("目标程序集", _targetName);
                if (compact)
                {
                    EditorGUILayout.LabelField(label);
                    label = GUIContent.none;
                }

                int selected = EditorGUILayout.Popup(label, _selected, _assemblyLabels);
                if (selected >= 0 && selected != _selected && ConfirmDiscard())
                {
                    _changes.Clear();
                    _scroll = Vector2.zero;
                    _selected = selected;
                    _targetName = _assemblies[selected].Name;
                    ReadSelection();
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                var refresh = new GUIContent("刷新", "重新读取程序集、接入状态和 .ruleset。");
                if (DrawButton(refresh))
                {
                    Refresh();
                }
                if (DrawButton(new GUIContent("帮助", "打开框架帮助中的 Core。")))
                {
                    HelpWindow.Open("core");
                }
            }
        }

        private void DrawConnection()
        {
            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("接入状态", EditorStyles.boldLabel);
            string connection = _readError == null
                ? ConnectionStatus(_dllCount, _hasLabel, _isPlatformImportDisabled, _hasExplicitReference, _isIncluded)
                : "读取失败";
            EditorGUILayout.LabelField("接入检查 · " + connection, EditorStyles.wordWrappedLabel);
            string activity = DescribeCompileActivity(_activity, EditorApplication.isCompiling,
                EditorUtility.scriptCompilationFailed);
            EditorGUILayout.LabelField("编译活动 · " + activity, EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField(new GUIContent("实际规则执行未核实",
                "接入检查和编译活动提供当前观察结果。规则最终级别由实际编译配置决定。"), EditorStyles.miniLabel);

            _showConnection = EditorGUILayout.Foldout(_showConnection, "接入详情", true);
            if (!_showConnection)
            {
                return;
            }
            if (_readError != null)
            {
                EditorGUILayout.HelpBox(_readError, MessageType.Warning);
            }
            else
            {
                var details = DescribeConnection(_dllCount, _hasLabel, _isPlatformImportDisabled,
                    _hasExplicitReference, _isIncluded, EditorApplication.isCompiling,
                    EditorUtility.scriptCompilationFailed || _hasCompileErrors);
                EditorGUILayout.LabelField(details, EditorStyles.wordWrappedMiniLabel);
            }
            if (!string.IsNullOrEmpty(_dllDetails))
            {
                EditorGUILayout.SelectableLabel(_dllDetails, EditorStyles.wordWrappedLabel, GUILayout.MinHeight(64));
            }

            var observed = _assemblies[_selected].RuleSet;
            DrawPath("编译配置中的 .ruleset", string.IsNullOrEmpty(observed) ? "未发现或尚未刷新" : observed);
            if (_loaded == null || string.IsNullOrEmpty(_loaded.TargetPath))
            {
                return;
            }

            DrawPath("目标 .ruleset", _loaded.TargetPath);
            if (DrawButton(new GUIContent("定位规则文件", "目标文件尚未创建时定位所在目录。")))
            {
                var path = _loaded.TargetPath;
                EditorUtility.RevealInFinder(File.Exists(path) ? path : Path.GetDirectoryName(path));
            }
            var includes = _loaded.ObservedFiles.Keys
                .Where(path => path.EndsWith(".ruleset", StringComparison.OrdinalIgnoreCase) &&
                    !AnalyzerRuleSetFile.PathComparer.Equals(path, _loaded.TargetPath));
            foreach (var include in includes)
            {
                DrawPath("Include 来源", include);
            }
        }

        private static void DrawPath(string label, string path)
        {
            EditorGUILayout.LabelField(new GUIContent(label, path));
            EditorGUILayout.SelectableLabel(path, EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight));
        }

        private void DrawRule(AnalyzerRuleInfo rule, bool compact, bool canEdit)
        {
            _loaded.LocalActions.TryGetValue(rule.Id, out var original);
            var desired = _changes.TryGetValue(rule.Id, out var pending) ? pending : original;
            int originalIndex = Array.IndexOf(_actionValues, original);
            var labels = originalIndex >= 0 ? _actionLabels : _actionLabels
                .Append(new GUIContent(original, "保留文件中的原始级别。")).ToArray();
            int current = Array.IndexOf(_actionValues, desired);
            if (current < 0)
            {
                current = _actionValues.Length;
            }

            var title = new GUIContent($"{rule.Id}  {rule.Title}", rule.Description);
            float line = EditorGUIUtility.singleLineHeight;
            float titleHeight = compact
                ? EditorStyles.wordWrappedLabel.CalcHeight(title, Mathf.Max(60, _contentWidth - 24))
                : line;
            var row = EditorGUILayout.GetControlRect(false, compact ? titleHeight + ColumnGap / 2 + line : line);
            float controlY = compact ? row.yMax - line : row.y;
            var document = new Rect(row.xMax - DocumentWidth, controlY, DocumentWidth, line);
            float actionX = compact ? row.x : document.x - ColumnGap - ActionWidth;
            var action = Rect.MinMaxRect(actionX, controlY, document.x - ColumnGap, controlY + line);
            var heading = new Rect(row.x, row.y, compact ? row.width : action.x - row.x - ColumnGap, titleHeight);
            EditorGUI.LabelField(heading, title, compact ? EditorStyles.wordWrappedLabel : EditorStyles.label);

            int selected;
            using (new EditorGUI.DisabledScope(!canEdit))
            {
                selected = EditorGUI.Popup(action, GUIContent.none, current, labels);
            }
            if (selected >= 0 && selected < labels.Length && selected != current)
            {
                SetRuleAction(rule.Id, original, selected == _actionValues.Length ? original : _actionValues[selected]);
            }
            var help = new GUIContent("文档", $"打开 {rule.Id} 的说明。");
            if (GUI.Button(document, help))
            {
                var path = global::YLFramework.Editor.Common.FrameworkPackagePaths.FullPath(
                    typeof(AnalyzerRuleSettingsProvider).Assembly, "Documentation~/Modules/Attributes.md");
                if (File.Exists(path))
                {
                    Application.OpenURL(new Uri(path).AbsoluteUri + "#" + rule.DocumentationAnchor);
                }
            }
        }

        /// <summary>将意图与原始本地覆盖比较，回到原值会清除该规则的待应用修改。</summary>
        internal void SetRuleAction(string id, string original, string desired)
        {
            if (string.Equals(original, desired, StringComparison.Ordinal))
            {
                _changes.Remove(id);
            }
            else
            {
                _changes[id] = desired;
            }
            _preview = null;
            _showXml = false;
            _message = null;
        }

        private void DrawPreview()
        {
            if (_preview?.HasChanges != true)
            {
                return;
            }

            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("更改预览", EditorStyles.boldLabel);
            DrawPath("将写入的 .ruleset", _preview.TargetPath);
            foreach (var rule in AnalyzerRuleCatalog.Rules)
            {
                if (_changes.TryGetValue(rule.Id, out var current))
                {
                    _preview.LocalActions.TryGetValue(rule.Id, out var previous);
                    EditorGUILayout.LabelField($"{rule.Id}  {previous ?? "继承"} → {current ?? "继承"}",
                        EditorStyles.wordWrappedLabel);
                }
            }

            _showXml = EditorGUILayout.Foldout(_showXml, "查看 XML", true);
            if (_showXml)
            {
                if (string.IsNullOrEmpty(_preview.OriginalText))
                {
                    EditorGUILayout.LabelField("原文件尚不存在。", EditorStyles.miniLabel);
                }
                else
                {
                    DrawXml("原文", _preview.OriginalText);
                }
                DrawXml("将写入", _preview.ProposedText);
            }
        }

        private void DrawXml(string label, string text)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(label, EditorStyles.boldLabel, GUILayout.ExpandWidth(true));
                var copy = new GUIContent("复制", "将完整 XML 复制到剪贴板。");
                if (GUILayout.Button(copy, GUILayout.Width(52), GUILayout.Height(EditorGUIUtility.singleLineHeight)))
                {
                    EditorGUIUtility.systemCopyBuffer = text;
                }
            }
            float width = Mathf.Max(64, _contentWidth - 42);
            var style = EditorStyles.textArea;
            float height = Mathf.Max(52, style.CalcHeight(new GUIContent(text), width) + 4);
            EditorGUILayout.SelectableLabel(text, style, GUILayout.Height(height));
        }

        private void DrawFooter(bool compact, string block)
        {
            EditorGUILayout.Space(5);
            var separator = EditorGUILayout.GetControlRect(false, 1);
            EditorGUI.DrawRect(separator, EditorGUIUtility.isProSkin
                ? new Color(0.23f, 0.23f, 0.23f) : new Color(0.67f, 0.67f, 0.67f));
            EditorGUILayout.Space(5);
            string status = _changes.Count == 0 ? "无待应用更改" :
                _preview?.CanApply == true ? $"已预览 {_changes.Count} 项" : $"待预览 {_changes.Count} 项";
            EditorGUILayout.LabelField(status, EditorStyles.miniLabel);

            var row = EditorGUILayout.GetControlRect(false, compact ? ButtonHeight * 2 + ColumnGap : ButtonHeight);
            float width = compact ? row.width : (row.width - ColumnGap) * 0.5f;
            var previewButton = new Rect(row.x, row.y, width, ButtonHeight);
            var applyButton = compact
                ? new Rect(row.x, previewButton.yMax + ColumnGap, width, ButtonHeight)
                : new Rect(previewButton.xMax + ColumnGap, row.y, width, ButtonHeight);
            using (new EditorGUI.DisabledScope(block != null || _loaded == null || _changes.Count == 0))
            {
                if (GUI.Button(previewButton, new GUIContent("预览更改", "生成 .ruleset 预览，供应用前检查。")))
                {
                    PreviewChanges();
                }
            }

            using (new EditorGUI.DisabledScope(block != null || _preview?.CanApply != true ||
                EditorApplication.isCompiling || EditorApplication.isUpdating ||
                EditorApplication.isPlayingOrWillChangePlaymode || BuildPipeline.isBuildingPlayer))
            {
                if (GUI.Button(applyButton, new GUIContent("应用并重新编译", "写入已预览的本地覆盖并请求 Unity 重新编译。")))
                {
                    ApplyPreview();
                }
            }
        }

        private void PreviewChanges()
        {
            if (_selected < 0 || _scopeBlock != null || _loaded?.BlockedReason != null)
            {
                return;
            }
            var target = _assemblies[_selected];
            _preview = AnalyzerRuleSetFile.Preview(_root, target.Name, target.Definition, _changes);
            _message = _preview.BlockedReason ?? (_preview.HasChanges ? null : "没有需要写入的更改。");
            _messageType = _preview.BlockedReason == null ? MessageType.Info : MessageType.Warning;
            _showXml = false;
            _scroll = Vector2.zero;
            Repaint();
        }

        private static bool DrawButton(GUIContent content) => GUILayout.Button(content, GUILayout.Height(ButtonHeight));

        // DLL 列表、规则路径和写入边界都取自同一次 GetAssemblies。草稿只随用户切换目标或成功应用而清空。
        internal sealed class CompilerTarget
        {
            internal readonly string Name;
            internal readonly string Definition;
            internal readonly string ScopeBlock;
            internal readonly string RuleSet;
            internal readonly string[] Analyzers;

            internal CompilerTarget(string name, string definition, string scopeBlock, string ruleSet, string[] analyzers)
            {
                Name = name;
                Definition = definition;
                ScopeBlock = scopeBlock;
                RuleSet = ruleSet;
                Analyzers = analyzers;
            }
        }

        private void Refresh()
        {
            var root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            var targets = new List<CompilerTarget>();
            foreach (var assembly in CompilationPipeline.GetAssemblies(AssembliesType.Editor))
            {
                bool referencesRuntime = assembly.assemblyReferences.Any(reference => reference.name == "YLFramework.Runtime");
                if (assembly.name != "YLFramework.Runtime" && !referencesRuntime)
                {
                    continue;
                }

                var definition = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(assembly.name);
                string block = ConfigurationBlock(root, assembly.name, definition, referencesRuntime, assembly.sourceFiles);
                targets.Add(new CompilerTarget(assembly.name, definition, block,
                    assembly.compilerOptions.RoslynAnalyzerRulesetPath, assembly.compilerOptions.RoslynAnalyzerDllPaths));
            }

            RefreshCompilerState(root, targets);
        }

        internal void RefreshCompilerState(string root, IEnumerable<CompilerTarget> targets)
        {
            _root = root;
            _assemblies = targets.OrderBy(target => target.Name, StringComparer.Ordinal).ToArray();
            _assemblyLabels = _assemblies.Select(target => new GUIContent(target.Name, target.Name)).ToArray();
            if (_targetName == null && _assemblies.Length > 0)
            {
                _targetName = (_assemblies.FirstOrDefault(target => target.ScopeBlock == null) ?? _assemblies[0]).Name;
            }

            _selected = Array.FindIndex(_assemblies, target => target.Name == _targetName);
            ReadSelection();
        }

        private void ReadSelection()
        {
            _preview = null;
            _showXml = false;
            _loaded = null;
            _message = null;
            _scopeBlock = _targetName == null ? "未找到与 YLFramework.Runtime 相关的程序集。" :
                $"当前编译图中找不到 {_targetName}。已保留草稿，请检查程序集名称和引用。";
            if (_selected >= 0)
            {
                var target = _assemblies[_selected];
                _scopeBlock = target.ScopeBlock;
                _loaded = AnalyzerRuleSetFile.Preview(_root, target.Name, target.Definition, new Dictionary<string, string>());
            }
            RefreshConnection();
        }

        /// <summary>只读检查唯一 DLL、导入设置和当前编译图；无法判定的项目保留未知状态。</summary>
        private void RefreshConnection()
        {
            _dllCount = 0;
            _hasLabel = _isPlatformImportDisabled = _hasExplicitReference = _isIncluded = null;
            _dllDetails = null;
            _readError = null;
            try
            {
                var paths = AssetDatabase.FindAssets("YLFramework.Analyzers").Select(AssetDatabase.GUIDToAssetPath)
                    .Where(path => Path.GetFileName(path) == DllName).Distinct(StringComparer.Ordinal).ToArray();
                _dllCount = paths.Length;
                if (paths.Length != 1)
                {
                    return;
                }
                var path = paths[0];
                var full = FullPath(_root, path);
                var asset = AssetDatabase.LoadMainAssetAtPath(path);
                if (asset != null)
                {
                    _hasLabel = AssetDatabase.GetLabels(asset).Contains("RoslynAnalyzer", StringComparer.Ordinal);
                }
                var importer = AssetImporter.GetAtPath(path) as PluginImporter;
                if (importer != null)
                {
                    var serialized = new SerializedObject(importer);
                    var explicitReference = serialized.FindProperty("m_IsExplicitlyReferenced");
                    _hasExplicitReference = explicitReference?.propertyType == SerializedPropertyType.Boolean
                        ? explicitReference.boolValue
                        : (bool?)null;
                    var platforms = serialized.FindProperty("m_PlatformData");
                    if (platforms != null && platforms.isArray)
                    {
                        var disabled = !importer.GetCompatibleWithAnyPlatform() && !importer.GetCompatibleWithEditor();
                        var known = true;
                        for (var index = 0; index < platforms.arraySize; index++)
                        {
                            var enabled = platforms.GetArrayElementAtIndex(index).FindPropertyRelative("second.enabled");
                            if (enabled == null || enabled.propertyType != SerializedPropertyType.Boolean)
                            {
                                known = false;
                                continue;
                            }
                            disabled &= !enabled.boolValue;
                        }
                        _isPlatformImportDisabled = known ? disabled : (bool?)null;
                    }
                }
                if (_selected >= 0 && _assemblies[_selected].Analyzers != null)
                {
                    _isIncluded = _assemblies[_selected].Analyzers.Any(candidate =>
                        AnalyzerRuleSetFile.PathComparer.Equals(FullPath(_root, candidate), full));
                }
                using var sha = SHA256.Create();
                using var stream = File.OpenRead(full);
                _dllDetails = path + "\n版本：" + AssemblyName.GetAssemblyName(full).Version + "\nSHA256：" +
                    BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is BadImageFormatException)
            {
                _readError = "接入读取失败，实际生效未核实：" + exception.Message;
            }
        }

        /// <summary>确认 Error 后写入既有预览，再导入规则文件并请求编译。</summary>
        private void ApplyPreview()
        {
            if (_selected < 0 || _scopeBlock != null || _preview?.CanApply != true)
            {
                return;
            }
            if (_changes.Any(change => change.Value == "Error") && !EditorUtility.DisplayDialog("将规则设为 Error",
                "Error 可能阻止目标程序集编译。可在此把该规则改为 Warning，或按项目策略恢复继承。", "应用", "取消"))
            {
                return;
            }

            string path = _preview.TargetPath;
            try
            {
                AnalyzerRuleSetFile.Apply(_preview);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _preview = null;
                _showXml = false;
                _message = "规则文件写入失败，请刷新后重新预览。\n" + exception.Message;
                _messageType = MessageType.Error;
                Repaint();
                return;
            }

            // 到这里规则已写入。后续导入或请求编译失败只影响编译器接收新规则，不能把文件保存也报告为失败。
            SetCompileActivity(AwaitingCompilation);
            try
            {
                _changes.Clear();
                ReadSelection();
                _message = "已写入规则文件。\n" + path;
                _messageType = MessageType.Info;
                var relative = Path.GetRelativePath(_root, path).Replace('\\', '/');
                AssetDatabase.ImportAsset(relative, ImportAssetOptions.ForceUpdate);
                if (!EditorApplication.isCompiling)
                {
                    CompilationPipeline.RequestScriptCompilation();
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                SetCompileActivity("已写入，导入或请求编译失败");
                _message = _activity + "。\n" + path + "\n" + exception.Message;
                _messageType = MessageType.Error;
            }
            Repaint();
        }

        /// <summary>切换目标前确认可丢弃尚未应用的编辑意图。</summary>
        private bool ConfirmDiscard() => _changes.Count == 0 || EditorUtility.DisplayDialog("尚未应用的规则修改",
            "切换目标会丢弃尚未应用的修改。继续？", "丢弃并继续", "取消");

        /// <summary>开始观察新一轮编译活动，重置错误标记并刷新页面。</summary>
        private void CompilationStarted(object context)
        {
            _hasObservedCompilationStart = true;
            _hasCompileErrors = false;
            SetCompileActivity(ObservingCompilation);
            Repaint();
        }

        /// <summary>汇总本轮任意程序集的编译错误，不把零诊断等同于规则执行成功。</summary>
        private void AssemblyFinished(string path, CompilerMessage[] messages)
            => _hasCompileErrors |= messages.Any(message => message.type == CompilerMessageType.Error);

        /// <summary>更新本轮编译观察结果，并重新读取 DLL 与编译图接入证据。</summary>
        private void CompilationFinished(object context)
        {
            string activity = UnobservedCompilation;
            if (_hasObservedCompilationStart)
            {
                activity = _hasCompileErrors ? "编译失败" : "编译完成";
            }

            SetCompileActivity(activity);
            _hasObservedCompilationStart = false;
            Refresh();
            Repaint();
        }

        /// <summary>优先展示 Unity 当前编译状况，同时标记来自历史观察的结果。</summary>
        internal static string DescribeCompileActivity(string activity, bool isCompiling, bool hasCurrentErrors)
        {
            if (isCompiling)
            {
                return "正在编译";
            }

            if (hasCurrentErrors)
            {
                return "当前有编译错误";
            }

            return activity switch
            {
                "编译完成" => "上次观察到编译完成",
                "编译失败" => "上次观察到编译失败",
                null or "" => "尚未观察到编译",
                _ => activity
            };
        }

        private void SetCompileActivity(string activity)
        {
            _activity = activity;
            // 重新编译可能触发域重载，设置页重新激活后仍能展示本次观察结果。
            SessionState.SetString(CompileActivityKey, activity);
        }

        /// <summary>将已知或未知的接入证据组合成状态说明，与实际规则执行结论保持区分。</summary>
        internal static string DescribeConnection(int dllCount, bool? hasLabel, bool? isPlatformImportDisabled,
            bool? hasExplicitReference, bool? isIncluded, bool isCompiling, bool hasFailed)
        {
            var status = ConnectionStatus(dllCount, hasLabel, isPlatformImportDisabled, hasExplicitReference, isIncluded,
                isCompiling, hasFailed);
            return status + "，实际规则执行未核实。";
        }

        private static string ConnectionStatus(int dllCount, bool? hasLabel, bool? isPlatformImportDisabled,
            bool? hasExplicitReference, bool? isIncluded, bool isCompiling = false, bool hasFailed = false)
        {
            string reason;
            if (dllCount == 0)
            {
                reason = "未找到分析器 DLL";
            }
            else if (dllCount != 1)
            {
                reason = "存在多份分析器 DLL";
            }
            else if (hasLabel != true)
            {
                reason = "RoslynAnalyzer 标签缺失或无法核实";
            }
            else if (isPlatformImportDisabled != true)
            {
                reason = "导入平台未全部禁用或无法核实";
            }
            else if (hasExplicitReference != true)
            {
                reason = "Auto Reference（Runtime）未关闭或无法核实";
            }
            else if (isIncluded != true)
            {
                reason = "当前编译图未包含分析器或无法核实";
            }
            else if (isCompiling)
            {
                reason = "等待编译完成";
            }
            else if (hasFailed)
            {
                reason = "编译失败";
            }
            else
            {
                reason = "接入结构检查通过";
            }
            return reason;
        }

        /// <summary>限定直接引用 Runtime 且包含 Assets 业务源码的可配置目标；返回 null 表示未发现范围阻断。</summary>
        internal static string ConfigurationBlock(string root, string name, string definition, bool referencesRuntime, IEnumerable<string> sources)
        {
            if (!referencesRuntime)
            {
                return "没有直接引用 YLFramework.Runtime，作用域未确认。";
            }
            if (definition == null && !AnalyzerRuleSetFile.IsPredefined(name))
            {
                return "未知预定义程序集。";
            }
            if (definition != null && definition.Replace('\\', '/').StartsWith("Packages/", StringComparison.Ordinal))
            {
                return "Packages、框架自有或工程外程序集只读。";
            }
            var assets = FullPath(root, "Assets") + Path.DirectorySeparatorChar;
            var framework = FullPath(root, "Assets/YLFramework") + Path.DirectorySeparatorChar;
            var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (definition != null && (!FullPath(root, definition).StartsWith(assets, comparison) ||
                FullPath(root, definition).StartsWith(framework, comparison)))
            {
                return "Packages、框架自有或工程外程序集只读。";
            }
            if (sources == null || !sources.Any(source => !source.Replace('\\', '/').StartsWith("Packages/", StringComparison.Ordinal) &&
                FullPath(root, source).StartsWith(assets, comparison) &&
                !FullPath(root, source).StartsWith(framework, comparison)))
            {
                return "没有可配置的 Assets 业务源码。";
            }
            return null;
        }

        /// <summary>包虚拟路径按真实安装身份解析，业务相对路径才以指定工程根为基准。</summary>
        private static string FullPath(string root, string path)
        {
            var assetPath = path.Replace('\\', '/');
            if (!Path.IsPathRooted(path) && assetPath.StartsWith("Packages/", StringComparison.Ordinal))
            {
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(assetPath);
                if (package == null)
                {
                    throw new IOException("无法确定已安装包的标识，资产路径为 " + assetPath);
                }
                var relative = assetPath.Substring(package.assetPath.Length).TrimStart('/');
                return Path.GetFullPath(Path.Combine(package.resolvedPath, relative));
            }
            return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(root, path));
        }
    }
}
