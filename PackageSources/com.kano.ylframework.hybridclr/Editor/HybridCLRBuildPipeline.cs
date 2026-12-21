using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.Build.Reporting;
using UnityEngine;
using YLFramework.Editor.Resource;
using SettingsUtil = HybridCLR.SettingsUtil;

namespace YLFramework.Integrations.HybridCLR.Editor
{
    /// <summary>一个实际执行阶段的结果，保留原始异常与 Unity 错误日志。</summary>
    public sealed class HybridCLRBuildStageResult
    {
        /// <summary>阶段的稳定标识，不是本地化显示名称。</summary>
        public string Name
        {
            get; internal set;
        }
        /// <summary>阶段失败的原始异常，成功时为空。</summary>
        public Exception Error
        {
            get; internal set;
        }
        /// <summary>该阶段是否没有失败异常，不代表后续阶段已执行。</summary>
        public bool HasSucceeded => Error == null;
        /// <summary>该阶段捕获的 Error、Exception 与 Assert 日志。</summary>
        public IReadOnlyList<string> Diagnostics { get; internal set; } = Array.Empty<string>();
    }

    /// <summary>显式构建或发布的阶段报告，未出现的阶段不得视为已完成。</summary>
    public sealed class HybridCLRBuildReport
    {
        private readonly List<HybridCLRBuildStageResult> _stages = new List<HybridCLRBuildStageResult>();
        /// <summary>按执行顺序记录的阶段结果。</summary>
        public IReadOnlyList<HybridCLRBuildStageResult> Stages => _stages.AsReadOnly();
        /// <summary>是否至少执行了一个阶段且所有已记录阶段均成功。</summary>
        public bool HasSucceeded => _stages.Count != 0 && _stages.TrueForAll(s => s.HasSucceeded);
        /// <summary>本项目拟交付的代码清单，生成后仍可能在后续阶段失败。</summary>
        public HybridCLRManifest Manifest
        {
            get; internal set;
        }
        /// <summary>正式 Addressables 内容构建的原始报告，不代表上传或部署。</summary>
        public ResourceEditorBuildReport ResourceBuild
        {
            get; internal set;
        }
        /// <summary>真实 Player 构建的 Unity 报告；单独成功不等于最终基线已冻结。</summary>
        public BuildReport PlayerBuild
        {
            get; internal set;
        }
        /// <summary>已读取验证或新冻结的基线根目录，不单独证明整个流程成功。</summary>
        public string BaselineDirectory
        {
            get; internal set;
        }
        /// <summary>包含已执行阶段、原始错误及现有制品身份的文本摘要。</summary>
        public string Summary => string.Join("\n", _stages.Select(s => s.Name + ": " + (s.HasSucceeded ? "OK" : s.Error.ToString()))) +
            (Manifest == null ? "" : "\nCodePackageId=" + Manifest.CodePackageId) +
            (ResourceBuild == null ? "" : "\n" + ResourceBuild.Summary) +
            (BaselineDirectory == null ? "" : "\nBaseline=" + BaselineDirectory);
        // 追加真实返回的阶段结果，不替尚未执行的阶段预填成功。
        internal void Add(string name, Exception error = null, IReadOnlyList<string> diagnostics = null) =>
            _stages.Add(new HybridCLRBuildStageResult { Name = name, Error = error, Diagnostics = diagnostics ?? Array.Empty<string>() });
    }

    /// <summary>在 Editor 主线程编排新基座或冻结基座上的补丁发布，不自动安装或切换官方设置。</summary>
    /// <remarks>各阶段的异常、取消及 Unity 错误会写入报告并中止后续步骤。请查看 HasSucceeded 和实际记录的阶段。</remarks>
    [InitializeOnLoad]
    public static class HybridCLRBuildPipeline
    {

        private static readonly int _mainThread;
        private static bool _isBusy;

        // 由 Editor 初始化记录允许执行构建编排的主线程。
        static HybridCLRBuildPipeline() => _mainThread = Thread.CurrentThread.ManagedThreadId;

