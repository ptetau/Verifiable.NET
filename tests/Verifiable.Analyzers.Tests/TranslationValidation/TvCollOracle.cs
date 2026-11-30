using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers.Tests.TranslationValidation;

/// <summary>
/// The differential oracle for collection programs. The CLR runs the method on each input, and the analyzer verifies the same
/// method with the inputs (and the contents of the collection parameters) pinned. The analyzer must refute the result the
/// CLR did not return, and must refute a collection obligation (an index or key out of range, a null receiver, a
/// default array, a duplicate key) exactly when the CLR threw.
/// </summary>
internal static class TvCollOracle
{
    private static int _programs, _cases, _proved, _refutedThrows, _refused, _undecided, _notCompiled, _imprecise;

    public static int Programs => Volatile.Read(ref _programs);
    public static int Cases => Volatile.Read(ref _cases);
    public static int Proved => Volatile.Read(ref _proved);
    public static int RefutedThrows => Volatile.Read(ref _refutedThrows);
    public static int Refused => Volatile.Read(ref _refused);
    public static int Undecided => Volatile.Read(ref _undecided);
    public static int NotCompiled => Volatile.Read(ref _notCompiled);
    public static int Imprecise => Volatile.Read(ref _imprecise);

    private static readonly System.Text.RegularExpressions.Regex UndecidedMethod = new(
        @"^VER103: Z3 returned (Unknown|Error) for V\.M(?<i>\d+):", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly object ReportLock = new();

    /// <summary>With VERIFIABLE_TV_REPORT set to a file path, appends one line per program (for counting a big run).</summary>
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

    private static readonly Lazy<ImmutableArray<MetadataReference>> ExecReferences = new(() =>
    {
        var tpa = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        var wanted = new[]
        {
            "System.Runtime.dll", "System.Private.CoreLib.dll", "netstandard.dll", "System.Collections.Immutable.dll",
            "System.Linq.dll", "System.Collections.dll"
        };
        return tpa.Split(Path.PathSeparator)
            .Where(p => wanted.Contains(Path.GetFileName(p)))
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToImmutableArray();
    });

    /// <summary>Runs the method on each input. Returns null when it does not compile.</summary>
    public static TvOutcome[]? Execute(TvCollProgram program, IReadOnlyList<TvCollInput> inputs)
    {
        var source = $$"""
            {{TvCollProgram.Usings}}
            namespace TvExec;
            {{program.RenderDeclarations()}}
            public static class U
            {
                {{program.Signature("M")}}
                {
            {{program.RenderBody("        ")}}
                }
            }
            """;

        var compilation = CSharpCompilation.Create(
            "TvCollExec" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview))],
            ExecReferences.Value,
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
            return inputs.Select(i => Run(m, program, i)).ToArray();
        }
        finally
        {
            context.Unload();
        }
    }

    private static TvOutcome Run(MethodInfo m, TvCollProgram p, TvCollInput input)
    {
        var args = new List<object?> { input.X, input.Y, input.B };
        for (var i = 0; i < p.Params.Length; i++)
        {
            args.Add(input.Args[i].Build(p.Params[i]));
        }

        try
        {
            return new TvOutcome(Convert.ToInt64(m.Invoke(null, args.ToArray()), System.Globalization.CultureInfo.InvariantCulture), null);
        }
        catch (TargetInvocationException ex)
        {
            return new TvOutcome(null, ex.InnerException!.GetType().Name);
        }
    }

    private static string Literal(long v) => v < 0 ? $"({v})" : v.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static string BuildVerificationSource(TvCollProgram program, IReadOnlyList<TvCollInput> inputs, IReadOnlyList<TvOutcome> outcomes)
    {
        var sb = new StringBuilder();
        sb.Append(TvCollProgram.Usings);
        sb.AppendLine("using Verifiable.Contracts;");
        sb.AppendLine("namespace TvCheck;");
        sb.Append(program.RenderDeclarations());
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
        for (var i = 0; i < inputs.Count; i++)
        {
            var input = inputs[i];
            var pin = new List<string> { $"x == {Literal(input.X)}", $"y == {Literal(input.Y)}", input.B ? "b" : "!b" };
            for (var j = 0; j < program.Params.Length; j++)
            {
                pin.Add(input.Args[j].Pin(program.Params[j]));
            }

            sb.Append("    ").AppendLine(program.Signature($"M{i}"));
            sb.AppendLine("    {");
            sb.Append("        Spec.Requires(").Append(string.Join(" && ", pin)).AppendLine(", \"pinned inputs\");");
            if (outcomes[i].Returned)
            {
                var lit = Literal(outcomes[i].Value!.Value);
                sb.Append("        Spec.Ensures<int>(r => r == ").Append(lit).Append(", \"").Append(TvOracle.PinnedResult).AppendLine("\");");
                sb.Append("        Spec.Ensures<int>(r => r != ").Append(lit).Append(", \"").Append(TvOracle.WrongResult).AppendLine("\");");
            }

            sb.Append(program.RenderBody("        "));
            sb.AppendLine("    }");
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>The refutation kinds that a run's exception may show up as.</summary>
    private static bool RightKind(string exception, string kind) =>
        exception switch
        {
            // A null receiver is a Precondition obligation; a default array is a CollectionBounds one.
            "NullReferenceException" or "InvalidOperationException" or "ArgumentNullException" => kind is "Precondition" or "CollectionBounds",
            _ => kind == "CollectionBounds"
        };

    /// <summary>Null when the analyzer and the CLR agree, else a description of each disagreement.</summary>
    public static string? Check(TvCollProgram program, IReadOnlyList<TvCollInput> inputs)
    {
        var outcomes = Execute(program, inputs);
        if (outcomes is null)
        {
            Interlocked.Increment(ref _notCompiled);
            Report("coll not-compiled " + program);
            return null;
        }

        Interlocked.Increment(ref _programs);
        var source = BuildVerificationSource(program, inputs, outcomes);
        var (refutations, problems) = TvOracle.Analyze(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());

        // A construct the analyzer refuses (VER101, with the gatekeeper's VER006) is a refusal, never a proof. For a program the
        // generator marked as one, there is nothing more to compare. For any other program it is a shape the analyzer was
        // expected to accept, so it stays a problem.
        var lenient = program.Lenient();

        // The analyzer treats a set's Remove and a conditional collection (whose branch it cannot always decide) loosely, so it may
        // refute an obligation of a branch that is not taken. That is imprecision (sound), counted and not an error.
        var looseObligations = lenient || TvTree.Contains<TvCollCond>(program) || program.ToString().Contains("ImmutableHashSet", StringComparison.Ordinal) || program.ToString().Contains(".Remove(", StringComparison.Ordinal);
        if (program.ExpectsRefusal() && problems.Any(p => p.StartsWith("VER101", StringComparison.Ordinal) || p.StartsWith("VER006", StringComparison.Ordinal)))
        {
            Interlocked.Increment(ref _refused);
            Report("coll refused " + program);
            return null;
        }

        // Z3 answering "unknown" or rejecting the query (VER103) says nothing either way: the case is set aside.
        var undecided = new HashSet<int>();
        foreach (var problem in problems.ToList())
        {
            var m = UndecidedMethod.Match(problem);
            if (m.Success)
            {
                undecided.Add(int.Parse(m.Groups["i"].Value, System.Globalization.CultureInfo.InvariantCulture));
                problems.Remove(problem);
            }
        }

        // VER105: the premises of a method contradict, so its proofs are vacuous. After an obligation that always fails (an index
        // that is always out of range) that is expected, and the CLR threw. Where the CLR returned, it is a wrong verdict.
        var vacuous = new HashSet<int>();
        foreach (var problem in problems.ToList())
        {
            var m = System.Text.RegularExpressions.Regex.Match(problem, @"^VER105: Premises of V\.M(?<i>\d+) ");
            if (m.Success)
            {
                vacuous.Add(int.Parse(m.Groups["i"].Value, System.Globalization.CultureInfo.InvariantCulture));
                problems.Remove(problem);
            }
        }

        // A shape the analyzer was expected to accept but refused is a gap to fix in the generator; there is no verdict to compare.
        if (problems.Count > 0)
        {
            return string.Join(Environment.NewLine, problems) + Environment.NewLine + "Verification source:" + Environment.NewLine + source;
        }

        var errors = new List<string>(problems);
        int proved = 0, refutedThrows = 0, imprecise = 0;
        for (var i = 0; i < inputs.Count; i++)
        {
            Interlocked.Increment(ref _cases);
            if (undecided.Contains(i))
            {
                Interlocked.Increment(ref _undecided);
                continue;
            }

            var o = outcomes[i];
            var mine = refutations.Where(r => r.Method == $"M{i}").ToList();
            // ImmutableDictionary.Add of a key that is already there with the same value does not throw, but the analyzer asks for the
            // key to be absent: sound, and a known imprecision.
            var allObligations = mine.Where(r => r.Kind != "Postcondition").ToList();
            var obligations = o.Returned
                ? allObligations.Where(r => !(r.Contract?.StartsWith("Key not already present", StringComparison.Ordinal) ?? false)).ToList()
                : allObligations;
            var where = $"M{i} ({inputs[i]}; CLR {o})";
            if (o.Returned)
            {
                var pinnedRefuted = mine.Any(r => r.Kind == "Postcondition" && r.Reason == TvOracle.PinnedResult);
                var wrongRefuted = mine.Any(r => r.Kind == "Postcondition" && r.Reason == TvOracle.WrongResult);
                if (!wrongRefuted)
                    errors.Add($"{where}: UNSOUND: the analyzer proved r != {o.Value}, which is what the CLR returned.");
                if (pinnedRefuted || obligations.Count > 0)
                {
                    imprecise++;
                    // Not proving a true result (pinnedRefuted) is imprecision, and is only counted.
                    if (!looseObligations && obligations.Count > 0)
                        errors.Add($"{where}: the analyzer refuted {string.Join(", ", obligations.Select(r => r.Kind + " (" + r.Contract + ")"))}, but the CLR returned.");
                }
                else if (wrongRefuted)
                {
                    proved++;
                }
            }
            else if (obligations.Count == 0 && vacuous.Contains(i))
            {
                // The code after an obligation that always fails has contradictory premises: the method does throw.
                refutedThrows++;
            }
            else if (obligations.Count == 0)
            {
                errors.Add($"{where}: UNSOUND: the CLR threw, but the analyzer found no failing obligation.");
            }
            else
            {
                refutedThrows++;
                if (!lenient && !obligations.Any(r => RightKind(o.Exception!, r.Kind)))
                    errors.Add($"{where}: the CLR threw {o.Exception}, but the analyzer refuted only {string.Join(", ", obligations.Select(r => r.Kind))}.");
            }
        }

        Interlocked.Add(ref _proved, proved);
        Interlocked.Add(ref _refutedThrows, refutedThrows);
        Interlocked.Add(ref _imprecise, imprecise);
        Report($"coll {(program.ExpectsRefusal() ? "unrefused" : "checked")} cases={inputs.Count} proved={proved} refutedThrows={refutedThrows} imprecise={imprecise} undecided={undecided.Count} {program}");

        return errors.Count == 0
            ? null
            : string.Join(Environment.NewLine, errors) + Environment.NewLine + "Verification source:" + Environment.NewLine + source;
    }
}
