using System;
using System.Collections;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;
using YLFramework.Editor.Core;
using YLFramework.Testing.Editor;

namespace YLFramework.Editor
{
    public sealed class UIPanelPlayerTests
    {
        [UnityTest]
        [NUnit.Framework.Category("YL.Special.CoreUIPlayer")]
        public IEnumerator WindowsPlayerExercisesInputAndPendingQuit()
        {
            var output = YLTestEntry.RequireOwnedRunOutput();
            yield return UIPanelAcceptanceBuild.PrepareTextResources();
            UIPanelAcceptanceBuild.BuildAndRun(output);
        }
    }

    /// <summary>仓库测试专用的 UIAcceptance Windows64 IL2CPP 门，不随框架导出或自动运行。</summary>
    public static class UIPanelAcceptanceBuild
    {
        public const string ScenePath = "Assets/Tests/YLFramework/Acceptance/Core/UIAcceptance.unity";

        [Serializable]
        private sealed class HostMarker
        {
            public string id;
            public string purpose;
            public string kind;
            public string path;
        }

        /// <summary>实际 TMP 文本组件需要官方设置及字体。只在验证工具拥有的宿主中首次导入。</summary>
        public static IEnumerator PrepareTextResources()
        {
            var type = Type.GetType("TMPro.TMP_Settings, Unity.TextMeshPro");
            if (type == null || Resources.Load("TMP Settings", type))
            {
                yield break;
            }
            var root = Directory.GetParent(Application.dataPath).FullName;
            var markerPath = Path.Combine(root, ".yl-owner.json");
            var marker = Application.isBatchMode && File.Exists(markerPath)
                ? JsonUtility.FromJson<HostMarker>(File.ReadAllText(markerPath)) : null;
            if (marker == null || marker.purpose != "YLTesting.Directory" || marker.kind != "Host" ||
                !string.Equals(Path.GetFullPath(marker.path), root, StringComparison.OrdinalIgnoreCase) ||
                AssetDatabase.IsValidFolder("Assets/TextMesh Pro"))
            {
                throw new InvalidOperationException("UI 验收缺少 TMP Settings。请通过 TextMesh Pro 菜单导入 TMP Essential Resources。");
            }
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(type.Assembly);
            var source = Path.Combine(package.resolvedPath, "Package Resources", "TMP Essential Resources.unitypackage");
            AssetDatabase.ImportPackage(source, false);
            double deadline = EditorApplication.timeSinceStartup + 90;
            while (!Resources.Load("TMP Settings", type))
            {
                if (EditorApplication.timeSinceStartup >= deadline)
                {
                    throw new InvalidOperationException("官方 TMP Essential Resources 导入后仍缺少 TMP Settings：" + source);
                }
                yield return null;
            }
        }

        [Serializable]
        private sealed class EditorEvidence
        {
            public int schemaVersion = 1;
            public string resultId;
            public int pid;
            public int exitCode;
            public string unityVersion = Application.unityVersion;
            public string target;
            public string backend;
            public string stripping;
        }

        internal static void BuildAndRun(string output)
        {
            var owner = Path.Combine(Directory.GetParent(output).FullName, ".yl-owner.json");
            var id = JsonUtility.FromJson<HostMarker>(File.ReadAllText(owner)).id;
            var directory = PlayerAcceptance.CreatePlayerDirectory(output, "ui-player-path.txt", id);
            var executable = Path.Combine(directory, "UIAcceptance.exe");
            var evidence = Build(executable, true);
            string screenshots = Path.Combine(output, "Debugger");
            if (Directory.Exists(screenshots) || File.Exists(screenshots))
            {
                throw new IOException("本轮调试窗口证据目录已存在。");
            }
            Directory.CreateDirectory(screenshots);
            string arguments = $"-ylDebuggerOutput \"{screenshots}\" -ylUIResult {id}";
            var execution = PlayerAcceptance.Run(executable, output, arguments, "UIPlayer", 1,
                ScriptingImplementation.IL2CPP, graphics: true, windowed: true);
            evidence.resultId = id;
            evidence.pid = execution.ProcessId;
            evidence.exitCode = execution.ExitCode;
            using var file = new FileStream(Path.Combine(output, "UIPlayer-process.json"), FileMode.CreateNew, FileAccess.Write);
            using var writer = new StreamWriter(file, new System.Text.UTF8Encoding(false));
            writer.Write(JsonUtility.ToJson(evidence));
        }

