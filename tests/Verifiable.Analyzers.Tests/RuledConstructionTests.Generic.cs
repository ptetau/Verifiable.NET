using System.Threading.Tasks;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// A constructor of a constructed generic type is followed as one of a non-generic type is (#366): each program is run,
/// its value is proved, and the value one more than it is refused.
/// </summary>
public partial class RuledConstructionTests
{
    private const string Id = """
        using Verifiable.Contracts;
        [TypeAlias<int>("An id is positive.")]
        public readonly partial record struct Id { public static bool IsValid(int value) => value > 0; }

        """;

    private const string StoresN = "{ public Box(int n) { N = n; } public int N { get; } }";

    private static string Maker(string body, int result) =>
        "[Verifiable] public static class Maker { public static int Make() { Spec.Ensures<int>(r => r == " + result.ToString(System.Globalization.CultureInfo.InvariantCulture) + "); " + body + " } }";

    [Theory]
    [InlineData("public sealed record Box<T> " + StoresN, "return new Box<string>(1).N;", 1)]
    [InlineData("public readonly struct Box<T> " + StoresN, "return new Box<int>(1).N;", 1)]
    [InlineData("public readonly record struct Box<T> " + StoresN, "return new Box<Id>(1).N;", 1)]
    [InlineData("public static class Out<T> { public sealed record Box " + StoresN + " }", "return new Out<string>.Box(1).N;", 1)]
    [InlineData("public static class Out<T> { public sealed record Box<U> { public Box(T t, U u) { First = t; Second = u; } public T First { get; } public U Second { get; } } }",
        "var b = new Out<int>.Box<string>(4, \"ab\"); return b.First + b.Second.Length;", 6)]
    [InlineData("public sealed record Box<T> { public Box(T item) { Item = item; } public T Item { get; } }", "return new Box<int>(5).Item;", 5)]
    [InlineData("public readonly struct Box<T> { public readonly T Item; public Box(T item) => Item = item; }", "return new Box<string>(\"ab\").Item.Length;", 2)]
    [InlineData("public sealed record Box<T> { public Box(T item) { Item = item; } public T Item { get; } }", "return new Box<Id>(Id.From(3)).Item.Value;", 3)]
    [InlineData("public sealed record Box<T> { public Box(int n) { Spec.Requires(n > 0 && n < 100, \"p\"); N = n * 2; } public int N { get; } }", "return new Box<string>(2).N;", 4)]
    [InlineData("public sealed record Box<T> { public Box(int n) { Spec.Ensures(N == n); N = n; } public int N { get; } }", "return new Box<string>(2).N;", 2)]
    [InlineData("public sealed record Box<T> { public Box(T item) { Item = item; } public T Item { get; } }",
        "var a = new Box<int>(7); var b = new Box<string>(\"ab\"); var c = new Box<int>(1); return a.Item * 100 + b.Item.Length * 10 + c.Item;", 721)]
    [InlineData("public sealed partial record Box<T> { public Box(T item, int n) { Item = item; N = n; VerifiableEntry.Built(this); } public T Item { get; } public int N { get; } [Invariant(\"x\")] public bool Ok => N > 0; }",
        "return new Box<string>(\"a\", 2).N;", 2)]
    [InlineData("public static partial class Out<T> { public sealed partial record Box { public Box(T item, int n) { Item = item; N = n; VerifiableEntry.Built(this); } public T Item { get; } public int N { get; } [Invariant(\"x\")] public bool Ok() => N > 0; } }",
        "return new Out<Id>.Box(Id.From(2), 2).Item.Value;", 2)]
    [InlineData("public readonly partial record struct Box<T> { [System.Text.Json.Serialization.JsonConstructor] public Box(T item, int n) { Item = item; N = n; VerifiableEntry.Built(this); } public T Item { get; } public int N { get; } [Invariant(\"x\")] public bool Ok => N > 0; }",
        "return new Box<int>(8, 2).Item;", 8)]
    [InlineData("public record Base<T>(T Item); public sealed record Box<T>(T Item, int N) : Base<T>(Item);", "return new Base<int>(3).Item + new Box<int>(4, 5).Item + new Box<int>(4, 5).N;", 12)]
    [InlineData("public sealed record Box<T> { " + Holds + " }", "return new Box<string>(null!).Item is null ? 1 : 2;", 1)]
    [InlineData("public sealed record Box<T> { public Box(T item, int n) { Item = item; N = n; } public T Item { get; } public int N { get; } }",
        "return Fill<int>(9, 4) + Fill<string>(\"a\", 6); } static int Fill<U>(U u, int n) where U : notnull { Spec.Requires(n == 4 || n == 6, \"n\"); Spec.Ensures<int>(r => r == n); return new Box<U>(u, n).N;", 10)]
    [InlineData("public sealed record Box<T> { public Box(int n) { N = n; } public int N { get; } public T? Item { get; } }", "return new Box<Id>(1).Item.Value;", 0)]
    public async Task AGenericConstructor_IsFollowed(string type, string body, int result)
    {
        var source = Id + "[Verifiable] " + type + "\n";
        Assert.Equal(result, Run(source + Probe(body)));
        var errors = await Errors(source + Maker(body, result));
        Assert.True(errors.Length == 0, errors);
        Assert.Matches("VER102 \\w+ of Maker.Make", await Errors(source + Maker(body, result + 1)));
    }

