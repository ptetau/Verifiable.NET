using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers;

/// <summary>
/// Opt-in boundary enforcement analyzer (<c>VerifiableEnforceInboundBoundary=true</c>): reports <c>VER008</c>
/// when unverified shell code calls <c>[InboundPort]</c> or <c>Spec.Requires</c>-guarded <c>[Verifiable]</c>
/// methods directly, or constructs/mutates types declaring <c>[Invariant]</c> outside generated boundary gates.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class InboundBoundaryAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [VerifiableDescriptors.UncheckedBoundaryCall];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(startCtx =>
        {
            if (!startCtx.Options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue(
                    "build_property.VerifiableEnforceInboundBoundary",
                    out var enforceVal) ||
                !(enforceVal == "1" || string.Equals(enforceVal, "true", StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            startCtx.RegisterOperationAction(AnalyzeOperation, OperationKind.Invocation, OperationKind.ObjectCreation, OperationKind.With);
        });
    }

    private static void AnalyzeOperation(OperationAnalysisContext ctx)
    {
        var owner = ctx.ContainingSymbol;
        if (owner is null ||
            VerifiableSymbolHelpers.IsExemptGeneratedCode(owner) ||
            VerifiableSymbolHelpers.HasAttribute(owner, VerifiableSymbolHelpers.PureAxiomAttr) ||
            VerifiableSymbolHelpers.HasAttribute(owner, VerifiableSymbolHelpers.GhostAttr) ||
            VerifiableSymbolHelpers.GetScope(owner) != VerificationScope.None)
        {
            return;
        }

        switch (ctx.Operation)
        {
            case IInvocationOperation inv:
                AnalyzeInvocation(ctx, inv);
                break;

            case IObjectCreationOperation creation when creation.Type is INamedTypeSymbol createdType:
                AnalyzeInvariantMutation(ctx, createdType, creation.Syntax.GetLocation());
                break;

            case IWithOperation withOp when withOp.Type is INamedTypeSymbol withType:
                AnalyzeInvariantMutation(ctx, withType, withOp.Syntax.GetLocation());
                break;
        }
    }

    private static void AnalyzeInvocation(OperationAnalysisContext ctx, IInvocationOperation inv)
    {
        var method = inv.TargetMethod;
        if (method.ContainingType is null ||
            VerifiableSymbolHelpers.IsExemptGeneratedCode(method) ||
            VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.PureAxiomAttr) ||
            VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.GhostAttr) ||
            VerifiableSymbolHelpers.IsConstrainedStruct(method.ContainingType))
        {
            return;
        }

        var loc = inv.Syntax.GetLocation();
        var methodDisplay = $"{method.ContainingType.Name}.{method.Name}";

        if (VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.InboundPortAttr))
        {
            var portTypeName = method.ContainingType.Name + "Port";
            var portMethodDisplay = $"{portTypeName}.{method.Name}(...)";
            var props = ImmutableDictionary<string, string?>.Empty
                .Add("FixKind", "VER008_UsePort")
                .Add("PortType", portTypeName)
                .Add("MethodName", method.Name)
                .Add("IsStatic", method.IsStatic ? "true" : "false")
                .Add("PortNamespace", method.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() : string.Empty);

            var targetLoc = method.Locations.FirstOrDefault(static l => l.IsInSource);
            ctx.ReportDiagnostic(VerifiableDescriptors.CreateScopedWithContext(
                VerifiableDescriptors.UncheckedBoundaryCall,
                loc,
                isCandidate: false,
                props,
                targetLoc,
                targetLoc is not null ? $"`{methodDisplay}` is marked `[InboundPort]` here:" : null,
                methodDisplay,
                portMethodDisplay));
            return;
        }

        if (VerifiableSymbolHelpers.GetScope(method) == VerificationScope.Verifiable &&
            CfgSsaLowerer.MethodHasSpecRequires(ctx.Compilation, method.OriginalDefinition))
        {
            var props = ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER008_RequiresBypass");
            var targetLoc = method.Locations.FirstOrDefault(static l => l.IsInSource);
            ctx.ReportDiagnostic(VerifiableDescriptors.CreateScopedWithContext(
                VerifiableDescriptors.UncheckedBoundaryCall,
                loc,
                isCandidate: false,
                props,
                targetLoc,
                targetLoc is not null ? $"`{methodDisplay}` declares `Spec.Requires` here:" : null,
                methodDisplay));
        }
    }

    private static void AnalyzeInvariantMutation(OperationAnalysisContext ctx, INamedTypeSymbol targetType, Location loc)
    {
        if (VerifiableSymbolHelpers.IsExemptGeneratedCode(targetType) ||
            SmtTypeSystem.GetInvariantMembers(targetType).Count == 0)
        {
            return;
        }

        var gateShortName = targetType.ContainingType is null
            ? $"{targetType.Name}Gate"
            : $"{targetType.ContainingType.Name}_{targetType.Name}Gate";
        var props = ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER008_InvariantBypass");
        var typeLoc = targetType.Locations.FirstOrDefault(static l => l.IsInSource);
        ctx.ReportDiagnostic(VerifiableDescriptors.CreateScopedWithContext(
            VerifiableDescriptors.UncheckedBoundaryCall,
            loc,
            isCandidate: false,
            props,
            typeLoc,
            typeLoc is not null ? $"`{targetType.Name}` declares `[Invariant]` rules here:" : null,
            targetType.Name,
            gateShortName));
    }
}
