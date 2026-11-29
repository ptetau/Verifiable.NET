using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers;

// Reading VERIFIABLE_AGENT environment variable for the agent work list
#pragma warning disable RS1035

/// <summary>
/// Reports <c>VER408</c> for every <c>Spec.Hole</c>: a body the LLM still has to write. A hole is always an error, in Debug
/// and Release. With <c>VERIFIABLE_AGENT=1</c> each report also carries a single-line <c>&lt;verifiable-hole&gt;{...}&lt;/verifiable-hole&gt;</c>
/// JSON record (signature, contracts, clause text) as the work list.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class HoleAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [VerifiableDescriptors.UnfilledHole];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        // Generated-looking files are analysed too (#84): only the Verifiable generators' own output is left out, by
        // VerifiableSymbolHelpers.IsVerifiableGeneratorOutput, so hand-written code cannot skip proof by a file name or header.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(start =>
        {
            var globalOptions = start.Options.AnalyzerConfigOptionsProvider.GlobalOptions;
            globalOptions.TryGetValue("build_property.VerifiableAgent", out var msbuildAgent);
            var envAgent = Environment.GetEnvironmentVariable("VERIFIABLE_AGENT");
            // An explicit MSBuild property wins over the environment, so a build (or a test) can turn agent mode off
            // even when VERIFIABLE_AGENT is set, as it is in CI.
            static bool IsOn(string? v) => v == "1" || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
            var agent = !string.IsNullOrWhiteSpace(msbuildAgent) ? IsOn(msbuildAgent) : IsOn(envAgent);

            ClauseManifest? manifest = null;
            var manifestRead = false;
            var gate = new object();

            ClauseManifest? Manifest(System.Threading.CancellationToken token)
            {
                lock (gate)
                {
                    if (!manifestRead)
                    {
                        manifestRead = true;
                        var file = start.Options.AdditionalFiles.FirstOrDefault(f => ClauseManifest.IsManifestPath(f.Path));
                        if (file?.GetText(token) is { } text)
                        {
                            var parsed = ClauseManifest.Parse(text.ToString());
                            manifest = parsed.Errors.Count == 0 ? parsed : null;
                        }
                    }
                    return manifest;
                }
            }

            start.RegisterOperationAction(ctx =>
            {
                var inv = (IInvocationOperation)ctx.Operation;
                if (!HoleCatalog.IsHole(inv.TargetMethod) ||
                    ClauseCatalog.FromInvocation(inv, ctx.ContainingSymbol) is not { Kind: "hole" } hole)
                {
                    return;
                }

                string? clauseText = null;
                if (hole.Clause is not null)
                {
                    clauseText = Manifest(ctx.CancellationToken)?.Clauses
                        .FirstOrDefault(c => string.Equals(c.Id, hole.Clause, StringComparison.Ordinal))?.Text;
                }

                var message = HoleCatalog.Headline(hole, clauseText);
                if (agent)
                {
                    var path = hole.Location.GetLineSpan().Path;
                    message += "\n<verifiable-hole>" + HoleCatalog.Record(ctx.Compilation, hole, clauseText, path) + "</verifiable-hole>";
                }

                ctx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.UnfilledHole, hole.Location, message));
            }, OperationKind.Invocation);
        });
    }
}
