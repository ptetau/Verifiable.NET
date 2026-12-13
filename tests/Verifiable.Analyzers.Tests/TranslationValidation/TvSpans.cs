using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using GalaxyCheck;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers.Tests.TranslationValidation;

/// <summary>
/// A generated method <c>static R M(string? s, ImmutableArray&lt;int&gt; a, ImmutableList&lt;int&gt;? l, int i, int j)</c> that returns one expression over
/// <c>ReadOnlySpan</c>, <c>ReadOnlyMemory</c>, <c>System.Index</c> and <c>System.Range</c> (#203): <c>a.AsSpan()</c>, <c>s.AsSpan(i, j)</c>,
/// <c>Slice</c>, <c>x[^k]</c>, <c>x[a..b]</c> on a string, an ImmutableArray, an ImmutableList and a span, Index and Range values and
/// their members. Indexes come from a small set of edges (negative, 0, the length, past it, int.MinValue, int.MaxValue).
/// </summary>
public sealed record SpanProgram(string ResultType, string Expr)
{
    public string Signature(string name) => $"public static {ResultType} {name}(string? s, ImmutableArray<int> a, ImmutableList<int>? l, int i, int j)";

    public override string ToString() => $"{Signature("M")} => {Expr};";
}

/// <summary>One set of argument values: <c>A</c> null is a default array, <c>L</c> null is a null list.</summary>
public sealed record SpanInput(string? S, int[]? A, int[]? L, int I, int J)
{
    public object?[] Box() => [S, A is null ? default(ImmutableArray<int>) : ImmutableArray.CreateRange(A), L is null ? null : ImmutableList.CreateRange(L), I, J];

    public string RenderPin()
    {
        var parts = new List<string> { $"s == {TextLiteral.Of(S)}" };
        parts.Add(A is null ? "a.IsDefault" : "!a.IsDefault && a.Length == " + A.Length + string.Concat(A.Select((v, k) => $" && a[{k}] == {v}")));
        parts.Add(L is null ? "l is null" : "l is not null && l.Count == " + L.Length + string.Concat(L.Select((v, k) => $" && l[{k}] == {v}")));
        parts.Add($"i == {I.ToString(CultureInfo.InvariantCulture)}");
        parts.Add($"j == {J.ToString(CultureInfo.InvariantCulture)}");
        return string.Join(" && ", parts.Select(p => $"({p})"));
    }

    public string Describe() => $"s={TextLiteral.Of(S)}, a={(A is null ? "default" : "[" + string.Join(",", A) + "]")}, l={(L is null ? "null" : "[" + string.Join(",", L) + "]")}, i={I}, j={J}";
}

internal static class TvSpanGenerators
{
    private static readonly string?[] Texts = ["", "a", "ab", "abc", "hello", "😀x", null];

    private static readonly int[][] Arrays = [[], [7], [1, 2, 3], [4, 5, 6, 7, 8]];

    private static readonly int[] Edges = [-2, -1, 0, 1, 2, 3, 4, 5, 6, 100, int.MaxValue, int.MinValue];

    private static IGen<int> Edge() => Gen.Choose((Gen.Int32().Between(-1, 6), 5), (Gen.Element(Edges), 3));

    public static IGen<IReadOnlyList<SpanInput>> Inputs(int count) =>
        (from s in Gen.Element(Texts)
         from a in Gen.Choose((Gen.Element(Arrays).Select(x => (int[]?)x), 5), (Gen.Constant((int[]?)null), 1))
         from l in Gen.Choose((Gen.Element(Arrays).Select(x => (int[]?)x), 5), (Gen.Constant((int[]?)null), 1))
         from i in Edge()
         from j in Edge()
         select new SpanInput(s, a, l, i, j))
        .ListOf().WithCount(count).Select(l => (IReadOnlyList<SpanInput>)l.ToList());

