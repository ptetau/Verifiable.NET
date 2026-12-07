using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using GalaxyCheck;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Verifiable.Analyzers.Tests.TranslationValidation;

/// <summary>What a generated floating-point method returns.</summary>
public enum FRes
{
    /// <summary>The parameter type itself (<c>double</c> or <c>float</c>).</summary>
    Same,

    /// <summary>A <c>bool</c>: a comparison, <c>IsNaN</c>, <c>IsInfinity</c>.</summary>
    Bool,

    /// <summary>An <c>int</c>: a checked or unchecked cast of a floating-point value.</summary>
    Int,

    /// <summary>The other floating-point type: a <c>float</c> from a <c>double</c> program and the reverse.</summary>
    Other
}

/// <summary>
/// A generated method <c>static R M(T x, T y, int i, bool b)</c> where <c>T</c> is <c>double</c> or <c>float</c>: some
/// statements, then a return. Expressions are kept as C# text, which is all the oracle needs.
/// </summary>
public sealed record FProgram(string T, TvArith Arithmetic, ImmutableArray<string> Body, FRes Res, string Result)
{
    public string Other => T == "double" ? "float" : "double";

    public string ReturnType => Res switch { FRes.Same => T, FRes.Bool => "bool", FRes.Int => "int", _ => Other };

    public string Signature(string name) => $"public static {ReturnType} {name}({T} x, {T} y, int i, bool b)";

    /// <summary>The body. With <paramref name="probe"/> every <c>unchecked((int)e)</c> becomes <c>checked((int)e)</c>.</summary>
    public string RenderBody(string indent, bool probe = false)
    {
        var sb = new StringBuilder();
        foreach (var s in Body)
        {
            sb.Append(indent).AppendLine(Probe(s, probe));
        }

        sb.Append(indent).Append("return ").Append(Probe(Result, probe)).AppendLine(";");
        return sb.ToString();
    }

    private static string Probe(string code, bool probe) => probe ? code.Replace("unchecked((int)", "checked((int)", StringComparison.Ordinal) : code;

    public override string ToString() =>
        $"{(Arithmetic == TvArith.Default ? "" : $"[{Arithmetic}Arithmetic] ")}{Signature("M")} {{ {RenderBody("").Replace(Environment.NewLine, " ").Trim()} }}";
}

/// <summary>One set of argument values. A <c>float</c> program gets each value rounded to <c>float</c>.</summary>
public sealed record FInput(double X, double Y, int I, bool B)
{
    public object[] Box(FProgram p) =>
        p.T == "double" ? [X, Y, I, B] : [(float)X, (float)Y, I, B];

    public string RenderPin(FProgram p) =>
        $"{FloatText.Pin("x", X, p.T)} && {FloatText.Pin("y", Y, p.T)} && i == {I.ToString(CultureInfo.InvariantCulture)} && {(B ? "b" : "!b")}";

    public override string ToString() => $"x={FloatText.Describe(X)}, y={FloatText.Describe(Y)}, i={I}, b={B}";
}

/// <summary>How a floating-point value is written as C# source, and told apart from another.</summary>
internal static class FloatText
{
    public static string Describe(double v) =>
        double.IsNaN(v) ? "NaN" : v == 0 && double.IsNegative(v) ? "-0.0" : v.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>A finite value as a literal of type <paramref name="t"/>, in parentheses when negative. "R" round-trips.</summary>
    public static string Literal(double v, string t)
    {
        var s = t == "double"
            ? v.ToString("R", CultureInfo.InvariantCulture) + "d"
            : ((float)v).ToString("R", CultureInfo.InvariantCulture) + "f";
        return v < 0 ? $"({s})" : s;
    }

    /// <summary>
    /// A condition that holds exactly for the value <paramref name="v"/> of <paramref name="name"/>: NaN by <c>IsNaN</c>
    /// (NaN != NaN), an infinity by <c>==</c>, a zero with its sign (<c>-0.0 == 0.0</c> is true), else <c>==</c>.
    /// </summary>
    public static string Pin(string name, double v, string t)
    {
        var f = t == "float" ? (float)v : v;
        if (double.IsNaN(f)) return $"{t}.IsNaN({name})";
        if (double.IsPositiveInfinity(f)) return $"{name} == {t}.PositiveInfinity";
        if (double.IsNegativeInfinity(f)) return $"{name} == {t}.NegativeInfinity";
        if (f == 0) return $"({name} == 0 && {(double.IsNegative(f) ? "" : "!")}{t}.IsNegative({name}))";
        return $"{name} == {Literal(f, t)}";
    }

