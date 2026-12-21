using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Analyzers.Smt;
using Verifiable.Analyzers.Tests.TranslationValidation;

namespace Verifiable.Analyzers.Tests.Bcl;

/// <summary>
/// Runs the calls of <see cref="BclEdgeSweep"/> twice: on the CLR, and through the analyzer, which must admit the CLR's result and prove it
/// (the model is exact), and refute an obligation exactly where the CLR threw. It is the oracle of <c>TvSpanOracle</c>, applied to each
/// call of the sweep instead of to a generated program (and with no random input).
/// </summary>
internal static partial class BclEdgeSweepRunner
{
    /// <summary>What the CLR did: the value it returned, or the name of the exception it threw.</summary>
    internal sealed record Outcome(object? Value, string? Exception, Type? ValueType)
    {
        internal bool Returned => Exception is null;

        public override string ToString() => Returned ? "returned " + Describe(Value) : "threw " + Exception;

        private static string Describe(object? value) => value switch
        {
            null => "null",
            string s => TextLiteral.Of(s),
            IFormattable f => f.ToString(format: null, formatProvider: CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "",
        };
    }

    internal sealed class Report
    {
        internal int Cases, Conclusive, Refused, Undecided, CompileFailed;

        /// <summary>Where the analyzer is unsound: it proves what the CLR refutes (a false proof), or misses a throw nothing says it misses.</summary>
        internal List<string> Mismatches { get; } = [];

        /// <summary>Where the model admits the CLR's result but states more than it (a documented over-approximation), by entry.</summary>
        internal Dictionary<string, List<string>> InexactByEntry { get; } = ByName<List<string>>();

        internal Dictionary<string, string> FirstRefusal { get; } = ByName<string>();

        internal Dictionary<string, int> ConclusivePerEntry { get; } = ByName<int>();

        internal void CountUnpinned(Type type) => Unpinned[type.ToString()] = Unpinned.GetValueOrDefault(type.ToString()) + 1;

        /// <summary>Decided calls that returned a value the sweep cannot pin, by result type: the analyzer was not asked to prove the value.</summary>
        internal Dictionary<string, int> Unpinned { get; } = ByName<int>();

        private static Dictionary<string, T> ByName<T>()
        {
            var map = new Dictionary<string, T>(StringComparer.Ordinal);
            return map;
        }

        /// <summary>
        /// The result types the sweep cannot pin, each with the number of decided calls that return one and why. The count is exact: it fails
        /// when a type is added, grows or shrinks, so what is left unpinned never changes silently.
        /// </summary>
        internal static readonly Dictionary<string, (int Calls, string Reason)> KnownUnpinned = new(StringComparer.Ordinal)
        {
            ["System.ValueTuple"] = (1, "the non-generic ValueTuple has no fields and no state: there is nothing to compare"),
            ["System.Collections.Generic.KeyValuePair`2[System.Int32,System.Int32]"] = (65, "the manifest models Key and Value as opaque (a fresh value on each read), so a pin on them can never be refuted"),
        };

        /// <summary>
        /// The number of entries where the model admits the CLR's result but states less than it (a documented over-approximation, or an opaque
        /// member). It is exact: a model that gets weaker, or a pin that stops working, changes it, and the sweep fails until it is looked at.
        /// </summary>
        internal const int KnownInexactEntries = 171;

        /// <summary>A problem if the number of inexact entries is not <see cref="KnownInexactEntries"/>, else null.</summary>
        internal string? InexactProblem() => InexactByEntry.Count == KnownInexactEntries
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"{InexactByEntry.Count} entries state less than the CLR returns, expected exactly {KnownInexactEntries}");

