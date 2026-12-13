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
/// added, which the Verifiable generator that completes it, and records it for other assemblies, did not see.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ContractMetadataAuthorAnalyzer : DiagnosticAnalyzer
{
    // By name, not by assembly (#250): this only reports, and a look-alike written by hand is reported too.
    private const string AttributeName = "Verifiable.Contracts.VerifiableContractMetadataAttribute";

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [VerifiableDescriptors.HandWrittenContractMetadata, VerifiableDescriptors.ConstrainedStructPartNotSeenByGenerator];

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
        });
        context.RegisterSymbolAction(static ctx => ReportUnseenParts(ctx), SymbolKind.NamedType);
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
