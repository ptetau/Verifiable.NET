// #266 review: a [Ghost] lemma's call is removed by the compiler, and the evaluation of its arguments with it, so an
// argument that changes state does not change it at run time. (The symbol is written as a constant expression so the
// corpus runner, which keeps lemma calls that name VERIFIABLE_SPEC literally, leaves this one to the compiler.)
// @expect: rejected
// @witness: Corpus.Calls.GhostLemmaArgumentState.Run()
using System.Diagnostics;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class GlasLemma
{
    [Ghost, Conditional("VERIFIABLE" + "_SPEC")]
    public static void L(int x)
    {
        Spec.Requires(x >= 0, "Non-negative.");
        Spec.Ensures(x * 0 == 0, "Trivial.");
    }
}

[Verifiable]
public static class GhostLemmaArgumentState
{
    public static int Run()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: the lemma call and its i++ are removed, so i stays 0.");
        int i = 0;
        GlasLemma.L(i++);
        return i;
    }
}