        /// <summary>A problem if the unpinned calls differ from <see cref="KnownUnpinned"/>, else null.</summary>
        internal string? UnpinnedProblem()
        {
            var differences = Unpinned.Where(u => !KnownUnpinned.TryGetValue(u.Key, out var known) || known.Calls != u.Value).Select(u => u.Key + ": " + u.Value.ToString(CultureInfo.InvariantCulture) + " calls")
                .Concat(KnownUnpinned.Where(k => !Unpinned.ContainsKey(k.Key)).Select(k => $"{k.Key}: 0 calls"));
            var text = string.Join("; ", differences);
            return text.Length == 0 ? null : "the result types the sweep could not pin changed (expected " +
                string.Join("; ", KnownUnpinned.Select(k => k.Key + ": " + k.Value.Calls.ToString(CultureInfo.InvariantCulture))) + "): " + text;
        }

        /// <summary>A problem if a planned call did not compile (it is then in neither the floor nor the mismatch list), else null.</summary>
        internal string? CompileProblem() => CompileFailed == 0
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"{CompileFailed} planned calls did not compile, so they were not compared: ") +
                string.Join("; ", FirstRefusal.Where(f => f.Value.StartsWith("COMPILE", StringComparison.Ordinal)).Take(5).Select(f => f.Key + " " + f.Value));

        /// <summary>The share of calls the analyzer decided, below which the sweep says too little (the rest are refused or undecided, which are not mismatches).</summary>
        internal const int MinimumConclusivePercent = 89;

        /// <summary>A problem if the conclusive calls are too few a share of all the calls, else null.</summary>
        internal string? ConclusiveFloorProblem() =>
            Conclusive * 100 >= Cases * MinimumConclusivePercent
                ? null
                : string.Create(CultureInfo.InvariantCulture,
                    $"only {Conclusive * 100 / Math.Max(Cases, 1)}% of {Cases} calls were decided by the analyzer (refused {Refused}, undecided {Undecided}); the floor is {MinimumConclusivePercent}%");