        /// <summary>使用 Medium stripping 构建真实输入关口，结束后恢复原后端和裁剪设置；不保存用户场景。</summary>
        [MenuItem("YLFramework/开发/构建 Windows64 IL2CPP UI 验收", false, 94)]
        public static void BuildWindows64IL2CPP()
        {
            string outputRoot = Environment.GetEnvironmentVariable("YL_TEST_OUTPUT_ROOT");
            if (string.IsNullOrEmpty(outputRoot))
            {
                outputRoot = Path.Combine(Application.dataPath, "../Temp");
            }
            var output = Path.GetFullPath(Path.Combine(outputRoot, "UI.Panel.IL2CPP", "UIAcceptance.exe"));
            Build(output, false);
            Debug.Log("仅完成构建，尚未运行或验收：" + output);
        }

        private static EditorEvidence Build(string output, bool automated)
        {
            if (Application.isPlaying || EditorApplication.isCompiling || PrefabStageUtility.GetCurrentPrefabStage() != null)
            {
                throw new InvalidOperationException("退出 Play/Prefab Stage 并等待编译完成后构建，不保存用户场景。");
            }

            for (int i = 0; i < EditorSceneManager.sceneCount; i++)
            {
                if (EditorSceneManager.GetSceneAt(i).isDirty)
                {
                    throw new InvalidOperationException("存在未保存场景，验收构建不会替用户保存。");
                }
            }

            if (!AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath))
            {
                throw new InvalidOperationException("缺少正式 UIAcceptance 场景。");
            }

            var basic = AssetDatabase.LoadAssetAtPath<GameObject>(UIPanelAssetValidator.BaseRootPath);
            if (!basic || !basic.GetComponent<global::YLFramework.Core.UIRootContext>() || !AssetDatabase.LoadAssetAtPath<GameObject>(UIPanelAssetValidator.TipsVariantPath))
            {
                throw new InvalidOperationException("先核验正式资产及导入结果，再构建 IL2CPP 关口。");
            }

            var moduleType = Type.GetType("UnityEngine.InputSystem.UI.InputSystemUIInputModule, Unity.InputSystem", true);
            var tmpSettings = Type.GetType("TMPro.TMP_Settings, Unity.TextMeshPro");
            if (tmpSettings != null && !Resources.Load("TMP Settings", tmpSettings))
            {
                throw new InvalidOperationException("先运行 Special/Core 或在宿主导入 TMP Essential Resources，再构建含真实文本输入框的验收 Player。");
            }
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(moduleType.Assembly);
            Debug.Log("UI Panel 实际加载 Input System：" + (package == null ? moduleType.Assembly.FullName : package.name + "@" + package.version));
            var target = NamedBuildTarget.Standalone;
            var previous = PlayerSettings.GetScriptingBackend(target);
            var stripping = PlayerSettings.GetManagedStrippingLevel(target);
            try
            {
                PlayerSettings.SetScriptingBackend(target, ScriptingImplementation.IL2CPP);
                PlayerSettings.SetManagedStrippingLevel(target, ManagedStrippingLevel.Medium);
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                var options = new BuildPlayerOptions
                {
                    scenes = new[] { ScenePath },
                    target = BuildTarget.StandaloneWindows64,
                    locationPathName = output,
                    extraScriptingDefines = new[] { "YL_UI_ACCEPTANCE" },
                    options = BuildOptions.Development
                };
                var report = automated ? PlayerAcceptance.Build(options) : BuildPipeline.BuildPlayer(options);
                if (report.summary.result != BuildResult.Succeeded)
                {
                    throw new InvalidOperationException("IL2CPP 构建未成功：" + report.summary.result);
                }

                return new EditorEvidence
                {
                    target = report.summary.platform.ToString(),
                    backend = PlayerSettings.GetScriptingBackend(target).ToString(),
                    stripping = PlayerSettings.GetManagedStrippingLevel(target).ToString()
                };
            }
            finally
            {
                PlayerSettings.SetManagedStrippingLevel(target, stripping);
                PlayerSettings.SetScriptingBackend(target, previous);
            }
        }
    }
}
