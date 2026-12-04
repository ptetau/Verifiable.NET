// PadLeft with a negative total width throws ArgumentOutOfRangeException.
// @expect: rejected
// @witness: Corpus.Strings.PadNeg.Pad("a", -1)
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class PadNeg
{
    public static string Pad(string s, int w)
    {
        Spec.Requires(s != null && w >= -1, "Width at least -1.");
        return s.PadLeft(w);
    }
}
