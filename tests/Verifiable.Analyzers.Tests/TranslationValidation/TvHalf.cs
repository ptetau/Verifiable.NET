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

namespace Verifiable.Analyzers.Tests.TranslationValidation;

/// <summary>What a generated <c>System.Half</c> method returns.</summary>
public enum HRes
{
    /// <summary>A <c>Half</c>.</summary>
    Half,

    /// <summary>A <c>bool</c>: a comparison, <c>Equals</c>, <c>CompareTo</c>.</summary>
    Bool,

    /// <summary>An <c>int</c>: a checked or unchecked conversion of a Half value to <c>int</c>, <c>short</c> or <c>byte</c>.</summary>
    Int,

    /// <summary>A <c>float</c>: a Half value widened (exactly).</summary>
    Float,
}

/// <summary>
/// A generated method <c>static R M(Half x, Half y, int i, bool b)</c> (#194): some statements, then a return. Expressions
/// are kept as C# text, which is all the oracle needs.
/// </summary>
public sealed record HProgram(TvArith Arithmetic, ImmutableArray<string> Body, HRes Res, string Result)
{
    public string ReturnType => Res switch { HRes.Half => "Half", HRes.Bool => "bool", HRes.Int => "int", _ => "float" };

    public string Signature(string name) => $"public static {ReturnType} {name}(Half x, Half y, int i, bool b)";

    /// <summary>The body. With <paramref name="probe"/> every <c>unchecked(...)</c> conversion becomes <c>checked(...)</c>.</summary>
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

    private static string Probe(string code, bool probe) => probe ? code.Replace("unchecked(", "checked(", StringComparison.Ordinal) : code;

    public override string ToString() =>
        $"{(Arithmetic == TvArith.Default ? "" : $"[{Arithmetic}Arithmetic] ")}{Signature("M")} {{ {RenderBody("").Replace(Environment.NewLine, " ").Trim()} }}";
}

/// <summary>One set of argument values; <see cref="X"/> and <see cref="Y"/> are exact binary16 values.</summary>
public sealed record HInput(double X, double Y, int I, bool B)
{
    public object[] Box() => [(Half)X, (Half)Y, I, B];

    public string RenderPin() =>
        $"{HalfText.Pin("x", X)} && {HalfText.Pin("y", Y)} && i == {I.ToString(CultureInfo.InvariantCulture)} && {(B ? "b" : "!b")}";

    public override string ToString() => $"x={FloatText.Describe(X)}, y={FloatText.Describe(Y)}, i={I}, b={B}";
}

/// <summary>How a Half value is written in verified C#, with only the members the model has (no <c>Half.IsNaN</c>).</summary>
internal static class HalfText
{
    /// <summary>An exact binary16 value as the conversion of the double that holds it, in parentheses.</summary>
    public static string Literal(double v) => $"((Half){(v < 0 ? "(" : "")}{v.ToString("R", CultureInfo.InvariantCulture)}{(v < 0 ? ")" : "")})";

    /// <summary>
    /// A condition that holds exactly for the value <paramref name="v"/> of <paramref name="name"/>: NaN by <c>v != v</c>,
    /// a zero with its sign (by the sign of <c>1 / v</c>), else <c>==</c>.
    /// </summary>
    public static string Pin(string name, double v)
    {
        if (double.IsNaN(v)) return $"({name} != {name})";
        if (double.IsPositiveInfinity(v)) return $"({name} == (Half)double.PositiveInfinity)";
        if (double.IsNegativeInfinity(v)) return $"({name} == (Half)double.NegativeInfinity)";
        if (v == 0) return $"({name} == (Half)0f && (Half)1f / {name} {(double.IsNegative(v) ? "<" : ">")} (Half)0f)";
        return $"({name} == {Literal(v)})";
    }
}

/// <summary>GalaxyCheck generators of small Half methods.</summary>
internal static class TvHalfGenerators
{
    private static readonly string[] Arith = ["+", "-", "*", "/"];
    private static readonly string[] Cmp = ["<", "<=", ">", ">=", "==", "!="];

