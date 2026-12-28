// The parts may not fit in one string.
// @expect: rejected
// @no-witness: it needs strings of over a billion chars
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class InterpolationTooLong
{
    public static string Twice(string text)
    {
        Spec.Requires(text != null, "Some text.");
        return $"{text}{text}";
    }
}
