// StInitProp's static property initializer calls SiPropNeed.Inverse with 0, which breaks its precondition.
// @expect: rejected
// @witness: Corpus.Types.StaticInitProperty.Read()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class SiPropNeed
{
    public static int Inverse(int n)
    {
        Spec.Requires(n > 0, "A positive divisor.");
        return 100 / n;
    }
}

[Verifiable]
public sealed record StInitProp(int A)
{
    public static int Share { get; } = SiPropNeed.Inverse(0);
}

public static class StaticInitProperty
{
    public static int Read() => StInitProp.Share;
}
