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

namespace Verifiable.Analyzers.Tests.TranslationValidation;

/// <summary>
/// The range of a decimal input: <c>Lo &lt;= x &lt;= Hi</c>, and, with <see cref="Places"/>, <c>decimal.Round(x, Places) == x</c>.
/// </summary>
public sealed record DRange(decimal Lo, decimal Hi, int? Places)
{
    public string Requires(string name) =>
        $"{name} >= {DecimalText.Literal(Lo)} && {name} <= {DecimalText.Literal(Hi)}" + (Places is { } p ? $" && decimal.Round({name}, {p}) == {name}" : "");

    public string Pinned(string name, decimal v) =>
        $"{name} >= {DecimalText.Literal(v)} && {name} <= {DecimalText.Literal(v)}" + (Places is { } p ? $" && decimal.Round({name}, {p}) == {name}" : "");
}

/// <summary>
/// A generated money formula <c>static decimal M(decimal a, decimal b, int n)</c> (#228): <c>a</c> is an amount, <c>b</c> a
/// rate, <c>n</c> a count, each bounded by a precondition; some statements, then a return. Expressions are C# text.
/// </summary>
public sealed record DProgram(DRange A, DRange B, int NLo, int NHi, ImmutableArray<string> Body, string Result)
{
    public const string Signature = "decimal a, decimal b, int n";

    public string Requires() => $"{A.Requires("a")} && {B.Requires("b")} && n >= {NLo} && n <= {NHi}";

    public string RenderBody(string indent)
    {
        var sb = new StringBuilder();
        foreach (var s in Body) sb.Append(indent).AppendLine(s);
        sb.Append(indent).Append("return ").Append(Result).AppendLine(";");
        return sb.ToString();
    }

    public override string ToString() =>
        $"requires {Requires()}: decimal M({Signature}) {{ {RenderBody("").Replace(Environment.NewLine, " ").Trim()} }}";
}

/// <summary>One set of argument values.</summary>
public sealed record DInput(decimal A, decimal B, int N)
{
    public object[] Box() => [A, B, N];

    public override string ToString() => $"a={A}, b={B}, n={N}";
}

internal static class DecimalText
{
    /// <summary>A decimal literal that keeps the value (and its trailing zeros), in parentheses when negative.</summary>
    public static string Literal(decimal v)
    {
        var s = v.ToString(CultureInfo.InvariantCulture) + "m";
        return v < 0 ? $"({s})" : s;
    }
}

/// <summary>GalaxyCheck generators of small money formulas.</summary>
internal static class TvDecimalGenerators
{
    private static readonly DRange[] Amounts =
    [
        new(0m, 1_000_000m, 2), new(0m, 100m, 2), new(-1000m, 1000m, 2), new(0.01m, 50m, 2), new(0m, 10m, null), new(0m, 1_000_000m, null),
        new(-1m, 1000m, null), new(-1000m, 1m, null),
    ];

    /// <summary>
    /// Amounts whose bounds are not symmetric about zero and carry no grid (so a subtraction of them rounds). The bounds
    /// of <c>-a</c> are those of <c>a</c> mirrored, and only an asymmetric range tells the two apart: the review of #242
    /// found <c>-a</c> given <c>a</c>'s own bounds, which proved false claims about <c>-a * b</c> and about
    /// <c>Math.Abs(a)</c> after a rounded <c>x - a</c>.
    /// </summary>
    private static readonly DRange[] SignedAmounts =
    [
        new(-1m, 1000m, null), new(-1000m, 1m, null), new(0m, 1m, null), new(-5m, 100_000m, null), new(-100_000m, 5m, 2),
        new(-1m, 10_000_000_000_000_000_000_000_000_000m, null),
    ];

    /// <summary>
    /// Wide asymmetric amounts for the overflow template: <c>-a * 100m</c> overflows at the far end, and is only seen to
    /// fit when <c>-a</c> is given bounds narrower than its own (the overflow check is skipped for a result that fits).
    /// </summary>
    private static readonly DRange[] WideSignedAmounts =
    [
        new(-1m, 10_000_000_000_000_000_000_000_000_000m, null), new(-10_000_000_000_000_000_000_000_000_000m, 1m, null),
    ];

