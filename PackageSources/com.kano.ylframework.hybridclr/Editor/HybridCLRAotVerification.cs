using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using dnlib.DotNet;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using Settings = HybridCLR.Settings.HybridCLRSettings;
using SettingsUtil = HybridCLR.SettingsUtil;

namespace YLFramework.Integrations.HybridCLR.Editor
{
    /// <summary>从实际裁剪程序集分析 AOT 引用和原生桥接需求，核对最终构建与补丁。</summary>
    internal static class HybridCLRAotVerification
    {
        // 用真实 Player 裁剪目录建立 AOT 集合，不以编译前引用程序集冒充最终输入。
        internal static HybridCLRAssemblySet AnalyzeStripped(HybridCLRBuildProfile profile, IReadOnlyList<HybridCLRAssemblyRecord> hot)
        {
            var directory = SettingsUtil.GetAssembliesPostIl2CppStripDir(profile.target);
            if (!Directory.Exists(directory) || Directory.GetFiles(directory, "*.dll").Length == 0)
            {
                throw new InvalidDataException("未找到实际 Player 的裁剪产物。");
            }

            return HybridCLRAssemblyAnalysis.Analyze(hot.Select(a => a.Path), Directory.GetFiles(directory, "*.dll").OrderBy(p => p, StringComparer.Ordinal), UnityAotAliases());
        }

        // 确认最终 Player 的 AOT 身份与字节未偏离已准备并发布的 SuperSet 输入。
        internal static void VerifyFinalAot(HybridCLRAssemblySet prepared, HybridCLRAssemblySet final, HybridCLRManifest manifest)
        {
            if (!prepared.Aot.Select(a => a.Identity).SequenceEqual(final.Aot.Select(a => a.Identity)))
            {
                throw new InvalidDataException("最终 Player 的 AOT 程序集集合与准备阶段的基座不一致。");
            }

            foreach (var original in prepared.Aot)
            {
                var actual = final.Aot.Single(a => a.Name == original.Name);
                if (actual.Sha256 != original.Sha256 || actual.Mvid != original.Mvid)
                {
                    throw new InvalidDataException("最终 AOT 文件与准备阶段的 SuperSet 输入字节不一致，无法确认兼容性：" + original.Name);
                }
            }
            foreach (var payload in manifest.AotMetadata)
            {
                var actual = final.Aot.Single(a => a.Name == payload.Name);
                if (actual.Identity != payload.Identity || actual.Sha256 != payload.Sha256 || actual.Mvid != payload.Mvid)
                {
                    throw new InvalidDataException("已发布的元数据与最终 Player 不匹配：" + payload.Name);
                }
            }
        }

        // 补丁必须是全局登记、已登记 metadata 和冻结原生需求的子集，而非仅在目录中存在同名文件。
        internal static void ValidatePatchSet(HybridCLRBuildBaseline baseline, HybridCLRAssemblySet patch)
        {
            var registered = new HashSet<string>(baseline.InitialManifest.HotUpdateAssemblies.Select(a => a.Name), StringComparer.Ordinal);
            if (patch.HotUpdate.Any(a => !registered.Contains(a.Name)))
            {
                throw new InvalidDataException("使用冻结全局登记之外的程序集需要构建新基座。");
            }

            var required = HybridCLRAssemblyAnalysis.CollectRequiredAotMetadata(patch, Math.Min(20, Settings.instance.maxGenericReferenceIteration));
            if (required.Any(a => !baseline.InitialManifest.AotMetadata.Any(m => m.Name == a.Name)))
            {
                throw new InvalidDataException("新增 AOT 元数据依赖需要构建新基座。");
            }

            var allowed = new HashSet<string>(baseline.NativeRequirements, StringComparer.Ordinal);
            if (NativeRequirements(patch).Any(r => !allowed.Contains(r)))
            {
                throw new InvalidDataException("新增 AOT 泛型或原生桥接需求时，须重新构建基座。动态泛型的兼容性须另行验证。");
            }
        }

