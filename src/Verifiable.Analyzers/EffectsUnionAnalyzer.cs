using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Verifiable.Analyzers;

/// <summary>
/// Requirement R10: the union of effects that <c>EffectsGenerator</c> emits for an <c>[Effects]</c> interface is
/// closed, so the shell's <c>Handle</c> covers every case. C# requires a record's copy constructor to be protected,
/// so code in the same project could still derive from the union through it; that is VER209. (Other assemblies
/// cannot: the union has a <c>private protected abstract</c> member.)
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class EffectsUnionAnalyzer : DiagnosticAnalyzer
{
    private const string GeneratorTool = "Verifiable.Generators.EffectsGenerator";

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(VerifiableDescriptors.EffectsUnionNotClosed);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        // Generated-looking files are analysed too (#84): a `*.g.cs` name or an auto-generated header must not hide a
        // derived type. The generated cases themselves pass the check below (they are nested in the union).
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(Analyze, SymbolKind.NamedType);
    }

    private static void Analyze(SymbolAnalysisContext ctx)
    {
        var type = (INamedTypeSymbol)ctx.Symbol;
        for (var b = type.BaseType; b is not null; b = b.BaseType)
        {
            if (!IsEffectsUnion(b)) continue;
            // The generated cases are nested in the union itself (and sealed, so nothing derives from them).
            if (SymbolEqualityComparer.Default.Equals(type.ContainingType, b) && type.BaseType is { } direct && SymbolEqualityComparer.Default.Equals(direct, b)) return;
            ctx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.EffectsUnionNotClosed, type.Locations.FirstOrDefault() ?? Location.None,
                ImmutableDictionary<string, string?>.Empty.Add("Symbol", type.Name),
                $"`{type.Name}` derives from the effects union `{b.Name}`, which is closed: the shell's Handle would not know it. Add an effect to the [Effects] interface instead."));
            return;
        }
    }

    private static bool IsEffectsUnion(INamedTypeSymbol type) =>
        type.IsRecord && type.IsAbstract && type.GetAttributes().Any(a =>
            a.AttributeClass?.ToDisplayString() == "System.CodeDom.Compiler.GeneratedCodeAttribute" &&
            a.ConstructorArguments.Length > 0 && a.ConstructorArguments[0].Value as string == GeneratorTool);
}