    private static readonly DRange[] Rates =
    [
        new(0m, 1m, null), new(0m, 0.5m, null), new(1m, 2m, null), new(-1m, 1m, null), new(0.01m, 100m, null), new(0m, 1m, 4), new(1m, 1000m, 2),
    ];

    /// <summary>
    /// Counts for <see cref="TvDecimalGenerators.SignedProgram"/>: some reach far beyond <c>short</c>, so a bound that only
    /// holds where a narrowing did not throw is visibly wrong on the other branch.
    /// </summary>
    private static readonly (int Lo, int Hi)[] SignedCounts = [(-5, 5), (1, 100_000), (1_000_000_000, 1_000_000_005), (-1_000_000_005, -1_000_000_000)];

    /// <summary>Rates with a positive width, so that the bounds of a product with them are informative.</summary>
    private static readonly DRange[] SignedRates = [new(1m, 2m, null), new(0.01m, 100m, null), new(0m, 1m, null), new(-3m, -1m, null), new(-1m, 1m, null)];

    private static readonly (int Lo, int Hi)[] Counts = [(1, 12), (0, 1000), (-5, 5), (1, 1), (1, 100)];

    private static readonly string[] Literals = ["0.01m", "0.5m", "1m", "2m", "3m", "12m", "100m", "0.029m", "0.30m", "1.5m", "(-2m)", "0.125m"];

    private static readonly string[] Modes = ["ToEven", "AwayFromZero", "ToZero", "ToNegativeInfinity", "ToPositiveInfinity"];

    public static IGen<DProgram> Program() =>
        from a in Gen.Element(Amounts)
        from b in Gen.Element(Rates)
        from n in Gen.Element(Counts)
        from count in Gen.Int32().Between(0, 2)
        from body in Body(a, b, n, count, ["a", "b", "((decimal)n)"])
        from result in Expr(a, b, n, VarsOf(body))
        select new DProgram(a, b, n.Lo, n.Hi, body, result);

    /// <summary>
    /// Formulas built around a negation (#242 review): <c>-x * y</c>, a name bound to <c>-x</c>, and a rounded
    /// subtraction <c>y - x</c> followed by a use of <c>x</c> (inside <c>Math.Abs</c>, or negated again), over
    /// asymmetric ranges. A wrong interval for <c>-x</c> shows as a proved bound some run breaks, or a missed overflow.
    /// Also a conversion that may throw (<c>checked((short)n)</c>, <c>(decimal)</c> of an <c>Int128</c>) times <c>b</c> on one
    /// branch of a <c>?:</c>, with <c>n</c> unbounded by it on the other: a bound true only where the conversion did not
    /// throw must not reach the other branch.
    /// </summary>
    public static IGen<DProgram> SignedProgram() =>
        from template in Gen.Int32().Between(0, 7)
        from a in Gen.Element(template == 4 ? WideSignedAmounts : SignedAmounts)
        from b in Gen.Element(SignedRates)
        from n in Gen.Element(SignedCounts)
        from x in Gen.Element(template == 4 ? new[] { "a" } : new[] { "a", "a", "b" })
        from y in Gen.Element(new[] { "b", "b", "((decimal)n)", "a" })
        from wrap in Gen.Element(new[] { "{0}", "{0}", "decimal.Round({0}, 2)", "Math.Max({0}, (-1m))", "({0} + 0.5m)" })
        let parts = SignedTemplate(template, x, y != x ? y : x == "a" ? "b" : "a")
        select new DProgram(a, b, n.Lo, n.Hi, parts.Body, string.Format(System.Globalization.CultureInfo.InvariantCulture, wrap, parts.Result));

