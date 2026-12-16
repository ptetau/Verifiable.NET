using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Codescore;

/// <summary>A function of the map: its scores, its debt and its place in the ranking.</summary>
internal sealed class MapRow(FunctionDecl decl, string label, string file, Scores scores)
{
    public FunctionDecl Decl { get; } = decl;

    public string Label { get; } = label;

    public string File { get; } = file;

    public Scores Scores { get; } = scores;

    public int FanIn { get; set; }

    public double Debt { get; set; }

    public double Priority { get; set; }

    public List<string> Over { get; set; } = [];
}

/// <summary>Scores every function under some paths, and ranks projects, files and functions for remediation.</summary>
internal static class Map
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static int Run(IReadOnlyList<string> paths, IReadOnlyList<string> exclude, string limitSpec, int top, string? jsonPath)
    {
        var limits = Gate.ParseLimits(limitSpec);
        var scope = paths.Count > 0 ? paths : ["src", "tests", "samples"];
        var files = Git.Text(["ls-files", "-z", "--", .. scope]).Split('\0')
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) && !exclude.Any(x => f.Contains(x, StringComparison.Ordinal)))
            .ToList();
        var scored = files.AsParallel().AsOrdered().Select(ScoreFile).ToList();
        var rows = scored.SelectMany(s => s.Rows).ToList();
        var errors = scored.Select(s => s.Error).OfType<string>().ToList();
        LinkFanIn(rows);
        var churn = Churn(scope);
        foreach (var row in rows)
        {
            row.Over = [.. limits.Where(l => row.Scores[l.Key] > l.Value).Select(l => l.Key)];
            row.Debt = Math.Round(limits.Sum(l => DebtOf(row.Scores, l.Key, l.Value)), 2);
            row.Priority = Math.Round(row.Debt * (1 + churn.GetValueOrDefault(row.File)), 1);
        }
        var fileRows = rows.GroupBy(r => r.File, StringComparer.Ordinal).Select(g => new FileRow(
                g.Key, g.Count(), g.Count(r => r.Over.Count > 0), Math.Round(g.Sum(r => r.Debt), 2), churn.GetValueOrDefault(g.Key),
                Math.Round(g.Sum(r => r.Debt) * (1 + churn.GetValueOrDefault(g.Key)), 1), g.MaxBy(r => r.Debt)!))
            .OrderByDescending(f => f.Priority).ThenBy(f => f.File, StringComparer.Ordinal).ToList();
        var ranked = rows.OrderByDescending(r => r.Priority).ThenByDescending(r => r.Debt)
            .ThenBy(r => r.File, StringComparer.Ordinal).ThenBy(r => r.Decl.Line).ToList();
        Console.WriteLine(Report(new Mapped(rows, fileRows, ranked, errors, files.Count), scope, limitSpec, top));
        if (jsonPath is not null)
        {
            File.WriteAllBytes(jsonPath, Json(limits, errors, fileRows, ranked));
        }
        return errors.Count > 0 ? 3 : 0;
    }

    /// <summary>How far a function is over one limit: the share above it. NPath counts by its logarithm.</summary>
    private static double DebtOf(Scores scores, string metric, int limit)
    {
        var value = scores[metric];
        var ratio = metric == "npath"
            ? System.Numerics.BigInteger.Log(System.Numerics.BigInteger.Max(value, 1)) / Math.Log(limit)
            : (double)value / limit;
        return Math.Max(0, ratio - 1);
    }

    private static (List<MapRow> Rows, string? Error) ScoreFile(string path)
    {
        try
        {
            var decls = Declarations.Members(Declarations.Parse(Git.ReadText(File.ReadAllBytes(path)), path))
                .SelectMany(Declarations.WithLocals).ToList();
            var byName = decls.ToLookup(d => d.Name, StringComparer.Ordinal);
            return ([.. decls.Select(d => new MapRow(d, d.Label(byName[d.Name].Count()), path, Metrics.Measure(d, [.. byName[d.Name]])))], null);
        }
        catch (UnparsedException e)
        {
            return ([], e.Message);
        }
    }

    /// <summary>Fan-in by name: the functions of the scored files whose calls can reach each function. An estimate.</summary>
    private static void LinkFanIn(List<MapRow> rows)
    {
        var byType = rows.ToLookup(r => (r.Decl.TypeName, r.Decl.SimpleName));
        var callers = rows.ToDictionary(r => r, _ => new HashSet<MapRow>());
        foreach (var caller in rows)
        {
            foreach (var target in caller.Scores.Calls.SelectMany(call => Targets(caller, call, byType)))
            {
                callers[target].Add(caller);
            }
        }
        foreach (var row in rows)
        {
            row.FanIn = callers[row].Count;
        }
    }

    /// <summary>The functions that a call can reach, by name: in the caller's type, or in the type that the call names.</summary>
    private static IEnumerable<MapRow> Targets(MapRow caller, CallSite call, ILookup<(string?, string), MapRow> byType)
    {
        if (call.Name.StartsWith('.'))
        {
            return [];
        }
        var dot = call.Name.LastIndexOf('.');
        var (receiver, simple) = dot < 0 ? (string.Empty, call.Name) : (call.Name[..dot], call.Name[(dot + 1)..]);
        var type = receiver is "" or "this" ? caller.Decl.TypeName : receiver;
        return byType[(type, simple)].Where(t => t != caller && t.Decl.MinArgs <= call.Arguments && call.Arguments <= t.Decl.MaxArgs);
    }

    /// <summary>Commits that touched each file in the year before the HEAD commit, so one commit gives one report.</summary>
    private static Dictionary<string, int> Churn(IReadOnlyList<string> scope)
    {
        var head = long.Parse(Git.Text("log", "-1", "--format=%ct").Trim(), Inv);
        var since = (head - (365L * 86400)).ToString(Inv);
        return Git.Text(["log", $"--since={since}", "--format=", "--name-only", "--", .. scope]).Split('\n')
            .Where(l => l.Length > 0).GroupBy(l => l, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
    }

    private static string GroupOf(string path)
    {
        var parts = path.Split('/');
        return parts.Length > 2 ? $"{parts[0]}/{parts[1]}" : parts[0];
    }

    private static string Report(Mapped map, IReadOnlyList<string> scope, string limitSpec, int top)
    {
        var (rows, fileRows, ranked, errors, files) = map;
        var text = new StringBuilder();
        text.AppendLine("### Code map and quality hotspots\n");
        text.AppendLine(Inv, $"{rows.Count:N0} methods in {files:N0} C# files under `{string.Join(' ', scope)}`. {rows.Count(r => r.Over.Count > 0):N0} methods are over a limit ({limitSpec}).\n");
        text.AppendLine("- **Debt** of a method: for each limit, the share by which the method is over it, added up (cognitive 30 with limit 15 gives 1.0; NPath counts by its logarithm). 0 means under every limit.");
        text.AppendLine("- **Priority**: debt x (1 + commits that touched the file in the last year). Hard code that changes often comes first.");
        text.AppendLine("- **Fan-in** is an estimate by name. Every other number is exact for the rules in `build/quality/codescore-metrics.md`.\n");
        text.AppendLine("#### Projects\n");
        text.AppendLine("| Project | Files | Methods | Over a limit | Share | Debt | Worst method |\n|---|---|---|---|---|---|---|");
        foreach (var group in rows.GroupBy(r => GroupOf(r.File), StringComparer.Ordinal).OrderByDescending(g => g.Sum(r => r.Debt)).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            var over = group.Count(r => r.Over.Count > 0);
            var worst = group.MaxBy(r => r.Debt)!;
            text.AppendLine(Inv, $"| `{group.Key}` | {group.Select(r => r.File).Distinct().Count()} | {group.Count():N0} | {over} | {100.0 * over / group.Count():0}% | {group.Sum(r => r.Debt):0.0} | {(worst.Debt > 0 ? $"`{worst.Label}` ({worst.Debt})" : "-")} |");
        }
        text.AppendLine(Inv, $"\n#### Hotspot files (top {top})\n");
        text.AppendLine("| # | File | Priority | Debt | Commits (1 y) | Methods over a limit | Worst method |\n|---|---|---|---|---|---|---|");
        foreach (var (file, i) in fileRows.Where(f => f.Debt > 0).Take(top).Select((f, i) => (f, i + 1)))
        {
            text.AppendLine(Inv, $"| {i} | `{file.File}` | {file.Priority:N1} | {file.Debt} | {file.Commits} | {file.Over} of {file.Methods} | `{file.Worst.Label}` ({file.Worst.Debt}) |");
        }
        text.AppendLine(Inv, $"\n#### Hotspot methods (top {top})\n");
        text.AppendLine("| # | Method | Priority | Debt | Over | cognitive | cyclomatic | npath | nesting | exits | lines | params | fan-in | fan-out | Location |\n|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var (row, i) in ranked.Where(r => r.Over.Count > 0).Take(top).Select((r, i) => (r, i + 1)))
        {
            var s = row.Scores;
            text.AppendLine(Inv, $"| {i} | `{row.Label}` | {row.Priority:N1} | {row.Debt} | {string.Join(", ", row.Over)} | {s.Cognitive} | {s.Cyclomatic} | {Gate.Number(s.NPath)} | {s.Nesting} | {s.Exits} | {s.Lines} | {s.Params} | {row.FanIn} | {s.FanOut} | `{row.File}:{row.Decl.Line}` |");
        }
        foreach (var error in errors)
        {
            text.AppendLine(Inv, $"- not scored: {error}");
        }
        return text.ToString().TrimEnd();
    }

    private static byte[] Json(List<KeyValuePair<string, int>> limits, List<string> errors, List<FileRow> fileRows, List<MapRow> ranked)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteStartObject("limits");
            limits.ForEach(l => json.WriteNumber(l.Key, l.Value));
            json.WriteEndObject();
            json.WriteStartArray("errors");
            errors.ForEach(json.WriteStringValue);
            json.WriteEndArray();
            json.WriteStartArray("files");
            foreach (var f in fileRows)
            {
                json.WriteStartObject();
                json.WriteString("file", f.File);
                json.WriteNumber("methods", f.Methods);
                json.WriteNumber("over", f.Over);
                json.WriteNumber("debt", f.Debt);
                json.WriteNumber("commits", f.Commits);
                json.WriteNumber("priority", f.Priority);
                json.WriteString("worst", f.Worst.Label);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteStartArray("methods");
            foreach (var row in ranked)
            {
                json.WriteStartObject();
                json.WriteString("label", row.Label);
                json.WriteString("file", row.File);
                json.WriteNumber("line", row.Decl.Line);
                json.WriteNumber("end_line", row.Decl.EndLine);
                foreach (var metric in Scores.Names)
                {
                    json.WritePropertyName(metric);
                    json.WriteRawValue(row.Scores[metric].ToString(Inv));
                }
                json.WriteNumber("fan_in", row.FanIn);
                json.WriteBoolean("recursive", row.Scores.Recursive);
                json.WriteNumber("debt", row.Debt);
                json.WriteNumber("priority", row.Priority);
                json.WriteStartArray("over");
                row.Over.ForEach(json.WriteStringValue);
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    private sealed record Mapped(List<MapRow> Rows, List<FileRow> Files, List<MapRow> Ranked, List<string> Errors, int FileCount);

    private sealed record FileRow(string File, int Methods, int Over, double Debt, int Commits, double Priority, MapRow Worst);
}
