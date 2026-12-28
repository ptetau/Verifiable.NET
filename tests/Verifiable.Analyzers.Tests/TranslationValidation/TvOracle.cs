using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers.Tests.TranslationValidation;

/// <summary>What one run of a generated method did.</summary>
public sealed record TvOutcome(long? Value, string? Exception)
{
    public bool Returned => Exception is null;
    public override string ToString() => Returned ? $"returned {Value}" : $"threw {Exception}";
}

/// <summary>A VER102 the analyzer reported, read from its agent JSON block.</summary>
public sealed record TvRefutation(string Method, string Kind, string? Reason, string? Contract = null);

/// <summary>
/// The differential oracle. It runs a generated method on the CLR to get the real answer, then asks the analyzer to
/// verify the same method with the inputs pinned by <c>Spec.Requires</c>, and compares the two.
/// </summary>
internal static partial class TvOracle
{
    private static int _setAside;

    /// <summary>How many programs were set aside because the analyzer refused a lifted <c>int?</c> operator.</summary>
    public static int SetAside => Volatile.Read(ref _setAside);

    private static int _recordPrograms, _refused;

    /// <summary>How many programs with records were checked.</summary>
    public static int RecordPrograms => Volatile.Read(ref _recordPrograms);

    /// <summary>How many of them the analyzer refused with VER101 (all of them were expected to be).</summary>
    public static int Refused => Volatile.Read(ref _refused);

    private static readonly object ReportLock = new();

    /// <summary>With VERIFIABLE_TV_REPORT set to a file path, appends one line per record program (for counting a big run).</summary>
    internal static void ReportLine(string what) => Report(what);

    private static void Report(string what)
    {
        var path = Environment.GetEnvironmentVariable("VERIFIABLE_TV_REPORT");
        if (!string.IsNullOrEmpty(path))
        {
            lock (ReportLock)
            {
                File.AppendAllText(path, what + Environment.NewLine);
            }
        }
    }

    /// <summary>Set by <see cref="Check"/> when it returned without a verdict (the program did not compile, or the analyzer refused it); read by <see cref="TvSetAside"/>.</summary>
    [ThreadStatic]
    internal static bool SetAsideByCheck;

    public const string PinnedResult = "pinned result";
    public const string WrongResult = "wrong result";