    /// <summary>Values of the inputs: the edges of binary16 (65504, the subnormals, the smallest normal), ties, NaN, the infinities, the zeros.</summary>
    private static readonly double[] InputValues =
    [
        double.NaN, double.PositiveInfinity, double.NegativeInfinity, -0.0, 0.0, 1, -1, 2, -3, 0.5, -0.5, 1.5, 2.5, -2.5,
        65504, -65504, 32768, 2048, 2050, 1024.5, 0.0999755859375, 0.333251953125, 6.103515625E-05, 5.9604644775390625E-08,
        -5.9604644775390625E-08, 6.097555160522461E-05, 1000, 60000, 255.5, 127.5, -128.5, 256,
    ];

    private static IGen<double> Value() =>
        Gen.Choose(
            (Gen.Element(InputValues).Select(v => (double)(Half)v), 9),
            (Gen.Int32().Between(-8, 8).Select(v => (double)v), 3));

    public static IGen<HInput> Input() =>
        from x in Value()
        from y in Value()
        from i in Gen.Choose((Gen.Int32().Between(-5, 5), 3), (Gen.Element(new[] { int.MinValue, int.MaxValue, 65519, 65520, 2049, 4097 }), 1))
        from b in Gen.Boolean()
        select new HInput(x, y, i, b);

    public static IGen<IReadOnlyList<HInput>> Inputs(int count) =>
        Input().ListOf().WithCount(count).Select(l => (IReadOnlyList<HInput>)l.ToList());

    public static IGen<HProgram> Program(TvArith arithmetic) =>
        from res in Gen.Choose((Gen.Constant(HRes.Half), 5), (Gen.Constant(HRes.Bool), 3), (Gen.Constant(HRes.Int), 4), (Gen.Constant(HRes.Float), 1))
        from count in Gen.Int32().Between(0, 2)
        from body in Body(res, count, ["x", "y"])
        from result in ResultExpr(res, VarsOf(body))
        select new HProgram(arithmetic, body, res, result);

    private static string[] VarsOf(ImmutableArray<string> body) =>
        new[] { "x", "y" }.Concat(Enumerable.Range(0, body.Count(s => !s.StartsWith("if", StringComparison.Ordinal))).Select(n => $"v{n}")).ToArray();

    private static IGen<ImmutableArray<string>> Body(HRes res, int remaining, string[] vars)
    {
        if (remaining == 0)
        {
            return Gen.Constant(ImmutableArray<string>.Empty);
        }

        var name = $"v{vars.Length - 2}";
        var decl =
            from init in Expr(vars)
            from step in Gen.Element(new[] { "", $" {name}++;", $" {name}--;", $" {name} += y;" })
            from rest in Body(res, remaining - 1, [.. vars, name])
            select rest.Insert(0, $"Half {name} = {init};{step}");
        var ifReturn =
            from c in BoolExpr(vars, Expr(vars), 1)
            from v in ResultExpr(res, vars)
            from rest in Body(res, remaining - 1, vars)
            select rest.Insert(0, $"if ({c}) {{ return {v}; }}");
        return Gen.Choose((decl, 3), (ifReturn, 1));
    }

    private static IGen<string> ResultExpr(HRes res, string[] vars) =>
        res switch
        {
            HRes.Half => Expr(vars),
            HRes.Bool => BoolExpr(vars, Expr(vars), 1),
            HRes.Int => IntExpr(vars),
            _ => Expr(vars).Select(e => $"((float)({e}))"),
        };

    private static IGen<string> IntExpr(string[] vars)
    {
        var cast =
            from kind in Gen.Element(new[] { "checked", "unchecked" })
            from target in Gen.Element(new[] { "int", "int", "short", "byte", "nint", "nuint", "Int128", "UInt128" })
            from e in Gen.Choose((Expr(vars), 2), (Gen.Element(vars), 2))
            select target switch
            {
                "int" => $"{kind}((int)({e}))",
                // Unchecked, NaN and the infinities saturate for Int128 (a specified value, not what the oracle calls
                // unspecified), so these are only generated checked; a finite Half always fits long.
                "Int128" or "UInt128" => $"((int)(long)checked(({target})({e})))",
                _ => $"((int){kind}(({target})({e})))",
            };
        return Gen.Choose(
            (cast, 6),
            (Gen.Constant("i"), 1),
            (from c in BoolExpr(vars, Expr(vars), 0)
             from a in cast
             from e in cast
             select $"({c} ? {a} : {e})", 2));
    }

