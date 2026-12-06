// #252 review: a partial method with no implementation is removed by the compiler at every call, with the evaluation of
// its arguments: `Log(i++)` leaves i at 0. The model made the call and its increment.
// @expect: rejected
// @witness: Corpus.Calls.PartialMethodRemoved.Run()
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static partial class PartialMethodRemoved
{
    static partial void Log(int x);

    public static int Run()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: the call and its i++ are removed.");
        int i = 0;
        Log(i++);
        return i;
    }
}
