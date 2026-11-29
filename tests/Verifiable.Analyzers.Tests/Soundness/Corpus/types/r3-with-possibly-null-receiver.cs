// `with` on a null record throws, so the postcondition is never reached normally.
// @expect: rejected
// @witness: Corpus.Types.WithNull.Done(null)
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record WNl(string Title, int State);

[Verifiable]
public static class WithNull
{
    public static WNl Done(WNl? t)
    {
        Spec.Ensures<WNl>(r => r.State == 1, "sets state");
        return t! with { State = 1 };
    }
}
