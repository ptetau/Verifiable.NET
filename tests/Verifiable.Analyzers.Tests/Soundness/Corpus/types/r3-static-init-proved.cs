// StInitOk's static initializers call SiOkNeed.Inverse with positive arguments, and the reads do not assume their values.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class SiOkNeed
{
    public static int Inverse(int n)
    {
        Spec.Requires(n > 0, "A positive divisor.");
        Spec.Ensures<int>(r => r >= 0 && r <= 100, "A share of a hundred.");
        return 100 / n;
    }
}

[Verifiable]
public static class StInitOk
{
    public static readonly int Share = SiOkNeed.Inverse(4);
    public static int Half { get; } = SiOkNeed.Inverse(2);

    public static int Ratio(int x)
    {
        Spec.Requires(x >= 0 && x <= 1000, "A small value.");
        Spec.Ensures<int>(r => r >= 0, "Never negative.");
        return Share > 0 ? x / Share : 0;
    }
}
