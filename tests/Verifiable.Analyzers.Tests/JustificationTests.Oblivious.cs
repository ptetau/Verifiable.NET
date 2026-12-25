using System.Threading.Tasks;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>#364: a part that C# does not know about (nullable off, <c>!</c>), and a part named by a containing type.</summary>
public partial class JustificationTests
{
    private const string Parts = "public sealed record Square(int Size); public sealed record G<T>(T Value); " +
        "public record Shape(int Size); [Unverifiable] public sealed class S<T> { public T Value { get; init; } = default!; } public record Outer<T> { public sealed record Inner(T V); } ";

    private const string Off = "\n#nullable disable\n";

    [Theory]
    [InlineData("Read(G<Square> r) => r.Value.Size", "Read(new G<Square>(null))")]
    [InlineData("Read(G<Square> r) => r.Value.Size", "Read(new G<Square>(default))")]
    [InlineData("Read(G<G<Square>> r) => r.Value.Value.Size", "Read(new G<G<Square>>(new G<Square>(null)))")]
    [InlineData("Read((Square, int) r) => r.Item1.Size", "Read((null, 0))")]
    [InlineData("Read(S<Square> r) => r.Value.Size", "Read(new S<Square> { Value = null })")]
    [InlineData("Read(System.Collections.Generic.IReadOnlyList<Square> r) => r[0].Size", "Read(ImmutableList.Create<Square>((Square)null))")]
    [InlineData("Read(System.Collections.Generic.IReadOnlyList<Square> r) => r[0].Size", "Read(ImmutableList.Create<Square>(null, null))")]
    [InlineData("Read<T>(T r) where T : Shape => r.Size", "Read<Shape>(null)")]
    [InlineData("Read<T>(G<T> r) where T : Shape => r.Value.Size", "Read(new G<Shape>(null))")]
    [InlineData("Read(G<(Square, int)> r) => r.Value.Item1.Size", "Read(new G<(Square, int)>((null, 0)))")]
    [InlineData("Read(G<Square[]> r) => r.Value[0].Size", "Read(new G<Square[]>(new Square[] { null }))")]
    public async Task APartGivenWithNullableOff_IsReported_AndItThrows(string member, string call) =>
        await ReportedAndThrows(Class("public static int " + member + "; " + Off + "[Unverifiable] public static object Shell() => " + call + ";"));

    [Theory]
    [InlineData("Read(G<Square> r) => r.Value.Size", "Read(new G<Square>(null!))")]
    [InlineData("Read(G<Square> r) => r.Value.Size", "Read(new G<Square>(default(Square)!))")]
    [InlineData("Read(Outer<Square>.Inner r) => r.V.Size", "Read(new Outer<Square?>.Inner(null)!)")]
    [InlineData("Read(Outer<Square>.Inner r) => r.V.Size", "Read(new Outer<Square>.Inner(null!))")]
    [InlineData("Read(G<Outer<Square>.Inner> r) => r.Value.V.Size", "Read(new G<Outer<Square?>.Inner>(new Outer<Square?>.Inner(null))!)")]
    [InlineData("Read(S<Square> r) => r.Value.Size", "Read(new S<Square> { Value = null! })")]
    [InlineData("Read(System.Collections.Generic.IReadOnlyList<Square> r) => r[0].Size", "Read(ImmutableList.Create<Square>(item: null!))")]
    [InlineData("Read(G<(Square, int)> r) => r.Value.Item1.Size", "Read(new G<(Square, int)>((null!, 0)))")]
    public async Task APartThatCSharpOnlyWarnsAbout_IsReported_AndItThrows(string member, string call) =>
        await ReportedAndThrows(Class("public static int " + member + "; [Unverifiable] public static object Shell() => " + call + ";"));

    [Fact]
    public async Task ANullFromALibraryWithoutNullable_IsReported_AndItThrows() =>
        await ReportedAndThrows(Class("public static int Read(G<Square> r) => r.Value.Size; [Unverifiable] public static object Shell() => Read(new G<Square>(Old.Make()));") +
            Off + "public static class Old { public static N.Square Make() => null; }");

    [Theory]
    [InlineData("Read(G<Square> r) => r.Value.Size", "Read(new G<Square>(new Square(1)))")]
    [InlineData("Read(G<Square> r) => r.Value.Size", "Read(new G<Square>(Old() ?? new Square(1)))")]
    [InlineData("Read(Outer<Square>.Inner r) => r.V.Size", "Read(new Outer<Square>.Inner(new Square(1)))")]
    [InlineData("Read<T>(T r) where T : Shape => r.Size", "Read<Shape>(new Shape(1))")]
    public async Task ACertainPartGivenWithNullableOff_IsAccepted(string member, string call) =>
        Assert.Empty(await Refusals(Program(Parts + Class("[Unverifiable] static Square Old() => null!; public static int " + member + "; " + Off +
            "[Unverifiable] public static object Shell() => " + call + ";"))));

    private static async Task ReportedAndThrows(string members)
    {
        var source = Program(Parts + members);
        Assert.Contains(await Refusals(source).ConfigureAwait(false), d => d.Id is "VER008");
        AssertThrows(source);
    }
}
