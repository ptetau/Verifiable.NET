// Look-alikes of r3-unsat-type-invariants and r3-unsat-type-alias whose rules do admit values, so they stay proved.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record R3SatWindow(int Start, int End)
{
    [Invariant("A window starts before it ends.", Clause = "W1")]
    public bool Ordered => Start < End;

    [Invariant("Windows are at most an hour long.", Clause = "W2")]
    public bool Short => End - Start <= 60;
}

[TypeAlias<int>("Percentages are between 0 and 100.", Clause = "R1")]
public readonly partial record struct R3SatPercent
{
    public static bool IsValid(int value) => value >= 0 && value <= 100;
}

[Verifiable]
public static class R3SatTypes
{
    public static int Length(R3SatWindow w)
    {
        Spec.Ensures<int>(r => r > 0 && r <= 60, "A window lasts between one and sixty minutes.");
        return w.End - w.Start;
    }

    public static int Off(R3SatPercent p)
    {
        Spec.Ensures<int>(r => r >= 0 && r <= 100, "A percentage.");
        return p.Value;
    }
}
