// A call passes a span that does not meet the callee's precondition: Skip needs a char to skip, and the empty string has none.
// @expect: rejected
// @witness: Corpus.Collections.SpanCalleePrecondition.Run("")
using System;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SpanCalleePrecondition
{
    public static int Skip(ReadOnlySpan<char> s)
    {
        Spec.Requires(s.Length >= 1, "A char to skip.");
        return s.Length - 1;
    }

    public static int Run(string s)
    {
        Spec.Requires(s != null, "A string.");
        Spec.Ensures<int>(r => r >= 0, "A length is never negative.");
        return Skip(s);
    }
}