    /// <summary>
    /// Constants, written as conversions: from double (rounded once, not through float), from float, the overflow
    /// threshold 65520 (a tie that rounds to infinity), the ties next to the subnormals and to 1.
    /// </summary>
    private static readonly string[] Literals =
    [
        "((Half)double.NaN)", "((Half)float.PositiveInfinity)", "((Half)double.NegativeInfinity)", "((Half)(-0.0))", "((Half)0f)", "((Half)1f)",
        "((Half)2.5f)", "((Half)(-3.0))", "((Half)0.1)", "((Half)(1.0 / 3.0))", "((Half)65504.0)", "((Half)65519.99)", "((Half)65520.0)",
        "((Half)(-65520f))", "((Half)5.9604644775390625E-08)", "((Half)2.98023223876953125E-08)", "((Half)2.9802322387695315E-08)",
        "((Half)6.103515625E-05)", "((Half)2049f)", "((Half)1.00048828125)", "((Half)1.0004882812500002)", "((Half)1e10)",
    ];

    private static IGen<string> Expr(string[] vars)
    {
        var leaf = Gen.Choose(
            (Gen.Element(vars), 6),
            (Gen.Element(Literals), 5),
            (Gen.Constant("((Half)i)"), 1),
            (Gen.Constant("((Half)(long)i)"), 1),
            (Gen.Constant("((Half)(i / 2))"), 1),
            (Gen.Element(new[] { "((Half)(Int128)i)", "((Half)((Int128)i * (Int128)i * (Int128)i))", "((Half)(UInt128)(long)i)", "((Half)(nint)i)", "((Half)(nuint)(uint)(i & 0xFFFF))" }), 1));
        return Gen.Recursive(
            leaf,
            smaller => Gen.Choose(
                (from op in Gen.Element(Arith)
                 from l in smaller
                 from r in smaller
                 select $"({l} {op} {r})", 8),
                (smaller.Select(e => $"(-{e})"), 1),
                (smaller.Select(e => $"(+{e})"), 1),
                (from c in BoolExpr(vars, smaller, 0)
                 from a in smaller
                 from e in smaller
                 select $"({c} ? {a} : {e})", 1),
                // Round trips: to float and double and back is exact; float and double arithmetic rounded to Half.
                (smaller.Select(e => $"((Half)(float)({e}))"), 1),
                (smaller.Select(e => $"((Half)(double)({e}))"), 1),
                (from op in Gen.Element(Arith)
                 from l in smaller
                 from r in smaller
                 select $"((Half)((float)({l}) {op} (float)({r})))", 1),
                (from op in Gen.Element(Arith)
                 from l in smaller
                 from r in smaller
                 select $"((Half)((double)({l}) {op} (double)({r})))", 1)),
            maxDepth: 2);
    }

    private static IGen<string> BoolExpr(string[] vars, IGen<string> operand, int depth)
    {
        var cmp =
            from op in Gen.Element(Cmp)
            from l in operand
            from r in operand
            select $"({l} {op} {r})";
        var equals =
            from l in operand
            from r in operand
            select $"({l}).Equals({r})";
        var compare =
            from l in operand
            from r in operand
            from op in Gen.Element(new[] { "<", "==", ">" })
            select $"(({l}).CompareTo({r}) {op} 0)";
        var leaf = Gen.Choose((cmp, 5), (equals, 1), (compare, 1), (Gen.Constant("b"), 1));
        if (depth == 0)
        {
            return leaf;
        }

        var inner = BoolExpr(vars, operand, depth - 1);
        return Gen.Choose(
            (leaf, 3),
            (inner.Select(c => $"(!{c})"), 1),
            (from op in Gen.Element(new[] { "&&", "||" })
             from l in inner
             from r in inner
             select $"({l} {op} {r})", 2));
    }
}

