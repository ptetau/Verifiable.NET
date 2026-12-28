// A base record whose constructor has a body (#368): what it stores is not at its default.
// @expect: rejected
// @witness: Corpus.Types.BaseRecordBody.Extra(1)
using Verifiable.Contracts;

namespace Corpus.Types;

public abstract record NbBase
{
    protected NbBase()
    {
        Extra = 5;
    }

    public int Extra { get; init; }
}

public sealed record NbLeaf(int A) : NbBase;

[Verifiable]
public static class BaseRecordBody
{
    public static int Extra(int a)
    {
        Spec.Ensures<int>(r => r == 0, "Wrong: it is 5.");
        return new NbLeaf(a).Extra;
    }
}
