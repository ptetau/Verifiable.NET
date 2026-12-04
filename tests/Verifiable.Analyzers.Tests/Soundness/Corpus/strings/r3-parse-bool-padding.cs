// bool.TryParse trims white space and NUL around the word: " true" parses.
// @expect: rejected
// @witness: Corpus.Strings.ParseBoolPad.Ok("  true")
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class ParseBoolPad
{
    public static bool Ok(string s)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<bool>(r => !r || s.Length == 4 || s.Length == 5, "Claims only the bare words parse.");
        return bool.TryParse(s, out _);
    }
}
