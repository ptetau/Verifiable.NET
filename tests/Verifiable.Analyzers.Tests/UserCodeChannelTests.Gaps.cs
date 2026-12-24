using System;
using System.Collections.Generic;

namespace Verifiable.Analyzers.Tests;

/// <summary>The false proofs that <see cref="UserCodeChannelTests"/> pins. Each is proved today and throws.</summary>
public partial class UserCodeChannelTests
{
    /// <summary>A program that is proved and throws.</summary>
    private sealed record Gap(string Declarations, string Use, Type Thrown);

    private static readonly Dictionary<string, Gap> Gaps = new(StringComparer.Ordinal)
    {
        ["operator-argument"] = new(
            "public sealed record R(int V); public readonly record struct S { public static int operator +(S a, R r) => r.V; }",
            "_ = default(S) + null!;",
            typeof(NullReferenceException)),
        ["conversion-argument"] = new(
            "public sealed record R(int V); public readonly record struct S { public static implicit operator S(R r) { _ = r.V; return default; } }",
            "S s = (R)null!;",
            typeof(NullReferenceException)),
    };
}
