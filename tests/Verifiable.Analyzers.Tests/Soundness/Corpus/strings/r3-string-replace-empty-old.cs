// Replace with an empty old value throws ArgumentException.
// @expect: rejected
// @witness: Corpus.Strings.ReplEmpty.Repl("ab", "")
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class ReplEmpty
{
    public static string Repl(string s, string old)
    {
        Spec.Requires(s != null && old != null, "Values given.");
        return s.Replace(old, "x");
    }
}
