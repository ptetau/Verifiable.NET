// #304: the controls for member bodies with a conversion. A widening to long and a null converted to a nullable class are
// part of the value a property or indexer returns, and are followed: what is claimed here is what the CLR gives.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record PmbSquare(int Size);

// Unchecked like its callers: a body is only expanded in code that does its arithmetic the same way.
[Verifiable, UncheckedArithmetic]
public sealed record PmbH(int N)
{
    public long L => N;

    public long this[int i] => N;

    public PmbSquare? this[byte i] => null;
}

[Verifiable, UncheckedArithmetic]
public static class PmbApp
{
    public static long Next(int n)
    {
        Spec.Ensures<long>(r => r == (long)n + 1, "L is a long, so adding one does not wrap.");
        return new PmbH(n).L + 1;
    }

    public static long NextIndexed(int n)
    {
        Spec.Ensures<long>(r => r == (long)n + 1, "The indexer gives a long, so adding one does not wrap.");
        return new PmbH(n)[0] + 1;
    }

    public static bool Missing(int n)
    {
        Spec.Ensures<bool>(r => r, "The indexer gives null.");
        return new PmbH(n)[(byte)0] is null;
    }
}
