using System;
using System.Collections.Generic;
using System.Collections.Immutable;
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
/// One generated call to a generic helper (#228): <c>Same&lt;T&gt;(a, b)</c> (<c>EqualityComparer&lt;T&gt;.Default.Equals</c>),
/// <c>Eq&lt;T&gt;(a, b)</c> (<c>IEquatable&lt;T&gt;.Equals</c> on the receiver <c>a</c>) or <c>IsNull&lt;T&gt;(a)</c> (<c>a is null</c>),
/// with <c>T</c> given explicitly and the arguments as C# text.
/// </summary>
public sealed record GCall(string Op, string T, string A, string B)
{
    public string Render() => Op == "IsNull" ? $"IsNull<{T}>({A})" : $"{Op}<{T}>({A}, {B})";

    public override string ToString() => Render();
}

/// <summary>Generators of calls, over values the default comparer treats specially: NaN (of every payload), -0.0, null, scale, case.</summary>
internal static class TvGenericEqualityGenerators
{
    /// <summary>The types, their values, and whether <c>T : IEquatable&lt;T&gt;</c> holds.</summary>
    private static readonly (string T, bool Equatable, string[] Values)[] Types =
    [
        ("double", true, ["double.NaN", "-double.NaN", "-0.0", "0.0", "1.5", "double.PositiveInfinity", "double.NegativeInfinity"]),
        ("float", true, ["float.NaN", "-float.NaN", "-0.0f", "0.0f", "1.5f", "float.NegativeInfinity"]),
        ("Half", true, ["(Half)double.NaN", "(Half)(-0.0)", "(Half)0.0", "(Half)1.5", "(Half)double.PositiveInfinity"]),
        ("decimal", true, ["1.0m", "1.00m", "0m", "0.000m", "-1m", "decimal.MaxValue"]),
        ("int", true, ["0", "-1", "7", "int.MinValue"]),
        ("char", true, ["'a'", "'A'", "'\\0'"]),
        ("bool", true, ["true", "false"]),
        ("int?", false, ["null", "0", "5"]),
        ("double?", false, ["null", "double.NaN", "-0.0", "0.0"]),
        ("string", true, ["null!", "\"\"", "\"a\"", "\"A\"", "\"\\u00e9\"", "\"e\\u0301\""]),
        ("TvE", false, ["TvE.A", "TvE.B", "(TvE)5"]),
        ("TvPt", true, ["new TvPt(double.NaN, 1)", "new TvPt(-0.0, 1)", "new TvPt(0.0, 1)", "new TvPt(1.5, 2)"]),
        // A null for T = TvNm is passed to a parameter whose type says it is not null, which the analyzer refuses (#268), so
        // the null case of a class is the instantiation that allows it.
        ("TvNm", true, ["new TvNm(\"a\", double.NaN)", "new TvNm(\"a\", 0.0)", "new TvNm(null, -0.0)", "new TvNm(\"b\", 0.0)"]),
        ("TvNm?", true, ["null", "new TvNm(\"a\", double.NaN)", "new TvNm(null, -0.0)", "new TvNm(\"b\", 0.0)"]),
    ];

    private static IGen<GCall> Call() =>
        from type in Gen.Element(Types)
        from op in Gen.Element(type.Equatable ? new[] { "Same", "Same", "Eq", "IsNull" } : new[] { "Same", "Same", "IsNull" })
        from a in Gen.Element(type.Values)
        from b in Gen.Element(type.Values)
        select new GCall(op, type.T, a, b);

    public static IGen<IReadOnlyList<GCall>> Calls(int count) =>
        Call().ListOf().WithCount(count).Select(l => (IReadOnlyList<GCall>)l.ToList());
}

/// <summary>
/// The oracle: runs each call on the CLR, then asks the analyzer to prove the CLR's answer and refute the other one, and
/// to refute the receiver's obligation exactly where <c>Eq</c> threw <c>NullReferenceException</c>.
/// </summary>
internal static class TvGenericEqualityOracle
{
    private const string Declarations = """
        public enum TvE { A, B }
        public readonly record struct TvPt(double X, int Y);
        public sealed record TvNm(string? S, double D);
        """;