    private static readonly Lazy<ImmutableArray<MetadataReference>> ExecReferences = new(() =>
    {
        var tpa = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        return tpa.Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p) is "System.Runtime.dll" or "System.Private.CoreLib.dll" or "netstandard.dll")
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToImmutableArray();
    });

    /// <summary>
    /// Compiles the method twice into one assembly, once as written (unchecked, like a default C# build) and once inside
    /// a <c>checked</c> block, and runs both on each input. Returns null when the method does not compile (for example
    /// a constant that overflows or a constant division by zero, which the C# compiler rejects).
    /// </summary>
    public static (TvOutcome Unchecked, TvOutcome Checked)[]? Execute(TvProgram program, IReadOnlyList<TvInput> inputs)
    {
        // #244: in a 32-bit process a program written with nint is compiled and run as written, so nint is the CLR's own 32-bit native
        // int; the verdict it is compared with is the analyzer's x86 one. A 64-bit process keeps the rewrite to int / long.
        var real = RunsRealNint(program);
        var t = real ? program.RenderType : program.Type;
        // The JIT of .NET 8 to 11 folds a rotate of two constants wrongly (dotnet/runtime#135814: `x / int.RotateLeft(-2147483647, -1)` gives
        // -1 instead of 2), and the analyzer refuses such a rotate (VER101). The generated programs can still contain one, and the oracle
        // needs C#'s meaning, so a program with a bit utility is run unoptimized (and a verification that is refused is set aside).
        var noOpt = TvTree.Contains<TvBitOp>(program) ? "[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoOptimization)] " : "";
        var source = $$"""
            using System;
            using System.Numerics;
            namespace TvExec;
            {{program.RenderDeclarations("")}}
            public static class U
            {
                {{noOpt}}{{program.Signature("M", t)}}
                {
            {{program.RenderBody("        ", t)}}
                }
            }
            public static class C
            {
                {{noOpt}}{{program.Signature("M", t)}}
                {
                    checked
                    {
            {{program.RenderBody("            ", t)}}
                    }
                }
            }
            """;

        var compilation = CSharpCompilation.Create(
            "TvExec" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source)],
            ExecReferences.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, platform: real ? program.Platform : Platform.AnyCpu));

        using var ms = new MemoryStream();
        var emit = compilation.Emit(ms);
        if (!emit.Success)
        {
            return null;
        }

        var context = new AssemblyLoadContext("tv", isCollectible: true);
        try
        {
            ms.Position = 0;
            var asm = context.LoadFromStream(ms);
            var u = asm.GetType("TvExec.U")!.GetMethod("M")!;
            var c = asm.GetType("TvExec.C")!.GetMethod("M")!;
            var outcomes = inputs.Select(i => (Run(u, program, i, real), Run(c, program, i, real))).ToArray();
            if (real)
            {
                Interlocked.Increment(ref _realNintPrograms);
            }

            return outcomes;
        }
        finally
        {
            context.Unload();
        }
    }

    private static int _realNintPrograms;

    /// <summary>How many generated nint programs ran unrewritten with real nint in this process (always 0 in a 64-bit one).</summary>
    internal static int RealNintPrograms => Volatile.Read(ref _realNintPrograms);

    /// <summary>
    /// Whether <paramref name="program"/> runs with real nint: a 32-bit process runs an <c>Int</c> (x86 or AnyCPU) program as
    /// written. Its <c>Long</c> (x64) programs and the 64-bit leg of an AnyCPU one cannot run here and keep the rewrite to long.
    /// </summary>
    internal static bool RunsRealNint(TvProgram program) =>
        !Environment.Is64BitProcess && program.Native != TvNative.None && program.Type == TvType.Int;

    private static TvOutcome Run(MethodInfo m, TvProgram p, TvInput input, bool real)
    {
        try
        {
            var r = m.Invoke(null, input.Box(p, real));
            return new TvOutcome(r is nint n ? n : Convert.ToInt64(r, System.Globalization.CultureInfo.InvariantCulture), null);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is DivideByZeroException)
        {
            return new TvOutcome(null, "DivideByZeroException");
        }
        catch (TargetInvocationException ex) when (ex.InnerException is OverflowException)
        {
            return new TvOutcome(null, "OverflowException");
        }
        catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException)
        {
            // "Nullable object must have a value": Value or (int)n on a null int?. The analyzer reports it as a
            // Precondition obligation ("Nullable must have a value ...").
            return new TvOutcome(null, "InvalidOperationException");
        }
    }

    /// <summary>One pinned copy of the method to verify, with what the CLR did on its inputs.</summary>
    public sealed record Case(TvInput Input, TvOutcome Unchecked, TvOutcome Checked);

    /// <summary>
    /// Whether the analyzer's value for the method is compared with the CLR's. It is, unless overflow must not happen
    /// (the default and <c>[CheckedArithmetic]</c>) and the CLR's checked run overflowed in the default mode: the
    /// analyzer then rejects the method and its integer is exact rather than wrapped, so there is no value to compare.
    /// Under <c>[CheckedArithmetic]</c> bit-vectors wrap, so the values still agree.
    /// </summary>
    private static bool CompareValue(TvProgram program, Case c) =>
        c.Unchecked.Returned && !ExactIntegersDiverge(program, c);

    /// <summary>
    /// In the default mode an integer that overflowed stays exact in the analyzer's model, while the CLR's unchecked
    /// run wrapped it. Past the first overflow the two differ, so only the Overflow refutation itself is compared.
    /// </summary>
    private static bool ExactIntegersDiverge(TvProgram program, Case c) =>
        program.Arithmetic == TvArith.Default && c.Checked.Exception == "OverflowException";

    /// <summary>The verification source: one method per case, inputs pinned, result claimed and denied.</summary>
    public static string BuildVerificationSource(TvProgram program, IReadOnlyList<Case> cases)
    {
        var t = program.RenderType;
        var sb = new StringBuilder();
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Numerics;");
        sb.AppendLine("using Verifiable.Contracts;");
        sb.AppendLine("namespace TvCheck;");
        sb.Append(program.RenderDeclarations(""));
        sb.AppendLine("[Verifiable]");
        if (program.Arithmetic == TvArith.Checked)
        {
            sb.AppendLine("[CheckedArithmetic]");
        }
        else if (program.Arithmetic == TvArith.Unchecked)
        {
            sb.AppendLine("[UncheckedArithmetic]");
        }

        sb.AppendLine("public static class V");
        sb.AppendLine("{");
        for (var i = 0; i < cases.Count; i++)
        {
            var c = cases[i];
            sb.Append("    ").AppendLine(program.Signature($"M{i}", t));
            sb.AppendLine("    {");
            sb.Append("        Spec.Requires(").Append(c.Input.RenderPin(program)).AppendLine(", \"pinned inputs\");");
            if (CompareValue(program, c))
            {
                // A nint result is compared as a long: the literal (nint)v of a 64-bit value would itself wrap in a 32-bit process.
                var lit = program.Native == TvNative.None ? TvSyntax.Literal(c.Unchecked.Value!.Value, t) : TvSyntax.Literal(c.Unchecked.Value!.Value, TvType.Long);
                var r = program.Native == TvNative.None ? "r" : "(long)r";
                sb.Append("        Spec.Ensures<").Append(TvSyntax.TypeName(t)).Append(">(r => ").Append(r).Append(" == ").Append(lit)
                    .Append(", \"").Append(PinnedResult).AppendLine("\");");
                sb.Append("        Spec.Ensures<").Append(TvSyntax.TypeName(t)).Append(">(r => ").Append(r).Append(" != ").Append(lit)
                    .Append(", \"").Append(WrongResult).AppendLine("\");");
            }

            sb.Append(program.RenderBody("        ", t));
            sb.AppendLine("    }");
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    internal static readonly Regex UndecidedMethod = new(
        @"^VER103: Z3 returned Unknown for V\.M(?<i>\d+):", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Dictionary<string, string> AgentProps = new() { ["build_property.VerifiableAgent"] = "1" };

    private static readonly Regex AgentJson = new(
        "<verifiable-counterexample>(?<json>\\{.*\\})</verifiable-counterexample>",
        RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>
    /// Runs the analyzer on the verification source. Returns the VER102s, and a list of problems that are not
    /// verdicts at all (analyzer crash, unsupported construct, undecided or contradictory premises, compile errors).
    /// </summary>
    public static (List<TvRefutation> Refutations, List<string> Problems) Analyze(string source) =>
        Analyze(source, new VerifiableSmtAnalyzer());

    public static (List<TvRefutation> Refutations, List<string> Problems) Analyze(
        string source, params Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer[] analyzers) =>
        Analyze(source, Platform.AnyCpu, analyzers);

    /// <summary>As <see cref="Analyze(string)"/>, for an assembly built for <paramref name="platform"/> (it pins the width of <c>nint</c>).</summary>
    public static (List<TvRefutation> Refutations, List<string> Problems) Analyze(
        string source, Platform platform, params Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer[] analyzers)
    {
        var diags = AnalyzerTestHarness.AnalyzeOnPlatformAsync(source, platform, AgentProps, analyzers)
            .GetAwaiter().GetResult();
        return Read(diags);
    }

    /// <summary>As <see cref="Analyze(string)"/>, for a caller compiled against other assemblies (the cross-assembly suite, #229).</summary>
    public static (List<TvRefutation> Refutations, List<string> Problems) AnalyzeWithReferences(
        string source, IEnumerable<MetadataReference> references, params Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer[] analyzers) =>
        Read(AnalyzerTestHarness.AnalyzeWithSnapshotReferencesAsync(source, references, AgentProps, analyzers).GetAwaiter().GetResult());

    private static (List<TvRefutation> Refutations, List<string> Problems) Read(ImmutableArray<Diagnostic> diags)
    {
        var refutations = new List<TvRefutation>();
        var problems = new List<string>();
        foreach (var d in diags)
        {
            if (d.Id == "VER102")
            {
                var m = AgentJson.Match(d.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
                if (!m.Success)
                {
                    problems.Add("VER102 without an agent JSON block: " + FirstLine(d));
                    continue;
                }

                using var doc = JsonDocument.Parse(m.Groups["json"].Value);
                var root = doc.RootElement;
                var symbol = root.GetProperty("symbol").GetString() ?? "";
                var kind = root.GetProperty("kind").GetString() ?? "";
                var reason = root.TryGetProperty("reason", out var r) ? r.GetString() : null;
                var contract = root.TryGetProperty("contract", out var c) ? c.GetString() : null;
                refutations.Add(new TvRefutation(symbol.Split('.').Last(), kind, reason, contract));
            }
            // VER106 stops a build but, like an unknown VER103, is no verdict on the values, which are compared as before.
            else if (!string.Equals(d.Id, "VER106", StringComparison.Ordinal) &&
                     (d.Severity == DiagnosticSeverity.Error || d.Id is "AD0001" or "VER101" or "VER103" or "VER104" or "VER105"))
            {
                problems.Add($"{d.Id}: {FirstLine(d)}");
            }
        }

        return (refutations, problems);
    }

    private static string FirstLine(Diagnostic d)
    {
        var msg = d.GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        var nl = msg.IndexOf('\n');
        return nl < 0 ? msg : msg[..nl];
    }

    /// <summary>
    /// The whole differential check for one program. Returns null when the analyzer and the CLR agree, else a
    /// description of each disagreement.
    /// </summary>
    /// <remarks>
    /// What counts as agreement depends on the arithmetic mode. Where overflow must not happen (the default and
    /// <c>[CheckedArithmetic]</c>), the analyzer must refute an Overflow obligation exactly when the CLR's
    /// <c>checked</c> run threw. Under <c>[UncheckedArithmetic]</c> integers wrap as in a default C# build, so the
    /// values must agree even on overflowing inputs, and an Overflow obligation is refuted only where the CLR throws
    /// even unchecked (<c>MinValue / -1</c>, <c>Math.Abs(MinValue)</c>).
    /// </remarks>
    public static string? Check(TvProgram program, IReadOnlyList<TvInput> inputs)
    {
        var runs = Execute(program, inputs);
        if (runs is null)
        {
            SetAsideByCheck = true;
            return null;
        }

        var cases = new List<Case>();
        for (var i = 0; i < inputs.Count; i++)
        {
            var (u, c) = runs[i];
            cases.Add(new Case(inputs[i], u, c));
        }

        if (cases.Count == 0)
        {
            return null;
        }

        if (program.Native == TvNative.AnyCpu)
        {
            return CheckAtBothWidths(program, inputs, cases);
        }

        var source = BuildVerificationSource(program, cases);
        if (program.RecordTypes.Length > 0) Report("start " + program);

        var (refutations, problems) = Analyze(source, program.Platform, new VerifiableSmtAnalyzer());

        // A rotate of two constants is refused (VER101, dotnet/runtime#135814): there is no verdict to compare.
        if (problems.Any(p => p.Contains("dotnet/runtime#135814", StringComparison.Ordinal)))
        {
            SetAsideByCheck = true;
            return null;
        }

        // Lifted arithmetic on int? (n + m) is refused with VER101 ("Unsupported lifted operator"), a gap in what the
        // analyzer accepts and not a wrong verdict. A program the generator marked as using it is set aside, which is
        // what the property says about a construct the analyzer does not support. Any other VER101 stays a problem.
        if (program.Nullables && TvTree.Contains<TvNBin>(program) &&
            problems.Any(p => p.StartsWith("VER101", StringComparison.Ordinal) && p.Contains("Unsupported lifted operator", StringComparison.Ordinal)))
        {
            Interlocked.Increment(ref _setAside);
            SetAsideByCheck = true;
            return null;
        }

        // A record shape the structural gate refuses (unsealed record, hand-written Equals) must come back as VER101, never as
        // a proof. Where the analyzer does refuse, there is no verdict to compare. A VER101 on a plain program stays a problem.
        if (program.RecordTypes.Length > 0)
        {
            Interlocked.Increment(ref _recordPrograms);
            var refused = program.ExpectsRefusal && problems.Any(p => p.StartsWith("VER101", StringComparison.Ordinal));
            Report((refused ? "refused" : "checked") + " " + program);
            if (refused)
            {
                Interlocked.Increment(ref _refused);
                return null;
            }
        }

        // An "unknown" from Z3 (VER103) is never a wrong verdict. Z3 is weak at some facts about bits (int2bv and bv2int),
        // and on a busy CI runner even a small query can pass the wall-clock limit (a Windows run timed out on whether
        // "ba" is null). So a case whose method it could not decide is set aside, whatever the program: every other case
        // must still agree with the CLR.
        var undecided = new HashSet<int>();
        {
            foreach (var problem in problems.ToList())
            {
                var m = UndecidedMethod.Match(problem);
                if (m.Success)
                {
                    undecided.Add(int.Parse(m.Groups["i"].Value, System.Globalization.CultureInfo.InvariantCulture));
                    problems.Remove(problem);
                }
            }
        }

        // A record shape the gate does not model (a hand-written Equals) may be answered not with VER101 but by treating the
        // call as unknown. That is sound as long as nothing false is proved, so only the "never prove a wrong claim" direction
        // is checked there: a refutation the CLR run does not bear out is imprecision, not a wrong verdict.
        var lenient = program.ExpectsRefusal;
        var errors = new List<string>(problems);
        for (var i = 0; i < cases.Count; i++)
        {
            if (undecided.Contains(i))
            {
                continue;
            }

            var c = cases[i];
            var mine = refutations.Where(r => r.Method == $"M{i}").ToList();
            var diverge = ExactIntegersDiverge(program, c);
            var expectDbz = c.Unchecked.Exception == "DivideByZeroException" && !diverge;
            var overflowFails = program.Arithmetic != TvArith.Unchecked;
            var expectOverflow = (overflowFails ? c.Checked : c.Unchecked).Exception == "OverflowException";
            var where = $"M{i} ({c.Input}; CLR unchecked {c.Unchecked}, checked {c.Checked})";

            if (CompareValue(program, c))
            {
                if (!lenient && mine.Any(r => r.Kind == "Postcondition" && r.Reason == PinnedResult))
                    errors.Add($"{where}: the analyzer refuted r == {c.Unchecked.Value}, which the CLR returned.");
                if (!mine.Any(r => r.Kind == "Postcondition" && r.Reason == WrongResult))
                    errors.Add($"{where}: the analyzer did not refute r != {c.Unchecked.Value}, but the CLR returned it.");
            }
            else if (!diverge && c.Unchecked.Exception is not (null or "DivideByZeroException" or "OverflowException" or "InvalidOperationException"))
            {
                errors.Add($"{where}: unexpected exception.");
            }

            var dbz = mine.Any(r => r.Kind == "DivisionByZero");
            var overflow = mine.Any(r => r.Kind == "Overflow");
            if (expectDbz && !dbz)
                errors.Add($"{where}: the CLR divided by zero, but the analyzer did not refute a DivisionByZero obligation.");
            if (expectOverflow && !overflow)
                errors.Add($"{where}: {(overflowFails ? "checked" : "unchecked")} execution overflowed, but the analyzer did not refute an Overflow obligation.");

            // After a throw the rest of the method never runs, but the analyzer still checks it: it does not assume
            // that a refuted obligation held. So extra refutations are only wrong when the method returned.
            if (!lenient && c.Unchecked.Returned && dbz && !diverge)
                errors.Add($"{where}: the analyzer refuted a DivisionByZero obligation, but no divisor was zero.");
            if (!lenient && (overflowFails ? c.Checked : c.Unchecked).Returned && overflow)
                errors.Add($"{where}: the analyzer refuted an Overflow obligation, but {(overflowFails ? "checked" : "unchecked")} execution did not overflow.");

            // A null int? is dereferenced exactly when the CLR threw InvalidOperationException. Where the run the mode
            // goes by overflowed first, the exact integers of the default mode may have gone another way, so only the
            // refutation itself is skipped there.
            var relevant = overflowFails ? c.Checked : c.Unchecked;
            var pre = mine.Any(r => r.Kind == "Precondition");
            if (program.Nullables)
            {
                if (relevant.Exception == "InvalidOperationException" && !pre)
                    errors.Add($"{where}: the CLR dereferenced a null int?, but the analyzer did not refute a Precondition (HasValue) obligation.");
                if (!lenient && relevant.Returned && pre)
                    errors.Add($"{where}: the analyzer refuted a Precondition (HasValue) obligation, but no null int? was dereferenced.");
            }

            foreach (var other in mine.Where(r => r.Kind is not ("Postcondition" or "DivisionByZero" or "Overflow") && !(program.Nullables && r.Kind == "Precondition")))
                errors.Add($"{where}: unexpected refuted {other.Kind} obligation.");
        }

        return errors.Count == 0
            ? null
            : string.Join(Environment.NewLine, errors) + Environment.NewLine + "Verification source:" + Environment.NewLine + source;
    }
}

/// <summary>Looks inside a generated program for a kind of node.</summary>
internal static class TvTree
{
    public static bool Contains<T>(object? node)
    {
        switch (node)
        {
            case null:
                return false;
            case T:
                return true;
            case string:
                return false;
            case System.Collections.IEnumerable items:
                return items.Cast<object?>().Any(Contains<T>);
        }

        if (node.GetType().Namespace != typeof(TvTree).Namespace)
        {
            return false;
        }

        return node.GetType()
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0 && p.Name is not ("EqualityContract" or "Records"))
            .Any(p => Contains<T>(p.GetValue(node)));
    }
}
