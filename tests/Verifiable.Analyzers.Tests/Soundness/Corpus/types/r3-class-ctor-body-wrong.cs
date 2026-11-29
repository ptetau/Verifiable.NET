// The class constructor stores b in B, not in A.
// @expect: rejected
// @witness: Corpus.Types.ClassCtorBodyWrong.First(1, 2)
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed class CcwPair
{
    public int A { get; }
    public int B { get; }

    public CcwPair(int a, int b)
    {
        A = a;
        B = b;
    }
}

[Verifiable]
public static class ClassCtorBodyWrong
{
    public static int First(int a, int b)
    {
        Spec.Ensures<int>(r => r == b, "Claims A holds the second argument.");
        return new CcwPair(a, b).A;
    }
}
