using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Resource;

namespace YLFramework.Editor.Core
{
    /// <summary>在业务目录中生成一个 Module，可显式选择独立程序集。</summary>
    public class CreateModuleCommand : EditorWindow
    {
        /// <summary>在 Project 视图的 Assets/Create 下打开生成窗口的菜单路径。</summary>
        public const string MenuPath = "Assets/Create/YLFramework/Core/Module";

        private const string WindowTitle = "YL Module 生成器";
        private const string ModuleTemplate = @"namespace {Namespace}
{
    /// <summary>由 ModuleManager 显式启动的业务模块。Instance 只查询已登记的实例。</summary>
    public class {ModuleName} : global::YLFramework.Core.SingletonModule<{ModuleName}>
    {
{Options}        /// <summary>在可选配表加载后、默认场景加载前登记本模块的 Model 和 Controller。</summary>
        protected override void OnRegister()
        {
        }

        /// <summary>完成可选的场景加载和 View 挂接后启动业务，例如打开首个 Panel。</summary>
        protected override void OnStart()
        {
        }
    }
}
";

        private string _moduleName = "MainModule";
        private string _outputDirectory = "Assets";
        private string _namespaceName = "Game";
        private bool _createAssembly;
        private string _projectName = string.Empty;
        private bool _isBaseModule;
        private string _defaultStartUpScene = string.Empty;
        private string _manualNamespace;
        private string _directoryIssue;
        private string _namespaceIssue;
        private string _assemblyIssue;
        private string _assemblyName;
        private string _nameIssue;
        private string _projectIssue;
        private string _projectWarning;
        private bool _isOutputOccupied;
        private ModuleOutput _output;
        private string _generationIssue;
        private string _generationDetails;

        private YLEditorForm _form;
        private ObjectField _directoryField;
        private TextField _namespaceField;
        private Label _directoryError;
        private Label _namespaceError;
        private Label _assemblyError;
        private Button _restoreNamespace;
        private Button _showIssue;
        private Label _nameError;
        private Label _projectError;
        private Label _warning;
        private Label _outputPath;
        private Label _files;
        private Label _assembly;
        private Label _occupancy;
        private Label _unavailable;
        private VisualElement _previewRows;
        private Button _copy;
        private Button _generate;

        private bool HasOutput => _directoryIssue == null && _namespaceIssue == null &&
            _nameIssue == null && _assemblyIssue == null;
        private bool CanGenerate => HasOutput && _projectIssue == null && !_isOutputOccupied;

        internal readonly struct ModuleOutput
        {
            internal readonly string Directory;
            internal readonly string SourceFile;
            internal readonly string AssemblyFile;
            internal readonly string TypeName;
            internal bool Independent => AssemblyFile != null;

            internal ModuleOutput(string name, string directory, string namespaceName, bool createAssembly)
            {
                Directory = createAssembly ? directory + "/" + name : directory;
                SourceFile = name + ".cs";
                AssemblyFile = createAssembly ? name + ".asmdef" : null;
                TypeName = namespaceName + "." + name;
            }
        }

        private void OnEnable()
        {
            titleContent = new GUIContent(WindowTitle);
            minSize = new Vector2(360, 260);
            RefreshValidation();
        }

        /// <summary>通过创建菜单打开可缩放的模块参数窗口。</summary>
        [MenuItem(MenuPath, false, 10)]
        private static void CreateModuleItem()
        {
            bool alreadyOpen = HasOpenInstances<CreateModuleCommand>();
            var window = GetWindow<CreateModuleCommand>(true, WindowTitle);
            var path = AssetDatabase.GetAssetPath(Selection.activeObject);
            if (!string.IsNullOrEmpty(path) && !AssetDatabase.IsValidFolder(path))
            {
                path = Path.GetDirectoryName(path)?.Replace('\\', '/');
            }
            window.SelectDirectory(string.IsNullOrEmpty(path) ? "Assets" : path);
            if (!alreadyOpen && !window.docked)
            {
                window.position = new Rect(window.position.position, new Vector2(560, 460));
            }
        }

        private void OnFocus() => RefreshValidation();

        private void OnProjectChange() => RefreshValidation();

