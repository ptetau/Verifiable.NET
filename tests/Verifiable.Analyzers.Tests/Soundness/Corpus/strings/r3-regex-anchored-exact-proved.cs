// Correct: ^a\.b\z matches exactly the three characters "a.b" (the dot is escaped, so it is not a wildcard).
// @expect: proved
using System;
using System.Text.RegularExpressions;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class AnchoredExact
{
    public static bool Is(string s)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<bool>(r => r == (s == "a.b"), "Exactly a.b.");
        return Regex.IsMatch(s, @"^a\.b\z");
    }
}
