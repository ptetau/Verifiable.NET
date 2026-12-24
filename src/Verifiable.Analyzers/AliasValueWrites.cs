using System;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers;

/// <summary>
/// <c>VER008</c> in every build, on code proved or not (#366), a warning in <c>[VerifiableCandidate]</c> code: a write of an
/// alias struct's <c>Value</c>. Its
/// <c>private <see langword="init"/></c> accessor checks nothing, and only the type's own parts and the types nested in it can reach it, so
/// each write there (a constructor or another <see langword="init"/> accessor, <c>with</c>, an object initializer, a deconstruction,
/// a compound assignment) can make a value that breaks <c>IsValid</c>. The template's own code writes no property: its
/// constructor checks the value in the initializer.
/// </summary>
internal static class AliasValueWrites
{
    public static void Register(CompilationStartAnalysisContext context) =>
        context.RegisterOperationAction(Analyze, OperationKind.PropertyReference);

    private static void Analyze(OperationAnalysisContext ctx)
    {
        var reference = (IPropertyReferenceOperation)ctx.Operation;
        if (!IsAliasValue(reference.Property) || !ExecutedCalls.AccessOf(reference).Writes ||
            VerifiableSymbolHelpers.IsExemptGeneratedCode(ctx.ContainingSymbol))
        {
            return;
        }

        var type = reference.Property.ContainingType;
        var declared = VerifiableSymbolHelpers.DeclarationIn(type, ctx.Compilation);
        ctx.ReportDiagnostic(VerifiableDescriptors.CreateScopedWithContext(
            VerifiableDescriptors.UncheckedBoundaryCall,
            reference.Syntax.GetLocation(),
            VerifiableSymbolHelpers.IsCandidate(ctx.ContainingSymbol),
            System.Collections.Immutable.ImmutableDictionary<string, string?>.Empty.Add("FixKind", "VER008_AliasValueWrite"),
            declared,
            declared is not null ? $"`{type.Name}` is declared here:" : null,
            type.Name));
    }

    private static bool IsAliasValue(IPropertySymbol property) =>
        string.Equals(property.Name, "Value", StringComparison.Ordinal) && VerifiableSymbolHelpers.IsConstrainedStruct(property.ContainingType);
}