    private static (ImmutableArray<string> Body, string Result) SignedTemplate(int template, string x, string y) => template switch
    {
        0 => (ImmutableArray<string>.Empty, $"((-{x}) * {y})"),
        1 => (ImmutableArray.Create($"decimal v0 = {y} - {x};"), $"(Math.Abs({x}) * {y})"),
        2 => (ImmutableArray.Create($"decimal v0 = -{x};"), $"(v0 * {y})"),
        3 => (ImmutableArray.Create($"decimal v0 = {y} - {x};"), $"(v0 + (-{x}) * {y})"),
        4 => (ImmutableArray.Create($"decimal v0 = {y} - {x};"), $"((-{x}) * 100m)"),
        5 => (ImmutableArray<string>.Empty, $"(Math.Abs(-{x}) * {y})"),
        // A conversion that throws outside a range, on one branch only: its range bounds the converted value there, never
        // n on the other branch (review of #242: such a bound, stated on every path, proved n small everywhere).
        6 => (ImmutableArray.Create("decimal v0 = n >= -1000 && n <= 1000 ? (decimal)checked((short)n) * b : 0m;"), "(v0 + (decimal)n)"),
        _ => (ImmutableArray.Create("decimal v0 = n >= -1000 && n <= 1000 ? (decimal)((Int128)n * n * n * n) * b : 0m;"), "(v0 + (decimal)n)"),
    };

    private static string[] VarsOf(ImmutableArray<string> body) =>
        new[] { "a", "b", "((decimal)n)" }.Concat(Enumerable.Range(0, body.Length).Select(k => $"v{k}")).ToArray();

    private static IGen<ImmutableArray<string>> Body(DRange a, DRange b, (int Lo, int Hi) n, int remaining, string[] vars)
    {
        if (remaining == 0) return Gen.Constant(ImmutableArray<string>.Empty);
        var name = $"v{vars.Length - 3}";
        return from init in Expr(a, b, n, vars)
               from rest in Body(a, b, n, remaining - 1, [.. vars, name])
               select rest.Insert(0, $"decimal {name} = {init};");
    }

    /// <summary>Divisors that are never zero: a literal, <c>n</c> or <c>b</c> when their range excludes zero, <c>1 + b</c> for a non-negative rate.</summary>
    private static string[] Divisors(DRange b, (int Lo, int Hi) n)
    {
        var d = new List<string> { "3m", "12m", "100m", "0.5m" };
        if (n.Lo >= 1) d.Add("n");
        if (b.Lo >= 1m) d.Add("b");
        if (b.Lo >= 0m) d.Add("(1 + b)");
        return d.ToArray();
    }

    private static IGen<string> Expr(DRange a, DRange b, (int Lo, int Hi) n, string[] vars)
    {
        var leaf = Gen.Choose((Gen.Element(vars), 6), (Gen.Element(Literals), 3));
        var divisors = Divisors(b, n);
        return Gen.Recursive(
            leaf,
            smaller => Gen.Choose(
                (from op in Gen.Element(new[] { "+", "-", "*" }) from l in smaller from r in smaller select $"({l} {op} {r})", 8),
                (from l in smaller from d in Gen.Element(divisors) select $"({l} / {d})", 3),
                (from e in smaller from d in Gen.Element(new[] { 0, 1, 2, 2, 4 }) select $"decimal.Round({e}, {d})", 5),
                (from e in smaller from d in Gen.Element(new[] { 0, 2 }) from m in Gen.Element(Modes) select $"decimal.Round({e}, {d}, MidpointRounding.{m})", 2),
                (from e in smaller select $"Math.Round({e}, 2)", 1),
                (from f in Gen.Element(new[] { "Truncate", "Floor", "Ceiling" }) from e in smaller select $"decimal.{f}({e})", 2),
                (from f in Gen.Element(new[] { "Min", "Max" }) from l in smaller from r in smaller select $"Math.{f}({l}, {r})", 2),
                (from e in smaller select $"Math.Abs({e})", 1),
                (from e in smaller select $"(-{e})", 1),
                (from e in smaller
                 from lo in Gen.Element(new[] { "0m", "0.5m", "(-1m)" })
                 from hi in Gen.Element(new[] { "10m", "100m", "1000.25m" })
                 select $"Math.Clamp({e}, {lo}, {hi})", 2),
                (from l in smaller
                 from r in smaller
                 from op in Gen.Element(new[] { "<", "<=", ">", ">=" })
                 from t in smaller
                 from e in smaller
                 select $"({l} {op} {r} ? {t} : {e})", 2),
                (from k in Gen.Int32().Between(n.Lo, n.Hi) from t in smaller from e in smaller select $"(n > {k} ? {t} : {e})", 1)),
            maxDepth: 2);
    }

