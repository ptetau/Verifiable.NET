// StInitField's static readonly field is initialized with SiNeed.Inverse(0), which breaks Inverse's precondition.
// @expect: rejected
// @witness: Corpus.Types.StaticInitPrecondition.Read()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class SiNeed
{
    public static int Inverse(int n)
    {
        Spec.Requires(n > 0, "A positive divisor.");
        return 100 / n;
    }
}

[Verifiable]
public static class StInitField
{
    public static readonly int Share = SiNeed.Inverse(0);
}

public static class StaticInitPrecondition
{
    public static int Read() => StInitField.Share;
}
