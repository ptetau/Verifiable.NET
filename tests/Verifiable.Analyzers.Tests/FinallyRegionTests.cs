using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #151: the implicit <c>finally</c> of <c>using</c> calls <c>Dispose</c> on every way out, so its
/// preconditions are checked there; a <c>foreach</c> over a modelled sequence disposes its enumerator harmlessly.
/// </summary>
public class FinallyRegionTests
{
    private static async Task<Diagnostic[]> Run(string source) =>
        (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer(), new VerifiableGatekeeperAnalyzer())).ToArray();

    private static void AssertNoErrors(Diagnostic[] diags) =>
        Assert.DoesNotContain(diags, d => d.Id == "AD0001" || d.Severity == DiagnosticSeverity.Error);

    private const string Lease = """
        using System;
        using System.Collections.Immutable;
        using System.Collections.Generic;
        using Verifiable.Contracts;
        [Verifiable] public readonly record struct Lease(int N) : IDisposable
        {
            public void Dispose()
            {
                Spec.Requires(N != 0, "Dispose divides by N.");
                _ = 100 / N;
            }
        }
        [Verifiable] public sealed record Handle(int N) : IDisposable
        {
            public void Dispose()
            {
                Spec.Requires(N != 0, "Dispose divides by N.");
                _ = 100 / N;
            }
        }
        """;

    [Theory]
    [InlineData("using (var l = new Lease(n)) { return l.N; }")]
    [InlineData("using var l = new Lease(n); return l.N;")]
    [InlineData("using (var h = new Handle(n)) { return h.N; }")]
    [InlineData("using var h = new Handle(n); return h.N;")]
    [InlineData("var r = 0; using (var l = new Lease(n)) { r = l.N; } return r;")]
    [InlineData("var r = 0; for (var i = 0; i < 2; i++) { Spec.LoopInvariant(i >= 0 && i <= 2, \"Bounded.\"); Spec.Decreases(2 - i, \"Counts up.\"); using var l = new Lease(n); r = l.N; } return r;")]
    [InlineData("var r = 0; while (true) { Spec.Decreases(1, \"Leaves at once.\"); using (var l = new Lease(n)) { r = l.N; break; } } return r;")]
    public async Task DisposeIsCheckedOnEveryWayOut(string body)
    {
        var diags = await Run(Lease + $$"""
            [Verifiable] public static class C
            {
                public static int Run(int n)
                {
                    Spec.Requires(n >= 0 && n <= 10, "Small.");
                    {{body}}
                }
            }
            """);
        Assert.Contains(diags, d => d.Id == "VER102" && d.GetMessage().Contains("Dispose divides by N."));
    }

    [Theory]
    [InlineData("using (var l = new Lease(n)) { return l.N; }")]
    [InlineData("using var h = new Handle(n); return h.N;")]
    [InlineData("using var outer = new Lease(n); using (var inner = new Handle(n + 1)) { if (n > 5) return inner.N - 1; } return outer.N;")]
    public async Task DisposeWhosePreconditionHoldsIsProved(string body)
    {
        var diags = await Run(Lease + $$"""
            [Verifiable] public static class C
            {
                public static int Run(int n)
                {
                    Spec.Requires(n >= 1 && n <= 10, "Positive.");
                    Spec.Ensures<int>(r => r == n, "Returns n.");
                    {{body}}
                }
            }
            """);
        AssertNoErrors(diags);
    }

    [Fact]
    public async Task ThePostconditionSeesWhatDisposeGuarantees()
    {
        var diags = await Run("""
            using System;
            using Verifiable.Contracts;
            [Verifiable] public readonly record struct Lease(int N) : IDisposable
            {
                public void Dispose() => Spec.Requires(N > 5, "Only big leases are disposed.");
            }
            [Verifiable] public static class C
            {
                public static int Run(int n)
                {
                    Spec.Requires(n >= 0 && n <= 10, "Small.");
                    if (n > 5)
                    {
                        using var l = new Lease(n);
                        return l.N;
                    }
                    return 0;
                }
            }
            """);
        AssertNoErrors(diags);
    }

    [Fact]
    public async Task ADisposeThatIsNotVerifiedIsRefused()
    {
        var diags = await Run("""
            using System;
            using Verifiable.Contracts;
            public sealed record Plain(int N) : IDisposable
            {
                public void Dispose() { }
            }
            [Verifiable] public static class C
            {
                public static int Run(int n)
                {
                    using (var p = new Plain(n)) { return p.N; }
                }
            }
            """);
        Assert.Contains(diags, d => d.Id == "VER101" && d.GetMessage().Contains("Dispose"));
    }

    [Theory]
    [InlineData("[VerifiableCandidate]")]
    [InlineData("[Unverifiable]")]
    public async Task ADisposeThatIsNotProvedIsRefused(string attribute)
    {
        // #334: a [VerifiableCandidate] Dispose is not proved, so the finally of a `using` must not trust it (like [Unverifiable]).
        var diags = await Run($$"""
            using System;
            using Verifiable.Contracts;
            [Verifiable] public readonly struct BadResource : IDisposable
            {
                {{attribute}}
                public void Dispose()
                {
                    var z = 0;
                    _ = 1 / z;
                }
            }
            [Verifiable] public static class C
            {
                public static int Run()
                {
                    Spec.Ensures<int>(r => r == 0, "Returns zero.");
                    using var r = new BadResource();
                    return 0;
                }
            }
            """);
        Assert.Contains(diags, d => d.Id == "VER101" && d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("Dispose", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("[Unverifiable]")]
    [InlineData("[VerifiableCandidate]")]
    [InlineData("")]
    [InlineData("[Verifiable]")]
    public async Task APatternDisposeWithAParameterIsRefused(string attribute)
    {
        // #315: a ref struct's `Dispose(int k = 0)` reaches the finally region with an argument; it used to skip the scope check.
        var diags = await Run($$"""
            using Verifiable.Contracts;
            [Verifiable] public readonly ref struct R
            {
                {{attribute}}
                public void Dispose(int k = 0) { var z = k; _ = 1 / z; }
            }
            [Verifiable] public static class C
            {
                public static int Run()
                {
                    Spec.Ensures<int>(r => r == 0, "Returns zero.");
                    using var r = new R();
                    return 0;
                }
            }
            """);
        Assert.Contains(diags, d => d.Id == "VER101" && d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("Dispose", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ADisposeOnAnUnsealedClassIsRefused()
    {
        var diags = await Run("""
            using System;
            using Verifiable.Contracts;
            [Verifiable] public record Open(int N) : IDisposable
            {
                public virtual void Dispose() { }
            }
            [Verifiable] public static class C
            {
                public static int Run(int n)
                {
                    using var o = new Open(n);
                    return o.N;
                }
            }
            """);
        Assert.Contains(diags, d => d.Id == "VER101" && d.GetMessage().Contains("sealed"));
    }

    [Theory]
    [InlineData("ImmutableList<int>")]
    public async Task AForeachDisposesItsEnumeratorWithoutChangingTheProof(string type)
    {
        var diags = await Run(ForeachCount(type));
        AssertNoErrors(diags);
    }

    // An IReadOnlyList<T> known only through the interface may be any implementation, so the prover does not read it
    // (#152): the same loop is refused for that reason, not for its enumerator's Dispose.
    [Fact]
    public async Task AForeachOverAnIReadOnlyList_IsRefusedAsAnOpenImplementation()
    {
        var diags = await Run(ForeachCount("IReadOnlyList<int>"));
        Assert.Contains(diags, d => d.Id == "VER101" && d.GetMessage().Contains("may be any implementation"));
        Assert.DoesNotContain(diags, d => d.Id == "AD0001");
    }

    private static string ForeachCount(string type) =>
        Lease + $$"""
            [Verifiable] public static class C
            {
                public static int Count({{type}} xs)
                {
                    Spec.Requires(xs.Count <= 1000, "Short.");
                    Spec.Ensures<int>(r => r >= 0, "A count.");
                    var c = 0;
                    foreach (var x in xs)
                    {
                        Spec.LoopInvariant(c >= 0 && c <= 1000, "Counts items.");
                        c = c + (c < 1000 ? 1 : 0);
                    }
                    return c;
                }
            }
            """;
}
