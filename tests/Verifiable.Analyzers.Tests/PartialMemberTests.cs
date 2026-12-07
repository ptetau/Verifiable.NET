using System;
using System.Globalization;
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
        (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer(), new VerifiableGatekeeperAnalyzer()).ConfigureAwait(false)).ToArray();

    private static string Msg(Diagnostic d) => d.GetMessage(CultureInfo.InvariantCulture);

    private static string Show(Diagnostic[] diags) =>
        string.Join('\n', diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal)).Select(d => $"{d.Id}: {Msg(d)}"));

    private static void AssertProved(Diagnostic[] diags) =>
        Assert.False(
            diags.Any(d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal) || d.Severity == DiagnosticSeverity.Error || d.Id is "VER103" or "VER106"),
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
            diags.Any(d => string.Equals(d.Id, "VER101", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error &&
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
        Assert.True(diags.Any(d => string.Equals(d.Id, "VER102", StringComparison.Ordinal) && Msg(d).Contains("Precondition of T.Caller", StringComparison.Ordinal)), Show(diags));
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

    // ----- [Conditional] methods (#266) ---------------------------------------------------------------------------------

    [Fact]
    public async Task ReviewProgram_ACallToAConditionalMethodIsRefused()
    {
        // NEVER_DEFINED_SYMBOL is not defined, so the compiler removes the call and i++ with it: on the CLR Run returns 0.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public static class T
            {
                [System.Diagnostics.Conditional("NEVER_DEFINED_SYMBOL")] public static void Log(int x) { }
                public static int Run() { Spec.Ensures<int>(r => r == 1, "t"); int i = 0; Log(i++); return i; }
                public static int Pure(int n) { Spec.Ensures<int>(r => r == n, "t"); Log(n); return n; }
            }
            """);
        AssertRefused(diags, "Run", "'T.Log' is [Conditional]");
        // Refused whether or not the symbol is defined, and whatever the arguments are: only the build knows.
        AssertRefused(diags, "Pure", "'T.Log' is [Conditional]");
    }

    [Fact]
    public async Task OverrideOfAConditionalMethod_IsConditionalToo()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public abstract class Base { [System.Diagnostics.Conditional("NEVER_DEFINED_SYMBOL")] public virtual void Log(int x) { } }
            [Verifiable] public sealed class Sink : Base { public override void Log(int x) { } }
            [Verifiable] public static class T
            {
                public static int Run(Sink s) { Spec.Ensures<int>(r => r == 1, "t"); int i = 0; s.Log(i++); return i; }
            }
            """);
        AssertRefused(diags, "Run", "is [Conditional]");
    }

    [Fact]
    public async Task GhostLemmaWithAnArgumentThatChangesState_IsRefused_AndOneWithoutIsStillProved()
    {
        var diags = await Run("""
            using System.Diagnostics;
            using Verifiable.Contracts;
            [Verifiable] public static class Lem
            {
                [Ghost, Conditional("VERIFIABLE_SPEC")]
                public static void L(int x) { Spec.Requires(x >= 0, "x"); Spec.Ensures(x * 0 == 0, "t"); }
            }
            [Verifiable] public static class T
            {
                public static int Inc() { Spec.Ensures<int>(r => r == 1, "t"); int i = 0; Lem.L(i++); return i; }
                public static int Ok(int n) { Spec.Requires(n >= 0, "n"); Spec.Ensures<int>(r => r == n, "t"); Lem.L(n); return n; }
            }
            """);
        AssertRefused(diags, "Inc", "the argument 'i++' changes state");
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && Msg(d).Contains("T.Ok", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReReviewProgram_StateChangesInSpecArgumentsAndLemmaArguments_AreRefused()
    {
        // Every claim is false on the CLR: the compiler removes the lemma call and the Requires, RequiresWhen and
        // LoopInvariant calls with their arguments, so Ghost returns 0, Req(5) 5, ReqWhen(3) 3 and Inv 0.
        var diags = await Run("""
            using System.Diagnostics;
            using Verifiable.Contracts;
            [Verifiable] public static class T
            {
                [Ghost, Conditional("VERIFIABLE_SPEC")] public static void Lem(int x) { }
                public static int Ghost() { Spec.Ensures<int>(r => r == 1, "t"); int? i = null; Lem(i ??= 1); return i ?? 0; }
                public static int Req(int x) { Spec.Requires((x = 1) == 1, "r"); Spec.Ensures<int>(r => r == 1, "t"); return x; }
                public static int ReqWhen(int x) { Spec.RequiresWhen((x = 5) == 5, x == 5, "r"); Spec.Ensures<int>(r => r == 5, "t"); return x; }
                public static int Inv()
                {
                    Spec.Ensures<int>(r => r == 7, "t");
                    int j = 0;
                    for (int k = 0; k < 3; k++) { Spec.LoopInvariant(k >= 0 && k <= 3, "k"); Spec.LoopInvariant((j = 7) == 7, "inv"); Spec.Decreases(3 - k, "d"); }
                    return j;
                }
                public static int Ens(int x) { Spec.Ensures<int>(r => (x = 2) == 2, "t"); return x; }
                public static bool Imp(int x) { Spec.Ensures<bool>(r => r, "t"); return Spec.Implies((x = 1) == 1, x == 1); }
            }
            """);
        AssertRefused(diags, "T.Ghost", "the argument 'i ??= 1' changes state");
        AssertRefused(diags, "T.Req", "'Spec.Requires' has an argument that changes state");
        AssertRefused(diags, "T.ReqWhen", "'Spec.RequiresWhen' has an argument that changes state");
        AssertRefused(diags, "T.Inv", "'Spec.LoopInvariant' has an argument that changes state");
        AssertRefused(diags, "T.Ens", "'Spec.Ensures' has an argument that changes state");
        AssertRefused(diags, "T.Imp", "'Spec.Implies' has an argument that changes state");
    }

    [Fact]
    public async Task Control_PureSpecificationsAndLemmaArguments_AreStillProved()
    {
        var diags = await Run("""
            using System.Diagnostics;
            using Verifiable.Contracts;
            [Verifiable] public static class T
            {
                [Ghost, Conditional("VERIFIABLE_SPEC")] public static void Lem(int x) { Spec.Requires(x >= 0, "x"); Spec.Ensures(x * 0 == 0, "t"); }
                public static int Twice(int x) { Spec.Requires(x >= 0 && x < 1000, "x"); Spec.Ensures<int>(r => r == 2 * x, "t"); return x + x; }
                public static int Count(int n)
                {
                    Spec.Requires(n >= 0 && n < 100, "n");
                    Spec.RequiresWhen(n > 50, n < 100, "n");
                    Spec.Ensures<int>(r => r == n, "t");
                    int s = 0;
                    for (int k = 0; k < n; k++) { Spec.LoopInvariant(s == k && k >= 0 && k <= n, "s"); Spec.Decreases(n - k, "d"); s++; }
                    Lem(Twice(s));
                    return s;
                }
            }
            """);
        AssertProved(diags);
    }

    // ----- Partial members of generic types and partial types with a primary constructor (#266) -----------------------

    [Fact]
    public async Task PartialMembersOfAConstructedGenericType_AreFollowedNotRefused()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public sealed partial record G<T>(T V)
            {
                public partial int F(int x);
                public partial int F(int x) { Spec.Ensures<int>(r => r == x + 1, "t"); return x + 1; }
                public partial T Id(T x);
                public partial T Id(T x) { Spec.Ensures<T>(r => Equals(r, x), "t"); return x; }
                public partial int P { get; }
                public partial int P { get => 7; }
            }
            [Verifiable] public static class U
            {
                public static int UseF() { Spec.Ensures<int>(r => r == 2, "t"); return new G<int>(0).F(1); }
                public static bool Eq() { Spec.Ensures<bool>(r => r, "t"); return new G<int>(1) == new G<int>(1); }
                public static bool UseP() { Spec.Ensures<bool>(r => r, "t"); return new G<int>(1).P == 0; }
            }
            """);
        Assert.DoesNotContain(diags, d => Msg(d).Contains("generic partial method", StringComparison.Ordinal));
        Assert.DoesNotContain(diags, d => Msg(d).Contains("partial constructor", StringComparison.Ordinal));
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && Msg(d).Contains("U.UseF", StringComparison.Ordinal));
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && Msg(d).Contains("U.Eq", StringComparison.Ordinal));
        // P reads 7: on the CLR UseP returns False.
        AssertNotProved(diags, "U.UseP");
    }

    [Fact]
    public async Task GenericPartialMethod_IsStillRefused()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public static partial class T
            {
                public static partial int Pick<U>(U u, int x);
                public static partial int Pick<U>(U u, int x) { Spec.Ensures<int>(r => r == x, "t"); return x; }
                public static int Run() { Spec.Ensures<int>(r => r == 3, "t"); return Pick<string>("a", 3); }
            }
            """);
        AssertRefused(diags, "Run", "generic partial method");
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
