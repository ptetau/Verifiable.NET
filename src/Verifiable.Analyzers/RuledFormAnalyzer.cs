using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers.Smt;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// <c>VER010</c> (#366), information only: a <c>[Verifiable]</c> type with an <c>[Invariant]</c> rule that does not check it
/// in its constructors, so a value unproved code builds is not checked. <c>RuledFormCodeFixProvider</c> writes the form.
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
        if (WhyNotInForm(ctx.Compilation, type, ctx.CancellationToken) is not { } why ||
            type.DeclaringSyntaxReferences[0].GetSyntax(ctx.CancellationToken) is not TypeDeclarationSyntax declaration)
        {
            return;
        }

        ctx.ReportDiagnostic(Diagnostic.Create(
            VerifiableDescriptors.RuleNotCheckedWhenBuilt,
            declaration.Identifier.GetLocation(),
            $"The `[Invariant]` rule of `{type.Name}` is not checked when unproved code builds the value: {why}. " +
            "Write an explicit constructor that ends with `VerifiableEntry.Built(this);` (a quick fix writes it where it is safe to)."));
    }

    /// <summary>A class or struct of the author's own that can be built, and is no alias, which checks its own constructor.</summary>
    private static bool CanHaveTheForm(INamedTypeSymbol type) =>
        type is { TypeKind: TypeKind.Class or TypeKind.Struct, IsStatic: false, IsAbstract: false, DeclaringSyntaxReferences.IsEmpty: false } &&
        !VerifiableSymbolHelpers.IsGeneratedByVerifiableGenerators(type) &&
        !SmtTypeSystem.TryGetConstrainedUnderlying(type, out _);

    /// <summary>Whether the type has a rule this build proves.</summary>
    private static bool HasAProvedRule(Compilation compilation, INamedTypeSymbol type)
    {
        var context = TrustContext.ForBuild(compilation.Assembly, isRecorded: static (_, _) => false);
        return SmtTypeSystem.GetInvariantMembers(type).Any(rule => TrustClassifier.Classify(rule, context) == TrustClass.ProvedHere);
    }

    /// <summary>
    /// Why <paramref name="type"/> has a rule that its constructors do not check, or null when they do, or when there is no
    /// construction check for it: an alias checks its own, and an abstract or static type is never built by itself. A missing
    /// <see langword="partial"/> does not excuse a type: it can be added.
    /// </summary>
    internal static string? WhyNotInForm(Compilation compilation, INamedTypeSymbol type, CancellationToken cancellationToken)
    {
        if (!CanHaveTheForm(type) || !HasAProvedRule(compilation, type) || EntryGuardEmitter.HolderProblem(type, requirePartial: false) is not null)
        {
            return null;
        }

        var declared = type.InstanceConstructors.Where(c => !c.IsImplicitlyDeclared).ToList();
        if (declared.Exists(c => c.DeclaringSyntaxReferences.Any(r => r.GetSyntax(cancellationToken) is TypeDeclarationSyntax)))
        {
            return type.IsRecord ? "it is a positional record" : "it has a primary constructor";
        }

        if (declared.Count == 0)
        {
            return "it declares no constructor";
        }

        return declared.Exists(c => ConstructionChecks.Of(compilation, c, cancellationToken) == ConstructionCheckRun.None)
            ? "a constructor does not end with the check"
            : null;
    }
}
