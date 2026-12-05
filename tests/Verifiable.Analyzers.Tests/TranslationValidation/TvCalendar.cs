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
/// A generated calendar method <c>static long M(int a, int b, int c, int d)</c> (#200): it builds <c>DateOnly</c>, <c>DateTime</c>,
/// <c>TimeOnly</c>, <c>TimeSpan</c> and <c>DateTimeOffset</c> values from the four integers (constructors, <c>AddMonths</c>,
/// <c>AddYears</c>, <c>ToOffset</c>, <c>FromUnixTimeSeconds</c>, the .NET 9 multi-part <c>TimeSpan.From*</c>, ...) and returns one
/// number read from them (<c>Year</c>, <c>DayOfYear</c>, <c>Hour</c>, <c>Ticks</c>, <c>IsLeapYear</c>, <c>IsBetween</c>, ...).
/// </summary>
public sealed record CProgram(string Result)
{
    public string Signature(string name) => $"public static long {name}(int a, int b, int c, int d)";

    public override string ToString() => $"{Signature("M")} => {Result};";
}

/// <summary>One set of arguments.</summary>
public sealed record CInput(int A, int B, int C, int D)
{
    public object[] Box() => [A, B, C, D];

    public string RenderPin() => $"a == {Lit(A)} && b == {Lit(B)} && c == {Lit(C)} && d == {Lit(D)}";

    private static string Lit(int v) => v == int.MinValue ? "int.MinValue" : v.ToString(CultureInfo.InvariantCulture);

    public override string ToString() => $"a={A}, b={B}, c={C}, d={D}";
}

/// <summary>GalaxyCheck generators of calendar programs and of arguments near the calendar's edges.</summary>
internal static class TvCalendarGenerators
{
    private static readonly int[] Edges =
    [
        0, 1, -1, 2, 3, 4, 12, 13, 23, 24, 28, 29, 30, 31, 59, 60, 100, 365, 366, 400, 999, 1000,
        1900, 2000, 2020, 2021, 2024, 9998, 9999, 10000, 120000, -120000, 10001, int.MaxValue, int.MinValue,
    ];

    private static readonly string[] Vars = ["a", "b", "c", "d"];

    public static IGen<IReadOnlyList<CInput>> Inputs(int count) =>
        (from a in Value() from b in Value() from c in Value() from d in Value() select new CInput(a, b, c, d))
        .ListOf().WithCount(count).Select(l => (IReadOnlyList<CInput>)l.ToList());

    private static IGen<int> Value() =>
        Gen.Choose((Gen.Element(Edges), 4), (Gen.Int32().Between(1, 28), 4), (Gen.Int32().Between(-40, 40), 1), (Gen.Int32().Between(1, 9999), 2));

    /// <summary>An int: a variable (often reduced into a calendar-sized range), or an edge constant.</summary>
    private static IGen<string> Int() =>
        Gen.Choose(
            (Gen.Element(Vars), 4),
            (from v in Gen.Element(Vars) from m in Gen.Element(new[] { 13, 25, 32, 61, 1000, 10001 }) select $"({v} % {m})", 2),
            (from v in Gen.Element(Vars) from m in Gen.Element(new[] { 12, 24, 28, 60, 9999 }) select $"({v} % {m} + 1)", 2),
            (Gen.Element(new[] { "0", "1", "2", "12", "13", "28", "29", "30", "31", "59", "60", "1900", "2000", "2021", "9999", "-1" }), 2));

    /// <summary>A small int (|n| below 10000): the TimeOnly.AddHours/AddMinutes counts the model knows exactly.</summary>
    private static IGen<string> SmallInt() => Gen.Element(Vars).Select(v => $"({v} % 10000)");

    private static IGen<string> Offset() =>
        Gen.Choose(
            (Int().Select(i => $"TimeSpan.FromMinutes({i})"), 3),
            (Gen.Element(new[] { "TimeSpan.Zero", "TimeSpan.FromHours(14)", "TimeSpan.FromHours(-14)", "TimeSpan.FromHours(5)", "TimeSpan.FromSeconds(30)" }), 2));

    public static IGen<string> DateOnly(int depth) =>
        depth <= 0
            ? Gen.Choose(
                (from y in Int() from m in Int() from d in Int() select $"new DateOnly({y}, {m}, {d})", 4),
                (Gen.Element(new[] { "DateOnly.MinValue", "DateOnly.MaxValue", "new DateOnly(2000, 2, 29)", "new DateOnly(1900, 2, 28)", "new DateOnly(2021, 1, 31)" }), 2))
            : Gen.Choose(
                (DateOnly(0), 3),
                (from x in DateOnly(depth - 1) from op in Gen.Element(new[] { "AddMonths", "AddYears", "AddDays" }) from k in Int() select $"{x}.{op}({k})", 4),
                (DateTime(depth - 1).Select(t => $"DateOnly.FromDateTime({t})"), 1));

