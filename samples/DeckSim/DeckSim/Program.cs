using System.Globalization;
namespace DeckSim;

internal static class Program
{
    private const string Usage = """
        decksim: Monte Carlo goldfish simulator for a Terra, Herald of Hope Commander deck.

        Usage:
          decksim run <deck> [--trials N] [--seed S] [--turns T] [--no-disruption]
          decksim compare <baseline> <candidate> [--trials N] [--seed S] [--turns T] [--no-disruption]
          decksim trace <deck> [--seed S] [--turns T] [--no-disruption]

        <deck> is a JSON file, or one of: stock, upgraded, cantrip.
        Exit codes: 0 done, 3 bad input.
        """;

    public static int Main(string[] args)
    {
        try
        {
            return args.Length == 0 ? Fail(Usage) : Dispatch(args);
        }
        catch (Exception e) when (e is InvalidDeckException or FileNotFoundException or FormatException or ArgumentException)
        {
            return Fail(e.Message);
        }
    }

    private static int Dispatch(string[] args)
    {
        var positional = args.Skip(1).TakeWhile(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        var trials = IntOption(args, "--trials", 1_000);
        var seed = IntOption(args, "--seed", 1);
        var options = new SimOptions
        {
            MaxTurns = IntOption(args, "--turns", 8),
            Disruption = args.Contains("--no-disruption") ? DisruptionProfile.None : DisruptionProfile.Benchmark,
        };

        switch (args[0])
        {
            case "run" when positional.Count == 1:
                Print(MonteCarlo.Run(ResolveDeck(positional[0]), trials, seed, options));
                return 0;
            case "compare" when positional.Count == 2:
                var comparison = MonteCarlo.Compare(ResolveDeck(positional[0]), ResolveDeck(positional[1]), trials, seed, options);
                Print(comparison.Baseline);
                Print(comparison.Candidate);
                Console.WriteLine(Invariant($"Paired over {trials} seeds: ΔF = {comparison.FitnessDelta:+0.000;-0.000}, ΔTTK = {comparison.TurnToKillDelta:+0.00;-0.00} turns"));
                Console.WriteLine(Invariant($"Candidate fitter in {comparison.CandidateFitterTrials} trials, faster in {comparison.CandidateFasterTrials}."));
                return 0;
            case "trace" when positional.Count == 1:
                var result = new Simulator(ResolveDeck(positional[0]), seed, options, Console.WriteLine).Run();
                Console.WriteLine(Invariant($"TTK {result.TurnToKill}, F {result.FitnessMilli / 1000.0:0.000} (syn {result.SynergyMilli / 1000.0:0.000}, close {result.CloseoutMilli / 1000.0:0.000}, int {result.ResilienceMilli / 1000.0:0.000})"));
                return 0;
            default:
                return Fail(Usage);
        }
    }

    private static Deck ResolveDeck(string name) => name switch
    {
        "stock" => DeckLoader.Load(BundledDeck("terra-stock.json")),
        "upgraded" => DeckLoader.Load(BundledDeck("terra-upgraded.json")),
        "cantrip" => DeckLoader.CantripControl(),
        _ => DeckLoader.Load(name),
    };

    private static string BundledDeck(string file) => Path.Combine(AppContext.BaseDirectory, "Decks", file);

    private static int IntOption(string[] args, string name, int fallback)
    {
        var i = Array.IndexOf(args, name);
        if (i < 0)
        {
            return fallback;
        }

        if (i + 1 >= args.Length || !int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value < 1)
        {
            throw new FormatException(name + " needs a positive whole number.");
        }

        return value;
    }

    private static void Print(DeckReport r)
    {
        Console.WriteLine(r.Deck);
        Console.WriteLine(Invariant($"  trials {r.Trials}   F {r.MeanFitness:0.000}   TTK40 {r.MeanTurnToKill:0.00}   kill rate {r.KillRate:P0}"));
        Console.WriteLine(Invariant($"  S_syn {r.MeanSynergy:0.000}   S_close {r.MeanCloseout:0.000}   S_int {r.MeanResilience:0.000}"));
        Console.WriteLine(Invariant($"  combat {r.MeanCombatDamage:0.0}   drain {r.MeanDrainDamage:0.0}   dead-draw turns {r.MeanDeadDrawTurns:0.00}   Terra returns {r.MeanTerraReanimations:0.00}   mulligan rate {r.MulliganRate:P0}"));
    }

    private static string Invariant(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 3;
    }
}
