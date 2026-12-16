using System.Diagnostics;
using System.Numerics;
using Microsoft.CodeAnalysis;

namespace Codescore;

/// <summary>A measured function of the gate report.</summary>
internal sealed record Row(string Name, string Label, string Signature, string File, int Line, Scores Scores);

/// <summary>A touched function now (After) and at the base commit (Before). One of them can be null: removed, or new.</summary>
internal sealed class Pair(Row? after, Row? before)
{
    public Row? After { get; } = after;

    public Row? Before { get; set; } = before;

    public Row Current => After ?? Before!;

    public string Status
    {
        get
        {
            if (Before is null) { return "new"; }
            if (After is null) { return "removed"; }
            var worse = Scores.Names.Any(m => After.Scores[m] > Before.Scores[m]);
            var better = Scores.Names.Any(m => After.Scores[m] < Before.Scores[m]);
            return (worse, better) switch { (true, false) => "worse", (false, true) => "better", (true, true) => "mixed", _ => "same" };
        }
    }
}

internal static class Gate
{
    public const string DefaultLimits = "cognitive>15,nesting>4,npath>200,params>7";

    public static int Run(string baseRef, string limitSpec, IReadOnlyList<string> paths)
    {
        var watch = Stopwatch.StartNew();
        var limits = ParseLimits(limitSpec);
        var baseCommit = Git.Text("merge-base", baseRef, "HEAD").Trim();
        var (pairs, errors, files) = Compare(baseCommit, paths.Count > 0 ? paths : ["src"]);
        pairs = [.. pairs.OrderBy(p => p.Current.File, StringComparer.Ordinal).ThenBy(p => p.Current.Line).ThenBy(p => p.Current.Label, StringComparer.Ordinal)];
        var breaches = (from pair in pairs
                        where pair.After is not null
                        from limit in limits
                        let value = pair.After!.Scores[limit.Key]
                        where value > limit.Value && (pair.Before is null || value > pair.Before.Scores[limit.Key])
                        select (pair.After!, limit.Key, limit.Value)).ToList();
        Report(baseCommit, pairs, errors, files, breaches);
        Console.Error.WriteLine($"[codescore] {pairs.Count} methods in {files} files, {watch.ElapsedMilliseconds} ms");
        return errors.Count > 0 ? 3 : breaches.Count > 0 ? 1 : 0;
    }

    public static List<KeyValuePair<string, int>> ParseLimits(string spec)
    {
        var limits = new List<KeyValuePair<string, int>>();
        foreach (var part in spec.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var sides = part.Split('>', StringSplitOptions.TrimEntries);
            if (sides.Length != 2 || !Scores.Names.Contains(sides[0]) || !int.TryParse(sides[1], out var limit))
            {
                throw new InputException($"limit \"{part}\": write METRIC>N. Metrics: {string.Join(", ", Scores.Names)}");
            }
            limits.Add(new(sides[0], limit));
        }
        return limits;
    }

