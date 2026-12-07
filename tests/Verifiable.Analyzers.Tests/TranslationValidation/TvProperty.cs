using System;
using System.Globalization;
using System.Linq;
using GalaxyCheck;

namespace Verifiable.Analyzers.Tests.TranslationValidation;

/// <summary>The property every translation-validation test checks, and the iteration multiplier shared by all of them.</summary>
internal static class TvProperty
{
    /// <summary>
    /// <c>VERIFIABLE_TV_SCALE</c>: how many times more programs each translation-validation property checks. The default
    /// is 1, which is what a normal test run does. A scheduled run can set it to 10. Each of the property's test cases
    /// then holds this many programs (a test attribute's iteration count must be a constant, so the multiplier is applied
    /// inside the case). An unset, non-numeric or smaller-than-1 value means 1.
    /// </summary>
    public static readonly int Scale = ReadScale();

    private static int ReadScale() =>
        int.TryParse(Environment.GetEnvironmentVariable("VERIFIABLE_TV_SCALE"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 1
            ? n
            : 1;

    public static Property Agrees(
        TvType t, TvArith arithmetic, bool strings = false, bool bits = false, bool nullables = false, int inputsPerProgram = 3,
        TvNative native = TvNative.None, bool numerics = false, [System.Runtime.CompilerServices.CallerMemberName] string? label = null)
    {
        var budget = numerics ? new TvSetAside(label ?? "?") : null;
        void CheckCounted((TvProgram program, System.Collections.Generic.IReadOnlyList<TvInput> inputs) c)
        {
            if (budget is null)
            {
                Check(c, label);
                return;
            }

            TvOracle.SetAsideByCheck = false;
            Check(c, label);
            budget.Record(TvOracle.SetAsideByCheck);
        }

        var one =
            from program in TvGenerators.Program(t, arithmetic, strings, bits, nullables, native != TvNative.None, numerics).Select(p => p with { Native = native })
            from inputs in TvGenerators.Inputs(t, inputsPerProgram, strings, nullables)
            select (program, inputs);

        return Scale == 1
            ? one.ForAll(CheckCounted)
            : one.ListOf().WithCount(Scale).ForAll(cases =>
            {
                foreach (var c in cases)
                {
                    CheckCounted(c);
                }
            });
    }

    /// <summary>The same check over programs with positional records (see <see cref="TvGenerators.RecordProgram"/>).</summary>
    public static Property AgreesOnRecords(
        TvArith arithmetic, int inputsPerProgram = 3, [System.Runtime.CompilerServices.CallerMemberName] string? label = null)
    {
        var one =
            from program in TvGenerators.RecordProgram(arithmetic)
            from inputs in TvGenerators.Inputs(TvType.Int, inputsPerProgram, false, true)
            select (program, inputs);

        void CheckRecord((TvProgram program, System.Collections.Generic.IReadOnlyList<TvInput> inputs) c) => Check(c, label);

        return Scale == 1
            ? one.ForAll(CheckRecord)
            : one.ListOf().WithCount(Scale).ForAll(cases =>
            {
                foreach (var c in cases)
                {
                    CheckRecord(c);
                }
            });
    }

    /// <summary>The same check over programs on immutable collections (see <see cref="TvCollGenerators"/>).</summary>
    public static Property AgreesOnCollections(
        TvArith arithmetic, int inputsPerProgram = 3, [System.Runtime.CompilerServices.CallerMemberName] string? label = null)
    {
        var one =
            from program in TvCollGenerators.Program(arithmetic)
            from inputs in TvCollGenerators.Inputs(program.Params, inputsPerProgram)
            select (program, inputs);

        void CheckOne((TvCollProgram program, System.Collections.Generic.IReadOnlyList<TvCollInput> inputs) c)
        {
            Verdict(label, c.program, () => TvCollOracle.Check(c.program, c.inputs));
        }

        return Scale == 1
            ? one.ForAll(CheckOne)
            : one.ListOf().WithCount(Scale).ForAll(cases =>
            {
                foreach (var c in cases)
                {
                    CheckOne(c);
                }
            });
    }

    /// <summary>The check over flow programs (see <see cref="TvFlowGenerators"/>): helper calls, loops with exact invariants, and enums. Fails when more than a tenth of the programs are set aside.</summary>
    public static Property AgreesOnFlow(
        TvFlowKind kind, TvType t, TvArith arithmetic, int inputsPerProgram = 3, [System.Runtime.CompilerServices.CallerMemberName] string? label = null)
    {
        var budget = new TvSetAside(label ?? "?");
        void CheckCounted((TvFlowProgram program, System.Collections.Generic.IReadOnlyList<TvInput> inputs) c)
        {
            TvOracle.SetAsideByCheck = false;
            Verdict(label, c.program, () => TvFlowOracle.Check(c.program, c.inputs));

            budget.Record(TvOracle.SetAsideByCheck);
        }

        var one = kind switch
        {
            TvFlowKind.Calls =>
                from program in TvFlowGenerators.CallProgram(t, arithmetic)
                from inputs in TvGenerators.Inputs(t, inputsPerProgram)
                select (program, inputs),
            TvFlowKind.Loops =>
                from program in TvFlowGenerators.LoopProgram(t, arithmetic)
                from inputs in TvFlowGenerators.LoopInputs(t, inputsPerProgram)
                select (program, inputs),
            _ =>
                from program in TvFlowGenerators.EnumProgram(arithmetic)
                from inputs in TvFlowGenerators.EnumInputs(inputsPerProgram)
                select (program, inputs),
        };

        return Scale == 1
            ? one.ForAll(CheckCounted)
            : one.ListOf().WithCount(Scale).ForAll(cases =>
            {
                foreach (var c in cases)
                {
                    CheckCounted(c);
                }
            });
    }

    /// <summary>
    /// The check over two-assembly programs (see <see cref="TvXGenerators"/>): a library compiled with ContractMetadataGenerator and a caller
    /// in <paramref name="callerArithmetic"/> mode that uses its exported contracts. Fails when more than a tenth of the programs are set aside.
    /// </summary>
    public static Property AgreesAcrossAssemblies(
        TvType t, TvArith callerArithmetic, int inputsPerProgram = 3, [System.Runtime.CompilerServices.CallerMemberName] string? label = null)
    {
        var budget = new TvSetAside(label ?? "?");
        void CheckCounted((TvXProgram program, System.Collections.Generic.IReadOnlyList<TvInput> inputs) c)
        {
            TvOracle.SetAsideByCheck = false;
            Verdict(label, c.program, () => TvXOracle.Check(c.program, c.inputs));

            budget.Record(TvOracle.SetAsideByCheck);
        }

        var one =
            from program in TvXGenerators.Program(t, callerArithmetic)
            from inputs in TvXGenerators.Inputs(t, inputsPerProgram)
            select (program, inputs);

        return Scale == 1
            ? one.ForAll(CheckCounted)
            : one.ListOf().WithCount(Scale).ForAll(cases =>
            {
                foreach (var c in cases)
                {
                    CheckCounted(c);
                }
            });
    }

    private static void Check((TvProgram program, System.Collections.Generic.IReadOnlyList<TvInput> inputs) c, string? label) =>
        Verdict(label, c.program, () => TvOracle.Check(c.program, c.inputs));

    /// <summary>
    /// Runs one program's check and throws when the analyzer and the CLR disagree. With VERIFIABLE_TV_PROGRESS set to a file path, the
    /// program is written to it before the check and its time (or its disagreement, before any shrinking starts) after, so a run that
    /// stalls or shrinks for an hour leaves the test and the case behind (#294).
    /// </summary>
    private static void Verdict(string? label, object program, System.Func<string?> check)
    {
        var name = label ?? "?";
        var timer = System.Diagnostics.Stopwatch.StartNew();
        TvProgress.Write(name, "start " + program);
        var disagreement = check();
        var seconds = timer.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture);
        TvProgress.Write(name, disagreement is null ? $"done {seconds}s" : $"DISAGREEMENT after {seconds}s: {disagreement}");
        if (disagreement is not null)
        {
            throw new TranslationDisagreement(disagreement);
        }
    }

    /// <summary>
    /// How many programs of one property were set aside (no verdict to compare: the program did not compile, or the analyzer refused it).
    /// Reported to VERIFIABLE_TV_REPORT; with <see cref="Enforce"/> the property fails when more than a tenth were set aside, so a refusal
    /// cannot silently hollow it out.
    /// </summary>
    internal sealed class TvSetAside(string label)
    {
        public static bool Enforce = Environment.GetEnvironmentVariable("VERIFIABLE_TV_NOLIMIT") != "1";
        private int _total, _aside;

        public void Record(bool setAside)
        {
            lock (this)
            {
                _total++;
                if (setAside) _aside++;
                TvOracle.ReportLine($"setaside {label} {_aside}/{_total}");
                if (Enforce && _total >= 10 && _aside * 10 > _total)
                    throw new TranslationDisagreement($"{label}: {_aside} of {_total} programs were set aside (no verdict to compare); more than a tenth means the check is hollow.");
            }
        }
    }

    private sealed class TranslationDisagreement(string message) : Exception(message);
}