        private void CreateGUI()
        {
            _form = null;
            rootVisualElement.Clear();
            if (!YLEditorTheme.Apply(rootVisualElement))
            {
                return;
            }

            _form = new YLEditorForm(rootVisualElement, "模块信息",
                "选择 Assets 下可写的运行时目录。改选目录时会从邻近程序集重新建议命名空间。" +
                "默认沿用业务程序集，勾选独立程序集会新建同名子目录和 asmdef。", "输出预览");
            AddModuleFields();
            AddOutputPreview();
            _showIssue = new Button(ShowIssue) { name = "module-show-issue", text = "查看问题" };
            _form.Actions.Add(_showIssue);
            _generate = new Button(Generate) { name = "module-generate", text = "生成 Module" };
            _generate.AddToClassList("yl-primary");
            _form.Actions.Add(_generate);
            RefreshValidation();
        }

        private void AddModuleFields()
        {
            var fields = _form.Fields;
            _directoryField = new ObjectField("业务目录")
            {
                name = "module-directory",
                objectType = typeof(DefaultAsset),
                allowSceneObjects = false
            };
            YLEditorForm.AddField(fields, _directoryField, null, asset =>
                SelectDirectory(AssetDatabase.GetAssetPath(asset)));
            _directoryError = YLEditorForm.AddIssue(fields, "module-directory-issue");
            _namespaceField = new TextField("命名空间") { name = "module-namespace" };
            YLEditorForm.AddField(fields, _namespaceField, _namespaceName, value =>
            {
                _manualNamespace = value;
                _namespaceName = value;
                HandleOutputChange();
            });

            _namespaceError = YLEditorForm.AddIssue(fields, "module-namespace-issue");
            _restoreNamespace = new Button(RestoreNamespace)
            {
                name = "module-namespace-restore",
                text = "已按目录更新 · 恢复原命名空间"
            };
            _restoreNamespace.style.alignSelf = Align.FlexStart;
            fields.Add(_restoreNamespace);

            var module = new TextField("Module 类名")
            {
                name = "module-name",
                tooltip = "用于 C# 类名和文件名，例如 MainModule。"
            };
            YLEditorForm.AddField(fields, module, _moduleName, value =>
            {
                _moduleName = value;
                HandleOutputChange();
            });
            _nameError = YLEditorForm.AddIssue(fields, "module-issue");

            var assembly = new Toggle("独立程序集")
            {
                name = "module-assembly",
                tooltip = "在新子目录中创建 .cs 和 .asmdef。默认只添加脚本，沿用业务目录所在程序集。"
            };
            YLEditorForm.AddField(fields, assembly, _createAssembly, value =>
            {
                _createAssembly = value;
                HandleOutputChange();
            });
            _assemblyError = YLEditorForm.AddIssue(fields, "module-assembly-issue");

            var baseModule = new Toggle("基础模块")
            {
                name = "module-base",
                tooltip = "写入 IsBaseModule，勾选后由 ModuleManager.Shutdown 统一关闭。"
            };
            YLEditorForm.AddField(fields, baseModule, _isBaseModule, value =>
            {
                _isBaseModule = value;
                HandleInputChange();
            });

            var options = new Label("资源与启动（可选）");
            options.AddToClassList("yl-card-title");
            options.AddToClassList("yl-form-section");
            fields.Add(options);
            var project = new TextField("资源项目名")
            {
                name = "module-project",
                tooltip = "写入 ProjectName，留空沿用模块类名。官方 Provider 使用 ProjectName/地址 匹配 Addressables 资源。"
            };
            YLEditorForm.AddField(fields, project, _projectName, value =>
            {
                _projectName = value;
                ValidateProjectName();
                HandleInputChange();
            });
            _projectError = YLEditorForm.AddIssue(fields, "module-project-issue");
            _warning = YLEditorForm.AddIssue(fields, "module-warning", warning: true);
            var scene = new TextField("启动场景地址")
            {
                name = "module-scene",
                tooltip = "写入 DefaultStartUpScene。填写传给资源 Provider 的项目内地址，留空时跳过自动加载。"
            };
            YLEditorForm.AddField(fields, scene, _defaultStartUpScene, value =>
            {
                _defaultStartUpScene = value;
                HandleInputChange();
            });
        }

