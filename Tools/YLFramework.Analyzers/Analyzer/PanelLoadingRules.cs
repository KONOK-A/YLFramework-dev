using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace YLFramework.Analyzers
{
    internal static class PanelLoadingRules
    {
        internal static void Invocation(OperationAnalysisContext context, AnalyzerSymbols symbols)
        {
            var invocation = (IInvocationOperation)context.Operation;
            var method = invocation.TargetMethod;
            if (method.Arity != 1 || !SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.Module))
            {
                return;
            }
            var replacement = method.Name switch
            {
                "LoadView" => "OpenPanel",
                "LoadViewAsync" => "OpenPanelAsync",
                "AttachView" => "AttachPanel",
                _ => null
            };
            if (replacement == null)
            {
                return;
            }

            foreach (var type in AnalyzerSymbols.ClassTypes(method.TypeArguments[0]))
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                if (!AnalyzerSymbols.Matches(type, symbols.PanelBase))
                {
                    continue;
                }

                var guidance = method.Name == "AttachView" ? "原位挂载使用实际祖先 UI 根。" : "打开窗口时可显式选择 UI 根。";
                context.ReportDiagnostic(Diagnostic.Create(CoreUsageAnalyzer.PanelLoadingRule, invocation.Syntax.GetLocation(),
                    $"{AnalyzerSymbols.Display(method.TypeArguments[0])} 是窗口，请使用 Module.{replacement}。{guidance}"));
                return;
            }
        }
    }
}
