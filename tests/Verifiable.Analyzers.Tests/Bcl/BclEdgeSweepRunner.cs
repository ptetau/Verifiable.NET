using System;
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
internal static class BclEdgeSweepRunner
{
    /// <summary>What the CLR did: the value it returned, or the name of the exception it threw.</summary>
    internal sealed record Outcome(object? Value, string? Exception, Type? ValueType)
    {
        internal bool Returned => Exception is null;

        public override string ToString() => Returned ? "returned " + Describe(Value) : "threw " + Exception;
    }

    internal sealed class Report
    {
        internal int Cases, Conclusive, Refused, Undecided, CompileFailed;

        /// <summary>Where the analyzer is unsound: it proves what the CLR refutes (a false proof), or misses a throw nothing says it misses.</summary>
        internal List<string> Mismatches { get; } = [];

        /// <summary>Where the model admits the CLR's result but states more than it (a documented over-approximation), by entry.</summary>
        internal Dictionary<string, List<string>> Inexact { get; } = new(StringComparer.Ordinal);

        internal Dictionary<string, string> FirstRefusal { get; } = new(StringComparer.Ordinal);

        internal Dictionary<string, int> ConclusivePerEntry { get; } = new(StringComparer.Ordinal);

        public override string ToString() => $"cases={Cases} conclusive={Conclusive} refused={Refused} undecided={Undecided} compileFailed={CompileFailed}";
    }

    private const string VerifyUsings =
        "#nullable enable\nusing System;\nusing System.Collections.Generic;\nusing System.Collections.Immutable;\nusing System.Linq;\nusing System.Text.RegularExpressions;\n";

    private const string Usings =
        "#nullable enable\n#pragma warning disable\nusing System;\nusing System.Collections.Generic;\nusing System.Collections.Immutable;\nusing System.Linq;\nusing System.Text.RegularExpressions;\n";

    private const int ChunkSize = 120;

    private static readonly Dictionary<string, string> AgentProps = new() { ["build_property.VerifiableAgent"] = "1" };

    private static readonly Regex AgentJson = new("<verifiable-counterexample>(?<json>\\{.*\\})</verifiable-counterexample>", RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.CultureInvariant);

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

            foreach (var p in current)
            {
                if (perEntry.GetValueOrDefault(p.Entry.DocId) > 0)
                {
                    report.ConclusivePerEntry[p.Entry.DocId] = perEntry[p.Entry.DocId];
                }
            }

