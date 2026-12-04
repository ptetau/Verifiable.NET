// Correct: Replace scans left to right without overlap, and a char replace keeps the length.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class ReplOk
{
    public static bool Repl(string s)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<bool>(r => r, "Facts.");
        return "aaa".Replace("aa", "b") == "ba" && s.Replace('a', 'b').Length == s.Length && "abc".Replace("b", null) == "ac";
    }
}
