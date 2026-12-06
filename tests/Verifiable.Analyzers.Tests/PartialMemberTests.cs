using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #252: a use of a partial member binds to its defining declaration, which has no body. A partial property's defining
/// part (<c>int X { get; init; }</c>) looked like an auto-property, so it was modelled as a stored field while its
/// implementing part (<c>get =&gt; 7; init { }</c>) is what runs. A partial method's contract is in its implementing
/// declaration, so callers did not check its precondition, and a call of a partial method with no implementation, which
/// the compiler removes with its arguments, was modelled as made. A property over the <c>field</c> keyword and a
/// <c>[Ghost]</c> member have storage the model holds no slot for, which equality compared away. Every claim refuted or
/// refused here is false at run time (the corpus entries <c>Soundness/Corpus/types/partial-*.cs</c> and
/// <c>field-keyword-*.cs</c> run the same programs on the CLR).
/// </summary>
public class PartialMemberTests
{
    private static async Task<Diagnostic[]> Run(string source) =>
        (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer(), new VerifiableGatekeeperAnalyzer())).ToArray();

    private static string Msg(Diagnostic d) => d.GetMessage();

    private static string Show(Diagnostic[] diags) =>
        string.Join("\n", diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal)).Select(d => $"{d.Id}: {Msg(d)}"));

    private static void AssertProved(Diagnostic[] diags) =>
        Assert.False(
            diags.Any(d => d.Id == "AD0001" || d.Severity == DiagnosticSeverity.Error || d.Id is "VER103" or "VER106"),
            Show(diags));

    /// <summary>The method is not proved: refuted or refused, and nothing went wrong on the way (a crash, a sort error).</summary>
    private static void AssertNotProved(Diagnostic[] diags, string method)
    {
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER103" or "VER104");
        Assert.True(
            diags.Any(d => d.Id is "VER101" or "VER102" && d.Severity == DiagnosticSeverity.Error && Msg(d).Contains(method, StringComparison.Ordinal)),
            Show(diags));
        Assert.DoesNotContain(diags, d => Msg(d).Contains("Internal error", StringComparison.Ordinal));
    }

    private static void AssertRefused(Diagnostic[] diags, string method, string reason)
    {
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER103" or "VER104");
        Assert.True(
            diags.Any(d => d.Id == "VER101" && d.Severity == DiagnosticSeverity.Error &&
                           Msg(d).Contains(method, StringComparison.Ordinal) && Msg(d).Contains(reason, StringComparison.Ordinal)),
            Show(diags));
    }

    // ----- Partial properties -----------------------------------------------------------------------------------------

    [Fact]
    public async Task IssueProgram_APartialPropertysDefiningPartIsNotAStoredField()
    {
        // The exact program of #252: X reads 7 whatever was assigned; on the CLR both methods return False.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public sealed partial record R { public partial int X { get; init; } }
            public sealed partial record R { public partial int X { get => 7; init { } } }
            [Verifiable] public static class T
            {
                public static bool Init() { Spec.Ensures<bool>(r => r, "t"); var r = new R { X = 5 }; return r.X == 5; }
                public static bool With() { Spec.Ensures<bool>(r => r, "t"); var r = new R() with { X = 3 }; return r.X == 3; }
            }
            """);
        AssertNotProved(diags, "Init");
        AssertNotProved(diags, "With");
    }

    [Fact]
    public async Task ImplementingPartFirst_IsStillNotAStoredField()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            public sealed partial record R { public partial int X { get => 7; init { } } }
            [Verifiable] public sealed partial record R { public partial int X { get; init; } }
            [Verifiable] public static class T
            {
                public static bool Init() { Spec.Ensures<bool>(r => r, "t"); return new R { X = 5 }.X == 5; }
            }
            """);
        AssertNotProved(diags, "Init");
    }

    [Fact]
    public async Task GetOnlyPartialProperty_IsNotReadAsAFieldHoldingItsDefault()
    {
        // `new R().X` is 7, not the default 0.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public sealed partial record R { public partial int X { get; } }
            public sealed partial record R { public partial int X { get => 7; } }
            [Verifiable] public static class T
            {
                public static bool Read() { Spec.Ensures<bool>(r => r, "t"); return new R().X == 0; }
            }
            """);
        AssertNotProved(diags, "Read");
    }

    [Fact]
    public async Task StaticPartialProperty_IsNotReadAsAnAutoProperty()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public static partial class T
            {
                public static partial int P { get; }
                public static bool Read() { Spec.Ensures<bool>(r => r, "t"); return P == 0; }
            }
            public static partial class T { public static partial int P { get => 7; } }
            """);
        AssertNotProved(diags, "Read");
    }

    [Fact]
    public async Task PartialPropertyWhoseInitStoresElsewhere_IsRefusedWhenAssigned()
    {
        // The implementing init stores into Y: `new R { X = 5 }.Y` is 5.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public sealed partial record R { public int Y { get; init; } public partial int X { get; init; } }
            public sealed partial record R { public partial int X { get => 0; init { Y = value; } } }
            [Verifiable] public static class T
            {
                public static bool Init() { Spec.Ensures<bool>(r => r, "t"); return new R { X = 5 }.Y == 0; }
                public static bool With() { Spec.Ensures<bool>(r => r, "t"); return (new R() with { X = 5 }).Y == 0; }
            }
            """);
        AssertRefused(diags, "Init", "Assigning 'R.X' is not modelled");
        AssertRefused(diags, "With", "Assigning 'R.X' is not modelled");
    }

    [Fact]
    public async Task PartialPropertyOverTheFieldKeyword_ItsStorageIsNotComparedAway()
    {
        // The implementing part stores in a backing field the model holds no slot for: R { X = 1 } and R { X = 2 } differ.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public sealed partial record R { public partial int X { get; init; } }
            public sealed partial record R { public partial int X { get => field; init => field = value; } }
            [Verifiable] public static class T
            {
                public static bool Eq(R a, R b) { Spec.Ensures<bool>(r => r, "t"); return a == b; }
            }
            """);
        AssertRefused(diags, "Eq", "has the storage of 'X'");
    }

    [Fact]
    public async Task PartialIndexer_IsNotModelledFromItsDefiningPart()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public sealed partial record R { public int V { get; init; } public partial int this[int i] { get; } }
            public sealed partial record R { public partial int this[int i] { get => 7; } }
            [Verifiable] public static class T
            {
                public static bool Read() { Spec.Ensures<bool>(r => r, "t"); return new R { V = 5 }[0] == 0; }
            }
            """);
        AssertNotProved(diags, "Read");
    }

    [Fact]
    public async Task PartialConstructor_IsRefusedWithoutACrash()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public sealed partial record R { public int X { get; init; } public partial R(int x); }
            public sealed partial record R { public partial R(int x) { X = 7; } }
            [Verifiable] public static class T
            {
                public static bool Make() { Spec.Ensures<bool>(r => r, "t"); return new R(5).X == 0; }
            }
            """);
        AssertNotProved(diags, "Make");
    }

    // ----- The field keyword and [Ghost] members ------------------------------------------------------------------------

    [Fact]
    public async Task FieldKeywordGetterWithUnverifiedBody_ItsStorageIsNotComparedAway()
    {
        // Before: no diagnostic at all, and R { X = 1 } == R { X = 2 } was proved; on the CLR it is False.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public sealed record R { public int X { [Unverifiable] get => field; init; } }
            [Verifiable] public static class T
            {
                public static bool Eq(R a, R b) { Spec.Ensures<bool>(r => r, "t"); return a == b; }
                public static bool Eq2() { Spec.Ensures<bool>(r => r, "t"); return new R { X = 1 } == new R { X = 2 }; }
            }
            """);
        AssertRefused(diags, "Eq", "has the storage of 'X'");
        AssertRefused(diags, "Eq2", "has the storage of 'X'");
    }

    [Fact]
    public async Task GhostMember_ItsStorageIsNotComparedAway()
    {
        // A [Ghost] property exists at run time, and the compiler's Equals compares it.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public sealed record R { public int A { get; init; } [Ghost] public int G { get; init; } }
            [Verifiable] public static class T
            {
                public static bool Eq(R a, R b) { Spec.Requires(a.A == b.A, "t"); Spec.Ensures<bool>(r => r, "t"); return a == b; }
            }
            """);
        AssertRefused(diags, "Eq", "has the storage of 'G'");
    }

    // ----- Partial methods ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task PartialMethod_ThePreconditionInItsImplementationIsCheckedAtTheCall()
    {
        // Before: Div(0) was not checked against x > 0, and the call throws DivideByZeroException.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public static partial class T
            {
                public static partial int Div(int x);
                public static int Caller() { Spec.Ensures<int>(r => r >= 0, "t"); return Div(0) * 0; }
            }
            public static partial class T
            {
                public static partial int Div(int x) { Spec.Requires(x > 0, "positive"); return 10 / x; }
            }
            """);
        Assert.True(diags.Any(d => d.Id == "VER102" && Msg(d).Contains("Precondition of T.Caller", StringComparison.Ordinal)), Show(diags));
    }

    [Fact]
    public async Task PartialMethod_RecursionThroughItIsFound()
    {
        // F and G call each other forever; before, the cycle through F's implementing part was not seen.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public static partial class T
            {
                public static partial int F(int n);
                public static int G(int n) { Spec.Ensures<int>(r => r == 0, "t"); return F(n); }
            }
            public static partial class T
            {
                public static partial int F(int n) { Spec.Ensures<int>(r => r == 0, "zero"); return G(n); }
            }
            """);
        AssertRefused(diags, "T.G", "Spec.Decreases");
        AssertRefused(diags, "T.F", "Spec.Decreases");
    }

    [Fact]
    public async Task UnimplementedPartialMethod_TheRemovedCallIsRefused()
    {
        // The compiler removes `Log(i++)`, increment and all: Run returns 0.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public static partial class T
            {
                static partial void Log(int x);
                public static int Run() { Spec.Ensures<int>(r => r == 1, "t"); int i = 0; Log(i++); return i; }
            }
            """);
        AssertRefused(diags, "Run", "partial method with no implementation");
    }

    // ----- Controls -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Control_AutoPropertiesAndPartialMethodsWithContracts_AreStillProved()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public sealed record R { public int X { get; init; } }
            [Verifiable] public sealed record P(int A, int B);
            [Verifiable] public static partial class T
            {
                public static bool Init() { Spec.Ensures<bool>(r => r, "t"); return new R { X = 5 }.X == 5; }
                public static bool With() { Spec.Ensures<bool>(r => r, "t"); return (new R() with { X = 3 }).X == 3; }
                public static bool Eq(R a, R b) { Spec.Requires(a.X == b.X, "t"); Spec.Ensures<bool>(r => r, "t"); return a == b; }
                public static bool EqP() { Spec.Ensures<bool>(r => r, "t"); return new P(1, 2) == new P(1, 2); }
                public static partial int Inc(int x);
                public static bool Four() { Spec.Ensures<bool>(r => r, "t"); return Inc(3) == 4; }
                public static partial int Zero(int n);
                public static bool Z() { Spec.Ensures<bool>(r => r, "t"); return Zero(5) == 0; }
            }
            public static partial class T
            {
                public static partial int Inc(int y) { Spec.Requires(y < 100, "small"); Spec.Ensures<int>(r => r == y + 1, "inc"); return y + 1; }
                public static partial int Zero(int n) { Spec.Requires(n >= 0, "n"); Spec.Decreases(n, "n goes down"); Spec.Ensures<int>(r => r == 0, "zero"); return n == 0 ? 0 : Zero(n - 1); }
            }
            """);
        AssertProved(diags);
    }
}
