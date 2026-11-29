// A sealed record's synthesized copy constructor calls its base record's hand-written one, which resets a field.
// @expect: rejected
// @witness: Corpus.Types.WithBaseCopy.Done(new Corpus.Types.WSealed(5, 1, 0))
using Verifiable.Contracts;

namespace Corpus.Types;

public record WBaseCopy(int A, int B)
{
    protected WBaseCopy(WBaseCopy other)
    {
        A = 0;
        B = other.B;
    }
}

public sealed record WSealed(int A, int B, int C) : WBaseCopy(A, B);

[Verifiable]
public static class WithBaseCopy
{
    public static WSealed Done(WSealed t)
    {
        Spec.Ensures<WSealed>(r => r.A == t.A, "keeps A");
        return t with { C = 3 };
    }
}
