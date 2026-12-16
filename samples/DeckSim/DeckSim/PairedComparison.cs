using System.Collections.Immutable;

namespace DeckSim;

/// <summary>A paired comparison: trial i of both decks uses seed i, so they face the same shuffles and disruption.</summary>
public sealed record PairedComparison(DeckReport Baseline, DeckReport Candidate)
{
    public double FitnessDelta => Candidate.MeanFitness - Baseline.MeanFitness;
    public double TurnToKillDelta => Candidate.MeanTurnToKill - Baseline.MeanTurnToKill;
    public int CandidateFitterTrials => Baseline.Results.Zip(Candidate.Results).Count(p => p.Second.FitnessMilli > p.First.FitnessMilli);
    public int CandidateFasterTrials => Baseline.Results.Zip(Candidate.Results).Count(p => p.Second.TurnToKill < p.First.TurnToKill);
}
