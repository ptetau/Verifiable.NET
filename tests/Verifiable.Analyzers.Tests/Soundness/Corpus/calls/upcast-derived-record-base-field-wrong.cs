// Seen as its base record, an UpPair is its Size; its own Other plays no part. An upcast that took the wrong field of
// the derived record would prove that the base Size is Other (#243).
// @expect: rejected
// @witness: Corpus.Calls.UpcastWrongField.OtherThroughBase(new Corpus.Calls.UpPair(1, 2))
using Verifiable.Contracts;

namespace Corpus.Calls;

public record UpPairBase(int Size);

public sealed record UpPair(int Size, int Other) : UpPairBase(Size);

[Verifiable]
public static class UpcastWrongField
{
    public static int SizeOf(UpPairBase s)
    {
        Spec.Requires(s is not null, "A value.");
        Spec.Ensures<int>(r => r == s.Size, "The base size.");
        return s.Size;
    }

    public static int OtherThroughBase(UpPair p)
    {
        Spec.Requires(p is not null, "A pair.");
        Spec.Ensures<int>(r => r == p.Other, "Wrong: the base type sees Size, not Other.");
        return SizeOf(p);
    }
}
