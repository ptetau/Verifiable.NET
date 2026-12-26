using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Verifiable.Analyzers.Subset;

/// <summary>
/// Tells <c>[VerifiableCandidate]</c> code what <c>[Verifiable]</c> code would be refused for (#368), as <c>VER101</c>
/// warnings, with no proof and no solver. It reports nothing in <c>[Verifiable]</c> code, where the prover reports the
/// same constructs itself (also with no solver), and nothing the gatekeeper reports, so nothing is reported twice.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class VerifiableSubsetAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [VerifiableDescriptors.InvalidContractExpression];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterOperationBlockAction(Analyze);
    }

    /// <summary>The methods the prover would prove if they were <c>[Verifiable]</c>.</summary>
    private static bool IsChecked(ISymbol owner) =>
        VerifiableSymbolHelpers.GetScope(owner) == VerificationScope.Candidate &&
        !VerifiableSymbolHelpers.IsSynthesizedRecordMember(owner) &&
        !VerifiableSymbolHelpers.IsExemptGeneratedCode(owner) &&
        !VerifiableSymbolHelpers.HasAttribute(owner, VerifiableSymbolHelpers.PureAxiomAttr);

    private static void Analyze(OperationBlockAnalysisContext context)
    {
        if (!IsChecked(context.OwningSymbol))
        {
            return;
        }

        foreach (var finding in SubsetWalk.Findings(context.OperationBlocks, context.OwningSymbol))
        {
            context.ReportDiagnostic(Warning(finding, context.OwningSymbol));
        }
    }

    private static Diagnostic Warning(SubsetFinding finding, ISymbol owner)
    {
        var location = finding.Node.GetLocation();
        var text = finding.Node.ToString().Split('\n')[0].Trim();
        var summary = $"`{text}` in {owner.ContainingType?.Name}.{owner.Name} is outside the verifiable subset: {finding.Row.Reason}. {finding.Row.Instead}";
        var message = ElmDiagnosticFormatter.Format(
            "OUTSIDE THE VERIFIABLE SUBSET",
            location,
            $"`{text}` in `{owner.ContainingType?.Name}.{owner.Name}` is outside the subset: {finding.Row.Reason}.",
            explanation: "This is [VerifiableCandidate] code, so it is a warning. Marked [Verifiable], it is an error.",
            fixHint: "Fix: " + finding.Row.Instead,
            summary: summary);
        return Diagnostic.Create(
            VerifiableDescriptors.InvalidContractExpression.Id,
            VerifiableDescriptors.InvalidContractExpression.Category,
            message,
            DiagnosticSeverity.Warning,
            VerifiableDescriptors.InvalidContractExpression.DefaultSeverity,
            isEnabledByDefault: true,
            warningLevel: 1,
            location: location);
    }
}
