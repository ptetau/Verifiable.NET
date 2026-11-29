// `with` changes State, so claiming State is unchanged is wrong.
// @expect: rejected
// @witness: Corpus.Types.WithSealedWrong.Done(new Corpus.Types.WTask2("a", 0))
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record WTask2(string Title, int State);

[Verifiable]
public static class WithSealedWrong
{
    public static WTask2 Done(WTask2 t)
    {
        Spec.Requires(t is not null, "Present.");
        Spec.Ensures<WTask2>(r => r.State == t.State, "keeps state");
        return t with { State = 1 };
    }
}
