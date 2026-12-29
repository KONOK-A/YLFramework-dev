using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace YLFramework.Editor.Core
{
    // 用当前目标的实际编译图判断可见性。没有任何源文件的目录还不会出现在图中。
    internal sealed class UIScriptAssembly
    {
        private readonly HashSet<string> _references = new(StringComparer.Ordinal);
        private readonly System.Reflection.Assembly _outputAssembly;
        private readonly string[] _namespaces;

        internal string Name
        {
            get;
        }

        internal bool PlayerOnly
        {
            get;
        }

        internal UIScriptAssembly(string directory, string path)
        {
            CreateModuleCommand.ValidateDirectory(directory);
            var definition = CreateModuleCommand.FindDefinition(directory);
            Name = (string)definition?["name"] ?? CompilationPipeline.GetAssemblyNameFromScriptPath(path);
            if (Name?.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) == true)
            {
                Name = Path.GetFileNameWithoutExtension(Name);
            }
            if (string.IsNullOrEmpty(Name) || Name.StartsWith("Assembly-CSharp-Editor", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("无法确认运行时程序集，请选择业务脚本目录。");
            }

            var player = CompilationPipeline.GetAssemblies(AssembliesType.PlayerWithoutTestAssemblies);
            var output = player.FirstOrDefault(assembly => assembly.name == Name);
            bool inEditor = CompilationPipeline.GetAssemblies(AssembliesType.Editor).Any(a => a.name == Name);
            PlayerOnly = output != null && !inEditor;
            if (output == null && inEditor)
            {
                throw new InvalidOperationException($"{Name} 不在当前 Player 编译图中，请更换运行时目录。");
            }
            if ((bool?)definition?["noEngineReferences"] == true)
            {
                throw new InvalidOperationException($"{Name} 已禁用 UnityEngine 引用。");
            }

            if (output != null)
            {
                _references.UnionWith(output.assemblyReferences.Select(assembly => assembly.name));
                _references.UnionWith(output.compiledAssemblyReferences.Select(file => Path.GetFileNameWithoutExtension(file)));
            }
            else if (definition != null)
            {
                CheckEmptyAssembly(definition);
                foreach (string reference in definition["references"]?.Values<string>() ?? Array.Empty<string>())
                {
                    var assembly = reference;
                    if (reference.StartsWith("GUID:", StringComparison.Ordinal))
                    {
                        var asset = AssetDatabase.LoadAssetAtPath<UnityEditorInternal.AssemblyDefinitionAsset>(
                            CreateModuleCommand.ResolveDefinitionPath(reference));
                        if (!asset)
                        {
                            throw new InvalidOperationException($"{Name} 无法解析程序集引用 {reference}。");
                        }
                        assembly = (string)JObject.Parse(asset.text)["name"];
                    }
                    if (player.Any(candidate => candidate.name == assembly))
                    {
                        _references.Add(assembly);
                    }
                }
            }
            else
            {
                // 第一个预定义脚本只自动引用允许 autoReferenced 的 Player 程序集。
                foreach (var assembly in player)
                {
                    string assetPath = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(assembly.name);
                    if (string.IsNullOrEmpty(assetPath))
                    {
                        continue;
                    }
                    var asset = AssetDatabase.LoadAssetAtPath<UnityEditorInternal.AssemblyDefinitionAsset>(assetPath);
                    if (asset && (bool?)JObject.Parse(asset.text)["autoReferenced"] != false)
                    {
                        _references.Add(assembly.name);
                    }
                }
            }
            _references.Add(Name);

            // 一个创建窗复用同一目录的预检结果。只读取当前输出程序集，不扫描其依赖的类型。
            _outputAssembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == Name);
            _namespaces = _outputAssembly == null ? Array.Empty<string>() : _outputAssembly.GetTypes()
                .Select(type => type.Namespace).Where(scope => scope != null).Distinct().ToArray();
        }

        internal void CheckDeclaration(string scope, string fullName)
        {
            string prefix = fullName + ".";
            if (_namespaces.Any(name => name == fullName || name.StartsWith(prefix, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException($"{Name} 中已有命名空间 {fullName}，请更换类名。");
            }

            while (!string.IsNullOrEmpty(scope))
            {
                if (_outputAssembly?.GetType(scope, false) != null)
                {
                    throw new InvalidOperationException($"{Name} 中的类型 {scope} 不能用作命名空间。");
                }
                int separator = scope.LastIndexOf('.');
                scope = separator < 0 ? null : scope.Substring(0, separator);
            }
        }

        private void CheckEmptyAssembly(JObject definition)
        {
            var platforms = definition["includePlatforms"]?.Values<string>().ToArray() ?? Array.Empty<string>();
            if (platforms.Length == 1 && platforms[0] == "Editor")
            {
                throw new InvalidOperationException($"{Name} 仅供 Editor 使用。");
            }
            if (platforms.Length > 0 || definition["excludePlatforms"]?.Any() == true ||
                definition["defineConstraints"]?.Any() == true)
            {
                throw new InvalidOperationException(
                    $"{Name} 有平台或宏限制，且未进入当前 Player 编译图。请先在该程序集编译一个运行时脚本。");
            }
        }

        internal void CheckType(Type type, string declarationName)
        {
            if (type == null || !type.IsVisible || type.IsByRefLike || type == typeof(void) ||
                type.IsGenericType && type != typeof(YLFramework.Core.Panel<>) ||
                type.IsAbstract && type.IsSealed || type.IsArray || type.IsPointer || type.IsByRef)
            {
                throw new InvalidOperationException("请选择公开可访问的非泛型类型。");
            }

            // global:: 仍从当前编译单元解析。新类型不能遮住引用的命名空间，反向也一样。
            // 嵌套类型先解析最外层类型，后面的成员名不属于命名空间。
            var outer = type;
            while (outer.DeclaringType != null)
            {
                outer = outer.DeclaringType;
            }
            if (outer.FullName.StartsWith(declarationName + ".", StringComparison.Ordinal) ||
                declarationName.StartsWith(outer.FullName + ".", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"新类型 {declarationName} 与引用的 {type.FullName} 存在命名空间冲突，请更换类名或命名空间。");
            }

            string assembly = type.Assembly.GetName().Name;
            if (!_references.Contains(assembly) && type.Assembly != typeof(object).Assembly &&
                !(assembly.StartsWith("UnityEngine.", StringComparison.Ordinal) &&
                    assembly.EndsWith("Module", StringComparison.Ordinal)))
            {
                throw new InvalidOperationException($"{Name} 缺少当前 Player 对 {assembly} 的引用，无法使用 {type.FullName}。");
            }
            if (FindTypes(type.FullName).Any(other => other != type))
            {
                throw new InvalidOperationException($"类型 {type.FullName} 在多个程序集中存在，无法唯一引用。");
            }
        }

        internal static IEnumerable<Type> FindTypes(string fullName) => AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly => assembly.GetType(fullName, false)).Where(type => type != null).Distinct();
    }
}