    public static IGen<string> TimeOnly(int depth) =>
        depth <= 0
            ? Gen.Choose(
                (from h in Int() from m in Int() select $"new TimeOnly({h}, {m})", 3),
                (from h in Int() from m in Int() from s in Int() from ms in Int() from us in Int() select $"new TimeOnly({h}, {m}, {s}, {ms}, {us})", 1),
                (Gen.Element(new[] { "TimeOnly.MinValue", "TimeOnly.MaxValue", "new TimeOnly(23, 0)" }), 1))
            : Gen.Choose(
                (TimeOnly(0), 3),
                (from t in TimeOnly(depth - 1) from op in Gen.Element(new[] { "AddHours", "AddMinutes" }) from k in SmallInt() select $"{t}.{op}({k})", 3),
                (from t in TimeOnly(depth - 1) from s in TimeSpan(depth - 1) select $"{t}.Add({s})", 2),
                (TimeSpan(depth - 1).Select(s => $"TimeOnly.FromTimeSpan({s})"), 1),
                (DateTime(depth - 1).Select(x => $"TimeOnly.FromDateTime({x})"), 1));

    public static IGen<string> TimeSpan(int depth) =>
        depth <= 0
            ? Gen.Choose(
                (from u in Gen.Element(new[] { "FromHours", "FromMinutes", "FromDays", "FromMicroseconds" }) from i in Int() select $"TimeSpan.{u}({i})", 3),
                (from i in Int() from j in Int() select $"TimeSpan.FromDays({i}, {j})", 1),
                (from i in Int() from j in Int() from k in Int() select $"TimeSpan.FromSeconds({i}, {j}, {k})", 1),
                (from i in Int() from j in Int() select $"TimeSpan.FromMilliseconds({i}, {j})", 1))
            : Gen.Choose(
                (TimeSpan(0), 3),
                (from x in TimeOnly(depth - 1) from y in TimeOnly(depth - 1) select $"({x} - {y})", 2),
                (TimeOnly(depth - 1).Select(x => $"{x}.ToTimeSpan()"), 1));

    public static IGen<string> DateTime(int depth) =>
        depth <= 0
            ? Gen.Choose(
                (from y in Int() from m in Int() from d in Int() select $"new DateTime({y}, {m}, {d})", 2),
                (from y in Int() from m in Int() from d in Int() from h in Int() from mi in Int() from s in Int() select $"new DateTime({y}, {m}, {d}, {h}, {mi}, {s})", 2),
                (Gen.Element(new[] { "DateTime.MinValue", "DateTime.MaxValue", "new DateTime(2000, 2, 29, 23, 59, 59)" }), 1))
            : Gen.Choose(
                (DateTime(0), 3),
                (from x in DateTime(depth - 1) from op in Gen.Element(new[] { "AddMonths", "AddYears", "AddHours", "AddDays" }) from k in Int() select $"{x}.{op}({k})", 3),
                (from x in DateOnly(depth - 1) from t in TimeOnly(depth - 1) select $"{x}.ToDateTime({t})", 2),
                (from o in Offset(depth - 1) from p in Gen.Element(new[] { "UtcDateTime", "DateTime" }) select $"{o}.{p}", 2));

    public static IGen<string> Offset(int depth) =>
        depth <= 0
            ? Gen.Choose(
                (from y in Int() from m in Int() from d in Int() from h in Int() from o in Offset() select $"new DateTimeOffset({y}, {m}, {d}, {h}, 0, 0, {o})", 3),
                (from s in Gen.Element(Vars) select $"DateTimeOffset.FromUnixTimeSeconds({s} * 1000L)", 2),
                (from s in Gen.Element(Vars) select $"DateTimeOffset.FromUnixTimeMilliseconds({s} * 10000000L)", 1),
                (Gen.Element(new[] { "DateTimeOffset.MinValue", "DateTimeOffset.MaxValue", "DateTimeOffset.UnixEpoch" }), 1))
            : Gen.Choose(
                (Offset(0), 3),
                (from x in Offset(depth - 1) from o in Offset() select $"{x}.ToOffset({o})", 3),
                (from x in Offset(depth - 1) from op in Gen.Element(new[] { "AddMonths", "AddYears" }) from k in Int() select $"{x}.{op}({k})", 2),
                (from x in DateTime(depth - 1) from o in Offset() select $"new DateTimeOffset({x}.Ticks, {o})", 2));

