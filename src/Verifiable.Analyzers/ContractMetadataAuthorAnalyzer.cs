using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Verifiable.Analyzers;

/// <summary>
/// Reports <c>VER108</c> on a <c>[VerifiableContractMetadata]</c> written in source rather than by the Verifiable
/// generators (#250). Other assemblies believe these entries: a hand-written one could say a member's code was checked,
/// or give it a contract it does not keep. Without the analyzers nothing reports it, and the generators then record
/// nothing as checked and leave out the <c>CheckedBuild</c> entry (<c>VerifiedBuildGenerator</c>); a build that writes
/// every entry by hand and leaves the analyzers out is a trust boundary (docs/trusted-core.md).
/// An attribute in a file at a Verifiable generator's output path with a valid stamp is not reported here: the
/// analyzers see generated files too and cannot tell such a file from one a generator wrote. A file written by hand
/// there is <c>VerifiedBuildGenerator</c>'s to report (also <c>VER108</c>), since a generator sees only the source.
/// It also reports (<c>VER108</c>, #339) a <c>[TypeAlias]</c>/<c>[Refined]</c> struct with a part another source generator
/// added, which the Verifiable generator that completes it, and records it for other assemblies, did not see; and (#348)
/// any type the metadata generator wrote <c>Equality</c>, <c>Copy</c>, <c>Deconstruct</c> or <c>Construct</c> entries for,
/// with a part that may shape its state which that generator did not see.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ContractMetadataAuthorAnalyzer : DiagnosticAnalyzer
{
    // By name, not by assembly (#250): this only reports, and a look-alike written by hand is reported too.
    private const string AttributeName = "Verifiable.Contracts.VerifiableContractMetadataAttribute";

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [VerifiableDescriptors.HandWrittenContractMetadata, VerifiableDescriptors.ConstrainedStructPartNotSeenByGenerator,
         VerifiableDescriptors.TypeStatePartNotSeenByGenerator];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationAction(static ctx =>
        {
            foreach (var attribute in ctx.Compilation.Assembly.GetAttributes())
            {
                if (!string.Equals(attribute.AttributeClass?.ToDisplayString(), AttributeName, StringComparison.Ordinal) ||
                    attribute.ApplicationSyntaxReference is not { } reference ||
                    VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(reference.SyntaxTree) ||
                    VerifiableSymbolHelpers.IsVerifiedBuildOutput(reference.SyntaxTree))
                {
                    continue;
                }

                ctx.ReportDiagnostic(Diagnostic.Create(
                    VerifiableDescriptors.HandWrittenContractMetadata,
                    Location.Create(reference.SyntaxTree, reference.Span)));
            }

            ReportUnseenStateParts(ctx);
        });
        context.RegisterSymbolAction(static ctx => ReportUnseenParts(ctx), SymbolKind.NamedType);
    }

    /// <summary>The kinds of entry that describe a type's state and construction as the metadata generator saw it (#348).</summary>
    private static bool IsStateEntryKind(string? kind) => kind is "Equality" or "Copy" or "Deconstruct" or "Construct";

    /// <summary>
    /// Reports each type of this assembly that the Verifiable generators wrote <c>Equality</c>, <c>Copy</c>,
    /// <c>Deconstruct</c> or <c>Construct</c> entries for, with a part that may shape its state which the metadata
    /// generator did not see (#348, <see cref="Verifiable.Shared.GeneratedCodeExemptions.UnseenStatePartsReason"/>): another
    /// generator's output may add a field the compiler's <c>Equals</c> compares, or an initializer a constructor runs.
    /// </summary>
    private static void ReportUnseenStateParts(CompilationAnalysisContext ctx)
    {
        var compilation = ctx.Compilation;
        var seen = new Dictionary<string, int?>(StringComparer.Ordinal);
        foreach (var tree in compilation.SyntaxTrees)
        {
            if (!VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(tree))
            {
                continue;
            }

            foreach (var (typeId, count) in Verifiable.Shared.GeneratedCodeExemptions.StatePartsLines(tree.GetText(ctx.CancellationToken).ToString()))
            {
                // Two lines for one type that disagree count as none (fail closed).
                seen[typeId] = seen.TryGetValue(typeId, out var earlier) && earlier != count ? null : count;
            }
        }

        foreach (var type in TypesWithStateEntries(compilation))
        {
            int? count = null;
            if (type.GetDocumentationCommentId() is { } typeId && !seen.TryGetValue(typeId, out count) && VerifiableSymbolHelpers.IsConstrainedStruct(type))
            {
                // A constrained struct's Equality entry is written with its template, whose own line ReportUnseenParts checks.
                continue;
            }

            if (Verifiable.Shared.GeneratedCodeExemptions.UnseenStatePartsReason(type, count, VerifiableSymbolHelpers.IsVerifiableGeneratorOutput, ctx.CancellationToken) is not { } reason)
            {
                continue;
            }

            var location = type.DeclaringSyntaxReferences
                .FirstOrDefault(r => !VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(r.SyntaxTree)) is { } part
                ? Location.Create(part.SyntaxTree, part.Span)
                : type.Locations.FirstOrDefault() ?? Location.None;
            ctx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.TypeStatePartNotSeenByGenerator, location, reason));
        }
    }

    /// <summary>The member id of <paramref name="attribute"/> when it is a state entry (<see cref="IsStateEntryKind"/>) a Verifiable generator wrote, or null.</summary>
    private static string? StateEntryId(AttributeData attribute)
    {
        if (!string.Equals(attribute.AttributeClass?.ToDisplayString(), AttributeName, StringComparison.Ordinal) ||
            attribute.ConstructorArguments.Length < 2 ||
            !IsStateEntryKind(attribute.ConstructorArguments[1].Value as string))
        {
            return null;
        }

        return attribute.ApplicationSyntaxReference is { } reference && VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(reference.SyntaxTree)
            ? attribute.ConstructorArguments[0].Value as string
            : null;
    }

    /// <summary>The types of this assembly that an entry the Verifiable generators wrote describes the state or construction of (<see cref="IsStateEntryKind"/>).</summary>
    private static IEnumerable<INamedTypeSymbol> TypesWithStateEntries(Compilation compilation)
    {
        var types = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var attribute in compilation.Assembly.GetAttributes())
        {
            if (StateEntryId(attribute) is not { } id)
            {
                continue;
            }

            var type = DocumentationCommentId.GetFirstSymbolForDeclarationId(id, compilation) switch
            {
                INamedTypeSymbol named => named,
                IMethodSymbol method => method.ContainingType,
                _ => null,
            };
            if (type is not null && SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly))
            {
                types.Add(type);
            }
        }

        return types;
    }

    /// <summary>
    /// Reports a <c>[TypeAlias]</c>/<c>[Refined]</c> struct with a part its generator did not see (#339): another source
    /// generator's output, which the Verifiable generators never see, while this analyzer sees every part.
    /// </summary>
    private static void ReportUnseenParts(SymbolAnalysisContext ctx)
    {
        if (ctx.Symbol is not INamedTypeSymbol type || !VerifiableSymbolHelpers.IsConstrainedStruct(type) ||
            Verifiable.Shared.GeneratedCodeExemptions.UnseenPartsReason(type, VerifiableSymbolHelpers.IsConstrainedStructTemplateOutput, ctx.CancellationToken) is not { } reason)
        {
            return;
        }

        var location = type.DeclaringSyntaxReferences
            .FirstOrDefault(r => !VerifiableSymbolHelpers.IsConstrainedStructTemplateOutput(r.SyntaxTree)) is { } part
            ? Location.Create(part.SyntaxTree, part.Span)
            : type.Locations.FirstOrDefault() ?? Location.None;
        ctx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.ConstrainedStructPartNotSeenByGenerator, location, reason));
    }
}
