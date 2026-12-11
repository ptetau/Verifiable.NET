// #303 review: the control for a widening in an indexer's body. `long this[int i] => N` gives the int widened to a long, so
// with unchecked arithmetic `new H(int.MaxValue)[0] + 1` is 2147483648, not a wrapped negative number. (The same in a
// property's body is in property-body-conversion.cs.)
// @expect: rejected
// @witness: Corpus.Calls.IbwWraps.Next()
using Verifiable.Contracts;

namespace Corpus.Calls;

// The getter is unchecked too: a body is only expanded in code that does its arithmetic the same way.
[Verifiable, UncheckedArithmetic]
public sealed record IbwH(int N)
{
    public long this[int i] => N;
}

[Verifiable, UncheckedArithmetic]
public static class IbwWraps
{
    public static long Next()
    {
        Spec.Ensures<long>(r => r < 0, "Wrong: the indexer gives a long, so adding one does not wrap.");
        return new IbwH(2147483647)[0] + 1;
    }
}
