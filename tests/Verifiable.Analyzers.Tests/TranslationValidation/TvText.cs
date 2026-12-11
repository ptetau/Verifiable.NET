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
/// A generated method <c>static R M(string? s, string? t, char c, int i)</c> that returns one expression over the char and
/// ordinal string members of #201 (<c>s[i]</c>, <c>Substring</c>, <c>IndexOf</c>, <c>LastIndexOf</c>, <c>Replace</c>, the trims
/// and pads, <c>Concat</c>, <c>CompareOrdinal</c>, <c>Equals</c>, invariant casing, <c>char.IsAscii*</c> and the like).
/// <see cref="Exact"/> is false when the expression uses a member the model leaves unknown beyond ASCII (invariant casing,
/// <c>char.IsDigit</c>, <c>char.IsLetter</c>): then only soundness is checked.
/// </summary>
public sealed record TextProgram(string ResultType, string Expr)
{
    public bool Exact => !Regex.IsMatch(Expr, @"ToUpperInvariant|ToLowerInvariant|IsDigit|IsLetter\(");

    public string Signature(string name) => $"public static {ResultType} {name}(string? s, string? t, char c, int i)";

    public override string ToString() => $"{Signature("M")} => {Expr};";
}

/// <summary>One set of argument values.</summary>
public sealed record TextInput(string? S, string? T, char C, int I)
{
    public object?[] Box() => [S, T, C, I];

    public string RenderPin() => $"s == {TextLiteral.Of(S)} && t == {TextLiteral.Of(T)} && c == {TextLiteral.Of(C)} && i == {I.ToString(CultureInfo.InvariantCulture)}";

    public string Describe() => $"s={TextLiteral.Of(S)}, t={TextLiteral.Of(T)}, c={TextLiteral.Of(C)}, i={I}";
}

internal static class TextLiteral
{
    public static string Of(string? s) => s is null ? "null" : "\"" + string.Concat(s.Select(Escape)) + "\"";

    public static string Of(char c) => "'" + (c == '\'' ? "\\'" : Escape(c)) + "'";

    private static string Escape(char c) => c switch
    {
        '"' => "\\\"",
        '\\' => "\\\\",
        _ when c < 0x20 || c > 0x7E => $"\\u{(int)c:X4}",
        _ => c.ToString(),
    };

    public static string Of(object? value) => value switch
    {
        null => "null",
        string s => Of(s),
        char c => Of(c),
        bool b => b ? "true" : "false",
        int n => n.ToString(CultureInfo.InvariantCulture),
        long n => $"{n.ToString(CultureInfo.InvariantCulture)}L",
        ulong n => $"{n.ToString(CultureInfo.InvariantCulture)}UL",
        uint n => $"{n.ToString(CultureInfo.InvariantCulture)}U",
        // C# reads `(Int16)-7` as a subtraction, since only a keyword type takes a cast of a negative literal (#275), so the
        // keyword is used and the number is always in parentheses. int and long (above) are literals and need neither.
        byte => $"((byte)({Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)}))",
        sbyte => $"((sbyte)({Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)}))",
        short => $"((short)({Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)}))",
        ushort => $"((ushort)({Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)}))",
        _ => throw new InvalidOperationException($"unexpected result {value}"),
    };
}

internal static class TvTextGenerators
{
    /// <summary>The edges: empty, white space of both kinds, NUL, case pairs, a char that casing maps to ASCII (U+212A), a surrogate pair and lone halves.</summary>
    private static readonly string[] Texts =
    [
        "", "a", "ab", "aXa", " a ", "\t\u00A0a\u3000", "abcabc", "aaa", "A1-z", "xx/xx", "\0a\0", "\u212Aelvin", "\uD83D\uDE00", "\uDC00\uD800", "  ", "Zz9",
    ];

    private static readonly char[] Chars = ['a', 'A', 'x', 'z', '0', '9', ' ', '\t', '/', '\0', '\u00A0', '\u00E9', '\u212A', '\uD83D', 'f', 'G'];

