// A contract names a checked method with a loop, and the code calls it with the same arguments (decision 0017).
// @expect: proved
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record NamedLine(int Account, long Units)
{
    public int Digits()
    {
        var left = Account < 0 ? 0 : Account;
        var digits = 0;
        while (left > 0)
        {
            Spec.LoopInvariant(left >= 0 && digits >= 0 && digits <= 20, "Few.");
            Spec.Decreases(left);
            left /= 10;
            digits = digits < 20 ? digits + 1 : 20;
        }
        return digits;
    }

    public bool IsShort()
    {
        Spec.Ensures<bool>(r => r == (Digits() < 5), "Under five digits.");
        return Digits() < 5;
    }
}

[Verifiable]
public static class NamedMethodWithLoop
{
    public static decimal Total(ImmutableList<NamedLine> lines)
    {
        var total = 0m;
        for (var i = 0; i < lines.Count; i++)
        {
            Spec.LoopInvariant(i >= 0 && i <= lines.Count, "In range.");
            Spec.Decreases(lines.Count - i);
            total = total > 1000m ? 1000m : total + 1m;
        }
        return total;
    }

    public static decimal Fee(ImmutableList<NamedLine> lines)
    {
        Spec.Ensures<decimal>(r => r == (Total(lines) > 10m ? 5m : 0m), "Five when the total is over ten.");
        return Total(lines) > 10m ? 5m : 0m;
    }

    public static bool IsLarge(ImmutableList<NamedLine> lines, decimal limit)
    {
        Spec.Requires(Total(lines) > 100m, "Over a hundred.");
        Spec.Ensures<bool>(r => r == (limit < 100m || r), "Follows from the rule on the way in.");
        return Total(lines) > limit || limit < 100m;
    }

    public static int CountLarge(ImmutableList<NamedLine> lines, int step)
    {
        Spec.Requires(Spec.ForAll(0, 10, k => Weight(k, step) == 1), "Each weighs one.");
        Spec.Ensures<int>(r => r == 1, "The third too.");
        return Weight(3, step);
    }

    public static int Weight(int k, int step)
    {
        var weight = k;
        for (var i = 0; i < 3; i++)
        {
            Spec.LoopInvariant(i >= 0 && i <= 3, "In range.");
            Spec.Decreases(3 - i);
            weight = weight > step ? 1 : 2;
        }
        return weight;
    }

    // A caller of a method whose rule names Total learns it about its own call of Total.
    public static decimal Net(ImmutableList<NamedLine> lines)
    {
        Spec.Ensures<decimal>(r => r == 0m || r == 5m, "Free up to ten.");
        var total = Total(lines);
        return total <= 10m ? Fee(lines) : 5m;
    }
}