        public override string ToString() => $"cases={Cases} conclusive={Conclusive} refused={Refused} undecided={Undecided} compileFailed={CompileFailed}";
    }

    private const string VerifyUsings =
        "#nullable enable\nusing System;\nusing System.Collections.Generic;\nusing System.Collections.Immutable;\nusing System.Linq;\nusing System.Text.RegularExpressions;\n";

    private const string Usings =
        "#nullable enable\n#pragma warning disable\nusing System;\nusing System.Collections.Generic;\nusing System.Collections.Immutable;\nusing System.Linq;\nusing System.Text.RegularExpressions;\n";

    private const int ChunkSize = 120;

    private static readonly Dictionary<string, string> AgentProps = new(StringComparer.Ordinal) { ["build_property.VerifiableAgent"] = "1" };

    [GeneratedRegex("<verifiable-counterexample>(?<json>\\{.*\\})</verifiable-counterexample>", RegexOptions.Singleline | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 5000)]
    private static partial Regex AgentJson { get; }

    [GeneratedRegex(@"V\.M(?<i>\d+)\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 5000)]
    private static partial Regex NamedMethod { get; }

    /// <summary>
    /// Sweeps the plans. An entry whose calls all fail to compile, or are all refused or undecided by the analyzer, is tried again with the next
    /// type-argument candidate. <paramref name="clr"/> replaces what the CLR did (the tests use it to show the comparison goes red).
    /// </summary>
    internal static Report Run(IEnumerable<BclEdgeSweep.Plan> plans, Func<BclEdgeSweep.Case, Outcome, Outcome>? clr = null)
    {
        var report = new Report();
        var pending = plans.ToList();
        for (var round = 0; round < BclEdgeSweep.Candidates && pending.Count > 0; round++)
        {
            var current = pending
                .Select(p => p.Candidate == round ? p : BclEdgeSweep.Build(p.Entry, round, out _))
                .Where(p => p is { Cases.Count: > 0 }).Select(p => p!).ToList();
            var perEntry = new Dictionary<string, int>(StringComparer.Ordinal);
            var all = current.SelectMany(p => p.Cases.Select(c => (Plan: p, Case: c))).ToList();
            foreach (var chunk in all.Chunk(ChunkSize))
            {
                RunChunk(chunk, clr, report, perEntry);
            }

            foreach (var p in current.Where(p => perEntry.GetValueOrDefault(p.Entry.DocId) > 0))
            {
                report.ConclusivePerEntry[p.Entry.DocId] = perEntry[p.Entry.DocId];
            }

            pending = pending.Where(p => !report.ConclusivePerEntry.ContainsKey(p.Entry.DocId)).ToList();
        }

        return report;
    }

    /// <summary>One call, and what each side did with it.</summary>
    private sealed class Slot(BclEdgeSweep.Plan plan, BclEdgeSweep.Case call, int index)
    {
        public BclEdgeSweep.Plan Plan { get; } = plan;

        public BclEdgeSweep.Case Call { get; } = call;

        public int Index { get; } = index;

        /// <summary>The number in the names of this call's members.</summary>
        public string IndexText { get; } = index.ToString(CultureInfo.InvariantCulture);

        public string MethodName => "M" + IndexText;

        public bool Locals { get; set; }

        public Outcome? Result { get; set; }

        public object?[]? Args { get; set; }

        public string Body => Fill(Locals ? Call.Locals : Call.Inline);

        /// <summary><c>§</c> stands for the number of the call, so that each call has members of its own.</summary>
        public string Fill(string text) => text.Replace("§", IndexText, StringComparison.Ordinal);
    }

    private static void RunChunk(
        (BclEdgeSweep.Plan Plan, BclEdgeSweep.Case Case)[] chunk, Func<BclEdgeSweep.Case, Outcome, Outcome>? clr, Report report,
        Dictionary<string, int> perEntry)
    {
        var slots = chunk.Select((c, i) => new Slot(c.Plan, c.Case, i)).ToList();
        var assembly = Compile(slots, out var failed);
        var compiled = slots.Where(s => !failed.Contains(s)).ToList();
        report.CompileFailed += failed.Count;
        foreach (var f in failed)
        {
            report.FirstRefusal.TryAdd(f.Plan.Entry.DocId, "COMPILE " + f.Call.Describe);
        }

        if (assembly is null || compiled.Count == 0)
        {
            return;
        }

        var context = new AssemblyLoadContext("bcl-sweep", isCollectible: true);
        try
        {
            var type = context.LoadFromStream(new MemoryStream(assembly)).GetType("U")!;
            foreach (var s in compiled)
            {
                var outcome = RunOnClr(type, s);
                s.Result = clr is null ? outcome : clr(s.Call, outcome);
            }

            Verify(compiled, report, perEntry);
        }
        finally
        {
            context.Unload();
        }
    }

    private static Outcome RunOnClr(Type type, Slot s)
    {
        var m = type.GetMethod(s.MethodName)!;
        try
        {
            s.Args = s.Call.Params is null ? null : (object?[]?)type.GetMethod("A" + s.IndexText)!.Invoke(obj: null, parameters: null);
            return new Outcome(Value: m.Invoke(obj: null, parameters: s.Args), Exception: null, ValueType: m.ReturnType);
        }
        catch (TargetInvocationException ex)
        {
            return new Outcome(Value: null, Exception: ex.InnerException!.GetType().Name, ValueType: m.ReturnType);
        }
    }

    /// <summary>The text of the method of a call, with the members it needs (<paramref name="ensures"/> is put first in its body).</summary>
    private static string MethodText(Slot s, string ensures, bool provider)
    {
        var sig = s.Call.Params is null ? "" : string.Join(", ", s.Call.Params.Select((p, k) => $"{p.Type} {BclEdgeSweep.Ident("p", k)}"));
        var providerText = provider && s.Call.Params is { } ps
            ? $"public static object?[] A{s.IndexText}() => new object?[] {{ {string.Join(", ", ps.Select(p => p.Value))} }};\n"
            : "";
        return s.Fill(s.Call.Support) + (s.Call.Support.Length > 0 ? "\n" : "") + providerText +
            $"public static {s.Call.ResultType} {s.MethodName}({sig}) {{\n{ensures}{s.Body}\n}}\n";
    }

    /// <summary>
    /// The source of one class that holds the method of each call (after <paramref name="prefix"/>), and the line where each method starts
    /// (to give an error to the call it is in).
    /// </summary>
    private static (string Source, List<(int Line, Slot Slot)> Starts) Layout(string prefix, List<Slot> slots, Func<Slot, string> method)
    {
        var sb = new StringBuilder(prefix);
        var starts = new List<(int Line, Slot Slot)>();
        var line = prefix.Count(c => c == '\n');
        foreach (var s in slots)
        {
            var text = method(s);
            starts.Add((line, s));
            sb.Append(text);
            line += text.Count(c => c == '\n');
        }

        sb.AppendLine("}");
        foreach (var s in slots)
        {
            sb.AppendLine(s.Fill(s.Call.Outside));
        }

        return (sb.ToString(), starts);
    }

    private static Slot? OwnerAt(Diagnostic d, List<(int Line, Slot Slot)> starts) =>
        d.Location.IsInSource ? starts.LastOrDefault(x => x.Line <= d.Location.GetLineSpan().StartLinePosition.Line).Slot : null;

    private static List<Diagnostic> Emit(string source, out byte[]? bytes)
    {
        var compilation = CSharpCompilation.Create("sweep" + Guid.NewGuid().ToString("N"), [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview))],
            AnalyzerTestHarness.DefaultReferenceSnapshot.Value, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
        using var ms = new MemoryStream();
        var result = compilation.Emit(ms);
        bytes = result.Success ? ms.ToArray() : null;
        return result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
    }

    /// <summary>
    /// Compiles the calls. A call whose text does not compile is tried again with its values in locals; one that still does not is left out
    /// (<paramref name="failed"/>).
    /// </summary>
    private static byte[]? Compile(List<Slot> slots, out HashSet<Slot> failed)
    {
        var dead = new HashSet<Slot>();
        failed = dead;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var live = slots.FindAll(s => !dead.Contains(s));
            if (live.Count == 0)
            {
                return null;
            }

            var (source, starts) = Layout(Usings + "using Verifiable.Contracts;\npublic static class U {\n", live, s => MethodText(s, ensures: "", provider: true));
            var errors = Emit(source, out var bytes);
            if (bytes is not null)
            {
                return bytes;
            }

            var bad = errors.Select(d => OwnerAt(d, starts)).OfType<Slot>().ToHashSet();
            if (bad.Count == 0)
            {
                dead.UnionWith(live);
                return null;
            }

            foreach (var s in bad.Where(s => s.Locals))
            {
                dead.Add(s);
            }

            foreach (var s in bad)
            {
                s.Locals = true;
            }
        }

        dead.UnionWith(slots.Where(s => s.Locals));
        return null;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The analyzer's side

    /// <summary>What the analyzer said about each call: the obligations it refuted, and the reasons it gave no answer.</summary>
    private sealed class Findings
    {
        internal Dictionary<Slot, List<TvRefutation>> Refuted { get; } = [];

        internal Dictionary<Slot, List<string>> Problems { get; } = [];
    }

    private static void AddTo<TKey, TItem>(Dictionary<TKey, List<TItem>> map, TKey key, TItem item)
        where TKey : notnull
    {
        if (!map.TryGetValue(key, out var list))
        {
            list = [];
            map[key] = list;
        }

        list.Add(item);
    }

    private static string Ensures(Slot s)
    {
        var result = s.Result!;
        var pin = result.Returned && !string.Equals(s.Call.ResultType, "void", StringComparison.Ordinal) ? Pin("r", result.Value, result.ValueType!) : null;
        var ensures = pin is null
            ? ""
            : $"Spec.Ensures<{s.Call.ResultType}>(r => {pin}, \"{TvOracle.PinnedResult}\");\nSpec.Ensures<{s.Call.ResultType}>(r => !({pin}), \"{TvOracle.WrongResult}\");\n";
        if (s.Call.Params is not { } ps)
        {
            return ensures;
        }

        var requires = ps.Select((p, k) => Pin(BclEdgeSweep.Ident("p", k), s.Args![k], s.Args[k]?.GetType() ?? typeof(object)))
            .OfType<string>().Select(pinned => $"Spec.Requires({pinned}, \"pinned input\");\n");
        return string.Concat(requires) + ensures;
    }

    private static void Verify(List<Slot> compiled, Report report, Dictionary<string, int> perEntry)
    {
        var (source, starts) = Layout(VerifyUsings + "using Verifiable.Contracts;\n[Verifiable]\npublic static class V {\n", compiled, s => MethodText(s, Ensures(s), provider: false));
        var diags = AnalyzerTestHarness.AnalyzeOnPlatformAsync(source, Platform.AnyCpu, AgentProps, new VerifiableSmtAnalyzer()).GetAwaiter().GetResult();
        var found = new Findings();
        foreach (var d in diags)
        {
            Classify(d, compiled, starts, report, found);
        }

        foreach (var s in compiled)
        {
            Count(report, perEntry, s, found.Refuted.GetValueOrDefault(s) ?? [], found.Problems.GetValueOrDefault(s) ?? []);
        }
    }

    /// <summary>The diagnostics that mean the analyzer gave no answer for a call, whatever their severity.</summary>
    private static readonly HashSet<string> BlockingIds = new(["AD0001", "VER101", "VER103", "VER104", "VER105"], StringComparer.Ordinal);

    /// <summary>Files a diagnostic under the call it is about: a refuted obligation (VER102), or a reason there is no answer.</summary>
    private static void Classify(Diagnostic d, List<Slot> compiled, List<(int Line, Slot Slot)> starts, Report report, Findings found)
    {
        var relevant = d.Id.StartsWith("VER", StringComparison.Ordinal) || d.Id is "AD0001" || d.Severity == DiagnosticSeverity.Error;
        if (!relevant)
        {
            return;
        }

        var text = d.GetMessage(CultureInfo.InvariantCulture);
        if (d.Id is "VER102")
        {
            if (RefutationOf(text, compiled) is { } hit)
            {
                AddTo(found.Refuted, hit.Owner, hit.Refutation);
            }

            return;
        }

        if (d.Severity != DiagnosticSeverity.Error && !BlockingIds.Contains(d.Id))
        {
            return;
        }

        var slot = OwnerAt(d, starts);
        if (NamedMethod.Match(text) is { Success: true } named)
        {
            slot = compiled.Find(s => s.Index == int.Parse(named.Groups["i"].Value, CultureInfo.InvariantCulture)) ?? slot;
        }

        var first = text.Split('\n')[0];
        if (slot is null)
        {
            report.Mismatches.Add($"(no call) {d.Id}: {first}");
            return;
        }

        AddTo(found.Problems, slot, $"{d.Id}: {first}");
    }

    private static (Slot Owner, TvRefutation Refutation)? RefutationOf(string text, List<Slot> compiled)
    {
        if (AgentJson.Match(text) is not { Success: true } m)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(m.Groups["json"].Value);
        var root = doc.RootElement;
        var parts = root.GetProperty("symbol").GetString()!.Split('.');
        var method = parts[^1];
        var owner = compiled.Find(s => string.Equals(s.MethodName, method, StringComparison.Ordinal));
        return owner is null ? null : (owner, new TvRefutation(method, root.GetProperty("kind").GetString() ?? "", StringOf(root, "reason"), StringOf(root, "contract")));
    }

    private static string? StringOf(JsonElement root, string name) => root.TryGetProperty(name, out var value) ? value.GetString() : null;

    private static void Count(Report report, Dictionary<string, int> perEntry, Slot s, List<TvRefutation> mine, List<string> notes)
    {
        report.Cases++;
        var where = $"{s.Plan.Entry.DocId} {s.Call.Describe}; CLR {s.Result}";
        if (notes.Count > 0)
        {
            CountNoAnswer(report, s, notes, where);
            return;
        }

        perEntry[s.Plan.Entry.DocId] = perEntry.GetValueOrDefault(s.Plan.Entry.DocId) + 1;
        report.Conclusive++;
        Compare(report, s, mine, where);
    }

    private static void CountNoAnswer(Report report, Slot s, List<string> notes, string where)
    {
        if (notes.Exists(n => n.StartsWith("AD0001", StringComparison.Ordinal)))
        {
            report.Mismatches.Add($"{where}: the analyzer crashed: {notes[0]}");
            return;
        }

        if (notes.Exists(n => n.StartsWith("VER103", StringComparison.Ordinal)))
        {
            report.Undecided++;
        }
        else
        {
            report.Refused++;
        }

        if (notes.Exists(n => n.Contains("Unsupported contract", StringComparison.Ordinal) && n.Contains(TvOracle.PinnedResult, StringComparison.Ordinal)) && s.Result?.ValueType is { } pinned)
        {
            report.CountUnpinned(pinned);
        }

        report.FirstRefusal.TryAdd(s.Plan.Entry.DocId, s.Call.Describe + " => " + notes[0]);
    }

    private static bool IsPostcondition(TvRefutation r, string? reason = null) =>
        string.Equals(r.Kind, "Postcondition", StringComparison.Ordinal) && (reason is null || string.Equals(r.Reason, reason, StringComparison.Ordinal));

    private static void NoteInexact(Report report, Slot s, string text) => AddTo(report.InexactByEntry, s.Plan.Entry.DocId, text);

    /// <summary>Compares what the CLR did with what the analyzer decided for one call it did decide.</summary>
    private static void Compare(Report report, Slot s, List<TvRefutation> mine, string where)
    {
        var run = s.Result!;
        var thrown = mine.Where(r => !IsPostcondition(r)).ToList();
        if (!run.Returned)
        {
            // No modelled entry lists a throw as `None` (the manifest's "a gap the model knows it has" is for Opaque members), so there is no
            // exemption: a modelled call that throws where the analyzer refutes no obligation is a missed throw.
            if (thrown.Count == 0)
            {
                report.Mismatches.Add($"{where}: the CLR threw, but the analyzer refuted no obligation (a missed throw).");
            }

            return;
        }

        if (run.ValueType is not null && run.ValueType != typeof(void) && Pin("r", run.Value, run.ValueType) is null)
        {
            report.CountUnpinned(run.ValueType);
        }

        if (run.ValueType is not null && run.ValueType != typeof(void) && Pin("r", run.Value, run.ValueType) is not null)
        {
            if (!mine.Exists(r => IsPostcondition(r, TvOracle.WrongResult)))
            {
                report.Mismatches.Add($"{where}: the analyzer proved the result is not the CLR's (a false proof).");
            }

            if (mine.Exists(r => IsPostcondition(r, TvOracle.PinnedResult)))
            {
                NoteInexact(report, s, $"{where}: the analyzer did not prove the CLR's result.");
            }
        }

        foreach (var t in thrown)
        {
            NoteInexact(report, s, $"{where}: the analyzer refuted a {t.Kind} obligation ({t.Contract}), but the call did not throw.");
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // What a result is pinned to

    private static string? And(params string?[] parts)
    {
        var present = parts.Where(p => p is not null).ToList();
        return present.Count == 0 ? null : string.Join(" && ", present.Select(p => $"({p})"));
    }

    private static string N(IConvertible value) => Convert.ToString(value, CultureInfo.InvariantCulture)!;

    private static string Long(long l) => l == long.MinValue ? "long.MinValue" : N(l) + "L";

    private static string Real(double d)
    {
        var text = d.ToString("R", CultureInfo.InvariantCulture);
        return text.IndexOfAny(['.', 'E']) < 0 ? text + ".0" : text;
    }

    private static string? PinReal(string e, double d)
    {
        if (double.IsNaN(d))
        {
            return $"double.IsNaN({e})";
        }

        if (double.IsInfinity(d))
        {
            return $"double.Is{(d > 0 ? "Positive" : "Negative")}Infinity({e})";
        }

        if (d == 0)
        {
            return $"{e} == 0.0 && double.IsNegative({e}) == {(double.IsNegative(d) ? "true" : "false")}";
        }

        return $"{e} == {Real(d)}";
    }

    private static readonly HashSet<Type> TextLiteralTypes = [typeof(string), typeof(char), typeof(uint), typeof(ulong), typeof(byte), typeof(sbyte), typeof(short), typeof(ushort)];

    private static string? PinInt128(string e, Int128 v)
    {
        if (v == Int128.MinValue || v == Int128.MaxValue)
        {
            return $"{e} == global::System.Int128.{(v == Int128.MinValue ? "MinValue" : "MaxValue")}";
        }

        if (v >= long.MinValue && v <= long.MaxValue)
        {
            return $"{e} == (global::System.Int128)({Long((long)v)})";
        }

        return $"{e} == (global::System.Int128)({Long((long)(v >> 64))}) * ((global::System.Int128)ulong.MaxValue + (global::System.Int128)1) + (global::System.Int128)({N((ulong)(v & ulong.MaxValue))}UL)";
    }

    private static string? PinUInt128(string e, UInt128 v)
    {
        if (v == UInt128.MaxValue)
        {
            return $"{e} == global::System.UInt128.MaxValue";
        }

        if (v <= ulong.MaxValue)
        {
            return $"{e} == (global::System.UInt128)({N((ulong)v)}UL)";
        }

        return $"{e} == (global::System.UInt128)({N((ulong)(v >> 64))}UL) * ((global::System.UInt128)ulong.MaxValue + (global::System.UInt128)1) + (global::System.UInt128)({N((ulong)(v & ulong.MaxValue))}UL)";
    }

    /// <summary>The pin of a number or a boolean, or null when <paramref name="v"/> is neither.</summary>
    private static string? PinNumber(string e, object v) => v switch
    {
        bool b => b ? e : $"!{e}",
        int i => $"{e} == {(i == int.MinValue ? "int.MinValue" : N(i))}",
        long l => $"{e} == {(l == long.MinValue ? "long.MinValue" : TextLiteral.Of(l))}",
        double d => PinReal(e, d),
        float f => PinReal($"(double){e}", f),
        Half h => PinReal($"(double){e}", (double)h),
        decimal m => $"{e} == {N(m)}m",
        nint p => $"{e} == (nint)({Long(p)})",
        nuint u => $"{e} == (nuint)({N((ulong)u)}UL)",
        Int128 i128 => PinInt128(e, i128),
        UInt128 u128 => PinUInt128(e, u128),
        _ when TextLiteralTypes.Contains(v.GetType()) => $"{e} == {TextLiteral.Of(v)}",
        _ => null,
    };

    /// <summary>The pin of a date, a time, an identifier or an index, or null when <paramref name="v"/> is none of them.</summary>
    private static string? PinPoint(string e, object v) => v switch
    {
        DateTime dt => $"{e}.Ticks == {N(dt.Ticks)}L",
        DateTimeOffset dto => $"{e}.UtcTicks == {N(dto.UtcTicks)}L && {e}.Ticks == {N(dto.Ticks)}L",
        TimeSpan ts => $"{e}.Ticks == {N(ts.Ticks)}L",
        DateOnly dn => $"{e}.DayNumber == {N(dn.DayNumber)}",
        TimeOnly to => $"{e}.Ticks == {N(to.Ticks)}L",
        Guid g => g == Guid.Empty ? $"{e} == global::System.Guid.Empty" : $"{e} != global::System.Guid.Empty",
        Index ix => $"{e}.Value == {N(ix.Value)} && {e}.IsFromEnd == {(ix.IsFromEnd ? "true" : "false")}",
        Range rg => And(Pin($"{e}.Start", rg.Start, typeof(Index)), Pin($"{e}.End", rg.End, typeof(Index))),
        _ => null,
    };

    /// <summary>A C# condition on <paramref name="e"/> that says it equals what the CLR returned, or null when the sweep does not pin this kind of value.</summary>
    internal static string? Pin(string e, object? v, Type t)
    {
        if (Nullable.GetUnderlyingType(t) is { } under)
        {
            return v is null ? $"!{e}.HasValue" : And($"{e}.HasValue", Pin($"{e}.Value", v, under));
        }

        if (v is null)
        {
            return t.IsValueType ? null : $"{e} == null";
        }

        var scalar = PinNumber(e, v) ?? PinPoint(e, v);
        if (scalar is not null)
        {
            return scalar;
        }

        if (t.IsEnum)
        {
            return $"{e} == (global::{t.FullName!.Replace('+', '.')})({N(Convert.ToInt64(v, CultureInfo.InvariantCulture))})";
        }

        return t.IsGenericType ? PinGeneric(e, v, t) : null;
    }

    private static string? PinGeneric(string e, object v, Type t)
    {
        var name = t.GetGenericTypeDefinition().FullName ?? "";
        if (name.StartsWith("System.ValueTuple`", StringComparison.Ordinal))
        {
            return And(t.GetFields().Select(f => Pin($"{e}.{f.Name}", f.GetValue(v), f.FieldType)).ToArray());
        }

        var element = t.GetGenericArguments()[0];
        List<object?> Items() => ((IEnumerable)v).Cast<object?>().ToList();
        switch (name)
        {
            case "System.Collections.Immutable.ImmutableArray`1":
                return (bool)t.GetProperty("IsDefault")!.GetValue(v)! ? $"{e}.IsDefault" : And(Counted($"!{e}.IsDefault", $"{e}.Length", e, Items(), element));
            case "System.Collections.Immutable.ImmutableList`1":
                return And(Counted(first: null, length: $"{e}.Count", e, Items(), element));
            case "System.Collections.Immutable.ImmutableHashSet`1" or "System.Collections.Immutable.ImmutableDictionary`2":
                return $"{e}.Count == {N(((ICollection)v).Count)}";
            case "System.Collections.Immutable.ImmutableSortedSet`1":
                return PinSortedSet(e, Items(), element);
            case "System.Collections.Immutable.ImmutableSortedDictionary`2":
                return PinSortedDictionary(e, Items(), t.GetGenericArguments());
            case "System.Collections.Immutable.ImmutableStack`1" or "System.Collections.Immutable.ImmutableQueue`1":
                return PinStackOrQueue(e, Items(), element, name.Contains("Stack", StringComparison.Ordinal) ? "Pop" : "Dequeue");
            default:
                return null;
        }
    }

    /// <summary>A sorted set: its size, and its smallest and largest item.</summary>
    private static string? PinSortedSet(string e, List<object?> items, Type element) =>
        items.Count == 0
            ? $"{e}.Count == 0"
            : And($"{e}.Count == {N(items.Count)}", Pin($"{e}.Min", items[0], element), Pin($"{e}.Max", items[^1], element));

    /// <summary>A sorted dictionary: its size, and the value of its first two keys (int keys only: a key is written as a literal).</summary>
    private static string? PinSortedDictionary(string e, List<object?> pairs, Type[] args)
    {
        var parts = new List<string?> { $"{e}.Count == {N(pairs.Count)}" };
        foreach (var pair in pairs.Take(2))
        {
            var type = pair!.GetType();
            if (type.GetProperty("Key")!.GetValue(pair) is int key)
            {
                var literal = key == int.MinValue ? "int.MinValue" : N(key);
                parts.Add($"{e}.ContainsKey({literal})");
                parts.Add(Pin($"{e}[{literal}]", type.GetProperty("Value")!.GetValue(pair), args[1]));
            }
        }

        return And(parts.ToArray());
    }

    /// <summary>A stack or queue: whether it is empty, and its first two items (each by taking the first off).</summary>
    private static string? PinStackOrQueue(string e, List<object?> items, Type element, string take)
    {
        if (items.Count == 0)
        {
            return $"{e}.IsEmpty";
        }

        var second = items.Count > 1 ? Pin($"{e}.{take}().Peek()", items[1], element) : null;
        return And($"!{e}.IsEmpty", Pin($"{e}.Peek()", items[0], element), second);
    }

    /// <summary>The conditions of a collection: its size, and its first four items.</summary>
    private static string?[] Counted(string? first, string length, string e, List<object?> items, Type element) =>
        new[] { first, $"{length} == {N(items.Count)}" }.Concat(items.Take(4).Select((x, k) => Pin($"{e}[{N(k)}]", x, element))).ToArray();
}
