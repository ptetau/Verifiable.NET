using GalaxyCheck;
using Verifiable.Analyzers.Tests.TranslationValidation;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The differential check for loops, helper calls and enums (#205). Each property generates programs of one kind, the CLR runs each in an unchecked and a
/// checked copy, and the analyzer must prove what the CLR returned and refute anything else, in the default, checked and unchecked arithmetic modes.
/// Each property fails when more than a tenth of its programs are set aside (the analyzer refused them, or Z3 gave no answer), so a refusal cannot hollow it out.
/// </summary>
public class TranslationValidationLoopProperties
{
    private const int Iterations = 25;

    [Property(Iterations = Iterations, Seed = 20501, ShrinkLimit = 40)]
    public Property Int_AnalyzerAgreesWithClr() => TvProperty.AgreesOnFlow(TvFlowKind.Loops, TvType.Int, TvArith.Default);

    [Property(Iterations = Iterations, Seed = 20502, ShrinkLimit = 40)]
    public Property Long_AnalyzerAgreesWithClr() => TvProperty.AgreesOnFlow(TvFlowKind.Loops, TvType.Long, TvArith.Default);

    [Property(Iterations = Iterations, Seed = 20503, ShrinkLimit = 40)]
    public Property CheckedArithmeticInt_AnalyzerAgreesWithClr() => TvProperty.AgreesOnFlow(TvFlowKind.Loops, TvType.Int, TvArith.Checked);

    [Property(Iterations = Iterations, Seed = 20504, ShrinkLimit = 40)]
    public Property UncheckedArithmeticLong_AnalyzerAgreesWithClr() => TvProperty.AgreesOnFlow(TvFlowKind.Loops, TvType.Long, TvArith.Unchecked);

    [Property(Iterations = Iterations, Seed = 20505, ShrinkLimit = 40)]
    public Property UncheckedArithmeticInt_AnalyzerAgreesWithClr() => TvProperty.AgreesOnFlow(TvFlowKind.Loops, TvType.Int, TvArith.Unchecked);
}

/// <summary>The same check for programs that call expression-bodied helpers declared next to the method (each helper is rendered once per execution class, so the checked run checks it).</summary>
public class TranslationValidationCallProperties
{
    private const int Iterations = 25;

    [Property(Iterations = Iterations, Seed = 20511, ShrinkLimit = 40)]
    public Property Int_AnalyzerAgreesWithClr() => TvProperty.AgreesOnFlow(TvFlowKind.Calls, TvType.Int, TvArith.Default);

    [Property(Iterations = Iterations, Seed = 20512, ShrinkLimit = 40)]
    public Property Long_AnalyzerAgreesWithClr() => TvProperty.AgreesOnFlow(TvFlowKind.Calls, TvType.Long, TvArith.Default);

    [Property(Iterations = Iterations, Seed = 20513, ShrinkLimit = 40)]
    public Property CheckedArithmeticInt_AnalyzerAgreesWithClr() => TvProperty.AgreesOnFlow(TvFlowKind.Calls, TvType.Int, TvArith.Checked);

    [Property(Iterations = Iterations, Seed = 20514, ShrinkLimit = 40)]
    public Property UncheckedArithmeticInt_AnalyzerAgreesWithClr() => TvProperty.AgreesOnFlow(TvFlowKind.Calls, TvType.Int, TvArith.Unchecked);

    [Property(Iterations = Iterations, Seed = 20515, ShrinkLimit = 40)]
    public Property UncheckedArithmeticLong_AnalyzerAgreesWithClr() => TvProperty.AgreesOnFlow(TvFlowKind.Calls, TvType.Long, TvArith.Unchecked);
}

/// <summary>The same check for enums: open, closed (<c>[Verifiable]</c>) and <c>[Flags]</c>, with casts, arithmetic, comparisons, switch expressions and helpers that take an enum.</summary>
public class TranslationValidationEnumProperties
{
    private const int Iterations = 25;

    [Property(Iterations = Iterations, Seed = 20521, ShrinkLimit = 40)]
    public Property Default_AnalyzerAgreesWithClr() => TvProperty.AgreesOnFlow(TvFlowKind.Enums, TvType.Int, TvArith.Default);

    [Property(Iterations = Iterations, Seed = 20522, ShrinkLimit = 40)]
    public Property CheckedArithmetic_AnalyzerAgreesWithClr() => TvProperty.AgreesOnFlow(TvFlowKind.Enums, TvType.Int, TvArith.Checked);

    [Property(Iterations = Iterations, Seed = 20523, ShrinkLimit = 40)]
    public Property UncheckedArithmetic_AnalyzerAgreesWithClr() => TvProperty.AgreesOnFlow(TvFlowKind.Enums, TvType.Int, TvArith.Unchecked);
}
