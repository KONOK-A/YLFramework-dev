using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;
using UnityEngine.UIElements;

namespace YLFramework.Testing.Editor
{
    /// <summary>Official UTF adapter for an explicitly owned CLI host, not the user's open project.</summary>
    public static partial class YLTestEntry
    {
        private const string PendingKey = "YLTesting.Request";
        private const string PhaseKey = "YLTesting.Phase";
        private static Request _request;
        private static TestRunnerApi _api;
        private static Callbacks _callbacks;
        private static readonly List<TestRow> _tests = new();
        private static readonly List<TestRow> _excludedTests = new();
        private static readonly HashSet<string> _selectedCategories = new(StringComparer.Ordinal);
        private static bool _finishing;
        private static bool _phaseFinished;
        private static int _exitCode;

        /// <summary>仅在指定实拍的独立图形宿主中，保存当前测试窗口及其布局。</summary>
        public static void CaptureWindow(EditorWindow window, string name)
        {
            if (_request?.capture == true)
            {
                CaptureCurrentWindow(window, name);
            }
        }

        /// <summary>等待窗口连续两次绘制的目标边界一致，再保存当前视图。调用前应先确认业务内容已就绪。</summary>
        public static System.Collections.IEnumerator CaptureSettledWindow(EditorWindow window, string name,
            VisualElement target)
        {
            if (_request?.capture != true)
            {
                yield break;
            }

            // Unity 6 可能已经更新布局，但 GUIView 仍是上一帧。仅等待下一次 Editor 更新不足以判定已绘制。
            bool painted = false;
            void OnPaint(MeshGenerationContext context) => painted = true;
            target.generateVisualContent += OnPaint;
            try
            {
                double deadline = EditorApplication.timeSinceStartup + 5;
                int stable = 0;
                var last = (window.position, target.worldBound);
                while (stable < 2)
                {
                    painted = false;
                    target.MarkDirtyRepaint();
                    window.Repaint();
                    do
                    {
                        yield return null;
                        if (EditorApplication.timeSinceStartup >= deadline)
                        {
                            throw new TimeoutException($"{name} 未稳定绘制，窗口 {window.position}，目标 {target.worldBound}。");
                        }
                    } while (!painted);

                    var current = (window.position, target.worldBound);
                    stable = current == last ? stable + 1 : 0;
                    last = current;
                }
                CaptureWindow(window, name);
            }
            finally
            {
                target.generateVisualContent -= OnPaint;
            }
        }

        // 只有图形宿主装入对应实现，普通测试和开发宿主无取图依赖。
        static partial void CaptureCurrentWindow(EditorWindow window, string name);
        static partial void BeginWindowTest(string fullName);
        static partial void EndWindowTest(string fullName);

        /// <summary>CLI entry. Returning leaves the Editor update loop available for asynchronous UTF jobs.</summary>
        public static void Execute()
        {
            VerifyOwnedProject();
            try
            {
                var arguments = Environment.GetCommandLineArgs();
                var index = Array.IndexOf(arguments, "-ylTestRequest");
                if (index < 0 || index + 1 >= arguments.Length)
                {
                    throw new ArgumentException("Missing -ylTestRequest.");
                }
                _request = ReadRequest(arguments[index + 1]);
                PrepareHostProfile();
                if (_request.action == "PrepareInput")
                {
                    Complete("Prepared", null, 0);
                    EditorApplication.Exit(0);
                    return;
                }
                if (_request.action == "PrepareSamples")
                {
                    PrepareSamples();
                    return;
                }
                if (_request.samples?.Any(sample => sample.package == "com.kano.ylframework.hybridclr" && sample.name == "HybridCLR Module") == true)
                {
                    // 导入和 define 已在上一进程完成；每个模式按当前编译结果准备资源，不借前一测试的副作用。
                    var fixture = Type.GetType("YLFramework.Tests.Integrations.HybridCLR.HybridCLRTestFixtures, YLFramework.HybridCLR.Tests.EditMode", true);
                    fixture.GetMethod("Prepare").Invoke(null, null);
                }
                SessionState.SetString(PendingKey, Path.GetFullPath(global::YLFramework.Testing.PackageTestPaths.Physical(arguments[index + 1])));
                EnsureApi();
                if (_request.action == "Discover")
                {
                    Discover();
                }
                else
                {
                    BeginRun(_request.tests?.Any(test => test.mode == "EditMode") == true ? "EditMode" : "PlayMode");
                }
            }
            catch (Exception error)
            {
                Fail(error);
            }
        }

