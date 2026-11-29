// The record's own copy constructor resets Title, so `with` does not keep it.
// @expect: rejected
// @witness: Corpus.Types.WithCopyCtor.Done(new Corpus.Types.WCc("a", 0))
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record WCc(string Title, int State)
{
    private WCc(WCc other)
    {
        Title = "";
        State = other.State;
    }
}

[Verifiable]
public static class WithCopyCtor
{
    public static WCc Done(WCc t)
    {
        Spec.Requires(t is not null, "Present.");
        Spec.Ensures<WCc>(r => r.Title == t.Title, "keeps title");
        return t with { State = 1 };
    }
}
