using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers.Tests.TranslationValidation;

/// <summary>
/// The differential oracle for flow programs (#205): helper calls, loops and enums. The CLR runs the method twice (as written, and inside a <c>checked</c> block,
/// with each helper rendered once per class so the checked copy is checked too), and the analyzer verifies the same method with the inputs pinned. The analyzer must
/// prove the result the CLR returned, refute any other, and refute an obligation exactly when the CLR threw. Two things differ from <see cref="TvOracle"/>:
/// the analyzer states a helper's own obligations at the helper (a call is assumed to meet them), so a throw inside a helper is accepted as a refutation at the
/// helper or a vacuous call; and a closed enum refuses a value that is no member where it is passed on, which the oracle expects exactly when the CLR run passed one, whether or not the helper then threw.
/// </summary>
internal static class TvFlowOracle
{
    private sealed record Run(TvOutcome Unchecked, TvOutcome Checked, bool UncheckedBad, bool CheckedBad);

    private static readonly Lazy<ImmutableArray<MetadataReference>> ExecReferences = new(() =>
    {
        var tpa = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        return tpa.Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p) is "System.Runtime.dll" or "System.Private.CoreLib.dll" or "netstandard.dll")
            .Append(typeof(Verifiable.Contracts.Spec).Assembly.Location)
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToImmutableArray();
    });

    private static string ExecClass(TvFlowProgram p, string name, bool checkedCopy)
    {
        var t = p.Type;
        var sb = new StringBuilder();
        sb.AppendLine($"public static class {name}");
        sb.AppendLine("{");
        sb.AppendLine("    public static bool Bad;");
        if (p.Enum is { Closed: true } e)
        {
            sb.AppendLine($"    static void Mark({e.Name} c) {{ if (!System.Enum.IsDefined(typeof({e.Name}), c)) Bad = true; }}");
        }

        foreach (var h in p.HelperList)
        {
            sb.Append("    ").AppendLine(h.RenderExec(t, checkedCopy));
        }

        sb.Append("    ").AppendLine(p.Shell.Signature("M", t));
        sb.AppendLine("    {");
        if (checkedCopy)
        {
            sb.AppendLine("        checked");
            sb.AppendLine("        {");
            sb.Append(p.RenderBody("            "));
            sb.AppendLine("        }");
        }
        else
        {
            sb.Append(p.RenderBody("        "));
        }

        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static Run[]? Execute(TvFlowProgram p, IReadOnlyList<TvInput> inputs)
    {
        var source = $"using System;{Environment.NewLine}using Verifiable.Contracts;{Environment.NewLine}namespace TvExec;{Environment.NewLine}" +
                     p.RenderDeclarations(false) + ExecClass(p, "U", false) + ExecClass(p, "C", true);
        var compilation = CSharpCompilation.Create(
            "TvFlowExec" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source)],
            ExecReferences.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
        using var ms = new MemoryStream();
        if (!compilation.Emit(ms).Success)
        {
            return null;
        }

        var context = new AssemblyLoadContext("tvflow", isCollectible: true);
        try
        {
            ms.Position = 0;
            var asm = context.LoadFromStream(ms);
            var u = asm.GetType("TvExec.U")!;
            var c = asm.GetType("TvExec.C")!;
            return inputs.Select(i =>
            {
                var (ur, ub) = Invoke(u, p, i);
                var (cr, cb) = Invoke(c, p, i);
                return new Run(ur, cr, ub, cb);
            }).ToArray();
        }
        finally
        {
            context.Unload();
        }
    }

    private static (TvOutcome, bool) Invoke(Type type, TvFlowProgram p, TvInput input)
    {
        var bad = type.GetField("Bad")!;
        bad.SetValue(null, false);
        try
        {
            var r = type.GetMethod("M")!.Invoke(null, input.Box(p.Shell));
            return (new TvOutcome(Convert.ToInt64(r, System.Globalization.CultureInfo.InvariantCulture), null), (bool)bad.GetValue(null)!);
        }
        catch (TargetInvocationException ex)
        {
            return (new TvOutcome(null, ex.InnerException!.GetType().Name), (bool)bad.GetValue(null)!);
        }
    }

    private static bool OverflowFails(TvFlowProgram p) => p.Arithmetic != TvArith.Unchecked;

    /// <summary>In the default mode an integer that overflowed stays exact in the analyzer's model while the CLR's unchecked run wrapped it: past the overflow only the refutation is compared.</summary>
    private static bool Diverges(TvFlowProgram p, Run r) => p.Arithmetic == TvArith.Default && r.Checked.Exception == "OverflowException";

    private static bool CompareValue(TvFlowProgram p, Run r) => r.Unchecked.Returned && !Diverges(p, r);

    private static string BuildVerificationSource(TvFlowProgram p, IReadOnlyList<TvInput> inputs, IReadOnlyList<Run> runs)
    {
        var t = p.Type;
        var ty = TvSyntax.TypeName(t);
        var sb = new StringBuilder();
        sb.AppendLine("using System;");
        sb.AppendLine("using Verifiable.Contracts;");
        sb.AppendLine("namespace TvCheck;");
        sb.Append(p.RenderDeclarations(true));
        sb.AppendLine("[Verifiable]");
        if (p.Arithmetic == TvArith.Checked)
        {
            sb.AppendLine("[CheckedArithmetic]");
        }
        else if (p.Arithmetic == TvArith.Unchecked)
        {
            sb.AppendLine("[UncheckedArithmetic]");
        }

        sb.AppendLine("public static class V");
        sb.AppendLine("{");
        foreach (var h in p.HelperList)
        {
            sb.Append("    ").AppendLine(h.RenderVerified(t));
        }

        for (var i = 0; i < inputs.Count; i++)
        {
            sb.Append("    ").AppendLine(p.Shell.Signature($"M{i}", t));
            sb.AppendLine("    {");
            sb.Append("        Spec.Requires(").Append(inputs[i].RenderPin(p.Shell)).AppendLine(", \"pinned inputs\");");
            if (CompareValue(p, runs[i]))
            {
                var lit = TvSyntax.Literal(runs[i].Unchecked.Value!.Value, t);
                sb.Append("        Spec.Ensures<").Append(ty).Append(">(r => r == ").Append(lit).Append(", \"").Append(TvOracle.PinnedResult).AppendLine("\");");
                sb.Append("        Spec.Ensures<").Append(ty).Append(">(r => r != ").Append(lit).Append(", \"").Append(TvOracle.WrongResult).AppendLine("\");");
            }

            sb.Append(p.RenderBody("        "));
            sb.AppendLine("    }");
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    private static readonly Regex UndecidedMethod = new(@"^VER103: Z3 returned (Unknown|Error) for V\.(?<m>[MH])(?<i>\d+):", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex VacuousMethod = new(@"^VER105: Premises of V\.(?<m>[MH])(?<i>\d+) ", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Null when the analyzer and the CLR agree, else a description of each disagreement.</summary>
    public static string? Check(TvFlowProgram p, IReadOnlyList<TvInput> inputs)
    {
        var runs = Execute(p, inputs);
        if (runs is null)
        {
            TvOracle.SetAsideByCheck = true;
            TvOracle.ReportLine($"flow not-compiled {p}");
            return null;
        }

        var source = BuildVerificationSource(p, inputs, runs);
        TvOracle.ReportLine($"flow start size={(p.Kind == TvFlowKind.Calls ? TvFlowGenerators.InlinedSize(p) : 0)} {p} :: {string.Join(" | ", inputs.Select(i => i.ToString()))}");
        var (refutations, problems) = TvOracle.Analyze(source, Platform.AnyCpu, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());

        // A construct the analyzer refuses (VER101) has no verdict to compare: the program is set aside and counted, and the property fails if too many are.
        if (problems.Any(x => x.StartsWith("VER101", StringComparison.Ordinal) || x.StartsWith("VER006", StringComparison.Ordinal)))
        {
            TvOracle.SetAsideByCheck = true;
            TvOracle.ReportLine($"flow refused {p} :: {problems.First(x => x.StartsWith("VER101", StringComparison.Ordinal) || x.StartsWith("VER006", StringComparison.Ordinal))}");
            return null;
        }

        // Z3 answering "unknown" says nothing either way: the case is set aside. The vacuity of a call's premises is read per method.
        var undecided = new HashSet<int>();
        var vacuous = new HashSet<int>();
        foreach (var problem in problems.ToList())
        {
            var u = UndecidedMethod.Match(problem);
            if (u.Success)
            {
                if (u.Groups["m"].Value == "M") undecided.Add(int.Parse(u.Groups["i"].Value, System.Globalization.CultureInfo.InvariantCulture));
                problems.Remove(problem);
                continue;
            }

            var v = VacuousMethod.Match(problem);
            if (v.Success)
            {
                if (v.Groups["m"].Value == "M") vacuous.Add(int.Parse(v.Groups["i"].Value, System.Globalization.CultureInfo.InvariantCulture));
                problems.Remove(problem);
            }
        }

        if (undecided.Count > 0)
        {
            TvOracle.SetAsideByCheck = true;
        }

        var errors = new List<string>(problems);
        var closed = p.Enum is { Closed: true };
        var overflowFails = OverflowFails(p);
        var helperRefutations = refutations.Where(r => r.Method.StartsWith('H')).ToList();
        for (var i = 0; i < inputs.Count; i++)
        {
            if (undecided.Contains(i))
            {
                continue;
            }

            var run = runs[i];
            var mine = refutations.Where(r => r.Method == $"M{i}").ToList();
            var relevant = overflowFails ? run.Checked : run.Unchecked;
            var diverge = Diverges(p, run);
            var where = $"M{i} ({inputs[i]}; CLR unchecked {run.Unchecked}, checked {run.Checked})";
            var vac = vacuous.Contains(i);

            // A closed enum value that is no member and is passed to a helper: the analyzer refuses it at the call.
            var bad = overflowFails ? run.CheckedBad : run.UncheckedBad;
            var pre = mine.Any(r => r.Kind == "Precondition");
            if (closed && bad && relevant.Returned)
            {
                if (!pre)
                    errors.Add($"{where}: a closed enum was given a value that is no member, but the analyzer did not refute a Precondition at the call.");
                continue;
            }

            // The same when the helper then threw (#276): the analyzer refutes the Precondition at the call and assumes the helper's
            // parameter is a member, so it reports no DivisionByZero or Overflow inside the helper. The Precondition is required,
            // and stands in for the throw below. `bad` is set only inside a helper that was passed a non-member.
            var badThrew = closed && bad && !relevant.Returned;
            if (badThrew && !pre)
                errors.Add($"{where}: a closed enum was given a value that is no member and the helper threw, but the analyzer did not refute a Precondition at the call.");

            if (relevant.Returned && !diverge && !closed && pre)
                errors.Add($"{where}: the analyzer refuted a Precondition, but nothing was passed that the CLR run could object to.");
            if (closed && relevant.Returned && !bad && pre)
                errors.Add($"{where}: the analyzer refuted a closed-enum Precondition, but every enum passed on was a member.");

            if (CompareValue(p, run))
            {
                if (mine.Any(r => r.Kind == "Postcondition" && r.Reason == TvOracle.PinnedResult))
                    errors.Add($"{where}: the analyzer refuted r == {run.Unchecked.Value}, which the CLR returned.");
                if (!mine.Any(r => r.Kind == "Postcondition" && r.Reason == TvOracle.WrongResult) && !vac)
                    errors.Add($"{where}: the analyzer did not refute r != {run.Unchecked.Value}, but the CLR returned it.");
            }

            var ex = relevant.Exception;
            if (ex is not (null or "DivideByZeroException" or "OverflowException" or "SwitchExpressionException"))
            {
                errors.Add($"{where}: unexpected exception {ex}.");
            }

            var dbz = mine.Any(r => r.Kind == "DivisionByZero");
            var overflow = mine.Any(r => r.Kind == "Overflow");
            var sw = mine.Any(r => r.Kind == "SwitchExpressionException");
            var viaHelper = p.HasHelpers;
            var throwAtCall = badThrew && pre;
            var expectDbz = run.Unchecked.Exception == "DivideByZeroException" && !diverge;
            var expectOverflow = relevant.Exception == "OverflowException";
            var expectSwitch = relevant.Exception == "SwitchExpressionException";
            if (expectDbz && !dbz && !throwAtCall && !(viaHelper && (vac || helperRefutations.Any(r => r.Kind == "DivisionByZero"))))
                errors.Add($"{where}: the CLR divided by zero, but the analyzer did not refute a DivisionByZero obligation.");
            if (expectOverflow && !overflow && !throwAtCall && !(viaHelper && (vac || helperRefutations.Any(r => r.Kind == "Overflow"))))
                errors.Add($"{where}: {(overflowFails ? "checked" : "unchecked")} execution overflowed, but the analyzer did not refute an Overflow obligation.");
            if (expectSwitch && !sw && !throwAtCall)
                errors.Add($"{where}: no switch arm matched, but the analyzer did not refute a SwitchExpressionException obligation.");

            // After a throw the analyzer still checks the rest of the method, so extra refutations are only wrong when the method returned.
            if (relevant.Returned && !diverge)
            {
                if (dbz) errors.Add($"{where}: the analyzer refuted a DivisionByZero obligation, but no divisor was zero.");
                if (overflow) errors.Add($"{where}: the analyzer refuted an Overflow obligation, but {(overflowFails ? "checked" : "unchecked")} execution did not overflow.");
                if (sw) errors.Add($"{where}: the analyzer refuted a SwitchExpressionException obligation, but a switch arm matched.");
                if (vac) errors.Add($"{where}: the analyzer found the premises contradictory, but the CLR returned.");
            }

            foreach (var other in mine.Where(r => r.Kind is not ("Postcondition" or "DivisionByZero" or "Overflow" or "SwitchExpressionException" or "Precondition")))
                errors.Add($"{where}: unexpected refuted {other.Kind} obligation.");
        }

        var outcomes = string.Join(",", runs.Select((r, i) => (OverflowFails(p) ? r.Checked : r.Unchecked).Exception?.Replace("Exception", "") ?? "ok").Select((o, i) => o + ((OverflowFails(p) ? runs[i].CheckedBad : runs[i].UncheckedBad) && closed ? "+bad" : "")));
        TvOracle.ReportLine($"flow checked cases={inputs.Count} undecided={undecided.Count} outcomes={outcomes} {p}");
        return errors.Count == 0
            ? null
            : string.Join(Environment.NewLine, errors) + Environment.NewLine + "Verification source:" + Environment.NewLine + source;
    }
}