    /// <summary>
    /// Values of an input in its range: both ends, the middle, and random values (on the grid of <see cref="DRange.Places"/>
    /// when the range has one, else with up to 28 digits).
    /// </summary>
    public static IReadOnlyList<decimal> Samples(DRange r, Random rng, int count)
    {
        var values = new List<decimal> { r.Lo, r.Hi, Snap(r, (r.Lo + r.Hi) / 2m) };
        while (values.Count < count)
        {
            var t = (decimal)rng.NextDouble();
            var v = r.Lo + (r.Hi - r.Lo) * t;
            if (rng.Next(3) == 0) v = r.Lo + (r.Hi - r.Lo) * t * t * t;
            values.Add(Snap(r, Math.Clamp(v, r.Lo, r.Hi)));
        }
        return values;
    }

    private static decimal Snap(DRange r, decimal v) =>
        r.Places is { } p ? Math.Clamp(decimal.Round(v, p, MidpointRounding.ToZero), r.Lo, r.Hi) : v;
}

/// <summary>What one run of a generated formula did.</summary>
public sealed record DOutcome(decimal? Value, string? Exception)
{
    public override string ToString() => Exception is null ? $"returned {Value}" : $"threw {Exception}";
}

/// <summary>
/// The differential oracle for money formulas (#228). The CLR runs the formula on many inputs in its ranges. Then the
/// analyzer checks claims about it over the whole range: that the result is in cents, that it stays below the largest
/// result seen and above the smallest (false: some run reached them), that it is not a value a run returned (false),
/// and, for a few inputs pinned by bounds, the exact result the CLR gave and its negation. A claim the analyzer proves
/// must hold on every run; one a run breaks must be refuted or left undecided. An input on which the CLR threw
/// <c>OverflowException</c> must give an Overflow refutation (or VER103). Proving the pinned result is counted, not
/// required: the analyzer over-approximates rounding it cannot show exact.
/// </summary>
internal static class TvDecimalOracle
{
    private static int _programs, _proved, _undecided, _pinnedProved, _pinned;

