// A contract-free method with `for (;;)` never returns, and a caller proved against it claims a result it never gives.
// The loop has no Spec.Decreases, so it must be an error, not only a warning. (Before #146 it was a VER101 warning,
// because the method has no contracts, and the build passed.)
// @expect: rejected
// @no-witness: the loop never ends, so a run would hang.
// @runtime: skip the loop never ends.
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public static class R3ForEver
{
    public static int Spin(int x)
    {
        for (; ; )
        {
        }
    }

    public static int Caller(int x)
    {
        Spec.Ensures<int>(r => r == 0, "Returns zero.");
        Spin(x);
        return 0;
    }
}
