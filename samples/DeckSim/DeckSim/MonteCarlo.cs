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

/// <summary>A paired comparison: trial i of both decks uses seed i, so they face the same shuffles and disruption.</summary>
public sealed record PairedComparison(DeckReport Baseline, DeckReport Candidate)
{
    public double FitnessDelta => Candidate.MeanFitness - Baseline.MeanFitness;
    public double TurnToKillDelta => Candidate.MeanTurnToKill - Baseline.MeanTurnToKill;
    public int CandidateFitterTrials => Baseline.Results.Zip(Candidate.Results).Count(p => p.Second.FitnessMilli > p.First.FitnessMilli);
    public int CandidateFasterTrials => Baseline.Results.Zip(Candidate.Results).Count(p => p.Second.TurnToKill < p.First.TurnToKill);
}

public static class MonteCarlo
{
    public static DeckReport Run(Deck deck, int trials, int baseSeed = 1, SimOptions? options = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(trials, 1);
        var results = new TrialResult[trials];
        Parallel.For(0, trials, i => results[i] = new Simulator(deck, unchecked(baseSeed + i), options).Run());
        return Summarise(deck.Name, [.. results], options ?? new SimOptions());
    }

    public static PairedComparison Compare(Deck baseline, Deck candidate, int trials, int baseSeed = 1, SimOptions? options = null) =>
        new(Run(baseline, trials, baseSeed, options), Run(candidate, trials, baseSeed, options));

    private static DeckReport Summarise(string name, ImmutableArray<TrialResult> results, SimOptions options) =>
        new(
            name,
            results.Length,
            results.Average(r => r.FitnessMilli / 1000.0),
            results.Average(r => (double)r.TurnToKill),
            results.Count(r => r.TurnToKill <= options.MaxTurns) / (double)results.Length,
            results.Average(r => r.SynergyMilli / 1000.0),
            results.Average(r => r.CloseoutMilli / 1000.0),
            results.Average(r => r.ResilienceMilli / 1000.0),
            results.Average(r => r.CombatTenths / 10.0),
            results.Average(r => r.DrainTenths / 10.0),
            results.Average(r => (double)r.DeadDrawTurns),
            results.Average(r => (double)r.TerraReanimations),
            results.Count(r => r.Mulligans > 0) / (double)results.Length,
            results);
}
