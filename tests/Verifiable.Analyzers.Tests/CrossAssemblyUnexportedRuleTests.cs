using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #104, the follow-up of #101. A type rule (a <c>[TypeAlias&lt;T&gt;]</c> <c>IsValid</c> or an
/// <c>[Invariant]</c>) that cannot be exported used to be dropped silently, so code in another assembly could build a
/// value that breaks it and hand it to the library, which assumes the rule. Such constructions are now refused (VER006);
/// values that only pass through, and the rule as a premise, are unaffected (the rule is simply not assumed). Accessor
/// preconditions and computed properties whose value cannot be exported are refused the same way, and exported
/// constructor preconditions are now checked at the call instead of refused, a primary constructor's base call included (#108).
/// </summary>
public class CrossAssemblyUnexportedRuleTests
{
    private const string Library = """
        using System;
        using Verifiable.Contracts;

        namespace Lib;

        [TypeAlias<int>("Quantities are positive.")]
        public readonly partial record struct Qty
        {
            public static bool IsValid(int value) => Check(value);
            private static bool Check(int v) => v > 0;
        }

        [TypeAlias<int>("Levels are at least the floor.")]
        public readonly partial record struct Level
        {
            private static readonly int Floor = 1;
            public static bool IsValid(int value) => value >= Floor;
        }

        [TypeAlias<int>("Positives are positive.")]
        public readonly partial record struct Pos
        {
            public static bool IsValid(int value) => value > 0;
        }

        [Verifiable]
        public readonly record struct Span(int Lo, int Hi)
        {
            [Invariant("Lo never exceeds Hi.")]
            public bool Ordered() => Le(Lo, Hi);
            private static bool Le(int a, int b) => a <= b;
        }

        [Verifiable]
        public readonly record struct Win(int Lo, int Hi)
        {
            [Invariant("Lo never exceeds Hi.")]
            public bool Ordered => Le(Lo, Hi);
            private static bool Le(int a, int b) => a <= b;
        }

        [Verifiable]
        public readonly record struct Hidden(int Lo, int Hi)
        {
            [Invariant("Lo never exceeds Hi.")]
            private bool Ordered() => Lo <= Hi;
        }

        [Verifiable]
        public sealed record Ticket
        {
            internal Ticket(int number) { Number = number; }
            public int Number { get; }

            [Invariant("Ticket numbers are positive.")]
            public bool Valid() => Check(Number);
            private static bool Check(int n) => n > 0;
        }

        [Verifiable]
        public static class Api
        {
            public static int Width(Span s)
            {
                Spec.Requires(s.Lo >= 0 && s.Hi <= 1000, "Small.");
                return s.Hi - s.Lo;
            }

            public static int Take(Qty q) => q;

            public static Ticket Issue() => new Ticket(1);

            public static int Redeem(Ticket t) => t.Number;
        }
        """;

    private const string Members = """
        using Verifiable.Contracts;

        namespace Lib;

        [Verifiable]
        public sealed record Meter(int Raw)
        {
            public int Half
            {
                get
                {
                    Spec.Requires(Raw > 1, "Half needs two.");
                    return Raw / 2;
                }
            }

            public int Triple => Times3(Raw);
            private static int Times3(int v) => v > 1000 || v < -1000 ? 0 : v * 3;

            public int Double => Raw > 1000 || Raw < -1000 ? 0 : Raw * 2;
        }

        [Verifiable]
        public sealed record Gauge(int Start)
        {
            private readonly int _level;

            public int Level
            {
                get => _level;
                init
                {
                    Spec.Requires(value > 0, "A level is positive.");
                    _level = value;
                }
            }
        }

        [Verifiable]
        public sealed record Box
        {
            public Box(int size)
            {
                Spec.Requires(size > 0, "A box has a size.");
                Size = size;
            }

            public int Size { get; }
        }

        [Verifiable]
        public record Pair(int A, int B)
        {
            [Invariant("A never exceeds B.")]
            public bool Ordered() => Le(A, B);
            private static bool Le(int a, int b) => a <= b;
        }

        [Verifiable]
        public record Base
        {
            public Base(int size)
            {
                Spec.Requires(size > 0, "A base has a size.");
                Size = size;
            }

            public int Size { get; }
        }

        [Verifiable]
        public sealed record Crate
        {
            public Crate(int size)
            {
                Spec.Requires(Fits(size), "A crate fits.");
                Size = size;
            }

            private static bool Fits(int size) => size > 0 && size < 100;

            public int Size { get; }
        }
        """;

