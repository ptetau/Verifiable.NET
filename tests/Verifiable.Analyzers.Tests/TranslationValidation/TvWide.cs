using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.RegularExpressions;
using GalaxyCheck;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers.Tests.TranslationValidation;

/// <summary>
/// A generated method <c>static T M(T x, T y, bool b)</c> where <c>T</c> is <c>Int128</c> or <c>UInt128</c> (#194): some
/// statements, then a return. Expressions are C# text.
/// </summary>
public sealed record WProgram(string T, TvArith Arithmetic, ImmutableArray<string> Body, string Result, Platform Platform = Platform.AnyCpu)
{
    public string Signature(string name) => $"public static {T} {name}({T} x, {T} y, bool b)";

    /// <summary>
    /// The body. A program built for x64 or x86 may convert through <c>nint</c> and <c>nuint</c>; with <paramref name="asClr"/>
    /// these are written as the types of that width (<c>long</c>/<c>ulong</c>, <c>int</c>/<c>uint</c>), which is what the IL of
    /// the conversions does in such a process, so the 64-bit test runtime gives the answer of both platforms.
    /// </summary>
    public string RenderBody(string indent, bool asClr = false)
    {
        var sb = new StringBuilder();
        foreach (var s in Body)
        {
            sb.Append(indent).AppendLine(Clr(s, asClr));
        }

        sb.Append(indent).Append("return ").Append(Clr(Result, asClr)).AppendLine(";");
        return sb.ToString();
    }

    private string Clr(string code, bool asClr) =>
        !asClr || Platform == Platform.AnyCpu
            ? code
            : code.Replace("(nint)", Platform == Platform.X86 ? "(int)" : "(long)", StringComparison.Ordinal)
                .Replace("(nuint)", Platform == Platform.X86 ? "(uint)" : "(ulong)", StringComparison.Ordinal);

    public override string ToString() =>
        $"{(Platform == Platform.AnyCpu ? "" : $"({Platform}) ")}{(Arithmetic == TvArith.Default ? "" : $"[{Arithmetic}Arithmetic] ")}{Signature("M")} {{ {RenderBody("").Replace(Environment.NewLine, " ").Trim()} }}";
}

/// <summary>One set of argument values (as <c>UInt128</c> bits; an <c>Int128</c> program reads them as signed).</summary>
public sealed record WInput(UInt128 X, UInt128 Y, bool B)
{
    public object[] Box(WProgram p) =>
        p.T == "Int128" ? [unchecked((Int128)X), unchecked((Int128)Y), B] : [X, Y, B];

    public string RenderPin(WProgram p) => $"x == {WideText.Literal(X, p.T)} && y == {WideText.Literal(Y, p.T)} && {(B ? "b" : "!b")}";

    public string Describe(WProgram p) =>
        p.T == "Int128" ? $"x={unchecked((Int128)X)}, y={unchecked((Int128)Y)}, b={B}" : $"x={X}, y={Y}, b={B}";
}

internal static class WideText
{
    /// <summary>
    /// A value of <paramref name="t"/> as C# source: C# has no 128-bit literals, so a value past <c>ulong</c> is written as
    /// <c>hi * 2^64 + lo</c> (2^64 itself as <c>4294967296 * 4294967296</c>), which never overflows.
    /// </summary>
    public static string Literal(UInt128 bits, string t)
    {
        if (t == "Int128")
        {
            var v = unchecked((Int128)bits);
            if (v == Int128.MinValue) return "Int128.MinValue";
            if (v < 0) return $"(-{Magnitude((UInt128)(-v), t)})";
            return Magnitude((UInt128)v, t);
        }

        return Magnitude(bits, t);
    }

    private static string Magnitude(UInt128 v, string t)
    {
        if (v <= ulong.MaxValue) return $"(({t}){((ulong)v).ToString(CultureInfo.InvariantCulture)}UL)";
        var hi = (ulong)(v >> 64);
        var lo = (ulong)v;
        return $"(({t}){hi.ToString(CultureInfo.InvariantCulture)}UL * 4294967296 * 4294967296 + {lo.ToString(CultureInfo.InvariantCulture)}UL)";
    }
}