    public static string Number(BigInteger value) =>
        value < 1_000_000_000 ? value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)
            : ((double)value).ToString("0.0e+00", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Each touched function with its earlier version, the files that do not parse, and the number of changed files.</summary>
    private static (List<Pair> Pairs, List<string> Errors, int Files) Compare(string baseCommit, IReadOnlyList<string> paths)
    {
        var (changed, deleted) = Git.Changes(baseCommit, paths);
        var before = Git.Blobs(baseCommit, [.. changed.Select(c => c.OldPath).OfType<string>().Concat(deleted).Distinct(StringComparer.Ordinal)]);
        var pairs = new List<Pair>();
        var errors = new List<string>();
        foreach (var file in changed)
        {
            var old = file.OldPath is null ? null : before.GetValueOrDefault(file.OldPath);
            Try(errors, () => pairs.AddRange(CompareFile(file, Git.ReadText(File.ReadAllBytes(file.Path)), old)));
        }
        foreach (var path in deleted)
        {
            Try(errors, () => pairs.AddRange(CompareFile(new ChangedFile(path, path, null), null, before.GetValueOrDefault(path))));
        }
        PairMoved(pairs);
        return (pairs, errors, changed.Count + deleted.Count);
    }

    private static void Try(List<string> errors, Action action)
    {
        try
        {
            action();
        }
        catch (UnparsedException e)
        {
            errors.Add(e.Message);
        }
    }

    /// <summary>The pairs of one changed file. A function is measured only when the change touches it.</summary>
    private static List<Pair> CompareFile(ChangedFile file, string? headText, string? baseText)
    {
        var basePath = file.OldPath ?? file.Path;
        var head = Group(headText, file.Path);
        var before = Group(baseText, basePath);
        var pairs = new List<Pair>();
        foreach (var (name, members) in head.Where(g => g.Value.Any(m => Touched(m, file.Ranges))))
        {
            var now = members.SelectMany(Declarations.WithLocals).ToLookup(d => d.Name, StringComparer.Ordinal);
            var was = before.GetValueOrDefault(name, []).SelectMany(Declarations.WithLocals).ToLookup(d => d.Name, StringComparer.Ordinal);
            foreach (var rowName in now.Select(g => g.Key).Union(was.Select(g => g.Key), StringComparer.Ordinal))
            {
                var (matched, gone) = Match([.. now[rowName]], [.. was[rowName]]);
                pairs.AddRange(matched.Where(m => Touched(m.Head, file.Ranges)).Select(m => new Pair(
                    Measure(m.Head, [.. now[rowName]], file.Path), m.Base is null ? null : Measure(m.Base, [.. was[rowName]], basePath))));
                pairs.AddRange(gone.Select(g => new Pair(null, Measure(g, [.. was[rowName]], basePath))));
            }
        }
        foreach (var (name, members) in before.Where(g => !head.ContainsKey(g.Key)))
        {
            // A method that the change removed, renamed, or moved to another file.
            pairs.AddRange(members.Select(m => new Pair(null, Measure(m, members, basePath))));
        }
        return pairs;
    }

    private static Dictionary<string, List<FunctionDecl>> Group(string? text, string path) =>
        text is null ? [] : Declarations.Members(Declarations.Parse(text, path))
            .GroupBy(m => m.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

    /// <summary>Pair the functions of one name: the same parameter types first, in order; then one left on each side.</summary>
    private static (List<(FunctionDecl Head, FunctionDecl? Base)> Matched, List<FunctionDecl> Gone) Match(List<FunctionDecl> head, List<FunctionDecl> before)
    {
        var matched = new List<(FunctionDecl, FunctionDecl?)>();
        var unmatched = new List<FunctionDecl>();
        foreach (var h in head)
        {
            var b = before.FirstOrDefault(x => x.Signature.SequenceEqual(h.Signature));
            if (b is null)
            {
                unmatched.Add(h);
            }
            else
            {
                before.Remove(b);
                matched.Add((h, b));
            }
        }
        if (unmatched.Count == 1 && before.Count == 1)
        {
            return ([.. matched, (unmatched[0], before[0])], []);
        }
        matched.AddRange(unmatched.Select(h => (h, (FunctionDecl?)null)));
        return (matched, before);
    }

    private static Row Measure(FunctionDecl decl, IReadOnlyList<FunctionDecl> sameName, string path) =>
        new(decl.Name, decl.Label(sameName.Count), decl.SignatureText, path, decl.Line, Metrics.Measure(decl, sameName));

    /// <summary>True when a changed line is in the function, or a deletion is between two of its lines.</summary>
    private static bool Touched(FunctionDecl decl, List<ChangedRange>? ranges) =>
        ranges is null || ranges.Any(r => r.Deletion
            ? decl.Line <= r.First && r.First < decl.EndLine
            : r.First <= decl.EndLine && r.Last >= decl.Line);

    /// <summary>A method that moved to another file: pair the new one with the removed one of the same name and parameters.</summary>
    private static void PairMoved(List<Pair> pairs)
    {
        static (string, string) Key(Row row) => (row.Name, row.Signature);
        var gone = pairs.Where(p => p.After is null).ToLookup(p => Key(p.Before!));
        foreach (var group in pairs.Where(p => p.Before is null).ToLookup(p => Key(p.After!)))
        {
            if (group.Count() == 1 && gone[group.Key].Count() == 1)
            {
                var removed = gone[group.Key].Single();
                group.Single().Before = removed.Before;
                pairs.Remove(removed);
            }
        }
    }

    private static void Report(string baseCommit, List<Pair> pairs, List<string> errors, int files, List<(Row Row, string Metric, int Limit)> breaches)
    {
        var counts = pairs.GroupBy(p => p.Status).ToDictionary(g => g.Key, g => g.Count());
        var summary = string.Join(", ", new[] { "worse", "new", "mixed", "better", "same", "removed" }.Where(counts.ContainsKey).Select(s => $"{counts[s]} {s}"));
        Console.WriteLine($"### Codescore: methods touched since {baseCommit[..7]}\n");
        Console.WriteLine($"{files} changed C# files, {pairs.Count} touched methods: {(summary.Length > 0 ? summary : "none")}.\n");
        var shown = pairs.Where(p => p.Status != "same").ToList();
        if (shown.Count > 0)
        {
            Console.WriteLine($"| Status | Method | {string.Join(" | ", Scores.Names)} | Location |");
            Console.WriteLine("|---|---|" + string.Concat(Enumerable.Repeat("---|", Scores.Names.Length + 1)));
            foreach (var pair in shown)
            {
                var cells = Scores.Names.Select(m => Cell(pair, m));
                Console.WriteLine($"| {pair.Status} | `{pair.Current.Label}` | {string.Join(" | ", cells)} | `{pair.Current.File}:{pair.Current.Line}` |");
            }
            Console.WriteLine();
        }
        foreach (var error in errors)
        {
            Console.WriteLine($"- not scored: {error}");
        }
        foreach (var (row, metric, limit) in breaches)
        {
            Console.WriteLine($"- over limit: `{row.Label}` {metric} {Number(row.Scores[metric])} > {limit} (`{row.File}:{row.Line}`)");
        }
    }

    private static string Cell(Pair pair, string metric)
    {
        if (pair.After is null)
        {
            return $"{Number(pair.Before!.Scores[metric])} → -";
        }
        var after = pair.After.Scores[metric];
        return pair.Before is null || pair.Before.Scores[metric] == after ? Number(after) : $"{Number(pair.Before.Scores[metric])} → {Number(after)}";
    }
}
