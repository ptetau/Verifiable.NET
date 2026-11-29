// BcInitOk's property initializer only passes the helper a positive argument, so its precondition holds.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class BcNeedOk
{
    public static int Inverse(int n)
    {
        Spec.Requires(n > 0, "A positive divisor.");
        return 100 / n;
    }
}

[Verifiable]
public sealed record BcInitOk(int N)
{
    public int Share { get; } = BcNeedOk.Inverse(N > 0 ? N : 1);
}
