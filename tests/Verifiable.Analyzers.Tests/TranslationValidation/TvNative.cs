using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers.Tests.TranslationValidation;

/// <summary>
/// The differential check of a program written with <c>nint</c> and verified as AnyCPU (#194): the proof must hold in a
/// 32-bit process and in a 64-bit one. The CLR here is 64-bit, so the 32-bit answer is the <c>int</c> program's (a
/// native int on a 32-bit process runs the same IL as <c>int</c>) and the 64-bit answer is the same program's in
/// <c>long</c>. The analyzer must refute an overflow or a division by zero when either width throws, refute every value
/// other than the 64-bit one, and prove the 64-bit value exactly when the 32-bit run gives the same.
/// </summary>
internal static partial class TvOracle
{
    private static string? CheckAtBothWidths(TvProgram program, IReadOnlyList<TvInput> inputs, IReadOnlyList<Case> narrow)
    {
        var wideProgram = program with { Type = TvType.Long, Native = TvNative.None };
        var wideRuns = Execute(wideProgram, inputs);
        if (wideRuns is null)
        {
            SetAsideByCheck = true;
            return null;
        }

        var wide = new List<Case>();
        for (var i = 0; i < inputs.Count; i++)
        {
            wide.Add(new Case(inputs[i], wideRuns[i].Unchecked, wideRuns[i].Checked));
        }

        // The pinned result is the 64-bit one; the program is written in nint and compiled AnyCPU.
        var source = BuildVerificationSource(program, wide);
        var (refutations, problems) = Analyze(source, Platform.AnyCpu, new VerifiableSmtAnalyzer());

        if (problems.Any(p => p.Contains("dotnet/runtime#135814", StringComparison.Ordinal)))
        {
            SetAsideByCheck = true;
            return null;
        }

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

        var errors = new List<string>(problems);
        var overflowFails = program.Arithmetic != TvArith.Unchecked;
        for (var i = 0; i < inputs.Count; i++)
        {
            if (undecided.Contains(i))
            {
                continue;
            }

            var c32 = narrow[i];
            var c64 = wide[i];
            var mine = refutations.Where(r => r.Method == $"M{i}").ToList();
            var where = $"M{i} ({c32.Input}; 32-bit: unchecked {c32.Unchecked}, checked {c32.Checked}; 64-bit: unchecked {c64.Unchecked}, checked {c64.Checked})";

            // In the default mode an integer that overflowed stays exact in the model, so past an overflow at one width
            // the values of that width are not compared.
            var diverge32 = ExactIntegersDiverge(program, c32);
            var diverge64 = ExactIntegersDiverge(program, c64);
            var relevant32 = overflowFails ? c32.Checked : c32.Unchecked;
            var relevant64 = overflowFails ? c64.Checked : c64.Unchecked;

            if (CompareValue(program, c64))
            {
                var v64 = c64.Unchecked.Value!.Value;
                if (!mine.Any(r => r.Kind == "Postcondition" && r.Reason == WrongResult))
                    errors.Add($"{where}: the analyzer did not refute r != {v64}, but a 64-bit process returns it.");

                if (c32.Unchecked.Returned && !diverge32)
                {
                    var pinnedRefuted = mine.Any(r => r.Kind == "Postcondition" && r.Reason == PinnedResult);
                    var v32 = c32.Unchecked.Value!.Value;
                    if (v32 == v64 && pinnedRefuted)
                        errors.Add($"{where}: the analyzer refuted r == {v64}, which both widths return.");
                    if (v32 != v64 && !pinnedRefuted)
                        errors.Add($"{where}: the analyzer proved r == {v64}, but a 32-bit process returns {v32}.");
                }
            }

            var dbz = mine.Any(r => r.Kind == "DivisionByZero");
            var overflow = mine.Any(r => r.Kind == "Overflow");
            var expectDbz = c32.Unchecked.Exception == "DivideByZeroException" && !diverge32 ||
                            c64.Unchecked.Exception == "DivideByZeroException" && !diverge64;
            var expectOverflow = relevant32.Exception == "OverflowException" || relevant64.Exception == "OverflowException";
            if (expectDbz && !dbz)
                errors.Add($"{where}: a run divided by zero, but the analyzer did not refute a DivisionByZero obligation.");
            if (expectOverflow && !overflow)
                errors.Add($"{where}: a run overflowed, but the analyzer did not refute an Overflow obligation.");
            if (c32.Unchecked.Returned && c64.Unchecked.Returned && !diverge32 && !diverge64 && dbz)
                errors.Add($"{where}: the analyzer refuted a DivisionByZero obligation, but no divisor was zero at either width.");
            if (relevant32.Returned && relevant64.Returned && overflow)
                errors.Add($"{where}: the analyzer refuted an Overflow obligation, but neither width overflowed.");
            foreach (var other in mine.Where(r => r.Kind is not ("Postcondition" or "DivisionByZero" or "Overflow")))
                errors.Add($"{where}: unexpected refuted {other.Kind} obligation.");
        }

        return errors.Count == 0
            ? null
            : string.Join(Environment.NewLine, errors) + Environment.NewLine + "Verification source:" + Environment.NewLine + source;
    }
}
