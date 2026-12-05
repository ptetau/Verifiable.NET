// AsSpan(start, length) throws unless start + length is within the string.
// @expect: rejected
// @witness: Corpus.Strings.SpanWindowTooLong.Window("abc", 2, 2)
// @witness: Corpus.Strings.SpanWindowTooLong.Window("abc", 1, -1)
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class SpanWindowTooLong
{
    public static int Window(string s, int k, int n)
    {
        Spec.Requires(s != null && k >= 0 && k <= s.Length, "A start within the string.");
        Spec.Ensures<int>(r => r == n, "The window's length.");
        return s.AsSpan(k, n).Length;
    }
}