        // 收集静态可见的 AOT 泛型、反向回调、calli 与 P/Invoke 需求，生成稳定比较集合。
        internal static string[] NativeRequirements(HybridCLRAssemblySet assemblies)
        {
            var hot = assemblies.HotUpdate.Select(a => a.Name).ToList();
            var resolver = HybridCLRAssemblyAnalysis.CreateResolver(assemblies);
            var collector = new global::HybridCLR.Meta.AssemblyReferenceDeepCollector(resolver, hot);
            var analyzer = new global::HybridCLR.CodeGen.AOT.AOTReferenceAnalyzer(new global::HybridCLR.CodeGen.AOT.AOTReferenceAnalyzer.Options
            {
                Collector = collector,
                MaxIterationCount = Math.Min(20, Settings.instance.maxGenericReferenceIteration),
                ComputeAotAssembly = false
            });
            analyzer.Run();
            var cache = new global::HybridCLR.Mod.AssemblyCache(resolver);
            var callbacks = new global::HybridCLR.CodeGen.MethodBridge.MonoPInvokeCallbackAnalyzer(cache, hot);
            callbacks.Run();
            var calli = new global::HybridCLR.CodeGen.MethodBridge.CalliAnalyzer(cache, hot);
            calli.Run();
            var requirements = analyzer.AotGenericTypes.Select(NativeTypeRequirement).Concat(analyzer.AotGenericMethods.Select(m => "method:" + MethodRequirement(m.Method) + "|" + SignatureArguments(m.KlassInst) + "|" + SignatureArguments(m.MethodInst)))
                .Concat(callbacks.ReversePInvokeMethods.Select(m => "reverse:" + MethodRequirement(m.Method) + "|" +
                    (m.GenerationAttribute == null ? "" : string.Join(";", m.GenerationAttribute.ConstructorArguments.Select(a => a.ToString())))))
                .Concat(calli.CalliMethodSignatures.Select(s => "calli:" + MethodSignature(s.MethodSig).ToString(Formatting.None) + "|" + s.Callvention));
            foreach (var module in collector.GetLoadedModulesOfRootAssemblies())
            {
                requirements = requirements.Concat(module.GetTypes().SelectMany(t => t.Methods).Where(m => m.IsPinvokeImpl)
                    .Select(m => "pinvoke:" + MethodRequirement(m) + "|" + m.ImplMap.Module.Name + "|" + m.ImplMap.Name + "|" + m.ImplMap.Attributes));
            }

            return requirements.Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToArray();
        }

        // 保留嵌套泛型实参及其程序集范围，防止同名类型被误判为同一原生需求。
        internal static string NativeTypeRequirement(global::HybridCLR.Meta.GenericClass type) =>
            "type:" + TypeSignature(type.ToTypeSig()).ToString(Formatting.None);

        // 将有序泛型实参编码为保留完整类型结构的稳定描述。
        private static string SignatureArguments(IEnumerable<TypeSig> arguments) =>
            new JArray((arguments ?? Array.Empty<TypeSig>()).Select(t => TypeSignature(t))).ToString(Formatting.None);

        // 组合声明类型、名称及签名，避免仅按方法名比较原生需求。
        private static string MethodRequirement(MethodDef method) => new JObject
        {
            ["declaringType"] = TypeReference(method.DeclaringType),
            ["name"] = method.Name.String,
            ["signature"] = MethodSignature(method.MethodSig)
        }.ToString(Formatting.None);

        // 记录类型的完整名称与定义程序集，缺少范围时拒绝构建需求描述。
        private static JObject TypeReference(ITypeDefOrRef type) => new JObject
        {
            ["assembly"] = type.DefinitionAssembly?.FullName ?? throw new InvalidDataException("原生类型需求缺少程序集作用域。"),
            ["name"] = type.FullName
        };

        // 有界编码调用约定、泛型元数、返回值及含 sentinel 的参数结构。
        private static JObject MethodSignature(MethodSig signature, int depth = 0)
        {
            if (signature == null || depth > 64)
            {
                throw new InvalidDataException("原生方法签名缺失或嵌套过深。");
            }

            return new JObject
            {
                ["convention"] = (int)signature.CallingConvention,
                ["arity"] = signature.GenParamCount,
                ["return"] = TypeSignature(signature.RetType, depth + 1),
                ["parameters"] = new JArray(signature.Params.Select(t => TypeSignature(t, depth + 1))),
                ["sentinelParameters"] = new JArray((signature.ParamsAfterSentinel ?? Array.Empty<TypeSig>()).Select(t => TypeSignature(t, depth + 1)))
            };
        }

