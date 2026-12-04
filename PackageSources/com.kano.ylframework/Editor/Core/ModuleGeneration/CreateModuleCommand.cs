using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using YLFramework.Core;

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
        // 业务默认以 startup.Resources.CreateScope(label).LoadAsync<T>(key) 借用；冷同步加载明确拒绝。
        // InstantiateAsync 每次新建，RentAsync 才允许复用；跨借用生命周期须显式 AcquireAsync/Retain。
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
        private string _defaultStartUpScene = "";

        private void OnEnable() => titleContent = new GUIContent("YL 生成 Module");

        /// <summary>通过创建菜单打开固定尺寸的模块参数窗口。</summary>
        [MenuItem(MenuPath, false, 10)]
        private static void CreateModuleItem()
        {
            var window = GetWindowWithRect<CreateModuleCommand>(new Rect(0, 0, 420, 280), true);
            window.Show();
        }

        /// <summary>绘制参数并响应生成按钮，成功后刷新 AssetDatabase 并关闭窗口。</summary>
        private void OnGUI()
        {
            // IMGUI 会随界面事件反复调用这里；只有按钮点击才进入生成分支。
            EditorGUILayout.LabelField("Output", OutputRoot);
            _moduleName = EditorGUILayout.TextField(new GUIContent("ModuleName", "C# class name"), _moduleName);
            _projectName = EditorGUILayout.TextField(new GUIContent("ProjectName", "命名加载时传给 Core Provider 的项目名。"), _projectName);
            EditorGUILayout.HelpBox("使用官方 Provider 时，ProjectName 必须非空，只能包含 ASCII 字母（A–Z、a–z）、数字（0–9）、点（.）、下划线（_）和连字符（-）。单独的 . 或 .. 无效。示例 My.Game-2_0。", MessageType.Info);
            _isBaseModule = EditorGUILayout.Toggle(new GUIContent("IsBaseModule", "基础模块不能通过普通 Close 关闭；使用 ModuleManager.Shutdown 统一结束"), _isBaseModule);
            _defaultStartUpScene = EditorGUILayout.TextField("DefaultStartUpScene", _defaultStartUpScene);
            EditorGUILayout.HelpBox("生成独立 YL Module 和 Runtime asmdef。命名加载前由应用初始化 YL Resource 并绑定 Core Provider；生成器不修改资源项目或场景。已有目录不会被覆盖。", MessageType.Info);
            if (!GUILayout.Button("Create YL Module"))
            {
                return;
            }

            try
            {
                CreateModule(_moduleName, _projectName, _isBaseModule, _defaultStartUpScene);
                AssetDatabase.Refresh();
                Close();
            }
            catch (ArgumentException exception)
            {
                ShowNotification(new GUIContent(exception.Message));
            }
            catch (IOException exception)
            {
                ShowNotification(new GUIContent(exception.Message));
            }
        }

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
            if (string.IsNullOrWhiteSpace(projectName))
            {
                throw new ArgumentException("ProjectName must not be empty.", nameof(projectName));
            }

            // 类名还用作目录名，限制完整标识符也阻止路径分隔符混入输出路径。
            if (string.IsNullOrEmpty(moduleName) || !Regex.IsMatch(moduleName, @"\A[A-Za-z_][A-Za-z0-9_]*\z") ||
                Regex.IsMatch(moduleName, @"\A(__arglist|__makeref|__reftype|__refvalue|abstract|as|base|bool|break|byte|case|catch|char|checked|class|const|continue|decimal|default|delegate|do|double|else|enum|event|explicit|extern|false|finally|fixed|float|for|foreach|goto|if|implicit|in|int|interface|internal|is|lock|long|namespace|new|null|object|operator|out|override|params|private|protected|public|readonly|ref|return|sbyte|sealed|short|sizeof|stackalloc|static|string|struct|switch|this|throw|true|try|typeof|uint|ulong|unchecked|unsafe|ushort|using|virtual|void|volatile|while)\z"))
            {
                throw new ArgumentException("ModuleName must be a non-keyword ASCII C# identifier.", nameof(moduleName));
            }

            // 类中不能声明与类名同名的普通成员；模板已有这四个成员，所以语法合法的类名仍可能与生成内容冲突。
            if (moduleName == "ProjectName" || moduleName == "IsBaseModule" || moduleName == "DefaultStartUpScene" || moduleName == "OnStart")
            {
                throw new ArgumentException("ModuleName conflicts with a generated member.", nameof(moduleName));
            }

            // 输出根会迁移，但程序集和类型身份不随路径变化；先定位现有身份，再允许任何目录写入。
            var assemblyName = ExampleNamespace + "." + moduleName;
            foreach (var guid in AssetDatabase.FindAssets("t:AssemblyDefinitionAsset"))
            {
                var existingPath = AssetDatabase.GUIDToAssetPath(guid);
                var existing = AssetDatabase.LoadAssetAtPath<UnityEditorInternal.AssemblyDefinitionAsset>(existingPath);
                if (!existing)
                {
                    throw new IOException("Cannot read an existing assembly definition: " + existingPath);
                }
                if ((string)Newtonsoft.Json.Linq.JObject.Parse(existing.text)["name"] == assemblyName)
                {
                    throw new IOException("YL module assembly already exists; migrate the existing module instead: " + existingPath);
                }
            }
            foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (loaded.GetName().Name == assemblyName || loaded.GetType(assemblyName, false) != null)
                {
                    var origin = loaded.IsDynamic ? loaded.FullName : loaded.Location;
                    throw new IOException("YL module identity " + assemblyName + " already exists in " + origin +
                        "; reuse or migrate the existing module instead.");
                }
            }
            // 孤立 .meta 也视为占用，避免把旧的 Unity 资源身份当作空目录接管。
            string directory = OutputRoot + "/" + moduleName;
            if (Directory.Exists(directory) || File.Exists(directory) || File.Exists(directory + ".meta"))
            {
                throw new IOException("YL module output already exists: " + directory);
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
            Directory.CreateDirectory(directory);
            using (var stream = new FileStream(directory + "/" + moduleName + ".cs", FileMode.CreateNew))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(content);
            }

            // .asmdef 写入失败不会撤销已写的 .cs，异常向调用方传播。
            using (var stream = new FileStream(directory + "/" + moduleName + ".asmdef", FileMode.CreateNew))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(assembly);
            }
        }
    }
}
