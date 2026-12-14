// #350 control: a holder that is not [Verifiable], whose static initialization computes values that cannot fail (constant
// arithmetic, a Substring in range, a division by a non-zero constant in its static constructor), is proved where verified
// code reads it: the prover checks that initialization for the reader.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

public static class SpcHolder
{
    public static readonly int K = 10 / 5;
    public static readonly string S = "abc".Substring(1);
    public static readonly int M;

    static SpcHolder()
    {
        M = 84 / 2;
    }
}

[Verifiable]
public static class SpcDemo
{
    public static int F()
    {
        Spec.Ensures<int>(r => r == 1, "Returns one.");
        return SpcHolder.K > 0 && SpcHolder.M > 0 ? 1 : 1;
    }

    public static int G()
    {
        Spec.Ensures<int>(r => r == 1, "Returns one.");
        return SpcHolder.S == "bc" ? 1 : 1;
    }
}
