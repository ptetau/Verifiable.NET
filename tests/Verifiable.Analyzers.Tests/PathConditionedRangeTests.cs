using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #149: a value read on one path is a real C# value only on that path. Its type's range (and a string's length
/// bound) used to be assumed on every path, so reading <c>int.Abs(x)</c> where <c>x != int.MinValue</c> made every
/// path with <c>x == int.MinValue</c> look unreachable. The facts are now assumed under the path condition.
/// </summary>
public class PathConditionedRangeTests
{
    private static async Task<List<string>> AnalyzeAsync(string source, bool allowUndecided = false)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync("using System;\nusing Verifiable.Contracts;\n" + source, new VerifiableSmtAnalyzer());
        var problems = diags.Where(d => d.Id is "VER101" or "AD0001" || (d.Id == "VER103" && !allowUndecided)).Select(d => d.Id + ": " + d.GetMessage()).ToList();
        Assert.True(problems.Count == 0, string.Join("\n", problems));
        return diags.Where(d => d.Id == "VER102").Select(d => d.GetMessage()).ToList();
    }

    private static async Task AssertRefutedAsync(string source, string message, bool allowUndecided = false)
    {
        var errors = await AnalyzeAsync(source, allowUndecided);
        Assert.Contains(errors, e => e.Contains(message, System.StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("int", "int.Abs", "int.MinValue")]
    [InlineData("long", "long.Abs", "long.MinValue")]
    [InlineData("int", "Math.Abs", "int.MinValue")]
    public async Task AbsOnOnePath_DoesNotRuleOutMinValueElsewhere(string type, string abs, string min)
    {
        await AssertRefutedAsync($$"""
            [Verifiable]
            public static class A
            {
                public static int F({{type}} x, bool flag)
                {
                    Spec.Ensures<int>(r => r == 1, "Always one.");
                    if (!flag && x != {{min}})
                    {
                        return {{abs}}(x) >= 0 ? 1 : 2;
                    }

                    if (flag && x == {{min}})
                    {
                        return 999;
                    }

                    return 1;
                }
            }
            """, "Always one.",
            // The path under test is the second one: it must be refuted. The first path's check is a 64-bit query
            // that Z3 5.3.3 needs about 0.7 s for (large bounds), so on a loaded CI machine it can time out (VER103).
            // That is an undecided answer on another obligation, not a proof, so it is allowed here.
            allowUndecided: type == "long");
    }

    [Fact]
    public async Task AbsOnItsOwnPath_IsStillKnownToBeInRange()
    {
        Assert.Empty(await AnalyzeAsync("""
            [Verifiable]
            public static class A
            {
                public static int F(int x)
                {
                    Spec.Ensures<int>(r => r >= 0, "Not negative.");
                    if (x != int.MinValue)
                    {
                        return int.Abs(x);
                    }

                    return 0;
                }
            }
            """));
    }

    [Fact]
    public async Task FieldOfAnObjectBuiltOnOnePath_DoesNotConstrainOtherPaths()
    {
        await AssertRefutedAsync("""
            [Verifiable]
            public sealed record Box(int X);

            [Verifiable]
            public static class A
            {
                public static int F(int x)
                {
                    Spec.Ensures<int>(r => r != 999, "Never 999.");
                    if (x < int.MaxValue)
                    {
                        return new Box(x + 1).X > x ? 1 : 2;
                    }

                    return 999;
                }
            }
            """, "Never 999.");
    }

    [Fact]
    public async Task StringLengthBound_UnderCheckedArithmetic_HoldsOnlyWhereTheStringIsBuilt()
    {
        // A concatenation of two long strings would not fit a .NET string, but that only matters where it is built.
        // Z3 may not find a string that long in time (VER103); either way the false proof is gone.
        var diags = await AnalyzerTestHarness.AnalyzeAsync("using System;\nusing Verifiable.Contracts;\n" + """
            [Verifiable]
            [CheckedArithmetic]
            public static class A
            {
                public static int F(string s, bool flag)
                {
                    Spec.Requires(s != null, "A string.");
                    Spec.Ensures<int>(r => r >= 0, "Not negative.");
                    if (flag)
                    {
                        return (s + s).Length;
                    }

                    return s.Length > 600000000 ? -1 : 0;
                }
            }
            """, new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id is "VER101" or "AD0001");
        Assert.Contains(diags, d => d.Id is "VER102" or "VER103" && d.GetMessage().Contains("Not negative."));
    }
}
