namespace DeckSim;

/// <summary>
/// How often the opponents disrupt, and with what. One event at most per opponent cycle.
/// The schedule comes from its own random stream, so two decks run with the same seed face the same events.
/// </summary>
public sealed record DisruptionProfile(double EventChance, double ThreatWeight, double WipeWeight, double GraveyardHateWeight)
{
    public static DisruptionProfile Benchmark { get; } = new(0.6, 0.5, 0.25, 0.25);
    public static DisruptionProfile None { get; } = new(0.0, 1.0, 0.0, 0.0);

    public DisruptionKind? Sample(SeededRng rng)
    {
        if (rng.NextDouble() >= EventChance)
        {
            return null;
        }

        var roll = rng.NextDouble() * (ThreatWeight + WipeWeight + GraveyardHateWeight);
        if (roll < ThreatWeight)
        {
            return DisruptionKind.Threat;
        }

        return roll < ThreatWeight + WipeWeight ? DisruptionKind.Wipe : DisruptionKind.GraveyardHate;
    }
}
