using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers;

/// <summary>
/// <c>VER010</c> (#366), information only: a <c>[Verifiable]</c> type with an <c>[Invariant]</c> rule of which a value can
/// exist that its construction check never passed (<see cref="RuledShape"/>). <c>RuledFormCodeFixProvider</c> writes the
/// constructor form.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RuledFormAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [VerifiableDescriptors.RuleNotCheckedWhenBuilt];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(Analyze, SymbolKind.NamedType);
    }

    private static void Analyze(SymbolAnalysisContext ctx)
    {
        var type = (INamedTypeSymbol)ctx.Symbol;
        if (!CanHaveTheForm(type) || !RuledShape.HasAProvedRule(ctx.Compilation, type) ||
            type.DeclaringSyntaxReferences[0].GetSyntax(ctx.CancellationToken) is not TypeDeclarationSyntax declaration)
        {
            return;
        }

        var reasons = Reasons(ctx.Compilation, type, ctx.CancellationToken);
        if (!reasons.IsEmpty)
        {
            ctx.ReportDiagnostic(Diagnostic.Create(
                VerifiableDescriptors.RuleNotCheckedWhenBuilt,
                declaration.Identifier.GetLocation(),
                $"A value of `{type.Name}` can exist that breaks its `[Invariant]` rule, since unproved code can build or change " +
                $"it without the check: {string.Join("; ", reasons.Select(r => r.Text))}. (A quick fix writes the constructor where it is safe to.)"));
        }
    }

    /// <summary>What <c>VER010</c> says of <paramref name="type"/>: its shape, and why no check can be written in it.</summary>
    internal static ImmutableArray<ShapeReason> Reasons(Compilation compilation, INamedTypeSymbol type, CancellationToken cancellationToken)
    {
        var reasons = RuledShape.Of(compilation, type, cancellationToken).Reasons;
        return EntryGuardEmitter.HolderProblem(type, requirePartial: false) is { } problem
            ? reasons.Insert(0, new ShapeReason(ShapeReasonKind.NoCheckCanBeWritten, problem, Refuses: true))
            : reasons;
    }

    /// <summary>A class or struct of the author's own that can be built, and is no alias, which checks its own constructor.</summary>
    private static bool CanHaveTheForm(INamedTypeSymbol type) =>
        type is { TypeKind: TypeKind.Class or TypeKind.Struct, IsStatic: false, IsAbstract: false, DeclaringSyntaxReferences.IsEmpty: false } &&
        !VerifiableSymbolHelpers.IsGeneratedByVerifiableGenerators(type) &&
        !SmtTypeSystem.TryGetConstrainedUnderlying(type, out _);
}