            pending = pending.Where(p => !report.ConclusivePerEntry.ContainsKey(p.Entry.DocId)).ToList();
        }

        return report;
    }

    private sealed class Slot(BclEdgeSweep.Plan plan, BclEdgeSweep.Case call, int index)
    {
        public BclEdgeSweep.Plan Plan { get; } = plan;
        public BclEdgeSweep.Case Call { get; } = call;
        public int Index { get; } = index;
        public bool Locals { get; set; }
        public Outcome? Run { get; set; }
        public object?[]? Args { get; set; }
        public string Body => Locals ? Call.Locals : Call.Inline;
    }

    private static void RunChunk(
        (BclEdgeSweep.Plan Plan, BclEdgeSweep.Case Case)[] chunk, Func<BclEdgeSweep.Case, Outcome, Outcome>? clr, Report report,
        Dictionary<string, int> perEntry)
    {
        var slots = chunk.Select((c, i) => new Slot(c.Plan, c.Case, i)).ToList();
        var assembly = Compile(slots, out var failed);
        var compiled = slots.Where(s => !failed.Contains(s)).ToList();
        report.CompileFailed += failed.Count;
        foreach (var f in failed) report.FirstRefusal.TryAdd(f.Plan.Entry.DocId, "COMPILE " + f.Call.Describe);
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
                var m = type.GetMethod("M" + s.Index)!;
                Outcome outcome;
                try
                {
                    s.Args = s.Call.Params is null ? null : (object?[]?)type.GetMethod("A" + s.Index)!.Invoke(null, null);
                    outcome = new Outcome(m.Invoke(null, s.Args), null, m.ReturnType);
                }
                catch (TargetInvocationException ex)
                {
                    outcome = new Outcome(null, ex.InnerException!.GetType().Name, m.ReturnType);
                }

                s.Run = clr is null ? outcome : clr(s.Call, outcome);
            }

            Verify(compiled, report, perEntry);
        }
        finally
        {
            context.Unload();
        }
    }

    /// <summary>The text of the method of a call, with the members it needs (<paramref name="ensures"/> is put first in its body).</summary>
    private static string MethodText(Slot s, string ensures, bool provider)
    {
        var n = s.Index.ToString(CultureInfo.InvariantCulture);
        var sig = s.Call.Params is null ? "" : string.Join(", ", s.Call.Params.Select((p, k) => $"{p.Type} p{k}"));
        var providerText = !provider || s.Call.Params is null ? "" : $"public static object?[] A{n}() => new object?[] {{ {string.Join(", ", s.Call.Params.Select(p => p.Value))} }};\n";
        return s.Call.Support.Replace("§", n) + (s.Call.Support.Length > 0 ? "\n" : "") + providerText +
            $"public static {s.Call.ResultType} M{n}({sig}) {{\n{ensures}{s.Body.Replace("§", n)}\n}}\n";
    }

    private static byte[]? Compile(List<Slot> slots, out HashSet<Slot> failed)
    {
        var dead = new HashSet<Slot>();
        failed = dead;
        byte[]? bytes = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var live = slots.Where(s => !dead.Contains(s)).ToList();
            if (live.Count == 0)
            {
                return null;
            }

            var sb = new StringBuilder(Usings + "using Verifiable.Contracts;\n").AppendLine("public static class U {");
            var starts = new List<(int Line, Slot Slot)>();
            var line = Usings.Count(c => c == '\n') + 2;
            foreach (var s in live)
            {
                var text = MethodText(s, "", true);
                starts.Add((line, s));
                sb.Append(text);
                line += text.Count(c => c == '\n');
            }

            sb.AppendLine("}");
            foreach (var s in live) sb.AppendLine(s.Call.Outside.Replace("§", s.Index.ToString(CultureInfo.InvariantCulture)));
            var compilation = CSharpCompilation.Create("sweep" + Guid.NewGuid().ToString("N"), [CSharpSyntaxTree.ParseText(sb.ToString(), new CSharpParseOptions(LanguageVersion.Preview))],
                AnalyzerTestHarness.DefaultReferenceSnapshot.Value, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
            using var ms = new MemoryStream();
            var result = compilation.Emit(ms);
            if (result.Success)
            {
                bytes = ms.ToArray();
                return bytes;
            }

            var bad = new HashSet<Slot>();
            foreach (var d in result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
            {
                var at = d.Location.GetLineSpan().StartLinePosition.Line;
                var owner = starts.LastOrDefault(x => x.Line <= at);
                if (owner.Slot is not null) bad.Add(owner.Slot);
            }

            if (bad.Count == 0)
            {
                dead.UnionWith(live);
                return null;
            }

            foreach (var s in bad)
            {
                if (!s.Locals) s.Locals = true;
                else dead.Add(s);
            }
        }

        dead.UnionWith(slots.Where(s => s.Locals));
        return null;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The analyzer's side

    private static void Verify(List<Slot> compiled, Report report, Dictionary<string, int> perEntry)
    {
        var sb = new StringBuilder(VerifyUsings).AppendLine("using Verifiable.Contracts;\n[Verifiable]\npublic static class V {");
        var line = VerifyUsings.Count(c => c == '\n') + 3;
        var starts = new List<(int Line, Slot Slot)>();
        foreach (var s in compiled)
        {
            var pin = s.Run!.Returned && s.Call.ResultType != "void" ? Pin("r", s.Run.Value, s.Run.ValueType!) : null;
            var ensures = pin is null
                ? ""
                : $"Spec.Ensures<{s.Call.ResultType}>(r => {pin}, \"{TvOracle.PinnedResult}\");\nSpec.Ensures<{s.Call.ResultType}>(r => !({pin}), \"{TvOracle.WrongResult}\");\n";
            if (s.Call.Params is { } ps)
            {
                var requires = string.Concat(ps.Select((p, k) => Pin($"p{k}", s.Args![k], s.Args[k]?.GetType() ?? typeof(object)) is { } pin2 ? $"Spec.Requires({pin2}, \"pinned input\");\n" : ""));
                ensures = requires + ensures;
            }

            var text = MethodText(s, ensures, false);
            starts.Add((line, s));
            sb.Append(text);
            line += text.Count(c => c == '\n');
        }

        sb.AppendLine("}");
        foreach (var s in compiled) sb.AppendLine(s.Call.Outside.Replace("§", s.Index.ToString(CultureInfo.InvariantCulture)));
        var source = sb.ToString();
        var diags = AnalyzerTestHarness.AnalyzeOnPlatformAsync(source, Platform.AnyCpu, AgentProps, new VerifiableSmtAnalyzer()).GetAwaiter().GetResult();
        var refuted = new Dictionary<Slot, List<TvRefutation>>();
        var problems = new Dictionary<Slot, List<string>>();
        foreach (var d in diags)
        {
            if (!d.Id.StartsWith("VER", StringComparison.Ordinal) && d.Id != "AD0001" && d.Severity != DiagnosticSeverity.Error)
            {
                continue;
            }

            var text = d.GetMessage(CultureInfo.InvariantCulture);
            Slot? owner = null;
            if (d.Id == "VER102" && AgentJson.Match(text) is { Success: true } m)
            {
                using var doc = JsonDocument.Parse(m.Groups["json"].Value);
                var root = doc.RootElement;
                var method = root.GetProperty("symbol").GetString()!.Split('.').Last();
                owner = compiled.FirstOrDefault(s => "M" + s.Index == method);
                if (owner is not null)
                {
                    (refuted.TryGetValue(owner, out var l) ? l : refuted[owner] = []).Add(new TvRefutation(method, root.GetProperty("kind").GetString() ?? "",
                        root.TryGetProperty("reason", out var r) ? r.GetString() : null, root.TryGetProperty("contract", out var c) ? c.GetString() : null));
                    continue;
                }
            }

            if (d.Id == "VER102" || !(d.Severity == DiagnosticSeverity.Error || d.Id is "AD0001" or "VER101" or "VER103" or "VER104" or "VER105"))
            {
                continue;
            }

            var at = d.Location.GetLineSpan().StartLinePosition.Line;
            if (d.Location.IsInSource)
            {
                owner = starts.LastOrDefault(x => x.Line <= at).Slot;
            }

            var named = Regex.Match(text, @"V\.M(?<i>\d+)\b");
            if (named.Success)
            {
                owner = compiled.FirstOrDefault(s => s.Index == int.Parse(named.Groups["i"].Value, CultureInfo.InvariantCulture)) ?? owner;
            }

            if (owner is null)
            {
                report.Mismatches.Add($"(no call) {d.Id}: {text.Split('\n')[0]}");
                continue;
            }

            (problems.TryGetValue(owner, out var list) ? list : problems[owner] = []).Add($"{d.Id}: {text.Split('\n')[0]}");
        }

        foreach (var s in compiled)
        {
            var mine = refuted.GetValueOrDefault(s) ?? [];
            var notes = problems.GetValueOrDefault(s) ?? [];
            var run = s.Run!;
            var where = $"{s.Plan.Entry.DocId} {s.Call.Describe}; CLR {run}";
            var knownGap = s.Plan.Entry.Throws.Any(t => t.Obligation == Verifiable.Analyzers.Bcl.BclObligationKind.None);
            Count(report, s, mine, notes, run, where, knownGap, perEntry);
        }
    }

    private static void Inexact(Report report, Slot s, string text) =>
        (report.Inexact.TryGetValue(s.Plan.Entry.DocId, out var l) ? l : report.Inexact[s.Plan.Entry.DocId] = []).Add(text);

    private static void Count(Report report, Slot s, List<TvRefutation> mine, List<string> notes, Outcome run, string where, bool knownGap, Dictionary<string, int> perEntry)
    {
        report.Cases++;
        if (notes.Any(n => n.StartsWith("AD0001", StringComparison.Ordinal)))
        {
            report.Mismatches.Add($"{where}: the analyzer crashed: {notes[0]}");
            return;
        }

        if (notes.Count > 0)
        {
            if (notes.Any(n => n.StartsWith("VER103", StringComparison.Ordinal))) report.Undecided++;
            else report.Refused++;
            report.FirstRefusal.TryAdd(s.Plan.Entry.DocId, s.Call.Describe + " => " + notes[0]);
            return;
        }

        perEntry[s.Plan.Entry.DocId] = perEntry.GetValueOrDefault(s.Plan.Entry.DocId) + 1;
        report.Conclusive++;
        var thrown = mine.Where(r => r.Kind != "Postcondition").ToList();
        if (run.Returned)
        {
            if (run.ValueType is not null && run.ValueType != typeof(void) && Pin("r", run.Value, run.ValueType) is not null)
            {
                if (!mine.Any(r => r.Kind == "Postcondition" && r.Reason == TvOracle.WrongResult))
                    report.Mismatches.Add($"{where}: the analyzer proved the result is not the CLR's (a false proof).");
                if (mine.Any(r => r.Kind == "Postcondition" && r.Reason == TvOracle.PinnedResult))
                    Inexact(report, s, $"{where}: the analyzer did not prove the CLR's result.");
            }

            foreach (var t in thrown)
                Inexact(report, s, $"{where}: the analyzer refuted a {t.Kind} obligation ({t.Contract}), but the call did not throw.");
        }
        else if (thrown.Count == 0 && !knownGap)
        {
            report.Mismatches.Add($"{where}: the CLR threw, but the analyzer refuted no obligation (a missed throw).");
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // What a result is pinned to

    private static string Describe(object? value) => value switch
    {
        null => "null",
        string s => TextLiteral.Of(s),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    private static string? And(params string?[] parts)
    {
        var present = parts.Where(p => p is not null).ToList();
        return present.Count == 0 ? null : string.Join(" && ", present.Select(p => $"({p})"));
    }

    private static string Long(long l) => l == long.MinValue ? "long.MinValue" : l.ToString(CultureInfo.InvariantCulture) + "L";

    private static string Real(double d) => d.ToString("R", CultureInfo.InvariantCulture) is var t && t.IndexOfAny(['.', 'E']) < 0 ? t + ".0" : d.ToString("R", CultureInfo.InvariantCulture);

    private static string? PinReal(string e, double d)
    {
        if (double.IsNaN(d)) return $"double.IsNaN({e})";
        if (double.IsPositiveInfinity(d)) return $"double.IsPositiveInfinity({e})";
        if (double.IsNegativeInfinity(d)) return $"double.IsNegativeInfinity({e})";
        if (d == 0) return $"{e} == 0.0 && double.IsNegative({e}) == {(double.IsNegative(d) ? "true" : "false")}";
        return $"{e} == {Real(d)}";
    }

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

        switch (v)
        {
            case bool b:
                return b ? e : $"!{e}";
            case int i:
                return $"{e} == {(i == int.MinValue ? "int.MinValue" : i.ToString(CultureInfo.InvariantCulture))}";
            case long l:
                return $"{e} == {(l == long.MinValue ? "long.MinValue" : TextLiteral.Of(l))}";
            case string or char or uint or ulong or byte or sbyte or short or ushort:
                return $"{e} == {TextLiteral.Of(v)}";
            case double d:
                return PinReal(e, d);
            case float f:
                return PinReal($"(double){e}", f);
            case Half h:
                return PinReal($"(double){e}", (double)h);
            case decimal m:
                return $"{e} == {m.ToString(CultureInfo.InvariantCulture)}m";
            case Int128 i128:
                return i128 == Int128.MinValue ? $"{e} == global::System.Int128.MinValue" : i128 == Int128.MaxValue ? $"{e} == global::System.Int128.MaxValue"
                    : i128 >= long.MinValue && i128 <= long.MaxValue ? $"{e} == (global::System.Int128)({Long((long)i128)})" : null;
            case UInt128 u128:
                return u128 == UInt128.MaxValue ? $"{e} == global::System.UInt128.MaxValue"
                    : u128 <= ulong.MaxValue ? $"{e} == (global::System.UInt128)({(ulong)u128}UL)" : null;
            case DateTime dt:
                return $"{e}.Ticks == {dt.Ticks}L";
            case DateTimeOffset dto:
                return $"{e}.UtcTicks == {dto.UtcTicks}L && {e}.Ticks == {dto.Ticks}L";
            case TimeSpan ts:
                return $"{e}.Ticks == {ts.Ticks}L";
            case DateOnly dn:
                return $"{e}.DayNumber == {dn.DayNumber}";
            case TimeOnly to:
                return $"{e}.Ticks == {to.Ticks}L";
            case Guid g:
                return g == Guid.Empty ? $"{e} == global::System.Guid.Empty" : $"{e} != global::System.Guid.Empty";
            case Index ix:
                return $"{e}.Value == {ix.Value} && {e}.IsFromEnd == {(ix.IsFromEnd ? "true" : "false")}";
            case Range rg:
                return And(Pin($"{e}.Start", rg.Start, typeof(Index)), Pin($"{e}.End", rg.End, typeof(Index)));
        }

        if (t.IsEnum)
        {
            return $"{e} == (global::{t.FullName!.Replace('+', '.')})({Convert.ToInt64(v, CultureInfo.InvariantCulture)})";
        }

        if (t.IsGenericType)
        {
            var def = t.GetGenericTypeDefinition();
            var name = def.FullName ?? "";
            if (name.StartsWith("System.ValueTuple`", StringComparison.Ordinal))
            {
                return And(t.GetFields().Select(f => Pin($"{e}.{f.Name}", f.GetValue(v), f.FieldType)).ToArray());
            }

            if (name == "System.Collections.Generic.KeyValuePair`2")
            {
                // Key and Value are opaque in the manifest (a fresh value each read): nothing can be pinned through them.
                return null;
            }

            var element = t.GetGenericArguments()[0];
            if (name == "System.Collections.Immutable.ImmutableArray`1")
            {
                if ((bool)t.GetProperty("IsDefault")!.GetValue(v)!) return $"{e}.IsDefault";
                var items = ((System.Collections.IEnumerable)v).Cast<object?>().ToList();
                return And(new[] { $"!{e}.IsDefault", $"{e}.Length == {items.Count}" }.Concat(items.Take(4).Select((x, k) => Pin($"{e}[{k}]", x, element))).ToArray());
            }

            if (name == "System.Collections.Immutable.ImmutableList`1")
            {
                var items = ((System.Collections.IEnumerable)v).Cast<object?>().ToList();
                return And(new[] { $"{e}.Count == {items.Count}" }.Concat(items.Take(4).Select((x, k) => Pin($"{e}[{k}]", x, element))).ToArray());
            }

            if (name is "System.Collections.Immutable.ImmutableHashSet`1" or "System.Collections.Immutable.ImmutableDictionary`2")
            {
                return $"{e}.Count == {((System.Collections.ICollection)v).Count}";
            }
        }

        return null;
    }
}