/// <summary>GalaxyCheck generators of small <c>Int128</c> and <c>UInt128</c> methods.</summary>
internal static class TvWideGenerators
{
    private static readonly string[] Arith = ["+", "-", "*", "/", "%", "&", "|"];
    private static readonly string[] Cmp = ["<", "<=", ">", ">=", "==", "!="];

    private static readonly UInt128[] Edges =
    [
        0, 1, 2, 3, 7, 10, 255, 256, ulong.MaxValue, (UInt128)ulong.MaxValue + 1, (UInt128)long.MaxValue, (UInt128)long.MaxValue + 1,
        (UInt128)1 << 88, ((UInt128)1 << 88) + 12345, (UInt128)1 << 104, ((UInt128)1 << 127) - 1, (UInt128)1 << 127, ((UInt128)1 << 127) + 1,
        UInt128.MaxValue, UInt128.MaxValue - 1, unchecked((UInt128)(Int128)(-2)), unchecked((UInt128)(Int128)(-7)), unchecked((UInt128)(Int128)long.MinValue),
        (UInt128)decimal.MaxValue, (UInt128)decimal.MaxValue + 1, 9007199254740993, 1152921573326323713,
    ];

    /// <summary>The edges of both types, as bits: the values where arithmetic wraps.</summary>
    private static readonly UInt128[] Tops = [UInt128.MaxValue, (UInt128)1 << 127, ((UInt128)1 << 127) - 1, ((UInt128)1 << 127) + 1, UInt128.MaxValue - 1];

    private static IGen<UInt128> Value() =>
        Gen.Choose(
            (Gen.Element(Edges), 6),
            (Gen.Element(Tops), 3),
            (Gen.Int32().Between(-8, 8).Select(v => unchecked((UInt128)(Int128)v)), 3),
            (from hi in Gen.UInt64() from lo in Gen.UInt64() select ((UInt128)hi << 64) | lo, 1));

    public static IGen<IReadOnlyList<WInput>> Inputs(int count) =>
        (from x in Value() from y in Value() from b in Gen.Boolean() select new WInput(x, y, b))
        .ListOf().WithCount(count).Select(l => (IReadOnlyList<WInput>)l.ToList());

    public static IGen<WProgram> Program(string t, TvArith arithmetic, Platform platform = Platform.AnyCpu)
    {
        // A program built for x64 or x86 also converts through nint and nuint.
        var native = platform != Platform.AnyCpu;
        return from count in Gen.Int32().Between(0, 2)
               from body in Body(t, count, ["x", "y"], native)
               from result in Expr(t, VarsOf(body), native)
               select new WProgram(t, arithmetic, body, result, platform);
    }

    private static string[] VarsOf(ImmutableArray<string> body) =>
        new[] { "x", "y" }.Concat(Enumerable.Range(0, body.Count(s => !s.StartsWith("if", StringComparison.Ordinal))).Select(n => $"v{n}")).ToArray();

    private static IGen<ImmutableArray<string>> Body(string t, int remaining, string[] vars, bool native)
    {
        if (remaining == 0)
        {
            return Gen.Constant(ImmutableArray<string>.Empty);
        }

        var name = $"v{vars.Length - 2}";
        var decl =
            from init in Expr(t, vars, native)
            from step in Gen.Choose(
                (Gen.Constant(""), 4),
                (Gen.Element(new[] { $" {name}++;", $" {name}--;" }), 1),
                (from op in Gen.Element(new[] { "+", "-", "*" }) from e in Expr(t, vars, native) select $" {name} {op}= {e};", 1))
            from rest in Body(t, remaining - 1, [.. vars, name], native)
            select rest.Insert(0, $"{t} {name} = {init};{step}");
        var ifReturn =
            from c in BoolExpr(t, Expr(t, vars, native))
            from v in Expr(t, vars, native)
            from rest in Body(t, remaining - 1, vars, native)
            select rest.Insert(0, $"if ({c}) {{ return {v}; }}");
        return Gen.Choose((decl, 3), (ifReturn, 1));
    }