    /// <summary>The negation of <see cref="Pin"/>.</summary>
    public static string Deny(string name, double v, string t) => $"!({Pin(name, v, t)})";
}

/// <summary>GalaxyCheck generators of small floating-point methods.</summary>
internal static class TvFloatGenerators
{
    private static readonly string[] Arith = ["+", "-", "*", "/"];
    private static readonly string[] Cmp = ["<", "<=", ">", ">=", "==", "!="];
    private static readonly string[] Unary = ["Abs", "Sqrt", "Floor", "Ceiling", "Truncate", "Round"];
    private static readonly string[] MinMax = ["Min", "Max"];
    private static readonly string[] Predicates = ["IsNaN", "IsInfinity"];

    /// <summary>Values of the inputs: the edges of IEEE 754, ties for rounding, and the edges of <c>int</c>.</summary>
    private static readonly double[] InputValues =
    [
        double.NaN, double.PositiveInfinity, double.NegativeInfinity, -0.0, 0.0, 1, -1, 2, -3, 0.5, -0.5, 1.5, 2.5, -2.5, 0.1, -0.1,
        1e308, -1e308, 3e38, -3e38, 1e-300, double.Epsilon, 1e10, -1e10, 16777216, 16777217, 4503599627370496.5,
        2147483647, 2147483648, -2147483648, -2147483649, 2147483647.5, 0.49999999999999994, 1e-45,
        3.4028234663852886e38, 1.0 / 3.0,
    ];

    private static IGen<double> Value() =>
        Gen.Choose(
            (Gen.Element(InputValues), 9),
            (Gen.Int32().Between(-8, 8).Select(v => (double)v), 3));

    public static IGen<FInput> Input() =>
        from x in Value()
        from y in Value()
        from i in Gen.Choose((Gen.Int32().Between(-5, 5), 3), (Gen.Element(new[] { int.MinValue, int.MaxValue, 16777217, 1 << 30 }), 1))
        from b in Gen.Boolean()
        select new FInput(x, y, i, b);

    public static IGen<IReadOnlyList<FInput>> Inputs(int count) =>
        Input().ListOf().WithCount(count).Select(l => (IReadOnlyList<FInput>)l.ToList());

    public static IGen<FProgram> Program(string t, TvArith arithmetic, bool math = false) =>
        from res in Gen.Choose(
            (Gen.Constant(FRes.Same), 5), (Gen.Constant(FRes.Bool), 3), (Gen.Constant(FRes.Int), 4), (Gen.Constant(FRes.Other), 2))
        from count in Gen.Int32().Between(0, 2)
        from body in Body(t, res, count, ["x", "y"], math)
        from result in ResultExpr(t, res, VarsOf(body), math)
        select new FProgram(t, arithmetic, body, res, result);

    private static string[] VarsOf(ImmutableArray<string> body) =>
        new[] { "x", "y" }.Concat(Enumerable.Range(0, body.Count(s => !s.StartsWith("if", StringComparison.Ordinal))).Select(n => $"v{n}")).ToArray();

    private static IGen<ImmutableArray<string>> Body(string t, FRes res, int remaining, string[] vars, bool math)
    {
        if (remaining == 0)
        {
            return Gen.Constant(ImmutableArray<string>.Empty);
        }

        var name = $"v{vars.Length - 2}";
        var decl =
            from init in Expr(t, vars, math)
            from rest in Body(t, res, remaining - 1, [.. vars, name], math)
            select rest.Insert(0, $"{t} {name} = {init};");
        var ifReturn =
            from c in BoolExpr(t, vars, Expr(t, vars, math), 1)
            from v in ResultExpr(t, res, vars, math)
            from rest in Body(t, res, remaining - 1, vars, math)
            select rest.Insert(0, $"if ({c}) {{ return {v}; }}");
        return Gen.Choose((decl, 3), (ifReturn, 1));
    }

