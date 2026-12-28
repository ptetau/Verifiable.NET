using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>Decision 0019: in verified code, the type of a value says what the value holds.</summary>
public class OpenTypeTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using System.Linq;
        using Verifiable.Contracts;
        """;

    private const string Types = """
        public interface IShape { }
        [Verifiable] public abstract record Payment { private protected Payment() { } internal abstract int Tag { get; } }
        [Verifiable] public sealed record Cash(int Cents) : Payment { internal override int Tag => 1; }
        [Verifiable] public sealed record Card(int Number) : Payment { internal override int Tag => 2; }
        [Verifiable] public record Unit(string Name);
        """;

    /// <summary>The refused types: what is written, and what the message names.</summary>
    [Theory]
    [InlineData("object", "object")]
    [InlineData("object?", "object")]
    [InlineData("ValueType", "ValueType")]
    [InlineData("Enum", "Enum")]
    [InlineData("IShape", "IShape")]
    [InlineData("IComparable", "IComparable")]
    [InlineData("IReadOnlyList<int>", "IReadOnlyList<int>")]
    [InlineData("IEnumerable<int>", "IEnumerable<int>")]
    [InlineData("ImmutableList<object>", "object")]
    [InlineData("ImmutableDictionary<string, IShape>", "IShape")]
    [InlineData("(int A, object B)", "object")]
    [InlineData("Result<object, string>", "object")]
    public async Task AnOpenType_IsRefused_WhereverAValueIsDeclared(string type, string named)
    {
        string[] members =
        [
            $"public static int F({type} x) => 1;",
            $"public static {type} F({type} x) => x;",
            $"public static int F() {{ {type} x = default!; return 1; }}",
            $"public static readonly {type} F = default!;",
            $"public static {type} F => default!;",
        ];
        foreach (var member in members)
        {
            await AssertRefused($"[Verifiable] public static class A {{ {member} }}", named);
        }

        await AssertRefused($"[Verifiable] public sealed record R({type} X);", named);
    }

    [Theory]
    [InlineData("")]
    [InlineData("where T : class")]
    [InlineData("where T : struct")]
    [InlineData("where T : notnull")]
    [InlineData("where T : unmanaged")]
    [InlineData("where T : new()")]
    [InlineData("where T : struct, Enum")]
    [InlineData("where T : IShape")]
    [InlineData("where T : IEquatable<T>")]
    public async Task ATypeParameterWithNoNamedLimit_IsRefused(string limit)
    {
        await AssertRefused($"[Verifiable] public static class A {{ public static T F<T>(T x) {limit} => x; }}", "T");
        await AssertRefused($"[Verifiable] public sealed record R<T>(T X) {limit};", "T");
    }

    /// <summary>What a body can do to get a value of an open type with no declaration that says so.</summary>
    [Theory]
    [InlineData("var y = (object)x; return 1;")]
    [InlineData("return (object)x is null ? 1 : 2;")]
    [InlineData("return xs.Select(i => (object)i).Count();")]
    [InlineData("return xs.Select<int, IComparable>(i => i).Count();")]
    [InlineData("return default(object) is null ? 1 : 2;")]
    [InlineData("return new object() is null ? 1 : 2;")]
    [InlineData("return ImmutableList<object>.Empty.Count;")]
    [InlineData("return ImmutableList.Create<object>(1).Count;")]
    [InlineData("foreach (object o in xs) { } return 1;")]
    public async Task ABodyThatMakesAnOpenType_IsRefused(string body) =>
        await AssertRefused($"[Verifiable] public static class A {{ public static int F(int x, ImmutableList<int> xs) {{ {body} }} }}");

    [Theory]
    [InlineData("public static int F(ImmutableList<Cash> xs) { var big = xs.Where(c => c.Cents > 5); return big.Count(); }")]
    [InlineData("public static bool F(ImmutableList<Cash> xs) => xs.GroupBy(c => c.Cents).Any(g => g.Count() > 1);")]
    [InlineData("public static Payment F(Cash cash) => (Payment)(object)cash;")]
    [InlineData("public static bool F(DateTime a, DateTime b) => a.Equals((object)b);")]
    [InlineData("public static bool F(ImmutableDictionary<int, Cash> d) => d.KeyComparer == EqualityComparer<int>.Default;")]
    [InlineData("public static T F<T>(T x) where T : Unit => x;")]
    [InlineData("public static T F<T, U>(T x) where T : U where U : Unit => x;")]
    [InlineData("public static Result<int, string> F(int x) => Result<int, string>.Ok(x);")]
    [InlineData("[Unverifiable] public static object F(object x) => x;")]
    public async Task ATypeThatSaysWhatItHolds_IsAccepted(string member)
    {
        var open = await OpenTypes($"[Verifiable] public static class A {{ {member} }}");
        Assert.True(open.Length == 0, string.Join('\n', open));
    }

    /// <summary>A list of interfaces on a type declares the type, and what the compiler writes for a record is not the user's.</summary>
    [Fact]
    public async Task AnInterfaceListedOnAType_IsAccepted() =>
        Assert.Empty(await OpenTypes("""
            [Verifiable] public readonly record struct Money(int Cents) : IShape, IComparable<Money>
            {
                public int CompareTo(Money other) => Cents.CompareTo(other.Cents);
            }
            """));

    /// <summary>The code Verifiable writes for an alias has an <c>IFormatProvider</c> and a <c>ReadUnchecked&lt;T&gt;</c>.</summary>
    [Fact]
    public async Task AnAlias_IsAccepted() =>
        Assert.Empty(await OpenTypes("[TypeAlias<int>] public readonly partial record struct Slot { public static bool IsValid(int v) => v >= 0 && v < 10; }"));

    [Fact]
    public async Task UnmarkedCode_IsLeftAlone() =>
        Assert.Empty(await OpenTypes("public static class A { public static T F<T>(T x, object y, IShape z) => x; }"));

    [Fact]
    public async Task ACandidate_GetsAWarning()
    {
        var open = await Refusals("[VerifiableCandidate] public static class A { public static int F(object x) => 1; }");
        Assert.Equal(DiagnosticSeverity.Warning, Assert.Single(open).Severity);
    }

    /// <summary>A positional record's property and its parameter are one declaration, so there is one error.</summary>
    [Fact]
    public async Task ARecordParameter_IsReportedOnce() =>
        Assert.Single(await Refusals("[Verifiable] public sealed record R(object X);"));

    private static async Task AssertRefused(string code, string? named = null)
    {
        var open = await OpenTypes(code).ConfigureAwait(false);
        Assert.True(open.Length > 0, "Accepted: " + code);
        Assert.True(named is null || Array.Exists(open, m => m.Contains($"The type `{named}` does not say", StringComparison.Ordinal)), string.Join('\n', open));
    }

    private static async Task<string[]> OpenTypes(string code) =>
        [.. (await Refusals(code).ConfigureAwait(false)).Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))];

    private static async Task<Diagnostic[]> Refusals(string code)
    {
        var all = await AnalyzerTestHarness.AnalyzeReportingSuppressedAsync(Usings + code + Types, [new VerifiableGatekeeperAnalyzer()], CancellationToken.None).ConfigureAwait(false);
        var broken = all.Where(d => d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("CS", StringComparison.Ordinal)).ToList();
        Assert.True(broken.Count == 0, code + "\n" + string.Join('\n', broken));
        return [.. all.Where(AnalyzerTestHarness.IsOpenType)];
    }
}