        private static void PrepareSamples()
        {
            if (_request.samples == null || _request.samples.Length == 0)
            {
                throw new InvalidOperationException("Sample preparation requires a nonempty explicit sample array.");
            }
            var target = EditorUserBuildSettings.selectedBuildTargetGroup;
            var symbols = new HashSet<string>(PlayerSettings.GetScriptingDefineSymbolsForGroup(target).Split(';').Where(value => !string.IsNullOrEmpty(value)));
            foreach (var input in _request.samples)
            {
                string symbol;
                if (input.package == "com.kano.ylframework" && input.name == "Resource Startup")
                {
                    symbol = "YL_TEST_RESOURCE_STARTUP_SAMPLE";
                }
                else if (input.package == "com.kano.ylframework" && input.name == "Basic Panels")
                {
                    // 正式窗口样例使用常规程序集，导入无需额外宏。
                    symbol = null;
                }
                else if (input.package == "com.kano.ylframework.hybridclr" && input.name == "HybridCLR Module")
                {
                    symbol = "YL_TEST_HYBRIDCLR_SAMPLES";
                }
                else if (input.package == "com.kano.ylframework.localization" && input.name == "Basic UI")
                {
                    symbol = "YL_TEST_LOCALIZATION_SAMPLE";
                }
                else
                {
                    throw new InvalidOperationException("Undeclared test sample input: " + input.package + "/" + input.name);
                }
                var package = UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages().Single(value => value.name == input.package);
                var samples = UnityEditor.PackageManager.UI.Sample.FindByPackage(package.name, package.version).Where(value => value.displayName == input.name).ToArray();
                if (samples.Length != 1)
                {
                    throw new InvalidOperationException("The selected package does not expose its declared sample.");
                }
                var sample = samples[0];
                var receipt = Path.Combine(Path.GetDirectoryName(Application.dataPath), ".yl-samples.json");
                if (input.package == "com.kano.ylframework" && File.Exists(receipt))
                {
                    // 宿主已逐项核过回执。2022 强制重导相同样例会删除导入路径的父目录 .meta。
                    // 再对照本轮已解析包的实际文件，再次发现/运行仍须消费完全相同的样例。
                    if (!sample.isImported || JsonUtility.FromJson<InputReceipt>(File.ReadAllText(receipt)).inputHash != _request.inputHash)
                    {
                        throw new InvalidOperationException(input.name + " import does not match the current host receipt.");
                    }
                    foreach (var source in Directory.GetFiles(sample.resolvedPath, "*", SearchOption.AllDirectories))
                    {
                        var imported = Path.Combine(sample.importPath, Path.GetRelativePath(sample.resolvedPath, source));
                        if (!File.Exists(imported) || !File.ReadAllBytes(source).SequenceEqual(File.ReadAllBytes(imported)))
                        {
                            throw new InvalidOperationException(input.name + " import differs from the selected package: " + imported);
                        }
                    }
                }
                else if (!sample.Import(UnityEditor.PackageManager.UI.Sample.ImportOptions.OverridePreviousImports))
                {
                    throw new InvalidOperationException("The selected sample was not imported.");
                }
                if (symbol != null)
                {
                    symbols.Add(symbol);
                }
            }
            PlayerSettings.SetScriptingDefineSymbolsForGroup(target, string.Join(";", symbols.OrderBy(value => value, StringComparer.Ordinal)));
            AssetDatabase.SaveAssets();
            Complete("Prepared", null, 0);
            EditorApplication.Exit(0);
        }

        /// <summary>Returns the current owned UTF run output; never authorizes an unbound project.</summary>
        public static string RequireOwnedRunOutput()
        {
            var pending = SessionState.GetString(PendingKey, string.Empty);
            if (string.IsNullOrEmpty(pending))
            {
                throw new InvalidOperationException("This fixture requires a current owned UTF run.");
            }
            var request = ReadRequest(pending);
            if (request.action != "Run")
            {
                throw new InvalidOperationException("Discovery cannot own fixture output.");
            }
            return Path.GetFullPath(global::YLFramework.Testing.PackageTestPaths.Physical(request.output));
        }

        [InitializeOnLoadMethod]
        private static void RestoreAfterReload()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Detach;
            var pending = SessionState.GetString(PendingKey, string.Empty);
            if (string.IsNullOrEmpty(pending))
            {
                return;
            }
            VerifyOwnedProject();
            try
            {
                _request = ReadRequest(pending);
                EnsureApi();
                if (_request.action == "Discover")
                {
                    if (HasPendingRun())
                    {
                        throw new InvalidOperationException("The Editor reloaded between discovery and run approval.");
                    }
                    Discover();
                }
            }
            catch (Exception error)
            {
                Fail(error);
            }
        }

        private static Owner VerifyOwnedProject()
        {
            if (!Application.isBatchMode && Array.IndexOf(Environment.GetCommandLineArgs(), "-ylTestInteractive") < 0)
            {
                throw new InvalidOperationException("This entry cannot run or exit an interactive Editor.");
            }
            var project = Path.GetFullPath(global::YLFramework.Testing.PackageTestPaths.Physical(Path.GetDirectoryName(Application.dataPath)));
            return ReadOwner(project, "Host");
        }

