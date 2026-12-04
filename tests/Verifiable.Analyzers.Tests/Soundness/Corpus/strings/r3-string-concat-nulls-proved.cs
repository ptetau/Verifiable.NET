// Correct: string.Concat reads null as empty text and never returns null.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class ConcatOk
{
    public static string Join2(string? a, string? b)
    {
        Spec.Ensures<string>(r => r != null && r.Length == (a == null ? 0 : a.Length) + (b == null ? 0 : b.Length) && string.Concat(null, "x", null) == "x", "Nulls as empty.");
        return string.Concat(a, b);
    }
}
