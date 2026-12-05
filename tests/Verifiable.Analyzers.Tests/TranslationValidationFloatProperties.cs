using System.Linq;
using GalaxyCheck;
using Verifiable.Analyzers.Tests.TranslationValidation;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The differential check for <c>double</c>: generated methods over NaN, the infinities, -0.0, the smallest subnormal,
/// 0.1, 1/3 and large values, with <c>+ - * /</c>, the comparisons, <c>Math.Abs/Min/Max/Sqrt/Floor/Ceiling/Truncate/Round</c>,
/// <c>IsNaN</c>, <c>IsInfinity</c>, casts to <c>float</c> and from <c>int</c>, and checked and unchecked casts to <c>int</c>.
/// The analyzer must prove the exact result the CLR returns (a NaN by <c>IsNaN</c>, a zero with its sign), and refute an
/// Overflow obligation exactly where a checked cast to <c>int</c> throws. An unchecked cast that does not fit has an
/// unspecified result, so the analyzer must only not prove the value the CLR gave. See <see cref="TvFloatOracle.Check"/>.
/// <c>%</c> is not generated: the model only knows its sign and size.
/// </summary>
public class TranslationValidationDoubleProperties
{
    private const int Iterations = 12;

    [Property(Iterations = Iterations, Seed = 7201, ShrinkLimit = 60)]
    public Property Double_AnalyzerAgreesWithClr() => TvFloatProperty.Agrees("double", TvArith.Default);

    [Property(Iterations = Iterations, Seed = 7202, ShrinkLimit = 60)]
    public Property CheckedArithmeticDouble_AnalyzerAgreesWithClr() => TvFloatProperty.Agrees("double", TvArith.Checked);

    [Property(Iterations = Iterations, Seed = 7203, ShrinkLimit = 60)]
    public Property UncheckedArithmeticDouble_AnalyzerAgreesWithClr() => TvFloatProperty.Agrees("double", TvArith.Unchecked);
}

/// <summary>The same as <see cref="TranslationValidationDoubleProperties"/>, for <c>float</c>, in a class of its own so xUnit runs it in parallel.</summary>
public class TranslationValidationFloatProperties
{
    private const int Iterations = 12;

    [Property(Iterations = Iterations, Seed = 7211, ShrinkLimit = 60)]
    public Property Float_AnalyzerAgreesWithClr() => TvFloatProperty.Agrees("float", TvArith.Default);

    [Property(Iterations = Iterations, Seed = 7212, ShrinkLimit = 60)]
    public Property CheckedArithmeticFloat_AnalyzerAgreesWithClr() => TvFloatProperty.Agrees("float", TvArith.Checked);

    [Property(Iterations = Iterations, Seed = 7213, ShrinkLimit = 60)]
    public Property UncheckedArithmeticFloat_AnalyzerAgreesWithClr() => TvFloatProperty.Agrees("float", TvArith.Unchecked);
}

/// <summary>
/// The members of #199 for <c>double</c> and <c>float</c>: <c>Exp</c>, <c>Log</c>, <c>Log2</c>, <c>Log10</c>, <c>Pow</c>, <c>Cbrt</c>,
/// <c>Hypot</c>, the trigonometric and hyperbolic functions, <c>Atan2</c> and <c>Round(x, digits[, mode])</c> are fresh values
/// with facts every platform agrees on: the analyzer cannot prove the CLR's result, but must not prove it impossible.
/// <c>CopySign</c>, <c>ScaleB</c>, <c>ILogB</c>, <c>MaxNumber</c>, <c>MinNumber</c>, <c>BitIncrement</c> and <c>BitDecrement</c> are exact:
/// the analyzer must prove the CLR's result and refute any other. See <see cref="TvFloatOracle.Check"/>.
/// </summary>
public class TranslationValidationFloatMathProperties
{
    private const int Iterations = 12;

    [Property(Iterations = Iterations, Seed = 7231, ShrinkLimit = 60)]
    public Property DoubleMath_AnalyzerAgreesWithClr() => TvFloatProperty.Agrees("double", TvArith.Default, math: true);

    [Property(Iterations = Iterations, Seed = 7232, ShrinkLimit = 60)]
    public Property FloatMath_AnalyzerAgreesWithClr() => TvFloatProperty.Agrees("float", TvArith.Default, math: true);

    [Property(Iterations = Iterations, Seed = 7233, ShrinkLimit = 60)]
    public Property CheckedArithmeticDoubleMath_AnalyzerAgreesWithClr() => TvFloatProperty.Agrees("double", TvArith.Checked, math: true);

    [Property(Iterations = Iterations, Seed = 7234, ShrinkLimit = 60)]
    public Property UncheckedArithmeticFloatMath_AnalyzerAgreesWithClr() => TvFloatProperty.Agrees("float", TvArith.Unchecked, math: true);
}

/// <summary>
/// The same for <c>System.Half</c> (#194): generated methods over NaN, the infinities, the zeros, 65504, the subnormals and
/// ties, with <c>+ - * /</c>, unary <c>-</c> and <c>+</c>, <c>++</c>, <c>--</c>, <c>+=</c>, the comparisons, <c>Equals</c>,
/// <c>CompareTo</c>, conversions from double, float, int and long (the overflow to infinity at 65520, the ties next to the
/// subnormals and to 1, a double that rounding through float would get wrong), round trips through float and double, and
/// checked and unchecked conversions to int, short, byte, nint and nuint, checked ones to Int128 and UInt128, and from
/// Int128, UInt128, nint and nuint. See <see cref="TvHalfOracle.Check"/>.
/// </summary>
public class TranslationValidationHalfProperties
{
    private const int Iterations = 12;

    [Property(Iterations = Iterations, Seed = 7221, ShrinkLimit = 60)]
    public Property Half_AnalyzerAgreesWithClr() => TvHalfProperty.Agrees(TvArith.Default);

    [Property(Iterations = Iterations, Seed = 7222, ShrinkLimit = 60)]
    public Property CheckedArithmeticHalf_AnalyzerAgreesWithClr() => TvHalfProperty.Agrees(TvArith.Checked);

    [Property(Iterations = Iterations, Seed = 7223, ShrinkLimit = 60)]
    public Property UncheckedArithmeticHalf_AnalyzerAgreesWithClr() => TvHalfProperty.Agrees(TvArith.Unchecked);
}

/// <summary>Pins down the one floating-point operator the generators leave out.</summary>
public class TranslationValidationFloatRemainder
{
    // `%` on double is known only by its sign and size, so a wrong exact value must never be proved. It may be refuted
    // (a counterexample with another remainder) or undecided; "proved" would be silence from the analyzer.
    [Fact]
    public void DoubleRemainder_WrongExactValueIsNotProved()
    {
        const string source = """
            using Verifiable.Contracts;
            namespace Tv;
            [Verifiable]
            public static class R
            {
                public static double Rem(double x, double y)
                {
                    Spec.Requires(x == 5.5 && y == 2.0);
                    Spec.Ensures<double>(r => r == 99.0, "wrong exact remainder");
                    return x % y;
                }
            }
            """;
        var (refutations, problems) = TvOracle.Analyze(source);
        Assert.True(refutations.Count > 0 || problems.Count > 0, "a wrong remainder was proved");
    }
}
