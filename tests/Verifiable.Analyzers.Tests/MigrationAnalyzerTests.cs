using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Requirement R8 (#88): a migration is proved for every valid old value, so it may not narrow them with a
/// precondition (VER112), and a field counts as read only when its data can reach the new value: not in a
/// contract, and through a helper only for the fields the helper reads.
/// </summary>
public sealed class MigrationAnalyzerTests
{
    private const string Types = """
        using Verifiable.Contracts;

        public sealed record OldStay(int Nights, int Guests, string Notes)
        {
            [Invariant("Stays are 1 to 30 nights.")]
            public bool ShortStay => Nights >= 1 && Nights <= 30;
        }

        public sealed record NewStay(int Nights, int Adults);

        [Verifiable]
        public static class Migrations
        {

        """;

    private static async Task<List<Diagnostic>> Run(string members)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(Types + members + "\n}\n", new MigrationAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id.StartsWith("CS") && d.Severity == DiagnosticSeverity.Error);
        return diags.Where(d => d.Id is "VER112" or "VER113" or "VER114").ToList();
    }

    private static string[] Unnamed(IEnumerable<Diagnostic> diags) =>
        diags.Where(d => d.Id == "VER113").Select(d => d.GetMessage().Split('`')[3]).OrderBy(n => n).ToArray();

    [Theory]
    [InlineData("Spec.Requires(old.Nights <= 14, \"Short stays.\");", "Spec.Requires")]
    [InlineData("Spec.RequiresWhen(old.Guests > 2, old.Nights <= 14, \"Short group stays.\");", "Spec.RequiresWhen")]
    public async Task APrecondition_IsInvalid(string precondition, string named)
    {
        var diags = await Run($$"""
                [Migration(Drops = new[] { "Notes" })]
                public static NewStay Migrate(OldStay old)
                {
                    {{precondition}}
                    return new NewStay(old.Nights > 14 ? 14 : old.Nights, old.Guests);
                }
            """);
        var hit = Assert.Single(diags);
        Assert.Equal("VER112", hit.Id);
        Assert.Contains(named, hit.GetMessage());
        Assert.Contains("every valid old value", hit.GetMessage());
    }

    [Fact]
    public async Task APostcondition_IsAllowed_AndItsReadsDoNotCount()
    {
        var diags = await Run("""
                [Migration]
                public static NewStay Migrate(OldStay old)
                {
                    Spec.Ensures<NewStay>(r => r.Nights <= old.Nights && old.Notes.Length >= 0, "Never longer.");
                    return new NewStay(old.Nights > 14 ? 14 : old.Nights, old.Guests);
                }
            """);
        Assert.Equal(new[] { "Notes" }, Unnamed(diags));
        Assert.DoesNotContain(diags, d => d.Id == "VER112");
    }

    [Fact]
    public async Task AFieldOnlyNamedInNameof_IsNotRead()
    {
        var diags = await Run("""
                [Migration]
                public static NewStay Migrate(OldStay old) => new NewStay(old.Nights > 14 ? 14 : old.Nights, nameof(old.Notes).Length > 0 ? old.Guests : 1);
            """);
        Assert.Equal(new[] { "Notes" }, Unnamed(diags));
    }

    [Fact]
    public async Task AHelperGivenTheWholeValue_CountsTheFieldsItReads_Transitively()
    {
        const string Helpers = """
                public static int Cap(OldStay s) => Clamp(s);

                private static int Clamp(OldStay s) => s.Nights > 14 ? 14 : s.Nights;

                public static int Adults(OldStay s)
                {
                    Spec.Requires(s.Notes.Length >= 0, "Contracts do not count.");
                    return s.Guests;
                }
            """;
        var diags = await Run(Helpers + """
                [Migration]
                public static NewStay Migrate(OldStay old) => new NewStay(Cap(old), Adults(old));
            """);
        Assert.Equal(new[] { "Notes" }, Unnamed(diags));

        Assert.Empty(await Run(Helpers + """
                [Migration(Drops = new[] { "Notes" })]
                public static NewStay Migrate(OldStay old) => new NewStay(Cap(old), Adults(old));
            """));

        // Listing a field the helper reads is wrong.
        var listed = await Run(Helpers + """
                [Migration(Drops = new[] { "Notes", "Nights" })]
                public static NewStay Migrate(OldStay old) => new NewStay(Cap(old), Adults(old));
            """);
        Assert.Contains(listed, d => d.Id == "VER114" && d.GetMessage().Contains("`Nights`") && d.GetMessage().Contains("reads it"));
    }

    [Fact]
    public async Task ARecursiveHelper_IsFollowedOnce()
    {
        var diags = await Run("""
                public static int Walk(OldStay s, int n)
                {
                    Spec.Requires(n >= 0 && n <= 3, "Small.");
                    Spec.Decreases(n, "Counts down.");
                    return n == 0 ? s.Nights : Walk(s, n - 1);
                }

                [Migration]
                public static NewStay Migrate(OldStay old) => new NewStay(Walk(old, 3) > 14 ? 14 : 1, old.Guests);
            """);
        Assert.Equal(new[] { "Notes" }, Unnamed(diags));
    }

    [Fact]
    public async Task AWholeValueUseThatCannotBeFollowed_CountsAsReadingNone()
    {
        // A local copy, and a helper that takes the value as `object`: neither is followed, so every field must be
        // listed, and the message says why.
        var diags = await Run("""
                public static int Count(object o) => 1;

                [Migration]
                public static NewStay Migrate(OldStay old)
                {
                    var copy = old;
                    return new NewStay(Count(old), copy.Guests);
                }
            """);
        Assert.Equal(new[] { "Guests", "Nights", "Notes" }, Unnamed(diags));
        Assert.All(diags, d => Assert.Contains("Using `old` whole", d.GetMessage()));

        Assert.Empty(await Run("""
                public static int Count(object o) => 1;

                [Migration(Drops = new[] { "Nights", "Guests", "Notes" })]
                public static NewStay Migrate(OldStay old) => new NewStay(Count(old), 1);
            """));
    }
}