    public static IGen<SpanProgram> Program() =>
        Gen.Choose(
            (Int(2).Select(e => new SpanProgram("int", e)), 6),
            (Char(2).Select(e => new SpanProgram("char", e)), 2),
            (Str(2).Select(e => new SpanProgram("string", e)), 2));

    /// <summary>A length argument at the edges of an int: GetOffset of an index from the end wraps when it is negative (#314).</summary>
    private static IGen<string> LengthEdge() => Gen.Element(new[] { "int.MinValue", "(int.MinValue + 1)", "-2", "-1", "0", "int.MaxValue", "i", "j" });

    private static IGen<string> IntLeaf() => Gen.Element(new[] { "i", "j", "0", "1", "2", "-1", "3" });

    /// <summary>An Index: an int (a start), <c>^k</c>, an Index value, or one from a member.</summary>
    private static IGen<string> Idx() =>
        Gen.Choose(
            (IntLeaf().Select(x => $"({x})"), 3),
            (IntLeaf().Select(x => $"^({x})"), 3),
            (IntLeaf().Select(x => $"(Index)({x})"), 1),
            (IntLeaf().Select(x => $"Index.FromStart({x})"), 1),
            (IntLeaf().Select(x => $"Index.FromEnd({x})"), 1),
            (Gen.Element(new[] { "Index.Start", "Index.End", "default(Index)" }), 1));

    /// <summary>An expression of type Index (never an int, whose Equals takes an object).</summary>
    private static IGen<string> IndexValue() =>
        Gen.Choose(
            (IntLeaf().Select(x => $"^({x})"), 3),
            (IntLeaf().Select(x => $"(Index)({x})"), 2),
            (IntLeaf().Select(x => $"Index.FromStart({x})"), 1),
            (IntLeaf().Select(x => $"Index.FromEnd({x})"), 1),
            (Gen.Element(new[] { "Index.Start", "Index.End", "default(Index)" }), 1));

    /// <summary>A range literal or Range value.</summary>
    private static IGen<string> Range() =>
        Gen.Choose(
            (from x in Idx() from y in Idx() select $"{x}..{y}", 4),
            (Idx().Select(x => $"{x}.."), 2),
            (Idx().Select(x => $"..{x}"), 2),
            (Gen.Constant(".."), 1),
            (Gen.Element(new[] { "Range.All", "(1..^1)", "default(Range)" }), 1));

    private static IGen<string> Str(int depth)
    {
        var leaf = Gen.Element(new[] { "s!", "\"hello\"", "\"\"" });
        if (depth == 0) return leaf;
        var sub = Str(depth - 1);
        return Gen.Choose(
            (leaf, 2),
            (from x in sub from r in Range() select $"{x}[{r}]", 5));
    }

    /// <summary>A span of int: from the array, sliced, or from a memory.</summary>
    private static IGen<string> Span(int depth)
    {
        var leaf = Gen.Element(new[] { "a.AsSpan()", "a.AsMemory().Span", "ImmutableArray<int>.Empty.AsSpan()", "default(ReadOnlySpan<int>)" });
        if (depth == 0) return leaf;
        var sub = Span(depth - 1);
        var mem = Memory(depth - 1);
        return Gen.Choose(
            (leaf, 2),
            (from x in sub from r in Range() select $"{x}[{r}]", 3),
            (from x in sub from k in IntLeaf() select $"{x}.Slice({k})", 2),
            (from x in sub from k in IntLeaf() from n in IntLeaf() select $"{x}.Slice({k}, {n})", 2),
            (mem.Select(m => $"{m}.Span"), 1));
    }

    private static IGen<string> Memory(int depth)
    {
        var leaf = Gen.Element(new[] { "a.AsMemory()", "default(ReadOnlyMemory<int>)" });
        if (depth == 0) return leaf;
        var sub = Memory(depth - 1);
        return Gen.Choose(
            (leaf, 2),
            (from x in sub from r in Range() select $"{x}[{r}]", 2),
            (from x in sub from k in IntLeaf() select $"{x}.Slice({k})", 1),
            (from x in sub from k in IntLeaf() from n in IntLeaf() select $"{x}.Slice({k}, {n})", 1));
    }