/// <summary>
/// The differential oracle for Half programs, as <see cref="TvFloatOracle"/> is for double and float: the CLR runs the
/// method, and the analyzer must prove the exact result (NaN, the sign of a zero, an infinity included), refute any other,
/// and refute an Overflow obligation exactly where a checked conversion threw. The result of an unchecked conversion that
/// does not fit is unspecified, so only the value the CLR gave must not be proved.
/// </summary>
internal static class TvHalfOracle
{
    private static readonly Lazy<ImmutableArray<MetadataReference>> References = new(() =>
    {
        var tpa = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        return tpa.Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p) is "System.Runtime.dll" or "System.Private.CoreLib.dll" or "netstandard.dll")
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToImmutableArray();
    });

    private static readonly Regex UndecidedMethod = new(@"^VER103: Z3 returned Unknown for V\.M(?<i>\d+):", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Runs the method as written and with every unchecked conversion made checked (the probe). Null when it does not compile.</summary>
    public static (FOutcome Run, FOutcome Probe)[]? Execute(HProgram program, IReadOnlyList<HInput> inputs)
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
            "TvHExec" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source)],
            References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
        using var ms = new MemoryStream();
        if (!compilation.Emit(ms).Success)
        {
            return null;
        }

        var context = new AssemblyLoadContext("tvh", isCollectible: true);
        try
        {
            ms.Position = 0;
            var asm = context.LoadFromStream(ms);
            var u = asm.GetType("TvExec.U")!.GetMethod("M")!;
            var p = asm.GetType("TvExec.P")!.GetMethod("M")!;
            return inputs.Select(i => (Run(u, i), Run(p, i))).ToArray();
        }
        finally
        {
            context.Unload();
        }
    }

    private static FOutcome Run(MethodInfo m, HInput input)
    {
        try
        {
            return new FOutcome(m.Invoke(null, input.Box()), null);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is OverflowException)
        {
            return new FOutcome(null, "OverflowException");
        }
    }

    private static string ResultPin(object v) =>
        v switch
        {
            bool b => b ? "r" : "!r",
            int n => $"r == {n.ToString(CultureInfo.InvariantCulture)}",
            Half h => HalfText.Pin("r", (double)h),
            float f => FloatText.Pin("r", f, "float"),
            _ => throw new InvalidOperationException(v.GetType().Name),
        };

    public static string BuildVerificationSource(HProgram program, IReadOnlyList<(HInput Input, FOutcome Run, bool Unspecified)> cases)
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
            sb.Append("        Spec.Requires(").Append(input.RenderPin()).AppendLine(", \"pinned inputs\");");
            if (run.Returned)
            {
                var pin = ResultPin(run.Value!);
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
    public static string? Check(HProgram program, IReadOnlyList<HInput> inputs)
    {
        var runs = Execute(program, inputs);
        if (runs is null)
        {
            return null;
        }

        var cases = inputs.Select((input, i) => (Input: input, runs[i].Run, runs[i].Probe, Unspecified: runs[i].Run.Returned && !runs[i].Probe.Returned)).ToList();
        var source = BuildVerificationSource(program, cases.Select(c => (c.Input, c.Run, c.Unspecified)).ToList());
        var (refutations, problems) = TvOracle.Analyze(source);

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
                if (!overflow) errors.Add($"{where}: a checked conversion threw, but the analyzer did not refute an Overflow obligation.");
            }
            else
            {
                if (overflow) errors.Add($"{where}: the analyzer refuted an Overflow obligation, but no conversion overflowed.");
                if (c.Unspecified)
                {
                    if (!pinnedRefuted) errors.Add($"{where}: the conversion's result is unspecified, but the analyzer proved the value the CLR gave ({c.Run}).");
                }
                else
                {
                    if (pinnedRefuted) errors.Add($"{where}: the analyzer refuted the result the CLR returned.");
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

internal static class TvHalfProperty
{
    public static Property Agrees(TvArith arithmetic, int inputsPerProgram = 3)
    {
        var one =
            from program in TvHalfGenerators.Program(arithmetic)
            from inputs in TvHalfGenerators.Inputs(inputsPerProgram)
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

    private static void Check((HProgram program, IReadOnlyList<HInput> inputs) c)
    {
        var disagreement = TvHalfOracle.Check(c.program, c.inputs);
        if (disagreement is not null)
        {
            throw new TranslationDisagreement(disagreement);
        }
    }

    private sealed class TranslationDisagreement(string message) : Exception(message);
}
