using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The nullability suppressor hides a C# nullable warning only when the analyzer's own proof of the method holds: every
/// obligation proved, and premises that can hold (#150).
/// </summary>
public class NullabilitySuppressorTests
{
    private static async Task<Diagnostic> SingleWarning(string methods, string id = "CS8602")
    {
        var diags = await AnalyzerTestHarness.AnalyzeIncludingSuppressedAsync($$"""
            #nullable enable
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Flag(bool Value);
            [Verifiable]
            public static class C
            {
                {{methods}}
            }
            """, new VerifiableNullabilitySuppressor());
        return Assert.Single(diags, d => d.Id == id);
    }

    [Fact]
    public async Task AProvedDereferenceIsSuppressed()
    {
        var d = await SingleWarning("""
            public static int Len(string? s)
            {
                Spec.Requires(s != null, "Given.");
                return s.Length;
            }
            """);
        Assert.True(d.IsSuppressed);
    }

    [Fact]
    public async Task AProvedRecordDereferenceIsSuppressed()
    {
        var d = await SingleWarning("""
            public static bool Read(Flag? f)
            {
                Spec.Requires(f != null, "Given.");
                return f.Value;
            }
            """);
        Assert.True(d.IsSuppressed);
    }

    [Fact]
    public async Task ContradictoryPreconditionsDoNotCountAsProof()
    {
        var d = await SingleWarning("""
            public static int Len(string? s, int x)
            {
                Spec.Requires(x > 0 && x < 0, "Impossible.");
                return s.Length;
            }
            """);
        Assert.False(d.IsSuppressed);
    }

    [Fact]
    public async Task ALoopInvariantThatDoesNotHoldOnEntryIsNotAProof()
    {
        var d = await SingleWarning("""
            public static int Len(string? s, int n)
            {
                Spec.Requires(n >= 0 && n <= 10, "Small.");
                var i = 0;
                while (i < n)
                {
                    Spec.LoopInvariant(s != null && i >= 0 && i <= n);
                    Spec.Decreases(n - i);
                    i++;
                }
                return s.Length;
            }
            """);
        Assert.False(d.IsSuppressed);
    }

    [Fact]
    public async Task ACalleeGuaranteeIsNotAProofWhenItsPreconditionFails()
    {
        var d = await SingleWarning("""
            public static string? Make(int x)
            {
                Spec.Requires(x > 0, "Positive.");
                Spec.Ensures<string?>(r => r != null, "Never null.");
                return "a";
            }
            public static int Len()
            {
                var s = Make(0);
                return s.Length;
            }
            """);
        Assert.False(d.IsSuppressed);
    }

    [Fact]
    public async Task ACalleeGuaranteeIsAProofWhenItsPreconditionHolds()
    {
        var d = await SingleWarning("""
            public static string? Make(int x)
            {
                Spec.Requires(x > 0, "Positive.");
                Spec.Ensures<string?>(r => r != null, "Never null.");
                return "a";
            }
            public static int Len()
            {
                var s = Make(1);
                return s.Length;
            }
            """);
        Assert.True(d.IsSuppressed);
    }
}