    /// <summary>A string span (of char) and its memory, from a string.</summary>
    private static IGen<string> CharSpan(int depth)
    {
        var leaf = Gen.Element(new[] { "s.AsSpan()", "s.AsMemory().Span", "\"abc\".AsSpan()", "default(ReadOnlySpan<char>)" });
        if (depth == 0) return Gen.Choose((leaf, 3), (IntLeaf().Select(k => $"s.AsSpan({k})"), 2), (from k in IntLeaf() from n in IntLeaf() select $"s.AsSpan({k}, {n})", 2),
            (IntLeaf().Select(k => $"s.AsMemory({k}).Span"), 1), (from k in IntLeaf() from n in IntLeaf() select $"s.AsMemory({k}, {n}).Span", 1));
        var sub = CharSpan(depth - 1);
        return Gen.Choose(
            (CharSpan(0), 3),
            (from x in sub from r in Range() select $"{x}[{r}]", 3),
            (from x in sub from k in IntLeaf() select $"{x}.Slice({k})", 2),
            (from x in sub from k in IntLeaf() from n in IntLeaf() select $"{x}.Slice({k}, {n})", 2));
    }

    private static IGen<string> Int(int depth)
    {
        var leaf = IntLeaf();
        if (depth == 0) return leaf;
        return Gen.Choose(
            (leaf, 1),
            (Span(depth).Select(x => $"{x}.Length"), 3),
            (CharSpan(depth).Select(x => $"{x}.Length"), 3),
            (Span(depth).Select(x => $"({x}.IsEmpty ? 1 : 0)"), 1),
            (CharSpan(depth).Select(x => $"({x}.IsEmpty ? 1 : 0)"), 1),
            (from x in Span(depth) from k in Idx() select $"{x}[{k}]", 3),
            (from x in Memory(depth) select $"{x}.Length", 1),
            (Str(depth).Select(x => $"{x}.Length"), 2),
            (from r in Range() select $"a[{r}].Length", 3),
            (from r in Range() from k in Idx() select $"a[{r}][{k}]", 2),
            (from k in Idx() select $"a[{k}]", 3),
            (from k in Idx() select $"l![{k}]", 3),
            (from x in Memory(depth) from r in Range() select $"{x}[{r}].Length", 1),
            (from k in IntLeaf() select $"((Index)({k})).Value", 1),
            (from k in IntLeaf() select $"(^({k})).Value", 1),
            (from k in IntLeaf() select $"((^({k})).IsFromEnd ? 1 : 0)", 1),
            (from k in IntLeaf() from n in IntLeaf() select $"(^({k})).GetOffset({n})", 2),
            (from k in IntLeaf() from n in IntLeaf() select $"Index.FromStart({k}).GetOffset({n})", 1),
            (from k in IntLeaf() from n in LengthEdge() select $"(^({k})).GetOffset({n})", 3),
            (from r in Range() select $"({r}).Start.Value", 1),
            (from r in Range() from n in IntLeaf() select $"({r}).End.GetOffset({n})", 1),
            (from x in IndexValue() from y in IndexValue() select $"(({x}).Equals({y}) ? 1 : 0)", 1));
    }

    private static IGen<string> Char(int depth)
    {
        var leaf = Gen.Element(new[] { "'a'", "'Z'" });
        if (depth == 0) return leaf;
        return Gen.Choose(
            (leaf, 1),
            (from x in Str(depth) from k in Idx() select $"{x}[{k}]", 4),
            (from x in CharSpan(depth) from k in Idx() select $"{x}[{k}]", 4),
            (from x in CharSpan(depth) from k in IntLeaf() select $"{x}[{k}]", 2));
    }
}

