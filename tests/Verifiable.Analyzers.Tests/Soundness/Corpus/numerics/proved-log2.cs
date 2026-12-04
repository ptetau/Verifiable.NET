// A correct program: Log2 is the position of the highest set bit; 0 gives 0; the shifted value is 1.
// @expect: proved
using System.Numerics;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class Log2Facts
{
    public static int Floor(uint x)
    {
        Spec.Requires(x > 0u, "Positive.");
        Spec.Ensures<int>(r => r >= 0 && r <= 31 && (x >> r) == 1u, "Shifting by the log leaves the top bit.");
        return BitOperations.Log2(x);
    }

    public static int OfZero(uint x)
    {
        Spec.Requires(x == 0u, "Zero.");
        Spec.Ensures<int>(r => r == 0, "BitOperations.Log2(0) is 0.");
        return BitOperations.Log2(x);
    }

    public static int OfInt(int x)
    {
        Spec.Requires(x >= 0, "Non-negative: int.Log2 throws for a negative value.");
        Spec.Ensures<int>(r => r >= 0 && r <= 30, "Below the sign bit.");
        return int.Log2(x);
    }
}