    /// <summary>A long read from a calendar value.</summary>
    public static IGen<CProgram> Program() =>
        from depth in Gen.Int32().Between(0, 2)
        from result in Gen.Choose(
            (from x in DateOnly(depth) from p in Gen.Element(new[] { "DayNumber", "Year", "Month", "Day", "DayOfYear" }) select $"{x}.{p}", 4),
            (from x in DateTime(depth) from p in Gen.Element(new[] { "Ticks", "Year", "Month", "Day", "DayOfYear", "Hour", "Minute", "Second", "Millisecond", "Microsecond", "Nanosecond" }) select $"{x}.{p}", 4),
            (from x in TimeOnly(depth) from p in Gen.Element(new[] { "Ticks", "Hour", "Minute", "Second", "Millisecond", "Microsecond", "Nanosecond" }) select $"{x}.{p}", 3),
            (from x in TimeSpan(depth) from p in Gen.Element(new[] { "Ticks", "Microseconds", "Nanoseconds", "Days", "Hours" }) select $"{x}.{p}", 2),
            (from x in Offset(depth) from p in Gen.Element(new[] { "UtcTicks", "Ticks", "Year", "Month", "Day", "Hour", "Minute", "Offset.Ticks", "ToUnixTimeSeconds()" }) select $"{x}.{p}", 3),
            (from y in Int() select $"(DateTime.IsLeapYear({y}) ? 1 : 0)", 1),
            (from y in Int() from m in Int() select $"DateTime.DaysInMonth({y}, {m})", 1),
            (from t in TimeOnly(depth) from s in TimeOnly(0) from e in TimeOnly(0) select $"({t}.IsBetween({s}, {e}) ? 1 : 0)", 1),
            (from x in DateOnly(depth) from y in DateOnly(depth) select $"{x}.CompareTo({y})", 1),
            (from x in TimeOnly(depth) from y in TimeOnly(depth) select $"{x}.CompareTo({y})", 1))
        select new CProgram($"(long)({result})");
}

/// <summary>What one run of a generated method did.</summary>
public sealed record COutcome(long? Value, string? Exception)
{
    public bool Returned => Exception is null;

    public override string ToString() => Returned ? $"returned {Value}" : $"threw {Exception}";
}

/// <summary>
/// The differential oracle for calendar programs: the analyzer must prove the value the CLR returned and refute any other,
/// and refute a Precondition or Overflow obligation exactly where the CLR threw (ArgumentOutOfRangeException, ArgumentException
/// or OverflowException). An argument the model refuses (VER101) is a failure too: the generator only uses supported shapes.
/// </summary>
internal static class TvCalendarOracle
{
    private static int _programs, _compileFailed, _returned, _threw;