        private static Owner ReadOwner(string directory, string kind)
        {
            string marker = Path.Combine(directory, ".yl-owner.json");
            PlayerProcess.RequireUnlinkedPath(marker);
            var owner = JsonUtility.FromJson<Owner>(File.ReadAllText(marker));
            if (owner == null || owner.schemaVersion != 1 || owner.purpose != "YLTesting.Directory" ||
                owner.kind != kind || string.IsNullOrWhiteSpace(owner.id) || string.IsNullOrWhiteSpace(owner.workspaceId) ||
                string.IsNullOrWhiteSpace(owner.path) ||
                !string.Equals(Path.GetFullPath(owner.path), directory, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Invalid testing directory ownership: " + directory);
            }
            return owner;
        }

        private static void PrepareHostProfile()
        {
#if !ENABLE_INPUT_SYSTEM || ENABLE_LEGACY_INPUT_MANAGER
            if (_request.inputSystemOnly && _request.action != "PrepareInput")
            {
                throw new InvalidOperationException("The requested Input System only profile was not compiled.");
            }
#endif
            if (Type.GetType("UnityEngine.InputSystem.InputSystem, Unity.InputSystem", false) != null)
            {
                using (var inputSettings = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset")[0]))
                {
                    var inputHandler = inputSettings.FindProperty("activeInputHandler");
                    if (inputHandler == null)
                    {
                        throw new InvalidOperationException("The owned Input System host has no active input handling setting.");
                    }
                    int expected = _request.inputSystemOnly ? 1 : 2;
                    if (inputHandler.intValue != expected)
                    {
                        inputHandler.intValue = expected;
                        inputSettings.ApplyModifiedPropertiesWithoutUndo();
                        AssetDatabase.SaveAssetIfDirty(inputSettings.targetObject);
                    }
                }
            }
            if (_request.prepareSceneTemplates && !File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical("ProjectSettings/SceneTemplateSettings.json")))
            {
                var active = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                if (_request.interactiveDesktop && _request.prepareSessionScene && IsUntouchedDefaultScene(active))
                {
                    // 新交互宿主会自动打开 Unity 默认场景；只替换精确识别且未修改的工具自有引导场景。
                    active = UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                        UnityEditor.SceneManagement.NewSceneMode.Single);
                }
                if (UnityEngine.SceneManagement.SceneManager.sceneCount != 1 || active.isDirty ||
                    !string.IsNullOrEmpty(active.path) || active.rootCount != 0)
                {
                    throw new InvalidOperationException("Scene preparation requires the owned host's empty untouched startup scene.");
                }
                const string scenePath = "Assets/YLTestingProfile/Empty.unity";
                if (File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(scenePath)) || File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(scenePath + ".meta")))
                {
                    throw new IOException("Do not replace an existing preparation scene.");
                }
                Directory.CreateDirectory(global::YLFramework.Testing.PackageTestPaths.Physical("Assets/YLTestingProfile"));
                var owned = UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                    UnityEditor.SceneManagement.NewSceneMode.Single);
                if (!UnityEditor.SceneManagement.EditorSceneManager.SaveScene(owned, scenePath))
                {
                    throw new IOException("The owned preparation scene was not saved.");
                }
                if (!File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical("ProjectSettings/SceneTemplateSettings.json")))
                {
                    throw new InvalidOperationException("The actual scene-template settings were not initialized.");
                }
            }
            if (_request.disableDomainReload)
            {
                EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
                EditorSettings.enterPlayModeOptionsEnabled = true;
            }
            if (_request.prepareSessionScene)
            {
                const string scenePath = "Assets/YLTestingProfile/Empty.unity";
                var active = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                if (!_request.prepareSceneTemplates || !File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(scenePath)) ||
                    UnityEngine.SceneManagement.SceneManager.sceneCount != 1 || active.isDirty || active.rootCount != 0 ||
                    (!string.IsNullOrEmpty(active.path) && active.path != scenePath))
                {
                    throw new InvalidOperationException("Session preparation requires the owned empty startup or preparation scene.");
                }
                // UTF 对已保存场景追加空场景；无路径启动场景会被替换为含 Camera/Light 的场景。
                var prepared = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(scenePath);
                if (prepared.isDirty || prepared.rootCount != 0)
                {
                    throw new InvalidOperationException("The owned preparation scene is no longer empty and clean.");
                }
            }
            if (_request.prepareLocalizationContent && _request.action == "Run")
            {
                foreach (var typeName in new[] { "YLFramework.Tests.Resource.ResourceAddressablesTestContent", "YLFramework.Tests.Resource.ResourceLocalizationFixture" })
                {
                    var builder = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType(typeName, false)).SingleOrDefault(type => type != null);
                    if (builder == null)
                        throw new InvalidOperationException("The declared Localization content builder was not compiled: " + typeName);
                    try
                    {
                        var method = builder.GetMethod("Build");
                        method.Invoke(null, method.GetParameters().Length == 0 ? null : new object[] { false });
                    }
                    catch (System.Reflection.TargetInvocationException error) when (error.InnerException != null)
                    {
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();
                        throw;
                    }
                }
            }
            if (_request.prepareAddressablesContent || _request.prepareAddressablesConsumerContent)
            {
                var builder = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(assembly => assembly.GetType("YLFramework.Tests.Resource.ResourceAddressablesTestContent", false))
                    .SingleOrDefault(type => type != null);
                if (builder == null)
                    throw new InvalidOperationException("The declared official Addressables content builder was not compiled.");
                try
                {
                    if (_request.prepareAddressablesConsumerContent && _request.category == "YL.Special.GameplaySession")
                    {
                        builder.GetMethod("BuildForGameplaySession").Invoke(null, null);
                    }
                    else if (_request.prepareCoreContent || _request.prepareAddressablesConsumerContent)
                    {
                        builder.GetMethod("BuildForConsumers").Invoke(null, null);
                    }
                    else if (_request.prepareSessionScene)
                    {
                        builder.GetMethod("BuildForSessions").Invoke(null, null);
                    }
                    else
                    {
                        builder.GetMethod("Build").Invoke(null, new object[] { true });
                    }
                }
                catch (System.Reflection.TargetInvocationException error) when (error.InnerException != null)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();
                    throw;
                }
            }
            if (_request.prepareCoreContent)
            {
                var builder = Type.GetType("YLFramework.Core.Editor.Tests.CoreSmokeAssetFixture, YLFramework.Core.Tests.Fixtures.Editor", true);
                try
                {
                    builder.GetMethod("BuildContent").Invoke(null, null);
                }
                catch (System.Reflection.TargetInvocationException error) when (error.InnerException != null)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();
                    throw;
                }
            }
            if (string.IsNullOrEmpty(_request.sortingLayer) || SortingLayer.layers.Any(layer => layer.name == _request.sortingLayer))
            {
                return;
            }
            if (!_request.sortingLayer.StartsWith("YL.Testing.", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Only an explicitly named testing SortingLayer can be prepared.");
            }
            // ReadRequest has already verified this batch host; never mutate source-project settings.
            var settings = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset").First();
            using (var serialized = new SerializedObject(settings))
            {
                var layers = serialized.FindProperty("m_SortingLayers");
                const int Id = 1498159105;
                if (SortingLayer.layers.Any(layer => layer.id == Id))
                {
                    throw new InvalidOperationException("The testing SortingLayer identity is already occupied.");
                }
                int index = layers.arraySize;
                layers.InsertArrayElementAtIndex(index);
                var layer = layers.GetArrayElementAtIndex(index);
                layer.FindPropertyRelative("name").stringValue = _request.sortingLayer;
                layer.FindPropertyRelative("uniqueID").intValue = Id;
                layer.FindPropertyRelative("locked").boolValue = false;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                AssetDatabase.SaveAssetIfDirty(settings);
            }
            if (!SortingLayer.layers.Any(layer => layer.name == _request.sortingLayer && layer.id == 1498159105))
            {
                throw new InvalidOperationException("The actual testing SortingLayer was not created.");
            }
        }

        private static Request ReadRequest(string path)
        {
            var owner = VerifyOwnedProject();
            var request = JsonUtility.FromJson<Request>(File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(path)));
            bool desktopFlag = Array.IndexOf(Environment.GetCommandLineArgs(), "-ylTestInteractive") >= 0;
            if (request.interactiveDesktop != desktopFlag || Application.isBatchMode == request.interactiveDesktop)
            {
                throw new InvalidOperationException("The explicit owned desktop/batch profile does not match the actual Editor.");
            }
            if ((request.capture && !request.windowRun) || (request.windowRun && (!request.interactiveDesktop || !request.focused)))
            {
                throw new InvalidOperationException("Window tests require an explicit focused desktop run.");
            }
            var workspace = Directory.GetParent(global::YLFramework.Testing.PackageTestPaths.Physical(owner.path))?.Parent;
            if (workspace == null || request.schemaVersion != 1 || request.hostId != owner.id ||
                request.workspaceId != owner.workspaceId || request.expectedUnityVersion != Application.unityVersion ||
                (request.action != "Discover" && request.action != "Run" &&
                    request.action != "PrepareSamples" && request.action != "PrepareInput") ||
                (string.IsNullOrEmpty(request.category) == (request.assemblies == null || request.assemblies.Length == 0)))
            {
                throw new InvalidOperationException("Request identity, action or actual Unity version does not match.");
            }
            if (!string.IsNullOrEmpty(request.firstMode) && (request.action != "Discover" ||
                (request.firstMode != "EditMode" && request.firstMode != "PlayMode")))
            {
                throw new InvalidOperationException("Only discovery may request a supported first mode.");
            }
            if (request.action == "Run" && (request.tests == null || request.tests.Length == 0 ||
                request.tests.Select(test => test.mode).Distinct(StringComparer.Ordinal).Count() != 1 ||
                request.tests.Any(test => test.mode != "EditMode" && test.mode != "PlayMode")))
            {
                throw new InvalidOperationException("A native process must execute exactly one nonempty supported mode.");
            }
            var output = Path.GetFullPath(global::YLFramework.Testing.PackageTestPaths.Physical(request.output));
            var resultsRoot = Path.Combine(workspace.FullName, "Results") + Path.DirectorySeparatorChar;
            if (!output.StartsWith(resultsRoot, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(output)))
            {
                throw new InvalidOperationException("Output must already exist under the owned workspace results.");
            }
            PlayerProcess.RequireUnlinkedPath(output);
            var resultDirectory = new DirectoryInfo(output);
            while (resultDirectory != null && !File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(Path.Combine(resultDirectory.FullName, ".yl-owner.json"))))
            {
                resultDirectory = resultDirectory.Parent;
            }
            if (resultDirectory == null || !resultDirectory.FullName.StartsWith(resultsRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Missing result ownership marker.");
            }
            var resultOwner = ReadOwner(resultDirectory.FullName, "Result");
            if (resultOwner.id != request.resultId || resultOwner.workspaceId != owner.workspaceId)
            {
                throw new InvalidOperationException("Output result identity does not match the caller.");
            }
            var inputs = JsonUtility.FromJson<InputReceipt>(File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(Path.Combine(owner.path, ".yl-inputs.json"))));
            if (inputs.inputHash != request.inputHash)
            {
                throw new InvalidOperationException("Host inputs do not match the current request.");
            }
            return request;
        }

        private static void EnsureApi()
        {
            if (_api)
            {
                return;
            }
            _api = ScriptableObject.CreateInstance<TestRunnerApi>();
            _api.hideFlags = HideFlags.HideAndDontSave;
            _callbacks = new Callbacks();
            _api.RegisterCallbacks(_callbacks);
        }

        private static void Discover()
        {
            _tests.Clear();
            _excludedTests.Clear();
            _selectedCategories.Clear();
            _api.RetrieveTestList(TestMode.EditMode, edit =>
            {
                try
                {
                    Collect(edit, "EditMode", null, "Runnable", false, false);
                    _api.RetrieveTestList(TestMode.PlayMode, play =>
                    {
                        try
                        {
                            Collect(play, "PlayMode", null, "Runnable", false, false);
                            if (_tests.Count == 0)
                            {
                                throw new InvalidOperationException("Zero categorized UTF leaves were discovered.");
                            }
                            if (string.IsNullOrEmpty(_request.firstMode))
                            {
                                Complete("Completed", null, 0);
                                return;
                            }

                            // 仍由 CLI 验证输入、编译产物、选集和模式。核验完成前不准备测试内容，也不启动用例。
                            WriteResponse("Completed", null);
                            WriteNew(Path.Combine(_request.output, "ready"), string.Empty);
                            EditorApplication.update += ContinueAfterDiscovery;
                        }
                        catch (Exception error) { Fail(error); }
                    });
                }
                catch (Exception error) { Fail(error); }
            });
        }

        private static void Collect(ITestAdaptor node, string mode, string assembly, string runState, bool categorized, bool excluded)
        {
            if (node.IsTestAssembly)
            {
                assembly = Path.GetFileName(node.Name);
                if (assembly.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || assembly.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    assembly = assembly.Substring(0, assembly.Length - 4);
                }
                categorized = _request.assemblies != null && _request.assemblies.Contains(assembly, StringComparer.Ordinal);
            }
            if (node.RunState != RunState.Runnable)
            {
                runState = node.RunState.ToString();
            }
            categorized |= !string.IsNullOrEmpty(_request.category) && node.Categories != null && node.Categories.Contains(_request.category, StringComparer.Ordinal);
            excluded |= node.Categories != null && _request.excludedCategories != null && node.Categories.Intersect(_request.excludedCategories, StringComparer.Ordinal).Any();
            if (!node.IsSuite && categorized && assembly != null)
            {
                var row = new TestRow
                {
                    assembly = assembly,
                    fullName = node.FullName,
                    mode = mode,
                    runState = runState,
                    windowCase = node.Categories != null && node.Categories.Contains("YL.Window", StringComparer.Ordinal)
                };
                if (excluded)
                {
                    _excludedTests.Add(row);
                }
                else
                {
                    _tests.Add(row);
                    // 必需场景只能由实际入选的叶用例证明，不能由同类的其他测试代替。
                    if (node.Categories != null)
                    {
                        _selectedCategories.UnionWith(node.Categories);
                    }
                }
            }
            foreach (var child in node.Children)
            {
                Collect(child, mode, assembly, runState, categorized, excluded);
            }
        }

        private static bool HasPendingRun() =>
            _request.action == "Discover" && !string.IsNullOrEmpty(_request.firstMode) &&
            File.Exists(Path.Combine(_request.output, "ready"));

        private static void ContinueAfterDiscovery()
        {
            try
            {
                if (File.Exists(Path.Combine(_request.output, "rejected")))
                {
                    throw new InvalidOperationException("The CLI rejected this discovery.");
                }

                string mode = _request.firstMode;
                string directory = Path.GetDirectoryName(_request.output);
                // 只选中 PlayMode 时，CLI 允许在发现进程中直接启动该模式。
                if (_request.focused && File.Exists(Path.Combine(directory, "Run-PlayMode", "request.json")))
                {
                    mode = "PlayMode";
                }
                string output = Path.Combine(directory, "Run-" + mode);
                string path = Path.Combine(output, "request.json");
                if (!File.Exists(path))
                {
                    return;
                }

                EditorApplication.update -= ContinueAfterDiscovery;
                var run = ReadRequest(path);
                var expected = _tests.Where(test => test.mode == mode && (!_request.windowRun || test.windowCase))
                    .Select(test => (test.assembly, test.fullName)).ToHashSet();
                if (_request.focused)
                {
                    // CLI 发布的定向清单必须是刚发现的有效子集，运行请求仍须逐项相等。
                    var selection = JsonUtility.FromJson<FocusedSelection>(File.ReadAllText(Path.Combine(directory, "selection.json")));
                    var leaves = selection.tests.Where(test => test.mode == mode).ToArray();
                    var keys = leaves.Select(test => (test.assembly, test.fullName)).ToHashSet();
                    if (selection.scope != "Focused" || keys.Count != leaves.Length || !keys.IsSubsetOf(expected))
                    {
                        throw new InvalidOperationException("Focused selection differs from this discovery.");
                    }
                    expected = keys;
                }
                if (run.action != "Run" || run.resultId != _request.resultId || run.inputHash != _request.inputHash ||
                    run.focused != _request.focused || run.windowRun != _request.windowRun || run.capture != _request.capture ||
                    run.inputSystemOnly != _request.inputSystemOnly ||
                    !string.Equals(run.output, output, StringComparison.OrdinalIgnoreCase) ||
                    run.tests.Length != expected.Count || run.tests.Any(test => test.mode != mode ||
                        test.runState != "Runnable" || !expected.Remove((test.assembly, test.fullName))))
                {
                    throw new InvalidOperationException("First-mode request differs from the verified discovery.");
                }

                _request = run;
                _tests.Clear();
                _excludedTests.Clear();
                _selectedCategories.Clear();
                SessionState.SetString(PendingKey, path);
                PrepareHostProfile();
                BeginRun(mode);
            }
            catch (Exception error)
            {
                EditorApplication.update -= ContinueAfterDiscovery;
                Fail(error);
            }
        }

        private static void BeginRun(string mode)
        {
            var selected = _request.tests?.Where(test => test.mode == mode).ToArray();
            if (selected == null || selected.Length == 0)
            {
                throw new InvalidOperationException("Zero selected leaves for " + mode);
            }
            _phaseFinished = false;
            SessionState.SetString(PhaseKey, mode);
            _api.Execute(new ExecutionSettings(new Filter
            {
                testMode = mode == "EditMode" ? TestMode.EditMode : TestMode.PlayMode,
                assemblyNames = selected.Select(test => test.assembly).Distinct(StringComparer.Ordinal).ToArray(),
                testNames = selected.Select(test => test.fullName).ToArray()
            }));
        }

        private static bool IsUntouchedDefaultScene(UnityEngine.SceneManagement.Scene active)
        {
            if (UnityEngine.SceneManagement.SceneManager.sceneCount != 1 || active.isDirty || !string.IsNullOrEmpty(active.path))
                return false;
            var roots = active.GetRootGameObjects();
            var allowed = new[] { typeof(Transform), typeof(Camera), typeof(AudioListener), typeof(Light) };
            return roots.Length == 2 && roots.All(root => root.transform.childCount == 0 &&
                root.GetComponents<Component>().All(component => component && allowed.Contains(component.GetType()))) &&
                roots.Count(root => root.name == "Main Camera" && root.GetComponent<Camera>() && root.GetComponent<AudioListener>()) == 1 &&
                roots.Count(root => root.name == "Directional Light" && root.GetComponent<Light>()) == 1;
        }

        private static void PrepareSessionRun()
        {
            if (!_request.prepareSessionScene)
            {
                return;
            }
            VerifyOwnedProject();
            const string scenePath = "Assets/YLTestingProfile/Empty.unity";
            var active = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (UnityEngine.SceneManagement.SceneManager.sceneCount == 1 && string.IsNullOrEmpty(active.path))
            {
                if (!IsUntouchedDefaultScene(active))
                {
                    throw new InvalidOperationException("Only UTF's untouched default bootstrap scene can be replaced.");
                }
                // UTF 1.6 总是重建 Single 默认场景；仅在测试尚未开始的自有回调中替换它。
                UnityEditor.SceneManagement.EditorSceneManager.OpenScene(scenePath);
                active = UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                    UnityEditor.SceneManagement.NewSceneMode.Additive);
                UnityEngine.SceneManagement.SceneManager.SetActiveScene(active);
            }
            var scenes = UnityEditor.SceneManagement.EditorSceneManager.GetSceneManagerSetup();
            if (UnityEngine.SceneManagement.SceneManager.sceneCount != 2 || active.isDirty || active.rootCount != 0 || !string.IsNullOrEmpty(active.path) ||
                scenes.Count(scene => scene.path == scenePath && scene.isLoaded) != 1)
            {
                throw new InvalidOperationException("The owned session run requires a saved preparation scene and an active empty runner scene: " +
                    UnityEngine.SceneManagement.SceneManager.sceneCount + ", " + active.path + ", roots=" + active.rootCount + ", dirty=" + active.isDirty);
            }
            WriteNew(Path.Combine(_request.output, "session-scenes.json"), JsonUtility.ToJson(new SessionScenes
            {
                savedScene = scenePath,
                sceneCount = UnityEngine.SceneManagement.SceneManager.sceneCount,
                activeRootCount = active.rootCount
            }, true));
        }

        private static void Detach()
        {
            if (_api)
            {
                _api.UnregisterCallbacks(_callbacks);
                UnityEngine.Object.DestroyImmediate(_api);
                _api = null;
            }
            _callbacks = null;
        }

        private static void WriteNew(string path, string content)
        {
            using var stream = new FileStream(global::YLFramework.Testing.PackageTestPaths.Physical(path), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            writer.Write(content);
        }

        /// <summary>按发现阶段的规则重新枚举脚本重载后参与编译的程序集。</summary>
        public static string[] GetCompiledAssemblyPaths() =>
            EnumerateAssemblyPaths(CompilationPipeline.GetAssemblies(AssembliesType.Editor),
                UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages())
                .Where(path => path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).ToArray();

        private static IEnumerable<string> EnumerateAssemblyPaths(UnityEditor.Compilation.Assembly[] graph,
            UnityEditor.PackageManager.PackageInfo[] registeredPackages)
        {
            var project = Path.GetDirectoryName(Application.dataPath);
            var sourcePrefixes = registeredPackages
                .Where(package => package.name.StartsWith("com.kano.ylframework", StringComparison.Ordinal))
                .Select(package => Path.GetFullPath(package.resolvedPath) + Path.DirectorySeparatorChar)
                .Append(Path.Combine(project, "Assets", "Tests", "YLFramework") + Path.DirectorySeparatorChar)
                .Append(Path.Combine(project, "Assets", "Samples") + Path.DirectorySeparatorChar).ToArray();
            Func<string, string> fullPath = path => Path.GetFullPath(global::YLFramework.Testing.PackageTestPaths.Physical(path));
            return graph.Where(assembly => assembly.sourceFiles.Any(source => sourcePrefixes.Any(prefix => fullPath(source).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))))
                .SelectMany(assembly => assembly.compiledAssemblyReferences.Concat(assembly.assemblyReferences.Select(reference => reference.outputPath)).Append(assembly.outputPath))
                .Select(fullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase);
        }

        private static void WriteResponse(string status, string error)
        {
            var graph = CompilationPipeline.GetAssemblies(AssembliesType.Editor);
            var runtime = graph.FirstOrDefault(assembly => assembly.name == "YLFramework.Runtime");
            var registeredPackages = UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages();
            var addressables = registeredPackages.SingleOrDefault(package => package.name == "com.unity.addressables");
            var scriptableBuildPipeline = registeredPackages.SingleOrDefault(package => package.name == "com.unity.scriptablebuildpipeline");
            var project = Path.GetFullPath(Path.GetDirectoryName(Application.dataPath));
            var compiledInputs = EnumerateAssemblyPaths(graph, registeredPackages)
                .Concat(string.IsNullOrEmpty(_request.sortingLayer) ? Array.Empty<string>() : new[] { Path.Combine(project, "ProjectSettings", "TagManager.asset") })
                .Concat(_request.disableDomainReload ? new[] { Path.Combine(project, "ProjectSettings", "EditorSettings.asset") } : Array.Empty<string>())
                .Concat(_request.prepareSceneTemplates ? new[] { Path.Combine(project, "ProjectSettings", "SceneTemplateSettings.json"),
                    Path.Combine(project, "Assets", "YLTestingProfile", "Empty.unity"), Path.Combine(project, "Assets", "YLTestingProfile", "Empty.unity.meta") } : Array.Empty<string>())
                .OrderBy(path => path, StringComparer.Ordinal).ToArray();
            WriteNew(Path.Combine(_request.output, "response.json"), JsonUtility.ToJson(new Response
            {
                schemaVersion = 1,
                status = status,
                error = error,
                hostId = _request.hostId,
                inputHash = _request.inputHash,
                unityVersion = Application.unityVersion,
                testFrameworkVersion = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(TestRunnerApi).Assembly).version,
                addressablesVersion = addressables?.version ?? string.Empty,
                addressablesSource = addressables?.source.ToString() ?? string.Empty,
                scriptableBuildPipelineVersion = scriptableBuildPipeline?.version ?? string.Empty,
                scriptableBuildPipelineSource = scriptableBuildPipeline?.source.ToString() ?? string.Empty,
                isBatchMode = Application.isBatchMode,
                playerTimingsIncomplete = PlayerAcceptance.HasIncompleteTimings,
                tests = _tests.ToArray(),
                excludedTests = _excludedTests.ToArray(),
                selectedCategories = _selectedCategories.OrderBy(name => name, StringComparer.Ordinal).ToArray(),
                compiledInputs = compiledInputs,
                runtimeReferences = runtime?.assemblyReferences.Select(assembly => assembly.name).OrderBy(name => name, StringComparer.Ordinal).ToArray() ?? Array.Empty<string>()
            }, true));
        }

        private static void Complete(string status, string error, int exitCode)
        {
            if (_finishing)
            {
                return;
            }
            _finishing = true;
            SessionState.EraseString(PendingKey);
            SessionState.EraseString(PhaseKey);
            try
            {
                if (_request != null && !HasPendingRun())
                {
                    WriteResponse(status, error);
                }
            }
            catch (Exception persistenceError)
            {
                Debug.LogException(persistenceError);
                exitCode = 1;
            }
            _exitCode = exitCode;
            EditorApplication.update += ExitAfterCallbacks;
        }

        private static void ExitAfterCallbacks()
        {
            EditorApplication.update -= ExitAfterCallbacks;
            Detach();
            Debug.Log("[YLTesting] Requesting normal Editor exit after UTF callbacks returned, code " + _exitCode);
            EditorApplication.Exit(_exitCode);
        }

        private static void Fail(Exception error)
        {
            Debug.LogException(error);
            Complete("Failed", error.ToString(), 1);
        }

        private static void WriteProgress(string phase, string fullName)
        {
            try
            {
                File.AppendAllText(global::YLFramework.Testing.PackageTestPaths.Physical(Path.Combine(_request.output, "progress.jsonl")), JsonUtility.ToJson(new Progress
                {
                    phase = phase,
                    fullName = fullName,
                    utc = DateTime.UtcNow.ToString("o")
                }) + Environment.NewLine);
            }
            catch (Exception error)
            {
                Fail(error);
            }
        }

        [Serializable]
        private sealed class Progress
        {
            public string phase;
            public string fullName;
            public string utc;
        }

        [Serializable]
        private sealed class SessionScenes
        {
            public string savedScene;
            public int sceneCount;
            public int activeRootCount;
        }

        private sealed class Callbacks : IErrorCallbacks
        {
            public void RunStarted(ITestAdaptor testsToRun)
            {
                try
                {
                    PrepareSessionRun();
                }
                catch (Exception error)
                {
                    Fail(error);
                }
            }
            public void TestStarted(ITestAdaptor test)
            {
                if (!test.IsSuite)
                {
                    if (_request.windowRun)
                    {
                        try
                        {
                            BeginWindowTest(test.FullName);
                        }
                        catch (Exception error)
                        {
                            Fail(error);
                            return;
                        }
                    }
                    WriteProgress("Started", test.FullName);
                }
            }
            public void TestFinished(ITestResultAdaptor result)
            {
                if (!result.Test.IsSuite)
                {
                    if (_request.windowRun)
                    {
                        try
                        {
                            EndWindowTest(result.Test.FullName);
                        }
                        catch (Exception error)
                        {
                            Fail(error);
                            return;
                        }
                    }
                    WriteProgress("Finished:" + result.TestStatus, result.Test.FullName);
                }
            }
            public void OnError(string message) => Fail(new InvalidOperationException(message));

            public void RunFinished(ITestResultAdaptor result)
            {
                if (_phaseFinished || _finishing)
                {
                    return;
                }
                _phaseFinished = true;
                try
                {
                    var mode = SessionState.GetString(PhaseKey, string.Empty);
                    WriteNew(Path.Combine(_request.output, "results-" + mode + ".xml"), result.ToXml().OuterXml);
                    if (result.TestStatus != TestStatus.Passed || result.PassCount == 0 || result.FailCount != 0 || result.SkipCount != 0 || result.InconclusiveCount != 0)
                    {
                        throw new InvalidOperationException("UTF did not pass all selected leaves in " + mode);
                    }
                    Complete("Passed", null, 0);
                }
                catch (Exception error) { Fail(error); }
            }
        }

        [Serializable]
        private sealed class Owner
        {
            public int schemaVersion;
            public string purpose = string.Empty;
            public string kind = string.Empty;
            public string path = string.Empty;
            public string id = string.Empty;
            public string workspaceId = string.Empty;
        }

        [Serializable]
        private sealed class InputReceipt
        {
            public string inputHash = string.Empty;
        }

        [Serializable]
        private sealed class SampleInput
        {
            public string package;
            public string name;
        }

        [Serializable]
        private sealed class Request
        {
            public int schemaVersion = 0;
            public string hostId = string.Empty;
            public string workspaceId = string.Empty;
            public string resultId = string.Empty;
            public string expectedUnityVersion = string.Empty;
            public string inputHash = string.Empty;
            public string action = string.Empty;
            public string firstMode = string.Empty;
            public string category = string.Empty;
            public string[] assemblies = Array.Empty<string>();
            public SampleInput[] samples = Array.Empty<SampleInput>();
            public string[] excludedCategories = Array.Empty<string>();
            public string sortingLayer = string.Empty;
            public bool disableDomainReload;
            public bool inputSystemOnly;
            public bool prepareSceneTemplates;
            public bool prepareSessionScene;
            public bool prepareAddressablesContent;
            public bool prepareAddressablesConsumerContent;
            public bool prepareCoreContent;
            public bool prepareLocalizationContent;
            public bool interactiveDesktop;
            public bool focused;
            public bool windowRun;
            public bool capture;
            public string output = string.Empty;
            public TestRow[] tests = Array.Empty<TestRow>();
        }

        [Serializable]
        private sealed class FocusedSelection
        {
            public string scope;
            public TestRow[] tests;
        }

        [Serializable]
        private sealed class TestRow
        {
            public string assembly;
            public string fullName;
            public string mode;
            public string runState;
            public bool windowCase;
        }

        [Serializable]
        private sealed class Response
        {
            public int schemaVersion;
            public string status;
            public string error;
            public string hostId;
            public string inputHash;
            public string unityVersion;
            public string testFrameworkVersion;
            public string addressablesVersion;
            public string addressablesSource;
            public string scriptableBuildPipelineVersion;
            public string scriptableBuildPipelineSource;
            public bool isBatchMode;
            public bool playerTimingsIncomplete;
            public TestRow[] tests;
            public TestRow[] excludedTests;
            public string[] selectedCategories;
            public string[] runtimeReferences;
            public string[] compiledInputs;
        }
    }
}
