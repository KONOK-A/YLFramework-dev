using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;
using Settings = HybridCLR.Settings.HybridCLRSettings;

namespace YLFramework.Integrations.HybridCLR.Editor
{
    /// <summary>校验编辑器、官方 SDK 和目标平台的原生构建前置。</summary>
    internal static class HybridCLRBuildEnvironment
    {
        // 核对当前 Windows64、IL2CPP、Framework、精确包来源和已安装原生工具链，不代为配置。
        internal static void ValidateEnvironment(HybridCLRBuildProfile profile)
        {
            if (profile.target != BuildTarget.StandaloneWindows64 || EditorUserBuildSettings.activeBuildTarget != profile.target ||
                profile.development != EditorUserBuildSettings.development || Application.platform != RuntimePlatform.WindowsEditor)
            {
                throw new InvalidDataException(
                    "原生构建需要 Windows Editor 和活动的 Windows x64 目标。请确保 Development Build 与当前配置一致。");
            }

            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64) ||
                !Directory.Exists(EditorApplication.applicationContentsPath + "/il2cpp"))
            {
                throw new InvalidOperationException("请先安装 Windows IL2CPP 构建支持。");
            }

            if (PlayerSettings.GetScriptingBackend(BuildTargetGroup.Standalone) != ScriptingImplementation.IL2CPP ||
                PlayerSettings.GetApiCompatibilityLevel(BuildTargetGroup.Standalone) != ApiCompatibilityLevel.NET_4_6)
            {
                throw new InvalidOperationException("请在目标项目明确设置 IL2CPP 和 .NET Framework。本操作保留现有 PlayerSettings。");
            }

            var package = PackageInfo.GetAllRegisteredPackages().Single(p => p.name == "com.code-philosophy.hybridclr");
            var installer = new global::HybridCLR.Installer.InstallerController();
            ValidateSupportedVersions(package.version, installer.PackageVersion, installer.InstalledLibil2cppVersion);
            if (!installer.HasInstalledHybridCLR())
            {
                throw new InvalidOperationException("请先显式安装本地官方 HybridCLR 运行时。");
            }

            var declared = JObject.Parse(File.ReadAllText("Packages/manifest.json"))["dependencies"]?["com.code-philosophy.hybridclr"]?.Value<string>();
            var locked = JObject.Parse(File.ReadAllText("Packages/packages-lock.json"))["dependencies"]?["com.code-philosophy.hybridclr"];
            ValidateGitProvenance(package.version, package.source.ToString(), declared, locked?.Value<string>("source"),
                locked?.Value<string>("version"), locked?.Value<string>("hash"), package.git?.revision, package.git?.hash);
            if (!Settings.instance.enable || Settings.instance.useGlobalIl2cpp)
            {
                throw new InvalidOperationException("请显式启用已安装的本地官方 HybridCLR 运行时。");
            }

            using var kits = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Kits\Installed Roots");
            ValidateNativeToolchain(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Microsoft Visual Studio/Installer/vswhere.exe"), kits?.GetValue("KitsRoot10") as string);
        }

        // 要求解析包、Installer 包版本与本地 libil2cpp 版本均精确为 9.0.3。
        internal static void ValidateSupportedVersions(string resolvedVersion, string declaredVersion, string installedVersion)
        {
            if (resolvedVersion != "9.0.3" || declaredVersion != "9.0.3" || installedVersion != "9.0.3")
            {
                throw new InvalidOperationException("官方包和显式安装的本地运行时都必须是 9.0.3。");
            }
        }

        // 交叉验证 manifest、UPM lock 与可用的 PackageInfo，拒绝同版本号但来源不同的包。
        internal static void ValidateGitProvenance(string version, string source, string declared, string lockSource,
            string lockVersion, string lockHash, string apiRevision, string apiHash)
        {
            const string Url = "https://gitee.com/focus-creative-games/hybridclr_unity.git#v9.0.3";
            const string Hash = "6cadd24d101f4cbd00cd80190106f6621132d24d";
            // Unity 启动时 PackageInfo.git 可以为空；实际 UPM lock 与 manifest 仍必须给出完整精确来源。
            if (version != "9.0.3" || source != "Git" || declared != Url || lockSource != "git" || lockVersion != Url || lockHash != Hash ||
                !string.IsNullOrEmpty(apiRevision) && apiRevision != "v9.0.3" || !string.IsNullOrEmpty(apiHash) && apiHash != Hash)
            {
                throw new InvalidOperationException("manifest、packages-lock、已解析包或 API 来源与受支持的官方 Git 标签不一致。");
            }
        }

