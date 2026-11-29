// BcInit's property initializer calls a helper that requires a positive argument, with the unchecked parameter N.
// @expect: rejected
// @witness: Corpus.Types.BaseCallInitializer.Make(0)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class BcNeed
{
    public static int Inverse(int n)
    {
        Spec.Requires(n > 0, "A positive divisor.");
        return 100 / n;
    }
}

[Verifiable]
public sealed record BcInit(int N)
{
    public int Share { get; } = BcNeed.Inverse(N);
}

public static class BaseCallInitializer
{
    public static int Make(int n)
    {
        return new BcInit(n).Share;
    }
}
