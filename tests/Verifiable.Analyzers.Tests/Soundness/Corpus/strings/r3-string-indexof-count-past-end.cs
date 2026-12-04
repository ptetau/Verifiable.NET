// IndexOf(c, start, count) throws when start + count is past the end.
// @expect: rejected
// @witness: Corpus.Strings.IndexCount.Find("abc", 2, 2)
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class IndexCount
{
    public static int Find(string s, int start, int count)
    {
        Spec.Requires(s != null && start >= 0 && count >= 0 && start <= s.Length, "Start in range.");
        return s.IndexOf('x', start, count);
    }
}
