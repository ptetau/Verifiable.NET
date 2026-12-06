using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// A type's rules (TypeAlias <c>IsValid</c>, <c>[Invariant]</c>, closed enums) may be assumed of a value only where every
/// way that value can be made has been checked against them (#145).
/// </summary>
public class TypeRuleSymmetryTests
{
    private static async Task<Diagnostic[]> RunAsync(string source)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        return diags.ToArray();
    }

    private static bool Rejected(Diagnostic[] d) => d.Any(x => x.Severity == DiagnosticSeverity.Error || x.Id == "VER106");

    private static bool RejectedWith(Diagnostic[] d, string messagePart) =>
        d.Any(x => x.Severity == DiagnosticSeverity.Error && x.GetMessage().Contains(messagePart));

    private static string Show(Diagnostic[] d) => string.Join("\n", d.Select(x => x.ToString()));

    private static string Wrap(string body) => $$"""
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using Verifiable.Contracts;

        namespace Sample;

        [TypeAlias<int>("Positive.")]
        public readonly partial record struct PosInt
        {
            public static bool IsValid(int value) => value > 0;

            public int ReadPos()
            {
                Spec.Ensures<int>(r => r > 0, "A valid value is positive.");
                var v = Value;
                return v;
            }
        }

        [Verifiable]
        public sealed record Account(int Balance)
        {
            [Invariant("A balance is never negative.")]
            public bool NonNegative() => Balance >= 0;

            public int ReadBalance()
            {
                Spec.Ensures<int>(r => r >= 0, "A valid account has a non-negative balance.");
                var b = Balance;
                return b;
            }
        }

        {{body}}
        """;

    // ---- 1. Receivers, `new` of a type alias -------------------------------------------------------------------

    [Fact]
    public async Task InvalidReceiver_OfInstanceMethod_IsRejected()
    {
        var d = await RunAsync(Wrap("""
            [Verifiable]
            public static class C
            {
                public static int Caller(Account a)
                {
                    Spec.Ensures<int>(r => r >= 0, "Still non-negative.");
                    return (a with { Balance = -100 }).ReadBalance();
                }
            }
            """));
        Assert.True(RejectedWith(d, "[Invariant] Account.NonNegative (receiver of 'Account.ReadBalance')"), Show(d));
    }

    [Fact]
    public async Task ValidReceiver_OfInstanceMethod_IsProved()
    {
        var d = await RunAsync(Wrap("""
            [Verifiable]
            public static class C
            {
                public static int Caller(Account a, int x)
                {
                    Spec.Requires(x >= 0, "Not negative.");
                    Spec.Ensures<int>(r => r >= 0, "Still non-negative.");
                    return (a with { Balance = x }).ReadBalance();
                }
            }
            """));
        Assert.False(Rejected(d), Show(d));
    }

    [Fact]
    public async Task NewTypeAlias_FromUncheckedValue_IsRejected_BecauseTheConstructorThrows()
    {
        var d = await RunAsync(Wrap("""
            [Verifiable]
            public static class C
            {
                public static int Caller(int x)
                {
                    Spec.Requires(x >= 0, "Not negative.");
                    var p = new PosInt(x);
                    return x;
                }
            }
            """));
        Assert.True(RejectedWith(d, "'new PosInt(...)' throws unless PosInt.IsValid holds"), Show(d));
    }

    [Fact]
    public async Task NewTypeAlias_FromCheckedValue_CallsItsMethod_IsProved()
    {
        var d = await RunAsync(Wrap("""
            [Verifiable]
            public static class C
            {
                public static int Caller(int x)
                {
                    Spec.Requires(x > 0, "Positive.");
                    Spec.Ensures<int>(r => r > 0, "Still positive.");
                    return new PosInt(x).ReadPos();
                }
            }
            """));
        Assert.False(Rejected(d), Show(d));
    }

    [Fact]
    public async Task ReadUnchecked_OnAnInvalidReceiver_IsRejected()
    {
        var d = await RunAsync("""
            using System;
            using Verifiable.Contracts;

            namespace Sample;

            [Refined<int>]
            public readonly partial record struct Slot
            {
                public static bool IsValid(int idx) => idx is >= 0 and < 4;

                public int ReadFar(ReadOnlySpan<int> buffer)
                {
                    Spec.Requires(buffer.Length >= 4, "Room for every slot.");
                    return (this with { Value = 1000 }).ReadUnchecked(buffer);
                }
            }
            """);
        Assert.True(RejectedWith(d, "Slot.IsValid (receiver of 'Slot.ReadUnchecked')"), Show(d));
    }

    // ---- 2. Static auto-properties ------------------------------------------------------------------------------

    [Theory]
    [InlineData("public static PosInt P { get; }")]
    [InlineData("public static PosInt P { get; } = default;")]
    public async Task StaticAutoProperty_IsNotAssumedValid(string declaration)
    {
        var d = await RunAsync(Wrap($$"""
            [Verifiable]
            public static class C
            {
                {{declaration}}

                public static int Read()
                {
                    Spec.Ensures<int>(r => r > 0, "A valid value is positive.");
                    return P.Value;
                }
            }
            """));
        Assert.True(RejectedWith(d, "A valid value is positive."), Show(d));
    }

    [Fact]
    public async Task StaticAutoPropertyWithInvalidInitializer_IsNotAssumedValid()
    {
        var d = await RunAsync(Wrap("""
            [Verifiable]
            public static class C
            {
                public static Account Bad { get; } = new Account(-100);

                public static int Read()
                {
                    Spec.Ensures<int>(r => r >= 0, "Non-negative.");
                    return Bad.Balance;
                }
            }
            """));
        Assert.True(RejectedWith(d, "Non-negative."), Show(d));
    }

    [Fact]
    public async Task StaticAutoProperty_ReadsTheSameValueEachTime()
    {
        var d = await RunAsync(Wrap("""
            [Verifiable]
            public static class C
            {
                public static Account Acc { get; } = new Account(1);

                public static bool Same()
                {
                    Spec.Ensures<bool>(r => r, "One value.");
                    return Acc.Balance == Acc.Balance;
                }
            }
            """));
        Assert.False(Rejected(d), Show(d));
    }

    // ---- 3. Containers: generic records, tuples, plain fields, dictionaries --------------------------------------

    public sealed record Container(string Declarations, string ParameterType, string Read, string Build);

    public static TheoryData<string> Containers() => new()
    {
        "box", "tuple", "field", "dictionary",
    };

    private static Container ContainerFor(string kind) => kind switch
    {
        "box" => new("public sealed record Box<T>(T Item);", "Box<Account>", "c.Item", "new Box<Account>(new Account(x))"),
        "tuple" => new("", "(Account Acc, int N)", "c.Acc", "(new Account(x), 0)"),
        "field" => new("public struct Plain { public Account Acc; }", "Plain", "c.Acc", "new Plain { Acc = new Account(x) }"),
        _ => new("", "ImmutableDictionary<int, Account>", "c[1]", "ImmutableDictionary<int, Account>.Empty.Add(1, new Account(x))"),
    };

    private static string ContainerProgram(string kind, string requires)
    {
        var c = ContainerFor(kind);
        var needsKey = string.Equals(kind, "dictionary", StringComparison.Ordinal)
            ? "Spec.Requires(c.KeyComparer == EqualityComparer<int>.Default, \"The default comparer (#267).\"); Spec.Requires(c.ContainsKey(1), \"Key 1 exists.\");"
            : "";
        return Wrap($$"""
            {{c.Declarations}}

            [Verifiable]
            public static class C
            {
                public static int Use({{c.ParameterType}} c)
                {
                    {{needsKey}}
                    Spec.Ensures<int>(r => r >= 0, "A valid account has a non-negative balance.");
                    var a = {{c.Read}};
                    var bal = a.Balance;
                    return bal;
                }

                public static int PassOn({{c.ParameterType}} c)
                {
                    {{needsKey}}
                    Spec.Ensures<int>(r => r >= 0, "Still non-negative.");
                    return Use(c);
                }

                public static int Caller(int x)
                {
                    {{requires}}
                    Spec.Ensures<int>(r => r >= 0, "Still non-negative.");
                    return Use({{c.Build}});
                }
            }
            """);
    }

    [Theory]
    [MemberData(nameof(Containers))]
    public async Task InvalidValueInsideContainer_PassedToCallee_IsRejected(string kind)
    {
        var d = await RunAsync(ContainerProgram(kind, ""));
        Assert.True(d.Any(x => x.Severity == DiagnosticSeverity.Error && x.GetMessage().Contains("Precondition of C.Caller fails")), Show(d));
        Assert.DoesNotContain(d, x => x.Severity == DiagnosticSeverity.Error && x.GetMessage().Contains("C.PassOn"));
    }

    [Theory]
    [MemberData(nameof(Containers))]
    public async Task ValidValueInsideContainer_PassedToCallee_IsProved(string kind)
    {
        var d = await RunAsync(ContainerProgram(kind, "Spec.Requires(x >= 0, \"Not negative.\");"));
        Assert.False(Rejected(d), Show(d));
    }

    // ---- 4. Results of generic methods ---------------------------------------------------------------------------

    [Theory]
    [InlineData("public static T Make<T>() => default!;", "Make<PosInt>().Value", "r > 0")]
    [InlineData("public static T Make<T>() where T : new() => new T();", "(int)Make<Status>()", "r == 1 || r == 2")]
    public async Task GenericResult_IsNotAssumedToKeepTheTypeArgumentsRules(string maker, string use, string ensures)
    {
        var d = await RunAsync(Wrap($$"""
            [Verifiable]
            public enum Status { Open = 1, Closed = 2 }

            [Verifiable]
            public static class C
            {
                {{maker}}

                public static int Use()
                {
                    Spec.Ensures<int>(r => {{ensures}}, "Holds.");
                    return {{use}};
                }
            }
            """));
        Assert.True(RejectedWith(d, "Postcondition of C.Use fails"), Show(d));
    }

    [Fact]
    public async Task GenericResult_KeepsTheCalleesPostcondition()
    {
        var d = await RunAsync(Wrap("""
            [Verifiable]
            public static class C
            {
                public static int Pick<T>(T x, int n)
                {
                    Spec.Requires(n > 0, "Positive.");
                    Spec.Ensures<int>(r => r == n, "Returns n.");
                    return n;
                }

                public static int Use(PosInt p)
                {
                    Spec.Ensures<int>(r => r == 3, "Three.");
                    return Pick(p, 3);
                }
            }
            """));
        Assert.False(Rejected(d), Show(d));
    }

    // ---- 5. Length of a string alias -----------------------------------------------------------------------------

    private static string StringAlias(string isValid) => $$"""
        using Verifiable.Contracts;

        namespace Sample;

        [TypeAlias<string>("A short title.")]
        public readonly partial record struct Title
        {
            public static bool IsValid({{isValid}}
        }

        [Verifiable]
        public static class C
        {
            public static int Len(Title t)
            {
                Spec.Ensures<int>(r => r <= 5, "At most five.");
                return t.Length;
            }
        }
        """;

    [Fact]
    public async Task StringAliasLength_WhenIsValidAllowsNull_IsRejected()
    {
        var d = await RunAsync(StringAlias("string? value) => value is null || value.Length <= 5;"));
        Assert.True(RejectedWith(d, "Value must be non-null for 't.Length'"), Show(d));
    }

    [Fact]
    public async Task StringAliasLength_WhenIsValidRulesOutNull_IsProved()
    {
        var d = await RunAsync(StringAlias("string value) => value is { Length: <= 5 };"));
        Assert.False(Rejected(d), Show(d));
    }

    // ---- 6. Elements of a collection built in the method, values a loop carries -----------------------------------

    private static string Elements(string body) => Wrap($$"""
        [Verifiable]
        public static class C
        {
            {{body}}
        }
        """);

    [Theory]
    [InlineData("ImmutableList<Account>.Empty.Add(new Account(x))[0].Balance")]
    [InlineData("ImmutableList.Create(new Account(x))[0].Balance")]
    [InlineData("ImmutableDictionary<int, Account>.Empty.SetItem(1, new Account(x))[1].Balance")]
    public async Task ElementOfACollectionBuiltHere_IsNotAssumedValid(string read)
    {
        var d = await RunAsync(Elements($$"""
            public static int Read(int x)
            {
                Spec.Ensures<int>(r => r >= 0, "Non-negative.");
                return {{read}};
            }
            """));
        Assert.True(RejectedWith(d, "Non-negative."), Show(d));
    }

    [Theory]
    [InlineData("ImmutableList<Account> xs", "xs[0].Balance", "xs.Count > 0")]
    [InlineData("ImmutableList<ImmutableList<Account>> xss", "xss[0][0].Balance", "xss.Count > 0 && xss[0].Count > 0")]
    [InlineData("ImmutableDictionary<int, Account> d", "d[1].Balance", "d.KeyComparer == EqualityComparer<int>.Default && d.ContainsKey(1)")]
    [InlineData("Account a", "ImmutableList<Account>.Empty.Add(a)[0].Balance", "true")]
    public async Task ElementOfACollectionFromOutside_OrOfCheckedItems_IsValid(string parameter, string read, string requires)
    {
        var d = await RunAsync(Elements($$"""
            public static int Read({{parameter}})
            {
                Spec.Requires({{requires}}, "There is an item.");
                Spec.Ensures<int>(r => r >= 0, "Non-negative.");
                return {{read}};
            }
            """));
        Assert.False(Rejected(d), Show(d));
    }

    [Fact]
    public async Task ResultOfAGenericMethod_HasNoElementRules()
    {
        var d = await RunAsync(Elements("""
            public static ImmutableList<T> One<T>() => ImmutableList.Create(default(T)!);

            public static int Read()
            {
                Spec.Ensures<int>(r => r > 0, "Positive.");
                var xs = One<PosInt>();
                return xs.Count > 0 ? xs[0].Value : 1;
            }
            """));
        Assert.True(RejectedWith(d, "Positive."), Show(d));
    }

    [Fact]
    public async Task ValueCarriedRoundALoop_IsCheckedAfterEveryPass()
    {
        var d = await RunAsync(Elements("""
            public static int Read(int x)
            {
                Spec.Ensures<int>(r => r >= 0, "Non-negative.");
                var a = new Account(0);
                for (var i = 0; i < 1; i++)
                {
                    Spec.LoopInvariant(i >= 0 && i <= 1, "Counts to one.");
                    Spec.Decreases(1 - i, "Counts up.");
                    a = new Account(x);
                }
                return a.Balance;
            }
            """));
        Assert.True(RejectedWith(d, "'a' is carried round the loop"), Show(d));
    }

    [Fact]
    public async Task ValidValueCarriedRoundALoop_KeepsItsRules()
    {
        var d = await RunAsync(Elements("""
            public static int Read(Account start, ImmutableList<Account> xs)
            {
                Spec.Ensures<int>(r => r >= 0, "Non-negative.");
                var a = start;
                foreach (var b in xs)
                {
                    Spec.LoopInvariant(true, "Nothing more.");
                    a = b;
                }
                return a.Balance;
            }
            """));
        Assert.False(Rejected(d), Show(d));
    }
}