    private const string Holds = "public Box(T item) { Item = item; } public T Item { get; }";

    [Theory]
    [InlineData("public sealed record Box<T> { public Box(int n) { Spec.Requires(n > 0, \"p\"); N = n; } public int N { get; } }", "new Box<string>(0)", @"VER102 \w+ of Maker\.Make")]
    [InlineData("public sealed partial record Box<T> { public Box(int n) { N = n; VerifiableEntry.Built(this); } public int N { get; } [Invariant(\"x\")] public bool Ok => N > 0; }", "new Box<string>(0)", @"VER102 \w+ of Maker\.Make")]
    [InlineData("public sealed partial record Box<T> { " + "public Box(T item) { Item = item; VerifiableEntry.Built(this); } public T Item { get; } [Invariant(\"x\")] public bool Ok => true; }", "new Box<Id>(default)", "VER008")]
    [InlineData("public sealed record Box<T> { " + Holds + " }", "new Box<Id>(default)", "VER008")]
    [InlineData("public sealed record Box<T> { " + Holds + " }", "new Box<Inner>(null!)", @"VER102 \w+ of Maker\.Make")]
    [InlineData("public sealed record Box<T> { public Box([NonDefault] T item) { Item = item; } public T Item { get; } }", "new Box<System.Collections.Immutable.ImmutableArray<int>>(default)", @"VER102 \w+ of Maker\.Make")]
    public async Task AGenericConstructorGivenABadValue_IsRefused(string type, string creation, string rule)
    {
        var errors = await Errors(Id + "[Verifiable] public sealed record Inner(int V);\n[Verifiable] " + type + "\n[Verifiable] public static class Maker { public static int Make() { var made = " + creation + "; return 1; } }");
        Assert.Matches(rule, errors);
    }

    /// <summary>A constructor that compares values of its type parameter is held to the types whose equality the model holds (#228).</summary>
    [Fact]
    public async Task AGenericConstructorThatCompares_IsHeldToTheModelledEquality()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable] public sealed record Box<T> { public Box(T a, T b) { Same = Equals(a, b); } public bool Same { get; } }
            public sealed class Ref { public int N; public override bool Equals(object? o) => true; public override int GetHashCode() => 0; }
            [Verifiable] public static class Maker { public static bool Make() => new Box<Ref>(new Ref(), new Ref()).Same; }
            """;
        Assert.Contains("VER101 Maker.Make", await Errors(source), System.StringComparison.Ordinal);
    }
}
