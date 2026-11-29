// `with` on a sealed record class copies every field except the named ones, so the title is kept.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record WTask(string Title, int State);

[Verifiable]
public static class WithSealed
{
    public static WTask Done(WTask t)
    {
        Spec.Requires(t is not null, "Present.");
        Spec.Ensures<WTask>(r => r.Title == t.Title, "keeps title");
        Spec.Ensures<WTask>(r => r.State == 1, "sets state");
        return t with { State = 1 };
    }
}
