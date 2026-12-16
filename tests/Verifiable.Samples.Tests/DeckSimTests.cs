using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using DeckSim;
using DeckSim.Kernel;
using GalaxyCheck;
using Xunit;

namespace Verifiable.Samples.Tests;

/// <summary>The verification conditions VC-1 to VC-5 of the deck simulator spec, plus loader and kernel checks.</summary>
public sealed class DeckSimTests
{
    private static readonly Deck Stock = DeckLoader.Load(BundledDeck("terra-stock.json"));
    private static readonly Deck Upgraded = DeckLoader.Load(BundledDeck("terra-upgraded.json"));
    private static readonly Deck Cantrip = DeckLoader.CantripControl();

    private static string BundledDeck(string file) => Path.Combine(System.AppContext.BaseDirectory, "Decks", file);

    // VC-1, VC-2 and VC-3 are asserted inside the simulator at every phase boundary and at every Terra return;
    // a breach throws InvariantViolationException. These runs drive every deck through many traces.
    [Theory]
    [InlineData("stock")]
    [InlineData("upgraded")]
    [InlineData("cantrip")]
    public void EveryPhaseKeepsZonePartitionAndCommanderContainment(string name)
    {
        var deck = name switch { "stock" => Stock, "upgraded" => Upgraded, _ => Cantrip };
        var report = MonteCarlo.Run(deck, trials: 500, baseSeed: 77);
        Assert.Equal(500, report.Results.Length);
        Assert.All(report.Results, r => Assert.InRange(r.TurnToKill, 1, 9));
    }

    [Fact]
    public void AnySeedRunsWithoutBreakingAnInvariant() =>
        (from seed in Gen.Int32()
         from pick in Gen.Int32().Between(0, 2)
         select (seed, pick)).ForAll(x =>
        {
            var deck = x.pick switch { 0 => Stock, 1 => Upgraded, _ => Cantrip };
            var result = new Simulator(deck, x.seed).Run();
            return result.FitnessMilli is >= 0 and <= 1_000
                && result.CumulativePressureTenths.Length == 8
                && result.CumulativePressureTenths.Zip(result.CumulativePressureTenths.Skip(1)).All(p => p.First <= p.Second);
        }).Assert(iterations: 60);

    [Fact]
    public void TerraNeverReturnsACreatureWithPowerAboveThree()
    {
        // Every creature in this deck has power 4, and the deck mills itself hard: Terra must find no target.
        var commander = new Card(1, "Terra, Herald of Hope", 3, CardType.Creature, 3, Tag.Evasion);
        var cards = Enumerable.Range(2, 37).Select(id => new Card(id, "Swamp", 0, CardType.Land, 0, Tag.None))
            .Concat(Enumerable.Range(39, 31).Select(id => new Card(id, "Big Miller", 2, CardType.Creature, 4, Tag.Mill)))
            .Concat(Enumerable.Range(70, 31).Select(id => new Card(id, "Loot Spell", 1, CardType.Sorcery, 0, Tag.Loot)))
            .ToList();
        var deck = Deck.Create("Power 4 only", commander, cards);

        var report = MonteCarlo.Run(deck, trials: 300, baseSeed: 5);

        Assert.All(report.Results, r => Assert.Equal(0, r.TerraReanimations));
    }

    [Fact]
    public void Vc4_CantripDeckHasZeroClosingPowerAndZeroFitness()
    {
        var report = MonteCarlo.Run(Cantrip, trials: 1_000, baseSeed: 1);

        Assert.All(report.Results, r =>
        {
            Assert.Equal(0, r.CumulativePressureTenths[^1]);
            Assert.Equal(0, r.CloseoutMilli);
            Assert.Equal(0, r.FitnessMilli);
        });
    }

    [Fact]
    public void Vc4_ZeroCloseoutOrResilienceForcesZeroFitness() =>
        (from syn in Gen.Int32().Between(0, 1_000)
         from other in Gen.Int32().Between(0, 1_000)
         select (syn, other)).ForAll(x =>
            Scoring.FitnessMilli(x.syn, 0, x.other) == 0 && Scoring.FitnessMilli(x.syn, x.other, 0) == 0).Assert(iterations: 100);