    private static string[] Literals(string t)
    {
        var common = new[] { $"(({t})0)", $"(({t})1)", $"(({t})2)", $"(({t})3)", $"(({t})7)", $"(({t})10)", $"{t}.MaxValue", $"{t}.MinValue", $"{t}.One", $"{t}.Zero", $"(({t})ulong.MaxValue)", $"(({t})long.MaxValue)", $"(({t})4294967296 * 4294967296)" };
        return t == "Int128" ? [.. common, "((Int128)(-1))", "((Int128)(-7))", "Int128.NegativeOne", "((Int128)long.MinValue)"] : [.. common, "unchecked((UInt128)(-1))", "unchecked((UInt128)(-7))"];
    }

    /// <summary>A value whose (double) is exact on every runtime: below 2^88 in size, or 2^104 or more.</summary>
    private static IGen<string> DoubleSource(string t, IGen<string> e) =>
        Gen.Choose(
            (e.Select(v => $"(({v}) / (({t})1099511627776))"), 2),
            (e.Select(v => $"((({v}) & {t}.MaxValue) | (({t})4294967296 * 4294967296 * 4294967296 * 256))"), 1),
            (e.Select(v => $"(({v}) % (({t})4294967296 * 4294967296 * 8388608))"), 1));

    private static IGen<string> Expr(string t, string[] vars, bool native)
    {
        var other = t == "Int128" ? "UInt128" : "Int128";
        var leaf = Gen.Choose((Gen.Element(vars), 6), (Gen.Element(Literals(t)), 4));
        return Gen.Recursive(
            leaf,
            smaller => Gen.Choose(
                // A variable with another value near the edges: where + - * wrap or overflow.
                (from op in Gen.Element(new[] { "+", "-", "*" })
                 from l in Gen.Element(vars)
                 from r in Gen.Choose((Gen.Element(vars), 2), (Gen.Element(new[] { $"{t}.MaxValue", $"{t}.MinValue", $"(({t})2)", $"(({t})ulong.MaxValue)" }), 1))
                 select $"({l} {op} {r})", 5),
                (from op in Gen.Element(Arith)
                 from l in smaller
                 from r in smaller
                 select $"({l} {op} {r})", 8),
                (from wrap in Gen.Element(new[] { "checked", "unchecked" })
                 from op in Gen.Element(Arith)
                 from l in smaller
                 from r in smaller
                 select $"{wrap}({l} {op} {r})", 3),
                (from wrap in Gen.Element(new[] { "", "checked", "unchecked" })
                 from e in smaller
                 select $"{wrap}(-{e})", 2),
                (smaller.Select(e => $"(+{e})"), 1),
                (from c in BoolExpr(t, smaller)
                 from a in smaller
                 from e in smaller
                 select $"({c} ? {a} : {e})", 2),
                (from narrow in Gen.Element(native ? new[] { "nint", "nuint", "nint", "nuint", "long", "int", other } : new[] { "long", "int", "ulong", "uint", "short", "byte", "char", other })
                 from wrap in Gen.Element(new[] { "checked", "unchecked" })
                 from e in smaller
                 select $"{wrap}(({t})({narrow})({e}))", 3),
                (from to in Gen.Element(new[] { "double", "float" })
                 from wrap in Gen.Element(new[] { "checked", "unchecked" })
                 from s in DoubleSource(t, smaller)
                 select $"{wrap}(({t})({to})({s}))", 2),
                (from e in smaller select $"(({t})(decimal)(({e}) / (({t})1099511627776)))", 1),
                (from e in smaller select $"(({t})(decimal)({e}))", 1)),
            maxDepth: 2);
    }

