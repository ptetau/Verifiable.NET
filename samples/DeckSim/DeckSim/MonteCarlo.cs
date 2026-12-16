using System.Collections.Immutable;

namespace DeckSim;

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
