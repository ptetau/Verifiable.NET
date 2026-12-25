using System.Threading.Tasks;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>#364, review of #445.</summary>
public partial class JustificationTests
{
    private const string Holders = "public record Nest<T> { public enum Kind { A } public readonly record struct Tag(int N); } " +
        "[Unverifiable] public class W<T>(T v) { public T V { get; } = v; } ";

    private static string Ones(int n, string first) => "(" + first + string.Concat(System.Linq.Enumerable.Repeat(", 1", n - 1)) + ")";

    [Theory]
    [InlineData("public static int Read<T>(Square s, T t) => s.Size; " + Off + "[Unverifiable] public static object Shell() => Read(null, new System.ValueTuple<int>(1));")]
    [InlineData("public static int Read<T>(T t, Square s) => s.Size; " + Off + "[Unverifiable] public static object Shell() => Read(new System.ValueTuple<Square>(new Square(1)), null);")]
    [InlineData("public static int Read(G<W<Square>> r) => r.Value.V.Size; " + Off + "[Unverifiable] public static object Shell() => Read(new G<W<Square>>(new W<Square>(null)));")]
    [InlineData("public static int Read(G<W<Square>> r) => r.Value.V.Size; [Unverifiable] public static object Shell() => Read(new G<W<Square>>(new W<Square>(null!)));")]
    public async Task AReviewedFalseAcceptance_IsReported_AndItThrows(string members) => await ReportedAndThrows(Holders + Class(members));

    [Theory]
    [InlineData(8)]
    [InlineData(9)]
    public async Task ALongTupleGivenWithNullableOff_IsReported_AndItThrows(int length)
    {
        var type = Ones(length, "Square").Replace("1", "int", System.StringComparison.Ordinal);
        await ReportedAndThrows(Holders + Class("public static int Read(G<" + type + "> r) => r.Value.Item1.Size; " + Off +
            "[Unverifiable] public static object Shell() => Read(new G<" + type + ">(" + Ones(length, "null") + "));"));
    }

    [Theory]
    [InlineData("Nest<Square>.Kind k")]
    [InlineData("Nest<Square>.Tag k")]
    public async Task ANestedTypeThatStoresNothingOfItsContainer_IsAccepted(string parameter) =>
        await Accepted("public static int Read(" + parameter + ") => 0; [Unverifiable] public static int Shell(" + parameter + ") => Read(k);");

    /// <summary>#364, also with the boundary off: a .NET struct nested in a generic compares its container's values.</summary>
    [Theory]
    [InlineData("public static bool Read(List<Ev>.Enumerator a, List<Ev>.Enumerator b) => a.Equals(b);", "Read(e, e)")]
    [InlineData("public sealed record H(List<Ev>.Enumerator E); public static bool Read(H a, H b) => a == b;", "Read(new H(e), new H(e))")]
    [InlineData("public static bool Read((List<Ev>.Enumerator, int) a, (List<Ev>.Enumerator, int) b) => a.Equals(b);", "Read((e, 0), (e, 0))")]
    public async Task AnEqualityThroughADotNetNestedStruct_IsRefused_AndItThrows(string members, string call)
    {
        var source = "using System.Collections.Generic;\n" + Program("public sealed record Ev(int N) { " +
            "[Unverifiable] public bool Equals(Ev? other) => throw new System.NullReferenceException(); [Unverifiable] public override int GetHashCode() => 0; } " +
            Class(members + " [Unverifiable] public static object Shell() { var list = new List<Ev> { new Ev(1) }; var e = list.GetEnumerator(); e.MoveNext(); return " + call + "; }"));
        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(source, buildProperties: null, new VerifiableGatekeeperAnalyzer(), new Smt.VerifiableSmtAnalyzer()).ConfigureAwait(true);
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" || d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.Id.StartsWith("CS", System.StringComparison.Ordinal));
        Assert.Contains(diags, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.Id is not "VER104");
        AssertThrows(source);
    }

    private static async Task Accepted(string members) =>
        Assert.DoesNotContain(await Refusals(Program(Parts + Holders + Class(members))).ConfigureAwait(false), d => d.Id is "VER008");
}