    [Fact]
    public void Vc5_UpgradedDeckIsFitterAndFasterOverPairedSeeds()
    {
        var comparison = MonteCarlo.Compare(Stock, Upgraded, trials: 1_000, baseSeed: 1);

        Assert.True(
            comparison.Candidate.MeanFitness > comparison.Baseline.MeanFitness,
            string.Create(CultureInfo.InvariantCulture, $"E[F] upgraded {comparison.Candidate.MeanFitness:0.000} should beat stock {comparison.Baseline.MeanFitness:0.000}."));
        Assert.True(
            comparison.Candidate.MeanTurnToKill < comparison.Baseline.MeanTurnToKill,
            string.Create(CultureInfo.InvariantCulture, $"E[TTK] upgraded {comparison.Candidate.MeanTurnToKill:0.00} should be below stock {comparison.Baseline.MeanTurnToKill:0.00}."));
    }

    [Fact]
    public void SameSeedGivesTheSameTrial()
    {
        var first = new Simulator(Upgraded, 42).Run();
        var second = new Simulator(Upgraded, 42).Run();

        Assert.Equal(first.CumulativePressureTenths.ToArray(), second.CumulativePressureTenths.ToArray());
        Assert.Equal(first.FitnessMilli, second.FitnessMilli);
    }

    [Fact]
    public void PairedDecksFaceTheSameDisruptionSchedule()
    {
        var comparison = MonteCarlo.Compare(Stock, Upgraded, trials: 200, baseSeed: 9);

        Assert.All(
            comparison.Baseline.Results.Zip(comparison.Candidate.Results),
            p => Assert.Equal(p.First.DisruptionChecks, p.Second.DisruptionChecks));
    }

    [Fact]
    public void LoaderRefusesADeckThatIsNotOneHundredCards()
    {
        const string json = """
            { "commander": { "name": "Terra", "mv": 3, "type": "Creature", "power": 3 },
              "cards": [ { "name": "Plains", "count": 98, "type": "Land" } ] }
            """;

        Assert.Throws<InvalidDeckException>(() => DeckLoader.Parse(json));
    }

    [Fact]
    public void LoaderRefusesAnUnknownTag()
    {
        const string json = """
            { "commander": { "name": "Terra", "mv": 3, "type": "Creature", "power": 3 },
              "cards": [ { "name": "Plains", "count": 98, "type": "Land" },
                         { "name": "Odd", "mv": 1, "type": "Sorcery", "tags": ["storm"] } ] }
            """;

        var error = Assert.Throws<InvalidDeckException>(() => DeckLoader.Parse(json));
        Assert.Contains("storm", error.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ManaPaymentSpendsThePoolBeforeTreasures() =>
        (from pool in Gen.Int32().Between(0, 20)
         from treasures in Gen.Int32().Between(0, 20)
         from cost in Gen.Int32().Between(0, 40)
         select (pool, treasures, cost)).ForAll(x =>
        {
            var paid = ManaRules.Pay(x.pool, x.treasures, x.cost);
            if (!paid.IsSuccess)
            {
                return x.pool + x.treasures < x.cost;
            }

            var spentFromPool = x.pool - paid.Value.PoolAfter;
            return spentFromPool + paid.Value.TreasuresSpent == x.cost
                && (paid.Value.TreasuresSpent == 0 || paid.Value.PoolAfter == 0)
                && paid.Value.IsNonNegative();
        }).Assert(iterations: 100);

    [Fact]
    public void TurnToKillIsTheFirstLethalTurn() =>
        Gen.Int32().Between(0, 60).ListOf().WithCount(8).ForAll(steps =>
        {
            var running = 0;
            var history = steps.Select(s => running += s).ToImmutableArray();
            var firstLethal = history.IndexOf(history.FirstOrDefault(p => p >= 400, -1));
            var expected = firstLethal < 0 ? 9 : firstLethal + 1;
            return Scoring.TurnToKill(history, 400) == expected;
        }).Assert(iterations: 100);
}
