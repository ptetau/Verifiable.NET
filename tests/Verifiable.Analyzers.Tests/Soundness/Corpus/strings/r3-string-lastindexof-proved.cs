// Correct: LastIndexOf is -1 exactly when the char is absent, and else an index of it.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class LastOk
{
    public static int Last(string s, char c)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<int>(r => (r == -1) == !s.Contains(c) && (r == -1 || s[r] == c), "An occurrence.");
        return s.LastIndexOf(c);
    }
}