    private static IGen<string> ResultExpr(string t, FRes res, string[] vars, bool math) =>
        res switch
        {
            FRes.Same => Expr(t, vars, math),
            FRes.Bool => BoolExpr(t, vars, Expr(t, vars, math), 1),
            FRes.Int => IntExpr(t, vars, math),
            _ => Expr(t, vars, math).Select(e => $"(({(t == "double" ? "float" : "double")})({e}))")
        };

    private static IGen<string> IntExpr(string t, string[] vars, bool math)
    {
        var mathClass = t == "double" ? "Math" : "MathF";
        var cast =
            from kind in Gen.Element(new[] { "checked", "unchecked" })
            from e in Gen.Choose((Expr(t, vars, math), 2), (Gen.Element(vars), 2), (Gen.Element(vars).Select(v => $"({v} * 1e4)"), 1))
            select $"{kind}((int)({e}))";
        var ints = new List<(IGen<string>, int)>
        {
            (cast, 6),
            (Gen.Constant("i"), 1),
            (from c in BoolExpr(t, vars, Expr(t, vars, math), 0)
             from a in cast
             from e in cast
             select $"({c} ? {a} : {e})", 2),
        };
        if (math)
        {
            // ILogB is exact: the exponent, int.MaxValue for NaN and the infinities, int.MinValue for zero.
            ints.Add((from e in Expr(t, vars, math) select $"{mathClass}.ILogB({e})", 6));
        }

        return Gen.Choose(ints.ToArray());
    }

    private static string[] Literals(string t) =>
        t == "double"
            ? ["double.NaN", "double.PositiveInfinity", "double.NegativeInfinity", "(-0.0)", "0.0", "1e308", "(-1e308)", "double.Epsilon", "0.1", "(1.0 / 3.0)", "1.0", "2.0", "(-3.0)", "0.5", "2.5", "(-2.5)", "1e300"]
            : ["float.NaN", "float.PositiveInfinity", "float.NegativeInfinity", "(-0.0f)", "0.0f", "3e38f", "(-3e38f)", "float.Epsilon", "0.1f", "(1f / 3f)", "1f", "2f", "(-3f)", "0.5f", "2.5f", "(-2.5f)", "16777216f"];

    private static IGen<string> Expr(string t, string[] vars, bool math = false)
    {
        var leaf = Gen.Choose(
            (Gen.Element(vars), 6),
            (Gen.Element(Literals(t)), 5),
            (Gen.Constant($"(({t})i)"), 1),
            (Gen.Constant($"(({t})(i / 2))"), 1));
        return Gen.Recursive(
            leaf,
            smaller => Gen.Choose(BaseAlternatives(t, vars, smaller).Concat(Alternatives(t, smaller, math)).ToArray()),
            maxDepth: 2);
    }

    /// <summary>The members #199 adds: fresh-valued (libm, Round with digits) and exact (CopySign, ScaleB, MaxNumber, MinNumber, BitIncrement, BitDecrement).</summary>
    private static IEnumerable<(IGen<string>, int)> Alternatives(string t, IGen<string> smaller, bool math)
    {
        if (!math)
        {
            yield break;
        }

        var cls = t == "double" ? "Math" : "MathF";
        yield return (from f in Gen.Element(FreshUnary) from a in smaller select $"{cls}.{f}({a})", 8);
        yield return (from f in Gen.Element(FreshBinary) from a in smaller from b in smaller select $"{cls}.{f}({a}, {b})", 3);
        yield return (from a in smaller from b in smaller select $"{t}.Hypot({a}, {b})", 1);
        yield return (from a in smaller from d in Gen.Element(new[] { 1, 2, 3 }) select $"{cls}.Round({a}, {d})", 2);
        yield return (from a in smaller from d in Gen.Element(new[] { 1, 2 }) from m in Gen.Element(RoundModes) select $"{cls}.Round({a}, {d}, MidpointRounding.{m})", 1);
        yield return (from a in smaller from b in smaller select $"{cls}.CopySign({a}, {b})", 4);
        yield return (from a in smaller select $"{cls}.ScaleB({a}, i)", 3);
        yield return (from f in Gen.Element(new[] { "MaxNumber", "MinNumber" }) from a in smaller from b in smaller select $"{t}.{f}({a}, {b})", 3);
        yield return (from f in Gen.Element(new[] { "BitIncrement", "BitDecrement" }) from a in smaller select $"{cls}.{f}({a})", 3);
    }