    private static IGen<string?> Text() => Gen.Choose((Gen.Element(Texts).Select(s => (string?)s), 9), (Gen.Constant((string?)null), 1));

    public static IGen<IReadOnlyList<TextInput>> Inputs(int count) =>
        (from s in Text()
         from t in Text()
         from c in Gen.Element(Chars)
         from i in Gen.Choose((Gen.Int32().Between(-1, 7), 5), (Gen.Element(new[] { int.MaxValue, int.MinValue, 100 }), 1))
         select new TextInput(s, t, c, i))
        .ListOf().WithCount(count).Select(l => (IReadOnlyList<TextInput>)l.ToList());

    public static IGen<TextProgram> Program() =>
        Gen.Choose(
            (Str(2).Select(e => new TextProgram("string", e)), 3),
            (Int(2).Select(e => new TextProgram("int", e)), 3),
            (Bool(2).Select(e => new TextProgram("bool", e)), 2),
            (Char(2).Select(e => new TextProgram("char", e)), 2));

    // ---- TryParse with the invariant culture (#201)

    private static readonly string[] Leading = ["", " ", "\t\r\n", "\u00A0", "\0", "\u3000"];
    private static readonly string[] Signs = ["", "+", "-", "--", "+-"];
    private static readonly string[] Numbers =
    [
        "0", "7", "42", "127", "128", "255", "256", "32767", "32768", "65535", "65536", "2147483647", "2147483648", "4294967295", "4294967296",
        "9223372036854775807", "9223372036854775808", "18446744073709551615", "18446744073709551616", "0000000000000000000000000001", "", "1a", "\u0661", "1 2",
    ];
    private static readonly string[] Trailing = ["", " ", "\r\n", "\0", " \0\0", "\0 ", "x", "\u00A0"];
    private static readonly string[] Words = ["true", "False", "TRUE", "fAlSe", "tru", "yes", "", "\u212Arue"];
    private static readonly string[] Pads = ["", " ", "\0", "\u3000", "\u200B", "\0 \0", "\u0085"];

    private static IGen<string?> ParseText() =>
        Gen.Choose(
            (from l in Gen.Element(Leading) from g in Gen.Element(Signs) from n in Gen.Element(Numbers) from t in Gen.Element(Trailing) select (string?)(l + g + n + t), 8),
            (from l in Gen.Element(Pads) from w in Gen.Element(Words) from t in Gen.Element(Pads) select (string?)(l + w + t), 3),
            (Gen.Constant((string?)null), 1));

    public static IGen<IReadOnlyList<TextInput>> ParseInputs(int count) =>
        ParseText().Select(s => new TextInput(s, null, 'a', 0)).ListOf().WithCount(count).Select(l => (IReadOnlyList<TextInput>)l.ToList());

    public static IGen<TextProgram> ParseProgram() =>
        Gen.Choose(
            (from t in Gen.Element(new[] { "byte", "sbyte", "short", "ushort", "int", "uint", "long", "ulong" })
             from styles in Gen.Element(new[] { "", "System.Globalization.NumberStyles.Integer, " })
             select new TextProgram(t, $"{t}.TryParse(s, {styles}System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : ({t})7"), 4),
            (Gen.Constant(new TextProgram("int", "bool.TryParse(s, out var v) ? (v ? 1 : 0) : -1")), 1));