        /// <summary>严格检查保存状态、输入归属及当前原生构建环境，不生成制品。</summary>
        /// <param name="profile">已显式保存的新版配置及官方 Addressables Settings/Group。</param>
        /// <returns>仅包含 Preflight 阶段的报告；通过不等于 Player 或补丁可用。</returns>
        public static HybridCLRBuildReport Validate(HybridCLRBuildProfile profile)
        {
            var report = new HybridCLRBuildReport();
            Run(report, "Preflight", () => Preflight(profile));
            return report;
        }

        /// <summary>生成全局原生能力、发布项目资源并构建真实 Player，最后冻结最终 AOT 基线。</summary>
        /// <param name="profile">直接拥有新基座且未绑定 BaseProfile 的已保存配置。</param>
        /// <param name="options">与配置及 enabled scenes 精确匹配、输出目录全新或为空的 Player 选项。</param>
        /// <param name="cancellation">首次预检照常执行，此后各阶段开始前检查取消，并传给资源发布流程。取消记录在阶段报告中。</param>
        /// <returns>截至失败或最终基线冻结的实际阶段报告。</returns>
        /// <remarks>会更新本配置的代码资产和官方分组，并在本地构建内容。取消不强制中断同步原生步骤，也不回滚已完成的写入。</remarks>
        public static HybridCLRBuildReport BuildBasePlayer(HybridCLRBuildProfile profile, BuildPlayerOptions options,
            CancellationToken cancellation = default)
        {
            var report = Validate(profile);
            if (!report.HasSucceeded)
            {
                return report;
            }

            _isBusy = true;
            try
            {
                HybridCLRBuildInputs inputs = null;
                if (!Run(report, "PlayerPreflight", () =>
                {
                    if (profile.baseProfile)
                    {
                        throw new InvalidDataException("请通过基座所属配置构建原生 Player。已绑定基座的项目只能发布补丁。");
                    }

                    HybridCLRBuildEnvironment.ValidatePlayerOptions(profile, options);
                    inputs = HybridCLRBuildInputs.Capture(profile);
                }, cancellation))
                {
                    return report;
                }

                var workspace = Path.GetFullPath("Temp/YLHybridCLR/" + Guid.NewGuid().ToString("N"));
                HybridCLRAssemblySet compiled = null;
                HybridCLRAssemblySet prepared = null;
                HybridCLRManifest registration = null;
                if (!Run(report, "Compile", () => compiled = HybridCLRAssemblyCompiler.Compile(profile, workspace), cancellation))
                {
                    return report;
                }

                if (!Run(report, "Il2CppDef", global::HybridCLR.Commands.Il2CppDefGeneratorCommand.GenerateIl2CppDef, cancellation))
                {
                    return report;
                }

                if (!Run(report, "LinkXml", () => HybridCLRAssemblyCompiler.GenerateLink(compiled), cancellation))
                {
                    return report;
                }

                string addressablesLink = null;
                // 首次 AOT 裁剪时可能还没有打包生成的 Addressables 链接器输入。
                // 若打包改变了输入，只用实际结果再裁剪一次，仍不稳定就拒绝冻结基座。
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    if (!Run(report, "EmptyMethodBridge", () =>
                    {
                        profile = inputs.Reload();
                        global::HybridCLR.Commands.MethodBridgeGeneratorCommand.GenerateEmptyMethodBridgeAndReversePInvokeWrapper(profile.target);
                    }, cancellation))
                    {
                        return report;
                    }

                    string strippedWithLink = null;
                    using (HybridCLRPlayerBuildGuard.Enter(profile, strip: true))
                    {
                        if (!Run(report, "StripAot", () =>
                        {
                            strippedWithLink = HybridCLRBuildFingerprint.AddressablesLinkFingerprint();
                            global::HybridCLR.Commands.StripAOTDllCommand.GenerateStripedAOTDlls(profile.target);
                            if (HybridCLRBuildFingerprint.AddressablesLinkFingerprint() != strippedWithLink)
                            {
                                throw new InvalidDataException("AOT 裁剪期间 Addressables 官方链接器输入发生变化。");
                            }
                        }, cancellation))
                        {
                            return report;
                        }
                    }

                    if (!Run(report, "FullMethodBridge", () =>
                    {
                        profile = inputs.Reload();
                        prepared = HybridCLRAotVerification.AnalyzeStripped(profile, compiled.HotUpdate);
                        HybridCLRAssemblyCompiler.GenerateBridge(prepared, profile.development, SettingsUtil.GeneratedCppDir + "/MethodBridge.inc");
                    }, cancellation))
                    {
                        return report;
                    }

                    if (!Run(report, "Manifest", () =>
                    {
                        // 基座冻结全局登记，资源交付只投影当前项目，不裁掉其他项目的原生能力证据。
                        registration = HybridCLRAssemblyCompiler.CreateManifestForSet(profile, prepared);
                        report.Manifest = HybridCLRAssemblyCompiler.CreateManifest(profile, prepared);
                    }, cancellation))
                    {
                        return report;
                    }

                    if (!Run(report, "PayloadCommit", () =>
                    {
                        inputs.BeginResourceWrite();
                        HybridCLRPayloadStore.CommitPayloads(profile, report.Manifest, prepared);
                    }, cancellation))
                    {
                        return report;
                    }

                    if (!Run(report, "AddressablesContent", () =>
                    {
                        profile = inputs.Reload();
                        var contentWorkspace = Path.Combine(workspace, "content-" + attempt);
                        Directory.CreateDirectory(contentWorkspace);
                        HybridCLRResourcePublisher.PublishResources(report, profile, cancellation,
                            baseline: null, workspace: contentWorkspace);
                        inputs.CaptureAuthoring(profile);
                        profile = inputs.Reload();
                        addressablesLink = HybridCLRBuildFingerprint.AddressablesLinkFingerprint();
                        if (addressablesLink == null || (attempt != 0 && addressablesLink != strippedWithLink))
                        {
                            throw new InvalidDataException("打包后的 Addressables 链接器输入缺失，或在第二次 AOT 裁剪后仍不稳定。未生成 Player 基线。");
                        }
                    }, cancellation))
                    {
                        return report;
                    }
                    if (addressablesLink == strippedWithLink)
                    {
                        break;
                    }
                }

                using (HybridCLRPlayerBuildGuard.Enter(profile, strip: false, addressablesLink))
                {
                    if (!Run(report, "Player", () =>
                    {
                        report.PlayerBuild = BuildPipeline.BuildPlayer(options);
                        if (report.PlayerBuild == null || report.PlayerBuild.summary.result != BuildResult.Succeeded)
                        {
                            throw new InvalidOperationException("显式发起的基座 Player 构建未成功。");
                        }

                        HybridCLRBuildEnvironment.ValidatePlayerOutputs(options.locationPathName, report.PlayerBuild.summary.outputPath);
                        profile = inputs.Reload();
                    }, cancellation))
                    {
                        return report;
                    }
                }

                Run(report, "Baseline", () =>
                {
                    profile = inputs.Reload();
                    HybridCLRBuildFingerprint.RequireAddressablesLink(addressablesLink);
                    var final = HybridCLRAotVerification.AnalyzeStripped(profile, compiled.HotUpdate);
                    HybridCLRAotVerification.VerifyFinalAot(prepared, final, registration);
                    var baseline = new HybridCLRBuildBaseline
                    {
                        ProfileGuid = HybridCLRPayloadStore.ProfileGuid(profile),
                        SettingsFingerprint = HybridCLRBuildFingerprint.SettingsFingerprint(profile),
                        PlayerBuildHash = HybridCLRBuildFingerprint.PlayerFingerprint(options.locationPathName),
                        NativeRequirements = HybridCLRAotVerification.NativeRequirements(final),
                        InitialManifest = registration
                    };
                    var sources = final.Aot.Select(a => new KeyValuePair<string, string>("Aot/" + a.Name + ".dll", a.Path))
                        .Concat(final.HotUpdate.Select(a => new KeyValuePair<string, string>("HotUpdate/" + a.Name + ".dll", a.Path)))
                         .Concat(HybridCLRBuildBaseline.GeneratedNames.Select(n => new KeyValuePair<string, string>("Generated/" + n,
                             n == "link.xml" ? HybridCLRAssemblyCompiler.LinkPath() : SettingsUtil.GeneratedCppDir + "/" + n)))
                         .Append(new KeyValuePair<string, string>(HybridCLRBuildBaseline.ContentStateFile, report.ResourceBuild.ContentStatePath));
                    baseline.Freeze(profile.baselineDirectory, sources);
                    report.BaselineDirectory = baseline.Root;
                }, cancellation);
                return report;
            }
            finally
            {
                _isBusy = false;
            }
        }

