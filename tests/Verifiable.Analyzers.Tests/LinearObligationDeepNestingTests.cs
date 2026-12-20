using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #327: <c>ContainsMustConsumeElement</c> walks type arguments to find a <c>[MustConsume]</c> token. Past its depth cap it
/// must not answer "holds no token": a token nested 17 levels deep is still a token that VER007 must track.
/// </summary>
public class LinearObligationDeepNestingTests
{
    private static string Source(int depth, string leaf)
    {
        var type = leaf;
        for (var i = 0; i < depth; i++)
        {
            type = $"Box<{type}>";
        }

        return $$"""
            using Verifiable.Contracts;

            namespace LinearDomain;

            [MustConsume]
            public readonly record struct PendingCommit(int Id);

            public readonly record struct Box<T>(T Value);

            public static class Workflow
            {
                public static {{type}} Make() => default;

                public static void Drop()
                {
                    Make();
                }
            }
            """;
    }

    private static async Task<bool> RefusedAsync(int depth, string leaf)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(Source(depth, leaf), new LinearObligationAnalyzer()).ConfigureAwait(false);
        Assert.DoesNotContain(diags, d => string.Equals(d.Id, "AD0001", System.StringComparison.Ordinal));
        return diags.Any(d => string.Equals(d.Id, "VER007", System.StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(40)]
    public async Task TokenNestedInGenericRecords_DroppedReturn_ReportsVER007(int depth) =>
        Assert.True(await RefusedAsync(depth, "PendingCommit"));

    [Fact]
    public async Task TokenBeyondTheDepthCap_IsRefusedNotTreatedAsNoToken() =>
        Assert.True(await RefusedAsync(70, "PendingCommit"));

    [Theory]
    [InlineData(17)]
    [InlineData(40)]
    public async Task DeepTypeWithNoToken_IsStillAccepted(int depth) =>
        Assert.False(await RefusedAsync(depth, "int"));

    [Fact]
    public async Task TokenFreeTypeBeyondTheDepthCap_IsRefusedBecauseTheWalkCannotLookFurther() =>
        Assert.True(await RefusedAsync(70, "int"));

    // The cap is 64: the type at depth 65 is the first one the walk cannot look into.
    [Theory]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(66)]
    public async Task TokenAtTheDepthCapBoundary_IsAlwaysRefused(int depth) =>
        Assert.True(await RefusedAsync(depth, "PendingCommit"));

    [Theory]
    [InlineData(64, false)]
    [InlineData(65, false)]
    [InlineData(66, true)]
    public async Task TokenFreeTypeAtTheDepthCapBoundary_IsRefusedFromDepth66(int depth, bool refused) =>
        Assert.Equal(refused, await RefusedAsync(depth, "int"));
}
