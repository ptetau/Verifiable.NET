using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using static Verifiable.CodeFixes.Tests.RuledFormHarness;

namespace Verifiable.CodeFixes.Tests;

/// <summary>#366, S4: the VER010 quick fix writes the form of a ruled type, and the program does what it did.</summary>
public class RuledFormFixTests
{
    private const string Usings = "using System; using System.Collections.Generic; using System.Linq; using System.Text.Json; using System.Text.Json.Serialization; using Verifiable.Contracts;\n";

    private static List<Source> One(string types, string probe) =>
        [new("App", "Types.cs", Usings + types), new("App", "Probe.cs", Usings + "public static class Probe { public static string Log = \"\"; static int N(string s, int v) { Log += s; return v; } public static string Run() { Log = \"\"; var o = new List<object>(); " + probe + " o.Add(Log); return string.Join(\"|\", o); } }")];

    private static async Task<List<Source>> AssertFixKeeps(List<Source> before)
    {
        Assert.True((await ErrorsAsync(before).ConfigureAwait(false)) is { Count: 0 }, string.Join('\n', await ErrorsAsync(before).ConfigureAwait(false)));
        var (reports, after) = await FixAsync(before).ConfigureAwait(false);
        Assert.True(reports > 0, "VER010 was not reported.");
        Assert.True(after is not null, "No fix was offered.");
        while ((await FixAsync(after).ConfigureAwait(false)).Fixed is { } next)
        {
            after = next;
        }

        Assert.True((await ErrorsAsync(after).ConfigureAwait(false)) is { Count: 0 }, string.Join('\n', await ErrorsAsync(after).ConfigureAwait(false)));
        Assert.Equal(Run(before), Run(after));
        Assert.Equal(0, (await FixAsync(after).ConfigureAwait(false)).Reports);
        return after;
    }

    private static string Text(List<Source> sources) => string.Join('\n', sources.Select(s => s.Text));

    // #366: the message names a quick fix only where one is offered.
    [Theory]
    [InlineData("public sealed partial record A(int N) { R }", true)]
    [InlineData("public record A(int N) { R }", true)]
    [InlineData("public readonly record struct A(int N) { R }", true)]
    [InlineData("public sealed partial record A { public A(int n) { N = n; } public int N { get; } R }", true)]
    [InlineData("public sealed partial record A { public int N { get; init; } R }", false)]
    [InlineData("public sealed partial record A { public A(int n) { N = n; } public int N { get; set; } R }", false)]
    [InlineData("public sealed partial record A { public A(int n) { N = n; if (n > 0) return; VerifiableEntry.Built(this); } public int N { get; } R }", false)]
    [InlineData("public sealed partial class A(int n) { public int N { get; } = n; R }", false)]
    [InlineData("public record B(int M); public sealed partial record A(int N) : B(N) { R }", false)]
    public async Task TheMessageNamesAQuickFix_OnlyWhereOneIsOffered(string types, bool offered)
    {
        var sources = One("[Verifiable] " + types.Replace("R }", "[Invariant(\"x\")] public bool Ok => N > 0; }", StringComparison.Ordinal), "o.Add(1);");

        Assert.Equal(offered, (await FixAsync(sources).ConfigureAwait(true)).Fixed is not null);
        Assert.Equal(offered, (await MessagesAsync(sources).ConfigureAwait(true)).Contains("quick fix", StringComparison.Ordinal));
    }

    private const string Json = "var json = JsonSerializer.Serialize(a); o.Add(json); o.Add(JsonSerializer.Deserialize<A>(json)!.Equals(a));";

