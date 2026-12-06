using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// The equality generic code asks for (#228): <c>EqualityComparer&lt;T&gt;.Default.Equals(a, b)</c>, and
/// <c>IEquatable&lt;T&gt;.Equals</c> on a value of a type parameter. Both run the <c>Equals</c> of the type argument. For a
/// known type argument it is that type's (non-generic code, and generic code expanded at a call); for a type parameter left
/// open it is an unknown relation, sound for the type arguments verified code may pass (see CfgSsaLowerer.TypeParameters.cs).
/// </summary>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// <c>EqualityComparer&lt;T&gt;.Default.Equals(a, b)</c>: true when both are null, false when one is, else
    /// <c>a.Equals(b)</c> of <c>T</c> (as the framework's default comparer does on .NET 8 to 11). Lowered before the
    /// receiver, <c>Default</c>, which is no value of the model.
    /// </summary>
    internal bool LowerDefaultEqualityMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.DefaultEquality);
        result = default!;
        if (site.Invocation is not { } inv || inv.TargetMethod is not { Name: "Equals", IsStatic: false, Parameters.Length: 2 } method ||
            method.ContainingType is not { TypeArguments.Length: 1 } comparerType || site.Env is null || !BclTrust.GateHolds(site.Entry!, inv))
        {
            return false;
        }

        var compared = _types.Resolve(comparerType.TypeArguments[0]);
        var a = LowerExpression(GetOrderedArgOp(inv, 0), site.Gamma, site.Env, site.EmitObligations, site.InlineDepth);
        var b = LowerExpression(GetOrderedArgOp(inv, 1), site.Gamma, site.Env, site.EmitObligations, site.InlineDepth);
        result = new SmtTypedTerm(EqualsOfTypeArgument(a, b, compared), _compilation.GetSpecialType(SpecialType.System_Boolean));
        return true;
    }

    /// <summary>
    /// What the <c>Equals</c> of <paramref name="compared"/> (the type argument a generic comparison runs) says of two values,
    /// both null counting as equal: the structural model of a type whose equality it holds (the integers, <c>bool</c>,
    /// <c>char</c>, enums, <c>decimal</c> by value, <c>double</c>, <c>float</c> and <c>Half</c> with NaN equal to NaN and
    /// <c>-0.0</c> equal to <c>0.0</c>, strings ordinally, <c>Nullable&lt;U&gt;</c>, and records and structs by their
    /// fields), or the unknown relation of a type parameter left open. Refused for a type compared by reference, and any
    /// type whose equality the structural model refuses (an unsealed record, a hand-written <c>Equals</c>, an
    /// <c>ImmutableArray</c>, a generic type with a field of an open type parameter).
    /// </summary>
    private string EqualsOfTypeArgument(SmtTypedTerm a, SmtTypedTerm b, ITypeSymbol compared)
    {
        if (compared is ITypeParameterSymbol open)
        {
            return OpenTypeParameterEquals(a.Term, b.Term, open);
        }

        if (EqualityOfTypeArgumentReason(compared) is { } reason)
        {
            throw new ContractLoweringException($"Equality on '{compared.Name}' cannot be modeled: {reason}.");
        }

        var l = _translator.ConvertTo(a, compared);
        var r = _translator.ConvertTo(b, compared);
        return EqualityTerm(l.Term, r.Term, compared);
    }

    /// <summary>
    /// <c>a.Equals(b)</c> through <c>IEquatable&lt;T&gt;</c> on a value of a type parameter left open: the relation of
    /// <see cref="EqualsOfTypeArgument"/> (for a type argument whose equality the model holds, <c>a.Equals(b)</c> with
    /// <c>a</c> not null is what the default comparer says), once <c>a</c> is shown not null, as a null receiver throws
    /// <c>NullReferenceException</c>. Null when the receiver is not of an open type parameter.
    /// </summary>
    private SmtTypedTerm? TryLowerOpenTypeParameterEquals(IInvocationOperation inv, SmtTypedTerm recvTerm, SmtTypedTerm arg, string gamma, bool emitObligations)
    {
        if (inv.Instance?.Type is not ITypeParameterSymbol receiverType || _types.Resolve(receiverType) is not ITypeParameterSymbol open ||
            inv.TargetMethod.Parameters.Length != 1 || inv.TargetMethod.Parameters[0].Type is not ITypeParameterSymbol)
        {
            return null;
        }

        if (ChecksThrowingOperations(emitObligations))
        {
            EmitSafetyObligation("Precondition", $"Receiver must be non-null for '{inv.Syntax}'", inv.Syntax.GetLocation(), gamma,
                $"(not {TypeParameterNullTest(recvTerm, open)})", $"Call '{inv.Syntax}' throws when the receiver is null.");
        }

        return new SmtTypedTerm(OpenTypeParameterEquals(recvTerm.Term, arg.Term, open), _compilation.GetSpecialType(SpecialType.System_Boolean));
    }
}