        private void AddOutputPreview()
        {
            _copy = new Button(CopyPath) { name = "module-copy", text = "复制路径" };
            _copy.AddToClassList("yl-secondary");
            _form.PreviewHeading.Add(_copy);
            _unavailable = new Label("校验通过后显示输出。");
            _unavailable.AddToClassList("yl-muted");
            _form.Preview.Add(_unavailable);
            _previewRows = new VisualElement();
            _form.Preview.Add(_previewRows);
            _outputPath = YLEditorForm.AddOutput(_previewRows, "输出目录", "module-output");
            _files = YLEditorForm.AddOutput(_previewRows, "生成文件", "module-files");
            _assembly = YLEditorForm.AddOutput(_previewRows, "所属程序集", "module-assembly-preview");
            _occupancy = YLEditorForm.AddIssue(_previewRows, "module-occupied");
        }

        private void CopyPath()
        {
            RefreshValidation();
            if (CanGenerate)
            {
                YLEditorFeedback.CopyToClipboard(_copy, _output.Directory, "已复制输出目录");
            }
        }

        private void HandleOutputChange()
        {
            ValidateModuleOutput();
            HandleInputChange();
        }

        private void HandleInputChange()
        {
            _generationIssue = null;
            _generationDetails = null;
            UpdateForm();
        }

        private void UpdateForm()
        {
            if (_form == null)
            {
                return;
            }

            _form.SetFailure(_generationIssue, _generationDetails);
            YLEditorForm.SetIssue(_directoryError, _directoryIssue);
            YLEditorForm.SetIssue(_namespaceError, _namespaceIssue);
            YLEditorForm.SetIssue(_assemblyError, _assemblyIssue);
            bool canRestore = _manualNamespace != null && _manualNamespace != _namespaceName;
            _restoreNamespace.style.display = canRestore ? DisplayStyle.Flex : DisplayStyle.None;
            _restoreNamespace.tooltip = canRestore ? _manualNamespace : null;
            YLEditorForm.SetIssue(_nameError, _nameIssue);
            YLEditorForm.SetIssue(_projectError, _projectIssue);
            YLEditorForm.SetIssue(_warning, _projectWarning);
            YLEditorForm.SetIssue(_occupancy, _isOutputOccupied ? "模块输出路径已被占用。请更换 Module 类名。" : null);

            bool hasOutput = HasOutput;
            _previewRows.style.display = hasOutput ? DisplayStyle.Flex : DisplayStyle.None;
            _unavailable.style.display = hasOutput ? DisplayStyle.None : DisplayStyle.Flex;
            _outputPath.text = hasOutput ? _output.Directory : string.Empty;
            _files.text = hasOutput ? _output.SourceFile : string.Empty;
            _assembly.text = hasOutput ? _assemblyName : string.Empty;
            if (hasOutput && _output.Independent)
            {
                _files.text += "\n" + _output.AssemblyFile;
            }
            _copy.tooltip = CanGenerate ? _output.Directory : string.Empty;
            _copy.SetEnabled(CanGenerate);
            _generate.SetEnabled(CanGenerate);
            _showIssue.style.display = CanGenerate ? DisplayStyle.None : DisplayStyle.Flex;
            _form.Status.text = _generationIssue != null ? "生成失败" :
                !CanGenerate ? "请检查输入" :
                _output.Independent ? "新建程序集 · 生成 2 个文件" : "沿用程序集 · 生成 1 个文件";
        }

        private void ShowIssue()
        {
            var issue = _directoryIssue != null ? _directoryError : _namespaceIssue != null ? _namespaceError :
                _nameIssue != null ? _nameError : _assemblyIssue != null ? _assemblyError :
                _projectIssue != null ? _projectError : _occupancy;
            _form.Scroll.ScrollTo(issue);
        }

        private void RestoreNamespace()
        {
            if (_manualNamespace != null && _manualNamespace != _namespaceName)
            {
                _namespaceField.value = _manualNamespace;
            }
        }

        private void Generate()
        {
            RefreshValidation();
            if (!CanGenerate)
            {
                _form.Scroll.scrollOffset = Vector2.zero;
                return;
            }

            try
            {
                CreateModule(_moduleName, _outputDirectory, _namespaceName, _createAssembly, _projectName,
                    _isBaseModule, _defaultStartUpScene);
            }
            catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or
                JsonException or NotSupportedException or InvalidOperationException)
            {
                ValidateModuleOutput();
                _generationIssue = error switch
                {
                    JsonException => "无法解析已有的 asmdef。请查看错误详情。",
                    _ when _isOutputOccupied => "输出路径已被占用，请检查目标或更换类名。",
                    UnauthorizedAccessException => "无法访问输出目录。请查看错误详情。",
                    ArgumentException => "生成参数无效。请查看错误详情。",
                    _ => "无法生成 Module。请检查错误详情和输出目录后再重试。"
                };
                _generationDetails = _outputDirectory + "\n\n" + error;
                UpdateForm();
                _form.Scroll.scrollOffset = Vector2.zero;
                return;
            }

