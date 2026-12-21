using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build.Player;
using UnityEditor.Compilation;
using UnityEngine;
using YLFramework.Resource;
using Settings = HybridCLR.Settings.HybridCLRSettings;
using SettingsUtil = HybridCLR.SettingsUtil;

namespace YLFramework.Integrations.HybridCLR.Editor
{
    /// <summary>编译热更程序集，验证编译输出，按项目入口选择闭包并生成链接、桥接和清单。</summary>
    internal static class HybridCLRAssemblyCompiler
    {
        // 从官方设置读取非保留热更名单，拒绝空项、大小写碰撞和隐式默认程序集。
        internal static string[] ConfiguredNames()
        {
            var names = SettingsUtil.HotUpdateAssemblyNamesExcludePreserved.ToArray();
            if (names.Length == 0 || names.Length > HybridCLRManifest.MaximumAssemblyCount || names.Any(string.IsNullOrWhiteSpace) ||
                names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length)
            {
                throw new InvalidDataException("请在官方 HybridCLRSettings 中配置非空且无重复的热更新程序集集合。");
            }

            foreach (var name in names)
            {
                _ = new ResourceAddress(name, "assembly");
                if (name == "Assembly-CSharp" || name == "Assembly-CSharp-firstpass")
                {
                    throw new InvalidDataException("请使用显式 asmdef 或外部 DLL。Assembly-CSharp 不受支持。");
                }
            }
            return names.OrderBy(n => n, StringComparer.Ordinal).ToArray();
        }

        // 在全新工作区编译官方全局集合，复制显式外部 DLL，并拒绝 AOT 到热更的静态引用。
        internal static HybridCLRAssemblySet Compile(HybridCLRBuildProfile profile, string workspace)
        {
            var output = workspace + "/Compiled";
            if (Directory.Exists(workspace) || File.Exists(workspace))
            {
                throw new IOException("请使用新的编译暂存目录。");
            }

            Directory.CreateDirectory(output);
            var names = ConfiguredNames();
            var playerGraph = CompilationPipeline.GetAssemblies(AssembliesType.Player);
            var sourceNames = names.Where(n => playerGraph.Any(a => a.name == n)).ToArray();
            var editorOnly = CompilationPipeline.GetAssemblies(AssembliesType.Editor).Where(a => names.Contains(a.name) && !sourceNames.Contains(a.name)).ToArray();
            if (editorOnly.Length != 0)
            {
                throw new InvalidDataException("仅供 Editor 使用的程序集不能用作热更新输入：" + editorOnly[0].name);
            }

            var settings = new ScriptCompilationSettings
            {
                group = BuildTargetGroup.Standalone,
                target = profile.target,
                options = profile.development ? ScriptCompilationOptions.DevelopmentBuild : ScriptCompilationOptions.None
            };
            var result = PlayerBuildInterface.CompilePlayerScripts(settings, output);
            if (result.assemblies == null || result.assemblies.Count == 0)
            {
                throw new InvalidDataException("CompilePlayerScripts 未报告成功的程序集产物。");
            }

            var returned = result.assemblies.Select(p => Path.IsPathRooted(p) || File.Exists(p) ? Path.GetFullPath(p) : Path.GetFullPath(Path.Combine(output, p))).ToArray();
            if (returned.Any(p => !HybridCLRPayloadStore.Within(p, output)))
            {
                throw new InvalidDataException("编译产物位于新建的暂存目录之外。");
            }

            var hot = VerifyCompiledOutputs(returned, sourceNames).ToList();
            var external = ExternalCandidates(names).ToArray();
            foreach (var assembly in external)
            {
                if (hot.Any(h => string.Equals(h.Name, assembly.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidDataException("asmdef 和外部 DLL 同时声明了同一个程序集：" + assembly.Name);
                }

                var path = workspace + "/External/" + assembly.Name + ".dll";
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.Copy(assembly.Path, path, false);
                var staged = HybridCLRAssemblyAnalysis.Read(path);
                if (staged.Sha256 != assembly.Sha256 || staged.Identity != assembly.Identity)
                {
                    throw new InvalidDataException("暂存过程中外部 DLL 发生变化。");
                }

                hot.Add(staged);
            }
            if (!names.SequenceEqual(hot.Select(a => a.Name).OrderBy(n => n, StringComparer.Ordinal)))
            {
                throw new InvalidDataException("已配置的热更新输入缺失或无法唯一确定。");
            }

            foreach (var path in returned)
            {
                var assembly = HybridCLRAssemblyAnalysis.Read(path);
                if (!names.Contains(assembly.Name) && assembly.References.Any(r => names.Contains(new AssemblyName(r).Name)))
                {
                    throw new InvalidDataException("AOT 脚本程序集静态引用了热更新代码：" + assembly.Name);
                }
            }
            return new HybridCLRAssemblySet { HotUpdate = hot.AsReadOnly(), Aot = Array.Empty<HybridCLRAssemblyRecord>() };
        }

        // 仅接纳本轮编译器明确返回且名称唯一的输出，不能用遗留 DLL 补齐成功。
        internal static IReadOnlyList<HybridCLRAssemblyRecord> VerifyCompiledOutputs(IEnumerable<string> returnedAssemblies, IEnumerable<string> expectedNames)
        {
            if (returnedAssemblies == null || expectedNames == null)
            {
                throw new InvalidDataException("未取得编译结果。");
            }

            var expected = expectedNames.ToArray();
            if (expected.Distinct(StringComparer.OrdinalIgnoreCase).Count() != expected.Length)
            {
                throw new InvalidDataException("预期的编译产物标识有重复项。");
            }

            var candidates = returnedAssemblies.Select(HybridCLRAssemblyAnalysis.Read).ToArray();
            var output = new List<HybridCLRAssemblyRecord>();
            foreach (var name in expected)
            {
                var matches = candidates.Where(r => r.Name == name).ToArray();
                if (matches.Length != 1)
                {
                    throw new InvalidDataException("编译器未为下列程序集报告唯一且有效的产物：" + name);
                }

                output.Add(matches[0]);
            }
            return output.AsReadOnly();
        }

        // 在官方显式外部目录及 Windows64 子目录查找唯一 DLL，不扩展到未知来源。
        internal static IEnumerable<HybridCLRAssemblyRecord> ExternalCandidates(string[] names)
        {
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var declared in Settings.instance.externalHotUpdateAssembliyDirs ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(declared) || declared.StartsWith("\\\\", StringComparison.Ordinal) || declared.StartsWith("//", StringComparison.Ordinal))
                {
                    throw new InvalidDataException("外部热更新程序集目录必须使用明确的本地路径。");
                }

                var root = Path.GetFullPath(declared);
                HybridCLRBuildBaseline.RejectLinks(root);
                if (!Directory.Exists(root))
                {
                    throw new DirectoryNotFoundException(root);
                }

                foreach (var directory in new[] { root + "/StandaloneWindows64", root })
                {
                    if (!Directory.Exists(directory) || !visited.Add(directory))
                    {
                        continue;
                    }

                    HybridCLRBuildBaseline.RejectLinks(directory);
                    foreach (var file in Directory.GetFiles(directory).Where(p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".dll.bytes", StringComparison.OrdinalIgnoreCase)))
                    {
                        var record = HybridCLRAssemblyAnalysis.Read(file);
                        if (!names.Contains(record.Name))
                        {
                            continue;
                        }

                        if (!found.Add(record.Name))
                        {
                            throw new InvalidDataException("外部程序集标识重复：" + record.Name);
                        }

                        yield return record;
                    }
                }
            }
        }