    private static readonly string[] FreshUnary = ["Exp", "Log", "Log2", "Log10", "Cbrt", "Sin", "Cos", "Tan", "Asin", "Acos", "Atan", "Sinh", "Cosh", "Tanh"];
    private static readonly string[] FreshBinary = ["Pow", "Atan2"];
    private static readonly string[] RoundModes = ["ToEven", "AwayFromZero", "ToZero", "ToNegativeInfinity", "ToPositiveInfinity"];

    /// <summary>The members before #199.</summary>
    private static IEnumerable<(IGen<string>, int)> BaseAlternatives(string t, string[] vars, IGen<string> smaller)
    {
        var math = t == "double" ? "Math" : "MathF";
        var other = t == "double" ? "float" : "double";
        return new (IGen<string>, int)[]
        {
                (from op in Gen.Element(Arith)
                 from l in smaller
                 from r in smaller
                 select $"({l} {op} {r})", 8),
                (smaller.Select(e => $"(-{e})"), 1),
                (from c in BoolExpr(t, vars, smaller, 0)
                 from a in smaller
                 from e in smaller
                 select $"({c} ? {a} : {e})", 1),
                (from f in Gen.Element(MinMax)
                 from a in smaller
                 from e in smaller
                 select $"{math}.{f}({a}, {e})", 2),
                (from f in Gen.Element(Unary)
                 from a in smaller
                 select $"{math}.{f}({a})", 4),
                // A round trip through the other type: float -> double is exact, double -> float rounds.
                (smaller.Select(e => t == "double" ? $"((double)(float)({e}))" : $"((float)(double)({e}))"), 1),
                (from op in Gen.Element(Arith)
                 from l in smaller
                 from r in smaller
                 select t == "double" ? $"((double)(float)(({l}) {op} ({r})))" : $"((float)(({other})({l}) {op} ({other})({r})))", 1),
                (smaller.Select(e => t == "double" ? $"((double)(float)Math.Sqrt({e}))" : $"((float)Math.Sqrt((double)({e})))"), 1),
        };
    }

    private static IGen<string> BoolExpr(string t, string[] vars, IGen<string> operand, int depth)
    {
        var cmp =
            from op in Gen.Element(Cmp)
            from l in operand
            from r in operand
            select $"({l} {op} {r})";
        var pred =
            from f in Gen.Element(Predicates)
            from e in operand
            select $"{t}.{f}({e})";
        var leaf = Gen.Choose((cmp, 5), (pred, 3), (Gen.Constant("b"), 1));
        if (depth == 0)
        {
            return leaf;
        }

        var inner = BoolExpr(t, vars, operand, depth - 1);
        return Gen.Choose(
            (leaf, 3),
            (inner.Select(c => $"(!{c})"), 1),
            (from op in Gen.Element(new[] { "&&", "||" })
             from l in inner
             from r in inner
             select $"({l} {op} {r})", 2));
    }
}

/// <summary>What one run of a generated floating-point method did.</summary>
public sealed record FOutcome(object? Value, string? Exception)
{
    public bool Returned => Exception is null;
    public override string ToString() => Returned ? $"returned {Describe(Value)}" : $"threw {Exception}";

    private static string Describe(object? v) =>
        v switch { double d => FloatText.Describe(d), float f => FloatText.Describe(f) + "f", _ => v?.ToString() ?? "null" };
}

/// <summary>
/// The differential oracle for floating-point programs: the CLR runs the method, and the analyzer must prove the exact
/// result (NaN, the sign of a zero, an infinity included), refute any other, and refute an Overflow obligation exactly
/// where a <c>checked</c> conversion to <c>int</c> threw. The result of an unchecked conversion that does not fit is
/// unspecified (it differs between .NET versions), so it is not pinned: the analyzer must only not prove the value the
/// CLR happened to give.
/// </summary>
internal static class TvFloatOracle
{
    private static readonly object Gate = new();
    private static int _programs, _cases, _undecided, _compileFailed, _unspecified;

