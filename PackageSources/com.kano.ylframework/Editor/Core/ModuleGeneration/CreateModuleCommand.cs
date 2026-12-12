using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using YLFramework.Resource;

namespace YLFramework.Editor.Core
{
    /// <summary>生成独立 YL Module 源码和程序集定义的编辑器窗口，不修改资源项目或场景。</summary>
    /// <remarks>仅向新的模块目录写入文件；生成脚本不等于启动模块，运行前仍需由应用完成资源接入。</remarks>
    public class CreateModuleCommand : EditorWindow
    {
        /// <summary>在 Project 视图的 Assets/Create 下打开生成窗口的菜单路径。</summary>
        public const string MenuPath = "Assets/Create/YLFramework/Core/Module";
        /// <summary>新模块目录的父路径；每个模块在其下生成源码和独立 asmdef。</summary>
        public const string OutputRoot = "Assets/YLFrameworkData/Generated/Modules";
        /// <summary>生成源码及其程序集定义使用的命名空间。</summary>
        public const string ExampleNamespace = "YLFramework.Core.Examples";

        private const string WindowTitle = "YL Module 生成器";
        private const float InsetPoints = 8f;
        private const float RowHeightPoints = 22f;
        private const float LabelWidthPoints = 112f;
        private const float FooterHeightPoints = 36f;
        private const float ActionWidthPoints = 110f;

        private static readonly GUIContent _nameLabel = new GUIContent("Module 类名",
            "用于 C# 类名、文件名和输出目录名，例如 InventoryModule。");
        private static readonly GUIContent _projectLabel = new GUIContent("ProjectName",
            "业务资源项目标识。官方 Provider 使用 ProjectName/地址 匹配 Addressables 资源。");
        private static readonly GUIContent _baseLabel = new GUIContent("基础模块",
            "写入 IsBaseModule，勾选后由 ModuleManager.Shutdown 统一关闭。");
        private static readonly GUIContent _sceneLabel = new GUIContent("启动场景地址",
            "写入 DefaultStartUpScene。填写传给资源 Provider 的项目内地址，留空时跳过自动加载。");

        private const string ModuleTemplate = @"
using YLFramework.Core;

namespace YLFramework.Core.Examples
{
    /// <summary>业务模块入口。应用按需装配资源服务，直接打开 Prefab 可使用默认的空启动配置。</summary>
    public class {ModuleName} : global::YLFramework.Core.SingletonModule<{ModuleName}>
    {
        // ProjectName 是官方 Addressables address 的业务命名空间；Core 将项目/路径投影为 project/path。
        // 加载命名资源、预载配置或指定启动场景时，应用先创建 new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: true)，
        // await startup.StartAsync() 成功后再启动本 Module；本模块不重复初始化或覆盖全局 Provider。
        // Settings/Groups/Labels/Profiles/AssetReference 是唯一作者事实，完整例见 Samples~/ResourceStartup。
        // 业务默认以 startup.Resources.CreateScope(label).LoadAssetAsync<T>(key) 借用；冷同步加载明确拒绝。
        // InstantiateAsync 每次新建，RentAsync 才允许复用；跨借用生命周期须显式 AcquireAssetAsync/Retain。
        // 保留中立 Bootstrap 场景；Scope 场景默认 Additive 并自动激活，不靠临时空场景停机。
        // 当前 Core 默认入口场景按 Single 加载；需要保留 Bootstrap 时将下方默认场景留空，由业务 Scope 加载。
        // 退出先关闭业务 Module/播放，再 await 自己的 scope.CloseAsync()，最后 await startup.StopAsync()。
        // Dispose 仅发起；Busy 时读取 GetDiagnostics 的责任并由真实 owner 归还后重试，不能声称完成。
        /// <summary>官方地址的业务命名空间；ProjectName/path 必须在官方配置中唯一解析。</summary>
        public override string ProjectName => {ProjectName};
        /// <summary>是否作为基础模块；基础模块由 ModuleManager.Shutdown 统一结束。</summary>
        public override bool IsBaseModule => {BaseModule};
        /// <summary>模块自动入口场景；空值不加载。需要中立 Bootstrap 与 Additive 时保持空值，由业务 Scope 加载。</summary>
        public override string DefaultStartUpScene => {DefaultStartUpScene};

