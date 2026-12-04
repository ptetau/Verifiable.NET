// Correct: string.Empty is "", in code and in specifications.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class EmptyOk
{
    public static string Or(string? s)
    {
        Spec.Ensures<string>(r => r != null && (s != null || r == string.Empty), "Never null.");
        return s ?? string.Empty;
    }
}
