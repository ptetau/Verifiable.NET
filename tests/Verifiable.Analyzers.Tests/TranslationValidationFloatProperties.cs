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
