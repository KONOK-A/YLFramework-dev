using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using YLFramework.Editor.Core.Analyzers;

namespace YLFramework.Analyzers
{
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class CoreUsageAnalyzer : DiagnosticAnalyzer
    {
        internal static readonly ImmutableArray<DiagnosticDescriptor> Rules = AnalyzerRuleCatalog.Rules.Select(rule =>
            new DiagnosticDescriptor(rule.Id, rule.Title, "{0}", rule.Category,
                DiagnosticSeverity.Warning, true, description: rule.Description)).ToImmutableArray();

        // 诊断目录按 YL 编号排列。将目录位置集中在这里，检查代码只引用自己报告的诊断。
        internal static DiagnosticDescriptor MustCallBaseRule => Rules[0];
        internal static DiagnosticDescriptor RestrictedCallRule => Rules[1];
        internal static DiagnosticDescriptor WarnInClassesRule => Rules[2];
        internal static DiagnosticDescriptor DisableNewRule => Rules[3];
        internal static DiagnosticDescriptor MethodLocalOnlyRule => Rules[4];
        internal static DiagnosticDescriptor ProtectedHierarchyRule => Rules[5];
        internal static DiagnosticDescriptor ViewLifecycleRule => Rules[6];
        internal static DiagnosticDescriptor InvalidInjectionRule => Rules[7];
        internal static DiagnosticDescriptor PanelLoadingRule => Rules[8];
        internal static DiagnosticDescriptor AudioRequestYieldRule => Rules[9];
        internal static DiagnosticDescriptor DiscardedPoolLeaseRule => Rules[10];

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => Rules;

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(start =>
            {
                var symbols = AnalyzerSymbols.Create(start.Compilation);
                if (symbols == null)
                {
                    return;
                }

                if (symbols.View != null)
                {
                    start.RegisterSymbolAction(c => ViewLifecycleRules.Message(c, symbols), SymbolKind.Method);
                }

                if (symbols.Inject != null)
                {
                    start.RegisterSymbolAction(c => InjectionRules.Member(c, symbols), SymbolKind.Field, SymbolKind.Property);
                    start.RegisterSymbolAction(c => InjectionRules.BackingFields(c, symbols), SymbolKind.NamedType);
                    start.RegisterSyntaxNodeAction(c => InjectionRules.EventFields(c, symbols), SyntaxKind.EventFieldDeclaration);
                }

                if (symbols.Module != null && symbols.PanelBase != null)
                {
                    start.RegisterOperationAction(c => PanelLoadingRules.Invocation(c, symbols), OperationKind.Invocation);
                }

                if (symbols.AudioRequest != null)
                {
                    start.RegisterSyntaxNodeAction(c => AudioRules.Yield(c, symbols), SyntaxKind.YieldReturnStatement);
                }

                if (symbols.PoolRents.Count != 0)
                {
                    start.RegisterOperationAction(c => PoolRules.Invocation(c, symbols), OperationKind.Invocation);
                }

                if (symbols.HasMarker(AnalyzerSymbols.MustCallBaseMarker))
                {
                    start.RegisterSyntaxNodeAction(c => CallRules.MustCallBase(c, symbols), SyntaxKind.MethodDeclaration);
                }

                if (symbols.HasMarker(AnalyzerSymbols.RestrictedCallMarker) ||
                    symbols.HasMarker(AnalyzerSymbols.WarnInClassesMarker))
                {
                    start.RegisterOperationAction(c => CallRules.Invocation(c, symbols), OperationKind.Invocation);
                }

                if (symbols.HasMarker(AnalyzerSymbols.DisableNewMarker))
                {
                    start.RegisterOperationAction(c => OwnershipRules.Creation(c, symbols), OperationKind.ObjectCreation, OperationKind.TypeParameterObjectCreation);
                }

                if (symbols.HasMarker(AnalyzerSymbols.MethodLocalOnlyMarker))
                {
                    var storage = new StorageModel(symbols);
                    start.RegisterSymbolAction(c => OwnershipRules.Member(c, symbols, storage), SymbolKind.Field, SymbolKind.Property);
                    start.RegisterSyntaxNodeAction(c => OwnershipRules.RecordParameter(c, symbols, storage), SyntaxKind.Parameter);
                }
                if (symbols.HasMarker(AnalyzerSymbols.ProtectedHierarchyMarker))
                {
                    start.RegisterOperationAction(c => ProtectionRules.Write(c, symbols), OperationKind.SimpleAssignment,
                        OperationKind.CompoundAssignment, OperationKind.CoalesceAssignment, OperationKind.Increment,
                        OperationKind.Decrement, OperationKind.DeconstructionAssignment, OperationKind.Argument);
                    start.RegisterSyntaxNodeAction(c => ProtectionRules.Reference(c, symbols), SyntaxKind.RefExpression);
                }
            });
        }
    }
}