        /// <summary>模块资源和默认场景准备就绪后调用，在此开始本模块的业务。</summary>
        public override void OnStart()
        {
            base.OnStart();
            global::UnityEngine.Debug.Log(""OnStart:"" + this.ModuleName);
        }
    }
}
";

        private string _moduleName = "YLExampleModule";
        private string _projectName = "YLExampleModule";
        private bool _isBaseModule;
        private string _defaultStartUpScene = string.Empty;
        private string _nameIssue;
        private string _projectIssue;
        private string _projectWarning;
        private bool _isOutputOccupied;
        private ModuleOutput _output;
        private Vector2 _scroll;
        private string _generationIssue;
        private string _generationDetails;
        private bool _showGenerationDetails;

        private bool CanGenerate => _nameIssue == null && _projectIssue == null && !_isOutputOccupied;

        private readonly struct ModuleOutput
        {
            public ModuleOutput(string moduleName)
            {
                Directory = OutputRoot + "/" + moduleName;
                SourceFile = moduleName + ".cs";
                AssemblyFile = moduleName + ".asmdef";
                AssemblyName = ExampleNamespace + "." + moduleName;
            }

            public string Directory
            {
                get;
            }
            public string SourceFile
            {
                get;
            }
            public string AssemblyFile
            {
                get;
            }
            public string AssemblyName
            {
                get;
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
            if (!alreadyOpen && !window.docked)
            {
                window.position = new Rect(window.position.position, new Vector2(560, 400));
            }
        }

        private void OnFocus() => RefreshValidation();

        private void OnProjectChange() => RefreshValidation();

        private void OnGUI()
        {
            var footer = new Rect(0, position.height - FooterHeightPoints, position.width, FooterHeightPoints);
            var body = new Rect(InsetPoints, InsetPoints, Mathf.Max(0, position.width - InsetPoints * 2),
                Mathf.Max(0, footer.y - InsetPoints * 2));
            using (new GUILayout.AreaScope(body))
            using (var scroll = new EditorGUILayout.ScrollViewScope(_scroll))
            {
                _scroll = scroll.scrollPosition;
                DrawForm();
                if (_generationIssue != null)
                {
                    EditorGUILayout.Space(InsetPoints);
                    DrawGenerationError();
                }

                EditorGUILayout.Space(InsetPoints);
                DrawOutputPreview(body.width);
            }

            DrawFooter(footer);
        }

        private void DrawForm()
        {
            using var changes = new EditorGUI.ChangeCheckScope();
            string moduleName = EditorGUI.TextField(DrawFieldLabel(_nameLabel), _moduleName);
            if (moduleName != _moduleName)
            {
                _moduleName = moduleName;
                ValidateModuleOutput();
            }
            DrawFieldIssue(_nameIssue, MessageType.Error);

            string projectName = EditorGUI.TextField(DrawFieldLabel(_projectLabel), _projectName);
            if (projectName != _projectName)
            {
                _projectName = projectName;
                ValidateProjectName();
            }
            DrawFieldIssue(_projectIssue, MessageType.Error);
            DrawFieldIssue(_projectWarning, MessageType.Warning);

            _isBaseModule = EditorGUI.Toggle(DrawFieldLabel(_baseLabel), _isBaseModule);
            _defaultStartUpScene = EditorGUI.TextField(DrawFieldLabel(_sceneLabel), _defaultStartUpScene);
            if (changes.changed)
            {
                _generationIssue = null;
                _generationDetails = null;
                _showGenerationDetails = false;
            }
        }

        private static Rect DrawFieldLabel(GUIContent content)
        {
            var row = EditorGUILayout.GetControlRect(false, RowHeightPoints);
            float height = EditorGUIUtility.singleLineHeight;
            float y = row.center.y - height / 2f;
            EditorGUI.LabelField(new Rect(row.x, y, LabelWidthPoints, height), content);
            return new Rect(row.x + LabelWidthPoints, y, Mathf.Max(0f, row.width - LabelWidthPoints), height);
        }

        private static void DrawFieldIssue(string issue, MessageType type)
        {
            if (issue == null)
            {
                return;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(LabelWidthPoints);
                EditorGUILayout.HelpBox(issue, type);
            }
        }

        private void DrawOutputPreview(float width)
        {
            var header = EditorGUILayout.GetControlRect(false, RowHeightPoints);
            var copy = new Rect(header.xMax - ActionWidthPoints, header.y, ActionWidthPoints, header.height);
            var heading = new Rect(header.x, header.y, Mathf.Max(0f, copy.x - header.x), header.height);
            EditorGUI.LabelField(heading, "输出预览", EditorStyles.boldLabel);
            if (_nameIssue != null)
            {
                EditorGUILayout.LabelField("填写有效的 Module 类名后显示输出。", EditorStyles.wordWrappedMiniLabel);
                return;
            }

            if (GUI.Button(copy, new GUIContent("复制路径", _output.Directory)))
            {
                EditorGUIUtility.systemCopyBuffer = _output.Directory;
            }

            float valueWidth = width - LabelWidthPoints - InsetPoints - GUI.skin.verticalScrollbar.fixedWidth;
            DrawPreviewValue("输出目录", _output.Directory, valueWidth);
            DrawPreviewValue("文件", _output.SourceFile + "\n" + _output.AssemblyFile, valueWidth);
            DrawPreviewValue("程序集名", _output.AssemblyName, valueWidth);
            if (_isOutputOccupied)
            {
                EditorGUILayout.HelpBox("模块输出路径已被占用。请更换 Module 类名。", MessageType.Error);
            }
        }

        private static void DrawPreviewValue(string label, string value, float valueWidth)
        {
            var content = new GUIContent(value, value);
            var style = EditorStyles.wordWrappedLabel;
            float lineHeight = EditorGUIUtility.singleLineHeight;
            float height = Mathf.Max(lineHeight, style.CalcHeight(content, Mathf.Max(1f, valueWidth)));
            var row = EditorGUILayout.GetControlRect(false, height);
            EditorGUI.LabelField(new Rect(row.x, row.y, LabelWidthPoints, lineHeight), label);
            row.xMin += LabelWidthPoints;
            GUI.Label(row, content, style);
        }

        private void DrawFooter(Rect footer)
        {
            if (Event.current.type == EventType.Repaint)
            {
                bool dark = EditorGUIUtility.isProSkin;
                EditorGUI.DrawRect(footer, dark ? new Color(0.23f, 0.23f, 0.23f) : new Color(0.81f, 0.81f, 0.81f));
                var separator = new Rect(footer.x, footer.y, footer.width, 1f);
                EditorGUI.DrawRect(separator, new Color(0f, 0f, 0f, dark ? 0.45f : 0.22f));
            }

            float y = footer.center.y - RowHeightPoints / 2;
            var generate = new Rect(footer.xMax - InsetPoints - ActionWidthPoints, y, ActionWidthPoints,
                RowHeightPoints);
            var status = new Rect(InsetPoints, y, Mathf.Max(0f, generate.x - InsetPoints * 2), RowHeightPoints);
            string statusText = _generationIssue != null ? "生成失败" : CanGenerate ? "将生成 2 个文件" : "请先处理上方问题";
            GUI.Label(status, new GUIContent(statusText, statusText), EditorStyles.miniLabel);
            using var disabled = new EditorGUI.DisabledScope(!CanGenerate);
            if (GUI.Button(generate, "生成 Module"))
            {
                Generate();
            }
        }

        private void Generate()
        {
            RefreshValidation();
            if (!CanGenerate)
            {
                _scroll = Vector2.zero;
                return;
            }

            try
            {
                CreateModule(_moduleName, _projectName, _isBaseModule, _defaultStartUpScene);
            }
            catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or
                JsonException or NotSupportedException)
            {
                ValidateModuleOutput();
                _generationIssue = error switch
                {
                    JsonException => "无法解析已有的 asmdef。请查看错误详情。",
                    _ when _isOutputOccupied => "输出目录已有内容。请检查是否残留部分文件，再决定如何重试。",
                    UnauthorizedAccessException => "无法访问输出目录。请查看错误详情。",
                    ArgumentException => "生成参数无效。请查看错误详情。",
                    _ => "无法生成 Module。请检查错误详情和输出目录后再重试。"
                };
                _generationDetails = _output.Directory + "\n\n" + error;
                _showGenerationDetails = false;
                _scroll = Vector2.zero;
                Repaint();
                return;
            }

            AssetDatabase.Refresh();
            Close();
        }