    private static readonly Lazy<ImmutableArray<MetadataReference>> ExecReferences = new(() =>
    {
        var tpa = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        return tpa.Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p) is "System.Runtime.dll" or "System.Private.CoreLib.dll" or "netstandard.dll")
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToImmutableArray();
    });

    /// <summary>What the CLR did: "true", "false", or the name of the exception thrown. Null when the source does not compile.</summary>
    private static string[]? Execute(IReadOnlyList<GCall> calls)
    {
        var sb = new StringBuilder();
        sb.AppendLine("#nullable enable");
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine("namespace TvExec;");
        sb.AppendLine(Declarations);
        sb.AppendLine("public static class U");
        sb.AppendLine("{");
        sb.AppendLine("    static bool Same<T>(T a, T b) => EqualityComparer<T>.Default.Equals(a, b);");
        sb.AppendLine("    static bool Eq<T>(T a, T b) where T : IEquatable<T>? => a.Equals(b);");
        sb.AppendLine("    static bool IsNull<T>(T a) => a is null;");
        for (var i = 0; i < calls.Count; i++)
        {
            sb.Append("    public static bool M").Append(i).Append("() => ").Append(calls[i].Render()).AppendLine(";");
        }

        sb.AppendLine("}");
        var compilation = CSharpCompilation.Create(
            "TvExec" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(sb.ToString())],
            ExecReferences.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
        using var ms = new MemoryStream();
        if (!compilation.Emit(ms).Success)
        {
            return null;
        }

        var context = new AssemblyLoadContext("tv-generic", isCollectible: true);
        try
        {
            ms.Position = 0;
            var u = context.LoadFromStream(ms).GetType("TvExec.U")!;
            return calls.Select((_, i) =>
            {
                try
                {
                    return (bool)u.GetMethod($"M{i}")!.Invoke(null, null)! ? "true" : "false";
                }
                catch (TargetInvocationException ex)
                {
                    return ex.InnerException!.GetType().Name;
                }
            }).ToArray();
        }
        finally
        {
            context.Unload();
        }
    }

    private static string VerificationSource(IReadOnlyList<GCall> calls, string[] runs)
    {
        var sb = new StringBuilder();
        sb.AppendLine("#nullable enable");
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine("using Verifiable.Contracts;");
        sb.AppendLine("namespace TvCheck;");
        sb.AppendLine(Declarations);
        sb.AppendLine("[Verifiable]");
        sb.AppendLine("public static class V");
        sb.AppendLine("{");
        sb.AppendLine("    internal static bool Same<T>(T a, T b) => EqualityComparer<T>.Default.Equals(a, b);");
        // `IEquatable<T>?`: Eq is called with T = TvNm?, and a constraint that says T is not nullable makes the analyzer refuse
        // a nullable type argument for it (#268), as C# warns (CS8631).
        sb.AppendLine("    internal static bool Eq<T>(T a, T b) where T : IEquatable<T>? { Spec.Requires(a is not null); return a.Equals(b); }");
        sb.AppendLine("    internal static bool IsNull<T>(T a) => a is null;");
        for (var i = 0; i < calls.Count; i++)
        {
            sb.Append("    public static bool M").Append(i).AppendLine("()");
            sb.AppendLine("    {");
            if (runs[i] is "true" or "false")
            {
                sb.Append("        Spec.Ensures<bool>(r => r == ").Append(runs[i]).Append(", \"").Append(TvOracle.PinnedResult).AppendLine("\");");
                sb.Append("        Spec.Ensures<bool>(r => r != ").Append(runs[i]).Append(", \"").Append(TvOracle.WrongResult).AppendLine("\");");
            }

            sb.Append("        return ").Append(calls[i].Render()).AppendLine(";");
            sb.AppendLine("    }");
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>Null when the analyzer and the CLR agree, else a description of each disagreement.</summary>
    public static string? Check(IReadOnlyList<GCall> calls)
    {
        var runs = Execute(calls);
        if (runs is null)
        {
            return "The generated calls do not compile: " + string.Join("; ", calls);
        }

        var source = VerificationSource(calls, runs);
        var (refutations, problems) = TvOracle.Analyze(source);
        var errors = new List<string>(problems);
        errors.AddRange(refutations.Where(r => !r.Method.StartsWith('M')).Select(r => $"unexpected refutation in {r.Method}: {r.Kind} {r.Reason}"));
        for (var i = 0; i < calls.Count; i++)
        {
            var mine = refutations.Where(r => r.Method == $"M{i}").ToList();
            var where = $"M{i} ({calls[i]}; CLR {runs[i]})";
            if (runs[i] is "true" or "false")
            {
                if (mine.Any(r => r.Kind == "Postcondition" && r.Reason == TvOracle.PinnedResult))
                    errors.Add($"{where}: the analyzer refuted the result the CLR returned.");
                if (!mine.Any(r => r.Kind == "Postcondition" && r.Reason == TvOracle.WrongResult))
                    errors.Add($"{where}: the analyzer did not refute the other result.");
                errors.AddRange(mine.Where(r => r.Kind != "Postcondition").Select(r => $"{where}: unexpected refuted {r.Kind} obligation."));
            }
            else if (runs[i] != nameof(NullReferenceException) || !mine.Any(r => r.Kind != "Postcondition"))
            {
                errors.Add($"{where}: the CLR threw, and the analyzer refuted no obligation for it.");
            }
        }

        return errors.Count == 0 ? null : string.Join(Environment.NewLine, errors) + Environment.NewLine + "Verification source:" + Environment.NewLine + source;
    }
}

internal static class TvGenericEqualityProperty
{
    public static Property Agrees(int callsPerProgram = 6)
    {
        var one = TvGenericEqualityGenerators.Calls(callsPerProgram);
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

    private static void Check(IReadOnlyList<GCall> calls)
    {
        if (TvGenericEqualityOracle.Check(calls) is { } disagreement)
        {
            throw new TranslationDisagreement(disagreement);
        }
    }

    private sealed class TranslationDisagreement(string message) : Exception(message);
}