    [Theory]
    // A struct's default must be the type's own: JSON read a missing member as that, not as the parameter's default.
    [InlineData("readonly record struct", "0m")]
    [InlineData("record", "5m")]
    [InlineData("sealed record class", "5m")]
    public async Task APositionalRecord_PrintsEqualsAndReadsBackAsBefore(string kind, string value)
    {
        var after = await AssertFixKeeps(One(
            $$"""
            [Verifiable]
            public {{kind}} A(int Id, decimal Balance = {{value}})
            {
                [Invariant("Not negative.")] public bool Ok() => Balance >= 0m;
                public int Twice => Id;
            }
            """,
            "var a = new A(1, 2m); o.Add(a); o.Add(a.Equals(new A(1, 2m))); o.Add(new A(3)); " + Json));

        Assert.Contains($"public A(int id, decimal balance = {value})", Text(after), StringComparison.Ordinal);
        Assert.Contains("VerifiableEntry.Built(this);", Text(after), StringComparison.Ordinal);
        Assert.Contains("public decimal Balance { get; }", Text(after), StringComparison.Ordinal);
        Assert.Equal(kind.Contains("struct", StringComparison.Ordinal), Text(after).Contains("[JsonConstructor]", StringComparison.Ordinal));
        Assert.Contains("partial record", Text(after), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Attributes_Comments_AndXmlDocs_GoWithTheirMember()
    {
        var after = await AssertFixKeeps(One(
            """
            [AttributeUsage(AttributeTargets.All)] public sealed class MarkAttribute : Attribute { }
            public interface IId { int ID { get; } }

            /// <summary>An account with <see cref="Balance"/>.</summary>
            /// <param name="ID">The <paramref name="ID"/> of it,
            /// on two lines.</param>
            /// <param name="Balance">What it holds.</param>
            [Verifiable]
            public readonly record struct A(
                [property: JsonPropertyName("id")] int ID, // the key
                [Mark][field: Mark] decimal Balance /* money */) : IId
            {
                [Invariant("Not negative.")] public bool Ok() => Balance >= 0m;
            }
            """,
            "var a = new A(1, 2m); o.Add(a); o.Add(((IId)a).ID); " + Json +
            " o.Add(typeof(A).GetField(\"<Balance>k__BackingField\", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.IsDefined(typeof(MarkAttribute), false));"));

        var text = Text(after);
        Assert.Contains("// the key", text, StringComparison.Ordinal);
        Assert.Contains("/* money */", text, StringComparison.Ordinal);
        Assert.Contains("/// <param name=\"id\">The <paramref name=\"id\"/> of it, on two lines.</param>", text, StringComparison.Ordinal);
        Assert.Contains("/// <summary>What it holds.</summary>", text, StringComparison.Ordinal);
        Assert.Contains("[Mark] decimal balance", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GenericAndNestedTypes_GetPartialOnEveryContainer()
    {
        var after = await AssertFixKeeps(One(
            """
            public record U(int N);
            public static class Outer
            {
                [Verifiable]
                public readonly record struct A<T>(T Item, int Count) where T : U
                {
                    [Invariant("Some.")] public bool Ok() => Count >= 0;
                }
            }
            """,
            "var a = new Outer.A<U>(new U(1), 2); o.Add(a); var json = JsonSerializer.Serialize(a); o.Add(JsonSerializer.Deserialize<Outer.A<U>>(json).Equals(a));"));

        Assert.Contains("public static partial class Outer", Text(after), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADeclaredConstructor_OnlyGetsTheCheck()
    {
        var after = await AssertFixKeeps(One(
            """
            [Verifiable]
            public sealed record A
            {
                public A(int low)
                {
                    Spec.Requires(low >= 0);
                    Low = low;
                }

                public A(int low, int more) : this(low > 0 ? low : 0) { }
                public int Low { get; }
                [Invariant("Low.")] public bool Ok() => Low >= 0;
            }

            [Verifiable]
            public readonly record struct B
            {
                public B(int low) => Low = low;
                public B() { Low = 1; }
                public int Low { get; }
                [Invariant("Low.")] public bool Ok() => Low >= 0;
            }
            """,
            "o.Add(new A(1).Low + new A(2, 3).Low + new B(4).Low + new B().Low);"));

        // One report, one fix, for each type.
        var (_, again) = await FixAsync(after);
        Assert.Contains("VerifiableEntry.Built(this);", Text(again ?? after), StringComparison.Ordinal);
        Assert.DoesNotContain("JsonConstructor]", Text(again ?? after), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithAndNamedArguments_InAnotherProject_AreRewritten_InTheOrderWritten()
    {
        var before = new List<Source>
        {
            new("Lib", "Types.cs", Usings + "[Verifiable] public readonly record struct A(int Id, int Low, int High) { [Invariant(\"Ordered.\")] public bool Ok() => Low <= High; }"),
            new("App", "Probe.cs", Usings + """
                public static class Probe
                {
                    static string Log = "";
                    static int N(string s, int v) { Log += s; return v; }
                    public static string Run()
                    {
                        Log = "";
                        var a = new A(High: N("h", 9), Id: N("i", 1), Low: 2);
                        var b = a with { High = N("H", 20), Low = N("L", 3) };
                        var c = b with { Id = 4, Low = 5 };
                        var d = c with { };
                        A e = new(1, Low: 1, High: 1);
                        return string.Join("|", a, b, c, d, e, Log);
                    }
                }
                """),
        };

        var after = await AssertFixKeeps(before);
        Assert.Contains("new A(high: N(\"H\", 20), low: N(\"L\", 3), id: a.Id)", Text(after), StringComparison.Ordinal);
        Assert.Contains("new A(4, 5, b.High)", Text(after), StringComparison.Ordinal);
        Assert.Contains("var d = c;", Text(after), StringComparison.Ordinal);
        Assert.Contains("new(1, low: 1, high: 1)", Text(after), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALibraryType_IsStillProved_InAVerifiedConsumer()
    {
        var after = await AssertFixKeeps(
        [
            new("Lib", "Types.cs", Usings + "[Verifiable] public readonly record struct A(int Low, int High) { [Invariant(\"Ordered.\")] public bool Ok() => Low <= High; }"),
            new("App", "Probe.cs", Usings + """
                [Verifiable] public static class Maker { public static int Make() { var a = new A(High: 9, Low: 2); var b = a with { Low = 3 }; return b.Low; } }
                public static class Probe { public static string Run() => Maker.Make().ToString(); }
                """),
        ]);

        Assert.Contains("new A(3, a.High)", Text(after), StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_OnAClass_AndInsideAnotherWith_IsRewritten()
    {
        var after = await AssertFixKeeps(One(
            """
            [Verifiable] public sealed record A(int Low, int Tag, A? Next) { [Invariant("Low.")] public bool Ok() => Low >= 0; }
            """,
            "var a = new A(1, 7, null); var b = a with { Low = 2, Next = a with { Low = 3 } }; var c = b with { }; o.Add(b); o.Add(c.Equals(b) && !ReferenceEquals(b, c));"));

        Assert.DoesNotContain(" with {", Text(after), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[MapTo(typeof(Dto))]", "", "a.ToDto()")]
    [InlineData("", "[Verifiable] public static partial class M { [MapTo] public static partial Dto Map(A a); }", "M.Map(a)")]
    public async Task AMappedStruct_GetsTheFix_AndMapsAsBefore(string onType, string mapping, string call)
    {
        var after = await AssertFixKeeps(One(
            $$"""
            public record Dto(int Low, int High);
            [Verifiable] {{onType}} public readonly record struct A(int Low, int High) { [Invariant("Low.")] public bool Ok() => Low >= 0; }
            {{mapping}}
            """,
            $"var a = new A(1, 2); o.Add({call});"));

        Assert.Contains("public A(int low, int high)", Text(after), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheAddedUsing_IsInOrder()
    {
        var after = await AssertFixKeeps(
        [
            new("App", "Types.cs", "using System;\nusing Verifiable.Contracts;\n[Verifiable] public readonly record struct A(int Low) { [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }"),
            new("App", "Probe.cs", "public static class Probe { public static string Run() => new A(1).ToString(); }"),
        ]);

        Assert.StartsWith("using System;\nusing System.Text.Json.Serialization;\nusing Verifiable.Contracts;\n", Text(after).ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    private const string Plain = "[Verifiable] public readonly record struct A(int Low, int High) { [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }";

    [Theory]
    // `with` on something that is not a local or a parameter, or that a new value changes, or that drops a null check.
    [InlineData(Plain, "o.Add(new A(1, 2) with { Low = 3 });")]
    [InlineData(Plain, "var x = new[] { new A(1, 2) }; o.Add(x[0] with { Low = 3 });")]
    [InlineData(Plain, "var a = new A(1, 2); o.Add(a with { Low = (a = new A(3, 4)).Low });")]
    [InlineData(Plain, "var a = new A(1, 2); int Change() { a = new A(3, 4); return 1; } o.Add(a with { Low = Change() });")]
    [InlineData(Plain, "var a = new A(1, 2); o.Add(a with { /* why */ Low = 3 });")]
    [InlineData("[Verifiable] public sealed record A(int Low) { [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }", "var a = new A(1); o.Add(a with { Low = 2 });")]
    // A copy carries state, or a run-time type, that a constructor call does not.
    [InlineData("[Verifiable] public readonly record struct A(int Low) { public int Extra { get; init; } [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }", "var a = new A(1) { Extra = 2 }; o.Add(a with { Low = 3 });")]
    [InlineData("[Verifiable] public record A(int Low, int High) { [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }", "var a = new A(1, 2); o.Add(a with { Low = 3 });")]
    // A property that would become get-only is set.
    [InlineData("[Verifiable] public record struct A(int Low) { [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }", "var a = new A(1); a.Low = 2; o.Add(a);")]
    [InlineData(Plain, "o.Add(new A(1, 2) { High = 3 });")]
    // A positional record's Deconstruct is used; verified code cannot declare one.
    [InlineData(Plain, "var (x, y) = new A(1, 2); o.Add(x + y);")]
    [InlineData(Plain, "o.Add(new A(1, 2) is (Low: 1, _));")]
    [InlineData(Plain, "new A(1, 2).Deconstruct(out var x, out _); o.Add(x);")]
    [InlineData(Plain, "foreach (var (x, _) in new[] { new A(1, 2) }) { o.Add(x); }")]
    // A base type, or a derived one.
    [InlineData("public record B(int Low); [Verifiable] public sealed record A(int Low) : B(Low) { [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }", "o.Add(new A(1));")]
    // A rule reads what is set after the constructor.
    [InlineData("[Verifiable] public readonly record struct A(int Low) { public int High { get; init; } [Invariant(\"Ordered.\")] public bool Ok() => Low <= High; }", "o.Add(new A(1) { High = 2 });")]
    // The record already declares the member, or an initializer reads a parameter.
    [InlineData("[Verifiable] public readonly record struct A(int Low) { public int Low { get; } = Low; [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }", "o.Add(new A(1));")]
    [InlineData("[Verifiable] public readonly record struct A(int Low) { public int Twice { get; } = Low; [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }", "o.Add(new A(1));")]
    // An interface asks for a setter; a mapping writes the struct's members.
    [InlineData("public interface I { int Low { get; init; } } [Verifiable] public readonly record struct A(int Low) : I { [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }", "o.Add(new A(1));")]
    [InlineData(Plain + " public record Dto(int Low, int High); [Verifiable] public static partial class M { [MapTo] public static partial A Map(Dto d); }", "o.Add(M.Map(new Dto(1, 2)));")]
    // JSON would skip the marked property, which the constructor needs.
    [InlineData("[Verifiable] public readonly record struct A([property: JsonIgnore] int Low) { [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }", "o.Add(new A(1));")]
    // A constructor with `return`, or a primary constructor that is not a record's.
    [InlineData("[Verifiable] public sealed class A { public A(int low) { Low = low; return; } public int Low { get; } [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }", "o.Add(new A(1).Low);")]
    [InlineData("[Verifiable] public sealed class A(int low) { public int Low { get; } = low; [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }", "o.Add(new A(1).Low);")]
    // A struct that is not readonly can change under any call.
    [InlineData("[Verifiable] public record struct A(int Low, int High) { [Invariant(\"Low.\")] public bool Ok() => Low >= 0; public void Reset() => this = new A(10, 20); }", "var a = new A(1, 2); int F() { a.Reset(); return 7; } o.Add(a with { Low = F() });")]
    public async Task WhereTheRewriteMightDoSomethingElse_TheRuleIsReported_AndNoFixOffered(string types, string probe)
    {
        var (reports, after) = await FixAsync(One(types, probe));
        Assert.Equal(1, reports);
        Assert.True(after is null, after is null ? "" : Text(after));
    }

    [Fact]
    public async Task AUseInAGeneratedFile_IsNotEdited()
    {
        var (reports, after) = await FixAsync(
        [
            new("App", "Types.cs", Usings + Plain),
            new("App", "Made.g.cs", Usings + "public static class Made { public static A Up(A a) => a with { Low = 3 }; }"),
        ]);
        Assert.Equal(1, reports);
        Assert.Null(after);
    }

    [Theory]
    [InlineData("[TypeAlias<int>(\"Positive.\")] public readonly partial record struct A { public static bool IsValid(int v) => v > 0; }")]
    [InlineData("public readonly record struct A(int Low) { [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }")]
    [InlineData("[Verifiable] public readonly record struct A(int Low);")]
    [InlineData("[Verifiable] public abstract record A(int Low) { [Invariant(\"Low.\")] public bool Ok() => Low >= 0; }")]
    public async Task ATypeWithNoRuleToCheck_IsNotReported(string types) =>
        Assert.Equal(0, (await FixAsync(One(types, ""))).Reports);
}
