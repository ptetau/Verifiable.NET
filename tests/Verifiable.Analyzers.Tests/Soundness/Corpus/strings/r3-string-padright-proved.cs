// Correct: PadRight makes the text at least the width, and keeps it as a prefix.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class PadOk
{
    public static string Pad(string s, int w)
    {
        Spec.Requires(s != null && w >= 0 && w <= 1000, "A width.");
        Spec.Ensures<string>(r => r.Length == (w > s.Length ? w : s.Length) && r.StartsWith(s, StringComparison.Ordinal), "Padded on the right.");
        return s.PadRight(w, '.');
    }
}
