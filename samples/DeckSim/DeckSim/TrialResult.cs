using System.Collections.Immutable;

namespace DeckSim;

/// <summary>What one trial produced.</summary>
public sealed record TrialResult(
    int TurnToKill,
    ImmutableArray<int> CumulativePressureTenths,
    int CombatTenths,
    int DrainTenths,
    double SynergyPoints,
    int DeadDrawTurns,
    int DisruptionChecks,
    int ResilienceSumMilli,
    int Mulligans,
    int CommanderCasts,
    int TerraReanimations,
    int SynergyMilli,
    int CloseoutMilli,
    int ResilienceMilli,
    int FitnessMilli);
