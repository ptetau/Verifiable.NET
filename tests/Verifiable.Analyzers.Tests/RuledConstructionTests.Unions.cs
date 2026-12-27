using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>#366: a case of a closed union passes, and each way out that <c>VER010</c> prints builds.</summary>
public partial class RuledConstructionTests
{
    private const string Positive = "[Invariant(\"Positive.\")] public bool Ok => N > 0;";

    private const string Ctor = "public T(int n) { Spec.Requires(n > 0); N = n; VerifiableEntry.Built(this); }";

    private const string Members = "{ " + Ctor + " public int N { get; } " + Positive + " }";

    private const string Fixed = "[Verifiable] public sealed partial record T " + Members;


    private static string Union(string open, string cases) =>
        $"[Verifiable] public abstract partial record U {{ {open} {cases} }}\n" +
        "[Verifiable] public sealed partial record T { public T(U u) { Part = u; VerifiableEntry.Built(this); } public U Part { get; } " +
        "[Invariant(\"Set.\")] public bool Ok => Part is not null; }";

    [Theory]
    [InlineData("public sealed record T(int N) { " + Positive + " }", "Declare `T`, and each type it is in, `partial`", Fixed)]
    [InlineData("file sealed partial record T " + Members, "remove `file`", Fixed)]
    [InlineData("public sealed partial record T { " + Ctor + " public int N { get; } public int VerifiableEntry => 1; " + Positive + " }", "rename that member", Fixed)]
    [InlineData("public interface I { [Verifiable] public sealed partial record T " + Members + " }", "move the type out of it", Fixed)]
    [InlineData("public sealed partial record T { public int N { get; } " + Positive + " }", "declares no constructor", Fixed)]
    [InlineData("public sealed partial record T(int N) { " + Positive + " }", "positional record", Fixed)]
    [InlineData("public sealed partial class T(int n) { public int N { get; } = n; " + Positive + " }", "primary constructor", Fixed)]
    [InlineData("public sealed partial record T { public T(int n) { N = n; } public int N { get; } " + Positive + " }", "does not end with the check", Fixed)]
    [InlineData("public sealed partial record T { public T(int n) { N = n; if (n > 0) return; VerifiableEntry.Built(this); } public int N { get; } " + Positive + " }", "remove the `return`", Fixed)]
    [InlineData("public sealed partial record T { public T(int n) { N = n; _ = ToString(); VerifiableEntry.Built(this); } public int N { get; } " + Positive + " }", "lets `this` out", Fixed)]
    [InlineData("public sealed partial record T { public extern T(int n); public int N { get; } " + Positive + " }", "write it in C#", Fixed)]
    [InlineData("public readonly partial record struct T " + Members, "`[JsonConstructor]`",
        "[Verifiable] public readonly partial record struct T { [System.Text.Json.Serialization.JsonConstructor] " + Ctor + " public int N { get; } " + Positive + " }")]
    [InlineData("public partial record struct T { [System.Text.Json.Serialization.JsonConstructor] " + Ctor + " public int N { get; } " + Positive + " }", "write `readonly`",
        "[Verifiable] public readonly partial record struct T { [System.Text.Json.Serialization.JsonConstructor] " + Ctor + " public int N { get; } " + Positive + " }")]
    [InlineData("public partial record T " + Members, "write `sealed`", Fixed)]
    [InlineData("public sealed partial record T " + "{ " + Ctor + " public int N { get; } ~T() { } " + Positive + " }", "remove the finalizer", Fixed)]
    [InlineData("public sealed partial record T { public T(int n) { N = n; VerifiableEntry.Built(this); } public int N { get; set; } " + Positive + " }", "make it get-only", Fixed)]
    [InlineData("public sealed partial record T { " + Ctor + " [System.Text.Json.Serialization.JsonInclude] public int N { get; } " + Positive + " }", "remove the attribute", Fixed)]
    [InlineData("public sealed partial record T { " + Ctor + " public int N { get; private set; } public void Add() => N = 1; " + Positive + " }", "write it only in", Fixed)]
    [InlineData("public partial struct T { [System.Text.Json.Serialization.JsonConstructor] public T(int n) { N = n; VerifiableEntry.Built(this); } public int N { get; private set; } public void Clear() => this = default; " + Positive + " }", "assigns `this`",
        "[Verifiable] public readonly partial record struct T { [System.Text.Json.Serialization.JsonConstructor] " + Ctor + " public int N { get; } " + Positive + " }")]
    [InlineData("public sealed partial record T { " + Ctor + " public int N { get; } public event System.Action? Done; [Invariant(\"x\")] public bool Ok => Done is null && N > 0; }",
        "remove it", Fixed)]
    [InlineData("public ref partial struct T { public ref int N; [System.Text.Json.Serialization.JsonConstructor] public T(int n) { VerifiableEntry.Built(this); } " + Positive + " }",
        "store the value itself", Fixed)]
    public async Task EachWayOutOfARefusal_Builds(string broken, string says, string builds)
    {
        var reported = await Form("[Verifiable] " + broken);
        Assert.Contains(reported, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains(says, StringComparison.Ordinal));
        Assert.Equal("", await Errors("#nullable enable\nusing Verifiable.Contracts;\n" + builds));
    }

