// Correct: s[i] is the code unit at i, and IndexOf finds the char where it says.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class IndexOk
{
    public static char At(string s, int i)
    {
        Spec.Requires(s != null && i >= 0 && i < s.Length, "A valid index.");
        Spec.Ensures<char>(r => s.Contains(r) && s.Substring(i, 1) == r.ToString(), "The code unit.");
        return s[i];
    }

    public static bool Found(string s, char c)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<bool>(r => r, "Found where it says.");
        var k = s.IndexOf(c);
        return k == -1 || s[k] == c;
    }
}