    static TvCalendarOracle()
    {
        var path = Environment.GetEnvironmentVariable("VERIFIABLE_TV_STATS");
        if (!string.IsNullOrEmpty(path))
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
                File.AppendAllText(path, $"calendar: programs={_programs} compileFailed={_compileFailed} returned={_returned} threw={_threw}{Environment.NewLine}");
        }
    }

    private static readonly Lazy<ImmutableArray<MetadataReference>> References = new(() =>
    {
        var tpa = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        return tpa.Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p) is "System.Runtime.dll" or "System.Private.CoreLib.dll" or "netstandard.dll")
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToImmutableArray();
    });

    public static COutcome[]? Execute(CProgram program, IReadOnlyList<CInput> inputs)
    {
        var source = $$"""
            using System;
            namespace TvExec;
            public static class U
            {
                {{program.Signature("M")}} => {{program.Result}};
            }
            """;
        var compilation = CSharpCompilation.Create(
            "TvCExec" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source)],
            References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
        using var ms = new MemoryStream();
        if (!compilation.Emit(ms).Success)
        {
            return null;
        }

        var context = new AssemblyLoadContext("tvc", isCollectible: true);
        try
        {
            ms.Position = 0;
            var m = context.LoadFromStream(ms).GetType("TvExec.U")!.GetMethod("M")!;
            return inputs.Select(i => Run(m, i)).ToArray();
        }
        finally
        {
            context.Unload();
        }
    }

    private static COutcome Run(MethodInfo m, CInput input)
    {
        try
        {
            return new COutcome((long)m.Invoke(null, input.Box())!, null);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException or OverflowException)
        {
            return new COutcome(null, ex.InnerException!.GetType().Name);
        }
    }

    private static string Lit(long v) => v == long.MinValue ? "long.MinValue" : v.ToString(CultureInfo.InvariantCulture) + "L";

    public static string BuildVerificationSource(CProgram program, IReadOnlyList<CInput> inputs, IReadOnlyList<COutcome> outcomes)
    {
        var sb = new StringBuilder();
        sb.AppendLine("using System;");
        sb.AppendLine("using Verifiable.Contracts;");
        sb.AppendLine("namespace TvCheck;");
        sb.AppendLine("[Verifiable]");
        sb.AppendLine("public static class V");
        sb.AppendLine("{");
        for (var i = 0; i < inputs.Count; i++)
        {
            sb.Append("    ").AppendLine(program.Signature($"M{i}"));
            sb.AppendLine("    {");
            sb.Append("        Spec.Requires(").Append(inputs[i].RenderPin()).AppendLine(", \"pinned inputs\");");
            if (outcomes[i].Returned)
            {
                var lit = Lit(outcomes[i].Value!.Value);
                sb.Append("        Spec.Ensures<long>(r => r == ").Append(lit).Append(", \"").Append(TvOracle.PinnedResult).AppendLine("\");");
                sb.Append("        Spec.Ensures<long>(r => r != ").Append(lit).Append(", \"").Append(TvOracle.WrongResult).AppendLine("\");");
            }

            sb.Append("        return ").Append(program.Result).AppendLine(";");
            sb.AppendLine("    }");
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>Null when the analyzer and the CLR agree, else a description of each disagreement.</summary>
    public static string? Check(CProgram program, IReadOnlyList<CInput> inputs)
    {
        System.Threading.Interlocked.Increment(ref _programs);
        var outcomes = Execute(program, inputs);
        if (outcomes is null)
        {
            System.Threading.Interlocked.Increment(ref _compileFailed);
            return null; // the generator made something that does not compile (an ambiguous overload): nothing to compare
        }

        System.Threading.Interlocked.Add(ref _returned, outcomes.Count(o => o.Returned));
        System.Threading.Interlocked.Add(ref _threw, outcomes.Count(o => !o.Returned));

        var source = BuildVerificationSource(program, inputs, outcomes);
        var (refutations, problems) = TvOracle.Analyze(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        // VER105 (the premises contradict) after a call that always throws is expected: a read of the impossible result, such as
        // the ticks of new DateTime(120000, 1, 1), assumes a range that value is not in. The obligation that throws is checked
        // before, against the premises up to it, and must still be refuted. Where the CLR returned, it is a wrong verdict.
        foreach (var problem in problems.ToList())
        {
            var m = System.Text.RegularExpressions.Regex.Match(problem, @"^VER105: Premises of V\.M(?<i>\d+) ");
            if (m.Success && !outcomes[int.Parse(m.Groups["i"].Value, CultureInfo.InvariantCulture)].Returned)
            {
                problems.Remove(problem);
            }
        }

        var errors = new List<string>(problems);
        for (var i = 0; i < inputs.Count; i++)
        {
            var mine = refutations.Where(r => r.Method == $"M{i}").ToList();
            var outcome = outcomes[i];
            var where = $"M{i} ({inputs[i]}; CLR {outcome})";
            var obligations = mine.Where(r => r.Kind is "Precondition" or "Overflow").ToList();
            if (outcome.Returned)
            {
                if (mine.Any(r => r.Kind == "Postcondition" && r.Reason == TvOracle.PinnedResult))
                    errors.Add($"{where}: the analyzer refuted the result the CLR returned.");
                if (!mine.Any(r => r.Kind == "Postcondition" && r.Reason == TvOracle.WrongResult))
                    errors.Add($"{where}: the analyzer did not refute any other result, but the CLR returned it.");
                foreach (var o in obligations)
                    errors.Add($"{where}: the analyzer refuted a {o.Kind} obligation ({o.Reason ?? o.Contract}), but the CLR did not throw.");
            }
            else if (obligations.Count == 0)
            {
                errors.Add($"{where}: the CLR threw, but the analyzer refuted no Precondition or Overflow obligation.");
            }

            foreach (var other in mine.Where(r => r.Kind is not ("Postcondition" or "Precondition" or "Overflow")))
                errors.Add($"{where}: unexpected refuted {other.Kind} obligation.");
        }

        return errors.Count == 0
            ? null
            : string.Join(Environment.NewLine, errors) + Environment.NewLine + "Verification source:" + Environment.NewLine + source;
    }
}

internal static class TvCalendarProperty
{
    public static Property Agrees(int inputsPerProgram = 3)
    {
        var one =
            from program in TvCalendarGenerators.Program()
            from inputs in TvCalendarGenerators.Inputs(inputsPerProgram)
            select (program, inputs);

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

    private static void Check((CProgram program, IReadOnlyList<CInput> inputs) c)
    {
        var disagreement = TvCalendarOracle.Check(c.program, c.inputs);
        if (disagreement is not null)
        {
            throw new TranslationDisagreement(disagreement);
        }
    }

    private sealed class TranslationDisagreement(string message) : Exception(message);
}
