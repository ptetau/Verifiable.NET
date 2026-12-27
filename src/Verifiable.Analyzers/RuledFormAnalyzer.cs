using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers;

/// <summary>
/// <c>VER010</c> (#366): a type with an <c>[Invariant]</c> rule of which a value can exist that its construction check
/// never passed (<see cref="RuledShape"/>). It is an error where a reason <see cref="ShapeReason.Refuses"/> (a warning in
/// <c>[VerifiableCandidate]</c> code), and information where each reason only keeps the walk at entry: a member no rule
/// reads stays free. <c>RuledFormCodeFixProvider</c> writes the constructor form.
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
        if (!CanHaveTheForm(type))
        {
            return;
        }

        var proved = RuledShape.HasAProvedRule(ctx.Compilation, type);
        var candidate = VerifiableSymbolHelpers.IsCandidate(type);
        if (!proved && !(candidate && SmtTypeSystem.GetInvariantMembers(type).Any(VerifiableSymbolHelpers.IsCandidate)) ||
            type.DeclaringSyntaxReferences[0].GetSyntax(ctx.CancellationToken) is not TypeDeclarationSyntax declaration)
        {
            return;
        }

        var reasons = Reasons(ctx.Compilation, type, ctx.CancellationToken);
        var refusing = reasons.RemoveAll(r => !r.Refuses);
        if (!refusing.IsEmpty)
        {
            Report(ctx, declaration, type, refusing, candidate ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error);
        }
        else if (proved && !reasons.IsEmpty)
        {
            Report(ctx, declaration, type, reasons, DiagnosticSeverity.Info);
        }
    }

    private static void Report(SymbolAnalysisContext ctx, TypeDeclarationSyntax declaration, INamedTypeSymbol type,
        ImmutableArray<ShapeReason> reasons, DiagnosticSeverity severity)
    {
        // The check is a class the generator adds to the type, so every form needs this too.
        var partial = EntryGuardEmitter.HolderProblem(type) is not null && EntryGuardEmitter.HolderProblem(type, requirePartial: false) is null
            ? $" Declare `{type.Name}`, and each type it is in, `partial`."
            : "";
        var message = $"A value of `{type.Name}` can exist that breaks its `[Invariant]` rule, since unproved code can build or change " +
            $"it without the check: {string.Join("; ", reasons.Select(r => r.Text))}.{partial}" +
            (severity == DiagnosticSeverity.Error && HasAQuickFix(type, reasons) ? " (A quick fix writes this where it cannot change what the code does.)" : "");
        ctx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.RuleNotCheckedWhenBuilt, declaration.Identifier.GetLocation(), severity,
            additionalLocations: null, properties: null, message));
    }

    /// <summary>
    /// Whether <c>RuledFormCodeFixProvider</c> writes what every one of <paramref name="reasons"/> asks. It never does for
    /// a class with a base. It rewrites a positional record; to a constructor the type declares it only adds the check.
    /// </summary>
    private static bool HasAQuickFix(INamedTypeSymbol type, ImmutableArray<ShapeReason> reasons)
    {
        if (type.BaseType is { SpecialType: not (SpecialType.System_Object or SpecialType.System_ValueType) })
        {
            return false;
        }

        var positional = type.IsRecord && reasons.Any(r => r.Kind == ShapeReasonKind.PositionalConstructor);
        return reasons.All(r => r.Kind is ShapeReasonKind.NoTrailingCheck or ShapeReasonKind.NotSealed ||
            positional && r.Kind is ShapeReasonKind.PositionalConstructor or ShapeReasonKind.ReadMemberSettable or
                ShapeReasonKind.StructWithoutJsonConstructor);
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