        /// <summary>按持久冻结基线检查项目热更闭包并发布补丁，不裁剪 AOT、重建原生桥或构建 Player。</summary>
        /// <param name="profile">拥有或显式一层绑定完整基线的已保存项目配置。</param>
        /// <param name="cancellation">首次预检照常执行，此后各阶段开始前检查取消，并传给资源发布流程。取消记录在阶段报告中。</param>
        /// <returns>基线读取、编译、兼容检查及已执行发布阶段的报告。</returns>
        /// <remarks>更新本配置的代码资产和分组，并按基线内容状态在本地构建更新，不执行部署或改写冻结基线。
        /// 若需要基座未登记的 metadata 或原生能力，须构建新基座。</remarks>
        public static HybridCLRBuildReport PublishPatch(HybridCLRBuildProfile profile, CancellationToken cancellation = default)
        {
            var report = Validate(profile);
            if (!report.HasSucceeded)
            {
                return report;
            }

            _isBusy = true;
            try
            {
                HybridCLRBuildBaseline baseline = null;
                HybridCLRBuildInputs inputs = null;
                HybridCLRAssemblySet compiled = null;
                HybridCLRAssemblySet patch = null;
                if (!Run(report, "ReadBaseline", () =>
                {
                    inputs = HybridCLRBuildInputs.Capture(profile);
                    baseline = HybridCLRBuildBaseline.Read(profile.baselineDirectory);
                    HybridCLRBuildFingerprint.ValidateBaselineBinding(profile, baseline, HybridCLRBuildFingerprint.SettingsFingerprint(profile));
                    report.BaselineDirectory = baseline.Root;
                }, cancellation))
                {
                    return report;
                }

                if (!Run(report, "Compile", () => compiled = HybridCLRAssemblyCompiler.Compile(profile, Path.GetFullPath("Temp/YLHybridCLR/" + Guid.NewGuid().ToString("N"))), cancellation))
                {
                    return report;
                }

                if (!Run(report, "PatchCompatibility", () =>
                {
                    profile = inputs.Reload();
                    var selected = HybridCLRAssemblyCompiler.SelectAssemblies(profile, compiled);
                    patch = HybridCLRAssemblyAnalysis.Analyze(selected.HotUpdate.Select(a => a.Path),
                        baseline.Files.Where(f => f.Path.StartsWith("Aot/", StringComparison.Ordinal)).Select(f => HybridCLRBuildBaseline.Child(baseline.Root, f.Path)), HybridCLRAotVerification.UnityAotAliases());
                    HybridCLRAotVerification.ValidatePatchSet(baseline, patch);
                    var checker = new global::HybridCLR.HotUpdate.MissingMetadataChecker(baseline.Root + "/Aot", patch.HotUpdate.Select(a => a.Name));
                    foreach (var assembly in patch.HotUpdate)
                    {
                        if (!checker.Check(assembly.Path))
                        {
                            throw new InvalidDataException("补丁引用了冻结基座中缺失的 AOT 元数据：" + assembly.Name);
                        }
                    }

                    report.Manifest = HybridCLRAssemblyCompiler.CreateManifest(profile, patch);
                }, cancellation))
                {
                    return report;
                }

                if (!Run(report, "PayloadCommit", () =>
                {
                    inputs.BeginResourceWrite();
                    HybridCLRPayloadStore.CommitPayloads(profile, report.Manifest, patch);
                }, cancellation))
                {
                    return report;
                }

                Run(report, "AddressablesContentUpdate", () =>
                {
                    HybridCLRResourcePublisher.PublishResources(report, profile, cancellation, baseline);
                    inputs.CaptureAuthoring(profile);
                    profile = inputs.Reload();
                }, cancellation);
                return report;
            }
            finally
            {
                _isBusy = false;
            }
        }

