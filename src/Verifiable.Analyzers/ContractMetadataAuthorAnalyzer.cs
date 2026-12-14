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
/// any member whose entries the metadata generator wrote differently from what the whole compilation, other generators'
/// output included, gives; and (#354, #355) any file at a Verifiable generator's output path that is not what that
/// generator writes for the whole compilation (<see cref="GeneratorOutputReplay"/>).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ContractMetadataAuthorAnalyzer : DiagnosticAnalyzer
{
    // By name, not by assembly (#250): this only reports, and a look-alike written by hand is reported too.
    private const string AttributeName = "Verifiable.Contracts.VerifiableContractMetadataAttribute";

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [VerifiableDescriptors.HandWrittenContractMetadata, VerifiableDescriptors.ConstrainedStructPartNotSeenByGenerator,
         VerifiableDescriptors.ContractMetadataNotSeenByGenerator, VerifiableDescriptors.GeneratorOutputNotReplayed];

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

            ReportReplayedMetadata(ctx);
            ReportReplayedOutput(ctx);
        });
        context.RegisterSymbolAction(static ctx => ReportUnseenParts(ctx), SymbolKind.NamedType);
    }

    /// <summary>
    /// Reports each member whose entries in <c>ContractMetadataGenerator</c>'s file are not the ones it gives for the whole
    /// compilation (#348, <see cref="MetadataReplay.Replay"/>): another generator's output changed what the project's code
    /// means, and the generator, which never sees that output, wrote entries other assemblies would believe.
    /// </summary>
    private static void ReportReplayedMetadata(CompilationAnalysisContext ctx)
    {
        foreach (var (memberId, kinds) in MetadataReplay.Replay(ctx.Compilation, ctx.CancellationToken))
        {
            var member = DocumentationCommentId.GetFirstSymbolForDeclarationId(memberId, ctx.Compilation);
            var location = member?.DeclaringSyntaxReferences
                .FirstOrDefault(r => !VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(r.SyntaxTree)) is { } part
                ? Location.Create(part.SyntaxTree, part.Span)
                : Location.None;
            ctx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.ContractMetadataNotSeenByGenerator, location,
                member?.ToDisplayString() ?? memberId, kinds));
        }
    }

    /// <summary>
    /// Reports each file at a Verifiable generator's output path that is not what the generator writes for the whole
    /// compilation (#354, #355, <see cref="GeneratorOutputReplay.Check"/>): another generator's output changed what it
    /// means, or another generator wrote it to pass as Verifiable's.
    /// </summary>
    private static void ReportReplayedOutput(CompilationAnalysisContext ctx)
    {
        foreach (var finding in GeneratorOutputReplay.Check(ctx.Compilation, ctx.CancellationToken))
        {
            ctx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.GeneratorOutputNotReplayed,
                Location.Create(finding.Tree, new Microsoft.CodeAnalysis.Text.TextSpan(0, 0)),
                finding.Tree.FilePath, finding.Generator, finding.Problem));
        }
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