    private static IGen<string> BoolExpr(string t, IGen<string> operand) =>
        Gen.Choose(
            (from op in Gen.Element(Cmp) from l in operand from r in operand select $"({l} {op} {r})", 5),
            (from l in operand from r in operand select $"({l}).Equals({r})", 1),
            (Gen.Constant("b"), 1));
}

/// <summary>What one run of a generated method did.</summary>
public sealed record WOutcome(UInt128? Bits, string? Exception)
{
    public bool Returned => Exception is null;
}

/// <summary>
/// The differential oracle for <c>Int128</c> and <c>UInt128</c> programs, with the rules of <see cref="TvOracle.Check"/>: the
/// analyzer must prove the CLR's result and refute any other, refute DivisionByZero exactly where the CLR divided by zero, and
/// refute Overflow exactly where the run its mode goes by (the <c>checked</c> one, except under <c>[UncheckedArithmetic]</c>)
/// threw OverflowException. A (double) or (float) conversion is only generated on values whose double is the same on every
/// runtime (see <see cref="TvWideGenerators"/>).
/// </summary>
internal static class TvWideOracle
{
    private static int _programs, _cases, _undecided, _compileFailed, _compared;

    static TvWideOracle()
    {
        var path = Environment.GetEnvironmentVariable("VERIFIABLE_TV_STATS");
        if (!string.IsNullOrEmpty(path))
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
                File.AppendAllText(path, $"wide: programs={_programs} cases={_cases} compared={_compared} undecided(VER103)={_undecided} compileFailed={_compileFailed}{Environment.NewLine}");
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

    private static int _realNintPrograms;

    /// <summary>How many generated programs with nint conversions ran unrewritten with real nint in this process (always 0 in a 64-bit one).</summary>
    internal static int RealNintPrograms => System.Threading.Volatile.Read(ref _realNintPrograms);

    /// <summary>#244: a 32-bit process runs an x86 program as written, with real nint; x64 programs (and every program in a 64-bit process) keep the rewrite.</summary>
    internal static bool RunsRealNint(WProgram program) => !Environment.Is64BitProcess && program.Platform == Platform.X86;

    public static (WOutcome Unchecked, WOutcome Checked)[]? Execute(WProgram program, IReadOnlyList<WInput> inputs)
    {
        var real = RunsRealNint(program);
        var source = $$"""
            using System;
            namespace TvExec;
            public static class U
            {
                {{program.Signature("M")}}
                {
            {{program.RenderBody("        ", asClr: !real)}}
                }
            }
            public static class C
            {
                {{program.Signature("M")}}
                {
                    checked
                    {
            {{program.RenderBody("            ", asClr: !real)}}
                    }
                }
            }
            """;
        var compilation = CSharpCompilation.Create(
            "TvWExec" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source)],
            References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, platform: real ? Platform.X86 : Platform.AnyCpu));
        using var ms = new MemoryStream();
        if (!compilation.Emit(ms).Success)
        {
            return null;
        }

        var context = new AssemblyLoadContext("tvw", isCollectible: true);
        try
        {
            ms.Position = 0;
            var asm = context.LoadFromStream(ms);
            var u = asm.GetType("TvExec.U")!.GetMethod("M")!;
            var c = asm.GetType("TvExec.C")!.GetMethod("M")!;
            var outcomes = inputs.Select(i => (Run(u, program, i), Run(c, program, i))).ToArray();
            if (real && Regex.IsMatch(program.ToString(), @"\(nu?int\)"))
            {
                System.Threading.Interlocked.Increment(ref _realNintPrograms);
            }

            return outcomes;
        }
        finally
        {
            context.Unload();
        }
    }

    private static WOutcome Run(MethodInfo m, WProgram p, WInput input)
    {
        try
        {
            return m.Invoke(null, input.Box(p)) switch
            {
                Int128 i => new WOutcome(unchecked((UInt128)i), null),
                UInt128 u => new WOutcome(u, null),
                var other => throw new InvalidOperationException($"unexpected result {other}"),
            };
        }
        catch (TargetInvocationException ex) when (ex.InnerException is DivideByZeroException)
        {
            return new WOutcome(null, "DivideByZeroException");
        }
        catch (TargetInvocationException ex) when (ex.InnerException is OverflowException)
        {
            return new WOutcome(null, "OverflowException");
        }
    }

    private sealed record Case(WInput Input, WOutcome Unchecked, WOutcome Checked);

    /// <summary>In the default mode an overflowed value stays exact in the model while the CLR wrapped it (as for int).</summary>
    private static bool Diverge(WProgram p, Case c) => p.Arithmetic == TvArith.Default && c.Checked.Exception == "OverflowException";

    private static bool CompareValue(WProgram p, Case c) => c.Unchecked.Returned && !Diverge(p, c);

    private static string BuildVerificationSource(WProgram program, IReadOnlyList<Case> cases)
    {
        var sb = new StringBuilder();
        sb.AppendLine("using System;");
        sb.AppendLine("using Verifiable.Contracts;");
        sb.AppendLine("namespace TvCheck;");
        sb.AppendLine("[Verifiable]");
        if (program.Arithmetic == TvArith.Checked) sb.AppendLine("[CheckedArithmetic]");
        else if (program.Arithmetic == TvArith.Unchecked) sb.AppendLine("[UncheckedArithmetic]");
        sb.AppendLine("public static class V");
        sb.AppendLine("{");
        for (var i = 0; i < cases.Count; i++)
        {
            var c = cases[i];
            sb.Append("    ").AppendLine(program.Signature($"M{i}"));
            sb.AppendLine("    {");
            sb.Append("        Spec.Requires(").Append(c.Input.RenderPin(program)).AppendLine(", \"pinned inputs\");");
            if (CompareValue(program, c))
            {
                var lit = WideText.Literal(c.Unchecked.Bits!.Value, program.T);
                sb.Append("        Spec.Ensures<").Append(program.T).Append(">(r => r == ").Append(lit).Append(", \"").Append(TvOracle.PinnedResult).AppendLine("\");");
                sb.Append("        Spec.Ensures<").Append(program.T).Append(">(r => r != ").Append(lit).Append(", \"").Append(TvOracle.WrongResult).AppendLine("\");");
            }

            sb.Append(program.RenderBody("        "));
            sb.AppendLine("    }");
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    private static readonly Regex UndecidedMethod = new(@"^VER103: Z3 returned Unknown for V\.M(?<i>\d+):", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Null when the analyzer and the CLR agree, else a description of each disagreement.</summary>
    public static string? Check(WProgram program, IReadOnlyList<WInput> inputs)
    {
        System.Threading.Interlocked.Increment(ref _programs);
        var runs = Execute(program, inputs);
        if (runs is null)
        {
            System.Threading.Interlocked.Increment(ref _compileFailed);
            return null;
        }

        var cases = inputs.Select((input, i) => new Case(input, runs[i].Unchecked, runs[i].Checked)).ToList();
        System.Threading.Interlocked.Add(ref _cases, cases.Count);
        System.Threading.Interlocked.Add(ref _compared, cases.Count(c => CompareValue(program, c)));
        var source = BuildVerificationSource(program, cases);
        var (refutations, problems) = TvOracle.Analyze(source, program.Platform, new VerifiableSmtAnalyzer());

        var undecided = new HashSet<int>();
        foreach (var problem in problems.ToList())
        {
            var m = UndecidedMethod.Match(problem);
            if (m.Success)
            {
                undecided.Add(int.Parse(m.Groups["i"].Value, CultureInfo.InvariantCulture));
                problems.Remove(problem);
            }
        }

        System.Threading.Interlocked.Add(ref _undecided, undecided.Count);
        if (Environment.GetEnvironmentVariable("VERIFIABLE_TV_STATS") is { Length: > 0 } statsPath)
        {
            lock (References)
            {
                File.AppendAllText(statsPath + ".programs", program + Environment.NewLine + string.Concat(cases.Select((c, i) =>
                    $"  {c.Input.Describe(program)}: unchecked {Describe(program, c.Unchecked)}, checked {Describe(program, c.Checked)}{(undecided.Contains(i) ? " (undecided)" : "")}{Environment.NewLine}")));
            }
        }

        var errors = new List<string>(problems);
        for (var i = 0; i < cases.Count; i++)
        {
            if (undecided.Contains(i))
            {
                continue;
            }

            var c = cases[i];
            var mine = refutations.Where(r => r.Method == $"M{i}").ToList();
            var diverge = Diverge(program, c);
            var overflowFails = program.Arithmetic != TvArith.Unchecked;
            var relevant = overflowFails ? c.Checked : c.Unchecked;
            var expectDbz = c.Unchecked.Exception == "DivideByZeroException" && !diverge;
            var expectOverflow = relevant.Exception == "OverflowException";
            var where = $"M{i} ({c.Input.Describe(program)}; CLR unchecked {Describe(program, c.Unchecked)}, checked {Describe(program, c.Checked)})";

            if (CompareValue(program, c))
            {
                if (mine.Any(r => r.Kind == "Postcondition" && r.Reason == TvOracle.PinnedResult))
                    errors.Add($"{where}: the analyzer refuted the result the CLR returned.");
                if (!mine.Any(r => r.Kind == "Postcondition" && r.Reason == TvOracle.WrongResult))
                    errors.Add($"{where}: the analyzer did not refute any other result, but the CLR returned it.");
            }

            var dbz = mine.Any(r => r.Kind == "DivisionByZero");
            var overflow = mine.Any(r => r.Kind == "Overflow");
            if (expectDbz && !dbz)
                errors.Add($"{where}: the CLR divided by zero, but the analyzer did not refute a DivisionByZero obligation.");
            if (expectOverflow && !overflow)
                errors.Add($"{where}: {(overflowFails ? "checked" : "unchecked")} execution overflowed, but the analyzer did not refute an Overflow obligation.");
            if (c.Unchecked.Returned && dbz && !diverge)
                errors.Add($"{where}: the analyzer refuted a DivisionByZero obligation, but no divisor was zero.");
            if (relevant.Returned && overflow)
                errors.Add($"{where}: the analyzer refuted an Overflow obligation, but {(overflowFails ? "checked" : "unchecked")} execution did not overflow.");
            foreach (var other in mine.Where(r => r.Kind is not ("Postcondition" or "DivisionByZero" or "Overflow")))
                errors.Add($"{where}: unexpected refuted {other.Kind} obligation.");
        }

        return errors.Count == 0
            ? null
            : string.Join(Environment.NewLine, errors) + Environment.NewLine + "Verification source:" + Environment.NewLine + source;
    }

    private static string Describe(WProgram p, WOutcome o) =>
        !o.Returned ? $"threw {o.Exception}" : p.T == "Int128" ? $"returned {unchecked((Int128)o.Bits!.Value)}" : $"returned {o.Bits}";
}

internal static class TvWideProperty
{
    public static Property Agrees(string t, TvArith arithmetic, Platform platform = Platform.AnyCpu, int inputsPerProgram = 3)
    {
        var one =
            from program in TvWideGenerators.Program(t, arithmetic, platform)
            from inputs in TvWideGenerators.Inputs(inputsPerProgram)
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

    private static void Check((WProgram program, IReadOnlyList<WInput> inputs) c)
    {
        var disagreement = TvWideOracle.Check(c.program, c.inputs);
        if (disagreement is not null)
        {
            throw new TranslationDisagreement(disagreement);
        }
    }

    private sealed class TranslationDisagreement(string message) : Exception(message);
}
