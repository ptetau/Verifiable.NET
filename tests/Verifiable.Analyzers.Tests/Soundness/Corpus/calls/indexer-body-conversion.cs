// #303 review (F1): an indexer's body was read as the bare expression, without C#'s conversion to the indexer's type, so a
// hand-written `implicit operator long` of a [TypeAlias<int>] was skipped: `this[int i] => Q` was proved to give Q's value,
// where the CLR gives ten times it. The body is now the returned value, with the conversion; a body with a user-defined
// conversion is not expanded at the call, as for a method. (A widening in the body is in indexer-body-widening.cs, and a null
// in indexer-body-null.cs.)
// @expect: rejected
// @witness: Corpus.Calls.IbcApp.Same(Corpus.Calls.IbcQty.From(3))
// @witness: Corpus.Calls.IbcApp.SameBlock(Corpus.Calls.IbcQty.From(3))
using Verifiable.Contracts;

namespace Corpus.Calls;

[TypeAlias<int>("A quantity is from 1 to 1000.")]
public readonly partial record struct IbcQty
{
    public static bool IsValid(int value) => value >= 1 && value <= 1000;

    public static implicit operator long(IbcQty q) => q.Value * 10L;
}

[Verifiable]
public sealed record IbcHolder(IbcQty Q)
{
    public long this[int i] => Q;

    public long this[long i]
    {
        get
        {
            Spec.Requires(i >= 0, "An index.");
            return Q;
        }
    }
}

[Verifiable]
public static class IbcApp
{
    public static long Same(IbcQty q)
    {
        Spec.Ensures<long>(r => r == q.Value, "Wrong: the conversion to long multiplies by ten.");
        return new IbcHolder(q)[0];
    }

    public static long SameBlock(IbcQty q)
    {
        Spec.Ensures<long>(r => r == q.Value, "Wrong: the conversion to long multiplies by ten.");
        return new IbcHolder(q)[0L];
    }
}
