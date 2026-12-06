using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Verifiable.Analyzers;

/// <summary>
/// Reports <c>VER108</c> on a <c>[VerifiableContractMetadata]</c> written in source rather than by the Verifiable
/// generators (#250). Other assemblies believe these entries: a hand-written one could say a member's code was checked,
/// or give it a contract it does not keep. Without the analyzers nothing reports it, and the generators then record
/// nothing as checked and leave out the <c>CheckedBuild</c> entry (<c>VerifiedBuildGenerator</c>); a build that writes
/// every entry by hand and leaves the analyzers out is a trust boundary (docs/trusted-core.md).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ContractMetadataAuthorAnalyzer : DiagnosticAnalyzer
{
    private const string AttributeName = "Verifiable.Contracts.VerifiableContractMetadataAttribute";

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [VerifiableDescriptors.HandWrittenContractMetadata];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationAction(static ctx =>
        {
            foreach (var attribute in ctx.Compilation.Assembly.GetAttributes())
            {
                if (attribute.AttributeClass?.ToDisplayString() != AttributeName ||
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
    }
}
