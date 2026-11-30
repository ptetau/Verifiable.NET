using GalaxyCheck;
using Verifiable.Analyzers.Tests.TranslationValidation;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The differential check for <c>Int128</c> (#194): generated methods over the edges of 128 bits (MinValue, MaxValue, 2^64,
/// 2^127, -1, decimal.MaxValue, values where double rounding shows), with <c>+ - * / % &amp; |</c>, unary <c>-</c> and <c>+</c>,
/// <c>++</c>, <c>--</c>, compound assignment, <c>checked</c> and <c>unchecked</c>, the comparisons and <c>Equals</c>, checked and
/// unchecked conversions through the other integers, double, float and decimal. The analyzer must prove the CLR's result,
/// refute any other, and refute DivisionByZero and Overflow exactly where the CLR threw. See <see cref="TvWideOracle.Check"/>.
/// </summary>
public class TranslationValidationInt128Properties
{
    private const int Iterations = 12;

    [Property(Iterations = Iterations, Seed = 7301, ShrinkLimit = 60)]
    public Property Int128_AnalyzerAgreesWithClr() => TvWideProperty.Agrees("Int128", TvArith.Default);

    [Property(Iterations = Iterations, Seed = 7302, ShrinkLimit = 60)]
    public Property CheckedArithmeticInt128_AnalyzerAgreesWithClr() => TvWideProperty.Agrees("Int128", TvArith.Checked);

    [Property(Iterations = Iterations, Seed = 7303, ShrinkLimit = 60)]
    public Property UncheckedArithmeticInt128_AnalyzerAgreesWithClr() => TvWideProperty.Agrees("Int128", TvArith.Unchecked);
}

/// <summary>The same as <see cref="TranslationValidationInt128Properties"/>, for <c>UInt128</c>, in a class of its own so xUnit runs it in parallel.</summary>
public class TranslationValidationUInt128Properties
{
    private const int Iterations = 12;

    [Property(Iterations = Iterations, Seed = 7311, ShrinkLimit = 60)]
    public Property UInt128_AnalyzerAgreesWithClr() => TvWideProperty.Agrees("UInt128", TvArith.Default);

    [Property(Iterations = Iterations, Seed = 7312, ShrinkLimit = 60)]
    public Property CheckedArithmeticUInt128_AnalyzerAgreesWithClr() => TvWideProperty.Agrees("UInt128", TvArith.Checked);

    [Property(Iterations = Iterations, Seed = 7313, ShrinkLimit = 60)]
    public Property UncheckedArithmeticUInt128_AnalyzerAgreesWithClr() => TvWideProperty.Agrees("UInt128", TvArith.Unchecked);
}

/// <summary>Pinned programs through the same oracle, at the edges the generators may miss.</summary>
public class TranslationValidationWideIntegerEdges
{
    [Xunit.Theory]
    [Xunit.InlineData("Int128", TvArith.Unchecked, "x + y")]
    [Xunit.InlineData("UInt128", TvArith.Unchecked, "x - y")]
    [Xunit.InlineData("Int128", TvArith.Default, "unchecked(x * y)")]
    [Xunit.InlineData("Int128", TvArith.Default, "x / y")]
    [Xunit.InlineData("Int128", TvArith.Checked, "x % y")]
    [Xunit.InlineData("UInt128", TvArith.Default, "unchecked(-x)")]
    [Xunit.InlineData("Int128", TvArith.Default, "unchecked((Int128)(long)(x + y))")]
    [Xunit.InlineData("Int128", TvArith.Default, "unchecked((Int128)(float)(x))")]
    [Xunit.InlineData("UInt128", TvArith.Default, "checked((UInt128)(double)(x))")]
    public void EdgeValues_AnalyzerAgreesWithClr(string t, TvArith arithmetic, string result)
    {
        var program = new WProgram(t, arithmetic, System.Collections.Immutable.ImmutableArray<string>.Empty, result);
        var min = unchecked((System.UInt128)System.Int128.MinValue);
        var inputs = new[]
        {
            new WInput(unchecked((System.UInt128)System.Int128.MaxValue), 1, false),
            new WInput(min, unchecked((System.UInt128)(System.Int128)(-1)), false),
            new WInput(System.UInt128.MaxValue, System.UInt128.MaxValue, true),
            new WInput(0, 1, false),
            new WInput(1152921573326323713, 7, true),
        };
        var disagreement = TvWideOracle.Check(program, inputs);
        Xunit.Assert.True(disagreement is null, disagreement);
    }
}
