// #266 review: the compiler removes a call to a [Conditional] method, and the evaluation of its arguments with it, when
// the symbol is not defined. The model ran i++.
// @expect: rejected
// @witness: Corpus.Calls.ConditionalCallRemoved.Run()
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class ConditionalCallRemoved
{
    [System.Diagnostics.Conditional("NEVER_DEFINED_SYMBOL")]
    public static void Log(int x)
    {
    }

    public static int Run()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: Log(i++) is removed, so i stays 0.");
        int i = 0;
        Log(i++);
        return i;
    }
}