    public static TheoryData<string, string, string> Bases() => new()
    {
        {
            "public abstract record Id { protected Id(int n) { N = n; } public int N { get; } }\n" +
                "[Verifiable] public sealed partial record T : Id { public T(int n) : base(n) { VerifiableEntry.Built(this); } " + Positive + " }",
            "declare it in each class that derives from it", Fixed
        },
        {
            "public record Id;\n[Verifiable] public sealed partial record T : Id " + Members,
            "make it `abstract`", "public abstract record Id;\n[Verifiable] public sealed partial record T : Id " + Members
        },
        {
            "[Verifiable] public sealed partial class T : System.EventArgs { " + Ctor + " public int N { get; } " + Positive + " }",
            "with no base class", Fixed
        },
        {
            "public static class Kept { public static object? It; }\npublic abstract record Id { protected Id() => Kept.It = this; }\n" +
                "[Verifiable] public sealed partial record T : Id " + Members,
            "pass `this` to nothing", "public abstract record Id;\n[Verifiable] public sealed partial record T : Id " + Members
        },
        { Union("", "public sealed record A : U;"), "give it a `private` constructor", Union("private U() { }", "public sealed record A : U;") },
        {
            Union("private U() { }", "public sealed record A : U;") + "\npublic record Other : U { public Other(U u) : base(u) { } }",
            "give it a `private` constructor", Union("private U() { }", "public sealed record A : U;")
        },
        {
            Union("private U() { }", "public sealed record A(System.Collections.Generic.List<int> Items) : U;"),
            "mutable collection", Union("private U() { }", "public sealed record A(System.Collections.Immutable.ImmutableList<int> Items) : U;")
        },
    };

    private const string Generic = "[Verifiable] public abstract partial record U<V> { private U() { } public sealed record A(V Item) : U<V>; }\n";

    private const string Money = "public abstract record Id;\n[Verifiable] public sealed partial record T : Id " + Members;

    // The finalizer of a base runs on a case whose check failed too. A case is judged by the union's own construction.
    public static TheoryData<string, string, string> More() => new()
    {
        { "public abstract record Id { ~Id() { } }\n[Verifiable] public sealed partial record T : Id " + Members, "remove the finalizer from `Id`", Money },
        { "public abstract record Root { ~Root() { } }\npublic abstract record Id : Root;\n[Verifiable] public sealed partial record T : Id " + Members, "remove the finalizer from `Root`", Money },
        {
            "[Verifiable] public abstract partial record U { private U() { } public sealed record A<V>(V Item) : U; }\n" + Holder("U"),
            "put the type parameters on the union itself", Generic + Holder("U<int>")
        },
        {
            "[Verifiable] public abstract partial record U<V> { private U() { } public sealed record A(V Item) : U<int>; }\n" + Holder("U<int>"),
            "put the type parameters on the union itself", Generic + Holder("U<int>")
        },
        { Generic + Holder("U<System.Collections.Generic.List<int>>"), "mutable collection", Generic + Holder("U<System.Collections.Immutable.ImmutableList<int>>") },
    };

    [Theory]
    [MemberData(nameof(More))]
    [MemberData(nameof(Bases))]
    public async Task EachWayOutOfABaseOrAUnion_Builds(string broken, string says, string builds)
    {
        var reported = await Form(broken);
        Assert.Contains(reported, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains(says, StringComparison.Ordinal));
        Assert.Equal("", await Errors("#nullable enable\nusing Verifiable.Contracts;\n" + builds));
    }