        // 只发现并检查既有 x64 C++ 工具与 SDK 库，不启动安装。
        internal static void ValidateNativeToolchain(string vswherePath, string sdkRoot)
        {
            if (!File.Exists(vswherePath) || string.IsNullOrEmpty(sdkRoot) || !Directory.Exists(Path.Combine(sdkRoot, "Lib")))
            {
                throw new InvalidOperationException("Windows IL2CPP 需要 Visual Studio C++ 工具以及 Windows 10/11 SDK，请手动安装。");
            }

            var libraries = Path.Combine(sdkRoot, "Lib");
            if (!Directory.GetDirectories(libraries).Any(d => File.Exists(Path.Combine(d, "um/x64/kernel32.lib")) && File.Exists(Path.Combine(d, "ucrt/x64/ucrt.lib"))))
            {
                throw new InvalidOperationException("Windows SDK 缺少 x64 UM 或 UCRT 库。");
            }

            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(vswherePath,
                "-latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            });
            if (process == null)
            {
                throw new InvalidOperationException("无法启动 Visual Studio C++ 工具链探测。");
            }

            if (!process.WaitForExit(30000))
            {
                process.Kill();
                throw new InvalidOperationException("探测 Visual Studio C++ 工具链超时。");
            }
            var installation = process.StandardOutput.ReadToEnd().Trim();
            if (process.ExitCode != 0 || string.IsNullOrEmpty(installation) || !Directory.Exists(Path.Combine(installation, "VC/Tools/MSVC")))
            {
                throw new InvalidOperationException("未找到受支持的 x64 Visual Studio C++ 工具链。");
            }
        }

        // 检查可执行 Player 模式、场景和互不重叠的新输出，保护已有 Player 与基线。
        internal static void ValidatePlayerOptions(HybridCLRBuildProfile profile, BuildPlayerOptions options)
        {
#if UNITY_EDITOR_WIN
            ValidateExecutableBuildMode(EditorUserBuildSettings.buildScriptsOnly, UnityEditor.WindowsStandalone.UserBuildSettings.createSolution);
#endif
            if (options.target != profile.target || options.targetGroup != BuildTargetGroup.Standalone ||
                ((options.options & BuildOptions.Development) != 0) != profile.development ||
                (options.options & (BuildOptions.BuildScriptsOnly | BuildOptions.IncludeTestAssemblies)) != 0 || options.subtarget != (int)StandaloneBuildSubtarget.Player)
            {
                throw new InvalidDataException("Player 选项必须与受支持的基座配置一致。请构建完整客户端，勿使用仅脚本、测试或服务器构建。");
            }

            var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
            if (options.scenes == null || scenes.Length == 0 || !options.scenes.SequenceEqual(scenes) || scenes.Any(s => !File.Exists(s)))
            {
                throw new InvalidDataException("显式选择的基座场景列表必须与官方 Strip AOT 的已启用场景列表完全一致。");
            }

            for (var i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                if (UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)
                {
                    throw new InvalidOperationException("请手动保存场景后再构建基座。");
                }
            }

            if (string.IsNullOrWhiteSpace(options.locationPathName) || !options.locationPathName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("请明确指定 Windows Player 可执行文件的新建路径。");
            }

            var output = Path.GetDirectoryName(Path.GetFullPath(options.locationPathName));
            HybridCLRBuildBaseline.RejectLinks(output);
            if (Directory.Exists(output) && Directory.GetFileSystemEntries(output).Length != 0)
            {
                throw new IOException("Player 输出目录必须全新或为空。已有 Player 文件会保留原样。");
            }

            if (HybridCLRPayloadStore.Within(output, profile.generatedAssetDirectory) || HybridCLRPayloadStore.Within(output, profile.baselineDirectory) ||
                HybridCLRPayloadStore.Within(profile.generatedAssetDirectory, output) || HybridCLRPayloadStore.Within(profile.baselineDirectory, output))
            {
                throw new InvalidDataException("Player、载荷和基线必须分别输出到独立目录。");
            }

            if (Directory.Exists(profile.baselineDirectory) || File.Exists(profile.baselineDirectory))
            {
                throw new IOException("请为新基座指定新的不可变基线目录。");
            }
        }

        // 拒绝仅脚本或 Visual Studio 工程导出，避免将其报告为可执行基座。
        internal static void ValidateExecutableBuildMode(bool scriptsOnly, bool createSolution)
        {
            if (scriptsOnly || createSolution)
            {
                throw new InvalidDataException("构建原生可执行基座前，请关闭 Build Scripts Only 和 Windows Create Solution。");
            }
        }

        // 在 Unity 报告之外确认精确输出 exe 及 GameAssembly.dll 实际存在。
        internal static void ValidatePlayerOutputs(string requested, string actual)
        {
            if (string.IsNullOrEmpty(actual) || Path.GetFullPath(requested) != Path.GetFullPath(actual) || !File.Exists(requested) ||
                !File.Exists(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(requested)), "GameAssembly.dll")))
            {
                throw new InvalidDataException("构建报告已返回成功。请确认实际生成了指定的可执行文件和 GameAssembly.dll。");
            }
        }
    }
}
