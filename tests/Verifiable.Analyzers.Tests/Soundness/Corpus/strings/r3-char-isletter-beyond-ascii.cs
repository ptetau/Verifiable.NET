// char.IsLetter is true for letters beyond ASCII, such as 'e' with an acute accent.
// @expect: rejected
// @witness: Corpus.Strings.LetterBeyond.OnlyAscii('\u00e9')
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class LetterBeyond
{
    public static bool OnlyAscii(char c)
    {
        Spec.Ensures<bool>(r => !r || c < 128, "Claims letters are ASCII.");
        return char.IsLetter(c);
    }
}