    // A part the rule reads whose content can change: the part that is refused, and the one its message asks for.
    [Theory]
    [InlineData("int[]", "use `ImmutableArray<T>`", "System.Collections.Immutable.ImmutableArray<int>", "!Part.IsDefault", "")]
    [InlineData("System.Collections.Generic.List<int>", "use an `Immutable*` one", "System.Collections.Immutable.ImmutableList<int>", "Part is not null", "")]
    [InlineData("System.Collections.Generic.IReadOnlyList<int>", "use an immutable type", "System.Collections.Immutable.ImmutableList<int>", "Part is not null", "")]
    [InlineData("System.Action", "store data instead", "string", "Part is not null", "")]
    [InlineData("System.Net.IPAddress", "into a `readonly` type of your own", "P", "Part is not null", "public sealed record P(string Text);")]
    [InlineData("Q", "write `sealed`", "P", "Part is not null", "public sealed record P(int V);", "public record Q(int V);")]
    [InlineData("Q", "write `readonly`", "P", "Part.V == Part.V", "public readonly record struct P(int V);", "public record struct Q(int V);")]
    [InlineData("Q", "remove its event", "P", "Part is not null", "public sealed record P(int V);", "public sealed record Q(int V) { public event System.Action? E; }")]
    public async Task EachWayOutOfAPartThatCanChange_Builds(string part, string says, string instead, string rule, string with, string broken = "")
    {
        var reported = await Form(broken + "\n" + Holder(part));
        Assert.Contains(reported, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains(says, StringComparison.Ordinal));
        Assert.Equal("", await Errors("#nullable enable\nusing Verifiable.Contracts;\n" + with + "\n" + Holder(instead, rule)));
    }

    // A library records that a union cannot change only where it judged it by its cases, so its consumer refuses the others.
    [Theory]
    [InlineData("[Verifiable] public abstract record U { private U() { } public sealed record A(int N) : U; }", "U", false)]
    [InlineData("[Verifiable] public abstract record U<V> { private U() { } public sealed record A(V Item) : U<V>; }", "U<int>", false)]
    [InlineData("[Verifiable] public abstract record U { private U() { } public sealed record A<V>(V Item) : U; }", "U", true)]
    [InlineData("[Verifiable] public abstract record U<V> { private U() { } public sealed record A(V Item) : U<int>; }", "U<int>", true)]
    public async Task ALibrarysUnion_IsRecordedFixedByTheSameRule(string union, string part, bool refused)
    {
        var library = await Image("#nullable enable\nusing Verifiable.Contracts;\n" + union);
        var (errors, _) = await Check("#nullable enable\nusing Verifiable.Contracts;\n" + Holder(part), libraries: MetadataReference.CreateFromImage(library));
        Assert.Equal(refused, errors.Contains("did not record that it cannot change", StringComparison.Ordinal));
    }

