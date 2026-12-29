using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Verifiable.Analyzers;

/// <summary>
/// The gatekeeper's rule on types that do not say what they hold (decision 0019): <c>VER006</c> where verified code declares a
/// value of an <see cref="OpenTypes">open type</see> or makes one in a body.
/// </summary>
internal static class OpenTypeRule
{
    /// <summary>The kind of <c>VER006</c> this rule reports.</summary>
    internal const string FixKind = "VER006_OpenType";

    internal static void Register(AnalysisContext context)
    {
        context.RegisterSymbolAction(AnalyzeDeclaration, SymbolKind.Property, SymbolKind.Field, SymbolKind.Method);
        context.RegisterOperationBlockAction(AnalyzeBody);
    }

    private static void AnalyzeDeclaration(SymbolAnalysisContext context)
    {
        if (!IsChecked(context.Symbol, out var isCandidate))
        {
            return;
        }

        foreach (var (type, declared) in DeclaredBy(context.Symbol))
        {
            // A mutable collection has an error of its own (VER002), which says what to use instead.
            if (!VerifiableSymbolHelpers.IsMutableCollectionType(type, out _) && OpenTypes.FirstIn(type, written: true) is { } open)
            {
                Report(context.ReportDiagnostic, open, declared.Locations.FirstOrDefault() ?? Location.None, isCandidate);
            }
        }
    }

    /// <summary>The types a member declares, each with what it is declared for. An accessor's are its property's.</summary>
    private static ImmutableArray<(ITypeSymbol Type, ISymbol Declared)> DeclaredBy(ISymbol member) => member switch
    {
        // A positional record's property is declared by the constructor's parameter.
        IPropertySymbol property when property.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is ParameterSyntax) => [],
        IPropertySymbol property => [(property.Type, property), .. property.Parameters.Select(p => (p.Type, (ISymbol)p))],
        IFieldSymbol field => [(field.Type, field)],
        IMethodSymbol { AssociatedSymbol: null } method => [(method.ReturnType, method), .. method.Parameters.Select(p => (p.Type, (ISymbol)p))],
        _ => [],
    };

    private static void AnalyzeBody(OperationBlockAnalysisContext context)
    {
        if (!IsChecked(context.OwningSymbol, out var isCandidate))
        {
            return;
        }

        // One report per body for each open type, as one change often removes them all. Attribute arguments are constants.
        var uses = context.OperationBlocks
            .Where(block => block.Kind != OperationKind.Attribute && !block.Syntax.AncestorsAndSelf().OfType<AttributeSyntax>().Any())
            .SelectMany(OpenTypes.InBody)
            .GroupBy(use => use.Open, SymbolEqualityComparer.Default);
        foreach (var use in uses.Select(sameType => sameType.First()))
        {
            Report(context.ReportDiagnostic, use.Open, use.At.GetLocation(), isCandidate);
        }
    }

    /// <summary>Whether the rule looks at <paramref name="member"/>: the gatekeeper's own scope.</summary>
    private static bool IsChecked(ISymbol member, out bool isCandidate)
    {
        var scope = VerifiableSymbolHelpers.GetScope(member);
        isCandidate = scope == VerificationScope.Candidate;
        return scope != VerificationScope.None && !member.IsImplicitlyDeclared && !IsLeftOut(member);
    }

    private static bool IsLeftOut(ISymbol member) =>
        VerifiableSymbolHelpers.IsExemptGeneratedCode(member) ||
        VerifiableSymbolHelpers.HasAttribute(member, member is IMethodSymbol ? VerifiableSymbolHelpers.PureAxiomAttr : VerifiableSymbolHelpers.GhostAttr);

    private static void Report(Action<Diagnostic> report, ITypeSymbol open, Location location, bool isCandidate) =>
        report(VerifiableDescriptors.CreateScoped(
            VerifiableDescriptors.UnverifiedCallOrDynamic,
            location,
            isCandidate,
            ImmutableDictionary<string, string?>.Empty.Add("FixKind", FixKind),
            open.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
            OpenTypes.FixFor(open)));

    /// <summary>The message: <paramref name="args"/> holds the type and what to write instead.</summary>
    internal static string Format(Location location, string open, object?[] args) =>
        ElmDiagnosticFormatter.Format(
            "OPEN TYPE",
            location,
            $"The type `{open}` does not say what it holds, so a value in a `[Verifiable]` cage cannot have it.",
            spirit: "Such a value can be of any type, also one that nobody proved. Every type in verified code names what its values are.",
            fixHint: args[1]?.ToString());
}
