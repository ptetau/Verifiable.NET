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

/// <summary>
/// The 128-bit programs with conversions through <c>nint</c> and <c>nuint</c> as well, built for x64 and for x86 (each pins the
/// width of <c>nint</c>). The CLR of the test run is 64-bit, so the program is run with <c>nint</c> written as the type of the
/// platform's width (<c>long</c>, or <c>int</c> for x86), which is what the conversions' IL does in such a process.
/// </summary>
public class TranslationValidationWideNativeProperties
{
    private const int Iterations = 8;

    [Property(Iterations = Iterations, Seed = 7321, ShrinkLimit = 60)]
    public Property Int128X64_AnalyzerAgreesWithClr() => TvWideProperty.Agrees("Int128", TvArith.Default, Microsoft.CodeAnalysis.Platform.X64);

    [Property(Iterations = Iterations, Seed = 7322, ShrinkLimit = 60)]
    public Property Int128X86_AnalyzerAgreesWithClr() => TvWideProperty.Agrees("Int128", TvArith.Default, Microsoft.CodeAnalysis.Platform.X86);

    [Property(Iterations = Iterations, Seed = 7323, ShrinkLimit = 60)]
    public Property UncheckedUInt128X86_AnalyzerAgreesWithClr() => TvWideProperty.Agrees("UInt128", TvArith.Unchecked, Microsoft.CodeAnalysis.Platform.X86);

    [Property(Iterations = Iterations, Seed = 7324, ShrinkLimit = 60)]
    public Property UInt128X64_AnalyzerAgreesWithClr() => TvWideProperty.Agrees("UInt128", TvArith.Default, Microsoft.CodeAnalysis.Platform.X64);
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
    [Xunit.InlineData("Int128", TvArith.Default, "x86:unchecked((Int128)(nint)(x))")]
    [Xunit.InlineData("Int128", TvArith.Default, "x86:checked((Int128)(nint)(x))")]
    [Xunit.InlineData("Int128", TvArith.Default, "x64:checked((Int128)(nuint)(x))")]
    [Xunit.InlineData("UInt128", TvArith.Default, "x86:checked((UInt128)(nint)(x))")]
    [Xunit.InlineData("UInt128", TvArith.Default, "x64:unchecked((UInt128)(nint)(x))")]
    public void EdgeValues_AnalyzerAgreesWithClr(string t, TvArith arithmetic, string result)
    {
        var platform = result.Contains("x86:", System.StringComparison.Ordinal) ? Microsoft.CodeAnalysis.Platform.X86
            : result.Contains("x64:", System.StringComparison.Ordinal) ? Microsoft.CodeAnalysis.Platform.X64 : Microsoft.CodeAnalysis.Platform.AnyCpu;
        result = result.Replace("x86:", "", System.StringComparison.Ordinal).Replace("x64:", "", System.StringComparison.Ordinal);
        var program = new WProgram(t, arithmetic, System.Collections.Immutable.ImmutableArray<string>.Empty, result, platform);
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
