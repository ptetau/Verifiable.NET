using System;
using System.Globalization;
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
/// <c>GetHashCode</c> written by hand may compute from the object's identity, or, verified or not, from field values that are
/// equal but differ (#266: <c>0.0</c> and <c>-0.0</c>, <c>1.0m</c> and <c>1.00m</c>). Every claim refused here is false at
/// run time (the corpus entries <c>Soundness/Corpus/calls/base-record-*.cs</c> and <c>hash-key-*.cs</c> run them on the CLR).
/// </summary>
public class BaseRecordEqualityTests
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
        AssertRefused(diags, "T.Has", "declares its own GetHashCode, which is not known to give equal keys equal hash codes");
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
    public async Task VerifiedGetHashCodeOverTheFields_IsRefusedToo()
    {
        // #266: a verified hash that is a function of the fields still tells apart values Equals holds equal. On the CLR
        // Dist returns 2 (0.0 and -0.0 hash apart) and Has returns False (1.0m and 1.00m print apart).
        var diags = await Run("""
            using System.Collections.Immutable;
            using System.Globalization;
            using System.Linq;
            using Verifiable.Contracts;
            [Verifiable] public sealed record KD(double D) { public override int GetHashCode() => 1.0 / D > 0.0 ? 1 : 0; }
            [Verifiable] public sealed record KM(decimal M) { public override int GetHashCode() => M.ToString(CultureInfo.InvariantCulture).Length; }
            [Verifiable] public record B2 { public int X { get; init; } public override int GetHashCode() => X; }
            [Verifiable] public sealed record D2 : B2 { public int Y { get; init; } }
            [Verifiable] public static class T
            {
                public static int Dist() { Spec.Ensures<int>(r => r == 1, "t"); return ImmutableList<KD>.Empty.Add(new KD(0.0)).Add(new KD(-0.0)).Distinct().Count(); }
                public static bool Has() { Spec.Ensures<bool>(r => r, "t"); return ImmutableHashSet<KM>.Empty.Add(new KM(1.0m)).Contains(new KM(1.00m)); }
                public static bool Base() { Spec.Ensures<bool>(r => r, "t"); return ImmutableHashSet<D2>.Empty.Add(new D2 { X = 1, Y = 1 }).Contains(new D2 { X = 1, Y = 1 }); }
            }
            """);
        AssertRefused(diags, "T.Dist", "'KD' declares its own GetHashCode");
        AssertRefused(diags, "T.Has", "'KM' declares its own GetHashCode");
        AssertRefused(diags, "T.Base", "'B2' declares its own GetHashCode");
    }

    [Fact]
    public async Task Control_PlainDerivedRecordsAndUnhashedKeys_AreStillProved()
    {
        // The compiler's GetHashCode agrees with its Equals; a list's Contains and a sorted set never hash.
        var diags = await Run("""
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            [Verifiable] public record B { public int X { get; init; } }
            [Verifiable] public sealed record D : B { public int Y { get; init; } }
            [Verifiable] public sealed record K(int V) { public override int GetHashCode() => V; }
            public enum Color { Red, Green }
            [Verifiable] public static class T
            {
                public static bool Ne() { Spec.Ensures<bool>(r => !r, "t"); return new D { X = 1, Y = 1 } == new D { X = 2, Y = 1 }; }
                public static bool Same() { Spec.Ensures<bool>(r => r, "t"); return new D { X = 1, Y = 1 } == new D { X = 1, Y = 1 }; }
                public static bool Eq(D a, D b) { Spec.Requires(a.X == b.X && a.Y == b.Y, "t"); Spec.Ensures<bool>(r => r, "t"); return a == b; }
                public static bool Has() { Spec.Ensures<bool>(r => r, "t"); return ImmutableHashSet<D>.Empty.Add(new D { X = 1, Y = 1 }).Contains(new D { X = 1, Y = 1 }); }
                public static bool InList() { Spec.Ensures<bool>(r => r, "t"); return ImmutableList<K>.Empty.Add(new K(1)).Contains(new K(1)); }
                public static bool Sorted() { Spec.Ensures<bool>(r => r, "t"); return ImmutableSortedSet<Color>.Empty.Add(Color.Green).Contains(Color.Green); }
            }
            """);
        AssertProved(diags);
    }
}