        // 有界展开类型签名及修饰、数组或泛型所有者，拒绝无法准确表示的叶节点。
        private static JObject TypeSignature(TypeSig type, int depth = 0)
        {
            if (type == null || depth > 64)
            {
                throw new InvalidDataException("原生类型签名缺失或嵌套过深。");
            }

            var value = new JObject { ["kind"] = (int)type.ElementType };
            switch (type)
            {
                case GenericInstSig generic:
                    value["definition"] = TypeSignature(generic.GenericType, depth + 1);
                    value["arguments"] = new JArray(generic.GenericArguments.Select(t => TypeSignature(t, depth + 1)));
                    break;
                case TypeDefOrRefSig reference:
                    value["type"] = TypeReference(reference.TypeDefOrRef);
                    break;
                case GenericVar variable:
                    value["number"] = variable.Number;
                    if (variable.OwnerType != null)
                    {
                        value["owner"] = TypeReference(variable.OwnerType);
                    }

                    break;
                case GenericMVar variable:
                    value["number"] = variable.Number;
                    if (variable.OwnerMethod != null)
                    {
                        value["owner"] = TypeReference(variable.OwnerMethod.DeclaringType);
                        value["methodToken"] = variable.OwnerMethod.MDToken.Raw;
                    }
                    break;
                case FnPtrSig pointer:
                    if (!(pointer.Signature is MethodSig method))
                    {
                        throw new InvalidDataException("原生函数指针签名不受支持。");
                    }

                    value["method"] = MethodSignature(method, depth + 1);
                    break;
                default:
                    if (type.Next == null)
                    {
                        throw new InvalidDataException("原生类型签名的末端类型不受支持：" + type.ElementType);
                    }

                    value["next"] = TypeSignature(type.Next, depth + 1);
                    if (type is ModifierSig modifier)
                    {
                        value["modifier"] = TypeReference(modifier.Modifier);
                    }

                    if (type is ArraySig array)
                    {
                        value["rank"] = array.Rank;
                        value["sizes"] = new JArray(array.Sizes);
                        value["lowerBounds"] = new JArray(array.LowerBounds);
                    }
                    if (type is ValueArraySig fixedArray)
                    {
                        value["size"] = fixedArray.Size;
                    }

                    if (type is ModuleSig module)
                    {
                        value["module"] = module.Index;
                    }

                    break;
            }
            return value;
        }

        // 仅从当前 Unity 安装的 Framework 引用及原生实现建立明确身份别名。
        internal static IReadOnlyDictionary<string, string> UnityAotAliases()
        {
            var referenceRoot = EditorApplication.applicationContentsPath + "/UnityReferenceAssemblies/unity-4.8-api";
            var implementationRoot = EditorApplication.applicationContentsPath + "/MonoBleedingEdge/lib/mono/unityaot-win32";
            if (!Directory.Exists(referenceRoot) || !Directory.Exists(implementationRoot))
            {
                throw new InvalidOperationException("缺少受支持的 Unity Framework 引用或原生配置。");
            }

            var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var path in Directory.GetFiles(referenceRoot, "*.dll", SearchOption.AllDirectories))
            {
                var reference = HybridCLRAssemblyAnalysis.Read(path);
                var implementationPath = Path.Combine(implementationRoot, reference.Name + ".dll");
                if (!File.Exists(implementationPath))
                {
                    continue;
                }

                var implementation = HybridCLRAssemblyAnalysis.Read(implementationPath);
                var expected = new AssemblyName(reference.Identity);
                var actual = new AssemblyName(implementation.Identity);
                // 仅接纳已安装 Unity 官方 reference/native profile 的同名同版本同 culture 重定向；热更之间仍完全匹配。
                if (reference.Identity == implementation.Identity || expected.Name != actual.Name || expected.Version != actual.Version ||
                    (expected.CultureName ?? "") != (actual.CultureName ?? ""))
                {
                    continue;
                }

                if (aliases.TryGetValue(reference.Identity, out var prior) && prior != implementation.Identity)
                {
                    throw new InvalidDataException("已安装的 Framework 标识绑定无法唯一确定。");
                }

                aliases[reference.Identity] = implementation.Identity;
            }
            return aliases;
        }
    }
}
