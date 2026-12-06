using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers;

/// <summary>
/// What runs when a type is first used: its static constructor and its static field and property initializers (#146).
/// Verified code that reads a static member of a type outside verified scope runs that code, so the gatekeeper asks
/// whether it does more than compute values.
/// </summary>
internal static class StaticInitialization
{
    /// <summary>
    /// Whether first use of <paramref name="type"/> runs code that may do more than compute values: its static
    /// constructor and its static field and property initializers may only use constants, the type's own static fields,
    /// built-in operators, and the framework fields, properties, constructors and calls the manifest lists (as verified code
    /// may use them, #131), plus <c>new Regex(constant)</c> for a static regex field. Anything else (an
    /// unverified call, a clock read, a <c>throw</c>, ...) counts. For a type of another assembly any static constructor
    /// counts, since metadata does not show its code.
    /// </summary>
    public static bool RunsUncheckedCode(Compilation compilation, INamedTypeSymbol type)
    {
        if (type.DeclaringSyntaxReferences.IsDefaultOrEmpty)
        {
            return !type.StaticConstructors.IsDefaultOrEmpty;
        }

        foreach (var member in type.GetMembers())
        {
            if (member is not (IFieldSymbol { IsStatic: true, IsConst: false } or IPropertySymbol { IsStatic: true } or
                IMethodSymbol { MethodKind: MethodKind.StaticConstructor, IsImplicitlyDeclared: false }))
            {
                continue;
            }

            foreach (var r in member.DeclaringSyntaxReferences)
            {
                SyntaxNode? code = r.GetSyntax() switch
                {
                    VariableDeclaratorSyntax v => v.Initializer,
                    PropertyDeclarationSyntax p => p.Initializer,
                    ConstructorDeclarationSyntax c => c,
                    _ => null
                };
                if (code is null)
                {
                    continue;
                }

                var operation = compilation.GetSemanticModel(code.SyntaxTree).GetOperation(code);
                if (operation is null || operation.DescendantsAndSelf().Any(o => !IsPlain(o, type)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>One operation of static initialization code that only computes a value (see <see cref="RunsUncheckedCode"/>).</summary>
    private static bool IsPlain(IOperation op, INamedTypeSymbol type) => op switch
    {
        IFieldInitializerOperation or IPropertyInitializerOperation or IConstructorBodyOperation or IMethodBodyOperation or
            IBlockOperation or IExpressionStatementOperation or IArgumentOperation or ILiteralOperation or
            IConditionalOperation or IParenthesizedOperation or IDefaultValueOperation => true,
        IReturnOperation { IsImplicit: true, ReturnedValue: null } => true,
        IConversionOperation conv => !conv.Conversion.IsUserDefined,
        IBinaryOperation bin => bin.OperatorMethod is null,
        IUnaryOperation un => un.OperatorMethod is null,
        ISimpleAssignmentOperation { Target: IFieldReferenceOperation { Field.IsStatic: true } target } =>
            SymbolEqualityComparer.Default.Equals(target.Field.ContainingType, type),
        IFieldReferenceOperation { Field: var f } =>
            f.IsConst ||
            (f.IsStatic && (SymbolEqualityComparer.Default.Equals(f.ContainingType, type) ||
                            (f.IsReadOnly && Bcl.BclTrust.IsFrameworkMember(f) && Bcl.BclTrust.IsListed(f, Bcl.BclUse.Code)))),
        IPropertyReferenceOperation { Property: var p } =>
            (!p.IsStatic || SymbolEqualityComparer.Default.Equals(p.ContainingType, type) || Bcl.BclTrust.IsFrameworkMember(p)) &&
            !VerifiableSymbolHelpers.IsNondeterministicMember(p, out _) && VerifiableSymbolHelpers.IsTrustedPropertyGetter(p),
        IObjectCreationOperation { Constructor: { } ctor, Type: { } created } creation =>
            Bcl.BclTrust.IsFrameworkMember(ctor) && !VerifiableGatekeeperAnalyzer.IsNondeterministicType(created) &&
            (VerifiableSymbolHelpers.IsModelledFrameworkConstruction(creation) || IsConstantRegex(creation)),
        IInvocationOperation inv =>
            !VerifiableSymbolHelpers.IsNondeterministicMember(inv.TargetMethod, out _) && VerifiableGatekeeperAnalyzer.IsTrustedInvocation(inv),
        _ => false
    };

    /// <summary>
    /// <c>new Regex(pattern[, options])</c> with constant arguments: the value of a static readonly <c>Regex</c> field, which is
    /// where the regex model reads the pattern of <c>Field.IsMatch(s)</c> from (the receiver gate of the manifest's
    /// <c>Regex.IsMatch(string)</c>). It is not a construction verified code may make (VER006 there): only static
    /// initialization may run it, and only when the regex model can then read its constants.
    /// </summary>
    private static bool IsConstantRegex(IObjectCreationOperation creation) => string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(creation.Type?.OriginalDefinition), "System.Text.RegularExpressions.Regex", StringComparison.Ordinal) &&
        creation.Arguments.Length is 1 or 2 && creation.Arguments.All(a => a.Value.ConstantValue.HasValue) &&
        creation.Arguments[0].Value.ConstantValue.Value is string;
}
