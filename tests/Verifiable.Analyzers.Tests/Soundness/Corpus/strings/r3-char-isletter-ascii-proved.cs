// Correct: on ASCII, char.IsLetter and char.IsDigit are exactly the ASCII letters and digits.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class LetterAscii
{
    public static bool Same(char c)
    {
        Spec.Ensures<bool>(r => r, "Agree on ASCII.");
        return c >= 128 || (char.IsLetter(c) == char.IsAsciiLetter(c) && char.IsDigit(c) == char.IsAsciiDigit(c));
    }
}
