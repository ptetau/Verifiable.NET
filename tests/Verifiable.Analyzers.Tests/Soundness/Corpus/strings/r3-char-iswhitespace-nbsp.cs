// char.IsWhiteSpace is true for the no-break space U+00A0, which is above ' '.
// @expect: rejected
// @witness: Corpus.Strings.WhiteNbsp.White('\u00a0')
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class WhiteNbsp
{
    public static bool White(char c)
    {
        Spec.Ensures<bool>(r => !r || c <= ' ', "Claims white space is at most a space.");
        return char.IsWhiteSpace(c);
    }
}
