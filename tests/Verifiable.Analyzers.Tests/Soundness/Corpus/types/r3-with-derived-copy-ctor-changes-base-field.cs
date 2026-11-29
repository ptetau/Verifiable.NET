// A derived record's copy constructor changes a base field, and `with` on a base-typed value runs it.
// @expect: rejected
// @witness: Corpus.Types.WithDerived.Done(new Corpus.Types.WDer(5, 1))
using Verifiable.Contracts;

namespace Corpus.Types;

public record WBase(int A, int B);

public sealed record WDer(int A, int B) : WBase(A, B)
{
    private WDer(WDer other) : base(other)
    {
        A = 0;
    }
}

[Verifiable]
public static class WithDerived
{
    public static WBase Done(WBase t)
    {
        Spec.Requires(t is not null, "Present.");
        Spec.Ensures<WBase>(r => r.A == t.A, "keeps A");
        return t with { B = 2 };
    }
}
