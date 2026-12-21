using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace YLFramework.Analyzers
{
    internal sealed class AnalyzerSymbols
    {
        // 这六个下标用于 Core 特性符号和继承缓存，与诊断目录的位置无关。
        internal const int MustCallBaseMarker = 0;
        internal const int RestrictedCallMarker = 1;
        internal const int WarnInClassesMarker = 2;
        internal const int DisableNewMarker = 3;
        internal const int MethodLocalOnlyMarker = 4;
        internal const int ProtectedHierarchyMarker = 5;

        internal readonly IAssemblySymbol Core;
        private readonly INamedTypeSymbol[] _markers;
        internal readonly Compilation Compilation;
        internal readonly INamedTypeSymbol ObjectPool;
        internal readonly HashSet<IMethodSymbol> PoolRents = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        internal readonly INamedTypeSymbol View;
        internal readonly INamedTypeSymbol Inject;
        internal readonly INamedTypeSymbol Module;
        internal readonly INamedTypeSymbol PanelBase;
        internal readonly INamedTypeSymbol AudioRequest;
        private readonly IFieldSymbol _poolOwner;
        private readonly IFieldSymbol _requestOwner;
        private readonly IPropertySymbol _viewArguments;
        private readonly bool[] _inherited;
        private readonly ConcurrentDictionary<ISymbol, ImmutableArray<AttributeData>>[] _attributes;
        private readonly ConcurrentDictionary<AttributeData, ImmutableArray<string>> _strings = new ConcurrentDictionary<AttributeData, ImmutableArray<string>>();

        private AnalyzerSymbols(IAssemblySymbol core, Compilation compilation)
        {
            Core = core;
            Compilation = compilation;
            View = core.GetTypeByMetadataName("YLFramework.Core.View");
            Inject = core.GetTypeByMetadataName("YLFramework.DependencyInjection.InjectAttribute");
            Module = core.GetTypeByMetadataName("YLFramework.Core.Module");
            PanelBase = core.GetTypeByMetadataName("YLFramework.Core.PanelBase");
            AudioRequest = core.GetTypeByMetadataName("YLFramework.Audio.AudioPlayRequest");
            INamedTypeSymbol ResolveMarker(string name) =>
                core.GetTypeByMetadataName("YLFramework.Core.RoslynAnalyzers." + name + "Attribute");

            _markers = new INamedTypeSymbol[6];
            _markers[MustCallBaseMarker] = ResolveMarker("MustCallBase");
            _markers[RestrictedCallMarker] = ResolveMarker("RestrictedCall");
            _markers[WarnInClassesMarker] = ResolveMarker("WarnInClasses");
            _markers[DisableNewMarker] = ResolveMarker("DisableNew");
            _markers[MethodLocalOnlyMarker] = ResolveMarker("MethodLocalOnly");
            _markers[ProtectedHierarchyMarker] = ResolveMarker("ProtectedHierarchy");
            _inherited = _markers.Select(m => m == null || !m.GetAttributes().Any(a =>
                a.AttributeClass?.ToDisplayString() == "System.AttributeUsageAttribute" && a.NamedArguments.Any(p => p.Key == "Inherited" && Equals(p.Value.Value, false)))).ToArray();
            _attributes = _markers.Select(_ => new ConcurrentDictionary<ISymbol, ImmutableArray<AttributeData>>(SymbolEqualityComparer.Default)).ToArray();
            ObjectPool = core.GetTypeByMetadataName("YLFramework.Pooling.ObjectPool`1");
            var poolLease = core.GetTypeByMetadataName("YLFramework.Pooling.PoolLease`1");
            if (poolLease != null)
            {
                foreach (var name in new[] { "ObjectPool`1", "SafeObjectPool`1", "ListPool`1", "DictionaryPool`2" })
                {
                    var pool = core.GetTypeByMetadataName("YLFramework.Pooling." + name);
                    if (pool == null)
                    {
                        continue;
                    }
                    foreach (var method in pool.GetMembers("Rent").OfType<IMethodSymbol>())
                    {
                        if (method.ReturnType is INamedTypeSymbol result &&
                            SymbolEqualityComparer.Default.Equals(result.OriginalDefinition, poolLease))
                        {
                            PoolRents.Add(method.OriginalDefinition);
                        }
                    }
                }
            }
            var args = core.GetTypeByMetadataName("YLFramework.Core.LoadViewArgs");
            var candidates = args?.GetMembers("_pool").OfType<IFieldSymbol>().ToArray();
            var field = candidates?.Length == 1 ? candidates[0] : null;
            if (field != null && field.DeclaredAccessibility == Accessibility.Private && field.IsStatic && field.IsReadOnly &&
                field.Type is INamedTypeSymbol fieldType && SymbolEqualityComparer.Default.Equals(fieldType.OriginalDefinition, ObjectPool) &&
                fieldType.TypeArguments.Length == 1 && SymbolEqualityComparer.Default.Equals(fieldType.TypeArguments[0], args) &&
                !Attributes(args, MethodLocalOnlyMarker).IsEmpty)
            {
                _poolOwner = field;
            }

            var request = core.GetTypeByMetadataName("YLFramework.Core.LoadViewRequest`1");
            candidates = request?.GetMembers("_args").OfType<IFieldSymbol>().ToArray();
            field = candidates?.Length == 1 ? candidates[0] : null;
            if (request?.Arity == 1 && field != null && field.DeclaredAccessibility == Accessibility.Private && !field.IsStatic &&
                SymbolEqualityComparer.Default.Equals(field.Type, args))
            {
                _requestOwner = field;
            }

            // 只有核心 View 在当前 OnLoaded 调用栈内暂存参数，业务覆写不能赋值或扩展其生命周期。
            var properties = View?.GetMembers("LoadArgs").OfType<IPropertySymbol>().ToArray();
            var property = properties?.Length == 1 ? properties[0] : null;
            if (property != null && !property.IsStatic && !property.IsVirtual &&
                property.GetMethod?.DeclaredAccessibility == Accessibility.Protected &&
                property.SetMethod?.DeclaredAccessibility == Accessibility.Private &&
                SymbolEqualityComparer.Default.Equals(property.Type, args))
            {
                _viewArguments = property;
            }
        }

        internal static AnalyzerSymbols Create(Compilation compilation)
        {
            var candidates = new HashSet<IAssemblySymbol>(SymbolEqualityComparer.Default);
            if (compilation.Assembly.Name == "YLFramework.Runtime")
            {
                candidates.Add(compilation.Assembly);
            }

            foreach (var reference in compilation.References)
            {
                if (compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol assembly && assembly.Name == "YLFramework.Runtime")
                {
                    candidates.Add(assembly);
                }
            }

            return candidates.Count == 1 ? new AnalyzerSymbols(candidates.Single(), compilation) : null;
        }

        internal bool IsOwner(ISymbol member) => member is IFieldSymbol field &&
            (SymbolEqualityComparer.Default.Equals(field.OriginalDefinition, _poolOwner) ||
             SymbolEqualityComparer.Default.Equals(field.OriginalDefinition, _requestOwner)) ||
            member is IPropertySymbol property && SymbolEqualityComparer.Default.Equals(property.OriginalDefinition, _viewArguments);

        internal bool HasMarker(int markerIndex) => _markers[markerIndex] != null;

        internal (INamedTypeSymbol type, AttributeData attribute) Marked(
            ITypeSymbol type, int markerIndex, CancellationToken token)
        {
            foreach (var candidate in ClassTypes(type))
            {
                token.ThrowIfCancellationRequested();
                var effective = Attributes(candidate, markerIndex);
                if (effective.IsEmpty)
                {
                    continue;
                }

                for (var owner = candidate; owner != null; owner = owner.BaseType)
                {
                    token.ThrowIfCancellationRequested();
                    if (owner.GetAttributes().Any(a =>
                        SymbolEqualityComparer.Default.Equals(a.AttributeClass, _markers[markerIndex]) && !HasError(a)))
                    {
                        return (owner, effective[0]);
                    }
                }
            }
            return (null, null);
        }

        internal static IEnumerable<INamedTypeSymbol> ClassTypes(ITypeSymbol type)
        {
            var pending = new Stack<ITypeSymbol>();
            var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
            if (type != null)
            {
                pending.Push(type);
            }

            while (pending.Count != 0)
            {
                var current = pending.Pop();
                if (!seen.Add(current) || current.TypeKind == TypeKind.Error)
                {
                    continue;
                }

                if (current is ITypeParameterSymbol parameter)
                {
                    foreach (var constraint in parameter.ConstraintTypes)
                    {
                        if (constraint.TypeKind == TypeKind.Class || constraint.TypeKind == TypeKind.TypeParameter)
                        {
                            pending.Push(constraint);
                        }
                    }
                }
                else if (current is INamedTypeSymbol named)
                {
                    yield return named;
                }
            }
        }

        internal ImmutableArray<AttributeData> Attributes(ISymbol symbol, int markerIndex)
        {
            if (symbol == null || !HasMarker(markerIndex))
            {
                return ImmutableArray<AttributeData>.Empty;
            }

            if (symbol is IMethodSymbol method)
            {
                symbol = (method.ReducedFrom ?? method).OriginalDefinition;
            }

            return _attributes[markerIndex].GetOrAdd(symbol, key =>
            {
                var result = ImmutableArray.CreateBuilder<AttributeData>();
                for (var current = key; current != null; current = Parent(current))
                {
                    result.AddRange(current.GetAttributes().Where(a =>
                        SymbolEqualityComparer.Default.Equals(a.AttributeClass, _markers[markerIndex]) && !HasError(a)));
                    // WarnInClasses 可以累积多层约束；其余继承标记只取最近的一层。
                    if (!_inherited[markerIndex] || (markerIndex != WarnInClassesMarker && result.Count != 0))
                    {
                        break;
                    }
                }
                return result.ToImmutable();
            });
        }

        private static ISymbol Parent(ISymbol symbol)
            => symbol is IMethodSymbol method ? method.OverriddenMethod : (symbol as INamedTypeSymbol)?.BaseType;

        internal static bool HasError(AttributeData attribute) => attribute.ConstructorArguments.Any(Error);
        private static bool Error(TypedConstant constant)
            => constant.Kind == TypedConstantKind.Error || (constant.Kind == TypedConstantKind.Array && !constant.IsNull && constant.Values.Any(Error));

        internal ImmutableArray<string> Strings(AttributeData attribute)
            => _strings.GetOrAdd(attribute, a => a.ConstructorArguments.SelectMany(Flatten).Select(v => v.Value as string)
                .Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.Ordinal).ToImmutableArray());

        internal static IEnumerable<TypedConstant> Flatten(TypedConstant constant)
        {
            if (constant.Kind == TypedConstantKind.Array)
            {
                if (!constant.IsNull)
                {
                    foreach (var value in constant.Values)
                    {
                        foreach (var leaf in Flatten(value))
                        {
                            yield return leaf;
                        }
                    }
                }
            }
            else
            {
                yield return constant;
            }
        }

        internal static IEnumerable<INamedTypeSymbol> Types(AttributeData attribute)
            => attribute.ConstructorArguments.SelectMany(Flatten).Where(v => v.Kind == TypedConstantKind.Type)
                .Select(v => v.Value).OfType<INamedTypeSymbol>();

        internal static bool Matches(ITypeSymbol type, INamedTypeSymbol target)
        {
            if (type == null || type.TypeKind == TypeKind.Error || target.TypeKind == TypeKind.Error)
            {
                return false;
            }

            bool Same(INamedTypeSymbol candidate) => candidate != null && SymbolEqualityComparer.Default.Equals(
                target.IsUnboundGenericType ? candidate.OriginalDefinition : candidate,
                target.IsUnboundGenericType ? target.OriginalDefinition : target);
            for (var current = type as INamedTypeSymbol; current != null; current = current.BaseType)
            {
                if (Same(current))
                {
                    return true;
                }
            }

            return type.AllInterfaces.Any(Same);
        }

        internal static string Display(ISymbol symbol) => symbol?.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat) ?? "<未知>";
        internal string Reason(AttributeData attribute) => string.Join("；", Strings(attribute));
    }
}