        private void DrawGenerationError()
        {
            EditorGUILayout.HelpBox(_generationIssue, MessageType.Error);
            _showGenerationDetails = EditorGUILayout.Foldout(_showGenerationDetails, "错误详情", true);
            if (!_showGenerationDetails)
            {
                return;
            }

            if (GUILayout.Button("复制错误", GUILayout.Width(ActionWidthPoints)))
            {
                EditorGUIUtility.systemCopyBuffer = _generationDetails;
            }

            GUILayout.Label(_generationDetails, EditorStyles.wordWrappedLabel);
        }

        private void RefreshValidation()
        {
            ValidateModuleOutput();
            ValidateProjectName();
            Repaint();
        }

        private void ValidateModuleOutput()
        {
            _nameIssue = GetModuleNameIssue(_moduleName);
            _output = _nameIssue == null ? new ModuleOutput(_moduleName) : default;
            _isOutputOccupied = _nameIssue == null && IsOutputOccupied(_output.Directory);
        }

        private void ValidateProjectName()
        {
            _projectIssue = GetProjectNameIssue(_projectName);
            _projectWarning = null;
            if (_projectIssue != null)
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
            string.IsNullOrWhiteSpace(projectName) ? "请填写 ProjectName。" : null;

        private static string GetModuleNameIssue(string moduleName)
        {
            if (string.IsNullOrEmpty(moduleName))
            {
                return "请填写 Module 类名。";
            }

            // 类名也用作目录名，限制完整标识符可阻止路径分隔符混入输出路径。
            if (!Regex.IsMatch(moduleName, @"\A[A-Za-z_][A-Za-z0-9_]*\z"))
            {
                return "使用 ASCII 字母或下划线开头，后续可包含数字。";
            }

            const string ReservedNames = @"\A(__arglist|__makeref|__reftype|__refvalue|abstract|as|base|bool|break|byte|case|catch|char|checked|class|const|continue|decimal|default|delegate|do|double|else|enum|event|explicit|extern|false|finally|fixed|float|for|foreach|goto|if|implicit|in|int|interface|internal|is|lock|long|namespace|new|null|object|operator|out|override|params|private|protected|public|readonly|ref|return|sbyte|sealed|short|sizeof|stackalloc|static|string|struct|switch|this|throw|true|try|typeof|uint|ulong|unchecked|unsafe|ushort|using|virtual|void|volatile|while)\z";
            if (Regex.IsMatch(moduleName, ReservedNames))
            {
                return $"{moduleName} 是 C# 保留的关键字。请选择其他类名。";
            }

            if (Application.platform == RuntimePlatform.WindowsEditor)
            {
                const string WindowsDeviceNames = @"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\z";
                if (Regex.IsMatch(moduleName, WindowsDeviceNames, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                {
                    return "此类名是 Windows 保留的设备名称。请选择其他类名。";
                }

                const int MaxFileNameLength = 255;
                if (moduleName.Length > MaxFileNameLength - ".asmdef.meta".Length)
                {
                    return "类名过长，生成的 .asmdef.meta 文件名将超过 Windows 上限。";
                }
            }

            // C# 不允许类名与该类声明的普通成员同名。
            return moduleName is "ProjectName" or "IsBaseModule" or "DefaultStartUpScene" or "OnStart"
                ? $"{moduleName} 与模板成员重名。请选择其他类名。"
                : null;
        }

        // 孤立 .meta 也视为占用，避免沿用既有的 Unity 资产身份。
        private static bool IsOutputOccupied(string directory) =>
            Directory.Exists(directory) || File.Exists(directory) ||
            File.Exists(directory + ".meta") || Directory.Exists(directory + ".meta");

        /// <summary>在新的模块目录中生成脚本和仅引用 YLFramework.Runtime 的独立程序集定义。</summary>
        /// <param name="moduleName">模块类名，须为非关键字 ASCII 标识符，且不能与生成成员重名。</param>
        /// <param name="projectName">官方资源地址的业务命名空间，不能为 null、空字符串或全空白。</param>
        /// <param name="baseModule">是否生成基础模块；该配置影响运行时的关闭方式。</param>
        /// <param name="defaultStartUpScene">默认场景标识；为 null 或空字符串时生成 string.Empty。</param>
        /// <remarks>
        /// 此方法只写文件，不刷新 AssetDatabase 或启动模块；菜单窗口在生成成功后负责刷新。
        /// 已有类型/程序集身份、输出或孤立 .meta 不会被接管；迁出旧路径也不能重复生成同名模块。
        /// 写入途中失败可能留下部分文件，应先检查残留内容再重试。
        /// </remarks>
        /// <exception cref="ArgumentException">类名不合法、与生成成员重名，或资源项目标识为空白。</exception>
        /// <exception cref="IOException">目标路径已被占用，或创建目录、写入文件时发生 I/O 错误。</exception>
        public static void CreateModule(string moduleName, string projectName, bool baseModule, string defaultStartUpScene)
        {
            // 先在内存准备源码和程序集定义，全部就绪后再写磁盘，避免输入错误时留下输出。
            string projectIssue = GetProjectNameIssue(projectName);
            if (projectIssue != null)
            {
                throw new ArgumentException(projectIssue, nameof(projectName));
            }

            string nameIssue = GetModuleNameIssue(moduleName);
            if (nameIssue != null)
            {
                throw new ArgumentException(nameIssue, nameof(moduleName));
            }

            // 程序集和类型身份不随输出路径迁移，生成前须检查已有身份。
            var output = new ModuleOutput(moduleName);
            string assemblyName = output.AssemblyName;
            foreach (var guid in AssetDatabase.FindAssets("t:AssemblyDefinitionAsset"))
            {
                var existingPath = AssetDatabase.GUIDToAssetPath(guid);
                var existing = AssetDatabase.LoadAssetAtPath<UnityEditorInternal.AssemblyDefinitionAsset>(existingPath);
                if (!existing)
                {
                    throw new IOException("无法读取已有的程序集定义，路径为 " + existingPath);
                }
                if ((string)Newtonsoft.Json.Linq.JObject.Parse(existing.text)["name"] == assemblyName)
                {
                    throw new IOException("模块程序集已存在，请迁移已有模块。文件位于 " + existingPath);
                }
            }
            foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (loaded.GetName().Name == assemblyName || loaded.GetType(assemblyName, false) != null)
                {
                    var origin = loaded.IsDynamic ? loaded.FullName : loaded.Location;
                    throw new IOException("模块程序集 " + assemblyName + " 已存在于 " + origin +
                        "。请复用或迁移已有模块。");
                }
            }
            if (IsOutputOccupied(output.Directory))
            {
                throw new IOException("模块输出路径已被占用，请更换类名。路径为 " + output.Directory);
            }

            // 类名填作标识符，项目/场景名则转义为字符串字面量，例如 A"B 生成 "A\"B"。
            // 只扫描原模板一次，回调返回的用户数据不再参与占位符展开。
            string content = Regex.Replace(ModuleTemplate, @"\{(ModuleName|ProjectName|BaseModule|DefaultStartUpScene)\}", match =>
            {
                switch (match.Groups[1].Value)
                {
                    case "ModuleName":
                        return moduleName;
                    case "ProjectName":
                        return JsonConvert.SerializeObject(projectName);
                    case "BaseModule":
                        return baseModule ? "true" : "false";
                    default:
                        return string.IsNullOrEmpty(defaultStartUpScene) ? "string.Empty" : JsonConvert.SerializeObject(defaultStartUpScene);
                }
            });
            // namespace 组织类型名，asmdef 划分编译单元；这里显式引用 Runtime 以使用模块基类。
            string assembly = JsonConvert.SerializeObject(new
            {
                name = assemblyName,
                rootNamespace = ExampleNamespace,
                references = new[] { "YLFramework.Runtime" },
                // Assembly-CSharp 等预定义程序集不自动引用它；按需在业务 asmdef 中显式引用。
                autoReferenced = false
            }, Formatting.Indented);

            // 早期检查后路径仍可能被占用，CreateNew 在实际写入时拒绝覆盖。
            Directory.CreateDirectory(output.Directory);
            using (var stream = new FileStream(output.Directory + "/" + output.SourceFile, FileMode.CreateNew))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(content);
            }

            // .asmdef 写入失败不会撤销已写的 .cs，异常向调用方传播。
            using (var stream = new FileStream(output.Directory + "/" + output.AssemblyFile, FileMode.CreateNew))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(assembly);
            }
        }
    }
}
