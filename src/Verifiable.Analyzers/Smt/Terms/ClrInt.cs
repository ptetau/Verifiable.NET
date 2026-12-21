using Terms = Verifiable.Analyzers.Smt.SmtTerm.Terms;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// An <c>Int</c>-sorted term of one <see cref="ClrIntKind"/>. Arithmetic is either checked (<c>Checked*</c>: the exact value and the
/// overflow obligation) or wrapping (<c>Unchecked*</c>: the value reduced modulo 2^bits into the range). There is no third form.
/// Operands of two different kinds throw.
/// </summary>
internal sealed class ClrInt
{
    internal ClrInt(ClrIntKind kind, SmtTerm term)
    {
        Kind = Terms.NotNull(kind, nameof(kind));
        Term = Terms.NotNull(term, nameof(term)).Sort.Equals(SmtSort.Int)
            ? term
            : throw new ContractLoweringException($"A {kind} value is an Int term, not {term.Sort} ({term}).");
    }

    public ClrIntKind Kind { get; }

    public SmtTerm Term { get; }

    public override string ToString() => Term.ToString();

    /// <summary>The term holds a value of the kind's range. Same spelling as <c>CfgSsaLowerer.InRange</c>.</summary>
    public SmtTerm InRange() => InRangeOf(Term, Kind);

    public ClrChecked CheckedAdd(ClrInt other) => Check("+", this, Same(other));

    public ClrChecked CheckedSub(ClrInt other) => Check("-", this, Same(other));

    public ClrChecked CheckedMul(ClrInt other) => Check("*", this, Same(other));

    /// <summary>
    /// For an unsigned kind this models generic-math <c>0 - x</c>. C# <c>-uint</c> has type <see langword="long"/> and never overflows, and <c>-ulong</c> does not
    /// compile; the lowerer negates in the result type (<c>CfgSsaLowerer.cs</c> about line 2556), so a migration must convert to Int64 first.
    /// </summary>
    public ClrChecked CheckedNeg() => CheckExact(Terms.Neg(Term), new[] { Term });

    public ClrInt UncheckedAdd(ClrInt other) => Wrap(Terms.Add(Term, Same(other).Term));

    public ClrInt UncheckedSub(ClrInt other) => Wrap(Terms.Sub(Term, Same(other).Term));

    public ClrInt UncheckedMul(ClrInt other) => Wrap(Terms.Mul(Term, Same(other).Term));

    /// <summary>Wrapping negation; see <see cref="CheckedNeg"/> for what it models on unsigned kinds.</summary>
    public ClrInt UncheckedNeg() => Wrap(Terms.Neg(Term));

    /// <summary>
    /// What <c>this / divisor</c> and <c>this % divisor</c> must satisfy: a non-zero divisor, and for <see langword="int"/>, <see langword="long"/> and native
    /// integers that the pair is not <c>MinValue</c> and <c>-1</c>. Narrower types are promoted to <see langword="int"/> first, so they owe no overflow goal.
    /// </summary>
    public IReadOnlyList<ClrObligation> DivisionObligations(ClrInt divisor)
    {
        Same(divisor);
        var list = new List<ClrObligation> { new("DivisionByZero", Terms.Not(Terms.Eq(divisor.Term, Terms.IntLit(0)))) };
        if (Kind.DivisionCanOverflow)
        {
            var minAndMinusOne = Terms.And(Terms.Eq(Term, Terms.IntLit(Kind.Min)), Terms.Eq(divisor.Term, Terms.IntLit(-1)));
            list.Add(new ClrObligation("Overflow", Terms.Not(minAndMinusOne)));
        }

        return list;
    }

    /// <summary>A checked conversion to <paramref name="target"/>: the value is kept, and it must lie in the target's range (spelled with <c>&gt;=</c>, as the cast code does).</summary>
    public ClrChecked ConvertChecked(ClrIntKind target)
    {
        Terms.NotNull(target, nameof(target));
        var goal = Terms.And(Terms.Ge(Term, Terms.IntLit(target.Min)), Terms.Le(Term, Terms.IntLit(target.Max)));
        return new ClrChecked(Term, new[] { new ClrObligation("Overflow", goal) });
    }

    /// <summary>An unchecked conversion to <paramref name="target"/>: wrapping modulo 2^bits, and the term itself when the source range already fits.</summary>
    public ClrInt ConvertUnchecked(ClrIntKind target) =>
        Kind.Min >= Terms.NotNull(target, nameof(target)).Min && Kind.Max <= target.Max ? target.Value(Term) : new ClrInt(target, WrapInto(Term, target));

    private static SmtTerm InRangeOf(SmtTerm term, ClrIntKind kind)
    {
        return Terms.And(Terms.Le(Terms.IntLit(kind.Min), term), Terms.Le(term, Terms.IntLit(kind.Max)));
    }

    /// <summary>Same text as <c>CfgSsaLowerer.WrapIntoRange</c>: the term itself when in range, else reduced modulo 2^bits.</summary>
    private static SmtTerm WrapInto(SmtTerm exact, ClrIntKind kind)
    {
        var min = Terms.IntLit(kind.Min);
        var wrapped = Terms.Add(Terms.Mod(Terms.Sub(exact, min), Terms.IntLit(kind.Modulus)), min);
        return Terms.Ite(InRangeOf(exact, kind), exact, wrapped);
    }

    private ClrInt Wrap(SmtTerm exact) => new(Kind, WrapInto(exact, Kind));

    private ClrChecked Check(string op, ClrInt left, ClrInt right)
    {
        var exact = op switch
        {
            "+" => Terms.Add(left.Term, right.Term),
            "-" => Terms.Sub(left.Term, right.Term),
            _ => Terms.Mul(left.Term, right.Term),
        };
        return CheckExact(exact, new[] { left.Term, right.Term });
    }

    /// <summary>Same text as <c>CfgSsaLowerer.EmitIntOverflowObligation</c>: the operands in range imply the exact result in range.</summary>
    private ClrChecked CheckExact(SmtTerm exact, SmtTerm[] operands)
    {
        var premise = Terms.And(operands.Select(o => InRangeOf(o, Kind)));
        return new ClrChecked(exact, new[] { new ClrObligation("Overflow", Terms.Implies(premise, InRangeOf(exact, Kind))) });
    }

    private ClrInt Same(ClrInt other) =>
        Terms.NotNull(other, "an operand").Kind.Equals(Kind)
            ? other
            : throw new ContractLoweringException($"An operation on {Kind} cannot take a {other.Kind} operand ({other}); convert it first.");
}
