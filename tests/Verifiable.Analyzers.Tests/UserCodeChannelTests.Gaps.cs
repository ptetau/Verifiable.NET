using System;
using System.Collections.Generic;

namespace Verifiable.Analyzers.Tests;

/// <summary>The false proofs that <see cref="UserCodeChannelTests"/> pins. Each is proved today and throws.</summary>
public partial class UserCodeChannelTests
{
    /// <summary>
    /// A program that is proved and throws. <c>{W}</c> is empty when it is analyzed, and is a stack guard in the witness, so
    /// that a recursion with no end throws rather than ends the test process.
    /// </summary>
    private sealed record Gap(string Declarations, string Use, Type Thrown);

    private static readonly Dictionary<string, Gap> Gaps = new(StringComparer.Ordinal)
    {
        ["init-recursion"] = new(
            "public sealed record C { public int V { get => 0; init { {W}_ = new C { V = 1 }; } } }",
            "_ = new C { V = 1 };",
            typeof(InsufficientExecutionStackException)),
        ["operator-argument"] = new(
            "public sealed record R(int V); public readonly record struct S { public static int operator +(S a, R r) => r.V; }",
            "_ = default(S) + null!;",
            typeof(NullReferenceException)),
        ["conversion-argument"] = new(
            "public sealed record R(int V); public readonly record struct S { public static implicit operator S(R r) { _ = r.V; return default; } }",
            "S s = (R)null!;",
            typeof(NullReferenceException)),
        ["record-hash-requires"] = new(
            "public sealed record K(int N) { public override int GetHashCode() { Spec.Requires(N > 0, \"p\"); return 100 / N; } public bool Equals(K? o) => true; } public sealed record O(K V);",
            "_ = new O(new K(0)).GetHashCode();",
            typeof(DivideByZeroException)),
        ["record-to-string-requires"] = new(
            "public sealed record K(int N) { public override string ToString() { Spec.Requires(N > 0, \"p\"); return (100 / N) > 0 ? \"a\" : \"b\"; } } public sealed record O(K V);",
            "_ = new O(new K(0)).ToString();",
            typeof(DivideByZeroException)),
        ["record-printed-getter-requires"] = new(
            "public sealed record O(int N) { public int V { get { Spec.Requires(N > 0, \"p\"); return 100 / N; } } }",
            "_ = new O(0).ToString();",
            typeof(DivideByZeroException)),
    };
}
