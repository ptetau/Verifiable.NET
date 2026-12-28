// OrderBy puts every item in order and keeps them all (decision 0017).
// @expect: proved
using System;
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

public sealed record SortedLine(DateOnly Date, string Account, long Units, decimal Rate);

[Verifiable]
public static class Sorting
{
    public static ImmutableList<SortedLine> ByDate(ImmutableList<SortedLine> lines)
    {
        Spec.Ensures<ImmutableList<SortedLine>>(r => r.Count == lines.Count, "None lost.");
        Spec.Ensures<ImmutableList<SortedLine>>(r => Spec.ForAll(0, r.Count, i => Spec.ForAll(i + 1, r.Count, k => r[i].Date <= r[k].Date)), "In order.");
        return lines.OrderBy(l => l.Date).ToImmutableList();
    }

    public static ImmutableList<SortedLine> LargestFirst(ImmutableList<SortedLine> lines)
    {
        Spec.Ensures<ImmutableList<SortedLine>>(r => r.Count < 2 || r[0].Units >= r[1].Units, "Largest first.");
        return lines.OrderByDescending(l => l.Units).ToImmutableList();
    }

    public static ImmutableArray<long> Values(ImmutableArray<long> values)
    {
        Spec.Requires(!values.IsDefault, "Some values.");
        Spec.Ensures<ImmutableArray<long>>(r => r.Length == values.Length && (r.Length < 2 || r[0] <= r[1]), "In order.");
        return values.Order().ToImmutableArray();
    }

    public static ImmutableList<SortedLine> ByDateThenUnits(ImmutableList<SortedLine> lines)
    {
        Spec.Ensures<ImmutableList<SortedLine>>(
            r => r.Count < 2 || r[0].Date < r[1].Date || (r[0].Date == r[1].Date && r[0].Units >= r[1].Units), "By date, then the largest first.");
        return lines.OrderBy(l => l.Date).ThenByDescending(l => l.Units).ToImmutableList();
    }

    public static ImmutableList<SortedLine> StillBalanced(ImmutableList<SortedLine> lines)
    {
        Spec.Requires(lines.All(l => l.Units > 0), "Each is positive.");
        Spec.Ensures<ImmutableList<SortedLine>>(r => r.All(l => l.Units > 0), "Each still is.");
        return lines.OrderBy(l => l.Rate).ToImmutableList();
    }

    public static ImmutableList<SortedLine> OpenOnly(ImmutableList<SortedLine> lines)
    {
        Spec.Ensures<ImmutableList<SortedLine>>(r => r.All(l => l.Units != 0), "Only open ones.");
        Spec.Ensures<ImmutableList<SortedLine>>(r => r.Count == lines.Count(l => l.Units != 0), "All of them.");
        Spec.Ensures<ImmutableList<SortedLine>>(r => r.Count < 2 || r[0].Date <= r[1].Date, "In order.");
        return lines.Where(l => l.Units != 0).OrderBy(l => l.Date).ToImmutableList();
    }

    public static ImmutableList<SortedLine> ByAccount(ImmutableList<SortedLine> lines)
    {
        Spec.Ensures<ImmutableList<SortedLine>>(r => r.Count < 2 || string.CompareOrdinal(r[0].Account, r[1].Account) <= 0, "In order of code.");
        return lines.OrderBy(l => l.Account, StringComparer.Ordinal).ToImmutableList();
    }

    public static long Least(ImmutableList<SortedLine> lines)
    {
        Spec.Requires(lines.Count > 0, "At least one.");
        Spec.Ensures<long>(r => lines.All(l => r <= l.Units), "The least.");
        return lines.OrderBy(l => l.Units).First().Units;
    }

    public static ImmutableList<long> TwoOldest(ImmutableList<SortedLine> lines)
    {
        Spec.Ensures<ImmutableList<long>>(r => r.Count <= 2, "Two at most.");
        return lines.OrderBy(l => l.Date).Take(2).Select(l => l.Units).ToImmutableList();
    }

    public static ImmutableList<SortedLine> TiesKeepTheirOrder()
    {
        var date = new DateOnly(2026, 1, 1);
        ImmutableList<SortedLine> lines = [new(date, "b", 2, 1m), new(date, "a", 1, 1m)];
        Spec.Ensures<ImmutableList<SortedLine>>(r => r.Count == 2 && r[0].Units == 2 && r[1].Units == 1, "A tie changes nothing.");
        return lines.OrderBy(l => l.Date).ToImmutableList();
    }

    public static ImmutableList<SortedLine> SameItems(ImmutableList<SortedLine> lines)
    {
        Spec.Requires(lines.Any(l => l.Units == 7), "One of seven.");
        Spec.Ensures<ImmutableList<SortedLine>>(r => r.Any(l => l.Units == 7), "It is still there.");
        return lines.OrderBy(l => l.Date).ToImmutableList();
    }

    public static ImmutableList<SortedLine> InARule(ImmutableList<SortedLine> lines)
    {
        Spec.Ensures<ImmutableList<SortedLine>>(r => r.Count == 0 || r[0] == lines.OrderBy(l => l.Date).First(), "The same sort is the same.");
        return lines.OrderBy(l => l.Date).ToImmutableList();
    }

    public static ImmutableList<SortedLine> SameTotal(ImmutableList<SortedLine> lines, string account)
    {
        Spec.Ensures<ImmutableList<SortedLine>>(
            r => Spec.Sum(0, r.Count, k => (decimal)r[k].Units) == Spec.Sum(0, lines.Count, k => (decimal)lines[k].Units), "The total is the same.");
        Spec.Ensures<ImmutableList<SortedLine>>(
            r => Spec.Sum(0, r.Count, k => r[k].Account == account ? (decimal)r[k].Units : 0m) ==
                 Spec.Sum(0, lines.Count, k => lines[k].Account == account ? (decimal)lines[k].Units : 0m), "So is the balance of an account.");
        Spec.Ensures<ImmutableList<SortedLine>>(r => r.Count(l => l.Units > 0) == lines.Count(l => l.Units > 0), "So is a count.");
        return lines.OrderBy(l => l.Date).ThenBy(l => l.Units).ToImmutableList();
    }
}
