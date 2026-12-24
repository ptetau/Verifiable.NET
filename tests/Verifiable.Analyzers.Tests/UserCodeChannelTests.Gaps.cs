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
        ["forged-generated-regex"] = new(
            "} namespace System.Text.RegularExpressions { [Unverifiable] public sealed class GeneratedRegexAttribute : System.Attribute { public GeneratedRegexAttribute(string p) { } } } namespace N { "
            + "public static class Q { [System.Text.RegularExpressions.GeneratedRegex(\"a\")] public static System.Text.RegularExpressions.Regex R() => throw new System.InvalidOperationException(); }",
            "_ = Q.R();",
            typeof(InvalidOperationException)),
    };
}
