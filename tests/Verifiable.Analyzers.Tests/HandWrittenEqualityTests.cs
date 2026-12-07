using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #266: equality code written by hand that the model did not see. An explicit <c>bool IEquatable&lt;K&gt;.Equals(K? o)</c>
/// is not a method named <c>Equals</c>, but <c>EqualityComparer&lt;K&gt;.Default</c> runs it, and with it the compiler's
/// <c>Equals</c> of every record, tuple and struct holding a <c>K</c> and every hashed set keyed by one. A
/// <c>[TypeAlias&lt;T&gt;]</c> / <c>[Refined&lt;T&gt;]</c> struct was compared as its underlying value even when it declared
/// its own <c>Equals</c> or <c>GetHashCode</c>. Every claim refused here is false at run time (the corpus entries
/// <c>Soundness/Corpus/calls/explicit-iequatable-*.cs</c> and <c>constrained-struct-own-*.cs</c> run them on the CLR).
/// </summary>
public class HandWrittenEqualityTests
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

    private static void AssertRefused(Diagnostic[] diags, string method, string reason)
    {
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER103" or "VER104");
        Assert.True(
            diags.Any(d => string.Equals(d.Id, "VER101", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error &&
                           Msg(d).Contains(method, StringComparison.Ordinal) && Msg(d).Contains(reason, StringComparison.Ordinal)),
            Show(diags));
    }

    // ----- Explicit IEquatable<T>.Equals -----------------------------------------------------------------------------

    [Fact]
    public async Task ReviewProgram_ExplicitIEquatableEquals_IsRunByARecordFieldAndAHashedSet()
    {
        // On the CLR both return True: W's Equals compares Inner with EqualityComparer<K>.Default, which runs K's explicit
        // implementation, and so does the set.
        var diags = await Run("""
            using System;
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            [Verifiable] public sealed record K(int V) : IEquatable<K> { bool IEquatable<K>.Equals(K? o) => o is not null; public override int GetHashCode() => 0; }
            [Verifiable] public sealed record W(K Inner);
            [Verifiable] public static class T
            {
                public static bool Eq() { Spec.Ensures<bool>(r => !r, "t"); return new W(new K(1)) == new W(new K(2)); }
                public static bool Has() { Spec.Ensures<bool>(r => !r, "t"); return ImmutableHashSet<K>.Empty.Add(new K(1)).Contains(new K(2)); }
            }
            """);
        AssertRefused(diags, "T.Eq", "implements IEquatable<K>.Equals by hand");
        AssertRefused(diags, "T.Has", "implements IEquatable<K>.Equals by hand");
    }

    [Fact]
    public async Task ExplicitIEquatableEquals_OnARecordStructAPlainStructAndInATuple_IsRefused()
    {
        var diags = await Run("""
            using System;
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            [Verifiable] public readonly record struct KS(int V) : IEquatable<KS> { bool IEquatable<KS>.Equals(KS o) => true; public override int GetHashCode() => 0; }
            [Verifiable] public readonly struct PS : IEquatable<PS> { public PS(int v) { V = v; } public int V { get; } bool IEquatable<PS>.Equals(PS o) => true; public override int GetHashCode() => 0; }
            [Verifiable] public sealed record K(int V) : IEquatable<K> { bool IEquatable<K>.Equals(K? o) => o is not null; public override int GetHashCode() => 0; }
            [Verifiable] public sealed record W2(KS Inner);
            [Verifiable] public static class T
            {
                public static bool RecordStruct() { Spec.Ensures<bool>(r => !r, "t"); return new W2(new KS(1)) == new W2(new KS(2)); }
                public static bool PlainStruct() { Spec.Ensures<bool>(r => !r, "t"); return ImmutableList<PS>.Empty.Add(new PS(1)).Contains(new PS(2)); }
                public static bool Tuple() { Spec.Ensures<bool>(r => !r, "t"); return (new K(1), 0).Equals((new K(2), 0)); }
            }
            """);
        AssertRefused(diags, "T.RecordStruct", "implements IEquatable<KS>.Equals by hand");
        AssertRefused(diags, "T.PlainStruct", "implements IEquatable<PS>.Equals by hand");
        AssertRefused(diags, "T.Tuple", "implements IEquatable<K>.Equals by hand");
    }

    // ----- Constrained structs ---------------------------------------------------------------------------------------

    [Fact]
    public async Task ReviewProgram_ConstrainedStructsOwnEqualsAndGetHashCode_AreNotIgnored()
    {
        // On the CLR Eq returns True (N's Equals says every two are equal) and HasH returns False (each hash is new).
        var diags = await Run("""
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            [TypeAlias<int>("Small numbers.")]
            public readonly partial record struct N
            {
                public static bool IsValid(int value) => value >= 0 && value <= 100;
                public bool Equals(N other) => true;
                public override int GetHashCode() => 0;
            }
            [TypeAlias<int>("Small numbers.")]
            public readonly partial record struct H
            {
                public static bool IsValid(int value) => value >= 0 && value <= 100;
                [Unverifiable] public override int GetHashCode() => Ctr.Next();
            }
            public static class Ctr { static int c; public static int Next() => ++c; }
            [Verifiable] public static class T
            {
                public static bool Eq() { Spec.Ensures<bool>(r => !r, "t"); return N.From(1) == N.From(2); }
                public static bool HasH() { Spec.Ensures<bool>(r => r, "t"); return ImmutableHashSet<H>.Empty.Add(H.From(1)).Contains(H.From(1)); }
            }
            """);
        AssertRefused(diags, "T.Eq", "'N' is a constrained struct that declares its own Equals");
        AssertRefused(diags, "T.HasH", "'H' is a constrained struct that declares its own GetHashCode");
    }

    [Fact]
    public async Task ConstrainedStructWithExplicitIEquatable_IsRefusedInARecordField()
    {
        var diags = await Run("""
            using System;
            using Verifiable.Contracts;
            [Refined<int>("Small numbers.")]
            public readonly partial record struct N : IEquatable<N>
            {
                public static bool IsValid(int value) => value >= 0 && value <= 100;
                bool IEquatable<N>.Equals(N other) => true;
            }
            [Verifiable] public sealed record W(N Inner);
            [Verifiable] public static class T
            {
                public static bool Eq() { Spec.Ensures<bool>(r => !r, "t"); return new W(N.From(1)) == new W(N.From(2)); }
            }
            """);
        AssertRefused(diags, "T.Eq", "'N' is a constrained struct that declares its own Equals");
    }

    // ----- Controls --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Control_CompilerEqualityOfRecordsAndConstrainedStructs_IsStillProved()
    {
        var diags = await Run("""
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            [TypeAlias<int>("Small numbers.")]
            public readonly partial record struct N
            {
                public static bool IsValid(int value) => value >= 0 && value <= 100;
            }
            [Verifiable] public sealed record K(int V);
            [Verifiable] public sealed record W(K Inner, N Count);
            [Verifiable] public static class T
            {
                public static bool Ne() { Spec.Ensures<bool>(r => !r, "t"); return N.From(1) == N.From(2); }
                public static bool Same() { Spec.Ensures<bool>(r => r, "t"); return new W(new K(1), N.From(3)) == new W(new K(1), N.From(3)); }
                public static bool Has() { Spec.Ensures<bool>(r => r, "t"); return ImmutableHashSet<N>.Empty.Add(N.From(4)).Contains(N.From(4)); }
                public static bool Tup() { Spec.Ensures<bool>(r => !r, "t"); return (new K(1), 0).Equals((new K(2), 0)); }
            }
            """);
        AssertProved(diags);
    }
}