    static TvDecimalOracle()
    {
        var path = Environment.GetEnvironmentVariable("VERIFIABLE_TV_STATS");
        if (!string.IsNullOrEmpty(path))
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
                File.AppendAllText(path, $"decimal programs={_programs} provedClaims={_proved} undecided(VER103)={_undecided} pinnedExact={_pinnedProved}/{_pinned}{Environment.NewLine}");
        }
    }

    private const string Cents = "cents";
    private const string BelowMax = "below the largest run";
    private const string AboveMin = "above the smallest run";
    private const string NotARun = "not a value a run returned";

    private static readonly Lazy<ImmutableArray<MetadataReference>> References = new(() =>
    {
        var tpa = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        return tpa.Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p) is "System.Runtime.dll" or "System.Private.CoreLib.dll" or "netstandard.dll" or "System.Runtime.Extensions.dll")
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToImmutableArray();
    });

    public static DOutcome[]? Execute(DProgram program, IReadOnlyList<DInput> inputs)
    {
        var source = $$"""
            using System;
            namespace TvExec;
            public static class U
            {
                public static decimal M({{DProgram.Signature}})
                {
            {{program.RenderBody("        ")}}
                }
            }
            """;
        var compilation = CSharpCompilation.Create(
            "TvDExec" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source)],
            References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
        using var ms = new MemoryStream();
        if (!compilation.Emit(ms).Success) return null;

        var context = new AssemblyLoadContext("tvd", isCollectible: true);
        try
        {
            ms.Position = 0;
            var m = context.LoadFromStream(ms).GetType("TvExec.U")!.GetMethod("M")!;
            return inputs.Select(i =>
            {
                try { return new DOutcome((decimal)m.Invoke(null, i.Box())!, null); }
                catch (TargetInvocationException ex) { return new DOutcome(null, ex.InnerException?.GetType().Name ?? "?"); }
            }).ToArray();
        }
        finally
        {
            context.Unload();
        }
    }

    public static string BuildVerificationSource(DProgram p, decimal? max, decimal? min, decimal? some, IReadOnlyList<(DInput Input, decimal? Result)> pinned)
    {
        var sb = new StringBuilder();
        sb.AppendLine("using System;");
        sb.AppendLine("using Verifiable.Contracts;");
        sb.AppendLine("namespace TvCheck;");
        sb.AppendLine("[Verifiable]");
        sb.AppendLine("public static class V");
        sb.AppendLine("{");
        void Method(string name, string requires, IEnumerable<(string Claim, string Reason)> claims)
        {
            sb.Append("    public static decimal ").Append(name).Append('(').Append(DProgram.Signature).AppendLine(")");
            sb.AppendLine("    {");
            sb.Append("        Spec.Requires(").Append(requires).AppendLine(", \"ranges\");");
            foreach (var (claim, reason) in claims)
                sb.Append("        Spec.Ensures<decimal>(r => ").Append(claim).Append(", \"").Append(reason).AppendLine("\");");
            sb.Append(p.RenderBody("        "));
            sb.AppendLine("    }");
        }

        var claims = new List<(string, string)> { ("decimal.Round(r, 2) == r", Cents) };
        if (max is { } hi) claims.Add(($"r < {DecimalText.Literal(hi)}", BelowMax));
        if (min is { } lo) claims.Add(($"r > {DecimalText.Literal(lo)}", AboveMin));
        if (some is { } s) claims.Add(($"r != {DecimalText.Literal(s)}", NotARun));
        Method("M0", p.Requires(), claims);
        for (var i = 0; i < pinned.Count; i++)
        {
            var (input, result) = pinned[i];
            var requires = $"{p.A.Pinned("a", input.A)} && {p.B.Pinned("b", input.B)} && n == {input.N}";
            Method($"M{i + 1}", requires, result is { } v
                ? new[] { ($"r == {DecimalText.Literal(v)}", TvOracle.PinnedResult), ($"r != {DecimalText.Literal(v)}", TvOracle.WrongResult) }
                : Array.Empty<(string, string)>());
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>Null when the analyzer and the CLR agree, else a description of each disagreement.</summary>
    public static string? Check(DProgram program, int seed)
    {
        var rng = new Random(seed);
        var aa = TvDecimalGenerators.Samples(program.A, rng, 8);
        var bb = TvDecimalGenerators.Samples(program.B, rng, 8);
        var nn = new[] { program.NLo, program.NHi, (program.NLo + program.NHi) / 2, rng.Next(program.NLo, program.NHi + 1) }.Distinct().ToArray();
        var inputs = aa.SelectMany(a => bb.SelectMany(b => nn.Select(n => new DInput(a, b, n)))).ToList();
        var runs = Execute(program, inputs);
        if (runs is null) return $"The generated formula does not compile: {program}";
        System.Threading.Interlocked.Increment(ref _programs);

        var errors = new List<string>();
        foreach (var (input, run) in inputs.Zip(runs))
        {
            if (run.Exception is not (null or "OverflowException"))
                errors.Add($"Run {input}: unexpected {run.Exception} (the generator should not divide by zero).");
        }

        var returned = inputs.Zip(runs).Where(x => x.Second.Value is not null).Select(x => (Input: x.First, Value: x.Second.Value!.Value)).ToList();
        var overflowed = inputs.Zip(runs).Where(x => x.Second.Exception == "OverflowException").Select(x => x.First).ToList();
        decimal? max = returned.Count > 0 ? returned.Max(x => x.Value) : null;
        decimal? min = returned.Count > 0 ? returned.Min(x => x.Value) : null;
        decimal? some = returned.Count > 0 ? returned[rng.Next(returned.Count)].Value : null;

        // A few pinned inputs: the ends of each range, and runs that overflowed or returned.
        var pinnedInputs = new List<DInput> { inputs[0], inputs[inputs.Count - 1] };
        if (overflowed.Count > 0) pinnedInputs.Add(overflowed[rng.Next(overflowed.Count)]);
        if (returned.Count > 0) pinnedInputs.Add(returned[rng.Next(returned.Count)].Input);
        var pinned = pinnedInputs.Distinct().Select(i => (Input: i, Run: runs[inputs.IndexOf(i)])).ToList();

        var source = BuildVerificationSource(program, max, min, some, pinned.Select(x => (x.Input, x.Run.Value)).ToList());
        var (refutations, problems) = TvOracle.Analyze(source);

        bool Undecided(string method, string reason) =>
            problems.Any(pr => pr.StartsWith("VER103", StringComparison.Ordinal) && pr.Contains($"V.{method}:", StringComparison.Ordinal) && pr.Contains($"\"{reason}\"", StringComparison.Ordinal));
        bool Refuted(string method, string reason) => refutations.Any(r => r.Method == method && r.Kind == "Postcondition" && r.Reason == reason);
        bool OverflowReported(string method) =>
            refutations.Any(r => r.Method == method && r.Kind == "Overflow") ||
            problems.Any(pr => pr.StartsWith("VER103", StringComparison.Ordinal) && pr.Contains($"V.{method}:", StringComparison.Ordinal));
        bool Proved(string method, string reason)
        {
            var proved = !Refuted(method, reason) && !Undecided(method, reason);
            if (Undecided(method, reason)) System.Threading.Interlocked.Increment(ref _undecided);
            return proved;
        }

        foreach (var problem in problems.Where(pr => !pr.StartsWith("VER103", StringComparison.Ordinal)))
            errors.Add($"Not a verdict: {problem}");

        // The range method: a proved claim must hold on every run; a claim some run breaks must not be proved.
        if (overflowed.Count > 0 && !OverflowReported("M0"))
            errors.Add($"M0: the CLR threw OverflowException on {overflowed[0]}, but the analyzer reported no Overflow.");
        void Claim(string reason, Func<decimal, bool> holds)
        {
            var broken = returned.FirstOrDefault(x => !holds(x.Value));
            if (!Proved("M0", reason)) return;
            System.Threading.Interlocked.Increment(ref _proved);
            if (broken.Input is not null) errors.Add($"M0: the analyzer proved '{reason}', but the run {broken.Input} returned {broken.Value}.");
        }

        Claim(Cents, v => decimal.Round(v, 2) == v);
        if (max is { } hi) Claim(BelowMax, v => v < hi);
        if (min is { } lo) Claim(AboveMin, v => v > lo);
        if (some is { } s) Claim(NotARun, v => v != s);

        for (var i = 0; i < pinned.Count; i++)
        {
            var (input, run) = pinned[i];
            var name = $"M{i + 1}";
            if (run.Value is null)
            {
                if (!OverflowReported(name)) errors.Add($"{name} ({input}): the CLR threw OverflowException, but the analyzer reported no Overflow.");
                continue;
            }
            System.Threading.Interlocked.Increment(ref _pinned);
            if (Proved(name, TvOracle.WrongResult))
                errors.Add($"{name} ({input}): the analyzer proved the result is not {run.Value}, which the CLR returned.");
            if (Proved(name, TvOracle.PinnedResult)) System.Threading.Interlocked.Increment(ref _pinnedProved);
            if (refutations.Any(r => r.Method == name && r.Kind == "Overflow"))
                errors.Add($"{name} ({input}): the analyzer refuted an Overflow obligation, but the CLR returned {run.Value}.");
        }

        return errors.Count == 0 ? null : string.Join(Environment.NewLine, errors) + Environment.NewLine + "Program: " + program + Environment.NewLine + "Verification source:" + Environment.NewLine + source;
    }
}

internal static class TvDecimalProperty
{
    public static Property Agrees() => Agrees(TvDecimalGenerators.Program());

    /// <summary>The same check over the formulas built around a negation (see <see cref="TvDecimalGenerators.SignedProgram"/>).</summary>
    public static Property AgreesWithNegation() => Agrees(TvDecimalGenerators.SignedProgram());

    private static Property Agrees(IGen<DProgram> programs)
    {
        var one = from program in programs from seed in Gen.Int32() select (program, seed);
        return TvProperty.Scale == 1
            ? one.ForAll(Check)
            : one.ListOf().WithCount(TvProperty.Scale).ForAll(cases =>
            {
                foreach (var c in cases) Check(c);
            });
    }

    private static void Check((DProgram program, int seed) c)
    {
        var disagreement = TvDecimalOracle.Check(c.program, c.seed);
        if (disagreement is not null) throw new TranslationDisagreement(disagreement);
    }

    private sealed class TranslationDisagreement(string message) : Exception(message);
}
