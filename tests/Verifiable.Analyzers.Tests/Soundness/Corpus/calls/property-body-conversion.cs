// #304: a computed property's body was read as the bare expression, without C#'s conversion to the property's type. So
// `long L => N` over an int N was read as an int: with unchecked arithmetic `new PbcH(int.MaxValue).L + 1` was proved
// negative (it wraps at 32 bits only in the model; the CLR gives 2147483648). And a hand-written `implicit operator long`
// of a [TypeAlias<int>] was skipped: `Prop => Q` was proved to give Q's value, where the CLR gives ten times it. The body
// is now the returned value, with the conversion.
// @expect: rejected
// @witness: Corpus.Calls.PbcWraps.Next()
// @witness: Corpus.Calls.PbcApp.Same(Corpus.Calls.PbcQty.From(3))
using Verifiable.Contracts;

namespace Corpus.Calls;

[TypeAlias<int>("A quantity is from 1 to 1000.")]
public readonly partial record struct PbcQty
{
    public static bool IsValid(int value) => value >= 1 && value <= 1000;

    public static implicit operator long(PbcQty q) => q.Value * 10L;
}

[Verifiable]
public sealed record PbcH(int N)
{
    public long L => N;
}

[Verifiable]
public sealed record PbcHolder(PbcQty Q)
{
    public long Prop => Q;
}

[Verifiable, UncheckedArithmetic]
public static class PbcWraps
{
    public static long Next()
    {
        Spec.Ensures<long>(r => r < 0, "Wrong: L is a long, so adding one does not wrap.");
        return new PbcH(2147483647).L + 1;
    }
}

[Verifiable]
public static class PbcApp
{
    public static long Same(PbcQty q)
    {
        Spec.Ensures<long>(r => r == q.Value, "Wrong: the conversion to long multiplies by ten.");
        return new PbcHolder(q).Prop;
    }
}
