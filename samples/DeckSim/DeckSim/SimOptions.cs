namespace DeckSim;

/// <summary>Tunable constants of the model. The defaults are the spec's values.</summary>
public sealed record SimOptions
{
    public int MaxTurns { get; init; } = 8;
    public int MillCount { get; init; } = 3;
    public int LootCount { get; init; } = 2;
    public double ChainAlpha { get; init; } = 0.35;
    public double DeadDrawPenalty { get; init; } = 1.5;
    public int DrainTenthsPerTrigger { get; init; } = 30;
    public DisruptionProfile Disruption { get; init; } = DisruptionProfile.Benchmark;

    /// <summary>When set, every phase checks VC-1 and VC-2. On by default; the cost is small.</summary>
    public bool CheckInvariants { get; init; } = true;
}