    private static IGen<string> Str(int depth)
    {
        var leaf = Gen.Element(new[] { "s!", "t!", "\"ab\"", "\"\"", "string.Empty", "\" a\\t\"" });
        if (depth == 0) return leaf;
        var s = Str(depth - 1);
        var i = Int(depth - 1);
        var c = Char(depth - 1);
        return Gen.Choose(
            (leaf, 3),
            (from x in s from a in i select $"{x}.Substring({a})", 2),
            (from x in s from a in i from b in i select $"{x}.Substring({a}, {b})", 2),
            (from x in s from a in c from b in c select $"{x}.Replace({a}, {b})", 1),
            (from x in s from a in s from b in s select $"{x}.Replace({a}, {b})", 1),
            (from x in s from a in s select $"{x}.Replace({a}, null, StringComparison.Ordinal)", 1),
            (from x in s from a in c select $"{x}.Trim({a})", 1),
            (from x in s from m in Gen.Element(new[] { "TrimStart()", "TrimEnd()" }) select $"{x}.{m}", 1),
            (from x in s from m in Gen.Element(new[] { "TrimStart", "TrimEnd" }) from a in c select $"{x}.{m}({a})", 1),
            (from x in s from m in Gen.Element(new[] { "PadLeft", "PadRight" }) from a in i select $"{x}.{m}({a})", 1),
            (from x in s from m in Gen.Element(new[] { "PadLeft", "PadRight" }) from a in i from b in c select $"{x}.{m}({a}, {b})", 1),
            (from x in s from y in s select $"string.Concat({x}, {y})", 1),
            (from x in s from y in s from z in s select $"string.Concat({x}, null, {y}, {z})", 1),
            (from x in s from m in Gen.Element(new[] { "ToUpperInvariant()", "ToLowerInvariant()" }) select $"{x}.{m}", 1),
            (from a in c select $"{a}.ToString()", 1));
    }

    private static IGen<string> Int(int depth)
    {
        var leaf = Gen.Element(new[] { "i", "0", "1", "2", "-1" });
        if (depth == 0) return leaf;
        var s = Str(depth - 1);
        var i = Int(depth - 1);
        var c = Char(depth - 1);
        return Gen.Choose(
            (leaf, 3),
            (s.Select(x => $"{x}.Length"), 1),
            (from x in s from a in c select $"{x}.IndexOf({a})", 2),
            (from x in s from a in c from b in i select $"{x}.IndexOf({a}, {b})", 1),
            (from x in s from a in c from b in i from n in i select $"{x}.IndexOf({a}, {b}, {n})", 1),
            (from x in s from a in c select $"{x}.IndexOf({a}, StringComparison.Ordinal)", 1),
            (from x in s from y in s select $"{x}.IndexOf({y}, StringComparison.Ordinal)", 2),
            (from x in s from y in s from b in i select $"{x}.IndexOf({y}, {b}, StringComparison.Ordinal)", 1),
            (from x in s from y in s from b in i from n in i select $"{x}.IndexOf({y}, {b}, {n}, StringComparison.Ordinal)", 1),
            (from x in s from a in c select $"{x}.LastIndexOf({a})", 1),
            (from x in s from y in s select $"{x}.LastIndexOf({y}, StringComparison.Ordinal)", 1),
            (from x in s from y in s select $"(string.CompareOrdinal({x}, {y}) < 0 ? -1 : string.Compare({x}, {y}, StringComparison.Ordinal) > 0 ? 1 : 0)", 1));
    }

    private static IGen<string> Char(int depth)
    {
        var leaf = Gen.Element(new[] { "c", "'a'", "'Z'", "' '", "'5'" });
        if (depth == 0) return leaf;
        var s = Str(depth - 1);
        var i = Int(depth - 1);
        var c = Char(depth - 1);
        return Gen.Choose(
            (leaf, 3),
            (from x in s from a in i select $"{x}[{a}]", 2),
            (from a in c from m in Gen.Element(new[] { "ToUpperInvariant", "ToLowerInvariant" }) select $"char.{m}({a})", 1));
    }

