// #252 controls: auto-properties are still stored fields, and a partial method's contract and recursion measure, written
// in its implementing declaration, are used at its calls.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record PmpR
{
    public int X { get; init; }
}

[Verifiable]
public static partial class PartialMembersProved
{
    public static partial int Inc(int x);

    public static partial int Zero(int n);

    public static bool Stored()
    {
        Spec.Ensures<bool>(r => r, "An auto-property stores what is assigned.");
        return new PmpR { X = 5 }.X == 5 && (new PmpR() with { X = 3 }).X == 3;
    }

    public static bool Four()
    {
        Spec.Ensures<bool>(r => r, "Inc's postcondition holds at the call.");
        return Inc(3) == 4;
    }

    public static bool Z(int n)
    {
        Spec.Requires(n >= 0 && n <= 50, "A small count.");
        Spec.Ensures<bool>(r => r, "Zero returns 0.");
        return Zero(n) == 0;
    }
}

public static partial class PartialMembersProved
{
    public static partial int Inc(int y)
    {
        Spec.Requires(y < 100, "Small enough not to overflow.");
        Spec.Ensures<int>(r => r == y + 1, "One more.");
        return y + 1;
    }

    public static partial int Zero(int n)
    {
        Spec.Requires(n >= 0 && n <= 50, "A small count, so the recursion is shallow.");
        Spec.Decreases(n, "n goes down by one.");
        Spec.Ensures<int>(r => r == 0, "Always zero.");
        return n == 0 ? 0 : Zero(n - 1);
    }
}
