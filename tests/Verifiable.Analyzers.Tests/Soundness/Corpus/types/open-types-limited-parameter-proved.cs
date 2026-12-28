// A type parameter limited to a record says what it holds, so generic code over it proves: the parts it may read are the
// record's, and a call keeps its own type. A list of interfaces on a type declares the type, not a value.
// @expect: proved
using System;
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record OtpUnit(int Code);

[Verifiable]
public sealed record OtpKilo(int Code) : OtpUnit(Code);

[Verifiable]
public readonly record struct OtpPair<T>(T Low, T High) where T : OtpUnit;

[Verifiable]
public readonly record struct OtpAmount<TUnit>(decimal Value) where TUnit : OtpUnit
{
    [Invariant("Never negative.")]
    public bool NonNegative => Value >= 0m;
}

[Verifiable]
public readonly record struct OtpCents(int Value) : IComparable<OtpCents>
{
    public int CompareTo(OtpCents other) => Value < other.Value ? -1 : Value > other.Value ? 1 : 0;
}

[Verifiable]
public static class OtpApp
{
    public static OtpPair<T> Swap<T>(OtpPair<T> x) where T : OtpUnit => new(x.High, x.Low);

    public static int Code<T>(T unit) where T : OtpUnit => unit.Code;

    public static int CodeOfKilo(int n)
    {
        Spec.Ensures<int>(r => r == n, "The code it was made with.");
        return Code(new OtpKilo(n));
    }

    public static OtpPair<OtpKilo> Flip(OtpPair<OtpKilo> x)
    {
        Spec.Ensures<OtpPair<OtpKilo>>(r => r.Low == x.High && r.High == x.Low, "The ends are swapped.");
        return Swap(x);
    }

    public static decimal Double(OtpAmount<OtpKilo> a)
    {
        Spec.Requires(a.Value <= 1000m, "Small.");
        Spec.Ensures<decimal>(r => r >= 0m, "Never negative.");
        return a.Value + a.Value;
    }

    public static int BigOnes(ImmutableList<OtpCents> xs)
    {
        Spec.Ensures<int>(r => r >= 0 && r <= xs.Count, "Some of them.");
        return xs.Where(x => x.Value > 100).Count();
    }
}
