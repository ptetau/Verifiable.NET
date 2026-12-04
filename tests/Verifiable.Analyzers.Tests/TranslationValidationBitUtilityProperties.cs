using GalaxyCheck;
using Verifiable.Analyzers.Tests.TranslationValidation;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The differential check for the integer bit utilities (#199): <c>PopCount</c>, <c>LeadingZeroCount</c>, <c>TrailingZeroCount</c>,
/// <c>RotateLeft</c>, <c>RotateRight</c>, <c>Log2</c>, <c>CopySign</c>, <c>IsPow2</c>, <c>IsEvenInteger</c>, <c>IsOddInteger</c>, the
/// <c>BitOperations</c> forms (<c>RoundUpToPowerOf2</c> included) and <c>Math.BigMul</c> are called inside generated programs of
/// <c>int</c>, <c>long</c> and <c>nint</c>. The CLR runs each program, and the analyzer must prove what the CLR returned and refute
/// anything else, in the default, checked and unchecked arithmetic modes and (for nint) at both widths of the process.
/// </summary>
public class BitUtilityTranslationValidationProperties
{
    private const int Iterations = 30;

    [Property(Iterations = Iterations, Seed = 19901, ShrinkLimit = 60)]
    public Property Int_AnalyzerAgreesWithClr() => TvProperty.Agrees(TvType.Int, TvArith.Default, bits: true, numerics: true);

    [Property(Iterations = Iterations, Seed = 19902, ShrinkLimit = 60)]
    public Property Long_AnalyzerAgreesWithClr() => TvProperty.Agrees(TvType.Long, TvArith.Default, bits: true, numerics: true);

    [Property(Iterations = Iterations, Seed = 19903, ShrinkLimit = 60)]
    public Property UncheckedArithmeticInt_AnalyzerAgreesWithClr() => TvProperty.Agrees(TvType.Int, TvArith.Unchecked, bits: true, numerics: true);

    [Property(Iterations = Iterations, Seed = 19904, ShrinkLimit = 60)]
    public Property UncheckedArithmeticLong_AnalyzerAgreesWithClr() => TvProperty.Agrees(TvType.Long, TvArith.Unchecked, bits: true, numerics: true);

    // [CheckedArithmetic]: int and long are bit-vectors, so the operand is the term itself.
    [Property(Iterations = Iterations, Seed = 19905, ShrinkLimit = 60)]
    public Property CheckedArithmeticInt_AnalyzerAgreesWithClr() => TvProperty.Agrees(TvType.Int, TvArith.Checked, bits: true, numerics: true);

    [Property(Iterations = Iterations, Seed = 19906, ShrinkLimit = 60)]
    public Property CheckedArithmeticLong_AnalyzerAgreesWithClr() => TvProperty.Agrees(TvType.Long, TvArith.Checked, bits: true, numerics: true);

    // nint: pinned to a 32-bit and to a 64-bit process, and AnyCPU (the proof must hold at both widths).
    [Property(Iterations = Iterations, Seed = 19907, ShrinkLimit = 60)]
    public Property NInt32_AnalyzerAgreesWithClr() => TvProperty.Agrees(TvType.Int, TvArith.Unchecked, bits: true, native: TvNative.Pinned, numerics: true);

    [Property(Iterations = Iterations, Seed = 19908, ShrinkLimit = 60)]
    public Property NInt64_AnalyzerAgreesWithClr() => TvProperty.Agrees(TvType.Long, TvArith.Unchecked, bits: true, native: TvNative.Pinned, numerics: true);

    [Property(Iterations = Iterations, Seed = 19909, ShrinkLimit = 60)]
    public Property AnyCpuNInt_AnalyzerAgreesWithBothWidths() => TvProperty.Agrees(TvType.Int, TvArith.Unchecked, bits: true, native: TvNative.AnyCpu, numerics: true);
}