        // 解析官方 Assets 相对 link.xml 输出，拒绝链接及逃出 Assets 的路径。
        internal static string LinkPath()
        {
            var relative = Settings.instance.outputLinkFile;
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Split('/', '\\').Any(p => p == "." || p == ".." || p.Length == 0))
            {
                throw new InvalidDataException("官方 link.xml 输出必须使用明确的 Assets 相对路径。");
            }

            var path = Path.GetFullPath(Path.Combine(Application.dataPath, relative));
            HybridCLRBuildBaseline.RejectLinks(path);
            if (!HybridCLRPayloadStore.Within(path, Application.dataPath) || Path.GetFileName(path) != "link.xml")
            {
                throw new InvalidDataException("官方链接器输出必须是 Assets 下的 link.xml 文件。");
            }

            return path;
        }

        // 依据全局热更输入生成官方裁剪保留文件，并同步导入。
        internal static void GenerateLink(HybridCLRAssemblySet compiled)
        {
            var analyzer = new global::HybridCLR.CodeGen.Link.LinkAnalyzer(HybridCLRAssemblyAnalysis.CreateResolver(compiled));
            var types = analyzer.CollectRefs(compiled.HotUpdate.Select(a => a.Name).ToList(), Settings.instance.linkPreserveLevel);
            new global::HybridCLR.CodeGen.Link.LinkXmlWriter().Write(LinkPath(), types);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        }

        // 结合裁剪 AOT、热更回调及 calli 需求生成完整原生桥接。
        internal static void GenerateBridge(HybridCLRAssemblySet assemblies, bool development, string path)
        {
            var resolver = HybridCLRAssemblyAnalysis.CreateResolver(assemblies);
            var collector = new global::HybridCLR.Meta.AssemblyReferenceDeepCollector(resolver, assemblies.Aot.Select(a => a.Name).ToList());
            var analyzer = new global::HybridCLR.CodeGen.MethodBridge.MethodBridgeAnalyzer(new global::HybridCLR.CodeGen.MethodBridge.MethodBridgeAnalyzer.Options
            {
                Collector = collector,
                MaxIterationCount = Math.Min(20, Settings.instance.maxMethodBridgeGenericIteration)
            });
            analyzer.Run();
            var cache = new global::HybridCLR.Mod.AssemblyCache(resolver);
            var hot = assemblies.HotUpdate.Select(a => a.Name).ToList();
            var callbacks = new global::HybridCLR.CodeGen.MethodBridge.MonoPInvokeCallbackAnalyzer(cache, hot);
            callbacks.Run();
            var calli = new global::HybridCLR.CodeGen.MethodBridge.CalliAnalyzer(cache, hot);
            calli.Run();
            new global::HybridCLR.CodeGen.MethodBridge.Generator(new global::HybridCLR.CodeGen.MethodBridge.Generator.Options
            {
                Development = development,
                OutputFile = path,
                GenericMethods = analyzer.GenericMethods,
                ReversePInvokeMethods = callbacks.ReversePInvokeMethods,
                CalliMethodSignatures = calli.CalliMethodSignatures.ToArray()
            }).Generate();
        }

        // 解析精确项目入口；空集合保留官方全量语义，非空非法项不得静默回退。
        internal static string[] ValidateRoots(string[] roots, IEnumerable<string> configured)
        {
            var all = new HashSet<string>(configured, StringComparer.Ordinal);
            if (roots == null || roots.Length == 0)
            {
                return all.OrderBy(n => n, StringComparer.Ordinal).ToArray();
            }

            var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in roots)
            {
                if (string.IsNullOrEmpty(name) || !all.Contains(name) || !unique.Add(name))
                {
                    throw new InvalidDataException("项目根程序集必须使用官方登记中的精确名称，且不得重复：" + name);
                }
            }

            return roots.ToArray();
        }

        // 沿实际引用展开项目热更闭包，保留原有顺序和可用 AOT 集合。
        internal static HybridCLRAssemblySet SelectAssemblies(HybridCLRBuildProfile profile, HybridCLRAssemblySet assemblies)
        {
            if (!profile)
            {
                throw new ArgumentNullException(nameof(profile));
            }

            if (assemblies == null)
            {
                throw new ArgumentNullException(nameof(assemblies));
            }

            var all = assemblies.HotUpdate.ToDictionary(a => a.Name, StringComparer.Ordinal);
            var pending = new Stack<string>(ValidateRoots(profile.hotUpdateAssemblies, all.Keys));
            var selected = new HashSet<string>(StringComparer.Ordinal);
            while (pending.Count != 0)
            {
                var name = pending.Pop();
                if (!selected.Add(name))
                {
                    continue;
                }

                foreach (var reference in all[name].References)
                {
                    var dependency = new AssemblyName(reference).Name;
                    if (all.ContainsKey(dependency))
                    {
                        pending.Push(dependency);
                    }
                }
            }
            return new HybridCLRAssemblySet { HotUpdate = Array.AsReadOnly(assemblies.HotUpdate.Where(a => selected.Contains(a.Name)).ToArray()), Aot = assemblies.Aot };
        }

        // 将项目入口投影为热更依赖闭包后生成交付清单。
        internal static HybridCLRManifest CreateManifest(HybridCLRBuildProfile profile, HybridCLRAssemblySet assemblies)
            => CreateManifestForSet(profile, SelectAssemblies(profile, assemblies));

        // 为明确程序集集合生成代码及所需 metadata 描述，并封口为规范清单。
        internal static HybridCLRManifest CreateManifestForSet(HybridCLRBuildProfile profile, HybridCLRAssemblySet assemblies)
        {
            var hotNames = new HashSet<string>(assemblies.HotUpdate.Select(a => a.Name), StringComparer.Ordinal);
            // 保留完整 DLL 指纹，仅热更描述携带集合内直接依赖。
            HybridCLRPayload Payload(HybridCLRAssemblyRecord record, bool aot) => new HybridCLRPayload
            {
                Name = record.Name,
                Identity = record.Identity,
                Mvid = record.Mvid,
                Length = record.Length,
                Sha256 = record.Sha256,
                Address = HybridCLRManifest.PayloadAddress(record.Name, aot),
                References = record.References,
                Dependencies = aot ? Array.Empty<string>() :
                    record.References.Select(r => new AssemblyName(r).Name).Where(hotNames.Contains).ToArray()
            };
            var manifest = new HybridCLRManifest
            {
                ProjectId = profile.projectId,
                AppContentCompatibilityId = profile.appContentCompatibilityId,
                UnityVersion = Application.unityVersion,
                Development = profile.development,
                HotUpdateAssemblies = assemblies.HotUpdate.Select(a => Payload(a, aot: false)).ToArray(),
                AotMetadata = HybridCLRAssemblyAnalysis.CollectRequiredAotMetadata(assemblies,
                        Math.Min(20, Settings.instance.maxGenericReferenceIteration))
                    .Select(a => Payload(a, aot: true)).ToArray()
            };
            manifest.Seal();
            return manifest;
        }
    }
}
