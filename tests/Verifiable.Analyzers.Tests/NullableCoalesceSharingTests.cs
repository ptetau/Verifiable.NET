using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// A left-nested <c>??</c> chain used to repeat its left operand twice per level, so the formula doubled at every
/// level and 12 levels needed gigabytes (found by translation validation). The cause was the path condition at each join,
/// which repeated the conditions of both incoming edges. The lowerer now names it, and the other terms it uses twice.
/// </summary>
public class NullableCoalesceSharingTests
{
    private const int Levels = 16;

    private static string Chain(int levels)
    {
        var e = "n";
        for (var i = 0; i < levels; i++)
        {
            e = i % 2 == 0 ? $"({e} ?? m)" : $"({e} ?? (int?)(x + {i}))";
        }

        return e;
    }

    [Fact]
    public async Task DeepLeftNestedCoalesce_IsLinear()
    {
        var source = $$"""
            using Verifiable.Contracts;
            [Verifiable] public static class D {
                public static int Proved(int x, int? n, int? m)
                {
                    Spec.Requires(n == 6 && m == 1 && x == 0, "pinned");
                    Spec.Ensures<int>(r => r == 6, "n wins");
                    return {{Chain(Levels)}} ?? 0;
                }
                public static int Refuted(int x, int? n, int? m)
                {
                    Spec.Requires(n == null && m == 7 && x == 0, "pinned");
                    Spec.Ensures<int>(r => r == 6, "m wins, not 6");
                    return {{Chain(Levels)}} ?? 0;
                }
            }
            """;
        var watch = Stopwatch.StartNew();
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer());
        watch.Stop();

        Assert.DoesNotContain(diags, d => d.Id is "VER101" or "VER103" or "AD0001");
        var refuted = diags.Where(d => d.Id == "VER102").ToList();
        Assert.Single(refuted);
        Assert.Contains("Refuted", refuted[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(watch.Elapsed.TotalSeconds < 60, $"took {watch.Elapsed}");
    }
}
