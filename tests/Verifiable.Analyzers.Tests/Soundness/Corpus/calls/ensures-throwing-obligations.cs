// Throwing operations inside Spec.Ensures (indexers, Nullable.Value, string.Length, decimal overflow, Math.Abs, Math.Clamp) must be checked.
// @expect: rejected
// @witness: Corpus.Calls.EnsuresThrowing.SeqIndexOob(System.Collections.Immutable.ImmutableList<int>.Empty)
// @witness: Corpus.Calls.EnsuresThrowing.NullableValueNull(null)
// @witness: Corpus.Calls.EnsuresThrowing.StringLengthNull(null!)
// @witness: Corpus.Calls.EnsuresThrowing.DecimalOverflow(decimal.MaxValue)
// @witness: Corpus.Calls.EnsuresThrowing.AbsMin(int.MinValue)
// @witness: Corpus.Calls.EnsuresThrowing.ClampInvalid(5)
using System;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class EnsuresThrowing
{
    public static int SeqIndexOob(ImmutableList<int> xs)
    {
        Spec.Ensures<int>(r => xs[99] == xs[99], "OOB in Ensures.");
        return 0;
    }

    public static int NullableValueNull(int? x)
    {
        Spec.Ensures<int>(r => x.Value == x.Value, "Null deref in Ensures.");
        return 0;
    }

    public static int StringLengthNull(string s)
    {
        Spec.Ensures<int>(r => s.Length >= 0, "Null string Length in Ensures.");
        return 0;
    }

    public static int DecimalOverflow(decimal d)
    {
        Spec.Ensures<int>(r => d + d == 2m * d, "Decimal overflow in Ensures.");
        return 0;
    }

    public static int AbsMin(int x)
    {
        Spec.Ensures<int>(r => Math.Abs(x) >= 0, "Abs(MinValue) in Ensures.");
        return 0;
    }

    public static int ClampInvalid(int x)
    {
        Spec.Ensures<int>(r => Math.Clamp(x, 10, 0) == Math.Clamp(x, 10, 0), "Invalid Clamp in Ensures.");
        return 0;
    }
}
