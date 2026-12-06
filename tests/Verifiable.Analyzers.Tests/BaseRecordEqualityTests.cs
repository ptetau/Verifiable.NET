using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #253: the compiler's <c>Equals(D?)</c> of a derived record calls <c>base.Equals((B?)other)</c> and then compares only
/// the fields <c>D</c> declares. A base record anywhere up the chain with its own <c>Equals(B?)</c> decides the base's
/// part, but the model compared every field. A hashed set or dictionary also finds a key by its hash code, which a
/// <c>GetHashCode</c> that is not verified may compute from the object's identity. Every claim refused here is false at
/// run time (the corpus entries <c>Soundness/Corpus/calls/base-record-*.cs</c> and <c>hash-key-*.cs</c> run them on the CLR).
/// </summary>
public class BaseRecordEqualityTests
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

    private static void AssertRefused(Diagnostic[] diags, string method, string reason)
    {
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER103" or "VER104");
        Assert.True(
            diags.Any(d => d.Id == "VER101" && d.Severity == DiagnosticSeverity.Error &&
                           Msg(d).Contains(method, StringComparison.Ordinal) && Msg(d).Contains(reason, StringComparison.Ordinal)),
            Show(diags));
    }

    private const string BaseWithOwnEquals = """
        using System.Collections.Immutable;
        using Verifiable.Contracts;
        [Verifiable] public record B { public int X { get; init; } public virtual bool Equals(B? o) => o is not null; public override int GetHashCode() => 0; }
        """;

    [Fact]
    public async Task IssueProgram_ABaseRecordsOwnEqualsIsNotComparedFieldByField()
    {
        // The exact program of #253: B.Equals ignores X, so the two values are equal; on the CLR Eq returns True.
        var diags = await Run(BaseWithOwnEquals + """
            [Verifiable] public sealed record D : B { public int Y { get; init; } }
            [Verifiable] public static class T
            {
                public static bool Eq() { Spec.Ensures<bool>(r => !r, "t"); return new D { X = 1, Y = 1 } == new D { X = 2, Y = 1 }; }
                public static bool EqM() { Spec.Ensures<bool>(r => !r, "t"); return new D { X = 1, Y = 1 }.Equals(new D { X = 2, Y = 1 }); }
                public static bool Ne() { Spec.Ensures<bool>(r => r, "t"); return new D { X = 1, Y = 1 } != new D { X = 2, Y = 1 }; }
            }
            """);
        AssertRefused(diags, "T.Eq:", "its base record 'B' declares its own Equals");
        AssertRefused(diags, "T.EqM", "its base record 'B' declares its own Equals");
        AssertRefused(diags, "T.Ne", "its base record 'B' declares its own Equals");
    }

    [Fact]
    public async Task OwnEqualsTwoLevelsUp_IsFound()
    {
        var diags = await Run(BaseWithOwnEquals + """
            [Verifiable] public record M : B { public int Z { get; init; } }
            [Verifiable] public sealed record D : M { public int Y { get; init; } }
            [Verifiable] public static class T
            {
                public static bool Eq() { Spec.Ensures<bool>(r => !r, "t"); return new D { X = 1, Y = 1 } == new D { X = 2, Y = 1 }; }
            }
            """);
        AssertRefused(diags, "T.Eq", "its base record 'B' declares its own Equals");
    }

    [Fact]
    public async Task UnverifiedOwnEqualsInTheBase_IsFound()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record B { public int X { get; init; } [Unverifiable] public virtual bool Equals(B? o) => o is not null; public override int GetHashCode() => 0; }
            [Verifiable] public sealed record D : B { public int Y { get; init; } }
            [Verifiable] public static class T
            {
                public static bool Eq() { Spec.Ensures<bool>(r => !r, "t"); return new D { X = 1, Y = 1 } == new D { X = 2, Y = 1 }; }
            }
            """);
        AssertRefused(diags, "T.Eq", "its base record 'B' declares its own Equals");
    }

    [Fact]
    public async Task DerivedRecordInAFieldATupleAndAHashedSet_IsRefusedToo()
    {
        var diags = await Run(BaseWithOwnEquals + """
            [Verifiable] public sealed record D : B { public int Y { get; init; } }
            [Verifiable] public sealed record W(D Inner);
            [Verifiable] public static class T
            {
                public static bool Field() { Spec.Ensures<bool>(r => !r, "t"); return new W(new D { X = 1, Y = 1 }) == new W(new D { X = 2, Y = 1 }); }
                public static bool Tup() { Spec.Ensures<bool>(r => !r, "t"); return (new D { X = 1, Y = 1 }, 1) == (new D { X = 2, Y = 1 }, 1); }
                public static int Keys() { Spec.Ensures<int>(r => r == 2, "t"); return ImmutableHashSet<D>.Empty.Add(new D { X = 1, Y = 1 }).Add(new D { X = 2, Y = 1 }).Count; }
            }
            """);
        AssertRefused(diags, "T.Field", "its base record 'B' declares its own Equals");
        AssertRefused(diags, "T.Tup", "its base record 'B' declares its own Equals");
        AssertRefused(diags, "T.Keys", "its base record 'B' declares its own Equals");
    }

    [Fact]
    public async Task BaseWithItsOwnEqualityContract_IsRefused()
    {
        var diags = await Run("""
            using System;
            using Verifiable.Contracts;
            [Verifiable] public record B { public int X { get; init; } protected virtual Type EqualityContract => typeof(B); }
            [Verifiable] public sealed record D : B { public int Y { get; init; } }
            [Verifiable] public static class T
            {
                public static bool Eq() { Spec.Ensures<bool>(r => !r, "t"); return new D { X = 1, Y = 1 } == new D { X = 2, Y = 1 }; }
            }
            """);
        AssertRefused(diags, "T.Eq", "declares its own EqualityContract");
    }

    [Fact]
    public async Task UnverifiedGetHashCode_KeyIsRefusedInAHashedSet()
    {
        // The identity hash puts two equal keys in different buckets: on the CLR Has returns False.
        var diags = await Run("""
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            [Verifiable] public sealed record K(int V) { [Unverifiable] public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this); }
            [Verifiable] public static class T
            {
                public static bool Has() { Spec.Ensures<bool>(r => r, "t"); return ImmutableHashSet<K>.Empty.Add(new K(1)).Contains(new K(1)); }
            }
            """);
        AssertRefused(diags, "T.Has", "declares its own GetHashCode, which is not [Verifiable]");
    }

    [Fact]
    public async Task UnverifiedGetHashCodeInABaseOrAField_KeyIsRefused()
    {
        var diags = await Run("""
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            [Verifiable] public record B { public int X { get; init; } [Unverifiable] public override int GetHashCode() => base.GetHashCode(); }
            [Verifiable] public sealed record D : B { public int Y { get; init; } }
            [Verifiable] public sealed record J(int V) { [Unverifiable] public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this); }
            [Verifiable] public readonly record struct K(J Inner);
            [Verifiable] public static class T
            {
                public static bool Base() { Spec.Ensures<bool>(r => r, "t"); return ImmutableDictionary<D, int>.Empty.Add(new D { X = 1, Y = 1 }, 1).ContainsKey(new D { X = 1, Y = 1 }); }
                public static bool Field() { Spec.Ensures<bool>(r => r, "t"); return ImmutableHashSet<K>.Empty.Add(new K(new J(1))).Contains(new K(new J(1))); }
                public static bool Tup() { Spec.Ensures<bool>(r => r, "t"); return ImmutableHashSet<(J, int)>.Empty.Add((new J(1), 1)).Contains((new J(1), 1)); }
            }
            """);
        AssertRefused(diags, "T.Base", "'B' declares its own GetHashCode");
        AssertRefused(diags, "T.Field", "'J' declares its own GetHashCode");
        AssertRefused(diags, "T.Tup", "'J' declares its own GetHashCode");
    }

    [Fact]
    public async Task Control_PlainDerivedRecordsAndVerifiedHashCodes_AreStillProved()
    {
        var diags = await Run("""
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            [Verifiable] public record B { public int X { get; init; } }
            [Verifiable] public sealed record D : B { public int Y { get; init; } }
            [Verifiable] public record B2 { public int X { get; init; } public override int GetHashCode() => X; }
            [Verifiable] public sealed record D2 : B2 { public int Y { get; init; } }
            [Verifiable] public static class T
            {
                public static bool Ne() { Spec.Ensures<bool>(r => !r, "t"); return new D { X = 1, Y = 1 } == new D { X = 2, Y = 1 }; }
                public static bool Same() { Spec.Ensures<bool>(r => r, "t"); return new D { X = 1, Y = 1 } == new D { X = 1, Y = 1 }; }
                public static bool Eq(D a, D b) { Spec.Requires(a.X == b.X && a.Y == b.Y, "t"); Spec.Ensures<bool>(r => r, "t"); return a == b; }
                public static bool Has() { Spec.Ensures<bool>(r => r, "t"); return ImmutableHashSet<D>.Empty.Add(new D { X = 1, Y = 1 }).Contains(new D { X = 1, Y = 1 }); }
                public static bool Has2() { Spec.Ensures<bool>(r => r, "t"); return ImmutableHashSet<D2>.Empty.Add(new D2 { X = 1, Y = 1 }).Contains(new D2 { X = 1, Y = 1 }); }
            }
            """);
        AssertProved(diags);
    }
}
