using System.Collections.Immutable;

namespace DeckSim;

/// <summary>The means of many trials of one deck.</summary>
public sealed record DeckReport(
    string Deck,
    int Trials,
    double MeanFitness,
    double MeanTurnToKill,
    double KillRate,
    double MeanSynergy,
    double MeanCloseout,
    double MeanResilience,
    double MeanCombatDamage,
    double MeanDrainDamage,
    double MeanDeadDrawTurns,
    double MeanTerraReanimations,
    double MulliganRate,
    ImmutableArray<TrialResult> Results);