    // The finalizer keeps a case whose check failed, so an entry still has to ask it the rule (#366).
    [Fact]
    public void ACaseKeptByABasesFinalizer_IsStoppedAtTheEntry()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using Verifiable.Contracts;
            public static class Keep { public static Usd? It; }
            public abstract record Money { ~Money() { if (this is Usd u) Keep.It = u; } }
            public sealed partial record Usd : Money
            {
                public Usd(int n) { N = n; VerifiableEntry.Built(this); }
                public int N { get; }
                [Verifiable, Invariant("positive")] public bool Ok() => N > 0;
            }
            [Verifiable] public static partial class Use { public static int Get(Usd u) { VerifiableEntry.Get(u); return u.N; } }
            public static class Probe
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                private static void Make() { for (var i = 0; i < 100; i++) { try { new Usd(-1); } catch (ArgumentOutOfRangeException) { } } }
                public static object? Run()
                {
                    Make();
                    for (var i = 0; i < 10 && Keep.It is null; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
                    return Keep.It is null ? "nothing kept" : Use.Get(Keep.It);
                }
            }
            """;
        var thrown = Assert.IsType<PreconditionViolationException>(RunWith(source, properties: null, "VERIFIABLE_RUNTIME_CHECKS"));
        Assert.Contains("keeps the `[Invariant]` rules of `Usd`", thrown.Message, StringComparison.Ordinal);
    }

    // The forms of a union with a rule: on a case, on a part of another type, and with what a base only names.
    [Theory]
    [InlineData("[Verifiable] public abstract partial record U { private U() { } public sealed partial record T " + Members + " public sealed record E : U; }")]
    [InlineData("[Verifiable] public abstract record U;\n[Verifiable] public sealed partial record T : U " + Members)]
    [InlineData("[Verifiable] public abstract record U { private protected U() { } public abstract int N { get; } }\n" +
        "[Verifiable] public sealed partial record T : U { " + Ctor + " public override int N { get; } " + Positive + " }\n" +
        "[Verifiable] public static class Use { public static int Get(T t) { Spec.Ensures<int>(r => r > 0); return t.N; } }")]
    public async Task ACaseOfAUnion_Builds(string source)
    {
        Assert.Equal("", await Errors("#nullable enable\nusing Verifiable.Contracts;\n" + source));
        Assert.DoesNotContain(await Form(source), d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task AUnionPart_IsNoError() =>
        Assert.DoesNotContain(await Form(Union("private U() { }", "public sealed record A : U; public sealed record C(U Inner) : U;")),
            d => d.Severity != DiagnosticSeverity.Info);

    // The check of a case runs the rule its empty base declares, also one that reads what the case stores.
    [Theory]
    [InlineData("public bool Never => false;")]
    [InlineData("private bool Never => false;")]
    [InlineData("public bool Never => N > 0;")]
    public void ARuleOfTheBase_IsRunByTheCheckOfTheCase(string rule)
    {
        var source = $$"""
            using Verifiable.Contracts;
            public abstract record Money { private protected Money() { } public abstract int N { get; } [Invariant("never")] {{rule}} }
            [Verifiable] public sealed partial record Usd : Money { public Usd(int n) { N = n; VerifiableEntry.Built(this); } public override int N { get; } }
            """;
        AssertRefused(Run(source + Probe("return new Usd(-1).N;")), "Never", "never");
    }

    [Fact]
    public async Task ABrokenCaseOfARuledBase_IsVer102()
    {
        var errors = await Errors("""
            using Verifiable.Contracts;
            [Verifiable] public abstract record Money { private protected Money() { } [Invariant("never")] public bool Never => false; }
            [Verifiable] public sealed partial record Usd : Money { public Usd(int n) { N = n; VerifiableEntry.Built(this); } public int N { get; } }
            [Verifiable] public static class Use { public static Usd Bad() => new Usd(3); }
            """);
        Assert.Contains("VER102", errors, StringComparison.Ordinal);
    }

    // A candidate type in the form gets nothing: it has no rule that is proved, and nothing refuses it.
    [Fact]
    public async Task ACandidateInTheForm_IsNotReported() =>
        Assert.Empty(await Form("[VerifiableCandidate] public sealed partial record T " + Members));

    // The bounds of the walk over types: a chain of more than 256, and a type written with more than 64.
    [Fact]
    public async Task APartThatReachesTooManyTypes_IsNamedWithTheLimit()
    {
        var chain = new StringBuilder("public sealed record P0 { public int N { get; } }\n");
        for (var i = 1; i < 300; i++)
        {
            chain.Append("public sealed record P").Append(i).Append(" { public P").Append(i - 1).Append("? Next { get; } }\n");
        }

        var reported = Assert.Single(await Form(chain + Holder("P299")));
        Assert.Contains("`P299` holds more than can be read through (more than 256 types", reported.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APartWrittenWithTooManyTypes_IsNamedWithTheLimit()
    {
        const string list = "System.Collections.Immutable.ImmutableList<";
        var type = string.Concat(Enumerable.Repeat(list, 70)) + "int" + new string('>', 70);
        var reported = Assert.Single(await Form(Holder(type)));
        Assert.Contains("or a type written with more than 64", reported.Message, StringComparison.Ordinal);
    }

    private static string Holder(string part, string rule = "Part is not null") =>
        $"[Verifiable] public sealed partial record Holder {{ public Holder({part} part) {{ Part = part; VerifiableEntry.Built(this); }} " +
        $"public {part} Part {{ get; }} [Invariant(\"Set.\")] public bool Ok => {rule}; }}";
}