            AssetDatabase.Refresh();
            Close();
        }

        private void RefreshValidation()
        {
            ValidateModuleOutput();
            ValidateProjectName();
            SyncDirectory();
            UpdateForm();
        }

        private void SelectDirectory(string directory)
        {
            _outputDirectory = directory;
            ValidateModuleOutput(suggestNamespace: true);
            SyncDirectory();
            _namespaceField?.SetValueWithoutNotify(_namespaceName);
            HandleInputChange();
        }

        private void SyncDirectory()
        {
            if (_directoryField != null)
            {
                _directoryField.SetValueWithoutNotify(AssetDatabase.LoadAssetAtPath<DefaultAsset>(_outputDirectory));
                _directoryField.tooltip = _outputDirectory + "\n改选目录时将按邻近程序集重新建议命名空间。";
            }
        }

        private void ValidateModuleOutput(bool suggestNamespace = false)
        {
            _isOutputOccupied = false;
            _directoryIssue = null;
            _assemblyIssue = null;
            _nameIssue = GetModuleNameIssue(_moduleName);
            _namespaceIssue = GetNamespaceIssue(_namespaceName);
            try
            {
                ValidateDirectory(_outputDirectory);
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                _directoryIssue = error.Message;
                return;
            }

            try
            {
                var definition = !_createAssembly || suggestNamespace ? FindDefinition(_outputDirectory) : null;
                if (suggestNamespace)
                {
                    // 仅显式改选目录时建议。未改过的建议值不进入恢复记录。
                    var suggested = (string)definition?["rootNamespace"];
                    _namespaceName = string.IsNullOrWhiteSpace(suggested) ? "Game" : suggested;
                    _namespaceIssue = GetNamespaceIssue(_namespaceName);
                }
                if (_nameIssue != null || _namespaceIssue != null)
                {
                    return;
                }

                _output = new ModuleOutput(_moduleName, _outputDirectory, _namespaceName, _createAssembly);
                _isOutputOccupied = IsOutputOccupied(_output);
                _assemblyName = _output.TypeName;
                if (!_createAssembly)
                {
                    ValidateReferences(definition);
                    // rootNamespace 不一定是程序集名。预定义程序集按 Unity 的脚本目录规则解析。
                    _assemblyName = definition?["name"]?.ToString() ??
                        Path.GetFileNameWithoutExtension(CompilationPipeline.GetAssemblyNameFromScriptPath(
                            _output.Directory + "/" + _output.SourceFile));
                }
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or JsonException)
            {
                _assemblyIssue = error.Message;
            }
        }

        private void ValidateProjectName()
        {
            _projectIssue = GetProjectNameIssue(_projectName);
            _projectWarning = null;
            if (_projectIssue != null || string.IsNullOrEmpty(_projectName))
            {
                return;
            }

            try
            {
                ResourceAddress.ValidateId(_projectName, nameof(_projectName));
            }
            catch (ArgumentException)
            {
                _projectWarning = "官方 Provider 的 ProjectName 只接受 ASCII 字母、数字、点、下划线和连字符，且不能是 . 或 ..。";
            }
        }

        private static string GetProjectNameIssue(string projectName) =>
            !string.IsNullOrEmpty(projectName) && string.IsNullOrWhiteSpace(projectName) ? "ProjectName 不能只包含空白。" : null;

        private static string GetModuleNameIssue(string moduleName)
        {
            if (string.IsNullOrEmpty(moduleName))
            {
                return "请填写 Module 类名。";
            }

            string issue = GetIdentifierIssue(moduleName, isClass: true);
            if (issue != null)
            {
                return issue;
            }
            // C# 不允许类名与该类声明的普通成员同名。
            return moduleName is ("ProjectName" or "IsBaseModule" or "DefaultStartUpScene" or "OnRegister" or "OnStart")
                ? $"{moduleName} 与模板成员重名。请选择其他类名。"
                : null;
        }

