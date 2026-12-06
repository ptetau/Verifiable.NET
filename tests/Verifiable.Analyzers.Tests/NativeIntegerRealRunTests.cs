using System;
using System.Linq;
using GalaxyCheck;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Tests.TranslationValidation;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #244: in a 32-bit test host the translation-validation oracle runs the generated <c>nint</c> programs as written, with the
/// CLR's own native int, instead of the <c>int</c> rewrite. These tests prove that path is taken (the 32-bit job of
/// <c>.github/workflows/ci.yml</c> sets <c>VERIFIABLE_EXPECT_32BIT=1</c>) and that its answers equal the rewrite's. In a 64-bit host the path
/// is off, and they check that nothing ran with real nint.
/// </summary>
public class NativeIntegerRealRunTests
{
    /// <summary>At least this many generated programs must run with real nint in the 32-bit job.</summary>
    private const int MinimumPrograms = 25;

    private static bool Expect32 => Environment.GetEnvironmentVariable("VERIFIABLE_EXPECT_32BIT") == "1";

    [Fact]
    public void NarrowPrograms_RunWithRealNintIn32BitHost_AndAgreeWithTheRewrite()
    {
        var programs = TvGenerators.Program(TvType.Int, TvArith.Default, false, false, false, true, false)
            .Select(p => p with { Native = TvNative.Pinned })
            .Sample(iterations: 120, seed: 244);
        var before = TvOracle.RealNintPrograms;
        var ran = 0;
        foreach (var program in programs)
        {
            var inputs = TvGenerators.Inputs(TvType.Int, 4, false, false).Sample(iterations: 1, seed: 244 + ran).Single();
            var real = TvOracle.Execute(program, inputs);
            if (real is null)
            {
                continue;
            }

            ran++;
            if (!Environment.Is64BitProcess)
            {
                // The rewrite (nint written as int) is what a 64-bit host runs; a real 32-bit native int must give the same.
                var rewritten = TvOracle.Execute(program with { Native = TvNative.None }, inputs);
                if (rewritten is null)
                {
                    continue; // the int rewrite does not compile (a constant that overflows int), which real nint, a non-constant, accepts
                }

                Assert.Equal(rewritten, real);
            }
        }

        var realRuns = TvOracle.RealNintPrograms - before;
        // Other tests may run real programs at the same time, so the count can only be at least this test's own.
        Assert.True(Environment.Is64BitProcess ? realRuns == 0 : realRuns >= ran, $"{realRuns} real-nint runs for {ran} programs.");
        if (Expect32)
        {
            Assert.False(Environment.Is64BitProcess, "VERIFIABLE_EXPECT_32BIT is set but the test host is a 64-bit process.");
            Assert.True(realRuns >= MinimumPrograms, $"VERIFIABLE_EXPECT_32BIT is set, but only {realRuns} generated programs ran with real nint (expected at least {MinimumPrograms}).");
        }

        Console.WriteLine($"real-nint narrow programs run: {realRuns} (of {ran} compiled)");
    }

    [Fact]
    public void WidePrograms_RunWithRealNintIn32BitHost()
    {
        var programs = TvWideGenerators.Program("Int128", TvArith.Default, Platform.X86).Sample(iterations: 400, seed: 245);
        var withNint = programs.Count(p => System.Text.RegularExpressions.Regex.IsMatch(p.ToString(), @"\(nu?int\)"));
        Console.WriteLine($"wide programs with nint conversions: {withNint} of {programs.Count}");
        Assert.True(withNint >= MinimumPrograms, $"only {withNint} of the sampled wide programs convert through nint.");
        var before = TvWideOracle.RealNintPrograms;
        foreach (var program in programs)
        {
            var inputs = TvWideGenerators.Inputs(3).Sample(iterations: 1, seed: 245).Single();
            _ = TvWideOracle.Execute(program, inputs); // null: the program does not compile (a constant that overflows), not counted
        }

        var realRuns = TvWideOracle.RealNintPrograms - before;
        if (Environment.Is64BitProcess)
        {
            Assert.Equal(0, realRuns);
        }

        if (Expect32)
        {
            Assert.True(realRuns >= MinimumPrograms, $"VERIFIABLE_EXPECT_32BIT is set, but only {realRuns} generated wide programs ran with real nint (expected at least {MinimumPrograms}).");
        }

        Console.WriteLine($"real-nint wide programs run: {realRuns}");
    }
}