    static TvFloatOracle()
    {
        var path = Environment.GetEnvironmentVariable("VERIFIABLE_TV_STATS");
        if (!string.IsNullOrEmpty(path))
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
                File.AppendAllText(path, $"programs={_programs} cases={_cases} undecided(VER103)={_undecided} compileFailed={_compileFailed} unspecifiedCasts={_unspecified}{Environment.NewLine}");
        }
    }

    private static readonly Lazy<ImmutableArray<MetadataReference>> References = new(() =>
    {
        var tpa = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        return tpa.Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p) is "System.Runtime.dll" or "System.Private.CoreLib.dll" or "netstandard.dll" or "System.Runtime.Extensions.dll" or "System.Runtime.InteropServices.dll")
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToImmutableArray();
    });

    /// <summary>Runs the method as written and with every unchecked cast made checked (the probe), on each input. Null when it does not compile.</summary>
    public static (FOutcome Run, FOutcome Probe)[]? Execute(FProgram program, IReadOnlyList<FInput> inputs)
    {
        var source = $$"""
            using System;
            namespace TvExec;
            public static class U
            {
                {{program.Signature("M")}}
                {
            {{program.RenderBody("        ")}}
                }
            }
            public static class P
            {
                {{program.Signature("M")}}
                {
            {{program.RenderBody("        ", probe: true)}}
                }
            }
            """;
        var compilation = CSharpCompilation.Create(
            "TvFExec" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source)],
            References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
        using var ms = new MemoryStream();
        if (!compilation.Emit(ms).Success)
        {
            return null;
        }

        var context = new AssemblyLoadContext("tvf", isCollectible: true);
        try
        {
            ms.Position = 0;
            var asm = context.LoadFromStream(ms);
            var u = asm.GetType("TvExec.U")!.GetMethod("M")!;
            var p = asm.GetType("TvExec.P")!.GetMethod("M")!;
            return inputs.Select(i => (Run(u, program, i), Run(p, program, i))).ToArray();
        }
        finally
        {
            context.Unload();
        }
    }

    private static FOutcome Run(MethodInfo m, FProgram p, FInput input)
    {
        try
        {
            return new FOutcome(m.Invoke(null, input.Box(p)), null);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is OverflowException)
        {
            return new FOutcome(null, "OverflowException");
        }
    }

    private static string ResultLiteral(FProgram p, object v) =>
        v switch
        {
            int n => n.ToString(CultureInfo.InvariantCulture),
            _ => throw new InvalidOperationException()
        };

    /// <summary>A condition on <c>r</c> that holds exactly for <paramref name="v"/>.</summary>
    private static string ResultPin(FProgram p, object v) =>
        v switch
        {
            bool b => b ? "r" : "!r",
            int n => $"r == {ResultLiteral(p, n)}",
            double d => FloatText.Pin("r", d, "double"),
            float f => FloatText.Pin("r", f, "float"),
            _ => throw new InvalidOperationException()
        };

    /// <summary>
    /// Members whose result is a fresh value with facts (Sqrt of a variable, the libm functions, Round with digits): the
    /// exact result cannot be proved, only that the CLR's result is possible, and the facts may not bound the value
    /// enough to prove a conversion of it fits (#278). The exact members (ScaleB, ILogB, MaxNumber, MinNumber, BitIncrement,
    /// BitDecrement, Round with no digits, and CopySign unless its sign may be NaN, see <see cref="CopySignMayHaveNaNSign"/>)
    /// are proved exactly.
    /// </summary>
    private static readonly Regex FreshValued = new(
        @"Sqrt|\.(Exp|Log|Log2|Log10|Cbrt|Sin|Cos|Tan|Asin|Acos|Atan|Atan2|Sinh|Cosh|Tanh|Pow|Hypot)\(|\.Round\(.*, [123][,)]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// <c>CopySign(m, s)</c> where <c>s</c> may be NaN (#277). A NaN's sign bit depends on how the NaN was made and on the
    /// platform, so the analyzer leaves the result's sign open on purpose (<c>LowerCopySign</c>) and cannot prove the CLR's
    /// result. A sign argument is known not to be NaN only when it is a literal other than NaN, <c>(T)i</c>, or a parameter
    /// whose input value is not NaN; any other expression (<c>x + y</c>, <c>0.0 / 0.0</c>, a libm call) may produce NaN.
    /// </summary>
    private static bool CopySignMayHaveNaNSign(FProgram program, FInput input) =>
        SignOperands(program.ToString()).Any(sign => !SignIsNeverNaN(program, input, sign));

    /// <summary>The second argument of every <c>.CopySign(m, s)</c> in <paramref name="text"/>; an unparsable call yields an empty operand, which counts as possibly NaN.</summary>
    private static IEnumerable<string> SignOperands(string text)
    {
        const string Call = ".CopySign(";
        for (var at = text.IndexOf(Call, StringComparison.Ordinal); at >= 0; at = text.IndexOf(Call, at + Call.Length, StringComparison.Ordinal))
        {
            yield return SecondArgument(text, at + Call.Length);
        }
    }

    private static string SecondArgument(string text, int start)
    {
        var depth = 0;
        var comma = -1;
        for (var k = start; k < text.Length; k++)
        {
            depth += text[k] switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth < 0)
            {
                return comma < 0 ? "" : text[(comma + 1)..k].Trim();
            }

            if (text[k] == ',' && depth == 0 && comma < 0)
            {
                comma = k;
            }
        }

        return "";
    }

    private static bool SignIsNeverNaN(FProgram program, FInput input, string sign)
    {
        if (string.Equals(sign, "x", StringComparison.Ordinal))
        {
            return !double.IsNaN(input.X);
        }

        if (string.Equals(sign, "y", StringComparison.Ordinal))
        {
            return !double.IsNaN(input.Y);
        }

        return SafeSignOperands.Contains(sign)
            || string.Equals(sign, $"(({program.T})i)", StringComparison.Ordinal)
            || string.Equals(sign, $"(({program.T})(i / 2))", StringComparison.Ordinal);
    }

    /// <summary>The generator's literals that are not NaN, as written (see <c>Literals</c>).</summary>
    private static readonly FrozenSet<string> SafeSignOperands = new[]
    {
        "double.PositiveInfinity", "double.NegativeInfinity", "(-0.0)", "0.0", "1e308", "(-1e308)", "double.Epsilon", "0.1", "(1.0 / 3.0)", "1.0", "2.0", "(-3.0)", "0.5", "2.5", "(-2.5)", "1e300",
        "float.PositiveInfinity", "float.NegativeInfinity", "(-0.0f)", "0.0f", "3e38f", "(-3e38f)", "float.Epsilon", "0.1f", "(1f / 3f)", "1f", "2f", "(-3f)", "0.5f", "2.5f", "(-2.5f)", "16777216f",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly Regex UndecidedMethod = new(@"^VER103: Z3 returned Unknown for V\.M(?<i>\d+):", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private sealed record Case(FInput Input, FOutcome Run, FOutcome Probe)
    {
        /// <summary>The conversion that did not throw as written but would have, checked: the value is unspecified.</summary>
        public bool Unspecified => Run.Returned && !Probe.Returned;
    }

    public static string BuildVerificationSource(FProgram program, IReadOnlyList<(FInput Input, FOutcome Run, bool Unspecified)> cases)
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
            var (input, run, unspecified) = cases[i];
            sb.Append("    ").AppendLine(program.Signature($"M{i}"));
            sb.AppendLine("    {");
            sb.Append("        Spec.Requires(").Append(input.RenderPin(program)).AppendLine(", \"pinned inputs\");");
            if (run.Returned)
            {
                var pin = ResultPin(program, run.Value!);
                sb.Append("        Spec.Ensures<").Append(program.ReturnType).Append(">(r => ").Append(pin).Append(", \"").Append(TvOracle.PinnedResult).AppendLine("\");");
                if (!unspecified)
                {
                    sb.Append("        Spec.Ensures<").Append(program.ReturnType).Append(">(r => !(").Append(pin).Append("), \"").Append(TvOracle.WrongResult).AppendLine("\");");
                }
            }

            sb.Append(program.RenderBody("        "));
            sb.AppendLine("    }");
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>Null when the analyzer and the CLR agree, else a description of each disagreement.</summary>
    public static string? Check(FProgram program, IReadOnlyList<FInput> inputs)
    {
        Interlocked.Increment(ref _programs);
        var runs = Execute(program, inputs);
        if (runs is null)
        {
            Interlocked.Increment(ref _compileFailed);
            return null;
        }

        var cases = inputs.Select((input, i) => new Case(input, runs[i].Run, runs[i].Probe)).ToList();
        var source = BuildVerificationSource(program, cases.Select(c => (c.Input, c.Run, c.Unspecified)).ToList());
        var (refutations, problems) = TvOracle.Analyze(source);
        Interlocked.Add(ref _cases, cases.Count);
        Interlocked.Add(ref _unspecified, cases.Count(c => c.Unspecified));

        // Z3 is slow at floating point: a method it could not decide in time is no verdict, so it is set aside and counted.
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

        Interlocked.Add(ref _undecided, undecided.Count);
        var statsPath = Environment.GetEnvironmentVariable("VERIFIABLE_TV_STATS");
        if (undecided.Count > 0 && !string.IsNullOrEmpty(statsPath))
        {
            lock (Gate)
            {
                File.AppendAllText(statsPath + ".undecided", $"{program}{Environment.NewLine}  undecided: {string.Join(",", undecided.Select(u => cases[u].Input.ToString()))}{Environment.NewLine}");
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
            var where = $"M{i} ({c.Input}; CLR {c.Run}, probe {c.Probe})";
            var overflow = mine.Any(r => r.Kind == "Overflow");
            var pinnedRefuted = mine.Any(r => r.Kind == "Postcondition" && r.Reason == TvOracle.PinnedResult);
            var wrongRefuted = mine.Any(r => r.Kind == "Postcondition" && r.Reason == TvOracle.WrongResult);

            if (c.Run.Exception is not (null or "OverflowException"))
            {
                errors.Add($"{where}: unexpected exception.");
            }
            else if (!c.Run.Returned)
            {
                if (!overflow) errors.Add($"{where}: a checked conversion to int threw, but the analyzer did not refute an Overflow obligation.");
            }
            else
            {
                // A fresh-valued libm result (Exp, Cosh, Round with digits) has only platform-safe facts, so the analyzer may
                // be unable to prove that a conversion of it fits (#278). That is a completeness gap, not a wrong verdict.
                if (overflow && !FreshValued.IsMatch(program.ToString()))
                    errors.Add($"{where}: the analyzer refuted an Overflow obligation, but no conversion overflowed.");
                if (c.Unspecified)
                {
                    // Unspecified: the analyzer must not prove the value this runtime gave.
                    if (!pinnedRefuted) errors.Add($"{where}: the conversion's result is unspecified, but the analyzer proved the value the CLR gave ({c.Run}).");
                }
                else
                {
                    // Sqrt of a value that is not a constant is abstracted to what IEEE guarantees, so the exact result cannot be
                    // proved: that is a completeness gap, not a wrong verdict. The same goes for a CopySign whose sign may be NaN
                    // (#277). Refuting the other results is still required.
                    if (pinnedRefuted && !FreshValued.IsMatch(program.ToString()) && !CopySignMayHaveNaNSign(program, c.Input))
                        errors.Add($"{where}: the analyzer refuted the result the CLR returned.");
                    if (!wrongRefuted) errors.Add($"{where}: the analyzer did not refute any other result, but the CLR returned {c.Run}.");
                }
            }

            foreach (var other in mine.Where(r => r.Kind is not ("Postcondition" or "Overflow")))
                errors.Add($"{where}: unexpected refuted {other.Kind} obligation.");
        }

        return errors.Count == 0
            ? null
            : string.Join(Environment.NewLine, errors) + Environment.NewLine + "Verification source:" + Environment.NewLine + source;
    }
}

internal static class TvFloatProperty
{
    public static Property Agrees(string t, TvArith arithmetic, int inputsPerProgram = 3, bool math = false)
    {
        var one =
            from program in TvFloatGenerators.Program(t, arithmetic, math)
            from inputs in TvFloatGenerators.Inputs(inputsPerProgram)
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

    private static void Check((FProgram program, IReadOnlyList<FInput> inputs) c)
    {
        var disagreement = TvFloatOracle.Check(c.program, c.inputs);
        if (disagreement is not null)
        {
            throw new TranslationDisagreement(disagreement);
        }
    }

    private sealed class TranslationDisagreement(string message) : Exception(message);
}
