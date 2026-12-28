using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Verifiable.Analyzers;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The code frame of a report in code mapped by <c>#line</c>, as a Razor page compiles to: it shows the line that was
/// reported, numbered as the file it came from numbers it (#364), not whatever the generated file holds at that number.
/// </summary>
public class MappedExcerptTests
{
    [Theory]
    [InlineData("#line 3 \"Home.razor\"", "3 | ")]
    [InlineData("#line 400 \"Home.razor\"", "400 | ")]
    public async Task TheFrameShowsTheReportedLine(string directive, string gutter)
    {
        var source = $$"""
            using Verifiable.Contracts;

            [Verifiable]
            public static class Core
            {
                public static int Guarded(int x)
                {
                    Spec.Requires(x >= 0, "not negative");
                    return x;
                }
            }

            public static class Page
            {
            {{directive}}
                public static int Show(int x) => Core.Guarded(x);
            #line default
            }
            """;

        var diagnostics = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(source, InboundBoundaryCrossingTests.EnforceOpts, new InboundBoundaryAnalyzer());

        var message = Assert.Single(diagnostics, d => d.Id is "VER008").GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("Home.razor", message, System.StringComparison.Ordinal);
        var lines = message.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var shown = lines.FindIndex(l => l.Contains(gutter, System.StringComparison.Ordinal));
        Assert.True(shown >= 0 && lines[shown].EndsWith("public static int Show(int x) => Core.Guarded(x);", System.StringComparison.Ordinal), message);
        Assert.Contains("^^^^^^^^^^^^^^^", lines[shown + 1], System.StringComparison.Ordinal);
    }
}
