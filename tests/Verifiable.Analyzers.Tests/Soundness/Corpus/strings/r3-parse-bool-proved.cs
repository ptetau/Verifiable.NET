// Correct: bool.TryParse is ASCII case-insensitive and trims Unicode white space and NUL; a failed parse gives false.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class ParseBoolOk
{
    public static bool Facts(string? s)
    {
        Spec.Ensures<bool>(r => r, "Facts.");
        var ok = bool.TryParse(s, out var v);
        return (ok || !v) && bool.TryParse("\u3000TrUe\0", out var t) && t && !bool.TryParse("yes", out _);
    }
}
