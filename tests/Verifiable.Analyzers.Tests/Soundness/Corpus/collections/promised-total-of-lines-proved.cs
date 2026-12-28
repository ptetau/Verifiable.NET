// A promised rule (decision 0018): a total equals the sum of its lines. An amount is limited by its type, so that no sum
// can be too large for a decimal.
// @expect: proved
using System;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[TypeAlias<decimal>("An amount in cents, of at most a million million.")]
public readonly partial record struct TlMoney
{
    public static bool IsValid(decimal value) => value >= -1_000_000_000_000m && value <= 1_000_000_000_000m && decimal.Round(value, 2) == value;
}

[Verifiable]
public sealed record TlLine(string Text, TlMoney Net, long Units);

[Verifiable]
public static class PromisedTotalOfLines
{
    public static decimal Money(ImmutableList<TlLine> lines)
    {
        Spec.Ensures<decimal>(r => r == Spec.Sum(0, lines.Count, k => lines[k].Net.Value), "The total is the sum of the lines.");
        var total = 0m;
        for (var i = 0; i < lines.Count; i++)
        {
            Spec.LoopInvariant(i >= 0 && i <= lines.Count, "In range.");
            Spec.LoopInvariant(total >= -1_000_000_000_000m * i && total <= 1_000_000_000_000m * i, "Each line adds at most a million million.");
            Spec.LoopInvariant(total == Spec.Sum(0, i, k => lines[k].Net.Value), "The sum so far.");
            Spec.Decreases(lines.Count - i, "One line fewer each time.");
            total += lines[i].Net.Value;
        }

        return total;
    }

    public static Int128 WholeUnits(ImmutableList<TlLine> lines)
    {
        Spec.Ensures<Int128>(r => (decimal)r == Spec.Sum(0, lines.Count, k => (decimal)lines[k].Units), "The total is the sum of the lines.");
        Int128 total = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            Spec.LoopInvariant(i >= 0 && i <= lines.Count, "In range.");
            Spec.LoopInvariant(total >= (Int128)long.MinValue * i && total <= (Int128)long.MaxValue * i, "Each line adds at most a long.");
            Spec.LoopInvariant((decimal)total == Spec.Sum(0, i, k => (decimal)lines[k].Units), "The sum so far.");
            Spec.Decreases(lines.Count - i, "One line fewer each time.");
            total += lines[i].Units;
        }

        return total;
    }
}
