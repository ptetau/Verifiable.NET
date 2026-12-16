// codescore: structural metrics for each C# method, as the BAML codequality command gives them.
//
//   codescore gate [--base REF] [--limits "cognitive>15,..."] [PATH ...]
//       Score only the methods that the change touches, at the merge base with REF and now. Exit 1 when a touched
//       method is over a limit and is new, or got worse in that metric.
//   codescore map [--top N] [--json FILE] [--exclude TEXT]... [PATH ...]
//       Score every method under the paths, and rank projects, files and methods for remediation.
//   codescore conform FIXTURE_DIR
//       Check the scorer against FIXTURE_DIR/expected.json (hand-computed values for each metric rule).
//
// build/quality/codescore-metrics.md gives the rules. Each metric of a method depends only on the text of its file, so
// the gate parses only the changed files and measures only the touched methods.
// Exit codes: 0 passed, 1 over a limit (or a conform mismatch), 3 bad input (for example a file with a syntax error).
using System.Text.Json;
using Codescore;

try
{
    var options = new Dictionary<string, List<string>>(StringComparer.Ordinal);
    var positional = new List<string>();
    for (var i = 1; i < args.Length; i++)
    {
        if (args[i].StartsWith("--", StringComparison.Ordinal))
        {
            if (i + 1 >= args.Length) { throw new InputException($"{args[i]} needs a value"); }
            options.TryAdd(args[i], []);
            options[args[i]].Add(args[++i]);
        }
        else
        {
            positional.Add(args[i]);
        }
    }
    string Option(string name, string fallback) => options.TryGetValue(name, out var values) ? values[^1] : fallback;
    Console.OutputEncoding = new System.Text.UTF8Encoding(false);
    return args.FirstOrDefault() switch
    {
        "gate" => Gate.Run(Option("--base", "origin/main"), Option("--limits", Gate.DefaultLimits), positional),
        "map" => Map.Run(positional, options.GetValueOrDefault("--exclude", []), Option("--limits", Gate.DefaultLimits),
            int.Parse(Option("--top", "30"), System.Globalization.CultureInfo.InvariantCulture), options.GetValueOrDefault("--json")?[^1]),
        "conform" when positional.Count == 1 => Conform(positional[0]),
        _ => throw new InputException("usage: codescore gate|map|conform ... (see build/quality/codescore/Program.cs)"),
    };
}
catch (InputException e)
{
    Console.Error.WriteLine($"[codescore] {e.Message}");
    return 3;
}

// Check every function of each fixture file against expected.json: {file: {label: {metric: value}}}.
static int Conform(string folder)
{
    using var expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "expected.json")));
    var problems = new List<string>();
    var checkedValues = 0;
    foreach (var file in expected.RootElement.EnumerateObject())
    {
        var decls = Declarations.Members(Declarations.Parse(File.ReadAllText(Path.Combine(folder, file.Name)), file.Name))
            .SelectMany(Declarations.WithLocals).ToList();
        var byName = decls.ToLookup(d => d.Name, StringComparer.Ordinal);
        var got = decls.ToDictionary(d => d.Label(byName[d.Name].Count()), d => Metrics.Measure(d, [.. byName[d.Name]]), StringComparer.Ordinal);
        foreach (var function in file.Value.EnumerateObject())
        {
            if (!got.TryGetValue(function.Name, out var scores))
            {
                problems.Add($"{file.Name}: no function '{function.Name}'");
                continue;
            }
            foreach (var metric in function.Value.EnumerateObject())
            {
                checkedValues++;
                if (scores[metric.Name] != metric.Value.GetInt64())
                {
                    problems.Add($"{file.Name}: {function.Name} {metric.Name} is {scores[metric.Name]}, expected {metric.Value.GetInt64()}");
                }
            }
        }
        problems.AddRange(got.Keys.Where(k => !file.Value.TryGetProperty(k, out _)).Select(k => $"{file.Name}: {k} has no expected values"));
    }
    problems.ForEach(p => Console.WriteLine("conform error: " + p));
    Console.WriteLine($"conform {(problems.Count == 0 ? "ok" : "failed")}: {checkedValues} values checked, {problems.Count} problems");
    return problems.Count == 0 ? 0 : 1;
}