/// <summary>
/// The differential oracle for <see cref="SpanProgram"/>: the analyzer must admit the CLR's result (refute <c>r != v</c>), prove it
/// (not refute <c>r == v</c>: the model is exact), and refute an obligation (Precondition or CollectionBounds) exactly where the CLR threw.
/// </summary>
internal static class TvSpanOracle
{
    private static readonly Lazy<ImmutableArray<MetadataReference>> References = new(() =>
    {
        var tpa = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        var wanted = new[] { "System.Runtime.dll", "System.Private.CoreLib.dll", "netstandard.dll", "System.Collections.Immutable.dll", "System.Memory.dll" };
        return tpa.Split(Path.PathSeparator)
            .Where(p => wanted.Contains(Path.GetFileName(p)))
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToImmutableArray();
    });

    private sealed record Outcome(object? Value, string? Exception)
    {
        public bool Returned => Exception is null;
    }

    private const string Usings = "using System;\nusing System.Collections.Immutable;\n";

    private static Outcome[]? Execute(SpanProgram program, IReadOnlyList<SpanInput> inputs)
    {
        var source = $$"""
            #nullable enable
            {{Usings}}
            namespace TvExec;
            public static class U
            {
                {{program.Signature("M")}} => {{program.Expr}};
            }
            """;
        var compilation = CSharpCompilation.Create(
            "TvSpanExec" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview))],
            References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
        using var ms = new MemoryStream();
        if (!compilation.Emit(ms).Success)
        {
            return null;
        }

        var context = new AssemblyLoadContext("tvs", isCollectible: true);
        try
        {
            ms.Position = 0;
            var m = context.LoadFromStream(ms).GetType("TvExec.U")!.GetMethod("M")!;
            return inputs.Select(input =>
            {
                try
                {
                    return new Outcome(m.Invoke(null, input.Box()), null);
                }
                catch (TargetInvocationException ex)
                {
                    return new Outcome(null, ex.InnerException!.GetType().Name);
                }
            }).ToArray();
        }
        finally
        {
            context.Unload();
        }
    }

    private static string BuildVerificationSource(SpanProgram program, IReadOnlyList<SpanInput> inputs, Outcome[] runs)
    {
        var sb = new StringBuilder();
        sb.AppendLine("#nullable enable");
        sb.Append(Usings);
        sb.AppendLine("using Verifiable.Contracts;");
        sb.AppendLine("namespace TvCheck;");
        sb.AppendLine("[Verifiable]");
        sb.AppendLine("public static class V");
        sb.AppendLine("{");
        for (var n = 0; n < inputs.Count; n++)
        {
            sb.Append("    ").AppendLine(program.Signature($"M{n}"));
            sb.AppendLine("    {");
            sb.Append("        Spec.Requires(").Append(inputs[n].RenderPin()).AppendLine(", \"pinned inputs\");");
            if (runs[n].Returned)
            {
                var lit = TextLiteral.Of(runs[n].Value);
                sb.Append("        Spec.Ensures<").Append(program.ResultType).Append(">(r => r == ").Append(lit).Append(", \"").Append(TvOracle.PinnedResult).AppendLine("\");");
                sb.Append("        Spec.Ensures<").Append(program.ResultType).Append(">(r => r != ").Append(lit).Append(", \"").Append(TvOracle.WrongResult).AppendLine("\");");
            }

            sb.Append("        return ").Append(program.Expr).AppendLine(";");
            sb.AppendLine("    }");
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    private static int _programs, _cases, _undecided, _compileFailed, _refused;

    static TvSpanOracle()
    {
        var path = Environment.GetEnvironmentVariable("VERIFIABLE_TV_STATS");
        if (!string.IsNullOrEmpty(path))
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
                File.AppendAllText(path, $"spans: programs={_programs} cases={_cases} undecided(VER103)={_undecided} compileFailed={_compileFailed} refused={_refused}{Environment.NewLine}");
        }
    }

    /// <summary>Null when the analyzer and the CLR agree, else a description of each disagreement.</summary>
    public static string? Check(SpanProgram program, IReadOnlyList<SpanInput> inputs)
    {
        System.Threading.Interlocked.Increment(ref _programs);
        var runs = Execute(program, inputs);
        if (runs is null)
        {
            System.Threading.Interlocked.Increment(ref _compileFailed);
            return null;
        }

        System.Threading.Interlocked.Add(ref _cases, inputs.Count);
        var source = BuildVerificationSource(program, inputs, runs);
        var (refutations, problems) = TvOracle.Analyze(source, new VerifiableSmtAnalyzer());
        var undecided = new HashSet<int>();
        foreach (var problem in problems.ToList())
        {
            var m = TvOracle.UndecidedMethod.Match(problem);
            if (m.Success)
            {
                undecided.Add(int.Parse(m.Groups["i"].Value, CultureInfo.InvariantCulture));
                problems.Remove(problem);
            }
        }

        System.Threading.Interlocked.Add(ref _undecided, undecided.Count);
        if (problems.Count > 0)
        {
            // A program the analyzer refuses (VER101) is a hole in the generator, not a disagreement: every member it uses is modelled.
            System.Threading.Interlocked.Increment(ref _refused);
        }

        var errors = new List<string>(problems);
        for (var n = 0; n < inputs.Count; n++)
        {
            if (undecided.Contains(n))
            {
                continue;
            }

            var run = runs[n];
            var mine = refutations.Where(r => r.Method == $"M{n}").ToList();
            var where = $"M{n} ({inputs[n].Describe()}; CLR {(run.Returned ? "returned " + TextLiteral.Of(run.Value) : "threw " + run.Exception)})";
            var thrown = mine.Where(r => r.Kind is "Precondition" or "CollectionBounds").ToList();
            if (run.Returned)
            {
                if (!mine.Any(r => r.Kind == "Postcondition" && r.Reason == TvOracle.WrongResult))
                    errors.Add($"{where}: the analyzer proved the result is not the CLR's (a false proof).");
                if (mine.Any(r => r.Kind == "Postcondition" && r.Reason == TvOracle.PinnedResult))
                    errors.Add($"{where}: the analyzer did not prove the CLR's result, which the model states exactly.");
                foreach (var t in thrown)
                    errors.Add($"{where}: the analyzer refuted a {t.Kind} obligation ({t.Contract}), but the call did not throw.");
            }
            else if (thrown.Count == 0)
            {
                errors.Add($"{where}: the CLR threw, but the analyzer refuted no Precondition or CollectionBounds obligation (a missed throw).");
            }

            foreach (var other in mine.Where(r => r.Kind is not ("Postcondition" or "Precondition" or "CollectionBounds")))
                errors.Add($"{where}: unexpected refuted {other.Kind} obligation.");
        }

        return errors.Count == 0
            ? null
            : string.Join(Environment.NewLine, errors) + Environment.NewLine + "Verification source:" + Environment.NewLine + source;
    }
}

internal static class TvSpanProperty
{
    public static Property Agrees(int inputsPerProgram = 4)
    {
        var one = from program in TvSpanGenerators.Program() from inputs in TvSpanGenerators.Inputs(inputsPerProgram) select (program, inputs);
        return TvProperty.Scale == 1
            ? one.ForAll(Check)
            : one.ListOf().WithCount(TvProperty.Scale).ForAll(cases =>
            {
                foreach (var c in cases)
                {
                    Check(c);
                }
            });
    }

    private static void Check((SpanProgram program, IReadOnlyList<SpanInput> inputs) c)
    {
        var disagreement = TvSpanOracle.Check(c.program, c.inputs);
        if (disagreement is not null)
        {
            throw new TranslationDisagreement(disagreement);
        }
    }

    private sealed class TranslationDisagreement(string message) : Exception(message);
}