        // 在阶段边界响应取消，捕获同步异常及 Unity 错误日志，并始终解绑日志观察。
        private static bool Run(HybridCLRBuildReport report, string name, Action action, CancellationToken cancellation = default)
        {
            var messages = new List<string>();
            // 仅收集会使当前阶段失败的日志，保留堆栈供报告定位。
            void Capture(string message, string stack, LogType type)
            {
                if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                {
                    messages.Add(message + "\n" + stack);
                }
            }
            try
            {
                cancellation.ThrowIfCancellationRequested();
                Application.logMessageReceived += Capture;
                action();
                if (messages.Count != 0)
                {
                    throw new InvalidOperationException($"Unity 在阶段 {name} 报告错误。\n" + string.Join("\n", messages));
                }

                report.Add(name, diagnostics: messages.AsReadOnly());
                return true;
            }
            catch (Exception exception)
            {
                report.Add(name, exception, messages.AsReadOnly());
                return false;
            }
            finally
            {
                Application.logMessageReceived -= Capture;
            }
        }

        // 拒绝繁忙或未保存的 Editor 输入，再检查目录归属、基座绑定与官方环境。
        private static void Preflight(HybridCLRBuildProfile profile)
        {
            if (Thread.CurrentThread.ManagedThreadId != _mainThread)
            {
                throw new InvalidOperationException("HybridCLR 构建操作必须在 Unity Editor 主线程执行。");
            }

            if (!profile)
            {
                throw new ArgumentNullException(nameof(profile));
            }

            if (_isBusy || BuildPipeline.isBuildingPlayer || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                throw new InvalidOperationException("请等待 Editor 空闲及其他构建结束后重试。");
            }

            if (EditorUtility.scriptCompilationFailed)
            {
                throw new InvalidOperationException("请先解决现有的 Unity 脚本编译错误。");
            }

            if (string.IsNullOrEmpty(AssetDatabase.GetAssetPath(profile)) || EditorUtility.IsDirty(profile))
            {
                throw new InvalidOperationException("请先保存选中的 HybridCLR 配置。");
            }

            HybridCLRResourcePublisher.ValidateResourceInputs(profile);
            ResourceEditorOperations.ValidateBuild(profile.addressableSettings);
            if (profile.addressableSettings.BuildAddressablesWithPlayerBuild != AddressableAssetSettings.PlayerBuildOption.DoNotBuildWithPlayer)
            {
                throw new InvalidDataException(
                    "请在 Addressables Settings 中将 Build Addressables on Player Build 设为 " +
                    "Do not Build Addressables content on Player build。HybridCLR 会先构建并冻结内容，再构建 Player。");
            }
            HybridCLRPayloadStore.ValidateInputPaths(profile);
            var owner = HybridCLRBuildFingerprint.ResolveBaseProfile(profile);
            if (EditorUtility.IsDirty(owner))
            {
                throw new InvalidOperationException("请先保存所绑定的原生基座配置。");
            }

            HybridCLRBuildEnvironment.ValidateEnvironment(profile);
            HybridCLRAssemblyCompiler.ValidateRoots(profile.hotUpdateAssemblies, HybridCLRAssemblyCompiler.ConfiguredNames());
            HybridCLRAssemblyCompiler.LinkPath();
        }
    }
}
