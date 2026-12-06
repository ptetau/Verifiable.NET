// #266 re-review: `??=` in a lemma argument. The compiler removes the lemma call with its arguments; the model ran the
// assignment. (The symbol is written as a constant expression so the corpus runner, which keeps lemma calls that name
// VERIFIABLE_SPEC literally, leaves this one to the compiler.)
// @expect: rejected
// @witness: Corpus.Calls.GhostLemmaCoalesce.Run()
using System.Diagnostics;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class GhostLemmaCoalesce
{
    [Ghost, Conditional("VERIFIABLE" + "_SPEC")]
    public static void Lem(int x)
    {
    }

    public static int Run()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: the lemma call and its i ??= 1 are removed, so i stays null.");
        int? i = null;
        Lem(i ??= 1);
        return i ?? 0;
    }
}