    private static IGen<string> Bool(int depth)
    {
        var s = Str(depth - 1);
        var c = Char(depth - 1);
        var classes = new[]
        {
            "IsAscii", "IsAsciiDigit", "IsAsciiLetter", "IsAsciiLetterLower", "IsAsciiLetterUpper", "IsAsciiLetterOrDigit", "IsAsciiHexDigit",
            "IsAsciiHexDigitLower", "IsAsciiHexDigitUpper", "IsWhiteSpace", "IsDigit", "IsLetter",
        };
        return Gen.Choose(
            (from a in c from m in Gen.Element(classes) select $"char.{m}({a})", 3),
            (from a in c from lo in c from hi in c select $"char.IsBetween({a}, {lo}, {hi})", 1),
            (from x in s from y in s select $"{x}.Equals({y}, StringComparison.Ordinal)", 1),
            (from x in Gen.Element(new[] { "s", "t", "null", "\"ab\"" }) from y in s select $"string.Equals({x}, {y})", 1),
            (from x in Gen.Element(new[] { "s", "t", "null" }) from y in Gen.Element(new[] { "s", "t", "\"a\"" }) select $"string.Equals({x}, {y}, StringComparison.Ordinal)", 1),
            (from x in s from y in s from op in Gen.Element(new[] { "<", "==", ">" }) select $"(string.CompareOrdinal({x}, {y}) {op} 0)", 1));
    }
}

/// <summary>
/// The differential oracle for <see cref="TextProgram"/>: the analyzer must admit the CLR's result (refute <c>r != v</c>),
/// refute an obligation (Precondition or CollectionBounds) exactly where the CLR threw, and, for an exact program, also
/// prove the CLR's result (not refute <c>r == v</c>).
/// </summary>
internal static class TvTextOracle
{
    private static readonly Lazy<ImmutableArray<MetadataReference>> References = new(() =>
    {
        var tpa = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        return tpa.Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p) is "System.Runtime.dll" or "System.Private.CoreLib.dll" or "netstandard.dll")
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToImmutableArray();
    });

    private sealed record Outcome(object? Value, string? Exception)
    {
        public bool Returned => Exception is null;
    }

    private static Outcome[]? Execute(TextProgram program, IReadOnlyList<TextInput> inputs)
    {
        var source = $$"""
            #nullable enable
            using System;
            namespace TvExec;
            public static class U
            {
                {{program.Signature("M")}} => {{program.Expr}};
            }
            """;
        var compilation = CSharpCompilation.Create(
            "TvTextExec" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source)],
            References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
        using var ms = new MemoryStream();
        if (!compilation.Emit(ms).Success)
        {
            return null;
        }

        var context = new AssemblyLoadContext("tvt", isCollectible: true);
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

    private static string BuildVerificationSource(TextProgram program, IReadOnlyList<TextInput> inputs, Outcome[] runs)
    {
        var sb = new StringBuilder();
        sb.AppendLine("#nullable enable");
        sb.AppendLine("using System;");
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

    private static int _programs, _cases, _undecided, _compileFailed;

    static TvTextOracle()
    {
        var path = Environment.GetEnvironmentVariable("VERIFIABLE_TV_STATS");
        if (!string.IsNullOrEmpty(path))
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
                File.AppendAllText(path, $"text: programs={_programs} cases={_cases} undecided(VER103)={_undecided} compileFailed={_compileFailed}{Environment.NewLine}");
        }
    }

    /// <summary>Null when the analyzer and the CLR agree, else a description of each disagreement.</summary>
    public static string? Check(TextProgram program, IReadOnlyList<TextInput> inputs)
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
                if (program.Exact && mine.Any(r => r.Kind == "Postcondition" && r.Reason == TvOracle.PinnedResult))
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

internal static class TvTextProperty
{
    public static Property Agrees(int inputsPerProgram = 4) =>
        Agrees(from program in TvTextGenerators.Program() from inputs in TvTextGenerators.Inputs(inputsPerProgram) select (program, inputs));

    public static Property AgreesOnParsing(int inputsPerProgram = 4) =>
        Agrees(from program in TvTextGenerators.ParseProgram() from inputs in TvTextGenerators.ParseInputs(inputsPerProgram) select (program, inputs));

    private static Property Agrees(IGen<(TextProgram program, IReadOnlyList<TextInput> inputs)> one)
    {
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

    private static void Check((TextProgram program, IReadOnlyList<TextInput> inputs) c)
    {
        var disagreement = TvTextOracle.Check(c.program, c.inputs);
        if (disagreement is not null)
        {
            throw new TranslationDisagreement(disagreement);
        }
    }

    private sealed class TranslationDisagreement(string message) : Exception(message);
}
