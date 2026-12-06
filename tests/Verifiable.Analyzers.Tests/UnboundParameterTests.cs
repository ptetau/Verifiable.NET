using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Review of #251: a parameter read where the lowering had no value for it became the constant <c>p_&lt;name&gt;</c> by
/// its name alone, which is the parameter of that name of the method being checked. The receiver parameter of a C# 14
/// extension block read by an inlined extension member, and a base class's primary-constructor parameter, aliased the
/// caller's parameter or were left at their default. Only the checked method's own parameters have that constant now;
/// any other unbound parameter is refused. Every claim refused here is false at run time (corpus
/// <c>calls/extension-*-reads-receiver-parameter.cs</c>, <c>types/primary-constructor-base-arguments.cs</c>).
/// </summary>
public class UnboundParameterTests
{
    private static async Task<Diagnostic[]> Run(string source) =>
        (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer(), new VerifiableGatekeeperAnalyzer())).ToArray();

    private static string Show(Diagnostic[] diags) =>
        string.Join("\n", diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal)).Select(d => $"{d.Id}: {d.GetMessage()}"));

    /// <summary>The method's claim is not proved: an error names it, and nothing crashed or produced a bad formula.</summary>
    private static void AssertNotProved(Diagnostic[] diags, string method, string? reason = null)
    {
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER103" or "VER104");
        Assert.True(
            diags.Any(d => d.Id is "VER101" or "VER102" && d.Severity == DiagnosticSeverity.Error &&
                           d.GetMessage().Contains(method, StringComparison.Ordinal) &&
                           (reason is null || d.GetMessage().Contains(reason, StringComparison.Ordinal))),
            Show(diags));
    }

    [Fact]
    public async Task AnExtensionPropertyReadingItsReceiverParameter_IsRefused()
    {
        // `other.Same` read the caller's `s.X`; at run time Capture(new S(1)) returns False.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public readonly record struct S(int X);
            [Verifiable] public static class Ext { extension(S s) { public int Same => s.X; } }
            [Verifiable] public static class T
            {
                public static bool Capture(S s) { Spec.Ensures<bool>(r => r, "t"); var other = new S(3); return other.Same == s.X; }
            }
            """);
        AssertNotProved(diags, "Capture", "extension block");
    }

    [Fact]
    public async Task AnExtensionMethodReadingItsReceiverParameter_IsNotFollowed()
    {
        // Already on main: `other.Get()` read the caller's `s.X`; at run time M(new S(1)) returns False. Get is refused, so
        // M is proved against an unknown result and fails.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public readonly record struct S(int X);
            [Verifiable] public static class Ext { extension(S s) { public int Get() => s.X; } }
            [Verifiable] public static class T
            {
                public static bool M(S s) { Spec.Ensures<bool>(r => r, "t"); var other = new S(3); return other.Get() == s.X; }
            }
            """);
        AssertNotProved(diags, "Get", "extension block");
        AssertNotProved(diags, "M");
    }

    [Fact]
    public async Task AnExtensionBlockOnAClass_IsRefusedNotAnUnknownConstant()
    {
        // Before: VER103 "unknown constant p_b".
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public sealed record C(int X);
            [Verifiable] public static class Ext { extension(C b) { public int Same => b.X; } }
            [Verifiable] public static class T
            {
                public static bool Q(C c) { Spec.Requires(c != null, "c"); Spec.Ensures<bool>(r => r, "t"); return c.Same == c.X; }
            }
            """);
        AssertNotProved(diags, "Q", "extension block");
    }

    [Fact]
    public async Task ABaseClassesCapturedPrimaryConstructorParameter_IsNotTakenAsDefault()
    {
        // `class D(int x) : B(5)` runs B's constructor with 5; the projection ignored it. At run time Zero returns False.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public class B(int x) { public int GetB() => x; }
            [Verifiable] public sealed class D(int x) : B(5) { public int GetD() => x; }
            [Verifiable] public class PB { public int P { get; } public PB(int v) { P = v; } }
            [Verifiable] public sealed class PD(int x) : PB(5) { }
            [Verifiable] public static class T
            {
                public static bool Zero() { Spec.Ensures<bool>(r => r, "t"); return new D(1).GetB() == 0; }
                public static bool BodyZero() { Spec.Ensures<bool>(r => r, "t"); return new PD(1).P == 0; }
            }
            """);
        AssertNotProved(diags, "Zero", "custom logic");
        AssertNotProved(diags, "BodyZero", "custom logic");
    }
}
