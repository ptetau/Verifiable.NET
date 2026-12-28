// A spread puts the items of another immutable list or array in place, in order (decision 0017).
// @expect: proved
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record SpreadLine(int Account, long Units);

[Verifiable]
public static class SpreadProved
{
    public static ImmutableList<int> Append(ImmutableList<int> xs, int y)
    {
        Spec.Requires(xs.Count < 1000, "Small.");
        Spec.Ensures<ImmutableList<int>>(r => r.Count == xs.Count + 1 && r[xs.Count] == y, "One more, at the end.");
        Spec.Ensures<ImmutableList<int>>(r => Spec.ForAll(0, xs.Count, k => r[k] == xs[k]), "The rest is as it was.");
        return [.. xs, y];
    }

    public static ImmutableArray<int> Join(ImmutableArray<int> xs, int y, ImmutableList<int> zs)
    {
        Spec.Requires(!xs.IsDefault && xs.Length < 1000 && zs.Count < 1000, "Small.");
        Spec.Ensures<ImmutableArray<int>>(r => r.Length == xs.Length + 1 + zs.Count && r[xs.Length] == y, "All of them.");
        Spec.Ensures<ImmutableArray<int>>(r => Spec.ForAll(0, zs.Count, k => r[xs.Length + 1 + k] == zs[k]), "The last ones come last.");
        return [.. xs, y, .. zs];
    }

    public static ImmutableList<SpreadLine> Balanced(ImmutableList<SpreadLine> lines, int from, int to, long amount)
    {
        Spec.Requires(amount > 0 && amount < 1_000_000, "A sensible amount.");
        Spec.Requires(Spec.ForAll(0, lines.Count, k => lines[k] != null), "No missing lines.");
        Spec.Requires(Spec.Sum(0, lines.Count, k => (decimal)lines[k].Units) == 0m, "It balanced before.");
        Spec.Ensures<ImmutableList<SpreadLine>>(r => Spec.Sum(0, r.Count, k => (decimal)r[k].Units) == 0m, "It still balances.");
        return [.. lines, new SpreadLine(to, amount), new SpreadLine(from, -amount)];
    }

    public static ImmutableList<int> OfKnown(int a, int b)
    {
        Spec.Requires(a >= 0 && a < 1000 && b >= 0 && b < 1000, "Small.");
        Spec.Ensures<ImmutableList<int>>(r => Spec.Sum(0, r.Count, k => r[k]) == a + b, "Both.");
        ImmutableList<int> first = [a];
        return [.. first, b];
    }

    public static ImmutableList<string> KeepsNames(ImmutableList<string> names, string more) => [.. names, more];
}