    private static Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string body, string library = Library) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            $$"""
            using System;
            using Verifiable.Contracts;
            using Lib;

            namespace App;

            [Verifiable]
            public static class Caller
            {
            {{body}}
            }
            """,
            [AnalyzerTestHarness.CompileLibraryReference(library, "Lib")],
            null,
            null,
            new VerifiableGatekeeperAnalyzer(),
            new VerifiableSmtAnalyzer());

    private static void AssertRefused(ImmutableArray<Diagnostic> diags, string subject, params string[] reasonParts)
    {
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        var refusal = Assert.Single(diags, d => d.Id == "VER006" && d.GetMessage().Contains(subject));
        Assert.Equal(DiagnosticSeverity.Error, refusal.Severity);
        foreach (var part in reasonParts)
        {
            Assert.Contains(part, refusal.GetMessage());
        }
    }

    private static void AssertClean(ImmutableArray<Diagnostic> diags) =>
        Assert.Empty(diags.Where(d => d.Id is "AD0001" or "VER104" or "VER101" || d.Severity == DiagnosticSeverity.Error));

    [Fact]
    public async Task TypeAliasWithPrivateHelper_ConstructionIsRefused()
    {
        // Before #104 this was accepted: Take assumes its Qty is valid, and nothing checked the 0.
        var made = await AnalyzeAsync("""
                public static int Use() => Api.Take(new Qty(0));
            """);
        AssertRefused(made, "new Qty(...)", "Qty.IsValid(int)", "Quantities are positive.", "`Qty.Check(int)`, which is private");

        var from = await AnalyzeAsync("""
                public static Qty Use() => Qty.From(5);
            """);
        AssertRefused(from, "Qty.From(...)", "private");
    }

    [Fact]
    public async Task TypeAliasWithUnwritableStaticField_WithIsRefused()
    {
        var diags = await AnalyzeAsync("""
                public static Level Use(Level l) => l with { Value = 0 };
            """);
        AssertRefused(diags, "Level with { ... }", "Level.IsValid(int)", "`Level.Floor`, which is private");
    }

    [Fact]
    public async Task TypeAliasWithPrivateHelper_PassingAValueOnIsFine_AndItIsNotAssumed()
    {
        // A value received from the library keeps its rule, so passing it back needs no proof here.
        AssertClean(await AnalyzeAsync("""
                public static int Use(Qty q) => Api.Take(q);
            """));

        // The rule is not assumed either (this is only incompleteness): the postcondition cannot be proved.
        var premise = await AnalyzeAsync("""
                public static int Use(Qty q)
                {
                    Spec.Ensures<int>(r => r > 0, "Positive.");
                    return q;
                }
            """);
        Assert.DoesNotContain(premise, d => d.Id is "AD0001" or "VER104" or "VER101" or "VER006");
        Assert.Contains(premise, d => d.Id == "VER102" && d.GetMessage().Contains("Positive."));
    }

    [Fact]
    public async Task InvariantWithPrivateHelper_ConstructionAndWithAreRefused()
    {
        // Before #104: VER101 "must be a single-expression method or property", only a warning in a method without
        // contracts, so Api.Width received an inverted Span.
        var made = await AnalyzeAsync("""
                public static int Use() => Api.Width(new Span(5, 3));
            """);
        AssertRefused(made, "new Span(...)", "Span.Ordered()", "Lo never exceeds Hi.", "`Span.Le(int, int)`, which is private");

        var with = await AnalyzeAsync("""
                public static Span Use(Span s) => s with { Lo = 7 };
            """);
        AssertRefused(with, "Span with { ... }", "Span.Ordered()");

        var property = await AnalyzeAsync("""
                public static Win Use() => new Win(5, 3);
            """);
        AssertRefused(property, "new Win(...)", "Win.Ordered", "`Win.Le(int, int)`, which is private");
    }

    [Fact]
    public async Task PrivateInvariantMember_ConstructionIsRefused()
    {
        // A private [Invariant] is not even visible to this compilation. Before #104 it was simply absent here.
        var diags = await AnalyzeAsync("""
                public static Hidden Use() => new Hidden(5, 3);
            """);
        AssertRefused(diags, "new Hidden(...)", "Hidden.Ordered()", "it is private, so other assemblies cannot see it");
    }

    [Fact]
    public async Task InvariantWithPrivateHelper_IsNotAssumed_AndPassingOnIsFine()
    {
        // Before #104 every method with such a parameter was refused (VER101), even when the rule was not needed.
        AssertClean(await AnalyzeAsync("""
                public static int Use(Span s)
                {
                    Spec.Requires(s.Lo >= 0 && s.Hi <= 1000, "Small.");
                    return Api.Width(s);
                }
            """));

        var premise = await AnalyzeAsync("""
                public static int Use(Span s)
                {
                    Spec.Requires(s.Lo >= 0 && s.Hi <= 1000, "Small.");
                    Spec.Ensures<int>(r => r >= 0, "Not negative.");
                    return s.Hi - s.Lo;
                }
            """);
        Assert.DoesNotContain(premise, d => d.Id is "AD0001" or "VER104" or "VER101" or "VER006");
        Assert.Contains(premise, d => d.Id == "VER102" && d.GetMessage().Contains("Not negative."));
    }

    [Fact]
    public async Task RuleOfATypeOtherAssembliesCannotConstruct_IsOnlyAPremise()
    {
        AssertClean(await AnalyzeAsync("""
                public static int Use() => Api.Redeem(Api.Issue());
            """));
    }

    [Fact]
    public async Task ExportedIsValid_FromIsCheckedAcrossAssemblies()
    {
        // From's generated precondition is not in the metadata (generators do not see each other's output); it is now
        // checked from the exported IsValid. Before #104, Pos.From(0) in a method that kept the value was accepted.
        var broken = await AnalyzeAsync("""
                public static int Use()
                {
                    var p = Pos.From(0);
                    return 1;
                }
            """);
        Assert.DoesNotContain(broken, d => d.Id is "AD0001" or "VER104" or "VER006");
        Assert.Contains(broken, d => d.Id == "VER102" && d.GetMessage().Contains("Positives are positive."));

        AssertClean(await AnalyzeAsync("""
                public static Pos Use() => Pos.From(5);
            """));
    }

    [Fact]
    public async Task GetterPrecondition_ReadIsRefused()
    {
        // Before #104 the read was accepted: the getter's precondition was neither exported nor marked.
        var diags = await AnalyzeAsync("""
                public static int Use(Meter m) => m.Half;
            """, Members);
        AssertRefused(diags, "Meter.Half", "Spec.Requires(Raw > 1", "Half needs two.", "accessors are not exported");
    }

    [Fact]
    public async Task InitPrecondition_WriteIsRefused()
    {
        var diags = await AnalyzeAsync("""
                public static int Use() => new Gauge(1) { Level = 0 }.Start;
            """, Members);
        AssertRefused(diags, "Gauge.Level", "Spec.Requires(value > 0", "A level is positive.");
    }

    [Fact]
    public async Task ComputedPropertyWhoseValueCannotBeExported_ReadIsRefused()
    {
        // Before #104 Triple was taken for a stored field, which `new Meter(3)` left at 0, so this false
        // postcondition (the real value is 9) was proved.
        var diags = await AnalyzeAsync("""
                public static int Use()
                {
                    Spec.Ensures<int>(r => r == 0, "Zero.");
                    return new Meter(3).Triple;
                }
            """, Members);
        AssertRefused(diags, "Meter.Triple", "the value of `Meter.Triple` cannot be exported", "`Meter.Times3(int)`, which is private");

        // An exported computed property is still followed.
        var exported = await AnalyzeAsync("""
                public static int Use()
                {
                    Spec.Ensures<int>(r => r == 6, "Six.");
                    return new Meter(3).Double;
                }
            """, Members);
        AssertClean(exported);
    }

    [Fact]
    public async Task ExportedConstructorPrecondition_IsCheckedNotRefused()
    {
        // Before #104 every cross-assembly `new Box(...)` was refused (the precondition was marked, as the caller side
        // did not check constructors of other assemblies). Now the exported precondition is proved at the call.
        var broken = await AnalyzeAsync("""
                public static int Use() => new Box(0).Size;
            """, Members);
        Assert.DoesNotContain(broken, d => d.Id is "AD0001" or "VER104" or "VER006");
        Assert.Contains(broken, d => d.Id == "VER102" && d.GetMessage().Contains("A box has a size."));

        AssertClean(await AnalyzeAsync("""
                public static int Use() => new Box(5).Size;
            """, Members));

        var met = await AnalyzeAsync("""
                public static int Use(int n)
                {
                    Spec.Requires(n > 0, "Positive.");
                    return new Box(n).Size;
                }
            """, Members);
        AssertClean(met);
    }

    [Fact]
    public async Task DerivedTypeInheritsTheUnexportedRule_ConstructionIsRefused()
    {
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            """
            using Verifiable.Contracts;

            namespace App;

            [Verifiable]
            public sealed record Sub(int A, int B) : Lib.Pair(A, B);

            [Verifiable]
            public static class Caller
            {
                public static Sub Use() => new Sub(5, 3);
            }
            """,
            [AnalyzerTestHarness.CompileLibraryReference(Members, "Lib")],
            null,
            null,
            new VerifiableGatekeeperAnalyzer(),
            new VerifiableSmtAnalyzer());
        AssertRefused(diags, "new Sub(...)", "Pair.Ordered()", "private");
    }

    [Fact]
    public async Task BaseConstructorPreconditionOfAnotherAssembly_IsCheckedOrRefused()
    {
        static Task<ImmutableArray<Diagnostic>> Derive(string type) => AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            $$"""
            using Verifiable.Contracts;

            namespace App;

            [Verifiable]
            {{type}}
            """,
            [AnalyzerTestHarness.CompileLibraryReference(Members, "Lib")],
            null,
            null,
            new VerifiableGatekeeperAnalyzer(),
            new VerifiableSmtAnalyzer());

        // An explicit constructor's base call is proved against the exported precondition.
        var explicitCtor = await Derive("public sealed record Zero : Lib.Base { public Zero() : base(0) { } }");
        Assert.DoesNotContain(explicitCtor, d => d.Id is "AD0001" or "VER104" or "VER006");
        Assert.Contains(explicitCtor, d => d.Id == "VER102" && d.GetMessage().Contains("A base has a size."));

        // A primary constructor's base call is proved against it the same way (#108; it used to be refused).
        var primary = await Derive("public sealed record Zero() : Lib.Base(0);");
        Assert.DoesNotContain(primary, d => d.Id is "AD0001" or "VER104" or "VER006");
        Assert.Contains(primary, d => d.Id == "VER102" && d.GetMessage().Contains("A base has a size."));

        var primaryMet = await Derive("public sealed record One(int N) : Lib.Base(N > 0 ? N : 1);");
        Assert.DoesNotContain(primaryMet, d => d.Severity == DiagnosticSeverity.Error || d.Id is "AD0001" or "VER104");
    }

    [Fact]
    public async Task PrimaryBaseCallIntoConstructorWhosePreconditionCannotBeExported_IsRefused()
    {
        const string library = """
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public record Bin
            {
                public Bin(int size)
                {
                    Spec.Requires(Fits(size), "A bin fits.");
                    Size = size;
                }

                private static bool Fits(int size) => size > 0 && size < 100;

                public int Size { get; }
            }
            """;

        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            """
            using Verifiable.Contracts;

            namespace App;

            [Verifiable]
            public sealed record Small() : Lib.Bin(5);
            """,
            [AnalyzerTestHarness.CompileLibraryReference(library, "Lib")],
            null,
            null,
            new VerifiableGatekeeperAnalyzer(),
            new VerifiableSmtAnalyzer());
        AssertRefused(diags, "Bin(...)", "Fits(size)", "private");
    }

    [Fact]
    public async Task ConstructorPreconditionThatCannotBeExported_IsStillRefused()
    {
        var diags = await AnalyzeAsync("""
                public static int Use() => new Crate(5).Size;
            """, Members);
        AssertRefused(diags, "new Crate(...)", "Fits(size)", "private");
    }

    [Fact]
    public async Task RuleNamingSomethingThisCompilationCannotSee_ConstructionIsRefused()
    {
        // With any [InternalsVisibleTo], internal helpers are exported, but a caller not named there cannot read them:
        // the exported rule does not compile here, which fails closed like a missing one.
        const string library = """
            using System.Runtime.CompilerServices;
            using Verifiable.Contracts;

            [assembly: InternalsVisibleTo("SomeOtherAssembly")]

            namespace Lib;

            [Verifiable]
            public readonly record struct Span(int Lo, int Hi)
            {
                [Invariant("Lo never exceeds Hi.")]
                public bool Ordered() => Le(Lo, Hi);
                internal static bool Le(int a, int b) => a <= b;
            }
            """;

        var diags = await AnalyzeAsync("""
                public static Span Use() => new Span(5, 3);
            """, library);
        AssertRefused(diags, "new Span(...)", "Span.Ordered", "cannot be read in this compilation");
    }

    [Fact]
    public async Task LibraryBuild_ReportsEachRuleAndAccessorThatCannotBeExported()
    {
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            Library, null, null, null, new VerifiableGatekeeperAnalyzer());

        var refused = diags.Where(d => d.Id == "VER211").ToList();
        Assert.All(refused, d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
        Assert.Contains(refused, d => d.GetMessage().Contains("TYPE RULE NOT EXPORTED") && d.GetMessage().Contains("`Qty.IsValid(int)` of `Qty`"));
        Assert.Contains(refused, d => d.GetMessage().Contains("`Level.IsValid(int)` of `Level`") && d.GetMessage().Contains("Floor"));
        Assert.Contains(refused, d => d.GetMessage().Contains("`Span.Ordered()` of `Span`"));
        Assert.Contains(refused, d => d.GetMessage().Contains("`Win.Ordered` of `Win`"));
        Assert.Contains(refused, d => d.GetMessage().Contains("`Hidden.Ordered()` of `Hidden`") && d.GetMessage().Contains("private"));
        Assert.DoesNotContain(refused, d => d.GetMessage().Contains("Pos."));
        Assert.Equal(5, refused.Count);

        var premise = Assert.Single(diags, d => d.Id == "VER212");
        Assert.Equal(DiagnosticSeverity.Info, premise.Severity);
        Assert.Contains("`Ticket.Valid()` of `Ticket`", premise.GetMessage());
        Assert.Contains("Other assemblies cannot construct a `Ticket`", premise.GetMessage());

        var members = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            Members, null, null, null, new VerifiableGatekeeperAnalyzer());
        var memberProblems = members.Where(d => d.Id == "VER211").Select(d => d.GetMessage()).ToList();
        Assert.Contains(memberProblems, m => m.Contains("Spec.Requires(Raw > 1") && m.Contains("`Meter.Half.get`"));
        Assert.Contains(memberProblems, m => m.Contains("Spec.Requires(value > 0") && m.Contains("`Gauge.Level.init`"));
        Assert.Contains(memberProblems, m => m.Contains("PROPERTY NOT EXPORTED") && m.Contains("`Meter.Triple`"));
        Assert.Contains(memberProblems, m => m.Contains("`Meter.Half`") && m.Contains("not a single expression"));
        Assert.Contains(memberProblems, m => m.Contains("`Gauge.Level`") && m.Contains("`Gauge._level`"));
        Assert.Contains(memberProblems, m => m.Contains("Fits(size)") && m.Contains("Crate.Crate(int)"));
        Assert.Contains(memberProblems, m => m.Contains("`Pair.Ordered()` of `Pair`"));
        Assert.DoesNotContain(memberProblems, m => m.Contains("Box") || m.Contains("Meter.Double") || m.Contains("Start"));
        Assert.Equal(7, memberProblems.Count);
    }
}
