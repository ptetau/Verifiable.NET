using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Verifiable.Analyzers.Smt;
using Verifiable.Core;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The facts the analyzer states about <c>Math.Exp</c>, <c>Sin</c>, <c>Pow</c> and the other C library functions (#199) are
/// the ones glibc satisfies on Linux (probed with scripts/probes/FloatMath), but Windows and macOS run their own C library.
/// This test evaluates the very facts the lowerer asserts (<see cref="CfgSsaLowerer.TranscendentalFacts"/> and
/// <see cref="CfgSsaLowerer.RoundDigitsFacts"/>) over a fixed set of inputs on the runtime and operating system the tests run
/// on, and fails on any input whose result breaks one. It runs in every CI job, so each platform checks its own library.
/// </summary>
public class FloatMathPlatformFactsTests
{
    private static readonly double[] Specials =
    [
        double.NaN, double.PositiveInfinity, double.NegativeInfinity, 0.0, -0.0, 1, -1, 0.5, -0.5, 2, -2, 3, -3, 10, -10, 0.1,
        1.5, -1.5, 2.5, -2.5, 1e-310, -1e-310, double.Epsilon, -double.Epsilon, 1e-45, double.MaxValue, -double.MaxValue,
        float.MaxValue, 1e300, -1e300, 1e38, 709, 709.78, 710, -708, -745, -746, 88, 88.7, 89, -87, -103, -104, 1e16, 1e22,
        Math.PI, -Math.PI, Math.PI / 2, -Math.PI / 2, Math.E, 1.0000000000000002, 0.9999999999999999, 1.0000001, 0.99999994,
        1e10, 1e-5, 1e-6, 1.0000011, 0.9999989, 123.456, -0.001, 1e-8, 5e-324, 0.7, 1 - 1e-7, 1 + 1e-7,
    ];

    /// <summary>The specials, their neighbours one step up and down, and pseudo-random values around 1, in both types.</summary>
    private static double[] Inputs(bool single)
    {
        double R(double v) => single ? (float)v : v;
        var rng = new Random(199);
        var list = new List<double>();
        foreach (var v in Specials)
        {
            var w = R(v);
            list.Add(w);
            list.Add(single ? MathF.BitIncrement((float)w) : Math.BitIncrement(w));
            list.Add(single ? MathF.BitDecrement((float)w) : Math.BitDecrement(w));
        }

        for (var i = 0; i < 120; i++)
        {
            list.Add(R((rng.NextDouble() - 0.5) * Math.Pow(10, rng.Next(-8, 4))));
            list.Add(R(1 + (rng.NextDouble() - 0.5) * Math.Pow(10, rng.Next(-9, -1))));
        }

        return list.Distinct().ToArray();
    }

    private static string Lit(double v, bool single) => single ? SmtFloat.Literal((float)v) : SmtFloat.Literal(v);

    /// <summary>The first case whose facts are false, or null when every case holds. Each case is a list of ground facts.</summary>
    private static string? FirstViolation(List<(string Where, List<string> Facts)> cases)
    {
        // One script: some case has a fact that is false. Ground terms, so Z3 only evaluates them.
        string Any(IEnumerable<(string Where, List<string> Facts)> some) =>
            "(assert (or " + string.Join(" ", some.Select(c => $"(not (and {string.Join(" ", c.Facts)}))")) + "))";
        var all = Z3SolverRunner.Execute(Any(cases));
        Assert.True(all.Status is SmtStatus.Sat or SmtStatus.Unsat, $"Z3 gave {all.Status}: {all.ErrorMessage}");
        if (all.Status == SmtStatus.Unsat) return null;
        foreach (var c in cases)
        {
            if (Z3SolverRunner.Execute(Any([c])).Status == SmtStatus.Sat) return c.Where;
        }

        return "a case that could not be pinned down";
    }

    private static void AssertNoViolation(string function, List<(string Where, List<string> Facts)> cases)
    {
        var violation = FirstViolation(cases);
        Assert.True(violation is null,
            $"{function}: this platform's math library breaks a fact the analyzer states, at {violation} " +
            $"(runtime {Environment.Version}, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}). " +
            "The model in CfgSsaLowerer.FloatMath.cs must be loosened for this input, or the function refused.");
    }

    private static string Show(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnaryFunctions_SatisfyTheStatedFacts(bool single)
    {
        var sort = single ? SmtFloat.Single : SmtFloat.Double;
        var inputs = Inputs(single);
        var functions = new (string Name, Func<double, double> Double, Func<float, float> Single)[]
        {
            ("Exp", Math.Exp, MathF.Exp), ("Log", Math.Log, MathF.Log), ("Log2", Math.Log2, MathF.Log2), ("Log10", Math.Log10, MathF.Log10),
            ("Cbrt", Math.Cbrt, MathF.Cbrt), ("Sin", Math.Sin, MathF.Sin), ("Cos", Math.Cos, MathF.Cos), ("Tan", Math.Tan, MathF.Tan),
            ("Asin", Math.Asin, MathF.Asin), ("Acos", Math.Acos, MathF.Acos), ("Atan", Math.Atan, MathF.Atan),
            ("Sinh", Math.Sinh, MathF.Sinh), ("Cosh", Math.Cosh, MathF.Cosh), ("Tanh", Math.Tanh, MathF.Tanh),
        };
        foreach (var (name, d, f) in functions)
        {
            var cases = inputs.Select(x =>
            {
                var r = single ? f((float)x) : d(x);
                var facts = CfgSsaLowerer.TranscendentalFacts(name, [Lit(x, single)], Lit(r, single), sort);
                return ($"{name}({Show(x)}) = {Show(r)}", facts);
            }).ToList();
            AssertNoViolation(name + (single ? " (float)" : " (double)"), cases);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BinaryFunctions_SatisfyTheStatedFacts(bool single)
    {
        var sort = single ? SmtFloat.Single : SmtFloat.Double;
        var inputs = Inputs(single);
        // Every special with every other, so Pow(NaN, 0), Atan2(-0, -1) and Hypot(Infinity, NaN) are all covered.
        var pairs = new List<(double X, double Y)>();
        foreach (var x in Specials.Select(v => single ? (float)v : v).Distinct())
            foreach (var y in Specials.Select(v => single ? (float)v : v).Distinct())
                pairs.Add((x, y));
        var rng = new Random(2);
        for (var i = 0; i < 400; i++)
            pairs.Add((inputs[rng.Next(inputs.Length)], inputs[rng.Next(inputs.Length)]));

        foreach (var name in new[] { "Pow", "Atan2", "Hypot" })
        {
            var cases = pairs.Select(p =>
            {
                double r;
                if (single)
                {
                    var (a, b) = ((float)p.X, (float)p.Y);
                    r = name switch { "Pow" => MathF.Pow(a, b), "Atan2" => MathF.Atan2(a, b), _ => float.Hypot(a, b) };
                }
                else
                {
                    r = name switch { "Pow" => Math.Pow(p.X, p.Y), "Atan2" => Math.Atan2(p.X, p.Y), _ => double.Hypot(p.X, p.Y) };
                }

                var facts = CfgSsaLowerer.TranscendentalFacts(name, [Lit(p.X, single), Lit(p.Y, single)], Lit(r, single), sort);
                return ($"{name}({Show(p.X)}, {Show(p.Y)}) = {Show(r)}", facts);
            }).ToList();
            AssertNoViolation(name + (single ? " (float)" : " (double)"), cases);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RoundWithDigits_SatisfiesTheStatedBound(bool single)
    {
        var sort = single ? SmtFloat.Single : SmtFloat.Double;
        var inputs = Inputs(single);
        // .NET 8 to 10 and .NET 11 round differently in the last digit; both must stay within the bound.
        var amounts = new List<double>(inputs) { 18.826, 0.125, 0.375, 2.675, 1.005, 0.285, 1.45, 5.015, 1e15 + 0.5, 4503599627370497.5, 8388608.5 };
        var cases = new List<(string Where, List<string> Facts)>();
        for (var digits = 1; digits <= (single ? 6 : 15); digits += digits < 4 ? 1 : 5)
        {
            for (var mode = 0; mode <= 4; mode++)
            {
                foreach (var a in amounts)
                {
                    var x = single ? (float)a : a;
                    var m = (MidpointRounding)mode;
                    var r = single ? MathF.Round((float)x, digits, m) : Math.Round(x, digits, m);
                    cases.Add(($"Round({Show(x)}, {digits}, {m}) = {Show(r)}",
                        CfgSsaLowerer.RoundDigitsFacts(Lit(x, single), Lit(r, single), sort, digits, mode)));
                }
            }
        }

        AssertNoViolation("Round" + (single ? " (float)" : " (double)"), cases);
    }
}
