using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Core;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// Roslyn <see cref="DiagnosticSuppressor"/> that suppresses redundant C# nullable warnings
/// (<c>CS8602</c> / <c>CS8604</c>) inside <c>[Verifiable]</c> methods whenever Z3 formally proves
/// the flagged expression is non-null along every reaching path (e.g., via <c>Spec.Requires</c>
/// or <c>[Invariant]</c>).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class VerifiableNullabilitySuppressor : DiagnosticSuppressor
{
    internal static readonly SuppressionDescriptor DereferenceProvedNonNull = new(
        id: "VER_SUP001",
        suppressedDiagnosticId: "CS8602",
        justification: "Expression is formally proved non-null by Verifiable.NET Z3 SMT verification.");

    internal static readonly SuppressionDescriptor ArgumentProvedNonNull = new(
        id: "VER_SUP002",
        suppressedDiagnosticId: "CS8604",
        justification: "Argument is formally proved non-null by Verifiable.NET Z3 SMT verification.");

    /// <inheritdoc />
    public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions { get; } =
        [DereferenceProvedNonNull, ArgumentProvedNonNull];

    /// <inheritdoc />
    public override void ReportSuppressions(SuppressionAnalysisContext context)
    {
        var globalOptions = context.Options.AnalyzerConfigOptionsProvider.GlobalOptions;
        globalOptions.TryGetValue("build_property.VerifiableZ3Path", out string? msbuildZ3Path);
        globalOptions.TryGetValue("build_property.VerifiableCacheDir", out string? msbuildCacheDir);
        globalOptions.TryGetValue("build_property.DesignTimeBuild", out var designTimeVal);
        globalOptions.TryGetValue("build_property.VerifiableIdeLiveProving", out var ideLiveProvingVal);
        var cacheOnly =
            (designTimeVal == "1" || string.Equals(designTimeVal, "true", System.StringComparison.OrdinalIgnoreCase)) &&
            string.Equals(ideLiveProvingVal, "cache-only", System.StringComparison.OrdinalIgnoreCase);

        var closedEnums = false;
        if (globalOptions.TryGetValue("build_property.VerifiableClosedEnums", out var closedEnumsVal) &&
            (closedEnumsVal == "1" || string.Equals(closedEnumsVal, "true", System.StringComparison.OrdinalIgnoreCase)))
        {
            closedEnums = true;
        }

        var globalNonDefaultImmArr = false;
        if (globalOptions.TryGetValue("build_property.VerifiableNonDefaultImmutableArrays", out var nonDefaultVal) &&
            (nonDefaultVal == "1" || string.Equals(nonDefaultVal, "true", System.StringComparison.OrdinalIgnoreCase)))
        {
            globalNonDefaultImmArr = true;
        }

        foreach (var diagnostic in context.ReportedDiagnostics)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var descriptor = diagnostic.Id switch
            {
                "CS8602" => DereferenceProvedNonNull,
                "CS8604" => ArgumentProvedNonNull,
                _ => null
            };
            if (descriptor is null) continue;

            var loc = diagnostic.Location;
            if (!loc.IsInSource || loc.SourceTree is null) continue;

            var root = loc.SourceTree.GetRoot(context.CancellationToken);
            var node = root.FindNode(loc.SourceSpan, getInnermostNodeForTie: true);
            var methodDecl = node.FirstAncestorOrSelf<MethodDeclarationSyntax>();
            if (methodDecl is null) continue;

            var semanticModel = context.GetSemanticModel(loc.SourceTree);
            if (semanticModel.GetDeclaredSymbol(methodDecl, context.CancellationToken) is not IMethodSymbol method)
            {
                continue;
            }

            if (!InvariantViewCheck.ProvedByThisBuild(method, context.Compilation.Assembly) ||
                VerifiableSymbolHelpers.IsSynthesizedRecordMember(method) ||
                VerifiableSymbolHelpers.IsGeneratedByVerifiableGenerators(method) ||
                VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.PureAxiomAttr) ||
                VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.GhostAttr))
            {
                continue;
            }

            var bodyOp = semanticModel.GetOperation(methodDecl, context.CancellationToken);
            var cfg = bodyOp switch
            {
                IMethodBodyOperation mbo => ControlFlowGraph.Create(mbo),
                IBlockOperation blk => ControlFlowGraph.Create(blk),
                _ => null
            };
            if (cfg is null || bodyOp is null) continue;

            var nonDefaultImmArr = globalNonDefaultImmArr;
            if (context.Options.AnalyzerConfigOptionsProvider.GetOptions(loc.SourceTree)
                    .TryGetValue("verifiable.non_default_immutable_arrays", out var treeNonDefault) &&
                !string.IsNullOrWhiteSpace(treeNonDefault))
            {
                nonDefaultImmArr =
                    treeNonDefault == "1" || string.Equals(treeNonDefault, "true", System.StringComparison.OrdinalIgnoreCase);
            }

            var lowerer = new CfgSsaLowerer(
                context.Compilation,
                method,
                closedEnums: closedEnums,
                nonDefaultImmutableArrays: nonDefaultImmArr);
            var outcome = lowerer.LowerNonNullChecks(cfg, [bodyOp], loc.SourceSpan);

            // Fail closed: require at least one lowered check of the flagged expression and zero lowering errors.
            if (outcome.Errors.Count > 0 || !outcome.Obligations.Any(ob => ob.Kind == "NonNullCheck"))
            {
                continue;
            }

            // The non-null goal is proved under the method's premises: a loop invariant, a callee's guarantee, the
            // preconditions. They justify it only if the analyzer's own proof of the method holds: every obligation
            // (the invariant on entry, the callee's precondition) proved, and premises that are not contradictory (#150).
            if (VerifiableSmtAnalyzer.ProvesWithoutVacuity(
                    lowerer,
                    outcome.Obligations,
                    msbuildZ3Path,
                    loc.SourceTree.FilePath,
                    msbuildCacheDir,
                    context.CancellationToken,
                    cacheOnly))
            {
                context.ReportSuppression(Suppression.Create(descriptor, diagnostic));
            }
        }
    }
}