        internal static string GetIdentifierIssue(string name, bool isClass)
        {
            if (string.IsNullOrEmpty(name))
            {
                return "名称不能为空。";
            }

            // 类名也用作目录名，限制完整标识符可阻止路径分隔符混入输出路径。
            if (!Regex.IsMatch(name, @"\A[A-Za-z_][A-Za-z0-9_]*\z"))
            {
                return "使用 ASCII 字母或下划线开头，后续可包含数字。";
            }

            const string ReservedNames = @"\A(__arglist|__makeref|__reftype|__refvalue|abstract|as|base|bool|break|byte|case|catch|char|checked|class|const|continue|decimal|default|delegate|do|double|else|enum|event|explicit|extern|false|finally|fixed|float|for|foreach|goto|if|implicit|in|int|interface|internal|is|lock|long|namespace|new|null|object|operator|out|override|params|private|protected|public|readonly|ref|return|sbyte|sealed|short|sizeof|stackalloc|static|string|struct|switch|this|throw|true|try|typeof|uint|ulong|unchecked|unsafe|ushort|using|virtual|void|volatile|while)\z";
            if (Regex.IsMatch(name, ReservedNames))
            {
                return $"{name} 是 C# 保留的关键字。请选择其他类名。";
            }

            if (isClass && Application.platform == RuntimePlatform.WindowsEditor)
            {
                const string WindowsDeviceNames = @"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\z";
                if (Regex.IsMatch(name, WindowsDeviceNames, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                {
                    return "此类名是 Windows 保留的设备名称。请选择其他类名。";
                }

                const int MaxFileNameLength = 255;
                if (name.Length > MaxFileNameLength - ".asmdef.meta".Length)
                {
                    return "类名过长，生成的 .asmdef.meta 文件名将超过 Windows 上限。";
                }
            }

            return null;
        }

        internal static string GetNamespaceIssue(string namespaceName) =>
            string.IsNullOrEmpty(namespaceName) ||
                namespaceName.Split('.').Any(part => GetIdentifierIssue(part, isClass: false) != null)
                ? "命名空间须由点号分隔的有效 C# 标识符组成。"
                : null;

        private static bool IsOccupied(string path) =>
            Directory.Exists(path) || File.Exists(path) || File.Exists(path + ".meta") || Directory.Exists(path + ".meta");

        private static bool IsOutputOccupied(ModuleOutput output) =>
            IsOccupied(output.Independent ? output.Directory : output.Directory + "/" + output.SourceFile);

        internal static void ValidateDirectory(string directory)
        {
            if (string.IsNullOrEmpty(directory) || (directory != "Assets" && !directory.StartsWith("Assets/", StringComparison.Ordinal)) ||
                directory.Split('/').Any(part => part.Length == 0 || part.StartsWith(".", StringComparison.Ordinal) ||
                    part.EndsWith("~", StringComparison.Ordinal) || part.Contains('\\') ||
                    part.Equals("Editor", StringComparison.OrdinalIgnoreCase) ||
                    part.Equals("StreamingAssets", StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("请选择 Assets 内的运行时业务目录：" + directory);
            }

            AssetNameTools.ValidateOutputDirectory(directory);
            if (!Directory.Exists(directory) || (AssetDatabase.IsValidFolder(directory) && !AssetDatabase.IsOpenForEdit(directory)))
            {
                throw new IOException("请选择已存在且可写的业务目录：" + directory);
            }
        }

        // 文件可能刚由调用方写入，还没有经过 AssetDatabase 导入。
        internal static JObject FindDefinition(string directory)
        {
            for (string parent = directory; !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
            {
                var files = Directory.EnumerateFiles(parent).Where(path =>
                    path.EndsWith(".asmdef", StringComparison.OrdinalIgnoreCase) ||
                    path.EndsWith(".asmref", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (files.Length == 0)
                {
                    continue;
                }
                if (files.Length != 1 || (File.GetAttributes(files[0]) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("无法确认程序集归属：" + parent);
                }
                var definition = JObject.Parse(File.ReadAllText(files[0]));
                if (files[0].EndsWith(".asmdef", StringComparison.OrdinalIgnoreCase))
                {
                    return definition;
                }

                var reference = (string)definition["reference"];
                var path = string.IsNullOrEmpty(reference) ? null : ResolveDefinitionPath(reference);
                var asset = string.IsNullOrEmpty(path) ? null :
                    AssetDatabase.LoadAssetAtPath<UnityEditorInternal.AssemblyDefinitionAsset>(path);
                if (!asset)
                {
                    throw new IOException("无法解析程序集引用：" + files[0]);
                }
                return JObject.Parse(asset.text);
            }
            return null;
        }

        internal static string ResolveDefinitionPath(string reference) =>
            reference?.StartsWith("GUID:", StringComparison.Ordinal) == true
                ? AssetDatabase.GUIDToAssetPath(reference.Substring(5))
                : CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(reference);

        private static void ValidateReferences(JObject definition)
        {
            if (definition == null)
            {
                // YLFramework.Runtime 启用了 autoReferenced，预定义程序集可直接引用。
                return;
            }
            const string Runtime = "YLFramework.Runtime";
            var runtimePath = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(Runtime);
            if (definition["references"] is JArray references &&
                references.Values<string>().Any(name => name == Runtime || (!string.IsNullOrEmpty(runtimePath) &&
                    name?.StartsWith("GUID:", StringComparison.Ordinal) == true && ResolveDefinitionPath(name) == runtimePath)))
            {
                return;
            }
            throw new IOException($"程序集 {definition["name"]} 缺少对 {Runtime} 的直接引用。请在业务 asmdef 中添加引用后重试。");
        }

        /// <summary>生成一个由应用显式启动的模块类，可选择同时创建独立的运行时程序集。</summary>
        /// <param name="moduleName">类名和文件名主体。以英文字母或下划线开头，后续可含数字，不可与模板成员重名。</param>
        /// <param name="outputDirectory">已有且可写的 Assets 相对目录，使用正斜杠，避开 Editor、StreamingAssets 和隐藏目录。</param>
        /// <param name="namespaceName">类所属命名空间，由点号分隔的有效标识符组成。</param>
        /// <param name="createAssembly">默认仅生成脚本。为 true 时新建同名子目录，写入脚本及引用运行时的 asmdef。</param>
        /// <param name="projectName">资源项目标识。null 或空串沿用模块类名，仅含空白的名称会被拒绝。</param>
        /// <param name="baseModule">默认为普通模块。为 true 时生成基础模块，随应用统一关闭。</param>
        /// <param name="defaultStartUpScene">项目内的启动场景地址。非空时须装配 Core 资源服务并异步启动，null 或空串跳过加载。</param>
        /// <remarks>
        /// 复用业务 asmdef 时须已直接引用 YLFramework.Runtime。此方法只创建新文件，不改写既有程序集，不注册 Undo。
        /// 代码调用方负责刷新 AssetDatabase，菜单入口会在成功后刷新。
        /// </remarks>
        /// <exception cref="ArgumentException">类名、命名空间或项目标识不符合生成要求。</exception>
        /// <exception cref="InvalidOperationException">输出位置不属于允许的运行时目录，或目录存在链接等冲突。</exception>
        /// <exception cref="IOException">程序集归属或引用不满足要求、目标已被占用，或文件写入失败。</exception>
        /// <exception cref="Newtonsoft.Json.JsonException">无法解析已有的程序集定义或引用。</exception>
        public static void CreateModule(string moduleName, string outputDirectory, string namespaceName,
            bool createAssembly = false, string projectName = "", bool baseModule = false, string defaultStartUpScene = "")
        {
            if (GetModuleNameIssue(moduleName) is string nameIssue)
            {
                throw new ArgumentException(nameIssue, nameof(moduleName));
            }
            if (GetNamespaceIssue(namespaceName) is string namespaceIssue)
            {
                throw new ArgumentException(namespaceIssue, nameof(namespaceName));
            }
            if (GetProjectNameIssue(projectName) is string projectIssue)
            {
                throw new ArgumentException(projectIssue, nameof(projectName));
            }

            ValidateDirectory(outputDirectory);
            if (!createAssembly)
            {
                ValidateReferences(FindDefinition(outputDirectory));
            }
            var output = new ModuleOutput(moduleName, outputDirectory, namespaceName, createAssembly);
            CheckIdentity(output);
            if (IsOutputOccupied(output))
            {
                throw new IOException("模块输出路径已被占用，请更换类名：" + output.Directory);
            }

            var options = new StringBuilder();
            if (!string.IsNullOrEmpty(projectName))
            {
                options.Append("        /// <summary>本模块加载配表、场景和按名查找 View 时使用的资源项目标识。</summary>\n");
                options.Append("        public override string ProjectName => ").Append(JsonConvert.SerializeObject(projectName)).Append(";\n");
            }
            if (baseModule)
            {
                options.Append("        /// <summary>将本模块登记为基础模块，启动成功后由 ModuleManager.Shutdown 统一关闭。</summary>\n");
                options.Append("        public override bool IsBaseModule => true;\n");
            }
            if (!string.IsNullOrEmpty(defaultStartUpScene))
            {
                options.Append("        /// <summary>OnRegister 后以 Single 模式加载的场景地址，需绑定资源服务并异步启动。</summary>\n");
                options.Append("        public override string DefaultStartUpScene => ")
                    .Append(JsonConvert.SerializeObject(defaultStartUpScene)).Append(";\n");
            }
            if (options.Length != 0)
            {
                options.Append('\n');
            }
            // 用户字符串最后填入，不再解释其中的占位符。
            string content = ModuleTemplate.Replace("{Namespace}", namespaceName).Replace("{ModuleName}", moduleName)
                .Replace("{Options}", options.ToString());
            string assembly = !createAssembly ? null : JsonConvert.SerializeObject(new
            {
                name = output.TypeName,
                rootNamespace = namespaceName,
                references = new[] { "YLFramework.Runtime" },
                autoReferenced = false
            }, Formatting.Indented) + "\n";

            Publish(output, content, assembly, WriteNew);
        }

        private static void CheckIdentity(ModuleOutput output)
        {
            // 默认模式只添加类型，同名业务程序集正是可复用的生成目标。
            if (output.Independent)
            {
                foreach (var guid in AssetDatabase.FindAssets("t:AssemblyDefinitionAsset"))
                {
                    var existingPath = AssetDatabase.GUIDToAssetPath(guid);
                    var existing = AssetDatabase.LoadAssetAtPath<UnityEditorInternal.AssemblyDefinitionAsset>(existingPath);
                    if (!existing)
                    {
                        throw new IOException("无法读取已有的程序集定义，路径为 " + existingPath);
                    }
                    if ((string)JObject.Parse(existing.text)["name"] == output.TypeName)
                    {
                        throw new IOException("模块程序集已存在，文件位于 " + existingPath);
                    }
                }
            }

            foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies())
            {
                if ((output.Independent && loaded.GetName().Name == output.TypeName) ||
                    loaded.GetType(output.TypeName, false) != null)
                {
                    var origin = loaded.IsDynamic ? loaded.FullName : loaded.Location;
                    throw new IOException($"模块类型或目标程序集 {output.TypeName} 已存在于 {origin}。");
                }
            }
        }

        private static void WriteNew(string path, string text)
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            writer.Write(text);
        }

        // 同一文件系统中先备齐内容，再一次性发布文件或整个新目录。失败只清理本次自有暂存。
        internal static void Publish(ModuleOutput output, string source, string assembly, Action<string, string> write)
        {
            string parent = output.Independent ? Path.GetDirectoryName(output.Directory) : output.Directory;
            string staging = Path.Combine(parent, ".yl-module-" + Guid.NewGuid().ToString("N"));
            string stagedSource = Path.Combine(staging, output.SourceFile);
            Directory.CreateDirectory(staging);
            try
            {
                write(stagedSource, source);
                if (output.Independent)
                {
                    write(Path.Combine(staging, output.AssemblyFile), assembly);
                }

                for (int delayMs = 10; ; delayMs *= 2)
                {
                    AssetNameTools.ValidateOutputDirectory(parent);
                    if (IsOutputOccupied(output))
                    {
                        throw new IOException("发布前模块输出路径已被占用：" + output.Directory);
                    }
                    try
                    {
                        if (output.Independent)
                        {
                            Directory.Move(staging, output.Directory);
                        }
                        else
                        {
                            File.Move(stagedSource, Path.Combine(output.Directory, output.SourceFile));
                        }
                        break;
                    }
                    // Windows 读取暂存文件时，移动目录会报拒绝访问。只重试移动，每次重新核对目标及 .meta。
                    catch (IOException error) when (Application.platform == RuntimePlatform.WindowsEditor &&
                        delayMs <= 40 && (error.HResult & 0xffff) is 5 or 32 or 33)
                    {
                        System.Threading.Thread.Sleep(delayMs);
                    }
                }
            }
            finally
            {
                if (Directory.Exists(staging))
                {
                    File.Delete(stagedSource);
                    if (output.Independent)
                    {
                        File.Delete(Path.Combine(staging, output.AssemblyFile));
                    }
                    Directory.Delete(staging);
                }
            }
        }
    }
}
