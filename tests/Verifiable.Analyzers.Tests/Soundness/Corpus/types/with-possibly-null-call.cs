// `with` on a possibly-null call result throws NullReferenceException when the call returns null.
// @expect: rejected
// @witness: Corpus.Types.WithNullCall.Done(false)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record WNc(int State);

[Verifiable]
public static class WithNullCall
{
    public static WNc? Get(bool flag)
    {
        Spec.Ensures<WNc?>(r => true, "May return null.");
        return flag ? new WNc(0) : null;
    }

    public static WNc Done(bool flag)
    {
        Spec.Ensures<WNc>(r => r.State == 1, "sets state");
        return Get(flag) with { State = 1 };
    }
}
