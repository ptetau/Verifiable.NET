using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// <c>Max(a, b)</c> is <c>(ite (&gt;= a b) a b)</c>: each argument appears twice. A nested call
/// <c>Max(1, Max(2, Max(3, ... x)))</c> doubled the formula at every level, and 60 levels ran out of memory. On the
/// Windows CI runner that happened inside exception handling and crashed the test host (Internal CLR error 0x80131506).
/// The arguments of these helpers are now named once, so the formula grows linearly.
/// </summary>
public class DeepNestingTests
{
    private static string Nested(string helper, int levels)
    {
        var sb = new StringBuilder("x");
        for (var i = 0; i < levels; i++)
        {
            sb.Insert(0, $"System.Math.{helper}({i % 7}, ");
            sb.Append(')');
        }

        return sb.ToString();
    }

    [Theory]
    [InlineData("Max", "r >= 6")]
    [InlineData("Min", "r <= 0")]
    public async Task NestedMinMax_IsProvedWithoutBlowingUp(string helper, string claim)
    {
        var source = $$"""
            using Verifiable.Contracts;
            [Verifiable] public static class D {
                public static int M(int x)
                {
                    Spec.Ensures<int>(r => {{claim}}, "bound");
                    return {{Nested(helper, 80)}};
                }
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer());

        Assert.DoesNotContain(diags, d => d.Id is "VER101" or "VER102" or "VER103" or "AD0001");
    }

    [Fact]
    public async Task NestedMax_WrongClaim_IsRefuted()
    {
        var source = $$"""
            using Verifiable.Contracts;
            [Verifiable] public static class D {
                public static int M(int x)
                {
                    Spec.Ensures<int>(r => r >= 7, "wrong: the largest constant is 6");
                    return {{Nested("Max", 80)}};
                }
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer());

        Assert.Single(diags, d => d.Id == "VER102");
        Assert.DoesNotContain(diags, d => d.Id is "VER101" or "VER103" or "AD0001");
    }
}
