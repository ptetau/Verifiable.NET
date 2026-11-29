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
    /// built-in operators, the framework's constructors and the calls verified code may make. Anything else (an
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
                            (f.IsReadOnly && VerifiableSymbolHelpers.IsFrameworkNamespace(f.ContainingType)))),
        IPropertyReferenceOperation { Property: var p } =>
            (!p.IsStatic || SymbolEqualityComparer.Default.Equals(p.ContainingType, type) || VerifiableSymbolHelpers.IsFrameworkNamespace(p.ContainingType)) &&
            !VerifiableSymbolHelpers.IsNondeterministicMember(p, out _) && VerifiableSymbolHelpers.IsTrustedPropertyGetter(p),
        IObjectCreationOperation { Constructor: { } ctor, Type: { } created } =>
            VerifiableSymbolHelpers.IsFrameworkNamespace(created) && !VerifiableGatekeeperAnalyzer.IsNondeterministicType(created) &&
            !VerifiableSymbolHelpers.IsSharedStateType(created, out _) && !VerifiableSymbolHelpers.IsMutableCollectionType(created, out _) &&
            !ctor.Parameters.Any(prm => VerifiableGatekeeperAnalyzer.IsDelegateType(prm.Type)),
        IInvocationOperation inv =>
            !VerifiableSymbolHelpers.IsNondeterministicMember(inv.TargetMethod, out _) && VerifiableGatekeeperAnalyzer.IsTrustedInvocation(inv),
        _ => false
    };
}
