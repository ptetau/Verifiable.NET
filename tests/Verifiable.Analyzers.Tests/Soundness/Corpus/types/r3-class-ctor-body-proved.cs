// Correct: the constructor of a class stores its arguments with plain assignments, which the prover follows as for a struct.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed class CcbPair
{
    public int A { get; }
    public int B { get; }

    public CcbPair(int a, int b)
    {
        A = a;
        B = b;
    }
}

[Verifiable]
public static class ClassCtorBody
{
    public static int First(int a, int b)
    {
        Spec.Ensures<int>(r => r == a, "A holds the first argument.");
        return new CcbPair(a, b).A;
    }

    public static bool Built(int a, int b)
    {
        Spec.Ensures<bool>(r => !r, "A new object is not null.");
        return new CcbPair(a, b) == null;
    }
}
