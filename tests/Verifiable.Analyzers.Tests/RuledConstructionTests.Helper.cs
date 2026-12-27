using Xunit;
using Verifiable.Contracts;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// A helper that returns <c>new T(...)</c> of a type with an explicit constructor defines its result, as a positional record's does (#366):
/// the caller gets what the constructor stores. Each accepted shape has a refused twin, run to show that the claim is false.
/// </summary>
public partial class RuledConstructionTests
{
    private const string Pair = """
        using Verifiable.Contracts;
        [Verifiable] public readonly partial record struct Pair
        {
            public Pair(int low, int high) { Low = low; High = high; }
            public int Low { get; }
            public int High { get; }
        }
        """;

    private static string Claim(string types, string helpers, string result, long expected) =>
        types + $$"""

        [Verifiable] public static class Maps { {{helpers}} }
        [Verifiable] public static class Caller
        {
            public static int Check() { Spec.Ensures<int>(r => r == {{expected}}); return {{result}}; }
        }
        """ + Probe("return Caller.Check();");

    /// <summary>The true claim is proved, the false one is refused, and the program gives the first.</summary>
    private static async Task ProvesExactly(string types, string helpers, string result, int value)
    {
        var source = Claim(types, helpers, result, value);
        Assert.Equal(value, Run(source));
        Assert.Equal("", await Errors(source).ConfigureAwait(false));
        Assert.Contains("VER102", await Errors(Claim(types, helpers, result, value + 1)).ConfigureAwait(false), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public readonly partial record struct T", "", "", "")]
    [InlineData("public sealed partial record T", "", "", "")]
    [InlineData("public readonly partial struct T", "", "", "")]
    [InlineData("public readonly partial record struct T", "<TTag>", "<int>", "")]
    [InlineData("public sealed partial record T", "<TTag>", "<string>", "")]
    [InlineData("public readonly partial record struct T", "", "", "[Invariant(\"Ordered.\")] public bool Ordered => Low <= High; ")]
    [InlineData("public readonly partial record struct T", "<TTag>", "<int>", "[Invariant(\"Ordered.\")] public bool Ordered => Low <= High; ")]
    public async Task AHelpersExplicitConstructor_DefinesItsResult(string declaration, string parameters, string argument, string rule)
    {
        var check = rule.Length > 0 ? "VerifiableEntry.Built(this); " : "";
        // #366: JSON makes a struct with no constructor, unless one is marked for it.
        var json = rule.Length > 0 ? "[System.Text.Json.Serialization.JsonConstructor] " : "";
        var types = $$"""
            using Verifiable.Contracts;
            [Verifiable] {{declaration}}{{parameters}}
            {
                {{json}}public T(int low, int high) { Low = low; High = high; {{check}}}
                public int Low { get; }
                public int High { get; }
                {{rule}}
            }
            """;
        await ProvesExactly(types, $"public static T{argument} Map(int a) => new T{argument}(a, a);", "Maps.Map(3).Low", 3);
    }

    [Theory]
    // Swaps, computes, defaults a parameter, and leaves a field at its default.
    [InlineData("public T(int a, int b) { Low = b; High = a; }", "new T(1, 2)", "Low", 2)]
    [InlineData("public T(int a, int b) { Low = (a % 100) * 2; High = b; }", "new T(4, 2)", "Low", 8)]
    [InlineData("public T(int a, int b = 7) { Low = a; High = b; }", "new T(1)", "High", 7)]
    [InlineData("public T(int b, int a) { Low = a; High = b; }", "new T(a: 5, b: 9)", "Low", 5)]
    [InlineData("public T(int a) { this.High = a; }", "new T(5)", "Low", 0)]
    [InlineData("public T(int a) => Low = a;", "new T(5)", "Low", 5)]
    [InlineData("public T(int a) { Spec.Requires(a > 0, \"Positive.\"); Low = a; }", "new T(5)", "Low", 5)]
    [InlineData("public T(int a) { Low = a; Set = a; }  public int Set { get; } = 9;", "new T(5)", "Low", 5)]
    public async Task WhatTheConstructorStores_IsWhatTheCallerGets(string constructor, string made, string member, int value)
    {
        var types = $$"""
            using Verifiable.Contracts;
            [Verifiable] public readonly partial struct T
            {
                {{constructor}}
                public int Low { get; }
                public int High { get; }
            }
            """;
        await ProvesExactly(types, $"public static T Map() => {made};", "Maps.Map()." + member, value);
    }

    [Theory]
    [InlineData("public static Pair Map(int a) => a > 0 ? new Pair(a, 1) : new Pair(2, a);", "Maps.Map(3).High", 1)]
    [InlineData("public static (Pair Left, int N) Map(int a) => (new Pair(a, 1), a);", "Maps.Map(3).Left.Low", 3)]
    [InlineData("public static Result<Pair, string> Map(int a) => Result<Pair, string>.Ok(new Pair(a, 1));", "Maps.Map(3).Value.Low", 3)]
    [InlineData("public static Pair Map(int a) => new Pair(new Pair(a, 1).Low, 2);", "Maps.Map(3).Low", 3)]
    [InlineData("public static Pair Inner(int a) => new Pair(a, a); public static Pair Map(int a) => Inner(a);", "Maps.Map(3).Low", 3)]
    public Task AnExplicitConstructorInsideTheReturnedValue_DefinesIt(string helpers, string result, int value) =>
        ProvesExactly(Pair, helpers, result, value);

    [Fact]
    public Task AnExplicitConstructorNestedInAnother_DefinesIt() => ProvesExactly(Pair + """

        [Verifiable] public readonly partial struct Outer
        {
            public Outer(Pair inner) { Inner = inner; }
            public Pair Inner { get; }
        }
        """, "public static Outer Map(int a) => new Outer(new Pair(a, 1));", "Maps.Map(3).Inner.Low", 3);

    /// <summary>A helper called with two type arguments gives each call its own value.</summary>
    [Fact]
    public Task AGenericHelper_KeepsEachCallApart() => ProvesExactly("""
        using Verifiable.Contracts;
        [Verifiable] public readonly partial struct Held<TValue>
        {
            public Held(TValue value, int count) { Value = value; Count = count; }
            public TValue Value { get; }
            public int Count { get; }
        }
        """, "public static Held<TValue> Map<TValue>(TValue value, int n) where TValue : notnull => new Held<TValue>(value, n);",
        "Maps.Map<int>(3, 1).Value + Maps.Map<string>(\"x\", 10).Count", 13);

    /// <summary>A helper the prover cannot follow to its end defines nothing: the claim is refused though it may be true at run time.</summary>
    [Theory]
    [InlineData("public T(int a) { if (a > 0) Low = a; else Low = 0; }")]
    [InlineData("public T(int a) { var b = a; Low = b; }")]
    [InlineData("public T(int a) : this() { Low = a; }")]
    [InlineData("public T(int a) { Low = a; Mutable = a; }  public int Mutable { get; init => field = value + 1; }")]
    [InlineData("public T(int a) { Low = Maps.Bump(ref a); }")]
    [InlineData("public T(int a) { Low = a++; }")]
    [InlineData("[Unverifiable] public T(int a) { Low = a + 1; }")]
    public async Task AConstructorTheProverDoesNotFollow_DefinesNothing(string constructor)
    {
        var types = $$"""
            using Verifiable.Contracts;
            [Verifiable] public partial struct T
            {
                {{constructor}}
                public int Low { get; }
            }
            """;
        var errors = await Errors(Claim(types, "public static int Bump(ref int a) => a; public static T Map() => new T(3);", "Maps.Map().Low", 3));
        Assert.Contains("VER", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStaticTheConstructorReads_IsNotTakenAsItsFirstValue()
    {
        var source = Claim("""
            using Verifiable.Contracts;
            public static class Counter { public static int Next = 0; }
            [Verifiable] public readonly partial struct T
            {
                public T(int a) { Low = a; High = Counter.Next; }
                public int Low { get; }
                public int High { get; }
            }
            """, "public static T Map() => new T(3);", "Maps.Map().High", 0);
        Assert.Contains("VER", await Errors(source), StringComparison.Ordinal);
    }

    /// <summary>What the constructor's own code must show is shown where the constructor is proved, not asked again of a caller.</summary>
    [Fact]
    public Task WhatTheConstructorItselfMustShow_IsNotAskedOfTheCaller() => ProvesExactly("""
        using Verifiable.Contracts;
        [Verifiable] public static class Rules
        {
            public static int Same(int x) { Spec.Requires(x > 0, "Positive."); Spec.Ensures<int>(r => r == x); return x; }
            public static int Twice(int x) => x % 100 * 2;
        }
        [Verifiable] public readonly partial struct T
        {
            public T(int a) { Spec.Requires(a > 0, "Positive."); Low = Rules.Twice(Rules.Same(a)); }
            public int Low { get; }
        }
        """, "public static T Map(int a) { Spec.Requires(a > 0, \"Positive.\"); return new T(a); }", "Maps.Map(3).Low", 6);

    /// <summary>A member initializer on a part the constructor does not store is not followed: neither the default nor its value is taken.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public async Task AMemberInitializerTheConstructorLeaves_IsNotRead(int claimed)
    {
        var types = """
            using Verifiable.Contracts;
            [Verifiable] public readonly partial struct T
            {
                public T(int a) { Low = a; }
                public int Low { get; }
                public int High { get; } = 9;
            }
            """;
        Assert.Contains("VER102", await Errors(Claim(types, "public static T Map() => new T(1);", "Maps.Map().High", claimed)), StringComparison.Ordinal);
    }

    /// <summary>A virtual member overridden with its own code is not read as what the constructor assigns.</summary>
    [Fact]
    public async Task AnOverriddenMemberWithItsOwnCode_IsNotTakenAsStored()
    {
        var types = """
            using Verifiable.Contracts;
            [Verifiable] public record B { public virtual int V { get; init; } }
            [Verifiable] public sealed record T : B
            {
                public T(int a) { V = a; }
                public override int V { get => 9; init { } }
            }
            """;
        Assert.Contains("VER", await Errors(Claim(types, "public static T Map() => new T(3);", "Maps.Map().V", 3)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnprovedHelper_IsNotBelieved()
    {
        var errors = await Errors(Claim(Pair, "[Unverifiable] public static Pair Map(int a) => new Pair(a, a);", "Maps.Map(3).Low", 3));
        Assert.Contains("VER006", errors, StringComparison.Ordinal);
    }

    /// <summary>The constructor's precondition is the helper's to show, once: the caller's proof does not ask it again.</summary>
    [Fact]
    public async Task AHelperThatBreaksItsConstructorsPrecondition_ReportsItOnce_AndTheCallerIsStillChecked()
    {
        var types = """
            using Verifiable.Contracts;
            [Verifiable] public static class Rules
            {
                public static int Same(int x) { Spec.Requires(x > 0, "Positive too."); Spec.Ensures<int>(r => r == x); return x; }
            }
            [Verifiable] public readonly partial struct T
            {
                public T(int a) { Spec.Requires(a > 0, "Positive."); Low = Rules.Same(a); }
                public int Low { get; }
            }
            """;
        var errors = await Errors(Claim(types, "public static T Map() => new T(-1);", "Maps.Map().Low", 5));
        Assert.Equal(1, errors.Split('\n').Count(e => e.StartsWith("VER102 Precondition of Maps.Map fails: Positive.;", StringComparison.Ordinal)));
        Assert.Contains("VER102 Postcondition of Caller.Check", errors, StringComparison.Ordinal);
    }

    /// <summary>A helper that breaks its type's rule leaves the caller where a positional record leaves it: VER105, not a silent pass.</summary>
    [Fact]
    public async Task AHelperThatBreaksItsRule_BehavesAsAPositionalRecordDoes()
    {
        const string Rule = "[Invariant(\"Ordered.\")] public bool Ordered => Low <= High;";
        var explicitly = "using Verifiable.Contracts; [Verifiable] public readonly partial record struct T { public T(int low, int high) " +
                         "{ Low = low; High = high; VerifiableEntry.Built(this); } public int Low { get; } public int High { get; } " + Rule + " }";
        var positional = "using Verifiable.Contracts; [Verifiable] public readonly partial record struct T(int Low, int High) { " + Rule + " }";
        const string Helper = "public static T Map() => new T(2, 1);";

        var mine = await Errors(Claim(explicitly, Helper, "Maps.Map().Low", 99));
        var theirs = await Errors(Claim(positional, Helper, "Maps.Map().Low", 99));
        static string[] Ids(string errors) => [.. errors.Split('\n').Select(e => e.Split(' ')[0]).Where(e => e.StartsWith("VER", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

        Assert.Contains("VER105", mine, StringComparison.Ordinal);
        Assert.Equal(Ids(theirs), Ids(mine));
    }

    [Fact]
    public async Task ARecursiveHelper_IsNotUnrolledIntoAFalseFact()
    {
        var source = Claim(Pair, """
            public static Pair Map(int n) { Spec.Requires(n >= 0); Spec.Decreases(n); return n == 0 ? new Pair(0, 0) : Map(n - 1); }
            """, "Maps.Map(3).Low", 1);
        Assert.Contains("VER102", await Errors(source), StringComparison.Ordinal);
    }
}
