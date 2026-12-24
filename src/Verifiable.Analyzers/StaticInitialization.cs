using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers;

/// <summary>
/// What runs when a type is first used: its static constructor and its static field and property initializers (#146).
/// Verified code that reads a static member of a type outside verified scope runs that code, so the gatekeeper asks
/// whether it does more than compute values.
/// </summary>
internal static class StaticInitialization
{
    /// <summary>The types whose every value is valid: no type rule, no null.</summary>
    private static readonly System.Collections.Generic.HashSet<SpecialType> PlainValueTypes =
    [
        SpecialType.System_Boolean, SpecialType.System_Char, SpecialType.System_SByte, SpecialType.System_Byte,
        SpecialType.System_Int16, SpecialType.System_UInt16, SpecialType.System_Int32, SpecialType.System_UInt32,
        SpecialType.System_Int64, SpecialType.System_UInt64, SpecialType.System_Single, SpecialType.System_Double,
        SpecialType.System_Decimal,
    ];

    /// <summary>
    /// Whether first use of <paramref name="type"/> runs code that may do more than compute values: its static
    /// constructor and its static field and property initializers may only use constants, the type's own static fields,
    /// built-in operators, and the framework fields, properties, constructors and calls the manifest lists (as verified code
    /// may use them, #131), verified members of the program with nothing to check at the call
    /// (<see cref="HasNothingToCheckAtTheCall"/>), plus <c>new Regex(constant)</c> for a static regex field. Anything else (an
    /// unverified call, a clock read, a <c>throw</c>, ...) counts. For a type of another assembly any static constructor
    /// counts, since metadata does not show its code. For a type of a source-referenced compilation any such code counts.
    /// </summary>
    public static bool RunsUncheckedCode(Compilation compilation, INamedTypeSymbol type)
    {
        if (type.DeclaringSyntaxReferences.IsDefaultOrEmpty)
        {
            return !type.StaticConstructors.IsDefaultOrEmpty;
        }

        foreach (var (_, code) in Code(type))
        {
            // A type of a source-referenced compilation: its code is not this compilation's to read, so it counts (#413).
            if (!compilation.ContainsSyntaxTree(code.SyntaxTree))
            {
                return true;
            }

            var operation = compilation.GetSemanticModel(code.SyntaxTree).GetOperation(code);
            if (operation is null || operation.DescendantsAndSelf().Any(o => !IsPlain(compilation, o, type)))
            {
                return true;
            }
        }

        // A read of a static before it is set does more than compute a value: it believes a `default` (#366).
        return StaticOrder.ReadBeforeSet(type, compilation, default, default) is not null;
    }

    /// <summary>
    /// The code first use of <paramref name="type"/> runs, with the member it belongs to: each initializer of a static
    /// member (<see cref="Verifiable.Shared.CheckedCodeRules.Initializers"/>), and the body of a static constructor written
    /// in source.
    /// </summary>
    public static IEnumerable<(ISymbol Member, SyntaxNode Code)> Code(INamedTypeSymbol type)
    {
        foreach (var member in type.GetMembers().Where(m => m.IsStatic))
        {
            foreach (var initializer in Verifiable.Shared.CheckedCodeRules.Initializers(member))
            {
                yield return (member, initializer);
            }

            if (member is IMethodSymbol { MethodKind: MethodKind.StaticConstructor, IsImplicitlyDeclared: false })
            {
                foreach (var r in member.DeclaringSyntaxReferences)
                {
                    yield return (member, r.GetSyntax());
                }
            }
        }
    }

    /// <summary>One operation of static initialization code that only computes a value (see <see cref="RunsUncheckedCode"/>).</summary>
    private static bool IsPlain(Compilation compilation, IOperation op, INamedTypeSymbol type) => op switch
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
            !VerifiableSymbolHelpers.IsNondeterministicMember(p, out _) && VerifiableSymbolHelpers.IsTrustedPropertyGetter(p) &&
            (Bcl.BclTrust.IsFrameworkMember(p) || p.GetMethod is { } getter && HasNothingToCheckAtTheCall(compilation, getter)),
        IObjectCreationOperation { Constructor: { } ctor, Type: { } created } creation =>
            Bcl.BclTrust.IsFrameworkMember(ctor) && !VerifiableGatekeeperAnalyzer.IsNondeterministicType(created) &&
            (VerifiableSymbolHelpers.IsModelledFrameworkConstruction(creation) || IsConstantRegex(creation)),
        IInvocationOperation inv =>
            !VerifiableSymbolHelpers.IsNondeterministicMember(inv.TargetMethod, out _) && VerifiableGatekeeperAnalyzer.MayCall(compilation.Assembly, inv.TargetMethod, inv, inSpecification: false) &&
            (Bcl.BclTrust.IsFrameworkMember(inv.TargetMethod) || HasNothingToCheckAtTheCall(compilation, inv.TargetMethod)),
        _ => false
    };

    /// <summary>
    /// A member of the program that static initialization may call: nothing checks a call there (no precondition, no type
    /// rule of an argument or of the receiver), and a <c>[Verifiable]</c> member is proved only for calls that meet those
    /// (#315). So it is static, states no <c>Spec.Requires</c>, and takes only numbers, <see langword="char"/>s and <see langword="bool"/>s by value
    /// with no contract attribute: a call of it runs code that was proved for every argument it can get.
    /// </summary>
    private static bool HasNothingToCheckAtTheCall(Compilation compilation, IMethodSymbol method) =>
        method.IsStatic && !Smt.CfgSsaLowerer.MethodHasSpecRequires(compilation, method.OriginalDefinition) &&
        method.Parameters.All(p => p.RefKind == RefKind.None && p.GetAttributes().IsEmpty && PlainValueTypes.Contains(p.Type.SpecialType));

    /// <summary>
    /// <c>new Regex(pattern[, options])</c> with constant arguments: the value of a static readonly <c>Regex</c> field, which is
    /// where the regex model reads the pattern of <c>Field.IsMatch(s)</c> from (the receiver gate of the manifest's
    /// <c>Regex.IsMatch(string)</c>). It is not a construction verified code may make (VER006 there): only static
    /// initialization may run it, and only when the regex model can then read its constants.
    /// </summary>
    internal static bool IsConstantRegex(IObjectCreationOperation creation) => string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(creation.Type?.OriginalDefinition), "System.Text.RegularExpressions.Regex", StringComparison.Ordinal) &&
        creation.Arguments.Length is 1 or 2 && creation.Arguments.All(a => a.Value.ConstantValue.HasValue) &&
        creation.Arguments[0].Value.ConstantValue.Value is string;
}
