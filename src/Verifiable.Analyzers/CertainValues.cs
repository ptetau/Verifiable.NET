using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers;

/// <summary>
/// The values that meet an entry fact whoever makes them (#333): what C# or .NET guarantees of a value by its form, or what
/// a proved member is proved to return. Only these let code that is not proved pass a value into proved code without
/// <c>VER008</c>; nothing here is a guess from names or from C#'s own (unchecked) nullable analysis.
/// </summary>
internal static class CertainValues
{
    /// <summary>Whether <paramref name="value"/>, passed where <paramref name="fact"/> is assumed of it, meets it.</summary>
    internal static bool Meets(CageEntryFact fact, IOperation value) => fact switch
    {
        CageEntryFact.NonNull => IsNotNull(Strip(value)),
        CageEntryFact.ClosedEnum => IsDeclaredMember(value),
        CageEntryFact.NonDefaultArray => IsNonDefaultArray(Strip(value)),
        _ => false,
    };

    /// <summary>The value under the implicit conversions C# adds that keep it (not a user-defined one, which is a call).</summary>
    private static IOperation Strip(IOperation op)
    {
        while (op is IConversionOperation { IsImplicit: true, Conversion.IsUserDefined: false } or IParenthesizedOperation)
        {
            op = op is IConversionOperation conversion ? conversion.Operand : ((IParenthesizedOperation)op).Operand;
        }

        return op;
    }

    /// <summary>
    /// A value that is never null: a constant that is not null, anything <see langword="new"/> makes, a lambda, a string built by
    /// interpolation or <c>+</c>, <see langword="this"/>, <see langword="typeof"/>, <see langword="nameof"/>, a <see langword="throw"/>, a <c>??</c> or <c>?:</c> of such
    /// values, and what a proved member returns where its return type is not nullable (#250 proves that at its exits).
    /// </summary>
    private static bool IsNotNull(IOperation op)
    {
        if (op.ConstantValue is { HasValue: true, Value: not null })
        {
            return true;
        }

        return op switch
        {
            IObjectCreationOperation => true,
            IAnonymousObjectCreationOperation => true,
            IArrayCreationOperation => true,
            IDelegateCreationOperation => true,
            IAnonymousFunctionOperation => true,
            IInterpolatedStringOperation => true,
            ITypeOfOperation => true,
            INameOfOperation => true,
            IThrowOperation => true,
            ITypeParameterObjectCreationOperation => true,
            ICollectionExpressionOperation => true,
            IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } => true,
            IBinaryOperation { OperatorKind: BinaryOperatorKind.Add, OperatorMethod: null, Type.SpecialType: SpecialType.System_String } => true,
            ICoalesceOperation coalesce => IsNotNull(Strip(coalesce.WhenNull)),
            IConditionalOperation { WhenFalse: { } whenFalse } conditional => IsNotNull(Strip(conditional.WhenTrue)) && IsNotNull(Strip(whenFalse)),
            IInvocationOperation invocation => ReturnsProvedNonNull(invocation.TargetMethod, exactly: !invocation.IsVirtual),
            IPropertyReferenceOperation { Property.GetMethod: { } getter } => ReturnsProvedNonNull(getter, exactly: false),
            _ => false,
        };
    }

    /// <summary>
    /// Whether <paramref name="method"/> is proved to return a value that is not null: a proved, synchronous member with a
    /// non-nullable reference return type whose body is checked (not a <c>[PureAxiom]</c>, <see langword="extern"/> or abstract one), that is
    /// the member that runs.
    /// </summary>
    private static bool ReturnsProvedNonNull(IMethodSymbol method, bool exactly)
    {
        if (!VerifiableSymbolHelpers.IsProved(method) || (!exactly && CfgSsaLowerer.IsOverridable(method)))
        {
            return false;
        }

        if (method is not { IsAsync: false, ReturnsByRef: false, ReturnsByRefReadonly: false, IsExtern: false, IsAbstract: false } ||
            method.ReturnType is not ({ IsReferenceType: true, NullableAnnotation: NullableAnnotation.NotAnnotated } and not ITypeParameterSymbol))
        {
            return false;
        }

        return !VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.PureAxiomAttr) &&
               !VerifiableSymbolHelpers.IsExemptGeneratedCode(method);
    }

    /// <summary>A constant that is one of its enum's declared members, or a <c>?:</c> of such constants.</summary>
    private static bool IsDeclaredMember(IOperation op)
    {
        if (op is IConditionalOperation { WhenFalse: { } whenFalse } conditional)
        {
            return IsDeclaredMember(conditional.WhenTrue) && IsDeclaredMember(whenFalse);
        }

        return op.ConstantValue is { HasValue: true, Value: { } value } &&
               op.Type is { TypeKind: TypeKind.Enum } enumType &&
               CageEntryContract.ClosedEnumValues(enumType, closedEnums: true) is { } values &&
               values.Contains(CfgSsaLowerer.ConvertToBigInteger(value));
    }

    /// <summary>
    /// An <c>ImmutableArray&lt;T&gt;</c> that is not <see langword="default"/>: a collection expression, <c>ImmutableArray&lt;T&gt;.Empty</c>, or
    /// what .NET's <c>ImmutableArray.Create</c>, <c>CreateRange</c>, <c>ToImmutableArray</c> and a builder's <c>ToImmutable</c>,
    /// <c>MoveToImmutable</c> and <c>DrainToImmutable</c> return.
    /// </summary>
    private static bool IsNonDefaultArray(IOperation op)
    {
        switch (op)
        {
            case ICollectionExpressionOperation:
                return true;
            case IFieldReferenceOperation { Field: { IsStatic: true, Name: "Empty" } field }:
                return VerifiableSymbolHelpers.IsImmutableArrayType(field.ContainingType) && Bcl.BclTrust.IsFrameworkMember(field);
            case IInvocationOperation { TargetMethod: var method } when Bcl.BclTrust.IsFrameworkMember(method):
                var type = (method.ReducedFrom ?? method).ContainingType;
                return IsArrayFactory(type, method.Name) || IsBuilderResult(type, method.Name);
            default:
                return false;
        }
    }

    /// <summary><c>ImmutableArray.Create</c>, <c>CreateRange</c> and <c>ToImmutableArray</c>.</summary>
    private static bool IsArrayFactory(INamedTypeSymbol type, string name) =>
        type is { Name: "ImmutableArray", IsGenericType: false } && name is "Create" or "CreateRange" or "ToImmutableArray";

    /// <summary>An <c>ImmutableArray&lt;T&gt;.Builder</c>'s <c>ToImmutable</c>, <c>MoveToImmutable</c> and <c>DrainToImmutable</c>.</summary>
    private static bool IsBuilderResult(INamedTypeSymbol type, string name) =>
        type.Name == "Builder" && VerifiableSymbolHelpers.IsImmutableArrayType(type.ContainingType) &&
        name is "ToImmutable" or "MoveToImmutable" or "DrainToImmutable";
}
